// The parameter sheet tab: a spreadsheet of design parameters for any model. Named parameters linked to
// dimensions (or global variables, or measured between datums), with bounds and live checks, plus the
// design rules in plain words. Changing a value here goes through the same proposal/apply path the AI uses.
import { $, api, esc, fmt, icon, on, status, toast } from './api.js';
import { openSees } from './status.js';
import { addSource } from './cmd.js';

let ctx, view = null, editing = null, lastModel = null;
// Values typed but not in SolidWorks yet, by key. The 3D view previews them live (a hidden copy of the
// model is changed, never the user's); one Push sends them all to SolidWorks as one change with one Undo.
const pending = new Map();

// One display precision for values: 3 decimals, trailing zeros dropped (770.0069 -> 770.007).
const v3 = v => (typeof v === 'number' && isFinite(v) ? +v.toFixed(3) : '');
const same = (a, b) => Math.abs(a - b) < 5e-4;

export function initParams(c) {
  ctx = c;
  $('#sheet-add').onclick = () => openSees({ pick: d => openRow(null, d) });
  $('#sheet-undo').onclick = async () => {
    try { view = await api('/api/sheet/undo', {}); render(); toast('The last sheet edit is undone. The model is unchanged.'); }
    catch (e) { toast(/nothing/i.test(e.message) ? 'There is no sheet edit to undo.' : e.message, /nothing/i.test(e.message) ? '' : 'error'); }
  };
  $('#sheet-import').onclick = openImport;
  $('#rule-form').onsubmit = addRule;
  $('#datum-add').onclick = addFromSelection;
  $('#datum-cancel').onclick = () => $('#datum-dialog').close();
  $('#datum-form').onsubmit = saveDatum;
  wireRowDialog();
  wireImport();
  // The command menu finds parameters by name or key.
  addSource(() => (view?.sheet?.Rows || []).map(r => {
    const st = stateOf(r.Key);
    return { group: 'Parameters', label: r.Label, hint: `${fmt(st.Value, 3)} ${r.Unit || ''}`.trim(), icon: 'params', run: () => focusRow(r.Key) };
  }).concat([
    { group: 'Parameters', label: 'Add a parameter from the model', icon: 'plus', run: () => { ctx.setTab('params', false); $('#sheet-add').click(); } },
    { group: 'Parameters', label: 'Import parameters from a spreadsheet', icon: 'import', run: () => { ctx.setTab('params', false); openImport(); } },
    { group: 'Parameters', label: 'Add a datum from the SolidWorks selection', icon: 'target', run: () => { ctx.setTab('params', false); addFromSelection(); } },
    { group: 'Parameters', label: 'Undo the last sheet edit', icon: 'undo', run: () => $('#sheet-undo').click() },
    { group: 'Help', label: 'How rules work', icon: 'rule', run: () => { ctx.setTab('params', false); $('#rules-help').open = true; $('#rules-help').scrollIntoView({ block: 'center', behavior: 'smooth' }); } },
  ]));
  on('event', ev => {
    if (ev.Kind === 'sheet' || ev.Kind === 'scan') load();
    if (ev.Kind === 'proposal' && ['applied', 'undone'].includes(ev.Data.status)) { dimCache.clear(); setTimeout(load, 300); }
    if (ev.Kind === 'proposal') lastApplied();
  });
  lastApplied();
  document.addEventListener('swa:focus-row', e => focusRow(e.detail));
  on('status', s => {
    const key = s.scan ? `${s.scan.Path}|${s.scan.Scanned}` : null;
    if (key !== lastModel) { lastModel = key; load(); }
  });
}

// A failed load (the server busy or restarting) retries by itself, a little later each time, instead of
// leaving the sheet empty until something else reloads it.
let retry = null, retries = 0;
async function load() {
  clearTimeout(retry);
  try {
    view = await api('/api/sheet');
    retries = 0;
  } catch (e) {
    if (e.offline && retries < 8) {
      retry = setTimeout(load, Math.min(10000, 1000 * 2 ** retries++));
      $('#sheet-model').textContent = 'Couldn’t reach SwAssistant. Trying again…';
      return;   // keep showing the rows it has
    }
    view = null;
    $('#sheet-model').textContent = `Couldn’t load the parameter sheet: ${e.message} Reload the page (F5) to try again.`;
  }
  render();
}

function stateOf(key) { return view?.state?.Rows.find(r => r.Key === key) || {}; }

function render() {
  const root = $('#sheet-groups');
  // The edit form may be sitting under a row; keep it out of the way while the rows are rebuilt.
  const dlg = $('#row-dialog');
  if (root.contains(dlg)) $('#tab-params .tab-head').after(dlg);
  root.innerHTML = '';
  if (!view) { $('#sheet-empty').hidden = true; $('#rules').innerHTML = ''; return; }
  const sheet = view.sheet;
  const n = (k, w) => `${k} ${w}${k === 1 ? '' : 's'}`;
  $('#sheet-model').textContent = 'Change a value to preview it here, then push it to SolidWorks. The model doesn’t change before that.';
  const u = $('#sheet-undo');
  u.disabled = !view.undo;
  u.title = view.undo ? `Undo the last sheet edit: ${view.undo}. The model is not touched.` : 'No sheet edit to undo.';
  $('#sheet-empty').hidden = sheet.Rows.length > 0;
  $('#nav-params').textContent = sheet.Rows.length || '';
  const groups = new Map();
  for (const r of sheet.Rows) {
    const g = r.Group || 'Parameters';
    if (!groups.has(g)) groups.set(g, []);
    groups.get(g).push(r);
  }
  $('#group-list').innerHTML = [...groups.keys()].map(g => `<option value="${esc(g)}">`).join('');
  for (const [name, rows] of groups) {
    const group = document.createElement('section');
    group.className = 'group';
    group.innerHTML = `<h3 class="group-head">${esc(name)} <span class="mono">${rows.length}</span></h3>`;
    for (const r of rows) group.appendChild(rowEl(r));
    root.appendChild(group);
  }
  renderRules();
  renderDatums();
  redrawDims();
  examples(sheet);
  moreGlobals(sheet);
  const at = dlg.open && editing && root.querySelector(`.param[data-key="${CSS.escape(editing)}"]`);
  if (at) at.after(dlg);
}

// Example rule and check built from this model's first parameter, so the hints never talk about another model.
function examples(sheet) {
  const r = sheet.Rows.find(x => x.Role === 'input' && isFinite(stateOf(x.Key).Value)) || sheet.Rows[0];
  if (!r) { $('#rule-text').placeholder = 'e.g. Wall at least 2 mm thick'; $('#rule-formula').placeholder = 'Check (optional), e.g. Wall >= 2'; return; }
  const v = stateOf(r.Key).Value, cap = isFinite(v) ? +(Math.ceil(v * 1.1 / 10) * 10).toFixed(3) : 100;
  $('#rule-text').placeholder = `e.g. ${r.Label} under ${cap} ${r.Unit || ''}`.trim();
  $('#rule-formula').placeholder = `Check (optional), e.g. ${r.Key} <= ${cap}`;
  $('#rules-help-example').textContent = `${r.Key} <= ${cap}`;
}

// The latest change that went into SolidWorks (from the sheet or an AI), with its Undo, until the next one.
async function lastApplied() {
  let list = [];
  try { list = await api('/api/proposals'); } catch { }
  const p = [...list].reverse().find(x => x.status === 'applied' || x.status === 'undone' || x.status === 'failed');
  const box = $('#last-applied');
  if (!p || p.status !== 'applied') { box.hidden = true; return; }
  const unit = u => u === 'deg' ? '°' : esc(u || '');
  const who = { claude: 'Claude', chatgpt: 'ChatGPT', user: 'You' }[p.source] || 'Your AI';
  const what = p.changes.length === 1
    ? `<b>${esc(p.changes[0].Label)}</b> <span class="mono">${fmt(p.changes[0].from, 3)} → ${fmt(p.changes[0].to, 3)} ${unit(p.changes[0].Unit)}</span>`
    : `<b>${p.changes.length} changes</b>`;
  box.innerHTML = `<span>Last applied by ${esc(who)}: ${what}. Not saved yet.</span><button class="btn btn--soft btn--xs">${icon('undo')}Undo in SolidWorks</button>`;
  box.title = p.reason || '';
  box.hidden = false;
  const b = box.querySelector('button');
  b.onclick = async () => {
    b.disabled = true; b.classList.add('is-busy'); b.textContent = 'Undoing';
    try { await api(`/api/proposals/${p.id}/undo`, {}); toast(p.changes.length === 1 ? `${p.changes[0].Label} is back to ${fmt(p.changes[0].from, 3)} ${p.changes[0].Unit === 'deg' ? '°' : p.changes[0].Unit || ''}.` : 'Those changes are undone.'); }
    catch (e) { toast(`Couldn't undo: ${e.message}`, 'error'); }
    lastApplied(); load();
  };
}

function sourceText(r) {
  switch (r.Source) {
    case 'dimension': return `<code>${esc(r.Ref)}</code>`;
    case 'global': return r.Ref === r.Key ? 'global variable' : `global variable <code>${esc(r.Ref)}</code>`;
    case 'measure': { const [a, b] = (r.Ref || '').split('|'); return `measured ${esc(datumName(a))} to ${esc(datumName(b))}`; }
    default: return r.Role === 'derived' ? `= <code>${esc(r.Formula)}</code>` : '<span class="chip" style="--c:var(--warn)">Not linked</span>';
  }
}

function rowEl(r) {
  const st = stateOf(r.Key);
  const el = document.createElement('div');
  el.className = `param srow ${st.Status || ''}`;
  el.dataset.key = r.Key;
  const editable = r.Role === 'input' && st.Status !== 'unlinked' && r.Source !== 'measure';
  const range = r.Min != null || r.Max != null ? `${r.Min != null ? fmt(r.Min, 2) : '…'} – ${r.Max != null ? fmt(r.Max, 2) : '…'} ${esc(r.Unit || '')}` : '';
  // A slider between the bounds, when the row has both (stretched to include a value that is outside them).
  const slide = editable && r.Min != null && r.Max != null && r.Max > r.Min
    ? sliderRange(Math.min(r.Min, st.Value ?? r.Min), Math.max(r.Max, st.Value ?? r.Max)) : null;
  el.innerHTML = `
    <div class="param-head">
      <button class="param-label linklike" title="Edit this parameter">${esc(r.Label)}</button>
      <span class="param-value">
        ${editable ? `<input type="number" step="any" value="${v3(st.Value)}" aria-label="${esc(r.Label)}" style="width:calc(${Math.max(6, String(v3(st.Value)).length + 2)}ch + 22px)">` : `<strong class="num">${fmt(st.Value, 3)}</strong>`}
        <span class="unit">${esc(r.Unit || '')}</span>
      </span>
    </div>
    <div class="srow-meta"><span class="key">${esc(r.Key)}</span><span class="srow-src">${sourceText(r)}</span>${range && !slide ? `<span class="range">${range}</span>` : ''}${r.Role === 'fixed' ? '<span class="tag">Fixed</span>' : ''}</div>
    ${r.Description ? `<p class="param-desc">${esc(r.Description)}</p>` : ''}
    ${slide ? `<div class="range-row">${bound(r, 'Min', fmt(slide.lo, 2))}<input type="range" min="${slide.lo}" max="${slide.hi}" step="${slide.step}" value="${st.Value ?? slide.lo}" aria-label="${esc(r.Label)} slider">${bound(r, 'Max', fmt(slide.hi, 2))}</div>`
      : `<div class="range-row is-off">${editable ? bound(r, 'Min') : ''}<input type="range" disabled tabindex="-1" aria-hidden="true">${editable ? bound(r, 'Max') : ''}</div><button class="no-slider" aria-label="${esc(noSliderReason(r, st))}">*${esc(noSliderReason(r, st))}*</button>`}
    ${hasDim(r) ? `<label class="dim-toggle"><button type="button" class="switch switch--sm" role="switch" aria-checked="${dimsOn().has(r.Key)}"></button>Show dimension</label>` : ''}
    <p class="srow-msg" ${st.Message ? '' : 'hidden'}>${esc(st.Message || '')}</p>
    <div class="srow-apply" hidden><p class="srow-change"></p><p class="fine" hidden>Within every bound and rule</p><button class="btn btn--ghost btn--sm ghost">Revert</button></div>`;
  el.querySelector('.param-label').onclick = () => openRow(r);
  const why = el.querySelector('.no-slider');
  // The note points at the bound to fill in, right on the row (or opens the editor when it can't be typed here).
  if (why) why.onclick = () => {
    const field = el.querySelector(`.bound[data-b="${r.Min == null ? 'Min' : 'Max'}"]`);
    if (field) field.focus(); else openRow(r);
  };
  el.querySelectorAll('.bound').forEach(b => {
    b.onkeydown = e => { if (e.key === 'Enter') b.blur(); if (e.key === 'Escape') { b.value = r[b.dataset.b] ?? ''; b.blur(); } };
    b.onchange = () => saveBound(r, b);
  });
  el.onmouseenter = () => hover(r, true);
  el.onmouseleave = () => hover(r, false);
  const sw = el.querySelector('.dim-toggle .switch');
  if (sw) sw.onclick = () => {
    const on = sw.getAttribute('aria-checked') !== 'true';
    sw.setAttribute('aria-checked', on);
    setDimOn(r.Key, on);
    if (on) showDim(r); else ctx.viewer.hideModelDimension(r.Key);
  };
  // Clicking into the value or its slider starts the hidden copy for the preview (not the switch or the bounds).
  el.addEventListener('focusin', e => { active = r.Key; if (e.target.matches('.param-value input, input[type=range]')) warmPreview(r); });
  el.addEventListener('focusout', e => {
    if (el.contains(e.relatedTarget)) return;
    if (active === r.Key) active = null;
    idleEnd();
  });
  const input = el.querySelector('.param-value input[type=number]');
  const slider = el.querySelector('input[type=range]:not([disabled])');
  const fill = () => { if (slider) slider.style.setProperty('--fill', `${(slider.value - slider.min) / (slider.max - slider.min) * 100}%`); };
  fill();
  if (input) {
    const bar = el.querySelector('.srow-apply');
    let timer;
    if (pending.has(r.Key)) { input.value = pending.get(r.Key); if (slider) slider.value = input.value; fill(); }
    // Typing or dragging only previews the new value against the bounds and rules; SolidWorks changes on Apply.
    const changed = () => {
      bar.hidden = !(input.value !== '' && !same(+input.value, st.Value ?? NaN));
      if (bar.hidden) pending.delete(r.Key); else pending.set(r.Key, +input.value);
      applyAllBar();
      if (!bar.hidden) {
        const d = +input.value - st.Value;
        bar.querySelector('.srow-change').innerHTML = `${fmt(st.Value, 3)} → ${fmt(+input.value, 3)} ${esc(r.Unit || '')} <span class="d">(${d > 0 ? '+' : '−'}${fmt(Math.abs(d), 3)})</span>`;
        bar.querySelector('.fine').hidden = true;
      }
      clearTimeout(timer);
      timer = setTimeout(() => preview(r, +input.value, el), 200);
      livePreview();
    };
    input.oninput = () => {
      if (slider && input.value !== '') { slider.value = input.value; fill(); }
      changed();
    };
    if (slider) slider.oninput = () => {
      input.value = +(+slider.value).toFixed(slide.decimals);
      fill();
      changed();
    };
    input.onkeydown = e => { if (e.key === 'Enter') livePreview(0); if (e.key === 'Escape') bar.querySelector('.ghost').click(); };
    bar.querySelector('.ghost').onclick = () => { input.value = v3(st.Value); if (slider) { slider.value = st.Value ?? slider.min; fill(); } bar.hidden = true; pending.delete(r.Key); applyAllBar(); preview(r, null, el); livePreview(); };
    if (pending.has(r.Key)) setTimeout(changed);
  }
  return el;
}

// A Min or Max field at one end of a row's slider. Typing a bound saves it to the sheet (it never touches the model).
function bound(r, which, shown) {
  if (!(r.Role === 'input' && r.Source !== 'measure')) return `<span>${shown ?? ''}</span>`;
  const v = r[which];
  return `<input class="bound" data-b="${which}" type="number" step="any" inputmode="decimal" value="${v ?? ''}" placeholder="${which}" aria-label="${which} for ${esc(r.Label)}${r.Unit ? `, ${esc(r.Unit)}` : ''}" title="${which}imum ${esc(r.Label)}. Saved to the sheet; the model is not changed.">`;
}

async function saveBound(r, field) {
  const which = field.dataset.b, raw = field.value.trim();
  const v = raw === '' ? null : +raw;
  if (raw !== '' && !isFinite(v)) { toast(`${which} must be a number.`); field.value = r[which] ?? ''; return; }
  const other = which === 'Min' ? r.Max : r.Min;
  if (v != null && other != null && (which === 'Min' ? v >= other : v <= other)) {
    toast(which === 'Min' ? `The min must be less than the max (${fmt(other, 3)}).` : `The max must be more than the min (${fmt(other, 3)}).`);
    field.value = r[which] ?? '';
    return;
  }
  if ((r[which] ?? null) === v) return;
  if (await save(s => { const row = s.Rows.find(x => x.Key === r.Key); if (row) row[which] = v; })) {
    const now = view.sheet.Rows.find(x => x.Key === r.Key);
    if (now?.Min != null && now?.Max != null) toast(`${r.Label} now has a slider from ${fmt(now.Min, 3)} to ${fmt(now.Max, 3)} ${r.Unit || ''}.`.replace(/ \./, '.'));
  }
}

// Why a row has no slider, in a few words (shown under a faded one).
function noSliderReason(r, st) {
  if (r.Role === 'fixed') return 'Fixed, so it has no slider';
  if (r.Role === 'derived') return 'Set by its formula, so it has no slider';
  if (r.Source === 'measure') return 'Measured between datums, so it has no slider';
  if (st.Status === 'unlinked') return 'Link it to the model to use a slider';
  if (r.Min == null && r.Max == null) return 'Add a min and max to use a slider';
  if (r.Min == null) return 'Add a min to use a slider';
  if (r.Max == null) return 'Add a max to use a slider';
  return 'Make the max larger than the min to use a slider';
}

// About 200 steps across the range, rounded to 1, 2 or 5 × a power of ten.
function sliderRange(lo, hi) {
  const raw = (hi - lo) / 200, p = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 5, 10].map(k => k * p).find(v => v >= raw);
  return { lo, hi, step, decimals: Math.max(0, -Math.floor(Math.log10(step))) };
}

function hover(r, inside) {
  if (inside && r.Source === 'dimension') api('/api/highlight', { id: r.Ref }).catch(() => { });
}

// --- The dimension on the model -------------------------------------------------------------------

let active = null;
const dimAsk = new Map();     // key -> the newest request for its shape
const dimCache = new Map();   // key -> shape, for the geometry now shown (cleared when the preview changes)
const hasDim = r => ['dimension', 'global'].includes(r.Source);

// The rows whose "Show dimension" switch is on, remembered per model.
const dimStore = () => `swa-dims:${view?.sheet?.ModelPath || view?.sheet?.Model || ''}`;
function dimsOn() {
  try { return new Set(JSON.parse(localStorage.getItem(dimStore()) || '[]')); } catch { return new Set(); }
}
function setDimOn(key, on) {
  const set = dimsOn();
  if (on) set.add(key); else set.delete(key);
  try { localStorage.setItem(dimStore(), JSON.stringify([...set])); } catch { }
}

// Draws the row's dimension in the 3D view where SolidWorks places it (a global variable shows the dimension it
// drives), standing clear of the part.
async function showDim(r) {
  const ask = (dimAsk.get(r.Key) || 0) + 1;
  dimAsk.set(r.Key, ask);
  if (!hasDim(r) || !ctx.isModelScene()) { ctx.viewer.hideModelDimension(r.Key); return; }
  let d = dimCache.get(r.Key);
  if (!d) {
    try { d = await api('/api/dimension', { key: r.Key }); } catch { d = { found: false }; }
    if (ask !== dimAsk.get(r.Key) || !dimsOn().has(r.Key)) return;
    dimCache.set(r.Key, d);
  }
  if (!d.found) { ctx.viewer.hideModelDimension(r.Key); return; }
  const value = pending.has(r.Key) && !d.via ? pending.get(r.Key) : d.Value;
  const text = d.Kind === 'radial' ? `R${fmt(value, 3)}` : d.Kind === 'diameter' ? `⌀${fmt(value, 3)}` : d.Unit === 'deg' ? `${fmt(value, 3)}°` : `${fmt(value, 3)}<small>mm</small>`;
  const name = d.via ? `${esc(d.id)} · set by ${esc(d.via)}` : esc(r.Label);
  ctx.viewer.showModelDimension(r.Key, d, `<span class="dim-value">${text}</span><span class="dim-name">${name}</span>`);
}

// Every switched-on dimension, drawn again on the geometry now shown (and the others taken away).
export function redrawDims() {
  const on = dimsOn(), rows = view?.sheet?.Rows || [];
  for (const k of ctx.viewer.modelDimensions()) if (!on.has(k) || !rows.some(r => r.Key === k)) ctx.viewer.hideModelDimension(k);
  for (const r of rows) if (on.has(r.Key) && hasDim(r)) showDim(r);
}

// --- Live preview ---------------------------------------------------------------------------------

// copyOpen: SolidWorks holds a hidden copy for previews (from the first request until it's ended).
// inflight: the last preview request; ending waits for it, so a late preview can't reopen a copy after the end.
let previewTimer = null, previewAsk = 0, copyOpen = false, idleTimer = null, inflight = Promise.resolve();
const previewable = r => r && r.Role === 'input' && (r.Source === 'dimension' || r.Source === 'global');

// Shows the waiting values on the model, a moment after the last keystroke or slider move.
function livePreview(delay = 250) {
  clearTimeout(previewTimer);
  clearTimeout(idleTimer);
  previewTimer = setTimeout(runPreview, delay);
}

// Making the hidden copy takes a few seconds, so it starts when a value is clicked into, before any typing.
function warmPreview(r) {
  clearTimeout(idleTimer);
  if (copyOpen || !previewable(r) || !ctx.isModelScene()) return;
  const v = stateOf(r.Key).Value;
  if (typeof v !== 'number') return;
  copyOpen = true;
  inflight = api('/api/preview', { values: { [r.Key]: v } }).catch(() => { });
}

// Nothing waiting and nothing being edited for a while: close the copy (it holds memory in SolidWorks).
function idleEnd() {
  clearTimeout(idleTimer);
  idleTimer = setTimeout(() => { if (!pending.size && !active) endPreview(); }, 30000);
}

async function runPreview() {
  const rows = [...pending.keys()].map(k => view?.sheet?.Rows.find(r => r.Key === k)).filter(previewable);
  const ask = ++previewAsk;
  if (!rows.length) { await endPreview(); return; }
  const values = Object.fromEntries(rows.map(r => [r.Key, pending.get(r.Key)]));
  copyOpen = true;
  previewStatus('Updating the preview…');
  ctx.previewBadge('Updating the preview…');
  let res;
  try { res = await (inflight = api('/api/preview', { values })); }
  catch (e) {
    if (ask !== previewAsk) return;
    previewStatus(`Couldn't preview this: ${e.message}`, true);
    ctx.previewBadge(null);
    return;
  }
  if (ask !== previewAsk || res.superseded || !res.scene) return;
  dimCache.clear();
  const m = res.meta || {};
  const broken = (m.errors || []).map(e => e.feature || e.Feature || e.name).filter(Boolean);
  await ctx.showPreview(res.scene, broken.length ? `Preview · rebuild error in ${broken.slice(0, 2).join(', ')}` : null);
  if (broken.length) document.getElementById('preview-badge')?.classList.add('is-error');
  else document.getElementById('preview-badge')?.classList.remove('is-error');
  const notes = [];
  if (broken.length) notes.push(`SolidWorks can't rebuild ${broken.join(', ')} with these values.`);
  if (m.notShown?.length) notes.push(`Not in the preview: ${m.notShown.join(', ')} (set at the assembly level; you'll see it after the push).`);
  if (m.approximate?.length) notes.push(`${m.approximate.length} equation${m.approximate.length === 1 ? '' : 's'} couldn't be worked out for the preview, so it may differ slightly.`);
  previewStatus(notes.join(' ') || 'The 3D view shows these values. SolidWorks is unchanged until you push.', broken.length > 0);
}

// Back to the model as it is in SolidWorks; the hidden copy is closed. keepView: a push is about to replace it.
async function endPreview(keepView = false) {
  previewAsk++;
  clearTimeout(previewTimer);
  clearTimeout(idleTimer);
  if (copyOpen) { copyOpen = false; inflight.catch(() => { }).then(() => api('/api/preview', { values: {} })).catch(() => { }); }
  dimCache.clear();
  // After a push the preview stays until the model is read again from SolidWorks (main.js does that).
  if (!keepView) await ctx.showPreview(null);
  redrawDims();
}

function previewStatus(text, bad = false) {
  const el = $('#apply-all .preview-note');
  if (!el) return;
  el.textContent = text;
  el.classList.toggle('bad', bad);
}

// What the new value would break, before anything changes.
async function preview(r, value, el) {
  const msg = el.querySelector('.srow-msg');
  if (value == null || !isFinite(value)) { load(); return; }
  try {
    const v = await api('/api/sheet/check', { values: { [r.Key]: value } });
    const own = v.state.Rows.find(x => x.Key === r.Key);
    const others = v.state.Rows.filter(x => x.Key !== r.Key && x.Status === 'error' && stateOf(x.Key).Status !== 'error').map(x => x.Message);
    const rules = v.state.Rules.filter(x => x.Status === 'error' && view.state.Rules.find(y => y.Id === x.Id)?.Status !== 'error').map(x => x.Message);
    const nonPositive = (r.Unit || 'mm') === 'mm' && value <= 0 ? `A length of ${fmt(value, 3)} mm can't be built; it must be more than 0.` : null;
    const problems = [own?.Status === 'error' ? own.Message : null, nonPositive, ...others, ...rules].filter(Boolean);
    msg.hidden = problems.length === 0;
    msg.textContent = problems.join(' ');
    el.classList.toggle('error', problems.length > 0);
    const ok = el.querySelector('.srow-apply .fine');
    // Only claim a pass when a bound or rule actually covers this value.
    const covered = r.Min != null || r.Max != null || view.sheet.Rules.some(x => x.Formula && new RegExp(`\\b${r.Key}\\b`).test(x.Formula));
    let none = el.querySelector('.srow-apply .nocheck');
    if (!none) {
      none = document.createElement('p');
      none.className = 'nocheck';
      none.innerHTML = 'No bound or rule checks this value yet. <a href="#" class="link">Set bounds</a>';
      none.querySelector('a').onclick = e => { e.preventDefault(); openRow(r, null, '#row-min'); };
      ok?.after(none);
    }
    if (ok) ok.hidden = problems.length > 0 || !covered;
    none.hidden = covered || problems.length > 0;
  } catch (e) {
    msg.hidden = false;
    msg.textContent = `Couldn't check this value against the bounds and rules: ${e.message}`;
  }
}

// A quiet pointer to the model's global variables that aren't on the sheet yet.
function moreGlobals(sheet) {
  const total = status?.scan?.counts?.globals || 0;
  const on = sheet.Rows.filter(r => r.Source === 'global').length;
  const left = total - on;
  let el = $('#more-globals');
  if (left <= 0) { el?.remove(); return; }
  if (!el) { el = document.createElement('p'); el.id = 'more-globals'; el.className = 'more-globals'; $('#sheet-groups').after(el); }
  el.innerHTML = `${left} more global variable${left === 1 ? '' : 's'} in this model. <a href="#" class="link">Add one</a>`;
  el.querySelector('a').onclick = e => { e.preventDefault(); $('#sheet-add').click(); };
}

// One inline form at a time in the panel.
function closeForms(except) {
  for (const id of ['#row-dialog', '#import-dialog', '#datum-dialog']) if (id !== except && $(id).open) $(id).close();
}

// Every waiting value: one bar pushes them all to SolidWorks, as one change with one Undo.
function applyAllBar() {
  const bar = $('#apply-all');
  const rows = [...pending.keys()].map(k => view?.sheet?.Rows.find(r => r.Key === k)).filter(Boolean);
  if (!rows.length) { bar.hidden = true; bar.innerHTML = ''; return; }
  const n = rows.length, many = n > 1;
  const note = bar.querySelector('.preview-note')?.outerHTML;
  bar.innerHTML = `<span>${many ? `${n} changes` : '1 change'} not in SolidWorks yet: ${rows.map(r => esc(r.Label)).join(', ')}</span>
    ${note || `<p class="preview-note">${rows.some(previewable) ? 'Updating the preview…' : 'Nothing to preview in 3D for this one.'}</p>`}
    <div class="row"><button class="btn btn--ghost btn--sm">${many ? 'Discard all' : 'Discard'}</button><button class="btn btn--primary btn--sm">${many ? `Push ${n} changes to SolidWorks` : 'Push to SolidWorks'}</button></div>`;
  bar.hidden = false;
  const [discard, go] = bar.querySelectorAll('button');
  discard.onclick = () => { pending.clear(); applyAllBar(); render(); endPreview(); };
  go.onclick = () => push(rows, bar, go);
}

// Sends the waiting values to SolidWorks as one change (one Undo).
async function push(rows, bar, go) {
  const label = go.textContent;
  const before = Object.fromEntries(rows.map(r => [r.Key, stateOf(r.Key).Value]));
  const values = Object.fromEntries(rows.map(r => [r.Key, pending.get(r.Key)]));
  bar.querySelectorAll('button').forEach(b => b.disabled = true);
  go.classList.add('is-busy');
  go.textContent = 'Pushing to SolidWorks';
  const reset = () => { go.classList.remove('is-busy'); bar.querySelectorAll('button').forEach(b => b.disabled = false); go.textContent = label; };
  const applied = [];
  try {
    const p = await api('/api/proposals', { changes: rows.map(r => ({ target: r.Key, value: values[r.Key] })), reason: `Set ${rows.map(r => `${r.Label} to ${fmt(values[r.Key], 3)} ${r.Unit || ''}`.trim()).join(', ')} from the parameter sheet.` });
    const done = await api(`/api/proposals/${p.id}/apply`, {});
    if (done.status === 'failed') throw new Error(`${done.result?.error}. SolidWorks is unchanged`);
    if (done.status === 'applied') applied.push(p.id);
    rows.forEach(r => pending.delete(r.Key));
  } catch (e) {
    toast(`Couldn't push ${rows.length === 1 ? rows[0].Label : `those ${rows.length} changes`}: ${e.message}.`, 'error');
    reset();
    applyAllBar();
    return;
  }
  await endPreview(applied.length > 0);
  const one = rows[0];
  if (applied.length) toast(rows.length === 1 ? `${one.Label} is now ${fmt(values[one.Key], 3)} ${one.Unit || ''} in SolidWorks. Save there when you're happy.`.replace('  ', ' ') : `${rows.length} changes are in SolidWorks. Save there when you're happy.`, 'ok', {
    label: 'Undo',
    run: async () => {
      try { for (const id of applied.reverse()) await api(`/api/proposals/${id}/undo`, {}); toast(`Back to ${rows.map(r => `${r.Label} ${fmt(before[r.Key], 3)}`).join(', ')}.`); }
      catch (e) { toast(`Couldn't undo: ${e.message}`, 'error'); }
      load(); lastApplied();
    },
  });
  applyAllBar();
  load();
}

// Removing a row, rule or datum says so and offers the sheet's own Undo.
function removed(what) {
  toast(`Removed ${what}.`, '', { label: 'Undo', run: async () => { try { view = await api('/api/sheet/undo', {}); render(); toast(`${what[0].toUpperCase()}${what.slice(1)} is back.`); } catch (e) { toast(e.message, 'error'); } } });
}

// From the command menu: show the row and put the cursor in its value.
function focusRow(key) {
  ctx.setTab('params', false);
  const el = document.querySelector(`#sheet-groups .param[data-key="${CSS.escape(key)}"]`);
  if (!el) return;
  el.scrollIntoView({ block: 'center', behavior: 'smooth' });
  el.classList.add('focus');
  setTimeout(() => el.classList.remove('focus'), 1600);
  const input = el.querySelector('input');
  if (input) input.focus(); else el.querySelector('.param-label').focus();
}

// --- Datums --------------------------------------------------------------------------------------

const KIND_ICON = { plane: 'plane', axis: 'axis', point: 'point', face: 'face', edge: 'edge' };
const datumName = key => view?.sheet?.Datums?.find(d => d.Key === key)?.Label || key;
let pendingDatum = null;

// After the 3D view loads a model, put the datum markers back.
export const redrawDatums = () => ctx?.viewer?.setDatums?.(view?.sheet?.Datums || []);

function renderDatums() {
  const list = view?.sheet?.Datums || [];
  $('#datum-count').textContent = list.length || '';
  ctx.viewer?.setDatums?.(list);
  $('#datum-list').innerHTML = list.length ? list.map(d => `<li data-key="${esc(d.Key)}" title="${esc(d.Description || '')}">
      <span class="kind" title="${esc(d.Kind)}">${icon(KIND_ICON[d.Kind] || 'point')}</span>
      <span><b>${esc(d.Label)}</b><small>${esc(d.Description || d.Kind)}</small></span>
      <button class="pin ${d.Fixed ? 'on' : ''}" title="${d.Fixed ? 'Fixed: changes that move it are flagged. Click to unfix.' : 'Fix it: flag any change that moves it'}">${d.Fixed ? 'Fixed' : 'Fix'}</button>
      <button class="x" title="Remove this datum">${icon('x')}</button></li>`).join('')
    : '<li class="empty">No datums yet. Name the faces and planes that matter, so rules and your AI can refer to them; fixed ones warn you when a change moves them. Select one in SolidWorks or the 3D view, then press Add from selection.</li>';
  $('#datum-list').querySelectorAll('li[data-key]').forEach(li => {
    const key = li.dataset.key, d = list.find(x => x.Key === key);
    li.querySelector('.pin').onclick = async () => { try { view = await api('/api/datums/fixed', { key, fixed: !d.Fixed }); render(); } catch (e) { toast(e.message, 'error'); } };
    li.querySelector('.x').onclick = async () => {
      if (view.sheet.Rows.some(r => r.Source === 'measure' && (r.Ref || '').split('|').includes(key))) return toast(`${d.Label} is used by a measured parameter; remove that first.`, 'error');
      try { view = await api('/api/datums/delete', { key }); render(); removed(`the datum ${d.Label}`); } catch (e) { toast(e.message, 'error'); }
    };
  });
}

async function addFromSelection() {
  try {
    const sel = await api('/api/selection');
    if (!sel.length) return toast('Nothing is selected. Select a face, edge, vertex or plane in SolidWorks or the 3D view first.');
    openDatum(sel[0]);
  } catch (e) { toast(e.message, 'error'); }
}

// picked: from the SolidWorks selection or a face clicked in the 3D view.
export function openDatum(picked) {
  pendingDatum = picked;
  $('#datum-what').textContent = picked.Description || picked.Kind;
  $('#datum-label').value = '';
  $('#datum-fixed').checked = false;
  ctx.setTab('params', false);
  closeForms('#datum-dialog');
  $('#datum-dialog').show();
  $('#datum-dialog').scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  $('#datum-label').focus();
}

async function saveDatum(e) {
  e.preventDefault();
  try {
    view = await api('/api/datums', { picked: pendingDatum, label: $('#datum-label').value, fixed: $('#datum-fixed').checked });
    $('#datum-dialog').close();
    render();
  } catch (err) { toast(err.message, 'error'); }
}

// --- Rules ---------------------------------------------------------------------------------------

function renderRules() {
  const ul = $('#rules');
  const rules = view.sheet.Rules;
  const broken = view.state.Rules.filter(r => r.Status === 'error').length;
  $('#rule-count').textContent = rules.length ? (broken ? `${broken} of ${rules.length} broken` : `${rules.length}`) : '';
  ul.innerHTML = rules.length ? '' : '<li class="note">No rules yet. Write what must stay true when dimensions change.</li>';
  const WORD = { pass: ['ok', 'Passing'], error: ['bad', 'Broken'], invalid: ['warn', 'Can\'t check'] };
  for (const rule of rules) {
    const st = view.state.Rules.find(x => x.Id === rule.Id) || {};
    const [cls, word] = WORD[st.Status] || ['', 'Note'];
    const li = document.createElement('li');
    li.className = st.Status || '';
    li.innerHTML = `<span class="state-word ${cls}">${word}</span><div><div>${esc(rule.Text)}</div>${rule.Formula ? `<code>${esc(rule.Formula)}</code>` : ''}${st.Status === 'invalid' || st.Status === 'error' ? `<div class="srow-msg">${esc(st.Message || '')}</div>` : ''}</div><button class="x" title="Remove this rule">${icon('x')}</button>`;
    li.querySelector('.x').onclick = async () => { if (await save(s => { s.Rules = s.Rules.filter(x => x.Id !== rule.Id); })) removed('the rule'); };
    ul.appendChild(li);
  }
}

async function addRule(e) {
  e.preventDefault();
  const text = $('#rule-text').value.trim(), formula = $('#rule-formula').value.trim();
  if (!text) { toast('Write the rule in words first; the check is optional.'); $('#rule-text').focus(); return; }
  if (await save(s => s.Rules.push({ Id: null, Text: text, Formula: formula || null }))) {
    $('#rule-text').value = '';
    $('#rule-formula').value = '';
  }
}

async function save(change) {
  if (!view) return false;
  const sheet = JSON.parse(JSON.stringify(view.sheet));
  change(sheet);
  try {
    view = await api('/api/sheet', { sheet });
    render();
    return true;
  } catch (e) {
    toast(e.message, 'error');
    return false;
  }
}

// --- Editing a row -------------------------------------------------------------------------------

const keyFrom = text => {
  const k = String(text || '').replace(/[^A-Za-z0-9]+(.)?/g, (_, c) => c ? c.toUpperCase() : '').replace(/^[^A-Za-z_]+/, '');
  return k ? k[0].toUpperCase() + k.slice(1) : 'Param';
};

// focus: a field to start in (e.g. '#row-min' from the "add a min and max" note).
// dim: a pick from "Add parameter": a dimension, a global variable ({ Source: 'global' }), or null for a blank row.
function openRow(row, dim, focus) {
  closeForms('#row-dialog');
  delete $('#row-key-field').dataset.shown;
  editing = row ? row.Key : null;
  const global = dim?.Source === 'global';
  const r = row || {
    Label: dim ? (global ? dim.Name : `${dim.Feature} ${dim.Name.split('@')[0]}`) : '', Key: '', Group: '', Role: 'input',
    Source: dim ? (global ? 'global' : 'dimension') : 'manual', Ref: dim?.Id || '', Unit: dim?.Unit || 'mm', Description: '',
  };
  if (!row) r.Key = uniqueKey(keyFrom(r.Label));
  $('#row-title').textContent = row ? `Edit ${row.Label}` : 'New parameter';
  $('#row-label').value = r.Label || '';
  $('#row-key').value = r.Key || '';
  $('#row-group').value = r.Group || '';
  $('#row-role').value = r.Role || 'input';
  $('#row-source').value = r.Source || 'manual';
  $('#row-ref').value = r.Source === 'measure' ? '' : r.Ref || '';
  const datums = view?.sheet?.Datums || [];
  const [da, db] = r.Source === 'measure' ? (r.Ref || '').split('|') : [datums[0]?.Key, datums[1]?.Key];
  const opts = sel => datums.map(d => `<option value="${esc(d.Key)}" ${d.Key === sel ? 'selected' : ''}>${esc(d.Label)}</option>`).join('');
  $('#row-da').innerHTML = opts(da);
  $('#row-db').innerHTML = opts(db);
  $('#row-source').querySelector('[value=measure]').disabled = datums.length < 2;
  $('#row-min').value = r.Min ?? '';
  $('#row-max').value = r.Max ?? '';
  $('#row-value').value = r.Value ?? '';
  $('#row-formula').value = r.Formula || '';
  $('#row-desc').value = r.Description || '';
  $('#row-delete').hidden = !row;
  $('#row-error').hidden = true;
  $('#row-dialog').dataset.unit = r.Unit || 'mm';
  const unit = r.Unit === 'deg' ? '°' : r.Unit || 'mm';
  document.querySelectorAll('#row-dialog [data-unit]').forEach(x => x.textContent = `(${unit})`);
  // Bounds are easier with the current value in sight, and a suggestion of ±10 %.
  const now = row ? stateOf(row.Key).Value : dim?.Value;
  $('#row-now').hidden = !isFinite(now);
  if (isFinite(now)) {
    $('#row-now').textContent = `Now ${fmt(now, 3)} ${unit}.`;
    $('#row-min').placeholder = `e.g. ${fmt(now * 0.9, 1)}`;
    $('#row-max').placeholder = `e.g. ${fmt(now * 1.1, 1)}`;
  }
  // The link and key stay folded for a row that is already linked; a new or unlinked one opens them.
  $('#row-more').open = !row || r.Source === 'manual' || r.Role === 'derived' || stateOf(r.Key).Status === 'unlinked';
  syncRowFields();
  // Edit opens under its row; a new parameter opens at the top of the sheet.
  const dlg = $('#row-dialog');
  const at = row && document.querySelector(`#sheet-groups .param[data-key="${CSS.escape(row.Key)}"]`);
  if (at) at.after(dlg); else $('#tab-params .tab-head').after(dlg);
  if (!dlg.open) dlg.show();
  dlg.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  $(focus || '#row-label').focus();
}

function uniqueKey(k) {
  const keys = new Set((view?.sheet.Rows || []).map(r => r.Key.toLowerCase()));
  let key = k, i = 2;
  while (keys.has(key.toLowerCase())) key = `${k}${i++}`;
  return key;
}

function syncRowFields() {
  const role = $('#row-role').value, src = $('#row-source').value;
  $('#row-formula-field').hidden = role !== 'derived';
  $('#row-source').disabled = role === 'derived';
  $('#row-ref-field').hidden = role === 'derived' || !['dimension', 'global'].includes(src);
  $('#row-ref-field').querySelector('span').textContent = src === 'global' ? 'Global variable name' : 'Dimension id';
  $('#row-ref-hint').textContent = src === 'global' ? 'As it appears in SolidWorks under Tools > Equations.' : 'As SolidWorks names it, like D1@Sketch1. Add parameter fills it in for you.';
  if (role === 'derived') $('#row-more').open = true;
  const same = src === 'global' && $('#row-key').value === $('#row-ref').value && !$('#row-key-field').dataset.shown;
  $('#row-key-field').hidden = same;
  $('#row-key-same').hidden = !same;
  $('#row-value-field').hidden = role === 'derived' || src !== 'manual';
  $('#row-da-field').hidden = $('#row-db-field').hidden = role === 'derived' || src !== 'measure';
}

function wireRowDialog() {
  $('#row-key-show').onclick = e => { e.preventDefault(); $('#row-key-field').dataset.shown = '1'; syncRowFields(); $('#row-key').focus(); };
  // While the key is folded away it follows the global's name.
  $('#row-ref').addEventListener('input', () => { if ($('#row-key-field').hidden) $('#row-key').value = $('#row-ref').value; });
  $('#row-key').addEventListener('invalid', () => { $('#row-more').open = true; });
  $('#row-role').onchange = syncRowFields;
  $('#row-source').onchange = syncRowFields;
  $('#row-cancel').onclick = () => $('#row-dialog').close();
  $('#row-delete').onclick = async () => {
    const label = view.sheet.Rows.find(x => x.Key === editing)?.Label || editing;
    if (await save(s => { s.Rows = s.Rows.filter(x => x.Key !== editing); })) { $('#row-dialog').close(); removed(label); }
  };
  $('#row-form').onsubmit = async e => {
    e.preventDefault();
    const num = id => $(id).value === '' ? null : +$(id).value;
    const role = $('#row-role').value;
    const src = role === 'derived' ? 'manual' : $('#row-source').value;
    const r = {
      Key: $('#row-key').value.trim(), Label: $('#row-label').value.trim(), Group: $('#row-group').value.trim() || null,
      Description: $('#row-desc').value.trim() || null, Role: role, Source: src,
      Ref: ['dimension', 'global'].includes(src) ? $('#row-ref').value.trim() : src === 'measure' ? `${$('#row-da').value}|${$('#row-db').value}` : null,
      Formula: role === 'derived' ? $('#row-formula').value.trim() : null,
      Min: num('#row-min'), Max: num('#row-max'), Value: src === 'manual' ? num('#row-value') : (view.sheet.Rows.find(x => x.Key === editing)?.Value ?? null),
      Unit: $('#row-dialog').dataset.unit || 'mm',
    };
    const ok = await save(s => {
      const i = s.Rows.findIndex(x => x.Key === editing);
      if (i >= 0) s.Rows[i] = { ...s.Rows[i], ...r };
      else s.Rows.push(r);
      // Formulas follow a renamed key.
      if (editing && editing !== r.Key) {
        const re = new RegExp(`\\b${editing}\\b`, 'g');
        for (const x of s.Rows) if (x.Formula) x.Formula = x.Formula.replace(re, r.Key);
        for (const x of s.Rules) if (x.Formula) x.Formula = x.Formula.replace(re, r.Key);
      }
    });
    if (ok) $('#row-dialog').close();
  };
}

// --- Import a spreadsheet ------------------------------------------------------------------------

let tables = null;

function openImport() {
  tables = null;
  $('#import-file').value = '';
  $('#import-map').hidden = true;
  $('#import-error').hidden = true;
  $('#import-go').disabled = true;
  closeForms('#import-dialog');
  $('#import-dialog').show();
  $('#import-dialog').scrollIntoView({ block: 'nearest', behavior: 'smooth' });
}

function wireImport() {
  $('#import-cancel').onclick = () => $('#import-dialog').close();
  $('#import-file').onchange = async () => {
    const f = $('#import-file').files[0];
    if (!f) return;
    $('#import-error').hidden = true;
    try {
      const data = await new Promise((ok, bad) => {
        const rd = new FileReader();
        rd.onload = () => ok(rd.result.split(',')[1]);
        rd.onerror = () => bad(rd.error);
        rd.readAsDataURL(f);
      });
      tables = (await api('/api/sheet/import', { fileName: f.name, data })).tables.filter(t => t.Rows.some(r => r.some(c => c)));
      if (!tables.length) throw new Error('That file has no rows.');
      $('#imp-sheet').innerHTML = tables.map((t, i) => `<option value="${i}">${esc(t.Name)}</option>`).join('');
      $('#imp-sheet').onchange = () => guess();
      $('#import-map').hidden = false;
      guess();
    } catch (e) {
      $('#import-error').textContent = e.message;
      $('#import-error').hidden = false;
    }
  };
  for (const id of ['#imp-header', '#imp-name', '#imp-value', '#imp-min', '#imp-max', '#imp-desc', '#imp-unit']) $(id).onchange = () => { if (id === '#imp-header') columns(); previewImport(); };
  $('#import-go').onclick = runImport;
}

const table = () => tables[+$('#imp-sheet').value];
const headerRow = () => Math.max(1, +$('#imp-header').value || 1) - 1;

// Finds the header row and the likely columns (name, value, min, max) from their titles.
function guess() {
  const rows = table().Rows;
  let h = rows.findIndex(r => r.some(c => /^(min|max)/i.test(c.trim())));
  if (h < 0) h = rows.findIndex(r => r.filter(c => c.trim()).length >= 2);
  $('#imp-header').value = Math.max(0, h) + 1;
  columns();
  const head = rows[headerRow()] || [];
  const find = (...res) => { for (const re of res) { const i = head.findIndex(c => re.test(c)); if (i >= 0) return i; } return -1; };
  $('#imp-name').value = find(/feature|name|parameter|description/i, /./);
  $('#imp-value').value = find(/input.*\(mm\)|\(mm\)/i, /value|input|nominal/i);
  $('#imp-min').value = find(/^min/i);
  $('#imp-max').value = find(/^max/i);
  $('#imp-desc').value = -1;
  $('#imp-unit').value = '1';
  previewImport();
}

function columns() {
  const head = table().Rows[headerRow()] || [];
  const width = Math.max(...table().Rows.map(r => r.length));
  const opts = '<option value="-1">(none)</option>' + Array.from({ length: width }, (_, i) => `<option value="${i}">${String.fromCharCode(65 + i)}: ${esc(head[i] || '')}</option>`).join('');
  for (const id of ['#imp-name', '#imp-value', '#imp-min', '#imp-max', '#imp-desc']) { const v = $(id).value; $(id).innerHTML = opts; $(id).value = v || -1; }
}

const num = s => { const v = parseFloat(String(s ?? '').replace(',', '.')); return isFinite(v) ? v : null; };

function importRows() {
  const rows = table().Rows.slice(headerRow() + 1);
  const col = id => +$(id).value;
  const k = +$('#imp-unit').value;
  return rows.map(r => ({
    name: (r[col('#imp-name')] || '').trim(),
    value: col('#imp-value') >= 0 ? num(r[col('#imp-value')]) : null,
    min: col('#imp-min') >= 0 ? num(r[col('#imp-min')]) : null,
    max: col('#imp-max') >= 0 ? num(r[col('#imp-max')]) : null,
    desc: col('#imp-desc') >= 0 ? (r[col('#imp-desc')] || '').trim() : '',
  })).filter(r => r.name && !/^\d+$/.test(r.name)).map(r => ({ ...r, value: r.value != null ? r.value * k : null, min: r.min != null ? r.min * k : null, max: r.max != null ? r.max * k : null }));
}

// Matches imported names onto existing rows by similar wording ("Flange thk" ~ "Flange thickness").
function similar(a, b) {
  const norm = s => s.toLowerCase().replace(/[^a-z0-9]/g, '');
  a = norm(a); b = norm(b);
  if (a === b) return 1;
  const grams = s => { const g = new Map(); for (let i = 0; i < s.length - 1; i++) g.set(s.slice(i, i + 2), (g.get(s.slice(i, i + 2)) || 0) + 1); return g; };
  const ga = grams(a), gb = grams(b);
  let both = 0;
  for (const [g, n] of ga) both += Math.min(n, gb.get(g) || 0);
  return (2 * both) / Math.max(1, a.length - 1 + b.length - 1);
}

function matchOf(name) {
  let best = null, score = 0;
  for (const r of view?.sheet.Rows || []) {
    const s = Math.max(similar(name, r.Label), similar(name, r.Key));
    if (s > score) { score = s; best = r; }
  }
  return score >= 0.72 ? best : null;
}

function previewImport() {
  const rows = importRows();
  $('#imp-preview').innerHTML = `<thead><tr><th>Name</th><th class="num">Value</th><th class="num">Min</th><th class="num">Max</th><th>Becomes</th></tr></thead><tbody>` +
    rows.map(r => { const m = matchOf(r.name); return `<tr><td>${esc(r.name)}</td><td class="num">${fmt(r.value, 2)}</td><td class="num">${fmt(r.min, 2)}</td><td class="num">${fmt(r.max, 2)}</td><td class="dim">${m ? `Updates ${esc(m.Label)}` : 'New, unlinked'}</td></tr>`; }).join('') + '</tbody>';
  $('#import-go').disabled = rows.length === 0;
  $('#import-go').textContent = `Import ${rows.length} row${rows.length === 1 ? '' : 's'}`;
}

async function runImport() {
  const rows = importRows();
  const ok = await save(s => {
    const keys = new Set(s.Rows.map(r => r.Key.toLowerCase()));
    for (const r of rows) {
      const m = matchOf(r.name);
      const target = m && s.Rows.find(x => x.Key === m.Key);
      if (target) {
        if (r.min != null) target.Min = r.min;
        if (r.max != null) target.Max = r.max;
        if (r.desc && !target.Description) target.Description = r.desc;
        if (target.Source === 'manual' && r.value != null) target.Value = r.value;
        continue;
      }
      let key = keyFrom(r.name), i = 2;
      while (keys.has(key.toLowerCase())) key = keyFrom(r.name) + i++;
      keys.add(key.toLowerCase());
      s.Rows.push({ Key: key, Label: r.name, Group: 'Imported', Description: r.desc || null, Role: 'input', Source: 'manual', Ref: null, Formula: null, Min: r.min, Max: r.max, Value: r.value, Unit: 'mm' });
    }
  });
  if (ok) {
    $('#import-dialog').close();
    toast(`Imported ${rows.length} rows. Click an unlinked one to link it to a dimension, or ask your AI to link them.`, 'ok');
  }
}
