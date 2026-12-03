using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Builds a drawing from a JSON recipe. Sheet positions ("at") are in inches from the sheet's lower-left corner;
    // model points are in model mm and are mapped into a view through its model-to-sheet transform.
    //
    // { "new": { "format": "C:\\...\\B.slddrt", "paper": "B", "scale": [1, 3], "sheet": "Sheet1", "units": "IPS" },
    //   "useActive": false, "steps": [
    //   { "op": "sheet", "name": "Sections", "scale": [1, 1] },
    //   { "op": "view", "name": "Planform", "model": "C:\\...\\Wing.SLDPRT", "orient": "*Front", "at": [6, 6], "scale": [1, 3] },
    //   { "op": "projected", "name": "Elevation", "parent": "Planform", "at": [6, 9] },
    //   { "op": "section", "name": "A-A", "parent": "Planform", "label": "A", "line": [[x,y,z],[x,y,z]], "at": [3, 4],
    //     "scale": [1, 1], "surfaceOnly": true, "flip": false, "angle": 90 },
    //   { "op": "sketch", "view": "A-A", "entities": [ { "id": "chord", "t": "centerline", "p": [[x,y,z],[x,y,z]] },
    //       { "id": "le", "t": "point", "p": [x,y,z] }, { "t": "circle", "c": [x,y,z], "r": 1.2, "construction": true },
    //       { "t": "spline", "p": [[x,y,z], ...] } ],
    //     "dims": [ { "e": ["chord"], "kind": "aligned|h|v|auto|radius|diameter|angle", "at": [x, y], "text": "<DIM> REF", "ref": true } ] },
    //   { "op": "note", "text": "NOTES:\n1. ...", "at": [x, y], "height": 0.12 },
    //   { "op": "table", "at": [x, y], "rows": [["STA", "X", ...], ...], "widths": [0.5, ...], "height": 0.09 },
    //   { "op": "props", "values": { "Description": "..." } },
    //   { "op": "png", "sheet": "Sheet1", "path": "C:\\...\\s1.png" },
    //   { "op": "probe", "view": "Planform", "p": [[x,y,z], ...] } ] }
    static class DrawingBuilder
    {
        const double In = 0.0254;

        static readonly Dictionary<string, object> Entities = new Dictionary<string, object>();
        static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>();
        static readonly Dictionary<string, DisplayDimension> Dims = new Dictionary<string, DisplayDimension>();
        static readonly List<string> Notes = new List<string>();
        static MathUtility mathUtil;

        public static object Run(SldWorks app, string recipePath)
        {
            var recipe = JObject.Parse(File.ReadAllText(recipePath));
            mathUtil = (MathUtility)app.GetMathUtility();
            var log = new List<object>();
            ModelDoc2 doc;
            if ((bool?)recipe["useActive"] ?? false)
                doc = (ModelDoc2)app.ActiveDoc as DrawingDoc != null ? (ModelDoc2)app.ActiveDoc : throw new InvalidOperationException("The active document is not a drawing.");
            else
                doc = New(app, (JObject)recipe["new"], log);
            var dd = (DrawingDoc)doc;
            Entities.Clear(); Aliases.Clear(); Dims.Clear();
            foreach (var a in (JObject)recipe["aliases"] ?? new JObject()) Aliases[a.Key] = (string)a.Value;
            bool askedDims = app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
            doc.SketchManager.AddToDB = true;
            int i = 0;
            try
            {
                foreach (JObject step in recipe["steps"])
                {
                    string op = (string)step["op"];
                    try
                    {
                        object result;
                        switch (op)
                        {
                            case "sheet": result = Sheet(dd, step); break;
                            case "view": result = View(dd, step); break;
                            case "projected": result = Projected(doc, dd, step); break;
                            case "section": result = Section(doc, dd, step); break;
                            case "sketch": result = Sketch(doc, dd, step); break;
                            case "note": result = Note(doc, dd, step); break;
                            case "table": result = Table(doc, dd, step); break;
                            case "props": result = Props(doc, step); break;
                            case "png": result = Png(doc, dd, step); break;
                            case "probe": result = Probe(dd, step); break;
                            case "titleblock": result = TitleBlock(dd); break;
                            case "modeldims": result = ModelDims(doc, dd, step); break;
                            case "move": result = Move(dd, step); break;
                            case "crop": result = Crop(doc, dd, step); break;
                            case "datum": result = Datum(doc, dd, step); break;
                            case "gtol": result = GtolFrame(doc, dd, step); break;
                            case "delete": result = DeleteView(doc, dd, step); break;
                            case "fit": result = Fit(dd, step); break;
                            case "annots": result = Annots(dd, step); break;
                            case "pref": result = Pref((ModelDoc2)dd, step); break;
                            default: throw new ArgumentException($"Unknown op '{op}'.");
                        }
                        log.Add(new { step = i, op, name = (string)step["name"], result, notes = Notes.Count > 0 ? Notes.ToArray() : null });
                    }
                    catch (Exception e)
                    {
                        log.Add(new { step = i, op, name = (string)step["name"], failed = e.Message, notes = Notes.Count > 0 ? Notes.ToArray() : null });
                        if (!((bool?)recipe["continueOnError"] ?? false)) break;
                    }
                    finally
                    {
                        Notes.Clear();
                        doc.ClearSelection2(true);
                    }
                    i++;
                }
            }
            finally
            {
                doc.SketchManager.AddToDB = false;
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, askedDims);
            }
            if (recipe["finish"] != null) dd.ActivateSheet((string)recipe["finish"]);
            doc.GraphicsRedraw2();
            return new { title = doc.GetTitle(), log };
        }

        static ModelDoc2 New(SldWorks app, JObject n, List<object> log)
        {
            string template = (string)n["template"] ?? app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
            var paper = Paper((string)n["paper"] ?? "B", out double w, out double h);
            var doc = (ModelDoc2)app.NewDocument(template, (int)paper, w, h) ?? (ModelDoc2)app.NewDocument(template, (int)paper, 0, 0)
                ?? (ModelDoc2)app.NewDocument(template, 0, 0, 0)
                ?? (ModelDoc2)app.NewDrawing2((int)swDwgTemplates_e.swDwgTemplateCustom, (string)n["format"], (int)paper, w, h)
                ?? throw new InvalidOperationException("SolidWorks couldn't create a drawing from " + template);
            var dd = (DrawingDoc)doc;
            var scale = (JArray)n["scale"] ?? new JArray(1, 1);
            string sheetName = (string)n["sheet"] ?? "Sheet1";
            var sheet = (Sheet)dd.GetCurrentSheet();
            bool ok = dd.SetupSheet5(sheet.GetName(), (int)paper, (int)swDwgTemplates_e.swDwgTemplateCustom, (double)scale[0], (double)scale[1],
                false, (string)n["format"], w, h, "Default", true);
            sheet = (Sheet)dd.GetCurrentSheet();
            sheet.SetName(sheetName);
            if ((string)n["units"] == "IPS")
                doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swUnitSystem, 0, (int)swUnitSystem_e.swUnitSystem_IPS);
            if (n["precision"] != null)
                doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingLinearDimPrecision, 0, (int)n["precision"]);
            doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingLeadingZero, 0, (int)swDetailingLeadingZero_e.swLeadingZero_DoNotShow);
            if (n["textStyle"] != null)
                doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingDimensionTextAndLeaderStyle, 0, (int)n["textStyle"]);
            if (n["anglePrecision"] != null)
                doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingAngularDimPrecision, 0, (int)n["anglePrecision"]);
            log.Add(new { created = doc.GetTitle(), template, setup = ok, sheet = sheet.GetName(), format = sheet.GetTemplateName() });
            return doc;
        }

        static swDwgPaperSizes_e Paper(string name, out double w, out double h)
        {
            switch (name)
            {
                case "A": w = 11 * In; h = 8.5 * In; return swDwgPaperSizes_e.swDwgPaperAsize;
                case "C": w = 22 * In; h = 17 * In; return swDwgPaperSizes_e.swDwgPaperCsize;
                default: w = 17 * In; h = 11 * In; return swDwgPaperSizes_e.swDwgPaperBsize;
            }
        }

        static object Sheet(DrawingDoc dd, JObject s)
        {
            var cur = (Sheet)dd.GetCurrentSheet();
            var props = (double[])cur.GetProperties2();
            string format = cur.GetTemplateName();
            var scale = (JArray)s["scale"] ?? new JArray(1, 1);
            bool ok = dd.NewSheet4((string)s["name"], (int)props[0], (int)swDwgTemplates_e.swDwgTemplateCustom, (double)scale[0], (double)scale[1],
                false, format, props[5], props[6], "Default", 0, 0, 0, 0, 0, 0);
            if (!ok) throw new InvalidOperationException("NewSheet4 failed.");
            dd.ActivateSheet((string)s["name"]);
            return new { sheet = ((Sheet)dd.GetCurrentSheet()).GetName(), format };
        }

        static double[] At(JToken at) => new[] { (double)at[0] * In, (double)at[1] * In };

        // A sheet position: [x, y] in sheet inches, or [x, y, z] in model mm seen in view v; "off" adds sheet inches.
        static double[] Place(View v, JToken at, JToken off)
        {
            var p = at.Count() == 3 ? ToSheet(v, at) : At(at);
            if (off != null) { p[0] += (double)off[0] * In; p[1] += (double)off[1] * In; }
            return p;
        }

        static View FindView(DrawingDoc dd, string name)
        {
            if (Aliases.TryGetValue(name, out var real)) name = real;
            foreach (object so in (object[])dd.GetViews())
                foreach (View v in (object[])so)
                    if (v.GetName2() == name) return v;
            throw new ArgumentException($"No view named '{name}'.");
        }

        static void Style(View v, JObject s)
        {
            var scale = (JArray)s["scale"];
            if (scale != null) { v.UseSheetScale = 0; v.ScaleRatio = new[] { (double)scale[0], (double)scale[1] }; }
            if (s["angle"] != null) v.Angle = (double)s["angle"] * Math.PI / 180;
            string mode = (string)s["display"] ?? "hidden";
            v.SetDisplayMode3(false, (int)(mode == "shaded" ? swDisplayMode_e.swSHADED_EDGES : mode == "wire" ? swDisplayMode_e.swWIREFRAME : swDisplayMode_e.swHIDDEN), false, true);
            v.SetDisplayTangentEdges2((int)((bool?)s["tangent"] ?? false ? swDisplayTangentEdges_e.swTangentEdgesVisibleAndFonted : swDisplayTangentEdges_e.swTangentEdgesHidden));
            if (s["at"] != null) v.Position = At(s["at"]);
        }

        static object Describe(View v)
        {
            var o = (double[])v.GetOutline();
            return new
            {
                name = v.GetName2(),
                scale = (double[])v.ScaleRatio,
                position = ((double[])v.Position).Select(x => Math.Round(x / In, 3)).ToArray(),
                outlineIn = o.Select(x => Math.Round(x / In, 3)).ToArray(),
                angle = Math.Round(v.Angle * 180 / Math.PI, 2),
            };
        }

        static object View(DrawingDoc dd, JObject s)
        {
            var at = At(s["at"]);
            var v = dd.CreateDrawViewFromModelView3((string)s["model"], (string)s["orient"], at[0], at[1], 0)
                ?? throw new InvalidOperationException("SolidWorks couldn't create the view.");
            Name(v, s);
            Style(v, s);
            return Describe(v);
        }

        static void Name(View v, JObject s)
        {
            string want = (string)s["name"];
            if (want == null) return;
            v.SetName2(want);
            if (v.GetName2() != want) Aliases[want] = v.GetName2();
        }

        static object Projected(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var parent = FindView(dd, (string)s["parent"]);
            doc.ClearSelection2(true);
            doc.Extension.SelectByID2(parent.GetName2(), "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            var at = At(s["at"]);
            var v = dd.CreateUnfoldedViewAt3(at[0], at[1], 0, false) ?? throw new InvalidOperationException("SolidWorks couldn't project the view.");
            Name(v, s);
            Style(v, s);
            return Describe(v);
        }

        // Model mm -> sheet m, through the view's transform.
        static double[] ToSheet(View v, JToken p)
        {
            var mp = (MathPoint)mathUtil.CreatePoint(new[] { (double)p[0] / 1000, (double)p[1] / 1000, (double)p[2] / 1000 });
            var r = (double[])((MathPoint)mp.MultiplyTransform((MathTransform)v.ModelToViewTransform)).ArrayData;
            return new[] { r[0], r[1] };
        }

        // Sheet m -> the active view's sketch space.
        static double[] ToSketch(View v, double[] sheet)
        {
            var sk = (Sketch)v.GetSketch();
            var mp = (MathPoint)mathUtil.CreatePoint(new[] { sheet[0], sheet[1], 0.0 });
            var r = (double[])((MathPoint)mp.MultiplyTransform((MathTransform)sk.ModelToSketchTransform)).ArrayData;
            return new[] { r[0], r[1] };
        }

        static double[] Pt(View v, JToken p) => p.Count() == 2 ? ToSketch(v, At(p)) : ToSketch(v, ToSheet(v, p));

        static object Section(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var parent = FindView(dd, (string)s["parent"]);
            dd.ActivateView(parent.GetName2());
            var a = Pt(parent, s["line"][0]); var b = Pt(parent, s["line"][1]);
            var line = doc.SketchManager.CreateLine(a[0], a[1], 0, b[0], b[1], 0) ?? throw new InvalidOperationException("Couldn't sketch the section line.");
            doc.ClearSelection2(true);
            line.Select4(false, null);
            int opts = 0;
            if ((bool?)s["surfaceOnly"] ?? true) opts |= (int)swCreateSectionViewAtOptions_e.swCreateSectionView_DisplaySurfaceCut;
            if ((bool?)s["flip"] ?? false) opts |= (int)swCreateSectionViewAtOptions_e.swCreateSectionView_ChangeDirection;
            if ((bool?)s["notAligned"] ?? true) opts |= (int)swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned;
            var at = At(s["at"]);
            var v = dd.CreateSectionViewAt5(at[0], at[1], 0, (string)s["label"], opts, null, 0) ?? throw new InvalidOperationException("SolidWorks couldn't create the section view.");
            Name(v, s);
            Style(v, s);
            return Describe(v);
        }

        static object Sketch(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            dd.ActivateView(v.GetName2());
            var sm = doc.SketchManager;
            var made = new List<string>();
            foreach (JObject e in (JArray)s["entities"] ?? new JArray())
            {
                string t = (string)e["t"];
                object ent;
                switch (t)
                {
                    case "point": { var p = Pt(v, e["p"]); ent = sm.CreatePoint(p[0], p[1], 0); break; }
                    case "line":
                    case "centerline":
                        {
                            var a = Pt(v, e["p"][0]); var b = Pt(v, e["p"][1]);
                            ent = t == "line" ? sm.CreateLine(a[0], a[1], 0, b[0], b[1], 0) : sm.CreateCenterLine(a[0], a[1], 0, b[0], b[1], 0);
                            break;
                        }
                    case "circle":
                        {
                            var c = Pt(v, e["c"]);
                            // r is in model mm; on the sheet it shrinks by the view scale.
                            ent = sm.CreateCircleByRadius(c[0], c[1], 0, (double)e["r"] / 1000 * v.ScaleDecimal);
                            break;
                        }
                    case "arc":
                        {
                            var c = Pt(v, e["c"]); var a = Pt(v, e["s"]); var b = Pt(v, e["e"]);
                            ent = sm.CreateArc(c[0], c[1], 0, a[0], a[1], 0, b[0], b[1], 0, (short)((int?)e["dir"] ?? 1));
                            break;
                        }
                    case "spline":
                        {
                            var pts = new List<double>();
                            foreach (var p in e["p"]) { var q = Pt(v, p); pts.Add(q[0]); pts.Add(q[1]); pts.Add(0); }
                            ent = sm.CreateSpline2(pts.ToArray(), false);
                            break;
                        }
                    default: throw new ArgumentException($"Unknown sketch entity '{t}'.");
                }
                if (ent == null) { Notes.Add($"{t} {(string)e["id"]} was not created"); continue; }
                if (ent is SketchSegment seg && ((bool?)e["construction"] ?? false)) seg.ConstructionGeometry = true;
                if (e["id"] != null) { Entities[(string)e["id"]] = ent; made.Add((string)e["id"]); }
            }
            // Pin everything so dimensions report geometry instead of moving it.
            if ((bool?)s["fix"] ?? true)
                foreach (string id in made)
                {
                    doc.ClearSelection2(true);
                    if (Select(id, false)) doc.SketchAddConstraints("sgFIXED");
                }
            var dims = new List<object>();
            foreach (JObject d in (JArray)s["dims"] ?? new JArray())
            {
                doc.ClearSelection2(true);
                bool first = true;
                foreach (string r in d["e"]) { if (!Select(r, !first)) Notes.Add($"couldn't select {r}"); first = false; }
                var at = Place(v, d["at"], d["off"]);
                string kind = (string)d["kind"] ?? "auto";
                var dim = (DisplayDimension)(kind == "h" ? doc.AddHorizontalDimension2(at[0], at[1], 0)
                    : kind == "v" ? doc.AddVerticalDimension2(at[0], at[1], 0)
                    : kind == "diameter" ? doc.AddDiameterDimension2(at[0], at[1], 0)
                    : kind == "radius" ? doc.AddRadialDimension2(at[0], at[1], 0)
                    : doc.AddDimension2(at[0], at[1], 0));
                if (dim == null) { Notes.Add($"dimension {string.Join(",", d["e"])} failed"); continue; }
                if (d["prefix"] != null) dim.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix, (string)d["prefix"]);
                if (d["text"] != null) dim.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, (string)d["text"]);
                if (d["below"] != null) dim.SetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow, (string)d["below"]);
                if (d["precision"] != null) dim.SetPrecision3((int)d["precision"], -1, -1, -1);
                if ((bool?)d["paren"] ?? false) dim.ShowParenthesis = true;
                if (d["id"] != null) Dims[(string)d["id"]] = dim;
                var dm = (Dimension)dim.GetDimension2(0);
                dims.Add(new { e = d["e"].ToObject<string[]>(), value = Math.Round(dm.SystemValue / In, 4), angle = dm.GetType() == (int)swDimensionParamType_e.swDimensionParamTypeDoubleAngular });
            }
            doc.ClearSelection2(true);
            return new { view = v.GetName2(), entities = made.Count, dims };
        }

        static bool Select(string id, bool append)
        {
            string key = id, part = null;
            int dot = id.LastIndexOf('.');
            if (dot > 0 && !Entities.ContainsKey(id)) { key = id.Substring(0, dot); part = id.Substring(dot + 1); }
            if (!Entities.TryGetValue(key, out var ent)) return false;
            if (ent is SketchPoint sp) return sp.Select4(append, null);
            var seg = (SketchSegment)ent;
            if (part == null) return seg.Select4(append, null);
            SketchPoint p = null;
            if (seg is SketchLine l) p = (SketchPoint)(part == "s" ? l.GetStartPoint2() : l.GetEndPoint2());
            else if (seg is SketchArc a) p = (SketchPoint)(part == "c" ? a.GetCenterPoint2() : part == "s" ? a.GetStartPoint2() : a.GetEndPoint2());
            return p != null && p.Select4(append, null);
        }

        static object Note(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            View nv = s["view"] != null ? FindView(dd, (string)s["view"]) : null;
            if (nv != null) dd.ActivateView(nv.GetName2());
            else dd.ActivateSheet(((Sheet)dd.GetCurrentSheet()).GetName());
            doc.ClearSelection2(true);
            if (s["attach"] != null && !Select((string)s["attach"], false)) Notes.Add($"couldn't select {(string)s["attach"]}");
            var note = (Note)doc.InsertNote((string)s["text"]) ?? throw new InvalidOperationException("InsertNote failed.");
            var ann = (Annotation)note.GetAnnotation();
            if (s["height"] != null)
            {
                var tf = (TextFormat)ann.GetTextFormat(0);
                tf.CharHeight = (double)s["height"] * In;
                ann.SetTextFormat(0, false, tf);
            }
            var at = Place(nv, s["at"], s["off"]);
            ann.SetPosition2(at[0], at[1], 0);
            if (s["attach"] == null) ann.SetLeader3((int)swLeaderStyle_e.swNO_LEADER, 0, true, false, false, false);
            return new { text = note.GetText() };
        }

        static object Table(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var rows = (JArray)s["rows"];
            int nr = rows.Count, nc = rows.Max(r => r.Count());
            var at = At(s["at"]);
            dd.ActivateSheet(((Sheet)dd.GetCurrentSheet()).GetName());
            var t = (TableAnnotation)doc.Extension.InsertGeneralTableAnnotation(false, at[0], at[1],
                (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopLeft, "", nr, nc) ?? throw new InvalidOperationException("Couldn't insert the table.");
            if (s["height"] != null)
            {
                var tf = (TextFormat)t.GetTextFormat();
                tf.CharHeight = (double)s["height"] * In;
                t.SetTextFormat(false, tf);
            }
            for (int r = 0; r < nr; r++)
                for (int c = 0; c < rows[r].Count(); c++)
                    t.Text[r, c] = (string)rows[r][c];
            var widths = (JArray)s["widths"];
            if (widths != null)
                for (int c = 0; c < widths.Count && c < nc; c++)
                    t.SetColumnWidth(c, (double)widths[c] * In, 0);
            if (s["rowHeight"] != null)
                for (int r = 0; r < nr; r++) t.SetRowHeight(r, (double)s["rowHeight"] * In, 0);
            if (s["merge"] != null)
                foreach (var m in s["merge"]) t.MergeCells((int)m[0], (int)m[1], (int)m[2], (int)m[3]);
            ((Annotation)t.GetAnnotation()).SetPosition2(at[0], at[1], 0);
            return new { rows = nr, cols = nc };
        }

        static object Props(ModelDoc2 doc, JObject s)
        {
            var cpm = doc.Extension.CustomPropertyManager[""];
            foreach (var p in ((JObject)s["values"]).Properties())
                cpm.Add3(p.Name, (int)swCustomInfoType_e.swCustomInfoText, (string)p.Value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            return new { count = ((JObject)s["values"]).Count };
        }

        static object Png(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            if (s["sheet"] != null) dd.ActivateSheet((string)s["sheet"]);
            doc.ViewZoomtofit2();
            doc.GraphicsRedraw2();
            int e = 0, w = 0;
            bool ok = doc.Extension.SaveAs((string)s["path"], (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, ref e, ref w);
            return new { ok, e, w };
        }

        // Where model points land on the sheet (inches) in a view, for laying out dimensions.
        static object Probe(DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            return new
            {
                view = Describe(v),
                points = ((JArray)s["p"] ?? new JArray()).Select(p => ToSheet(v, p).Select(x => Math.Round(x / In, 4)).ToArray()).ToList(),
                sketchOfSheet = s["sheet"] == null ? null : ToSketch(v, At(s["sheet"])),
            };
        }

        static object Move(DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            Style(v, s);
            return Describe(v);
        }

        // Crops a view to a rectangle given by two opposite corners (model mm or sheet inches).
        static object Crop(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            dd.ActivateView(v.GetName2());
            var a = Pt(v, s["box"][0]); var b = Pt(v, s["box"][1]);
            var segs = (object[])doc.SketchManager.CreateCornerRectangle(a[0], a[1], 0, b[0], b[1], 0) ?? throw new InvalidOperationException("Couldn't sketch the crop rectangle.");
            doc.ClearSelection2(true);
            foreach (SketchSegment g in segs) g.Select4(true, null);
            int ok = v.Crop();
            if (s["at"] != null) v.Position = At(s["at"]);
            return new { ok, view = Describe(v) };
        }

        // A datum feature symbol on a sketch line drawn over the datum face's edge-on line in a view.
        static object Datum(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            dd.ActivateView(v.GetName2());
            doc.ClearSelection2(true);
            if (s["dim"] != null)
            {
                dd.ActivateSheet(((Sheet)dd.GetCurrentSheet()).GetName());
                doc.ClearSelection2(true);
                var dm = (Dimension)Dims[(string)s["dim"]].GetDimension2(0);
                if (!doc.Extension.SelectByID2(dm.GetNameForSelection(), "DIMENSION", 0, 0, 0, false, 0, null, 0))
                    Notes.Add("couldn't select " + dm.GetNameForSelection());
            }
            else
            {
                var a = Pt(v, s["line"][0]); var b = Pt(v, s["line"][1]);
                var line = doc.SketchManager.CreateLine(a[0], a[1], 0, b[0], b[1], 0) ?? throw new InvalidOperationException("Couldn't sketch the datum line.");
                line.Select4(false, null);
                doc.SketchAddConstraints("sgFIXED");
                doc.ClearSelection2(true);
                line.Select4(false, null);
            }
            var tag = (DatumTag)doc.InsertDatumTag2() ?? throw new InvalidOperationException("InsertDatumTag2 failed.");
            tag.SetLabel((string)s["label"]);
            var ann = (Annotation)tag.GetAnnotation();
            if (s["at"] != null) { var at = Place(v, s["at"], s["off"]); ann.SetPosition2(at[0], at[1], 0); }
            return new { label = tag.GetLabel() };
        }

        // A feature control frame, e.g. { "symbol": "SURFPROF", "tol": ".010", "datums": ["A", "B", "C"], "at": [x, y],
        // "attach": [[x,y,z],[x,y,z]] (an optional sketch line in "view" for its leader) }.
        static object GtolFrame(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            if (s["view"] != null) dd.ActivateView((string)s["view"]); else dd.ActivateSheet(((Sheet)dd.GetCurrentSheet()).GetName());
            doc.ClearSelection2(true);
            if (s["attach"] != null)
            {
                var v = FindView(dd, (string)s["view"]);
                var a = Pt(v, s["attach"][0]); var b = Pt(v, s["attach"][1]);
                var line = doc.SketchManager.CreateLine(a[0], a[1], 0, b[0], b[1], 0);
                line.Select4(false, null); doc.SketchAddConstraints("sgFIXED");
                doc.ClearSelection2(true); line.Select4(false, null);
            }
            var g = (Gtol)doc.InsertGtol() ?? throw new InvalidOperationException("InsertGtol failed.");
            var sym = (swGtolGeomCharSymbol_e)Enum.Parse(typeof(swGtolGeomCharSymbol_e), "swGcs" + (string)s["symbol"]);
            var d = ((JArray)s["datums"] ?? new JArray()).Select(x => (string)x).Concat(new[] { "", "", "" }).ToArray();
            g.SetFrameSymbols(1, (short)sym, false, (short)swGtolMatCondition_e.swMcNONE, false, (short)swGtolMatCondition_e.swMcNONE,
                (short)swGtolMatCondition_e.swMcNONE, (short)swGtolMatCondition_e.swMcNONE, (short)swGtolMatCondition_e.swMcNONE);
            g.SetFrameValues(1, (string)s["tol"], "", d[0], d[1], d[2]);
            if (s["below"] != null) g.SetText(1, (string)s["below"]);
            var ann = (Annotation)g.GetAnnotation();
            var at = At(s["at"]); ann.SetPosition2(at[0], at[1], 0);
            if (s["attach"] == null) ann.SetLeader3((int)swLeaderStyle_e.swNO_LEADER, 0, true, false, false, false);
            return new { ok = true };
        }

        // Moves a view so model point p lands at sheet point "to" (inches).
        static object Fit(DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            var now = ToSheet(v, s["p"]); var to = At(s["to"]);
            var pos = (double[])v.Position;
            v.Position = new[] { pos[0] + to[0] - now[0], pos[1] + to[1] - now[1] };
            var labels = new List<string>();
            if (s["label"] != null)
            {
                // The view's own label (e.g. "SECTION A-A / SCALE 1 : 1") stays where the unrotated view put it.
                var lp = At(s["label"]);
                foreach (object o in (object[])v.GetAnnotations() ?? new object[0])
                {
                    var ann = (Annotation)o;
                    if (ann.GetType() != (int)swAnnotationType_e.swNote) continue;
                    var text = ((Note)ann.GetSpecificAnnotation()).GetText() ?? "";
                    // View labels read back as blank (their text is linked to the view).
                    if (!string.IsNullOrWhiteSpace(text) && !text.Contains("SECTION") && !text.Contains("SCALE")) continue;
                    ann.SetPosition2(lp[0], lp[1], 0);
                    labels.Add(text);
                }
            }
            return new { view = Describe(v), labels };
        }

        static object Annots(DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            var list = new List<object>();
            foreach (object o in (object[])v.GetAnnotations() ?? new object[0])
            {
                var a = (Annotation)o;
                list.Add(new { type = ((swAnnotationType_e)a.GetType()).ToString(), name = a.GetName(), pos = ((double[])a.GetPosition())?.Take(2).Select(x => Math.Round(x / In, 2)).ToArray(),
                    text = a.GetType() == (int)swAnnotationType_e.swNote ? ((Note)a.GetSpecificAnnotation()).GetText() : null });
            }
            for (var n = (Note)v.GetFirstNote(); n != null; n = (Note)n.GetNext())
                list.Add(new { type = "firstNote", text = n.GetText(), name = n.GetName() });
            return list;
        }

        static object Pref(ModelDoc2 doc, JObject s)
        {
            if (s["int"] != null)
                doc.Extension.SetUserPreferenceInteger((int)Enum.Parse(typeof(swUserPreferenceIntegerValue_e), (string)s["int"]), 0, (int)s["value"]);
            if (s["toggle"] != null)
                doc.Extension.SetUserPreferenceToggle((int)Enum.Parse(typeof(swUserPreferenceToggle_e), (string)s["toggle"]), 0, (bool)s["value"]);
            doc.GraphicsRedraw2();
            return new { ok = true };
        }

        static object DeleteView(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            doc.ClearSelection2(true);
            bool sel = doc.Extension.SelectByID2((string)s["view"], "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            bool ok = sel && doc.Extension.DeleteSelection2((int)swDeleteSelectionOptions_e.swDelete_Absorbed);
            return new { ok };
        }

        // The sheet format's notes, with their property links, so a recipe can fill the title block.
        static object TitleBlock(DrawingDoc dd)
        {
            var list = new List<object>();
            var sheetView = (View)dd.GetFirstView();
            foreach (Note n in (object[])sheetView.GetNotes() ?? new object[0])
            {
                var ann = (Annotation)n.GetAnnotation();
                var pos = (double[])ann.GetPosition();
                list.Add(new { text = n.GetText(), raw = n.PropertyLinkedText, at = pos?.Take(2).Select(x => Math.Round(x / In, 2)).ToArray() });
            }
            return list;
        }

        // Model dimensions of named features shown in a view (InsertModelAnnotations for the selected features).
        static object ModelDims(ModelDoc2 doc, DrawingDoc dd, JObject s)
        {
            var v = FindView(dd, (string)s["view"]);
            doc.ClearSelection2(true);
            doc.Extension.SelectByID2(v.GetName2(), "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            var anns = (object[])dd.InsertModelAnnotations3((int)swImportModelItemsSource_e.swImportModelItemsFromEntireModel,
                (int)swInsertAnnotation_e.swInsertDimensionsMarkedForDrawing, false, false, false, false);
            return new { count = anns?.Length ?? 0 };
        }
    }
}
