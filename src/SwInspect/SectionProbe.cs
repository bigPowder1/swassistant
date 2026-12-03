using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Cuts the active part's solid bodies with a plane (in memory; the document is not changed) and returns the
    // section's loops edge by edge: curve type, parameters and sampled points, in mm.
    static class SectionProbe
    {
        // Chord tolerance (m) for sampling the section curves; SWI_FINE=1 samples ~20x denser.
        static readonly double ChordTol = System.Environment.GetEnvironmentVariable("SWI_FINE") == "1" ? 1e-6 : 2e-5;

        static double[] Mm(double[] v, int from, int count) => v.Skip(from).Take(count).Select(x => Math.Round(x * 1000, 4)).ToArray();

        public static object Run(SldWorks app, ModelDoc2 doc, string axis, IEnumerable<double> positionsMm)
        {
            var part = doc as PartDoc ?? throw new InvalidOperationException("The active document is not a part.");
            int a = "xyz".IndexOf(axis.ToLowerInvariant());
            if (a < 0) throw new ArgumentException("axis must be x, y or z.");
            var modeler = (Modeler)app.GetModeler();
            var bodies = ((object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0]).Cast<Body2>().ToList();
            var box = (double[])bodies[0].GetBodyBox();
            foreach (var b in bodies.Skip(1))
            {
                var bb = (double[])b.GetBodyBox();
                for (int i = 0; i < 3; i++) { box[i] = Math.Min(box[i], bb[i]); box[i + 3] = Math.Max(box[i + 3], bb[i + 3]); }
            }
            const double eps = 1e-6;
            var sections = new List<object>();
            foreach (double posMm in positionsMm)
            {
                double pos = posMm / 1000;
                // A slab from pos to pos + eps, much larger than the body across; its face at pos is the section.
                var center = new double[3];
                for (int i = 0; i < 3; i++) center[i] = (box[i] + box[i + 3]) / 2;
                center[a] = pos + eps / 2;
                var dir = new double[3]; dir[a] = 1;
                double span = 2 * Enumerable.Range(0, 3).Max(i => box[i + 3] - box[i]) + 0.1;
                var slab = (Body2)modeler.CreateBodyFromBox3(new[] { center[0], center[1], center[2], dir[0], dir[1], dir[2], span, span, eps });
                var loops = new List<object>();
                var seen = new HashSet<string>();
                foreach (var body in bodies)
                {
                    // Intersection edges of the body with the slab: the ones lying on the slab face at pos form the section.
                    // GetIntersectionEdges imprints the cut into the body it is called on, so only ever use a temporary copy.
                    var cut = (object[])((Body2)body.Copy()).GetIntersectionEdges(slab) ?? new object[0];
                    Console.Error.WriteLine($"{cut.Length} intersection edges");
                    foreach (Edge e in cut)
                    {
                        var c = (Curve)e.GetCurve();
                        var cp = (double[])e.GetCurveParams2();
                        // They come back on the slab's mid-plane, often twice; keep one of each.
                        if (Math.Abs(cp[a] - pos) > 1e-5 || Math.Abs(cp[3 + a] - pos) > 1e-5) continue;
                        string k1 = string.Join(",", cp.Take(3).Where((v, i) => i != a).Select(v => Math.Round(v * 1e5))), k2 = string.Join(",", cp.Skip(3).Take(3).Where((v, i) => i != a).Select(v => Math.Round(v * 1e5)));
                        string key = string.CompareOrdinal(k1, k2) < 0 ? k1 + "|" + k2 : k2 + "|" + k1;
                        if (!seen.Add(key)) continue;
                        string type; object param = null;
                        if (c.IsLine()) type = "line";
                        else if (c.IsCircle()) { var q = (double[])c.CircleParams; type = "circle"; param = new { center = Mm(q, 0, 3), radius = Math.Round(q[6] * 1000, 4) }; }
                        else if (c.IsEllipse()) type = "ellipse";
                        else type = "bspline";
                        var pts = (double[])c.GetTessPts(ChordTol, ChordTol * 10, cp.Take(3).ToArray(), cp.Skip(3).Take(3).ToArray()) ?? new double[0];
                        var samples = new List<double[]>();
                        for (int k = 0; k + 2 < pts.Length; k += 3) samples.Add(Mm(pts, k, 3));
                        loops.Add(new { type, param, samples });
                    }
                }
                sections.Add(new { axis, position = posMm, edges = loops });
            }
            return new { title = doc.GetTitle(), sections };
        }
    }
}
