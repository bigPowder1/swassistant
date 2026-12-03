// The SolidWorks-style view selector: press Space and the view pulls back to show a see-through cube
// around the model. Each face, edge and corner of the cube is a view direction; click one and the
// camera turns to look from there. Esc (or Space again) puts the view back as it was.
import * as THREE from 'three';
import { CSS2DObject } from 'three/addons/CSS2DRenderer.js';
import { hex } from './theme.js';

// SolidWorks' standard views: Front looks from +Z, Right from +X, Top from +Y.
const NAMES = {
  z: { 1: 'Front', [-1]: 'Back' },
  x: { 1: 'Right', [-1]: 'Left' },
  y: { 1: 'Top', [-1]: 'Bottom' },
};


export class ViewSelector {
  // box: the region a chosen view is framed on (THREE.Box3, assembly mm). The cube itself surrounds
  // the whole model, as in SolidWorks.
  constructor(viewer, box, hint) {
    this.viewer = viewer;
    this.box = box;
    this.hint = hint;
    this.group = new THREE.Group();
    this.group.visible = false;
    this.regions = [];
    this.labels = [];
    viewer.scene.add(this.group);

    const dom = viewer.renderer.domElement;
    this.raycaster = new THREE.Raycaster();
    dom.addEventListener('pointermove', e => this.onMove(e));
    dom.addEventListener('pointerdown', e => { this.down = { x: e.clientX, y: e.clientY, t: performance.now() }; });
    dom.addEventListener('pointerup', e => this.onUp(e));
    viewer.onFrame(() => this.update());
  }

  get active() { return this.group.visible; }

  // A chamfered cube around the model, as in SolidWorks: 6 square faces, 12 bevelled edges and 8
  // triangular corners, each one a view direction.
  build(around) {
    const c = around.getCenter(new THREE.Vector3());
    const size = around.getSize(new THREE.Vector3());
    const h = Math.max(size.x, size.y, size.z) / 2 * 1.08;
    const a = h * 0.74;   // half-width of a face square; the rest is chamfer
    this.centre = c;
    this.half = h;
    this.model = around;
    const COLOUR = hex('--sky');
    const lineMat = new THREE.LineBasicMaterial({ color: COLOUR, transparent: true, opacity: 0.5, depthTest: false });
    for (const i of [-1, 0, 1]) for (const j of [-1, 0, 1]) for (const k of [-1, 0, 1]) {
      if (!i && !j && !k) continue;
      const corners = chamferPolygon([i, j, k], h, a).map(p => p.add(c));
      const geo = new THREE.BufferGeometry().setFromPoints(corners.slice(1, -1).flatMap((p, n) => [corners[0], p, corners[n + 2]]));
      const mat = new THREE.MeshBasicMaterial({ color: COLOUR, transparent: true, opacity: 0.06, depthWrite: false, side: THREE.DoubleSide });
      const mesh = new THREE.Mesh(geo, mat);
      mesh.renderOrder = 20;
      mesh.userData = { dir: new THREE.Vector3(i, j, k), name: viewName(i, j, k) };
      const outline = new THREE.LineLoop(new THREE.BufferGeometry().setFromPoints(corners), lineMat);
      outline.renderOrder = 21;
      mesh.add(outline);
      this.group.add(mesh);
      this.regions.push(mesh);
      // Face panels carry their name.
      if (Math.abs(i) + Math.abs(j) + Math.abs(k) === 1) {
        const div = document.createElement('div');
        div.className = 'cube-label';
        div.textContent = mesh.userData.name;
        const label = new CSS2DObject(div);
        label.position.set(c.x + i * h, c.y + j * h, c.z + k * h);
        label.userData.normal = new THREE.Vector3(i, j, k);
        label.visible = false;   // CSS2DRenderer only looks at the label itself, not its group
        this.group.add(label);
        this.labels.push(label);
      }
    }
  }

  toggle() { this.active ? this.close(true) : this.open(); }

  // Pull back (keeping the current direction) until the whole cube is in view.
  open() {
    if (this.active) return;
    const v = this.viewer;
    if (!this.regions.length) {
      const model = new THREE.Box3().setFromObject(v.base);
      this.build(model.isEmpty() ? this.box : model);
    }
    this.saved = v.cameraState();
    // The cube, its labels and the hint need the whole view: the Layers panel, the face card and the colours menu
    // close; the Section panel (the cut stays) steps aside until the selector closes.
    for (const id of ['layers-panel', 'pick-info', 'look-menu']) { const el = document.getElementById(id); if (el) el.hidden = true; }
    v.el.closest('.viewport-wrap')?.classList.add('is-choosing-view');
    this.group.visible = true;
    v.dimension.enabled = false;
    this.labels.forEach(l => (l.visible = true));
    const dir = v.camera.position.clone().sub(v.controls.target).normalize();
    const cube = new THREE.Box3().setFromCenterAndSize(this.centre, new THREE.Vector3(1, 1, 1).multiplyScalar(this.half * 2));
    v.flyTo(v.framing(cube, dir, v.camera.up.clone(), 1.15), 350);
    this.setHint('Click a face, edge or corner to view from there · drag to turn · Esc to cancel');
  }

  close(restore) {
    if (!this.active) return;
    this.group.visible = false;
    this.viewer.el.closest('.viewport-wrap')?.classList.remove('is-choosing-view');
    this.viewer.dimension.enabled = true;
    this.labels.forEach(l => (l.visible = false));
    this.setHover(null);
    this.setHint(null);
    if (restore && this.saved) this.viewer.flyTo(this.saved, 300);
  }

  choose(region) {
    const d = region.userData.dir.clone().normalize();
    const pureY = !region.userData.dir.x && !region.userData.dir.z;
    // Looking straight down or up, as SolidWorks does: the front at the bottom of the Top view, at the top of the Bottom view.
    const up = pureY ? new THREE.Vector3(0, 0, region.userData.dir.y > 0 ? -1 : 1) : new THREE.Vector3(0, 1, 0);
    this.close(false);
    // Fit the whole model as seen from that direction.
    this.viewer.flyTo(this.viewer.framing(this.model || this.box, d, up, 1.08), 450);
  }

  pickDir(i, j, k) {
    const region = this.regions.find(r => r.userData.dir.equals(new THREE.Vector3(i, j, k)));
    if (region) this.choose(region);
  }

  onMove(e) {
    if (!this.active || e.buttons) return;
    this.setHover(this.pick(e));
  }

  onUp(e) {
    if (!this.active || !this.down) return;
    const moved = Math.hypot(e.clientX - this.down.x, e.clientY - this.down.y);
    this.down = null;
    if (moved > 5) return;   // that was a drag to turn the view
    const hit = this.pick(e);
    if (hit) this.choose(hit);
  }

  pick(e) {
    const rect = this.viewer.renderer.domElement.getBoundingClientRect();
    const p = new THREE.Vector2(((e.clientX - rect.left) / rect.width) * 2 - 1, -((e.clientY - rect.top) / rect.height) * 2 + 1);
    this.raycaster.setFromCamera(p, this.viewer.camera);
    return this.raycaster.intersectObjects(this.regions, false)[0]?.object || null;
  }

  setHover(region) {
    if (this.hover === region) return;
    if (this.hover) this.hover.material.opacity = 0.05;
    this.hover = region;
    if (region) region.material.opacity = 0.32;
    this.viewer.renderer.domElement.style.cursor = region ? 'pointer' : '';
    if (this.active) this.setHint(region ? region.userData.name : 'Click a face, edge or corner to view from there · drag to turn · Esc to cancel');
  }

  setHint(text) {
    if (!this.hint) return;
    this.hint.hidden = !text;
    if (text) this.hint.textContent = text;
  }

  // Only the labels of faces turned towards the camera are shown.
  update() {
    if (!this.active) return;
    const toCam = this.viewer.camera.position.clone().sub(this.centre).normalize();
    for (const l of this.labels) l.element.style.opacity = l.userData.normal.dot(toCam) > 0.15 ? '1' : '0';
  }
}

// Outline of one region of a chamfered cube (half-size h, face squares of half-width a), in order
// round the polygon. dir has one, two or three non-zero components: face, edge or corner.
function chamferPolygon(dir, h, a) {
  const axes = [0, 1, 2].filter(n => dir[n]);
  const free = [0, 1, 2].filter(n => !dir[n]);
  const point = vals => new THREE.Vector3(...vals);
  if (axes.length === 1) {
    const [A] = axes, [B, C] = free;
    return [[-a, -a], [a, -a], [a, a], [-a, a]].map(([b, cc]) => {
      const v = [0, 0, 0]; v[A] = dir[A] * h; v[B] = b; v[C] = cc; return point(v);
    });
  }
  if (axes.length === 2) {
    const [A, B] = axes, [C] = free;
    const v = (pa, pb, pc) => { const r = [0, 0, 0]; r[A] = dir[A] * pa; r[B] = dir[B] * pb; r[C] = pc; return point(r); };
    return [v(h, a, -a), v(h, a, a), v(a, h, a), v(a, h, -a)];
  }
  return [0, 1, 2].map(n => point([0, 1, 2].map(m => dir[m] * (m === n ? h : a))));
}

function viewName(i, j, k) {
  return [NAMES.z[k], NAMES.x[i], NAMES.y[j]].filter(Boolean).join(' · ');
}
