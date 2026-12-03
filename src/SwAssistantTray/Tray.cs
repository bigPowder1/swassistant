using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SwAssistant.Common;

namespace SwAssistantTray
{
    // The notification-area icon: starts the server, opens SwAssistant's window, and holds a short menu. The
    // same settings are in the page's settings menu (they share AppSettings).
    sealed class Tray : ApplicationContext
    {
        readonly NotifyIcon icon;
        readonly Server server = new Server();
        readonly SynchronizationContext ui;
        readonly EventWaitHandle openSignal, quitSignal, updateSignal;
        readonly System.Windows.Forms.Timer daily = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000 };
        readonly ToolStripMenuItem addinItem, startupItem, updatesItem, restartItem;
        readonly System.Windows.Forms.Timer waitForFiles = new System.Windows.Forms.Timer { Interval = 15000 };
        AppWindow window;
        Action balloonClick;
        int restarts;
        bool quitting;

        public Tray(bool openWindow)
        {
            // WinForms' context only exists once a control has been made.
            new Control().CreateControl();
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            var menu = new ContextMenuStrip();
            restartItem = new ToolStripMenuItem("Restart to update", null, (s, e) => UpdateNow()) { Font = new Font(menu.Font, FontStyle.Bold) };
            menu.Items.Add(restartItem);
            menu.Items.Add(new ToolStripMenuItem("Open SwAssistant", null, (s, e) => Open()) { Font = new Font(menu.Font, FontStyle.Bold) });
            menu.Items.Add("Open in your browser", null, (s, e) => OpenInBrowser());
            menu.Items.Add("Restart SwAssistant", null, async (s, e) => await Restart());
            menu.Items.Add(new ToolStripSeparator());
            addinItem = new ToolStripMenuItem("Show inside SolidWorks", null, (s, e) => ToggleAddIn()) { ToolTipText = "A SwAssistant tab in SolidWorks' task pane. Turning it on the first time asks for admin rights." };
            startupItem = new ToolStripMenuItem("Start with Windows", null, (s, e) => { AppSettings.StartWithWindows = !AppSettings.StartWithWindows; });
            updatesItem = new ToolStripMenuItem("Check for updates automatically", null, (s, e) => { AppSettings.CheckUpdates = !AppSettings.CheckUpdates; });
            menu.Items.AddRange(new ToolStripItem[] { addinItem, startupItem, updatesItem });
            menu.Items.Add("Check for updates now", null, async (s, e) => await CheckUpdates(manual: true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open the log folder", null, (s, e) => AppSettings.Shell(AppSettings.LogDir));
            menu.Items.Add("Report a problem…", null, (s, e) => AppSettings.Shell(AppSettings.IssueUrl));
            menu.Items.Add(new ToolStripMenuItem($"SwAssistant {AppSettings.Version}") { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit SwAssistant", null, (s, e) => Quit(installUpdate: true));
            menu.Opening += (s, e) =>
            {
                var ready = AppSettings.ReadyUpdate;
                restartItem.Visible = ready != null;
                if (ready is (string v, string _)) restartItem.Text = $"Restart to update to {v}";
                addinItem.Visible = AppSettings.AddInAvailable;
                addinItem.Checked = AppSettings.AddInOn;
                startupItem.Checked = AppSettings.StartWithWindows;
                updatesItem.Checked = AppSettings.CheckUpdates;
            };

            icon = new NotifyIcon
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                Text = "SwAssistant: starting",
                ContextMenuStrip = menu,
                Visible = true,
            };
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Open(); };
            icon.BalloonTipClicked += (s, e) => { var a = balloonClick; balloonClick = null; a?.Invoke(); };

            // A second SwAssistant.exe (Start menu again, the add-in) asks this one to open the window or quit.
            openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.OpenSignal);
            quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitSignal);
            updateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.UpdateSignal);   // the page's "Restart to update"
            ThreadPool.RegisterWaitForSingleObject(updateSignal, (_, __) => ui.Post(o => UpdateNow(), null), null, -1, false);
            waitForFiles.Tick += (s, e) => { if (AppSettings.UpdateBlockedBy() == null) { waitForFiles.Stop(); UpdateNow(); } };
            ThreadPool.RegisterWaitForSingleObject(openSignal, (_, __) => ui.Post(o => Open(), null), null, -1, false);
            ThreadPool.RegisterWaitForSingleObject(quitSignal, (_, __) => ui.Post(o => Quit(installUpdate: false), null), null, -1, true);

            server.Exited += code => ui.Post(async o => await Crashed(code), null);
            daily.Tick += async (s, e) => { if (AppSettings.UpdateCheckDue) await CheckUpdates(manual: false); };
            daily.Start();
            ui.Post(async o => await Begin(openWindow), null);
        }

        async Task Begin(bool openWindow)
        {
            if (!await StartServer()) return;
            if (openWindow) Open();
            await Task.Delay(15000);
            if (AppSettings.UpdateCheckDue) await CheckUpdates(manual: false);
        }

        async Task<bool> StartServer()
        {
            icon.Text = "SwAssistant: starting";
            try
            {
                await server.Start();
                icon.Text = $"SwAssistant {AppSettings.Version}";
                Server.Log($"SwAssistant {AppSettings.Version} running at {server.Url}");
                window?.Go(server.Url);
                return true;
            }
            catch (Exception ex)
            {
                Server.Log("Start failed: " + ex);
                icon.Text = "SwAssistant: couldn't start";
                Balloon("SwAssistant couldn't start", ex.Message + " Click to open the log folder.", ToolTipIcon.Error, () => AppSettings.Shell(AppSettings.LogDir));
                return false;
            }
        }

        // SwAssistant's window (one; brought to the front if it's open).
        void Open()
        {
            if (!server.Running)
            {
                Balloon("SwAssistant isn't running", "Click to start it again.", ToolTipIcon.Warning, async () => { if (await StartServer()) Open(); });
                return;
            }
            if (window == null || window.IsDisposed)
            {
                window = new AppWindow(server.Url);
                window.FormClosed += (s, e) => { window.Dispose(); window = null; };
            }
            window.Bring();
        }

        void OpenInBrowser()
        {
            if (server.Running) AppSettings.Shell(server.Url);
            else Open();
        }

        async Task Restart()
        {
            server.Stop();
            if (await StartServer()) Balloon("SwAssistant restarted", "Click to open it.", ToolTipIcon.Info, Open);
        }

        // The server stopped by itself: start it again (a few times), else say so.
        async Task Crashed(int code)
        {
            if (quitting) return;
            Server.Log($"The server stopped unexpectedly (exit code {code}).");
            if (++restarts <= 3 && await StartServer()) return;
            icon.Text = "SwAssistant: stopped";
            Balloon("SwAssistant stopped", "It stopped unexpectedly. Click to start it again; the log folder has the details.", ToolTipIcon.Error, async () => { restarts = 0; if (await StartServer()) Open(); });
        }

        async Task CheckUpdates(bool manual)
        {
            try
            {
                var found = await AppSettings.CheckForUpdate();
                if (found == null)
                {
                    if (manual) Balloon("SwAssistant is up to date", $"You have the newest version ({AppSettings.Version}).", ToolTipIcon.Info, null);
                    return;
                }
                if (!AppSettings.CanAutoUpdate || found.Installer == null)
                {
                    Balloon($"SwAssistant {found.Version} is available", $"You have {AppSettings.Version}. Click to download it.", ToolTipIcon.Info, () => AppSettings.Shell(found.Page));
                    return;
                }
                // Download in the background, then offer the restart.
                await AppSettings.DownloadUpdate(found);
                Server.Log($"Update {found.Version} downloaded and checked.");
                Balloon($"SwAssistant {found.Version} is ready", "Click to restart SwAssistant and update. Or it updates the next time you quit it.", ToolTipIcon.Info, UpdateNow);
            }
            catch (Exception ex)
            {
                Server.Log("Update check failed: " + ex.Message);
                if (manual) Balloon("Couldn't check for updates", ex.Message, ToolTipIcon.Warning, null);
            }
        }

        void ToggleAddIn()
        {
            bool turnOn = !AppSettings.AddInOn;
            string problem = AppSettings.TurnAddIn(turnOn);
            if (problem != null) MessageBox.Show(problem, "SwAssistant", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else MessageBox.Show(turnOn
                    ? "SwAssistant will appear in SolidWorks' task pane (the tabs on the right) the next time SolidWorks starts."
                    : "SwAssistant won't load in SolidWorks any more. Restart SolidWorks to close the pane.",
                "SwAssistant", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // "Restart to update": runs the downloaded installer silently and starts SwAssistant again. If SolidWorks
        // (or Claude) has SwAssistant's files open, waits until they're closed instead; it never closes them.
        void UpdateNow()
        {
            if (quitting || !(AppSettings.ReadyUpdate is (string version, string installer))) return;
            string blocker = AppSettings.UpdateBlockedBy();
            if (blocker != null)
            {
                Server.Log($"Update {version} waits for {blocker} to close.");
                Balloon($"Close {blocker} to finish updating", $"SwAssistant {version} installs as soon as {blocker} is closed. Save your work first; SwAssistant never closes it for you.", ToolTipIcon.Info, null);
                waitForFiles.Start();
                return;
            }
            Server.Log($"Installing update {version}.");
            Quit(installUpdate: false, then: () => AppSettings.InstallUpdate(installer, relaunch: true));
        }

        // installUpdate: Quit from the menu installs a downloaded update on the way out (like s12studio), when
        // nothing has its files open. Not when the installer or uninstaller asked SwAssistant to quit.
        void Quit(bool installUpdate, Action then = null)
        {
            if (quitting) return;
            quitting = true;
            waitForFiles.Stop();
            window?.Close();
            icon.Visible = false;
            server.Stop();
            icon.Dispose();
            try
            {
                if (then != null) then();
                else if (installUpdate && AppSettings.ReadyUpdate is (string version, string installer) && AppSettings.UpdateBlockedBy() == null)
                {
                    Server.Log($"Installing update {version} on quit.");
                    AppSettings.InstallUpdate(installer, relaunch: false);
                }
            }
            catch (Exception ex) { Server.Log("Couldn't start the update: " + ex.Message); }
            ExitThread();
        }

        void Balloon(string title, string text, ToolTipIcon kind, Action onClick)
        {
            balloonClick = onClick;
            icon.ShowBalloonTip(8000, title, text, kind);
        }
    }
}
