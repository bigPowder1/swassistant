# Changelog

## 0.1.0-beta.3

- Live preview keeps the model's features: while you change a value, the 3D view still shows every feature as its
  own layer (with its outlines, colours and Layers settings), instead of turning the part into one plain body
  until you push. Previews are also quicker to build.
- Dimensions have a **Show dimension** switch on each parameter instead of popping up when you hover. Turn on as
  many as you like; SwAssistant remembers them for each model. They're drawn in the app's own style, stand clear
  of the part so they're easy to read, and follow the preview as you change values.
- The logo cube is frosted glass and turns as a whole to point its corner at the pointer. The cube in the 3D view
  spins while a model is loading.

## 0.1.0-beta.2

- SwAssistant updates itself, like a normal app: a new version downloads in the background (checked against its
  checksum), then **Restart to update** at the bottom left installs it and opens SwAssistant again. Or it
  installs the next time you quit SwAssistant. It never closes SolidWorks: with the SwAssistant pane open, the
  update waits until SolidWorks is closed. The *Check for updates* switch in Settings turns it off.
- If SwAssistant is briefly busy and the parameter sheet can't load, it now says so and tries again by itself,
  instead of showing "Failed to fetch" and an empty sheet.

## 0.1.0-beta.1

First beta, for testers.

- Parameter sheet: name the dimensions and global variables that matter, give them limits and rules, and see
  every check update as you type. Sliders for quick changes.
- Live preview: change values and watch the part or assembly update in SwAssistant's 3D view, then push all
  the changes to SolidWorks at once (and undo them).
- Hover a parameter to see its dimension on the model.
- AI chat with your own Claude or ChatGPT plan (no API keys). The AI proposes changes; nothing changes until
  you click Apply, and SwAssistant never saves your files.
- Connect Claude Desktop or Claude Code to your SolidWorks (MCP).
- Its own window (no browser needed), plus a notification-area icon that keeps it ready.
- Settings (the gear): show inside SolidWorks as a task pane, start with Windows, a daily update check you can
  turn off, the log folder, and "Report a problem".

Known issues:
- Tested on SolidWorks 2026 (3DEXPERIENCE R2026x) on Windows 11. Other versions from 2023 on should work but
  are untested.
- Previewing changes in an assembly updates the changed parts but doesn't re-solve mates.
- Feature colours aren't shown while a preview is on screen.
- The installer isn't code-signed yet, so Windows warns before running it (see the README).
