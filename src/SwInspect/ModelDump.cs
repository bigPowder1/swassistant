using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Turns the open model into plain data: feature tree, sketches and their relations,
    // dimensions, equations, rebuild errors and a geometry summary.
    static class ModelDump
    {
        // Tree folders that carry no design intent.
        static readonly HashSet<string> NoiseTypes = new HashSet<string>
        {
            "HistoryFolder", "SelectionSetFolder", "SensorFolder", "DocsFolder", "CommentsFolder",
            "FavoriteFolder", "DetailCabinet", "SurfaceBodyFolder", "SolidBodyFolder", "EnvFolder",
            "InkMarkupFolder", "EqnFolder", "MaterialFolder", "LiveSectionPlaneFolder", "MateReferenceGroupFolder",
        };

        public static Dictionary<string, object> Dump(ModelDoc2 doc)
        {
            var result = new Dictionary<string, object>
            {
                ["title"] = doc.GetTitle(),
                ["path"] = doc.GetPathName(),
                ["type"] = ((swDocumentTypes_e)doc.GetType()).ToString(),
                ["lengthUnit"] = ((swLengthUnit_e)doc.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swUnitsLinear)).ToString(),
                ["activeConfiguration"] = doc.ConfigurationManager.ActiveConfiguration.Name,
                ["configurations"] = (doc.GetConfigurationNames() as object[])?.Cast<string>().ToList(),
                ["equations"] = Equations(doc),
                ["features"] = Features(doc),
                ["errors"] = FeatureErrors(doc),
            };
            if (doc is PartDoc part)
                result["geometry"] = Geometry(part);
            return result;
        }

        static List<object> Features(ModelDoc2 doc)
        {
            var list = new List<object>();
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                if (!NoiseTypes.Contains(f.GetTypeName2()))
                    list.Add(DescribeFeature(doc, f));
            }
            return list;
        }

        static Dictionary<string, object> DescribeFeature(ModelDoc2 doc, Feature f)
        {
            string type = f.GetTypeName2();
            var info = new Dictionary<string, object>
            {
                ["name"] = f.Name,
                ["type"] = type,
            };
            if (f.IsSuppressed())
                info["suppressed"] = true;

            var parents = Names(f.GetParents());
            if (parents.Count > 0)
                info["parents"] = parents;

            var subs = new List<string>();
            for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                subs.Add(sub.Name);
            if (subs.Count > 0)
                info["subFeatures"] = subs;

            var dims = Dimensions(doc, f);
            if (dims.Count > 0)
                info["dimensions"] = dims;

            int err = f.GetErrorCode2(out bool isWarning);
            if (err != 0)
                info["error"] = new { code = ((swFeatureError_e)err).ToString(), isWarning };

            if (type == "ProfileFeature" || type == "3DProfileFeature")
                info["sketch"] = DescribeSketch((Sketch)f.GetSpecificFeature2());

            return info;
        }

        static List<object> Dimensions(ModelDoc2 doc, Feature f)
        {
            var list = new List<object>();
            for (var dd = (DisplayDimension)f.GetFirstDisplayDimension(); dd != null; dd = (DisplayDimension)f.GetNextDisplayDimension(dd))
            {
                var d = (Dimension)dd.GetDimension2(0);
                list.Add(new
                {
                    fullName = d.FullName,
                    value = Math.Round(d.GetUserValueIn(doc), 6),
                    kind = ((swDimensionParamType_e)d.GetType()).ToString(),
                    driven = d.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriven,
                });
            }
            return list;
        }

        static Dictionary<string, object> DescribeSketch(Sketch sk)
        {
            int refType = 0;
            object refEntity = sk.GetReferenceEntity(ref refType);

            var relations = new List<object>();
            var raw = sk.RelationManager?.GetRelations((int)swSketchRelationFilterType_e.swAll) as object[];
            foreach (SketchRelation r in raw ?? new object[0])
            {
                relations.Add(new
                {
                    type = ((swConstraintType_e)r.GetRelationType()).ToString(),
                    entities = ((r.GetEntities() as object[]) ?? new object[0]).Select(EntityLabel).ToList(),
                });
            }

            return new Dictionary<string, object>
            {
                ["status"] = ((swConstrainedStatus_e)sk.GetConstrainedStatus()).ToString(),
                // Sketches on model faces are a classic source of breakage; sketches on planes are robust.
                ["sketchedOn"] = new { kind = ((swSelectType_e)refType).ToString(), owner = OwnerName(refEntity) },
                ["segments"] = (sk.GetSketchSegments() as object[])?.Length ?? 0,
                ["relations"] = relations,
            };
        }

        static string EntityLabel(object e)
        {
            switch (e)
            {
                case SketchSegment seg: return "segment:" + seg.GetName();
                case SketchPoint _: return "point";
                case Edge _: return "external:edge";
                case Face2 _: return "external:face";
                case Vertex _: return "external:vertex";
                case Feature feat: return "external:" + feat.Name;
                case null: return "null";
                default: return "unknown";
            }
        }

        static string OwnerName(object entity)
        {
            switch (entity)
            {
                case Feature feat: return feat.Name;
                case Face2 face: return ((Feature)face.GetFeature())?.Name;
                case RefPlane plane: return ((Feature)plane)?.Name;
                default: return null;
            }
        }

        static List<object> Equations(ModelDoc2 doc)
        {
            var list = new List<object>();
            var em = doc.GetEquationMgr();
            if (em == null)
                return list;
            for (int i = 0; i < em.GetCount(); i++)
                list.Add(new { equation = em.get_Equation(i), value = em.get_Value(i), global = em.get_GlobalVariable(i) });
            return list;
        }

        // Every feature (including absorbed sketches) currently reporting an error or warning.
        public static List<object> FeatureErrors(ModelDoc2 doc)
        {
            var list = new List<object>();
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                AddError(list, f);
                for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                    AddError(list, sub);
            }
            return list;
        }

        // Feature errors inside every component's own model (parts and subassemblies), once per file.
        public static List<object> ComponentErrors(ModelDoc2 doc)
        {
            var list = new List<object>();
            if (!(doc is AssemblyDoc asm))
                return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Component2 comp in (asm.GetComponents(false) as object[]) ?? new object[0])
            {
                string path = comp.GetPathName();
                if (SwConnect.Suppressed(comp) || !seen.Add(path + "|" + comp.ReferencedConfiguration))
                    continue;
                if (!(comp.GetModelDoc2() is ModelDoc2 model))
                {
                    list.Add(new { component = comp.Name2, file = path, note = "model not loaded (lightweight or unresolved)" });
                    continue;
                }
                var errors = FeatureErrors(model);
                if (errors.Count > 0)
                    list.Add(new { component = comp.Name2, file = path, configuration = comp.ReferencedConfiguration, errors });
            }
            return list;
        }

        static void AddError(List<object> list, Feature f)
        {
            int err = f.GetErrorCode2(out bool isWarning);
            if (err != 0)
                list.Add(new { feature = f.Name, type = f.GetTypeName2(), code = ((swFeatureError_e)err).ToString(), isWarning });
        }

        static object Geometry(PartDoc part)
        {
            var bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[] ?? new object[0];
            var faceTypes = new Dictionary<string, int>();
            int edges = 0;
            foreach (Body2 body in bodies)
            {
                foreach (Face2 face in (object[])body.GetFaces())
                {
                    var s = (Surface)face.GetSurface();
                    string t = s.IsPlane() ? "plane" : s.IsCylinder() ? "cylinder" : s.IsCone() ? "cone"
                        : s.IsSphere() ? "sphere" : s.IsTorus() ? "torus" : "other";
                    faceTypes[t] = faceTypes.TryGetValue(t, out int n) ? n + 1 : 1;
                }
                edges += body.GetEdgeCount();
            }
            var box = part.GetPartBox(true) as double[];
            return new
            {
                solidBodies = bodies.Length,
                faceTypes,
                edges,
                boundingBoxMm = box?.Select(v => Math.Round(v * 1000, 3)).ToArray(),
            };
        }

        static List<string> Names(object features) =>
            ((features as object[]) ?? new object[0]).Cast<Feature>().Select(f => f.Name).ToList();
    }
}
