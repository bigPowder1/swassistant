// "Connect your AI": ChatGPT signs in through the browser (the user's ChatGPT plan, chat inside SwAssistant).
// Claude chats inside SwAssistant through the Claude Code already on this PC (the user signs in to Claude Code
// itself, never here); or the other way round, SwAssistant is added to Claude Desktop or Claude Code as a connector.
import { $, api, esc, goTab, on, status, toast } from './api.js';

export function initConnect() {
  // "Not now" (first run only) remembers the choice; the close button of the connected view just closes.
  $('#connect-close').onclick = () => { try { localStorage.setItem('swa-connect-later', '1'); } catch { } $('#connect-dialog').close(); };
  $('#connect-x').onclick = () => $('#connect-dialog').close();
  $('#connect-chatgpt').onclick = signInChatGpt;
  $('#connect-claude-app').onclick = claudeHere;
  $('#connect-claude-desktop').onclick = () => claude('desktop');
  $('#connect-claude-code').onclick = () => claude('code');
  on('status', s => { if ($('#connect-dialog').open && !s.offline) renderState(s); });
  on('event', ev => {
    if (ev.Kind !== 'ai') return;
    if (ev.Data.error) { $('#chatgpt-state').textContent = ev.Data.error; $('#chatgpt-state').className = 'hint error-text'; }
    else if (ev.Data.message) {
      toast(ev.Data.message, 'ok');
      if (ev.Data.source === 'chatgpt' && /Signed in/.test(ev.Data.message)) $('#connect-dialog').close();
    }
  });
}

// Opens in the Chat panel, above the conversation.
export function openConnect() {
  $('#claude-steps').hidden = true;
  $('#chatgpt-state').textContent = '';
  if (status && !status.offline) renderState(status);
  goTab('chat');
  if (!$('#connect-dialog').open) $('#connect-dialog').show();
  $('#connect-dialog').scrollIntoView({ block: 'nearest' });
  // Look for Claude Code again (it may have been installed or signed in since).
  api('/api/ai/claude/app', {}).then(renderState).catch(() => { });
}

async function claudeHere() {
  const el = $('#claude-app-state');
  el.className = 'hint';
  el.textContent = 'Looking for Claude Code on this PC';
  try {
    const s = await api('/api/ai/claude/app', { use: true });
    renderState(s);
    if (s.ai.route === 'claude-app') { $('#connect-dialog').close(); toast('Claude is connected. Ask it about the open model.', 'ok'); }
  } catch (e) {
    el.className = 'hint error-text';
    el.textContent = e.message;
  }
}

// Once an AI is set up, the panel is a short status line plus the other choices, for switching.
function headline(ai) {
  const g = ai.chatgpt, a = ai.claudeApp || {}, c = ai.claude || {};
  if (ai.route === 'chatgpt') return g?.signedIn ? ['ok', `Connected to ChatGPT, signed in as <b>${esc(g.Name || g.Email)}</b>.`] : ['warn', 'Set up for ChatGPT, but you need to sign in again.'];
  if (ai.route === 'claude-app') return a.checking ? ['', 'Looking for Claude Code on this PC.']
    : a.LoggedIn ? ['ok', `Connected to Claude through Claude Code, signed in as <b>${esc(a.Account || 'you')}</b>.`]
    : ['warn', 'Set up for Claude, but Claude Code on this PC isn\'t signed in.'];
  if (ai.route === 'claude') return c.connected ? ['ok', `Connected to Claude in Claude Desktop or a Claude Code terminal${c.lastAction ? `. It last used SolidWorks at ${new Date(c.lastAction).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}` : ''}.`]
    : ['warn', 'Set up for Claude. Waiting for Claude Desktop or Claude Code to ask about the model.'];
  return null;
}

function renderState(s) {
  const g = s.ai.chatgpt, c = s.ai.claude, route = s.ai.route;
  const onChatGpt = route === 'chatgpt', onClaudeHere = route === 'claude-app', onClaude = onClaudeHere || route === 'claude';
  const head = headline(s.ai);
  $('#connect-dialog').classList.toggle('is-set', !!head);
  $('#connect-title').textContent = head ? 'Your AI' : 'Connect your AI';
  $('#connect-pitch').hidden = !!head;
  $('#connect-x').hidden = !head;
  $('#connect-close').closest('.form-actions').hidden = !!head;
  const now = $('#connect-now');
  now.hidden = !head;
  if (head) { now.className = `hint connect-now${head[0] ? ` ${head[0]}-text` : ''}`; now.innerHTML = head[1]; }
  $('#prov-chatgpt').classList.toggle('chosen', onChatGpt);
  $('#prov-claude').classList.toggle('chosen', onClaude);

  // Claude, chatting here through Claude Code.
  const a = s.ai.claudeApp || {};
  const el = $('#claude-app-state');
  const app = $('#connect-claude-app');
  app.hidden = onClaudeHere;
  app.textContent = onChatGpt ? 'Switch to Claude' : 'Chat here with Claude';
  // First run with Claude Code already signed in on this PC: that is the ready path, so it is the filled button
  // (unless a change card is waiting: its Apply keeps the one filled button).
  const ready = !head && !!a.LoggedIn && !a.checking && !s.pending;
  app.classList.toggle('btn--primary', ready);
  app.classList.toggle('btn--soft', !ready);
  if (a.checking) { el.className = 'hint'; el.textContent = 'Looking for Claude Code on this PC'; }
  else if (a.LoggedIn) {
    el.className = `hint${onClaudeHere ? ' ok-text' : ''}`;
    // In use, the headline above already names the account; say it once.
    const which = `Claude Code${a.Version ? ` ${esc(a.Version)}` : ''}${a.Where ? ` (${esc(a.Where)})` : ''}`;
    el.innerHTML = onClaudeHere ? `In use. ${which}.` : `${which}, signed in as <b>${esc(a.Account || 'you')}</b>.`;
  }
  else if (a.Found) { el.className = 'hint warn-text'; el.innerHTML = `Claude Code is installed (${esc(a.Where)}) but not signed in. Open a terminal, run <code>claude</code> and sign in with your Claude account, then press the button again.`; }
  else { el.className = 'hint warn-text'; el.innerHTML = `Claude Code isn't installed. Install it from <a href="https://claude.com/code" target="_blank" rel="noopener">claude.com/code</a>, run <code>claude</code> once to sign in, then press the button again.`; }
  if (onClaudeHere && !a.LoggedIn && !a.checking) app.hidden = false;

  // ChatGPT.
  const gpt = $('#connect-chatgpt');
  gpt.hidden = onChatGpt && !!g?.signedIn;
  gpt.textContent = onClaude ? 'Switch to ChatGPT' : g?.signedIn ? 'Use ChatGPT' : 'Continue with ChatGPT';
  if (g?.signedIn && !/error/.test($('#chatgpt-state').className)) {
    $('#chatgpt-state').innerHTML = `${onChatGpt ? 'In use.' : `Signed in as <b>${esc(g.Name || g.Email)}</b>.`} <a href="#" id="chatgpt-signout" class="link">Sign out</a>`;
    $('#chatgpt-state').className = `hint${onChatGpt ? ' ok-text' : ''}`;
    $('#chatgpt-signout').onclick = async e => { e.preventDefault(); await api('/api/ai/chatgpt/signout', {}); $('#chatgpt-state').textContent = 'Signed out.'; };
  }

  // Claude Desktop or a Claude Code terminal, through the connector.
  $('#claude-state').className = `hint${c.connected && route === 'claude' ? ' ok-text' : ''}`;
  $('#claude-state').innerHTML = route !== 'claude' ? ''
    : c.connected ? `In use in Claude Desktop or a Claude Code terminal${c.lastAction ? ` (last used SolidWorks ${new Date(c.lastAction).toLocaleTimeString()})` : ''}.`
    : 'Waiting for Claude: open Claude Desktop or Claude Code and ask it something about the model.';
}

async function signInChatGpt() {
  if (status?.ai?.chatgpt?.signedIn) {
    await api('/api/ai/route', { route: 'chatgpt' });
    $('#connect-dialog').close();
    return;
  }
  $('#chatgpt-state').className = 'hint';
  $('#chatgpt-state').textContent = 'Opening ChatGPT in your browser';
  try {
    const r = await api('/api/ai/chatgpt/signin', {});
    $('#chatgpt-state').textContent = r.message;
  } catch (e) {
    $('#chatgpt-state').className = 'hint error-text';
    $('#chatgpt-state').textContent = e.message;
  }
}

async function claude(target) {
  const box = $('#claude-steps');
  box.hidden = false;
  box.innerHTML = '<p class="hint">Preparing</p>';
  try {
    if (target === 'code') {
      const r = await api('/api/ai/claude/connect', { target: 'code' });
      box.innerHTML = `<p>Run this once in the terminal where you use Claude Code:</p>
        ${copyable(r.wslCommand, 'Claude Code in WSL (Linux)')}
        ${copyable(r.windowsCommand, 'Claude Code in Windows PowerShell / cmd')}
        <p class="hint">${esc(r.next)}</p>`;
    } else {
      const r = await api('/api/ai/claude/connect', { target: 'desktop' });
      if (r.already) {
        box.innerHTML = `<p>Claude Desktop is already set up (<code>${esc(r.config)}</code>). If Claude doesn't see SolidWorks yet, quit it from the tray icon and open it again.</p>`;
      } else {
        box.innerHTML = `<p>SwAssistant will add this to Claude Desktop's settings file, <code>${esc(r.config)}</code>${r.exists ? ' (a backup is kept)' : ''}:</p>
          <pre class="code">${esc(JSON.stringify(r.entry, null, 2))}</pre>
          <button id="claude-desktop-go" class="btn btn--soft btn--xs">Add it to Claude Desktop</button>`;
        $('#claude-desktop-go').onclick = async () => {
          const w = await api('/api/ai/claude/connect', { target: 'desktop', confirm: true });
          box.innerHTML = `<p class="ok-text">Added to Claude Desktop.</p><p class="hint">${esc(w.next)}</p>`;
        };
      }
    }
  } catch (e) {
    box.innerHTML = `<p class="error-text">${esc(e.message)}</p>`;
  }
  box.querySelectorAll('.copy').forEach(b => b.onclick = () => {
    navigator.clipboard.writeText(b.dataset.text).then(() => { b.textContent = 'Copied'; setTimeout(() => b.textContent = 'Copy', 1500); });
  });
}

const copyable = (text, label) => `<div class="copy-row"><span class="hint">${esc(label)}</span><div><code>${esc(text)}</code><button class="btn btn--soft btn--xs copy" data-text="${esc(text)}">Copy</button></div></div>`;
