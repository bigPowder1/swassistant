// SwAssistant's page: the sidebar (logo, search, sections, SolidWorks and AI status, theme), and one sheet with the
// 3D view of whatever is open beside the selected panel (parameter sheet or chat).
import * as THREE from 'three';
import { $, api, on, startLive, status } from './api.js';
import { Viewer, decode } from './viewer.js';
import { ViewSelector } from './viewselector.js';
import { initConnect, openConnect } from './connect.js';
import { initParams, openDatum, redrawDatums, redrawDims } from './params.js';
import { initChat } from './chat.js';
import { initStatus, openSees } from './status.js';
import { initLook, sceneLoaded, lookCommands } from './look.js';
import { initCmd, addSource } from './cmd.js';
import { initApp } from './app.js';
import { cubeSvg, scanCubes, react, sleep, spin } from './cube.js';
import { toggleTheme, onTheme } from './theme.js';

$('#logo').innerHTML = cubeSvg(28);
document.querySelectorAll('.empty-cube').forEach(el => el.innerHTML = cubeSvg(44));
scanCubes();

const viewer = new Viewer($('#viewport'));
// The cube fits the loaded model (this box is only its starting size).
const selector = new ViewSelector(viewer, new THREE.Box3(new THREE.Vector3(-100, -100, -100), new THREE.Vector3(100, 100, 100)), $('#view-hint'));
onTheme(() => viewer.applyTheme());

const TABS = { params: 'Parameters', chat: 'Chat' };
const ui = {
  tab: 'params',
  scene: null,         // 'model' when the viewer shows one
  modelKey: null,      // path of the model the viewer shows
  activeModel: null,   // status.model
  realScene: null,     // the model as it is in SolidWorks (kept while a preview is shown)
  previewing: false,   // the viewer shows values that aren't in SolidWorks yet
};

// The cover over the 3D view; busy: something is on its way (the cube in the middle spins), else a message.
export function loading(text, busy = true) {
  $('#loading').classList.toggle('hidden', !text);
  if (text) $('#loading-text').textContent = text;
  spin($('#loading'), !!text && busy);
}

// The active part or assembly, as it is in SolidWorks.
function wantedScene() {
  return ui.activeModel && ui.activeModel.type !== 'drawing' ? 'model' : null;
}

async function syncScene(force) {
  const want = wantedScene();
  placeThumb($('#view-seg'));
  if (want === 'model') {
    const key = ui.activeModel.path;
    if (ui.scene === 'model' && ui.modelKey === key && !force) return;
    ui.scene = 'model';
    ui.modelKey = key;
    loading(`Reading ${ui.activeModel.title} from SolidWorks`);
    try {
      const scene = await api('/api/scene/active');
      if (ui.modelKey !== key) return;   // switched again meanwhile
      ui.realScene = scene;
      ui.previewing = false;
      previewBadge(null);
      viewer.setScene(scene, 'model');
      markView('iso');   // models open in 3D
      await sceneLoaded();
      redrawDatums();
      redrawDims();
      loading(null);
    } catch (e) {
      loading(`Couldn't show the model: ${e.message}`, false);
    }
    return;
  }
  ui.scene = null;
  ui.modelKey = null;
  loading(status?.solidworks?.connected === false ? 'SolidWorks isn\'t running. Start it and open a part or assembly, and it appears here.'
    : ui.activeModel?.type === 'drawing' ? 'This is a drawing. Open the part or assembly to see it here.'
    : 'Open a part or assembly in SolidWorks and it appears here.', false);
}

export function setTab(tab, loadScene = true) {
  if (!TABS[tab]) tab = 'params';
  ui.tab = tab;
  document.body.dataset.tab = tab;
  document.querySelectorAll('.nav [data-tab]').forEach(b => b.dataset.tab === tab ? b.setAttribute('aria-current', 'page') : b.removeAttribute('aria-current'));
  for (const t of Object.keys(TABS)) $(`#tab-${t}`).hidden = t !== tab;
  if (tab === 'chat') $('#chat-badge').hidden = true;
  panelWidth(+(recall(`swa-panel-${tab}`) || PANEL.def));
  set3d(recall(`swa-3d-${tab}`) !== 'off');
  title();
  if (loadScene) syncScene();
}

// The live preview (params.js asks): the model with values that aren't in SolidWorks yet, built in a hidden copy.
// A part comes whole; an assembly sends only its changed parts, swapped into the model already shown.
// null puts the model as it is in SolidWorks back. The camera stays where it is.
async function showPreview(scene, note) {
  if (ui.scene !== 'model' || !ui.realScene) return false;
  if (!scene) {
    previewBadge(null);
    if (!ui.previewing) return true;
    ui.previewing = false;
    viewer.setScene(ui.realScene, 'model');
  } else {
    // Preview meshes carry face ids but no face table; they borrow the real model's, so features keep their layers.
    const real = ui.realScene.meshes, only = Object.values(real).length === 1 ? Object.values(real)[0] : null;
    const meshes = Object.fromEntries(Object.entries(scene.meshes).map(([k, m]) => [k, withFaceTable(m, real[k] || (scene.partial ? null : only))]));
    const data = scene.partial
      ? { ...ui.realScene, meshes: { ...real, ...meshes } }
      : { ...scene, meshes, assembly: ui.realScene.assembly };
    ui.previewing = true;
    viewer.setScene(data, 'model');
    previewBadge(note || 'Preview · not in SolidWorks yet');
  }
  await sceneLoaded();
  redrawDatums();
  redrawDims();
  return true;
}

// A preview mesh (one group, a face index per triangle) regrouped like the real one: by body and colour, with the
// real mesh's face table. Only when the face count is the same and every flat face is still flat (the faces
// are in the same order); otherwise the mesh stays as it came (one body, no layers).
function withFaceTable(mesh, real) {
  const table = real?.faces, g = mesh?.groups?.[0];
  if (!table || mesh.faces || !g?.faces || mesh.groups.length !== 1 || mesh.faceCount !== table.length) return mesh;
  const pos = decode(g.positions), nrm = decode(g.normals), ids = decode(g.faces, Int32Array);
  const first = new Map();   // face -> its first triangle's normal
  for (let t = 0; t < ids.length; t++) {
    if (table[ids[t]]?.surface !== 'plane') continue;
    const n = triNormal(pos, t), f = first.get(ids[t]);
    if (!n) continue;
    if (!f) first.set(ids[t], n);
    else if (Math.abs(n[0] * f[0] + n[1] * f[1] + n[2] * f[2]) < 0.995) return mesh;
  }
  const opacity = new Map(real.groups.map(r => [`${r.body}|${r.colour}`, r.opacity]));
  const buckets = new Map();
  for (let t = 0; t < ids.length; t++) {
    const face = table[ids[t]], key = `${face.body}|${face.colour || g.colour}`;
    if (!buckets.has(key)) buckets.set(key, { body: face.body, colour: face.colour || g.colour, tris: [] });
    buckets.get(key).tris.push(t);
  }
  const groups = [...buckets.values()].map(b => {
    const p = new Float32Array(b.tris.length * 9), n = new Float32Array(b.tris.length * 9), f = new Int32Array(b.tris.length);
    b.tris.forEach((t, i) => { p.set(pos.subarray(t * 9, t * 9 + 9), i * 9); n.set(nrm.subarray(t * 9, t * 9 + 9), i * 9); f[i] = ids[t]; });
    return { body: b.body, colour: b.colour, opacity: opacity.get(`${b.body}|${b.colour}`) ?? null, positions: p, normals: n, faces: f };
  });
  return { ...mesh, groups, faces: table };
}

function triNormal(p, t) {
  const o = t * 9, ax = p[o + 3] - p[o], ay = p[o + 4] - p[o + 1], az = p[o + 5] - p[o + 2];
  const bx = p[o + 6] - p[o], by = p[o + 7] - p[o + 1], bz = p[o + 8] - p[o + 2];
  const x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx, l = Math.hypot(x, y, z);
  return l > 1e-9 ? [x / l, y / l, z / l] : null;
}

function previewBadge(text) {
  const b = $('#preview-badge');
  b.hidden = !text;
  if (text) b.textContent = text;
}

// Per-viewer conveniences (panel width, 3D shown or hidden per tab); the page works without them.
const recall = k => { try { return localStorage.getItem(k); } catch { return null; } };
const remember = (k, v) => { try { v ? localStorage.setItem(k, v) : localStorage.removeItem(k); } catch { } };

// Shows or hides the 3D view (the panel then takes the sheet).
function set3d(on) {
  document.body.classList.toggle('no3d', !on);
  document.querySelectorAll('.toggle-3d').forEach(b => {
    b.setAttribute('aria-pressed', on);
    b.title = on ? 'Hide the 3D view' : 'Show the 3D view';
    b.setAttribute('aria-label', b.title);
    b.querySelector('use').setAttribute('href', on ? '#i-cube' : '#i-cube-off');
  });
  if (on) placeThumb($('#view-seg'), false);
}

// The divider between the 3D view and the panel: drag (or arrow keys) to resize, double-click to reset.
// Each tab keeps its own width, so the chat can be wide while the parameter sheet stays narrow.
const PANEL = { min: 320, def: 380 };
function panelWidth(w) {
  const work = $('.work');
  const max = Math.max(PANEL.min, (work?.clientWidth || 1200) - 320);
  const v = Math.round(Math.min(max, Math.max(PANEL.min, w)));
  work?.style.setProperty('--panel-w', `${v}px`);
  return v;
}
function wireDivider() {
  const d = $('#divider');
  let startX = 0, startW = 0;
  const move = e => panelWidth(startW + (startX - e.clientX));
  const up = () => {
    d.classList.remove('dragging'); document.body.classList.remove('dragging-divider');
    removeEventListener('pointermove', move); removeEventListener('pointerup', up);
    remember(`swa-panel-${ui.tab}`, String(parseInt(getComputedStyle($('.work')).getPropertyValue('--panel-w')) || PANEL.def));
  };
  d.addEventListener('pointerdown', e => {
    e.preventDefault();
    startX = e.clientX; startW = $('.inspector').getBoundingClientRect().width;
    d.classList.add('dragging'); document.body.classList.add('dragging-divider');
    addEventListener('pointermove', move); addEventListener('pointerup', up);
  });
  d.addEventListener('dblclick', () => { panelWidth(PANEL.def); remember(`swa-panel-${ui.tab}`, ''); });
  d.addEventListener('keydown', e => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    const w = panelWidth($('.inspector').getBoundingClientRect().width + (e.key === 'ArrowLeft' ? 24 : -24));
    remember(`swa-panel-${ui.tab}`, String(w));
  });
  addEventListener('resize', () => panelWidth(+(recall(`swa-panel-${ui.tab}`) || PANEL.def)));
}

// The segmented control's thumb sits under the pressed option.
function placeThumb(seg, animate = true) {
  const onBtn = seg?.querySelector('[aria-pressed="true"]'), th = seg?.querySelector('.seg__thumb');
  if (!onBtn || !th || !onBtn.offsetWidth) return;
  if (!animate) th.style.transition = 'none';
  th.style.width = `${onBtn.offsetWidth}px`;
  th.style.transform = `translateX(${onBtn.offsetLeft}px)`;
  if (!animate) { void th.offsetWidth; th.style.transition = ''; }
}

// Marks a view as current in the control, without moving the camera.
function markView(view) {
  document.querySelectorAll('[data-view]').forEach(x => x.setAttribute('aria-pressed', x.dataset.view === view));
  placeThumb($('#view-seg'));
}

function setView(view) {
  markView(view);
  viewer.setView(view);
}

function title(s = status) {
  if (!s || s.offline) return;
  const m = s.model;
  const h1 = $('#screen-title'), sub = $('#screen-sub');
  if (!s.solidworks?.connected) { h1.textContent = 'SolidWorks isn\'t running'; sub.textContent = 'Start SolidWorks and open a part or assembly.'; return; }
  if (!m) { h1.textContent = 'No model open'; sub.textContent = 'Open a part or assembly in SolidWorks.'; return; }
  h1.textContent = m.title;
  const bits = [m.type === 'assembly' ? 'Assembly' : m.type === 'drawing' ? 'Drawing' : 'Part'];
  const scan = s.scan && s.scan.Title === m.title ? s.scan : null;
  if (scan?.Units) bits.push(scan.Units);
  if (s.sheet?.rows) bits.push(`${s.sheet.rows} parameter${s.sheet.rows === 1 ? '' : 's'}`);
  if (s.sheet?.rules) bits.push(`${s.sheet.rules} rule${s.sheet.rules === 1 ? '' : 's'}`);
  sub.textContent = bits.join(' · ');
}

function wire() {
  document.querySelectorAll('.nav [data-tab]').forEach(b => b.onclick = () => setTab(b.dataset.tab));
  document.addEventListener('swa:tab', e => setTab(e.detail));
  document.querySelectorAll('[data-view]').forEach(b => b.onclick = () => setView(b.dataset.view));
  addEventListener('resize', () => placeThumb($('#view-seg'), false));
  $('#view-selector').onclick = e => { e.currentTarget.blur(); selector.toggle(); };
  $('#reload-model').onclick = () => syncScene(true);
  $('#theme-toggle').onclick = toggleTheme;
  document.querySelectorAll('.toggle-3d').forEach(b => b.onclick = () => { set3d(document.body.classList.contains('no3d')); remember(`swa-3d-${ui.tab}`, document.body.classList.contains('no3d') ? 'off' : ''); });
  wireDivider();
  // Space opens the view selector, as in SolidWorks; Esc puts the view back.
  document.addEventListener('keydown', e => {
    const onControl = e.target.closest?.('button, a, summary, input, select, textarea, label, [contenteditable], [role=option], [tabindex]:not(canvas)');
    if (document.querySelector('dialog[open]:modal') || onControl) return;
    if (e.code === 'Space' && !e.repeat) {
      e.preventDefault();
      selector.toggle();
    } else if (e.code === 'Escape' && selector.active) {
      selector.close(true);
    }
  });
  initCmd();
  addSource(() => [
    ...Object.entries(TABS).map(([k, label]) => ({ group: 'Go to', label, icon: k, run: () => setTab(k) })),
    { group: 'Model', label: 'What the AI can see', icon: 'eye', run: () => openSees() },
    { group: 'Model', label: 'Read the model from SolidWorks again', icon: 'refresh', run: () => syncScene(true) },
    { group: 'Model', label: 'Pick a view from the cube', hint: 'Space', icon: 'views', run: () => selector.toggle() },
    ...[['side', 'Front view'], ['iso', '3D view'], ['top', 'Top view']].map(([v, label]) => ({ group: 'Model', label, icon: 'views', run: () => setView(v) })),
    ...lookCommands(),
    { group: 'AI', label: 'Connect your AI', icon: 'chat', run: openConnect },
    { group: 'App', label: 'Switch between light and dark', icon: 'theme', run: toggleTheme },
  ]);
}

async function start() {
  wire();
  panelWidth(+(recall(`swa-panel-${ui.tab}`) || PANEL.def));
  set3d(recall(`swa-3d-${ui.tab}`) !== 'off');
  placeThumb($('#view-seg'), false);
  loading('Connecting to SolidWorks');
  try {
    await api('/api/status');
  } catch (e) {
    loading('SwAssistant isn\'t running. Start it again, then reload this page.', false);
    sleep(true);
    return;
  }

  initStatus();
  initApp();
  initConnect();
  initParams({ viewer, setTab, isModelScene: () => ui.scene === 'model', showPreview, previewBadge });
  initChat({ setTab });
  initLook(viewer, { setTab, addDatum: openDatum });

  on('status', s => {
    sleep(!!s.offline || !s.solidworks?.connected);
    if (s.offline) return;
    const m = s.model;
    const changed = !ui.seen || (m?.path || null) !== (ui.activeModel?.path || null) || (m?.type !== ui.activeModel?.type);
    ui.seen = true;
    ui.activeModel = m;
    const major = parseInt(s.solidworks?.version, 10);
    $('#template-name').textContent = s.solidworks?.connected ? `For SolidWorks${major > 20 ? ` ${1992 + major}` : ''}` : 'SolidWorks not connected';
    title(s);
    if (changed) syncScene();
  });
  on('event', ev => {
    if (ev.Kind === 'proposal') {
      // An applied (or undone) change rebuilt the model: show the new geometry. The cube nods, or shakes if it failed.
      if ((ev.Data.status === 'applied' || ev.Data.status === 'undone') && ui.scene === 'model') syncScene(true);
      if (ev.Data.status === 'applied') react('happy');
      if (ev.Data.status === 'failed') react('shake');
    }
  });

  await startLive();
  // A link can open a tab directly: …/#chat, #params.
  const want = location.hash.slice(1);
  if (want === 'chat' || want === 'params') setTab(want);
  // First visit: pick an AI.
  const s = await api('/api/status');
  let later = false;
  try { later = localStorage.getItem('swa-connect-later') === '1'; } catch { }
  if (!s.ai.route && !later) openConnect();
}

start();
