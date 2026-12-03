using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SwInspect.Server;

namespace SwInspect.Assistant
{
    // The assistant's state, shared by the browser UI, the AI tools (Claude through SwMcp, ChatGPT through the
    // in-app chat): which model is active, what the AI can see of it, its
    // parameter sheet, pending proposals and the activity log.
    sealed class Hub
    {
        readonly SwWorker sw;
        readonly object gate = new object();
        public readonly EventLog Events = new EventLog();

        // Last known SolidWorks state (refreshed in the background, so status calls never wait on SolidWorks).
        object swStatus = new { connected = false, message = "Connecting to SolidWorks…" };
        string activePath, activeTitle, activeType;
        DateTime statusRead = DateTime.MinValue;
        bool statusPending;

        ModelScan scan;
        string scanError;
        Task scanTask;
        Sheet sheet;

        readonly Dictionary<string, Proposal> proposals = new Dictionary<string, Proposal>();
        readonly Dictionary<string, Dictionary<string, double[]>> undoTransforms = new Dictionary<string, Dictionary<string, double[]>>();
        int proposalCount;

        public AiSettings Ai { get; } = AiSettings.Load();
        // LastSeen: any word from SwMcp (it beats every 30 s while Claude is open). LastAction: Claude's last tool call.
        public DateTime ClaudeLastSeen = DateTime.MinValue, ClaudeLastAction = DateTime.MinValue;
        public bool ClaudeLive => (DateTime.Now - ClaudeLastSeen).TotalSeconds < 90;
        public ClaudeChat ClaudeApp;      // the in-app Claude chat, set by the web server

        public Hub(SwWorker sw)
        {
            this.sw = sw;
        }

        // --- Status -----------------------------------------------------------------------------------

        public object Status()
        {
            RefreshStatus();
            lock (gate)
            {
                return new
                {
                    version = AppFolders.Version,
                    update = SwAssistant.Common.AppSettings.ReadyUpdate is (string ready, string _) ? ready : null,   // downloaded, ready to install
                    solidworks = swStatus,
                    busy = sw.Busy,
                    model = activePath == null ? null : new { title = activeTitle, path = activePath, type = activeType },
                    scan = scan == null ? null : new { scan.Title, scan.Path, scan.Type, scan.Units, scan.Scanned, counts = scan.Counts },
                    scanning = scanTask != null && !scanTask.IsCompleted,
                    scanError,
                    sheet = sheet == null ? null : new { rows = sheet.Rows.Count, rules = sheet.Rules.Count },
                    ai = new
                    {
                        route = Ai.Route,
                        chatgpt = Ai.ChatGpt == null ? null : new { Ai.ChatGpt.Name, Ai.ChatGpt.Email, Ai.ChatGpt.Model, signedIn = Ai.ChatGpt.RefreshToken != null },
                        claudeApp = ClaudeAppStatus(),
                        claude = new { connected = ClaudeLive, lastSeen = ClaudeLastSeen == DateTime.MinValue ? (DateTime?)null : ClaudeLastSeen, lastAction = ClaudeLastAction == DateTime.MinValue ? (DateTime?)null : ClaudeLastAction, configured = Ai.ClaudeConfigured },
                    },
                    pending = proposals.Values.Count(p => p.Status == "pending"),
                    lastEvent = Events.Last,
                };
            }
        }

        object ClaudeAppStatus()
        {
            var i = ClaudeApp?.Info();
            return i == null ? new { checking = true } : (object)new
            {
                checking = false, i.Found, i.LoggedIn, i.Account, i.Where, i.Version, i.Error,
                model = string.IsNullOrEmpty(Ai.ClaudeModel) ? ClaudeChat.DefaultModel : Ai.ClaudeModel,
                running = ClaudeApp.Running,
            };
        }


        void RefreshStatus()
        {
            EndIdlePreview();
            lock (gate)
            {
                if (statusPending || sw.Busy || (DateTime.Now - statusRead).TotalSeconds < 1.5) return;
                statusPending = true;
            }
            sw.Run(app =>
            {
                var doc = app.ActiveDoc as ModelDoc2;
                return new SwState
                {
                    Revision = app.RevisionNumber(),
                    Title = doc?.GetTitle(),
                    Path = doc?.GetPathName(),
                    Type = doc == null ? null : ModelScan.TypeName(doc),
                    Open = ((app.GetDocuments() as object[]) ?? new object[0]).Length,
                };
            }).ContinueWith(t =>
            {
                bool changed;
                lock (gate)
                {
                    statusPending = false;
                    statusRead = DateTime.Now;
                    if (t.IsFaulted)
                    {
                        swStatus = new { connected = false, message = "SolidWorks isn't running. Start it and open a part or assembly." };
                        changed = activePath != null;
                        activePath = activeTitle = activeType = null;
                    }
                    else
                    {
                        var s = (SwState)t.Result;
                        swStatus = new { connected = true, version = s.Revision, openDocuments = s.Open };
                        string path = string.IsNullOrEmpty(s.Path) ? s.Title : s.Path;
                        changed = !string.Equals(path, activePath, StringComparison.OrdinalIgnoreCase);
                        activePath = path;
                        activeTitle = s.Title;
                        activeType = s.Type;
                    }
                }
                if (changed)
                {
                    Events.Add("model", new { title = activeTitle, path = activePath, type = activeType });
                    if (preview.Active) _ = EndPreview();
                    if (activePath != null && activeType != "drawing") Rescan();
                }
            });
        }

        sealed class SwState { public string Revision, Title, Path, Type; public int Open; }

        // --- Scan and sheet ---------------------------------------------------------------------------

        public Task Rescan()
        {
            lock (gate)
            {
                if (scanTask != null && !scanTask.IsCompleted) return scanTask;
                scanError = null;
                scanTask = sw.Run(app =>
                {
                    var doc = app.ActiveDoc as ModelDoc2 ?? throw new InvalidOperationException("No document is open in SolidWorks.");
                    if (doc is DrawingDoc) throw new InvalidOperationException("Drawings aren't supported yet: open the part or assembly.");
                    return ModelScan.Run(doc);
                }).ContinueWith(t =>
                {
                    if (t.IsFaulted) { lock (gate) scanError = Inner(t.Exception).Message; return; }
                    var s = (ModelScan)t.Result;
                    lock (gate)
                    {
                        bool newModel = scan == null || !string.Equals(scan.Path, s.Path, StringComparison.OrdinalIgnoreCase);
                        scan = s;
                        if (newModel || sheet == null)
                            sheet = Sheets.Load(KeyPath(s)) ?? new Sheet { Model = s.Title, ModelPath = KeyPath(s) };
                    }
                    Events.Add("scan", new { title = s.Title, counts = s.Counts });
                    _ = Remeasure();
                });
                return scanTask;
            }
        }

        static string KeyPath(ModelScan s) => string.IsNullOrEmpty(s.Path) ? s.Title : s.Path;

        public ModelScan Scan { get { lock (gate) return scan; } }

        public async Task<ModelScan> RequireScan()
        {
            Task t;
            lock (gate) t = scan == null ? Rescan() : null;
            if (t != null) await t;
            lock (gate)
                return scan ?? throw new InvalidOperationException(scanError ?? "Open a part or assembly in SolidWorks first.");
        }

        public Sheet Sheet { get { lock (gate) return sheet; } }

        public object SheetView(IDictionary<string, double> overrides = null)
        {
            lock (gate)
            {
                if (sheet == null) return null;
                return new { sheet, state = Sheets.Evaluate(sheet, scan, overrides), undo = overrides == null ? Sheets.UndoSummary(sheet) : null };
            }
        }

        public void SaveSheet(Sheet updated, string source)
        {
            lock (gate)
            {
                if (scan == null) throw new InvalidOperationException("No model is open.");
                updated.ModelPath = KeyPath(scan);
                updated.Model = scan.Title;
                foreach (var r in updated.Rows)
                {
                    if (string.IsNullOrWhiteSpace(r.Key)) throw new InvalidOperationException("Every parameter needs a key.");
                    if (!System.Text.RegularExpressions.Regex.IsMatch(r.Key, "^[A-Za-z_][A-Za-z0-9_]*$"))
                        throw new InvalidOperationException($"Key '{r.Key}' must be letters, digits and _ only, starting with a letter (it's used in formulas).");
                }
                var dup = updated.Rows.GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                if (dup != null) throw new InvalidOperationException($"Two parameters share the key '{dup.Key}'.");
                int n = 0;
                foreach (var rule in updated.Rules)
                    if (string.IsNullOrEmpty(rule.Id) || updated.Rules.Count(x => x.Id == rule.Id) > 1)
                        rule.Id = "R" + (updated.Rules.Count + (++n) + DateTime.Now.Ticks % 1000);
                Sheets.Save(updated);
                sheet = updated;
            }
            Events.Add("sheet", new { source, rows = updated.Rows.Count, rules = updated.Rules.Count });
        }

        public Sheet UndoSheet(string source)
        {
            Sheet s;
            lock (gate)
            {
                if (sheet == null) return null;
                s = Sheets.Undo(sheet.ModelPath);
                if (s != null) sheet = s;
            }
            if (s != null) Events.Add("sheet", new { source, undo = true, rows = s.Rows.Count, rules = s.Rules.Count });
            return s;
        }

        // --- Live preview ---------------------------------------------------------------------------

        readonly PreviewModel preview = new PreviewModel();
        int previewWanted;   // the newest preview asked for; older ones still queued are skipped

        // values: sheet key -> value not yet in SolidWorks. Writes the previewed geometry to sceneFile.
        // Returns null when a newer preview was asked for meanwhile.
        public async Task<object> Preview(Dictionary<string, double> values, string sceneFile)
        {
            // The ticket is taken on arrival: anything asked for later (another preview, or ending it) wins.
            int ticket = System.Threading.Interlocked.Increment(ref previewWanted);
            previewUsed = DateTime.Now;
            var s = await RequireScan();
            var changes = new List<PreviewModel.Change>();
            lock (gate)
            {
                foreach (var kv in values)
                {
                    var row = sheet?.Row(kv.Key);
                    if (row == null || row.Role != "input") continue;
                    var c = new PreviewModel.Change { Key = row.Key, Label = row.Label, Source = row.Source, Ref = row.Ref, Unit = row.Unit, Value = kv.Value };
                    if (row.Source == "dimension")
                    {
                        var d = s.Find(row.Ref);
                        if (d == null || d.Driven) continue;
                        c.Component = d.Component; c.Dimension = d.Name; c.Unit = d.Unit; c.Original = d.Value;
                    }
                    else if (row.Source == "global")
                    {
                        var e = s.Equations.FirstOrDefault(x => x.Global && string.Equals(x.Name, row.Ref, StringComparison.OrdinalIgnoreCase));
                        if (e == null) continue;
                        c.Original = e.Value;
                    }
                    else continue;   // nothing in the model to preview (manual or measured rows)
                    changes.Add(c);
                }
            }
            return await sw.Run(app =>
            {
                if (ticket != previewWanted) return null;
                var doc = SwConnect.ActiveDoc(app);
                if (!string.Equals(doc.GetTitle(), s.Title, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{s.Title} isn't the active document any more.");
                return preview.Update(app, doc, changes, sceneFile, s);
            });
        }

        // Closes the hidden copies (after a push, when every change is gone, or when the model changes).
        public Task EndPreview()
        {
            System.Threading.Interlocked.Increment(ref previewWanted);   // previews still queued are skipped
            return sw.Run(app => { preview.Close(app); return null; });
        }
        DateTime previewUsed = DateTime.MinValue;

        // A copy nobody has asked about for a few minutes (the page was closed mid-edit) is closed: it holds memory in SolidWorks.
        void EndIdlePreview()
        {
            if (preview.Active && (DateTime.Now - previewUsed).TotalMinutes > 3 && !sw.Busy) { previewUsed = DateTime.Now; _ = EndPreview(); }
        }
        public bool PreviewOpen => preview.Active;

        // Where a dimension sits, or the dimensions a global variable drives: on the preview copy while one is open.
        public async Task<object> DimensionShape(string key)
        {
            var s = await RequireScan();
            var row = Sheet?.Row(key);
            return await sw.Run(app =>
            {
                var doc = SwConnect.ActiveDoc(app);
                return DimGeometry.ForRow(app, doc, s, row, key, preview.DocFor);
            });
        }

        // --- Proposals --------------------------------------------------------------------------------

        // targets: sheet keys or scan dimension ids. Checks bounds and rules; changes nothing.
        public async Task<Proposal> Propose(IEnumerable<(string target, double value)> changes, string reason, string source)
        {
            var s = await RequireScan();
            Proposal p;
            lock (gate)
            {
                p = new Proposal { Id = "P" + (++proposalCount), Source = source, Reason = reason, Model = s.Title };
                var overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var (target, value) in changes)
                {
                    var row = sheet?.Row(target);
                    if (row != null)
                    {
                        if (row.Source == "measure")
                            throw new InvalidOperationException($"{row.Label} is measured from the model (between datums {row.Ref.Replace("|", " and ")}); change the dimensions that move them instead.");
                        if (row.Role == "derived")
                            throw new InvalidOperationException($"{row.Label} is derived ({row.Key} = {row.Formula}); change the parameters it's computed from instead.");
                        var c = new Change { Target = row.Key, Label = row.Label, Source = row.Source, Ref = row.Ref, Unit = row.Unit, To = value };
                        if (row.Source == "dimension")
                        {
                            var d = s.Find(row.Ref) ?? throw new InvalidOperationException($"{row.Label} is linked to {row.Ref}, which isn't in the model any more. Re-link it in the parameter sheet.");
                            c.Component = d.Component; c.Dimension = d.Name; c.From = d.Value; c.Unit = d.Unit;
                            if (d.Driven) throw new InvalidOperationException($"{row.Label} ({d.Id}) is a driven (reference) dimension; it can't be set.");
                        }
                        else if (row.Source == "global")
                            c.From = s.Equations.FirstOrDefault(e => e.Global && string.Equals(e.Name, row.Ref, StringComparison.OrdinalIgnoreCase))?.Value;
                        else
                            c.From = row.Value;
                        p.Changes.Add(c);
                        overrides[row.Key] = value;
                        continue;
                    }
                    var dim = s.Find(target) ?? throw new InvalidOperationException($"'{target}' is neither a parameter-sheet key nor a dimension id. Use get_parameter_sheet or search_model to find it.");
                    if (dim.Driven) throw new InvalidOperationException($"{dim.Id} is a driven (reference) dimension; it can't be set.");
                    p.Changes.Add(new Change { Target = dim.Id, Label = $"{dim.Name} ({dim.Feature}{(dim.Component == null ? "" : ", " + dim.Component)})", Source = "dimension", Ref = dim.Id, Component = dim.Component, Dimension = dim.Name, From = dim.Value, To = value, Unit = dim.Unit });
                    // A dimension that's also a sheet row counts as that row for the checks.
                    var linked = sheet?.Rows.FirstOrDefault(r => r.Source == "dimension" && string.Equals(r.Ref, dim.Id, StringComparison.OrdinalIgnoreCase));
                    if (linked != null) overrides[linked.Key] = value;
                    else p.Notes.Add($"{dim.Id} isn't in the parameter sheet, so no bounds or rules check it.");
                }
                if (p.Changes.Count == 0) throw new InvalidOperationException("No changes given.");
                if (sheet != null)
                {
                    var st = Sheets.Evaluate(sheet, s, overrides);
                    p.Problems.AddRange(st.Rows.Where(r => r.Status == "error").Select(r => r.Message));
                    p.Problems.AddRange(st.Rules.Where(r => r.Status == "error").Select(r => r.Message));
                }
                proposals[p.Id] = p;
            }
            Events.Add("proposal", p.Summary());
            return p;
        }

        public Proposal Get(string id) { lock (gate) return proposals.TryGetValue(id, out var p) ? p : null; }
        public List<Proposal> Proposals() { lock (gate) return proposals.Values.OrderBy(p => p.Created).ToList(); }

        public async Task<Proposal> Apply(string id)
        {
            var p = Get(id) ?? throw new InvalidOperationException($"No proposal {id}.");
            if (p.Status != "pending") throw new InvalidOperationException($"{id} is already {p.Status}.");
            Sheet sh = Sheet;
            try
            {
                Dictionary<string, double[]> transforms = null;
                p.Result = await sw.Run(app =>
                {
                    var doc = SwConnect.ActiveDoc(app);
                    if (!string.Equals(doc.GetTitle(), p.Model, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"{p.Model} isn't the active document any more (it's {doc.GetTitle()}). Switch back to it first.");
                    return ProposalRunner.Apply(app, doc, p, sh, out transforms, Progress($"apply:{id}", $"Applying {id}"));
                });
                lock (gate) undoTransforms[id] = transforms;
                p.Status = "applied";
                // Fixed datums must not have moved.
                foreach (var moved in await Remeasure()) p.Problems.Add(moved);
                if (p.Changes.Any(c => c.Source == "manual") && sh != null) SaveSheet(sh, "apply");
            }
            catch (Exception ex)
            {
                p.Status = "failed";
                p.Result = new { error = Inner(ex).Message };
            }
            Events.Add("progress", new { task = $"apply:{id}", done = true });
            Events.Add("proposal", p.Summary());
            _ = Rescan();
            return p;
        }

        public async Task<Proposal> Undo(string id)
        {
            var p = Get(id) ?? throw new InvalidOperationException($"No proposal {id}.");
            if (p.Status != "applied") throw new InvalidOperationException($"{id} isn't applied.");
            Dictionary<string, double[]> transforms;
            lock (gate) undoTransforms.TryGetValue(id, out transforms);
            Sheet sh = Sheet;
            try { p.Result = await sw.Run(app => ProposalRunner.Undo(app, SwConnect.ActiveDoc(app), p, transforms, sh, Progress($"undo:{id}", $"Undoing {id}"))); }
            finally { Events.Add("progress", new { task = $"undo:{id}", done = true }); }
            p.Status = "undone";
            if (p.Changes.Any(c => c.Source == "manual") && sh != null) SaveSheet(sh, "undo");
            Events.Add("proposal", p.Summary());
            _ = Rescan();
            return p;
        }

        public Proposal Discard(string id)
        {
            var p = Get(id) ?? throw new InvalidOperationException($"No proposal {id}.");
            if (p.Status != "pending") throw new InvalidOperationException($"{id} is already {p.Status}.");
            p.Status = "discarded";
            Events.Add("proposal", p.Summary());
            return p;
        }

        // Reports what a long job is doing right now ("Applying P3: setting 2 of 5"), for the live status in the UI.
        public Action<string, int, int> Progress(string task, string title) =>
            (text, n, total) => Events.Add("progress", new { task, title, text, n, total });

        // --- Datums: named references picked in SolidWorks or the 3D view ----------------------------------

        async Task<Sheet> RequireSheet()
        {
            await RequireScan();
            return Sheet ?? throw new InvalidOperationException("No model is open.");
        }

        public async Task<List<Picked>> Selection() => (List<Picked>)await sw.Run(app => Datums.Selection(app));

        public async Task<Picked> PickFace(string component, string body, int index, double[] point) =>
            (Picked)await sw.Run(app => Datums.Face(app, component, body, index, point));

        public async Task<Datum> AddDatum(Picked p, string label, bool isFixed, string source)
        {
            if (p?.Ref == null) throw new InvalidOperationException("Nothing to make a datum from: select a face, edge, vertex or reference plane/axis/point first.");
            if (string.IsNullOrWhiteSpace(label)) throw new InvalidOperationException("Give the datum a name.");
            var sh = await RequireSheet();
            string key = System.Text.RegularExpressions.Regex.Replace(label.Trim(), "[^A-Za-z0-9_]+", "_").Trim('_');
            if (key.Length == 0 || char.IsDigit(key[0])) key = "D_" + key;
            string baseKey = key;
            for (int i = 2; sh.Datum(key) != null; i++) key = baseKey + i;
            var d = new Datum { Key = key, Label = label.Trim(), Kind = p.Kind, Ref = p.Ref, Component = p.Component, Feature = p.Feature, Description = p.Description, Point = p.Point, Fixed = isFixed };
            d.Anchor = (double[])await sw.Run(app => Datums.Anchor(SwConnect.ActiveDoc(app), d));
            lock (gate) sh.Datums.Add(d);
            SaveSheet(sh, source);
            return d;
        }

        public void RemoveDatum(string key, string source)
        {
            var sh = RequireSheet().Result;
            lock (gate)
            {
                if (sh.Datums.RemoveAll(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) == 0) throw new InvalidOperationException($"No datum {key}.");
            }
            SaveSheet(sh, source);
        }

        public async Task SetDatumFixed(string key, bool isFixed, string source)
        {
            var sh = await RequireSheet();
            var d = sh.Datum(key) ?? throw new InvalidOperationException($"No datum {key}.");
            // Fixing it records where it is now.
            if (isFixed) d.Anchor = (double[])await sw.Run(app => Datums.Anchor(SwConnect.ActiveDoc(app), d));
            d.Fixed = isFixed;
            SaveSheet(sh, source);
        }

        public async Task<double?> MeasureBetween(string a, string b)
        {
            var sh = await RequireSheet();
            var da = sh.Datum(a) ?? throw new InvalidOperationException($"No datum {a}.");
            var db = sh.Datum(b) ?? throw new InvalidOperationException($"No datum {b}.");
            return (double?)await sw.Run(app => Datums.Distance(SwConnect.ActiveDoc(app), da, db));
        }

        // Re-reads every measured row from the model, and says which fixed datums have moved since they were set.
        public async Task<List<string>> Remeasure()
        {
            var sh = Sheet;
            var moved = new List<string>();
            if (sh == null || (sh.Datums.Count == 0 && !sh.Rows.Any(r => r.Source == "measure"))) return moved;
            try
            {
                await sw.Run(app =>
                {
                    var doc = SwConnect.ActiveDoc(app);
                    foreach (var r in sh.Rows.Where(r => r.Source == "measure"))
                    {
                        var ab = (r.Ref ?? "").Split('|');
                        r.Value = ab.Length == 2 && sh.Datum(ab[0]) != null && sh.Datum(ab[1]) != null ? Datums.Distance(doc, sh.Datum(ab[0]), sh.Datum(ab[1])) : null;
                    }
                    foreach (var d in sh.Datums.Where(d => d.Fixed && d.Anchor != null))
                    {
                        var now = Datums.Anchor(doc, d);
                        if (now == null) { moved.Add($"Fixed datum {d.Label} can't be found in the model any more."); continue; }
                        double shift = now.Zip(d.Anchor, (x, y) => Math.Abs(x - y)).DefaultIfEmpty(0).Max();
                        if (shift > 0.01) moved.Add($"Fixed datum {d.Label} moved {shift:0.###} mm. Undo this change if it shouldn't have.");
                    }
                    return null;
                });
            }
            catch (Exception ex) { moved.Add("Couldn't re-measure the datums: " + Inner(ex).Message); }
            Events.Add("sheet", new { source = "measure", rows = sh.Rows.Count, rules = sh.Rules.Count });
            return moved;
        }

        // --- How the model looks in the 3D view (colours, layers, section), remembered per model --------------

        static string LookFile(string modelPath) => Path.ChangeExtension(Sheets.FileFor(modelPath), ".view.json");

        public JObject Look()
        {
            string path;
            lock (gate) path = activePath;
            if (path == null) return new JObject();
            try { return File.Exists(LookFile(path)) ? JObject.Parse(File.ReadAllText(LookFile(path))) : new JObject(); }
            catch { return new JObject(); }
        }

        public JObject SaveLook(JObject look, string source)
        {
            string path;
            lock (gate) path = activePath;
            if (path == null) throw new InvalidOperationException("No model is open.");
            look["model"] = path;
            File.WriteAllText(LookFile(path), look.ToString(Formatting.Indented));
            Events.Add("look", new { source, look });
            return look;
        }

        public Task<object> RunOnSolidWorks(Func<SldWorks, object> work) => sw.Run(work);

        public static Exception Inner(Exception ex) => ex is AggregateException a && a.InnerException != null ? Inner(a.InnerException) : ex;
    }

    // Which AI the user connected, remembered between sessions. The ChatGPT refresh token is encrypted for
    // this Windows user (DPAPI); nothing here is a password.
    public sealed class AiSettings
    {
        public string Route;              // "chatgpt" | "claude-app" (Claude chat in the app) | "claude" (Claude Desktop/Code) | null
        public bool ClaudeConfigured;
        public string ClaudeModel;        // for the in-app Claude chat: opus | sonnet | haiku
        public string HostId;             // this PC's stable, opaque id for Sign in with ChatGPT
        public ChatGptAccount ChatGpt;

        public sealed class ChatGptAccount
        {
            public string ClientId, Subject, Name, Email, Model;
            public string RefreshToken, IdToken;   // DPAPI-protected, base64
        }

        static string File => Path.Combine(AppFolders.Data, "ai.json");

        public static AiSettings Load()
        {
            try { return System.IO.File.Exists(File) ? JsonConvert.DeserializeObject<AiSettings>(System.IO.File.ReadAllText(File)) ?? new AiSettings() : new AiSettings(); }
            catch { return new AiSettings(); }
        }

        public void Save() => System.IO.File.WriteAllText(File, JsonConvert.SerializeObject(this, Formatting.Indented));
    }
}
