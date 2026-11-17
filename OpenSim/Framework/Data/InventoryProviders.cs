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

namespace Halcyon.Data
{
    /// <summary>
    /// The inventory storage of this process, in the three forms its callers use: the storage itself, the storage
    /// checked against the caller's ownership and the folder rules (<see cref="CheckedInventoryStorage"/>,
    /// <see cref="InventoryFolderRules"/>), and the checked storage without the folder rules, for the groups' notice
    /// attachments. Registered in <c>ProviderRegistry</c> by <c>MySqlInventoryPlugin</c>.
    ///
    /// This was <c>IInventoryProviderSelector</c>, whose choice of storage per user served the migration to Cassandra, gone
    /// since 2018. One implementation was left, so the interface and the per-user argument went (ADR inventory/0002, open
    /// question 5; AGENTS.md rule 2).
    /// </summary>
    public sealed class InventoryProviders
    {
        private readonly IInventoryStorage _storage;
        private readonly ICheckedInventoryStorage _checkedStorage;
        private readonly ICheckedInventoryStorage _groupsStorage;

        public InventoryProviders(IInventoryStorage storage)
        {
            _storage = storage;
            _checkedStorage = new CheckedInventoryStorage(_storage);

            // The groups' notice storage makes a root folder of its own, owned by the group and with no parent. That is what
            // the folder rules (InventoryFolderRules) forbid for an account, so it does not go through them.
            _groupsStorage = new CheckedInventoryStorage(_storage, false);
        }

        /// <summary>The storage with no checks.</summary>
        public IInventoryStorage GetProvider()
        {
            return _storage;
        }

        /// <summary>The storage checked against the caller's ownership and the folder rules.</summary>
        public ICheckedInventoryStorage GetCheckedProvider()
        {
            return _checkedStorage;
        }

        /// <summary>The checked storage for the groups' notice attachments, without the folder rules.</summary>
        public ICheckedInventoryStorage GetGroupsProvider()
        {
            return _groupsStorage;
        }
    }
}
