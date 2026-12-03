using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Describes assembly mates in detail: what each one references, the geometry of those
    // references, how far the current positions are from satisfying the mate, and which
    // other mates act on the same components.
    static class MateReport
    {
        class MateInfo
        {
            public Feature Feature;
            public Mate2 Mate;
            public List<string> Components = new List<string>();
        }

        public static object Run(ModelDoc2 doc, ICollection<string> names)
        {
            if (!(doc is AssemblyDoc))
                throw new InvalidOperationException("The active document is not an assembly.");

            var all = AllMates(doc);
            var selected = names.Count > 0
                ? all.Where(m => names.Contains(m.Feature.Name)).ToList()
                : all;

            return new
            {
                mateCount = all.Count,
                mates = selected.Select(m => Describe(m, all)).ToList(),
            };
        }

        static List<MateInfo> AllMates(ModelDoc2 doc)
        {
            var list = new List<MateInfo>();
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                if (f.GetTypeName2() != "MateGroup")
                    continue;
                for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                {
                    if (!(sub.GetSpecificFeature2() is Mate2 mate))
                        continue;
                    var info = new MateInfo { Feature = sub, Mate = mate };
                    for (int i = 0; i < mate.GetMateEntityCount(); i++)
                        info.Components.Add(mate.MateEntity(i).ReferenceComponent?.Name2 ?? "(assembly)");
                    list.Add(info);
                }
            }
            return list;
        }

        static Dictionary<string, object> Describe(MateInfo m, List<MateInfo> all)
        {
            var mate = m.Mate;
            var type = (swMateType_e)mate.Type;
            var entities = Enumerable.Range(0, mate.GetMateEntityCount()).Select(i => mate.MateEntity(i)).ToList();

            var info = new Dictionary<string, object>
            {
                ["name"] = m.Feature.Name,
                ["type"] = type.ToString(),
                ["alignment"] = ((swMateAlign_e)mate.Alignment).ToString(),
                ["flipped"] = mate.Flipped,
                ["suppressed"] = m.Feature.IsSuppressed(),
                ["entities"] = entities.Select(DescribeEntity).ToList(),
            };

            int err = m.Feature.GetErrorCode2(out bool isWarning);
            if (err != 0)
                info["error"] = new { code = ((swFeatureError_e)err).ToString(), isWarning };

            if (mate.DisplayDimension is DisplayDimension dd)
                info["value"] = Math.Round(((Dimension)dd.GetDimension2(0)).SystemValue * 1000, 4);

            if (type == swMateType_e.swMateTANGENT && entities.Count == 2)
                info["tangencyCheck"] = TangencyCheck(entities[0], entities[1]);

            info["componentStatus"] = entities
                .Select(e => e.ReferenceComponent).Where(c => c != null)
                .GroupBy(c => c.Name2).Select(g => g.First())
                .Select(c => new
                {
                    component = c.Name2,
                    file = c.GetPathName(),
                    configuration = c.ReferencedConfiguration,
                    isFixed = c.IsFixed(),
                    constrained = ((swConstrainedStatus_e)c.GetConstrainedStatus()).ToString(),
                })
                .ToList();

            // Other mates sharing a component; conflicts between these are the usual cause of "ill-defined".
            info["relatedMates"] = all
                .Where(o => o != m && o.Components.Intersect(m.Components).Any(c => c != "(assembly)"))
                .Select(o =>
                {
                    int e = o.Feature.GetErrorCode2(out bool w);
                    return new
                    {
                        name = o.Feature.Name,
                        type = ((swMateType_e)o.Mate.Type).ToString(),
                        components = o.Components,
                        suppressed = o.Feature.IsSuppressed(),
                        error = e != 0 && !w ? ((swFeatureError_e)e).ToString() : null,
                    };
                })
                .ToList();

            return info;
        }

        static object DescribeEntity(MateEntity2 e)
        {
            var p = Params(e);
            var kind = (swMateEntity2ReferenceType_e)e.ReferenceType2;
            string owner = null, referenceKind;
            object surface = null;
            switch (e.Reference)
            {
                case Face2 face:
                    referenceKind = "face";
                    owner = ((Feature)face.GetFeature())?.Name;
                    surface = DescribeSurface(face);
                    break;
                case Edge _: referenceKind = "edge"; break;
                case Vertex _: referenceKind = "vertex"; break;
                case RefPlane _: referenceKind = "plane"; owner = ((Feature)e.Reference).Name; break;
                case Feature feat: referenceKind = "feature"; owner = feat.Name; break;
                case null: referenceKind = "missing"; break;
                default: referenceKind = "other"; break;
            }

            return new
            {
                component = e.ReferenceComponent?.Name2 ?? "(assembly)",
                geometry = kind.ToString().Replace("swMateEntity2ReferenceType_", ""),
                reference = referenceKind,
                ownerFeature = owner,
                // Assembly space, mm: point, direction, radius (meaning depends on geometry type).
                pointMm = p.Length >= 3 ? Mm(p.Take(3)) : null,
                direction = p.Length >= 6 ? p.Skip(3).Take(3).Select(v => Math.Round(v, 5)).ToArray() : null,
                radiusMm = p.Length >= 7 ? Math.Round(p[6] * 1000, 4) : (double?)null,
                rawParams = p.Select(v => Math.Round(v, 7)).ToArray(),
                surface,
            };
        }

        // The face's own surface, in the component's part coordinates (mm).
        static object DescribeSurface(Face2 face)
        {
            var s = (Surface)face.GetSurface();
            var body = (Body2)face.GetBody();
            double area = Math.Round(face.GetArea() * 1e6, 3);
            if (s.IsCylinder())
            {
                var c = (double[])s.CylinderParams;
                return new { type = "cylinder", originMm = Mm(c.Take(3)), axis = c.Skip(3).Take(3).ToArray(), radiusMm = Math.Round(c[6] * 1000, 4), areaMm2 = area, body = body?.Name };
            }
            if (s.IsPlane())
            {
                var c = (double[])s.PlaneParams;
                return new { type = "plane", normal = c.Take(3).ToArray(), pointMm = Mm(c.Skip(3).Take(3)), areaMm2 = area, body = body?.Name };
            }
            if (s.IsTorus())
            {
                var c = (double[])s.TorusParams;
                return new { type = "torus", centerMm = Mm(c.Take(3)), axis = c.Skip(3).Take(3).ToArray(), majorRadiusMm = Math.Round(c[6] * 1000, 4), minorRadiusMm = Math.Round(c[7] * 1000, 4), areaMm2 = area, body = body?.Name };
            }
            if (s.IsSphere())
            {
                var c = (double[])s.SphereParams;
                return new { type = "sphere", centerMm = Mm(c.Take(3)), radiusMm = Math.Round(c[3] * 1000, 4), areaMm2 = area, body = body?.Name };
            }
            return new { type = s.IsCone() ? "cone" : "other", identity = s.Identity(), areaMm2 = area, body = body?.Name };
        }

        // Measures how far the current geometry is from being tangent.
        static object TangencyCheck(MateEntity2 a, MateEntity2 b)
        {
            var ka = (swMateEntity2ReferenceType_e)a.ReferenceType2;
            var kb = (swMateEntity2ReferenceType_e)b.ReferenceType2;
            double[] pa = Params(a), pb = Params(b);

            if (ka == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Plane && kb == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Cylinder)
                return CylinderPlane(pb, pa);
            if (ka == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Cylinder && kb == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Plane)
                return CylinderPlane(pa, pb);
            if (ka == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Cylinder && kb == swMateEntity2ReferenceType_e.swMateEntity2ReferenceType_Cylinder)
                return CylinderCylinder(pa, pb);
            return new { note = $"No check implemented for {ka} vs {kb}" };
        }

        static object CylinderPlane(double[] cyl, double[] plane)
        {
            double[] axisPt = Sub(cyl, 0), axis = Sub(cyl, 3), planePt = Sub(plane, 0), normal = Unit(Sub(plane, 3));
            double r = cyl[6];
            double axisToPlane = Math.Abs(Dot(Diff(axisPt, planePt), normal));
            double tilt = Math.Asin(Math.Min(1, Math.Abs(Dot(Unit(axis), normal)))) * 180 / Math.PI;
            return new
            {
                kind = "cylinder-plane",
                axisTiltFromPlaneDeg = Math.Round(tilt, 4),
                axisToPlaneMm = Math.Round(axisToPlane * 1000, 4),
                radiusMm = Math.Round(r * 1000, 4),
                gapMm = Math.Round((axisToPlane - r) * 1000, 4),
            };
        }

        static object CylinderCylinder(double[] c1, double[] c2)
        {
            double[] p1 = Sub(c1, 0), a1 = Unit(Sub(c1, 3)), p2 = Sub(c2, 0), a2 = Unit(Sub(c2, 3));
            double r1 = c1[6], r2 = c2[6];
            double angle = Math.Acos(Math.Min(1, Math.Abs(Dot(a1, a2)))) * 180 / Math.PI;
            // Distance between axes (exact for parallel axes, closest approach otherwise).
            var cross = Cross(a1, a2);
            var d = Diff(p2, p1);
            double axisDist = Norm(cross) < 1e-9
                ? Norm(Diff(d, Scale(a1, Dot(d, a1))))
                : Math.Abs(Dot(d, Unit(cross)));
            return new
            {
                kind = "cylinder-cylinder",
                axisAngleDeg = Math.Round(angle, 4),
                axisDistanceMm = Math.Round(axisDist * 1000, 4),
                radiiMm = new[] { Math.Round(r1 * 1000, 4), Math.Round(r2 * 1000, 4) },
                externalGapMm = Math.Round((axisDist - (r1 + r2)) * 1000, 4),
                internalGapMm = Math.Round((axisDist - Math.Abs(r1 - r2)) * 1000, 4),
            };
        }

        static double[] Params(MateEntity2 e) => (e.EntityParams as double[]) ?? new double[0];
        static double[] Mm(IEnumerable<double> v) => v.Select(x => Math.Round(x * 1000, 4)).ToArray();
        static double[] Sub(double[] v, int i) => new[] { v[i], v[i + 1], v[i + 2] };
        static double[] Diff(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
        static double[] Unit(double[] a) => Scale(a, 1 / Norm(a));
        static double[] Cross(double[] a, double[] b) =>
            new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
    }
}
