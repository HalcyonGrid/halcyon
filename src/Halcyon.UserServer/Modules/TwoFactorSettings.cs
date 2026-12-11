using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Security;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>[TwoFactor]</c> as the user server reads it (ADR 0051 decisions 2 and 12, brief 123 item C5 stage 1): the second factor is off unless <c>enabled</c>. With it on, the secret key is 64 hexadecimal characters (256
    /// bits) read from <c>secret_key_file</c> or from the environment's <c>HALCYON__TWOFACTOR__SECRET_KEY</c>, never from a settings file, and the user server does not start without it. <c>secret_key_previous_file</c> (or
    /// <c>secret_key_previous</c> in the environment) lets the key be changed: rows sealed under the previous key are read and sealed again under the new one. <c>remember_days</c> is how many days a remembered computer is
    /// remembered, 0 to 30 (0 remembers none). A problem stops the start and names the key, never what the key file held.
    /// </summary>
    public sealed class TwoFactorSettings
    {
        public const string SectionName = "TwoFactor";

        public const int DefaultRememberDays = 30;
        public const int MaximumRememberDays = 30;

        private const int MaximumKeyFileBytes = 4096;

        /// <summary>True when the second factor is switched on.</summary>
        public bool Enabled { get; private set; }

        /// <summary>The key ring (the key, and the previous key while one is being changed); null when not enabled.</summary>
        public TwoFactorKeys Keys { get; private set; }

        /// <summary>How many days a remembered computer is remembered; 0 remembers none.</summary>
        public int RememberDays { get; private set; } = DefaultRememberDays;

        /// <param name="merged">The settings file with the environment merged over it (what the user server reads).</param>
        /// <param name="environment">The process's environment variables: where the key itself is read from.</param>
        /// <exception cref="InvalidOperationException">A value is not acceptable; the message names the key and quotes no value.</exception>
        public static TwoFactorSettings From(IConfigSource merged, IDictionary environment)
        {
            IConfig config = merged?.Configs[SectionName];
            TwoFactorSettings settings = new TwoFactorSettings();

            string enabled = (config?.Get("enabled") ?? String.Empty).Trim();
            if (enabled.Length > 0)
            {
                if (String.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase))
                    settings.Enabled = true;
                else if (!String.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("[TwoFactor] enabled is neither true nor false.");
            }

            string days = (config?.Get("remember_days") ?? String.Empty).Trim();
            if (days.Length > 0)
            {
                if (!Int32.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value > MaximumRememberDays)
                    throw new InvalidOperationException("[TwoFactor] remember_days is a whole number of days from 0 to " + MaximumRememberDays + ".");
                settings.RememberDays = value;
            }

            // A switch that is off reads no key: a grid that never uses the second factor has no file to keep right.
            if (!settings.Enabled)
                return settings;

            byte[] current = ReadKey(config, environment, "secret_key");
            byte[] previous = ReadKey(config, environment, "secret_key_previous");
            if (current == null)
            {
                throw new InvalidOperationException(previous != null
                    ? "[TwoFactor] secret_key_previous is set but the key is not: set [TwoFactor] secret_key_file (or " + EnvironmentConfigSource.VariableName(SectionName, "secret_key") + "), or remove secret_key_previous."
                    : "[TwoFactor] enabled needs a key: set [TwoFactor] secret_key_file to a file of 64 hexadecimal characters (or " + EnvironmentConfigSource.VariableName(SectionName, "secret_key") + " in the environment). halcyon-admin grid init makes one.");
            }
            if (previous != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(current, previous))
                throw new InvalidOperationException("[TwoFactor] secret_key_previous is the same as the key: changing the key means a new key and the old one in secret_key_previous.");

            settings.Keys = new TwoFactorKeys(current, previous);
            return settings;
        }

        // The key named by <key> (environment) or <key>_file; null when neither is set.
        private static byte[] ReadKey(IConfig config, IDictionary environment, string key)
        {
            string variable = EnvironmentConfigSource.VariableName(SectionName, key);
            string fromEnvironment = EnvironmentValue(environment, variable);
            string inConfiguration = config?.GetString(key, String.Empty) ?? String.Empty;
            string fileKey = key + "_file";
            string file = config?.GetString(fileKey, String.Empty) ?? String.Empty;

            // The merged configuration holds the environment's value too, so a value there that the environment does not have is in a settings file.
            if (inConfiguration.Length > 0 && fromEnvironment.Length == 0)
            {
                throw new InvalidOperationException("[TwoFactor] " + key + " is set in a settings file: a key is never kept in one. Set " + variable + " in the environment, or " + fileKey
                    + " to the path of a file that holds it.");
            }

            string text = fromEnvironment;
            string where = "[TwoFactor] " + key;
            bool fromFile = !String.IsNullOrWhiteSpace(file);
            if (fromFile)
            {
                if (text.Length > 0)
                    throw new InvalidOperationException("[TwoFactor] " + key + " and " + fileKey + " are both set; set one.");
                text = ReadFile(fileKey, file);
                where = "[TwoFactor] " + fileKey;
            }

            if (text.Length == 0 && !fromFile)
                return null;
            if (!TwoFactorKeys.TryParseKey(text, out byte[] bytes))
                throw new InvalidOperationException(where + " is not 64 hexadecimal characters (a 256 bit key). halcyon-admin grid init makes one.");
            return bytes;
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

        private static string ReadFile(string fileKey, string file)
        {
            string path = Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(Util.configDir(), file));
            try
            {
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                byte[] buffer = new byte[MaximumKeyFileBytes + 1];
                int length = 0;
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
                    length += read;
                if (length > MaximumKeyFileBytes)
                    throw new InvalidOperationException("[TwoFactor] " + fileKey + " " + path + " is larger than " + MaximumKeyFileBytes + " bytes: it is not a key file. It holds 64 hexadecimal characters.");

                return new UTF8Encoding(false).GetString(buffer, 0, length).Trim();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new InvalidOperationException("[TwoFactor] " + fileKey + " " + path + " cannot be read (" + e.GetType().Name + ").");
            }
        }
    }
}
