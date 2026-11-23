using System;
using System.Diagnostics;
using System.IO;

namespace Halcyon.Testing
{
    /// <summary>
    /// Temporary directories for tests, all under one root per test process that is removed when the process exits. A helper that made a directory per call under the system temporary directory and
    /// never removed it (<c>SceneHelper.CreateLocalAssetStore</c>: one per scene) left thousands behind (161,000 directories exhausted the inodes of /tmp and broke the tools). Use
    /// <see cref="NewDirectory"/> where a test has no teardown of its own, or a helper cannot know when the test ends; a test that cleans up after itself need not.
    /// A process that is killed leaves its one root behind; the next process to use this class removes the roots of processes that are gone, once they are an hour old.
    /// </summary>
    public static class TestTemp
    {
        private const string RootPrefix = "halcyon-tests-";

        private static readonly object s_lock = new object();
        private static string s_root;

        /// <summary>This process's root, made on first use.</summary>
        public static string Root
        {
            get
            {
                lock (s_lock)
                {
                    if (s_root == null)
                    {
                        RemoveRootsOfGoneProcesses();
                        s_root = Path.Combine(Path.GetTempPath(), RootPrefix + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(s_root);
                        string made = s_root;
                        AppDomain.CurrentDomain.ProcessExit += (sender, args) => Remove(made);
                    }
                    return s_root;
                }
            }
        }

        /// <summary>A new, empty directory (its name starts with <paramref name="name"/>), removed with the root when the process exits.</summary>
        public static string NewDirectory(string name)
        {
            string path = Path.Combine(Root, name + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>Removes this process's root now (the last test of an assembly has run); a later call makes a new one.</summary>
        public static void RemoveAll()
        {
            lock (s_lock)
            {
                Remove(s_root);
                s_root = null;
            }
        }

        private static void Remove(string path)
        {
            try
            {
                if (path != null && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch (Exception)
            {
                // A file still open at exit: the next run's sweep takes it.
            }
        }

        private static void RemoveRootsOfGoneProcesses()
        {
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(Path.GetTempPath(), RootPrefix + "*"))
                {
                    string[] parts = Path.GetFileName(directory).Substring(RootPrefix.Length).Split('-');
                    if (parts.Length != 2 || !int.TryParse(parts[0], out int pid))
                        continue;
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(directory) < TimeSpan.FromHours(1) || IsRunning(pid))
                        continue;
                    Remove(directory);
                }
            }
            catch (Exception)
            {
                // A sweep that cannot run is not a test failure.
            }
        }

        private static bool IsRunning(int pid)
        {
            try
            {
                using (Process.GetProcessById(pid))
                    return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
