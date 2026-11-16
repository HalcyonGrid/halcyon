using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.DevGrid
{
    /// <summary>What it takes to start a service on the host: where, with which environment and arguments, and from which project.</summary>
    internal sealed class RunPlan
    {
        /// <summary>run/&lt;service&gt;: the working directory, like /work in the container.</summary>
        public string RunDirectory;
        public string ConfigDirectory;
        public string DataDirectory;
        public string ProjectPath;
        public Dictionary<string, string> Environment = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<string> Arguments = new List<string>();
    }

    /// <summary>
    /// Turns the container's view of a service (/app, /config, /data, /work, its environment and command) into the host's:
    /// a run directory holding the same configuration, and the environment and arguments with the container paths replaced.
    /// </summary>
    internal static class RunDirectory
    {
        // Variables the container sets that would only get in the way of a debugger, hot reload or a real terminal.
        private static readonly HashSet<string> NotForTheHost = new HashSet<string>(StringComparer.Ordinal)
        {
            "DOTNET_EnableDiagnostics", "TERM",
        };

        // A container path at the start of a value or after a separator: /config, /data, /work/x.
        private static readonly Regex ContainerPath = new Regex(@"(?<![\w./\-])/(config|data|work)(?=/|$|[\s;,""'])", RegexOptions.Compiled);

        /// <summary>Replaces /config, /data and /work in a value with the run directory's paths.</summary>
        public static string Translate(string value, string runDirectory)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return ContainerPath.Replace(value, match =>
            {
                switch (match.Groups[1].Value)
                {
                    case "config": return Path.Combine(runDirectory, "config");
                    case "data": return Path.Combine(runDirectory, "var");
                    default: return runDirectory; // /work/x becomes <run directory>/x
                }
            });
        }

        /// <summary>
        /// Writes run/&lt;service&gt;/ from the service's mounts: the files it reads from /config are copied to config/, the
        /// run-time data it reads from /work is linked beside them, and /data is var/ (the directory the container writes).
        /// Also writes .env, the environment, for an editor's launch configuration.
        /// </summary>
        public static RunPlan Generate(ServiceDefinition service, string runRoot, string repositoryRoot)
        {
            string runDirectory = Path.Combine(runRoot, service.Name);
            RunPlan plan = new RunPlan
            {
                RunDirectory = runDirectory,
                ConfigDirectory = Path.Combine(runDirectory, "config"),
                DataDirectory = Path.Combine(runDirectory, "var"),
            };

            Directory.CreateDirectory(runDirectory);
            Directory.CreateDirectory(plan.DataDirectory);

            // The configuration is regenerated each time, so an edit to the compose definition's files shows up.
            if (Directory.Exists(plan.ConfigDirectory))
                Directory.Delete(plan.ConfigDirectory, true);
            Directory.CreateDirectory(plan.ConfigDirectory);

            foreach (Mount mount in service.Mounts)
            {
                if (mount.Target == "/config" || mount.Target.StartsWith("/config/", StringComparison.Ordinal))
                {
                    string relative = mount.Target.Substring("/config".Length).TrimStart('/');
                    Copy(mount.Source, relative.Length == 0 ? plan.ConfigDirectory : Path.Combine(plan.ConfigDirectory, relative));
                }
                else if (mount.Target.StartsWith("/work/", StringComparison.Ordinal))
                {
                    Link(Path.Combine(runDirectory, mount.Target.Substring("/work/".Length)), mount.Source);
                }
                else if (mount.Target == "/app")
                {
                    plan.ProjectPath = FindProject(mount.Source, repositoryRoot);
                }
            }

            foreach (KeyValuePair<string, string> variable in service.Environment.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                if (!NotForTheHost.Contains(variable.Key))
                    plan.Environment[variable.Key] = Translate(variable.Value, runDirectory);
            }

            // What the entrypoint passes before the command is the assembly; only the command is arguments.
            foreach (string argument in service.Command)
                plan.Arguments.Add(Translate(argument, runDirectory));

            StringBuilder env = new StringBuilder();
            foreach (KeyValuePair<string, string> variable in plan.Environment)
                env.Append(variable.Key).Append('=').Append(variable.Value).Append('\n');
            File.WriteAllText(Path.Combine(runDirectory, ".env"), env.ToString());

            return plan;
        }

        /// <summary>artifacts/bin/&lt;Project&gt;/debug is the project's output; the project file is the one with that name.</summary>
        internal static string FindProject(string outputDirectory, string repositoryRoot)
        {
            // .../artifacts/bin/<Project>/debug
            string projectName = Path.GetFileName(Path.GetDirectoryName(outputDirectory.TrimEnd('/', '\\')));
            if (string.IsNullOrEmpty(projectName))
                return null;

            foreach (string top in new[] { "OpenSim", "InWorldz", "tools" })
            {
                string directory = Path.Combine(repositoryRoot, top);
                if (!Directory.Exists(directory))
                    continue;

                string found = Directory.EnumerateFiles(directory, projectName + ".csproj", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null)
                    return found;
            }

            return null;
        }

        private static void Copy(string source, string destination)
        {
            if (Directory.Exists(source))
            {
                Directory.CreateDirectory(destination);
                foreach (string file in Directory.EnumerateFiles(source))
                    File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
                foreach (string directory in Directory.EnumerateDirectories(source))
                    Copy(directory, Path.Combine(destination, Path.GetFileName(directory)));
            }
            else if (File.Exists(source))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(source, destination, true);
            }
            else
            {
                throw new FileNotFoundException("The compose definition mounts " + source + ", which does not exist.");
            }
        }

        /// <summary>A symbolic link, so the host and the container see the same run-time data; a copy where links are not allowed.</summary>
        private static void Link(string link, string target)
        {
            FileSystemInfo existing = Directory.Exists(link) ? new DirectoryInfo(link) : (FileSystemInfo)new FileInfo(link);
            if (existing.Exists || existing.LinkTarget != null)
            {
                if (existing.LinkTarget != null || existing is FileInfo)
                    existing.Delete();
                else
                    Directory.Delete(link, true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(link));
            try
            {
                if (Directory.Exists(target))
                    Directory.CreateSymbolicLink(link, target);
                else
                    File.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Copy(target, link);
            }
        }
    }
}
