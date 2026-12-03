// The command menu (Ctrl K, or the search button in the sidebar): type to find a parameter or a command, arrow
// keys to move, Enter to run. Other modules register what they offer with addSource(). Parameters come first; the
// screen you are on isn't offered under "Go to".
import { $, esc, icon } from './api.js';

const sources = [];   // () => [{ group, label, hint, icon, run }]
let items = [], at = 0;
// With nothing typed: the parameters, and only these commands (the rest show once you type).
const FIRST = ['What the AI can see', 'Pick a view from the cube', 'Add a parameter from the model', 'Undo the last sheet edit', 'Connect your AI', 'Switch between light and dark'];
const isRow = it => it.group === 'Parameters' && it.icon === 'params';

export const addSource = fn => sources.push(fn);

export function initCmd() {
  const dlg = $('#cmd'), input = $('#cmd-input');
  $('#cmd-open').onclick = open;
  document.addEventListener('keydown', e => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); dlg.open ? dlg.close() : open(); }
  });
  input.oninput = () => { at = 0; render(); };
  input.onkeydown = e => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const n = items.length;
      if (n) at = (at + (e.key === 'ArrowDown' ? 1 : n - 1)) % n;
      render(false);
    } else if (e.key === 'Enter') {
      e.preventDefault();
      run(items[at]);
    }
  };
  // A click on the scrim closes it.
  dlg.addEventListener('click', e => { if (e.target === dlg) dlg.close(); });
  dlg.addEventListener('close', () => input.setAttribute('aria-expanded', 'false'));
  if (navigator.platform.startsWith('Mac')) document.querySelectorAll('#cmd-open .kbd').forEach(k => k.textContent = '⌘K');
}

function open() {
  const dlg = $('#cmd');
  $('#cmd-input').value = '';
  at = 0;
  render();
  dlg.showModal();
  $('#cmd-input').setAttribute('aria-expanded', 'true');
  $('#cmd-input').focus();
}

function run(item) {
  if (!item) return;
  $('#cmd').close();
  item.run();
}

// Groups in the order sources registered them, except Parameters, which leads.
function ordered(all) {
  const groups = [];
  for (const it of all) if (!groups.includes(it.group)) groups.push(it.group);
  groups.sort((a, b) => (b === 'Parameters') - (a === 'Parameters'));
  return groups.flatMap(g => all.filter(it => it.group === g));
}

function render(rebuild = true) {
  const words = $('#cmd-input').value.toLowerCase().split(/\s+/).filter(Boolean);
  const ul = $('#cmd-list'), input = $('#cmd-input');
  if (rebuild) {
    const here = document.querySelector('.nav [aria-current="page"] span')?.textContent.trim();
    const all = sources.flatMap(fn => { try { return fn(); } catch { return []; } })
      .filter(it => !(it.group === 'Go to' && it.label === here));
    const found = words.length ? all.filter(it => words.every(w => `${it.label} ${it.hint || ''} ${it.group}`.toLowerCase().includes(w)))
      : all.filter(it => isRow(it) || FIRST.includes(it.label));
    items = ordered(found).slice(0, 120);
    const more = words.length ? 0 : all.length - found.length;
    if (at >= items.length) at = 0;
    let last = null, html = '';
    items.forEach((it, i) => {
      if (it.group !== last) { html += `<li class="group" role="presentation">${esc(it.group)}</li>`; last = it.group; }
      html += `<li role="option" id="cmd-opt-${i}" data-i="${i}" aria-selected="false">${icon(it.icon || 'chevron')}<span class="what">${esc(it.label)}</span>${it.hint ? `<span class="mono">${esc(it.hint)}</span>` : ''}</li>`;
    });
    if (html && more) html += `<li class="none more" role="presentation">Type to see ${more} more command${more === 1 ? '' : 's'}.</li>`;
    ul.innerHTML = html || '<li class="none" role="presentation">Nothing matches. Try a parameter name, "datum" or "section".</li>';
    ul.querySelectorAll('[data-i]').forEach(li => {
      li.onclick = () => run(items[+li.dataset.i]);
      li.onmousemove = () => { if (at !== +li.dataset.i) { at = +li.dataset.i; render(false); } };
    });
  }
  // Only the highlight moves when arrowing; the input says which option is active.
  ul.querySelectorAll('[aria-selected="true"]').forEach(li => li.setAttribute('aria-selected', 'false'));
  const cur = items.length ? $(`#cmd-opt-${at}`) : null;
  if (cur) { cur.setAttribute('aria-selected', 'true'); input.setAttribute('aria-activedescendant', cur.id); cur.scrollIntoView({ block: 'nearest' }); }
  else input.removeAttribute('aria-activedescendant');
}
