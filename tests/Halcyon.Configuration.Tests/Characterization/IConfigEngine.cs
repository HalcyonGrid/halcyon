using System;
using System.Collections.Generic;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// What the characterization tests need from a configuration implementation, small enough to put an
    /// adapter in front of nini-core and in front of Halcyon.Configuration. Each member forwards to the
    /// real call; exceptions are not translated, so a test can pin which exception a library throws.
    /// </summary>
    public interface IConfigEngine
    {
        string Name { get; }

        /// <summary>Parses INI text (the legacy reader). Throws what the library throws on a syntax error.</summary>
        IConfigDoc ParseIni(string text);

        IConfigDoc NewEmpty();

        /// <summary>A command line as configuration, with the given switches registered (section, long name, short name or null).</summary>
        IConfigDoc FromArguments(string[] args, params (string Section, string LongName, string ShortName)[] switches);
    }

    public interface IConfigDoc
    {
        IReadOnlyList<string> SectionNames { get; }

        /// <summary>The section with exactly this name, or null.</summary>
        IConfigSection Section(string name);

        IConfigSection AddSection(string name);

        void Merge(IConfigDoc other);

        void AddBooleanAlias(string text, bool value);

        /// <summary>The document written back out in the library's own format (INI for Nini, TOML for Halcyon.Configuration).</summary>
        string Save();
    }

    public interface IConfigSection
    {
        string Name { get; }
        string[] Keys { get; }
        string[] Values { get; }
        bool Contains(string key);
        string Get(string key);
        string Get(string key, string defaultValue);
        int GetInt(string key);
        int GetInt(string key, int defaultValue);
        long GetLong(string key);
        long GetLong(string key, long defaultValue);
        float GetFloat(string key);
        float GetFloat(string key, float defaultValue);
        double GetDouble(string key);
        double GetDouble(string key, double defaultValue);
        bool GetBoolean(string key);
        bool GetBoolean(string key, bool defaultValue);
        void Set(string key, object value);
        void Remove(string key);
    }
}
