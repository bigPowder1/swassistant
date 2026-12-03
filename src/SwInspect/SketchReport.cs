using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Explains a sketch inside a component's model: what it's sketched on, which relations are
    // dangling/external/broken, and which external files or in-context references it depends on.
    static class SketchReport
    {
        public static object Run(ModelDoc2 doc, string componentName, string featureName)
        {
            var model = doc;
            if (componentName != "-")
            {
                var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
                var comp = asm.GetComponentByName(componentName) as Component2
                    ?? throw new ArgumentException($"No component named '{componentName}'.");
                model = comp.GetModelDoc2() as ModelDoc2
                    ?? throw new InvalidOperationException($"'{componentName}' is lightweight or unresolved.");
            }

            var feat = FindFeature(model, featureName) ?? throw new ArgumentException($"No feature named '{featureName}'.");
            var info = new Dictionary<string, object>
            {
                ["model"] = model.GetPathName(),
                ["activeConfiguration"] = model.ConfigurationManager.ActiveConfiguration.Name,
                ["feature"] = feat.Name,
                ["type"] = feat.GetTypeName2(),
                ["parents"] = Names(feat.GetParents()),
                ["children"] = Names(feat.GetChildren()),
                ["externalReferences"] = ExternalRefs(feat),
            };

            int err = feat.GetErrorCode2(out bool isWarning);
            if (err != 0)
                info["error"] = new { code = ((swFeatureError_e)err).ToString(), isWarning };

            if (feat.GetSpecificFeature2() is Sketch sk)
            {
                int refType = 0;
                object refEntity = sk.GetReferenceEntity(ref refType);
                info["sketchedOn"] = new { kind = ((swSelectType_e)refType).ToString(), owner = refEntity is Feature f ? f.Name : (refEntity as Face2)?.GetFeature() is Feature ff ? ff.Name : null };
                info["status"] = ((swConstrainedStatus_e)sk.GetConstrainedStatus()).ToString();
                info["segments"] = ((sk.GetSketchSegments() as object[]) ?? new object[0]).Cast<SketchSegment>()
                    .Select(s => new { name = s.GetName(), type = ((swSketchSegments_e)s.GetType()).ToString(), construction = s.ConstructionGeometry })
                    .ToList();

                var rm = sk.RelationManager;
                info["relations"] = new[]
                {
                    swSketchRelationFilterType_e.swDangling, swSketchRelationFilterType_e.swBroken,
                    swSketchRelationFilterType_e.swExternal, swSketchRelationFilterType_e.swDefinedInContext,
                    swSketchRelationFilterType_e.swOverDefining, swSketchRelationFilterType_e.swLocked,
                }.ToDictionary(
                    filter => filter.ToString().Substring(2),
                    filter => ((rm.GetRelations((int)filter) as object[]) ?? new object[0]).Cast<SketchRelation>()
                        .Select(r => new
                        {
                            type = ((swConstraintType_e)r.GetRelationType()).ToString().Replace("swConstraintType_", ""),
                            entities = ((r.GetEntities() as object[]) ?? new object[0]).Select(Label).ToList(),
                            definitionEntities = ((r.GetDefinitionEntities2() as object[]) ?? new object[0]).Select(Label).ToList(),
                            dimension = ((r.GetDisplayDimension() as DisplayDimension)?.GetDimension2(0) as Dimension)?.FullName,
                        })
                        .ToList());
            }

            info["dimensions"] = Dims(model, feat);
            return info;
        }

        static object ExternalRefs(Feature feat)
        {
            int count = feat.ListExternalFileReferencesCount();
            if (count == 0)
                return new object[0];
            feat.ListExternalFileReferences2(out object models, out object comps, out object feats, out object dataTypes,
                out object statuses, out object refEntities, out object featComps, out int _, out string _);
            string[] S(object o) => (o as object[])?.Select(x => x?.ToString()).ToArray() ?? (o as string[]) ?? new string[count];
            int[] I(object o) => (o as int[]) ?? (o as object[])?.Select(Convert.ToInt32).ToArray() ?? new int[count];
            var m = S(models); var c = S(comps); var f = S(feats); var d = S(dataTypes); var st = I(statuses); var re = S(refEntities); var fc = S(featComps);
            return Enumerable.Range(0, count).Select(i => new
            {
                model = m.ElementAtOrDefault(i),
                component = c.ElementAtOrDefault(i),
                feature = f.ElementAtOrDefault(i),
                dataType = d.ElementAtOrDefault(i),
                status = ((swExternalReferenceStatus_e)st.ElementAtOrDefault(i)).ToString(),
                referenceEntity = re.ElementAtOrDefault(i),
                featureComponent = fc.ElementAtOrDefault(i),
            }).ToList();
        }

        static List<object> Dims(ModelDoc2 model, Feature f)
        {
            var list = new List<object>();
            for (var dd = (DisplayDimension)f.GetFirstDisplayDimension(); dd != null; dd = (DisplayDimension)f.GetNextDisplayDimension(dd))
            {
                var d = (Dimension)dd.GetDimension2(0);
                list.Add(new { name = d.FullName, value = Math.Round(d.GetUserValueIn(model), 4), driven = d.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriven });
            }
            return list;
        }

        static Feature FindFeature(ModelDoc2 model, string name)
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

        static string Label(object e)
        {
            switch (e)
            {
                case SketchSegment seg: return "segment:" + seg.GetName() + " in " + ((seg.GetSketch() as Feature)?.Name ?? "?");
                case SketchPoint pt: return "point in " + ((pt.GetSketch() as Feature)?.Name ?? "?");
                case Edge _: return "edge";
                case Face2 face: return "face of " + ((face.GetFeature() as Feature)?.Name ?? "?");
                case Vertex _: return "vertex";
                case Feature feat: return "feature:" + feat.Name;
                case null: return "MISSING";
                default: return "other";
            }
        }

        static List<string> Names(object features) =>
            ((features as object[]) ?? new object[0]).Cast<Feature>().Select(f => f.Name).ToList();
    }
}
