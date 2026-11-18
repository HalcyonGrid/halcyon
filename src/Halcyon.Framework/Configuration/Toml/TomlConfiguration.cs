using System;
using System.IO;
using Halcyon.Configuration;

namespace Halcyon.Framework.Configuration.Toml
{
    /// <summary>
    /// A region definition file in TOML (ADR 0016): one section holding the settings that the XML form kept as the
    /// attributes of its single <c>Config</c> element. The section is named <c>Region</c> when the file is created and
    /// whatever its name is when it is read; the settings are looked up by the same names the XML form used
    /// (<c>sim_UUID</c>, <c>sim_name</c>, ...), without regard to case. Written as generated TOML: comments added by hand
    /// are not kept when a missing setting is filled in and the file saved.
    /// </summary>
    public class TomlConfiguration : IGenericConfig
    {
        public const string DefaultSectionName = "Region";

        private string fileName;
        private ConfigSource source;
        private IConfig section;
        private bool needsCommit = false;

        public void SetFileName(string file)
        {
            fileName = file;
        }

        public void LoadData()
        {
            lock (this)
            {
                bool created = false;
                if (File.Exists(fileName))
                {
                    source = new TomlConfigSource(fileName);
                    if (source.Configs.Count == 0)
                        throw new ConfigException(fileName + ": a region file needs one [section] holding the region's settings.");
                    if (source.Configs.Count > 1)
                        throw new ConfigException(fileName + ": a region file holds one region, in one [section]; found " + source.Configs.Count + ". Put each region in a file of its own.");
                    section = source.Configs[0];
                }
                else
                {
                    created = true;
                    source = new ConfigSource();
                    section = source.AddConfig(DefaultSectionName);
                    needsCommit = true;
                }

                if (created)
                    Commit();
            }
        }

        public void LoadDataFromString(string data)
        {
            source = TomlConfigSource.Parse(data, "region definition");
            if (source.Configs.Count == 0)
                throw new ConfigException("A region definition needs one [section] holding the region's settings.");
            section = source.Configs[0];
        }

        public string GetAttribute(string attributeName)
        {
            return section.Contains(attributeName) ? section.GetString(attributeName) : null;
        }

        public bool SetAttribute(string attributeName, string attributeValue)
        {
            if (!section.Contains(attributeName) || section.GetString(attributeName) != attributeValue)
            {
                section.Set(attributeName, attributeValue);
                needsCommit = true;
            }
            return true;
        }

        public void Commit()
        {
            if (!needsCommit || String.IsNullOrEmpty(fileName))
                return;

            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(fileName));
                if (!Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                // Out of place, in case of insufficient disk space.
                string newFile = fileName + ".new";
                TomlConfigSource.Write(source, newFile);
                File.Move(newFile, fileName, true);
                needsCommit = false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A read-only configuration, such as the /config mount of a container: the defaults for the settings the
                // file does not mention apply for this run, and are not saved.
                log4net.LogManager.GetLogger(typeof(TomlConfiguration)).InfoFormat(
                    "[CONFIG]: {0} cannot be written ({1}); the defaults for the settings it lacks apply for this run", fileName, e.Message);
            }
        }

        public void Close()
        {
            section = null;
            source = null;
        }
    }
}
