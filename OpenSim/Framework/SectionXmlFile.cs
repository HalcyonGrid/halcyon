using System;
using System.IO;
using System.Xml.Linq;
using Halcyon.Configuration;

namespace OpenSim.Framework
{
    /// <summary>
    /// Reads the small XML data files that list named groups of settings: the asset set lists and the library
    /// folder and item lists in <c>bin/assets</c> and <c>bin/inventory</c> (<c>&lt;Nini&gt;&lt;Section Name="x"&gt;&lt;Key Name="k" Value="v"/&gt;</c>).
    /// These are data, not configuration, and keep their format; this replaces the XML reader nini-core had.
    /// </summary>
    public static class SectionXmlFile
    {
        /// <summary>One section per distinct <c>Section</c> name, one setting per <c>Key</c> element in it.</summary>
        /// <exception cref="System.Xml.XmlException">The file is not well-formed XML.</exception>
        public static ConfigSource Read(string path)
        {
            XDocument document = XDocument.Load(path);
            ConfigSource source = new ConfigSource();

            if (document.Root == null)
                return source;

            foreach (XElement section in document.Root.Elements("Section"))
            {
                string name = (string)section.Attribute("Name");
                if (name == null)
                    continue;

                // A name that appears again adds its keys to the section already read (later values win), as nini-core's
                // XML reader did: bin/assets/HalcyonAssetSet and TexturesAssetSet have repeated section names.
                IConfig config = source.Configs[name] ?? source.AddConfig(name);
                foreach (XElement key in section.Elements("Key"))
                {
                    string keyName = (string)key.Attribute("Name");
                    if (keyName != null)
                        config.Set(keyName, (string)key.Attribute("Value") ?? string.Empty);
                }
            }

            return source;
        }
    }
}
