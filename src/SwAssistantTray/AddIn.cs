using System;
using System.Diagnostics;
using System.IO;
using SwAssistant.Common;

namespace SwAssistantTray
{
    // SwAssistant.exe --register-addin / --unregister-addin, started elevated by AppSettings.TurnAddIn: RegAsm
    // registers the add-in's COM class, and its [ComRegisterFunction] writes SolidWorks' HKLM add-in key.
    static class AddIn
    {
        public static int RegisterElevated(bool register)
        {
            string regasm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe");
            if (!File.Exists(regasm)) { Server.Log("RegAsm.exe (64-bit .NET Framework 4) not found."); return 3; }
            if (!File.Exists(AppSettings.AddInDll)) { Server.Log($"Add-in not found: {AppSettings.AddInDll}"); return 4; }
            var psi = new ProcessStartInfo(regasm, $"{(register ? "/codebase" : "/unregister")} /silent \"{AppSettings.AddInDll}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                Server.Log($"RegAsm {(register ? "register" : "unregister")}: exit {p.ExitCode} {output.Trim()}");
                return p.ExitCode;
            }
        }
    }
}
