using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    // A whole-assembly survey: every component (file, configuration, colour, box, hierarchy) and,
    // once per file, its feature tree and any references to other files.
    static class ModelMap
    {
        public static object Map(ModelDoc2 doc)
        {
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
            var comps = ((asm.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>().ToList();

            var components = comps.Select(c =>
            {
                var box = c.GetBox(false, false) as double[];
                var model = SwConnect.Suppressed(c) ? null : c.GetModelDoc2() as ModelDoc2;
                return new
                {
                    name = c.Name2,
                    parent = c.GetParent()?.Name2,
                    file = Path.GetFileName(c.GetPathName()),
                    configuration = c.ReferencedConfiguration,
                    suppressed = SwConnect.Suppressed(c),
                    isVirtual = c.IsVirtual,
                    patternInstance = c.IsPatternInstance(),
                    fixedInPlace = c.IsFixed(),
                    colour = Colour(c.GetMaterialPropertyValues2((int)swInConfigurationOpts_e.swThisConfiguration, null))
                        ?? Colour(model?.MaterialPropertyValues)
                        ?? BodyColour(model),
                    boxMm = box?.Select(v => Math.Round(v * 1000, 1)).ToArray(),
                };
            }).ToList();

            var files = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in comps.Where(c => !SwConnect.Suppressed(c)))
            {
                string key = c.GetPathName() + "|" + c.ReferencedConfiguration;
                if (files.ContainsKey(key))
                    continue;
                if (c.GetModelDoc2() == null)
                    c.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                if (!(c.GetModelDoc2() is ModelDoc2 model))
                    continue;
                var dump = ModelDump.Dump(model);
                dump["externalReferences"] = ExternalRefs(model);
                files[key] = dump;
            }

            return new
            {
                assembly = doc.GetTitle(),
                assemblyFeatures = ModelDump.Dump(doc)["features"],
                assemblyEquations = ModelDump.Dump(doc)["equations"],
                components,
                files,
            };
        }

        // Saves the current view of the active document (or a component's own model) as an image.
        // Like Image, but zooms to a box given in assembly coordinates (mm).
        public static object ImageBox(ModelDoc2 doc, string path, string view, double[] boxMm)
        {
            doc.ShowNamedView2(view, -1);
            var b = boxMm.Select(v => v / 1000).ToArray();
            doc.ViewZoomTo2(b[0], b[1], b[2], b[3], b[4], b[5]);
            doc.GraphicsRedraw2();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            int e = 0, w = 0;
            bool ok = doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, ref e, ref w);
            return new { ok, path, view, errors = e };
        }

        public static object Image(SldWorks app, ModelDoc2 doc, string path, string view, string componentName)
        {
            var target = doc;
            if (componentName != null)
            {
                var model = SwConnect.ComponentDoc(doc, componentName);
                int err = 0, warn = 0;
                target = app.OpenDoc6(model.GetPathName(), model.GetType(), (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    model.ConfigurationManager.ActiveConfiguration.Name, ref err, ref warn);
                app.ActivateDoc3(target.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
            }
            target.ShowNamedView2(view, -1);
            target.ViewZoomtofit2();
            target.GraphicsRedraw2();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            int e = 0, w = 0;
            bool ok = target.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, ref e, ref w);
            if (componentName != null)
            {
                int err = 0;
                app.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
            }
            return new { ok, path, view, errors = e, warnings = w };
        }

        static object ExternalRefs(ModelDoc2 model)
        {
            var list = new List<object>();
            for (var f = (Feature)model.FirstFeature(); f != null; f = (Feature)f.GetNextFeature())
            {
                foreach (var feat in new[] { f }.Concat(SubFeatures(f)))
                {
                    if (feat.ListExternalFileReferencesCount() == 0)
                        continue;
                    feat.ListExternalFileReferences2(out object models, out object _, out object _, out object dataTypes,
                        out object statuses, out object refEntities, out object _, out int _, out string _);
                    var m = (models as object[])?.Select(x => Path.GetFileName(x?.ToString())).ToArray() ?? new string[0];
                    var d = (dataTypes as object[])?.Select(x => x?.ToString()).ToArray() ?? new string[0];
                    var r = (refEntities as object[])?.Select(x => x?.ToString()).ToArray() ?? new string[0];
                    var s = (statuses as int[]) ?? (statuses as object[])?.Select(Convert.ToInt32).ToArray() ?? new int[0];
                    for (int i = 0; i < m.Length; i++)
                        list.Add(new
                        {
                            feature = feat.Name,
                            model = m[i],
                            dataType = d.ElementAtOrDefault(i),
                            entity = r.ElementAtOrDefault(i),
                            status = ((swExternalReferenceStatus_e)s.ElementAtOrDefault(i)).ToString(),
                        });
                }
            }
            return list;
        }

        static IEnumerable<Feature> SubFeatures(Feature f)
        {
            for (var sub = (Feature)f.GetFirstSubFeature(); sub != null; sub = (Feature)sub.GetNextSubFeature())
                yield return sub;
        }

        static string Colour(object values)
        {
            var v = values as double[];
            if (v == null || v.Length < 3 || v[0] < 0)
                return null;
            return $"#{(int)(v[0] * 255):X2}{(int)(v[1] * 255):X2}{(int)(v[2] * 255):X2}";
        }

        static string BodyColour(ModelDoc2 model)
        {
            if (!(model is PartDoc part))
                return null;
            var bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            return bodies?.Cast<Body2>().Select(b => Colour(b.MaterialPropertyValues2)).FirstOrDefault(c => c != null);
        }
    }
}
