using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    // What assembly-level cuts cut, and what mirror-component features copy.
    static class AsmFeatureProbe
    {
        public static object Run(ModelDoc2 doc)
        {
            var cuts = new List<object>();
            var mirrors = new List<object>();
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                string type = f.GetTypeName2();
                if (type == "Cut" || type == "ICE")
                {
                    var data = f.GetDefinition() as ExtrudeFeatureData2;
                    object bodies = null;
                    if (data != null && data.AccessSelections(doc, null))
                    {
                        bodies = ((data.FeatureScopeBodies as object[]) ?? new object[0]).Cast<Body2>()
                            .Select(b => b.Name + " @ " + Owner(b)).ToList();
                        data.ReleaseSelectionAccess();
                    }
                    cuts.Add(new
                    {
                        name = f.Name,
                        endForward = data == null ? null : ((SolidWorks.Interop.swconst.swEndConditions_e)data.GetEndCondition(true)).ToString(),
                        endReverse = data == null ? null : ((SolidWorks.Interop.swconst.swEndConditions_e)data.GetEndCondition(false)).ToString(),
                        depthMm = data == null ? 0 : Math.Round(data.GetDepth(true) * 1000, 2),
                        bothDirections = data?.BothDirections,
                        reverse = data?.ReverseDirection,
                        suppressed = f.IsSuppressed(),
                        scope = data?.FeatureScope,
                        auto = data?.AutoSelectComponents,
                        bodies,
                        sketch = (f.GetFirstSubFeature() as Feature)?.Name,
                    });
                }
                else if (type == "MirrorCompFeat")
                {
                    var data = f.GetDefinition() as MirrorComponentFeatureData;
                    object seeds = null, opposite = null, aligned = null;
                    if (data != null && data.AccessSelections(doc, null))
                    {
                        seeds = Names(data.ComponentsToInstanceAlignToComponentOrigin);
                        aligned = Names(data.ComponentsToInstanceAlignToSelection);
                        opposite = Names(data.OppositeHandComponents);
                        data.ReleaseSelectionAccess();
                    }
                    mirrors.Add(new { name = f.Name, suppressed = f.IsSuppressed(), instancedOrigin = seeds, instancedSelection = aligned, oppositeHand = opposite });
                }
            }
            return new { cuts, mirrors };
        }

        static string Owner(Body2 b)
        {
            try { return (((object)b).GetType().InvokeMember("GetComponent", System.Reflection.BindingFlags.InvokeMethod, null, b, null) as Component2)?.Name2; }
            catch { return "?"; }
        }

        static List<string> Names(object comps) =>
            ((comps as object[]) ?? new object[0]).OfType<Component2>().Select(c => c.Name2).ToList();
    }
}
