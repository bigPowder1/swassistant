using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;

namespace SwInspect
{
    static class Program
    {
        const string Usage =
            "Usage:\n" +
            "  SwInspect dump [component]            dump the active document (or a component's model) as JSON\n" +
            "  SwInspect errors                       feature errors in the assembly and inside every component\n" +
            "  SwInspect mates [name ...]             describe assembly mates (all, or the named ones)\n" +
            "  SwInspect faces <component> <feature>  list a component feature's faces in assembly coordinates\n" +
            "  SwInspect feature <component|-> <name> explain one feature/sketch (references, broken relations)\n" +
            "  SwInspect trymove <dx> <dy> <dz> <component ...>\n" +
            "                                         move components (mm), rebuild, report errors, then restore\n" +
            "  SwInspect move <dx> <dy> <dz> <component ...>\n" +
            "                                         same, but keep the move (does not save)\n" +
            "  SwInspect export <json>                tessellate every component for rendering\n" +
            "  SwInspect sketchgeo <comp|-> <sketch>  sketch segments/relations/dims with assembly coordinates\n" +
            "  SwInspect map                          survey every component and part file in the assembly\n" +
            "  SwInspect docs                         list the documents SolidWorks has open (and which have a window)\n" +
            "  SwInspect redraw                       turn graphics updates back on in every open window\n" +
            "  SwInspect comps                        each component's suppression/load state and whether its file exists\n" +
            "  SwInspect image <png> <view> [comp]    save a view (*Isometric, *Front, ...) of the model or a component\n" +
            "  SwInspect imagebox <png> <view> <x1 y1 z1 x2 y2 z2>  zoomed view of a region (assembly mm)\n" +
            "  SwInspect serve [--port=8765] [--no-browser]   start the SwAssistant web UI\n" +
            "  SwInspect snapshot <file>              save every top-level component position to a file\n" +
            "  SwInspect restore <file>               put components back where a snapshot recorded them\n" +
            "  SwInspect flex <dim> <v1> [v2 ...]     set a dimension to each value (document units),\n" +
            "                                         rebuild, report errors, then restore it";

        [STAThread]
        static int Main(string[] args)
        {
            // Feature names often contain symbols like Ø; the default OEM code page mangles them.
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            // Anything that escapes goes to stderr, which the tray app keeps in the log folder.
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Console.Error.WriteLine($"{DateTime.Now:s} crashed: {e.ExceptionObject}");
            // Background SolidWorks calls nobody waited for (scans while SolidWorks is closed, say): one line each.
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                var inner = e.Exception.Flatten().InnerExceptions;
                bool expected = inner.All(x => x is InvalidOperationException && x.Message.StartsWith("SolidWorks is not running"));
                if (!expected) Console.Error.WriteLine($"{DateTime.Now:s} background task failed: {e.Exception.Flatten()}");
                e.SetObserved();
            };
            string command = args.FirstOrDefault() ?? "dump";
            JsonConvert.DefaultSettings = () => new JsonSerializerSettings { FloatFormatHandling = FloatFormatHandling.String };
            if (command == "serve")
            {
                // serve [--port=8765] [--no-browser]
                string Opt(string key, string def) => args.FirstOrDefault(a => a.StartsWith($"--{key}="))?.Substring(key.Length + 3) ?? def;
                int port = int.Parse(Opt("port", "8765"));
                var server = new Server.WebServer(port);
                if (!args.Contains("--no-browser"))
                    System.Threading.Tasks.Task.Delay(1500).ContinueWith(_ => System.Diagnostics.Process.Start($"http://localhost:{server.Port}/"));
                server.Run();
                return 0;
            }
            try
            {
                var app = SwConnect.Attach();
                if (command == "activate" && args.Length == 2)
                {
                    int ae = 0;
                    var activated = app.ActivateDoc3(args[1], false, (int)SolidWorks.Interop.swconst.swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ae);
                    Console.WriteLine(JsonConvert.SerializeObject(new { activated = ((ModelDoc2)app.ActiveDoc)?.GetTitle(), error = ae }));
                    return activated == null ? 1 : 0;
                }
                var doc = SwConnect.ActiveDoc(app);
                object result;
                switch (command)
                {
                    case "dump":
                        result = ModelDump.Dump(args.Length > 1 ? SwConnect.ComponentDoc(doc, args[1]) : doc);
                        break;
                    case "errors":
                        result = new { assembly = ModelDump.FeatureErrors(doc), components = ModelDump.ComponentErrors(doc) };
                        break;
                    case "mates":
                        result = MateReport.Run(doc, args.Skip(1).ToList());
                        break;
                    case "export" when args.Length == 2:
                        result = MeshExport.Export(doc, args[1]);
                        break;
                    case "sketchgeo" when args.Length == 3:
                        result = SketchGeometry.Run(app, doc, args[1], args[2]);
                        break;
                    case "setdim" when args.Length == 4:
                    {
                        var model = args[1] == "-" ? doc : SwConnect.ComponentDoc(doc, args[1]);
                        var dim = model.Parameter(args[2]) as Dimension ?? throw new ArgumentException($"No dimension '{args[2]}'.");
                        double before = dim.GetUserValueIn(model);
                        int status = dim.SetUserValueIn2(model, double.Parse(args[3], CultureInfo.InvariantCulture), (int)SolidWorks.Interop.swconst.swSetValueInConfiguration_e.swSetValue_InAllConfigurations);
                        model.ForceRebuild3(false);
                        doc.ForceRebuild3(false);
                        result = new { dimension = args[2], before, after = dim.GetUserValueIn(model), status, errors = ModelDump.FeatureErrors(doc) };
                        break;
                    }
                    case "asmfeatures":
                        result = AsmFeatureProbe.Run(doc);
                        break;
                    case "activate" when args.Length == 2:
                    {
                        int err = 0;
                        app.ActivateDoc3(args[1], false, (int)SolidWorks.Interop.swconst.swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
                        result = new { active = ((ModelDoc2)app.ActiveDoc)?.GetTitle(), error = err };
                        break;
                    }
                    case "closetitle" when args.Length == 2:
                    {
                        // Closes one open document by its window title, without saving (for scratch parts).
                        app.CloseDoc(args[1]);
                        result = new { closed = args[1] };
                        break;
                    }
                    case "closeprefix" when args.Length == 2:
                    {
                        // Closes every open document belonging to a variant (file name starts with the prefix, or virtual part of it).
                        var closed = new List<string>();
                        for (int pass = 0; pass < 3; pass++)
                            foreach (ModelDoc2 d in (app.GetDocuments() as object[]) ?? new object[0])
                            {
                                string file = System.IO.Path.GetFileName(d.GetPathName() ?? "");
                                if (file.StartsWith(args[1], StringComparison.OrdinalIgnoreCase) || file.Contains("^" + args[1]))
                                {
                                    closed.Add(file);
                                    app.CloseDoc(file);
                                }
                            }
                        result = new { closed = closed.Distinct().ToList() };
                        break;
                    }
                    case "deps" when args.Length == 2:
                        // References stored in a file on disk (not opened): pairs of name, path.
                        result = app.GetDocumentDependencies2(args[1], false, true, false);
                        break;
                    case "docs":
                        // Documents SolidWorks has loaded; 'window' is true for those open in their own tab.
                        result = ((app.GetDocuments() as object[]) ?? new object[0]).Cast<ModelDoc2>()
                            .Select(d => new
                            {
                                title = d.GetTitle(), path = d.GetPathName(), type = d.GetType(), window = d.Visible,
                                readOnly = d.IsOpenedReadOnly(),
                                fileReadOnly = System.IO.File.Exists(d.GetPathName()) && new System.IO.FileInfo(d.GetPathName()).IsReadOnly,
                            }).ToList();
                        break;
                    case "comps":
                    {
                        // Each component's load state as SolidWorks reports it (why a scan can't see a part).
                        var asm = (AssemblyDoc)doc;
                        result = ((asm.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>().Select(c => new
                        {
                            name = c.Name2,
                            state = ((SolidWorks.Interop.swconst.swComponentSuppressionState_e)c.GetSuppression2()).ToString(),
                            suppressed = c.IsSuppressed(),
                            loaded = c.GetModelDoc2() != null,
                            path = c.GetPathName(),
                            fileExists = System.IO.File.Exists(c.GetPathName()),
                        }).ToList();
                        break;
                    }
                    case "viewstate":
                        // Per open window: graphics updates, frame/visibility, active display state, hidden components.
                        result = ((app.GetDocuments() as object[]) ?? new object[0]).Cast<ModelDoc2>().Where(d => d.Visible).Select(d =>
                        {
                            var views = new List<object>();
                            for (var v = d.GetFirstModelView() as ModelView; v != null; v = v.GetNext() as ModelView)
                                views.Add(new { graphics = v.EnableGraphicsUpdate, displayMode = v.DisplayMode, scale = v.Scale2 });
                            var comps = d is AssemblyDoc a ? ((a.GetComponents(false) as object[]) ?? new object[0]).Cast<Component2>().ToList() : new List<Component2>();
                            return (object)new
                            {
                                title = d.GetTitle(),
                                active = ((ModelDoc2)app.ActiveDoc)?.GetTitle() == d.GetTitle(),
                                tree = d.FeatureManager.EnableFeatureTree,
                                commandInProgress = app.CommandInProgress,
                                displayState = (d.ConfigurationManager.ActiveConfiguration?.GetDisplayStates() as object[])?.FirstOrDefault(),
                                views,
                                components = comps.Count,
                                hidden = comps.Count(c => c.Visible == (int)SolidWorks.Interop.swconst.swComponentVisibilityState_e.swComponentHidden),
                                suppressed = comps.Count(SwConnect.Suppressed),
                            };
                        }).ToList();
                        break;
                    case "redraw":
                        // Turns graphics and tree updates back on in every open window (after an interrupted build).
                        app.CommandInProgress = false;
                        result = ((app.GetDocuments() as object[]) ?? new object[0]).Cast<ModelDoc2>().Where(d => d.Visible)
                            .Select(d => { SwConnect.SetUpdates(d, true); return d.GetTitle(); }).ToList();
                        break;
                    case "closedoc" when args.Length == 2:
                        app.CloseDoc(args[1]);
                        result = new { closed = args[1], active = ((ModelDoc2)app.ActiveDoc)?.GetTitle() };
                        break;
                    case "compstate" when args.Length == 2:
                    {
                        var c = ((AssemblyDoc)doc).GetComponentByName(args[1]) as Component2 ?? throw new ArgumentException("no such component");
                        var before = new { suppressed = c.IsSuppressed(), state = ((SolidWorks.Interop.swconst.swComponentSuppressionState_e)c.GetSuppression2()).ToString(), path = c.GetPathName(), exists = System.IO.File.Exists(c.GetPathName()) };
                        int r = c.SetSuppression2((int)SolidWorks.Interop.swconst.swComponentSuppressionState_e.swComponentFullyResolved);
                        result = new { before, setResult = ((SolidWorks.Interop.swconst.swSuppressionError_e)r).ToString(), after = ((SolidWorks.Interop.swconst.swComponentSuppressionState_e)c.GetSuppression2()).ToString() };
                        break;
                    }
                    case "map":
                        result = ModelMap.Map(doc);
                        break;
                    case "imagebox" when args.Length == 9:
                        result = ModelMap.ImageBox(doc, args[1], args[2],
                            args.Skip(3).Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray());
                        break;
                    case "image" when args.Length >= 3:
                        result = ModelMap.Image(app, doc, args[1], args[2], args.ElementAtOrDefault(3));
                        break;
                    case "snapshot" when args.Length == 2:
                        result = Snapshot.Save(doc, args[1]);
                        break;
                    case "restore" when args.Length == 2:
                        result = Snapshot.Restore(app, doc, args[1]);
                        break;
                    case "feature" when args.Length == 3:
                        result = SketchReport.Run(doc, args[1], args[2]);
                        break;
                    case "section" when args.Length >= 3:
                        result = SectionProbe.Run(app, doc, args[1], args.Skip(2).Select(v => double.Parse(v, CultureInfo.InvariantCulture)));
                        break;
                    case "build" when args.Length == 2:
                        result = PartBuilder.Run(app, args[1]);
                        break;
                    case "drawing" when args.Length == 2:
                        result = DrawingBuilder.Run(app, args[1]);
                        break;
                    case "reload":
                        // File > Reload: discards what is in memory and reads the saved file again.
                        result = new { title = doc.GetTitle(), modifiedBefore = doc.GetSaveFlag(), status = (SolidWorks.Interop.swconst.swComponentReloadError_e)doc.ReloadOrReplace(false, doc.GetPathName(), true) };
                        break;
                    case "bodyinfo":
                        result = new
                        {
                            title = doc.GetTitle(),
                            modified = doc.GetSaveFlag(),
                            bodies = ((object[])((PartDoc)doc).GetBodies2((int)SolidWorks.Interop.swconst.swBodyType_e.swSolidBody, true) ?? new object[0])
                                .Cast<Body2>().Select(b => new { b.Name, faces = b.GetFaceCount(), edges = b.GetEdgeCount(), volumeMm3 = Math.Round(((double[])b.GetMassProperties(1.0))[3] * 1e9, 1), boxMm = ((double[])b.GetBodyBox()).Select(v => Math.Round(v * 1000, 3)).ToArray() }).ToList(),
                        };
                        break;
                    case "bodyprobe":
                        result = BodyProbe.Run(doc);
                        break;
                    case "faces" when args.Length == 3:
                        result = FaceReport.Run(doc, args[1], args[2]);
                        break;
                    case "trymove" when args.Length >= 5:
                    case "move" when args.Length >= 5:
                        var delta = args.Skip(1).Take(3).Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                        result = command == "move"
                            ? TryMove.Apply(app, doc, delta, args.Skip(4).ToList())
                            : TryMove.Run(app, doc, delta, args.Skip(4).ToList());
                        break;
                    case "flexvar" when args.Length >= 3:
                        result = Flex.RunGlobal(doc, args[1], args.Skip(2).Select(v => double.Parse(v, CultureInfo.InvariantCulture)));
                        break;
                    case "flex" when args.Length >= 3:
                        var values = args.Skip(2).Select(a => double.Parse(a, CultureInfo.InvariantCulture));
                        result = Flex.Run(doc, args[1], values);
                        break;
                    default:
                        Console.Error.WriteLine(Usage);
                        return 2;
                }
                Console.WriteLine(JsonConvert.SerializeObject(result, Formatting.Indented));
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}");
                return 1;
            }
        }
    }
}
