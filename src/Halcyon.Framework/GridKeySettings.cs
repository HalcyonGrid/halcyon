using System;
using Halcyon.Configuration;

namespace Halcyon.Framework
{
    /// <summary>What a process found when it checked its grid keys: a <see cref="Problem"/> (it must not start) or a <see cref="Warning"/> (it starts, once, and says why that is risky), or neither.</summary>
    public sealed class GridKeyCheck
    {
        /// <summary>The fatal message, naming each setting at fault and how to fix it; null when the process may start. Never quotes a key.</summary>
        public string Problem { get; set; }

        /// <summary>The one warning of a process that starts on a default key because the operator opted in; null otherwise.</summary>
        public string Warning { get; set; }
    }

    /// <summary>
    /// The grid keys (<c>grid_send_key</c>, <c>grid_recv_key</c> and the servers' <c>user_*</c>, <c>asset_*</c> and <c>sim_*</c> pairs) are the grid's root secret: with the key a caller
    /// is any avatar and can rez anything in any region (handoff brief 64). Their default used to be the literal text <c>null</c>, which nothing refused, so a process that was never given
    /// a key accepted a header anyone could write. Now a key that is empty or <c>null</c> stops the process at start-up with a message that names the setting and says how to make a key,
    /// unless <c>allow_insecure_grid_key</c> is true, for a deliberately insecure setup (a throwaway grid on one machine); that starts with one warning. A key that is not set at all is
    /// refused even then. The send and the receive key are each checked.
    /// </summary>
    public static class GridKeySettings
    {
        /// <summary>The section a region reads its keys and the opt-in from.</summary>
        public const string Section = "Network";

        /// <summary>The setting that lets a process start on a default key (off by default).</summary>
        public const string AllowInsecureSetting = "allow_insecure_grid_key";

        /// <summary>The settings a region checks: the key it sends to the grid and user servers and to its neighbours, and the key it expects from the grid server.</summary>
        public static readonly string[] RegionSettings = { "grid_send_key", "grid_recv_key" };

        /// <summary>A key shorter than this starts the process with a warning (never a refusal: the operator decides); <c>openssl rand -hex 32</c> makes 64.</summary>
        public const int MinimumKeyLength = 16;

        private const string HowToFix = "Set it to a long random secret that every process of the grid shares: `halcyon-admin grid init` writes one, or make one with `openssl rand -hex 32`. ";

        /// <summary>True for a key nothing may be protected with: absent, empty or white space, or the literal <c>null</c> (any case), which is what the sample configuration used to say.</summary>
        public static bool IsDefault(string key)
        {
            if (key == null)
                return true;
            string trimmed = key.Trim();
            return trimmed.Length == 0 || String.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Logs what a check found, the problem as one fatal line and the warning as one warning (nothing else is ever said), and says whether the process may start.</summary>
        public static bool Enforce(log4net.ILog log, GridKeyCheck check)
        {
            if (check.Problem != null)
            {
                log.FatalFormat("[CONFIG] {0}", check.Problem);
                return false;
            }

            if (check.Warning != null)
                log.WarnFormat("[CONFIG] {0}", check.Warning);
            return true;
        }

        /// <summary>The check of a region's <c>[Network]</c> section.</summary>
        public static GridKeyCheck CheckRegion(IConfigSource source)
        {
            IConfig network = source == null ? null : source.Configs[Section];
            bool allow = network != null && network.GetBoolean(AllowInsecureSetting, false);

            (string, string)[] keys = new (string, string)[RegionSettings.Length];
            for (int i = 0; i < RegionSettings.Length; i++)
                keys[i] = ("[" + Section + "] " + RegionSettings[i], network == null ? null : network.GetString(RegionSettings[i], null));

            return Check("[" + Section + "] " + AllowInsecureSetting + " = true", allow, false, keys, "in the region's configuration (Halcyon.toml or HALCYON__NETWORK__<NAME> in the environment)");
        }

        /// <summary>
        /// The check of a grid server's XML configuration file. <paramref name="file"/> is its name for the message; <paramref name="keys"/> are the attribute names and their values after
        /// <c>$NAME</c> expansion. A value that still starts with <c>$</c> is an environment variable nobody set, which is the file's own text: a public string, so it is refused.
        /// </summary>
        public static GridKeyCheck Check(string file, bool allowInsecure, bool expandsReferences, params (string Name, string Value)[] keys)
        {
            return Check(AllowInsecureSetting + "=\"true\"", allowInsecure, expandsReferences, keys, "in " + file);
        }

        private static GridKeyCheck Check(string optInText, bool allowInsecure, bool expandsReferences, (string Name, string Value)[] keys, string where)
        {
            System.Text.StringBuilder notSet = new System.Text.StringBuilder();
            System.Text.StringBuilder unresolved = new System.Text.StringBuilder();
            System.Text.StringBuilder defaults = new System.Text.StringBuilder();
            System.Text.StringBuilder literalReferences = new System.Text.StringBuilder();
            System.Text.StringBuilder shortKeys = new System.Text.StringBuilder();

            foreach ((string name, string value) in keys)
            {
                string trimmed = value == null ? String.Empty : value.Trim();
                if (trimmed.Length == 0)
                    Append(notSet, name);
                else if (expandsReferences && trimmed.Length > 1 && trimmed[0] == '$')
                    Append(unresolved, name);
                else if (!expandsReferences && trimmed.Length > 1 && trimmed[0] == '$')
                    Append(literalReferences, name);
                else if (IsDefault(trimmed))
                    Append(defaults, name);
                else if (trimmed.Length < MinimumKeyLength)
                    Append(shortKeys, name);
            }

            if (notSet.Length > 0 || unresolved.Length > 0 || literalReferences.Length > 0 || (defaults.Length > 0 && !allowInsecure))
            {
                System.Text.StringBuilder message = new System.Text.StringBuilder();
                if (notSet.Length > 0)
                    message.Append(notSet).Append(" is not set (").Append(where).Append("). ");
                if (unresolved.Length > 0)
                    message.Append(unresolved).Append(" names an environment variable that is not set (").Append(where).Append("). ");
                if (literalReferences.Length > 0)
                    message.Append(literalReferences).Append(" begins with $, but the configuration here does not expand references: the text would be used as the key, as written, and it is not a secret (").Append(where).Append("). Write the literal secret, or set it from its config source. ");
                if (defaults.Length > 0 && !allowInsecure)
                    message.Append(defaults).Append(" is the literal \"null\" (").Append(where).Append("), which anyone can send. ");
                message.Append("Without a real key anyone who can reach this process could log in as any avatar and rez any object. ");
                message.Append(HowToFix);
                message.Append("Only for a deliberately insecure setup (a throwaway grid on one machine) set ").Append(optInText).Append(" to start with the literal \"null\" anyway; it stays refused for a key that is not set. See docs/security.md.");
                return new GridKeyCheck { Problem = message.ToString() };
            }

            string warning = null;
            if (defaults.Length > 0)
            {
                warning = "The grid key " + defaults + " is the literal \"null\" and allow_insecure_grid_key is on: anyone who can reach this process's HTTP port can log in as any avatar and rez any object. "
                    + "Use this only on a grid nobody else can reach; otherwise set a real key (`openssl rand -hex 32`) and remove allow_insecure_grid_key.";
            }

            if (shortKeys.Length > 0)
            {
                // Never the key itself, only which setting and the length that is wanted.
                warning = (warning == null ? String.Empty : warning + " ") + "The grid key " + shortKeys + " is under " + MinimumKeyLength + " characters, which a patient caller can guess. "
                    + "Use a long random secret (`openssl rand -hex 32`). The process starts anyway.";
            }

            if (warning != null)
                return new GridKeyCheck { Warning = warning };

            return new GridKeyCheck();
        }

        private static void Append(System.Text.StringBuilder list, string name)
        {
            if (list.Length > 0)
                list.Append(", ");
            list.Append(name);
        }
    }
}
