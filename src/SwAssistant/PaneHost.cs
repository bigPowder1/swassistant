using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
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
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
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
                // Use our own loader: SolidWorks ships an older WebView2Loader.dll in its program folder.
                CoreWebView2Environment.SetLoaderDllFolderPath(Path.Combine(Path.GetDirectoryName(typeof(PaneHost).Assembly.Location), "runtimes", "win-x64", "native"));
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AddIn.DataFolder, "WebView2"));
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                web.CoreWebView2.WebMessageReceived += async (s, e) => { if (e.TryGetWebMessageAsString() == "retry") await Connect(); };
                web.CoreWebView2.NavigationCompleted += async (s, e) =>
                {
                    // The server went away (quit, or restarted on another port): find it again. Only for the
                    // server's own page; a replaced navigation (OperationCanceled) is not a failure, and reacting
                    // to it would loop: "Starting" replaces the page, the page replaces "Starting", and so on.
                    if (e.IsSuccess || connecting || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    if (server == null || !web.CoreWebView2.Source.StartsWith(server, StringComparison.OrdinalIgnoreCase)) return;
                    AddIn.Log($"Page failed to load ({e.WebErrorStatus}); reconnecting.");
                    await Task.Delay(1000);
                    await Connect();
                };
                // Links that leave SwAssistant (help, sign-in) open in the normal browser.
                web.CoreWebView2.NewWindowRequested += (s, e) => { e.Handled = true; Open(e.Uri); };
                await Connect();
            }
            catch (Exception ex)
            {
                AddIn.Log("WebView2: " + ex);
                Controls.Clear();
                Controls.Add(new Label { Dock = DockStyle.Fill, Padding = new Padding(12), Text = "SwAssistant's pane needs the Microsoft Edge WebView2 Runtime: " + ex.Message });
            }
        }

        async Task Connect()
        {
            if (connecting) return;
            connecting = true;
            try
            {
                Show("Starting SwAssistant…", null);
                int port = await Running();
                if (port == 0)
                {
                    string exe = Path.Combine(AppDir, "SwAssistant.exe");
                    if (!File.Exists(exe)) { Show("SwAssistant.exe isn't next to the add-in.", "Reinstall SwAssistant, then restart SolidWorks."); return; }
                    Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = false, WorkingDirectory = AppDir });
                    for (int i = 0; i < 60 && port == 0; i++)
                    {
                        await Task.Delay(500);
                        port = await Running();
                    }
                }
                if (port == 0) { server = null; AddIn.Log("The server didn't start within 30 s."); Show("SwAssistant didn't start.", "Its log folder is in SwAssistant's tray menu (the icon by the clock)."); }
                else { server = $"http://localhost:{port}/"; web.CoreWebView2.Navigate(server); }
            }
            catch (Exception ex)
            {
                AddIn.Log("Connect: " + ex);
                Show("Couldn't reach SwAssistant.", ex.Message);
            }
            finally
            {
                connecting = false;
            }
        }

        // The port of the running server (from session.json), or 0.
        static async Task<int> Running()
        {
            try
            {
                string file = Path.Combine(AddIn.DataFolder, "session.json");
                if (!File.Exists(file)) return 0;
                int port = (int)JObject.Parse(File.ReadAllText(file))["port"];
                return (await http.GetAsync($"http://localhost:{port}/").ConfigureAwait(false)).IsSuccessStatusCode ? port : 0;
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
