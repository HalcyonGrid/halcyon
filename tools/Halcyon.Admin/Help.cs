using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Halcyon.Admin
{
    /// <summary>The help at every level, written from the command table so it cannot disagree with what the tool accepts.</summary>
    internal static class Help
    {
        public static string Version => typeof(Help).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0";

        /// <summary><c>halcyon-admin user create --first FIRST ...</c> as the one-line usage.</summary>
        public static string UsageLine(CommandSpec command)
        {
            StringBuilder line = new StringBuilder("halcyon-admin ").Append(command.Name);
            foreach (ParamSpec param in command.Params.Where(p => p.Positional))
                line.Append(' ').Append(param.Arg);
            foreach (ParamSpec param in command.Params.Where(p => !p.Positional))
            {
                string option = param.Type == ParamType.Secret ? "[--" + param.OptionName + "-env VAR | --" + param.OptionName + "-file FILE]"
                    : param.Type == ParamType.Switch ? "--" + param.OptionName : "--" + param.OptionName + " " + param.Arg;
                bool required = param.Required || param.Type == ParamType.Secret;
                line.Append(' ').Append(required && param.Type != ParamType.Secret ? option : "[" + option.TrimStart('[').TrimEnd(']') + "]");
            }
            if (command.KeepStoppedOption)
                line.Append(" [--keep-stopped --definitions-url URL]");
            if (command.Destructive)
                line.Append(" [--yes]");
            if (command.Idempotent)
                line.Append(" [--idempotency-key KEY]");
            if (command.StartsJob)
                line.Append(" [--wait]");
            if (command.Fanout)
                line.Append(" [--all [--urls URL,URL,...]]");
            if (command.Streams)
                line.Append(" [--max-events N] [--last-event-id ID]");
            if (command.IssuesToken)
                line.Append(" [--token-out FILE [--force]]");
            if (command.CanBeXml)
                line.Append(" [--xml]");
            return line.ToString();
        }

        public static void Top(TextWriter output)
        {
            output.WriteLine("halcyon-admin " + Version + ": the command-line client of a Halcyon grid's admin API.");
            output.WriteLine();
            output.WriteLine("Usage: halcyon-admin [options] <command> [arguments]");
            output.WriteLine("       halcyon-admin <group> <command> [arguments] [options]");
            output.WriteLine();
            output.WriteLine("Commands:");
            foreach (CommandSpec command in CommandTable.TopLevel)
                output.WriteLine("  " + command.Name.PadRight(16) + command.Summary.Split(". ")[0].TrimEnd('.'));
            output.WriteLine();
            output.WriteLine("Command groups (halcyon-admin <group> --help lists a group's commands):");
            foreach ((string name, string summary) in CommandTable.Groups)
                output.WriteLine("  " + name.PadRight(16) + summary);
            output.WriteLine();
            output.WriteLine("Set up a grid (not a request to the API: it works on the database and writes files; halcyon-admin grid init --help):");
            output.WriteLine("  grid init       Create a working grid: the database, the first administrator, configuration, secrets, systemd units or a Compose project");
            output.WriteLine();
            Options(output);
            output.WriteLine();
            output.WriteLine("Exit codes: 0 done; 1 an error (the server refused the request, could not be reached, or a change was made but");
            output.WriteLine("revoking the account's tokens failed); 2 the command line is wrong (nothing was sent); 3 the server refused the");
            output.WriteLine("token (401) or the token does not allow the command (403); 130 interrupted with Ctrl-C before anything was sent.");
            output.WriteLine();
            output.WriteLine("Documentation: docs/admin-cli.md, docs/admin-api.md.");
        }

        private static void Options(TextWriter output)
        {
            output.WriteLine("Options for every command:");
            output.WriteLine("  --url URL            The API's address (default " + Credentials.DefaultUrl + "; or set " + Credentials.UrlVariable + ")");
            output.WriteLine("  --token-file FILE    A file that holds the token (or set " + Credentials.TokenFileVariable + "); - reads standard input");
            output.WriteLine("  --token TOKEN        The token itself (or set " + Credentials.TokenVariable + "). Visible in process lists: prefer the others");
            output.WriteLine("  --output FORMAT      table (default) or json; --json is the same as --output json");
            output.WriteLine("  --timeout SECONDS    How long to wait for an answer (default 30)");
            output.WriteLine("  --help               This help, at any level; --version prints the version");
        }

        public static void Group(TextWriter output, string group)
        {
            output.WriteLine("halcyon-admin " + group + ": " + CommandTable.Groups.First(g => g.Name == group).Summary + ".");
            output.WriteLine();
            output.WriteLine("Commands:");
            foreach (CommandSpec command in CommandTable.InGroup(group))
                output.WriteLine("  " + command.Verb.PadRight(14) + command.Summary.Split(". ")[0].TrimEnd('.'));
            output.WriteLine();
            output.WriteLine("Run halcyon-admin " + group + " <command> --help for a command's arguments and options.");
        }

        public static void Command(TextWriter output, CommandSpec command)
        {
            output.WriteLine("Usage: " + UsageLine(command));
            output.WriteLine();
            output.WriteLine(command.Summary);
            output.WriteLine();
            output.WriteLine("Needs: " + (command.Needs == "nothing" ? "no token" : command.Needs == "a token" ? "a valid token (any scope)" : "a token with the scope " + command.Needs));
            output.WriteLine("Route: " + command.Method + " " + command.Route);

            ParamSpec[] positional = command.Params.Where(p => p.Positional).ToArray();
            if (positional.Length > 0)
            {
                output.WriteLine();
                output.WriteLine("Arguments:");
                foreach (ParamSpec param in positional)
                    output.WriteLine("  " + param.Arg.PadRight(22) + param.Help);
            }

            ParamSpec[] options = command.Params.Where(p => !p.Positional).ToArray();
            if (options.Length > 0 || command.Destructive || command.IssuesToken || command.CanBeXml || command.Idempotent || command.StartsJob || command.Fanout || command.Streams)
            {
                output.WriteLine();
                output.WriteLine("Options:");
                foreach (ParamSpec param in options)
                {
                    if (param.Type == ParamType.Secret)
                    {
                        output.WriteLine("  (" + param.Name + ") " + param.Help);
                        output.WriteLine("  " + ("--" + param.OptionName + "-env VAR").PadRight(26) + "Read it from this environment variable.");
                        output.WriteLine("  " + ("--" + param.OptionName + "-file FILE").PadRight(26) + "Read it from a file (- is standard input).");
                        continue;
                    }
                    string label = param.Type == ParamType.Switch ? "--" + param.OptionName : "--" + param.OptionName + " " + param.Arg;
                    output.WriteLine("  " + label.PadRight(26) + (param.Required ? "(required) " : string.Empty) + param.Help);
                }
                if (command.Destructive)
                    output.WriteLine("  " + "--yes".PadRight(26) + "Do not ask for confirmation (needed when there is no terminal).");
                if (command.IssuesToken)
                {
                    output.WriteLine("  " + "--token-out FILE".PadRight(26) + "Write the token to this file (mode 0600) and not to the terminal.");
                    output.WriteLine("  " + "--force".PadRight(26) + "Replace the file --token-out names if it exists.");
                }
                if (command.Idempotent)
                    output.WriteLine("  " + "--idempotency-key KEY".PadRight(26) + "8 to 64 characters: a retry with the same key gets the first answer and runs nothing again (kept 24 hours).");
                if (command.StartsJob)
                    output.WriteLine("  " + "--wait".PadRight(26) + "If the server starts a job, follow it to its end: progress on standard error, exit 0 only if it succeeded.");
                if (command.Fanout)
                {
                    output.WriteLine("  " + "--all".PadRight(26) + "Do it on every address of --urls in turn (\"every region\" is a call to each region process); --confirm all takes each process's own name.");
                    output.WriteLine("  " + "--urls URL,URL,...".PadRight(26) + "The addresses for --all (or set " + Credentials.UrlsVariable + ").");
                }
                if (command.Streams)
                {
                    output.WriteLine("  " + "--max-events N".PadRight(26) + "Stop after this many events (1 to 100000, default 1000). Ctrl-C stops it too.");
                    output.WriteLine("  " + "--last-event-id ID".PadRight(26) + "Resume after this event id (from an earlier run of this command).");
                }
                if (command.CanBeXml)
                    output.WriteLine("  " + "--xml".PadRight(26) + "Print the region XML of the enabled definitions, as the website toolkit's loader reads it.");
            }

            output.WriteLine();
            Options(output);
            if (command.Examples.Length > 0)
            {
                output.WriteLine();
                output.WriteLine("Examples:");
                foreach (string example in command.Examples)
                    output.WriteLine("  " + example);
            }
        }
    }
}
