// The status rows at the foot of the sidebar (SolidWorks, the AI, what the AI can see), the SolidWorks connection
// card, and the "what the AI can see" search window, which doubles as the parameter picker for the parameter sheet
// (dimensions, global variables, or a blank parameter).
import { $, api, esc, fmt, icon, on } from './api.js';
import { openConnect } from './connect.js';

let picker = null;      // when set, rows get an "Add" button that calls it
let scan = null, globals = [];
// Which list the window shows: 'dims' or 'globals'. Until the user picks one, a model with global variables opens
// on them (they drive it); after that the choice is kept between openings.
let kind = null;
let shown = 'dims';   // the list on screen now
let onSheet = { dims: new Map(), globals: new Map() };   // picker: what the parameter sheet already links (lower-case ref -> row key)
let last = null;        // the latest status
const jobs = new Map(); // long jobs under way in SolidWorks (apply, undo): task -> title
// Busy only shows once it has lasted a second: a quick read between two polls isn't worth a flicker.
let busySince = 0, busyShown = false, busyTimer = null;

export function initStatus() {
  on('status', s => { last = s; render(s); if (pop && !pop.hidden) fillPop(); });
  on('event', ev => {
    if (ev.Kind !== 'progress') return;
    if (ev.Data.done) jobs.delete(ev.Data.task); else jobs.set(ev.Data.task, ev.Data.title);
  });
  // A long job (apply, undo) is known the moment it starts, so it can show after a second without waiting for a poll.
  on('event', ev => {
    if (ev.Kind !== 'progress' || ev.Data.done || busyTimer) return;
    busyTimer = setTimeout(() => { busyTimer = null; if (jobs.size && last && !last.offline) { if (!busySince) busySince = Date.now() - 1000; render(last); if (pop && !pop.hidden) fillPop(); } }, 1000);
  });
  $('#chip-sw').onclick = toggleSwPop;
  $('#chip-sw').setAttribute('aria-haspopup', 'dialog');
  $('#chip-sw').setAttribute('aria-expanded', 'false');
  $('#chip-sees').onclick = () => openSees();
  $('#chip-ai').onclick = () => openConnect();
  $('#sees-close').onclick = () => $('#sees-dialog').close();
  $('#sees-dialog').addEventListener('click', e => { if (e.target === $('#sees-dialog')) $('#sees-dialog').close(); });
  $('#sees-search').oninput = () => list();
  $('#sees-blank').onclick = () => { const pick = picker; $('#sees-dialog').close(); pick?.(null); };
  $('#sees-seg').querySelectorAll('button').forEach(b => b.onclick = () => setKind(b.dataset.kind));
  $('#sees-rescan').onclick = async () => {
    $('#sees-summary').textContent = 'Reading the model';
    try { await api('/api/scan', {}); scan = null; await openSees({ pick: picker }); } catch (e) { $('#sees-summary').textContent = e.message; }
  };
  addEventListener('resize', () => { if (last && !last.offline) fitSees(last); placeThumb(false); if (pop && !pop.hidden) placePop(); });
}

function chip(el, state, text, title) {
  el.classList.remove('ok', 'warn', 'off', 'busy');
  if (state) el.classList.add(state);
  el.querySelector('span').textContent = text;
  if (title) el.title = title;
}

// What SolidWorks is busy with, in words. The server only says "busy"; the reason comes from what is under way.
function busyWhat(s) {
  if (s.busyReason) return s.busyReason;
  if (s.scanning) return 'reading the model';
  const task = [...jobs.keys()].pop();
  if (task) return task.startsWith('undo:') ? 'undoing a change' : task.startsWith('apply:') ? 'applying a change' : 'working on a request';
  const loading = $('#loading');
  if (loading && !loading.classList.contains('hidden') && /^Reading /.test($('#loading-text')?.textContent || '')) return 'reading the model';
  return 'working on a request';
}

// Busy as shown: SolidWorks (or a job under way) has been busy for at least a second.
function busyNow(s) {
  const raw = !!s.busy || jobs.size > 0;
  if (!raw) busySince = 0;
  else if (!busySince) busySince = Date.now();
  busyShown = raw && Date.now() - busySince >= 1000;
  return busyShown;
}

function render(s) {
  if (s.offline) {
    chip($('#chip-sw'), 'off', 'SwAssistant · stopped', 'SwAssistant isn\'t running. Start it again, then reload this page.');
    return;
  }
  const sw = s.solidworks;
  const busy = busyNow(s);
  if (!sw.connected) chip($('#chip-sw'), 'off', 'SolidWorks · not running', sw.message || 'Start SolidWorks and open a part or assembly.');
  else if (!s.model) chip($('#chip-sw'), 'warn', 'SolidWorks · nothing open', `Connected to SolidWorks ${short(sw.version)}. Open a part or assembly.`);
  // Busy is normal (often this page reading the model): a grey pulsing dot and what it's doing, not a warning.
  else if (busy) {
    const what = busyWhat(s);
    chip($('#chip-sw'), 'busy', '', `SolidWorks is ${what}. Click for details.`);
    fit($('#chip-sw span'), [`SolidWorks · ${what}`, `SolidWorks · ${what.split(' ')[0]}`]);
  }
  else chip($('#chip-sw'), 'ok', 'SolidWorks · connected', 'Connected to SolidWorks. Click for details.');

  // Each AI state is a word as well as a dot; the details are in the tooltip.
  const ai = s.ai;
  const claudeModel = (ai.claudeApp?.model || 'opus').replace(/^./, c => c.toUpperCase());
  if (ai.route === 'chatgpt' && ai.chatgpt?.signedIn) chip($('#chip-ai'), 'ok', 'ChatGPT · ready', `Chatting here with ${ai.chatgpt.Model || 'ChatGPT'}, signed in as ${ai.chatgpt.Name || ai.chatgpt.Email}. Click to change.`);
  else if (ai.route === 'chatgpt') chip($('#chip-ai'), 'warn', 'ChatGPT · sign in needed', 'Click to sign in to ChatGPT.');
  else if (ai.route === 'claude-app' && ai.claudeApp?.LoggedIn) chip($('#chip-ai'), 'ok', `Claude ${claudeModel} · ready`, `Chatting here through Claude Code (${ai.claudeApp.Where}), signed in as ${ai.claudeApp.Account || 'you'}. Click to change.`);
  else if (ai.route === 'claude-app' && !ai.claudeApp?.checking) chip($('#chip-ai'), 'warn', 'Claude · sign in needed', 'Claude Code on this PC isn\'t signed in. Click for help.');
  else if (ai.route === 'claude-app') chip($('#chip-ai'), '', 'Claude · checking', 'Looking for Claude Code on this PC.');
  else if (ai.route === 'claude' && ai.claude.connected) chip($('#chip-ai'), 'ok', 'Claude · connected', ai.claude.lastAction ? `Claude Desktop or Claude Code is attached. It last used SolidWorks ${ago(ai.claude.lastAction)}.` : 'Claude Desktop or Claude Code is attached and can see the model.');
  else if (ai.route === 'claude') chip($('#chip-ai'), 'warn', 'Claude · waiting', 'Set up for Claude. Open Claude Desktop or Claude Code and ask it about the model.');
  else chip($('#chip-ai'), 'off', 'Connect your AI', 'Choose ChatGPT or Claude.');

  // What the AI can see: the numbers that matter in the row, the rest in the tooltip.
  const sees = $('#chip-sees');
  const c = s.scan?.counts;
  fitSees(s);
  const unloaded = c?.unloaded;
  sees.classList.toggle('warn', !!unloaded);
  if (unloaded) sees.title = unloadedHelp(unloaded);
  else if (s.scanError) sees.title = s.scanError;
  else if (c && !s.scanning) {
    const bits = [plural(c.drivingDimensions, 'driving dimension')];
    if (c.globals) bits.push(plural(c.globals, 'global variable'));
    if (c.configurations > 1) bits.push(plural(c.configurations, 'configuration'));
    if (s.scan.Type === 'assembly') bits.push(plural(c.components, 'component'), plural(c.mates, 'mate'));
    if (s.sheet?.rows) bits.push(`${plural(s.sheet.rows, 'parameter')} on the sheet`);
    sees.title = `The AI can read ${list2(bits)}. Click to search them.`;
  } else sees.title = 'Exactly what the AI can read from the open model';
  sees.classList.toggle('stale', !!(s.scan && s.model && s.scan.Title !== s.model.title));
}

// The longest wording that fits the row: "AI sees 37 dimensions · 36 globals", then shorter ones.
function fitSees(s) {
  const span = $('#chip-sees span');
  const c = s.scan?.counts;
  let words;
  if (s.scanning) words = ['Reading the model'];
  else if (s.scanError || !c) words = ['AI sees nothing yet'];
  // Keep the subject ("AI sees") as long as anything fits with it; shorten the nouns first.
  else if (c.globals) words = [
    `AI sees ${plural(c.drivingDimensions, 'dimension')} · ${plural(c.globals, 'global')}`,
    `AI sees ${plural(c.drivingDimensions, 'dim')} · ${plural(c.globals, 'global')}`,
    `${plural(c.drivingDimensions, 'dim')} · ${plural(c.globals, 'global')}`,
  ];
  else words = [`AI sees ${plural(c.drivingDimensions, 'dimension')}`, `AI sees ${plural(c.drivingDimensions, 'dim')}`];   // the driving ones; "driving" doesn't fit the row
  fit(span, words);
}

function fit(span, words) {
  const visible = span.parentElement.offsetParent !== null && span.parentElement.clientWidth > 0;   // hidden in the narrow top bar
  for (const w of words) {
    if (span.textContent !== w) span.textContent = w;
    if (!visible || span.scrollWidth <= span.clientWidth) return;
  }
}

const plural = (n, one, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;
const list2 = a => a.length < 2 ? a.join('') : `${a.slice(0, -1).join(', ')} and ${a[a.length - 1]}`;

// Suppressed components (or an assembly opened graphics-only) have no part data, so their dimensions are invisible.
const unloadedHelp = n => `${n} component${n > 1 ? 's are' : ' is'} suppressed or not loaded, so the AI can't read ${n > 1 ? 'their' : 'its'} dimensions. ` +
  'In SolidWorks, select them in the FeatureManager tree and choose Unsuppress / Set to Resolved (or reopen the assembly in Resolved mode), then press Rescan.';

const short = v => (v || '').split('.').slice(0, 2).join('.');
// SolidWorks revision 34 is the 2026 release.
const release = v => { const major = parseInt(v, 10); return major > 20 ? `SolidWorks ${1992 + major}` : 'SolidWorks'; };
function ago(t) {
  if (!t) return 'never';
  const s = (Date.now() - new Date(t)) / 1000;
  return s < 60 ? 'just now' : s < 3600 ? `${Math.round(s / 60)} min ago` : `${Math.round(s / 3600)} h ago`;
}

// --- The SolidWorks connection card (click on the SolidWorks row) ------------------------------------

let pop = null;

function toggleSwPop() {
  if (pop && !pop.hidden) return closePop();
  if (!pop) {
    pop = document.createElement('div');
    pop.id = 'sw-pop';
    pop.className = 'sw-pop float';
    pop.setAttribute('role', 'dialog');
    pop.setAttribute('aria-label', 'SolidWorks connection');
    pop.hidden = true;
    document.body.appendChild(pop);
    // Capture: the 3D view keeps its own pointer events to itself.
    document.addEventListener('pointerdown', e => { if (!pop.hidden && !pop.contains(e.target) && !$('#chip-sw').contains(e.target)) closePop(); }, true);
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && !pop.hidden) { e.stopPropagation(); closePop(true); } }, true);
  }
  fillPop();
  pop.hidden = false;
  placePop();
  $('#chip-sw').setAttribute('aria-expanded', 'true');
}

function closePop(refocus = false) {
  if (!pop) return;
  pop.hidden = true;
  $('#chip-sw').setAttribute('aria-expanded', 'false');
  if (refocus) $('#chip-sw').focus();
}

function fillPop() {
  const s = last;
  let state, word, rows = '';
  if (!s || s.offline) { state = 'off'; word = 'SwAssistant isn\'t running'; rows = '<p class="hint">Start it again, then reload this page.</p>'; }
  else {
    const sw = s.solidworks;
    if (!sw.connected) { state = 'off'; word = 'SolidWorks isn\'t running'; rows = `<p class="hint">${esc(sw.message || 'Start SolidWorks and open a part or assembly.')}</p>`; }
    else {
      const busy = s.model && busyShown;
      state = !s.model ? 'warn' : busy ? 'busy' : 'ok';
      word = !s.model ? 'Connected, nothing open' : busy ? `Connected, ${busyWhat(s)}` : 'Connected';
      rows = `<dl>
        <dt>Version</dt><dd>${esc(release(sw.version))} <span class="mono">${esc(sw.version || '')}</span></dd>
        ${s.model ? `<dt>Open</dt><dd><b>${esc(s.model.title)}</b> <span class="type">${esc(s.model.type || '')}</span>${s.model.path ? `<span class="mono path">${esc(s.model.path)}</span>` : ''}</dd>` : '<dt>Open</dt><dd>Nothing. Open a part or assembly in SolidWorks.</dd>'}
      </dl>`;
    }
  }
  pop.innerHTML = `<div class="sw-pop__state ${state}"><i class="dot"></i><b>${esc(word)}</b></div>${rows}
    ${s && !s.offline && s.model ? '<button type="button" class="link sw-pop__sees">What the AI can see</button>' : ''}`;
  const sees = pop.querySelector('.sw-pop__sees');
  if (sees) sees.onclick = () => { closePop(); openSees(); };
}

// Above the row when there is room (the sidebar foot), else below it (the narrow top bar).
function placePop() {
  const r = $('#chip-sw').getBoundingClientRect();
  const w = Math.min(340, innerWidth - 16);
  pop.style.width = `${w}px`;
  pop.style.left = `${Math.max(8, Math.min(r.left, innerWidth - w - 8))}px`;
  const h = pop.offsetHeight;
  if (r.top - h - 8 > 0) { pop.style.top = ''; pop.style.bottom = `${innerHeight - r.top + 6}px`; }
  else { pop.style.bottom = ''; pop.style.top = `${r.bottom + 6}px`; }
}

// --- What the AI can see / the parameter picker ------------------------------------------------------

// pick(item): picker mode, used by "Add parameter". item is a scan dimension, a global variable
// ({ Id, Name, Feature: 'Global variable', Unit, Value, Source: 'global', Formula? }), or null for a blank parameter.
export async function openSees(opts = {}) {
  picker = opts.pick || null;
  $('#sees-title').textContent = picker ? 'Add a parameter' : 'What the AI can see';
  $('#sees-blank').hidden = !picker;
  $('#sees-dialog').classList.toggle('is-pick', !!picker);
  $('#sees-rescan').hidden = !!picker;
  $('#sees-search').value = opts.query || '';
  if (!$('#sees-dialog').open) $('#sees-dialog').showModal();
  $('#sees-summary').textContent = 'Reading the model';
  // Picker: what the sheet already has gets "On the sheet" instead of Add.
  const rows = picker ? api('/api/sheet').then(r => r?.sheet?.Rows || []).catch(() => []) : Promise.resolve([]);
  try {
    scan = await api('/api/scan');
    globals = globalsOf(scan);
    const c = scan.Counts;
    $('#sees-summary').innerHTML = `<b>${esc(scan.Title)}</b> (${esc(scan.Type)}, ${esc(scan.Units)}): ${plural(c.drivingDimensions, 'driving dimension')} of ${c.dimensions}${c.globals ? `, ${plural(c.globals, 'global variable')}` : ''}, ${plural(c.equations, 'equation')}, ${plural(c.configurations, 'configuration')}` +
      (scan.Type === 'assembly' ? `, ${plural(c.components, 'component')} in ${plural(c.files, 'file')}, ${plural(c.mates, 'mate')}` : '') + (c.properties ? `, ${plural(c.properties, 'custom property', 'custom properties')}` : '') + '.' +
      (c.unloaded ? `<div class="sees-warn">${esc(unloadedHelp(c.unloaded))}</div>` : '');
  } catch (e) {
    $('#sees-summary').textContent = e.message;
    scan = null; globals = [];
  }
  onSheet = { dims: new Map(), globals: new Map() };
  for (const r of await rows) {
    if (r.Source === 'dimension' && r.Ref) onSheet.dims.set(r.Ref.toLowerCase(), r.Key);
    if (r.Source === 'global' && r.Ref) onSheet.globals.set(r.Ref.toLowerCase(), r.Key);
  }
  $('#sees-seg').hidden = !globals.length;
  $('#sees-n-dims').textContent = scan ? scan.Dimensions.filter(d => !d.Driven).length : '';
  $('#sees-n-globals').textContent = globals.length;
  $('#sees-foot-text').textContent = picker
    ? `Pick a ${globals.length ? 'dimension or global variable' : 'dimension'}. You name it and set its bounds next.`
    : 'Dimensions, global variables, equations, configurations, custom properties and mates of the open model and every part in it. Nothing is sent anywhere until your AI asks for it.';
  setKind(globals.length ? kind || 'globals' : 'dims', false);
  $('#sees-search').focus();
}

function setKind(k, animate = true) {
  if (k === 'globals' && !globals.length) k = 'dims';
  shown = k;
  if (animate) kind = k;
  $('#sees-seg').querySelectorAll('button').forEach(b => b.setAttribute('aria-pressed', b.dataset.kind === k));
  $('#sees-dialog').dataset.kind = k;
  $('#sees-search').placeholder = k === 'globals' ? 'Search global variables' : 'Search dimensions by name, feature or part';
  $('#sees-head').innerHTML = k === 'globals'
    ? '<tr><th>Global variable</th><th>Equation</th><th>Drives</th><th class="num">Value</th><th></th></tr>'
    : '<tr><th>Dimension</th><th>Feature</th><th>Part</th><th class="num">Value</th><th></th></tr>';
  placeThumb(animate);
  list();
}

function placeThumb(animate = true) {
  const seg = $('#sees-seg'), on = seg.querySelector('[aria-pressed="true"]'), th = seg.querySelector('.seg__thumb');
  if (!on || !on.offsetWidth) return;
  if (!animate) th.style.transition = 'none';
  th.style.width = `${on.offsetWidth}px`;
  th.style.transform = `translateX(${on.offsetLeft}px)`;
  if (!animate) { th.offsetWidth; th.style.transition = ''; }
}

// Global variables from the equation list, with what each one drives and its unit (taken from a dimension it
// drives, directly or through another global; by name when nothing says).
function globalsOf(sc) {
  const eqs = sc.Equations || [];
  const rhs = e => (e.Text || '').replace(/^\s*"[^"]+"\s*=\s*/, '').trim();
  const refs = e => [...rhs(e).matchAll(/"([^"]+)"/g)].map(m => m[1].toLowerCase());
  const dims = new Map(sc.Dimensions.map(d => [d.Id.toLowerCase(), d]));
  const gl = eqs.filter(e => e.Global && e.Name);
  const users = name => eqs.filter(e => e.Name && refs(e).includes(name.toLowerCase()));
  const unitOf = (name, seen = new Set()) => {
    if (seen.has(name)) return null;
    seen.add(name);
    for (const e of users(name)) {
      const d = !e.Global && dims.get(e.Name.toLowerCase());
      if (d) return d.Unit;
    }
    for (const e of users(name)) if (e.Global) { const u = unitOf(e.Name, seen); if (u) return u; }
    return null;
  };
  return gl.map(e => {
    const u = users(e.Name);
    const driven = u.filter(x => !x.Global).map(x => dims.get(x.Name.toLowerCase())).filter(Boolean);
    const via = u.filter(x => x.Global).map(x => x.Name);
    const formula = /^[-+]?[\d.]+(e[-+]?\d+)?$/i.test(rhs(e)) ? null : rhs(e);
    return {
      Name: e.Name, Value: e.Value, Formula: formula,
      Unit: unitOf(e.Name) || (/angle|deg|sweep|twist|rake|incidence/i.test(e.Name) ? 'deg' : 'mm'),
      Drives: [...new Set(driven.map(d => d.Feature))], Via: via, First: driven[0]?.Id || null,
    };
  });
}

const drivesText = g => {
  const bits = g.Drives.slice(0, 2);
  const more = g.Drives.length - bits.length;
  const t = bits.join(', ') + (more ? ` and ${more} more` : '');
  return t || (g.Via.length ? `Through ${g.Via.slice(0, 2).join(', ')}${g.Via.length > 2 ? ' and more' : ''}` : 'Nothing yet');
};

function list() {
  const body = $('#sees-list');
  if (!scan) { body.innerHTML = ''; return; }
  const words = $('#sees-search').value.toLowerCase().split(/\s+/).filter(Boolean);
  const match = text => words.every(w => text.toLowerCase().includes(w));
  // Zero-value dimensions (reference planes on the origin and the like) rarely matter: they go last.
  const zero = d => typeof d.Value === 'number' && Math.abs(d.Value) < 1e-9;
  const dimRows = scan.Dimensions.filter(d => !d.Driven && match(`${d.Id} ${d.Feature} ${d.FeatureType} ${d.File}`))
    .map((d, i) => [d, i]).sort((a, b) => zero(a[0]) - zero(b[0]) || a[1] - b[1]).map(([d]) => d);
  const globalRows = globals.filter(g => match(`${g.Name} ${g.Formula || ''} ${g.Drives.join(' ')} ${g.Via.join(' ')}`));
  const unit = u => u === 'deg' ? '°' : 'mm';
  // Picker: Add, or "On the sheet" (a link to that row) for what the sheet already has.
  const add = (map, ref) => !picker ? '' : map.has(ref.toLowerCase())
    ? `<button type="button" class="on-sheet" data-row="${esc(map.get(ref.toLowerCase()))}" title="Already a parameter. Show it on the sheet">${icon('check')}On the sheet</button>`
    : '<button type="button" class="btn btn--soft btn--xs add">Add</button>';
  let rows, html;
  if (shown === 'globals' && globals.length) {
    rows = globalRows;
    html = rows.map(g => `<tr data-g="${globals.indexOf(g)}">
      <td><code>${esc(g.Name)}</code>${g.Formula ? '<span class="tag">formula</span>' : ''}</td>
      <td class="dim eq">= ${esc(g.Formula || fmt(g.Value, 4))}</td><td class="dim">${esc(drivesText(g))}</td>
      <td class="num">${fmt(g.Value, 3)} ${unit(g.Unit)}</td><td>${add(onSheet.globals, g.Name)}</td></tr>`).join('');
  } else {
    rows = dimRows.slice(0, 400);
    html = rows.map(d => `<tr data-i="${scan.Dimensions.indexOf(d)}">
      <td><code>${esc(d.Name)}</code>${d.Mate ? '<span class="tag">mate</span>' : ''}${d.Suppressed ? '<span class="tag">suppressed</span>' : ''}</td>
      <td class="dim">${esc(d.Feature)}</td><td class="dim">${esc(d.Component || d.File)}</td>
      <td class="num">${fmt(d.Value, 3)} ${unit(d.Unit)}</td><td>${add(onSheet.dims, d.Id)}</td></tr>`).join('') +
      (dimRows.length > 400 ? `<tr><td colspan="5" class="dim">${dimRows.length - 400} more. Narrow the search to see them.</td></tr>` : '');
  }
  if (!rows.length) {
    const isG = shown === 'globals' && globals.length;
    const other = isG ? dimRows.length : globals.length ? globalRows.length : 0;
    html = `<tr><td colspan="5" class="dim">No ${isG ? 'global variables' : 'dimensions'} match.${other
      ? ` <button type="button" class="link sees-other">${plural(other, isG ? 'dimension' : 'global variable')} ${other === 1 ? 'does' : 'do'}</button>`
      : ` Try ${isG ? 'a name like OverallLength' : 'a feature or part name'}.`}</td></tr>`;
  }
  body.innerHTML = html;
  body.querySelector('.sees-other')?.addEventListener('click', () => setKind(shown === 'globals' ? 'dims' : 'globals'));
  body.querySelectorAll('.on-sheet').forEach(b => b.onclick = () => {
    $('#sees-dialog').close();
    document.dispatchEvent(new CustomEvent('swa:focus-row', { detail: b.dataset.row }));
  });
  body.querySelectorAll('tr[data-i]').forEach(tr => {
    const d = scan.Dimensions[+tr.dataset.i];
    tr.onmouseenter = () => api('/api/highlight', { id: d.Id }).catch(() => { });
    const b = tr.querySelector('.add');
    if (b) b.onclick = () => { const pick = picker; $('#sees-dialog').close(); pick(d); };
  });
  body.querySelectorAll('tr[data-g]').forEach(tr => {
    const g = globals[+tr.dataset.g];
    if (g.First) tr.onmouseenter = () => api('/api/highlight', { id: g.First }).catch(() => { });
    const b = tr.querySelector('.add');
    if (b) b.onclick = () => {
      const pick = picker;
      $('#sees-dialog').close();
      pick({ Id: g.Name, Name: g.Name, Feature: 'Global variable', Unit: g.Unit, Value: g.Value, Source: 'global', ...(g.Formula ? { Formula: g.Formula } : {}) });
    };
  });
}
