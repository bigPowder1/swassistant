# Building SwAssistant

You need Windows (or WSL on Windows), the [.NET SDK](https://dotnet.microsoft.com/download) 8 or later (it
builds the .NET Framework 4.8 projects), and SolidWorks to run it.

## SolidWorks interop files

The code compiles against SolidWorks' interop assemblies, which are Dassault's files and are not in this
repository. Either:

- copy `SolidWorks.Interop.sldworks.dll`, `SolidWorks.Interop.swconst.dll` and
  `SolidWorks.Interop.swpublished.dll` from your SolidWorks install's `api\redist` folder into `lib\`
  (gitignored), or
- leave `lib\` empty: the build then downloads a public NuGet package of them (compile-only).

Either way only the types SwAssistant calls are compiled in, so nothing of Dassault's is shipped.

## Build and run

```
dotnet build SwAssistant.sln -c Release
out\app\SwAssistant.exe              # the app: starts the server and opens its window (http://localhost:8765 inside)
out\app\SwInspect.exe serve          # or just the server, in a console
out\app\SwInspect.exe                # command-line model inspection (see its usage text)
```

| Project | Output | What it is |
|---|---|---|
| `src/SwAssistantTray` | `SwAssistant.exe` | the app people start: runs the server, shows the page in its own WebView2 window, tray icon, logs, update check |
| `src/Shared` | (compiled into both exes) | the app settings both the tray menu and the page's settings menu change |
| `src/SwInspect` | `SwInspect.exe` + `ui\` | the local web server (localhost only) and the browser UI; also a CLI |
| `src/SwMcp` | `SwMcp.exe` | MCP server Claude Desktop / Claude Code start; forwards to the running server |
| `src/SwAssistant` | `addin\SwAssistant.AddIn.dll` | optional SolidWorks task pane (WebView2) showing the same page |

The UI is plain ES modules in `src/SwInspect/ui` (no build step); edits show after a reload.

## Installer

`installer/SwAssistant.iss` is an [Inno Setup 6](https://jrsoftware.org/isinfo.php) script. Locally:
`tools/release.sh` (WSL) builds everything and writes `dist/SwAssistant-<version>-win-x64-setup.exe`.
Releases are built by GitHub Actions: bump `<Version>` in `Directory.Build.props`, add a CHANGELOG entry, and
push a tag `v<version>`. The workflow checks the tag matches, builds, and uploads a draft release.

## Download site

`docs-site/` is the download page and install guide at <https://bigpowder1.github.io/swassistant/>: plain HTML,
CSS and a little JavaScript (the download buttons fetch the latest installer's link from GitHub's API; without
JavaScript they go to the latest release page). `.github/workflows/pages.yml` publishes it on every push to `main`
that changes it. To preview it, open `docs-site/index.html` in a browser (fonts load only when it's served, e.g.
`python3 -m http.server -d docs-site`).

Releases: the draft's notes come from `.github/release-notes-template.md` with this version's section of
`CHANGELOG.md` filled in.

## Where things are kept on a user's PC

| | |
|---|---|
| `%LOCALAPPDATA%\Programs\SwAssistant` | the app |
| `%LOCALAPPDATA%\SwAssistant` | settings, parameter sheets (`sheets\`), AI sign-in (`ai.json`, encrypted for the Windows user), `session.json`, `logs\` |
| `HKCU\Software\SolidWorks\AddInsStartup\{6E0C1F7A-…}` | load the task pane at SolidWorks start-up (this user) |
| `HKLM\SOFTWARE\SolidWorks\Addins\{6E0C1F7A-…}` | the add-in's registration (only if the task pane was turned on) |
