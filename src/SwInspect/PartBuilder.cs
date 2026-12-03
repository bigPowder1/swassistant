using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Builds a native part from a JSON recipe: reference planes, sketches (lines, arcs, circles, splines given in
    // model mm), extrudes and cuts, lofts and fillets. Used to rebuild imported (STEP) bodies as features.
    //
    // { "save": "C:\\...\\Name.SLDPRT", "steps": [
    //   { "op": "plane", "name": "Z37", "base": "Front Plane", "offset": 37.2 },
    //   { "op": "sketch", "name": "Mast profile", "on": "Z37", "entities": [
    //       { "t": "line", "p": [[x,y,z],[x,y,z]] }, { "t": "arc", "p": [start, mid, end] },
    //       { "t": "circle", "c": [x,y,z], "r": 3 }, { "t": "spline", "p": [[x,y,z], ...] } ] },
    //   { "op": "extrude", "sketch": "Mast profile", "depth": 600, "reverse": false, "midplane": false, "cut": false, "draft": 0, "merge": true },
    //   { "op": "loft", "name": "Transition", "profiles": ["A", "B"] },
    //   { "op": "fillet", "name": "R2", "r": 2, "edges": [[x,y,z], ...] } ] }
    //
    // Design intent (for parts people keep editing):
    //   { "op": "globals", "vars": [["Chord", "113.76"], ["MastTop", "\"HeadBase\" - \"TransitionLength\""]] }
    //   plane/extrude values can carry "eq": an expression the value is linked to (an equation on its dimension);
    //   extrudes can end "upTo" a named plane and start "startOffset" from the sketch plane;
    //   sketch entities can have an "id" and "construction": true; a sketch can add "relations"
    //   ({ "r": "horizontal", "e": ["cl"] }) and named "dims" ({ "name": "Chord", "e": ["le.s", "te.e"], "kind": "h",
    //   "at": [x,y,z], "eq": "\"Chord\"" }). Refs: "id" (segment), "id.s"/"id.e"/"id.c" (start/end/centre point),
    //   "id.N" (Nth spline point), "origin", "plane:Front Plane", "sketch:Other/id..." (another sketch's entity).
    //   Each sketch logs whether it is fully defined; { "op": "check" } lists anything that isn't.
    static class PartBuilder
    {
        const double Mm = 1000;

        // Entities of every sketch built so far, by sketch name and entity id, for refs across sketches.
        static readonly Dictionary<string, Dictionary<string, SketchSegment>> Entities = new Dictionary<string, Dictionary<string, SketchSegment>>();
        static readonly List<string> Notes = new List<string>();
        static MathUtility mathUtil;

        public static object Run(SldWorks app, string recipePath)
        {
            var recipe = JObject.Parse(File.ReadAllText(recipePath));
            var log = new List<object>();
            string template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            var doc = ((bool?)recipe["useActive"] ?? false) ? (ModelDoc2)app.ActiveDoc
                : (ModelDoc2)app.NewDocument(template, 0, 0, 0) ?? throw new InvalidOperationException("SolidWorks couldn't create a new part from " + template);
            doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swUnitSystem, 0, (int)swUnitSystem_e.swUnitSystem_MMGS);
            var math = (MathUtility)app.GetMathUtility();
            mathUtil = math;
            doc.SketchManager.DisplayWhenAdded = false;
            Entities.Clear();
            Notes.Clear();
            // No "Modify" box for each new dimension.
            bool askedDims = app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);

            int i = 0;
            foreach (JObject step in recipe["steps"])
            {
                string op = (string)step["op"];
                string name = (string)step["name"];
                try
                {
                    Feature f;
                    switch (op)
                    {
                        case "plane": f = Plane(doc, step); break;
                        case "sketch": f = Sketch(doc, math, step); break;
                        case "extrude": f = Extrude(doc, step); break;
                        case "globals":
                            Globals(doc, step);
                            f = (Feature)doc.FirstFeature();
                            name = null;
                            break;
                        case "check":
                            log.Add(Check(doc));
                            f = (Feature)doc.FirstFeature();
                            name = null;
                            break;
                        case "loft": f = Loft(doc, step); break;
                        case "fillet": f = Fillet(doc, step); break;
                        case "hide":
                            // Hide reference planes (or other reference geometry) by name.
                            foreach (string n in step["names"]) { Find(doc, n).Select2(true, 0); }
                            doc.BlankRefGeom();
                            f = Find(doc, (string)step["names"].Last());
                            name = null;
                            break;
                        default: throw new ArgumentException($"Unknown op '{op}'.");
                    }
                    if (f == null) throw new InvalidOperationException("SolidWorks returned no feature.");
                    if (name != null) f.Name = name;
                    Link(doc, f, step);
                    var bodies = (object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0];
                    double vol = bodies.Cast<Body2>().Sum(b => ((double[])b.GetMassProperties(1.0))?[3] ?? 0) * 1e9;
                    string status = op == "sketch" ? Status((Sketch)f.GetSpecificFeature2()) : null;
                    log.Add(new { step = i, op, name = f.Name, bodies = bodies.Length, volumeMm3 = Math.Round(vol, 1), error = f.GetErrorCode2(out bool _), sketch = status, notes = Notes.Count > 0 ? Notes.ToArray() : null });
                    Notes.Clear();
                }
                catch (Exception e)
                {
                    pendingEquations.Clear();
                    log.Add(new { step = i, op, name, failed = e.Message, notes = Notes.Count > 0 ? Notes.ToArray() : null });
                    Notes.Clear();
                    if (!((bool?)recipe["continueOnError"] ?? false)) break;
                }
                finally { doc.ClearSelection2(true); }
                i++;
            }
            doc.SketchManager.DisplayWhenAdded = true;
            app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, askedDims);
            doc.ViewZoomtofit2();

            string save = (string)recipe["save"];
            if (save != null)
            {
                int e = 0, w = 0;
                bool ok = doc.Extension.SaveAs(save, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w);
                log.Add(new { saved = ok ? save : null, error = e, warning = w });
            }
            return new { title = doc.GetTitle(), log };
        }

        static Feature Find(ModelDoc2 doc, string name) =>
            (Feature)((PartDoc)doc).FeatureByName(name) ?? throw new ArgumentException($"No feature called '{name}'.");

        static double[] P(JToken t) => t.Select(v => (double)v / Mm).ToArray();

        static Feature Plane(ModelDoc2 doc, JObject s)
        {
            Find(doc, (string)s["base"] ?? "Front Plane").Select2(false, 0);
            double off = (double)s["offset"];
            int c = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance;
            if (off < 0 || ((bool?)s["flip"] ?? false)) c |= (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip;
            return (Feature)doc.FeatureManager.InsertRefPlane(c, Math.Abs(off) / Mm, 0, 0, 0, 0);
        }

        static Feature Sketch(ModelDoc2 doc, MathUtility math, JObject s)
        {
            if (!Find(doc, (string)s["on"]).Select2(false, 0))
                throw new InvalidOperationException($"Couldn't select {(string)s["on"]}.");
            var sm = doc.SketchManager;
            sm.InsertSketch(true);
            var sketch = (Sketch)sm.ActiveSketch ?? throw new InvalidOperationException("Couldn't start the sketch.");
            var toSketch = (MathTransform)sketch.ModelToSketchTransform;
            double[] S(JToken p)
            {
                var q = (double[])((MathPoint)((MathPoint)math.CreatePoint(P(p))).MultiplyTransform(toSketch)).ArrayData;
                return new[] { q[0], q[1], 0.0 };
            }
            string sketchName = (string)s["name"] ?? ((Feature)sketch).Name;
            var ids = new Dictionary<string, SketchSegment>();
            var points = new Dictionary<string, SketchPoint>();
            Entities[sketchName] = ids;
            pendingEquations.Clear();
            sm.AddToDB = true;
            int made = 0, asked = 0;
            bool zoomed = false;
            var tangents = new List<double[]>();
            try
            {
                foreach (JObject e in s["entities"] ?? new JArray())
                {
                    asked++;
                    object seg = null;
                    switch ((string)e["t"])
                    {
                        case "line":
                            { var a = S(e["p"][0]); var b = S(e["p"][1]); seg = sm.CreateLine(a[0], a[1], 0, b[0], b[1], 0); break; }
                        case "centerline":
                            { var a = S(e["p"][0]); var b = S(e["p"][1]); seg = sm.CreateCenterLine(a[0], a[1], 0, b[0], b[1], 0); break; }
                        case "arc":
                            { var a = S(e["p"][0]); var m = S(e["p"][1]); var b = S(e["p"][2]); seg = sm.Create3PointArc(a[0], a[1], 0, b[0], b[1], 0, m[0], m[1], 0); break; }
                        case "circle":
                            { var c = S(e["c"]); seg = sm.CreateCircleByRadius(c[0], c[1], 0, (double)e["r"] / Mm); break; }
                        case "spline":
                            { var pts = e["p"].SelectMany(S).ToArray(); seg = sm.CreateSpline2(pts, false); break; }
                        case "point":
                            {
                                var a = S(e["p"]);
                                var pt = sm.CreatePoint(a[0], a[1], 0);
                                if (pt != null && e["id"] != null) points[(string)e["id"]] = pt;
                                seg = pt;
                                break;
                            }
                        case "offset":
                            {
                                // Offset Entities of other entities (this sketch's, another sketch's or model edges), dimensioned.
                                var before = Segments(sketch);
                                doc.ClearSelection2(true);
                                foreach (var r in e["of"])
                                {
                                    // "splinesOnly": skip arcs and lines (an arc smaller than the offset can't be offset inward).
                                    if (((bool?)e["splinesOnly"] ?? false) && ids.TryGetValue((string)r, out var os) && !(os is SketchSpline)) continue;
                                    SelectRef(doc, sketchName, ids, points, (string)r, true);
                                }
                                int selected = ((SelectionMgr)doc.SelectionManager).GetSelectedObjectCount2(-1);
                                bool ok = sm.SketchOffset((double)e["d"] / Mm, (bool?)e["both"] ?? false, (bool?)e["chain"] ?? true, false, false, true);
                                if (!ok) ok = doc.SketchOffset2((double)e["d"] / Mm, (bool?)e["both"] ?? false, (bool?)e["chain"] ?? true);
                                Notes.Add($"offset: {selected} selected");
                                var added = Segments(sketch).Where(x => !before.Contains(x)).ToList();
                                Notes.Add($"offset {e["d"]}: {(ok ? "ok" : "failed")}, {added.Count} entities: " + string.Join("; ", added.Select(Extent)));
                                for (int k = 0; k < added.Count; k++) ids[$"{(string)e["id"] ?? "off"}.{k}"] = added[k];
                                if (ok && added.Count > 0 && e["dim"] != null)
                                    NameNewest(doc, sketch, (string)e["dim"], (double)e["d"], (string)e["eq"], sketchName);
                                seg = ok && added.Count > 0 ? (object)true : null;
                                break;
                            }
                        case "convert":
                            {
                                var before = Segments(sketch);
                                if (e["of"] != null)
                                {
                                    // Other entities (another sketch's, or edges), converted into this sketch.
                                    doc.ClearSelection2(true);
                                    foreach (var r in e["of"]) SelectRef(doc, sketchName, ids, points, (string)r, true);
                                }
                                else
                                {
                                    // The outer edges of the face through a point, converted into this sketch.
                                    var face = FaceAt(doc, P(e["face"])) ?? throw new InvalidOperationException($"No face at {e["face"]}.");
                                    ((Entity)face).Select4(false, null);
                                }
                                seg = sm.SketchUseEdge3(false, false) ? (object)true : null;
                                var got = Segments(sketch).Where(x => !before.Contains(x)).ToList();
                                for (int k = 0; k < got.Count; k++) ids[$"{(string)e["id"] ?? "conv"}.{k}"] = got[k];
                                Notes.Add($"convert: {got.Count} entities");
                                break;
                            }
                        case "mirror":
                            {
                                // Mirror entities about a centreline (gives symmetric relations); the copies get ids id.0, id.1, ...
                                var before = Segments(sketch);
                                doc.ClearSelection2(true);
                                foreach (var r in e["of"]) SelectRef(doc, sketchName, ids, points, (string)r, true);
                                SelectRef(doc, sketchName, ids, points, (string)e["about"], true);
                                doc.SketchMirror();
                                var got = Segments(sketch).Where(x => !before.Contains(x)).ToList();
                                // Same order as the originals: match each copy to its source by mirrored geometry is overkill; SolidWorks keeps the selection order.
                                for (int k = 0; k < got.Count; k++) ids[$"{(string)e["id"] ?? "mir"}.{k}"] = got[k];
                                Notes.Add($"mirror: {got.Count} entities");
                                seg = got.Count > 0 ? (object)true : null;
                                break;
                            }
                        case "construct":
                            foreach (var r in e["of"])
                            {
                                if (!ids.TryGetValue((string)r, out var cs)) throw new ArgumentException($"Unknown entity {r}.");
                                cs.ConstructionGeometry = true;
                            }
                            seg = true;
                            break;
                        case "tangent":
                            tangents.Add(S(e["at"]));
                            seg = true;
                            break;
                        case "split":
                            {
                                // Splitting picks the curve on screen, so show the sketch large first.
                                if (!zoomed) { sm.AddToDB = false; doc.ViewZoomtofit2(); doc.GraphicsRedraw2(); zoomed = true; }
                                // Snap to the nearest point on the sketch's curves (in sketch space), then split there.
                                var m = S(e["at"]);
                                double[] best = null; double bestD = double.MaxValue;
                                foreach (SketchSegment ss in (object[])sketch.GetSketchSegments() ?? new object[0])
                                {
                                    var q = (double[])((Curve)ss.GetCurve())?.GetClosestPointOn(m[0], m[1], m[2]);
                                    if (q == null) continue;
                                    double d = Math.Sqrt((q[0] - m[0]) * (q[0] - m[0]) + (q[1] - m[1]) * (q[1] - m[1]) + (q[2] - m[2]) * (q[2] - m[2]));
                                    if (d < bestD) { bestD = d; best = q; }
                                }
                                if (best == null || bestD > 1e-4) throw new InvalidOperationException($"No sketch curve near {e["at"]} ({bestD * Mm:F4} mm).");
                                seg = sm.SplitOpenSegment(best[0], best[1], 0);
                                Console.Error.WriteLine($"split at {best[0] * Mm:F4},{best[1] * Mm:F4} (snapped {bestD * Mm:F4} mm): {(seg == null ? "failed" : "ok")}");
                                break;
                            }
                        default: throw new ArgumentException($"Unknown sketch entity '{(string)e["t"]}'.");
                    }
                    if (seg is SketchSegment ss2)
                    {
                        if ((bool?)e["construction"] ?? false) ss2.ConstructionGeometry = true;
                        if (e["id"] != null) ids[(string)e["id"]] = ss2;
                    }
                    if (seg != null) made++;
                    else Notes.Add($"sketch entity {asked} ({(string)e["t"]}{(e["id"] != null ? " " + e["id"] : "")}) failed");
                }
                // Entities are added without inference, so join endpoints that meet.
                sketch.MergePoints(1e-6);
                // Make the two curves that meet at each point tangent there.
                foreach (var t in tangents)
                {
                    var at = ((object[])sketch.GetSketchSegments() ?? new object[0]).Cast<SketchSegment>()
                        .Where(ss => { var q = (double[])((Curve)ss.GetCurve())?.GetClosestPointOn(t[0], t[1], 0); return q != null && Math.Abs(q[0] - t[0]) + Math.Abs(q[1] - t[1]) < 1e-7; })
                        .ToList();
                    if (at.Count != 2) throw new InvalidOperationException($"{at.Count} curves meet at {t[0] * Mm:F3},{t[1] * Mm:F3}; expected 2 for a tangent relation.");
                    doc.ClearSelection2(true);
                    foreach (var ss in at) ss.Select4(true, null);
                    doc.SketchAddConstraints("sgTANGENT");
                }
                // Relations, then dimensions (named, and linked to equations once the sketch is closed).
                foreach (JObject r in s["relations"] ?? new JArray())
                {
                    doc.ClearSelection2(true);
                    foreach (var refName in r["e"]) SelectRef(doc, sketchName, ids, points, (string)refName, true);
                    string code = Relation((string)r["r"]);
                    doc.SketchAddConstraints(code);
                }
                foreach (JObject dj in s["dims"] ?? new JArray())
                {
                    doc.ClearSelection2(true);
                    foreach (var refName in dj["e"]) SelectRef(doc, sketchName, ids, points, (string)refName, true);
                    var at = S(dj["at"]);
                    string kind = (string)dj["kind"] ?? "auto";
                    var dd = (kind == "h" ? doc.AddHorizontalDimension2(at[0], at[1], 0)
                        : kind == "v" ? doc.AddVerticalDimension2(at[0], at[1], 0)
                        : doc.AddDimension2(at[0], at[1], 0)) as DisplayDimension;
                    if (dd == null) { Notes.Add($"dimension {dj["name"]} failed ({string.Join(", ", dj["e"])})"); continue; }
                    var dim = dd.GetDimension2(0);
                    if (dj["name"] != null) dim.Name = (string)dj["name"];
                    string eqText = (string)dj["eq"];
                    // An angle dimension can measure either side of a line; if it measured the other one, flip the equation.
                    if (eqText != null && dj["value"] != null && dim.GetType() == (int)swDimensionParamType_e.swDimensionParamTypeDoubleAngular)
                    {
                        double now = dim.SystemValue * 180 / Math.PI, want = (double)dj["value"];
                        if (Math.Abs(now - want) > 0.5 && Math.Abs(now - (180 - want)) < 0.5) { eqText = $"180 - ({eqText})"; Notes.Add($"{dim.Name}: measured the supplementary angle; equation flipped"); }
                    }
                    if (eqText != null) pendingEquations.Add($"\"{dim.Name}@{sketchName}\" = {eqText}");
                }
            }
            finally
            {
                sm.AddToDB = false;
                sm.InsertSketch(true);
            }
            if (made != asked) throw new InvalidOperationException($"Only {made} of {asked} sketch entities were created.");
            return (Feature)sketch;
        }

        static readonly List<string> pendingEquations = new List<string>();

        // Sketch-space extent of a segment, mm, for logs.
        static string Extent(SketchSegment seg)
        {
            var c = (Curve)seg.GetCurve();
            if (c == null) return "?";
            c.GetEndParams(out double t0, out double t1, out bool _, out bool _);
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            for (int k = 0; k <= 40; k++)
            {
                var v = (double[])c.Evaluate2(t0 + (t1 - t0) * k / 40, 0);
                x0 = Math.Min(x0, v[0]); x1 = Math.Max(x1, v[0]); y0 = Math.Min(y0, v[1]); y1 = Math.Max(y1, v[1]);
            }
            return $"x {x0 * Mm:F2}..{x1 * Mm:F2} y {y0 * Mm:F2}..{y1 * Mm:F2}";
        }

        static List<SketchSegment> Segments(Sketch sk) => ((object[])sk.GetSketchSegments() ?? new object[0]).Cast<SketchSegment>().ToList();

        // The newest dimension in the sketch with this value gets a name (and an equation).
        static void NameNewest(ModelDoc2 doc, Sketch sketch, string name, double valueMm, string eq, string sketchName)
        {
            Dimension found = null;
            var f = (Feature)sketch;
            for (var dd = f.GetFirstDisplayDimension() as DisplayDimension; dd != null; dd = f.GetNextDisplayDimension(dd) as DisplayDimension)
            {
                var d = dd.GetDimension2(0);
                if (Math.Abs(Math.Abs(d.SystemValue * Mm) - Math.Abs(valueMm)) < 1e-6 && d.Name.StartsWith("D")) found = d;
            }
            if (found == null) { Notes.Add($"no dimension for {name}"); return; }
            found.Name = name;
            if (eq != null) pendingEquations.Add($"\"{name}@{sketchName}\" = {eq}");
        }

        static string Relation(string r)
        {
            switch (r)
            {
                case "horizontal": return "sgHORIZONTAL2D";
                case "vertical": return "sgVERTICAL2D";
                case "horizontalPoints": return "sgHORIZONTALPOINTS2D";
                case "verticalPoints": return "sgVERTICALPOINTS2D";
                case "coincident": return "sgCOINCIDENT";
                case "merge": return "sgMERGEPOINTS";
                case "midpoint": return "sgATMIDDLE";
                case "symmetric": return "sgSYMMETRIC";
                case "tangent": return "sgTANGENT";
                case "equal": return "sgSAMELENGTH";
                case "collinear": return "sgCOLINEAR";
                case "perpendicular": return "sgPERPENDICULAR";
                case "parallel": return "sgPARALLEL";
                case "concentric": return "sgCONCENTRIC";
                case "coradial": return "sgCORADIAL";
                case "fix": return "sgFIXED";
                default: throw new ArgumentException($"Unknown relation '{r}'.");
            }
        }

        // Selects a ref: "id", "id.s", "id.e", "id.c", "id.N" (Nth spline point), "pointId", "origin",
        // "plane:Front Plane", "sketch:Other/id[.s|.e|.c|.N]".
        static void SelectRef(ModelDoc2 doc, string sketchName, Dictionary<string, SketchSegment> ids, Dictionary<string, SketchPoint> points, string r, bool append)
        {
            bool ok;
            if (r == "origin")
                ok = doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, append, 0, null, 0);
            else if (r.StartsWith("plane:"))
                ok = Find(doc, r.Substring(6)).Select2(append, 0);
            else if (r.StartsWith("near:") || r.StartsWith("spline:"))
            {
                bool splineOnly = r.StartsWith("spline:");
                r = r.Substring(r.IndexOf(':') + 1);
                // The segment of this sketch nearest a sketch-space point given in model mm ("near:x,y,z" after transform).
                var q = r.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) / Mm).ToArray();
                var sk = (Sketch)doc.SketchManager.ActiveSketch;
                var m = (MathTransform)sk.ModelToSketchTransform;
                var sp = (double[])((MathPoint)((MathPoint)mathUtil.CreatePoint(q)).MultiplyTransform(m)).ArrayData;
                SketchSegment best = null; double bestD = double.MaxValue;
                foreach (var sg in Segments(sk).Where(x => !x.ConstructionGeometry && (!splineOnly || x is SketchSpline)))
                {
                    var cp = (double[])((Curve)sg.GetCurve())?.GetClosestPointOn(sp[0], sp[1], 0);
                    if (cp == null) continue;
                    double d = Math.Sqrt((cp[0] - sp[0]) * (cp[0] - sp[0]) + (cp[1] - sp[1]) * (cp[1] - sp[1]));
                    if (d < bestD) { bestD = d; best = sg; }
                }
                if (best == null || bestD > 5e-4) throw new InvalidOperationException($"No sketch curve near {r} ({bestD * Mm:F3} mm).");
                ok = best.Select4(append, null);
            }
            else if (points.TryGetValue(r, out var pt))
                ok = pt.Select4(append, null);
            else
            {
                var table = ids;
                string key = r;
                if (r.StartsWith("sketch:"))
                {
                    var parts = r.Substring(7).Split(new[] { '/' }, 2);
                    key = parts[1];
                    if (!Entities.TryGetValue(parts[0], out table))
                    {
                        // A sketch from an earlier run: refer to its segments by SolidWorks name ("Spline1").
                        ok = doc.Extension.SelectByID2($"{key}@{parts[0]}", "EXTSKETCHSEGMENT", 0, 0, 0, append, 0, null, 0);
                        if (!ok) throw new InvalidOperationException($"Couldn't select {r}.");
                        return;
                    }
                }
                int dot = key.LastIndexOf('.');
                if (table != ids && table.TryGetValue(key, out var ext))
                    ok = doc.Extension.SelectByID2($"{ext.GetName()}@{r.Substring(7).Split('/')[0]}", "EXTSKETCHSEGMENT", 0, 0, 0, append, 0, null, 0);
                else if (table.TryGetValue(key, out var seg)) ok = seg.Select4(append, null);
                else if (dot > 0 && table.TryGetValue(key.Substring(0, dot), out seg))
                {
                    string part = key.Substring(dot + 1);
                    var p = PointOf(seg, part) ?? throw new ArgumentException($"'{r}': no such point.");
                    ok = p.Select4(append, null);
                }
                else throw new ArgumentException($"Unknown ref '{r}' in sketch {sketchName}.");
            }
            if (!ok) throw new InvalidOperationException($"Couldn't select {r}.");
        }

        static SketchPoint PointOf(SketchSegment seg, string part)
        {
            switch (part)
            {
                case "s": return seg is SketchLine l ? (SketchPoint)l.GetStartPoint2() : seg is SketchArc a ? (SketchPoint)a.GetStartPoint2() : seg is SketchSpline sp0 ? (SketchPoint)((object[])sp0.GetPoints2())[0] : null;
                case "e": return seg is SketchLine l2 ? (SketchPoint)l2.GetEndPoint2() : seg is SketchArc a2 ? (SketchPoint)a2.GetEndPoint2() : seg is SketchSpline sp1 ? (SketchPoint)((object[])sp1.GetPoints2()).Last() : null;
                case "c": return seg is SketchArc a3 ? (SketchPoint)a3.GetCenterPoint2() : null;
                default:
                    return seg is SketchSpline sp && int.TryParse(part, out int n) ? (SketchPoint)((object[])sp.GetPoints2()).ElementAtOrDefault(n) : null;
            }
        }

        static string Status(Sketch sk) => sk == null ? null : ((swConstrainedStatus_e)sk.GetConstrainedStatus()).ToString().Replace("sw", "");

        static void Globals(ModelDoc2 doc, JObject s)
        {
            var em = doc.GetEquationMgr();
            foreach (JArray v in s["vars"])
            {
                AddEquation(em, $"\"{(string)v[0]}\" = {(string)v[1]}");
            }
        }

        // Equations that tie this feature's dimensions to globals: plane offsets and extrude depths ("eq",
        // "startEq") and the sketch dimensions queued while the sketch was open.
        static void Link(ModelDoc2 doc, Feature f, JObject s)
        {
            var em = doc.GetEquationMgr();
            var eqs = new List<string>(pendingEquations);
            pendingEquations.Clear();
            var dims = new List<Dimension>();
            for (var dd = f.GetFirstDisplayDimension() as DisplayDimension; dd != null; dd = f.GetNextDisplayDimension(dd) as DisplayDimension)
                dims.Add(dd.GetDimension2(0));
            void Tie(string key, double? valueMm)
            {
                if (s[key] == null) return;
                var d = valueMm == null ? dims.FirstOrDefault() : dims.FirstOrDefault(x => Math.Abs(Math.Abs(x.SystemValue * Mm) - Math.Abs(valueMm.Value)) < 1e-6) ?? dims.FirstOrDefault();
                if (d == null) { Notes.Add($"no dimension to link {key}"); return; }
                if (s[key + "Name"] != null) d.Name = (string)s[key + "Name"];
                eqs.Add($"\"{d.Name}@{f.Name}\" = {(string)s[key]}");
            }
            string op = (string)s["op"];
            if (op == "plane") Tie("eq", (double?)s["offset"] is double o ? Math.Abs(o) : (double?)null);
            if (op == "extrude") { Tie("eq", (double?)s["depth"]); Tie("startEq", (double?)s["startOffset"]); }
            if (op == "fillet") Tie("eq", (double?)s["r"]);
            foreach (var eq in eqs) AddEquation(em, eq);
        }

        static void AddEquation(EquationMgr em, string eq)
        {
            int at = em.Add2(em.GetCount(), eq, true);
            if (at < 0) at = em.Add3(em.GetCount(), eq, true, (int)swInConfigurationOpts_e.swThisConfiguration, null);
            if (at < 0) Notes.Add($"equation failed ({em.Status}): {eq}");
        }

        // Anything not fully defined, anything with an error, and how many equations there are.
        static object Check(ModelDoc2 doc)
        {
            var under = new List<string>();
            var errors = new List<string>();
            for (var f = doc.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
            {
                foreach (var sub in Subs(f).Prepend(f))
                {
                    if (sub.GetTypeName2() == "ProfileFeature" && sub.GetSpecificFeature2() is Sketch sk)
                    {
                        string st = Status(sk);
                        if (st != "FullyConstrained") under.Add($"{sub.Name}: {st}");
                    }
                    int code = sub.GetErrorCode2(out bool warning);
                    if (code != 0) errors.Add($"{sub.Name}: {(swFeatureError_e)code}{(warning ? " (warning)" : "")}");
                }
            }
            var em = doc.GetEquationMgr();
            return new { check = true, notFullyDefined = under, errors, equations = em.GetCount() };
        }

        static IEnumerable<Feature> Subs(Feature f)
        {
            for (var sub = f.GetFirstSubFeature() as Feature; sub != null; sub = sub.GetNextSubFeature() as Feature)
                yield return sub;
        }

        static Feature Extrude(ModelDoc2 doc, JObject s)
        {
            var sel = (SelectionMgr)doc.SelectionManager;
            if (s["regions"] is JArray regions)
            {
                // Only some closed areas of the sketch, each picked by a point inside it (x, y tested in the sketch's
                // plane; used on planes parallel to the Front Plane).
                var sk = (Sketch)Find(doc, (string)s["sketch"]).GetSpecificFeature2();
                var regs = ((object[])sk.GetSketchRegions() ?? new object[0]).Cast<SketchRegion>().ToList();
                var outlines = regs.Select(Outline).ToList();
                bool first = true;
                foreach (var r in regions)
                {
                    var q = P(r);
                    int k = outlines.FindIndex(o => Inside(o, q[0], q[1]));
                    if (k < 0) throw new InvalidOperationException($"No sketch region at [{string.Join(", ", r)}]; regions: " +
                        string.Join("; ", outlines.Select(o => o.Count == 0 ? "empty" : $"x {o.Min(g => Math.Min(g[0], g[2])) * Mm:F1}..{o.Max(g => Math.Max(g[0], g[2])) * Mm:F1} y {o.Min(g => Math.Min(g[1], g[3])) * Mm:F1}..{o.Max(g => Math.Max(g[1], g[3])) * Mm:F1} ({o.Count})")));
                    var data = sel.CreateSelectData();
                    data.Mark = (int?)s["regionMark"] ?? 0;
                    if (!regs[k].Select2(!first, data)) throw new InvalidOperationException($"Couldn't select the region at [{string.Join(", ", r)}].");
                    first = false;
                }
            }
            else Find(doc, (string)s["sketch"]).Select2(false, 0);
            bool mid = (bool?)s["midplane"] ?? false, reverse = (bool?)s["reverse"] ?? false, cut = (bool?)s["cut"] ?? false;
            if (s["upTo"] != null)
            {
                // Up To Surface: a plane (or a face through a point).
                var data = sel.CreateSelectData();
                data.Mark = 1;
                bool ok = s["upTo"].Type == JTokenType.String ? Find(doc, (string)s["upTo"]).Select2(true, 1)
                    : ((Entity)(FaceAt(doc, P(s["upTo"])) ?? throw new InvalidOperationException($"No face at {s["upTo"]}."))).Select4(true, data);
                if (!ok) throw new InvalidOperationException($"Couldn't select {s["upTo"]} to extrude up to.");
            }
            int t1 = mid ? (int)swEndConditions_e.swEndCondMidPlane
                : s["upTo"] != null ? (int)swEndConditions_e.swEndCondUpToSurface
                : ((bool?)s["throughAll"] ?? false) ? (int)swEndConditions_e.swEndCondThroughAll
                : (int)swEndConditions_e.swEndCondBlind;
            bool both = (bool?)s["throughAllBoth"] ?? false;
            int t2 = both ? (int)swEndConditions_e.swEndCondThroughAll : 0;
            if (both) t1 = (int)swEndConditions_e.swEndCondThroughAll;
            double startOff = ((double?)s["startOffset"] ?? 0) / Mm;
            int t0 = startOff != 0 ? (int)swStartConditions_e.swStartOffset : (int)swStartConditions_e.swStartSketchPlane;
            bool flipStart = (bool?)s["flipStart"] ?? false;
            double d = ((double?)s["depth"] ?? 0) / Mm;
            double draft = ((double?)s["draft"] ?? 0) * Math.PI / 180;
            bool draftOut = (bool?)s["draftOutward"] ?? false;
            var fm = doc.FeatureManager;
            if (cut)
                return fm.FeatureCut4(!both, false, reverse, t1, t2, d, d, draft != 0, false, draftOut, false, draft, 0,
                    false, false, false, false, false, true, true, false, false, false,
                    t0, startOff, flipStart, false);
            return fm.FeatureExtrusion3(!both, false, reverse, t1, t2, d, d, draft != 0, false, draftOut, false, draft, 0,
                false, false, false, false, (bool?)s["merge"] ?? true, true, true,
                t0, startOff, flipStart);
        }

        static Feature Loft(ModelDoc2 doc, JObject s)
        {
            var sel = (SelectionMgr)doc.SelectionManager;
            bool first = true;
            // A profile is a sketch name or { "face": [x,y,z] }, a planar face through that point.
            foreach (var p in s["profiles"])
            {
                var data = sel.CreateSelectData();
                data.Mark = 1;
                // { "sketch": name, "pick": [x,y,z] }: the pick point sets where the loft starts on that profile.
                bool ok = p.Type == JTokenType.String ? Find(doc, (string)p).Select2(!first, 1)
                    : p["sketch"] != null ? doc.Extension.SelectByID2((string)p["sketch"], "SKETCH", P(p["pick"])[0], P(p["pick"])[1], P(p["pick"])[2], !first, 1, null, 0)
                    : ((Entity)(FaceAt(doc, P(p["face"])) ?? throw new InvalidOperationException($"No face at {p["face"]}."))).Select4(!first, data);
                if (!ok) throw new InvalidOperationException($"Couldn't select profile {p}.");
                first = false;
            }
            bool merge = (bool?)s["merge"] ?? true;
            int count = sel.GetSelectedObjectCount2(-1);
            Console.Error.WriteLine($"loft: {count} selected: " + string.Join(", ", Enumerable.Range(1, count).Select(k => $"{(swSelectType_e)sel.GetSelectedObjectType3(k, -1)} mark {sel.GetSelectedObjectMark(k)}")));
            return doc.FeatureManager.InsertProtrusionBlend2(false, (bool?)s["keepTangency"] ?? false, false, 1, 0, 0, 1, 1, true, true, false, 0, 0, 0, merge, true, true,
                (int)swGuideCurveInfluence_e.swGuideCurveInfluenceNextGuide);
        }

        // Fillet edges found by a point on (or within 0.05 mm of) each edge.
        static Feature Fillet(ModelDoc2 doc, JObject s)
        {
            var edges = new List<Edge>();
            var all = ((object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0])
                .Cast<Body2>().SelectMany(b => ((object[])b.GetEdges() ?? new object[0]).Cast<Edge>()).ToList();
            foreach (var p in s["edges"])
            {
                var q = P(p);
                var best = all.Select(e => (e, d: Distance(e, q))).OrderBy(x => x.d).First();
                if (best.d > ((double?)s["tol"] ?? 0.05) / Mm) throw new InvalidOperationException($"No edge at [{string.Join(", ", p)}] (nearest {best.d * Mm:F3} mm).");
                if (!edges.Contains(best.e)) edges.Add(best.e);
            }
            var sel = (SelectionMgr)doc.SelectionManager;
            doc.ClearSelection2(true);
            foreach (var e in edges)
            {
                var data = sel.CreateSelectData();
                data.Mark = 1;
                if (!((Entity)e).Select4(true, data)) throw new InvalidOperationException("Couldn't select a fillet edge.");
            }
            int options = (int)swFeatureFilletOptions_e.swFeatureFilletUniformRadius;
            if ((bool?)s["tangent"] ?? true) options |= (int)swFeatureFilletOptions_e.swFeatureFilletPropagate;
            return (Feature)doc.FeatureManager.FeatureFillet3(options, (double)s["r"] / Mm, 0, 0, (int)swFeatureFilletType_e.swFeatureFilletType_Simple, 0, 0,
                null, null, null, null, null, null, null);
        }

        // A region's boundary as straight pieces (x, y), for point-in-region tests.
        static List<double[]> Outline(SketchRegion region)
        {
            var segs = new List<double[]>();
            foreach (Edge e in (object[])region.GetEdges() ?? new object[0])
            {
                var c = (Curve)e.GetCurve();
                var cp = (double[])e.GetCurveParams2();
                var pts = (double[])c.GetTessPts(1e-6, 1e-5, cp.Take(3).ToArray(), cp.Skip(3).Take(3).ToArray()) ?? new double[0];
                for (int k = 0; k + 5 < pts.Length; k += 3) segs.Add(new[] { pts[k], pts[k + 1], pts[k + 3], pts[k + 4] });
            }
            return segs;
        }

        // Ray casting: an odd number of crossings means inside (piece order doesn't matter).
        static bool Inside(List<double[]> segs, double x, double y)
        {
            y += 1.234567e-7;   // off any vertex the ray could pass exactly through (e.g. curves crossing on the centreline)
            bool inside = false;
            foreach (var g in segs)
                if ((g[1] > y) != (g[3] > y) && x < g[0] + (y - g[1]) * (g[2] - g[0]) / (g[3] - g[1])) inside = !inside;
            return inside && segs.Count > 0;
        }

        static Face2 FaceAt(ModelDoc2 doc, double[] p)
        {
            foreach (Body2 body in (object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0])
                foreach (Face2 face in (object[])body.GetFaces() ?? new object[0])
                {
                    var q = (double[])face.GetClosestPointOn(p[0], p[1], p[2]);
                    if (q != null && Math.Sqrt((q[0] - p[0]) * (q[0] - p[0]) + (q[1] - p[1]) * (q[1] - p[1]) + (q[2] - p[2]) * (q[2] - p[2])) < 1e-5)
                        return face;
                }
            return null;
        }

        static double Distance(Edge e, double[] p)
        {
            var c = (Curve)e.GetCurve();
            var cp = (double[])e.GetCurveParams2();
            var pts = (double[])c.GetTessPts(1e-5, 1e-4, cp.Take(3).ToArray(), cp.Skip(3).Take(3).ToArray()) ?? new double[0];
            double best = double.MaxValue;
            for (int k = 0; k + 5 < pts.Length; k += 3)
            {
                // distance from p to segment pts[k]..pts[k+3]
                double ax = pts[k], ay = pts[k + 1], az = pts[k + 2], bx = pts[k + 3] - ax, by = pts[k + 4] - ay, bz = pts[k + 5] - az;
                double len2 = bx * bx + by * by + bz * bz;
                double t = len2 == 0 ? 0 : Math.Max(0, Math.Min(1, ((p[0] - ax) * bx + (p[1] - ay) * by + (p[2] - az) * bz) / len2));
                double dx = ax + t * bx - p[0], dy = ay + t * by - p[1], dz = az + t * bz - p[2];
                best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy + dz * dz));
            }
            return best;
        }
    }
}
