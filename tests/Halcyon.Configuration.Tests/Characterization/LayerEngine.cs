using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>Halcyon.Configuration: the legacy INI reader, the in-memory source and the command line.</summary>
    public sealed class LayerEngine : IConfigEngine
    {
        public string Name { get { return "Halcyon.Configuration"; } }

        public IConfigDoc ParseIni(string text)
        {
            return new Doc(LegacyIniConfigSource.Parse(text, null));
        }

        public IConfigDoc NewEmpty()
        {
            return new Doc(new ConfigSource());
        }

        public IConfigDoc FromArguments(string[] args, params (string Section, string LongName, string ShortName)[] switches)
        {
            ArgvConfigSource source = new ArgvConfigSource(args);
            foreach (var s in switches)
            {
                if (s.ShortName == null)
                    source.AddSwitch(s.Section, s.LongName);
                else
                    source.AddSwitch(s.Section, s.LongName, s.ShortName);
            }
            return new Doc(source);
        }

        public override string ToString() { return Name; }

        private sealed class Doc : IConfigDoc
        {
            private readonly IConfigSource m_source;

            public Doc(IConfigSource source) { m_source = source; }

            public IConfigSource Source { get { return m_source; } }

            public IReadOnlyList<string> SectionNames
            {
                get
                {
                    List<string> names = new List<string>();
                    foreach (IConfig c in m_source.Configs)
                        names.Add(c.Name);
                    return names;
                }
            }

            public IConfigSection Section(string name)
            {
                IConfig c = m_source.Configs[name];
                return c == null ? null : new Section(c);
            }

            public IConfigSection AddSection(string name) { return new Section(m_source.AddConfig(name)); }

            public void Merge(IConfigDoc other) { m_source.Merge(((Doc)other).m_source); }

            public void AddBooleanAlias(string text, bool value) { m_source.Alias.AddAlias(text, value); }

            public string Save()
            {
                TomlConfigSource toml = new TomlConfigSource();
                toml.Merge(m_source);
                return toml.ToString();
            }
        }

        private sealed class Section : IConfigSection
        {
            private readonly IConfig m_c;

            public Section(IConfig c) { m_c = c; }

            public string Name { get { return m_c.Name; } }
            public string[] Keys { get { return m_c.GetKeys(); } }
            public string[] Values { get { return m_c.GetValues(); } }
            public bool Contains(string key) { return m_c.Contains(key); }
            public string Get(string key) { return m_c.Get(key); }
            public string Get(string key, string d) { return m_c.Get(key, d); }
            public int GetInt(string key) { return m_c.GetInt(key); }
            public int GetInt(string key, int d) { return m_c.GetInt(key, d); }
            public long GetLong(string key) { return m_c.GetLong(key); }
            public long GetLong(string key, long d) { return m_c.GetLong(key, d); }
            public float GetFloat(string key) { return m_c.GetFloat(key); }
            public float GetFloat(string key, float d) { return m_c.GetFloat(key, d); }
            public double GetDouble(string key) { return m_c.GetDouble(key); }
            public double GetDouble(string key, double d) { return m_c.GetDouble(key, d); }
            public bool GetBoolean(string key) { return m_c.GetBoolean(key); }
            public bool GetBoolean(string key, bool d) { return m_c.GetBoolean(key, d); }
            public void Set(string key, object value) { m_c.Set(key, value); }
            public void Remove(string key) { m_c.Remove(key); }
        }
    }
}
