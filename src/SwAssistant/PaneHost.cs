using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json.Linq;

namespace SwAssistant
{
    // The task pane's content: a WebView2 browser showing the SwAssistant page. The page comes from the
    // SwAssistant server (run by SwAssistant.exe, one folder up); if it isn't running, the pane starts it.
    sealed class PaneHost : UserControl
    {
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };
        static string AppDir => Path.GetDirectoryName(Path.GetDirectoryName(typeof(PaneHost).Assembly.Location));
        bool connecting;
        string server;   // http://localhost:{port}/ once connected

        public PaneHost()
        {
            Controls.Add(web);
            CreateControl();
            Init();
        }

        async void Init()
        {
            try
            {
                AddIn.Log("Pane: starting WebView2.");
                // Use our own loader: SolidWorks ships an older WebView2Loader.dll in its program folder.
                CoreWebView2Environment.SetLoaderDllFolderPath(Path.Combine(Path.GetDirectoryName(typeof(PaneHost).Assembly.Location), "runtimes", "win-x64", "native"));
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AddIn.DataFolder, "WebView2"));
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                web.CoreWebView2.WebMessageReceived += (s, e) => { if (e.TryGetWebMessageAsString() == "retry") Connect(); };
                web.CoreWebView2.NavigationCompleted += (s, e) =>
                {
                    // The server went away (quit, or restarted on another port): find it again. Only for the
                    // server's own page; a replaced navigation (OperationCanceled) is not a failure, and reacting
                    // to it would loop: "Starting" replaces the page, the page replaces "Starting", and so on.
                    if (e.IsSuccess || connecting || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    if (server == null || !web.CoreWebView2.Source.StartsWith(server, StringComparison.OrdinalIgnoreCase)) return;
                    AddIn.Log($"Pane: the page failed to load ({e.WebErrorStatus}); reconnecting.");
                    After(1000, Connect);
                };
                // Links that leave SwAssistant (help, sign-in) open in the normal browser.
                web.CoreWebView2.NewWindowRequested += (s, e) => { e.Handled = true; Open(e.Uri); };
                AddIn.Log("Pane: WebView2 ready.");
                Connect();
            }
            catch (Exception ex)
            {
                AddIn.Log("WebView2: " + ex);
                Controls.Clear();
                Controls.Add(new Label { Dock = DockStyle.Fill, Padding = new Padding(12), Text = "SwAssistant's pane needs the Microsoft Edge WebView2 Runtime: " + ex.Message });
            }
        }

        // Everything below runs on SolidWorks' UI thread, without async/await: inside SolidWorks an awaited
        // background task may never hand control back to the pane, which left it on "Starting" for good.
        // Checking for the server is a quick local connection, and waiting uses a timer on the pane itself.
        void Connect()
        {
            if (connecting) return;
            connecting = true;
            try
            {
                Show("Starting SwAssistant…", null);
                int port = Running();
                AddIn.Log(port != 0 ? $"Pane: SwAssistant is running on port {port}." : "Pane: SwAssistant isn't running; starting it.");
                if (port != 0) { Go(port); return; }
                string exe = Path.Combine(AppDir, "SwAssistant.exe");
                if (!File.Exists(exe)) { Fail("SwAssistant.exe isn't next to the add-in.", "Reinstall SwAssistant, then restart SolidWorks."); return; }
                Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = false, WorkingDirectory = AppDir });
                int tries = 0;
                var wait = new Timer { Interval = 500 };
                wait.Tick += (s, e) =>
                {
                    int p = Running();
                    if (p == 0 && ++tries < 60) return;
                    wait.Stop();
                    wait.Dispose();
                    if (p != 0) Go(p);
                    else { AddIn.Log("Pane: SwAssistant didn't start within 30 s."); Fail("SwAssistant didn't start.", "Its log folder is in SwAssistant's tray menu (the icon by the clock)."); }
                };
                wait.Start();
            }
            catch (Exception ex)
            {
                AddIn.Log("Pane: " + ex);
                Fail("Couldn't reach SwAssistant.", ex.Message);
            }
        }

        void Go(int port)
        {
            connecting = false;
            server = $"http://localhost:{port}/";
            web.CoreWebView2.Navigate(server);
        }

        void Fail(string title, string detail)
        {
            connecting = false;
            server = null;
            Show(title, detail);
        }

        void After(int ms, Action then)
        {
            var t = new Timer { Interval = ms };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); then(); };
            t.Start();
        }

        // The port of the running server (from session.json) if something answers on it, else 0.
        static int Running()
        {
            try
            {
                string file = Path.Combine(AddIn.DataFolder, "session.json");
                if (!File.Exists(file)) return 0;
                int port = (int)JObject.Parse(File.ReadAllText(file))["port"];
                using (var tcp = new TcpClient())
                {
                    var attempt = tcp.BeginConnect(IPAddress.Loopback, port, null, null);
                    bool ok = attempt.AsyncWaitHandle.WaitOne(500) && tcp.Connected;
                    return ok ? port : 0;
                }
            }
            catch { return 0; }
        }

        void Show(string title, string detail)
        {
            string E(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            web.CoreWebView2?.NavigateToString("<!doctype html><html><head><meta name=color-scheme content='light dark'></head>" +
                "<body style=\"font:14px/1.45 'Segoe UI',sans-serif;padding:20px;margin:0\">" +
                $"<p style='font-weight:600;margin:0 0 6px'>{E(title)}</p>" +
                (detail == null ? "" : $"<p style='margin:0 0 14px;opacity:.75'>{E(detail)}</p><button onclick=\"chrome.webview.postMessage('retry')\" style='font:inherit;padding:4px 12px'>Try again</button>") +
                "</body></html>");
        }

        static void Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }
    }
}
