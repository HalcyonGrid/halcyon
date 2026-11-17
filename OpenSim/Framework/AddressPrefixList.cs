using System;
using System.Collections.Generic;
using log4net;

namespace OpenSim.Framework
{
    /// <summary>
    /// The lines of <c>trustednetworks.txt</c> and <c>bans.txt</c> (brief 35 stage 2 review F5): an address is listed when its text starts with a line
    /// (prefix semantics are unchanged: <c>10.0.</c> also matches <c>10.0.100.1</c>), compared ordinally, never by culture. A line is trimmed; a blank line is
    /// ignored, with one warning per read (an empty prefix would match every address and ban or trust everybody); a line that starts with <c>#</c> is a comment.
    /// </summary>
    public static class AddressPrefixList
    {
        private static readonly ILog m_log = LogManager.GetLogger(typeof(AddressPrefixList));

        /// <summary>The prefixes of the lines, in order.</summary>
        public static List<string> Read(IEnumerable<string> lines, string fileName)
        {
            List<string> prefixes = new List<string>();
            bool blank = false;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0)
                    blank = true;
                else if (line[0] != '#')
                    prefixes.Add(line);
            }

            if (blank)
                m_log.WarnFormat("[ADDRESS LIST]: {0} has a blank line; it is ignored (an empty prefix would match every address).", fileName);

            return prefixes;
        }

        /// <summary>True when the address text starts with one of the prefixes, ordinally.</summary>
        public static bool Matches(IEnumerable<string> prefixes, string address)
        {
            foreach (string prefix in prefixes)
            {
                if (address.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
    }
}
