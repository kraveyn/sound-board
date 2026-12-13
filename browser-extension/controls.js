// Sound Board Connector, the widget's buttons (play, pause, next, previous) for this page.
// Runs in the page's own world, in every frame, before the page's scripts. It notes the media-session actions a site
// offers (the ones its own player uses for the keyboard's media keys) and which <video> or <audio> played last, so the
// widget's buttons can press the site's own next and previous, or play and pause what is in the page. Nothing here
// talks to the network; the connector calls in through chrome.scripting.
(() => {
  'use strict';
  const NAME = '__soundBoardControls';
  if (Object.prototype.hasOwnProperty.call(window, NAME)) return;
  if (typeof HTMLMediaElement === 'undefined') return;

  const proto = HTMLMediaElement.prototype;
  const realPlay = proto.play;
  const realPause = proto.pause;
  const actions = new Map(); // the page's own media-session handlers: play, pause, nexttrack, previoustrack
  const WANTED = new Set(['play', 'pause', 'nexttrack', 'previoustrack']);
  let lastPlayed = null; // WeakRef to the element that played most recently

  try {
    if (typeof MediaSession !== 'undefined') {
      const realSetAction = MediaSession.prototype.setActionHandler;
      MediaSession.prototype.setActionHandler = function setActionHandler(action, handler) {
        const result = realSetAction.call(this, action, handler);
        if (WANTED.has(action)) {
          if (typeof handler === 'function') actions.set(action, handler);
          else actions.delete(action);
        }
        return result;
      };
    }
  } catch (e) {}

  document.addEventListener(
    'play',
    (e) => {
      if (e.target instanceof HTMLMediaElement) lastPlayed = new WeakRef(e.target);
    },
    true,
  );

  // The sites' own buttons, for players that don't offer next and previous to the media keys: [next, previous]
  const BUTTONS = [
    ['.ytp-next-button', '.ytp-prev-button'], // YouTube (previous shows only in a playlist)
    ['ytmusic-player-bar .next-button', 'ytmusic-player-bar .previous-button'], // YouTube Music
    ['[data-testid="control-button-skip-forward"]', '[data-testid="control-button-skip-back"]'], // Spotify
    ['.skipControl__next', '.skipControl__previous'], // SoundCloud
  ];

  function shown(el) {
    if (!el || el.disabled || el.getAttribute('aria-disabled') === 'true') return false;
    const s = getComputedStyle(el);
    if (s.display === 'none' || s.visibility === 'hidden') return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  }

  function button(which) {
    for (const pair of BUTTONS) {
      const el = document.querySelector(pair[which]);
      if (shown(el)) return el;
    }
    return null;
  }

  const media = () => [...document.querySelectorAll('video, audio')];
  const playing = (el) => !el.paused && !el.ended;

  // what the widget's buttons act on here: what plays, else what played last
  function current() {
    const now = media().find(playing);
    if (now) return now;
    const last = lastPlayed && lastPlayed.deref();
    return last && last.isConnected ? last : null;
  }

  function press(action) {
    const fn = actions.get(action);
    if (!fn) return false;
    try {
      fn({ action });
      return true;
    } catch (e) {
      return false;
    }
  }

  const api = {
    // which buttons work in this frame
    caps() {
      const el = current();
      return {
        media: !!el || actions.has('play') || actions.has('pause'),
        next: actions.has('nexttrack') || !!button(0),
        prev: actions.has('previoustrack') || !!button(1) || !!el,
      };
    },
    // pressed play: what was playing here plays again
    play() {
      const el = current();
      if (el && playing(el)) return { done: 0 };
      if (press('play')) return { done: 1 };
      if (!el) return { done: 0 };
      try {
        const p = realPlay.call(el);
        if (p && p.catch) p.catch(() => {});
      } catch (e) {}
      return { done: 1 };
    },
    // pressed pause: what plays here stops, through the site's own player where it has one
    stop() {
      const now = media().filter(playing);
      if (now.length === 0) return { done: 0 };
      press('pause');
      for (const el of now) {
        if (el.paused) continue;
        try {
          realPause.call(el);
        } catch (e) {}
      }
      return { done: now.length };
    },
    next() {
      if (press('nexttrack')) return { done: 1 };
      const b = button(0);
      if (b) {
        b.click();
        return { done: 1 };
      }
      return { done: 0 };
    },
    // the site's previous; with none, back to the start of what plays
    prev() {
      if (press('previoustrack')) return { done: 1 };
      const b = button(1);
      if (b) {
        b.click();
        return { done: 1 };
      }
      const el = current();
      if (!el) return { done: 0 };
      try {
        el.currentTime = 0;
      } catch (e) {}
      return { done: 1 };
    },
  };

  Object.defineProperty(window, NAME, {
    value: Object.freeze({
      call(op, args) {
        const fn = Object.prototype.hasOwnProperty.call(api, op) ? api[op] : null;
        return fn ? fn.apply(null, Array.isArray(args) ? args : []) : null;
      },
    }),
    enumerable: false,
    configurable: false,
    writable: false,
  });
})();
