using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Locc.Tooling
{
    // Keep an independent termination handle even if the provider is a short-lived wrapper.
    internal sealed class HeadlessProcessGroup : IDisposable
    {
        private readonly Process _leader;
        private readonly SafeFileHandle? _job;
        private int _stopped;

        internal HeadlessProcessGroup(Process leader)
        {
            _leader = leader;
            if (OperatingSystem.IsWindows())
            {
                _job = CreateJobObjectW(IntPtr.Zero, null);
                if (_job.IsInvalid || !AssignProcessToJobObject(_job, leader.SafeHandle))
                {
                    _job.Dispose();
                    leader.Kill();
                    throw new ProjectError("E-AI-CLI", "Cannot isolate the AI CLI in a Windows job.");
                }
            }
        }

        internal static void Prepare(ProcessStartInfo info)
        {
            var host = Environment.ProcessPath!;
            var entry = Assembly.GetEntryAssembly();
            if (entry?.GetName().Name != "locc")
            {
                throw new ProjectError("E-AI-CLI", "Use the locc CLI to start a local AI process.");
            }
            info.ArgumentList.Insert(0, info.FileName);
            info.ArgumentList.Insert(0, "--locc-ai-worker");
            if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                info.ArgumentList.Insert(0, entry.Location);
            }
            info.FileName = host;
        }

        internal async Task WaitAsync()
        {
            await _leader.WaitForExitAsync().ConfigureAwait(false);
            Stop();
        }

        internal void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return;
            }
            if (_job != null)
            {
                TerminateJobObject(_job, 1);
                return;
            }
            const int SigKill = 9;
            if (KillProcessGroup(_leader.Id, SigKill) == 0 || _leader.HasExited)
            {
                return;
            }
            // Cancellation can precede setpgid in the new process.
            try
            {
                _leader.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process has already exited.
            }
        }

        public void Dispose()
        {
            Stop();
            _job?.Dispose();
        }

        [DllImport("libc", EntryPoint = "killpg")]
        private static extern int KillProcessGroup(int group, int signal);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

        [DllImport("kernel32.dll")]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    }
}
