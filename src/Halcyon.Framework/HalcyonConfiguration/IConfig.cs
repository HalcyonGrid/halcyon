namespace Halcyon.Configuration
{
    /// <summary>
    /// One section of the configuration: its keys and typed readers. The shape of Nini's <c>IConfig</c>, limited
    /// to what Halcyon uses (ADR 0016 decision 3), so the code that reads settings did not have to change.
    ///
    /// Every value is held as text. A TOML integer, float or boolean is turned into its canonical text when it
    /// is read (<see cref="ConfigValues"/>) and the typed getters parse the text again, so a value read from a
    /// TOML file, from an old INI file, from the environment and from the command line behave the same.
    /// Key lookup ignores case; a key keeps the spelling it was first given.
    /// </summary>
    public interface IConfig
    {
        IConfigSource ConfigSource { get; }

        string Name { get; }

        bool Contains(string key);

        /// <summary>The value's text, or null when the key is not there.</summary>
        string Get(string key);

        string Get(string key, string defaultValue);

        string GetString(string key);

        string GetString(string key, string defaultValue);

        /// <exception cref="System.ArgumentException">The key is missing.</exception>
        /// <exception cref="System.FormatException">The value is not an integer.</exception>
        int GetInt(string key);

        /// <summary>The default when the key is missing; also when the value is malformed, with a warning in the log (ADR 0016).</summary>
        int GetInt(string key, int defaultValue);

        long GetLong(string key);

        long GetLong(string key, long defaultValue);

        float GetFloat(string key);

        float GetFloat(string key, float defaultValue);

        double GetDouble(string key);

        double GetDouble(string key, double defaultValue);

        /// <exception cref="System.ArgumentException">The key is missing or the value is not true or false (or an alias registered on the source).</exception>
        bool GetBoolean(string key);

        bool GetBoolean(string key, bool defaultValue);

        string[] GetKeys();

        string[] GetValues();

        /// <summary>Stores the text of the value (<c>ToString()</c> with the invariant culture), adding the key at the end if it is new.</summary>
        void Set(string key, object value);

        void Remove(string key);
    }
}
