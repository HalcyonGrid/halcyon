using System;
using System.IO;
using System.Text;

namespace Halcyon.Configuration
{
    /// <summary>
    /// Reads the INI files Halcyon used before TOML (ADR 0016), reproducing how nini-core read them, quirks
    /// included, so that an old file means what it always did: <c>;</c> starts a comment (a <c>#</c> does not); a value may be
    /// quoted, and a quote anywhere but the start of the value ends the value; the first of a duplicated key wins; a repeated
    /// section replaces the earlier one; keys before the first section are ignored; a leading space in a section name is kept.
    /// The differences from Nini are listed in <c>LegacyIniDifferences</c> in the tests, and are only these: names are looked
    /// up without regard to case, so two keys or sections that differ only in case now collide.
    ///
    /// Read-only, and until 11.0 (ADR 0047 point 7: every 10.x release keeps it): it exists so that a configuration that has not been converted still starts, with
    /// a warning (see <c>Halcyon --convert-config</c>).
    /// </summary>
    public sealed class LegacyIniConfigSource : ConfigSource
    {
        public LegacyIniConfigSource()
        {
        }

        public LegacyIniConfigSource(string path)
        {
            Load(File.ReadAllText(path), path);
        }

        public LegacyIniConfigSource(TextReader reader)
        {
            Load(reader.ReadToEnd(), null);
        }

        public static LegacyIniConfigSource Parse(string text, string sourceName)
        {
            LegacyIniConfigSource source = new LegacyIniConfigSource();
            source.Load(text, sourceName);
            return source;
        }

        private void Load(string text, string sourceName)
        {
            new Reader(text, sourceName, this).Read();
        }

        private sealed class Reader
        {
            private const int EndOfFile = -1;

            private readonly string m_text;
            private readonly string m_sourceName;
            private readonly LegacyIniConfigSource m_target;
            private int m_pos;
            private int m_line = 1;

            private readonly StringBuilder m_name = new StringBuilder();
            private readonly StringBuilder m_value = new StringBuilder();
            private bool m_isSection;
            private bool m_isKey;

            private ConfigSection m_section;

            public Reader(string text, string sourceName, LegacyIniConfigSource target)
            {
                m_text = text;
                m_sourceName = sourceName;
                m_target = target;
            }

            public void Read()
            {
                while (ReadNext())
                {
                    if (m_isSection)
                    {
                        // A repeated section replaces the earlier one entirely and moves to where it was repeated.
                        m_section = new ConfigSection(m_name.ToString(), m_target);
                        m_target.Configs.ReplaceOrAdd(m_section);
                    }
                    else if (m_isKey && m_section != null)
                    {
                        // The first of a duplicated key wins.
                        m_section.AddIfMissing(m_name.ToString(), m_value.ToString());
                    }
                }
            }

            private bool ReadNext()
            {
                int ch = Peek();
                m_name.Clear();
                m_value.Clear();
                m_isSection = false;
                m_isKey = false;

                if (ch == ';')
                {
                    ReadChar();
                    ReadComment();
                    return true;
                }

                switch (ch)
                {
                    case '\t':
                    case '\r':
                    case ' ':
                        SkipWhitespace();
                        ReadNext();
                        break;
                    case '\n':
                        ReadChar();
                        break;
                    case '[':
                        ReadSection();
                        break;
                    case EndOfFile:
                        return false;
                    default:
                        ReadKey();
                        break;
                }
                return true;
            }

            private void ReadComment()
            {
                SkipWhitespace();
                int ch;
                do
                {
                    ch = ReadChar();
                }
                while (!EndOfLine(ch));
            }

            private void ReadKey()
            {
                m_isKey = true;
                while (true)
                {
                    int ch = Peek();
                    if (ch == '=')
                    {
                        ReadChar();
                        break;
                    }
                    if (EndOfLine(ch))
                        throw Error("Expected assignment operator (=)");
                    m_name.Append((char)ReadChar());
                }

                ReadKeyValue();
                SearchForComment();
                TrimEnd(m_name);
            }

            private void ReadKeyValue()
            {
                bool quoted = false;
                int nonBlank = 0;
                SkipWhitespace();

                while (true)
                {
                    int ch = Peek();
                    if (!IsWhitespace(ch))
                        nonBlank++;

                    if (ch == '"')
                    {
                        ReadChar();
                        if (quoted || nonBlank != 1)
                            break;
                        quoted = true;
                        continue;
                    }

                    if (quoted && EndOfLine(ch))
                        throw Error("Expected closing quote (\")");

                    if ((ch == ';' && !quoted) || EndOfLine(ch))
                        break;

                    m_value.Append((char)ReadChar());
                }

                if (!quoted)
                    TrimEnd(m_value);
            }

            private void ReadSection()
            {
                m_isSection = true;
                ReadChar();
                while (true)
                {
                    int ch = Peek();
                    if (ch == ']')
                        break;
                    if (EndOfLine(ch))
                        throw Error("Expected section end (])");
                    m_name.Append((char)ReadChar());
                }

                int consumed;
                do
                {
                    consumed = ReadChar();
                }
                while (!EndOfLine(consumed));

                // Only trailing white space goes: "[ A ]" is the section " A".
                TrimEnd(m_name);
            }

            private void SearchForComment()
            {
                int ch = ReadChar();
                while (!EndOfLine(ch))
                {
                    if (ch == ';')
                    {
                        ReadComment();
                        break;
                    }
                    ch = ReadChar();
                }
            }

            private int Peek()
            {
                return m_pos < m_text.Length ? m_text[m_pos] : EndOfFile;
            }

            private int ReadChar()
            {
                if (m_pos >= m_text.Length)
                    return EndOfFile;

                char ch = m_text[m_pos++];
                if (ch == '\n')
                    m_line++;
                return ch;
            }

            private void SkipWhitespace()
            {
                while (IsWhitespace(Peek()) && !EndOfLine(Peek()))
                    ReadChar();
            }

            private static bool IsWhitespace(int ch)
            {
                return ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n';
            }

            private static bool EndOfLine(int ch)
            {
                return ch == '\n' || ch == EndOfFile;
            }

            private static void TrimEnd(StringBuilder builder)
            {
                string trimmed = builder.ToString().TrimEnd();
                builder.Clear();
                builder.Append(trimmed);
            }

            private ConfigException Error(string message)
            {
                return new ConfigException((m_sourceName ?? "INI text") + ": line " + m_line + ": " + message);
            }
        }
    }
}
