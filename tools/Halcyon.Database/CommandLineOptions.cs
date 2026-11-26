using System;
using System.Collections.Generic;
using System.IO;

namespace Halcyon.Database
{
    /// <summary>
    /// The command line of hc-database, which is the command line of the hc-database.exe it replaces:
    /// <c>--init --type core --host localhost --user root --password secret</c>. Each option may be written
    /// <c>--name value</c>, <c>--name=value</c> or <c>--name:value</c>, with a single dash (<c>-name</c>) or a
    /// slash (<c>/name</c>) in place of the double dash, and the short forms also as <c>-hlocalhost</c>.
    /// </summary>
    public sealed class CommandLineOptions
    {
        private sealed class Spec
        {
            public string Name;
            public string Short;
            public bool TakesValue;
            public string Description;
        }

        private static readonly Spec[] Specs =
        {
            new Spec { Name = "init", TakesValue = false, Description = "Initializes a new halcyon database" },
            new Spec { Name = "upgrade", TakesValue = false, Description = "Brings an existing halcyon database up to date by running the upgrade scripts it has not had; safe to repeat" },
            new Spec { Name = "type", Short = "t", TakesValue = true, Description = "Specifies the halcyon database type (core, rdb, both)" },
            new Spec { Name = "host", Short = "h", TakesValue = true, Description = "Specifies the database hostname" },
            new Spec { Name = "port", TakesValue = true, Description = "Specifies the database port (default 3306)" },
            new Spec { Name = "user", Short = "u", TakesValue = true, Description = "Specifies the database username" },
            new Spec { Name = "password", Short = "p", TakesValue = true, Description = "Specifies the database password (default: none)" },
            new Spec { Name = "schema", Short = "s", TakesValue = true, Description = "Specifies the name of the database schema (default: halcyon for core, halcyon_rdb for rdb)" },
            new Spec { Name = "access-apply", TakesValue = true, Description = "Applies a role template (administrator, observer, or a custom one) to the account named by --account: grants each scope on its list the account lacks, and nothing else. Run on the server with the database credentials, not through the API; safe to repeat" },
            new Spec { Name = "access-grant", TakesValue = true, Description = "Grants one scope (for example auth:login) to the account named by --account; safe to repeat" },
            new Spec { Name = "access-remove", TakesValue = true, Description = "Removes one scope, or 'all' of them, from the account named by --account, and revokes the account's admin API tokens (running API processes pick that up within seconds)" },
            new Spec { Name = "access-show", TakesValue = false, Description = "Shows the scopes the account named by --account holds" },
            new Spec { Name = "access-holders", TakesValue = true, Description = "Lists the accounts (by id) that hold a scope" },
            new Spec { Name = "ssl-mode", TakesValue = true, Description = "Whether the connection to the database server is encrypted: none, preferred (the default: encrypted when the server offers it) or required (refused when it cannot be)" },
            new Spec { Name = "account", TakesValue = true, Description = "The avatar's name for the --access-* commands, as \"First Last\" (--user is the database account)" },
            new Spec { Name = "if-empty", TakesValue = false, Description = "Does nothing, successfully, when the schema already has tables (for a command that runs on every start)" },
            new Spec { Name = "upgrade-existing", TakesValue = false, Description = "With --init --if-empty: a schema that already has tables is upgraded (as --upgrade does) instead of left as it is; for the test grids' db-init step" },
            new Spec { Name = "help", Short = "?", TakesValue = false, Description = "Prints this help message" },
        };

        public DatabaseOperation Operation { get; private set; }
        public bool Help { get; private set; }
        public string Type { get; private set; }
        public string Host { get; private set; }
        public int? Port { get; private set; }
        public string User { get; private set; }
        public string Password { get; private set; }
        public string Schema { get; private set; }

        /// <summary>The template to apply (<c>--access-apply</c>), the scope to grant (<c>--access-grant</c>) or remove (<c>--access-remove</c>, or <c>all</c>), or to list the holders of (<c>--access-holders</c>).</summary>
        public string AccessApply { get; private set; }

        public string AccessGrant { get; private set; }

        public string AccessRemove { get; private set; }

        public bool AccessShow { get; private set; }

        public string AccessHolders { get; private set; }

        /// <summary>The avatar's name, "First Last", for the access commands.</summary>
        public string Account { get; private set; }

        /// <summary>None, Preferred or Required (MySqlConnector's names); null leaves the connection library's default (Preferred).</summary>
        public string SslMode { get; private set; }

        /// <summary>Succeed without doing anything when the schema already has tables, instead of refusing.</summary>
        public bool IfEmpty { get; private set; }

        /// <summary>With <c>--init --if-empty</c>: upgrade a schema that already has tables instead of leaving it alone.</summary>
        public bool UpgradeExisting { get; private set; }

        /// <summary>What was wrong with the command line, if anything. Parsing carries on so that every problem is reported.</summary>
        public List<string> Errors { get; } = new List<string>();

        public static CommandLineOptions Parse(IList<string> args)
        {
            CommandLineOptions options = new CommandLineOptions();

            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                string prefix = PrefixOf(arg);
                if (prefix == null)
                {
                    options.Errors.Add("Unexpected argument: " + arg);
                    continue;
                }

                string body = arg.Substring(prefix.Length);
                string inlineValue = null;
                int split = body.IndexOfAny(new[] { '=', ':' });
                if (split >= 0)
                {
                    inlineValue = body.Substring(split + 1);
                    body = body.Substring(0, split);
                }

                Spec spec = Find(body);
                if (spec == null && prefix != "--" && inlineValue == null && body.Length > 1)
                {
                    // -hlocalhost: a short option with its value stuck on.
                    Spec shortSpec = Find(body.Substring(0, 1));
                    if (shortSpec != null && shortSpec.TakesValue)
                    {
                        spec = shortSpec;
                        inlineValue = body.Substring(1);
                    }
                }

                if (spec == null)
                {
                    options.Errors.Add("Unknown option: " + arg);
                    continue;
                }

                string value = null;
                if (spec.TakesValue)
                {
                    if (inlineValue != null)
                    {
                        value = inlineValue;
                    }
                    else if (i + 1 < args.Count)
                    {
                        value = args[++i];
                    }
                    else
                    {
                        options.Errors.Add("Missing value for option " + prefix + body);
                        continue;
                    }
                }
                else if (inlineValue != null)
                {
                    options.Errors.Add("Option " + prefix + body + " does not take a value");
                    continue;
                }

                options.Apply(spec, value);
            }

            if (options.UpgradeExisting && (options.Operation != DatabaseOperation.Init || !options.IfEmpty))
                options.Errors.Add("--upgrade-existing goes with --init --if-empty: it upgrades a schema that already has tables instead of leaving it alone.");

            return options;
        }

        private static string PrefixOf(string arg)
        {
            if (arg.Length < 2)
                return null;
            if (arg.StartsWith("--", StringComparison.Ordinal))
                return arg.Length > 2 ? "--" : null;
            if (arg[0] == '-' || arg[0] == '/')
                return arg.Substring(0, 1);
            return null;
        }

        private static Spec Find(string name)
        {
            foreach (Spec spec in Specs)
            {
                if (spec.Name == name || (spec.Short != null && spec.Short == name))
                    return spec;
            }
            return null;
        }

        private void Apply(Spec spec, string value)
        {
            switch (spec.Name)
            {
                case "init": SetOperation(DatabaseOperation.Init); break;
                case "upgrade": SetOperation(DatabaseOperation.Upgrade); break;
                case "access-apply": SetOperation(DatabaseOperation.Access); AccessApply = value; break;
                case "access-grant": SetOperation(DatabaseOperation.Access); AccessGrant = value; break;
                case "access-remove": SetOperation(DatabaseOperation.Access); AccessRemove = value; break;
                case "access-show": SetOperation(DatabaseOperation.Access); AccessShow = true; break;
                case "access-holders": SetOperation(DatabaseOperation.Access); AccessHolders = value; break;
                case "account": Account = value; break;
                case "ssl-mode":
                    string mode = value.ToLowerInvariant();
                    if (mode == "none" || mode == "preferred" || mode == "required")
                        SslMode = char.ToUpperInvariant(mode[0]) + mode.Substring(1);
                    else
                        Errors.Add("--ssl-mode is none, preferred or required.");
                    break;
                case "type": Type = value.ToLowerInvariant(); break;
                case "host": Host = value; break;
                case "user": User = value; break;
                case "password": Password = value; break;
                case "schema": Schema = value; break;
                case "if-empty": IfEmpty = true; break;
                case "upgrade-existing": UpgradeExisting = true; break;
                case "help": Help = true; break;
                case "port":
                    if (int.TryParse(value, out int port) && port > 0 && port <= 65535)
                        Port = port;
                    else
                        Errors.Add("Not a port number: " + value);
                    break;
            }
        }

        /// <summary>One operation per run: an init, an upgrade and the access commands do not mix, and neither do two access commands (which account, which change, would be a guess).</summary>
        private void SetOperation(DatabaseOperation operation)
        {
            if (Operation != DatabaseOperation.None)
                Errors.Add("Give one operation: --init, --upgrade, or one of the --access-* commands.");
            Operation = operation;
        }

        public static void WriteUsage(TextWriter writer)
        {
            writer.WriteLine();
            writer.WriteLine("Usage: hc-database --init|--upgrade --type core|rdb|both --host HOST --user USER [--password PASSWORD]");
            writer.WriteLine("       hc-database --access-apply TEMPLATE|--access-grant SCOPE|--access-remove SCOPE|all|--access-show --account \"First Last\" --host HOST --user USER [--password PASSWORD] [--schema SCHEMA]");
            writer.WriteLine("       hc-database --access-holders SCOPE --host HOST --user USER [--password PASSWORD] [--schema SCHEMA]");
            writer.WriteLine();
            writer.WriteLine("Options:");
            foreach (Spec spec in Specs)
            {
                string names = (spec.Short != null ? "-" + spec.Short + ", " : "    ") + "--" + spec.Name + (spec.TakesValue ? "=VALUE" : string.Empty);
                writer.WriteLine("  " + names.PadRight(24) + spec.Description);
            }
        }
    }
}
