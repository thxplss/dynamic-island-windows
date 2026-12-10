// Atoll: Spotify's own volume slider from the island (no Premium needed). A Spicetify extension:
//   copy this file to %APPDATA%\spicetify\Extensions, then run
//   spicetify config extensions atoll-volume.js
//   spicetify apply
// It keeps a WebSocket to Atoll on this PC (ws://127.0.0.1:47813) and moves Spotify's slider when the island asks.
(function atollVolume() {
  if (!window.Spicetify || !Spicetify.Player || !Spicetify.Player.setVolume) {
    setTimeout(atollVolume, 500);
    return;
  }
  let ws = null;
  let last = -1;

  const send = (m) => { if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(m)); };
  const report = (own) => {
    const v = Spicetify.Player.getMute && Spicetify.Player.getMute() ? 0 : Spicetify.Player.getVolume();
    last = v;
    send({ type: 'volume', value: v, site: '', own: !!own });
  };

  function connect() {
    if (ws && (ws.readyState === WebSocket.CONNECTING || ws.readyState === WebSocket.OPEN)) return;
    try { ws = new WebSocket('ws://127.0.0.1:47813/atoll'); } catch { ws = null; return; }
    ws.onopen = () => { send({ type: 'hello', kind: 'spotify', app: 'spotify', version: '1.0.0' }); report(false); };
    ws.onmessage = (e) => {
      let m;
      try { m = JSON.parse(e.data); } catch { return; }
      if (m.type === 'set-volume' && typeof m.value === 'number') {
        const v = Math.min(1, Math.max(0, m.value));
        if (v > 0 && Spicetify.Player.getMute && Spicetify.Player.getMute()) Spicetify.Player.setMute(false);
        Spicetify.Player.setVolume(v);
        // getVolume() still returns the old value right after setVolume: confirm the one just set
        last = v;
        send({ type: 'volume', value: v, site: '', own: true });
      } else if (m.type === 'ping') send({ type: 'pong' });
    };
    ws.onclose = () => { ws = null; };
    ws.onerror = () => {};
  }

  // the slider moved in Spotify itself: tell the island
  setInterval(() => {
    connect();
    const v = Spicetify.Player.getMute && Spicetify.Player.getMute() ? 0 : Spicetify.Player.getVolume();
    if (Math.abs(v - last) > 0.004) report(false);
  }, 1000);
  connect();
})();
