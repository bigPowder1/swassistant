using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    // Describes the solid bodies of the active part face by face and edge by edge (surface and curve types,
    // their parameters, sampled edge points), in mm. Used to rebuild imported (STEP) bodies as features.
    static class BodyProbe
    {
        static double[] Mm(double[] v, int from, int count) => v.Skip(from).Take(count).Select(x => Math.Round(x * 1000, 4)).ToArray();
        static double[] R(double[] v, int from, int count) => v.Skip(from).Take(count).Select(x => Math.Round(x, 6)).ToArray();

        public static object Run(ModelDoc2 doc)
        {
            var part = doc as PartDoc ?? throw new InvalidOperationException("The active document is not a part.");
            var bodies = ((object[])part.GetBodies2((int)SolidWorks.Interop.swconst.swBodyType_e.swSolidBody, true) ?? new object[0]).Cast<Body2>().ToList();
            var result = new List<object>();
            foreach (var body in bodies)
            {
                var faces = ((object[])body.GetFaces() ?? new object[0]).Cast<Face2>().ToList();
                var edges = ((object[])body.GetEdges() ?? new object[0]).Cast<Edge>().ToList();
                var faceIds = new Dictionary<Face2, int>();
                for (int i = 0; i < faces.Count; i++) faceIds[faces[i]] = i;
                // Same COM object → same RCW, so reference identity matches edges across faces.
                var edgeFaces = new Dictionary<Edge, List<int>>();
                for (int i = 0; i < faces.Count; i++)
                    foreach (Edge fe in (object[])faces[i].GetEdges() ?? new object[0])
                    {
                        if (!edgeFaces.TryGetValue(fe, out var list)) edgeFaces[fe] = list = new List<int>();
                        list.Add(i);
                    }

                Console.Error.WriteLine($"{faces.Count} faces, {edges.Count} edges");
                var faceList = faces.Select((f, i) =>
                {
                    Console.Error.WriteLine($"face {i}");
                    var s = (Surface)f.GetSurface();
                    object param = null;
                    string type;
                    if (s.IsPlane()) { var p = (double[])s.PlaneParams; type = "plane"; param = new { normal = R(p, 0, 3), point = Mm(p, 3, 3) }; }
                    else if (s.IsCylinder()) { var p = (double[])s.CylinderParams; type = "cylinder"; param = new { origin = Mm(p, 0, 3), axis = R(p, 3, 3), radius = Math.Round(p[6] * 1000, 4) }; }
                    else if (s.IsCone()) { var p = (double[])s.ConeParams; type = "cone"; param = new { origin = Mm(p, 0, 3), axis = R(p, 3, 3), radius = Math.Round(p[6] * 1000, 4), halfAngleDeg = Math.Round(p[7] * 180 / Math.PI, 4) }; }
                    else if (s.IsTorus()) { var p = (double[])s.TorusParams; type = "torus"; param = new { center = Mm(p, 0, 3), axis = R(p, 3, 3), major = Math.Round(p[6] * 1000, 4), minor = Math.Round(p[7] * 1000, 4) }; }
                    else if (s.IsSphere()) { var p = (double[])s.SphereParams; type = "sphere"; param = new { center = Mm(p, 0, 3), radius = Math.Round(p[3] * 1000, 4) }; }
                    else type = "surface" + s.Identity();
                    var box = (double[])f.GetBox();
                    return new
                    {
                        id = i, type, param, sense = f.FaceInSurfaceSense(),
                        area = Math.Round(f.GetArea() * 1e6, 3),
                        box = Mm(box, 0, 6),
                        loops = f.GetLoopCount(),
                    };
                }).ToList();

                var edgeList = edges.Select((e, i) =>
                {
                    Console.Error.WriteLine($"edge {i}");
                    var c = (Curve)e.GetCurve();
                    Console.Error.WriteLine(" curve " + (c == null ? "null" : c.Identity().ToString()));
                    // [start xyz, end xyz, uMin, uMax, ...]
                    var cp = (double[])e.GetCurveParams2();
                    Console.Error.WriteLine(" params ok");
                    string type; object param = null;
                    if (c.IsLine()) { var p = (double[])c.LineParams; type = "line"; param = new { point = Mm(p, 0, 3), dir = R(p, 3, 3) }; }
                    else if (c.IsCircle()) { var p = (double[])c.CircleParams; type = "circle"; param = new { center = Mm(p, 0, 3), axis = R(p, 3, 3), radius = Math.Round(p[6] * 1000, 4) }; }
                    else if (c.IsEllipse()) { var p = (double[])c.GetEllipseParams(); type = "ellipse"; param = new { center = Mm(p, 0, 3), major = Math.Round(p[3] * 1000, 4), majorDir = R(p, 4, 3), minor = Math.Round(p[7] * 1000, 4), minorDir = R(p, 8, 3) }; }
                    else type = c.IsBcurve() ? "bspline" : "curve" + c.Identity();
                    Console.Error.WriteLine(" type " + type);
                    var start = cp.Take(3).ToArray();
                    var end = cp.Skip(3).Take(3).ToArray();
                    // Sample the edge finely (0.01 mm chord) for profile fitting.
                    double[] pts;
                    string err = null;
                    try { pts = (double[])c.GetTessPts(1e-4, 1e-3, start, end) ?? new double[0]; }
                    catch (Exception ex) { pts = new double[0]; err = ex.Message; }
                    var samples = new List<double[]>();
                    for (int k = 0; k + 2 < pts.Length; k += 3) samples.Add(Mm(pts, k, 3));
                    Console.Error.WriteLine(" tess " + pts.Length);
                    var adj = edgeFaces.TryGetValue(e, out var fl) ? fl.ToArray() : new int[0];
                    double length = -1;
                    try { length = Math.Round(c.GetLength3(cp[6], cp[7]) * 1000, 4); } catch { }
                    return new { id = i, type, param, start = Mm(start, 0, 3), end = Mm(end, 0, 3), length, faces = adj, err, samples };
                }).ToList();

                var bb = (double[])body.GetBodyBox();
                double[] mp = null;
                try { mp = (double[])body.GetMassProperties(1.0); } catch { }
                result.Add(new { name = body.Name, box = Mm(bb, 0, 6), volumeMm3 = mp == null ? 0 : Math.Round(mp[3] * 1e9, 1), centroid = mp == null ? null : Mm(mp, 0, 3), faces = faceList, edges = edgeList });
            }
            return new { title = doc.GetTitle(), bodies = result };
        }
    }
}
