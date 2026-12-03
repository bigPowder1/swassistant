using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Every segment, point, relation and dimension of a sketch, with coordinates in the sketch,
    // in the part, and (for a component) in the assembly. Millimetres.
    static class SketchGeometry
    {
        public static object Run(SldWorks app, ModelDoc2 doc, string componentName, string sketchName)
        {
            var model = doc;
            double[] compT = null;
            if (componentName != "-")
            {
                var comp = (doc as AssemblyDoc)?.GetComponentByName(componentName) as Component2
                    ?? throw new ArgumentException($"No component named '{componentName}'.");
                model = SwConnect.ComponentDoc(doc, componentName);
                compT = (double[])comp.Transform2.ArrayData;
            }
            var feat = Find(model, sketchName) ?? throw new ArgumentException($"No sketch named '{sketchName}'.");
            var sketch = feat.GetSpecificFeature2() as Sketch ?? throw new ArgumentException($"'{sketchName}' is not a sketch.");

            var math = (MathUtility)app.GetMathUtility();
            var toModel = ((MathTransform)sketch.ModelToSketchTransform).Inverse() as MathTransform;
            double[] Part(double x, double y, double z)
            {
                var p = (MathPoint)math.CreatePoint(new[] { x, y, z });
                return (double[])((MathPoint)p.MultiplyTransform(toModel)).ArrayData;
            }
            double[] Assy(double[] p) => compT == null ? p : new[]
            {
                (p[0] * compT[0] + p[1] * compT[3] + p[2] * compT[6]) * compT[12] + compT[9],
                (p[0] * compT[1] + p[1] * compT[4] + p[2] * compT[7]) * compT[12] + compT[10],
                (p[0] * compT[2] + p[1] * compT[5] + p[2] * compT[8]) * compT[12] + compT[11],
            };
            object Pt(SketchPoint sp)
            {
                var part = Part(sp.X, sp.Y, sp.Z);
                return new { sketch = Mm(sp.X, sp.Y), part = Mm(part), assy = Mm(Assy(part)) };
            }

            var segments = ((sketch.GetSketchSegments() as object[]) ?? new object[0]).Cast<SketchSegment>().Select(s =>
            {
                var type = (swSketchSegments_e)s.GetType();
                object geo = null;
                switch (s)
                {
                    case SketchLine l:
                        geo = new { start = Pt((SketchPoint)l.GetStartPoint2()), end = Pt((SketchPoint)l.GetEndPoint2()) };
                        break;
                    case SketchArc a:
                        geo = new
                        {
                            start = Pt((SketchPoint)a.GetStartPoint2()),
                            end = Pt((SketchPoint)a.GetEndPoint2()),
                            centre = Pt((SketchPoint)a.GetCenterPoint2()),
                            radius = Math.Round(a.GetRadius() * 1000, 4),
                            direction = a.GetRotationDir(),
                        };
                        break;
                }
                return new { name = s.GetName(), type = type.ToString().Replace("swSketch", ""), construction = s.ConstructionGeometry, geo };
            }).ToList();

            var points = ((sketch.GetSketchPoints2() as object[]) ?? new object[0]).Cast<SketchPoint>().Select(Pt).ToList();

            var relations = ((sketch.RelationManager.GetRelations((int)swSketchRelationFilterType_e.swAll) as object[]) ?? new object[0])
                .Cast<SketchRelation>()
                .Select(r => new
                {
                    type = ((swConstraintType_e)r.GetRelationType()).ToString().Replace("swConstraintType_", ""),
                    entities = ((r.GetEntities() as object[]) ?? new object[0]).Select(Label).ToList(),
                    external = ((r.GetDefinitionEntities2() as object[]) ?? new object[0]).Any(e => e is Edge || e is Face2 || e is Vertex),
                    dimension = ((r.GetDisplayDimension() as DisplayDimension)?.GetDimension2(0) as Dimension)?.Name,
                }).ToList();

            var dims = new List<object>();
            for (var dd = (DisplayDimension)feat.GetFirstDisplayDimension(); dd != null; dd = (DisplayDimension)feat.GetNextDisplayDimension(dd))
            {
                var d = (Dimension)dd.GetDimension2(0);
                dims.Add(new { name = d.Name, value = Math.Round(d.GetUserValueIn(model), 4), driven = d.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriven });
            }

            int refType = 0;
            var on = sketch.GetReferenceEntity(ref refType);
            return new
            {
                model = model.GetTitle(),
                sketch = feat.Name,
                sketchedOn = new { kind = ((swSelectType_e)refType).ToString(), owner = on is Feature f ? f.Name : (on as Face2)?.GetFeature() is Feature ff ? ff.Name : null },
                status = ((swConstrainedStatus_e)sketch.GetConstrainedStatus()).ToString(),
                segments,
                points,
                relations,
                dimensions = dims,
            };
        }

        static string Label(object e)
        {
            switch (e)
            {
                case SketchSegment s: return s.GetName();
                case SketchPoint p: return $"pt({p.X * 1000:F1},{p.Y * 1000:F1})";
                case null: return "null";
                default: return e.GetType().Name;
            }
        }

        static double[] Mm(params double[] v) => v.Select(x => Math.Round(x * 1000, 3)).ToArray();
        static double[] Mm(double[] v, int n = 3) => v.Take(n).Select(x => Math.Round(x * 1000, 3)).ToArray();

        static Feature Find(ModelDoc2 model, string name)
        {
            for (var f = (Feature)model.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                if (f.Name == name)
                    return f;
                for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                    if (sub.Name == name)
                        return sub;
            }
            return null;
        }
    }
}
