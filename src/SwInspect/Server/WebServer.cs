using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Server
{
    // SwAssistant's local web server: serves the UI and the assistant's API, and talks to SolidWorks
    // through one worker thread. Listens on localhost only.
    sealed class WebServer
    {
        int port;
        public int Port => port;
        readonly string uiDir, cacheDir;
        readonly SwWorker sw = new SwWorker();
        readonly Assistant.Hub hub;
        readonly Assistant.Tools tools;
        readonly Assistant.ChatGpt chat;
        readonly Assistant.ClaudeChat claudeChat;
        // Every /api call must carry this (X-Session header): the page gets it baked in, SwMcp reads it from
        // session.json. Stops other web pages and programs from driving SolidWorks through this port.
        readonly string token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        int modelVersion;
        int previewCount;

        static readonly JsonSerializerSettings Json = new JsonSerializerSettings { FloatFormatHandling = FloatFormatHandling.String };

        public WebServer(int port)
        {
            this.port = port;
            uiDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
            cacheDir = Path.Combine(Assistant.AppFolders.Data, "scenes");
            Directory.CreateDirectory(cacheDir);
            hub = new Assistant.Hub(sw);
            tools = new Assistant.Tools(hub);
            chat = new Assistant.ChatGpt(hub, tools);
            hub.ClaudeApp = claudeChat = new Assistant.ClaudeChat(hub);
        }

        public void Run()
        {
            // If the port is taken (another copy still running), use the next free one.
            TcpListener listener = null;
            for (int p = port; listener == null; p++)
            {
                try { listener = new TcpListener(IPAddress.Loopback, p); listener.Start(); port = p; }
                catch (SocketException) when (p < port + 10) { listener = null; }
            }
            WriteSession();
            Console.WriteLine($"SwAssistant {Assistant.AppFolders.Version}: http://localhost:{port}/");
            while (true)
            {
                var client = listener.AcceptTcpClient();
                Task.Run(() => Handle(client));
            }
        }

        // Where SwMcp (started by Claude Desktop / Claude Code) finds this server. Only this Windows user can read it.
        void WriteSession()
        {
            string file = Path.Combine(Assistant.AppFolders.Data, "session.json");
            File.WriteAllText(file, JsonConvert.SerializeObject(new { port, token, pid = System.Diagnostics.Process.GetCurrentProcess().Id, started = DateTime.Now }));
            try
            {
                var acl = new System.Security.AccessControl.FileSecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User,
                    System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                File.SetAccessControl(file, acl);
            }
            catch { }
        }

        // --- HTTP plumbing ---------------------------------------------------------------------

        void Handle(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    var req = ReadRequest(stream);
                    if (req == null) return;
                    // Only requests addressed to this machine by name (blocks DNS-rebinding pages).
                    string host = req.Header("Host") ?? "";
                    if (host != $"localhost:{port}" && host != $"127.0.0.1:{port}")
                    {
                        Write(stream, 403, "text/plain", Encoding.UTF8.GetBytes("Forbidden"));
                        return;
                    }
                    if (req.Path.StartsWith("/api/") && req.Header("X-Session") != token)
                    {
                        Write(stream, 401, "application/json", Encode(new { error = "Missing or wrong session token. Reload the page." }));
                        return;
                    }
                    var (status, type, bytes) = Route(req);
                    Write(stream, status, type, bytes);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} request failed: {Inner(ex)}");
                    try { Write(stream, 500, "application/json", Encode(new { error = Inner(ex).Message })); } catch { }
                }
            }
        }

        sealed class Request
        {
            public string Method, Path, Body;
            public Dictionary<string, string> Query = new Dictionary<string, string>();
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
            public JObject Json => string.IsNullOrWhiteSpace(Body) ? new JObject() : JObject.Parse(Body);
        }

        static Request ReadRequest(NetworkStream stream)
        {
            var header = new StringBuilder();
            var buf = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n"))
            {
                if (stream.Read(buf, 0, 1) <= 0) return null;
                header.Append((char)buf[0]);
                if (header.Length > 64 * 1024) throw new InvalidOperationException("Header too large.");
            }
            var lines = header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            var req = new Request { Method = first[0] };
            foreach (var p in lines.Skip(1).Select(l => l.Split(new[] { ':' }, 2)).Where(p => p.Length == 2))
                req.Headers[p[0].Trim()] = p[1].Trim();
            int length = int.TryParse(req.Header("Content-Length"), out int n) ? n : 0;
            if (length > 64 * 1024 * 1024) throw new InvalidOperationException("Request too large.");
            var body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int k = stream.Read(body, read, length - read);
                if (k <= 0) break;
                read += k;
            }
            var target = first[1].Split(new[] { '?' }, 2);
            req.Path = Uri.UnescapeDataString(target[0]);
            if (target.Length == 2)
                foreach (var kv in target[1].Split('&').Select(x => x.Split(new[] { '=' }, 2)))
                    req.Query[Uri.UnescapeDataString(kv[0])] = kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            req.Body = Encoding.UTF8.GetString(body, 0, read);
            return req;
        }

        static void Write(NetworkStream stream, int status, string type, byte[] bytes)
        {
            string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : status == 400 ? "Bad Request" : status == 409 ? "Conflict" : status == 401 ? "Unauthorized" : status == 403 ? "Forbidden" : "Error";
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        static byte[] Encode(object o) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(o, Json));
        static (int, string, byte[]) Ok(object o) => (200, "application/json", Encode(o));
        static (int, string, byte[]) Fail(int status, string message) => (status, "application/json", Encode(new { error = message }));
        static Exception Inner(Exception ex) => ex is AggregateException a && a.InnerException != null ? Inner(a.InnerException) : ex;

        // --- Routes ----------------------------------------------------------------------------

        (int, string, byte[]) Route(Request req)
        {
            string method = req.Method, path = req.Path, body = req.Body;
            if (method == "GET" && !path.StartsWith("/api/"))
                return Static(path == "/" ? "/index.html" : path);
            try
            {
                return AssistantRoute(req) ?? Fail(404, "Unknown endpoint.");
            }
            catch (Exception ex) when (Inner(ex) is InvalidOperationException || Inner(ex) is FormatException || Inner(ex) is ArgumentException)
            {
                return Fail(400, Inner(ex).Message);
            }
        }

        // --- Assistant: status, scan, parameter sheet, proposals, AI tools and connection -----------------

        (int, string, byte[])? AssistantRoute(Request req)
        {
            string m = req.Method, path = req.Path;
            if (m == "GET" && path == "/api/status") return Ok(hub.Status());
            if (m == "GET" && path == "/api/events")
            {
                long since = long.TryParse(req.Query.TryGetValue("since", out var s) ? s : "0", out long v) ? v : 0;
                int wait = int.TryParse(req.Query.TryGetValue("wait", out var w) ? w : "20", out int ws) ? Math.Max(0, Math.Min(ws, 20)) : 20;
                return Ok(new { last = hub.Events.Last, events = hub.Events.Since(since, TimeSpan.FromSeconds(wait)) });
            }
            if (m == "GET" && path == "/api/scan")
            {
                var scan = hub.RequireScan().GetAwaiter().GetResult();
                return Ok(scan);
            }
            if (m == "POST" && path == "/api/scan")
            {
                hub.Rescan().Wait();
                return Ok(hub.Status());
            }
            if (m == "GET" && path == "/api/sheet")
            {
                hub.RequireScan().Wait();
                return Ok(hub.SheetView());
            }
            if (m == "POST" && path == "/api/sheet")
            {
                var updated = JsonConvert.DeserializeObject<Assistant.Sheet>(req.Json["sheet"].ToString());
                hub.SaveSheet(updated, "user");
                if (updated.Rows.Any(r => r.Source == "measure")) hub.Remeasure().Wait();
                return Ok(hub.SheetView());
            }
            if (m == "POST" && path == "/api/sheet/undo")
                return hub.UndoSheet("user") == null ? Fail(400, "Nothing to undo.") : Ok(hub.SheetView());
            if (m == "POST" && path == "/api/sheet/check")
            {
                var o = req.Json["values"] as JObject ?? new JObject();
                return Ok(hub.SheetView(o.Properties().ToDictionary(p => p.Name, p => (double)p.Value, StringComparer.OrdinalIgnoreCase)));
            }
            if (m == "POST" && path == "/api/sheet/import")
            {
                var j = req.Json;
                var tables = Assistant.TableImport.Read((string)j["fileName"], Convert.FromBase64String((string)j["data"]));
                return Ok(new { tables });
            }
            if (m == "POST" && path == "/api/highlight")
                return Ok(sw.Run(app => Highlight(app, (string)req.Json["id"])).Result);

            // The app's own settings (the page's settings menu; the tray menu has the same ones).
            if (m == "GET" && path == "/api/app")
                return Ok(AppState());
            if (m == "POST" && path == "/api/app")
            {
                var j = req.Json;
                bool on = (bool)j["on"];
                switch ((string)j["setting"])
                {
                    case "addin":
                        // Turning it on the first time shows Windows' admin prompt; this waits for it.
                        string problem = Task.Run(() => SwAssistant.Common.AppSettings.TurnAddIn(on)).Result;
                        if (problem != null) return Fail(400, problem);
                        break;
                    case "startup": SwAssistant.Common.AppSettings.StartWithWindows = on; break;
                    case "updates": SwAssistant.Common.AppSettings.CheckUpdates = on; break;
                    default: return Fail(400, "Unknown setting.");
                }
                return Ok(AppState());
            }
            if (m == "POST" && path == "/api/app/logs")
            {
                SwAssistant.Common.AppSettings.Shell(SwAssistant.Common.AppSettings.LogDir);
                return Ok(new { opened = true });
            }
            if (m == "POST" && path == "/api/app/update")
            {
                // "Check for a new version now": an installed copy also downloads it, ready to restart.
                var found = Task.Run(() => SwAssistant.Common.AppSettings.CheckForUpdate()).Result;
                if (found == null) return Ok(new { newer = (string)null, url = (string)null, ready = false });
                bool ready = false;
                if (SwAssistant.Common.AppSettings.CanAutoUpdate && found.Installer != null)
                {
                    Task.Run(() => SwAssistant.Common.AppSettings.DownloadUpdate(found)).Wait();
                    ready = true;
                }
                return Ok(new { newer = found.Version, url = found.Page, ready });
            }
            if (m == "POST" && path == "/api/app/restart-to-update")
            {
                // SwAssistant.exe (the icon by the clock) runs the update; it waits if SolidWorks has files open.
                if (SwAssistant.Common.AppSettings.ReadyUpdate == null) return Fail(409, "No update is ready to install.");
                string blocker = SwAssistant.Common.AppSettings.UpdateBlockedBy();
                try { using (var e = System.Threading.EventWaitHandle.OpenExisting(@"Local\SwAssistant.Update")) e.Set(); }
                catch (System.Threading.WaitHandleCannotBeOpenedException) { return Fail(409, "SwAssistant's notification-area icon isn't running, so it can't update itself. Start SwAssistant from the Start menu, then try again."); }
                return Ok(new { waitingFor = blocker });
            }
            if (m == "POST" && path == "/api/shutdown")
            {
                // The tray's Quit (or the uninstaller): close the hidden preview copy, then exit.
                Task.Run(async () =>
                {
                    try { await hub.EndPreview().ConfigureAwait(false); } catch { }
                    await Task.Delay(200).ConfigureAwait(false);
                    System.Environment.Exit(0);
                });
                return Ok(new { stopping = true });
            }
            if (m == "POST" && path == "/api/dimension")
                return Ok(hub.DimensionShape((string)req.Json["key"]).Result);
            if (m == "POST" && path == "/api/preview")
            {
                // The geometry with values that aren't in SolidWorks yet (a hidden copy is changed, never the user's model).
                var values = ((JObject)req.Json["values"]).Properties().ToDictionary(p => p.Name, p => (double)p.Value);
                if (values.Count == 0) { hub.EndPreview().Wait(); return Ok(new { ended = true }); }
                string file = Path.Combine(cacheDir, $"preview_{Interlocked.Increment(ref previewCount) % 4}.json");
                var meta = hub.Preview(values, file).Result;
                if (meta == null) return Ok(new { superseded = true });
                var head = Encoding.UTF8.GetBytes("{\"meta\":" + JsonConvert.SerializeObject(meta) + ",\"scene\":");
                var scene = File.ReadAllBytes(file);
                return (200, "application/json", head.Concat(scene).Concat(new[] { (byte)'}' }).ToArray());
            }
            if (m == "GET" && path == "/api/selection") return Ok(hub.Selection().Result);
            if (m == "POST" && path == "/api/pick")
            {
                var j = req.Json;
                return Ok(hub.PickFace((string)j["component"], (string)j["body"], (int)j["index"], j["point"]?.ToObject<double[]>()).Result);
            }
            if (m == "POST" && path == "/api/datums")
            {
                var j = req.Json;
                hub.AddDatum(j["picked"].ToObject<Assistant.Picked>(), (string)j["label"], (bool?)j["fixed"] ?? false, "user").Wait();
                return Ok(hub.SheetView());
            }
            if (m == "POST" && path == "/api/datums/delete") { hub.RemoveDatum((string)req.Json["key"], "user"); return Ok(hub.SheetView()); }
            if (m == "POST" && path == "/api/datums/fixed") { hub.SetDatumFixed((string)req.Json["key"], (bool)req.Json["fixed"], "user").Wait(); return Ok(hub.SheetView()); }
            if (m == "POST" && path == "/api/remeasure") { var moved = hub.Remeasure().Result; return Ok(new { moved, view = hub.SheetView() }); }

            if (m == "GET" && path == "/api/look") return Ok(hub.Look());
            if (m == "POST" && path == "/api/look") return Ok(hub.SaveLook((JObject)req.Json["look"], "user"));

            if (m == "GET" && path == "/api/proposals") return Ok(hub.Proposals().Select(p => p.Summary()));
            if (m == "POST" && path == "/api/proposals")
            {
                var j = req.Json;
                var changes = ((j["changes"] as JArray) ?? new JArray()).Select(c => ((string)c["target"], (double)c["value"]));
                return Ok(hub.Propose(changes, (string)j["reason"], "user").Result.Summary());
            }
            var pm = Regex.Match(path, "^/api/proposals/([^/]+)/(apply|discard|undo)$");
            if (m == "POST" && pm.Success)
            {
                string id = pm.Groups[1].Value;
                var p = pm.Groups[2].Value == "apply" ? hub.Apply(id).Result : pm.Groups[2].Value == "undo" ? hub.Undo(id).Result : hub.Discard(id);
                if (p.Status == "applied" || p.Status == "undone") Interlocked.Increment(ref modelVersion);
                return Ok(p.Summary());
            }

            if (m == "GET" && path == "/api/tools")
                return Ok(new { instructions = Assistant.Tools.Instructions, tools = tools.All.Select(t => new { name = t.Name, description = t.Description, inputSchema = t.Schema }) });
            if (m == "POST" && path == "/api/tools/call")
            {
                var j = req.Json;
                var r = tools.Call((string)j["name"], j["arguments"] as JObject, (string)j["client"] ?? "claude").Result;
                return Ok(new { text = r.Text, image = r.ImagePng, isError = r.IsError });
            }
            if (m == "POST" && path == "/api/mcp/hello")
            {
                bool wasLive = hub.ClaudeLive;
                hub.ClaudeLastSeen = DateTime.Now;
                // The in-app chat starts its own connector; that's not news.
                if ((!wasLive || !((bool?)req.Json["heartbeat"] ?? false)) && !((bool?)req.Json["inApp"] ?? false))
                    hub.Events.Add("ai", new { source = "claude", message = "Claude connected", client = (string)req.Json["client"] });
                return Ok(new { ok = true });
            }

            if (m == "POST" && path == "/api/ai/route")
            {
                hub.Ai.Route = (string)req.Json["route"];
                hub.Ai.Save();
                return Ok(hub.Status());
            }
            if (m == "POST" && path == "/api/ai/claude/connect")
                return Ok(Assistant.ClaudeConnect.Connect(hub, (string)req.Json["target"], (bool?)req.Json["confirm"] ?? false));
            if (m == "POST" && path == "/api/ai/chatgpt/signin") return Ok(chat.StartSignIn(port));
            if (m == "POST" && path == "/api/ai/chatgpt/signout") { chat.SignOut(); return Ok(hub.Status()); }
            if (m == "POST" && path == "/api/ai/chatgpt/model") { hub.Ai.ChatGpt.Model = (string)req.Json["model"]; hub.Ai.Save(); return Ok(hub.Status()); }
            if (m == "GET" && path == "/api/ai/chatgpt/models") return Ok(chat.Models().Result);
            if (m == "POST" && path == "/api/ai/claude/app")
            {
                var info = claudeChat.Check().Result;
                if (info.LoggedIn && ((bool?)req.Json["use"] ?? false)) { hub.Ai.Route = "claude-app"; hub.Ai.Save(); }
                return Ok(hub.Status());
            }
            if (m == "POST" && path == "/api/ai/claude/model") { claudeChat.SetModel((string)req.Json["model"]); return Ok(hub.Status()); }
            if (m == "GET" && path == "/api/chat") return Ok(Agent().Transcript());
            if (m == "POST" && path == "/api/chat") return Ok(Agent().Send((string)req.Json["text"]));
            if (m == "POST" && path == "/api/chat/stop") { Agent().Stop(); return Ok(Agent().Transcript()); }
            if (m == "POST" && path == "/api/chat/reset") { Agent().Reset(); return Ok(Agent().Transcript()); }

            if (m == "GET" && path == "/api/scene/active")
                return SceneFile(ActiveScene());
            return null;
        }

        // The chat the user picked: Claude in the app, else ChatGPT.
        Assistant.ChatSession Agent() => hub.Ai.Route == "claude-app" ? (Assistant.ChatSession)claudeChat : chat;

        // Selects a dimension in SolidWorks so the user can see it (best effort).
        object Highlight(SldWorks app, string id)
        {
            var scan = hub.Scan;
            var d = scan?.Find(id);
            var doc = app.ActiveDoc as ModelDoc2;
            if (d == null || doc == null) return new { selected = false };
            string top = Path.GetFileNameWithoutExtension(doc.GetTitle());
            var names = d.Component == null
                ? new[] { $"{d.Name}@{top}", $"{d.Name}@{doc.GetTitle()}", d.Name }
                : new[] { $"{d.Name}@{d.Component}@{top}", $"{d.Name}@{d.Component}" };
            foreach (var n in names)
                if (doc.Extension.SelectByID2(n, "DIMENSION", 0, 0, 0, false, 0, null, 0))
                    return new { selected = true, name = n };
            return new { selected = false };
        }

        // The active model's render data, cached until the file is saved or the assistant changes it.
        string ActiveScene()
        {
            var info = (string[])sw.Run(app =>
            {
                var doc = app.ActiveDoc as ModelDoc2 ?? throw new InvalidOperationException("No document is open in SolidWorks.");
                if (doc is DrawingDoc) throw new InvalidOperationException("Drawings can't be shown in 3D: open the part or assembly.");
                return new[] { doc.GetPathName(), doc.GetTitle() };
            }).Result;
            string key = string.IsNullOrEmpty(info[0]) ? info[1] : info[0];
            long stamp = File.Exists(info[0]) ? File.GetLastWriteTimeUtc(info[0]).Ticks : 0;
            string hash;
            using (var sha = System.Security.Cryptography.SHA1.Create())
                hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToLowerInvariant())), 0, 6).Replace("-", "");
            // f2: meshes carry face ids and the face table.
            string file = Path.Combine(cacheDir, $"active_{hash}_f2_{stamp}_{modelVersion}.json");
            if (!File.Exists(file))
            {
                foreach (var old in Directory.GetFiles(cacheDir, $"active_{hash}_*.json")) File.Delete(old);
                try { sw.Run(app => MeshExport.Export((ModelDoc2)app.ActiveDoc, file, null, hub.Progress("scene", "Reading the 3D model"))).Wait(); }
                finally { hub.Events.Add("progress", new { task = "scene", done = true }); }
            }
            return file;
        }

        static object AppState()
        {
            return new
            {
                version = SwAssistant.Common.AppSettings.Version,
                installed = File.Exists(SwAssistant.Common.AppSettings.AppExe),
                addin = new { available = SwAssistant.Common.AppSettings.AddInAvailable, on = SwAssistant.Common.AppSettings.AddInOn, webView2 = SwAssistant.Common.AppSettings.HasWebView2 },
                startWithWindows = SwAssistant.Common.AppSettings.StartWithWindows,
                checkUpdates = SwAssistant.Common.AppSettings.CheckUpdates,
                autoUpdate = SwAssistant.Common.AppSettings.CanAutoUpdate,
                update = SwAssistant.Common.AppSettings.ReadyUpdate is (string ready, string _) ? new { version = ready, waitingFor = SwAssistant.Common.AppSettings.UpdateBlockedBy() } : null,
                issueUrl = SwAssistant.Common.AppSettings.IssueUrl,
                releasesUrl = SwAssistant.Common.AppSettings.ReleasesUrl,
                repoUrl = $"https://github.com/{SwAssistant.Common.AppSettings.Repo}",
            };
        }

        (int, string, byte[]) Static(string path)
        {
            string full = Path.GetFullPath(Path.Combine(uiDir, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(Path.GetFullPath(uiDir), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                return (404, "text/plain", Encoding.UTF8.GetBytes("Not found"));
            string type = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".woff2" => "font/woff2",
                _ => "application/octet-stream",
            };
            if (Path.GetFileName(full).Equals("index.html", StringComparison.OrdinalIgnoreCase))
                return (200, type, Encoding.UTF8.GetBytes(File.ReadAllText(full).Replace("{{SESSION}}", token)));
            return (200, type, File.ReadAllBytes(full));
        }

        static (int, string, byte[]) SceneFile(string file) => (200, "application/json", File.ReadAllBytes(file));

    }
}
