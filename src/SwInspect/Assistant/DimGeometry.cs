using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // Where a dimension sits on the model, so the 3D view can draw it the way SolidWorks does: the measured
    // points, the dimension line through the dimension's text position, and extension lines between them.
    // Points are millimetres in the active document's space (the same space as the 3D view's meshes).
    static class DimGeometry
    {
        // row: a sheet row (dimension or global variable); key: a dimension id when there is no row.
        // previewDoc: the hidden preview copy standing in for a document (by component; null = top), if any.
        public static object ForRow(SldWorks app, ModelDoc2 doc, ModelScan scan, SheetRow row, string key, Func<string, ModelDoc2> previewDoc)
        {
            ScanDimension d = null;
            string via = null;
            if (row == null && scan.Equations.Any(e => e.Global && string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase)))
                row = new SheetRow { Key = key, Source = "global", Ref = key };
            if (row == null) d = scan.Find(key);
            else if (row.Source == "dimension") d = scan.Find(row.Ref);
            else if (row.Source == "global")
            {
                d = DrivenBy(scan, row.Ref, out bool direct);
                if (d != null && !direct) via = row.Ref;
            }
            if (d == null) return new { found = false };

            var model = previewDoc(d.Component) ?? (d.Component == null ? doc : SwConnect.ComponentDoc(doc, d.Component));
            var shape = Shape(model, d.Name);
            if (shape == null) return new { found = false };
            if (d.Component != null && doc is AssemblyDoc asm && asm.GetComponentByName(d.Component) is Component2 comp && comp.Transform2 is MathTransform t)
                shape.Move(p => Transform(app, p, t));
            return new
            {
                found = true,
                id = d.Id,
                via,                       // the global variable that sets it, when it isn't set to it directly
                shape.Kind,
                shape.Value,
                d.Unit,
                a = shape.A, b = shape.B, shape.Ext, shape.Path, text = shape.Text,
            };
        }

        // The dimension a global variable drives: one set to it directly ("D1@Sketch1" = "Name"), else the
        // largest one whose equation uses it.
        static ScanDimension DrivenBy(ModelScan scan, string global, out bool direct)
        {
            direct = false;
            string quoted = $"\"{global}\"";
            var uses = scan.Equations.Where(e => !e.Global && e.Name != null && e.Text.IndexOf(quoted, StringComparison.OrdinalIgnoreCase) > 0)
                .Select(e => (e, d: scan.Dimensions.FirstOrDefault(x => x.Component == null && string.Equals(x.Name, e.Name, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.d != null && !x.d.Suppressed).ToList();
            var exact = uses.FirstOrDefault(x => Regex.IsMatch(x.e.Text, $"=\\s*\"{Regex.Escape(global)}\"\\s*$", RegexOptions.IgnoreCase));
            if (exact.d != null) { direct = true; return exact.d; }
            return uses.OrderByDescending(x => Math.Abs(x.d.Value)).FirstOrDefault().d;
        }

        sealed class Drawn
        {
            public string Kind;            // linear | angular | radial | diameter
            public double Value;
            public double[] A, B, Text;    // dimension line ends; text position
            public List<double[][]> Ext = new List<double[][]>();
            public List<double[]> Path;    // the dimension line when it isn't straight (angular arcs, radial leaders)

            public void Move(Func<double[], double[]> f)
            {
                A = A == null ? null : f(A); B = B == null ? null : f(B); Text = Text == null ? null : f(Text);
                Ext = Ext.Select(e => e.Select(f).ToArray()).ToList();
                Path = Path?.Select(f).ToList();
            }
        }

        static Drawn Shape(ModelDoc2 model, string name)
        {
            DisplayDimension dd = null; Feature owner = null;
            // "D1@Sketch2": straight to the feature (walking the tree costs a few ms per call, per feature).
            int at = name.IndexOf('@');
            if (at > 0 && ((model as PartDoc)?.FeatureByName(name.Substring(at + 1)) ?? (model as AssemblyDoc)?.FeatureByName(name.Substring(at + 1))) is Feature named) dd = Find(named, name, ref owner);
            for (var f = dd == null ? (Feature)model.FirstFeature() : null; f != null && dd == null; f = (Feature)f.GetNextFeature())
            {
                dd = Find(f, name, ref owner);
                for (var sub = (Feature)f.GetFirstSubFeature(); sub != null && dd == null; sub = (Feature)sub.GetNextSubFeature())
                    dd = Find(sub, name, ref owner);
            }
            if (dd == null) return null;
            var dim = (Dimension)dd.GetDimension2(0);
            var refs = ((dim.ReferencePoints as object[]) ?? new object[0]).Cast<MathPoint>().Select(p => Mm((double[])p.ArrayData)).ToList();
            var text = ((dd.GetAnnotation() as Annotation)?.GetPosition() as double[]) is double[] tp ? Mm(tp) : null;
            if (refs.Count < 2) return null;
            text = text ?? refs[refs.Count - 1];
            var type = (swDimensionType_e)dd.Type2;
            bool angular = (swDimensionParamType_e)dim.GetType() == swDimensionParamType_e.swDimensionParamTypeDoubleAngular;
            var drawn = new Drawn { Value = Math.Round(dim.SystemValue * (angular ? 180 / Math.PI : 1000), 4), Text = text };

            if (type == swDimensionType_e.swRadialDimension || type == swDimensionType_e.swDiameterDimension)
            {
                // A leader from the text to the arc.
                drawn.Kind = type == swDimensionType_e.swRadialDimension ? "radial" : "diameter";
                drawn.A = text; drawn.B = refs[0];
                drawn.Path = new List<double[]> { text, refs[0] };
                return drawn;
            }
            if (angular && refs.Count >= 3)
            {
                // An arc about the vertex, from one leg to the other, at the text's distance.
                drawn.Kind = "angular";
                double[] v = refs[2], d0 = Unit(Sub(refs[0], v)), d1 = Unit(Sub(refs[1], v));
                double r = Math.Max(Len(Sub(text, v)), 0.35 * Math.Min(Len(Sub(refs[0], v)), Len(Sub(refs[1], v))));
                double sweep = Math.Acos(Math.Max(-1, Math.Min(1, Dot(d0, d1))));
                var perp = Unit(Sub(d1, Scale(d0, Dot(d0, d1))));
                drawn.Path = Enumerable.Range(0, 25).Select(i => { double a = sweep * i / 24; return Add(v, Add(Scale(d0, r * Math.Cos(a)), Scale(perp, r * Math.Sin(a)))); }).ToList();
                drawn.A = drawn.Path[0]; drawn.B = drawn.Path[24];
                if (Len(Sub(refs[0], v)) < r) drawn.Ext.Add(new[] { v, drawn.A });
                if (Len(Sub(refs[1], v)) < r) drawn.Ext.Add(new[] { v, drawn.B });
                return drawn;
            }

            // Linear: the measured direction is the sketch's x or y axis for horizontal and vertical
            // dimensions, else the line between the two points.
            drawn.Kind = "linear";
            double[] p0 = refs[0], p1 = refs[1], u = Unit(Sub(p1, p0));
            if ((type == swDimensionType_e.swHorLinearDimension || type == swDimensionType_e.swVertLinearDimension) && owner?.GetSpecificFeature2() is Sketch sk)
            {
                var r = (double[])((MathTransform)((MathTransform)sk.ModelToSketchTransform).Inverse()).ArrayData;
                var axis = type == swDimensionType_e.swHorLinearDimension ? new[] { r[0], r[1], r[2] } : new[] { r[3], r[4], r[5] };
                u = Unit(axis);
            }
            if (Len(u) < 1e-9) return null;
            // The dimension line runs along u through the text.
            drawn.A = Add(text, Scale(u, Dot(Sub(p0, text), u)));
            drawn.B = Add(text, Scale(u, Dot(Sub(p1, text), u)));
            drawn.Ext.Add(new[] { p0, drawn.A });
            drawn.Ext.Add(new[] { p1, drawn.B });
            return drawn;
        }

        static DisplayDimension Find(Feature f, string name, ref Feature owner)
        {
            for (var dd = (DisplayDimension)f.GetFirstDisplayDimension(); dd != null; dd = (DisplayDimension)f.GetNextDisplayDimension(dd))
                if (dd.GetDimension2(0) is Dimension dim && string.Equals(dim.Name + "@" + f.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    owner = f;
                    return dd;
                }
            return null;
        }

        static double[] Transform(SldWorks app, double[] mm, MathTransform t)
        {
            var math = (MathUtility)app.GetMathUtility();
            var p = (MathPoint)math.CreatePoint(mm.Select(v => v / 1000).ToArray());
            return Mm((double[])((MathPoint)p.MultiplyTransform(t)).ArrayData);
        }

        static double[] Mm(double[] p) => p.Take(3).Select(v => Math.Round(v * 1000, 4)).ToArray();
        static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        static double[] Scale(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        static double Len(double[] a) => Math.Sqrt(Dot(a, a));
        static double[] Unit(double[] a) { double l = Len(a); return l < 1e-12 ? new double[3] : Scale(a, 1 / l); }
    }
}
