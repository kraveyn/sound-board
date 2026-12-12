// Asks the browser for site access, once, with the browser's own question. Browsers only show that question
// during a click, so the request has to be the very first thing the click does.
const B = globalThis.browser || globalThis.chrome;
const ALL_SITES = { origins: ['<all_urls>'] };

function show(state) {
  document.body.dataset.state = state;
}

function ask() {
  B.permissions.request(ALL_SITES).then(
    (ok) => {
      show(ok ? 'done' : 'denied');
      if (ok) setTimeout(() => window.close(), 4000);
    },
    () => show('denied'),
  );
}

document.getElementById('allow').addEventListener('click', ask);
document.getElementById('again').addEventListener('click', ask);
document.getElementById('close').addEventListener('click', () => window.close());

B.permissions.contains(ALL_SITES).then((ok) => { if (ok) show('done'); }, () => {});
