/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;

namespace Halcyon.Region.Framework
{
    /// <summary>How a save of a notecard came out: the record stands, the notecard is too large, or the record could not be written (nothing was).</summary>
    public enum NotecardSaveOutcome
    {
        Recorded,
        TooLarge,
        Failed,
    }

    /// <summary>Why a copy out of a notecard is refused: the notecard does not stand behind the item, or the record could not be read (try again later).</summary>
    public enum NotecardCopyRefusal
    {
        None,
        NotAvailable,
        TryLater,
    }

    /// <summary>What a copy out of a notecard is made from: the row, or the refusal.</summary>
    public sealed class NotecardCopySource
    {
        public NotecardEmbeddedRow Row;
        public NotecardCopyRefusal Refusal;
    }

    /// <summary>
    /// The region's use of the notecard record (handoff brief 48, ADR inventory/0004): every path that stores a notecard asset calls <see cref="RecordSave"/>,
    /// <see cref="RecordCarried"/> or <see cref="RecordNone"/> before the asset is stored and before an item points at it, and the copy out of a notecard calls
    /// <see cref="FindForCopy"/>, which reads the record and never the notecard's bytes, except for the one-time bridge of a notecard saved before the record
    /// existed. A record that cannot be written means a save that does not go on; a record that cannot be read means a copy that does not, and is never taken
    /// for a legacy notecard. Nothing here logs a name, a text or bytes: ids only.
    /// </summary>
    public sealed class NotecardRecordKeeper
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long a refused bridge is remembered, and how many are: a legacy notecard that cannot be bridged is not read and parsed again for every request.</summary>
        public static readonly TimeSpan RefusedBridgeMemory = TimeSpan.FromMinutes(5);
        public const int RefusedBridgeCapacity = 1000;

        private readonly MySQLNotecardRecords m_records;
        private readonly NotecardLimits m_limits;
        private readonly TimeProvider m_clock;
        private readonly Dictionary<UUID, DateTimeOffset> m_refusedBridges = new Dictionary<UUID, DateTimeOffset>();

        /// <summary>A keeper over the record <paramref name="records"/>; with none (a process whose inventory plugin did not register one) every save and copy fails closed.</summary>
        public NotecardRecordKeeper(MySQLNotecardRecords records, NotecardLimits limits, TimeProvider clock = null)
        {
            m_records = records;
            m_limits = limits ?? new NotecardLimits();
            m_clock = clock ?? TimeProvider.System;
        }

        public NotecardLimits Limits { get { return m_limits; } }

        /// <summary>False for a keeper made before the inventory plugin registered the record: every save and copy through it fails closed.</summary>
        public bool HasRecord { get { return m_records != null; } }

        /// <summary>The keeper of this process: the record and the limits the inventory plugin registered at start-up.</summary>
        public static NotecardRecordKeeper FromRegistry()
        {
            ProviderRegistry.Instance.TryGet(out MySQLNotecardRecords records);
            ProviderRegistry.Instance.TryGet(out NotecardLimits limits);
            return new NotecardRecordKeeper(records, limits);
        }

        /// <summary>
        /// The check and the record of a notecard being saved (ADR decision 3), to be called before <paramref name="notecardAsset"/> is stored and before an
        /// item points at it. Rule (a) against <paramref name="saver"/>'s inventory and, when <paramref name="replacedAsset"/> is not zero, rule (b) against the
        /// notecard asset that item names now. A notecard that names no item is recorded as checked with nothing.
        /// </summary>
        public NotecardSaveOutcome RecordSave(UUID saver, UUID notecardAsset, byte[] data, UUID replacedAsset)
        {
            return Save(saver, notecardAsset, data, replacedAsset, true, true);
        }

        /// <summary>
        /// What an item update adds to an upload that was checked when it completed: rule (b) now that the item being saved is known. Always the size check and
        /// the checked row, also when no notecard is replaced (<paramref name="replacedAsset"/> zero), so that a notecard reaching an item by this path is never
        /// left with no record of having been checked. Nothing is looked up in the saver's inventory.
        /// </summary>
        public NotecardSaveOutcome RecordCarried(UUID saver, UUID notecardAsset, byte[] data, UUID replacedAsset)
        {
            return Save(saver, notecardAsset, data, replacedAsset, false, true);
        }

        /// <summary>A notecard the server made (a script's, a new empty one): checked, with nothing embedded.</summary>
        public NotecardSaveOutcome RecordNone(UUID saver, UUID notecardAsset)
        {
            if (m_records == null)
            {
                m_log.ErrorFormat("[NOTECARD RECORD]: No record is registered in this process; notecard {0} was not recorded.", notecardAsset);
                return NotecardSaveOutcome.Failed;
            }

            try
            {
                m_records.Record(notecardAsset, saver, 0, Array.Empty<NotecardEmbeddedRow>());
                return NotecardSaveOutcome.Recorded;
            }
            catch (NotecardRecordException)
            {
                return NotecardSaveOutcome.Failed;
            }
        }

        private NotecardSaveOutcome Save(UUID saver, UUID notecardAsset, byte[] data, UUID replacedAsset, bool lookUpHeld, bool markChecked)
        {
            if (m_records == null)
            {
                m_log.ErrorFormat("[NOTECARD RECORD]: No record is registered in this process; notecard {0} was not recorded.", notecardAsset);
                return NotecardSaveOutcome.Failed;
            }

            try
            {
                Func<IReadOnlyCollection<UUID>, IReadOnlyCollection<InventoryItemBase>> held = lookUpHeld
                    ? ids => m_records.FindHeldItems(saver, ids)
                    : (Func<IReadOnlyCollection<UUID>, IReadOnlyCollection<InventoryItemBase>>)(ids => Array.Empty<InventoryItemBase>());
                Func<IReadOnlyCollection<NotecardEmbeddedRow>> replaced = replacedAsset == UUID.Zero ? (Func<IReadOnlyCollection<NotecardEmbeddedRow>>)null : () => m_records.RowsOf(replacedAsset);

                NotecardCheck check = NotecardEmbeddedItems.Check(saver, data, m_limits, held, replaced);
                if (check.Status == NotecardCheckStatus.TooLarge)
                {
                    m_log.WarnFormat("[NOTECARD RECORD]: A notecard of {0} bytes from {1} is over the limit of {2} and was refused.", data?.Length ?? 0, saver, m_limits.MaxBytes);
                    return NotecardSaveOutcome.TooLarge;
                }

                m_records.Record(notecardAsset, saver, check.Embedded, check.Accepted, markChecked);
                return NotecardSaveOutcome.Recorded;
            }
            catch (NotecardRecordException)
            {
                return NotecardSaveOutcome.Failed;
            }
        }

        /// <summary>
        /// The bytes the bridge reads: the asset's, only when it exists and is stored as a notecard. An asset of another type (a script, a texture an item of
        /// notecard type was pointed at) has nothing to bridge, whatever its bytes say.
        /// </summary>
        public static byte[] LegacyNotecardBytes(AssetBase asset)
        {
            return asset != null && asset.Type == (sbyte)AssetType.Notecard ? asset.Data : null;
        }

        /// <summary>
        /// Whether a legacy notecard is checked against the library's inventory and not a resident's: a notecard in the library itself, or one copied from it into
        /// an agent's inventory (the copy keeps the library owner as the item's creator, and the library owner has no inventory of their own to ask). The library's owner and
        /// the id the library had before ADR inventory/0005 both count, because a notecard an account copied then still names the old id as its creator (stored rows are left as they are).
        /// </summary>
        public static bool IsLibraryNotecard(bool foundInLibrary, UUID notecardCreator)
        {
            return foundInLibrary || LibraryRootFolder.IsLibraryOwner(notecardCreator);
        }

        /// <summary>
        /// What a copy of item <paramref name="itemId"/> out of notecard asset <paramref name="notecardAsset"/> is made from (ADR decision 4.3 and 7): the row of
        /// the record; no row in a notecard that was checked when it was saved is a refusal; no record of the notecard at all is the bridge, once, with rule (a)
        /// against <paramref name="notecardCreator"/>'s inventory (the library's for a library notecard) and the notecard's own block, then a <c>source = 2</c>
        /// row. A failed read of the record is <see cref="NotecardCopyRefusal.TryLater"/> and never the bridge.
        /// </summary>
        /// <param name="readNotecardAsset">The notecard's bytes if the asset exists and is stored as a notecard, else null. Called only for the bridge.</param>
        /// <param name="findLibraryItem">The library's item with an ID, or null; used when <paramref name="library"/>.</param>
        public NotecardCopySource FindForCopy(UUID notecardAsset, UUID itemId, UUID notecardCreator, bool library, Func<byte[]> readNotecardAsset, Func<UUID, InventoryItemBase> findLibraryItem)
        {
            if (m_records == null)
            {
                m_log.ErrorFormat("[NOTECARD RECORD]: No record is registered in this process; a copy out of notecard {0} was refused.", notecardAsset);
                return new NotecardCopySource { Refusal = NotecardCopyRefusal.TryLater };
            }

            NotecardFind found;
            try
            {
                found = m_records.Find(notecardAsset, itemId);
            }
            catch (NotecardRecordException)
            {
                return new NotecardCopySource { Refusal = NotecardCopyRefusal.TryLater };
            }

            switch (found.Kind)
            {
                case NotecardFindKind.Accepted:
                    return new NotecardCopySource { Row = found.Row };
                case NotecardFindKind.NotAccepted:
                    return new NotecardCopySource { Refusal = NotecardCopyRefusal.NotAvailable };
                default:
                    return BridgeOnce(notecardAsset, itemId, notecardCreator, library, readNotecardAsset, findLibraryItem);
            }
        }

        /// <summary>
        /// The bridge with a bounded negative cache keyed by the notecard's asset: a legacy notecard whose bridge was refused is refused for
        /// <see cref="RefusedBridgeMemory"/> without reading its bytes or the inventory again, so one legacy notecard is not a cheap way to make the region read and
        /// parse an asset for every request. Only a refusal is remembered (a bridged item has its row, a failed read is not a refusal), at most
        /// <see cref="RefusedBridgeCapacity"/> assets (the oldest go first), in this process only. The cost: a creator who comes to hold an item they did not hold
        /// has it bridged within five minutes, not at once.
        /// </summary>
        private NotecardCopySource BridgeOnce(UUID notecardAsset, UUID itemId, UUID creator, bool library, Func<byte[]> readNotecardAsset, Func<UUID, InventoryItemBase> findLibraryItem)
        {
            DateTimeOffset now = m_clock.GetUtcNow();
            lock (m_refusedBridges)
            {
                if (m_refusedBridges.TryGetValue(notecardAsset, out DateTimeOffset until))
                {
                    if (until > now)
                        return new NotecardCopySource { Refusal = NotecardCopyRefusal.NotAvailable };
                    m_refusedBridges.Remove(notecardAsset);
                }
            }

            NotecardCopySource source = Bridge(notecardAsset, itemId, creator, library, readNotecardAsset, findLibraryItem);
            if (source.Row == null && source.Refusal == NotecardCopyRefusal.NotAvailable)
                RememberRefusedBridge(notecardAsset, now);
            return source;
        }

        private void RememberRefusedBridge(UUID notecardAsset, DateTimeOffset now)
        {
            lock (m_refusedBridges)
            {
                if (m_refusedBridges.Count >= RefusedBridgeCapacity)
                {
                    foreach (UUID expired in m_refusedBridges.Where(e => e.Value <= now).Select(e => e.Key).ToList())
                        m_refusedBridges.Remove(expired);
                    if (m_refusedBridges.Count >= RefusedBridgeCapacity)
                        m_refusedBridges.Remove(m_refusedBridges.OrderBy(e => e.Value).First().Key);
                }

                m_refusedBridges[notecardAsset] = now + RefusedBridgeMemory;
            }
        }

        private NotecardCopySource Bridge(UUID notecardAsset, UUID itemId, UUID creator, bool library, Func<byte[]> readNotecardAsset, Func<UUID, InventoryItemBase> findLibraryItem)
        {
            NotecardCopySource refused = new NotecardCopySource { Refusal = NotecardCopyRefusal.NotAvailable };

            byte[] data = readNotecardAsset();
            if (data == null)
                return refused;

            NotecardParse parse = NotecardEmbeddedItems.Parse(data, m_limits);
            NotecardBlockItem named = parse.Status == NotecardParseStatus.Ok ? parse.Items.FirstOrDefault(i => i.ItemId == itemId) : null;
            if (named == null)
                return refused;

            InventoryItemBase held;
            try
            {
                held = library
                    ? findLibraryItem?.Invoke(itemId)
                    : m_records.FindHeldItems(creator, new[] { itemId }).FirstOrDefault();
            }
            catch (NotecardRecordException)
            {
                return new NotecardCopySource { Refusal = NotecardCopyRefusal.TryLater };
            }

            if (!NotecardEmbeddedItems.Holds(creator, held, named, library))
                return refused;

            NotecardEmbeddedRow row = NotecardEmbeddedRow.From(held, creator, NotecardEmbeddedRow.SourceBridged);
            try
            {
                m_records.RecordBridged(notecardAsset, row);
            }
            catch (NotecardRecordException)
            {
                // The copy is made under the check the row would record; the next copy checks again. The cause is logged.
                m_log.WarnFormat("[NOTECARD RECORD]: The bridged row of item {0} of notecard {1} was not written; the copy goes on.", itemId, notecardAsset);
            }

            return new NotecardCopySource { Row = row };
        }
    }
}
