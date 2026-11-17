using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace Halcyon.Configuration
{
    /// <summary>
    /// The configuration file format (ADR 0016): TOML 1.0, read with Tomlyn. A table is a section and its keys are the
    /// settings; the section and key names are the ones the INI files used. A TOML integer, float or boolean is read as
    /// its canonical text, an array as its elements joined with commas, a date as ISO 8601.
    ///
    /// Rejected with an error that names the file and the position: a key outside any section (INI ignored those,
    /// which hid typos), a table nested inside a section, and an array of tables. Write a section name that contains
    /// a dot or a space in quotes: <c>["My Region.1"]</c>.
    /// </summary>
    public sealed class TomlConfigSource : ConfigSource
    {
        public TomlConfigSource()
        {
        }

        /// <summary>Reads a file. A missing file is a <see cref="FileNotFoundException"/>.</summary>
        public TomlConfigSource(string path)
        {
            Load(File.ReadAllText(path), path);
            SavePath = path;
        }

        public static TomlConfigSource Parse(string text, string sourceName)
        {
            TomlConfigSource source = new TomlConfigSource();
            source.Load(text, sourceName);
            return source;
        }

        /// <summary>Where the file was read from, and where <see cref="Save()"/> writes.</summary>
        public string SavePath { get; private set; }

        public void Save()
        {
            if (SavePath == null)
                throw new InvalidOperationException("The configuration was not read from a file; use Save(path)");
            Save(SavePath);
        }

        /// <summary>Writes generated TOML: sections and keys in order, typed literals only where the text round-trips, no comments.</summary>
        public void Save(string path)
        {
            File.WriteAllText(path, ToString(), new UTF8Encoding(false));
            SavePath = path;
        }

        public override string ToString()
        {
            return Generate(this);
        }

        /// <summary>Writes any source (whatever it was read from, layered or not) as generated TOML.</summary>
        public static void Write(IConfigSource source, string path)
        {
            File.WriteAllText(path, Generate(source), new UTF8Encoding(false));
        }

        /// <summary>The generated TOML for a source.</summary>
        public static string Generate(IConfigSource source)
        {
            TomlTable root = new TomlTable();
            foreach (IConfig config in source.Configs)
            {
                TomlTable table = new TomlTable();
                string[] keys = config.GetKeys();
                string[] values = config.GetValues();
                for (int i = 0; i < keys.Length; i++)
                    table[keys[i]] = ConfigValues.ToTomlValue(values[i]);
                root[config.Name] = table;
            }
            return TomlSerializer.Serialize(root);
        }

        private void Load(string text, string sourceName)
        {
            TomlTable root;
            try
            {
                // The strict parse is what rejects what TOML forbids (a repeated key or table); the model reader below does not.
                Tomlyn.Parsing.SyntaxParser.ParseStrict(text, sourceName);
                root = TomlSerializer.Deserialize<TomlTable>(text, new TomlSerializerOptions { SourceName = sourceName, DuplicateKeyHandling = TomlDuplicateKeyHandling.Error });
            }
            catch (TomlException e)
            {
                // Tomlyn's message quotes the tokens it did not understand, which in an unquoted token or connection string is the secret
                // itself: say where and which key, never what the text was, and keep the exception out of the chain for the same reason.
                throw new ConfigException(DescribeSyntaxError(sourceName, text, e.Line, e.Column));
            }

            foreach (KeyValuePair<string, object> entry in root)
            {
                TomlTable table = entry.Value as TomlTable;
                if (table == null)
                {
                    // The key is named only when it looks like a setting's name (SafeSettingName): a secret pasted at the top of the file is a key too.
                    int line = FirstContentLine(text);
                    string named = SafeSettingName(entry.Key) == null ? String.Empty : "\"" + entry.Key + "\" ";
                    throw new ConfigException((sourceName ?? "TOML text") + (line > 0 ? "(" + line + ")" : "") + ": " + (line > 0 ? "line " + line + ": " : "") + named
                        + "is outside any [section]. Put it under a [section] heading; every setting belongs to one. The text of the line is not shown, "
                        + "because it may be private.");
                }

                ConfigSection section = (ConfigSection)(Configs[entry.Key] ?? Configs.Add(entry.Key));
                foreach (KeyValuePair<string, object> setting in table)
                    section.SetText(setting.Key, TextOf(sourceName, entry.Key, setting.Key, setting.Value));
            }
        }

        private static string TextOf(string sourceName, string section, string key, object value)
        {
            if (value is TomlTable)
            {
                throw new ConfigException(Where(sourceName) + "[" + section + "." + key + "] is a table inside a section, which is not supported. "
                    + "Settings are plain keys; if \"" + section + "." + key + "\" is a section name that contains a dot, quote it: [\"" + section + "." + key + "\"].");
            }

            if (value is TomlTableArray)
                throw new ConfigException(Where(sourceName) + "[[" + section + "." + key + "]] (an array of tables) is not supported in a section.");

            if (value is IEnumerable && !(value is string))
            {
                foreach (object element in (IEnumerable)value)
                {
                    if (element is TomlTable || element is TomlTableArray)
                        throw new ConfigException(Where(sourceName) + "[" + section + "] " + key + " is an array of tables, which is not supported.");
                }
            }

            return ConfigValues.ToText(value);
        }

        private static string Where(string sourceName)
        {
            return (sourceName ?? "TOML text") + ": ";
        }

        /// <summary>
        /// A fixed sentence with the position and, when the line is <c>key = value</c> with a key that looks like a setting's name, that name. The
        /// text of the line is never part of it: it may be a password or token that was written without its quotes, or a secret pasted on a
        /// line of its own, which the parser reads as a key (a base64 token's <c>==</c> padding makes the rest of the line a bad value). A line
        /// that is not <c>key = value</c> says only that: nothing of it is echoed.
        /// </summary>
        private static string DescribeSyntaxError(string sourceName, string text, int? line, int? column)
        {
            string name = sourceName ?? "TOML text";
            if (!line.HasValue)
                return name + ": not valid TOML.";

            string position = name + "(" + line + (column.HasValue ? "," + column : "") + "): ";
            string fixedHint = " A value is quoted text (\"...\"), a number, true or false, or an array; a key or a section is written once. "
                + "The text of the line is not shown, because the value may be private.";

            string content = String.Empty;
            string[] lines = (text ?? String.Empty).Split('\n');
            if (line.Value >= 1 && line.Value <= lines.Length)
                content = lines[line.Value - 1];

            if (content.TrimStart().StartsWith("[", StringComparison.Ordinal))
                return position + "line " + line + " is not a valid [section] header." + fixedHint;

            string key = SettingNameOn(content);
            if (key != null)
                return position + "not valid TOML at line " + line + ", key '" + key + "'." + fixedHint;

            return position + "line " + line + " is not key = value (or is inside a value that spans lines)." + fixedHint;
        }

        /// <summary>
        /// The key of a <c>key = value</c> line, only when it can be shown: the line has a value that does not start with another <c>=</c>
        /// (<c>token==</c> is a token with padding, not a key), and the key looks like a setting's name (<see cref="SafeSettingName"/>).
        /// </summary>
        private static string SettingNameOn(string content)
        {
            int equals = content.IndexOf('=');
            if (equals <= 0)
                return null;

            string value = content.Substring(equals + 1).Trim();
            if (value.Length == 0 || value[0] == '=')
                return null;

            return SafeSettingName(content.Substring(0, equals).Trim());
        }

        /// <summary>
        /// The name when it looks like the name of a setting and not like a secret that sits where a name goes: lower case with digits and
        /// underscores (<c>token</c>, <c>core_connection_string</c>), at most 40 characters, and either an underscore in it or 16 characters
        /// or fewer. A base64 or hex token, a mixed-case string or a long run of letters is not a name. Null when it is not.
        /// </summary>
        private static string SafeSettingName(string candidate)
        {
            if (String.IsNullOrEmpty(candidate) || candidate.Length > 40 || !Char.IsAsciiLetterLower(candidate[0]))
                return null;

            foreach (char c in candidate)
            {
                if (!(Char.IsAsciiLetterLower(c) || Char.IsAsciiDigit(c) || c == '_'))
                    return null;
            }

            return candidate.Contains('_') || candidate.Length <= 16 ? candidate : null;
        }

        /// <summary>The 1-based number of the first line that is not blank and not a comment, or 0: where a key outside any section is.</summary>
        private static int FirstContentLine(string text)
        {
            string[] lines = (text ?? String.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length > 0 && trimmed[0] != '#')
                    return i + 1;
            }

            return 0;
        }
    }
}
