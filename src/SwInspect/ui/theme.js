// Light / dark: follows Windows until the person picks one with the toggle (remembered in this browser).
// The 3D view reads its colours from the same tokens, so it listens for changes here.
const root = document.documentElement;
const system = matchMedia('(prefers-color-scheme: dark)');
const listeners = [];

export const isDark = () => root.dataset.theme ? root.dataset.theme === 'dark' : system.matches;

// A token's current value, e.g. token('--bg') -> '#ffffff'.
export const token = name => getComputedStyle(root).getPropertyValue(name).trim();

// A token as a number for three.js (0xRRGGBB). Accepts #rgb, #rrggbb and rgb()/rgba().
export function hex(name) {
  const v = token(name);
  if (v.startsWith('#')) {
    const h = v.length === 4 ? v.slice(1).split('').map(c => c + c).join('') : v.slice(1, 7);
    return parseInt(h, 16);
  }
  const m = v.match(/\d+(\.\d+)?/g);
  return m ? (+m[0] << 16) | (+m[1] << 8) | +m[2] : 0;
}

export function onTheme(fn) { listeners.push(fn); }
// In SwAssistant's own window (WebView2) the window's title bar follows the page.
const tellWindow = () => { try { window.chrome?.webview?.postMessage({ theme: isDark() ? 'dark' : 'light' }); } catch { } };
const changed = () => { for (const fn of listeners) fn(isDark()); tellWindow(); };
tellWindow();
system.addEventListener('change', () => { if (!root.dataset.theme) changed(); });

export function toggleTheme() {
  root.dataset.theme = isDark() ? 'light' : 'dark';
  try { localStorage.setItem('swa-theme', root.dataset.theme); } catch { }
  changed();
}
