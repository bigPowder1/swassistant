using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // A named reference in the model ("Mast base", "Rod axis", "Rear axle"): a face, edge, vertex or reference
    // plane/axis/point, kept as a SolidWorks persistent reference so it survives rebuilds. Datums give measured
    // parameters (the distance between two of them) and fixed points (that must not move when a change is applied).
    public sealed class Datum
    {
        public string Key, Label, Kind;     // Kind: plane | axis | point | face | edge
        public string Ref;                  // persistent reference, base64
        public string Component, Feature, Description;
        public bool Fixed;
        public double[] Point;              // where it was picked, mm, in the open model's frame
        public double[] Anchor;             // distances (mm) to the model's three main planes when it was set (for Fixed)
    }

    // What the user has selected in SolidWorks, or a face picked in SwAssistant's 3D view.
    public sealed class Picked
    {
        public string Kind, Type, Ref, Component, Feature, Description;
        public double[] Point;
    }

    static class Datums
    {
        // Everything selected in the active document, in selection order.
        public static List<Picked> Selection(SldWorks app)
        {
            var doc = SwConnect.ActiveDoc(app);
            var sm = (SelectionMgr)doc.SelectionManager;
            var list = new List<Picked>();
            int n = sm.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= n; i++)
            {
                var obj = sm.GetSelectedObject6(i, -1);
                var type = (swSelectType_e)sm.GetSelectedObjectType3(i, -1);
                var comp = sm.GetSelectedObjectsComponent4(i, -1) as Component2;
                var pt = sm.GetSelectionPoint2(i, -1) as double[];
                var p = Describe(doc, obj, type, comp);
                if (p == null) continue;
                if (pt != null && pt.Length >= 3 && (pt[0] != 0 || pt[1] != 0 || pt[2] != 0)) p.Point = pt.Take(3).Select(v => Math.Round(v * 1000, 4)).ToArray();
                list.Add(p);
            }
            return list;
        }

        // A face from the 3D view (component instance, body name and face index as exported), selected in SolidWorks too.
        public static Picked Face(SldWorks app, string component, string body, int index, double[] point)
        {
            var doc = SwConnect.ActiveDoc(app);
            object[] bodies;
            Component2 comp = null;
            if (doc is AssemblyDoc asm)
            {
                comp = ((asm.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>().FirstOrDefault(c => c.Name2 == component)
                    ?? throw new InvalidOperationException($"No component {component}.");
                bodies = (comp.GetBodies3((int)swBodyType_e.swSolidBody, out object _) as object[]) ?? new object[0];
            }
            else
                bodies = ((doc as PartDoc)?.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[]) ?? new object[0];
            var b = bodies.Cast<Body2>().FirstOrDefault(x => x.Name == body) ?? throw new InvalidOperationException($"No body {body}.");
            var faces = (b.GetFaces() as object[]) ?? new object[0];
            if (index < 0 || index >= faces.Length) throw new InvalidOperationException("That face isn't in the model any more; refresh the 3D view.");
            var face = (Face2)faces[index];
            ((Entity)face).Select4(false, null);
            var p = Describe(doc, face, swSelectType_e.swSelFACES, comp);
            p.Point = point;
            return p;
        }

        static Picked Describe(ModelDoc2 doc, object obj, swSelectType_e type, Component2 comp)
        {
            var p = new Picked { Type = type.ToString().Replace("swSel", "").ToLowerInvariant(), Component = comp?.Name2 };
            switch (obj)
            {
                case Face2 f:
                    var s = f.GetSurface() as Surface;
                    p.Kind = s != null && s.IsPlane() ? "plane" : s != null && (s.IsCylinder() || s.IsCone()) ? "axis" : "face";
                    p.Feature = (f.GetFeature() as Feature)?.Name;
                    p.Description = $"{(s != null && s.IsPlane() ? "planar" : s != null && s.IsCylinder() ? "cylindrical" : s != null && s.IsCone() ? "conical" : "curved")} face of {p.Feature ?? "the model"}, {f.GetArea() * 1e6:0.#} mm²";
                    break;
                case Edge e:
                    var c = e.GetCurve() as Curve;
                    p.Kind = c != null && c.IsLine() ? "axis" : "edge";
                    p.Description = c != null && c.IsCircle() ? $"circular edge, Ø{2000 * ((double[])c.CircleParams)[6]:0.###} mm" : c != null && c.IsLine() ? "straight edge" : "edge";
                    break;
                case Vertex v:
                    p.Kind = "point";
                    p.Description = "vertex";
                    break;
                case Feature feat:
                    string t = feat.GetTypeName2();
                    p.Kind = t == "RefPlane" ? "plane" : t == "RefAxis" ? "axis" : t == "RefPoint" || t == "OriginProfileFeature" ? "point" : null;
                    if (p.Kind == null) return null;
                    p.Feature = feat.Name;
                    p.Description = $"reference {p.Kind} {feat.Name}";
                    break;
                case SketchPoint sp:
                    p.Kind = "point";
                    p.Description = "sketch point";
                    break;
                default:
                    return null;
            }
            var id = doc.Extension.GetPersistReference3(obj) as byte[];
            if (id == null) return null;
            p.Ref = Convert.ToBase64String(id);
            if (comp != null) p.Description += $" in {comp.Name2}";
            return p;
        }

        public static object Resolve(ModelDoc2 doc, Datum d)
        {
            if (d?.Ref == null) return null;
            var obj = doc.Extension.GetObjectByPersistReference3(Convert.FromBase64String(d.Ref), out int err);
            return err == (int)swPersistReferencedObjectStates_e.swPersistReferencedObject_Ok ? obj : null;
        }

        // Shortest distance between two datums, mm (0 where they touch or cross).
        public static double? Distance(ModelDoc2 doc, Datum a, Datum b)
        {
            var oa = Resolve(doc, a);
            var ob = Resolve(doc, b);
            if (oa == null || ob == null) return null;
            double d = doc.ClosestDistance(oa, ob, out object _, out object _);
            return d < 0 ? (double?)null : Math.Round(d * 1000, 4);
        }

        // Distances to the model's first three reference planes (Front, Top, Right): if any changes, the datum moved.
        public static double[] Anchor(ModelDoc2 doc, Datum d)
        {
            var o = Resolve(doc, d);
            if (o == null) return null;
            var planes = new List<Feature>();
            for (var f = doc.FirstFeature() as Feature; f != null && planes.Count < 3; f = f.GetNextFeature() as Feature)
                if (f.GetTypeName2() == "RefPlane") planes.Add(f);
            return planes.Select(pl => Math.Round(Closest(doc, o, pl) * 1000, 4)).ToArray();
        }

        // ClosestDistance takes a reference plane as its feature or as the plane itself, depending on the version.
        static double Closest(ModelDoc2 doc, object a, Feature plane)
        {
            double d = -1;
            try { d = doc.ClosestDistance(a, plane, out object _, out object _); } catch { }
            if (d < 0) try { d = doc.ClosestDistance(a, plane.GetSpecificFeature2(), out object _, out object _); } catch { }
            return d;
        }
    }
}
