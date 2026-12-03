// The living detail: SwAssistant's logo is a little view cube. Its near corner leans toward the pointer (the
// cube turning to look), it glances around when left alone, nods when a change goes into SolidWorks, shakes when
// one fails, hops when clicked, and goes still while SolidWorks isn't connected.
const still = matchMedia('(prefers-reduced-motion: reduce)');
const C = 16, R = 13, H = R * Math.sqrt(3) / 2;
const OUT = { top: [C, C - R], ur: [C + H, C - R / 2], lr: [C + H, C + R / 2], bot: [C, C + R], ll: [C - H, C + R / 2], ul: [C - H, C - R / 2] };
const MAX = 3.2;   // how far the near corner travels, in cube units

export const cubeSvg = (size, cls = '') => `<svg class="cube ${cls}" data-cube width="${size}" height="${size}" viewBox="0 0 32 32" aria-hidden="true">
  <g class="cube-body"><path class="t"/><path class="l"/><path class="r"/></g></svg>`;

const cubes = [];
let target = null, raf = 0, lastMove = Date.now();

function draw(c) {
  const p = [C + c.x, C + c.y], f = a => a.join(' ');
  const [t, l, r] = c.el.querySelectorAll('path');
  t.setAttribute('d', `M${f(OUT.top)}L${f(OUT.ur)}L${f(p)}L${f(OUT.ul)}Z`);
  l.setAttribute('d', `M${f(OUT.ul)}L${f(p)}L${f(OUT.bot)}L${f(OUT.ll)}Z`);
  r.setAttribute('d', `M${f(OUT.ur)}L${f(OUT.lr)}L${f(OUT.bot)}L${f(p)}Z`);
}

function frame() {
  raf = 0;
  let moving = false;
  for (const c of cubes) {
    const b = c.el.getBoundingClientRect();
    let tx = 0, ty = 0;
    if (target && b.width && !still.matches && !c.el.classList.contains('is-asleep')) {
      const dx = target.x - (b.left + b.width / 2), dy = target.y - (b.top + b.height / 2);
      const d = Math.hypot(dx, dy) || 1, k = Math.min(1, d / (b.width * 1.2 + 40));
      tx = dx / d * MAX * k; ty = dy / d * MAX * k;   // a near pointer moves it less
    }
    c.x += (tx - c.x) * 0.18; c.y += (ty - c.y) * 0.18;
    if (Math.abs(tx - c.x) + Math.abs(ty - c.y) > 0.02) moving = true;
    draw(c);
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
    const c = { el, x: 0, y: 0 };
    cubes.push(c);
    draw(c);
    el.addEventListener('click', () => react('hop'));
  }
  for (let i = cubes.length - 1; i >= 0; i--) if (!cubes[i].el.isConnected) cubes.splice(i, 1);
}

// 'happy' (a nod), 'shake' (an error) or 'hop' (a click).
export function react(kind) {
  for (const c of cubes) {
    c.el.classList.remove('is-happy', 'is-shake', 'is-hop');
    void c.el.getBoundingClientRect();   // restart the animation
    c.el.classList.add(`is-${kind === 'happy' ? 'happy' : kind === 'shake' ? 'shake' : 'hop'}`);
  }
}

export function sleep(asleep) { for (const c of cubes) c.el.classList.toggle('is-asleep', asleep); kick(); }
