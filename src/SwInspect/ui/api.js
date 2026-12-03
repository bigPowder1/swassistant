// Shared helpers: calls to the local server (every /api call carries the session token baked into the page).
const TOKEN = document.querySelector('meta[name=session]')?.content || '';

export const $ = sel => document.querySelector(sel);
export const fmt = (v, d = 1) => (typeof v === 'number' && isFinite(v) ? v.toLocaleString('en-US', { maximumFractionDigits: d, minimumFractionDigits: 0, useGrouping: false }) : '—');
export const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

export async function api(path, body, method) {
  const opts = { headers: { 'X-Session': TOKEN } };
  if (body !== undefined) {
    opts.method = method || 'POST';
    opts.headers['Content-Type'] = 'application/json';
    opts.body = JSON.stringify(body);
  }
  let res;
  try { res = await fetch(path, opts); }
  catch { throw Object.assign(new Error('SwAssistant didn’t answer. It may be busy or restarting.'), { offline: true }); }
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error || `${res.status} ${res.statusText}`);
  return data;
}

// Live state: /api/status every 2 s, and the server's event log by long-polling. Listeners get
// 'status' (the latest status) and 'event' (each event: kind, data).
const listeners = { status: [], event: [] };
export const on = (what, fn) => listeners[what].push(fn);
export let status = null;

async function pollStatus() {
  try {
    status = await api('/api/status');
    for (const fn of listeners.status) fn(status);
  } catch (e) {
    status = { offline: true, error: e.message };
    for (const fn of listeners.status) fn(status);
  }
  setTimeout(pollStatus, 2000);
}

async function pollEvents(since) {
  try {
    const r = await api(`/api/events?since=${since}`);
    for (const ev of r.events) for (const fn of listeners.event) fn(ev);
    setTimeout(() => pollEvents(r.events.length ? r.events[r.events.length - 1].Seq : Math.min(since, r.last)), 30);
  } catch {
    setTimeout(() => pollEvents(since), 3000);
  }
}

export async function startLive() {
  let last = 0;
  try { last = (await api('/api/status')).lastEvent; } catch { }
  pollStatus();
  pollEvents(last);
}

// An ink pill at the bottom: 3.5 s, or 6 s with an action button (e.g. { label: 'Undo', run }).
export function toast(text, kind = '', action = null) {
  const t = document.createElement('div');
  t.className = `toast ${kind}${action ? ' has-action' : ''}`;
  const span = document.createElement('span');
  span.textContent = text;
  t.appendChild(span);
  if (action) {
    const b = document.createElement('button');
    b.textContent = action.label;
    b.onclick = () => { t.remove(); action.run(); };
    t.appendChild(b);
  }
  // Errors stay until dismissed, so they can be read; the rest go after 3.5 s, or 6 s with an action.
  if (kind === 'error') {
    const x = document.createElement('button');
    x.className = 'toast-x';
    x.title = 'Dismiss';
    x.setAttribute('aria-label', 'Dismiss');
    x.innerHTML = icon('x');
    x.onclick = () => t.remove();
    t.classList.add('has-action');
    t.appendChild(x);
    t.setAttribute('role', 'alert');
  }
  $('#toasts').appendChild(t);
  if (t.offsetHeight > 46) t.classList.add('wraps');
  if (kind === 'error') return;
  const ms = action ? 6000 : 3500;
  setTimeout(() => t.classList.add('gone'), ms);
  setTimeout(() => t.remove(), ms + 400);
}

export const icon = name => `<svg class="i"><use href="#i-${name}"/></svg>`;

// Switch the side panel from anywhere (main.js listens).
export const goTab = tab => document.dispatchEvent(new CustomEvent('swa:tab', { detail: tab }));
