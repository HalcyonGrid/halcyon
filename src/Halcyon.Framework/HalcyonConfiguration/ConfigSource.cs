using System;

namespace Halcyon.Configuration
{
    /// <summary>
    /// An in-memory set of sections. The loaders (<see cref="TomlConfigSource"/>, <see cref="LegacyIniConfigSource"/>,
    /// <see cref="ArgvConfigSource"/>, <see cref="EnvironmentConfigSource"/>) derive from it; it is also what code
    /// and tests build configuration in.
    /// </summary>
    public class ConfigSource : IConfigSource
    {
        private readonly ConfigCollection m_configs;
        private readonly AliasText m_alias = new AliasText();

        public ConfigSource()
        {
            m_configs = new ConfigCollection(this);
        }

        public ConfigCollection Configs { get { return m_configs; } }

        public AliasText Alias { get { return m_alias; } }

        public virtual IConfig AddConfig(string name)
        {
            return m_configs.Add(name);
        }

        public void Merge(IConfigSource source)
        {
            if (source == null)
                throw new ArgumentNullException("source");
            if (ReferenceEquals(source, this))
                return;

            foreach (IConfig incoming in source.Configs)
            {
                IConfig target = m_configs[incoming.Name] ?? m_configs.Add(incoming.Name);
                string[] keys = incoming.GetKeys();
                string[] values = incoming.GetValues();
                for (int i = 0; i < keys.Length; i++)
                    ((ConfigSection)target).SetText(keys[i], values[i]);
            }

            m_alias.AddAll(source.Alias);
        }

        /// <summary>Starts or finds a section: used by loaders that fill a section as they read.</summary>
        protected ConfigSection GetOrAddSection(string name)
        {
            return (ConfigSection)(m_configs[name] ?? m_configs.Add(name));
        }
    }
}
