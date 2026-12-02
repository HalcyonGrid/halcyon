using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Admin
{
    /// <summary>A command line, split into the command, its options and its positional arguments. Nothing here checks a value: <see cref="RequestBuilder"/> does.</summary>
    internal sealed class ParsedCommandLine
    {
        /// <summary>The command to run; null when the line asks for help or the version, or names a group only.</summary>
        public CommandSpec Command { get; init; }

        /// <summary>The group named without a verb (<c>halcyon-admin user</c>), for its help.</summary>
        public string Group { get; init; }

        public bool Help { get; init; }

        public bool Version { get; init; }

        /// <summary>Each option as given, in order, by name without dashes.</summary>
        public IReadOnlyDictionary<string, List<string>> Options { get; init; }

        public IReadOnlyList<string> Positionals { get; init; }

        public bool Has(string option) => Options.ContainsKey(option);

        public string Value(string option) => Options.TryGetValue(option, out List<string> values) ? values[values.Count - 1] : null;
    }

    /// <summary>
    /// The hand-written parser. Why not System.CommandLine: it is stable (3.0.0, 2026-11-10) and maintained, but its parse errors exit with 1 where this tool's contract
    /// is 2 (and 3 for a refusal), a table of 37 commands that a test must read as data is simpler as plain objects than as a tree of builder calls, and the whole tool
    /// then has no dependency at all. The grammar is small: <c>halcyon-admin [options] [group] verb [arguments] [options]</c>, <c>--name value</c> or <c>--name=value</c>,
    /// <c>--</c> ends the options, <c>--help</c> at any level.
    /// </summary>
    internal static class CommandLineParser
    {
        /// <summary>The options every command takes, and whether they take a value.</summary>
        public static readonly IReadOnlyDictionary<string, bool> Global = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["url"] = true,
            ["token"] = true,
            ["token-file"] = true,
            ["output"] = true,
            ["json"] = false,
            ["timeout"] = true,
            ["help"] = false,
            ["version"] = false,
        };

        /// <summary>The options a command takes beyond the global ones: name to whether it takes a value.</summary>
        public static IReadOnlyDictionary<string, bool> OptionsOf(CommandSpec command)
        {
            Dictionary<string, bool> options = new Dictionary<string, bool>(Global, StringComparer.Ordinal);
            foreach (ParamSpec param in command.Params.Where(p => !p.Positional))
            {
                if (param.Type == ParamType.Secret)
                {
                    options[param.OptionName + "-env"] = true;
                    options[param.OptionName + "-file"] = true;
                }
                else
                {
                    options[param.OptionName] = param.Type != ParamType.Switch;
                }
            }
            if (command.KeepStoppedOption)
            {
                options["keep-stopped"] = false;
                options["definitions-url"] = true;
            }
            if (command.Destructive)
                options["yes"] = false;
            if (command.IssuesToken)
            {
                options["token-out"] = true;
                options["force"] = false;
            }
            if (command.CanBeXml)
                options["xml"] = false;
            if (command.Idempotent)
                options["idempotency-key"] = true;
            if (command.StartsJob)
                options["wait"] = false;
            if (command.Fanout)
            {
                options["all"] = false;
                options["urls"] = true;
            }
            if (command.Streams)
            {
                options["max-events"] = true;
                options["last-event-id"] = true;
            }
            return options;
        }

        public static ParsedCommandLine Parse(IReadOnlyList<string> args)
        {
            // Pass 1: which command? Its words are the first one or two arguments that are not options (global options may come before them).
            string group = null, verb = null;
            CommandSpec command = null;
            bool help = false, version = false;
            int wordsSeen = 0;
            bool endOfOptions = false;
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                if (!endOfOptions && arg == "--")
                {
                    endOfOptions = true;
                    continue;
                }

                if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
                {
                    string name = OptionName(arg, out bool hasValue);
                    if (name == "help" || name == "h" || name == "?")
                        help = true;
                    else if (name == "version")
                        version = true;
                    else if (!hasValue && Global.TryGetValue(name, out bool takesValue) && takesValue)
                        i++;
                    continue;
                }

                if (command != null)
                    continue;

                wordsSeen++;
                if (group == null && wordsSeen == 1)
                {
                    CommandSpec top = CommandTable.Find(null, arg);
                    if (top != null)
                    {
                        command = top;
                        verb = arg;
                    }
                    else if (CommandTable.IsGroup(arg))
                    {
                        group = arg;
                    }
                    else if (!help && !version)
                    {
                        throw new UsageException("Unknown command \"" + Safe(arg) + "\". Run halcyon-admin --help for the commands.");
                    }
                }
                else if (group != null && verb == null)
                {
                    verb = arg;
                    command = CommandTable.Find(group, arg);
                    if (command == null && !help)
                        throw new UsageException("Unknown command \"" + group + " " + Safe(arg) + "\". Run halcyon-admin " + group + " --help for its commands.");
                }
            }

            if (version)
                return new ParsedCommandLine { Version = true, Options = new Dictionary<string, List<string>>(), Positionals = Array.Empty<string>() };
            if (help || command == null)
            {
                return new ParsedCommandLine
                {
                    Command = command,
                    Group = command == null ? group : null,
                    Help = true,
                    Options = new Dictionary<string, List<string>>(),
                    Positionals = Array.Empty<string>(),
                };
            }

            // Pass 2: the options and the positional arguments, now that their arity is known.
            IReadOnlyDictionary<string, bool> known = OptionsOf(command);
            Dictionary<string, List<string>> options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            List<string> positionals = new List<string>();
            int wordsToSkip = command.Group == null ? 1 : 2;
            endOfOptions = false;
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                if (!endOfOptions && arg == "--")
                {
                    endOfOptions = true;
                    continue;
                }

                if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
                {
                    string name = OptionName(arg, out bool hasValue);
                    if (!known.TryGetValue(name, out bool takesValue))
                        throw new UsageException("Unknown option --" + Safe(name) + " for \"" + command.Name + "\". Run halcyon-admin " + command.Name + " --help.");

                    string value = null;
                    if (takesValue)
                    {
                        if (hasValue)
                        {
                            value = arg.Substring(arg.IndexOf('=') + 1);
                        }
                        else if (i + 1 < args.Count)
                        {
                            value = args[++i];
                        }
                        else
                        {
                            throw new UsageException("Option --" + name + " needs a value.");
                        }
                    }
                    else if (hasValue)
                    {
                        throw new UsageException("Option --" + name + " takes no value.");
                    }

                    if (!options.TryGetValue(name, out List<string> values))
                        options[name] = values = new List<string>();
                    else if (!IsRepeatable(command, name))
                        throw new UsageException("Option --" + name + " was given twice.");
                    values.Add(value);
                    continue;
                }

                if (wordsToSkip > 0)
                {
                    wordsToSkip--;
                    continue;
                }

                positionals.Add(arg);
            }

            return new ParsedCommandLine { Command = command, Options = options, Positionals = positionals };
        }

        private static bool IsRepeatable(CommandSpec command, string option)
        {
            return command.Params.Any(p => (p.Type == ParamType.ScopeList || p.Type == ParamType.StringList) && p.OptionName == option);
        }

        /// <summary>The option's name without dashes; <paramref name="hasValue"/> is true for <c>--name=value</c>.</summary>
        private static string OptionName(string arg, out bool hasValue)
        {
            string text = arg.StartsWith("--", StringComparison.Ordinal) ? arg.Substring(2) : arg.Substring(1);
            int equals = text.IndexOf('=');
            hasValue = equals >= 0;
            return equals >= 0 ? text.Substring(0, equals) : text;
        }

        /// <summary>A word of the command line, made safe to print back (an argument may be anything, and may hold a terminal's control characters).</summary>
        internal static string Safe(string text)
        {
            return Text.Clean(text, 80);
        }
    }
}
