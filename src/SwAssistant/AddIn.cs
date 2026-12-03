using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;

namespace SwAssistant
{
    // The SolidWorks add-in: SolidWorks creates it at start-up (or when ticked in Tools > Add-Ins). Its task pane
    // shows the SwAssistant page, served by SwAssistant.exe (started here if it isn't running).
    [ComVisible(true)]
    [Guid(AddIn.ClassId)]
    [ProgId("SwAssistant.AddIn")]
    public class AddIn : ISwAddin
    {
        public const string ClassId = "6E0C1F7A-4B5D-4C8E-9A2F-3D7B1E5A9C42";
        const string Title = "SwAssistant";

        SldWorks app;
        TaskpaneView pane;
        PaneHost host;

        public bool ConnectToSW(object thisSW, int cookie)
        {
            app = (SldWorks)thisSW;
            app.SetAddinCallbackInfo2(0, this, cookie);
            try
            {
                pane = app.CreateTaskpaneView2(IconPath(), Title);
                host = new PaneHost();
                pane.DisplayWindowFromHandlex64(host.Handle.ToInt64());
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
                app.SendMsgToUser2($"{Title} couldn't open its task pane: {ex.Message}", 0, 0);
            }
            return true;
        }

        public bool DisconnectFromSW()
        {
            try
            {
                pane?.DeleteView();
                host?.Dispose();
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
            }
            if (pane != null) Marshal.ReleaseComObject(pane);
            pane = null;
            app = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return true;
        }

        static string Folder => Path.GetDirectoryName(typeof(AddIn).Assembly.Location);
        static string IconPath() => Path.Combine(Folder, "icon.png");

        public static string DataFolder
        {
            get
            {
                string dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "SwAssistant");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static void Log(string message)
        {
            try { File.AppendAllText(Path.Combine(DataFolder, "addin.log"), $"{DateTime.Now:s} {message}{System.Environment.NewLine}"); } catch { }
        }

        // --- Registration (RegAsm /codebase calls these) --------------------------------------------

        // Only the machine-wide key: RegAsm runs elevated, so HKCU here could be an admin's hive, not the user's.
        // SwAssistant.exe sets the per-user "load at start-up" flag itself (HKCU\Software\SolidWorks\AddInsStartup).
        [ComRegisterFunction]
        static void Register(Type t)
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = hklm.CreateSubKey($@"SOFTWARE\SolidWorks\Addins\{{{ClassId}}}"))
            {
                key.SetValue(null, 0, RegistryValueKind.DWord);
                key.SetValue("Title", Title);
                key.SetValue("Description", "AI assistant for SolidWorks models: parameters, rules and chat.");
            }
        }

        [ComUnregisterFunction]
        static void Unregister(Type t)
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                hklm.DeleteSubKey($@"SOFTWARE\SolidWorks\Addins\{{{ClassId}}}", false);
        }
    }
}
