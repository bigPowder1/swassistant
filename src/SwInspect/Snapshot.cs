using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    // Saves every top-level component's transform to a file, or puts them back from one.
    static class Snapshot
    {
        public static object Save(ModelDoc2 doc, string path)
        {
            var transforms = Components(doc).ToDictionary(c => c.Name2, c => (double[])c.Transform2.ArrayData);
            File.WriteAllText(path, JsonConvert.SerializeObject(transforms, Formatting.Indented));
            return new { saved = transforms.Count, path };
        }

        public static object Restore(SldWorks app, ModelDoc2 doc, string path)
        {
            var transforms = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(File.ReadAllText(path));
            var math = (MathUtility)app.GetMathUtility();
            var moved = new List<string>();
            foreach (var comp in Components(doc))
            {
                if (!transforms.TryGetValue(comp.Name2, out var t))
                    continue;
                var current = (double[])comp.Transform2.ArrayData;
                if (current.Zip(t, (a, b) => Math.Abs(a - b)).Max() < 1e-9)
                    continue;
                comp.Transform2 = (MathTransform)math.CreateTransform(t);
                moved.Add(comp.Name2);
            }
            doc.ForceRebuild3(false);
            return new { restored = moved, errors = ModelDump.FeatureErrors(doc) };
        }

        static IEnumerable<Component2> Components(ModelDoc2 doc) =>
            ((((doc as AssemblyDoc) ?? throw new InvalidOperationException("The active document is not an assembly."))
                .GetComponents(true) as object[]) ?? new object[0]).Cast<Component2>();
    }
}
