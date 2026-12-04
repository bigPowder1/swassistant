# SwAssistant

**An AI assistant for SolidWorks that uses the Claude or ChatGPT plan you already have.** Name the dimensions
that matter, give them limits and rules, try new values in a live 3D preview, and let the AI suggest changes that
you approve before anything happens in SolidWorks.

![SwAssistant with a mast part: the parameter sheet, and the 3D view previewing a longer mast](docs-site/img/app.png)

> **Beta.** This is an early version for testers. It never saves your SolidWorks files, but keep backups and
> please [report anything odd](#reporting-a-problem). SwAssistant is an independent project, not affiliated with
> or endorsed by Dassault Systèmes.

**Download page with pictures and an install guide: <https://bigpowder1.github.io/swassistant/>**

## Download

| | |
|---|---|
| **Windows 10/11 (64-bit)** | [`SwAssistant-<version>-win-x64-setup.exe`](https://github.com/bigPowder1/swassistant/releases/latest) |

The file is under *Assets* on the [latest release page](https://github.com/bigPowder1/swassistant/releases/latest).

You need:
- SolidWorks 2023 or later (tested with SolidWorks 2026)
- For the AI chat (optional): a ChatGPT Plus/Pro or Claude Pro/Max plan. No API key needed.

## Installing (the beta isn't code-signed yet)

Code-signing costs money, so Windows warns the first time. This is expected. Full guide with every screen:
[install guide](https://bigpowder1.github.io/swassistant/install.html).

1. Run the `SwAssistant-…-setup.exe` you downloaded. If **"Windows protected your PC"** appears, click
   **More info**, then **Run anyway**. On PCs with **Smart App Control** turned on, Windows blocks unsigned apps
   with no "Run anyway" button; SwAssistant can't be installed there until a signed version is out.
2. Click through the installer. It installs for you only and doesn't need admin rights. Options:
   - **Start SwAssistant when I sign in** (on by default): it waits quietly in the notification area.
   - **Show SwAssistant inside SolidWorks** (off by default): adds a SwAssistant tab to SolidWorks' task pane.
     Windows asks for admin rights once for this. You can turn it on later in SwAssistant's settings instead.
3. At the end, leave **Start SwAssistant now** ticked. The SwAssistant window opens.

Next time, open it from the Start menu: type **SwAssistant**. Closing the window keeps SwAssistant running in the
notification area (bottom right, next to the clock; it may be under the **^**), so it opens again instantly. To
stop it completely: right-click that icon, **Quit SwAssistant**.

**Updating:** SwAssistant updates itself. When a new version is out it downloads it in the background; click
**Restart to update** (bottom left in SwAssistant, or the icon by the clock), or it installs the next time you quit
SwAssistant. Your parameter sheets and settings are kept. It never closes SolidWorks: if SolidWorks has the
SwAssistant pane open, the update waits until you close SolidWorks. (0.1.0-beta.1 only tells you about a new
version; download and run that installer once, and updates are automatic from then on.)

To uninstall: Windows Settings → Apps → SwAssistant → Uninstall. It asks whether to keep your parameter sheets
and settings.

## First steps

1. Start SolidWorks and open a part or assembly. SwAssistant shows it in 3D within a few seconds.
2. **Parameters**: click *Add a parameter*, pick a dimension or global variable, and give it a name and limits.
   Add rules in plain words, optionally with a check like `Width - 2*Wall >= 20`.
3. Drag a slider or type a value. The 3D view previews the change (a hidden copy is rebuilt; your model isn't
   touched). Turn on a parameter's *Show dimension* switch to see its dimension on the model.
4. Click **Push to SolidWorks** to change the real model. **Undo** puts it back. Save in SolidWorks when you're happy.
5. **Connect your AI** (bottom of the sidebar):
   - **ChatGPT**: sign in with your ChatGPT account in the browser, then chat in the *Chat* tab.
   - **Claude**: if you have [Claude Code](https://claude.com/code) installed and signed in, chat in the *Chat*
     tab; or add SwAssistant to the Claude Desktop app with one click and chat there.

   The AI reads your model and parameter sheet and *proposes* changes. Nothing changes until you click
   **Apply**.

**Settings** (the gear at the bottom left): show SwAssistant inside SolidWorks, start with Windows, the update
check, the log folder, and **Report a problem**. The notification-area icon's right-click menu has the same,
plus *Restart SwAssistant* and *Open in your browser*.

## Privacy

- SwAssistant runs on your PC and only accepts connections from your PC (`localhost`).
- Your models never leave your PC except what you ask your AI about: the AI you connect (Claude or ChatGPT,
  under your own account and their terms) sees the model summary, parameters and pictures it asks for.
- No analytics or telemetry. Once a day SwAssistant asks GitHub whether a newer version exists and, if so,
  downloads it from GitHub (it sends nothing about you or your models). Turn it off in Settings (the gear) →
  *Check for updates*.
- Your ChatGPT sign-in is stored encrypted for your Windows user in `%LOCALAPPDATA%\SwAssistant`.

## Known issues

- Previewing an assembly change updates the changed parts but doesn't re-solve mates.
- Feature colours aren't shown while a preview is on screen.
- If SwAssistant says it isn't running: right-click its notification-area icon → *Restart SwAssistant*.

## Reporting a problem

Settings (the gear) → **Report a problem** opens a form on GitHub's [Issues](https://github.com/bigPowder1/swassistant/issues)
tab with your version filled in. It helps to attach the log (Settings → *Open the log folder*). Check it first:
it contains your model file names.

## For developers

See [BUILDING.md](BUILDING.md). SwAssistant is [MIT licensed](LICENSE); see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

SwAssistant is an independent project, not affiliated with or endorsed by Dassault Systèmes, Anthropic or
OpenAI. SOLIDWORKS is a registered trademark of Dassault Systèmes SolidWorks Corporation.
