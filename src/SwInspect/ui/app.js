// The settings menu (gear at the foot of the sidebar): SwAssistant's own settings, the same ones as the tray icon's
// menu. Show inside SolidWorks, start with Windows, the daily update check, the log folder, report a problem.
import { $, api, esc, on, toast } from './api.js';
import { addSource } from './cmd.js';

let pop = null, state = null, busy = null;

export function initApp() {
  // A downloaded update: "Restart to update" at the foot of the sidebar (like s12studio's status bar).
  on('status', s => {
    const chip = $('#chip-update');
    const v = s && !s.offline ? s.update : null;
    chip.hidden = !v;
    if (v) chip.title = `SwAssistant ${v} is downloaded. Click to restart SwAssistant and install it.`;
  });
  $('#chip-update').onclick = restartToUpdate;
  const btn = $('#app-settings');
  btn.onclick = () => (pop && !pop.hidden ? close() : open());
  btn.setAttribute('aria-haspopup', 'dialog');
  btn.setAttribute('aria-expanded', 'false');
  addSource(() => [
    { group: 'App', label: 'Settings', hint: 'SolidWorks task pane, start with Windows, updates', icon: 'gear', run: open },
    { group: 'App', label: 'Report a problem', icon: 'chat', run: () => window.open(state?.issueUrl || 'https://github.com/bigPowder1/swassistant/issues', '_blank') },
    { group: 'App', label: 'Open the log folder', icon: 'import', run: openLogs },
  ]);
}

async function open() {
  if (!pop) {
    pop = document.createElement('div');
    pop.id = 'app-pop';
    pop.className = 'app-pop float';
    pop.setAttribute('role', 'dialog');
    pop.setAttribute('aria-label', 'SwAssistant settings');
    pop.hidden = true;
    document.body.appendChild(pop);
    document.addEventListener('pointerdown', e => { if (!pop.hidden && !pop.contains(e.target) && !$('#app-settings').contains(e.target)) close(); }, true);
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && !pop.hidden) { e.stopPropagation(); close(true); } }, true);
    addEventListener('resize', () => { if (!pop.hidden) place(); });
  }
  pop.hidden = false;
  $('#app-settings').setAttribute('aria-expanded', 'true');
  if (!state) { pop.innerHTML = '<p class="hint">Loading settings…</p>'; place(); }
  else fill();
  try { state = await api('/api/app'); } catch (e) { pop.innerHTML = `<p class="hint">Couldn't read the settings: ${esc(e.message)}</p>`; return; }
  fill();
  pop.querySelector('[role=switch]:not([disabled])')?.focus({ preventScroll: true });
}

function close(refocus = false) {
  if (!pop) return;
  pop.hidden = true;
  $('#app-settings').setAttribute('aria-expanded', 'false');
  if (refocus) $('#app-settings').focus();
}

function place() {
  const r = $('#app-settings').getBoundingClientRect();
  const w = Math.min(340, innerWidth - 16);
  pop.style.width = `${w}px`;
  pop.style.left = `${Math.max(8, Math.min(r.left, innerWidth - w - 8))}px`;
  const h = pop.offsetHeight;
  if (r.top - h - 8 > 0) { pop.style.top = ''; pop.style.bottom = `${innerHeight - r.top + 6}px`; }
  else { pop.style.bottom = ''; pop.style.top = `${r.bottom + 6}px`; }
}

const row = (key, on, label, sub, disabled = false) => `
  <button type="button" class="app-switch" role="switch" data-key="${key}" aria-checked="${on}" ${disabled ? 'disabled' : ''}>
    <span class="app-switch__text"><b>${esc(label)}</b><span>${esc(sub)}</span></span><i class="switch" aria-hidden="true"></i>
  </button>`;

function fill() {
  const s = state;
  const addinSub = busy === 'addin' ? 'Waiting for Windows. Accept its admin prompt to continue.'
    : !s.addin.available ? 'Comes with the installed SwAssistant.'
    : !s.addin.webView2 && !s.addin.on ? 'Needs the Microsoft Edge WebView2 Runtime first.'
    : s.addin.on ? 'A SwAssistant tab in SolidWorks’ task pane. Restart SolidWorks after turning it off.'
    : 'A SwAssistant tab in SolidWorks’ task pane. Windows asks for admin rights the first time; restart SolidWorks to see it.';
  pop.innerHTML = `
    <div class="app-pop__head"><b>SwAssistant</b><span class="mono">${esc(s.version)}</span></div>
    <div class="app-pop__rows">
      ${row('addin', s.addin.on, 'Show inside SolidWorks', addinSub, !s.addin.available || !!busy)}
      ${s.installed ? row('startup', s.startWithWindows, 'Start with Windows', 'Waits quietly in the notification area, ready when you open SolidWorks.', !!busy) : ''}
      ${row('updates', s.checkUpdates, 'Check for updates', s.autoUpdate ? 'Once a day, SwAssistant looks for a new version on GitHub and downloads it, ready when you restart. Nothing about you or your models is sent.' : 'Once a day, SwAssistant asks GitHub for a newer version. Nothing about you or your models is sent.', !!busy)}
    </div>
    <p class="app-pop__update hint" aria-live="polite">${s.update
      ? `SwAssistant ${esc(s.update.version)} is downloaded.${s.update.waitingFor ? ` It installs once ${esc(s.update.waitingFor)} is closed.` : ''} <button type="button" class="link" data-act="restart">Restart to update</button>`
      : '<button type="button" class="link" data-act="check">Check for a new version now</button>'}</p>
    <div class="app-pop__foot">
      <a class="link" href="${esc(s.issueUrl)}" target="_blank" rel="noopener">Report a problem</a>
      <button type="button" class="link" data-act="logs">Open the log folder</button>
    </div>`;
  pop.querySelectorAll('[role=switch]').forEach(b => b.onclick = () => flip(b.dataset.key, b.getAttribute('aria-checked') !== 'true'));
  pop.querySelector('[data-act=logs]').onclick = openLogs;
  pop.querySelector('[data-act=check]')?.addEventListener('click', checkNow);
  pop.querySelector('[data-act=restart]')?.addEventListener('click', restartToUpdate);
  place();
}

async function flip(key, on) {
  busy = key;
  fill();
  try {
    state = await api('/api/app', { setting: key, on });
    if (key === 'addin') toast(on ? 'SwAssistant will be in SolidWorks’ task pane the next time SolidWorks starts.' : 'SwAssistant won’t load in SolidWorks any more. Restart SolidWorks to close its tab.', 'ok');
  } catch (e) {
    toast(e.message, 'error');
  } finally {
    busy = null;
    if (pop && !pop.hidden) { fill(); pop.querySelector(`[data-key=${key}]`)?.focus({ preventScroll: true }); }
  }
}

async function checkNow() {
  const p = pop.querySelector('.app-pop__update');
  try {
    p.textContent = 'Checking GitHub and downloading anything new…';
    const r = await api('/api/app/update', {});
    if (r.ready) { state = await api('/api/app'); fill(); return; }
    p.innerHTML = r.newer
      ? `SwAssistant ${esc(r.newer)} is out. <a class="link" href="${esc(r.url)}" target="_blank" rel="noopener">Download it</a>`
      : `You have the newest version.`;
  } catch (e) {
    p.textContent = `Couldn't reach GitHub: ${e.message}`;
  }
  place();
}

// Restart to update: SwAssistant's notification-area app installs the update and opens SwAssistant again. If
// SolidWorks (or Claude) has its files open, it waits for them to close; it never closes them.
async function restartToUpdate() {
  try {
    const r = await api('/api/app/restart-to-update', {});
    if (r.waitingFor) toast(`Close ${r.waitingFor} to finish updating. Save your work first: SwAssistant updates as soon as it's closed, and never closes it for you.`, 'ok');
    else toast('Restarting SwAssistant to update…', 'ok');
    close();
  } catch (e) {
    toast(e.message, 'error');
  }
}

async function openLogs() {
  try { await api('/api/app/logs', {}); } catch (e) { toast(`Couldn't open the log folder: ${e.message}`, 'error'); }
}
