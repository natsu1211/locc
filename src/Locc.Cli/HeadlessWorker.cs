using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Locc.Cli
{
    // A local launcher can exit while a descendant still owns its pipes. Join the group before it can fork.
    internal static class HeadlessWorker
    {
        internal static int Run(string[] args)
        {
            if (!Console.IsInputRedirected || !Path.IsPathFullyQualified(args[1]))
            {
                return 1;
            }
            if (!OperatingSystem.IsWindows() && SetProcessGroup(0, 0) != 0)
            {
                return 1;
            }
            // On Windows the parent assigns this process to the job before releasing the first byte.
            if (Console.OpenStandardInput().ReadByte() != 1)
            {
                return 1;
            }
            var start = new ProcessStartInfo(args[1]) { UseShellExecute = false, CreateNoWindow = true };
            for (var i = 2; i < args.Length; i++)
            {
                start.ArgumentList.Add(args[i]);
            }
            try
            {
                using var tool = Process.Start(start)!;
                tool.WaitForExit();
                return tool.ExitCode;
            }
            catch (Win32Exception)
            {
                return 1;
            }
        }

        [DllImport("libc", EntryPoint = "setpgid")]
        private static extern int SetProcessGroup(int pid, int group);
    }
}
