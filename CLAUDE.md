# Publishing this project on GitHub for others to download

## About this project
- What it is: SwAssistant, a Windows app that connects your own Claude or ChatGPT plan to SolidWorks:
  a parameter sheet with rules, live preview of changes, and an AI chat that proposes changes you approve.
- Who downloads it: engineers who use SolidWorks (a senior project team, former coworkers), not programmers.
- Platforms: Windows 10/11 x64 only (SolidWorks is Windows-only). No macOS or Linux builds.
- GitHub account: bigPowder1   Repo name: swassistant

## Ground rules (always)
- Ask me before any step that is public or hard to undo: creating the GitHub repo, making it public, the first
  push, publishing a release, enabling GitHub Pages. Commit locally freely; push only when I say so.
- Never put personal information in the public repo: my real name, school email, home paths
  (/home/<me>, C:\Users\<me>), cloud-drive folder names, classmates' names, or anything copied from course
  material I don't own (handouts, instructor code, graded work). If something might be private, ask.
- Commit as my GitHub noreply address, set per repo (never my personal email):
  `git config user.name bigPowder1` and `git config user.email 312005453+bigPowder1@users.noreply.github.com`.
- Never commit secrets: API keys, tokens, .env files, passwords. Add them to .gitignore first.
- Never commit SolidWorks' interop DLLs (Dassault's files). Local builds read them from `lib/` (gitignored).

## Making the public repo
1. If the working folder's git history ever contained private files, do NOT push that history. Copy the
   files I want public into a new folder, `git init -b main` there, and make one fresh first commit.
   (This repo was made that way from the private solidworks_plugins repo, without the skirt configurator.)
2. Before the first push, run these checks and show me the output:
   - `git ls-files` (list everything that will be published; I review it)
   - `git grep -nIi -f ~/private-patterns.txt` must print nothing. That file lives OUTSIDE the repo, one
     pattern per line: my real name, usernames, home paths, classmates' and instructors' names.
   - No large binaries or build output committed (dist/, build/, out/, node_modules/, *.exe, *.zip, *.dll):
     add them to .gitignore.
3. Create the empty repo on GitHub (no README/licence from GitHub, to avoid a merge), then
   `git remote add origin ...` and `git push -u origin main`. Use the `gh` CLI (it's installed).

## Files every public repo needs
- README.md: what it is in one sentence, a screenshot if it has a UI, a big "Download" section linking to
  https://github.com/bigPowder1/swassistant/releases/latest, step-by-step install for each platform
  (written for a non-programmer), known issues, how to report a bug (Issues tab).
- LICENSE: ask me which one. MIT or Apache-2.0 for "anyone may use it"; Apache-2.0 if I want a patent
  clause and a NOTICE file.
- If it bundles other people's code or uses trademarks, a THIRD_PARTY_NOTICES.md and a short trademark
  disclaimer ("not affiliated with or endorsed by X"). Here: SolidWorks/Dassault Systèmes, Claude/Anthropic,
  ChatGPT/OpenAI; bundled three.js, Newtonsoft.Json, WebView2 SDK, the UI fonts.
- .gitignore suited to the language.

## Downloads (GitHub Releases)
- People download built files from the Releases page, not the source code. Never commit the built files.
- Build them with a GitHub Actions workflow (.github/workflows/release.yml) triggered by pushing a tag
  `v<version>`: build on windows-latest, upload the files to a DRAFT release.
  I review the draft and click Publish myself.
- Name files so people can pick the right one: `SwAssistant-<version>-win-x64-setup.exe`.
- The version in the code (`<Version>` in Directory.Build.props) must equal the tag (the workflow checks
  this and fails if not).
- Pre-releases ("v1.0.0-beta.1") don't show up as "latest". If the README links to releases/latest, publish
  betas as normal releases.
- Add a ci.yml workflow that builds and tests every push, so a broken main is caught before a release.

## Unsigned apps (no paid certificates)
- Windows shows "Windows protected your PC" (SmartScreen): the README must say "More info > Run anyway".
- Mention that code signing can be added later; don't set it up unless I ask (it costs money).

## Before each release, check
- Fresh clone builds and tests pass with nothing from my machine (no hidden local files or paths).
- Download the draft's installer on a clean machine (or a VM) and actually install and run it.
- The release notes say what changed, and any known problems.
- Run the private-pattern grep again.

## Optional
- GitHub Pages download site (docs/ folder or a `pages.yml` workflow), only if I ask.
- Ask before adding analytics, auto-update, telemetry or anything that contacts a server.
