using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Halcyon.GridInit;

namespace Halcyon.Admin
{
    /// <summary>
    /// <c>halcyon-admin grid init</c> (ADR 0020 point 5, handoff brief 12 stage 2): the command line of the library in <c>tools/Halcyon.GridInit</c>. This is the one command of the tool that does not
    /// talk to the admin API: it talks to the database and writes files, so it has no <c>--url</c> or token. Its options, environment variables and help are made from the library's own table
    /// (<see cref="AnswerOptions"/>). <b>No option takes a secret as its value</b> (a command line is visible in process lists and shell history): a secret is an environment variable
    /// (<c>HALCYON_INIT_*_PASSWORD</c>), a file (<c>--NAME-file</c>) or a prompt without echo at a terminal.
    /// </summary>
    internal static class GridInitCommand
    {
        private static readonly string[] s_secretInputs = AnswerOptions.SecretInputNames.ToArray();

        /// <summary>Whether the command line is <c>grid</c> or <c>grid init ...</c> (global options before the words are skipped).</summary>
        public static bool IsRequested(IReadOnlyList<string> args, out IReadOnlyList<string> rest)
        {
            rest = null;
            int words = 0;
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
                {
                    string name = arg.TrimStart('-');
                    int equals = name.IndexOf('=');
                    if (equals < 0 && CommandLineParser.Global.TryGetValue(name, out bool takesValue) && takesValue)
                        i++;
                    continue;
                }

                words++;
                if (words == 1)
                {
                    if (arg != "grid")
                        return false;
                    continue;
                }

                if (arg == "init")
                {
                    rest = args.Skip(i + 1).ToList();
                    return true;
                }
                return false;
            }

            if (words == 1)
            {
                rest = new List<string> { "--help" };
                return true;
            }
            return false;
        }

        public static void Help(TextWriter output)
        {
            output.WriteLine("halcyon-admin grid init: create a working grid: the database, a limited account, the first administrator, every process's configuration and secrets, and units or a Compose project.");
            output.WriteLine();
            output.WriteLine("Usage: halcyon-admin grid init --whip-host HOST --admin-name \"First Last\" [options]");
            output.WriteLine();
            output.WriteLine("What it does, in order (each step is skipped when it is already done, so running it again is safe):");
            output.WriteLine("  1. checks the answers, the output directory and the database administrator's credential, and writes nothing until they are good;");
            output.WriteLine("  2. writes the generated secrets (cryptographic random, never printed) to files of mode 0600 under <output>/secrets;");
            output.WriteLine("  3. creates the two schemas and applies the upgrade scripts (hc-database's code), creates the limited account (SELECT, INSERT, UPDATE, DELETE on the schemas and nothing else),");
            output.WriteLine("     creates the first administrator and applies the administrator role template to it (direct database mode: no process of the grid is needed);");
            output.WriteLine("  4. writes each process's configuration under <output>/config and, with --emit, systemd units or a Compose project;");
            output.WriteLine("  5. prints the exact commands to start the grid and to log in (`halcyon-admin login`).");
            output.WriteLine("A file that exists is never overwritten without --force (the old one is kept as NAME.bak); an existing secret is never rewritten; --dry-run changes nothing and contacts no database.");
            output.WriteLine();
            output.WriteLine("Options (each is also the environment variable shown, and a key of an --answers file; the command line wins over the environment over the file):");
            foreach (AnswerOption option in AnswerOptions.All)
            {
                string label = "--" + option.Name + (option.IsFlag ? string.Empty : " VALUE");
                string line = "  " + label.PadRight(32) + option.Help + (option.Default != null ? " (default " + option.Default + ")" : string.Empty);
                output.WriteLine(line);
                if (!option.IsFlag && option.InFile)
                    output.WriteLine("  " + string.Empty.PadRight(32) + option.Variable);
            }
            output.WriteLine();
            output.WriteLine("Secrets (never an option value): the environment variable, or --NAME-file FILE (one line; - is standard input), or a prompt without echo at a terminal:");
            foreach (string secret in s_secretInputs)
                output.WriteLine("  " + secret.PadRight(26) + AnswerOptions.VariableOf(secret).PadRight(44) + "--" + secret + "-file FILE");
            output.WriteLine();
            output.WriteLine("Exit codes: 0 done; 1 a step failed (what was done is kept, the same command goes on); 2 the answers are wrong (nothing was done); 130 interrupted at a prompt.");
            output.WriteLine("Documentation: docs/setting-up-a-grid.md.");
        }

        public static int Run(IReadOnlyList<string> args, CliEnvironment env, CancellationToken cancel)
        {
            try
            {
                return RunCore(args, env, cancel);
            }
            catch (OperationCanceledException)
            {
                // At a prompt, which is before anything is changed (every prompt of the run comes before the first change).
                env.Error.WriteLine("halcyon-admin: interrupted at a prompt; nothing was changed.");
                return ExitCodes.Interrupted;
            }
        }

        private static int RunCore(IReadOnlyList<string> args, CliEnvironment env, CancellationToken cancel)
        {
            Dictionary<string, string> flags = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> secretFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                if (arg == "--help" || arg == "-h" || arg == "-?")
                {
                    Help(env.Out);
                    return ExitCodes.Ok;
                }

                if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length < 3)
                    throw new UsageException("grid init takes options only (--name value), not \"" + CommandLineParser.Safe(arg) + "\". Run halcyon-admin grid init --help.");

                string name = arg.Substring(2);
                string inline = null;
                int equals = name.IndexOf('=');
                if (equals >= 0)
                {
                    inline = name.Substring(equals + 1);
                    name = name.Substring(0, equals);
                }

                if (name.EndsWith("-file", StringComparison.Ordinal) && s_secretInputs.Contains(name.Substring(0, name.Length - "-file".Length)))
                {
                    secretFiles[name.Substring(0, name.Length - "-file".Length)] = Value(args, ref i, name, inline);
                    continue;
                }

                if (s_secretInputs.Contains(name) || name.Contains("password", StringComparison.Ordinal) || name.Contains("secret", StringComparison.Ordinal) || name.Contains("token", StringComparison.Ordinal))
                    throw new UsageException("No option takes a secret as its value (a command line is visible in process lists and shell history). Use the environment variable "
                        + (s_secretInputs.Contains(name) ? AnswerOptions.VariableOf(name) : "named in --help") + ", --" + name + "-file FILE, or the prompt.");

                AnswerOption option = AnswerOptions.Find(name);
                if (option == null)
                    throw new UsageException("Unknown option --" + CommandLineParser.Safe(name) + " for grid init. Run halcyon-admin grid init --help.");

                if (option.IsFlag)
                {
                    if (inline != null)
                        throw new UsageException("Option --" + name + " takes no value.");
                    flags[name] = "true";
                }
                else
                {
                    if (flags.ContainsKey(name))
                        throw new UsageException("Option --" + name + " was given twice.");
                    flags[name] = Value(args, ref i, name, inline);
                }
            }

            // The answers: the defaults, then the answers file, then the environment, then the command line.
            AnswerSet set = AnswerSet.WithDefaults();
            if (flags.TryGetValue("answers", out string answersFile) || (answersFile = env.GetVariable("HALCYON_INIT_ANSWERS")) != null)
            {
                string text;
                try
                {
                    FileInfo info = new FileInfo(answersFile);
                    if (!info.Exists || info.Length > 65536)
                        throw new UsageException("The answers file " + CommandLineParser.Safe(answersFile) + " does not exist or is larger than 64 KiB.");
                    text = File.ReadAllText(answersFile, Encoding.UTF8);
                }
                catch (IOException)
                {
                    throw new UsageException("The answers file " + CommandLineParser.Safe(answersFile) + " cannot be read.");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new UsageException("The answers file " + CommandLineParser.Safe(answersFile) + " cannot be read.");
                }

                IReadOnlyList<string> problems = set.LayFile(text, Path.GetFileName(answersFile));
                if (problems.Count > 0)
                    throw new UsageException(string.Join(Environment.NewLine + "halcyon-admin: ", problems));
            }
            set.LayEnvironment(env.GetVariable);
            foreach (KeyValuePair<string, string> pair in flags.Where(p => p.Key != "answers"))
                set.Set(pair.Key, pair.Value);

            bool interactive = env.InputIsTerminal && !set.Has("non-interactive");
            if (interactive)
            {
                // The answers a run cannot guess, asked for when they are missing.
                if (!set.Has("whip-host"))
                    set.Set("whip-host", Ask(env, "The WHIP asset server's address: ", cancel));
                if (!set.Has("admin-name"))
                    set.Set("admin-name", Ask(env, "The first administrator's avatar name (First Last): ", cancel));
            }

            SecretInputs secrets = new SecretInputs();
            foreach (string name in s_secretInputs)
            {
                string value = secretFiles.TryGetValue(name, out string file) ? ReadSecretFile(env, file, name) : env.GetVariable(AnswerOptions.VariableOf(name));
                if (string.IsNullOrEmpty(value))
                    continue;
                switch (name)
                {
                    case "database-admin-password": secrets.DatabaseAdminPassword = value; break;
                    case "admin-password": secrets.AdminPassword = value; break;
                    case "whip-password": secrets.WhipPassword = value; break;
                    case "limited-user-password": secrets.LimitedUserPassword = value; break;
                    case "xmpp-admin-password": secrets.XmppAdminPassword = value; break;
                    case "shared-store-password": secrets.SharedStorePassword = value; break;
                }
            }

            GridAnswers answers = GridAnswers.From(set, secrets);
            GridInitEnvironment runEnv = new GridInitEnvironment
            {
                Out = env.Out,
                Error = env.Error,
                PromptSecret = interactive ? what => Prompt(env, what, cancel) : null,
            };

            GridInitResult result = GridInitRunner.Run(answers, runEnv);
            return result.ExitCode == 0 ? ExitCodes.Ok : result.ExitCode == 2 ? ExitCodes.Usage : ExitCodes.Error;
        }

        private static string Value(IReadOnlyList<string> args, ref int i, string name, string inline)
        {
            if (inline != null)
                return inline;
            if (i + 1 >= args.Count)
                throw new UsageException("Option --" + name + " needs a value.");
            return args[++i];
        }

        private static string Ask(CliEnvironment env, string question, CancellationToken cancel)
        {
            env.Error.Write(question);
            string answer = env.In.ReadLineAsync(cancel).AsTask().WaitAsync(cancel).GetAwaiter().GetResult();
            return answer?.Trim();
        }

        private static string Prompt(CliEnvironment env, string what, CancellationToken cancel)
        {
            string first = env.ReadSecret("Enter " + what + ": ", cancel);
            if (first == null || !what.Contains("new administrator", StringComparison.Ordinal))
                return first;
            string again = env.ReadSecret("Again, to be sure: ", cancel);
            if (!string.Equals(first, again, StringComparison.Ordinal))
            {
                env.Error.WriteLine("halcyon-admin: the two passwords differ.");
                return null;
            }
            return first;
        }

        /// <summary>A secret from a file: one line, at most 4 KiB, its trailing newline dropped; <c>-</c> is standard input. A file that group or others can read is a warning (it is a secret).</summary>
        private static string ReadSecretFile(CliEnvironment env, string path, string name)
        {
            string text;
            if (path == "-")
            {
                text = env.In.ReadLine() ?? string.Empty;
            }
            else
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists)
                    throw new UsageException("The file for --" + name + "-file (" + CommandLineParser.Safe(path) + ") does not exist.");
                if (info.Length > 4096)
                    throw new UsageException("The file for --" + name + "-file is larger than 4 KiB: it should hold one line.");
                if (env.HasUnixPermissions && (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
                    env.Error.WriteLine("halcyon-admin: warning: " + CommandLineParser.Safe(path) + " holds a secret and others can read it; make it readable by you alone (chmod 600).");
                text = File.ReadAllText(path, Encoding.UTF8).Split('\n')[0];
            }
            return text.TrimEnd('\r', '\n');
        }
    }
}
