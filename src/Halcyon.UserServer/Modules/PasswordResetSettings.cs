using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>[PasswordReset]</c> as the user server reads it (ADR 0051 decisions 2 and 9, brief 123 item C3 stage 1): the ways a resident may get a new password (<c>channels</c>; <c>operator_code</c> is the one there is, an operator
    /// makes a code and gives it to the resident; empty is off, which is the default and leaves every reset route out), how long a code lasts (<c>code_hours</c>, 1 to 168, a day by default) and the two limits of wrong tries an
    /// hour, per address and per account (<c>attempts_per_address_hour</c>, <c>attempts_per_account_hour</c>, 10 each; the address's refuses every try, the account's refuses a wrong code only and logs a line when it is reached). An unknown word or a number out of its range stops the start and names the key, never what was typed.
    /// </summary>
    public sealed class PasswordResetSettings
    {
        public const string SectionName = "PasswordReset";

        /// <summary>The one channel there is: the operator makes a code and gives it to the resident (<c>user reset-code</c>).</summary>
        public const string OperatorCode = "operator_code";

        /// <summary>The most any of the limits may be set to: a limit is a bound, and a number beyond this is a mistake.</summary>
        public const int MaximumLimit = 1000000;

        /// <summary>The channels in force, each once; empty means the feature is off.</summary>
        public IReadOnlyList<string> Channels { get; init; } = Array.Empty<string>();

        /// <summary>True when a channel is in force: the reset routes and the redeem call exist.</summary>
        public bool Enabled
        {
            get { return Channels.Count > 0; }
        }

        /// <summary><c>code_hours</c>: how long an operator's code lasts.</summary>
        public int CodeHours { get; init; } = PasswordResetCodes.DefaultHours;

        /// <summary><c>attempts_per_address_hour</c>: wrong tries from one address in an hour before every try from it is refused.</summary>
        public int AttemptsPerAddressPerHour { get; init; } = 10;

        /// <summary><c>attempts_per_account_hour</c>: wrong tries at one account's name in an hour, from every address, after which the user server logs one line with the account's id. It refuses nothing a right code would not be (review M1 of item C3).</summary>
        public int AttemptsPerAccountPerHour { get; init; } = 10;

        /// <exception cref="InvalidOperationException">A word is not a channel or a number is out of its range; the message names the key and quotes nothing.</exception>
        public static PasswordResetSettings From(IConfigSource source)
        {
            IConfig config = source?.Configs[SectionName];

            // A TOML array arrives as its elements joined with commas; a string may be written the same way (the environment's spelling).
            string text = config?.Get("channels") ?? String.Empty;
            string[] words = text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Any(w => !String.Equals(w, OperatorCode, StringComparison.Ordinal)))
                throw new InvalidOperationException("[PasswordReset] channels: the only channel is \"" + OperatorCode + "\". Fix it or remove it; password reset is off while it is empty.");

            return new PasswordResetSettings
            {
                Channels = words.Distinct(StringComparer.Ordinal).ToArray(),
                CodeHours = Range(config, "code_hours", PasswordResetCodes.DefaultHours, 1, PasswordResetCodes.MaxHours),
                AttemptsPerAddressPerHour = Range(config, "attempts_per_address_hour", 10, 1, MaximumLimit),
                AttemptsPerAccountPerHour = Range(config, "attempts_per_account_hour", 10, 1, MaximumLimit),
            };
        }

        private static int Range(IConfig config, string key, int fallback, int minimum, int maximum)
        {
            int value = config?.GetInt(key, fallback) ?? fallback;
            if (value < minimum || value > maximum)
                throw new InvalidOperationException("[PasswordReset] " + key + " must be " + minimum + " to " + maximum + " (default " + fallback + ").");
            return value;
        }
    }
}
