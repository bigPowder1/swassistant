// SwAssistant download site. Progressive enhancement only: every link works without JavaScript (they go to the
// latest release page). With JavaScript, the download buttons fetch the installer directly and show the version.
const REPO = 'bigPowder1/swassistant';

(function () {
  'use strict';

  // 1. Not on Windows? Say so next to the download (SwAssistant needs SolidWorks, which is Windows-only).
  const ua = navigator.userAgent.toLowerCase();
  const platform = ((navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || '').toLowerCase();
  const windows = platform.indexOf('win') === 0 || ua.indexOf('windows') >= 0;
  const phone = /iphone|ipad|android/.test(ua);
  document.querySelectorAll('[data-os-note]').forEach(function (el) {
    if (windows) { el.hidden = true; return; }
    el.textContent = phone
      ? 'SwAssistant is a Windows desktop app. Open this page on the PC you run SolidWorks on.'
      : 'SwAssistant runs on Windows, next to SolidWorks. Download it on the PC you run SolidWorks on.';
    el.hidden = false;
  });
  if (windows) document.querySelectorAll('[data-recommended]').forEach(function (el) { el.hidden = false; });

  // 2. Turn the download buttons into direct downloads of the latest installer, when GitHub answers.
  if (!window.fetch) return;
  fetch('https://api.github.com/repos/' + REPO + '/releases/latest', { headers: { Accept: 'application/vnd.github+json' } })
    .then(function (r) { return r.ok ? r.json() : null; })
    .then(function (rel) {
      if (!rel || !rel.assets) return;
      const exe = rel.assets.filter(function (a) { return /-win-x64-setup\.exe$/i.test(a.name); })[0];
      if (!exe) return;
      const version = rel.tag_name.replace(/^v/i, '');
      const size = (exe.size / 1048576).toFixed(1) + ' MB';
      const date = new Date(rel.published_at).toLocaleDateString(undefined, { year: 'numeric', month: 'long', day: 'numeric' });
      document.querySelectorAll('a[data-download]').forEach(function (a) { a.href = exe.browser_download_url; });
      document.querySelectorAll('[data-file]').forEach(function (el) { el.textContent = exe.name + ' · ' + size; });
      document.querySelectorAll('[data-version]').forEach(function (el) {
        el.textContent = '';
        el.append('Version ' + version + ', released ' + date + '. ');
        const notes = document.createElement('a');
        notes.href = rel.html_url;
        notes.textContent = 'What’s new';
        el.append(notes);
      });
    })
    .catch(function () { /* keep the release-page links */ });
})();
