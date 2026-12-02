using System;
using System.Collections;
using System.Collections.Generic;

namespace Halcyon.Configuration
{
    /// <summary>The sections of a source, in the order they were added. Lookup by name ignores case.</summary>
    public sealed class ConfigCollection : IEnumerable<IConfig>
    {
        private readonly object m_lock = new object();
        private readonly List<IConfig> m_list = new List<IConfig>();
        private readonly ConfigSource m_owner;

        internal ConfigCollection(ConfigSource owner)
        {
            m_owner = owner;
        }

        public int Count
        {
            get { lock (m_lock) return m_list.Count; }
        }

        public IConfig this[int index]
        {
            get { lock (m_lock) return m_list[index]; }
        }

        /// <summary>The section of that name, or null.</summary>
        public IConfig this[string name]
        {
            get
            {
                if (name == null)
                    return null;

                lock (m_lock)
                {
                    foreach (IConfig config in m_list)
                    {
                        if (string.Equals(config.Name, name, StringComparison.OrdinalIgnoreCase))
                            return config;
                    }
                }
                return null;
            }
        }

        /// <summary>Adds an empty section.</summary>
        /// <exception cref="ArgumentException">A section of that name exists.</exception>
        public IConfig Add(string name)
        {
            if (name == null)
                throw new ArgumentNullException("name");

            lock (m_lock)
            {
                if (this[name] != null)
                    throw new ArgumentException("An IConfig of that name already exists");

                IConfig config = new ConfigSection(name, m_owner);
                m_list.Add(config);
                return config;
            }
        }

        public void Remove(IConfig config)
        {
            lock (m_lock)
                m_list.Remove(config);
        }

        public void Clear()
        {
            lock (m_lock)
                m_list.Clear();
        }

        /// <summary>Replaces the section of the same name, in place, or adds it at the end (an INI file that repeats a section).</summary>
        internal void ReplaceOrAdd(IConfig config)
        {
            lock (m_lock)
            {
                IConfig existing = this[config.Name];
                if (existing != null)
                    m_list.Remove(existing);
                m_list.Add(config);
            }
        }

        public IEnumerator<IConfig> GetEnumerator()
        {
            List<IConfig> snapshot;
            lock (m_lock)
                snapshot = new List<IConfig>(m_list);
            return snapshot.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
