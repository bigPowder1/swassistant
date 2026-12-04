using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Exports the assembly as render-ready data: one tessellated mesh (triangles grouped by colour,
    // plus feature edges) per unique part/configuration, and every component's transform and colour.
    // Coordinates are millimetres in part space; transforms place them in the assembly.
    static class MeshExport
    {
        public static object Export(ModelDoc2 doc, string path, ICollection<string> onlyFiles = null, Action<string, int, int> progress = null)
        {
            if (doc is PartDoc single)
                return ExportPart(single, path);
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not a part or assembly.");
            var comps = ((asm.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>()
                .Where(c => !SwConnect.Suppressed(c) && !c.IsHidden(true))
                .ToList();

            var meshes = new Dictionary<string, object>();
            var components = new List<object>();
            int n = 0;
            foreach (var c in comps)
            {
                if (n++ % 10 == 0) progress?.Invoke("Reading the geometry of each part", n, comps.Count);
                string key = $"{Path.GetFileNameWithoutExtension(c.GetPathName())}|{c.ReferencedConfiguration}";
                if (!meshes.ContainsKey(key) && (onlyFiles == null || onlyFiles.Contains(key)))
                {
                    if (c.GetModelDoc2() == null)
                        c.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                    if (c.GetModelDoc2() is PartDoc part)
                        meshes[key] = Mesh(part, c, ColourOf(c.GetModelDoc2() as ModelDoc2));
                }
                var t = (double[])c.Transform2.ArrayData;
                components.Add(new
                {
                    name = c.Name2,
                    mesh = key,
                    // Row-major 4x4 for three.js Matrix4.set(): assy = R^T * part * s + T (mm).
                    matrix = new[]
                    {
                        t[0] * t[12], t[3] * t[12], t[6] * t[12], t[9] * 1000,
                        t[1] * t[12], t[4] * t[12], t[7] * t[12], t[10] * 1000,
                        t[2] * t[12], t[5] * t[12], t[8] * t[12], t[11] * 1000,
                        0, 0, 0, 1,
                    }.Select(v => Math.Round(v, 6)).ToArray(),
                    colour = Colour(c.GetMaterialPropertyValues2((int)swInConfigurationOpts_e.swThisConfiguration, null)),
                    opacity = Opacity(c.GetMaterialPropertyValues2((int)swInConfigurationOpts_e.swThisConfiguration, null)),
                });
            }

            var result = new { assembly = doc.GetTitle(), units = "mm", components, meshes };
            File.WriteAllText(path, JsonConvert.SerializeObject(result));
            int triangles = meshes.Values.Sum(m => (int)m.GetType().GetProperty("triangleCount").GetValue(m));
            return new { path, components = components.Count, meshes = meshes.Count, triangles };
        }

        // A part on its own: one component at the origin.
        static object ExportPart(PartDoc part, string path)
        {
            var model = (ModelDoc2)part;
            string key = Path.GetFileNameWithoutExtension(model.GetTitle());
            var mesh = Mesh(part, null, ColourOf(model));
            var meshes = new Dictionary<string, object> { [key] = mesh };
            var components = new List<object> { new { name = key, mesh = key, matrix = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }, colour = (string)null } };
            File.WriteAllText(path, JsonConvert.SerializeObject(new { assembly = model.GetTitle(), units = "mm", components, meshes }));
            return new { path, components = 1, meshes = 1 };
        }

        // A part's whole tessellation in two calls (milliseconds, where reading it face by face takes seconds), for
        // live previews. The triangle strips come face by face, in the order of the bodies' faces, so each triangle
        // keeps its face's index (`faces`) without asking SolidWorks about any face. The face table itself (owning
        // feature, colour) isn't read: the 3D view borrows it from the model it already has, when `faceCount` matches.
        public static object QuickMesh(PartDoc part)
        {
            string colour = ColourOf(part as ModelDoc2) ?? "#C8C8C8";
            if (part.GetTessTriStrips(true) is float[] strips && part.GetTessTriStripNorms() is float[] strip
                && strip.Length == strips.Length && FromStrips(strips, strip, out var p, out var n, out var f, out int faceCount))
                return new
                {
                    triangleCount = f.Count, faceCount,
                    groups = new[] { new { body = "", colour, opacity = (double?)null, positions = B64(p), normals = B64(n), faces = B64(f) } },
                    faces = (object)null,
                };
            return QuickMeshPlain(part, colour);
        }

        // Strips as SolidWorks gives them, every count stored as an int in a float's bits:
        // [faces, total strips, total floats], then for each face [strips, vertices in each strip..., x y z...].
        // The normals array has the same layout. Each triangle is wound to face along its vertices' normals.
        static bool FromStrips(float[] s, float[] nm, out List<float> pos, out List<float> nrm, out List<int> face, out int faceCount)
        {
            pos = new List<float>(); nrm = new List<float>(); face = new List<int>();
            int Int(int k) => BitConverter.ToInt32(BitConverter.GetBytes(s[k]), 0);
            faceCount = s.Length >= 3 ? Int(0) : -1;
            if (faceCount < 0 || faceCount > s.Length) return false;
            int at = 3;
            for (int fi = 0; fi < faceCount; fi++)
            {
                if (at >= s.Length) return false;
                int count = Int(at);
                if (count < 0 || at + 1 + count > s.Length) return false;
                var sizes = new int[count];
                for (int k = 0; k < count; k++) sizes[k] = Int(at + 1 + k);
                at += 1 + count;
                foreach (int m in sizes)
                {
                    if (m < 0 || at + 3 * m > s.Length) return false;
                    for (int k = 0; k + 2 < m; k++)
                    {
                        int i0 = at + 3 * k, i1 = i0 + 3, i2 = i1 + 3;
                        // Geometric normal against the vertices' normals: flip the triangle if they disagree.
                        double ax = s[i1] - s[i0], ay = s[i1 + 1] - s[i0 + 1], az = s[i1 + 2] - s[i0 + 2];
                        double bx = s[i2] - s[i0], by = s[i2 + 1] - s[i0 + 1], bz = s[i2 + 2] - s[i0 + 2];
                        double gx = ay * bz - az * by, gy = az * bx - ax * bz, gz = ax * by - ay * bx;
                        double sx = nm[i0] + nm[i1] + nm[i2], sy = nm[i0 + 1] + nm[i1 + 1] + nm[i2 + 1], sz = nm[i0 + 2] + nm[i1 + 2] + nm[i2 + 2];
                        if (gx * sx + gy * sy + gz * sz < 0) { int t = i1; i1 = i2; i2 = t; }
                        foreach (int i in new[] { i0, i1, i2 })
                        {
                            pos.Add(s[i] * 1000f); pos.Add(s[i + 1] * 1000f); pos.Add(s[i + 2] * 1000f);
                            nrm.Add(nm[i]); nrm.Add(nm[i + 1]); nrm.Add(nm[i + 2]);
                        }
                        face.Add(fi);
                    }
                    at += 3 * m;
                }
            }
            return at == s.Length;
        }

        static object QuickMeshPlain(PartDoc part, string colour)
        {
            var tris = (part.GetTessTriangles(true) as float[]) ?? new float[0];
            var norms = (part.GetTessNorms() as float[]) ?? new float[tris.Length];
            var pos = new List<float>(tris.Length);
            foreach (var v in tris) pos.Add(v * 1000f);
            var group = new { body = "", colour, opacity = (double?)null, positions = B64(pos), normals = B64(norms.ToList()) };
            return new { triangleCount = tris.Length / 9, groups = new[] { group }, faces = (object)null };
        }

        public static void ExportQuickPart(PartDoc part, string path, string title)
        {
            var meshes = new Dictionary<string, object> { [title] = QuickMesh(part) };
            var components = new List<object> { new { name = title, mesh = title, matrix = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }, colour = (string)null } };
            File.WriteAllText(path, JsonConvert.SerializeObject(new { assembly = title, units = "mm", components, meshes }));
        }

        // Triangles grouped by body and appearance (bodies are kept apart so the viewer can move, say, the
        // wheels of a multi-body part). Each triangle also says which face it came from (`faces`, an index into
        // the mesh's face table: owning feature, surface type, the face's own colour), so the viewer can colour by
        // feature, hide or ghost features and pick faces. Edges are derived in the browser, which is far faster
        // than asking SolidWorks for every edge.
        static object Mesh(PartDoc part, Component2 comp, string partColour)
        {
            var groups = new List<object>();
            var faceTable = new List<object>();
            int triangleCount = 0;
            // The part document only holds its active configuration's bodies; another configuration (such as
            // an opposite-hand one) has to be read through a component that references it.
            string active = ((part as ModelDoc2)?.GetActiveConfiguration() as Configuration)?.Name;
            var bodies = comp == null || active == null || active == comp.ReferencedConfiguration
                ? (part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[]) ?? new object[0]
                : (((comp.GetBodies3((int)swBodyType_e.swSolidBody, out object _) as object[]) ?? new object[0]).Cast<Body2>().Where(b => b.Visible).Cast<object>().ToArray());
            // Every SolidWorks call crosses into its process (a few ms each), so calls are kept few: feature types
            // are read once per feature.
            var typeOf = new Dictionary<string, string>();
            foreach (Body2 body in bodies)
            {
                string bodyName = body.Name;
                var faces = (body.GetFaces() as object[]) ?? new object[0];
                var bodyValues = body.MaterialPropertyValues2 as double[];
                string bodyColour = Colour(bodyValues) ?? partColour ?? "#C8C8C8";
                var byLook = new Dictionary<(string, double), (List<float> pos, List<float> nrm, List<int> face)>();
                int faceIndex = 0;
                foreach (Face2 face in faces)
                {
                    int index = faceIndex++;
                    var tris = face.GetTessTriangles(true) as float[];
                    if (tris == null || tris.Length == 0)
                        continue;
                    var faceValues = face.MaterialPropertyValues as double[];
                    var feat = face.GetFeature() as Feature;
                    string fname = feat?.Name;
                    if (fname != null && !typeOf.ContainsKey(fname)) typeOf[fname] = feat.GetTypeName2();
                    var info = new { Own = Colour(faceValues), Opacity = Opacity(faceValues), Feature = fname, Type = fname == null ? null : typeOf[fname], Surface = SurfaceType(face) };
                    var norms = face.GetTessNorms() as float[];
                    string own = info.Own;
                    string colour = own ?? bodyColour;
                    double opacity = info.Opacity ?? Opacity(bodyValues) ?? 1;
                    int id = faceTable.Count;
                    faceTable.Add(new
                    {
                        body = bodyName, i = index,
                        feature = info.Feature, type = info.Type,
                        surface = info.Surface,
                        colour = own ?? Colour(bodyValues),   // only colours set on the face or body (null: the part's)
                    });
                    var key = (colour, opacity);
                    if (!byLook.TryGetValue(key, out var g))
                        byLook[key] = g = (new List<float>(), new List<float>(), new List<int>());
                    g.pos.AddRange(tris.Select(v => v * 1000f));
                    g.nrm.AddRange(norms ?? new float[tris.Length]);
                    g.face.AddRange(Enumerable.Repeat(id, tris.Length / 9));
                    triangleCount += tris.Length / 9;
                }
                foreach (var kv in byLook)
                    groups.Add(new
                    {
                        body = bodyName, colour = kv.Key.Item1, opacity = kv.Key.Item2 < 1 ? kv.Key.Item2 : (double?)null,
                        positions = B64(kv.Value.pos), normals = B64(kv.Value.nrm), faces = B64(kv.Value.face),
                    });
            }
            return new { triangleCount, groups, faces = faceTable };
        }

        static string SurfaceType(Face2 face)
        {
            var s = face.GetSurface() as Surface;
            if (s == null) return null;
            switch ((swSurfaceTypes_e)s.Identity())
            {
                case swSurfaceTypes_e.PLANE_TYPE: return "plane";
                case swSurfaceTypes_e.CYLINDER_TYPE: return "cylinder";
                case swSurfaceTypes_e.CONE_TYPE: return "cone";
                case swSurfaceTypes_e.SPHERE_TYPE: return "sphere";
                case swSurfaceTypes_e.TORUS_TYPE: return "torus";
                default: return "freeform";
            }
        }

        // SolidWorks keeps transparency at index 7 of the material values (0 opaque .. 1 clear).
        static double? Opacity(object values)
        {
            var v = values as double[];
            if (v == null || v.Length < 8 || v[0] < 0 || v[7] <= 0.001) return null;
            return Math.Round(Math.Max(0.05, 1 - v[7]), 3);
        }

        static string ColourOf(ModelDoc2 model) => Colour(model?.MaterialPropertyValues);

        static string Colour(object values)
        {
            var v = values as double[];
            if (v == null || v.Length < 3 || v[0] < 0)
                return null;
            return $"#{(int)(v[0] * 255):X2}{(int)(v[1] * 255):X2}{(int)(v[2] * 255):X2}";
        }

        static string B64(List<int> values)
        {
            var bytes = new byte[values.Count * 4];
            Buffer.BlockCopy(values.ToArray(), 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        static string B64(List<float> values)
        {
            var bytes = new byte[values.Count * 4];
            Buffer.BlockCopy(values.ToArray(), 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }
    }
}
