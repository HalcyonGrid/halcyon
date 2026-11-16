using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace Halcyon.ContainerTests
{
    internal sealed class ProcessResult
    {
        public int ExitCode;
        public string Output;
    }

    /// <summary>Child processes (docker, mostly) with a time limit, and where the repository is.</summary>
    internal static class Processes
    {
        public static ProcessResult Run(TimeSpan limit, string file, params string[] arguments)
        {
            return Run(limit, file, arguments, null, TimeSpan.Zero);
        }

        public static ProcessResult Run(TimeSpan limit, string file, string[] arguments, string stdin, TimeSpan keepStdinOpenFor)
        {
            ProcessStartInfo start = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
                UseShellExecute = false,
            };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);

            StringBuilder output = new StringBuilder();
            using (Process process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                if (stdin != null)
                {
                    process.StandardInput.Write(stdin);
                    process.StandardInput.Flush();
                    // Kept open for a while: closing it at once would end the attach before the console answers.
                    System.Threading.Thread.Sleep(keepStdinOpenFor);
                    try { process.StandardInput.Close(); } catch (IOException) { }
                }

                if (!process.WaitForExit((int)limit.TotalMilliseconds))
                {
                    try { process.Kill(true); } catch (InvalidOperationException) { }
                    process.WaitForExit(5000);
                    lock (output) output.AppendLine("[stopped after " + limit + "]");
                    return new ProcessResult { ExitCode = -1, Output = output.ToString() };
                }

                process.WaitForExit();
                return new ProcessResult { ExitCode = process.ExitCode, Output = output.ToString() };
            }
        }

        public static string RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            return directory.FullName;
        }
    }
}
