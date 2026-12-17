// Sound Board Connector, page side.
// Runs in the page's own world, in every frame, before the page's scripts. It lets the connector turn this page's
// <video> and <audio> up and down, and pause and play them again, while the page keeps seeing the volume it set
// itself. Nothing here talks to the network; the connector calls in through chrome.scripting.
(() => {
  'use strict';
  const NAME = '__soundBoardPage';
  if (Object.prototype.hasOwnProperty.call(window, NAME)) return;
  if (typeof HTMLMediaElement === 'undefined') return;

  const proto = HTMLMediaElement.prototype;
  const vol = Object.getOwnPropertyDescriptor(proto, 'volume');
  if (!vol || !vol.get || !vol.set) return;
  const realGet = vol.get;
  const realSet = vol.set;
  const realPlay = proto.play;
  const realPause = proto.pause;
  const probe = document.createElement('audio'); // checks volumes exactly like the real setter, errors included
  if (!(probe instanceof HTMLMediaElement)) return; // not an HTML page (an SVG or XML file)

  const own = new WeakMap(); // element -> the volume the page itself asked for
  const seen = new Set(); // WeakRefs to every media element met so far
  let level = 1; // this site's level, set in the Sound Board widget
  let gain = 1; // the fade: 1 = untouched, 0 = silent; applied as gain², which sounds even
  let timer = 0;
  let mode = 'free'; // free | fading (on its way down, then paused) | paused (by Sound Board)
  let ours = []; // WeakRefs to the elements Sound Board paused
  let viaSession = false; // paused through the page's own media-session "pause" (so its player stays in step)
  let oursUntil = 0; // play events before this moment come from our own "play"
  const actions = new Map(); // the page's own media-session play / pause handlers

  const clamp = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
  const factor = () => clamp(level) * gain * gain;

  function track(el) {
    if (own.has(el)) return;
    own.set(el, realGet.call(el));
    seen.add(new WeakRef(el));
  }

  function apply(el) {
    track(el);
    const want = clamp(own.get(el) * factor());
    if (Math.abs(realGet.call(el) - want) > 0.0005) {
      try {
        realSet.call(el, want);
      } catch (e) {}
    }
  }

  function all() {
    const list = new Set();
    for (const ref of seen) {
      const el = ref.deref();
      if (el) list.add(el);
      else seen.delete(ref);
    }
    for (const el of document.querySelectorAll('video, audio')) list.add(el);
    return list;
  }

  const applyAll = () => {
    for (const el of all()) apply(el);
  };

  // making sound right now (as far as the page can tell)
  const sounding = (el) => !el.paused && !el.ended && !el.muted && (own.has(el) ? own.get(el) : realGet.call(el)) > 0;

  // ---- the page sees its own volume -------------------------------------------------------------
  try {
    Object.defineProperty(proto, 'volume', {
      configurable: true,
      enumerable: vol.enumerable,
      get() {
        return own.has(this) ? own.get(this) : realGet.call(this);
      },
      set(v) {
        realSet.call(probe, v); // throws for NaN or out of range, just like the real one
        const n = realGet.call(probe);
        track(this);
        const before = own.get(this);
        const realBefore = realGet.call(this);
        own.set(this, n);
        apply(this);
        // held silent, the real volume didn't move, so the browser won't tell the page its own change happened
        if (n !== before && realGet.call(this) === realBefore) {
          const el = this;
          setTimeout(() => el.dispatchEvent(new Event('volumechange')), 0);
        }
      },
    });
  } catch (e) {
    return; // a page that locked its media elements down: the connector mutes it instead
  }

  // set the level before anything plays, so a quiet site never starts loud
  proto.play = function play() {
    try {
      apply(this);
      if (mode === 'paused' && performance.now() > oursUntil) letGo();
    } catch (e) {}
    return realPlay.apply(this, arguments);
  };

  const onMedia = (e) => {
    const el = e.target;
    if (!(el instanceof HTMLMediaElement)) return;
    apply(el);
    // someone pressed play on something we paused (the site's button, the media keys): it is theirs now
    if (e.type === 'play' && mode === 'paused' && performance.now() > oursUntil) letGo();
  };
  document.addEventListener('loadstart', onMedia, true);
  document.addEventListener('play', onMedia, true);

  try {
    if (typeof MediaSession !== 'undefined') {
      const realSetAction = MediaSession.prototype.setActionHandler;
      MediaSession.prototype.setActionHandler = function setActionHandler(action, handler) {
        const result = realSetAction.call(this, action, handler);
        if (action === 'play' || action === 'pause') {
          if (typeof handler === 'function') actions.set(action, handler);
          else actions.delete(action);
        }
        return result;
      };
    }
  } catch (e) {}

  // ---- fades ------------------------------------------------------------------------------------
  // A time is how long a whole fade takes, so turning back halfway takes half as long. Returns the wait.
  function fadeTo(target, ms) {
    clearInterval(timer);
    timer = 0;
    const from = gain;
    const span = Math.max(0, Number(ms) || 0) * Math.abs(target - from);
    const t0 = performance.now();
    const tick = () => {
      const k = span > 0 ? Math.min(1, (performance.now() - t0) / span) : 1;
      gain = from + (target - from) * k;
      applyAll();
      if (k >= 1) {
        clearInterval(timer);
        timer = 0;
      }
    };
    tick();
    if (gain !== target) timer = setInterval(tick, 20);
    return span;
  }

  // ---- pause and play ---------------------------------------------------------------------------
  function pauseNow() {
    const playing = [...all()].filter(sounding);
    viaSession = false;
    const pauseAction = actions.get('pause');
    if (playing.length && pauseAction) {
      try {
        pauseAction({ action: 'pause' });
        viaSession = true;
      } catch (e) {}
    }
    for (const el of playing) {
      if (!el.paused) {
        try {
          realPause.call(el);
        } catch (e) {}
      }
      ours.push(new WeakRef(el));
    }
    // nothing left to pause (it stopped by itself on the way down): the connector decides what happens next
    mode = playing.length ? 'paused' : 'free';
    return playing.length;
  }

  function playNow() {
    oursUntil = performance.now() + 2500;
    const els = ours.map((r) => r.deref()).filter(Boolean);
    const playAction = actions.get('play');
    let n = 0;
    if (viaSession && playAction) {
      try {
        playAction({ action: 'play' });
        n++;
      } catch (e) {}
    }
    const kick = () => {
      for (const el of els) {
        if (!el.paused || el.ended) continue;
        try {
          apply(el);
          const p = realPlay.call(el);
          if (p && p.catch) p.catch(() => {});
        } catch (e) {}
      }
    };
    // give the page's own player a moment to start itself; play anything it didn't
    if (viaSession && playAction) setTimeout(kick, 400);
    else kick();
    n += els.length;
    ours = [];
    viaSession = false;
    mode = 'free';
    return n;
  }

  // pressed play by hand while held: back to full volume straight away, and never resumed by us
  function letGo() {
    mode = 'free';
    ours = [];
    viaSession = false;
    fadeTo(1, 0);
  }

  const api = {
    // fade out what is playing; returns how many were playing and how long the fade takes
    hold(ms) {
      const n = [...all()].filter(sounding).length;
      if (n === 0 && mode !== 'fading') return { playing: 0, wait: 0, mode };
      mode = 'fading';
      return { playing: n, wait: fadeTo(0, ms), mode };
    },
    // after the fade: pause whatever is still playing
    pause() {
      if (mode !== 'fading') return { paused: 0, mode };
      return { paused: pauseNow(), mode };
    },
    // play again what we paused (if anything), from silence, and fade it up
    release(ms) {
      let played = 0;
      if (mode === 'paused') {
        fadeTo(0, 0);
        played = playNow();
      } else if (mode === 'fading') {
        mode = 'free';
      }
      return { played, wait: fadeTo(1, ms), mode };
    },
    // a short sound (a chess move) above it: part of the way down, still playing; release brings it back up
    dip(v, ms) {
      const n = Number(v);
      if (mode !== 'free' || !Number.isFinite(n)) return { wait: 0, mode };
      return { wait: fadeTo(clamp(n), ms), mode };
    },
    // the tab is about to be unmuted: start from silence and fade up
    rise(ms) {
      fadeTo(0, 0);
      return { wait: fadeTo(1, ms), mode };
    },
    // full volume at once, nothing resumed (the tab is muted instead, or we are going away)
    reset() {
      fadeTo(1, 0);
      if (mode === 'fading') mode = 'free';
      return { mode };
    },
    level(v) {
      const n = Number(v);
      if (Number.isFinite(n)) {
        level = clamp(n);
        applyAll();
      }
      return { level, mode };
    },
    state() {
      return { playing: [...all()].filter(sounding).length, mode, gain, level };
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

  // the level for this site arrives from the connector's own content script as the page starts
  document.addEventListener('soundboard-level', (e) => api.level(e.detail), true);
})();
