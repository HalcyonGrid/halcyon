using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Halcyon.Configuration
{
    /// <summary>
    /// The command line as configuration. Nothing is read until a switch is registered with <see cref="AddSwitch(string,string)"/>
    /// under the section and name it should have; then <c>-name value</c>, <c>--name value</c>, <c>/name value</c> and the
    /// <c>=</c> and <c>:</c> forms (<c>--name=value</c>) all give the key. A switch without a value is present with an empty string.
    /// Switch names ignore case. The same switch twice is an <see cref="ArgumentException"/>. As Nini's was.
    /// </summary>
    public sealed class ArgvConfigSource : ConfigSource
    {
        private static readonly Regex s_switch = new Regex(@"^([/-]|--){1}(?<name>\w+)([:=])?(?<value>.+)?$", RegexOptions.Compiled | RegexOptions.ExplicitCapture);
        private static readonly char[] s_quotes = { '"', '\'' };

        private readonly string[] m_arguments;
        private readonly Dictionary<string, string> m_parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ArgvConfigSource(string[] arguments)
        {
            m_arguments = arguments ?? new string[0];

            string current = null;
            foreach (string argument in m_arguments)
            {
                Match match = s_switch.Match(argument);
                if (!match.Success)
                {
                    // Not a switch: the value of the one before it.
                    if (current != null)
                        m_parameters[current] = argument.Trim(s_quotes);
                }
                else
                {
                    current = match.Groups["name"].Value;
                    if (m_parameters.ContainsKey(current))
                        throw new ArgumentException("Item has already been added. Key: " + current);
                    m_parameters.Add(current, match.Groups["value"].Value.Trim(s_quotes));
                }
            }
        }

        public void AddSwitch(string configName, string longName)
        {
            AddSwitch(configName, longName, null);
        }

        public void AddSwitch(string configName, string longName, string shortName)
        {
            ConfigSection section = GetOrAddSection(configName);

            if (shortName != null && (shortName.Length < 1 || shortName.Length > 2))
                throw new ArgumentException("Short name may only be 1 or 2 characters");

            string value;
            if (m_parameters.TryGetValue(longName, out value))
                section.SetText(longName, value);
            else if (shortName != null && m_parameters.TryGetValue(shortName, out value))
                section.SetText(longName, value);
        }

        public string[] GetArguments()
        {
            return (string[])m_arguments.Clone();
        }
    }
}
