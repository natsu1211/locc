#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Locc.Uni
{
    internal static class LocSourceProcess
    {
        internal static Task<XElement> RunAsync(ProcessStartInfo command, string? input)
        {
            return Task.Run(() => Run(command, input));
        }

        private static XElement Run(ProcessStartInfo start, string? input)
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            var sending = input == null ? Task.CompletedTask : SendAsync(process.StandardInput.BaseStream, input);
            if (!process.WaitForExit(120000))
            {
                process.Kill();
                throw new InvalidOperationException("Timed out running locc.");
            }
            var report = output.GetAwaiter().GetResult();
            var error = errors.GetAwaiter().GetResult();
            if (process.ExitCode == 0)
            {
                sending.GetAwaiter().GetResult();
            }
            if (string.IsNullOrWhiteSpace(report))
            {
                throw new InvalidDataException(error.Length == 0 ? LocUi.InvalidSourceResponse : error);
            }

            // Nonzero exits carry the compiler's field locations and conflict codes on stdout.
            return LocSourceCodec.Read(report);
        }

        private static async Task SendAsync(Stream stream, string input)
        {
            using (stream)
            {
                var bytes = Encoding.UTF8.GetBytes(input);
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
        }
    }
}
