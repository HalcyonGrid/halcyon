using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using log4net;

namespace Halcyon.Configuration
{
    /// <summary>
    /// A section: keys in the order they were added, looked up without regard to case, each with the spelling it
    /// was first given.
    /// </summary>
    public class ConfigSection : IConfig
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly object m_lock = new object();
        private readonly List<KeyValuePair<string, string>> m_items = new List<KeyValuePair<string, string>>();
        private readonly Dictionary<string, int> m_index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly IConfigSource m_source;
        private readonly string m_name;

        public ConfigSection(string name, IConfigSource source)
        {
            if (name == null)
                throw new ArgumentNullException("name");
            if (source == null)
                throw new ArgumentNullException("source");

            m_name = name;
            m_source = source;
        }

        public IConfigSource ConfigSource { get { return m_source; } }

        public string Name { get { return m_name; } }

        public bool Contains(string key)
        {
            return Get(key) != null;
        }

        public string Get(string key)
        {
            if (key == null)
                return null;

            lock (m_lock)
            {
                int position;
                return m_index.TryGetValue(key, out position) ? m_items[position].Value : null;
            }
        }

        public string Get(string key, string defaultValue)
        {
            return Get(key) ?? defaultValue;
        }

        public string GetString(string key)
        {
            return Get(key);
        }

        public string GetString(string key, string defaultValue)
        {
            return Get(key) ?? defaultValue;
        }

        public int GetInt(string key)
        {
            return ParseInt(Required(key));
        }

        public int GetInt(string key, int defaultValue)
        {
            string text = Get(key);
            if (text == null)
                return defaultValue;

            try
            {
                return ParseInt(text);
            }
            catch (FormatException)
            {
                return Fallback(key, text, "an integer", defaultValue);
            }
            catch (OverflowException)
            {
                return Fallback(key, text, "an integer in range", defaultValue);
            }
        }

        public long GetLong(string key)
        {
            return ParseLong(Required(key));
        }

        public long GetLong(string key, long defaultValue)
        {
            string text = Get(key);
            if (text == null)
                return defaultValue;

            try
            {
                return ParseLong(text);
            }
            catch (FormatException)
            {
                return Fallback(key, text, "an integer", defaultValue);
            }
            catch (OverflowException)
            {
                return Fallback(key, text, "an integer in range", defaultValue);
            }
        }

        public float GetFloat(string key)
        {
            return ParseFloat(Required(key));
        }

        public float GetFloat(string key, float defaultValue)
        {
            string text = Get(key);
            if (text == null)
                return defaultValue;

            try
            {
                return ParseFloat(text);
            }
            catch (FormatException)
            {
                return Fallback(key, text, "a number", defaultValue);
            }
        }

        public double GetDouble(string key)
        {
            return ParseDouble(Required(key));
        }

        public double GetDouble(string key, double defaultValue)
        {
            string text = Get(key);
            if (text == null)
                return defaultValue;

            try
            {
                return ParseDouble(text);
            }
            catch (FormatException)
            {
                return Fallback(key, text, "a number", defaultValue);
            }
        }

        public bool GetBoolean(string key)
        {
            return ParseBoolean(Required(key));
        }

        public bool GetBoolean(string key, bool defaultValue)
        {
            string text = Get(key);
            if (text == null)
                return defaultValue;

            try
            {
                return ParseBoolean(text);
            }
            catch (ArgumentException)
            {
                return Fallback(key, text, "true or false", defaultValue);
            }
        }

        public string[] GetKeys()
        {
            lock (m_lock)
            {
                string[] keys = new string[m_items.Count];
                for (int i = 0; i < keys.Length; i++)
                    keys[i] = m_items[i].Key;
                return keys;
            }
        }

        public string[] GetValues()
        {
            lock (m_lock)
            {
                string[] values = new string[m_items.Count];
                for (int i = 0; i < values.Length; i++)
                    values[i] = m_items[i].Value;
                return values;
            }
        }

        public void Set(string key, object value)
        {
            if (key == null)
                throw new ArgumentNullException("key");
            if (value == null)
                throw new ArgumentNullException("value", "Value cannot be null");

            SetText(key, ConfigValues.ToText(value));
        }

        public void Remove(string key)
        {
            if (key == null)
                throw new ArgumentNullException("key");

            lock (m_lock)
            {
                int position;
                if (!m_index.TryGetValue(key, out position))
                    return;

                m_items.RemoveAt(position);
                Reindex();
            }
        }

        /// <summary>Adds the key if it is new, otherwise replaces the value and keeps the key's place and spelling.</summary>
        internal void SetText(string key, string text)
        {
            lock (m_lock)
            {
                int position;
                if (m_index.TryGetValue(key, out position))
                {
                    m_items[position] = new KeyValuePair<string, string>(m_items[position].Key, text);
                }
                else
                {
                    m_index[key] = m_items.Count;
                    m_items.Add(new KeyValuePair<string, string>(key, text));
                }
            }
        }

        /// <summary>Adds the key only if it is not there yet (the first of a duplicated key wins in an INI file).</summary>
        internal bool AddIfMissing(string key, string text)
        {
            lock (m_lock)
            {
                if (m_index.ContainsKey(key))
                    return false;
                SetText(key, text);
                return true;
            }
        }

        private void Reindex()
        {
            m_index.Clear();
            for (int i = 0; i < m_items.Count; i++)
                m_index[m_items[i].Key] = i;
        }

        private string Required(string key)
        {
            string text = Get(key);
            if (text == null)
                throw new ArgumentException("Value not found: " + key);
            return text;
        }

        // Convert.ToInt32(text, InvariantInfo) and friends, which is what Nini used: surrounding white space
        // and a sign are allowed, and for floats a thousands separator ("1,5" reads as 15).
        private static int ParseInt(string text)
        {
            return int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        private static long ParseLong(string text)
        {
            return long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        private static float ParseFloat(string text)
        {
            return float.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        }

        private static double ParseDouble(string text)
        {
            return double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        }

        private bool ParseBoolean(string text)
        {
            bool value;
            if (m_source.Alias.TryGetBoolean(text, out value))
                return value;

            throw new ArgumentException("Value is not true or false: [" + m_name + "] is not a boolean");
        }

        /// <summary>
        /// A malformed value where the caller gave a default: log it and use the default. Nini threw here, so a typo
        /// stopped start-up; ADR 0016 makes it a warning. The value is not printed for a key that looks like a secret.
        /// </summary>
        private T Fallback<T>(string key, string text, string expected, T defaultValue)
        {
            string shown = ConfigValues.IsSecretName(key) || ConfigValues.IsSecretName(m_name) ? "<hidden>" : "\"" + text + "\"";
            m_log.WarnFormat("[CONFIG]: [{0}] {1} = {2} is not {3}; using the default {4}",
                m_name, key, shown, expected, Convert.ToString(defaultValue, CultureInfo.InvariantCulture));
            return defaultValue;
        }
    }
}
