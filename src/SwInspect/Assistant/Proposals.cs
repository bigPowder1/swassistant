using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // A change the AI (or the user) wants to make. Nothing touches the model until the user presses Apply;
    // an applied change can be undone. Changes are never saved: saving is always the user's call.
    public sealed class Proposal
    {
        public string Id, Source, Reason, Status = "pending";   // pending | applied | discarded | failed | undone | sent
        public string Model;
        public DateTime Created = DateTime.Now;
        public List<Change> Changes = new List<Change>();
        public List<string> Problems = new List<string>();      // why it may not be a good idea (broken bounds/rules)
        public List<string> Notes = new List<string>();
        public object Result;

        // What applying it would really do, for the AI to read back.
        public object Summary() => new
        {
            id = Id, status = Status, source = Source, reason = Reason, model = Model,
            changes = Changes.Select(c => new { c.Target, c.Label, c.Source, from = c.From, to = c.To, c.Unit }),
            problems = Problems, notes = Notes, result = Result,
        };
    }

    public sealed class Change
    {
        public string Target, Label, Source, Ref, Unit;
        public double? From;
        public double To;
        public string Component, Dimension;   // for dimensions: the instance (null: active doc) and "D1@Sketch3"
    }

    static class ProposalRunner
    {
        // Applies the changes to the open model and rebuilds. Returns what happened; throws if nothing could be set.
        public static object Apply(SldWorks app, ModelDoc2 doc, Proposal p, Sheet sheet, out Dictionary<string, double[]> transforms, Action<string, int, int> progress)
        {
            progress("Recording where every component is", 0, 0);
            transforms = Transforms(doc);
            var done = new List<object>();
            var failed = new List<string>();
            var touched = new HashSet<ModelDoc2>();
            int n = 0;
            foreach (var c in p.Changes)
            {
                progress($"Setting {c.Label} to {c.To:0.###}", ++n, p.Changes.Count);
                try
                {
                    switch (c.Source)
                    {
                        case "dimension":
                            var model = c.Component == null ? doc : SwConnect.ComponentDoc(doc, c.Component);
                            var dim = model.Parameter(c.Dimension) as Dimension ?? throw new InvalidOperationException($"{c.Dimension} isn't in {model.GetTitle()} any more.");
                            int status = dim.SetSystemValue3(c.Unit == "deg" ? c.To * Math.PI / 180 : c.To / 1000,
                                (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null);
                            if (status != (int)swSetValueReturnStatus_e.swSetValue_Successful)
                                throw new InvalidOperationException($"SolidWorks refused ({(swSetValueReturnStatus_e)status}).");
                            touched.Add(model);
                            break;
                        case "global":
                            SetGlobal(doc, c.Ref, c.To);
                            touched.Add(doc);
                            break;
                        case "manual":
                            var row = sheet?.Row(c.Target);
                            if (row != null) row.Value = c.To;
                            break;
                        default:
                            throw new InvalidOperationException($"{c.Label} is a {c.Source} parameter and can't be set in the model directly.");
                    }
                    done.Add(new { c.Target, c.To });
                }
                catch (Exception ex)
                {
                    failed.Add($"{c.Label}: {ex.Message}");
                }
            }
            if (done.Count == 0)
                throw new InvalidOperationException(string.Join(" ", failed));
            progress("Rebuilding", 0, 0);
            Rebuild(doc, touched);
            progress("Checking for rebuild errors", 0, 0);
            return new { set = done, failed, errors = Errors(doc) };
        }

        public static object Undo(SldWorks app, ModelDoc2 doc, Proposal p, Dictionary<string, double[]> transforms, Sheet sheet, Action<string, int, int> progress)
        {
            progress("Putting the old values back", 0, 0);
            var touched = new HashSet<ModelDoc2>();
            foreach (var c in p.Changes.Where(c => c.From.HasValue))
            {
                switch (c.Source)
                {
                    case "dimension":
                        var model = c.Component == null ? doc : SwConnect.ComponentDoc(doc, c.Component);
                        if (model.Parameter(c.Dimension) is Dimension dim)
                        {
                            dim.SetSystemValue3(c.Unit == "deg" ? c.From.Value * Math.PI / 180 : c.From.Value / 1000,
                                (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null);
                            touched.Add(model);
                        }
                        break;
                    case "global":
                        SetGlobal(doc, c.Ref, c.From.Value);
                        touched.Add(doc);
                        break;
                    case "manual":
                        var row = sheet?.Row(c.Target);
                        if (row != null) row.Value = c.From;
                        break;
                }
            }
            progress("Rebuilding", 0, 0);
            Rebuild(doc, touched);
            // Rebuilding can let under-defined components drift; put every one back where it was.
            progress("Putting components back where they were", 0, 0);
            RestoreTransforms(app, doc, transforms);
            return new { errors = Errors(doc) };
        }

        internal static void SetGlobal(ModelDoc2 doc, string name, double value)
        {
            var em = doc.GetEquationMgr();
            for (int i = 0; i < em.GetCount(); i++)
            {
                if (!em.get_GlobalVariable(i)) continue;
                string eq = em.get_Equation(i);
                if (!eq.TrimStart().StartsWith($"\"{name}\"", StringComparison.OrdinalIgnoreCase)) continue;
                em.set_Equation(i, $"\"{name}\" = {value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                em.EvaluateAll();
                return;
            }
            throw new InvalidOperationException($"No global variable \"{name}\".");
        }

        static void Rebuild(ModelDoc2 doc, HashSet<ModelDoc2> touched)
        {
            foreach (var m in touched.Where(m => m != doc))
                m.ForceRebuild3(false);
            doc.ForceRebuild3(false);
            doc.GraphicsRedraw2();
        }

        static object Errors(ModelDoc2 doc) => new { model = ModelDump.FeatureErrors(doc), components = ModelDump.ComponentErrors(doc) };

        static Dictionary<string, double[]> Transforms(ModelDoc2 doc) =>
            doc is AssemblyDoc asm
                ? ((asm.GetComponents(true) as object[]) ?? new object[0]).Cast<Component2>()
                    .Where(c => c.Transform2 != null)
                    .GroupBy(c => c.Name2).ToDictionary(g => g.Key, g => (double[])g.First().Transform2.ArrayData)
                : new Dictionary<string, double[]>();

        static void RestoreTransforms(SldWorks app, ModelDoc2 doc, Dictionary<string, double[]> transforms)
        {
            if (!(doc is AssemblyDoc asm) || transforms == null || transforms.Count == 0) return;
            var math = (MathUtility)app.GetMathUtility();
            bool moved = false;
            foreach (Component2 c in (asm.GetComponents(true) as object[]) ?? new object[0])
            {
                if (c.Transform2 == null || !transforms.TryGetValue(c.Name2, out var t)) continue;
                var cur = (double[])c.Transform2.ArrayData;
                if (cur.Zip(t, (a, b) => Math.Abs(a - b)).Max() < 1e-9) continue;
                c.Transform2 = (MathTransform)math.CreateTransform(t);
                moved = true;
            }
            if (moved) doc.ForceRebuild3(false);
        }
    }
}
