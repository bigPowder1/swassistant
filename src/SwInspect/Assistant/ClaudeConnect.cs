using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwInspect.Assistant
{
    // Connects the user's own Claude (Claude Desktop or Claude Code, on their normal subscription) to
    // SolidWorks: SwMcp.exe is an MCP server that those apps start, and it forwards tool calls to this server.
    static class ClaudeConnect
    {
        const string ServerName = "solidworks";

        // SwMcp is copied to a fixed Windows folder so the apps keep finding it wherever this tool runs from.
        public static string InstallMcp()
        {
            string src = AppDomain.CurrentDomain.BaseDirectory;
            string dest = Path.Combine(AppFolders.Data, "mcp");
            Directory.CreateDirectory(dest);
            foreach (var f in new[] { "SwMcp.exe", "SwMcp.exe.config", "Newtonsoft.Json.dll" })
            {
                string from = Path.Combine(src, f), to = Path.Combine(dest, f);
                if (!File.Exists(from))
                {
                    if (f == "SwMcp.exe") throw new InvalidOperationException($"SwMcp.exe is missing from {src}; rebuild the tools.");
                    continue;
                }
                if (SameFile(from, to)) continue;
                // A running SwMcp (started by Claude) locks its files, but Windows still lets them be renamed:
                // move the old copy aside so the next start of Claude picks up the new one.
                try { File.Copy(from, to, true); }
                catch (IOException) when (File.Exists(to))
                {
                    try
                    {
                        string old = $"{to}.{DateTime.Now:yyyyMMddHHmmss}.old";
                        File.Move(to, old);
                        File.Copy(from, to);
                    }
                    catch (IOException) { }   // keep the running copy
                }
                foreach (var stale in Directory.GetFiles(dest, f + ".*.old"))
                    try { File.Delete(stale); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return Path.Combine(dest, "SwMcp.exe");
        }

        static bool SameFile(string a, string b) =>
            File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));

        // Claude Desktop from the Microsoft Store keeps its %APPDATA% inside its package folder.
        static string DesktopConfig()
        {
            string packages = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Packages");
            var store = Directory.Exists(packages) ? Directory.GetDirectories(packages, "Claude_*").FirstOrDefault() : null;
            if (store != null)
                return Path.Combine(store, "LocalCache", "Roaming", "Claude", "claude_desktop_config.json");
            return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json");
        }

        // target: "desktop" or "code". Without confirm it only says what it would do.
        public static object Connect(Hub hub, string target, bool confirm)
        {
            string exe = InstallMcp();
            string wslExe = "/mnt/" + char.ToLowerInvariant(exe[0]) + exe.Substring(2).Replace('\\', '/');
            if (target == "code")
            {
                hub.Ai.Route = "claude";
                hub.Ai.Save();
                return new
                {
                    target,
                    exe,
                    windowsCommand = $"claude mcp add --scope user {ServerName} -- \"{exe}\"",
                    wslCommand = $"claude mcp add --scope user {ServerName} -- {wslExe}",
                    next = "Run the command once in a terminal, then start Claude Code (or /mcp to reconnect) and ask it about the open model. If it says the server already exists, it is already set up.",
                };
            }
            if (target != "desktop") throw new ArgumentException("target must be 'desktop' or 'code'.");

            string config = DesktopConfig();
            var root = File.Exists(config) ? JObject.Parse(File.ReadAllText(config)) : new JObject();
            var entry = new JObject { ["command"] = exe, ["args"] = new JArray() };
            var servers = root["mcpServers"] as JObject ?? new JObject();
            bool already = JToken.DeepEquals(servers[ServerName], entry);
            if (!confirm)
                return new { target, config, exists = File.Exists(config), already, entry = new JObject { ["mcpServers"] = new JObject { [ServerName] = entry } } };

            Directory.CreateDirectory(Path.GetDirectoryName(config));
            string backup = null;
            if (File.Exists(config) && !already)
            {
                backup = config + $".backup-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(config, backup);
            }
            servers[ServerName] = entry;
            root["mcpServers"] = servers;
            File.WriteAllText(config, root.ToString(Formatting.Indented));
            hub.Ai.Route = "claude";
            hub.Ai.ClaudeConfigured = true;
            hub.Ai.Save();
            return new { target, config, backup, written = true, next = "Quit Claude Desktop completely (right-click its tray icon > Quit) and open it again. Then ask it about the open model; tools appear under the + menu as 'solidworks'." };
        }
    }
}
