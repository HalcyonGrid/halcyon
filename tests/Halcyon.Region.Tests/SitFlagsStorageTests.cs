using System.IO;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using System.Linq;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Data.MySQL;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using ObjectXml = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The sit flags of a prim are kept in four new bits of its existing server flags (ADR scripting/0008 point 8), and nothing else: no column, no table, no Thoosa member, no XML element. They ride in the
    /// whole number that every store writes (the region database's <c>prims.ServerFlags</c> is tested in <c>SitFlagsStoreTests</c> of the integration tests), and a region of 10.0.x, which defines only the
    /// two sit target bits, keeps the others (ADR 0047 points 3 and 4).
    /// </summary>
    [TestFixture]
    public class SitFlagsStorageTests
    {
        private const int AllowUnsit = 0x2, ScriptedOnly = 0x4, NoCollide = 0x10, NoDamage = 0x20, SitTarget = 0x1;
        private const uint TheFourBits = 0x200 | 0x400 | 0x1000 | 0x2000;

        private static SceneObjectPart Part(string name = "seat")
        {
            return new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = name };
        }

        // ---- the bits

        [Test]
        public void TheFourBitsAreSecondLifesFlagsShiftedLeftByEight()
        {
            Assert.That((uint)ServerPrimFlags.SitDenyUnsit, Is.EqualTo(0x200u), "the inverse of SIT_FLAG_ALLOW_UNSIT (0x2)");
            Assert.That((uint)ServerPrimFlags.SitScriptedOnly, Is.EqualTo(0x400u), "SIT_FLAG_SCRIPTED_ONLY (0x4)");
            Assert.That((uint)ServerPrimFlags.SitNoCollide, Is.EqualTo(0x1000u), "SIT_FLAG_NO_COLLIDE (0x10)");
            Assert.That((uint)ServerPrimFlags.SitNoDamage, Is.EqualTo(0x2000u), "SIT_FLAG_NO_DAMAGE (0x20)");
            Assert.That((uint)ServerPrimFlags.SitTargetActive, Is.EqualTo(1u), "the two sit target bits stay where they are");
            Assert.That((uint)ServerPrimFlags.SitTargetStateSaved, Is.EqualTo(2u));
        }

        [Test]
        public void ANewPrimAndAnExistingOneAllowStandingAndSetNothingElse()
        {
            SceneObjectPart part = Part();

            Assert.That(part.SitFlags, Is.EqualTo(AllowUnsit), "the clear bit of every prim means allowed (question 1)");
            Assert.That(part.ServerFlags & TheFourBits, Is.Zero, "no bit is set: an existing prim needs no back-fill");
        }

        [Test]
        public void SettingTheFlagsStoresEachOneInItsBitAndAllowUnsitInverted()
        {
            SceneObjectPart part = Part();

            part.SetSitFlags(ScriptedOnly | NoCollide | NoDamage);   // ALLOW_UNSIT is off

            Assert.That(part.ServerFlags & TheFourBits, Is.EqualTo(TheFourBits));
            Assert.That(part.SitFlags, Is.EqualTo(ScriptedOnly | NoCollide | NoDamage));

            part.SetSitFlags(AllowUnsit | NoDamage);

            Assert.That(part.ServerFlags & TheFourBits, Is.EqualTo(0x2000u), "only the no-damage bit; unsit is allowed again");
            Assert.That(part.SitFlags, Is.EqualTo(AllowUnsit | NoDamage));
        }

        [Test]
        public void ForgivingInputTheSitTargetBitAndEveryUndefinedBitAreIgnoredAndNeverStored()
        {
            SceneObjectPart part = Part();
            uint before = part.ServerFlags;

            part.SetSitFlags(SitTarget | AllowUnsit | 0x8 | 0x40 | 0x80 | 0x100 | int.MinValue | 0x7FFFFF00);

            Assert.That(part.SitFlags, Is.EqualTo(AllowUnsit), "a later Second Life flag then starts clear on every prim");
            Assert.That(part.ServerFlags, Is.EqualTo(before), "nothing was stored");
            part.SetSitFlags(-1);
            Assert.That(part.SitFlags, Is.EqualTo(AllowUnsit | ScriptedOnly | NoCollide | NoDamage));
            Assert.That(part.ServerFlags & ~(TheFourBits | 3u), Is.Zero, "and no other bit of the server flags was touched");
        }

        [Test]
        public void SettingTheFlagsKeepsTheTwoSitTargetBitsAndTheSitTargetKeepsTheFlags()
        {
            SceneObjectPart part = Part();
            part.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            part.ServerFlags |= (uint)ServerPrimFlags.SitTargetStateSaved;

            part.SetSitFlags(ScriptedOnly);
            Assert.That(part.SitTargetActive, Is.True);
            Assert.That(part.ServerFlags & 3u, Is.EqualTo(3u));

            part.RemoveSitTarget();
            Assert.That(part.SitFlags, Is.EqualTo(ScriptedOnly), "removing a sit target leaves the flags as they are (point 2)");
            part.SetSitTarget(true, Vector3.Zero, Quaternion.Identity, false);
            Assert.That(part.SitFlags, Is.EqualTo(ScriptedOnly), "and they take effect again when it gets one");
        }

        [Test]
        public void ARegionOf10x0ReadsTheSitTargetFromTheTwoBitsItKnowsWhateverTheOthersHold()
        {
            // 10.0.x's PrepSitTargetFromStorage reads bits 0 and 1 only (ADR 0008, Context)
            SceneObjectPart none = Part();
            none.ServerFlags = TheFourBits | (uint)ServerPrimFlags.SitTargetStateSaved;
            Assert.That(none.PrepSitTargetFromStorage(Vector3.Zero, Quaternion.Identity), Is.False, "the new bits are no sit target");

            SceneObjectPart active = Part();
            active.ServerFlags = TheFourBits | 3u;
            Assert.That(active.PrepSitTargetFromStorage(Vector3.Zero, Quaternion.Identity), Is.True);
            Assert.That(active.ServerFlags & TheFourBits, Is.EqualTo(TheFourBits), "and a read keeps them");
        }

        // ---- the stores

        private static void AssertAllFour(SceneObjectPart part, string where)
        {
            Assert.That(part.ServerFlags & TheFourBits, Is.EqualTo(TheFourBits), where);
            Assert.That(part.SitFlags, Is.EqualTo(ScriptedOnly | NoCollide | NoDamage), where);
            Assert.That(part.ServerFlags & 3u, Is.EqualTo(3u), where + ": the sit target bits");
        }

        /// <summary>A flagged prim that is the root of its own object (the part serializers and <c>Copy</c> read the object the prim is in).</summary>
        private static SceneObjectPart FlaggedInAnObject()
        {
            return new SceneObjectGroup(Flagged()).RootPart;
        }

        private static SceneObjectPart Flagged()
        {
            SceneObjectPart part = Part();
            part.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            part.ServerFlags |= (uint)ServerPrimFlags.SitTargetStateSaved;
            part.SetSitFlags(ScriptedOnly | NoCollide | NoDamage);
            return part;
        }

        [Test]
        public void TheDatabaseColumnHoldsTheFourBitsAndNotTheSitTargetBits()
        {
            SceneObjectPart part = Flagged();
            Assert.That(part.ServerFlags & 3u, Is.EqualTo(3u), "the setup");

            Assert.That(part.ServerFlagsForTheDatabase, Is.EqualTo(TheFourBits));
            Assert.That(MySQLDataStore.PrimInsertPrefix, Does.Contain("KeyframeAnimation, ServerFlags, LinksetData"), "the writer names the column");
            Assert.That(MySQLDataStore.PrimUpsertSuffix, Does.Contain("ServerFlags=VALUES(ServerFlags), LinksetData"), "and updates it");
            Assert.That(MySQLDataStore.PrimValuesBlock(2).ToString(), Does.Contain("?ServerFlags2, ?LinksetData2"));
        }

        [Test]
        public void TheDatabaseColumnKeepsABitALaterMinorDefinesAndLeavesOutTheTwoSitTargetBitsOnly()
        {
            SceneObjectPart part = Flagged();
            part.ServerFlags |= 0x4000u | 0x8000_0000u;   // bits a later 10.x minor may define: read from the row, they are written back

            Assert.That(part.ServerFlagsForTheDatabase, Is.EqualTo(TheFourBits | 0x4000u | 0x8000_0000u), "a bit this build does not know is kept (a 10.2 region's flag survives a 10.1 region's save)");
            Assert.That(part.ServerFlagsForTheDatabase & ((uint)ServerPrimFlags.SitTargetActive | (uint)ServerPrimFlags.SitTargetStateSaved), Is.EqualTo(0u),
                "the sit target bits stay out: a 10.0.x region would read them and revive a target that was removed");
        }

        [Test]
        public void AllFourBitsGoThroughThoosa()
        {
            SceneObjectPart part = FlaggedInAnObject();
            SerializationEngine engine = new SerializationEngine();

            byte[] bytes = engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None);
            SceneObjectPart back = engine.SceneObjectSerializer.DeserializePartFromBytes(bytes);

            AssertAllFour(back, "Thoosa part snapshot");
        }

        [Test]
        public void AllFourBitsGoThroughAGroupInThoosaAsACrossingSendsIt()
        {
            SceneObjectPart root = Flagged();
            SceneObjectGroup group = new SceneObjectGroup(root);
            SceneObjectPart child = Flagged();
            group.AddPart(child);
            child.SetSitFlags(AllowUnsit | NoDamage);
            SerializationEngine engine = new SerializationEngine();

            SceneObjectGroup back = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None));

            AssertAllFour(back.RootPart, "the root");
            Assert.That(back.GetParts().First(p => p.UUID == child.UUID).SitFlags, Is.EqualTo(AllowUnsit | NoDamage), "a child keeps its own");
        }

        [Test]
        public void AllFourBitsGoThroughTheObjectXmlAsANumberAndComeBack()
        {
            SceneObjectGroup group = new SceneObjectGroup(Flagged());

            string xml = ObjectXml.ToOriginalXmlFormat(group, false);

            Match element = Regex.Match(xml, "<ServerFlags>(\\d+)</ServerFlags>");
            Assert.That(element.Success, Is.True, "the part's ServerFlags element, a number, as before");
            Assert.That(uint.Parse(element.Groups[1].Value) & TheFourBits, Is.EqualTo(TheFourBits));
            AssertAllFour(ObjectXml.FromOriginalXmlFormat(xml).RootPart, "the original XML");
            AssertAllFour(ObjectXml.FromXml2Format(ObjectXml.ToXml2Format(group, false)).RootPart, "the XML2 form (an archive, a take)");
        }

        [Test]
        public void ACopyOfAPartCopiesTheFlags()
        {
            Scene scene = SceneHelper.CreateFullScene(19172, 1000, 1000);
            try
            {
                SceneObjectPart part = FlaggedInAnObject();
                scene.AddNewSceneObject(part.ParentGroup, false);

                SceneObjectPart copy = part.Copy(7u, UUID.Random(), UUID.Zero, 1, true, false);

                AssertAllFour(copy, "Copy");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        /// <summary>
        /// What a 10.0.x region does with a part snapshot: its enum has the two sit target bits only, and protobuf-net passes an undefined number through unchanged (the reader checks of ADR 0047 point 3). The replica
        /// holds member 64 as 10.0.x defines it; it reads the bytes of a 10.1.0 region and writes what it read.
        /// </summary>
        [Test]
        public void ARegionOf10x0ThatReadsAndWritesAThoosaSnapshotKeepsTheNewBits()
        {
            SceneObjectPart part = FlaggedInAnObject();
            SerializationEngine engine = new SerializationEngine();
            byte[] fromNew = engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None);

            // the 10.0.x contract has member 64 and nothing else: protobuf-net skips the members it does not know
            OldServerFlagsSnapshot old = OldServerFlagsSnapshot.ReadFrom(fromNew);
            Assert.That((uint)old.ServerFlags & TheFourBits, Is.EqualTo(TheFourBits), "the old enum reads an undefined value without an exception");

            byte[] rewritten = OldServerFlagsSnapshot.Write(old);
            using MemoryStream stream = new MemoryStream(rewritten);
            OldServerFlagsSnapshot again = ProtoBuf.Serializer.Deserialize<OldServerFlagsSnapshot>(stream);
            Assert.That((uint)again.ServerFlags, Is.EqualTo((uint)old.ServerFlags), "and writes it again unchanged");
        }

        [Test]
        public void ARegionOf10x0ReadsTheNewBitsFromTheNumberOfTheXmlElement()
        {
            // the element is a uint property: XmlSerializer reads any number, where an enum name it did not know would have thrown
            SceneObjectGroup group = new SceneObjectGroup(Flagged());
            string xml = ObjectXml.ToOriginalXmlFormat(group, false);

            Assert.That(xml, Does.Not.Contain("SitDenyUnsit").And.Not.Contain("SitScriptedOnly").And.Not.Contain("SitNoCollide").And.Not.Contain("SitNoDamage"), "no name of the new bits is written");
        }

        // ---- the three rez flags that act on collisions (ADR scripting/0010 point 17, brief 123 item B6 stage 4): the next three bits of the same number

        private const uint TheThreeRezBits = 0x10000 | 0x20000 | 0x40000;

        /// <summary>A root prim with the three rez flags set, in an object of its own, and a sit flag with them so that nothing of the sit flags is lost.</summary>
        private static SceneObjectPart RezFlaggedInAnObject()
        {
            SceneObjectPart part = FlaggedInAnObject();
            part.DieOnCollide = true;
            part.NoCollideOwner = true;
            part.NoCollideFamily = true;
            return part;
        }

        private static void AssertRezBits(SceneObjectPart part, string where)
        {
            Assert.That(part.ServerFlags & TheThreeRezBits, Is.EqualTo(TheThreeRezBits), where);
            Assert.That((part.DieOnCollide, part.NoCollideOwner, part.NoCollideFamily), Is.EqualTo((true, true, true)), where + ": the three properties");
            Assert.That(part.ServerFlags & TheFourBits, Is.EqualTo(TheFourBits), where + ": the sit flags beside them");
        }

        [Test]
        public void TheThreeRezBitsAreTheNextOnesAndEachPropertyOwnsItsBit()
        {
            Assert.That((uint)ServerPrimFlags.DieOnCollide, Is.EqualTo(0x10000u));
            Assert.That((uint)ServerPrimFlags.NoCollideOwner, Is.EqualTo(0x20000u));
            Assert.That((uint)ServerPrimFlags.NoCollideFamily, Is.EqualTo(0x40000u));

            SceneObjectPart part = Part();
            Assert.That((part.DieOnCollide, part.NoCollideOwner, part.NoCollideFamily), Is.EqualTo((false, false, false)), "a prim of today has none");
            Assert.That(part.ServerFlags & TheThreeRezBits, Is.Zero);

            part.NoCollideOwner = true;
            Assert.That(part.ServerFlags & TheThreeRezBits, Is.EqualTo(0x20000u));
            part.DieOnCollide = true;
            part.NoCollideOwner = false;
            Assert.That(part.ServerFlags & TheThreeRezBits, Is.EqualTo(0x10000u));
            part.SetSitFlags(ScriptedOnly);
            Assert.That(part.ServerFlags & TheThreeRezBits, Is.EqualTo(0x10000u), "setting the sit flags leaves them alone");
        }

        [Test]
        public void TheDatabaseColumnHoldsTheThreeRezBits()
        {
            SceneObjectPart part = RezFlaggedInAnObject();

            Assert.That(part.ServerFlagsForTheDatabase & TheThreeRezBits, Is.EqualTo(TheThreeRezBits), "prims.ServerFlags, the column that was always there (SitFlagsStoreTests reads the row)");
        }

        [Test]
        public void TheThreeRezBitsGoThroughThoosa()
        {
            SceneObjectPart part = RezFlaggedInAnObject();
            SerializationEngine engine = new SerializationEngine();

            SceneObjectPart back = engine.SceneObjectSerializer.DeserializePartFromBytes(engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None));

            AssertRezBits(back, "Thoosa part snapshot");
        }

        [Test]
        public void TheThreeRezBitsGoThroughTheObjectXmlBothWays()
        {
            SceneObjectGroup group = new SceneObjectGroup(RezFlaggedInAnObject());

            AssertRezBits(ObjectXml.FromOriginalXmlFormat(ObjectXml.ToOriginalXmlFormat(group, false)).RootPart, "the original XML");
            AssertRezBits(ObjectXml.FromXml2Format(ObjectXml.ToXml2Format(group, false)).RootPart, "the XML2 form");
        }

        [Test]
        public void ACopyOfAPartCopiesTheThreeRezBits()
        {
            Scene scene = SceneHelper.CreateFullScene(19173, 1000, 1000);
            try
            {
                SceneObjectPart part = RezFlaggedInAnObject();
                scene.AddNewSceneObject(part.ParentGroup, false);

                AssertRezBits(part.Copy(7u, UUID.Random(), UUID.Zero, 1, true, false), "Copy");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void ARegionOf10x0ThatReadsAndWritesAThoosaSnapshotKeepsTheThreeRezBits()
        {
            SerializationEngine engine = new SerializationEngine();
            byte[] fromNew = engine.SceneObjectSerializer.SerializePartToBytes(RezFlaggedInAnObject(), SerializationFlags.None);

            OldServerFlagsSnapshot old = OldServerFlagsSnapshot.ReadFrom(fromNew);

            Assert.That((uint)old.ServerFlags & TheThreeRezBits, Is.EqualTo(TheThreeRezBits), "the old enum reads an undefined value without an exception, and writes it back");
        }

        /// <summary>The 10.0.x contract of the part snapshot's member 64: <c>ServerPrimFlags</c> had two members.</summary>
        [ProtoBuf.ProtoContract]
        internal sealed class OldServerFlagsSnapshot
        {
            [System.Flags]
            public enum OldServerPrimFlags : uint { None = 0, SitTargetActive = 1, SitTargetStateSaved = 2 }

            [ProtoBuf.ProtoMember(64)]
            public OldServerPrimFlags ServerFlags;

            public static OldServerFlagsSnapshot ReadFrom(byte[] engineBytes)
            {
                using MemoryStream stream = new MemoryStream(engineBytes);
                return ProtoBuf.Serializer.Deserialize<OldServerFlagsSnapshot>(stream);
            }

            public static byte[] Write(OldServerFlagsSnapshot value)
            {
                using MemoryStream stream = new MemoryStream();
                ProtoBuf.Serializer.Serialize(stream, value);
                return stream.ToArray();
            }
        }
    }
}
