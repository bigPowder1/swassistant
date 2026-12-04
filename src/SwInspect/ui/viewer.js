// The 3D view of the part or assembly open in SolidWorks (three.js). Shows the exported geometry in its SolidWorks
// colours, split per body and per feature so the Look panel can colour, ghost, hide or isolate them; a section
// plane, face picking, named datums, the camera views and the overlay that draws a SolidWorks dimension.
// Units are millimetres in the model's own frame.
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/OrbitControls.js';
import { CSS2DRenderer, CSS2DObject } from 'three/addons/CSS2DRenderer.js';
import { DimensionOverlay } from './dimension.js';
import { hex, isDark } from './theme.js';

// Base64 from the server, or an array already decoded (a preview regrouped in the page).
export function decode(b64, Type = Float32Array) {
  if (typeof b64 !== 'string') return b64;
  const bin = atob(b64);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return new Type(bytes.buffer);
}

// Colours for "colour by part / feature": the six accents (sky and clay first), then softer versions of them.
const PALETTE = [0x3a8be0, 0xb5714a, 0x3f9b68, 0x8468d6, 0xd49a2e, 0xd65a78, 0x8cb9ec, 0xd3a68c, 0x8cc3a4, 0xb5a4e6, 0xe6c482, 0xe69aac];

// Splits one exported group into a geometry per owning feature (by the per-triangle face ids), so features can be
// coloured, hidden or ghosted on their own. Without face ids (older exports) the group stays whole.
function splitByFeature(g, positions, normals, faceTable) {
  if (!g.faces || !faceTable) return [{ feature: null, type: null, positions, normals, faceIds: null }];
  const ids = decode(g.faces, Int32Array);
  const buckets = new Map();
  for (let t = 0; t < ids.length; t++) {
    const f = faceTable[ids[t]]?.feature || '(body)';
    if (!buckets.has(f)) buckets.set(f, []);
    buckets.get(f).push(t);
  }
  return [...buckets].map(([feature, tris]) => {
    const pos = new Float32Array(tris.length * 9), nrm = new Float32Array(tris.length * 9), fid = new Int32Array(tris.length);
    tris.forEach((t, i) => { pos.set(positions.subarray(t * 9, t * 9 + 9), i * 9); nrm.set(normals.subarray(t * 9, t * 9 + 9), i * 9); fid[i] = ids[t]; });
    return { feature, type: faceTable[fid[0]]?.type, positions: pos, normals: nrm, faceIds: fid };
  });
}

function rowMajor(m) {
  return new THREE.Matrix4().set(...m);
}

export class Viewer {
  constructor(el) {
    this.el = el;
    this.renderer = new THREE.WebGLRenderer({ antialias: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
    this.renderer.localClippingEnabled = true;
    this.renderer.setClearColor(hex('--bg'));
    el.appendChild(this.renderer.domElement);

    this.labels = new CSS2DRenderer();
    this.labels.domElement.style.position = 'absolute';
    this.labels.domElement.style.inset = '0';
    this.labels.domElement.style.pointerEvents = 'none';
    el.appendChild(this.labels.domElement);

    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(28, 1, 50, 200000);
    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.12;

    this.scene.add(new THREE.HemisphereLight(0xffffff, 0x30343c, 1.6));
    const sun = new THREE.DirectionalLight(0xffffff, 1.6);
    sun.position.set(-3000, 8000, -6000);
    this.scene.add(sun);
    const fill = new THREE.DirectionalLight(0xffffff, 0.6);
    fill.position.set(4000, 2000, 8000);
    this.scene.add(fill);

    this.base = new THREE.Group();       // the loaded SolidWorks scene
    this.dims = new THREE.Group();       // dimension overlay
    this.scene.add(this.base, this.dims);
    this.dimension = new DimensionOverlay(this);

    this.clipPlanes = [];   // the section plane, when there is one (shared by every model material)
    this.edgeMaterial = new THREE.LineBasicMaterial({ color: 0x0b0d11, transparent: true, opacity: 0.55, clippingPlanes: this.clipPlanes });
    this.ghostEdgeMaterial = new THREE.LineBasicMaterial({ color: 0x8b93a5, transparent: true, opacity: 0.12, depthWrite: false, clippingPlanes: this.clipPlanes });
    this.flashMaterial = new THREE.MeshStandardMaterial({ color: 0x3a8be0, emissive: 0x1f5fae, emissiveIntensity: 0.6, roughness: 0.5, side: THREE.DoubleSide, clippingPlanes: this.clipPlanes });
    this.materials = new Map();

    const grid = new THREE.GridHelper(30000, 60, 0x2a303c, 0x1b2029);
    grid.material.transparent = true;
    this.scene.add(grid);
    this.grid = grid;
    this.applyTheme();

    new ResizeObserver(() => this.resize()).observe(el);
    this.resize();
    this.frameHooks = [];
    const loop = () => {
      this.stepFlight();
      this.controls.update();
      for (const f of this.frameHooks) f();
      this.dimension.frame();
      this.renderer.render(this.scene, this.camera);
      this.labels.render(this.scene, this.camera);
      requestAnimationFrame(loop);
    };
    loop();
  }

  resize() {
    const w = this.el.clientWidth, h = this.el.clientHeight;
    this.renderer.setSize(w, h);
    this.labels.setSize(w, h);
    this.camera.aspect = w / Math.max(h, 1);
    this.camera.updateProjectionMatrix();
  }

  material(colour, opts = {}) {
    const key = `${colour}|${JSON.stringify(opts)}`;
    if (!this.materials.has(key)) {
      this.materials.set(key, new THREE.MeshStandardMaterial({
        color: colour, roughness: 0.62, metalness: 0.08, side: THREE.DoubleSide,
        polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1, ...opts,
      }));
    }
    return this.materials.get(key);
  }

  // The view sits on the sheet: its background and grid follow the light / dark tokens.
  applyTheme() {
    this.renderer.setClearColor(hex('--bg'));
    const dark = isDark();
    this.grid.material.color.setHex(dark ? 0xffffff : 0x0b0b0c);
    this.grid.material.opacity = dark ? 0.07 : 0.08;
    this.edgeMaterial.color.setHex(dark ? 0x000000 : 0x0b0b0c);
    this.dimension?.applyTheme?.();
  }

  // --- Loading a SolidWorks scene ------------------------------------------------------------

  // data: the exported scene (/api/scene/active): meshes, and the components that place them. mode is 'model'.
  setScene(data, mode = 'model') {
    const sameModel = data.assembly === this.modelName && this.mode === mode;
    if (!sameModel) this.framed = false;
    this.mode = mode;
    this.modelName = data.assembly;
    this.base.clear();
    // The same model again (a live preview): its dimensions stay up until they're redrawn on the new geometry.
    if (!sameModel) this.clearDimension();
    this.geometries = new Map();
    this.components = [];
    this.palette = {};

    for (const [key, mesh] of Object.entries(data.meshes)) {
      const groups = mesh.groups.flatMap(g => {
        const positions = decode(g.positions), normals = decode(g.normals);
        return splitByFeature(g, positions, normals, mesh.faces).map(p => {
          const geo = new THREE.BufferGeometry();
          geo.setAttribute('position', new THREE.BufferAttribute(p.positions, 3));
          geo.setAttribute('normal', new THREE.BufferAttribute(p.normals, 3));
          geo.computeBoundingBox();
          return { body: g.body, colour: g.colour, opacity: g.opacity, feature: p.feature, type: p.type, faceIds: p.faceIds, geo, edges: new THREE.EdgesGeometry(geo, 28) };
        });
      });
      const box = new THREE.Box3();
      groups.forEach(g => box.union(g.geo.boundingBox));
      this.geometries.set(key, { groups, box, faces: mesh.faces });
    }

    for (const c of data.components) {
      const mesh = this.geometries.get(c.mesh);
      if (!mesh) continue;
      const node = new THREE.Group();
      node.matrixAutoUpdate = false;
      node.matrix.copy(rowMajor(c.matrix));
      node.userData = { name: c.name, mesh: c.mesh, colour: c.colour, opacity: c.opacity };
      for (const g of mesh.groups) {
        const holder = new THREE.Group();
        holder.add(new THREE.Mesh(g.geo, this.material(parseInt((g.colour || '#B4BAC6').slice(1), 16))), new THREE.LineSegments(g.edges, this.edgeMaterial));
        holder.userData = { body: g.body, colour: g.colour, opacity: g.opacity, feature: g.feature, type: g.type, faceIds: g.faceIds, faces: mesh.faces };
        node.add(holder);
      }
      this.base.add(node);
      this.components.push(node);
    }
    this.applyLook();
    this.modelBox = new THREE.Box3().setFromObject(this.base);
    if (!this.modelBox.isEmpty()) {
      // Grid just under the model, sized to it; near/far planes to suit small parts as well as large assemblies.
      const size = this.modelBox.getSize(new THREE.Vector3()).length();
      const centre = this.modelBox.getCenter(new THREE.Vector3());
      this.grid.position.set(centre.x, this.modelBox.min.y - size * 0.002, centre.z);
      this.grid.scale.setScalar(Math.max(size * 4, 100) / 30000);
      this.camera.near = Math.max(size / 2000, 0.05);
      this.camera.far = size * 200;
    } else {
      this.grid.position.set(0, 0, 0);
      this.grid.scale.setScalar(1);
      this.camera.near = 50;
      this.camera.far = 200000;
    }
    this.camera.updateProjectionMatrix();
    if (!this.framed) {
      this.setView('iso');
      this.framed = true;
    }
  }

  // --- Dimension overlay -----------------------------------------------------------------------

  clearDimension() {
    this.dimension.clear();
  }

  // A SolidWorks dimension on the open model (from /api/dimension: points in mm, model space), drawn where
  // SolidWorks places it, with extension lines to what it measures. A linear one is moved out to stand clear of
  // the part. key: one of several shown at once.
  showModelDimension(key, d, label) {
    if (!d?.found || this.mode !== 'model') { this.dimension.remove(key); return; }
    const v = p => new THREE.Vector3(p[0], p[1], p[2]);
    const ext = (d.Ext || []).map(([p, q]) => [v(p), v(q)]);
    let spec = { a: v(d.a), b: v(d.b), ext };
    if (d.Path) { spec.path = d.Path.map(v); spec.arrows = d.Kind === 'radial' || d.Kind === 'diameter' ? 'end' : 'both'; }
    else if (d.Kind === 'linear' && ext.length === 2) spec = this.clearOfPart(ext[0][0], ext[1][0], spec.a, spec.b) || spec;
    this.dimension.put(key, spec, label);
  }

  hideModelDimension(key) { this.dimension.remove(key); }
  modelDimensions() { return this.dimension.keys(); }

  // A linear dimension between measured points p0 and p1 whose line SolidWorks draws through a and b: the side it
  // stands off to (n, from the points towards the line), where SolidWorks has it, and how far the part reaches
  // that way along the stretch the dimension spans (so the line can be moved out past it).
  clearOfPart(p0, p1, a, b) {
    const u = p1.clone().sub(p0);
    const len = u.length();
    if (len < 1e-6) return null;
    u.normalize();
    const flat = w => w.addScaledVector(u, -w.dot(u));
    let n = flat(a.clone().sub(p0));
    if (n.length() < 1e-3 * len) {
      // SolidWorks has it right on the points: stand off away from the middle of the part.
      const box = this.modelBox;
      n = box && !box.isEmpty() ? flat(p0.clone().add(p1).multiplyScalar(0.5).sub(box.getCenter(new THREE.Vector3()))) : new THREE.Vector3();
      if (n.length() < 1e-6) n = flat(new THREE.Vector3(0, 1, 0));
      if (n.length() < 1e-6) n = flat(new THREE.Vector3(1, 0, 0));
    }
    n.normalize();
    const offset = a.clone().sub(p0).dot(n);
    // The part's furthest point along n, among the vertices between the two points (a little beyond them).
    const lo = -0.05 * len, hi = 1.05 * len;
    let clear = Math.max(0, p1.clone().sub(p0).dot(n));
    const w = new THREE.Vector3();
    for (const node of this.components || []) {
      node.updateMatrixWorld();
      for (const h of node.children) for (const m of h.children) {
        if (!m.isMesh || m.userData.cap) continue;
        const pos = m.geometry.attributes.position, mat = m.matrixWorld;
        for (let i = 0; i < pos.count; i++) {
          w.fromBufferAttribute(pos, i).applyMatrix4(mat).sub(p0);
          const along = w.dot(u);
          if (along < lo || along > hi) continue;
          const out = w.dot(n);
          if (out > clear) clear = out;
        }
      }
    }
    return { p0: p0.clone(), p1: p1.clone(), n, offset, clear };
  }

  // --- Views -----------------------------------------------------------------------------------

  // Frames the whole model from the front ('side'), in 3D ('iso') or from the top.
  setView(name) {
    const box = this.modelBox && !this.modelBox.isEmpty() ? this.modelBox : new THREE.Box3(new THREE.Vector3(-100, -100, -100), new THREE.Vector3(100, 100, 100));
    const dirs = { side: [[0, 0, 1], [0, 1, 0]], iso: [[1, 1, 1], [0, 1, 0]], top: [[0, 1, 0], [0, 0, -1]] };
    const [d, up] = dirs[name] || dirs.iso;
    const f = this.framing(box, new THREE.Vector3(...d), new THREE.Vector3(...up), 1.15);
    this.camera.up.copy(f.up);
    this.camera.position.copy(f.position);
    this.controls.target.copy(f.target);
    this.camera.lookAt(f.target);
    this.controls.update();
  }

  onFrame(fn) { this.frameHooks.push(fn); }

  cameraState() {
    return { position: this.camera.position.clone(), target: this.controls.target.clone(), up: this.camera.up.clone() };
  }

  // Camera state looking along -dir (dir points from the target towards the camera) with the given up,
  // as close as it can be while all of box stays in view (margin > 1 leaves a border).
  framing(box, dir, up, margin = 1.05, aspect = this.camera.aspect) {
    const centre = box.getCenter(new THREE.Vector3());
    const d = dir.clone().normalize();
    const right = new THREE.Vector3().crossVectors(up, d).normalize();
    const trueUp = new THREE.Vector3().crossVectors(d, right);
    const tanV = Math.tan(THREE.MathUtils.degToRad(this.camera.fov) / 2), tanH = tanV * aspect;
    let dist = 0;
    for (const x of [box.min.x, box.max.x]) for (const y of [box.min.y, box.max.y]) for (const z of [box.min.z, box.max.z]) {
      const p = new THREE.Vector3(x, y, z).sub(centre);
      const towards = p.dot(d);
      dist = Math.max(dist, Math.abs(p.dot(right)) * margin / tanH + towards, Math.abs(p.dot(trueUp)) * margin / tanV + towards);
    }
    return { position: centre.clone().addScaledVector(d, dist), target: centre, up: trueUp };
  }

  // Animated camera move (eased; turns around the target rather than cutting through the model).
  flyTo(state, ms = 400) {
    const from = this.cameraState();
    this.flight = { from, to: state, t0: performance.now(), ms };
    this.controls.enabled = false;
  }

  stepFlight() {
    const f = this.flight;
    if (!f) return;
    const raw = Math.min(1, (performance.now() - f.t0) / f.ms);
    const t = raw < 0.5 ? 4 * raw * raw * raw : 1 - Math.pow(-2 * raw + 2, 3) / 2;
    const target = f.from.target.clone().lerp(f.to.target, t);
    const o0 = f.from.position.clone().sub(f.from.target), o1 = f.to.position.clone().sub(f.to.target);
    const r = THREE.MathUtils.lerp(o0.length(), o1.length(), t);
    const turn = new THREE.Quaternion().setFromUnitVectors(o0.clone().normalize(), o1.clone().normalize());
    const dir = o0.clone().normalize().applyQuaternion(new THREE.Quaternion().slerp(turn, t));
    this.camera.position.copy(target).addScaledVector(dir, r);
    const up = f.from.up.clone().lerp(f.to.up, t);
    this.camera.up.copy(up.lengthSq() > 1e-6 ? up.normalize() : f.to.up);
    this.controls.target.copy(target);
    this.camera.lookAt(target);
    if (raw >= 1) {
      this.camera.up.copy(f.to.up);
      this.flight = null;
      this.controls.enabled = true;
    }
  }


  // --- Look, for any model: colour by SolidWorks appearance / part / feature; every part (assembly) or feature
  // (part) shown, see-through or hidden; a section plane; picking faces.

  get isPart() {
    const c = this.components || [];
    return c.length === 1 && c[0].userData.mesh === c[0].userData.name;
  }

  get bodyCount() {
    return new Set((this.components || []).flatMap(n => n.children.map(h => `${n.userData.name}|${h.userData.body}`))).size;
  }

  layerKey(node, holder) {
    return this.isPart ? (holder.userData.feature || holder.userData.body || 'Body') : node.userData.name.split('/')[0];
  }

  // The layers the user can set: parts of an assembly, features of a part, with their colour in the current look.
  layers() {
    const out = new Map();
    for (const node of this.components || []) for (const h of node.children) {
      const key = this.layerKey(node, h);
      if (!out.has(key)) out.set(key, { key, type: this.isPart ? h.userData.type : 'component', colour: this.lookColour(node, h), triangles: 0 });
      out.get(key).triangles += h.children[0]?.geometry?.attributes.position.count / 3 || 0;
    }
    return [...out.values()];
  }

  setLook(look) {
    this.look = { colour: 'appearance', layers: {}, ...look };
    this.applyLook();
  }

  lookColour(node, h) {
    const mode = this.look?.colour || 'appearance';
    if (mode === 'part') return this.paletteColour(mode, this.isPart ? h.userData.body : node.userData.name.split('/')[0]);
    if (mode === 'feature') return this.paletteColour(mode, h.userData.feature || h.userData.body);
    const explicit = h.userData.faceIds && h.userData.faces?.[h.userData.faceIds[0]]?.colour;
    const c = !explicit && node.userData.colour ? node.userData.colour : h.userData.colour || '#B4BAC6';
    return parseInt(c.slice(1), 16);
  }

  // Colours handed out in tree order, so neighbouring features differ.
  paletteColour(mode, key) {
    const map = this.palette[mode] || (this.palette[mode] = new Map());
    if (!map.has(key)) map.set(key, map.size);
    return PALETTE[map.get(key) % PALETTE.length];
  }

  lookMaterial(colour, opacity, ghost) {
    const section = this.clipPlanes.length > 0;
    const key = `look|${colour}|${opacity}|${ghost}|${section}`;
    if (!this.materials.has(key)) {
      const see = ghost || opacity < 1;
      this.materials.set(key, new THREE.MeshStandardMaterial({
        color: colour, roughness: 0.62, metalness: 0.08, side: section ? THREE.FrontSide : THREE.DoubleSide,
        transparent: see, opacity: ghost ? Math.min(opacity, 0.16) : opacity, depthWrite: !see,
        polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1, clippingPlanes: this.clipPlanes,
      }));
    }
    return this.materials.get(key);
  }

  capMaterial(colour) {
    const key = `cap|${colour}`;
    if (!this.materials.has(key)) {
      const c = new THREE.Color(colour).multiplyScalar(0.55);
      this.materials.set(key, new THREE.MeshBasicMaterial({ color: c, side: THREE.BackSide, clippingPlanes: this.clipPlanes }));
    }
    return this.materials.get(key);
  }

  applyLook() {
    if (this.mode !== 'model') return;
    const layers = this.look?.layers || {};
    const section = this.clipPlanes.length > 0;
    for (const node of this.components || []) for (const h of node.children) {
      const state = layers[this.layerKey(node, h)] || 'shown';
      const [mesh, edges] = h.children;
      const colour = this.lookColour(node, h);
      const opacity = (this.look?.colour || 'appearance') === 'appearance' ? (h.userData.opacity ?? node.userData.opacity ?? 1) : 1;
      h.visible = state !== 'hidden';
      mesh.material = this.lookMaterial(colour, opacity, state === 'ghost');
      edges.material = state === 'ghost' ? this.ghostEdgeMaterial : this.edgeMaterial;
      // Section caps: the back faces seen through the cut, drawn flat in a darker shade, read as the cut face.
      let cap = h.children[2];
      if (section && state === 'shown' && !cap) { cap = new THREE.Mesh(mesh.geometry, this.capMaterial(colour)); cap.userData.cap = true; h.add(cap); }
      if (cap) { cap.visible = section && state === 'shown'; cap.material = this.capMaterial(colour); }
    }
  }

  // sec: {axis: 'x'|'y'|'z', at: 0..1 across the model, flip} or null.
  setSection(sec) {
    this.section = sec;
    this.clipPlanes.length = 0;
    if (sec && this.modelBox && !this.modelBox.isEmpty()) {
      const i = { x: 0, y: 1, z: 2 }[sec.axis];
      const n = new THREE.Vector3().setComponent(i, sec.flip ? 1 : -1);
      const at = this.modelBox.min.getComponent(i) + (this.modelBox.max.getComponent(i) - this.modelBox.min.getComponent(i)) * sec.at;
      this.clipPlanes.push(new THREE.Plane(n, sec.flip ? -at : at));
    }
    for (const m of this.materials.values()) m.needsUpdate = true;
    this.applyLook();
  }

  // What is under the pointer: component, body, feature and face. See-through layers and cut-away parts are skipped.
  pickAt(clientX, clientY) {
    if (this.mode !== 'model') return null;
    const r = this.renderer.domElement.getBoundingClientRect();
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2((clientX - r.left) / r.width * 2 - 1, -(clientY - r.top) / r.height * 2 + 1), this.camera);
    const meshes = [];
    for (const node of this.components || []) for (const h of node.children)
      if (h.visible && h.children[0] && !h.children[0].material.transparent) meshes.push(h.children[0]);
    for (const hit of ray.intersectObjects(meshes, false)) {
      if (this.clipPlanes.some(p => p.distanceToPoint(hit.point) < 0)) continue;
      const h = hit.object.parent, node = h.parent;
      const faceId = h.userData.faceIds?.[hit.faceIndex];
      return {
        component: this.isPart ? null : node.userData.name, layer: this.layerKey(node, h), body: h.userData.body,
        feature: h.userData.feature, type: h.userData.type, face: faceId != null ? h.userData.faces?.[faceId] : null,
        point: hit.point.clone(), normal: hit.face?.normal.clone().transformDirection(hit.object.matrixWorld),
      };
    }
    return null;
  }

  // Named datums from the parameter sheet: a dot and a label where each was picked.
  setDatums(list) {
    if (!this.datumGroup) { this.datumGroup = new THREE.Group(); this.scene.add(this.datumGroup); }
    for (const o of [...this.datumGroup.children]) { o.traverse(x => x.element?.remove()); this.datumGroup.remove(o); }
    if (this.mode !== 'model') return;
    const size = this.modelBox && !this.modelBox.isEmpty() ? this.modelBox.getSize(new THREE.Vector3()).length() * 0.005 : 3;
    for (const d of list || []) {
      if (!d.Point) continue;
      const dot = new THREE.Mesh(new THREE.SphereGeometry(size, 16, 12), new THREE.MeshBasicMaterial({ color: d.Fixed ? hex('--warn') : hex('--sky'), depthTest: false }));
      dot.renderOrder = 10;
      dot.position.set(...d.Point);
      const el = document.createElement('div');
      el.className = `datum-label ${d.Fixed ? 'fixed' : ''}`;
      el.textContent = d.Label;
      const label = new CSS2DObject(el);
      dot.add(label);
      this.datumGroup.add(dot);
    }
  }

  // Briefly lights up what the AI is looking at (a feature, or a component).
  flash(match) {
    if (this.mode !== 'model') return 0;
    let n = 0;
    for (const node of this.components || []) for (const h of node.children) {
      if (!match(node.userData, h.userData)) continue;
      h.children[0].material = this.flashMaterial;
      h.visible = true;
      n++;
    }
    if (n) { clearTimeout(this.flashTimer); this.flashTimer = setTimeout(() => this.applyLook(), 2500); }
    return n;
  }
}
