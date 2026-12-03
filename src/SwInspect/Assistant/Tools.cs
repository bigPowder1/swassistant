using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // The tools the AI gets, whichever AI it is: Claude calls them through SwMcp (MCP), ChatGPT through the
    // in-app chat. Reading is free; changing the model only ever creates a proposal the user applies.
    sealed class Tools
    {
        public sealed class Tool
        {
            public string Name, Description;
            public JObject Schema;
            public Func<JObject, string, Task<ToolResult>> Run;
        }

        public sealed class ToolResult
        {
            public string Text;
            public string ImagePng;   // base64
            public bool IsError;

            public static ToolResult Json(object o) => new ToolResult { Text = JsonConvert.SerializeObject(o, Formatting.Indented, new JsonSerializerSettings { FloatFormatHandling = FloatFormatHandling.String, NullValueHandling = NullValueHandling.Ignore }) };
        }

        public const string Instructions =
            "You are connected to the user's running SolidWorks through SwAssistant. Units are millimetres and degrees. " +
            "Start with get_model_summary and get_parameter_sheet: the sheet lists the named design parameters (with bounds) " +
            "and the design rules the user wrote; follow every rule. To change the model, call propose_changes. That only " +
            "shows the user a card with an Apply button; nothing changes until they press it, so never say a change is made " +
            "until get_proposal reports it 'applied'. If a request breaks a bound or a rule, say so and suggest values that " +
            "work. Prefer changing parameter-sheet parameters over raw dimensions. You can keep the sheet up to date " +
            "(names, bounds, rules) with update_parameter_sheet. Never save files; the user saves.";

        readonly Hub hub;
        long steps;
        public readonly List<Tool> All = new List<Tool>();

        public Tools(Hub hub)
        {
            this.hub = hub;
            Add("get_model_summary",
                "What's open in SolidWorks: title, type, units, configurations, how many dimensions/equations/mates/components, custom properties, the parameter sheet's size and any pending proposals.",
                Schema(), async (a, src) =>
                {
                    var s = await hub.RequireScan();
                    var sh = hub.Sheet;
                    return ToolResult.Json(new
                    {
                        s.Title, s.Path, s.Type, s.Units, s.ActiveConfiguration, s.Configurations, counts = s.Counts, s.Properties,
                        parameterSheet = sh == null ? null : new { parameters = sh.Rows.Count, rules = sh.Rules.Count },
                        pendingProposals = hub.Proposals().Where(p => p.Status == "pending").Select(p => p.Id),
                        warning = s.Unloaded == 0 ? null
                            : $"{s.Unloaded} of {s.Components} components are suppressed or not loaded{(s.Mode == null ? "" : $" (assembly open in {s.Mode})")}, so their part dimensions are not visible. Tell the user before relying on part dimensions.",
                    });
                });

            Add("get_parameter_sheet",
                "The parameter sheet: named design parameters (key, label, group, where each lives in the model, current value, min/max, role input/derived/fixed) and the design rules, with each parameter's and rule's current check status.",
                Schema(), async (a, src) =>
                {
                    await hub.RequireScan();
                    return ToolResult.Json(hub.SheetView());
                });

            Add("search_model",
                "Search the model's dimensions and equations by text (dimension name, feature, part file or component). Returns dimension ids usable in propose_changes and update_parameter_sheet.",
                Schema(("query", Str("Words to look for, e.g. 'Sketch3', 'rail', 'Boss-Extrude1', 'D1'. Empty lists everything up to the limit.")),
                       ("include_driven", Bool("Include driven (reference) dimensions. Default false.")),
                       ("limit", Int("Max results, default 60."))),
                async (a, src) =>
                {
                    var s = await hub.RequireScan();
                    var words = ((string)a["query"] ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    bool driven = (bool?)a["include_driven"] ?? false;
                    int limit = (int?)a["limit"] ?? 60;
                    var dims = s.Dimensions.Where(d => driven || !d.Driven)
                        .Where(d => words.All(w => $"{d.Id} {d.Feature} {d.FeatureType} {d.File}".ToLowerInvariant().Contains(w)))
                        .ToList();
                    var eqs = s.Equations.Where(e => words.All(w => (e.Text ?? "").ToLowerInvariant().Contains(w))).ToList();
                    return ToolResult.Json(new
                    {
                        totalMatches = dims.Count,
                        dimensions = dims.Take(limit).Select(d => new { id = d.Id, value = d.Value, unit = d.Unit, feature = d.Feature, type = d.FeatureType, file = d.File, driven = d.Driven ? true : (bool?)null, suppressed = d.Suppressed ? true : (bool?)null, mate = d.Mate ? true : (bool?)null }),
                        equations = eqs.Take(limit).Select(e => new { e.Text, e.Value, e.Global }),
                    });
                });

            Add("list_features",
                "The feature tree of the active document, or of one component's model: features with type, suppression, rebuild errors, parents and their dimensions.",
                Schema(("component", Str("Component instance name, e.g. 'Bracket-1'. Omit for the active document."))),
                async (a, src) => ToolResult.Json(await hub.RunOnSolidWorks(app =>
                {
                    var doc = SwConnect.ActiveDoc(app);
                    var target = string.IsNullOrEmpty((string)a["component"]) ? doc : SwConnect.ComponentDoc(doc, (string)a["component"]);
                    var dump = ModelDump.Dump(target);
                    return new { title = target.GetTitle(), features = dump["features"], errors = dump["errors"] };
                })));

            Add("get_feature",
                "Details of one feature or sketch: its references, sketch relations, what it's sketched on, and anything broken.",
                Schema(("name", Str("Feature or sketch name, e.g. 'Sketch3'.")), ("component", Str("Component instance name; omit for the active document."))),
                async (a, src) => ToolResult.Json(await hub.RunOnSolidWorks(app =>
                    SketchReport.Run(SwConnect.ActiveDoc(app), string.IsNullOrEmpty((string)a["component"]) ? "-" : (string)a["component"], (string)a["name"]))), "name");

            Add("get_rebuild_errors",
                "Rebuild errors and warnings in the active document and inside every component.",
                Schema(), async (a, src) => ToolResult.Json(await hub.RunOnSolidWorks(app =>
                {
                    var doc = SwConnect.ActiveDoc(app);
                    return new { model = ModelDump.FeatureErrors(doc), components = ModelDump.ComponentErrors(doc) };
                })));

            Add("get_mates",
                "Assembly mates: type, the components and entities they reference, how well they're satisfied, and related mates.",
                Schema(("names", new JObject { ["type"] = "array", ["items"] = Str("Mate name"), ["description"] = "Only these mates; omit for all." })),
                async (a, src) => ToolResult.Json(await hub.RunOnSolidWorks(app =>
                    MateReport.Run(SwConnect.ActiveDoc(app), (a["names"] as JArray)?.Select(x => (string)x).ToList() ?? new List<string>()))));

            Add("capture_view",
                "A picture of the SolidWorks graphics area, so you can see the model. 'current' keeps the user's view; a named view (isometric, front, back, top, bottom, left, right) turns the model and zooms to fit, which changes what the user sees.",
                Schema(("view", new JObject { ["type"] = "string", ["enum"] = new JArray("current", "isometric", "front", "back", "top", "bottom", "left", "right"), ["description"] = "Default 'current'." })),
                async (a, src) =>
                {
                    string view = (string)a["view"] ?? "current";
                    string file = Path.Combine(Path.GetTempPath(), $"swassistant_view_{Guid.NewGuid():N}.png");
                    await hub.RunOnSolidWorks(app =>
                    {
                        var doc = SwConnect.ActiveDoc(app);
                        if (view != "current")
                        {
                            doc.ShowNamedView2("*" + char.ToUpperInvariant(view[0]) + view.Substring(1), -1);
                            doc.ViewZoomtofit2();
                        }
                        doc.GraphicsRedraw2();
                        int e = 0, w = 0;
                        if (!doc.Extension.SaveAs(file, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, ref e, ref w))
                            throw new InvalidOperationException($"SolidWorks couldn't save the view (error {e}).");
                        return null;
                    });
                    try { return new ToolResult { Text = $"View of the model ({view}).", ImagePng = Shrink(file, 1400) }; }
                    finally { try { File.Delete(file); } catch { } }
                });

            Add("propose_changes",
                "Propose new values for parameters (parameter-sheet keys) or dimensions (ids from search_model). Checks them against the sheet's bounds and rules and shows the user a card with Apply / Discard. Nothing changes until the user presses Apply. Returns the proposal id and any problems found.",
                Schema(("changes", new JObject
                {
                    ["type"] = "array",
                    ["description"] = "The new values.",
                    ["items"] = Schema(("target", Str("Parameter-sheet key (e.g. 'LpdHeight') or dimension id (e.g. 'D1@Sketch3@Bracket-1').")), ("value", Num("New value in mm (or degrees for angles)."))).With("required", new JArray("target", "value")),
                }), ("reason", Str("One sentence for the user: what this does and why."))),
                async (a, src) =>
                {
                    var changes = ((a["changes"] as JArray) ?? new JArray()).Select(c => ((string)c["target"], (double)c["value"])).ToList();
                    var p = await hub.Propose(changes, (string)a["reason"], src);
                    return ToolResult.Json(new { proposal = p.Summary(), next = "Shown to the user with an Apply button. Call get_proposal to see whether they applied it and what happened." });
                }, "changes", "reason");

            Add("get_proposal",
                "The status of a proposal (pending, applied, discarded, failed, undone, sent to the configurator) and, once applied, what the rebuild reported.",
                Schema(("id", Str("Proposal id, e.g. 'P3'."))),
                (a, src) => Task.FromResult(ToolResult.Json((hub.Get((string)a["id"]) ?? throw new InvalidOperationException($"No proposal {(string)a["id"]}.")).Summary())), "id");

            Add("update_parameter_sheet",
                "Add, change or remove parameter-sheet rows and rules. A row links a friendly key to a dimension id (source 'dimension'), a global variable ('global'), the distance between two datums ('measure', ref 'DatumA|DatumB') or just a value ('manual'); derived rows have a formula over other keys. Rules are plain-language design intent, optionally with a formula that must be true (e.g. 'Width - 2*Wall >= 20'). The user sees every edit and can undo it.",
                Schema(
                    ("upsert_rows", new JObject
                    {
                        ["type"] = "array",
                        ["description"] = "Rows to add, or to update when the key exists (only the fields given change).",
                        ["items"] = Schema(("key", Str("Identifier used in formulas: letters, digits, _")), ("label", Str("Friendly name")), ("group", Str("Group heading")),
                            ("description", Str("What it measures")), ("source", new JObject { ["type"] = "string", ["enum"] = new JArray("dimension", "global", "measure", "manual") }),
                            ("ref", Str("Dimension id, global variable name, or 'DatumA|DatumB' for measure")), ("role", new JObject { ["type"] = "string", ["enum"] = new JArray("input", "derived", "fixed") }),
                            ("formula", Str("For derived rows")), ("min", Num("Lower bound")), ("max", Num("Upper bound")), ("unit", Str("mm, deg or blank")), ("value", Num("For manual rows"))).With("required", new JArray("key")),
                    }),
                    ("remove_rows", new JObject { ["type"] = "array", ["items"] = Str("Key") }),
                    ("add_rules", new JObject { ["type"] = "array", ["items"] = Schema(("text", Str("The rule in words")), ("formula", Str("Optional check that must be true"))).With("required", new JArray("text")) }),
                    ("update_rules", new JObject { ["type"] = "array", ["items"] = Schema(("id", Str("Rule id")), ("text", Str("")), ("formula", Str(""))).With("required", new JArray("id")) }),
                    ("remove_rules", new JObject { ["type"] = "array", ["items"] = Str("Rule id") })),
                async (a, src) =>
                {
                    var s = await hub.RequireScan();
                    var sheet = JsonConvert.DeserializeObject<Sheet>(JsonConvert.SerializeObject(hub.Sheet ?? new Sheet()));
                    foreach (JObject r in (a["upsert_rows"] as JArray) ?? new JArray())
                    {
                        string key = (string)r["key"];
                        var row = sheet.Row(key);
                        if (row == null) sheet.Rows.Add(row = new SheetRow { Key = key, Label = key });
                        if (r["label"] != null) row.Label = (string)r["label"];
                        if (r["group"] != null) row.Group = (string)r["group"];
                        if (r["description"] != null) row.Description = (string)r["description"];
                        if (r["source"] != null) row.Source = (string)r["source"];
                        if (r["ref"] != null) row.Ref = (string)r["ref"];
                        if (r["role"] != null) row.Role = (string)r["role"];
                        if (r["formula"] != null) row.Formula = (string)r["formula"];
                        if (r["min"] != null) row.Min = r["min"].Type == JTokenType.Null ? null : (double?)r["min"];
                        if (r["max"] != null) row.Max = r["max"].Type == JTokenType.Null ? null : (double?)r["max"];
                        if (r["unit"] != null) row.Unit = (string)r["unit"];
                        if (r["value"] != null) row.Value = (double?)r["value"];
                        if (row.Source == "dimension")
                        {
                            var d = s.Find(row.Ref) ?? throw new InvalidOperationException($"Row {key}: no dimension '{row.Ref}' (use search_model for ids).");
                            row.Unit = d.Unit;
                            if (r["label"] == null && row.Label == key) row.Label = key;
                        }
                        if (row.Role == "derived" && string.IsNullOrWhiteSpace(row.Formula))
                            throw new InvalidOperationException($"Row {key} is derived but has no formula.");
                    }
                    foreach (var k in ((a["remove_rows"] as JArray) ?? new JArray()).Select(x => (string)x))
                        sheet.Rows.RemoveAll(r => r.Key.Equals(k, StringComparison.OrdinalIgnoreCase));
                    foreach (JObject r in (a["add_rules"] as JArray) ?? new JArray())
                        sheet.Rules.Add(new SheetRule { Text = (string)r["text"], Formula = (string)r["formula"] });
                    foreach (JObject r in (a["update_rules"] as JArray) ?? new JArray())
                    {
                        var rule = sheet.Rules.FirstOrDefault(x => x.Id == (string)r["id"]) ?? throw new InvalidOperationException($"No rule {(string)r["id"]}.");
                        if (r["text"] != null) rule.Text = (string)r["text"];
                        if (r["formula"] != null) rule.Formula = (string)r["formula"];
                    }
                    foreach (var id in ((a["remove_rules"] as JArray) ?? new JArray()).Select(x => (string)x))
                        sheet.Rules.RemoveAll(r => r.Id == id);
                    // Formulas must read before they're saved.
                    foreach (var f in sheet.Rows.Where(r => r.Role == "derived").Select(r => r.Formula).Concat(sheet.Rules.Select(r => r.Formula)).Where(f => !string.IsNullOrWhiteSpace(f)))
                        foreach (var name in Expr.Names(f))
                            if (sheet.Row(name) == null) throw new InvalidOperationException($"Formula '{f}' uses '{name}', which isn't a parameter key.");
                    hub.SaveSheet(sheet, src);
                    if (sheet.Rows.Any(r => r.Source == "measure")) await hub.Remeasure();
                    return ToolResult.Json(hub.SheetView());
                });

            Add("get_selection",
                "What the user has selected in SolidWorks right now (faces, edges, vertices, reference planes/axes/points): kind, owning feature and component, a description and the picked point (mm). Use it when the user says 'this face' or 'what I selected'.",
                Schema(), async (a, src) => ToolResult.Json((await hub.Selection()).Select(p => new { p.Kind, p.Type, p.Feature, p.Component, p.Description, p.Point })));

            Add("add_datum",
                "Names what the user has selected in SolidWorks as a datum in the parameter sheet (e.g. 'Mast base'). Datums can be measured between (measure_between, or parameter rows with source 'measure' and ref 'DatumA|DatumB') and marked fixed: a fixed datum is checked after every applied change and flagged if it moved. Doesn't change the model.",
                Schema(("label", Str("Name for the datum, e.g. 'Mast base'.")), ("fixed", Bool("True if it must never move when the model changes.")), ("index", Int("Which selected item (1-based) when several are selected; default 1."))),
                async (a, src) =>
                {
                    var sel = await hub.Selection();
                    if (sel.Count == 0) throw new InvalidOperationException("Nothing usable is selected in SolidWorks. Ask the user to select the face, edge, vertex or reference plane first.");
                    int i = (int?)a["index"] ?? 1;
                    if (i < 1 || i > sel.Count) throw new InvalidOperationException($"Only {sel.Count} item(s) are selected.");
                    var d = await hub.AddDatum(sel[i - 1], (string)a["label"], (bool?)a["fixed"] ?? false, src);
                    return ToolResult.Json(new { added = new { d.Key, d.Label, d.Kind, d.Description, d.Fixed } });
                }, "label");

            Add("measure_between",
                "Shortest distance (mm) between two datums of the parameter sheet, measured in the model now. To keep it as a parameter, add a row with source 'measure' and ref 'DatumA|DatumB' via update_parameter_sheet.",
                Schema(("a", Str("Datum key")), ("b", Str("Datum key"))),
                async (a, src) => ToolResult.Json(new { distanceMm = await hub.MeasureBetween((string)a["a"], (string)a["b"]) }), "a", "b");

            Add("set_view",
                "Changes how the model looks in SwAssistant's 3D view (not in SolidWorks; nothing in the model changes). Use it to show the user what you mean: colour by feature or part, make layers see-through or hide them, isolate some, or cut a section. Layers are the features of a part (names as in list_features) or the top-level components of an assembly.",
                Schema(
                    ("colour", new JObject { ["type"] = "string", ["enum"] = new JArray("appearance", "part", "feature"), ["description"] = "appearance: SolidWorks colours; part: one colour per component (assembly) or body (part); feature: one colour per feature." }),
                    ("layers", new JObject { ["type"] = "object", ["description"] = "Layer name -> 'shown' | 'ghost' (see-through) | 'hidden'. Layers not named keep their state.", ["additionalProperties"] = new JObject { ["type"] = "string", ["enum"] = new JArray("shown", "ghost", "hidden") } }),
                    ("isolate", new JObject { ["type"] = "array", ["items"] = Str("Layer name"), ["description"] = "Show only these; every other layer becomes see-through." }),
                    ("reset", Bool("Show every layer again before applying the rest.")),
                    ("section", new JObject
                    {
                        ["type"] = new JArray("object", "null"),
                        ["description"] = "A section cut, or null for none. axis x/y/z (model axes, Y up); at 0..1 across the model's extent along that axis; flip keeps the other side.",
                        ["properties"] = new JObject { ["axis"] = new JObject { ["type"] = "string", ["enum"] = new JArray("x", "y", "z") }, ["at"] = Num("0..1"), ["flip"] = Bool("") },
                    })),
                (a, src) =>
                {
                    var look = hub.Look();
                    var layers = (a["reset"]?.Value<bool>() ?? false) ? new JObject() : (look["layers"] as JObject ?? new JObject());
                    if (a["colour"] != null) look["colour"] = a["colour"];
                    if (a["isolate"] is JArray iso && iso.Count > 0)
                    {
                        layers = new JObject();
                        look["isolate"] = iso;   // the UI ghosts every other layer (it knows them all)
                    }
                    else look.Remove("isolate");
                    foreach (var kv in (a["layers"] as JObject) ?? new JObject()) layers[kv.Key] = kv.Value;
                    look["layers"] = layers;
                    if (a.ContainsKey("section")) look["section"] = a["section"];
                    hub.SaveLook(look, src);
                    return Task.FromResult(ToolResult.Json(new { shown = look, note = "The user's 3D view now shows this." }));
                });

        }

        void Add(string name, string description, JObject schema, Func<JObject, string, Task<ToolResult>> run, params string[] required)
        {
            if (required.Length > 0) schema["required"] = new JArray(required);
            All.Add(new Tool { Name = name, Description = description, Schema = schema, Run = run });
        }

        public async Task<ToolResult> Call(string name, JObject args, string source)
        {
            var tool = All.FirstOrDefault(t => t.Name == name);
            if (source == "claude") hub.ClaudeLastSeen = hub.ClaudeLastAction = DateTime.Now;
            long step = System.Threading.Interlocked.Increment(ref steps);
            // "step" now, "tool" when done: the UI shows what the AI is doing while it does it.
            hub.Events.Add("step", new { id = step, source, name, args });
            var watch = Stopwatch.StartNew();
            ToolResult result;
            if (tool == null)
                result = new ToolResult { Text = $"No tool called {name}.", IsError = true };
            else
            {
                try { result = await tool.Run(args ?? new JObject(), source); }
                catch (Exception ex) { result = new ToolResult { Text = Hub.Inner(ex).Message, IsError = true }; }
            }
            hub.Events.Add("tool", new { id = step, source, name, args, ok = !result.IsError, error = result.IsError ? result.Text : null, ms = watch.ElapsedMilliseconds });
            return result;
        }

        // --- Schema helpers -----------------------------------------------------------------------------

        static JObject Schema(params (string name, JObject type)[] props)
        {
            var p = new JObject();
            foreach (var (n, t) in props) p[n] = t;
            return new JObject { ["type"] = "object", ["properties"] = p };
        }

        static JObject Str(string d) => new JObject { ["type"] = "string", ["description"] = d };
        static JObject Num(string d) => new JObject { ["type"] = "number", ["description"] = d };
        static JObject Int(string d) => new JObject { ["type"] = "integer", ["description"] = d };
        static JObject Bool(string d) => new JObject { ["type"] = "boolean", ["description"] = d };

        static string Shrink(string file, int maxWidth)
        {
            using (var img = Image.FromFile(file))
            {
                double k = Math.Min(1, (double)maxWidth / img.Width);
                using (var bmp = new Bitmap(img, new Size((int)(img.Width * k), (int)(img.Height * k))))
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
        }
    }

    static class JExt
    {
        public static JObject With(this JObject o, string key, JToken value) { o[key] = value; return o; }
    }
}
