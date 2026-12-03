using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // A live preview of values that aren't in SolidWorks yet. The changes go into a hidden copy of the
    // model (saved to a temp folder and opened invisibly), never into the user's document; the copy is
    // rebuilt and its geometry is sent to the 3D view. Pushing the changes is an ordinary proposal on the
    // real model.
    //
    // SolidWorks won't edit equations in a document without a window, so the copy's equations are removed
    // and worked out here instead: each preview evaluates them with the new values and sets the dimensions
    // they drive directly (only the ones whose value changes).
    //
    // Parts: the whole part is copied. Assemblies: each part whose dimensions change is copied, and only
    // its geometry is swapped in the 3D view (mates are solved when the change is pushed). Changes at the
    // assembly level (mate dimensions, the assembly's own global variables) can't be previewed this way.
    //
    // Every method runs on the SolidWorks thread.
    sealed class PreviewModel
    {
        sealed class Shadow
        {
            public string Source;        // the real file this copies
            public string Component;     // null: the top document; else the component it was reached through
            public string Path;          // the hidden copy
            public string MeshKey;       // in an assembly, the 3D view's mesh it replaces (part file|configuration)
            public ModelDoc2 Doc;
            public bool Used;            // holds a change now
            // The real model's equations (left side name, right side), removed from the copy.
            public List<(string Name, string Body, bool Global)> Equations = new List<(string, string, bool)>();
            public Dictionary<string, double> Now = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);       // dimension values in the copy (mm or deg)
            public Dictionary<string, double> Original = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);  // as in the real model
            public Dictionary<string, bool> Angular = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> SetDirectly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);                      // dimensions ever changed by a row
        }

        public sealed class Change
        {
            public string Key, Label, Source, Ref, Component, Dimension, Unit;
            public double Original, Value;
        }

        readonly string folder = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "SwAssistant", "preview");
        readonly List<Shadow> shadows = new List<Shadow>();
        string model;   // the real document's title the copies belong to
        public bool Active => shadows.Count > 0;

        // Puts the values into the hidden copies, rebuilds them, and writes the geometry to `sceneFile`.
        public object Update(SldWorks app, ModelDoc2 doc, List<Change> changes, string sceneFile, ModelScan scan)
        {
            var clock = Stopwatch.StartNew();
            var ms = new Dictionary<string, long>();
            long mark = 0;
            long Lap() { long now = clock.ElapsedMilliseconds, d = now - mark; mark = now; return d; }
            if (model != null && !string.Equals(model, doc.GetTitle(), StringComparison.OrdinalIgnoreCase)) Close(app);
            if (shadows.Count == 0) Sweep(app);
            model = doc.GetTitle();
            var notShown = new List<string>();
            var approximate = new List<string>();
            var errors = new List<object>();

            // Which copy each change goes into.
            var plan = new Dictionary<Shadow, List<Change>>();
            foreach (var c in changes)
            {
                Shadow s;
                if (doc is PartDoc) s = ShadowFor(app, doc, null, scan);
                else if (c.Source == "dimension" && c.Component != null) s = ShadowFor(app, SwConnect.ComponentDoc(doc, c.Component), c.Component, scan);
                else { notShown.Add(c.Label); continue; }
                if (!plan.TryGetValue(s, out var list)) plan[s] = list = new List<Change>();
                list.Add(c);
            }
            ms["copy"] = Lap();

            int set = 0;
            foreach (var s in shadows)
            {
                plan.TryGetValue(s, out var want);
                want = want ?? new List<Change>();
                var globals = want.Where(c => c.Source == "global").ToDictionary(c => c.Ref, c => c.Value, StringComparer.OrdinalIgnoreCase);
                var direct = want.Where(c => c.Source == "dimension").ToDictionary(c => c.Dimension, c => c.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var d in direct.Keys) s.SetDirectly.Add(d);

                // Every dimension's value with these changes: from its equation, else as set by a row, else as it was.
                var target = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var eval = new Evaluator(s, globals, direct);
                foreach (var e in s.Equations.Where(e => !e.Global))
                {
                    try { target[e.Name] = eval.Value(e.Name); }
                    catch { approximate.Add(e.Name); }
                }
                foreach (var d in s.SetDirectly)
                    if (!target.ContainsKey(d)) target[d] = direct.TryGetValue(d, out var v) ? v : Original(s, d);

                foreach (var kv in target)
                {
                    double now = s.Now.TryGetValue(kv.Key, out var n) ? n : Original(s, kv.Key);
                    if (Math.Abs(now - kv.Value) < 1e-9) continue;
                    if (s.Doc.Parameter(kv.Key) is Dimension dim)
                    {
                        dim.SetSystemValue3(IsAngular(s, kv.Key, dim) ? kv.Value * Math.PI / 180 : kv.Value / 1000,
                            (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null);
                        s.Now[kv.Key] = kv.Value;
                        set++;
                    }
                }
                s.Used = want.Count > 0;
            }
            ms["set"] = Lap();
            if (set > 0)
                foreach (var s in shadows)
                {
                    s.Doc.EditRebuild3();   // only what the new values affect
                    // One call says whether anything is wrong; the details only when something is.
                    if (s.Doc.Extension.GetWhatsWrongCount() > 0)
                        foreach (var e in ModelDump.FeatureErrors(s.Doc)) errors.Add(e);
                }
            ms["rebuild"] = Lap();

            // The geometry: the whole part, or only the changed parts (the 3D view swaps them into the assembly it shows).
            if (doc is PartDoc && shadows.Count > 0)
                MeshExport.ExportQuickPart((PartDoc)shadows[0].Doc, sceneFile, doc.GetTitle());
            else
                File.WriteAllText(sceneFile, Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    assembly = doc.GetTitle(),
                    partial = true,
                    meshes = shadows.Where(s => s.Used && s.MeshKey != null).ToDictionary(s => s.MeshKey, s => MeshExport.QuickMesh((PartDoc)s.Doc)),
                }));
            ms["mesh"] = Lap();
            ms["total"] = clock.ElapsedMilliseconds;
            return new { ok = true, notShown, approximate = approximate.Distinct().ToList(), errors, dimensionsSet = set, ms };
        }

        // Works out the copy's equations with some globals and dimensions replaced.
        sealed class Evaluator
        {
            readonly Shadow s;
            readonly Dictionary<string, double> globals, direct;
            readonly Dictionary<string, double> done = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public Evaluator(Shadow s, Dictionary<string, double> globals, Dictionary<string, double> direct)
            {
                this.s = s; this.globals = globals; this.direct = direct;
                foreach (var e in s.Equations) byName[e.Name] = e.Body;
            }

            public double Value(string name)
            {
                if (done.TryGetValue(name, out var v)) return v;
                if (globals.TryGetValue(name, out v) || direct.TryGetValue(name, out v)) return done[name] = v;
                if (!byName.TryGetValue(name, out var body)) return done[name] = Original(s, name);   // a dimension without an equation
                if (!busy.Add(name)) throw new InvalidOperationException($"{name} depends on itself.");
                // "Name" -> an identifier the expression parser understands; SolidWorks' sqr() is sqrt().
                var refs = new List<string>();
                string text = Regex.Replace(body, "\"([^\"]+)\"", m => { refs.Add(m.Groups[1].Value); return "q" + (refs.Count - 1) + "_"; });
                text = Regex.Replace(text, @"\bsqr\(", "sqrt(", RegexOptions.IgnoreCase);
                v = Expr.Eval(text, id => Regex.IsMatch(id, @"^q\d+_$") ? Value(refs[int.Parse(id.Substring(1, id.Length - 2))]) : (double?)null);
                busy.Remove(name);
                return done[name] = v;
            }
        }

        // A dimension's value in the real model (read from the copy the first time; equations were removed, values kept).
        static double Original(Shadow s, string name)
        {
            if (s.Original.TryGetValue(name, out var v)) return v;
            if (!(s.Doc.Parameter(name) is Dimension dim)) throw new InvalidOperationException($"No dimension {name}.");
            v = dim.SystemValue * (IsAngular(s, name, dim) ? 180 / Math.PI : 1000);
            return s.Original[name] = v;
        }

        static bool IsAngular(Shadow s, string name, Dimension dim)
        {
            if (!s.Angular.TryGetValue(name, out var a))
                s.Angular[name] = a = (swDimensionParamType_e)dim.GetType() == swDimensionParamType_e.swDimensionParamTypeDoubleAngular;
            return a;
        }

        // The hidden copy of one document, made on first use.
        Shadow ShadowFor(SldWorks app, ModelDoc2 real, string component, ModelScan scan)
        {
            string source = real.GetPathName();
            var s = shadows.FirstOrDefault(x => string.Equals(x.Source, source, StringComparison.OrdinalIgnoreCase));
            if (s != null) return s;
            if (string.IsNullOrEmpty(source))
                throw new InvalidOperationException($"{real.GetTitle()} has never been saved, so it can't be previewed. Save it once in SolidWorks.");
            string meshKey = null;
            if (component != null && (app.ActiveDoc as AssemblyDoc)?.GetComponentByName(component) is Component2 comp)
                meshKey = $"{System.IO.Path.GetFileNameWithoutExtension(comp.GetPathName())}|{comp.ReferencedConfiguration}";

            Directory.CreateDirectory(folder);
            string path = System.IO.Path.Combine(folder, $"preview {Guid.NewGuid().ToString("N").Substring(0, 8)}{System.IO.Path.GetExtension(source)}");
            int err = 0, warn = 0;
            // A copy: the user's document keeps its name, its file and its unsaved changes.
            bool saved = real.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Copy | swSaveAsOptions_e.swSaveAsOptions_Silent), null, null, ref err, ref warn);
            if (!saved || !File.Exists(path))
                throw new InvalidOperationException($"Couldn't make a preview copy of {real.GetTitle()} (error {err}).");
            var active = app.ActiveDoc as ModelDoc2;
            int type = real.GetType();
            app.DocumentVisible(false, type);
            ModelDoc2 copy;
            try { copy = app.OpenDoc6(path, type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref err, ref warn); }
            finally { app.DocumentVisible(true, type); }
            if (copy == null) throw new InvalidOperationException($"Couldn't open the preview copy of {real.GetTitle()} (error {err}).");
            // Opening must not take the user's window away.
            if (active != null && !ReferenceEquals(app.ActiveDoc, active)) { int e2 = 0; app.ActivateDoc3(active.GetTitle(), false, 0, ref e2); }

            s = new Shadow { Source = source, Component = component, Path = path, Doc = copy, MeshKey = meshKey };
            shadows.Add(s);
            // The dimensions' values as scanned, so they needn't be read from SolidWorks one by one.
            foreach (var d in scan?.Dimensions.Where(x => x.Component == component) ?? Enumerable.Empty<ScanDimension>())
            {
                s.Original[d.Name] = d.Value;
                s.Angular[d.Name] = d.Unit == "deg";
            }
            // Take the equations out (they're worked out here); the dimensions keep their values.
            var em = copy.GetEquationMgr();
            int count = em?.GetCount() ?? 0;
            for (int i = 0; i < count; i++)
            {
                if (em.get_Suppression(i)) continue;
                var m = Regex.Match(em.get_Equation(i) ?? "", "^\\s*\"([^\"]+)\"\\s*=(.*)$");
                if (m.Success) s.Equations.Add((m.Groups[1].Value, m.Groups[2].Value.Trim(), em.get_GlobalVariable(i)));
            }
            for (int i = count - 1; i >= 0; i--) em.Delete(i);
            if ((em?.GetCount() ?? 0) > 0)
                throw new InvalidOperationException($"Couldn't prepare the preview copy of {real.GetTitle()}.");
            return s;
        }

        // The hidden copy standing in for a document while it holds a change (for drawing dimensions on the preview).
        public ModelDoc2 DocFor(string component) =>
            shadows.FirstOrDefault(s => s.Used && s.Component == component)?.Doc;

        // Closes preview copies left open by an earlier run (they're invisible, so the user can't close them).
        void Sweep(SldWorks app)
        {
            foreach (ModelDoc2 d in (app.GetDocuments() as object[]) ?? new object[0])
            {
                string p = d?.GetPathName();
                if (!string.IsNullOrEmpty(p) && p.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) try { app.CloseDoc(p); } catch { }
            }
            if (Directory.Exists(folder))
                foreach (var f in Directory.GetFiles(folder)) try { File.Delete(f); } catch { }
        }

        public void Close(SldWorks app)
        {
            foreach (var s in shadows)
            {
                try { app.CloseDoc(s.Path); } catch { }
                try { File.Delete(s.Path); } catch { }
            }
            shadows.Clear();
            model = null;
        }
    }
}
