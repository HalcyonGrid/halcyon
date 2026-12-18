using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// An earlier release's own simulator, for the crossing harness's earlier neighbours (handoff brief 123 item A9, docs/crossings.md "Crossings with an older neighbour"): the release's <c>halcyon-&lt;tag&gt;-linux-x64.tar.gz</c> from its GitHub
    /// release, fetched with <c>gh</c> (as the rolling-upgrade test fetches its seed), checked against the release's <c>SHA256SUMS</c>, extracted, and kept under <c>artifacts/crossing-previous/&lt;tag&gt;/</c>: the network is needed once. The archive
    /// is self-contained (its own runtime), so its <c>Halcyon</c> program is run as it is, as a child process, against the test world's grid servers: that is a region of that release beside this build's regions, which is what a grid in the middle of
    /// an upgrade (ADR 0047) has. The release's container image (<c>ghcr.io/halcyongrid/halcyon-simulator:&lt;tag&gt;</c>) would need the world's services to be reached from inside a container; the archive does not.
    /// </summary>
    public sealed class PreviousRelease
    {
        private const string Repository = "HalcyonGrid/halcyon";
        private static readonly object s_gate = new object();

        /// <summary>The release's tag, <c>10.0.2</c>.</summary>
        public string Tag { get; }

        /// <summary>The folder the archive was extracted to: it holds the <c>Halcyon</c> program, <c>inventory</c> and <c>data</c>.</summary>
        public string Directory { get; }

        private PreviousRelease(string tag, string directory)
        {
            Tag = tag;
            Directory = directory;
        }

        /// <summary>
        /// The release, fetched and extracted when it is not in the cache. Ignores the test (it cannot be run) on a system the archive is not built for, and fails it with the reason when <c>gh</c> cannot fetch the release or the archive's
        /// checksum is not the release's.
        /// </summary>
        public static PreviousRelease Fetch(string tag)
        {
            if (!(OperatingSystem.IsLinux() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64))
                Assert.Ignore("An earlier release's simulator is run from its linux-x64 archive; this system is " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + " " + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture + ".");

            lock (s_gate)
            {
                string cache = Path.Combine(HalcyonDatabase.RepositoryRoot, "artifacts", "crossing-previous", tag);
                string archive = "halcyon-" + tag + "-linux-x64.tar.gz";
                string archivePath = Path.Combine(cache, archive), sumsPath = Path.Combine(cache, "SHA256SUMS");
                string extracted = Path.Combine(cache, "extracted"), marker = Path.Combine(cache, "extracted.sha256"), program = Path.Combine(extracted, "halcyon", "Halcyon");

                string expected = File.Exists(sumsPath) ? ChecksumOf(sumsPath, archive) : null;
                if (expected != null && File.Exists(program) && File.Exists(marker) && File.ReadAllText(marker).Trim() == expected)
                    return new PreviousRelease(tag, Path.Combine(extracted, "halcyon"));

                System.IO.Directory.CreateDirectory(cache);
                if (expected == null || !File.Exists(archivePath) || Sha256(archivePath) != expected)
                {
                    ToolResult download = Run(TimeSpan.FromMinutes(10), "gh", "release", "download", "v" + tag, "--repo", Repository, "--pattern", archive, "--pattern", "SHA256SUMS", "--dir", cache, "--clobber");
                    Assert.That(download.ExitCode, Is.EqualTo(0), "Could not fetch " + archive + " of v" + tag + " (gh release download, needs gh and the network the first time): " + download.Output);
                    expected = ChecksumOf(sumsPath, archive);
                }

                Assert.That(Sha256(archivePath), Is.EqualTo(expected), archive + " is not the archive SHA256SUMS of v" + tag + " names (it is in " + cache + "; remove it to fetch it again)");

                if (System.IO.Directory.Exists(extracted))
                    System.IO.Directory.Delete(extracted, true);
                System.IO.Directory.CreateDirectory(extracted);
                ToolResult unpack = Run(TimeSpan.FromMinutes(5), "tar", "xzf", archivePath, "-C", extracted);
                Assert.That(unpack.ExitCode, Is.EqualTo(0), "Could not extract " + archivePath + ": " + unpack.Output);
                Assert.That(File.Exists(program), Is.True, archive + " has no halcyon/Halcyon program");
                File.WriteAllText(marker, expected + "\n");
                return new PreviousRelease(tag, Path.Combine(extracted, "halcyon"));
            }
        }

        /// <summary>The hash a <c>SHA256SUMS</c> file gives a file ("hash  name" per line), or null when it has no line for it.</summary>
        internal static string ChecksumOf(string sumsPath, string file)
        {
            foreach (string line in File.ReadAllLines(sumsPath))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[1].TrimStart('*') == file)
                    return parts[0].ToLowerInvariant();
            }
            return null;
        }

        private static string Sha256(string path)
        {
            using (FileStream stream = File.OpenRead(path))
                return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        private sealed record ToolResult(int ExitCode, string Output);

        private static ToolResult Run(TimeSpan timeout, string file, params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);

            StringBuilder output = new StringBuilder();
            try
            {
                using (Process process = new Process { StartInfo = start })
                {
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                    {
                        process.Kill(true);
                        return new ToolResult(-1, file + " did not finish in " + timeout + "\n" + output);
                    }
                    process.WaitForExit();
                    return new ToolResult(process.ExitCode, output.ToString());
                }
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                return new ToolResult(-1, file + " could not be started: " + e.Message);
            }
        }
    }
}
