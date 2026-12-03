// The dimension shown for the parameter being edited, drawn like a drawing dimension: the two measured
// edges picked out, extension lines, a dimension line with arrowheads, and the value beside it (never on
// top of it). Widths and arrowheads are sized in screen pixels, so it reads the same at any zoom. When
// the dimension is too short to read in the main view, a magnified detail view of it opens in a corner,
// like a detail view on a drawing.
import * as THREE from 'three';
import { hex } from './theme.js';

const PX = { line: 2, ext: 1.25, feature: 3.5, halo: 1.6, arrow: 13, arrowHalf: 4.5, overshoot: 7, label: 8 };
const COLOUR = { dim: 0x3a8be0, feature: 0xd49a2e, halo: 0xffffff };   // sky, sun, and the sheet behind them
const DETAIL_BELOW = 0.3;   // detail view when the dimension spans less than this share of the view width

export class DimensionOverlay {
  constructor(viewer) {
    this.viewer = viewer;
    this.halo = new Strokes(COLOUR.halo, 0.7, 30);
    this.feature = new Strokes(COLOUR.feature, 1, 31);
    this.line = new Strokes(COLOUR.dim, 1, 32);
    this.group = new THREE.Group();
    this.group.add(this.halo.mesh, this.feature.mesh, this.line.mesh);
    this.group.visible = false;
    viewer.dims.add(this.group);
    this.enabled = true;   // the view selector turns the detail view off while it's open

    const el = viewer.el;
    this.label = element('div', 'dim-label', el);
    this.detail = element('div', 'detail', el);
    this.canvas = element('canvas', '', this.detail);
    element('div', 'detail-title', this.detail).textContent = 'Detail';
    this.detailLabel = element('div', 'dim-label', this.detail);
    this.ctx = this.canvas.getContext('2d');
    this.camera = new THREE.PerspectiveCamera(viewer.camera.fov, 1, 10, 200000);
    this.corner = null;
    this.hide();
  }

  // Lines in sky, the measured edges in sun, and a halo in the colour of the sheet so they read on any model.
  applyTheme() {
    this.halo.mesh.material.color.setHex(hex('--bg'));
    this.line.mesh.material.color.setHex(hex('--sky'));
    this.feature.mesh.material.color.setHex(hex('--sun'));
  }

  // spec: { a, b: ends of the dimension line; ext: [[feature point, a or b]]; features: [[p, q]] edges;
  // optional path: the dimension line when it isn't straight (an angle's arc, a radius's leader from a to b),
  // arrows: 'both' (default) or 'end' (a leader points at b only) }.
  set(spec, html) {
    this.spec = { features: [], ext: [], ...spec };
    spec = this.spec;
    this.group.visible = true;
    this.label.innerHTML = this.detailLabel.innerHTML = html;
    const box = new THREE.Box3().setFromPoints([spec.a, spec.b, ...spec.ext.flat(), ...(spec.path || [])]);
    const size = box.getSize(new THREE.Vector3());
    this.region = box.expandByScalar(Math.max(size.x, size.y) * 0.35 + 120);
  }

  clear() {
    this.spec = null;
    this.group.visible = false;
    this.hide();
  }

  hide() {
    this.label.hidden = this.detail.hidden = true;
  }

  // Called every frame before the main render. Renders the detail view first (it borrows the main
  // canvas, then copies the picture out), then lays the dimension out for the main camera.
  frame() {
    if (!this.spec) return;
    const v = this.viewer, W = v.el.clientWidth, H = v.el.clientHeight;
    const pa = screen(this.spec.a, v.camera, W, H), pb = screen(this.spec.b, v.camera, W, H);
    const short = Math.hypot(pa.x - pb.x, pa.y - pb.y) < DETAIL_BELOW * W;
    const detail = this.enabled && short && W > 520 && H > 360;
    if (detail) this.renderDetail(W, H);
    this.detail.hidden = !detail;
    this.label.hidden = detail;
    this.draw(v.camera, H);
    if (!detail) this.place(this.label, v.camera, W, H);
  }

  renderDetail(W, H) {
    const v = this.viewer, r = v.renderer, dpr = r.getPixelRatio();
    // Where the dimension is in the main view.
    const pts = boxCorners(this.region).map(p => screen(p, v.camera, W, H));
    const xs = pts.map(p => p.x), ys = pts.map(p => p.y);
    const cx = (Math.min(...xs) + Math.max(...xs)) / 2, cy = (Math.min(...ys) + Math.max(...ys)) / 2;
    const rad = Math.max(24, Math.max(Math.max(...xs) - Math.min(...xs), Math.max(...ys) - Math.min(...ys)) * 0.55);

    // The detail view goes in whichever corner is furthest from it and clear of it.
    const w = Math.round(Math.min(460, Math.max(280, W * 0.34))), h = Math.round(w * 0.62);
    const spot = { x0: cx - rad, y0: cy - rad, x1: cx + rad, y1: cy + rad };
    const corners = {
      tl: { x: 14, y: 60 }, tr: { x: W - 14 - w, y: 60 },
      br: { x: W - 14 - w, y: H - 14 - h }, bl: { x: 14, y: H - 58 - h },
    };
    const clear = c => c.x > spot.x1 + 8 || c.x + w < spot.x0 - 8 || c.y > spot.y1 + 8 || c.y + h < spot.y0 - 8;
    const dist = c => Math.hypot(c.x + w / 2 - cx, c.y + h / 2 - cy);
    if (!this.corner || !clear(corners[this.corner])) {
      const order = Object.keys(corners).sort((p, q) => (clear(corners[q]) - clear(corners[p])) || dist(corners[q]) - dist(corners[p]));
      this.corner = order[0];
    }
    const at = corners[this.corner];
    Object.assign(this.detail.style, { left: `${at.x}px`, top: `${at.y}px`, width: `${w}px`, height: `${h}px` });
    if (this.canvas.width !== Math.round(w * dpr) || this.canvas.height !== Math.round(h * dpr)) {
      this.canvas.width = Math.round(w * dpr);
      this.canvas.height = Math.round(h * dpr);
    }

    // Same direction as the main view, closed in on the dimension.
    const cam = this.camera;
    cam.fov = v.camera.fov;
    cam.aspect = w / h;
    cam.updateProjectionMatrix();
    const dir = v.camera.position.clone().sub(v.controls.target).normalize();
    const s = v.framing(this.region, dir, v.camera.up.clone(), 1, cam.aspect);
    cam.position.copy(s.position);
    cam.up.copy(s.up);
    cam.lookAt(s.target);
    cam.updateMatrixWorld();

    this.draw(cam, h);
    r.setViewport(0, 0, w, h);
    r.setScissor(0, 0, w, h);
    r.setScissorTest(true);
    r.render(v.scene, cam);
    // The picture is still in the drawing buffer until this frame is shown.
    const src = r.domElement;
    this.ctx.drawImage(src, 0, src.height - this.canvas.height, this.canvas.width, this.canvas.height, 0, 0, this.canvas.width, this.canvas.height);
    r.setScissorTest(false);
    r.setViewport(0, 0, W, H);
    this.place(this.detailLabel, cam, w, h);
  }

  // Builds the strokes for one camera (heightPx: height of the view it renders into).
  draw(camera, heightPx) {
    const { a, b, ext, features } = this.spec;
    camera.updateMatrixWorld();
    const eye = camera.position, fwd = camera.getWorldDirection(new THREE.Vector3());
    const tan = Math.tan(THREE.MathUtils.degToRad(camera.fov) / 2);
    const mmPerPx = p => (2 * Math.max(p.clone().sub(eye).dot(fwd), 1) * tan) / heightPx;
    const toEye = p => eye.clone().sub(p).normalize();
    [this.halo, this.feature, this.line].forEach(s => s.reset());

    const stroke = (p, q, px, target) => {
      const d = q.clone().sub(p);
      if (d.lengthSq() < 1e-4) return;
      const mid = p.clone().add(q).multiplyScalar(0.5), k = mmPerPx(mid);
      const side = d.clone().cross(toEye(mid)).normalize();
      const u = d.normalize();
      target.quad(p, q, side, (px / 2) * k);
      const e = u.multiplyScalar(PX.halo * k);
      this.halo.quad(p.clone().sub(e), q.clone().add(e), side, (px / 2 + PX.halo) * k);
    };
    const arrow = (tip, d) => {
      const k = mmPerPx(tip);
      const side = d.clone().cross(toEye(tip)).normalize();
      const base = tip.clone().addScaledVector(d, -PX.arrow * k);
      this.line.tri(tip, base.clone().addScaledVector(side, PX.arrowHalf * k), base.clone().addScaledVector(side, -PX.arrowHalf * k));
      const hb = base.clone().addScaledVector(d, -PX.halo * k), ht = tip.clone().addScaledVector(d, PX.halo * 1.6 * k), hw = (PX.arrowHalf + PX.halo * 1.4) * k;
      this.halo.tri(ht, hb.clone().addScaledVector(side, hw), hb.clone().addScaledVector(side, -hw));
    };

    for (const [p, q] of features) stroke(p, q, PX.feature, this.feature);
    for (const [from, to] of ext) {
      const d = to.clone().sub(from);
      if (d.length() < 1) continue;
      stroke(from, to.clone().addScaledVector(d.normalize(), PX.overshoot * mmPerPx(to)), PX.ext, this.line);
    }
    if (this.spec.path) {
      // A bent dimension line: strokes along it, arrowheads pointing along its ends.
      const path = this.spec.path;
      for (let i = 1; i < path.length; i++) stroke(path[i - 1], path[i], PX.line, this.line);
      const n = path.length;
      if (n >= 2) {
        arrow(path[n - 1], path[n - 1].clone().sub(path[n - 2]).normalize());
        if (this.spec.arrows !== 'end') arrow(path[0], path[0].clone().sub(path[1]).normalize());
      }
      [this.halo, this.feature, this.line].forEach(s => s.commit());
      return;
    }
    // Arrows inside the extension lines when there's room, outside pointing in when there isn't.
    const u = b.clone().sub(a).normalize();
    const lenPx = a.distanceTo(b) / mmPerPx(a.clone().add(b).multiplyScalar(0.5));
    if (lenPx > 2 * PX.arrow + 14) {
      stroke(a, b, PX.line, this.line);
      arrow(a, u.clone().negate());
      arrow(b, u);
    } else {
      const reach = PX.arrow + 14;
      stroke(a.clone().addScaledVector(u, -reach * mmPerPx(a)), b.clone().addScaledVector(u, reach * mmPerPx(b)), PX.line, this.line);
      arrow(a, u);
      arrow(b, u.clone().negate());
    }
    [this.halo, this.feature, this.line].forEach(s => s.commit());
  }

  // The value sits just past the dimension line, on the side away from the measured features.
  place(el, camera, W, H) {
    const { a, b, ext, path, arrows } = this.spec;
    if (path && arrows === 'end') {
      // A leader: the value sits at its tail, away from the arrow.
      const pa = screen(a, camera, W, H), pb = screen(b, camera, W, H);
      if (pa.behind) { el.hidden = true; return; }
      el.hidden = false;
      let dx = pa.x - pb.x, dy = pa.y - pb.y;
      const n = Math.hypot(dx, dy) || 1;
      dx /= n; dy /= n;
      const off = PX.label + Math.abs(dx) * el.offsetWidth / 2 + Math.abs(dy) * el.offsetHeight / 2;
      el.style.left = `${pa.x + dx * off}px`;
      el.style.top = `${pa.y + dy * off}px`;
      return;
    }
    const at = path ? path[Math.floor(path.length / 2)] : a.clone().add(b).multiplyScalar(0.5);
    const mid = screen(at, camera, W, H);
    if (mid.behind) { el.hidden = true; return; }
    el.hidden = false;
    let dx = 0, dy = 0;
    for (const [from, to] of ext) {
      const p = screen(from, camera, W, H), q = screen(to, camera, W, H);
      const n = Math.hypot(q.x - p.x, q.y - p.y);
      if (n > 0.5) { dx += (q.x - p.x) / n; dy += (q.y - p.y) / n; }
    }
    const pa = screen(a, camera, W, H), pb = screen(b, camera, W, H);
    if (Math.hypot(dx, dy) < 0.3) { dx = -(pb.y - pa.y); dy = pb.x - pa.x; }   // no extension lines: beside the line
    const n = Math.hypot(dx, dy) || 1;
    dx /= n; dy /= n;
    const off = PX.overshoot + PX.label + Math.abs(dx) * el.offsetWidth / 2 + Math.abs(dy) * el.offsetHeight / 2;
    el.style.left = `${mid.x + dx * off}px`;
    el.style.top = `${mid.y + dy * off}px`;
  }
}

// A batch of flat triangles (ribbons and arrowheads) rewritten every frame; always drawn on top.
class Strokes {
  constructor(colour, opacity, order) {
    this.capacity = 512;   // triangles
    this.positions = new Float32Array(this.capacity * 9);
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(this.positions, 3).setUsage(THREE.DynamicDrawUsage));
    this.mesh = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({
      color: colour, transparent: true, opacity, depthTest: false, depthWrite: false, side: THREE.DoubleSide,
    }));
    this.mesh.renderOrder = order;
    this.mesh.frustumCulled = false;
    this.count = 0;
  }

  reset() { this.count = 0; }

  tri(p, q, r) {
    if (this.count >= this.capacity) return;
    this.positions.set([p.x, p.y, p.z, q.x, q.y, q.z, r.x, r.y, r.z], this.count * 9);
    this.count++;
  }

  quad(p, q, side, half) {
    const s = side.clone().multiplyScalar(half);
    const p0 = p.clone().add(s), p1 = p.clone().sub(s), q0 = q.clone().add(s), q1 = q.clone().sub(s);
    this.tri(p0, p1, q1);
    this.tri(p0, q1, q0);
  }

  commit() {
    const geo = this.mesh.geometry;
    geo.attributes.position.needsUpdate = true;
    geo.setDrawRange(0, this.count * 3);
  }
}

function screen(p, camera, W, H) {
  const v = p.clone().project(camera);
  return { x: (v.x + 1) / 2 * W, y: (1 - v.y) / 2 * H, behind: v.z > 1 };
}

function boxCorners(b) {
  const out = [];
  for (const x of [b.min.x, b.max.x]) for (const y of [b.min.y, b.max.y]) for (const z of [b.min.z, b.max.z]) out.push(new THREE.Vector3(x, y, z));
  return out;
}

function element(tag, cls, parent) {
  const el = document.createElement(tag);
  if (cls) el.className = cls;
  parent.appendChild(el);
  return el;
}
