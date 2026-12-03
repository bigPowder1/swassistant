using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SwAssistant.Common;

namespace SwAssistantTray
{
    // The SwAssistant server (SwInspect.exe serve) running in the background, with its output in the log folder.
    sealed class Server
    {
        static string AppDir => AppSettings.AppDir;
        static string LogDir => AppSettings.LogDir;
        static string SessionFile => Path.Combine(AppSettings.DataDir, "session.json");
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        Process process;
        StreamWriter log;
        public int Port { get; private set; }
        public string Url => $"http://localhost:{Port}/";
        public bool Running => Port > 0 && (process == null ? Alive(Session()) : !process.HasExited);
        public event Action<int> Exited;   // exit code; not raised for Stop()
        bool stopping;

        public static void Log(string line)
        {
            try { File.AppendAllText(Path.Combine(LogDir, $"swassistant-{DateTime.Now:yyyyMMdd}.log"), $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}"); } catch { }
        }

        // Starts the server, unless one is already answering (then that one is used). Returns once the page loads.
        public async Task Start()
        {
            stopping = false;
            CleanOldLogs();
            var running = Session();
            if (Alive(running) && await Answers((int)running["port"]))
            {
                Port = (int)running["port"];
                Log($"Using the SwAssistant server already running on port {Port}.");
                return;
            }
            string exe = Path.Combine(AppDir, "SwInspect.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("SwInspect.exe is missing from the SwAssistant folder. Reinstall SwAssistant.", exe);
            var psi = new ProcessStartInfo(exe, "serve --no-browser")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppDir,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            log = new StreamWriter(new FileStream(Path.Combine(LogDir, $"server-{DateTime.Now:yyyyMMdd}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8) { AutoFlush = true };
            log.WriteLine($"--- {DateTime.Now:s} SwAssistant {AppSettings.Version} starting");
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (s, e) => Write(e.Data);
            process.ErrorDataReceived += (s, e) => Write(e.Data);
            process.Exited += (s, e) =>
            {
                int code = SafeExitCode(process);
                Write($"--- {DateTime.Now:s} server exited ({code})");
                if (!stopping) Exited?.Invoke(code);
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // The server writes session.json (its port) once it's listening.
            int pid = process.Id;
            for (int i = 0; i < 150; i++)
            {
                if (process.HasExited) throw new InvalidOperationException($"The SwAssistant server stopped while starting (exit code {SafeExitCode(process)}). See the log folder.");
                var s = Session();
                if (s != null && (int?)s["pid"] == pid && await Answers((int)s["port"]))
                {
                    Port = (int)s["port"];
                    return;
                }
                await Task.Delay(200);
            }
            throw new TimeoutException("The SwAssistant server didn't start within 30 seconds. See the log folder.");
        }

        void Write(string line)
        {
            if (line == null) return;
            lock (this) try { log?.WriteLine(line); } catch { }
        }

        // Asks the server to close its hidden preview copy and exit; kills it if it doesn't.
        public void Stop()
        {
            stopping = true;
            var s = Session();
            if (process == null && !Alive(s)) return;
            RequestShutdown(s);
            try
            {
                var p = process ?? Process.GetProcessById((int)s["pid"]);
                if (!p.WaitForExit(6000)) p.Kill();
            }
            catch { }
            Port = 0;
            process = null;
            lock (this) { log?.Dispose(); log = null; }
        }

        // For SwAssistant.exe --quit when no tray is running.
        public static void StopAny()
        {
            var s = Session();
            if (!Alive(s)) return;
            RequestShutdown(s);
            try
            {
                var p = Process.GetProcessById((int)s["pid"]);
                if (!p.WaitForExit(6000)) p.Kill();
            }
            catch { }
        }

        static void RequestShutdown(JObject s)
        {
            if (s == null) return;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{(int)s["port"]}/api/shutdown") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                req.Headers.Add("X-Session", (string)s["token"]);
                http.SendAsync(req).Wait(3000);
            }
            catch { }
        }

        static JObject Session()
        {
            try { return File.Exists(SessionFile) ? JObject.Parse(File.ReadAllText(SessionFile)) : null; } catch { return null; }
        }

        // The process session.json names is still a SwInspect server.
        static bool Alive(JObject s)
        {
            if (s?["pid"] == null) return false;
            try
            {
                var p = Process.GetProcessById((int)s["pid"]);
                return !p.HasExited && p.ProcessName.Equals("SwInspect", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static async Task<bool> Answers(int port)
        {
            try { return (await http.GetAsync($"http://localhost:{port}/").ConfigureAwait(false)).IsSuccessStatusCode; }
            catch { return false; }
        }

        static int SafeExitCode(Process p) { try { return p.ExitCode; } catch { return -1; } }

        // Logs are kept for a week.
        static void CleanOldLogs()
        {
            try
            {
                foreach (var f in new DirectoryInfo(LogDir).GetFiles("*.log").Where(f => f.LastWriteTime < DateTime.Now.AddDays(-7)))
                    f.Delete();
            }
            catch { }
        }
    }
}
