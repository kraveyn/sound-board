// The pairing page: takes the one-time code Sound Board shows and hands it to the connector's background, which
// pairs (background.js, pairWith). The code never leaves this browser; only proofs made with it do.
const B = globalThis.browser || globalThis.chrome;
const ALL_SITES = { origins: ['<all_urls>'] };

const $ = (id) => document.getElementById(id);

const ERRORS = {
  format: "That isn't a whole code: it has 26 letters and numbers.",
  code: 'That code didn’t work. A code lasts one minute and works once: choose Pair browser in Sound Board again and paste the new one.',
  noapp: 'Sound Board isn’t running. Start it, choose Pair browser, and paste the code here.',
  storage: 'This browser wouldn’t let the connector keep its key, so pairing can’t finish here.',
  failed: 'Something went wrong. Try again with a new code.',
};

function showForm(again) {
  $('form-eyebrow').textContent = again ? 'Action needed' : 'Needed once';
  $('form-title').textContent = again ? 'Pair again' : 'Pair with Sound Board';
  $('form-text').textContent = again
    ? 'Sound Board doesn’t know this browser any more. In Sound Board, choose Pair browser and paste the new code here.'
    : 'In Sound Board, choose Pair browser. It shows a code for one minute: paste it here.';
  document.body.dataset.state = 'form';
  $('code').focus();
}

async function showStatus() {
  let st = null;
  try { st = await B.runtime.sendMessage({ type: 'status' }); } catch (e) {}
  if (!st || !st.paired) { showForm(false); return; }
  if (st.rejected && !st.connected) { showForm(true); return; }
  const link = $('link');
  link.className = 'badge ' + (st.connected ? 'on' : 'off');
  link.textContent = st.connected ? 'Connected' : 'Waiting for Sound Board';
  $('paired-text').textContent = st.connected
    ? 'Sound Board can see this browser’s tabs that make sound.'
    : 'The connector connects by itself whenever Sound Board is running.';
  $('paired').classList.toggle('needs-access', !st.access);
  document.body.dataset.state = 'paired';
}

$('pair-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const button = $('pair');
  $('error').textContent = '';
  button.disabled = true;
  button.textContent = 'Pairing…';
  let r = null;
  try { r = await B.runtime.sendMessage({ type: 'pair', code: $('code').value }); } catch (e) {}
  button.disabled = false;
  button.textContent = 'Pair';
  if (r && r.ok) {
    $('code').value = '';
    setTimeout(showStatus, 400);        // gives the new key a moment to connect
    return;
  }
  $('error').textContent = ERRORS[(r && r.error) || 'failed'] || ERRORS.failed;
});

// Browsers only ask about site access during a click, so the request is the very first thing the click does.
$('allow').addEventListener('click', () => {
  B.permissions.request(ALL_SITES).then(() => showStatus(), () => showStatus());
});
$('again').addEventListener('click', () => showForm(false));
$('close').addEventListener('click', () => window.close());

// The page stays true while it is open: Sound Board may start, stop or forget this browser meanwhile. A form the
// person is using is left alone.
setInterval(() => { if (!document.hidden && document.body.dataset.state === 'paired') showStatus(); }, 3000);
document.addEventListener('visibilitychange', () => {
  if (!document.hidden && document.body.dataset.state !== 'form') showStatus();
});

showStatus();
