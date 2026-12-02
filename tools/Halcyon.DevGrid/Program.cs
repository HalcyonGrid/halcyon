using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Halcyon.DevGrid
{
    /// <summary>
    /// hc-devgrid: the host side of the developer grid.
    ///
    ///   hc-devgrid prepare               create the directories the grid's containers write to (run/&lt;service&gt;/var)
    ///   hc-devgrid generate &lt;service&gt;     write run/&lt;service&gt;/ from the compose definition (config, run-time data, .env)
    ///   hc-devgrid stage &lt;service&gt;        stop the service's container and write run/&lt;service&gt;/ (for a debugger launch; see .vscode)
    ///   hc-devgrid host &lt;service&gt;       stop the service's container and run it on the host under `dotnet watch`
    ///   hc-devgrid container &lt;service&gt;    start the service's container again
    ///   hc-devgrid compose &lt;arguments&gt;    `docker compose` on the developer grid's two files, as you (the mise tasks use it)
    ///   hc-devgrid reset-state           delete what the grid's containers wrote to run/&lt;service&gt;/var
    ///
    /// Options: --compose-dir DIR (default deploy/compose), --no-watch (host: plain `dotnet run`).
    /// </summary>
    internal static class Program
    {
        public static int Main(string[] args)
        {
            try
            {
                return Run(args);
            }
            catch (Exception e) when (e is IOException || e is InvalidOperationException || e is ArgumentException)
            {
                Console.Error.WriteLine("hc-devgrid: " + e.Message);
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            List<string> words = new List<string>();
            string composeDirectory = null;
            bool watch = true;

            for (int i = 0; i < args.Length; i++)
            {
                if (words.Count > 0 && words[0] == "compose")
                    words.Add(args[i]); // everything after "compose" belongs to docker compose
                else if (args[i] == "--compose-dir" && i + 1 < args.Length)
                    composeDirectory = args[++i];
                else if (args[i] == "--no-watch")
                    watch = false;
                else
                    words.Add(args[i]);
            }

            if (words.Count == 0)
            {
                Console.Error.WriteLine("usage: hc-devgrid prepare | generate <service> | stage <service> | host <service> | container <service> | compose <args> | reset-state   [--compose-dir DIR] [--no-watch]");
                return 2;
            }

            string repositoryRoot = FindRepositoryRoot();
            composeDirectory = Path.GetFullPath(composeDirectory ?? Path.Combine(repositoryRoot, "deploy", "compose"));
            // Where the services' run directories are: run/ in the repository, or HALCYON_DEV_RUN (which compose.dev.yaml honours too).
            string runRoot = Path.GetFullPath(System.Environment.GetEnvironmentVariable("HALCYON_DEV_RUN") ?? Path.Combine(composeDirectory, "..", "..", "run"));
            Compose compose = new Compose(composeDirectory);

            switch (words[0])
            {
                case "prepare":
                    return Prepare(compose);
                case "compose":
                    return compose.Run(words.Skip(1).ToArray());
                case "reset-state":
                    return ResetState(compose);
                case "generate":
                    return Generate(compose, Service(words), runRoot, repositoryRoot);
                case "stage":
                    return Stage(compose, Service(words), runRoot, repositoryRoot);
                case "host":
                    return Host(compose, Service(words), runRoot, repositoryRoot, watch);
                case "container":
                    return compose.Run("up", "-d", "--no-deps", "--wait", Service(words));
                default:
                    Console.Error.WriteLine("hc-devgrid: unknown command " + words[0]);
                    return 2;
            }
        }

        private static string Service(List<string> words)
        {
            if (words.Count < 2)
                throw new ArgumentException("name a service (userserver, gridserver, messagingserver, aperture, inventoryserver, offlinemessages, gridpages, region-a, region-b)");
            return words[1];
        }

        /// <summary>
        /// The containers run as you and write to run/&lt;service&gt;/var. Docker would make a missing directory as root, so
        /// they are made here first.
        /// </summary>
        private static int Prepare(Compose compose)
        {
            foreach (ServiceDefinition service in compose.Services().Values)
            {
                foreach (Mount mount in service.Mounts.Where(m => m.Target == "/data"))
                    Directory.CreateDirectory(mount.Source);
            }

            return 0;
        }

        /// <summary>Forgets what the containers wrote (the regions' script state, Aperture's cache); the database is a Compose volume.</summary>
        private static int ResetState(Compose compose)
        {
            foreach (ServiceDefinition service in compose.Services().Values)
            {
                foreach (Mount mount in service.Mounts.Where(m => m.Target == "/data"))
                {
                    if (Directory.Exists(mount.Source))
                        Directory.Delete(mount.Source, true);
                }
            }

            return 0;
        }

        private static int Generate(Compose compose, string name, string runRoot, string repositoryRoot)
        {
            RunPlan plan = RunDirectory.Generate(Definition(compose, name), runRoot, repositoryRoot);
            Console.WriteLine("Wrote " + plan.RunDirectory + " (configuration in config/, writable state in var/, environment in .env)");
            return 0;
        }

        /// <summary>For a debugger launch: the container steps aside and the run directory is written; the editor starts the process.</summary>
        private static int Stage(Compose compose, string name, string runRoot, string repositoryRoot)
        {
            RunPlan plan = RunDirectory.Generate(Definition(compose, name), runRoot, repositoryRoot);
            compose.Run("stop", name);
            Console.WriteLine(name + " is stopped in its container; run it from " + plan.RunDirectory + " (the environment is in .env).");
            return 0;
        }

        private static int Host(Compose compose, string name, string runRoot, string repositoryRoot, bool watch)
        {
            ServiceDefinition service = Definition(compose, name);
            RunPlan plan = RunDirectory.Generate(service, runRoot, repositoryRoot);
            if (plan.ProjectPath == null)
                throw new InvalidOperationException(name + " has no project to run on the host (it mounts no build output at /app).");

            // The container and the host process would want the same ports.
            Console.WriteLine("Stopping the container of " + name + "...");
            compose.Run("stop", name);

            List<string> arguments = new List<string> { watch ? "watch" : "run" };
            if (watch)
                arguments.Add("run");
            arguments.AddRange(new[] { "--project", plan.ProjectPath, "--no-launch-profile" });
            arguments.Add("--");
            arguments.AddRange(plan.Arguments);

            ProcessStartInfo start = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = plan.RunDirectory };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            foreach (KeyValuePair<string, string> variable in plan.Environment)
                start.Environment[variable.Key] = variable.Value;

            // Hot reload applies what .NET can apply live; a change it cannot apply restarts the process instead of asking.
            start.Environment["DOTNET_WATCH_RESTART_ON_RUDE_EDIT"] = "1";
            start.Environment["DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER"] = "1";

            Console.WriteLine(name + " runs on the host from " + plan.RunDirectory + ". Ctrl-C stops it; `mise run grid:container -- " + name + "` puts the container back.");
            using (Process process = Process.Start(start))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        private static ServiceDefinition Definition(Compose compose, string name)
        {
            Dictionary<string, ServiceDefinition> services = compose.Services();
            if (!services.TryGetValue(name, out ServiceDefinition service) || service.Entrypoint.Count == 0)
                throw new ArgumentException(name + " is not a Halcyon service of the developer grid (try: " +
                    string.Join(", ", services.Values.Where(s => s.Entrypoint.Count > 0 && s.Mounts.Any(m => m.Target == "/app")).Select(s => s.Name)) + ")");
            return service;
        }

        private static string FindRepositoryRoot()
        {
            for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    return directory.FullName;
            }

            for (DirectoryInfo directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    return directory.FullName;
            }

            throw new InvalidOperationException("Halcyon.slnx not found above " + AppContext.BaseDirectory + " or the current directory.");
        }
    }

    /// <summary>`docker compose` on the developer grid's two files.</summary>
    internal sealed class Compose
    {
        private readonly string m_directory;
        private Dictionary<string, ServiceDefinition> m_services;

        public Compose(string directory)
        {
            m_directory = directory;
        }

        public Dictionary<string, ServiceDefinition> Services()
        {
            if (m_services == null)
            {
                ProcessStartInfo start = Start("config", "--format", "json");
                start.RedirectStandardOutput = true;
                using (Process process = Process.Start(start))
                {
                    string json = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException("`docker compose config` failed (exit " + process.ExitCode + ").");
                    m_services = ComposeModel.Parse(json);
                }
            }

            return m_services;
        }

        public int Run(params string[] arguments)
        {
            using (Process process = Process.Start(Start(arguments)))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        private ProcessStartInfo Start(params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo("docker") { UseShellExecute = false, WorkingDirectory = m_directory };
            foreach (string argument in new[] { "compose", "-f", Path.Combine(m_directory, "compose.yaml"), "-f", Path.Combine(m_directory, "compose.dev.yaml") }.Concat(arguments))
                start.ArgumentList.Add(argument);

            // The containers run as the developer, so the files under run/ and the build output are theirs to read and write.
            if (!OperatingSystem.IsWindows())
            {
                SetIfMissing(start, "HALCYON_DEV_UID", Output("id", "-u"));
                SetIfMissing(start, "HALCYON_DEV_GID", Output("id", "-g"));
            }

            return start;
        }

        private static void SetIfMissing(ProcessStartInfo start, string name, string value)
        {
            if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(name)) && !string.IsNullOrEmpty(value))
                start.Environment[name] = value;
        }

        private static string Output(string file, string argument)
        {
            ProcessStartInfo start = new ProcessStartInfo(file, argument) { UseShellExecute = false, RedirectStandardOutput = true };
            using (Process process = Process.Start(start))
            {
                string text = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                return process.ExitCode == 0 ? text : null;
            }
        }
    }
}
