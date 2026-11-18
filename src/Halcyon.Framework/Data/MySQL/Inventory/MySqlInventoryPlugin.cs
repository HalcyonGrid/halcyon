/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Framework.Communications;
using Halcyon.Framework;
using Halcyon.Data;
using LibreMetaverse;

namespace Halcyon.Data.Inventory.MySQL
{
    public class MySqlInventoryPlugin : IInventoryStoragePlugin
    {
        private MySqlInventoryStorage _storage;
        private InventoryProviders _storageSelector;

        #region IInventoryStoragePlugin Members

        public void Initialize(ConfigSettings settings)
        {
            _storage = new MySqlInventoryStorage(settings.InventorySource);

            // ProviderRegistry.Instance.RegisterInterface<IInventoryStoragePlugin>(this);
            _storageSelector = new InventoryProviders(_storage);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(_storageSelector);

            // The record of the items embedded in notecards lives with the inventory (core upgrade 14), and so do its limits (ADR inventory/0004).
            ProviderRegistry.Instance.RegisterInterface<Halcyon.Data.MySQL.MySQLNotecardRecords>(new Halcyon.Data.MySQL.MySQLNotecardRecords(settings.InventorySource));
            ProviderRegistry.Instance.RegisterInterface<NotecardLimits>(settings.NotecardLimits ?? new NotecardLimits());
        }

        public IInventoryStorage GetStorage()
        {
            return _storage;
        }

        #endregion

    }
}
