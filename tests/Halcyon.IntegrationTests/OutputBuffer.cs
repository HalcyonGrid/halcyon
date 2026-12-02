using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What a child process printed, kept as lines in a buffer that is bounded (the oldest lines go when it is over its limit, so a long run cannot grow
    /// without end) and large enough that a run of the tests never loses a line it waits for (64 million characters by default). A test waits for a line with
    /// <see cref="HasLine"/>, a pattern that must match the whole line, rather than searching a copy of everything for some text.
    /// </summary>
    public sealed class OutputBuffer
    {
        public const int DefaultLimit = 64 * 1024 * 1024;

        private readonly int m_limit;
        private readonly LinkedList<string> m_lines = new LinkedList<string>();
        private long m_chars;

        public OutputBuffer(int limit = DefaultLimit)
        {
            m_limit = limit;
        }

        public void Add(string line)
        {
            lock (m_lines)
            {
                m_lines.AddLast(line);
                m_chars += line.Length + 1;
                while (m_chars > m_limit && m_lines.Count > 1)
                {
                    m_chars -= m_lines.First.Value.Length + 1;
                    m_lines.RemoveFirst();
                }
            }
        }

        public int LineCount
        {
            get { lock (m_lines) return m_lines.Count; }
        }

        /// <summary>Whether a whole line matches the pattern (it is anchored at both ends here, so a pattern cannot match part of a longer line by accident).</summary>
        public bool HasLine(Regex pattern)
        {
            Regex whole = new Regex("^(?:" + pattern + ")$", pattern.Options | RegexOptions.CultureInvariant);
            lock (m_lines)
            {
                foreach (string line in m_lines)
                    if (whole.IsMatch(line))
                        return true;
            }

            return false;
        }

        public override string ToString()
        {
            lock (m_lines)
            {
                StringBuilder all = new StringBuilder((int)Math.Min(m_chars, int.MaxValue / 2));
                foreach (string line in m_lines)
                    all.AppendLine(line);
                return all.ToString();
            }
        }
    }
}
