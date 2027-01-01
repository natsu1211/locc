using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Locc.Uni
{
    internal static class LocStudio
    {
        [Serializable]
        private sealed class Startup
        {
            public bool success = false;
            public string url = "";
        }

        private static Process s_process;
        private static (string Project, string Cli, string Dotnet) s_owner;
        private static string s_session;

        static LocStudio()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
        }

        internal static bool Running => s_process != null && !s_process.HasExited;

        internal static string MessageAddress(LocSettings settings, string id)
        {
            var uuid = Guid.Parse(id);
            return MessageAddress(Start(settings), uuid);
        }

        private static string MessageAddress(string session, Guid message)
        {
            return session.Insert(session.IndexOf('#'), "?message=" + message.ToString("D"));
        }

        internal static string Start(LocSettings settings)
        {
            var owner = (Path.GetFullPath(settings.Project), settings.Cli, settings.Dotnet);
            if (Running && owner == s_owner)
            {
                return s_session;
            }

            Stop();
            s_process = LocCliBridge.Start(settings, "studio", "--lifetime", "stdin");
            try
            {
                // Do not relay process output to Unity. The first line contains the session token.
                s_process.BeginErrorReadLine();
                var startup = s_process.StandardOutput.ReadLineAsync();
                if (!startup.Wait(15000))
                {
                    throw new BuildFailedException("Timed out waiting for locc Studio.");
                }
                s_session = ReadSession(startup.Result);
                s_owner = owner;
                return s_session;
            }
            finally
            {
                if (s_session == null)
                {
                    Stop();
                }
            }
        }

        internal static string ReadSession(string line)
        {
            const string Failure = "Cannot start Studio. Check the locc CLI and project in Tools > Locc > Project.";
            Startup startup;
            try
            {
                startup = JsonUtility.FromJson<Startup>(line);
            }
            catch (ArgumentException)
            {
                throw new BuildFailedException(Failure);
            }
            if (startup == null || !startup.success || !Uri.TryCreate(startup.url, UriKind.Absolute, out var uri) ||
                uri.Port <= 0 || !Regex.IsMatch(startup.url, @"\Ahttp://127\.0\.0\.1:[0-9]{1,5}/#[0-9a-f]{64}\z"))
            {
                throw new BuildFailedException(Failure);
            }
            return startup.url;
        }

        internal static void Stop()
        {
            using var process = s_process;
            s_process = null;
            s_session = null;
            s_owner = default;
            if (process == null || process.HasExited)
            {
                return;
            }
            process.StandardInput.Close();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                process.WaitForExit();
            }
        }
    }
}
