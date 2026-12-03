using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SwAssistant.Common;

namespace SwAssistantTray
{
    // SwAssistant's own window: the page in a WebView2 (the Edge engine), with no address bar. Closing it
    // only closes the window; SwAssistant keeps running in the notification area. The window is disposed on
    // close, so its browser processes don't hold memory while it's shut.
    sealed class AppWindow : Form
    {
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
        string url;

        public AppWindow(string url)
        {
            this.url = url;
            Text = "SwAssistant";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            // Sizes are in physical pixels (the app is per-monitor DPI aware): scale the design sizes by the display's.
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = Math.Max(1f, g.DpiX / 96f);
            int Px(int logical) => (int)Math.Round(logical * scale);
            MinimumSize = new Size(Px(440), Px(520));
            StartPosition = FormStartPosition.Manual;
            var b = AppSettings.WindowBounds;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (b != null && b.Length == 4 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(b[0], b[1], b[2], b[3]))))
                Bounds = new Rectangle(b[0], b[1], Math.Max(b[2], MinimumSize.Width), Math.Max(b[3], MinimumSize.Height));
            else
            {
                var size = new Size(Math.Min(Px(1440), area.Width * 9 / 10), Math.Min(Px(920), area.Height * 9 / 10));
                Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
            }
            if (AppSettings.WindowMaximized) WindowState = FormWindowState.Maximized;
            Controls.Add(web);
            Load += async (s, e) =>
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppSettings.DataDir, "WebView2-app"));
                    await web.EnsureCoreWebView2Async(env);
                    var core = web.CoreWebView2;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.IsZoomControlEnabled = true;
                    core.DocumentTitleChanged += (_, __) => Text = string.IsNullOrWhiteSpace(core.DocumentTitle) || core.DocumentTitle.StartsWith("localhost") ? "SwAssistant" : core.DocumentTitle;
                    // Anything that isn't SwAssistant's page (help, GitHub, ChatGPT sign-in) opens in the normal browser.
                    core.NewWindowRequested += (_, a) => { a.Handled = true; AppSettings.Shell(a.Uri); };
                    core.NavigationStarting += (_, a) =>
                    {
                        if (a.Uri.StartsWith("data:") || a.Uri.StartsWith("about:") || a.Uri.StartsWith(Origin(this.url))) return;
                        a.Cancel = true;
                        AppSettings.Shell(a.Uri);
                    };
                    core.NavigationCompleted += (_, a) =>
                    {
                        if (!a.IsSuccess && a.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                            core.NavigateToString("<!doctype html><meta name=color-scheme content='light dark'><body style=\"font:14px/1.5 'Segoe UI',sans-serif;padding:32px\">" +
                                "<p style='font-weight:600;margin:0 0 6px'>SwAssistant isn't answering.</p><p style='margin:0;opacity:.75'>Right-click the SwAssistant icon in the notification area and choose Restart SwAssistant.</p>");
                    };
                    // The page says which theme it shows; the title bar matches it.
                    core.WebMessageReceived += (_, a) =>
                    {
                        try { if (Newtonsoft.Json.Linq.JObject.Parse(a.WebMessageAsJson)["theme"] is Newtonsoft.Json.Linq.JToken t) DarkTitleBar((string)t == "dark"); } catch { }
                    };
                    core.Navigate(this.url);
                }
                catch (Exception ex)
                {
                    // No WebView2 runtime: the page opens in the browser instead.
                    Server.Log("App window: " + ex.Message);
                    AppSettings.Shell(this.url);
                    Close();
                }
            };
            FormClosing += (s, e) =>
            {
                var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                AppSettings.SaveWindow(new[] { r.X, r.Y, r.Width, r.Height }, WindowState == FormWindowState.Maximized);
            };
        }

        // After a restart the server may be on another port.
        public void Go(string newUrl)
        {
            url = newUrl;
            if (web.CoreWebView2 != null) web.CoreWebView2.Navigate(url);
        }

        public void Bring()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void DarkTitleBar(bool dark)
        {
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 20H1+, 11)
            // Windows only repaints the frame when the window is activated or resized.
            if (Visible) { var s = Size; Size = new Size(s.Width + 1, s.Height); Size = s; }
        }

        static string Origin(string u) => new Uri(u).GetLeftPart(UriPartial.Authority);
    }
}
