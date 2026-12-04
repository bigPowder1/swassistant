// The living detail: SwAssistant's logo is a little view cube of frosted glass. The whole cube turns (it never
// deforms) so its near corner points at the pointer, it glances around when left alone, nods when a change goes
// into SolidWorks, shakes its head when one fails, hops and turns a quarter when clicked, spins while something
// is loading, and goes still and grey while SolidWorks isn't connected.
//
// It is drawn in 3D: the eight corners of a cube are turned and projected every frame, the faces are shaded by a
// light from the upper left, and the faces behind show through the front ones, blurred, as through frosted glass.
const still = matchMedia('(prefers-reduced-motion: reduce)');
const SIZE = 7.2;          // half the cube's edge, in viewBox units (the viewBox is 32 across)
const DEPTH = 7;           // perspective: the eye's distance in half-edges
const TILT = 0.42;         // how far the corner turns towards the pointer, in radians
const LIGHT = norm([-0.45, 0.78, 0.55]);
const V = [];
for (const x of [-1, 1]) for (const y of [-1, 1]) for (const z of [-1, 1]) V.push([x, y, z]);
const at = (x, y, z) => V.findIndex(v => v[0] === x && v[1] === y && v[2] === z);
// Each face's corners in order around it, and its outward normal.
const FACES = [
  { n: [1, 0, 0], v: [at(1, -1, -1), at(1, 1, -1), at(1, 1, 1), at(1, -1, 1)] },
  { n: [-1, 0, 0], v: [at(-1, -1, -1), at(-1, -1, 1), at(-1, 1, 1), at(-1, 1, -1)] },
  { n: [0, 1, 0], v: [at(-1, 1, -1), at(-1, 1, 1), at(1, 1, 1), at(1, 1, -1)] },
  { n: [0, -1, 0], v: [at(-1, -1, -1), at(1, -1, -1), at(1, -1, 1), at(-1, -1, 1)] },
  { n: [0, 0, 1], v: [at(-1, -1, 1), at(1, -1, 1), at(1, 1, 1), at(-1, 1, 1)] },
  { n: [0, 0, -1], v: [at(-1, -1, -1), at(-1, 1, -1), at(1, 1, -1), at(1, -1, -1)] },
];
// Resting pose: looking down the diagonal from the (1, 1, 1) corner with the top face up (the classic view cube).
const REST = (() => {
  const d = norm([1, 1, 1]), up = norm(sub([0, 1, 0], scale(d, d[1])));
  return [cross(up, d), up, d];   // rows: screen right, screen up, towards the eye
})();

let uid = 0;
export const cubeSvg = (size, cls = '') => {
  const id = `cube${++uid}`;
  return `<svg class="cube ${cls}" data-cube width="${size}" height="${size}" viewBox="0 0 32 32" aria-hidden="true">
  <defs>
    <filter id="${id}-frost" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation=".75"/></filter>
    <linearGradient id="${id}-gloss" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="#fff" stop-opacity=".62"/><stop offset=".5" stop-color="#fff" stop-opacity=".1"/><stop offset="1" stop-color="#fff" stop-opacity="0"/>
    </linearGradient>
  </defs>
  <g class="cube-body"><g class="cube-back" filter="url(#${id}-frost)"></g><g class="cube-front"></g></g></svg>`;
};

const cubes = [];
let target = null, raf = 0, lastMove = Date.now();

// The cube's turn this frame, as a 3x3 matrix (rows) from cube space to screen space.
function pose(c, now) {
  // Spinning: quarter turns about the cube's own vertical axis, each easing out ("quick and physical").
  let yaw = c.yaw;
  if (c.spin) {
    const t = (now - c.spin) / 650, k = Math.floor(t), f = t - k;
    yaw = c.yaw0 + (k + 1 - Math.pow(1 - f, 3)) * Math.PI / 2;
    c.yaw = yaw;
  }
  let m = mul(REST, rotY(yaw));
  // Reactions turn it in screen space: a nod about the horizontal, a head-shake about the vertical.
  if (c.react) {
    const t = (now - c.react.t0) / c.react.ms;
    if (t >= 1) c.react = null;
    else if (c.react.kind === 'happy') m = mul(rotX(-0.42 * Math.sin(t * Math.PI) * (1 - t * 0.3)), m);
    else if (c.react.kind === 'shake') m = mul(rotY(0.38 * Math.sin(t * Math.PI * 3) * (1 - t)), m);
  }
  // Then the corner turns towards the pointer: a rotation taking the eye axis to (x, y) off it.
  const len = Math.hypot(c.x, c.y);
  if (len > 1e-4) m = mul(rotAxis([-c.y / len, c.x / len, 0], len), m);
  return m;
}

function draw(c, now) {
  const m = pose(c, now);
  const p = V.map(v => {
    const q = apply(m, v), k = DEPTH / (DEPTH - q[2]);
    return [16 + q[0] * SIZE * k, 16 - q[1] * SIZE * k, q[2]];
  });
  const faces = FACES.map((f, i) => {
    const n = apply(m, f.n);
    return { i, n, z: f.v.reduce((s, j) => s + p[j][2], 0) / 4, d: 'M' + f.v.map(j => `${p[j][0].toFixed(2)} ${p[j][1].toFixed(2)}`).join('L') + 'Z' };
  }).sort((a, b) => a.z - b.z);
  const back = [], front = [];
  for (const f of faces) {
    const shade = Math.max(0, dot(f.n, LIGHT)), b = 0.2 + 0.8 * shade;
    // Lit faces lean to white, faces turned away lean to ink; always the cube's own hue.
    const fill = b >= 0.5 ? `color-mix(in srgb,var(--cube-hue) ${Math.round(100 - (b - 0.5) * 110)}%,var(--fixed-white))`
      : `color-mix(in srgb,var(--cube-hue) ${Math.round(100 - (0.5 - b) * 70)}%,var(--fixed-ink))`;
    (f.n[2] > 0 ? front : back).push(f.n[2] > 0
      ? `<path class="face" d="${f.d}" style="fill:${fill}"/><path class="gloss" d="${f.d}" fill="url(#${c.id}-gloss)" style="opacity:${(0.35 + 0.65 * shade).toFixed(2)}"/>`
      : `<path class="face" d="${f.d}" style="fill:${fill}"/>`);
  }
  c.back.innerHTML = back.join('');
  c.front.innerHTML = front.join('');
}

function frame(now) {
  raf = 0;
  let moving = false;
  for (const c of cubes) {
    const b = c.el.getBoundingClientRect();
    let tx = 0, ty = 0;
    if (target && b.width && !still.matches && !c.spin && !c.el.classList.contains('is-asleep')) {
      const dx = target.x - (b.left + b.width / 2), dy = target.y - (b.top + b.height / 2);
      const d = Math.hypot(dx, dy) || 1, k = Math.min(1, d / (b.width * 1.2 + 40));
      tx = dx / d * TILT * k; ty = -dy / d * TILT * k;   // a near pointer turns it less
    }
    // Back to a resting quarter turn once a spin ends.
    if (!c.spin && Math.abs(c.yaw - c.rest) > 1e-3) { c.yaw += (c.rest - c.yaw) * 0.16; moving = true; }
    c.x += (tx - c.x) * 0.16; c.y += (ty - c.y) * 0.16;
    if (Math.abs(tx - c.x) + Math.abs(ty - c.y) > 0.002 || c.spin || c.react) moving = true;
    draw(c, now);
  }
  if (moving) kick();
}
const kick = () => { if (!raf) raf = requestAnimationFrame(frame); };
const look = point => { target = point; kick(); };

addEventListener('pointermove', e => { lastMove = Date.now(); look({ x: e.clientX, y: e.clientY }); }, { passive: true });
document.documentElement.addEventListener('pointerleave', () => look(null));

// Resting: after a few quiet seconds, glance somewhere and come back.
setInterval(() => {
  if (Date.now() - lastMove < 5000 || !cubes.length) return;
  const b = cubes[0].el.getBoundingClientRect();
  const a = Math.random() * Math.PI * 2;
  look({ x: b.left + b.width / 2 + Math.cos(a) * 200, y: b.top + b.height / 2 + Math.sin(a) * 200 });
  setTimeout(() => { if (Date.now() - lastMove >= 5000) look(null); }, 900);
}, 4200);

// Finds cubes on the page (call again after adding one).
export function scanCubes() {
  for (const el of document.querySelectorAll('[data-cube]')) {
    if (cubes.some(c => c.el === el)) continue;
    const id = el.querySelector('filter').id.replace(/-frost$/, '');
    const c = { el, id, back: el.querySelector('.cube-back'), front: el.querySelector('.cube-front'), x: 0, y: 0, yaw: 0, rest: 0, spin: 0, react: null };
    cubes.push(c);
    draw(c, performance.now());
    el.addEventListener('click', () => react('hop'));
  }
  for (let i = cubes.length - 1; i >= 0; i--) if (!cubes[i].el.isConnected) cubes.splice(i, 1);
}

// 'happy' (a nod), 'shake' (an error) or 'hop' (a click: a hop and a quarter turn).
export function react(kind) {
  if (still.matches) return;
  const now = performance.now();
  for (const c of cubes) {
    if (kind === 'hop') {
      c.el.classList.remove('is-hop');
      void c.el.getBoundingClientRect();   // restart the animation
      c.el.classList.add('is-hop');
      if (!c.spin) c.rest += Math.PI / 2;
    } else c.react = { kind, t0: now, ms: kind === 'happy' ? 650 : 520 };
  }
  kick();
}

// Spins the cube inside `el` (or `el` itself) while something loads.
export function spin(el, on) {
  const c = cubes.find(x => x.el === el || el?.contains(x.el));
  if (!c || !!c.spin === !!on) return;
  if (on && !still.matches) { c.spin = performance.now(); c.yaw0 = c.yaw; }
  else if (!on) { c.spin = 0; c.rest = Math.ceil(c.yaw / (Math.PI / 2) - 0.25) * Math.PI / 2; }
  kick();
}

export function sleep(asleep) { for (const c of cubes) c.el.classList.toggle('is-asleep', asleep); kick(); }

// --- A little vector maths (3-vectors, 3x3 matrices as rows) ---------------------------------------
function norm(a) { const l = Math.hypot(...a) || 1; return a.map(x => x / l); }
function sub(a, b) { return a.map((x, i) => x - b[i]); }
function scale(a, k) { return a.map(x => x * k); }
function dot(a, b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
function cross(a, b) { return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]; }
function apply(m, v) { return [dot(m[0], v), dot(m[1], v), dot(m[2], v)]; }
function mul(a, b) { return a.map(r => [0, 1, 2].map(j => r[0] * b[0][j] + r[1] * b[1][j] + r[2] * b[2][j])); }
function rotY(t) { const c = Math.cos(t), s = Math.sin(t); return [[c, 0, s], [0, 1, 0], [-s, 0, c]]; }
function rotX(t) { const c = Math.cos(t), s = Math.sin(t); return [[1, 0, 0], [0, c, -s], [0, s, c]]; }
function rotAxis([x, y, z], t) {
  const c = Math.cos(t), s = Math.sin(t), k = 1 - c;
  return [[c + x * x * k, x * y * k - z * s, x * z * k + y * s], [y * x * k + z * s, c + y * y * k, y * z * k - x * s], [z * x * k - y * s, z * y * k + x * s, c + z * z * k]];
}
