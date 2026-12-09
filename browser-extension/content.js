// Atoll: tells the extension when a page's sound changes (playback started, the page's own volume slider moved),
// so the island's slider shows the same value. Media events don't bubble, but they do pass the document while capturing.
(() => {
  let last = 0;
  const tell = (e) => {
    if (!(e.target instanceof HTMLMediaElement)) return;
    const now = Date.now();
    if (e.type === 'volumechange' && now - last < 120) return;   // a dragged slider fires many
    last = now;
    try {
      chrome.runtime.sendMessage({ type: 'media', event: e.type, volume: e.target.muted ? 0 : e.target.volume });
    } catch { /* the extension was reloaded: this old page script has no one to talk to */ }
  };
  document.addEventListener('volumechange', tell, true);
  document.addEventListener('play', tell, true);
})();
