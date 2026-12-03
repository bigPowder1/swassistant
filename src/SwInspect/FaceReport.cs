using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    // Lists the faces a component's feature produced, located in assembly coordinates.
    static class FaceReport
    {
        public static object Run(ModelDoc2 doc, string componentName, string featureName)
        {
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
            var comp = asm.GetComponentByName(componentName) as Component2
                ?? throw new ArgumentException($"No component named '{componentName}'.");
            var part = comp.GetModelDoc2() as PartDoc
                ?? throw new InvalidOperationException($"'{componentName}' is not a part, or is lightweight.");
            var feat = part.FeatureByName(featureName) as Feature
                ?? throw new ArgumentException($"No feature named '{featureName}' in '{componentName}'.");

            // Row-vector convention: assy = part * R + T, all scaled by s.
            var t = (double[])comp.Transform2.ArrayData;
            double[] ToAssy(double[] p) => new[]
            {
                (p[0] * t[0] + p[1] * t[3] + p[2] * t[6]) * t[12] + t[9],
                (p[0] * t[1] + p[1] * t[4] + p[2] * t[7]) * t[12] + t[10],
                (p[0] * t[2] + p[1] * t[5] + p[2] * t[8]) * t[12] + t[11],
            };
            double[] Rotate(double[] v) => new[]
            {
                v[0] * t[0] + v[1] * t[3] + v[2] * t[6],
                v[0] * t[1] + v[1] * t[4] + v[2] * t[7],
                v[0] * t[2] + v[1] * t[5] + v[2] * t[8],
            };

            var faces = new List<object>();
            foreach (Face2 face in (feat.GetFaces() as object[]) ?? new object[0])
            {
                var s = (Surface)face.GetSurface();
                if (s.IsCylinder())
                {
                    var c = (double[])s.CylinderParams;
                    faces.Add(new
                    {
                        type = "cylinder",
                        partAxisPointMm = c.Take(3).Select(v => Math.Round(v * 1000, 3)).ToArray(),
                        axisPointMm = ToAssy(c.Take(3).ToArray()).Select(v => Math.Round(v * 1000, 3)).ToArray(),
                        axis = Rotate(c.Skip(3).Take(3).ToArray()).Select(v => Math.Round(v, 5)).ToArray(),
                        radiusMm = Math.Round(c[6] * 1000, 4),
                    });
                }
                else
                {
                    // Box corners in assembly coordinates (the part box, transformed).
                    var b = (double[])face.GetBox();
                    var lo = ToAssy(new[] { b[0], b[1], b[2] });
                    var hi = ToAssy(new[] { b[3], b[4], b[5] });
                    faces.Add(new
                    {
                        type = s.IsPlane() ? "plane" : "other",
                        areaMm2 = Math.Round(face.GetArea() * 1e6, 3),
                        boxMm = new[] { Math.Min(lo[0], hi[0]), Math.Min(lo[1], hi[1]), Math.Min(lo[2], hi[2]), Math.Max(lo[0], hi[0]), Math.Max(lo[1], hi[1]), Math.Max(lo[2], hi[2]) }
                            .Select(v => Math.Round(v * 1000, 2)).ToArray(),
                    });
                }
            }
            return new { component = componentName, feature = featureName, featureType = feat.GetTypeName2(), faces };
        }
    }
}
