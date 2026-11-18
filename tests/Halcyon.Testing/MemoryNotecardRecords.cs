using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.Testing
{
    /// <summary>
    /// The notecard record in memory, for a test that has no database (handoff brief 48): the rows and checked assets a save writes, the items a saver
    /// "holds" for rule (a), and switches that make a read or a write fail the way the real store does (<see cref="NotecardRecordException"/>).
    /// </summary>
    public sealed class MemoryNotecardRecords : MySQLNotecardRecords
    {
        public readonly Dictionary<UUID, UUID> Checked = new Dictionary<UUID, UUID>();
        public readonly Dictionary<(UUID Asset, UUID Item), NotecardEmbeddedRow> Rows = new Dictionary<(UUID, UUID), NotecardEmbeddedRow>();
        public readonly List<InventoryItemBase> Held = new List<InventoryItemBase>();

        /// <summary>The number of calls to <see cref="FindHeldItems"/>: the check makes one.</summary>
        public int HeldQueries;

        public bool FailReads;
        public bool FailWrites;

        /// <summary>Run by <see cref="Record"/> before it writes: a test that changes the world between the check of a save and the write of its record.</summary>
        public Action OnRecord;

        public MemoryNotecardRecords()
        {
        }

        public override IReadOnlyCollection<InventoryItemBase> FindHeldItems(UUID owner, IReadOnlyCollection<UUID> itemIds)
        {
            if (FailReads)
                throw new NotecardRecordException();
            HeldQueries++;
            return Held.Where(i => i.Owner == owner && itemIds.Contains(i.ID)).ToList();
        }

        public override IReadOnlyList<NotecardEmbeddedRow> RowsOf(UUID notecardAsset)
        {
            if (FailReads)
                throw new NotecardRecordException();
            return Rows.Where(r => r.Key.Asset == notecardAsset).Select(r => r.Value).ToList();
        }

        public override void Record(UUID notecardAsset, UUID saver, int embeddedCount, IReadOnlyCollection<NotecardEmbeddedRow> accepted, bool markChecked = true)
        {
            OnRecord?.Invoke();
            if (FailWrites)
                throw new NotecardRecordException();
            if (markChecked && !Checked.ContainsKey(notecardAsset))
                Checked[notecardAsset] = saver;
            foreach (NotecardEmbeddedRow row in accepted)
                if (!Rows.ContainsKey((notecardAsset, row.ItemId)))
                    Rows[(notecardAsset, row.ItemId)] = row;
        }

        public override NotecardFind Find(UUID notecardAsset, UUID itemId)
        {
            if (FailReads)
                throw new NotecardRecordException();
            if (Rows.TryGetValue((notecardAsset, itemId), out NotecardEmbeddedRow row))
                return new NotecardFind { Kind = NotecardFindKind.Accepted, Row = row };
            return new NotecardFind { Kind = Checked.ContainsKey(notecardAsset) ? NotecardFindKind.NotAccepted : NotecardFindKind.Legacy };
        }

        /// <summary>The calls to <see cref="CarryRows"/>: from, to.</summary>
        public readonly List<(UUID From, UUID To)> Carried = new List<(UUID, UUID)>();

        public override void CarryRows(UUID fromNotecardAsset, UUID toNotecardAsset)
        {
            if (FailWrites)
                throw new NotecardRecordException();
            Carried.Add((fromNotecardAsset, toNotecardAsset));
            foreach (KeyValuePair<(UUID Asset, UUID Item), NotecardEmbeddedRow> row in Rows.Where(r => r.Key.Asset == fromNotecardAsset).ToList())
                if (!Rows.ContainsKey((toNotecardAsset, row.Key.Item)))
                    Rows[(toNotecardAsset, row.Key.Item)] = row.Value;
        }

        public override void RecordBridged(UUID notecardAsset, NotecardEmbeddedRow row)
        {
            if (FailWrites)
                throw new NotecardRecordException();
            if (!Rows.ContainsKey((notecardAsset, row.ItemId)))
                Rows[(notecardAsset, row.ItemId)] = row;
        }
    }
}
