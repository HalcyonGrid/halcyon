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
                    throw new ConfigException(Where(sourceName) + "\"" + entry.Key + "\" is outside any [section]. "
                        + "Put it under a [section] heading; every setting belongs to one.");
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
        /// A fixed sentence with the position and the name of the key on the line, when it has one (<c>key = value</c> with a plain key). The
        /// text of the line is never part of it: it may be a password or token that was written without its quotes.
        /// </summary>
        private static string DescribeSyntaxError(string sourceName, string text, int? line, int? column)
        {
            string name = sourceName ?? "TOML text";
            if (!line.HasValue)
                return name + ": not valid TOML.";

            string position = name + "(" + line + (column.HasValue ? "," + column : "") + "): ";

            string key = null;
            string[] lines = (text ?? String.Empty).Split('\n');
            if (line.Value >= 1 && line.Value <= lines.Length)
            {
                string content = lines[line.Value - 1];
                int equals = content.IndexOf('=');
                string candidate = equals > 0 ? content.Substring(0, equals).Trim() : String.Empty;
                if (candidate.Length > 0 && candidate.All(c => Char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
                    key = candidate;
            }

            return position + "not valid TOML at line " + line + (key == null ? "" : ", key '" + key + "'")
                + ". A value is quoted text (\"...\"), a number, true or false, or an array; a key or a section is written once. "
                + "The text of the line is not shown, because the value may be private.";
        }
    }
}
