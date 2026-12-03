using System;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwInspect
{
    static class SwConnect
    {
        // Component2.IsSuppressed() is also true for lightweight components; only a suppressed state counts.
        public static bool Suppressed(Component2 c) => c.GetSuppression2() == (int)swComponentSuppressionState_e.swComponentSuppressed;

        // Pauses or resumes the FeatureManager tree and graphics of every view of a document; resuming redraws.
        public static void SetUpdates(ModelDoc2 doc, bool on)
        {
            doc.FeatureManager.EnableFeatureTree = on;
            for (var v = doc.GetFirstModelView() as ModelView; v != null; v = v.GetNext() as ModelView)
                v.EnableGraphicsUpdate = on;
            if (doc.ActiveView is ModelView active)
                active.EnableGraphicsUpdate = on;
            if (on)
            {
                // A view paused for a long time can stay black until the window itself is repainted.
                doc.GraphicsRedraw2();
                doc.WindowRedraw();
                for (var v = doc.GetFirstModelView() as ModelView; v != null; v = v.GetNext() as ModelView)
                    v.GraphicsRedraw(null);
            }
        }

        // Attaches to the SolidWorks session the user already has open; never starts a new one.
        public static SldWorks Attach()
        {
            try
            {
                return (SldWorks)Marshal.GetActiveObject("SldWorks.Application");
            }
            catch (COMException)
            {
                throw new InvalidOperationException("SolidWorks is not running. Start it and open a part first.");
            }
        }

        public static ModelDoc2 ComponentDoc(ModelDoc2 doc, string componentName)
        {
            var asm = doc as AssemblyDoc ?? throw new InvalidOperationException("The active document is not an assembly.");
            var comp = asm.GetComponentByName(componentName) as Component2
                ?? throw new ArgumentException($"No component named '{componentName}'.");
            // Lightweight components don't expose their model; resolving only changes what is loaded.
            if (comp.GetModelDoc2() == null)
                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            return comp.GetModelDoc2() as ModelDoc2
                ?? throw new InvalidOperationException(
                    $"'{componentName}' could not be loaded (state {(swComponentSuppressionState_e)comp.GetSuppression2()}).");
        }

        public static ModelDoc2 ActiveDoc(SldWorks app)
        {
            var doc = (ModelDoc2)app.ActiveDoc;
            if (doc == null)
                throw new InvalidOperationException("No document is open in SolidWorks.");
            return doc;
        }
    }
}
