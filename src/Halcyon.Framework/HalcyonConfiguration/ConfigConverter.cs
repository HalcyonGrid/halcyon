using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Halcyon.Configuration
{
    /// <summary>What a conversion produced, and what it noticed on the way (ADR 0016 decision 6).</summary>
    public sealed class ConversionResult
    {
        public string Toml = string.Empty;
        public readonly List<string> Notes = new List<string>();
        public readonly List<string> Errors = new List<string>();

        /// <summary>The <c>Section.key</c> of each setting that was not converted because the simulator removed it (commented out in the output, with a note).</summary>
        public readonly List<string> Dropped = new List<string>();
        public int Sections;
        public int Keys;
        public int Strings;
        public int Integers;
        public int Floats;
        public int Booleans;

        public bool Success { get { return Errors.Count == 0; } }

        public string Summary()
        {
            return Sections + " sections, " + Keys + " keys (" + Strings + " strings, " + Integers + " integers, "
                + Floats + " floats, " + Booleans + " booleans), " + Notes.Count + " notes";
        }
    }

    /// <summary>
    /// Converts the configuration files Halcyon used before TOML (ADR 0016 decision 6). It works line by line,
    /// not by parsing and re-writing: comments, blank lines, ordering, spacing, line endings and commented-out settings
    /// survive, <c>;</c> comments become <c>#</c>, and only section headers and <c>key = value</c> lines are rewritten.
    ///
    /// A value becomes a TOML boolean, integer or float only when the typed value's canonical text is the original text
    /// (<c>true</c>, <c>5</c>, <c>1000.0</c>); everything else is a quoted string, so <c>0123</c>, <c>1.50</c>, <c>yes</c>
    /// and <c>True</c> are never changed. Names that are not valid bare TOML keys are quoted.
    ///
    /// What TOML forbids is not carried across, exactly as <see cref="LegacyIniConfigSource"/> resolved it: a repeated key
    /// keeps the first and the later ones are commented out with a note; a repeated section keeps only the last, and
    /// the earlier ones are commented out; a key before the first section (which the old reader ignored) is commented out.
    /// Every conversion is then read back and compared with the old reader's reading of the input, key by key; a conversion
    /// that does not match is an error and nothing is written.
    /// </summary>
    public static class ConfigConverter
    {
        private static readonly Regex s_bareKey = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);

        /// <summary>Converts INI text. <paramref name="sourceName"/> is for messages only.</summary>
        public static ConversionResult ConvertIni(string text, string sourceName)
        {
            ConversionResult result = new ConversionResult();

            List<Line> lines = Split(text);
            Classify(lines, sourceName, result);
            if (!result.Success)
                return result;

            Emit(lines, result);
            Verify(text, sourceName, result, null);
            return result;
        }

        /// <summary>
        /// Converts <c>mysql_connection.ini</c>: a file with no sections, <c>key = value</c> read by Halcyon's own small
        /// parser (the value is the first run of non-blank characters; there are no comments). The result has a
        /// <c>[MySql]</c> section, which is where <c>mysql_connection.toml</c> is read from.
        /// </summary>
        public static ConversionResult ConvertMySqlConnection(string text, string sourceName)
        {
            ConversionResult result = new ConversionResult();
            StringBuilder output = new StringBuilder();
            output.Append("[MySql]").Append(DominantEnding(text)).Append(string.Empty);
            result.Sections = 1;

            Regex pair = new Regex(@"^\s*(?<key>[^=\s]+)\s*=\s*(?<value>\S+)", RegexOptions.CultureInvariant);
            foreach (Line line in Split(text))
            {
                string content = line.Content;
                Match match = pair.Match(content);
                string trimmed = content.TrimStart();

                if (trimmed.Length == 0)
                {
                    output.Append(content).Append(line.Ending);
                }
                else if (trimmed[0] == ';' || trimmed[0] == '#')
                {
                    output.Append(content.Substring(0, content.Length - trimmed.Length)).Append('#').Append(trimmed.Substring(1)).Append(line.Ending);
                }
                else if (match.Success)
                {
                    string indent = content.Substring(0, content.Length - trimmed.Length);
                    output.Append(indent).Append(KeyText(match.Groups["key"].Value)).Append(" = ")
                        .Append(Literal(match.Groups["value"].Value, result)).Append(line.Ending);
                    result.Keys++;
                }
                else
                {
                    output.Append("# (not a key = value line) ").Append(content.TrimStart()).Append(line.Ending);
                    result.Notes.Add("line " + line.Number + ": not a key = value line, kept as a comment");
                }
            }

            result.Toml = output.ToString();
            Verify(string.Empty, sourceName, result, text);
            return result;
        }

        /// <summary>
        /// Converts a region definition in XML (<c>&lt;Root&gt;&lt;Config sim_UUID="..." .../&gt;&lt;/Root&gt;</c>) to a
        /// TOML file with a <c>[Region]</c> section. The attributes keep their names and order; XML comments are not kept.
        /// </summary>
        public static ConversionResult ConvertRegionXml(string xml, string sourceName)
        {
            ConversionResult result = new ConversionResult();
            XDocument document;
            try
            {
                document = XDocument.Parse(xml);
            }
            catch (System.Xml.XmlException e)
            {
                result.Errors.Add(sourceName + ": not well-formed XML: " + e.Message);
                return result;
            }

            XElement config = document.Root == null || document.Root.Name.LocalName != "Root" ? null : document.Root.Element("Config");
            if (config == null)
            {
                result.Errors.Add(sourceName + ": not a region definition (expected <Root><Config .../></Root>). "
                    + "Only region files are converted from XML; the grid servers' *_Config.xml files stay as they are.");
                return result;
            }

            string ending = DominantEnding(xml);
            StringBuilder output = new StringBuilder();
            output.Append("# Region definition, converted from ").Append(System.IO.Path.GetFileName(sourceName)).Append(ending);
            output.Append("[Region]").Append(ending);
            result.Sections = 1;

            foreach (XAttribute attribute in config.Attributes())
            {
                output.Append(KeyText(attribute.Name.LocalName)).Append(" = ").Append(Literal(attribute.Value, result)).Append(ending);
                result.Keys++;
            }

            if (document.DescendantNodes().OfType<XComment>().Any())
                result.Notes.Add("XML comments are not carried over");

            result.Toml = output.ToString();

            try
            {
                ConfigSource back = TomlConfigSource.Parse(result.Toml, "the converted text");
                IConfig region = back.Configs["Region"];
                foreach (XAttribute attribute in config.Attributes())
                {
                    if (region == null || !region.Contains(attribute.Name.LocalName) || region.GetString(attribute.Name.LocalName) != attribute.Value)
                        result.Errors.Add("internal check failed: " + attribute.Name.LocalName + " does not read back as " + attribute.Value);
                }
            }
            catch (ConfigException e)
            {
                result.Errors.Add("internal check failed: the output is not valid TOML: " + e.Message);
            }

            return result;
        }

        #region Lines

        private enum Kind { Blank, Comment, Section, Key, Orphan }

        private sealed class Line
        {
            public int Number;
            public string Content;      // without the line ending
            public string Ending;       // "\n", "\r\n" or "" for a last line with none

            public Kind Kind;
            public string Indent;

            // Section
            public string SectionName;
            public string AfterBracket;

            // Key
            public string KeyName;
            public string BeforeEquals;     // white space between the name and =
            public string AfterEquals;      // white space between = and the value
            public string Value;
            public string Remainder;        // everything after the value
            public string Junk;             // text after the value that the old reader ignored

            public string Skipped;          // non-null: the reason this line is commented out rather than converted
            public bool Removed;            // a setting the simulator removed (RemovedKeys): commented out without its value
        }

        private static List<Line> Split(string text)
        {
            List<Line> lines = new List<Line>();
            int pos = 0;
            int number = 1;
            while (pos < text.Length)
            {
                int newline = text.IndexOf('\n', pos);
                string content;
                string ending;
                if (newline < 0)
                {
                    content = text.Substring(pos);
                    ending = string.Empty;
                    pos = text.Length;
                }
                else
                {
                    content = text.Substring(pos, newline - pos);
                    ending = "\n";
                    if (content.EndsWith("\r", StringComparison.Ordinal))
                    {
                        content = content.Substring(0, content.Length - 1);
                        ending = "\r\n";
                    }
                    pos = newline + 1;
                }
                lines.Add(new Line { Number = number++, Content = content, Ending = ending });
            }
            return lines;
        }

        private static string DominantEnding(string text)
        {
            return text.Contains("\r\n") ? "\r\n" : "\n";
        }

        private static void Classify(List<Line> lines, string sourceName, ConversionResult result)
        {
            Line currentSection = null;
            Dictionary<string, Line> lastSectionByName = new Dictionary<string, Line>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Line> firstKey = new Dictionary<string, Line>(StringComparer.OrdinalIgnoreCase);

            foreach (Line line in lines)
            {
                string content = line.Content;
                string trimmed = content.TrimStart(' ', '\t');
                line.Indent = content.Substring(0, content.Length - trimmed.Length);

                if (trimmed.Length == 0)
                {
                    line.Kind = Kind.Blank;
                }
                else if (trimmed[0] == ';')
                {
                    line.Kind = Kind.Comment;
                }
                else if (trimmed[0] == '[')
                {
                    line.Kind = Kind.Section;
                    int close = trimmed.IndexOf(']');
                    if (close < 0)
                    {
                        result.Errors.Add(sourceName + ": line " + line.Number + ": Expected section end (]). The old reader stopped here too.");
                        continue;
                    }
                    line.SectionName = trimmed.Substring(1, close - 1).TrimEnd();
                    line.AfterBracket = trimmed.Substring(close + 1);
                    ParseRemainder(line.AfterBracket, line);

                    Line earlier;
                    if (lastSectionByName.TryGetValue(line.SectionName, out earlier))
                        earlier.Skipped = "section repeated at line " + line.Number + "; the old reader keeps only the last one";
                    lastSectionByName[line.SectionName] = line;
                    currentSection = line;
                    firstKey.Clear();
                }
                else
                {
                    int equals = trimmed.IndexOf('=');
                    if (equals < 0)
                    {
                        result.Errors.Add(sourceName + ": line " + line.Number + ": Expected assignment operator (=). The old reader stopped here too.");
                        continue;
                    }

                    line.Kind = Kind.Key;
                    string nameRaw = trimmed.Substring(0, equals);
                    line.KeyName = nameRaw.TrimEnd();
                    line.BeforeEquals = nameRaw.Substring(line.KeyName.Length);

                    int valueStart = equals + 1;
                    while (valueStart < trimmed.Length && (trimmed[valueStart] == ' ' || trimmed[valueStart] == '\t'))
                        valueStart++;
                    line.AfterEquals = trimmed.Substring(equals + 1, valueStart - equals - 1);

                    int valueEnd;
                    if (valueStart < trimmed.Length && trimmed[valueStart] == '"')
                    {
                        int closing = trimmed.IndexOf('"', valueStart + 1);
                        if (closing < 0)
                        {
                            result.Errors.Add(sourceName + ": line " + line.Number + ": Expected closing quote (\"). The old reader stopped here too.");
                            continue;
                        }
                        line.Value = trimmed.Substring(valueStart + 1, closing - valueStart - 1);
                        valueEnd = closing + 1;
                    }
                    else
                    {
                        int stop = valueStart;
                        while (stop < trimmed.Length && trimmed[stop] != ';' && trimmed[stop] != '"')
                            stop++;
                        line.Value = trimmed.Substring(valueStart, stop - valueStart).TrimEnd();
                        valueEnd = valueStart + line.Value.Length;
                    }

                    ParseRemainder(trimmed.Substring(valueEnd), line);

                    if (currentSection == null)
                    {
                        line.Kind = Kind.Orphan;
                        line.Skipped = "a key before the first [section], which the old reader ignored";
                    }
                    else if (currentSection.Skipped == null)
                    {
                        Line first;
                        if (firstKey.TryGetValue(line.KeyName, out first))
                            line.Skipped = "repeats line " + first.Number + "; the old reader keeps the first value";
                        else
                            firstKey[line.KeyName] = line;
                    }
                }
            }

            // A section that is later repeated is skipped with all its keys, which were classified before the repeat was seen.
            Line owner = null;
            foreach (Line line in lines)
            {
                if (line.Kind == Kind.Section)
                    owner = line;
                else if (line.Kind == Kind.Key && owner != null && owner.Skipped != null && line.Skipped == null)
                    line.Skipped = "in a section that is repeated later; the old reader keeps only the last";
            }

            // Settings the simulator removed are not carried across (ADR 0030): commented out with the reason, and without the value (it may be a password).
            string removedIn = null;
            foreach (Line line in lines)
            {
                if (line.Kind == Kind.Section)
                {
                    removedIn = line.SectionName.Trim('"');
                    continue;
                }

                string reason;
                if (line.Kind == Kind.Key && removedIn != null && line.KeyName != null
                    && RemovedKeys.TryGetValue(removedIn + "." + line.KeyName, out reason))
                {
                    // Also when an earlier pass skipped it (a repeated key, a section repeated later): the value must never reach the output,
                    // whatever else is said about the line.
                    line.Skipped = line.KeyName + " is removed: " + reason + (line.Skipped == null ? string.Empty : " (and " + line.Skipped + ")");
                    line.Removed = true;
                    if (!result.Dropped.Contains(removedIn + "." + line.KeyName))
                        result.Dropped.Add(removedIn + "." + line.KeyName);
                }
            }

            if (result.Errors.Count > 0)
                return;

            string section = null;
            foreach (Line line in lines)
            {
                if (line.Kind == Kind.Section)
                    section = line.SectionName.Trim('"');

                if (line.Skipped != null)
                    result.Notes.Add("line " + line.Number + ": not converted: " + line.Skipped);
                if (line.Junk != null && !line.Removed)
                    result.Notes.Add("line " + line.Number + ": text after the value, which the old reader ignored: " + line.Junk);

                if (line.Skipped == null)
                {
                    string oldName = OldNameNote(line, section);
                    if (oldName != null)
                        result.Notes.Add("line " + line.Number + ": carried across unchanged, but " + oldName
                            + " (ADR 0039; docs/configuration-migration.md, \"Upgrading to the Halcyon names\")");
                }
            }
        }

        private const string HttpsListenerGone =
            "the region's HTTPS listener could not work on Linux and failed silently, so it is gone (ADR 0030); set [Network] public_url to the address viewers reach "
            + "the region at and put a TLS-terminating proxy in front of its port (docs/configuration.md, docs/containers.md)";

        /// <summary>The settings the simulator removed, as <c>Section.key</c> (case-insensitive), and why. The converter leaves them out, commented, and says so.</summary>
        private static readonly Dictionary<string, string> RemovedKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Network.http_listener_ssl", HttpsListenerGone },
            { "Network.http_listener_sslport", HttpsListenerGone },
            { "Network.http_listener_cn", HttpsListenerGone },
            { "Network.http_listener_ssl_cert", HttpsListenerGone },
            { "Network.http_listener_ssl_passwd", HttpsListenerGone },
            { "Network.https_ssl_protocol", HttpsListenerGone },
        };

        /// <summary>
        /// What ADR 0039 did to a section or setting the converter carries across by its old name (it translates no names), or null. The
        /// simulator warns about each of these when it starts; this says so at conversion time.
        /// </summary>
        private static string OldNameNote(Line line, string section)
        {
            if (line.Kind == Kind.Section)
            {
                if (section.Equals("InWorldz.Phlox", StringComparison.OrdinalIgnoreCase))
                    return "the script engine's section is now [Phlox]; this section is ignored";
                if (section.Equals("InWorldz.Thoosa", StringComparison.OrdinalIgnoreCase))
                    return "the serialization engine's section is now [Thoosa]; this section is ignored";
                if (section.Equals("InWorldz.PhysxPhysics", StringComparison.OrdinalIgnoreCase))
                    return "the physics settings are in [Jolt] and this section is ignored";
                return null;
            }

            if (line.Kind != Kind.Key || line.KeyName == null)
                return null;

            if (line.KeyName.StartsWith("Setup_InWorldz", StringComparison.OrdinalIgnoreCase))
                return "the module key was renamed (Setup_PhloxEngine, Setup_Thoosa, Setup_VivoxVoice, Setup_ChatLogModule) and this one is ignored";
            if (line.KeyName.Equals("storage_plugin", StringComparison.OrdinalIgnoreCase) && "Startup".Equals(section, StringComparison.OrdinalIgnoreCase))
                return "the region always stores in MySQL, so [Startup] storage_plugin is ignored";
            if (line.KeyName.Equals("internal_object_host", StringComparison.OrdinalIgnoreCase) && "SMTP".Equals(section, StringComparison.OrdinalIgnoreCase))
                return "nothing reads [SMTP] internal_object_host, so it is ignored";
            if (line.KeyName.Equals("database_provider", StringComparison.OrdinalIgnoreCase) || line.KeyName.Equals("region_comms_provider", StringComparison.OrdinalIgnoreCase))
                return line.KeyName + " was removed and is ignored";

            return null;
        }

        /// <summary>What follows a value or a section header: white space, then optionally a ; comment, and possibly text the old reader skipped.</summary>
        private static void ParseRemainder(string remainder, Line line)
        {
            int semicolon = remainder.IndexOf(';');
            string before = semicolon < 0 ? remainder : remainder.Substring(0, semicolon);
            if (before.Trim().Length > 0)
                line.Junk = before.Trim();
            line.Remainder = remainder;
        }

        private static void Emit(List<Line> lines, ConversionResult result)
        {
            StringBuilder output = new StringBuilder();

            foreach (Line line in lines)
            {
                if (line.Skipped != null)
                {
                    output.Append(line.Indent).Append("# (not converted: ").Append(line.Skipped).Append(")");
                    if (!line.Removed)
                        output.Append(' ').Append(line.Content.Substring(line.Indent.Length));
                    output.Append(line.Ending);
                    continue;
                }

                switch (line.Kind)
                {
                    case Kind.Blank:
                        output.Append(line.Content);
                        break;
                    case Kind.Comment:
                        output.Append(line.Indent).Append('#').Append(line.Content.Substring(line.Indent.Length + 1));
                        break;
                    case Kind.Section:
                        result.Sections++;
                        output.Append(line.Indent).Append('[').Append(KeyText(line.SectionName)).Append(']').Append(RemainderText(line));
                        break;
                    case Kind.Key:
                        result.Keys++;
                        output.Append(line.Indent).Append(KeyText(line.KeyName)).Append(line.BeforeEquals).Append('=')
                            .Append(line.AfterEquals).Append(Literal(line.Value, result)).Append(RemainderText(line));
                        break;
                }
                output.Append(line.Ending);
            }

            result.Toml = output.ToString();
        }

        private static string RemainderText(Line line)
        {
            string remainder = line.Remainder;
            int semicolon = remainder.IndexOf(';');

            if (line.Junk != null)
            {
                // Text the old reader skipped: keep it visible, as a comment, ahead of the real comment.
                string comment = semicolon < 0 ? string.Empty : " ;" + remainder.Substring(semicolon + 1);
                return " # (ignored by the old reader: " + line.Junk + ")" + comment.Replace(" ;", " #");
            }

            if (semicolon < 0)
                return remainder;

            return remainder.Substring(0, semicolon) + "#" + remainder.Substring(semicolon + 1);
        }

        #endregion

        #region Values

        /// <summary>A key or section name: bare when TOML allows it, a quoted string when not.</summary>
        private static string KeyText(string name)
        {
            return s_bareKey.IsMatch(name) ? name : Quote(name);
        }

        /// <summary>The TOML for a value: a typed literal only when its canonical text is the original text, else a string.</summary>
        private static string Literal(string text, ConversionResult result)
        {
            object typed = ConfigValues.ToTomlValue(text);
            if (typed is bool)
            {
                result.Booleans++;
                return (bool)typed ? "true" : "false";
            }
            if (typed is long)
            {
                result.Integers++;
                return ((long)typed).ToString(CultureInfo.InvariantCulture);
            }
            if (typed is double)
            {
                result.Floats++;
                return text;
            }

            result.Strings++;
            return Quote(text);
        }

        private static string Quote(string text)
        {
            StringBuilder quoted = new StringBuilder(text.Length + 2);
            quoted.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '"': quoted.Append("\\\""); break;
                    case '\\': quoted.Append("\\\\"); break;
                    case '\b': quoted.Append("\\b"); break;
                    case '\t': quoted.Append("\\t"); break;
                    case '\n': quoted.Append("\\n"); break;
                    case '\f': quoted.Append("\\f"); break;
                    case '\r': quoted.Append("\\r"); break;
                    default:
                        if (c < 0x20 || c == 0x7f)
                            quoted.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        else
                            quoted.Append(c);
                        break;
                }
            }
            quoted.Append('"');
            return quoted.ToString();
        }

        #endregion

        #region The check

        /// <summary>
        /// Reads the output back with the TOML reader and compares it with what the old reader makes of the input,
        /// section by section and key by key, as text. A mismatch is an error: nothing is written.
        /// </summary>
        private static void Verify(string iniText, string sourceName, ConversionResult result, string mySqlText)
        {
            ConfigSource converted;
            try
            {
                converted = TomlConfigSource.Parse(result.Toml, "the converted text");
            }
            catch (ConfigException e)
            {
                result.Errors.Add("internal check failed: the output is not valid TOML: " + e.Message);
                return;
            }

            if (mySqlText != null)
            {
                IConfig mysql = converted.Configs["MySql"];
                Regex pair = new Regex(@"^\s*(?<key>[^=\s]+)\s*=\s*(?<value>\S+)", RegexOptions.CultureInvariant);
                Dictionary<string, string> seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string row in mySqlText.Split('\n'))
                {
                    Match match = pair.Match(row.TrimEnd('\r'));
                    if (!match.Success || match.Groups["key"].Value[0] == ';' || match.Groups["key"].Value[0] == '#')
                        continue;
                    string key = match.Groups["key"].Value;
                    if (seen.ContainsKey(key))
                        continue;
                    seen[key] = match.Groups["value"].Value;
                    if (mysql == null || !mysql.Contains(key) || mysql.GetString(key) != match.Groups["value"].Value)
                        result.Errors.Add("internal check failed: " + key + " does not read back as " + match.Groups["value"].Value);
                }
                return;
            }

            ConfigSource legacy = LegacyIniConfigSource.Parse(iniText, sourceName);

            if (legacy.Configs.Count != converted.Configs.Count)
                result.Errors.Add("internal check failed: " + legacy.Configs.Count + " sections read from the original, " + converted.Configs.Count + " from the conversion");

            foreach (IConfig section in legacy.Configs)
            {
                IConfig other = converted.Configs[section.Name];
                if (other == null)
                {
                    result.Errors.Add("internal check failed: section [" + section.Name + "] is missing from the conversion");
                    continue;
                }

                string[] keys = section.GetKeys();
                string[] values = section.GetValues();
                int dropped = keys.Count(k => result.Dropped.Contains(section.Name + "." + k, StringComparer.OrdinalIgnoreCase));
                if (other.GetKeys().Length != keys.Length - dropped)
                    result.Errors.Add("internal check failed: [" + section.Name + "] has " + (keys.Length - dropped) + " keys in the original and " + other.GetKeys().Length + " in the conversion");

                for (int i = 0; i < keys.Length; i++)
                {
                    if (result.Dropped.Contains(section.Name + "." + keys[i], StringComparer.OrdinalIgnoreCase))
                    {
                        if (other.Contains(keys[i]))
                            result.Errors.Add("internal check failed: [" + section.Name + "] " + keys[i] + " is removed and is still in the conversion");
                        continue;
                    }

                    if (!other.Contains(keys[i]) || other.GetString(keys[i]) != values[i])
                        result.Errors.Add("internal check failed: [" + section.Name + "] " + keys[i] + " does not read back as " + values[i]);
                }
            }
        }

        #endregion
    }
}
