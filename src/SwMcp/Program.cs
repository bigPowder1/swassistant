using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwMcp
{
    // MCP server (stdio) that Claude Desktop or Claude Code starts. It has no tools of its own: it forwards
    // every call to the SwAssistant server running next to SolidWorks (SwInspect.exe serve), found through
    // %LOCALAPPDATA%\SwAssistant\session.json. stdout carries only JSON-RPC; diagnostics go to stderr.
    static class Program
    {
        static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwAssistant");
        static readonly string ToolsCache = Path.Combine(Data, "mcp", "tools.json");
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        static readonly object WriteLock = new object();
        static string clientName;
        static bool inApp;   // started by SwAssistant's own chat (--in-app), not by Claude Desktop/Code
        static Task heartbeat;

        const string NotRunning = "SwAssistant isn't running. Start it on the PC with SolidWorks (SwInspect.exe serve), then try again.";

        static int Main(string[] args)
        {
            inApp = args.Contains("--in-app");
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            var pending = new System.Collections.Generic.List<Task>();
            while ((line = stdin.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JObject msg;
                try { msg = JObject.Parse(line); }
                catch (Exception ex) { Log("bad JSON: " + ex.Message); continue; }
                // Tool calls can take a while (a rebuild); answer them in the background so pings still get through.
                pending.Add(Task.Run(() => Handle(msg)));
                pending.RemoveAll(t => t.IsCompleted);
            }
            // The client closed stdin: finish the calls already under way before exiting.
            Task.WaitAll(pending.ToArray(), TimeSpan.FromMinutes(5));
            return 0;
        }

        static async Task Handle(JObject msg)
        {
            var id = msg["id"];
            string method = (string)msg["method"];
            try
            {
                JToken result;
                switch (method)
                {
                    case "initialize":
                        clientName = (string)msg["params"]?["clientInfo"]?["name"];
                        var info = await TryGet("/api/tools");
                        _ = TryPost("/api/mcp/hello", new JObject { ["client"] = clientName, ["inApp"] = inApp });
                        if (heartbeat == null) heartbeat = Task.Run(Heartbeat);
                        result = new JObject
                        {
                            ["protocolVersion"] = (string)msg["params"]?["protocolVersion"] ?? "2025-06-18",
                            ["capabilities"] = new JObject { ["tools"] = new JObject() },
                            ["serverInfo"] = new JObject { ["name"] = "solidworks", ["title"] = "SolidWorks (SwAssistant)", ["version"] = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion?.Split('+')[0] ?? "dev" },
                            ["instructions"] = (string)info?["instructions"] ?? (string)Cached()?["instructions"] ?? NotRunning,
                        };
                        break;
                    case "ping":
                        result = new JObject();
                        break;
                    case "tools/list":
                        var tools = await TryGet("/api/tools");
                        if (tools != null)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(ToolsCache));
                            File.WriteAllText(ToolsCache, tools.ToString());
                        }
                        tools = tools ?? Cached();
                        result = new JObject { ["tools"] = tools?["tools"] ?? new JArray() };
                        break;
                    case "tools/call":
                        result = await Call((string)msg["params"]?["name"], msg["params"]?["arguments"] as JObject);
                        break;
                    default:
                        if (id == null) return;   // a notification we don't need
                        Reply(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32601, ["message"] = $"Unknown method {method}" } });
                        return;
                }
                if (id != null) Reply(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
            }
            catch (Exception ex)
            {
                Log($"{method}: {ex}");
                if (id != null) Reply(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32603, ["message"] = ex.Message } });
            }
        }

        static async Task<JObject> Call(string name, JObject args)
        {
            JObject r;
            try
            {
                r = await Post("/api/tools/call", new JObject { ["name"] = name, ["arguments"] = args ?? new JObject(), ["client"] = "claude" });
            }
            catch (Exception ex)
            {
                return Text(ex is HttpRequestException || ex is IOException || ex is FileNotFoundException ? NotRunning : ex.Message, true);
            }
            var content = new JArray { new JObject { ["type"] = "text", ["text"] = (string)r["text"] ?? "" } };
            if (r["image"] != null && r["image"].Type == JTokenType.String)
                content.Add(new JObject { ["type"] = "image", ["data"] = (string)r["image"], ["mimeType"] = "image/png" });
            return new JObject { ["content"] = content, ["isError"] = (bool?)r["isError"] ?? false };
        }

        // Tells SwAssistant every 30 s that Claude is attached, so its status stays right across restarts of either side.
        static async Task Heartbeat()
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                try { await Post("/api/mcp/hello", new JObject { ["client"] = clientName, ["heartbeat"] = true, ["inApp"] = inApp }); }
                catch { }   // SwAssistant not running; the next beat tries again
            }
        }

        static JObject Text(string text, bool error) =>
            new JObject { ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = text } }, ["isError"] = error };

        // --- The SwAssistant server -------------------------------------------------------------------

        static (int port, string token) Session()
        {
            var s = JObject.Parse(File.ReadAllText(Path.Combine(Data, "session.json")));
            return ((int)s["port"], (string)s["token"]);
        }

        static async Task<JObject> Send(HttpMethod method, string path, JObject body)
        {
            var (port, token) = Session();
            var req = new HttpRequestMessage(method, $"http://localhost:{port}{path}");
            req.Headers.Add("X-Session", token);
            if (body != null) req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            var res = await Http.SendAsync(req);
            string text = await res.Content.ReadAsStringAsync();
            var json = JObject.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException((string)json["error"] ?? $"SwAssistant answered {(int)res.StatusCode}.");
            return json;
        }

        static Task<JObject> Post(string path, JObject body) => Send(HttpMethod.Post, path, body);

        static async Task<JObject> TryGet(string path)
        {
            try { return await Send(HttpMethod.Get, path, null); }
            catch (Exception ex) { Log($"GET {path}: {ex.Message}"); return null; }
        }

        static async Task<JObject> TryPost(string path, JObject body)
        {
            try { return await Post(path, body); }
            catch (Exception ex) { Log($"POST {path}: {ex.Message}"); return null; }
        }

        static JObject Cached()
        {
            try { return File.Exists(ToolsCache) ? JObject.Parse(File.ReadAllText(ToolsCache)) : null; }
            catch { return null; }
        }

        static void Reply(JObject o)
        {
            lock (WriteLock)
            {
                Console.Out.Write(o.ToString(Formatting.None) + "\n");
                Console.Out.Flush();
            }
        }

        static void Log(string s) => Console.Error.WriteLine($"[SwMcp] {s}");
    }
}
