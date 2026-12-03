using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // Stress-tests one dimension: sets each value, rebuilds, records what broke,
    // then always restores the original value. Never saves the document.
    static class Flex
    {
        public static object Run(ModelDoc2 doc, string dimName, IEnumerable<double> values)
        {
            var d = doc.Parameter(dimName) as Dimension
                ?? throw new ArgumentException($"No dimension named '{dimName}'. Use names like D1@Sketch1 from the dump.");

            double original = d.GetUserValueIn(doc);
            var results = new List<object>();
            try
            {
                foreach (double v in values)
                {
                    int status = d.SetUserValueIn2(doc, v, (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration);
                    bool rebuilt = doc.ForceRebuild3(false);
                    results.Add(new
                    {
                        value = v,
                        setStatus = ((swSetValueReturnStatus_e)status).ToString(),
                        rebuilt,
                        errors = ModelDump.FeatureErrors(doc),
                    });
                }
            }
            finally
            {
                d.SetUserValueIn2(doc, original, (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration);
                doc.ForceRebuild3(false);
            }
            return new { dimension = dimName, original, results };
        }
    
        // Same for a global variable (an equation "Name" = value): set, rebuild, record errors, sketches that are no
        // longer fully defined, volume and overall size; then put the original equation back.
        public static object RunGlobal(ModelDoc2 doc, string name, IEnumerable<double> values)
        {
            var em = doc.GetEquationMgr();
            int index = -1;
            for (int i = 0; i < em.GetCount(); i++)
                if (em.get_GlobalVariable(i) && em.get_Equation(i).TrimStart().StartsWith($"\"{name}\"", StringComparison.OrdinalIgnoreCase)) { index = i; break; }
            if (index < 0) throw new ArgumentException($"No global variable '{name}'.");
            string original = em.get_Equation(index);
            var results = new List<object>();
            try
            {
                foreach (double v in values)
                {
                    em.set_Equation(index, $"\"{name}\" = {v.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                    em.EvaluateAll();
                    bool rebuilt = doc.ForceRebuild3(false);
                    results.Add(new { value = v, rebuilt, errors = ModelDump.FeatureErrors(doc), notFullyDefined = Undefined(doc), body = Body(doc) });
                }
            }
            finally
            {
                em.set_Equation(index, original);
                em.EvaluateAll();
                doc.ForceRebuild3(false);
            }
            return new { variable = name, original, back = Body(doc), results };
        }

        static List<string> Undefined(ModelDoc2 doc)
        {
            var list = new List<string>();
            for (var f = doc.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
                for (var sub = f.GetFirstSubFeature() as Feature; ; sub = sub.GetNextSubFeature() as Feature)
                {
                    var x = sub ?? f;
                    if (x.GetTypeName2() == "ProfileFeature" && x.GetSpecificFeature2() is Sketch sk && sk.GetConstrainedStatus() != (int)swConstrainedStatus_e.swFullyConstrained)
                        list.Add($"{x.Name}: {(swConstrainedStatus_e)sk.GetConstrainedStatus()}");
                    if (sub == null) break;
                }
            return list;
        }

        static object Body(ModelDoc2 doc)
        {
            var bodies = (object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0];
            double vol = 0; double[] box = null;
            foreach (Body2 b in bodies)
            {
                vol += ((double[])b.GetMassProperties(1.0))[3];
                var bb = (double[])b.GetBodyBox();
                box = box == null ? bb : new[] { Math.Min(box[0], bb[0]), Math.Min(box[1], bb[1]), Math.Min(box[2], bb[2]), Math.Max(box[3], bb[3]), Math.Max(box[4], bb[4]), Math.Max(box[5], bb[5]) };
            }
            return new { bodies = bodies.Length, volumeMm3 = Math.Round(vol * 1e9, 1), sizeMm = box == null ? null : new[] { Math.Round((box[3] - box[0]) * 1000, 3), Math.Round((box[4] - box[1]) * 1000, 3), Math.Round((box[5] - box[2]) * 1000, 3) }, zMm = box == null ? null : new[] { Math.Round(box[2] * 1000, 3), Math.Round(box[5] * 1000, 3) } };
        }
}
}
