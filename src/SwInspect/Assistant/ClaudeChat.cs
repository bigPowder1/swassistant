using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwInspect.Assistant
{
    // Claude inside the app, on the user's own Claude plan: runs the Claude Code the user already has installed
    // and signed in (`claude -p` with streamed JSON in and out), with only the SolidWorks tools (SwMcp) available.
    // This app never signs in to Claude and never sees a token; Claude Code does that itself.
    // Claude Code on Windows is preferred; Claude Code inside WSL works too.
    sealed class ClaudeChat : ChatSession
    {
        public const string DefaultModel = "opus";
        const string ToolPrefix = "mcp__solidworks__";

        public sealed class Install
        {
            public bool Found, LoggedIn, Wsl;
            public string Exe, Version, Account, Where, Error;
            public DateTime Checked;
        }

        Install install;
        Task<Install> checking;
        Process proc;
        StreamWriter stdin;
        readonly StringBuilder stderr = new StringBuilder();
        readonly Dictionary<string, ChatMessage> toolsById = new Dictionary<string, ChatMessage>();
        readonly Dictionary<string, Stopwatch> toolWatch = new Dictionary<string, Stopwatch>();
        ChatMessage live;
        bool stopping;

        public ClaudeChat(Hub hub) : base(hub)
        {
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Kill();
        }

        public override string Name => "claude";

        string Model => string.IsNullOrEmpty(hub.Ai.ClaudeModel) ? DefaultModel : hub.Ai.ClaudeModel;

        protected override object Extra()
        {
            var i = install;
            return new { model = Model, account = i?.Account, where = i?.Where, version = i?.Version };
        }

        // --- Finding Claude Code ---------------------------------------------------------------------------

        // Last result, without waiting; starts a check when there's none yet.
        public Install Info()
        {
            if (install == null) Check();
            return install;
        }

        public Task<Install> Check()
        {
            lock (gate)
            {
                if (checking != null && !checking.IsCompleted) return checking;
                checking = Task.Run(() =>
                {
                    var found = Locate();
                    install = found;
                    hub.Events.Add("ai", new { source = "claude-app", checkedInstall = true });
                    return found;
                });
                return checking;
            }
        }

        static Install Locate()
        {
            Install fallback = null;
            // Windows first: %USERPROFILE%\.local\bin is where the native installer puts it, then PATH.
            string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            var candidates = new List<string> { Path.Combine(home, ".local", "bin", "claude.exe") };
            candidates.AddRange((System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Where(d => d.Trim().Length > 0).Select(d => Path.Combine(d.Trim(), "claude.exe")));
            foreach (var exe in candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
            {
                var i = Probe(exe, false);
                if (i.LoggedIn) return i;
                fallback = fallback ?? i;
            }
            // WSL.
            string wsl = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "wsl.exe");
            if (File.Exists(wsl))
            {
                var (code, path, _) = Run(wsl, "-e bash -lc \"command -v claude\"", 20000);
                path = path.Trim().Split('\n').LastOrDefault()?.Trim();
                if (code == 0 && !string.IsNullOrEmpty(path) && path.StartsWith("/"))
                {
                    var i = Probe(path, true);
                    if (i.LoggedIn) return i;
                    fallback = fallback ?? i;
                }
            }
            return fallback ?? new Install { Error = "Claude Code isn't installed on this PC.", Checked = DateTime.Now };
        }

        static Install Probe(string exe, bool wsl)
        {
            var i = new Install { Found = true, Exe = exe, Wsl = wsl, Where = wsl ? "WSL" : "Windows", Checked = DateTime.Now };
            var (code, version, _) = wsl ? Run(WslExe, "--exec " + Quote(exe) + " --version", 30000) : Run(exe, "--version", 30000);
            i.Version = version.Trim().Split(' ').FirstOrDefault();
            var (code2, auth, err) = wsl ? Run(WslExe, "--exec " + Quote(exe) + " auth status", 30000) : Run(exe, "auth status", 30000);
            try
            {
                var j = JObject.Parse(auth);
                i.LoggedIn = (bool?)j["loggedIn"] ?? false;
                i.Account = (string)j["email"] ?? (string)j["orgName"];
                if (!i.LoggedIn) i.Error = "Claude Code isn't signed in.";
            }
            catch
            {
                i.Error = code != 0 ? "Claude Code didn't start: " + (err.Trim().Length > 0 ? err.Trim() : version.Trim()) : "Couldn't read Claude Code's sign-in status (update Claude Code).";
            }
            return i;
        }

        static string WslExe => Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "wsl.exe");

        static (int, string, string) Run(string exe, string args, int timeoutMs)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = WorkDir,
                });
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (-1, "", "timed out"); }
                return (p.ExitCode, stdout.Result, stderr.Result);
            }
            catch (Exception ex) { return (-1, "", ex.Message); }
        }

        static string WorkDir
        {
            get
            {
                string d = Path.Combine(AppFolders.Data, "claude");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // --- The conversation ------------------------------------------------------------------------------

        public void SetModel(string model)
        {
            hub.Ai.ClaudeModel = model;
            hub.Ai.Save();
            // The model is fixed per Claude Code process; the next message starts a new one, keeping the transcript.
            if (!Running) Kill();
        }

        public override object Send(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Type a message first.");
            lock (gate)
            {
                if (running) throw new InvalidOperationException("Claude is still answering.");
                running = true;
                stopping = false;
                turnStarted = DateTime.Now;
                chatError = null;
            }
            AddMessage(new ChatMessage { Role = "user", Text = text });
            Task.Run(() =>
            {
                try
                {
                    EnsureProcess(text);
                    var msg = new JObject { ["type"] = "user", ["message"] = new JObject { ["role"] = "user", ["content"] = text } };
                    lock (gate)
                    {
                        stdin.WriteLine(msg.ToString(Formatting.None));
                        stdin.Flush();
                    }
                }
                catch (Exception ex)
                {
                    FinishTurn(Hub.Inner(ex).Message);
                }
            });
            return Transcript();
        }

        void EnsureProcess(string firstText)
        {
            if (proc != null && !proc.HasExited) return;
            var i = install == null || !install.LoggedIn ? Check().Result : install;
            if (!i.Found) throw new InvalidOperationException("Claude Code isn't installed on this PC. Install it from claude.com/code, sign in once, then try again.");
            if (!i.LoggedIn) throw new InvalidOperationException($"Claude Code ({i.Where}) isn't signed in. Open a terminal, run `claude`, sign in with your Claude account, then try again.");

            string mcp = ClaudeConnect.InstallMcp();
            string dir = WorkDir;
            string config = Path.Combine(dir, "mcp.json");
            File.WriteAllText(config, new JObject
            {
                ["mcpServers"] = new JObject
                {
                    ["solidworks"] = new JObject { ["command"] = i.Wsl ? WslPath(mcp) : mcp, ["args"] = new JArray("--in-app") },
                },
            }.ToString(Formatting.Indented));

            // A history so far (after a model switch or a restart) is handed over as context.
            string prompt = Tools.Instructions + " You are chatting inside SwAssistant, a panel next to SolidWorks; the user is a mechanical engineer. Keep answers short and practical. You only have the SolidWorks tools.";
            string earlier = Earlier(firstText);
            if (earlier != null) prompt += "\n\nThe conversation so far (from before a restart):\n" + earlier;

            var args = new List<string>
            {
                "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
                "--mcp-config", i.Wsl ? WslPath(config) : config, "--strict-mcp-config",
                "--tools", "", "--allowedTools", ToolPrefix + "*",
                "--setting-sources=", "--no-session-persistence",
                "--model", Model,
                "--append-system-prompt", prompt,
            };
            var psi = new ProcessStartInfo
            {
                FileName = i.Wsl ? WslExe : i.Exe,
                Arguments = (i.Wsl ? "--cd " + Quote(dir) + " --exec " + Quote(i.Exe) + " " : "") + string.Join(" ", args.Select(Quote)),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = dir,
            };
            var p = Process.Start(psi);
            lock (gate)
            {
                proc = p;
                stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" };
                stderr.Clear();
            }
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) { if (stderr.Length < 8000) stderr.AppendLine(e.Data); } };
            p.BeginErrorReadLine();
            new Thread(() => ReadLoop(p)) { IsBackground = true, Name = "claude-chat" }.Start();
        }

        // The transcript before the message being sent, as plain text, when there is one.
        string Earlier(string current)
        {
            lock (gate)
            {
                var msgs = transcript.Take(Math.Max(0, transcript.Count - 1)).Where(m => m.Role == "user" || m.Role == "assistant").ToList();
                if (msgs.Count == 0) return null;
                var sb = new StringBuilder();
                foreach (var m in msgs.Skip(Math.Max(0, msgs.Count - 30)))
                    sb.Append(m.Role == "user" ? "User: " : "Assistant: ").AppendLine(m.Text);
                // It goes on the command line, which Windows caps at 32k characters.
                return Last(sb.ToString(), 12000);
            }
        }

        void ReadLoop(Process p)
        {
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    JObject ev;
                    try { ev = JObject.Parse(line); } catch { continue; }
                    try { Handle(ev); } catch { }
                }
            }
            catch { }
            bool wasRunning;
            lock (gate)
            {
                wasRunning = running;
                if (proc == p) { proc = null; stdin = null; }
            }
            if (wasRunning)
            {
                string err;
                lock (stderr) err = stderr.ToString().Trim();
                FinishTurn(stopping ? null : "Claude Code stopped unexpectedly." + (err.Length > 0 ? " " + Last(err, 400) : ""));
            }
        }

        static string Last(string s, int n) => s.Length <= n ? s : "…" + s.Substring(s.Length - n);

        void Handle(JObject ev)
        {
            switch ((string)ev["type"])
            {
                case "system":
                    if ((string)ev["subtype"] == "init")
                    {
                        var sw = (ev["mcp_servers"] as JArray)?.FirstOrDefault(x => (string)x["name"] == "solidworks");
                        if (sw != null && (string)sw["status"] != "connected")
                            lock (gate) chatError = $"Claude couldn't reach SolidWorks (connector {(string)sw["status"]}).";
                    }
                    break;

                case "stream_event":
                    var e = ev["event"] as JObject;
                    if (e == null || ev["parent_tool_use_id"]?.Type == JTokenType.String) break;
                    switch ((string)e["type"])
                    {
                        case "content_block_start":
                            var block = e["content_block"] as JObject;
                            string kind = (string)block?["type"];
                            if (kind == "text")
                                live = AddMessage(new ChatMessage { Role = "assistant", Text = "", Done = false });
                            else if (kind == "tool_use")
                            {
                                string id = (string)block["id"];
                                var m = new ChatMessage { Role = "tool", Tool = ShortName((string)block["name"]), Done = false, Args = new JObject() };
                                lock (gate) { toolsById[id] = m; toolWatch[id] = Stopwatch.StartNew(); }
                                AddMessage(m);
                            }
                            break;
                        case "content_block_delta":
                            var d = e["delta"] as JObject;
                            if ((string)d?["type"] == "text_delta" && live != null) AppendText(live, (string)d["text"]);
                            break;
                    }
                    break;

                case "assistant":
                    if (ev["parent_tool_use_id"]?.Type == JTokenType.String) break;
                    foreach (var c in (ev["message"]?["content"] as JArray) ?? new JArray())
                    {
                        string kind = (string)c["type"];
                        if (kind == "text" && live == null)
                            AddMessage(new ChatMessage { Role = "assistant", Text = (string)c["text"] });
                        else if (kind == "text")
                        {
                            Flush();
                            lock (gate) { live.Text = (string)c["text"]; live.Done = true; }
                            live = null;
                            Changed();
                        }
                        else if (kind == "tool_use")
                        {
                            ChatMessage m;
                            lock (gate) toolsById.TryGetValue((string)c["id"], out m);
                            if (m == null)
                            {
                                m = new ChatMessage { Role = "tool", Tool = ShortName((string)c["name"]), Done = false };
                                lock (gate) { toolsById[(string)c["id"]] = m; toolWatch[(string)c["id"]] = Stopwatch.StartNew(); }
                                AddMessage(m);
                            }
                            lock (gate) m.Args = c["input"];
                            Changed();
                        }
                    }
                    break;

                case "user":
                    foreach (var c in (ev["message"]?["content"] as JArray) ?? new JArray())
                    {
                        if ((string)c["type"] != "tool_result") continue;
                        string id = (string)c["tool_use_id"];
                        ChatMessage m;
                        Stopwatch watch;
                        lock (gate) { toolsById.TryGetValue(id, out m); toolWatch.TryGetValue(id, out watch); }
                        if (m == null) continue;
                        string text = c["content"] is JArray parts
                            ? string.Concat(parts.Where(x => (string)x["type"] == "text").Select(x => (string)x["text"]))
                            : (string)c["content"];
                        lock (gate)
                        {
                            m.Done = true;
                            m.Ms = watch?.ElapsedMilliseconds ?? 0;
                            m.Error = (bool?)c["is_error"] == true ? Last(text ?? "failed", 300) : null;
                            if (m.Tool == "propose_changes" && m.Error == null)
                                try { m.Text = (string)JObject.Parse(text)["proposal"]?["id"]; } catch { }
                        }
                        Changed();
                    }
                    break;

                case "result":
                    string error = null;
                    if ((string)ev["subtype"] != "success" && !stopping)
                        error = "Claude: " + (((ev["errors"] as JArray)?.FirstOrDefault()?.ToString()) ?? (string)ev["result"] ?? (string)ev["subtype"]);
                    else if ((bool?)ev["is_error"] == true && !stopping)
                        error = "Claude: " + ((string)ev["result"] ?? "the request failed.");
                    if (stopping) AddMessage(new ChatMessage { Role = "note", Text = "Stopped." });
                    live = null;
                    lock (gate) { stopping = false; toolsById.Clear(); toolWatch.Clear(); }
                    FinishTurn(error);
                    break;
            }
        }

        static string ShortName(string tool) => tool != null && tool.StartsWith(ToolPrefix) ? tool.Substring(ToolPrefix.Length) : tool;

        public override void Stop()
        {
            Process p;
            lock (gate)
            {
                if (!running) return;
                stopping = true;
                p = proc;
                try
                {
                    stdin?.WriteLine(new JObject
                    {
                        ["type"] = "control_request", ["request_id"] = "stop-" + Guid.NewGuid().ToString("N"),
                        ["request"] = new JObject { ["subtype"] = "interrupt" },
                    }.ToString(Formatting.None));
                    stdin?.Flush();
                }
                catch { }
            }
            // If Claude Code doesn't wind down, end it; the next message starts a fresh one with the transcript as context.
            Task.Delay(8000).ContinueWith(_ =>
            {
                bool still;
                lock (gate) still = running && stopping && proc == p;
                if (still) Kill();
            });
        }

        public override void Reset()
        {
            Kill();
            live = null;
            lock (gate) { toolsById.Clear(); toolWatch.Clear(); running = false; }
            ClearTranscript();
        }

        void Kill()
        {
            Process p;
            StreamWriter w;
            lock (gate) { p = proc; w = stdin; proc = null; stdin = null; }
            if (p == null) return;
            try { w?.Close(); } catch { }   // Claude Code exits when its input closes
            try { if (!p.WaitForExit(3000)) p.Kill(); } catch { }
        }

        // C:\Users\x\AppData → /mnt/c/Users/x/AppData (WSL's default mount).
        static string WslPath(string win) => "/mnt/" + char.ToLowerInvariant(win[0]) + win.Substring(2).Replace('\\', '/');

        // One argument, quoted the way Windows programs (and wsl.exe) split command lines.
        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            for (int i = 0; i < a.Length; i++)
            {
                int slashes = 0;
                while (i < a.Length && a[i] == '\\') { slashes++; i++; }
                if (i == a.Length) { sb.Append('\\', slashes * 2); break; }
                if (a[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
                else sb.Append('\\', slashes).Append(a[i]);
            }
            return sb.Append('"').ToString();
        }
    }
}
