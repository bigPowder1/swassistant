// How any model looks in the 3D view: colour by SolidWorks appearance, part or feature; each layer (a feature of
// a part, a top-level component of an assembly) shown, see-through or hidden; a section cut; and clicking a face
// to see what it belongs to. Remembered per model on the server, and the AI can set it too (set_view).
import { $, api, esc, fmt, icon, on, toast } from './api.js';

let viewer, look = null, ctx;
const TYPE = {
  Extrusion: 'extrude', ICE: 'extrude', Cut: 'cut', Fillet: 'fillet', Chamfer: 'chamfer', Blend: 'loft', BlendCut: 'loft cut',
  HoleWzd: 'hole', Revolution: 'revolve', RevCut: 'revolve cut', Sweep: 'sweep', SweepCut: 'sweep cut', Shell: 'shell',
  MirrorPattern: 'mirror', MirrorSolid: 'mirror', LPattern: 'pattern', CirPattern: 'pattern', BaseBody: 'imported',
  Imported: 'imported', Boss: 'boss', Thicken: 'thicken', Draft: 'draft', component: 'component',
};
const COLOURS = [['appearance', 'SolidWorks appearances'], ['part', 'By part or body'], ['feature', 'By feature']];
const STATE_NEXT = { shown: 'ghost', ghost: 'hidden', hidden: 'shown' };
const STATE_ICON = { shown: 'eye', ghost: 'eye-half', hidden: 'eye-off' };
const STATE_WORD = { shown: 'Shown', ghost: 'See-through', hidden: 'Hidden' };
const STATE_TIP = { shown: 'Shown. Click to make see-through', ghost: 'See-through. Click to hide', hidden: 'Hidden. Click to show' };

export function initLook(v, c) {
  viewer = v;
  ctx = c;
  $('#look-colour').onclick = e => {
    e.stopPropagation();
    const b = e.currentTarget.getBoundingClientRect(), r = $('.viewport-wrap').getBoundingClientRect();
    Object.assign($('#look-menu').style, { left: `${b.left - r.left}px`, top: `${b.bottom - r.top + 6}px` });
    toggle('#look-menu');
    renderMenu();
  };
  $('#look-layers').onclick = () => { toggle('#layers-panel'); renderLayers(); };
  $('#look-section').onclick = () => {
    const open = toggle('#section-panel');
    if (open && !look.section) setSection({ axis: 'x', at: 0.5, flip: false });
    if (!open) setSection(null);
  };
  $('#section-at').oninput = () => { fill(); setSection({ ...look.section, at: +$('#section-at').value / 1000 }, false); };
  $('#section-at').onchange = () => save();
  document.querySelectorAll('#section-panel [data-axis]').forEach(b => b.onclick = () => setSection({ ...look.section, axis: b.dataset.axis }));
  addEventListener('resize', () => placeThumb($('#section-seg'), false));
  $('#section-flip').onclick = () => setSection({ ...look.section, flip: !look.section?.flip });
  $('#section-off').onclick = () => { $('#section-panel').hidden = true; setSection(null); };
  $('#layers-all').onclick = () => { look.layers = {}; apply(); save(); };
  $('#layers-close').onclick = () => { $('#layers-panel').hidden = true; };
  document.addEventListener('click', e => { if (!e.target.closest('#look-menu, #look-colour')) $('#look-menu').hidden = true; });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') $('#pick-info').hidden = true; });

  // Click (not drag) on the model: what is it?
  const el = viewer.renderer.domElement;
  let down = null;
  el.addEventListener('pointerdown', e => { down = { x: e.clientX, y: e.clientY, t: Date.now() }; });
  el.addEventListener('pointerup', e => {
    if (!down || e.button !== 0) return;
    const moved = Math.hypot(e.clientX - down.x, e.clientY - down.y);
    if (moved < 4 && Date.now() - down.t < 500) showPick(e);
    down = null;
  });

  on('event', ev => {
    if (ev.Kind === 'look' && ev.Data.source !== 'user') { look = normal(ev.Data.look); apply(); syncPanels(); toast(`${ev.Data.source === 'chatgpt' ? 'ChatGPT' : 'Claude'} changed the 3D view.`, 'ok'); }
    // Light up what the AI is reading.
    if (ev.Kind === 'step') {
      const a = ev.Data.args || {};
      if (ev.Data.name === 'get_feature' && a.name) viewer.flash((n, h) => h.feature === a.name && (!a.component || n.name.split('/')[0] === a.component));
      if (ev.Data.name === 'list_features' && a.component) viewer.flash(n => n.name.split('/')[0] === a.component);
    }
  });
}

// The section slider's ink fill follows its thumb.
const fill = () => { const el = $('#section-at'); el.style.setProperty('--fill', `${el.value / 10}%`); };

// Where the cut is, in model millimetres (the percentage across the model when there is no model box yet).
function readout() {
  const s = look?.section, out = $('#section-value');
  if (!s) return;
  const box = viewer.modelBox, i = { x: 0, y: 1, z: 2 }[s.axis];
  let text = `${s.axis} = ${Math.round(s.at * 100)} %`;
  if (box && !box.isEmpty()) {
    const lo = box.min.getComponent(i), hi = box.max.getComponent(i);
    text = `${s.axis} = ${fmt(lo + (hi - lo) * s.at, hi - lo < 200 ? 1 : 0)} mm`;
  }
  out.textContent = text;
  $('#section-at').setAttribute('aria-valuetext', text);
}

// The sliding thumb of a segmented control (as in main.js).
function placeThumb(seg, animate = true) {
  const onBtn = seg?.querySelector('[aria-pressed="true"]'), th = seg?.querySelector('.seg__thumb');
  if (!onBtn || !th || !onBtn.offsetWidth) return;
  if (!animate || !th.style.width) th.style.transition = 'none';
  th.style.width = `${onBtn.offsetWidth}px`;
  th.style.transform = `translateX(${onBtn.offsetLeft}px)`;
  void th.offsetWidth;
  th.style.transition = '';
}

// For the chat: the layer and feature names the 3D view has, and lighting one up (a failed change names one).
export function featureNames() {
  if (!viewer || viewer.mode !== 'model') return [];
  const names = new Set(viewer.layers().map(l => l.key));
  for (const node of viewer.components || []) for (const h of node.children) if (h.userData.feature) names.add(h.userData.feature);
  return [...names];
}
export const flashFeature = name => viewer?.flash((n, h) => h.feature === name || (viewer.isPart ? (h.feature || h.body) : n.name.split('/')[0]) === name) || 0;

// For the command menu.
export const lookCommands = () => !look ? [] : [
  ...COLOURS.map(([k]) => ({ group: 'Look', label: { appearance: 'Color by SolidWorks appearance', part: 'Color by part or body', feature: 'Color by feature' }[k], icon: 'colors', run: () => { look.colour = k; apply(); syncPanels(); save(); } })),
  { group: 'Look', label: 'Layers: show, see-through or hide parts', icon: 'layers', run: () => { $('#layers-panel').hidden = false; renderLayers(); } },
  { group: 'Look', label: look.section ? 'Close the section' : 'Cut a section', icon: 'section', run: () => $('#look-section').click() },
  { group: 'Look', label: 'Show everything again', icon: 'eye', run: () => { look.layers = {}; apply(); syncPanels(); save(); } },
];

const normal = l => ({ colour: null, layers: {}, section: null, ...(l || {}) });

function toggle(sel) {
  const el = $(sel);
  el.hidden = !el.hidden;
  return !el.hidden;
}

// After a model scene loads: its saved look, or a sensible one (one colour everywhere → colour by feature/part).
export async function sceneLoaded() {
  try { look = normal(await api('/api/look')); } catch { look = normal(); }
  if (!look.colour) {
    const colours = new Set(viewer.layers().map(l => l.colour));
    look.colour = colours.size > 1 ? 'appearance' : viewer.isPart ? 'feature' : 'part';
    if (viewer.isPart && viewer.layers().length < 2) look.colour = 'appearance';
  }
  apply();
  syncPanels();
  // A change card that failed at a feature can now link to it.
  document.dispatchEvent(new CustomEvent('swa:scene-loaded'));
}

function apply() {
  if (!look) return;
  // "Isolate" from the AI: every other layer see-through.
  if (look.isolate?.length) {
    const keep = new Set(look.isolate);
    look.layers = Object.fromEntries(viewer.layers().filter(l => !keep.has(l.key)).map(l => [l.key, 'ghost']));
    delete look.isolate;
    save();
  }
  viewer.setLook({ colour: look.colour, layers: look.layers });
  viewer.setSection(look.section);
}

function setSection(sec, persist = true) {
  look.section = sec;
  viewer.setSection(sec);
  syncPanels();
  if (persist) save();
}

let saveTimer;
function save() {
  clearTimeout(saveTimer);
  const body = { colour: look.colour, layers: look.layers, section: look.section };
  saveTimer = setTimeout(() => api('/api/look', { look: body }).catch(() => { }), 300);
}

function syncPanels() {
  const s = look?.section;
  $('#look-section').classList.toggle('active', !!s);
  if (s) {
    $('#section-panel').hidden = false;
    $('#section-at').value = Math.round(s.at * 1000);
    fill();
    document.querySelectorAll('#section-panel [data-axis]').forEach(b => b.setAttribute('aria-pressed', b.dataset.axis === s.axis));
    placeThumb($('#section-seg'));
    readout();
    $('#section-flip').classList.toggle('active', !!s.flip);
    $('#section-flip').setAttribute('aria-pressed', !!s.flip);
  }
  const changed = Object.values(look?.layers || {}).some(v => v !== 'shown');
  $('#look-layers').classList.toggle('active', changed);
  if (!$('#layers-panel').hidden) renderLayers();
  renderMenu();
}

function renderMenu() {
  $('#look-menu').innerHTML = COLOURS.map(([k, label]) => `<button data-colour="${k}" class="${look?.colour === k ? 'chosen' : ''}">${esc(label)}</button>`).join('');
  $('#look-menu').querySelectorAll('[data-colour]').forEach(b => b.onclick = () => {
    look.colour = b.dataset.colour;
    $('#look-menu').hidden = true;
    apply(); syncPanels(); save();
  });
}

function renderLayers() {
  const list = viewer.layers();
  $('#layers-title').textContent = viewer.isPart ? `Features (${list.length})` : `Parts (${list.length})`;
  $('#layers-list').innerHTML = list.map(l => {
    const st = look.layers[l.key] || 'shown';
    return `<li class="${st}"><i style="background:#${l.colour.toString(16).padStart(6, '0')}"></i>
      <span class="name" title="${esc(l.key)}">${esc(l.key)}<small>${esc(TYPE[l.type] || l.type || '')}</small></span>
      <button class="state" data-key="${esc(l.key)}" title="${STATE_TIP[st]}" aria-label="${STATE_WORD[st]}">${icon(STATE_ICON[st])}</button>
      <button class="iso" data-key="${esc(l.key)}" title="Show only this; the rest see-through" aria-label="Show only ${esc(l.key)}">Only</button></li>`;
  }).join('');
  $('#layers-list').querySelectorAll('.state').forEach(b => b.onclick = () => {
    const k = b.dataset.key;
    const next = STATE_NEXT[look.layers[k] || 'shown'];
    if (next === 'shown') delete look.layers[k]; else look.layers[k] = next;
    apply(); syncPanels(); save();
  });
  $('#layers-list').querySelectorAll('.iso').forEach(b => b.onclick = () => isolate([b.dataset.key]));
}

function isolate(keys) {
  const keep = new Set(keys);
  look.layers = Object.fromEntries(viewer.layers().filter(l => !keep.has(l.key)).map(l => [l.key, 'ghost']));
  apply(); syncPanels(); save();
}

function showPick(e) {
  const box = $('#pick-info');
  const hit = viewer.pickAt(e.clientX, e.clientY);
  if (!hit) { box.hidden = true; return; }
  const f = hit.face;
  const title = viewer.isPart ? (hit.feature || hit.body) : hit.component;
  const sub = [viewer.isPart ? (TYPE[hit.type] || hit.type) : hit.feature && `feature ${hit.feature}`, f?.surface && `${f.surface} face`, hit.body && viewer.bodyCount > 1 && `body ${hit.body}`].filter(Boolean).join(' · ');
  const r = $('.viewport-wrap').getBoundingClientRect();
  const state = () => look.layers[hit.layer] || 'shown';
  box.innerHTML = `<b>${esc(title)}</b><span class="hint">${esc(sub)}</span>
    <div class="pick-vis"><div class="seg seg--sm" role="group" aria-label="Visibility"><span class="seg__thumb"></span>
      ${['shown', 'ghost', 'hidden'].map(k => `<button data-state="${k}" aria-pressed="${state() === k}">${STATE_WORD[k]}</button>`).join('')}</div>
      <button class="link" data-act="only" title="Show only this; the rest see-through">Only this</button></div>
    <div class="row-gap">${f ? '<button class="btn btn--soft btn--xs" data-act="datum">Make datum</button>' : ''}<button class="btn btn--ghost btn--xs" data-act="ask">Ask AI</button></div>`;
  box.style.left = box.style.top = '0px';   // measure at full width
  box.hidden = false;
  // Beside the pointer, kept inside the view.
  box.style.left = `${Math.max(8, Math.min(e.clientX - r.left + 12, r.width - box.offsetWidth - 8))}px`;
  box.style.top = `${Math.max(8, Math.min(e.clientY - r.top + 12, r.height - box.offsetHeight - 8))}px`;
  const seg = box.querySelector('.seg');
  placeThumb(seg, false);
  // Visibility changes keep the card open, so the choice can be changed back.
  seg.querySelectorAll('[data-state]').forEach(b => b.onclick = () => {
    if (b.dataset.state === 'shown') delete look.layers[hit.layer]; else look.layers[hit.layer] = b.dataset.state;
    seg.querySelectorAll('[data-state]').forEach(x => x.setAttribute('aria-pressed', x === b));
    placeThumb(seg);
    apply(); syncPanels(); save();
  });
  box.querySelectorAll('[data-act]').forEach(b => b.onclick = () => {
    const act = b.dataset.act;
    box.hidden = true;
    if (act === 'only') return isolate([hit.layer]);
    if (act === 'datum') {
      api('/api/pick', { component: hit.component, body: f.body, index: f.i, point: [hit.point.x, hit.point.y, hit.point.z].map(v => +v.toFixed(4)) })
        .then(p => ctx.addDatum(p)).catch(err => toast(err.message, 'error'));
      return;
    }
    if (act === 'ask') {
      ctx.setTab('chat');
      const what = viewer.isPart ? `the feature "${hit.feature}"` : `the component "${hit.component}"${hit.feature ? ` (feature "${hit.feature}")` : ''}`;
      $('#chat-input').value = `About ${what}${f?.surface ? `, the ${f.surface} face I clicked` : ''}: `;
      $('#chat-input').focus();
    }
  });
}
