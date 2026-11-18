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
 *     * Neither the name of the OpenSim Project nor the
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

using System;
using System.Reflection;
using log4net;
using Halcyon.Data;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.Framework
{
    public class StorageManager
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private IRegionDataStore m_dataStore;

        public IRegionDataStore DataStore
        {
            get { return m_dataStore; }
        }

        private IEstateDataStore m_estateDataStore;

        public IEstateDataStore EstateDataStore
        {
            get { return m_estateDataStore; }
        }

        public StorageManager(IRegionDataStore storage)
        {
            m_dataStore = storage;
        }

        /// <summary>
        /// Creates the region and estate stores.
        /// </summary>
        /// <param name="storageKind">
        /// "null" (any case) for the null store that tests and throwaway code use; anything else is the MySQL stores, which is what the
        /// simulator always passes (<c>[Startup] storage_plugin</c> is an ignored setting, ADR 0039). The two implementations are the seam
        /// ADR 0012 keeps.
        /// </param>
        public StorageManager(string storageKind, string connectionstring, string estateconnectionstring)
        {
            if (!String.IsNullOrEmpty(storageKind) && String.Equals(storageKind.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            {
                // Nothing is persisted, and there is no estate store. For tests and throwaway regions.
                m_log.Warn("[DATASTORE]: Using the null region store: nothing in this region will be saved");
                m_dataStore = new Halcyon.Data.Null.NullDataStore();
                m_dataStore.Initialize(connectionstring);
                return;
            }

            m_log.Info("[DATASTORE]: Using the MySQL region and estate stores");

            m_dataStore = new Halcyon.Data.MySQL.MySQLDataStore();
            m_dataStore.Initialize(connectionstring);

            m_estateDataStore = new Halcyon.Data.MySQL.MySQLEstateStore();
            m_estateDataStore.Initialize(estateconnectionstring);
        }
    }
}
