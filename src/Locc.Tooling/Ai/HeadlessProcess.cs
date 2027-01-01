using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    internal static class HeadlessProcess
    {
        private const int OutputLimit = 4 * 1024 * 1024;

        private static readonly UTF8Encoding s_utf8 = new UTF8Encoding(false, true);

        private static readonly string[] s_inherited =
        {
            "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "USER", "LOGNAME", "SystemRoot", "SHELL",
            "LANG", "LC_ALL", "TMPDIR", "TEMP", "TMP", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_RUNTIME_DIR",
            "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy", "SSL_CERT_FILE"
        };

        internal static ProcessStartInfo Create(HeadlessInstallation tool, string directory)
        {
            var info = new ProcessStartInfo(tool.Executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = directory,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false)
            };
            // In particular, never pass through API keys or service/agent endpoint overrides.
            info.Environment.Clear();
            info.Environment["PATH"] = tool.SearchPath;
            foreach (var key in s_inherited)
            {
                Inherit(info, key);
            }
            if (tool.Id == "codex")
            {
                Inherit(info, "CODEX_HOME");
            }
            else if (tool.Id == "claude-code")
            {
                Inherit(info, "CLAUDE_CONFIG_DIR");
            }
            return info;
        }

        private static void Inherit(ProcessStartInfo info, string key)
        {
            var value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(value))
            {
                info.Environment[key] = value;
            }
        }

        internal static async Task<(int Code, string Output, string Error)> RunAsync(ProcessStartInfo info, string input,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            HeadlessProcessGroup.Prepare(info);
            using var process = new Process { StartInfo = info };
            try
            {
                process.Start();
            }
            catch (Win32Exception)
            {
                throw new ProjectError("E-AI-TOOL", "Unable to launch the configured AI CLI. Check its installation.");
            }

            using var group = new HeadlessProcessGroup(process);
            using var stop = token.Register(group.Stop);
            var output = ReadAsync(process.StandardOutput.BaseStream, s_utf8, group, token);
            var errors = ReadAsync(process.StandardError.BaseStream, Encoding.UTF8, group, token);
            try
            {
                var send = SendAsync(process.StandardInput, input, token);
                await Task.WhenAll(send, output, errors, group.WaitAsync()).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return (process.ExitCode, await output, await errors);
            }
            catch (DecoderFallbackException)
            {
                throw new ProjectError("E-AI-CLI", "The AI CLI response is not valid UTF-8.");
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                throw new ProjectError("E-AI-CLI", "The AI CLI closed a pipe or exceeded the output limit.");
            }
        }

        private static async Task SendAsync(StreamWriter writer, string input, CancellationToken token)
        {
            using (writer)
            {
                writer.BaseStream.WriteByte(1);
                await writer.WriteAsync(input.AsMemory(), token).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadAsync(Stream stream, Encoding encoding, HeadlessProcessGroup group, CancellationToken token)
        {
            var buffer = new byte[16384];
            using var output = new MemoryStream();
            int count;
            while ((count = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > OutputLimit)
                {
                    group.Stop();
                    throw new IOException("Output limit exceeded.");
                }
                output.Write(buffer, 0, count);
            }
            return encoding.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
    }
}
