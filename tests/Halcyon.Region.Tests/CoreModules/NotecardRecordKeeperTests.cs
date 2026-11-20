using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's use of the notecard record (handoff brief 48 stage 2 items 4 and 5, ADR inventory/0004): what a save writes, what a copy reads, the
    /// bridge for a notecard saved before the record existed, and the item a copy makes. Over the record in memory; the SQL is tested against MySQL in
    /// <c>NotecardRecordsTests</c>.
    /// </summary>
    [TestFixture]
    public class NotecardRecordKeeperTests
    {
        private const uint All3 = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);
        private const uint Full = (uint)(PermissionMask.All | PermissionMask.Export);

        private MemoryNotecardRecords m_records;
        private NotecardRecordKeeper m_keeper;
        private UUID m_saver;

        [SetUp]
        public void SetUp()
        {
            m_records = new MemoryNotecardRecords();
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits());
            m_saver = UUID.Random();
        }

        private static byte[] NotecardBytes(params (UUID Item, UUID Asset)[] items)
        {
            StringBuilder s = new StringBuilder("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount " + items.Length + "\n");
            for (int i = 0; i < items.Length; i++)
                s.Append("{\next char index ").Append(i).Append("\n\tinv_item\t0\n\t{\n\t\titem_id\t").Append(items[i].Item).Append("\n\t\tasset_id\t").Append(items[i].Asset)
                    .Append("\n\t\ttype\ttexture\n\t\tinv_type\ttexture\n\t}\n}\n");
            s.Append("}\nText length 0\n}\n");
            return Encoding.UTF8.GetBytes(s.ToString());
        }

        private InventoryItemBase HeldBy(UUID owner, UUID item, UUID asset, uint baseMask = All3, uint current = All3, uint next = All3)
        {
            InventoryItemBase held = new InventoryItemBase(item, owner)
            {
                AssetID = asset, AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, BasePermissions = baseMask, CurrentPermissions = current, NextPermissions = next,
                Name = "stored", CreatorId = owner.ToString(),
            };
            m_records.Held.Add(held);
            return held;
        }

        // ---- the save ----

        [Test]
        public void ASaveRecordsTheNotecardAsCheckedAndTheItemsTheSaverHolds()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            HeldBy(m_saver, item, asset);

            Assert.That(m_keeper.RecordSave(m_saver, notecard, NotecardBytes((item, asset)), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Recorded));

            Assert.That(m_records.Checked.ContainsKey(notecard));
            Assert.That(m_records.Rows[(notecard, item)].SaverId, Is.EqualTo(m_saver));
            Assert.That(m_records.HeldQueries, Is.EqualTo(1));
        }

        [Test]
        public void ANotecardWithNoItemIsRecordedAsCheckedWithNothingAndMakesNoInventoryQuery()
        {
            UUID notecard = UUID.Random();

            Assert.That(m_keeper.RecordSave(m_saver, notecard, NotecardBytes(), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Recorded));

            Assert.That(m_records.Checked.ContainsKey(notecard), "checked, so that it is never bridged as a legacy notecard");
            Assert.That(m_records.Rows, Is.Empty);
            Assert.That(m_records.HeldQueries, Is.EqualTo(0));
        }

        [Test]
        public void ASaveOfAnItemTheSaverDoesNotHoldIsRecordedAndNothingIsAccepted()
        {
            UUID notecard = UUID.Random();

            Assert.That(m_keeper.RecordSave(m_saver, notecard, NotecardBytes((UUID.Random(), UUID.Random())), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Recorded), "never refused for an embedded item");

            Assert.That(m_records.Rows, Is.Empty);
            Assert.That(m_keeper.FindForCopy(notecard, UUID.Random(), m_saver, false, () => throw new InvalidOperationException("the bytes are not read"), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void ASaveOverTheSizeLimitIsRefusedAndWritesNothing()
        {
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(NotecardLimits.MinMaxBytes, 256));
            byte[] big = new byte[NotecardLimits.MinMaxBytes + 1];

            Assert.That(m_keeper.RecordSave(m_saver, UUID.Random(), big, UUID.Zero), Is.EqualTo(NotecardSaveOutcome.TooLarge));

            Assert.That(m_records.Checked, Is.Empty);
        }

        [Test]
        public void ARecordThatCannotBeWrittenFailsTheSaveAndLeavesNothing()
        {
            m_records.FailWrites = true;

            Assert.That(m_keeper.RecordSave(m_saver, UUID.Random(), NotecardBytes(), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Failed));
            Assert.That(m_keeper.RecordNone(m_saver, UUID.Random()), Is.EqualTo(NotecardSaveOutcome.Failed));

            Assert.That(m_records.Checked, Is.Empty);
        }

        [Test]
        public void AFailedReadOfTheReplacedNotecardsRowsFailsTheSave()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            m_records.FailReads = true;

            Assert.That(m_keeper.RecordSave(m_saver, UUID.Random(), NotecardBytes((item, asset)), UUID.Random()), Is.EqualTo(NotecardSaveOutcome.Failed));
            Assert.That(m_records.Checked, Is.Empty);
        }

        [Test]
        public void AProcessWithNoRecordFailsClosed()
        {
            NotecardRecordKeeper none = new NotecardRecordKeeper(null, null);

            Assert.That(none.RecordSave(m_saver, UUID.Random(), NotecardBytes(), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Failed));
            Assert.That(none.RecordNone(m_saver, UUID.Random()), Is.EqualTo(NotecardSaveOutcome.Failed));
            Assert.That(none.FindForCopy(UUID.Random(), UUID.Random(), m_saver, false, () => null, null).Refusal, Is.EqualTo(NotecardCopyRefusal.TryLater));
        }

        [Test]
        public void ARetriedSaveWritesTheSameRows()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            HeldBy(m_saver, item, asset);
            byte[] data = NotecardBytes((item, asset));

            m_keeper.RecordSave(m_saver, notecard, data, UUID.Zero);
            m_keeper.RecordSave(m_saver, notecard, data, UUID.Zero);

            Assert.That(m_records.Rows.Count, Is.EqualTo(1));
        }

        [Test]
        public void AnItemEmbeddedEarlierSurvivesAnEditAfterTheSaverDeletedTheirOriginal()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), first = UUID.Random(), second = UUID.Random();
            InventoryItemBase held = HeldBy(m_saver, item, asset);
            m_keeper.RecordSave(m_saver, first, NotecardBytes((item, asset)), UUID.Zero);
            m_records.Held.Remove(held);   // the original is gone

            Assert.That(m_keeper.RecordSave(m_saver, second, NotecardBytes((item, asset)), first), Is.EqualTo(NotecardSaveOutcome.Recorded), "rule (b)");

            Assert.That(m_records.Rows.ContainsKey((second, item)), "the text can be edited and saved, and the item is still copyable");
            Assert.That(m_records.Rows[(second, item)].SaverId, Is.EqualTo(m_saver));
        }

        [Test]
        public void TheCarriedRowsOfAnUploadAreAddedWhenTheItemItReplacesIsKnownAndNothingElseIsWritten()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), earlier = UUID.Random(), uploaded = UUID.Random();
            HeldBy(m_saver, item, asset);
            m_keeper.RecordSave(m_saver, earlier, NotecardBytes((item, asset)), UUID.Zero);
            m_records.Held.Clear();
            byte[] data = NotecardBytes((item, asset));
            m_keeper.RecordSave(m_saver, uploaded, data, UUID.Zero);   // at completion: the saver no longer holds it, so nothing is accepted
            Assert.That(m_records.Rows.ContainsKey((uploaded, item)), Is.False);

            Assert.That(m_keeper.RecordCarried(m_saver, uploaded, data, earlier), Is.EqualTo(NotecardSaveOutcome.Recorded));

            Assert.That(m_records.Rows.ContainsKey((uploaded, item)), Is.True);
            Assert.That(m_keeper.RecordCarried(m_saver, UUID.Random(), data, UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Recorded), "no replaced notecard: nothing to carry");
        }

        [Test]
        public void ACarriedRecordWithNoReplacedNotecardStillMarksTheNotecardCheckedAndAppliesTheSizeLimit()
        {
            UUID notecard = UUID.Random();

            Assert.That(m_keeper.RecordCarried(m_saver, notecard, NotecardBytes(), UUID.Zero), Is.EqualTo(NotecardSaveOutcome.Recorded));
            Assert.That(m_records.Checked.ContainsKey(notecard), "never left with no record of having been checked");

            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(NotecardLimits.MinMaxBytes, 256));
            Assert.That(m_keeper.RecordCarried(m_saver, UUID.Random(), new byte[NotecardLimits.MinMaxBytes + 1], UUID.Zero), Is.EqualTo(NotecardSaveOutcome.TooLarge));
        }

        // ---- the copy ----

        [Test]
        public void ACopyReadsTheRowAndNeverTheNotecardsBytes()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            HeldBy(m_saver, item, asset);
            m_keeper.RecordSave(m_saver, notecard, NotecardBytes((item, asset)), UUID.Zero);

            NotecardCopySource source = m_keeper.FindForCopy(notecard, item, UUID.Random(), false, () => throw new InvalidOperationException("the bytes are not read"), null);

            Assert.That(source.Row.AssetId, Is.EqualTo(asset));
            Assert.That(source.Refusal, Is.EqualTo(NotecardCopyRefusal.None));
        }

        [Test]
        public void AForgedBlockClaimingFullMasksForAnItemHeldCopyTransferGivesNothing()
        {
            // The saver holds a texture copy/transfer only; the notecard's block (which the viewer wrote) claims anything. The record is made from the
            // stored item, which does not pass rule (a), so there is no row to copy from.
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            HeldBy(m_saver, item, asset, baseMask: (uint)(PermissionMask.Copy | PermissionMask.Transfer), current: (uint)(PermissionMask.Copy | PermissionMask.Transfer), next: (uint)PermissionMask.Transfer);
            m_keeper.RecordSave(m_saver, notecard, NotecardBytes((item, asset)), UUID.Zero);

            Assert.That(m_keeper.FindForCopy(notecard, item, m_saver, false, () => null, null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void AFailedReadOfTheRecordRefusesTheCopyAndIsNotTakenForLegacy()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            HeldBy(m_saver, item, asset);   // a bridge would pass
            m_records.FailReads = true;
            int bytesRead = 0;

            NotecardCopySource source = m_keeper.FindForCopy(UUID.Random(), item, m_saver, false, () => { bytesRead++; return NotecardBytes((item, asset)); }, null);

            Assert.That(source.Refusal, Is.EqualTo(NotecardCopyRefusal.TryLater));
            Assert.That(source.Row, Is.Null);
            Assert.That(bytesRead, Is.EqualTo(0), "the bridge is not tried");
        }

        // ---- the bridge ----

        [Test]
        public void ALegacyNotecardBridgesWhenItsCreatorHoldsTheItemAndTheRowSurvivesTheCreatorDeletingIt()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            UUID creator = UUID.Random();
            InventoryItemBase held = HeldBy(creator, item, asset);

            NotecardCopySource first = m_keeper.FindForCopy(notecard, item, creator, false, () => NotecardBytes((item, asset)), null);
            m_records.Held.Remove(held);
            NotecardCopySource later = m_keeper.FindForCopy(notecard, item, creator, false, () => throw new InvalidOperationException("the row is read now"), null);

            Assert.That(first.Row.Source, Is.EqualTo(NotecardEmbeddedRow.SourceBridged));
            Assert.That(first.Row.SaverId, Is.EqualTo(creator));
            Assert.That(later.Row, Is.Not.Null, "the bridge row survives the creator deleting the item");
            Assert.That(m_records.Checked.ContainsKey(notecard), Is.False, "the notecard stays legacy for its other items");
        }

        [Test]
        public void TheBridgeAsksTheNotecardsCreatorAndNeverTheOneWhoIsCopying()
        {
            // The creator (Alice) holds the item and the requester (Bob) does not: a row, whoever asks. The requester holds it and the creator does not: refused.
            UUID item = UUID.Random(), asset = UUID.Random();
            UUID alice = UUID.Random(), bob = UUID.Random();
            InventoryItemBase alices = HeldBy(alice, item, asset);

            NotecardCopySource asBob = m_keeper.FindForCopy(UUID.Random(), item, alice, false, () => NotecardBytes((item, asset)), null);
            Assert.That(asBob.Row.SaverId, Is.EqualTo(alice), "the row's saver is the creator, not the copier");

            m_records.Held.Remove(alices);
            HeldBy(bob, item, asset);
            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, alice, false, () => NotecardBytes((item, asset)), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable),
                "Bob holding the item does not make the notecard's item copyable: the creator's inventory is what is asked");
        }

        [Test]
        public void ALegacyNotecardWhoseItemItsCreatorDoesNotHoldIsRefusedAndWritesNoRow()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();

            NotecardCopySource source = m_keeper.FindForCopy(notecard, item, UUID.Random(), false, () => NotecardBytes((item, asset)), null);

            Assert.That(source.Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable), "refused: no exception for any type (the owner's answer, 2026-11-17)");
            Assert.That(m_records.Rows, Is.Empty);
        }

        [Test]
        public void ALegacyNotecardWhoseBlockNamesAnAssetTheCreatorsItemDoesNotHaveIsRefused()
        {
            UUID item = UUID.Random(), notecard = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, UUID.Random());

            Assert.That(m_keeper.FindForCopy(notecard, item, creator, false, () => NotecardBytes((item, UUID.Random())), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void ALegacyNotecardTheCreatorHoldsWithoutAllThreePermissionsIsRefused()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, asset, next: (uint)(PermissionMask.Copy | PermissionMask.Transfer));

            Assert.That(m_keeper.FindForCopy(notecard, item, creator, false, () => NotecardBytes((item, asset)), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void ALegacyNotecardThatIsNotANotecardAssetOrIsMissingIsRefused()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, asset);

            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, creator, false, () => null, null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, creator, false, () => Encoding.UTF8.GetBytes("just text"), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void ALegacyNotecardOverTheSizeLimitIsRefused()
        {
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(NotecardLimits.MinMaxBytes, 256));
            UUID item = UUID.Random(), asset = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, asset);
            byte[] big = NotecardBytes((item, asset)).Concat(new byte[NotecardLimits.MinMaxBytes]).ToArray();

            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, creator, false, () => big, null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() { return Now; }
        }

        [Test]
        public void ARefusedBridgeIsRememberedForFiveMinutesSoTheAssetIsNotReadAndParsedForEveryRequest()
        {
            ManualClock clock = new ManualClock();
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(), clock);
            UUID notecard = UUID.Random(), creator = UUID.Random();
            int reads = 0;
            Func<byte[]> read = () => { reads++; return NotecardBytes((UUID.Random(), UUID.Random())); };

            for (int i = 0; i < 20; i++)
                Assert.That(m_keeper.FindForCopy(notecard, UUID.Random(), creator, false, read, null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
            Assert.That(reads, Is.EqualTo(1), "one read for twenty requests");

            clock.Now += NotecardRecordKeeper.RefusedBridgeMemory + TimeSpan.FromSeconds(1);
            m_keeper.FindForCopy(notecard, UUID.Random(), creator, false, read, null);
            Assert.That(reads, Is.EqualTo(2), "forgotten after five minutes");
        }

        [Test]
        public void ARefusalIsRememberedPerAssetAndASuccessOrAFailedReadIsNeverRemembered()
        {
            ManualClock clock = new ManualClock();
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(), clock);
            UUID item = UUID.Random(), asset = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, asset);
            UUID notecard = UUID.Random(), other = UUID.Random();

            Assert.That(m_keeper.FindForCopy(notecard, UUID.Random(), creator, false, () => NotecardBytes((item, asset)), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
            Assert.That(m_keeper.FindForCopy(other, item, creator, false, () => NotecardBytes((item, asset)), null).Row, Is.Not.Null, "another asset is not refused for the first one");
            Assert.That(m_keeper.FindForCopy(other, item, creator, false, () => throw new InvalidOperationException("the row is read"), null).Row, Is.Not.Null, "and a bridged asset is read from its row");

            m_records.FailReads = true;
            UUID unreadable = UUID.Random();
            Assert.That(m_keeper.FindForCopy(unreadable, item, creator, false, () => null, null).Refusal, Is.EqualTo(NotecardCopyRefusal.TryLater));
            m_records.FailReads = false;
            Assert.That(m_keeper.FindForCopy(unreadable, item, creator, false, () => NotecardBytes((item, asset)), null).Row, Is.Not.Null, "a failed read was not remembered as a refusal");
        }

        [Test]
        public void TheRefusedBridgeMemoryHoldsAtMostAThousandAssetsAndForgetsTheOldestFirst()
        {
            ManualClock clock = new ManualClock();
            m_keeper = new NotecardRecordKeeper(m_records, new NotecardLimits(), clock);
            UUID creator = UUID.Random();
            UUID first = UUID.Random();
            int reads = 0;
            Func<byte[]> read = () => { reads++; return null; };

            m_keeper.FindForCopy(first, UUID.Random(), creator, false, read, null);
            for (int i = 0; i < NotecardRecordKeeper.RefusedBridgeCapacity; i++)
            {
                clock.Now += TimeSpan.FromMilliseconds(1);
                m_keeper.FindForCopy(UUID.Random(), UUID.Random(), creator, false, read, null);
            }
            Assert.That(reads, Is.EqualTo(NotecardRecordKeeper.RefusedBridgeCapacity + 1));

            m_keeper.FindForCopy(first, UUID.Random(), creator, false, read, null);
            Assert.That(reads, Is.EqualTo(NotecardRecordKeeper.RefusedBridgeCapacity + 2), "the oldest was forgotten to make room: the memory is bounded");
        }

        [Test]
        public void ALibraryNotecardsItemIsBridgedAgainstTheLibrary()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), notecard = UUID.Random();
            InventoryItemBase libraryItem = new InventoryItemBase(item, UUID.Random())
            {
                AssetID = asset, AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, BasePermissions = All3, CurrentPermissions = All3, NextPermissions = All3, CreatorId = UUID.Random().ToString(),
            };

            NotecardCopySource source = m_keeper.FindForCopy(notecard, item, UUID.Random(), true, () => NotecardBytes((item, asset)), id => id == item ? libraryItem : null);

            Assert.That(source.Row.AssetId, Is.EqualTo(asset));
            Assert.That(m_keeper.FindForCopy(notecard, UUID.Random(), UUID.Random(), true, () => NotecardBytes((item, asset)), id => null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable));
        }

        [Test]
        public void ALibraryNotecardCopiedIntoAnAgentsInventoryIsBridgedAgainstTheLibraryBecauseItsCreatorIsTheLibraryOwner()
        {
            UUID libraryOwner = LibraryRootFolder.OwnerId, agent = UUID.Random();

            Assert.That(NotecardRecordKeeper.IsLibraryNotecard(false, libraryOwner), Is.True, "the copy's creator is the library owner");
            Assert.That(NotecardRecordKeeper.IsLibraryNotecard(true, agent), Is.True, "found in the library itself");
            Assert.That(NotecardRecordKeeper.IsLibraryNotecard(false, agent), Is.False, "a resident's notecard is checked against the resident");

            // End to end through the keeper: the library holds the item; the library owner has no inventory rows.
            UUID item = UUID.Random(), asset = UUID.Random();
            InventoryItemBase libraryItem = new InventoryItemBase(item, libraryOwner)
            {
                AssetID = asset, AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, BasePermissions = All3, CurrentPermissions = All3, NextPermissions = All3,
            };
            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, libraryOwner, NotecardRecordKeeper.IsLibraryNotecard(false, libraryOwner), () => NotecardBytes((item, asset)), id => id == item ? libraryItem : null).Row,
                Is.Not.Null);
            Assert.That(m_keeper.FindForCopy(UUID.Random(), item, libraryOwner, false, () => NotecardBytes((item, asset)), null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable),
                "against the creator's inventory instead, the library owner holds nothing");
        }

        [Test]
        public void ALibraryNotecardCopiedBeforeTheLibraryOwnerChangedIsStillTheLibrarysBecauseItsCreatorIsTheLegacyOwner()
        {
            // ADR inventory/0005 point 5: the rows stored under the old id are left as they are, and the bridge reads both.
            Assert.That(NotecardRecordKeeper.IsLibraryNotecard(false, LibraryRootFolder.LegacyOwnerId), Is.True, "a copy made when the library had the old owner");
            Assert.That(NotecardRecordKeeper.IsLibraryNotecard(false, UUID.Zero), Is.False, "a creator that did not parse is not the library");
        }

        [Test]
        public void OnlyAnAssetStoredAsANotecardIsReadByTheBridge()
        {
            byte[] text = NotecardBytes((UUID.Random(), UUID.Random()));

            Assert.That(NotecardRecordKeeper.LegacyNotecardBytes(new AssetBase { Type = (sbyte)AssetType.Notecard, Data = text }), Is.SameAs(text));
            Assert.That(NotecardRecordKeeper.LegacyNotecardBytes(new AssetBase { Type = (sbyte)AssetType.LSLText, Data = text }), Is.Null, "a script asset whose bytes look like a notecard");
            Assert.That(NotecardRecordKeeper.LegacyNotecardBytes(new AssetBase { Type = (sbyte)AssetType.Texture, Data = text }), Is.Null);
            Assert.That(NotecardRecordKeeper.LegacyNotecardBytes(null), Is.Null, "no such asset");
        }

        [Test]
        public void ABridgeRowThatCannotBeWrittenIsLoggedAndTheCopyGoesOn()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), creator = UUID.Random();
            HeldBy(creator, item, asset);
            m_records.FailWrites = true;

            NotecardCopySource source = m_keeper.FindForCopy(UUID.Random(), item, creator, false, () => NotecardBytes((item, asset)), null);

            Assert.That(source.Row, Is.Not.Null);
            Assert.That(m_records.Rows, Is.Empty);
        }

        [Test]
        public void ANotecardEmbeddedInANotecardIsCopiedOutAndItsOwnItemCopiedOutInTurn()
        {
            // Nested: the outer notecard embeds an inner notecard item; the inner notecard's own asset (saved by the same saver) embeds a texture.
            UUID texture = UUID.Random(), textureAsset = UUID.Random();
            UUID inner = UUID.Random(), innerAsset = UUID.Random();
            UUID outerNotecard = UUID.Random();
            HeldBy(m_saver, texture, textureAsset);
            InventoryItemBase innerItem = new InventoryItemBase(inner, m_saver)
            {
                AssetID = innerAsset, AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, BasePermissions = All3, CurrentPermissions = All3, NextPermissions = All3, CreatorId = m_saver.ToString(),
            };
            m_records.Held.Add(innerItem);
            m_keeper.RecordSave(m_saver, innerAsset, NotecardBytes((texture, textureAsset)), UUID.Zero);
            string outer = Encoding.UTF8.GetString(NotecardBytes((inner, innerAsset))).Replace("type\ttexture\n\t\tinv_type\ttexture", "type\tnotecard\n\t\tinv_type\tnotecard");
            m_keeper.RecordSave(m_saver, outerNotecard, Encoding.UTF8.GetBytes(outer), UUID.Zero);

            NotecardCopySource copiedInner = m_keeper.FindForCopy(outerNotecard, inner, UUID.Random(), false, () => null, null);
            Assert.That(copiedInner.Row.AssetType, Is.EqualTo((int)AssetType.Notecard));
            NotecardCopySource copiedTexture = m_keeper.FindForCopy(copiedInner.Row.AssetId, texture, UUID.Random(), false, () => null, null);

            Assert.That(copiedTexture.Row.AssetId, Is.EqualTo(textureAsset), "one level per request: the inner notecard's record is keyed by its own asset");
            Assert.That(m_keeper.FindForCopy(outerNotecard, texture, UUID.Random(), false, () => null, null).Refusal, Is.EqualTo(NotecardCopyRefusal.NotAvailable), "a cycle or a deeper item is not followed");
        }
    }

    /// <summary>The item a copy makes (<see cref="Scene.NewItemFromNotecardRow"/>): the give rule, the saver's own masks, and every copy a new item.</summary>
    [TestFixture]
    public class NotecardCopyItemTests
    {
        private const uint M = (uint)PermissionMask.Modify;
        private const uint C = (uint)PermissionMask.Copy;
        private const uint T = (uint)PermissionMask.Transfer;
        private const uint V = (uint)PermissionMask.Move;
        private const uint Export = (uint)PermissionMask.Export;

        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9163, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static NotecardEmbeddedRow Row(UUID saver, uint baseMask, uint current, uint next)
        {
            return new NotecardEmbeddedRow
            {
                ItemId = UUID.Random(), AssetId = UUID.Random(), AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, Flags = 5, Name = "the stored name",
                Description = "the stored description", CreatorId = UUID.Random().ToString(), SaverId = saver, BaseMask = baseMask, CurrentMask = current, NextMask = next,
            };
        }

        [Test]
        public void ACopyBySomeoneElseIsCutByTheNextOwnerMaskWithNoExportEveryoneOrGroup()
        {
            NotecardEmbeddedRow row = Row(UUID.Random(), M | C | T | V | Export, M | C | T | V | Export, C | T | V);
            UUID recipient = UUID.Random();

            InventoryItemBase copy = m_scene.NewItemFromNotecardRow(recipient, row, UUID.Zero);

            Assert.That(copy.Owner, Is.EqualTo(recipient));
            Assert.That(copy.BasePermissions, Is.EqualTo(C | T | V));
            Assert.That(copy.CurrentPermissions, Is.EqualTo(C | T | V));
            Assert.That(copy.NextPermissions, Is.EqualTo(C | T | V));
            Assert.That((copy.EveryOnePermissions, copy.GroupPermissions, copy.GroupID), Is.EqualTo((0u, 0u, UUID.Zero)));
            Assert.That(copy.CreatorId, Is.EqualTo(row.CreatorId), "the stored item's creator");
            Assert.That((copy.Name, copy.Description, copy.AssetID, copy.AssetType, copy.InvType, copy.Flags), Is.EqualTo((row.Name, row.Description, row.AssetId, row.AssetType, row.InvType, row.Flags)));
        }

        [Test]
        public void TheSaverKeepsTheirOwnMasks()
        {
            UUID saver = UUID.Random();
            NotecardEmbeddedRow row = Row(saver, M | C | T | V, M | C | T | V, M | C | T);

            InventoryItemBase copy = m_scene.NewItemFromNotecardRow(saver, row, UUID.Zero);

            Assert.That((copy.BasePermissions, copy.CurrentPermissions, copy.NextPermissions), Is.EqualTo((M | C | T | V, M | C | T | V, M | C | T)));
            Assert.That(copy.EveryOnePermissions, Is.EqualTo(0u));
        }

        [Test]
        public void TwoCopiesOfTheSameItemMakeTwoItems()
        {
            NotecardEmbeddedRow row = Row(UUID.Random(), M | C | T | V, M | C | T | V, M | C | T | V);
            UUID agent = UUID.Random();

            InventoryItemBase one = m_scene.NewItemFromNotecardRow(agent, row, UUID.Zero);
            InventoryItemBase two = m_scene.NewItemFromNotecardRow(agent, row, UUID.Zero);

            Assert.That(one.ID, Is.Not.EqualTo(two.ID));
            Assert.That(one.AssetID, Is.EqualTo(two.AssetID));
        }

        [Test]
        public void TheFolderIsTheOneGiven()
        {
            UUID folder = UUID.Random();

            Assert.That(m_scene.NewItemFromNotecardRow(UUID.Random(), Row(UUID.Random(), M | C | T, M | C | T, M | C | T), folder).Folder, Is.EqualTo(folder));
        }

        [Test]
        public void ASceneTouchedBeforeTheRecordWasRegisteredHealsOnTheNextUse()
        {
            int asked = 0;
            MemoryNotecardRecords later = new MemoryNotecardRecords();
            m_scene.NotecardRecords = null;
            m_scene.NotecardRecordsSource = () => ++asked < 3 ? new NotecardRecordKeeper(null, null) : new NotecardRecordKeeper(later, null);

            Assert.That(m_scene.NotecardRecords.HasRecord, Is.False, "the plugin has not registered yet: fails closed");
            Assert.That(m_scene.RecordNotecardMadeByTheServer(null, UUID.Random(), UUID.Random()), Is.False);
            Assert.That(m_scene.NotecardRecords.HasRecord, Is.True, "asked again, and the registered record is used");
            Assert.That(m_scene.RecordNotecardMadeByTheServer(null, UUID.Random(), UUID.Random()), Is.True);
            int askedAfterHealing = asked;
            Assert.That(m_scene.NotecardRecords.HasRecord, Is.True);
            Assert.That(asked, Is.EqualTo(askedAfterHealing), "a keeper that has a record is kept");
        }
    }
}
