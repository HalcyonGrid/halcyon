/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

namespace OpenSim.Framework
{
    public class ConfigSettings
    {
        private Halcyon.Configuration.ConfigCollection _settingsFile;
        public Halcyon.Configuration.ConfigCollection SettingsFile
        {
            get { return _settingsFile; }
            set { _settingsFile = value; }
        }

        private bool m_see_into_region_from_neighbor;

        public bool See_into_region_from_neighbor
        {
            get { return m_see_into_region_from_neighbor; }
            set { m_see_into_region_from_neighbor = value; }
        }

        private string m_regionStorageKind;

        /// <summary>
        /// Which region store to use: "mysql" (the default) or "null". Read from the
        /// <c>[Startup] storage_plugin</c> setting, which used to name a DLL; the DLL names
        /// were removed (ADR 0039), see <see cref="StorageKindProblem"/>.
        /// </summary>
        public string RegionStorageKind
        {
            get { return m_regionStorageKind; }
            set { m_regionStorageKind = value; }
        }

        /// <summary>
        /// The reason start-up stops for a <c>storage_plugin</c> value, or null when the value is "mysql", "null" (any case) or not set.
        /// The two DLL names the setting used to take are not kept as aliases (ADR 0039): a region that asked for the null store by
        /// its old name must not quietly start a MySQL one, so any other value stops start-up. The value is not echoed.
        /// </summary>
        public static string StorageKindProblem(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)
                || string.Equals(kind.Trim(), "mysql", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind.Trim(), "null", System.StringComparison.OrdinalIgnoreCase))
                return null;

            return "[Startup] storage_plugin must be \"mysql\" (the default: regions and estates in MySQL) or \"null\" (nothing is stored). "
                + "The DLL names the setting used to take are removed (ADR 0039; docs/configuration-migration.md): write one of the two words, "
                + "or remove the setting.";
        }

        private bool m_physicalPrim;

        public bool PhysicalPrim
        {
            get { return m_physicalPrim; }
            set { m_physicalPrim = value; }
        }

        protected string m_storageConnectionString;

        public string StorageConnectionString
        {
            get { return m_storageConnectionString; }
            set { m_storageConnectionString = value; }
        }

        protected string m_estateConnectionString;

        public string EstateConnectionString
        {
            get { return m_estateConnectionString; }
            set { m_estateConnectionString = value; }
        }

        public string LibraryName
        {
            get;
            set;
        }
        protected string m_librariesXMLFile;
        public string LibrariesXMLFile
        {
            get
            {
                return m_librariesXMLFile;
            }
            set
            {
                m_librariesXMLFile = value;
            }
        }
        protected string m_assetSetsXMLFile;
        public string AssetSetsXMLFile
        {
            get
            {
                return m_assetSetsXMLFile;
            }
            set
            {
                m_assetSetsXMLFile = value;
            }
        }

        public string InventorySource;

        public string CoreConnectionString;

        public const uint DefaultAssetServerHttpPort = 8003;
        public const uint DefaultRegionHttpPort = 9000;
        public static uint DefaultRegionRemotingPort = 8895; // This is actually assigned to, but then again, the remoting is obsolete, right?
        public const uint DefaultUserServerHttpPort = 8002;
        public const bool DefaultUserServerHttpSSL = false;
        public const uint DefaultMessageServerHttpPort = 8006;
        public const bool DefaultMessageServerHttpSSL = false;
        public const uint DefaultGridServerHttpPort = 8001;
        public const uint DefaultInventoryServerHttpPort = 8004;
    }
}
