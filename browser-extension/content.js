// Sound Board Connector: hands the page side (page.js) the level set for this site in the widget, as the page
// starts, so a site turned down in Sound Board never starts out loud, and then the tab's own volume if its row was
// given one (so a reload keeps it). Runs in the connector's own world, in every
// page, once the person has given the connector site access (background.js registers it then).
(() => {
  // the site is the tab's own address, also inside frames (a video embedded from another site plays at its host's level)
  const anc = location.ancestorOrigins;
  const top = anc && anc.length ? anc[anc.length - 1] : location.href;
  let host = null;
  try {
    const u = new URL(top);
    if (u.protocol === 'file:') host = 'local-file';
    else if (u.protocol === 'http:' || u.protocol === 'https:') {
      host = u.hostname.toLowerCase();
      for (const p of ['www.', 'm.', 'mobile.']) {
        if (host.startsWith(p) && host.length > p.length + 3) {
          host = host.slice(p.length);
          break;
        }
      }
    }
  } catch (e) {}
  if (!host) return;
  const B = globalThis.browser || chrome;
  const give = (v) => document.dispatchEvent(new CustomEvent('soundboard-level', { detail: v }));
  let own = false; // this tab was given a volume of its own, which wins over the site's
  B.storage.local
    .get('levels')
    .then((s) => {
      const v = s && s.levels ? s.levels[host] : undefined;
      if (!own && typeof v === 'number' && v >= 0 && v < 1) give(v);
    })
    .catch(() => {});
  B.runtime
    .sendMessage({ type: 'tabLevel' })
    .then((r) => {
      if (r && typeof r.level === 'number' && r.level >= 0 && r.level <= 1) {
        own = true;
        give(r.level);
      }
    })
    .catch(() => {});
})();
