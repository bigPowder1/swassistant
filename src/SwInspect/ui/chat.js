// The Chat tab. ChatGPT and Claude (through the user's own Claude Code) both chat right here; Claude Desktop or a
// Claude Code terminal can drive SolidWorks too, and then this shows what Claude is doing. Whatever the AI is
// doing at this moment is in the "Now" bar above the input, with a Stop button. Every change the AI wants is a
// card with Apply / Discard, set in the conversation where the AI proposed it; applied ones fold to one line with
// Undo, and the latest failed one stays with its reason until dismissed.
import { $, api, esc, fmt, icon, on, status, toast } from './api.js';
import { openConnect } from './connect.js';
import { featureNames, flashFeature } from './look.js';

let ctx, proposals = [], transcript = null, activity = [], route = null, models = null;
let sheet = null;   // the parameter sheet, to know whether any bound or rule actually checks a change
const running = new Map();    // tool calls under way (any AI): step id -> {name, args, source, t}
const progress = new Map();   // long jobs under way (apply, undo): task -> {title, text, n, total}
let nowTimer = null;
// "New chat" can't be undone on the server, so the last conversation stays on this page, read-only.
let previous = null, showPrevious = false, previousOpen = true;
// Change cards: built once per state and moved into place whenever the conversation is drawn again.
const cards = new Map();      // proposal id -> { sig, el }
const dismissed = new Set();  // failed cards the user put away (this page only)
let seenPending = null;       // pending ids already announced

const SOURCE = { claude: 'Claude', chatgpt: 'ChatGPT', user: 'You' };
// Each AI keeps one identity colour wherever it appears.
// ChatGPT is plum, never green: green is the "ok" status colour.
const HUE = { claude: 'var(--clay)', chatgpt: 'var(--plum)', user: 'var(--ink-3)' };
const who = src => `<span class="chip" style="--c:${HUE[src] || 'var(--ink-3)'}">${esc(SOURCE[src] || src || 'AI')}</span>`;
const CLAUDE_MODELS = [['opus', 'Claude Opus 5.5 (best)'], ['sonnet', 'Claude Sonnet 5.5 (faster)'], ['haiku', 'Claude Haiku 5.5 (fastest)']];

// What a tool call is doing, in words: [while running, when done].
function describe(name, a = {}) {
  const q = s => `“${s}”`;
  switch (name) {
    case 'get_model_summary': return ['Looking at the model', 'Looked at the model'];
    case 'get_parameter_sheet': return ['Reading the parameter sheet', 'Read the parameter sheet'];
    case 'search_model': return a.query ? [`Searching the model for ${q(a.query)}`, `Searched for ${q(a.query)}`] : ['Listing the model', 'Listed the model'];
    case 'list_features': return a.component ? [`Reading the feature tree of ${a.component}`, `Read the feature tree of ${a.component}`] : ['Reading the feature tree', 'Read the feature tree'];
    case 'get_feature': return [`Looking at ${q(a.name || 'a feature')}${a.component ? ` in ${a.component}` : ''}`, `Looked at ${q(a.name || 'a feature')}`];
    case 'get_rebuild_errors': return ['Checking for rebuild errors', 'Checked rebuild errors'];
    case 'get_mates': return ['Reading the mates', 'Read the mates'];
    case 'capture_view': return [`Looking at the ${a.view && a.view !== 'current' ? a.view + ' ' : ''}view`, `Looked at the ${a.view && a.view !== 'current' ? a.view + ' ' : ''}view`];
    case 'propose_changes': {
      const n = a.changes?.length || 0;
      const what = n === 1 ? `${a.changes[0].target} → ${a.changes[0].value}` : `${n || 'some'} changes`;
      return [`Proposing ${what}`, `Proposed ${what}`];
    }
    case 'get_proposal': return ['Checking on the proposed change', 'Checked on the proposed change'];
    case 'update_parameter_sheet': return ['Updating the parameter sheet', 'Updated the parameter sheet'];
    default: return [name, name];
  }
}

const chatRoute = () => route === 'chatgpt' || route === 'claude-app';

export function initChat(c) {
  ctx = c;
  $('#chat-form').onsubmit = send;
  // The intro leaves out the account while the connect panel (which names it) is open: redraw when it opens or closes.
  new MutationObserver(() => renderBody()).observe($('#connect-dialog'), { attributes: true, attributeFilter: ['open'] });
  $('#chat-input').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(e); } };
  $('#chat-reset').onclick = newChat;
  $('#chat-model').onchange = () => api(route === 'claude-app' ? '/api/ai/claude/model' : '/api/ai/chatgpt/model', { model: $('#chat-model').value }).catch(e => toast(e.message, 'error'));
  on('status', s => {
    if (s.offline) return;
    const r = s.ai.route === 'chatgpt' && s.ai.chatgpt?.signedIn ? 'chatgpt'
      : s.ai.route === 'claude-app' ? 'claude-app' : s.ai.route === 'claude' ? 'claude' : null;
    if (r !== route) { route = r; models = null; transcript = null; if (chatRoute()) loadChat(); renderBody(); }
  });
  on('event', ev => {
    const d = ev.Data;
    if (ev.Kind === 'sheet') loadSheet().then(renderProposals);
    if (ev.Kind === 'proposal') onProposal(d);
    if (ev.Kind === 'chat' && chatRoute()) {
      if (d.append != null && appendText(d)) return;
      loadChat();
    }
    if (ev.Kind === 'step') { running.set(d.id, { ...d, t: Date.now() }); renderNow(); }
    if (ev.Kind === 'progress') { if (d.done) progress.delete(d.task); else progress.set(d.task, d); renderNow(); }
    if (ev.Kind === 'tool') {
      running.delete(d.id);
      renderNow();
      if (d.source === 'chatgpt' || activity.some(a => a.seq === ev.Seq)) return;
      activity.push({ seq: ev.Seq, t: ev.Time, ...d });
      activity = activity.slice(-60);
      if (route === 'claude' || !route) renderBody();
    }
  });
  // The 3D view's features arrive after the cards: a failed card may now link to the feature it names.
  document.addEventListener('swa:scene-loaded', () => renderProposals());
  loadProposals();
  loadActivity();
  // Drawn while the panel was hidden, the conversation can't scroll; show its end (and any waiting card) once seen.
  let shown = false;
  new ResizeObserver(() => {
    const body = $('#chat-body'), now = body.clientHeight > 0;
    if (now && !shown) {
      body.scrollTop = body.scrollHeight;
      const p = proposals.find(x => x.status === 'pending'), el = p && cards.get(p.id)?.el;
      if (el?.isConnected) el.scrollIntoView({ block: 'nearest' });
    }
    shown = now;
  }).observe($('#chat-body'));
}

// What the AI did before this page opened (the server keeps it until it restarts).
async function loadActivity() {
  try {
    const r = await api('/api/events?since=0&wait=0');
    const seen = new Set(activity.map(a => a.seq));
    const old = r.events.filter(ev => ev.Kind === 'tool' && ev.Data.source !== 'chatgpt' && !seen.has(ev.Seq)).map(ev => ({ seq: ev.Seq, t: ev.Time, ...ev.Data }));
    activity = [...old, ...activity].sort((a, b) => a.seq - b.seq).slice(-60);
    // Steps that started but haven't finished yet (e.g. a page reload mid-answer).
    const done = new Set(r.events.filter(ev => ev.Kind === 'tool').map(ev => ev.Data.id));
    for (const ev of r.events) if (ev.Kind === 'step' && !done.has(ev.Data.id) && !running.has(ev.Data.id)) running.set(ev.Data.id, { ...ev.Data, t: Date.parse(ev.Time) });
    renderNow();
    if (!chatRoute()) renderBody();
  } catch { /* the live feed still works */ }
}

// --- Proposals -------------------------------------------------------------------------------------

async function loadSheet() {
  try { sheet = (await api('/api/sheet')).sheet; } catch { sheet = null; }
}

// True when every change in the card is covered by a bound or a rule with a check.
function checked(p) {
  if (!sheet) return false;
  return p.changes.every(c => {
    const r = sheet.Rows.find(x => x.Key === c.Target || x.Ref === c.Target);
    if (r && (r.Min != null || r.Max != null)) return true;
    const key = r?.Key || c.Target;
    return sheet.Rules.some(x => x.Formula && new RegExp(`\\b${key.replace(/[^A-Za-z0-9_]/g, '')}\\b`).test(x.Formula));
  });
}

async function loadProposals() {
  await loadSheet();
  try { proposals = await api('/api/proposals'); } catch { proposals = []; }
  renderProposals();
}

function onProposal(p) {
  const i = proposals.findIndex(x => x.id === p.id);
  const isNew = i < 0;
  if (isNew) proposals.push(p); else proposals[i] = p;
  renderProposals();
  if (isNew && p.status === 'pending' && $('#tab-chat').hidden) {
    const badge = $('#chat-badge');
    badge.hidden = false;
    badge.textContent = proposals.filter(x => x.status === 'pending').length;
    const name = SOURCE[p.source] || p.source || 'Your AI';
    toast(`${name} wants to change the model.`, '', { label: 'Review', run: () => { ctx.setTab('chat'); reviewPending(); } });
  }
}

const aiName = p => p.source === 'claude' || p.source === 'chatgpt' ? SOURCE[p.source] : transcript?.agent === 'chatgpt' ? 'ChatGPT' : 'Claude';
const latestFailed = () => proposals.filter(p => p.status === 'failed' && p.source !== 'user' && !dismissed.has(p.id)).pop();

// How a proposal shows: the full card while it waits (or is the latest failure), one line once decided.
// Decided ones only keep a line where the conversation shows them being proposed; elsewhere just the last few.
function modeOf(p, inline, failed, recentApplied) {
  if (p.status === 'pending') return 'full';
  if (p.status === 'failed') return dismissed.has(p.id) ? null : p === failed ? 'full' : inline ? 'line' : null;
  if (inline) return 'line';
  return p.status === 'applied' && recentApplied.has(p) ? 'line' : null;
}

function renderProposals() {
  placeCards();
  const pending = proposals.filter(p => p.status === 'pending');
  // With several waiting, only the newest card's Apply is filled; the others step back to soft.
  const applies = [...document.querySelectorAll('#chat-body .proposal.pending .proposal-actions .btn--primary, #chat-body .proposal.pending .proposal-actions .is-demoted')];
  applies.forEach((b, i) => { const last = i === applies.length - 1; b.classList.toggle('btn--primary', last); b.classList.toggle('btn--soft', !last); b.classList.toggle('is-demoted', !last); });
  // A change waiting for Apply is the one filled button; Send steps back until it is decided.
  $('#chat-send').classList.toggle('btn--primary', !pending.length);
  $('#chat-send').classList.toggle('btn--soft', !!pending.length);
  $('#chat-badge').textContent = pending.length;
  if (!pending.length) $('#chat-badge').hidden = true;
  // Screen readers hear about a new change once; the first load only sets what counts as seen.
  const fresh = seenPending ? pending.filter(p => !seenPending.has(p.id)) : [];
  seenPending = new Set(pending.map(p => p.id));
  if (fresh.length) {
    const p = fresh[fresh.length - 1];
    say(`${aiName(p)} wants to change the model: ${p.changes.length === 1 ? `${p.changes[0].Label} to ${valueOf(p.changes[0], p.changes[0].to)}` : `${p.changes.length} changes`}.`);
    if (!$('#tab-chat').hidden) requestAnimationFrame(() => cards.get(p.id)?.el.isConnected && cards.get(p.id).el.scrollIntoView({ block: 'nearest', behavior: 'smooth' }));
  }
}

// Puts every card where it belongs: in the conversation after the step that proposed it, else at the end of the
// conversation (in-app chat) or at the top of the activity (Claude Desktop / terminal).
function placeCards() {
  const body = $('#chat-body');
  const slots = new Map([...body.querySelectorAll('.pslot[data-p]')].map(s => [s.dataset.p, s]));
  const rest = body.querySelector('.pslot-rest');
  const failed = latestFailed();
  const recentApplied = new Set(proposals.filter(p => p.status === 'applied').slice(-3));
  const order = { pending: 0, failed: 1 };
  const loose = [];
  for (const s of slots.values()) s.replaceChildren();
  rest?.replaceChildren();
  for (const p of proposals) {
    const inline = slots.has(p.id);
    const mode = modeOf(p, inline, failed, recentApplied);
    if (!mode) continue;
    const el = cardFor(p, mode);
    if (inline) slots.get(p.id).appendChild(el); else loose.push([p, el]);
  }
  if (rest) loose.sort((a, b) => (order[a[0].status] ?? 2) - (order[b[0].status] ?? 2)).forEach(([, el]) => rest.appendChild(el));
  // "Nothing yet" only while there is nothing at all: no steps and no change cards.
  const none = body.querySelector('.nothing-yet');
  if (none) none.hidden = !!body.querySelector('.proposal');
  watchPending();
}

// A card is rebuilt only when its proposal changed, so a press in progress ("Applying in SolidWorks") survives redraws.
function cardFor(p, mode) {
  const sig = JSON.stringify([mode, chatRoute(), p.status, p.changes, p.problems, p.notes, p.result, p.reason, p.status === 'failed' ? failFeature(p) : null]);
  const have = cards.get(p.id);
  if (have && have.sig === sig) return have.el;
  const el = mode === 'line' ? line(p) : card(p);
  if (have) el.classList.add('settled');   // already on screen once: no entrance again
  el.addEventListener('animationend', () => el.classList.add('settled'), { once: true });
  cards.set(p.id, { sig, el });
  return el;
}

// A proposal in words: "Overall mast length" or "3 changes", and what it is now / back to.
const unitOf = u => u === 'deg' ? '°' : u || '';
const valueOf = (c, v) => `${fmt(v, 3)}${c.Unit === 'deg' ? '°' : unitOf(c.Unit) ? ` ${unitOf(c.Unit)}` : ''}`;
const nameOf = p => p.changes.length === 1 ? p.changes[0].Label : `${p.changes.length} changes`;
const appliedText = p => p.changes.length === 1 ? `${p.changes[0].Label} is now ${valueOf(p.changes[0], p.changes[0].to)}.` : `${p.changes.length} changes applied.`;
const why = (x, fallback) => String(x || fallback).replace(/[.\s]+$/, '');
const undoneText = p => p.changes.length === 1 ? `${p.changes[0].Label} is back to ${valueOf(p.changes[0], p.changes[0].from)}.` : `${p.changes.length} changes undone.`;
const changeText = c => `${c.Label} ${fmt(c.from, 3)} → ${valueOf(c, c.to)}`;
const failText = p => why(p.result?.error, 'SolidWorks refused the change');
// A feature the failure names that the 3D view has ("The rebuild failed at Boss-Extrude3"): the longest one found.
function failFeature(p) {
  const text = failText(p);
  let best = null;
  for (const n of featureNames()) {
    if (n.length < 3 || (best && n.length <= best.name.length)) continue;
    const at = text.search(new RegExp(`(?<![\\w-])${n.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}(?![\\w-])`));
    if (at >= 0) best = { name: n, at };
  }
  return best;
}
// The failure in words, the feature as a link that lights it up in the 3D view.
function failHtml(p) {
  const text = failText(p), f = failFeature(p);
  if (!f) return esc(text);
  return `${esc(text.slice(0, f.at))}<button type="button" class="link feat-link" data-feature="${esc(f.name)}" title="Show ${esc(f.name)} in the 3D view">${esc(f.name)}</button>${esc(text.slice(f.at + f.name.length))}`;
}

async function undo(p) {
  try {
    const r = await api(`/api/proposals/${p.id}/undo`, {});
    if (r.status === 'failed') toast(`Couldn't undo ${nameOf(p)}: ${why(r.result?.error, 'SolidWorks refused it')}.`, 'error');
    else toast(undoneText(p));
  } catch (e) { toast(`Couldn't undo ${nameOf(p)}: ${why(e.message)}.`, 'error'); }
  loadProposals();
}

async function apply(p) {
  try {
    const r = await api(`/api/proposals/${p.id}/apply`, {});
    // The server sets nothing when it reports a failure, so the model is as it was.
    if (r.status === 'failed') toast(`Couldn't apply ${nameOf(p)}: ${why(r.result?.error, 'SolidWorks refused the change')}. SolidWorks is unchanged.`, 'error');
    else if (r.status === 'applied' && r.result?.failed?.length) toast(`Applied ${r.result.set?.length ?? p.changes.length - r.result.failed.length} of ${p.changes.length} changes. Not set: ${why(r.result.failed.join('; '))}. Undo puts the rest back.`, 'error', { label: 'Undo', run: () => undo(p) });
    else if (r.status === 'applied') toast(`${appliedText(p)} Save in SolidWorks when you're happy.`, 'ok', { label: 'Undo', run: () => undo(p) });
  } catch (e) {
    toast(e instanceof TypeError ? `Couldn't apply ${nameOf(p)}: SwAssistant didn't answer. Check the model in SolidWorks before trying again.`
      : `Couldn't apply ${nameOf(p)}: ${why(e.message)}. SolidWorks is unchanged.`, 'error');
  }
  loadProposals();
}

async function discard(p) {
  try {
    await api(`/api/proposals/${p.id}/discard`, {});
    toast(p.source === 'user' ? 'Discarded the change.' : `Discarded ${aiName(p)}'s change.`);
  } catch (e) { toast(`Couldn't discard ${nameOf(p)}: ${why(e.message)}.`, 'error'); }
  loadProposals();
}

// Failed: put a request in the chat box for the AI to look into it. The user sends it (or edits it first).
function askFix(p) {
  const what = p.changes.length === 1 ? `the change to ${changeText(p.changes[0])}` : `the ${p.changes.length} changes (${p.changes.map(changeText).join(', ')})`;
  const input = $('#chat-input');
  input.value = `Applying ${what} failed in SolidWorks: ${failText(p)}. SolidWorks is unchanged. Find out why and propose a fix.`;
  input.focus();
  input.setSelectionRange(input.value.length, input.value.length);
}

function busyButtons(root, b, label) {
  root.querySelectorAll('button').forEach(x => x.disabled = true);
  b.classList.add('is-busy');
  b.textContent = label;
}

function card(p) {
  const el = document.createElement('section');
  el.className = `proposal ${p.status}`;
  el.dataset.p = p.id;
  el.setAttribute('aria-label', `${p.status === 'failed' ? 'Failed change' : 'Change'} from ${SOURCE[p.source] || 'your AI'}: ${nameOf(p)}`);
  const unit = u => u === 'deg' ? '°' : esc(u || '');
  const failed = p.status === 'failed';
  el.innerHTML = `
    <div class="proposal-head" title="Proposal ${esc(p.id)}">${who(p.source)}<span class="pstatus">${p.status === 'pending' ? 'Waiting for you' : failed ? 'Not applied' : esc(p.status)}</span></div>
    ${p.reason ? `<p class="reason">${esc(p.reason)}</p>` : ''}
    <table class="changes">${p.changes.map(c => `<tr><td>${esc(c.Label)}</td><td class="num">${fmt(c.from, 3)}</td><td class="arrow">→</td><td class="num"><b>${fmt(c.to, 3)}</b> ${unit(c.Unit)}</td></tr>`).join('')}</table>
    ${failed ? `<p class="pfail">Failed: ${failHtml(p)}. <span>SolidWorks is unchanged.</span></p>`
      : p.problems.length ? `<ul class="problems">${p.problems.map(x => `<li>${esc(x)}</li>`).join('')}</ul>`
      : checked(p) ? '<p class="fine">Within every bound and rule in the parameter sheet</p>' : '<p class="nocheck">No bound or rule in the parameter sheet checks this yet.</p>'}
    ${p.notes.length && !failed ? `<ul class="notes">${p.notes.map(x => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    <div class="proposal-actions"></div>`;
  el.querySelector('.feat-link')?.addEventListener('click', e => flashFeature(e.currentTarget.dataset.feature));
  const actions = el.querySelector('.proposal-actions');
  const button = (label, cls, run) => {
    const b = document.createElement('button');
    b.className = `btn btn--sm ${cls}`;
    b.textContent = label;
    b.onclick = () => run(b);
    actions.appendChild(b);
    return b;
  };
  if (p.status === 'pending') {
    button('Discard', 'btn--ghost', b => { busyButtons(actions, b, 'Discarding'); discard(p); });
    button(p.problems.length ? 'Apply anyway' : 'Apply in SolidWorks',
      p.problems.length ? 'btn--soft danger' : 'btn--primary', b => { busyButtons(actions, b, 'Applying in SolidWorks'); apply(p); });
  } else if (failed) {
    button('Dismiss', 'btn--ghost', () => { dismissed.add(p.id); cards.delete(p.id); renderProposals(); });
    if (chatRoute()) button(`Ask ${aiName(p)} to fix it`, 'btn--soft', () => askFix(p));
  }
  return el;
}

// Once decided, a change is one line: "Applied · Overall mast length 770.007 → 760 mm · Undo".
const LINE_WORD = { applied: 'Applied', undone: 'Undone', discarded: 'Discarded', failed: 'Failed' };
function line(p) {
  const el = document.createElement('section');
  el.className = `proposal is-line ${p.status}`;
  el.dataset.p = p.id;
  const all = p.changes.map(changeText).join('\n');
  // The label gives way first (the values wrap to a second line rather than being cut); a list of names is cut.
  const what = p.changes.length === 1 ? `<span class="pl-label">${esc(p.changes[0].Label)}</span> <span class="mono">${fmt(p.changes[0].from, 3)} → ${esc(valueOf(p.changes[0], p.changes[0].to))}</span>`
    : `<span class="pl-label">${p.changes.length} changes</span> <span class="names">${esc(p.changes.map(c => c.Label).join(', '))}</span>`;
  el.innerHTML = `<span class="pline-state">${LINE_WORD[p.status] || esc(p.status)}</span><span class="pline-what" title="${esc(all)}${p.status === 'failed' ? `\n${esc(failText(p))}` : ''}">${what}</span>`;
  el.setAttribute('aria-label', `${LINE_WORD[p.status] || p.status}: ${all.replace(/\n/g, ', ')}`);
  if (p.status === 'applied') {
    const b = document.createElement('button');
    b.className = 'btn btn--ghost btn--xs';
    b.textContent = 'Undo';
    b.title = p.changes.length === 1 ? `Put ${p.changes[0].Label} back to ${valueOf(p.changes[0], p.changes[0].from)}` : 'Put these values back';
    b.onclick = () => { busyButtons(el, b, 'Undoing'); undo(p); };
    el.appendChild(b);
  }
  return el;
}

// "1 change waiting · Review": only while every waiting card is scrolled out of sight.
let observer = null;
const inView = new Map();
function watchPending() {
  observer?.disconnect();
  inView.clear();
  const els = proposals.filter(p => p.status === 'pending').map(p => cards.get(p.id)?.el).filter(el => el?.isConnected);
  if (!els.length || !chatRoute()) { pendingBar(); return; }
  observer = new IntersectionObserver(entries => {
    for (const e of entries) inView.set(e.target, e.isIntersecting);
    pendingBar();
  });
  els.forEach(el => { inView.set(el, true); observer.observe(el); });
  pendingBar();
}

function pendingBar() {
  const bar = $('#proposals');
  const n = proposals.filter(p => p.status === 'pending').length;
  const show = chatRoute() && n > 0 && inView.size > 0 && [...inView.values()].every(v => !v);
  bar.hidden = !show;
  if (!show) return;
  const text = `${n} change${n === 1 ? '' : 's'} waiting`;
  if (bar.dataset.text !== text) {
    bar.dataset.text = text;
    bar.innerHTML = `<span class="pending-dot"></span><span>${text}</span><button type="button" class="btn btn--soft btn--xs">Review</button>`;
    bar.querySelector('button').onclick = reviewPending;
  }
}

function reviewPending() {
  const p = proposals.find(x => x.status === 'pending');
  const el = p && cards.get(p.id)?.el;
  if (!el?.isConnected) return;
  el.scrollIntoView({ block: 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
  el.querySelector('.btn--primary, .btn.danger')?.focus({ preventScroll: true });
}

// Spoken by screen readers (a polite live region in the Chat panel).
// Now-bar labels wait a moment, so a burst of quick steps is read as the one that stays; a change card's
// announcement is left alone for a few seconds before the next label replaces it.
let said = '', next = '', sayTimer = null, holdUntil = 0;
function say(text, later = false) {
  if (text === (later ? next || said : said)) return;
  clearTimeout(sayTimer);
  next = text;
  const go = () => { said = text; next = ''; $('#chat-live').textContent = text; };
  if (later) sayTimer = setTimeout(go, Math.max(900, holdUntil - Date.now()));
  else { holdUntil = Date.now() + 4000; go(); }
}

// --- Chat / activity -------------------------------------------------------------------------------

async function loadChat() {
  try { transcript = await api('/api/chat'); } catch { transcript = null; }
  renderBody();
}

// Streamed text: add it to the message without reloading the transcript. False when out of step (then reload).
function appendText(d) {
  const m = transcript?.messages?.[d.index];
  if (!m || transcript.agent !== d.agent) return false;
  const have = (m.Text || '').length, from = d.length - d.append.length;
  if (have < from) return false;
  m.Text = (m.Text || '').slice(0, from) + d.append;
  const el = $(`#chat-body [data-i="${d.index}"]`);
  if (!el) return false;
  const body = $('#chat-body');
  const atBottom = body.scrollHeight - body.scrollTop - body.clientHeight < 60;
  el.innerHTML = md(m.Text) + (m.Done ? '' : '<span class="caret"></span>');
  if (atBottom) body.scrollTop = body.scrollHeight;
  renderNow();
  return true;
}

function renderBody() {
  const body = $('#chat-body');
  $('#chat-form').hidden = !chatRoute();
  if (chatRoute()) {
    renderTranscript(body);
    loadModels();
    renderNow();
    return;
  }
  if (route === 'claude') {
    body.innerHTML = `<section class="chat-intro"><h2>Claude</h2><p>Chat with Claude in Claude Desktop or Claude Code. Each step Claude takes in SolidWorks shows up here as it happens, and every change waits here for you to apply it.</p>
      <p><a href="#" id="chat-here" class="link">Chat with Claude right here instead</a></p></section><div class="pslot-rest"></div>` +
      (activity.length ? activityHtml() : '<p class="hint nothing-yet">Nothing yet. Ask Claude about the model and its steps appear here.</p>');
    $('#chat-here').onclick = e => { e.preventDefault(); openConnect(); };
  } else {
    body.innerHTML = ($('#connect-dialog').open ? '' : `<section class="chat-intro"><h2>Chat</h2><p>Connect ChatGPT or Claude to describe changes in words, the way you would to a colleague.</p><p><button id="chat-connect" class="btn btn--soft btn--sm">Connect your AI</button></p></section>`) + '<div class="pslot-rest"></div>' + activityHtml();
    $('#chat-connect')?.addEventListener('click', openConnect);
  }
  placeCards();
  renderNow();
}

function activityHtml() {
  if (!activity.length) return '';
  return `<section><h2 class="group-head">Activity <span class="mono">${activity.length}</span></h2><ul class="activity">${activity.slice().reverse().map(a => `<li class="${a.ok ? '' : 'error'}"><span class="t">${new Date(a.t).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })}</span>
    <span>${esc(SOURCE[a.source] || a.source)}: ${esc(describe(a.name, a.args || {})[1])}${a.ok ? '' : `. ${esc(a.error)}`}</span></li>`).join('')}</ul></section>`;
}

function wirePrevious(body) {
  const d = body.querySelector('.prev-chat');
  if (d) d.ontoggle = () => { previousOpen = d.open; };
}

// "New chat": the server starts over; the old conversation can still be read here.
async function newChat() {
  const old = transcript;
  try { transcript = await api('/api/chat/reset', {}); }
  catch (e) { toast(e.message, 'error'); return; }
  const had = old?.messages?.some(m => m.Role === 'user' || m.Role === 'assistant');
  if (had) { previous = old; showPrevious = false; }
  renderBody();
  toast('Started a new chat.', '', had ? {
    label: 'Show previous',
    run: () => { showPrevious = true; previousOpen = true; renderBody(); $('#chat-body .prev-chat')?.scrollIntoView({ block: 'nearest' }); },
  } : null);
}

const secs = ms => ms < 950 ? `${Math.max(0.1, ms / 1000).toFixed(1)} s` : ms < 60000 ? `${Math.round(ms / 1000)} s` : `${Math.floor(ms / 60000)} min ${Math.round(ms % 60000 / 1000)} s`;

// Messages, with the tool calls between two messages folded into one "steps" line (open while they run).
// live: the current chat (streamed text finds its message by data-i); otherwise a read-only earlier chat.
function messagesHtml(t, live = true) {
  const parts = [];
  let steps = [];
  const flush = () => {
    if (!steps.length) return;
    const running = live && steps.some(m => !m.Done), bad = steps.filter(m => m.Error).length;
    const total = steps.reduce((s, m) => s + (m.Ms || 0), 0);
    const items = steps.map(m => {
      const [doing, did] = describe(m.Tool, m.Args || {});
      const mark = !m.Done && live ? '<span class="busy"></span>' : m.Error ? icon('x') : icon('check');
      return `<li class="${m.Error ? 'error' : ''}">${mark}<span>${esc(m.Done || !live ? did : doing)}${m.Text ? ` <b>${esc(m.Text)}</b>` : ''}${m.Error ? ` <span class="failed">Failed</span><br><small>${esc(m.Error)}</small>` : ''}</span>${m.Done && m.Ms ? `<span class="ms">${secs(m.Ms)}</span>` : ''}</li>`;
    }).join('');
    const label = running ? `Working, ${steps.length} step${steps.length > 1 ? 's' : ''}` : `${steps.length} step${steps.length > 1 ? 's' : ''}${bad ? `, ${bad} failed` : ''}${total ? ` · ${secs(total)}` : ''}`;
    parts.push(`<details class="steps-group ${bad ? 'has-error' : ''} ${running ? 'live' : ''}" ${running ? 'open' : ''}><summary>${label}${icon('chevron')}</summary><ul>${items}</ul></details>`);
    // The change cards those steps proposed go right here (the step's text is the proposal id).
    if (live) for (const m of steps) if (m.Tool === 'propose_changes' && m.Text && !m.Error) parts.push(`<div class="pslot" data-p="${esc(m.Text)}"></div>`);
    steps = [];
  };
  t.messages.forEach((m, i) => {
    if (m.Role === 'tool') { steps.push(m); return; }
    flush();
    if (m.Role === 'user') parts.push(`<div class="msg user">${esc(m.Text)}</div>`);
    else if (m.Role === 'assistant') parts.push(`<div class="msg ai"${live ? ` data-i="${i}"` : ''}>${md(m.Text || '')}${m.Done || !live ? '' : '<span class="caret"></span>'}</div>`);
    else if (m.Role === 'note') parts.push(`<div class="msg note">${esc(m.Text)}</div>`);
  });
  flush();
  return parts.join('');
}

// The conversation before "New chat": shown on request, folded, never sent to the AI.
function previousHtml() {
  if (!showPrevious || !previous) return '';
  const n = previous.messages.filter(m => m.Role === 'user' || m.Role === 'assistant').length;
  return `<details class="prev-chat" ${previousOpen ? 'open' : ''}><summary>Previous chat <span class="mono">${n} message${n === 1 ? '' : 's'}</span>${icon('chevron')}</summary>
    <p class="hint">Kept on this page only, until you reload it. The AI doesn't see it.</p>
    <div class="prev-msgs">${messagesHtml(previous, false)}</div></details>`;
}

function renderTranscript(body) {
  const t = transcript;
  if (!t) { body.innerHTML = previousHtml() + '<div class="pslot-rest"></div>'; wirePrevious(body); placeCards(); return; }
  const atBottom = body.scrollHeight - body.scrollTop - body.clientHeight < 60;
  const who = t.agent === 'claude' ? 'Claude' : 'ChatGPT';
  const msgs = messagesHtml(t);
  const x = t.extra || {};
  const model = status?.model?.title;
  const tries = [
    model ? `What drives the overall size of ${model}?` : 'What drives the overall size of this part?',
    'Add the main dimensions to the parameter sheet with sensible bounds.',
    'Which sketches are not fully defined?',
  ];
  // The account shows once: here, or in the connect panel's headline while that is open.
  const account = !$('#connect-dialog').open && x.account;
  const intro = `<section class="chat-intro"><h2>${t.agent === 'claude' ? 'Claude' : 'ChatGPT'}</h2>
      <p>${t.agent === 'claude' ? `Using Claude Code${account ? ` signed in as <b>${esc(account)}</b>` : ''}${x.where ? ` (${esc(x.where)})` : ''}.` : account ? `Signed in as <b>${esc(account)}</b>.` : ''} Describe what you want to do with the open model. Every change comes back here for you to apply.</p>
      <div class="try">${tries.map(q => `<button type="button">${esc(q)}</button>`).join('')}</div></section>`;
  // Cards that no step here proposed (from before this chat, or from Claude Desktop) follow the conversation.
  body.innerHTML = previousHtml() + (msgs || intro) + '<div class="pslot-rest"></div>' + (t.error ? `<div class="msg error">${esc(t.error)}</div>` : '');
  wirePrevious(body);
  placeCards();
  body.querySelectorAll('.try button').forEach(b => b.onclick = () => { $('#chat-input').value = b.textContent; $('#chat-input').focus(); });
  if (atBottom || t.running) body.scrollTop = body.scrollHeight;
  $('#chat-send').disabled = t.running;
  $('#chat-input').placeholder = t.running ? `${who} is working. Stop interrupts it.` : 'Describe what you want to change';
}

// The "Now" bar: what is happening this moment, from whichever source: a tool call under way (in-app chat,
// Claude Desktop or a Claude Code terminal), a change being applied, or the AI thinking / writing.
function renderNow() {
  const bar = $('#chat-now');
  const steps = [...running.values()];
  const step = steps[steps.length - 1];
  const job = [...progress.values()].pop();
  const t = chatRoute() ? transcript : null;
  const last = t?.messages?.[t.messages.length - 1];
  let label = null, sub = '', since = null, frac = null;
  if (job) {
    label = job.title || 'Working in SolidWorks';
    sub = job.text + (job.total ? ` (${job.n} of ${job.total})` : '');
    if (job.total) frac = job.n / job.total;
  } else if (step) {
    label = describe(step.name, step.args || {})[0];
    sub = `${SOURCE[step.source] || step.source} · in SolidWorks`;
    since = step.t;
  } else if (t?.running) {
    label = last?.Role === 'assistant' && !last.Done ? 'Writing the answer' : last?.Role === 'tool' && !last.Done ? describe(last.Tool, last.Args || {})[0] : 'Thinking';
    since = t.started ? Date.parse(t.started) : null;
    sub = t.agent === 'claude' ? 'Claude' : 'ChatGPT';
  }
  if (label) say(`${label}.`, true);
  if (!label) {
    bar.hidden = true;
    clearInterval(nowTimer); nowTimer = null;
    return;
  }
  const busyChat = t?.running;
  bar.hidden = false;
  bar.innerHTML = `<span class="now-dot"></span><div class="now-text"><b>${esc(label)}</b><span class="sub">${esc(sub)}${since ? ` · <span class="now-time">${secs(Date.now() - since)}</span>` : ''}</span>
    ${frac != null ? `<span class="bar"><i style="width:${Math.round(frac * 100)}%"></i></span>` : ''}</div>
    ${busyChat ? `<button class="btn btn--soft btn--xs" id="chat-stop" title="Stop the AI">${icon('stop')}Stop</button>` : ''}`;
  if (busyChat) $('#chat-stop').onclick = stop;
  if (!nowTimer) nowTimer = setInterval(() => {
    const el = $('#chat-now .now-time');
    const s = [...running.values()].pop();
    const from = s ? s.t : transcript?.started ? Date.parse(transcript.started) : null;
    if (el && from) el.textContent = secs(Date.now() - from);
  }, 1000);
}

async function stop() {
  const b = $('#chat-stop');
  if (b) { b.disabled = true; b.textContent = 'Stopping'; }
  try { transcript = await api('/api/chat/stop', {}); } catch (e) { toast(e.message, 'error'); }
}

// Minimal formatting for answers: paragraphs, **bold**, `code`, bullet lines.
function md(text) {
  return esc(text).replace(/`([^`]+)`/g, '<code>$1</code>').replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>')
    .split(/\n{2,}/).map(p => /^\s*[-*] /m.test(p) ? `<ul>${p.split('\n').filter(l => l.trim()).map(l => `<li>${l.replace(/^\s*[-*] /, '')}</li>`).join('')}</ul>` : `<p>${p.replace(/\n/g, '<br>')}</p>`).join('');
}

async function loadModels() {
  if (models) return;
  const sel = $('#chat-model');
  if (route === 'claude-app') {
    models = CLAUDE_MODELS;
    const current = status?.ai?.claudeApp?.model || 'opus';
    sel.title = 'Claude model';
    sel.innerHTML = models.map(([v, l]) => `<option value="${v}" ${v === current ? 'selected' : ''}>${esc(l)}</option>`).join('');
    return;
  }
  models = [];
  try { models = await api('/api/ai/chatgpt/models'); } catch { models = []; }
  const current = status?.ai?.chatgpt?.Model;
  const list = models.length ? models : [current].filter(Boolean);
  sel.title = 'ChatGPT model';
  sel.innerHTML = list.map(m => `<option ${m === current ? 'selected' : ''}>${esc(m)}</option>`).join('');
}

async function send(e) {
  e.preventDefault();
  const text = $('#chat-input').value.trim();
  if (!text || transcript?.running) return;
  $('#chat-input').value = '';
  try { transcript = await api('/api/chat', { text }); renderBody(); }
  catch (err) { toast(err.message, 'error'); $('#chat-input').value = text; }
}
