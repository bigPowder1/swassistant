using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect.Assistant
{
    // Everything the AI (and the parameter sheet) can see about the active model: every dimension in it and
    // in each part or sub-assembly it uses (once per file), global variables, equations, configurations,
    // custom properties and mates. Values are millimetres and degrees, whatever the document's units.
    public sealed class ModelScan
    {
        public string Title, Path, Type, Units, ActiveConfiguration;
        public List<string> Configurations = new List<string>();
        public int Components, Files, Mates;
        // Components SolidWorks hasn't loaded (suppressed, or the assembly is open in Large Design Review /
        // view-only), so their dimensions can't be read. Mode names how it was opened when that's the cause.
        public int Unloaded;
        public string Mode;
        public List<ScanDimension> Dimensions = new List<ScanDimension>();
        public List<ScanEquation> Equations = new List<ScanEquation>();
        public Dictionary<string, string> Properties = new Dictionary<string, string>();
        public DateTime Scanned = DateTime.Now;

        public object Counts => new
        {
            dimensions = Dimensions.Count,
            drivingDimensions = Dimensions.Count(d => !d.Driven),
            equations = Equations.Count,
            globals = Equations.Count(e => e.Global),
            configurations = Configurations.Count,
            mates = Mates,
            components = Components,
            files = Files,
            unloaded = Unloaded,
            properties = Properties.Count,
        };

        public ScanDimension Find(string id) =>
            Dimensions.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

        public static ModelScan Run(ModelDoc2 doc)
        {
            var scan = new ModelScan
            {
                Title = doc.GetTitle(),
                Path = doc.GetPathName(),
                Type = TypeName(doc),
                Units = ((swLengthUnit_e)doc.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swUnitsLinear)).ToString().Replace("sw", "").ToLowerInvariant(),
                ActiveConfiguration = (doc.GetActiveConfiguration() as Configuration)?.Name,
                Configurations = ((doc.GetConfigurationNames() as object[]) ?? new object[0]).Cast<string>().ToList(),
            };
            scan.Read(doc, null, doc.GetPathName());
            scan.Equations = ReadEquations(doc);
            scan.Properties = ReadProperties(doc);

            if (doc is AssemblyDoc asm)
            {
                var comps = ((asm.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>().ToList();
                scan.Components = comps.Count;
                scan.Mode = asm.GetLargeDesignReviewState() != (int)swLargeDesignReviewState_e.swLargeDesignReviewState_None ? "Large Design Review" : doc.IsOpenedViewOnly() ? "view only" : null;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { doc.GetPathName() };
                scan.Unloaded = comps.Count(SwConnect.Suppressed);
                foreach (var c in comps.Where(c => !SwConnect.Suppressed(c)))
                {
                    string file = c.GetPathName();
                    if (!seen.Add(file + "|" + c.ReferencedConfiguration))
                        continue;
                    if (c.GetModelDoc2() == null)
                        c.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                    if (c.GetModelDoc2() is ModelDoc2 model)
                        scan.Read(model, c.Name2, file);
                    else
                        scan.Unloaded++;
                }
                scan.Files = seen.Count;
            }
            return scan;
        }

        public static string TypeName(ModelDoc2 doc) =>
            doc is AssemblyDoc ? "assembly" : doc is PartDoc ? "part" : doc is DrawingDoc ? "drawing" : "document";

        // Dimensions of one document; component is the instance they're reached through (null: the active doc).
        void Read(ModelDoc2 doc, string component, string file)
        {
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                AddDimensions(doc, f, null, component, file);
                for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                {
                    AddDimensions(doc, sub, f, component, file);
                    if (component == null && f.GetTypeName2() == "MateGroup")
                        Mates++;
                }
            }
        }

        void AddDimensions(ModelDoc2 doc, Feature f, Feature parent, string component, string file)
        {
            for (var dd = (DisplayDimension)f.GetFirstDisplayDimension(); dd != null; dd = (DisplayDimension)f.GetNextDisplayDimension(dd))
            {
                if (!(dd.GetDimension2(0) is Dimension d))
                    continue;
                var type = (swDimensionParamType_e)d.GetType();
                if (type != swDimensionParamType_e.swDimensionParamTypeDoubleLinear && type != swDimensionParamType_e.swDimensionParamTypeDoubleAngular)
                    continue;
                bool angular = type == swDimensionParamType_e.swDimensionParamTypeDoubleAngular;
                string name = d.Name + "@" + f.Name;
                Dimensions.Add(new ScanDimension
                {
                    Id = component == null ? name : name + "@" + component,
                    Name = name,
                    Component = component,
                    File = System.IO.Path.GetFileName(file),
                    Feature = parent != null && parent.GetTypeName2() != "MateGroup" ? parent.Name + " / " + f.Name : f.Name,
                    FeatureType = f.GetTypeName2(),
                    Value = Math.Round(d.SystemValue * (angular ? 180 / Math.PI : 1000), 6),
                    Unit = angular ? "deg" : "mm",
                    Driven = d.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriven,
                    Suppressed = f.IsSuppressed(),
                    Mate = component == null && parent?.GetTypeName2() == "MateGroup",
                });
            }
        }

        static List<ScanEquation> ReadEquations(ModelDoc2 doc)
        {
            var list = new List<ScanEquation>();
            var em = doc.GetEquationMgr();
            if (em == null)
                return list;
            for (int i = 0; i < em.GetCount(); i++)
            {
                string text = em.get_Equation(i);
                var m = Regex.Match(text ?? "", "^\\s*\"([^\"]+)\"\\s*=");
                list.Add(new ScanEquation
                {
                    Index = i,
                    Text = text,
                    Value = em.get_Value(i),
                    Global = em.get_GlobalVariable(i),
                    Name = m.Success ? m.Groups[1].Value : null,
                });
            }
            return list;
        }

        static Dictionary<string, string> ReadProperties(ModelDoc2 doc)
        {
            var result = new Dictionary<string, string>();
            var pm = doc.Extension.get_CustomPropertyManager("");
            foreach (string name in (pm?.GetNames() as object[]) ?? new object[0])
            {
                pm.Get6(name, false, out string _, out string resolved, out bool _, out bool _);
                result[name] = resolved;
            }
            return result;
        }
    }

    public sealed class ScanDimension
    {
        // Id: "D1@Sketch3" in the active document, "D1@Sketch3@Part1-1" in a component.
        public string Id, Name, Component, File, Feature, FeatureType, Unit;
        public double Value;
        public bool Driven, Suppressed, Mate;
    }

    public sealed class ScanEquation
    {
        public int Index;
        public string Text, Name;
        public double Value;
        public bool Global;
    }
}
