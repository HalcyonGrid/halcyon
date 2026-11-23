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

namespace Halcyon.Framework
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

        /// <summary>
        /// The reason start-up stops for a missing <c>[Startup] storage_connection_string</c>, or null when it is set. The region store is MySQL,
        /// always (ADR 0039: <c>storage_plugin</c> is an ignored setting), and the built-in SQLite default that used to stand here is gone, so a
        /// region without one would otherwise fail at its first database call with a driver's complaint.
        /// </summary>
        public static string StorageConnectionProblem(string connectionString)
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
                return null;

            return "[Startup] storage_connection_string is not set. A region stores its prims, terrain and parcels in a MySQL database: "
                + "set the connection string (in the file, or HALCYON__STARTUP__STORAGE_CONNECTION_STRING in the environment). See docs/configuration.md.";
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

        /// <summary>The per-grid limits of the notecard record (<c>[Inventory] notecard_max_bytes</c> and <c>notecard_max_embedded_items</c>, ADR inventory/0004).</summary>
        public Halcyon.Data.NotecardLimits NotecardLimits = new Halcyon.Data.NotecardLimits();

        public string CoreConnectionString;

        /// <summary>
        /// The currency symbol of a grid that set none (handoff brief 53 D1): the user server's <c>currency_symbol</c> (the login screen and every
        /// price the viewer shows), the region's <c>[Economy] CurrencySymbol</c> (the messages) and what <c>grid init</c> writes for both.
        /// The two processes cannot see each other's setting, so a grid that sets its own sets both to the same text.
        /// </summary>
        public const string DefaultCurrencySymbol = "hal$";

        public const uint DefaultAssetServerHttpPort = 8003;
        public const uint DefaultRegionHttpPort = 9000;
        public static uint DefaultRegionRemotingPort = 8895; // This is actually assigned to, but then again, the remoting is obsolete, right?
        public const uint DefaultUserServerHttpPort = 8002;
        public const bool DefaultUserServerHttpSSL = false;
        public const uint DefaultMessageServerHttpPort = 8006;
        public const bool DefaultMessageServerHttpSSL = false;
        public const uint DefaultGridServerHttpPort = 8001;
    }
}
