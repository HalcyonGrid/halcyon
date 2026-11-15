using System;
using System.Collections.Generic;

namespace Halcyon.Configuration
{
    /// <summary>
    /// The spellings of a boolean that are accepted besides <c>true</c> and <c>false</c>. Every executable registers
    /// On, Off, True, False, Yes and No on its command-line source.
    /// </summary>
    public sealed class AliasText
    {
        private readonly Dictionary<string, bool> m_booleans = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public AliasText()
        {
            m_booleans["true"] = true;
            m_booleans["false"] = false;
        }

        public void AddAlias(string text, bool value)
        {
            if (text == null)
                throw new ArgumentNullException("text");

            lock (m_booleans)
                m_booleans[text] = value;
        }

        public bool TryGetBoolean(string text, out bool value)
        {
            lock (m_booleans)
                return m_booleans.TryGetValue(text, out value);
        }

        internal void AddAll(AliasText other)
        {
            Dictionary<string, bool> copy;
            lock (other.m_booleans)
                copy = new Dictionary<string, bool>(other.m_booleans, StringComparer.OrdinalIgnoreCase);

            lock (m_booleans)
            {
                foreach (KeyValuePair<string, bool> pair in copy)
                    m_booleans[pair.Key] = pair.Value;
            }
        }
    }
}
