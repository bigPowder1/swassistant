using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwAssistant.Common
{
    // The app's own settings, shared by SwAssistant.exe (tray menu) and SwInspect.exe (the page's settings menu):
    // the SolidWorks task pane, start with Windows, the update check, the log folder. Compiled into both
    // (src/Shared), and always read fresh from the registry and settings.json, so the two never disagree.
    public static class AppSettings
    {
        public const string Repo = "bigPowder1/swassistant";
        const string AddInClsid = "{6E0C1F7A-4B5D-4C8E-9A2F-3D7B1E5A9C42}";   // SwAssistant.AddIn's [Guid]
        const string WebView2Id = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string AppDir => AppDomain.CurrentDomain.BaseDirectory;
        public static string AppExe => Path.Combine(AppDir, "SwAssistant.exe");
        public static string AddInDll => Path.Combine(AppDir, "addin", "SwAssistant.AddIn.dll");
        public static string DataDir => Folder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwAssistant"));
        public static string LogDir => Folder(Path.Combine(DataDir, "logs"));
        static string Folder(string dir) { Directory.CreateDirectory(dir); return dir; }

        public static string Version =>
            ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(AppSettings).Assembly,
                typeof(System.Reflection.AssemblyInformationalVersionAttribute)))?.InformationalVersion?.Split('+')[0] ?? "dev";

        public static string IssueUrl => $"https://github.com/{Repo}/issues/new?template=bug.yml&version={Uri.EscapeDataString(Version)}";
        public static string ReleasesUrl => $"https://github.com/{Repo}/releases/latest";

        // --- settings.json ------------------------------------------------------------------------------

        sealed class Prefs { public bool CheckUpdates = true; public DateTime LastCheck; public int[] Window; public bool Maximized; }
        static string PrefsFile => Path.Combine(DataDir, "settings.json");
        static readonly object prefsLock = new object();

        static Prefs Load()
        {
            try { return File.Exists(PrefsFile) ? JsonConvert.DeserializeObject<Prefs>(File.ReadAllText(PrefsFile)) ?? new Prefs() : new Prefs(); }
            catch { return new Prefs(); }
        }
        static void Change(Action<Prefs> edit)
        {
            lock (prefsLock)
            {
                var p = Load();
                edit(p);
                try { File.WriteAllText(PrefsFile, JsonConvert.SerializeObject(p, Formatting.Indented)); } catch { }
            }
        }

        public static bool CheckUpdates
        {
            get => Load().CheckUpdates;
            set => Change(p => p.CheckUpdates = value);
        }
        public static bool UpdateCheckDue => CheckUpdates && (DateTime.Now - Load().LastCheck).TotalHours >= 24;

        // The app window's last position and size (x, y, width, height), or null; and whether it was maximised.
        public static int[] WindowBounds => Load().Window;
        public static bool WindowMaximized => Load().Maximized;
        public static void SaveWindow(int[] bounds, bool maximized) => Change(p => { p.Window = bounds; p.Maximized = maximized; });

        // --- Start with Windows ---------------------------------------------------------------------------

        public static bool StartWithWindows
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue("SwAssistant") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("SwAssistant", $"\"{AppExe}\" --background");
                    else k.DeleteValue("SwAssistant", false);
            }
        }

        // --- The SolidWorks task pane (add-in) -------------------------------------------------------------

        // Installed with SwAssistant.exe beside it (not in a developer build without the tray app).
        public static bool AddInAvailable => File.Exists(AddInDll) && File.Exists(AppExe);

        public static bool AddInRegistered
        {
            get
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hklm.OpenSubKey($@"SOFTWARE\SolidWorks\Addins\{AddInClsid}"))
                    return key != null;
            }
        }

        public static bool AddInOn
        {
            get
            {
                if (!AddInRegistered) return false;
                using (var k = Registry.CurrentUser.OpenSubKey($@"Software\SolidWorks\AddInsStartup\{AddInClsid}"))
                    return k?.GetValue(null)?.ToString() == "1";
            }
        }

        // The Edge WebView2 runtime the task pane draws with (Windows 11 has it; Windows 10 usually does).
        public static bool HasWebView2
        {
            get
            {
                foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.CurrentUser, RegistryView.Registry64) })
                    using (var b = RegistryKey.OpenBaseKey(hive, view))
                    using (var k = b.OpenSubKey($@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{WebView2Id}"))
                        if (k?.GetValue("pv") is string pv && pv != "" && pv != "0.0.0.0") return true;
                return false;
            }
        }

        // Turns the task pane on or off for this user. Registering (the first time) asks Windows for admin,
        // through SwAssistant.exe --register-addin. Returns null when it worked, else what went wrong.
        public static string TurnAddIn(bool on)
        {
            if (!AddInAvailable) return "The SolidWorks task pane comes with the installed SwAssistant; this copy doesn't have it.";
            if (on && !HasWebView2) return "The task pane needs the Microsoft Edge WebView2 Runtime. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703, then try again.";
            if (on != AddInRegistered)
            {
                var psi = new ProcessStartInfo(AppExe, on ? "--register-addin" : "--unregister-addin")
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                };
                try
                {
                    using (var p = Process.Start(psi))
                    {
                        p.WaitForExit();
                        if (p.ExitCode != 0) return $"Windows couldn't register the add-in (code {p.ExitCode}). The log folder has details.";
                    }
                }
                catch (Win32Exception e) when (e.NativeErrorCode == 1223)
                {
                    return "Windows didn't give admin rights, so nothing changed.";
                }
            }
            string key = $@"Software\SolidWorks\AddInsStartup\{AddInClsid}";
            if (on) using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(null, 1, RegistryValueKind.DWord);
            else Registry.CurrentUser.DeleteSubKey(key, false);
            return null;
        }

        // --- Updates ----------------------------------------------------------------------------------------
        // Like s12studio: a newer release is downloaded in the background and checked against the release's
        // .sha256 file; then "Restart to update" runs the installer silently over this copy and starts it again.
        // Never while SolidWorks (or Claude) has SwAssistant's files open: then it waits until they're closed.

        public sealed class Release { public string Version, Page, Installer, Checksum; }

        // Installed copies update themselves (Inno Setup's uninstaller sits next to them); developer builds only
        // say a new version exists.
        public static bool CanAutoUpdate => File.Exists(Path.Combine(AppDir, "unins000.exe"));

        // Where the list of releases comes from. SWASSISTANT_UPDATE_FEED points it at a test feed (BUILDING.md).
        static string Feed => Environment.GetEnvironmentVariable("SWASSISTANT_UPDATE_FEED") is string f && f != ""
            ? f : $"https://api.github.com/repos/{Repo}/releases?per_page=20";

        // The newest release newer than this one (pre-releases count while this is a pre-release), or null.
        // Only reads GitHub's public list of releases; sends nothing about the user or their models.
        public static async Task<Release> CheckForUpdate()
        {
            Change(p => p.LastCheck = DateTime.Now);
            using (var http = Http(TimeSpan.FromSeconds(10)))
            {
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                var response = await http.GetAsync(Feed).ConfigureAwait(false);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no releases published yet
                response.EnsureSuccessStatusCode();
                var json = JArray.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                bool pre = Version.Contains("-");
                var best = json.Cast<JObject>()
                    .Where(r => !(bool)r["draft"] && (pre || !(bool)r["prerelease"]))
                    .Select(r => new Release
                    {
                        Version = ((string)r["tag_name"]).TrimStart('v', 'V'),
                        Page = (string)r["html_url"],
                        Installer = Asset(r, "-win-x64-setup.exe"),
                        Checksum = Asset(r, "-win-x64-setup.exe.sha256"),
                    })
                    .Where(r => CompareVersions(r.Version, Version) > 0)
                    .OrderByDescending(r => r.Version, System.Collections.Generic.Comparer<string>.Create(CompareVersions))
                    .FirstOrDefault();
                return best;
            }
        }

        static string Asset(JObject release, string suffix) =>
            (release["assets"] as JArray)?.Cast<JObject>().Select(a => (string)a["browser_download_url"])
                .FirstOrDefault(u => u != null && u.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        static HttpClient Http(TimeSpan timeout)
        {
            var http = new HttpClient { Timeout = timeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"SwAssistant/{Version}");
            return http;
        }

        static string UpdatesDir => Folder(Path.Combine(DataDir, "updates"));
        static string ReadyFile => Path.Combine(UpdatesDir, "ready.json");
        sealed class Ready { public string Version, File, Page; }

        // A downloaded, checked update newer than this copy: (version, installer path), or null. Clears out
        // updates that are no longer newer (after the update installed).
        public static (string version, string file)? ReadyUpdate
        {
            get
            {
                try
                {
                    if (!File.Exists(ReadyFile)) return null;
                    var r = JsonConvert.DeserializeObject<Ready>(File.ReadAllText(ReadyFile));
                    if (r?.Version != null && File.Exists(r.File) && CompareVersions(r.Version, Version) > 0) return (r.Version, r.File);
                    foreach (var old in Directory.GetFiles(UpdatesDir)) try { File.Delete(old); } catch { }
                }
                catch { }
                return null;
            }
        }

        // Downloads the release's installer and checks it against its .sha256 file. Returns the installer's path.
        public static async Task<string> DownloadUpdate(Release r)
        {
            if (ReadyUpdate is (string v, string ready) && v == r.Version) return ready;
            if (r.Installer == null || r.Checksum == null) throw new InvalidOperationException($"Release {r.Version} has no installer to download.");
            string file = Path.Combine(UpdatesDir, $"SwAssistant-{r.Version}-win-x64-setup.exe"), part = file + ".part";
            using (var http = Http(TimeSpan.FromMinutes(10)))
            {
                string expected = (await http.GetStringAsync(r.Checksum).ConfigureAwait(false)).Trim().Split(' ', '\t')[0].ToLowerInvariant();
                if (expected.Length != 64) throw new InvalidOperationException($"Release {r.Version}'s checksum file isn't a SHA-256.");
                using (var response = await http.GetAsync(r.Installer, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = File.Create(part))
                        await body.CopyToAsync(output).ConfigureAwait(false);
                }
                string actual;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var input = File.OpenRead(part))
                    actual = string.Concat(sha.ComputeHash(input).Select(b => b.ToString("x2")));
                if (actual != expected)
                {
                    File.Delete(part);
                    throw new InvalidOperationException($"The download of {r.Version} didn't match its checksum, so it was thrown away.");
                }
            }
            foreach (var old in Directory.GetFiles(UpdatesDir).Where(x => x != part)) try { File.Delete(old); } catch { }
            File.Move(part, file);
            File.WriteAllText(ReadyFile, JsonConvert.SerializeObject(new Ready { Version = r.Version, File = file, Page = r.Page }));
            return file;
        }

        // What keeps the update from installing right now, or null: SolidWorks with the task pane loaded, or
        // Claude Desktop / Claude Code using SwAssistant's connector. (SwAssistant's own window and server stop
        // themselves before the installer runs.)
        public static string UpdateBlockedBy()
        {
            bool InUse(string path)
            {
                if (!File.Exists(path)) return false;
                try { using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }
            if (InUse(AddInDll)) return "SolidWorks";
            if (InUse(Path.Combine(AppDir, "SwMcp.exe"))) return "Claude Desktop or Claude Code";
            return null;
        }

        // Runs the downloaded installer silently over this copy. relaunch: start SwAssistant again afterwards.
        // /NOCLOSEAPPLICATIONS: never let the installer close another program (SolidWorks) to free a file.
        public static void InstallUpdate(string installer, bool relaunch)
        {
            string log = Path.Combine(LogDir, $"update-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            Process.Start(new ProcessStartInfo(installer,
                $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /autoupdate=1 /relaunch={(relaunch ? 1 : 0)} \"/LOG={log}\"")
            { UseShellExecute = false });
        }

        // Semantic versions: 0.1.0-beta.2 < 0.1.0 < 0.1.1.
        public static int CompareVersions(string a, string b)
        {
            string[] Split(string v, out string[] preParts)
            {
                v = v.Split('+')[0];
                int dash = v.IndexOf('-');
                preParts = dash < 0 ? new string[0] : v.Substring(dash + 1).Split('.');
                return (dash < 0 ? v : v.Substring(0, dash)).Split('.');
            }
            int Num(string[] parts, int i) => i < parts.Length && int.TryParse(parts[i], out int n) ? n : 0;
            var x = Split(a, out var xp); var y = Split(b, out var yp);
            for (int i = 0; i < 3; i++)
            {
                int c = Num(x, i).CompareTo(Num(y, i));
                if (c != 0) return c;
            }
            if (xp.Length == 0 || yp.Length == 0) return yp.Length.CompareTo(xp.Length);   // a release beats its pre-releases
            for (int i = 0; i < Math.Max(xp.Length, yp.Length); i++)
            {
                if (i >= xp.Length) return -1;
                if (i >= yp.Length) return 1;
                bool xn = int.TryParse(xp[i], out int xi), yn = int.TryParse(yp[i], out int yi);
                int c = xn && yn ? xi.CompareTo(yi) : xn ? -1 : yn ? 1 : string.CompareOrdinal(xp[i], yp[i]);
                if (c != 0) return c;
            }
            return 0;
        }

        // Opens a folder or URL with Windows (Explorer, the default browser).
        public static void Shell(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }
    }
}
