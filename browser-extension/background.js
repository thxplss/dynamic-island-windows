// Atoll: music volume. Keeps a WebSocket to Atoll on this PC (ws://127.0.0.1:47813). When the island's volume
// slider moves, Atoll sends {type:"set-volume", value:0..1} and this moves the volume of the tab that is playing:
// on YouTube and YouTube Music through the player's own API (its slider moves too), elsewhere on the page's
// <video>/<audio>. When the page's own volume changes, it tells Atoll {type:"volume", value, site}.
const URL_ = 'ws://127.0.0.1:47813/atoll';
let ws = null;

function browserApp() {
  const ua = navigator.userAgent;
  if (navigator.brave) return 'brave';
  if (ua.includes('Edg/')) return 'msedge';
  if (ua.includes('OPR/')) return 'opera';
  if (ua.includes('YaBrowser/')) return 'browser';   // Yandex Browser's exe is browser.exe
  if (ua.includes('Vivaldi/')) return 'vivaldi';
  return 'chrome';
}

function send(msg) {
  if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(msg));
}

function connect() {
  if (ws && (ws.readyState === WebSocket.CONNECTING || ws.readyState === WebSocket.OPEN)) return;
  try { ws = new WebSocket(URL_); } catch { ws = null; return; }
  ws.onopen = () => {
    send({ type: 'hello', kind: 'browser', app: browserApp(), version: chrome.runtime.getManifest().version });
    reportPlaying();
  };
  ws.onmessage = (e) => {
    let m;
    try { m = JSON.parse(e.data); } catch { return; }
    if (m.type === 'set-volume' && typeof m.value === 'number') setVolume(Math.min(1, Math.max(0, m.value)));
    else if (m.type === 'ping') send({ type: 'pong' });
  };
  ws.onclose = () => { ws = null; };
  ws.onerror = () => {};
}

// ------------------------------------------------------------------ in the page (run in its own world)

function pageSetVolume(v) {
  const yt = document.getElementById('movie_player');
  if (yt && typeof yt.setVolume === 'function') {
    yt.setVolume(Math.round(v * 100));
    if (v > 0 && yt.isMuted && yt.isMuted()) yt.unMute();
    return { volume: yt.isMuted && yt.isMuted() ? 0 : yt.getVolume() / 100, site: location.hostname, player: 'youtube' };
  }
  const media = [...document.querySelectorAll('video, audio')];
  if (media.length === 0) return null;
  for (const m of media) { m.volume = v; if (v > 0) m.muted = false; }
  return { volume: v, site: location.hostname, player: 'media' };
}

function pageGetVolume() {
  const yt = document.getElementById('movie_player');
  if (yt && typeof yt.getVolume === 'function')
    return { volume: yt.isMuted && yt.isMuted() ? 0 : yt.getVolume() / 100, site: location.hostname, player: 'youtube' };
  const m = [...document.querySelectorAll('video, audio')].find((x) => !x.paused) || document.querySelector('video, audio');
  return m ? { volume: m.muted ? 0 : m.volume, site: location.hostname, player: 'media' } : null;
}

// ------------------------------------------------------------------ which tab

async function playingTabs() {
  const audible = await chrome.tabs.query({ audible: true });
  if (audible.length) return audible.map((t) => t.id);
  const { lastTab } = await chrome.storage.session.get('lastTab');
  return lastTab ? [lastTab] : [];
}

async function run(tabId, func, args) {
  try {
    const results = await chrome.scripting.executeScript({ target: { tabId, allFrames: true }, world: 'MAIN', func, args });
    return results.map((r) => r.result).find((r) => r) || null;
  } catch { return null; }   // a chrome:// page, a closed tab
}

async function setVolume(v) {
  for (const id of await playingTabs()) {
    const r = await run(id, pageSetVolume, [v]);
    if (r) send({ type: 'volume', value: r.volume, site: r.site, player: r.player, own: true });
  }
}

async function reportPlaying() {
  const [id] = await playingTabs();
  if (!id) return;
  const r = await run(id, pageGetVolume, []);
  if (r) send({ type: 'volume', value: r.volume, site: r.site, player: r.player });
}

chrome.runtime.onMessage.addListener((m, sender) => {
  if (m?.type !== 'media' || !sender.tab) return;
  chrome.storage.session.set({ lastTab: sender.tab.id });
  connect();
  // YouTube's slider is not the <video>'s volume (it evens out loudness): ask its player instead
  run(sender.tab.id, pageGetVolume, []).then((r) => {
    if (r) send({ type: 'volume', value: r.volume, site: r.site, player: r.player });
  });
});

// a service worker sleeps when idle: the alarm and Atoll's pings keep the link alive
chrome.alarms.create('atoll', { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
setInterval(connect, 5000);
connect();
