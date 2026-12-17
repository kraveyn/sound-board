// Pairing with the Sound Board app, and proving it on every connection. The app side is host/src/Pairing.cs; the
// steps are described there. The key this connector gets is kept in its own IndexedDB as a key that can't be
// exported, out of reach of the scripts it puts into web pages (those can read chrome.storage.local).
//
// Loaded by background.js (importScripts in Chrome, listed first in the Firefox manifest) and by tests in Node.

(function () {
  const enc = new TextEncoder();
  const subtle = globalThis.crypto.subtle;
  const ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';   // Crockford base32: no I, L, O, U

  function hex(bytes) {
    return Array.from(new Uint8Array(bytes), (b) => b.toString(16).padStart(2, '0')).join('');
  }

  // exactly 2 x count lower-case hex digits, as bytes; else null
  function unhex(s, count) {
    if (typeof s !== 'string' || s.length !== count * 2 || !/^[0-9a-f]*$/.test(s)) return null;
    const out = new Uint8Array(count);
    for (let i = 0; i < count; i++) out[i] = parseInt(s.slice(2 * i, 2 * i + 2), 16);
    return out;
  }

  const isHex = (s, count) => unhex(s, count) !== null;
  const randomHex = (count) => hex(globalThis.crypto.getRandomValues(new Uint8Array(count)));

  // The code from the widget: 26 characters, any case, spaces and dashes ignored, O read as 0 and I or L as 1.
  function parseCode(text) {
    const s = String(text || '').toUpperCase().replace(/[\s-]/g, '').replace(/O/g, '0').replace(/[IL]/g, '1');
    if (s.length !== 26) return null;
    const out = [];
    let value = 0, bits = 0;
    for (const ch of s) {
      const d = ALPHABET.indexOf(ch);
      if (d < 0) return null;
      value = (value << 5) | d;
      bits += 5;
      if (bits >= 8) { out.push((value >> (bits - 8)) & 255); bits -= 8; value &= (1 << bits) - 1; }
    }
    if (value !== 0 || out.length !== 16) return null;    // the last two bits are padding
    return new Uint8Array(out);
  }

  const macText = (label, port, clientId, nonceS, nonceC) => `${label}|${port}|${clientId}|${nonceS}|${nonceC}`;

  function hmacKey(raw) {
    return subtle.importKey('raw', raw, { name: 'HMAC', hash: 'SHA-256' }, false, ['sign', 'verify']);
  }

  async function mac(key, label, port, clientId, nonceS, nonceC) {
    return hex(await subtle.sign('HMAC', key, enc.encode(macText(label, port, clientId, nonceS, nonceC))));
  }

  async function verify(key, macHex, label, port, clientId, nonceS, nonceC) {
    const sig = unhex(macHex, 32);
    if (!sig) return false;
    return subtle.verify('HMAC', key, sig, enc.encode(macText(label, port, clientId, nonceS, nonceC)));
  }

  // K = HKDF-SHA256(P, nonceS + nonceC, "SoundBoard pair|" + clientId), straight into an HMAC key nobody can export
  async function deriveKey(code, nonceS, nonceC, clientId, extractable = false) {
    const base = await subtle.importKey('raw', code, 'HKDF', false, ['deriveKey']);
    const salt = new Uint8Array(64);
    salt.set(unhex(nonceS, 32), 0);
    salt.set(unhex(nonceC, 32), 32);
    return subtle.deriveKey(
      { name: 'HKDF', hash: 'SHA-256', salt, info: enc.encode(`SoundBoard pair|${clientId}`) },
      base,
      { name: 'HMAC', hash: 'SHA-256', length: 256 },
      extractable,                                         // true only in tests
      ['sign', 'verify'],
    );
  }

  // What of a tab's address the app gets: scheme://host/ and, for a few sites, one word saying what kind of page it is.
  // The same rules are in host/src/Pairing.cs (PageAddress).
  const RULES = [
    [['youtube.com'], 'shorts', 'first'], [['youtube.com'], 'live', 'first'], [['youtube.com'], 'live', 'last'],
    [['youtube.com'], 'watch', 'first'], [['youtube.com'], 'embed', 'first'],
    [['instagram.com'], 'reel', 'first'], [['instagram.com'], 'reels', 'first'], [['instagram.com'], 'stories', 'first'],
    [['instagram.com'], 'direct', 'first'], [['instagram.com'], 'live', 'any'],
    [['facebook.com'], 'reel', 'first'], [['facebook.com'], 'reels', 'first'], [['facebook.com'], 'stories', 'first'],
    [['facebook.com'], 'watch', 'first'], [['facebook.com'], 'videos', 'any'],
    [['x.com', 'twitter.com'], 'status', 'any'],
    [['spotify.com'], 'episode', 'first'],
  ];

  function trimUrl(url) {
    let u;
    try { u = new URL(url); } catch (e) { return ''; }
    const scheme = u.protocol.replace(/:$/, '').toLowerCase();
    if (scheme === 'file') return 'file:///';
    const host = u.hostname.toLowerCase();
    if (!host) return '';
    const origin = `${scheme}://${host}/`;
    if (scheme !== 'http' && scheme !== 'https') return origin;
    const segs = u.pathname.toLowerCase().split('/').filter(Boolean);
    for (const [sites, word, where] of RULES) {
      if (!sites.some((s) => host === s || host.endsWith('.' + s))) continue;
      const hit = segs.length > 0 && (where === 'first' ? segs[0] === word : where === 'last' ? segs[segs.length - 1] === word : segs.includes(word));
      if (hit) return `${origin}${word}/`;
    }
    return origin;
  }

  // ---- the key, in the connector's own IndexedDB ----
  const DB = 'soundboard-pairing', STORE = 'pairing', SELF = 'self';

  function openDb() {
    return new Promise((resolve, reject) => {
      const req = indexedDB.open(DB, 1);
      req.onupgradeneeded = () => req.result.createObjectStore(STORE);
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => reject(req.error);
    });
  }

  async function withStore(mode, fn) {
    const db = await openDb();
    try {
      return await new Promise((resolve, reject) => {
        const tx = db.transaction(STORE, mode);
        const req = fn(tx.objectStore(STORE));
        tx.oncomplete = () => resolve(req && req.result);
        tx.onerror = () => reject(tx.error);
        tx.onabort = () => reject(tx.error);
      });
    } finally {
      db.close();
    }
  }

  // { clientId, key (CryptoKey), pairedAt } or null
  async function load() {
    const r = await withStore('readonly', (s) => s.get(SELF));
    return r && isHex(r.clientId, 16) && r.key && r.key.type === 'secret' ? r : null;
  }

  const save = (rec) => withStore('readwrite', (s) => s.put(rec, SELF));
  const clear = () => withStore('readwrite', (s) => s.delete(SELF));

  globalThis.SoundBoardPairing = {
    hex, unhex, isHex, randomHex, parseCode, macText, hmacKey, mac, verify, deriveKey, trimUrl, load, save, clear,
    LABELS: { PAIR_S2C: 'PAIR-S2C', PAIR_C2S: 'PAIR-C2S', AUTH_C2S: 'AUTH-C2S', AUTH_S2C: 'AUTH-S2C' },
  };
})();
