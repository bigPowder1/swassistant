using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using SwAssistant.Common;

namespace SwAssistantTray
{
    // SwAssistant.exe
    //   (no arguments)       start SwAssistant and open its window (or, if it's already running, bring the window up)
    //   --background         start without opening the window (Windows start-up, the SolidWorks add-in)
    //   --quit               stop a running SwAssistant and wait for it (the installer and uninstaller use this)
    //   --register-addin     register the SolidWorks add-in for this PC (needs admin; started elevated by the tray)
    //   --unregister-addin   remove that registration (needs admin)
    static class Program
    {
        const string MutexName = @"Local\SwAssistant.Tray";
        public const string OpenSignal = @"Local\SwAssistant.Open", QuitSignal = @"Local\SwAssistant.Quit", UpdateSignal = @"Local\SwAssistant.Update";

        [STAThread]
        static int Main(string[] args)
        {
            bool Has(string a) => args.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));
            if (Has("--register-addin")) return AddIn.RegisterElevated(true);
            if (Has("--unregister-addin")) return AddIn.RegisterElevated(false);
            if (Has("--quit"))
            {
                Signal(QuitSignal);
                // Also a server left running without the tray (e.g. after a crash of the tray itself).
                Server.StopAny();
                // Wait (up to 15 s) for the running copy to exit, so an installer can replace its files.
                try
                {
                    using (var running = new Mutex(false, MutexName))
                        if (running.WaitOne(15000)) running.ReleaseMutex();
                }
                catch (AbandonedMutexException) { }
                return 0;
            }

            using (var single = new Mutex(true, MutexName, out bool first))
            {
                if (!first)
                {
                    // Already running: that copy brings its window up.
                    if (!Has("--background")) Signal(OpenSignal);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Tray(openWindow: !Has("--background")));
                return 0;
            }
        }

        static void Signal(string name)
        {
            try { using (var e = EventWaitHandle.OpenExisting(name)) e.Set(); } catch (WaitHandleCannotBeOpenedException) { }
        }
    }
}
