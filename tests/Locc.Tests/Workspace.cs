using System;
using System.IO;
using NUnit.Framework;

namespace Locc.Tests
{
    internal static class Workspace
    {
        internal static string Root
        {
            get
            {
                var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "locc.slnx")))
                {
                    dir = dir.Parent;
                }
                return dir?.FullName ?? throw new InvalidOperationException("Missing locc.slnx.");
            }
        }
    }
}
