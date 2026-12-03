using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    // Moves components by an offset, rebuilds, records which mates/features fail, then puts
    // the components back and rebuilds again. Never saves the document.
    static class TryMove
    {
        // Like Run, but keeps the move. Still never saves.
        public static object Apply(SldWorks app, ModelDoc2 doc, double[] deltaMm, IList<string> componentNames)
        {
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
            var math = (MathUtility)app.GetMathUtility();
            var before = ModelDump.FeatureErrors(doc);
            foreach (var name in componentNames)
            {
                var comp = asm.GetComponentByName(name) as Component2 ?? throw new ArgumentException($"No component named '{name}'.");
                var t = (double[])comp.Transform2.ArrayData;
                t[9] += deltaMm[0] / 1000;
                t[10] += deltaMm[1] / 1000;
                t[11] += deltaMm[2] / 1000;
                comp.Transform2 = (MathTransform)math.CreateTransform(t);
            }
            doc.ForceRebuild3(false);
            return new { deltaMm, components = componentNames, errorsBefore = before, errorsAfter = ModelDump.FeatureErrors(doc) };
        }

        public static object Run(SldWorks app, ModelDoc2 doc, double[] deltaMm, IList<string> componentNames)
        {
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
            var math = (MathUtility)app.GetMathUtility();
            var comps = componentNames
                .Select(n => asm.GetComponentByName(n) as Component2 ?? throw new ArgumentException($"No component named '{n}'."))
                .ToList();
            var originals = comps.Select(c => (double[])c.Transform2.ArrayData).ToList();
            // The solver can move components we didn't touch, so snapshot every top-level one.
            var snapshot = ((asm.GetComponents(true) as object[]) ?? new object[0]).Cast<Component2>()
                .Select(c => (comp: c, transform: (double[])c.Transform2.ArrayData))
                .ToList();

            var before = ModelDump.FeatureErrors(doc);
            object after;
            List<object> positions;
            try
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var moved = (double[])originals[i].Clone();
                    moved[9] += deltaMm[0] / 1000;
                    moved[10] += deltaMm[1] / 1000;
                    moved[11] += deltaMm[2] / 1000;
                    comps[i].Transform2 = (MathTransform)math.CreateTransform(moved);
                }
                doc.ForceRebuild3(false);
                after = ModelDump.FeatureErrors(doc);
                // Where the solver actually left each component, relative to where it started.
                positions = comps.Select((c, i) =>
                {
                    var t = (double[])c.Transform2.ArrayData;
                    return (object)new
                    {
                        component = c.Name2,
                        netShiftMm = new[] { t[9] - originals[i][9], t[10] - originals[i][10], t[11] - originals[i][11] }
                            .Select(v => Math.Round(v * 1000, 3)).ToArray(),
                    };
                }).ToList();
            }
            finally
            {
                foreach (var (comp, transform) in snapshot)
                {
                    if (!((double[])comp.Transform2.ArrayData).SequenceEqual(transform))
                        comp.Transform2 = (MathTransform)math.CreateTransform(transform);
                }
                doc.ForceRebuild3(false);
            }

            var restored = ModelDump.FeatureErrors(doc);
            return new
            {
                deltaMm,
                components = componentNames,
                errorsBefore = before,
                errorsAfter = after,
                positions,
                restoredCleanly = restored.Count == before.Count,
            };
        }
    }
}
