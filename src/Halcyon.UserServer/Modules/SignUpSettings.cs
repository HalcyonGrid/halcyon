using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>[SignUp]</c> as the user server reads it (ADR 0051 decision 2, brief 123 item C1): the sign-up modes in force while there is no <c>signup_modes</c> row of <c>gridsettings</c>. Every switch is
    /// off unless set, so a grid that sets nothing has no sign-up. An unknown word, or <c>open</c> with <c>approval</c>, stops the start and names the key (never the word).
    /// </summary>
    public sealed class SignUpSettings
    {
        public const string SectionName = "SignUp";

        /// <summary>The modes, normalised (<see cref="SignUpModes.Normalise"/>): empty means sign-up is closed.</summary>
        public IReadOnlyList<string> Modes { get; private set; } = Array.Empty<string>();

        /// <summary><c>posts_per_address_hour</c>: sign-up posts from one address, whatever their outcome, in an hour (ADR 0051 decision 7). Past it the answer is "busy".</summary>
        public int PostsPerAddressPerHour { get; init; } = 20;

        /// <summary><c>accounts_per_address_day</c>: accounts made by sign-up from one address in a day.</summary>
        public int AccountsPerAddressPerDay { get; init; } = 3;

        /// <summary><c>accounts_per_hour</c>: accounts made by sign-up on the whole grid in an hour, a brake on a flood from many addresses.</summary>
        public int AccountsPerHour { get; init; } = 30;

        /// <summary><c>wrong_codes_per_address_hour</c>: wrong invitation codes from one address in an hour (ADR 0051 decision 7); past it the answer is "busy", before the table of codes is read.</summary>
        public int WrongCodesPerAddressPerHour { get; init; } = 10;

        /// <summary><c>resident_invites</c>: how many unused codes a resident may hold at once; 0 (the default) means residents make none (ADR 0051 decision 5.4).</summary>
        public int ResidentInvites { get; init; }

        /// <summary><c>resident_invite_min_account_days</c>: how old an account must be before it may make a code.</summary>
        public int ResidentInviteMinAccountDays { get; init; } = 30;

        /// <summary><c>invite_history_days</c>: how long an ended code and its uses are kept (ADR 0051 decision 16).</summary>
        public int InviteHistoryDays { get; init; } = 90;

        /// <summary><c>application_days</c>: how long an application waits for an operator, and how long an approved one may be finished (ADR 0051 decision 6.4).</summary>
        public int ApplicationDays { get; init; } = 14;

        /// <summary><c>applications_pending_max</c>: how many applications may wait at once; past it the form says applications are closed for now.</summary>
        public int ApplicationsPendingMax { get; init; } = 500;

        /// <summary><c>applications_per_address_day</c>: applications from one address in a day (ADR 0051 decision 7).</summary>
        public int ApplicationsPerAddressPerDay { get; init; } = 3;

        /// <summary><c>applications_per_hour</c>: applications stored on the whole grid in an hour, a brake on a flood from many addresses (review M1; the counterpart of <see cref="AccountsPerHour"/>).</summary>
        public int ApplicationsPerHour { get; init; } = 30;

        /// <summary><c>ask_note</c>: whether the form asks the applicant for a note for the operator.</summary>
        public bool AskNote { get; init; } = true;

        /// <exception cref="InvalidOperationException">A word is not a mode, or the modes contradict each other; the message names the key and quotes nothing.</exception>
        public static SignUpSettings From(IConfigSource source)
        {
            IConfig config = source?.Configs[SectionName];
            string text = config?.Get("modes") ?? String.Empty;

            // A TOML array arrives as its elements joined with commas; a string may be written the same way.
            string[] words = text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string problem = SignUpModes.Problem(words);
            if (problem != null)
                throw new InvalidOperationException("[SignUp] modes: " + problem + ". Fix it or remove it; sign-up is off while it is empty.");

            return new SignUpSettings
            {
                Modes = SignUpModes.Normalise(words),
                PostsPerAddressPerHour = Limit(config, "posts_per_address_hour", 20),
                AccountsPerAddressPerDay = Limit(config, "accounts_per_address_day", 3),
                AccountsPerHour = Limit(config, "accounts_per_hour", 30),
                WrongCodesPerAddressPerHour = Limit(config, "wrong_codes_per_address_hour", 10),
                ResidentInvites = Range(config, "resident_invites", 0, 0, 1000),
                ResidentInviteMinAccountDays = Range(config, "resident_invite_min_account_days", 30, 0, 3650),
                InviteHistoryDays = Range(config, "invite_history_days", 90, 1, 3650),
                ApplicationDays = Range(config, "application_days", 14, 1, 3650),
                ApplicationsPendingMax = Limit(config, "applications_pending_max", 500),
                ApplicationsPerAddressPerDay = Limit(config, "applications_per_address_day", 3),
                ApplicationsPerHour = Limit(config, "applications_per_hour", 30),
                AskNote = config?.GetBoolean("ask_note", true) ?? true,
            };
        }

        /// <summary>The most any of the throttles may be set to: a limit is a bound, and a number beyond this is a mistake.</summary>
        public const int MaximumLimit = 1000000;

        private static int Range(IConfig config, string key, int fallback, int minimum, int maximum)
        {
            int value = config?.GetInt(key, fallback) ?? fallback;
            if (value < minimum || value > maximum)
                throw new InvalidOperationException("[SignUp] " + key + " must be " + minimum + " to " + maximum + " (default " + fallback + ").");
            return value;
        }

        private static int Limit(IConfig config, string key, int fallback)
        {
            int value = config?.GetInt(key, fallback) ?? fallback;
            if (value < 1 || value > MaximumLimit)
                throw new InvalidOperationException("[SignUp] " + key + " must be 1 to " + MaximumLimit + " (default " + fallback + ").");
            return value;
        }
    }

    /// <summary>
    /// <c>[AccountService]</c> as the user server reads it (ADR 0051 decision 1.3): the secret of the account service channel, the <c>POST /account-service/v1/...</c> routes the grid pages call. It comes from the
    /// environment (<c>HALCYON__ACCOUNTSERVICE__TOKEN</c>) or from a file (<c>token_file</c>) and never from a settings file; <c>token_previous</c> is the secret being rotated out. With no token the routes are not
    /// there at all, which is the default. A problem stops the start and names the key, never a value.
    /// </summary>
    public sealed class AccountServiceSettings
    {
        public const string SectionName = "AccountService";

        /// <summary>The shortest secret accepted: a generated one is far longer (<c>halcyon-admin grid init</c> makes 43 characters).</summary>
        public const int MinimumTokenLength = 32;

        private const int MaximumSecretFileBytes = 4096;

        public string Token { get; set; } = String.Empty;

        public string PreviousToken { get; set; } = String.Empty;

        /// <summary>True when there is a token: the routes are registered.</summary>
        public bool Enabled
        {
            get { return !String.IsNullOrEmpty(Token); }
        }

        /// <param name="merged">The settings file with the environment merged over it (what the user server reads).</param>
        /// <param name="environment">The process's environment variables: where the secret itself is read from.</param>
        /// <exception cref="InvalidOperationException">The secret is in the settings file, too short, unreadable, set twice, or the previous one is the current one.</exception>
        public static AccountServiceSettings From(IConfigSource merged, IDictionary environment)
        {
            IConfig config = merged?.Configs[SectionName];
            string token = ReadSecret(config, environment, "token");
            string previous = ReadSecret(config, environment, "token_previous");

            if (previous.Length > 0 && token.Length == 0)
                throw new InvalidOperationException("[AccountService] token_previous is set but token is not: set token, or remove token_previous.");
            if (previous.Length > 0 && String.Equals(previous, token, StringComparison.Ordinal))
                throw new InvalidOperationException("[AccountService] token_previous is the same as token: rotating means a new token and the old one in token_previous.");

            return new AccountServiceSettings { Token = token, PreviousToken = previous };
        }

        private static string ReadSecret(IConfig config, IDictionary environment, string key)
        {
            string fromEnvironment = EnvironmentValue(environment, EnvironmentConfigSource.VariableName(SectionName, key));
            string inConfiguration = config?.GetString(key, String.Empty) ?? String.Empty;
            string fileKey = key + "_file";
            string file = config?.GetString(fileKey, String.Empty) ?? String.Empty;

            // The merged configuration holds the environment's value too, so a value there that the environment does not have is in a settings file.
            if (inConfiguration.Length > 0 && fromEnvironment.Length == 0)
            {
                throw new InvalidOperationException("[AccountService] " + key + " is set in a settings file: a secret is never kept in one. Set "
                    + EnvironmentConfigSource.VariableName(SectionName, key) + " in the environment, or " + fileKey + " to the path of a file that holds it.");
            }

            string value = fromEnvironment;
            if (!String.IsNullOrWhiteSpace(file))
            {
                if (value.Length > 0)
                    throw new InvalidOperationException("[AccountService] " + key + " and " + fileKey + " are both set; set one.");
                value = ReadFile(key, fileKey, file);
            }

            if (value.Length > 0 && value.Length < MinimumTokenLength)
                throw new InvalidOperationException("[AccountService] " + key + " is shorter than " + MinimumTokenLength + " characters: it is a secret, not a word (halcyon-admin grid init makes a good one).");
            return value;
        }

        private static string EnvironmentValue(IDictionary environment, string name)
        {
            if (environment == null)
                return String.Empty;
            foreach (DictionaryEntry entry in environment)
            {
                if (entry.Key is string key && String.Equals(key, name, StringComparison.OrdinalIgnoreCase) && entry.Value is string text)
                    return text.Trim();
            }
            return String.Empty;
        }

        private static string ReadFile(string key, string fileKey, string file)
        {
            string path = Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(Util.configDir(), file));
            try
            {
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                byte[] buffer = new byte[MaximumSecretFileBytes + 1];
                int length = 0;
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
                    length += read;
                if (length > MaximumSecretFileBytes)
                    throw new InvalidOperationException("[AccountService] " + fileKey + " " + path + " is larger than " + MaximumSecretFileBytes + " bytes. Is it the right file? A secret file holds only the secret.");

                string content = new UTF8Encoding(false).GetString(buffer, 0, length).TrimEnd('\r', '\n');
                if (content.Length == 0)
                    throw new InvalidOperationException("[AccountService] " + fileKey + " " + path + " is empty. Put the secret in it, or remove " + fileKey + ".");
                return content;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new InvalidOperationException("[AccountService] " + fileKey + " " + path + " cannot be read (" + e.GetType().Name + ").");
            }
        }
    }
}
