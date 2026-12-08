using System;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// ADR 0049 point 6 and ADR 0047 point 3, the one optional field a minor adds to <c>AgentPosition</c>: <c>parcel_privacy</c>, a map read by key. A 10.0.x region ignores a key it does not know, so it reads a 10.1
    /// update as it always did; a 10.1 region reading an update without the key treats the viewer as open with every avatar sound allowed.
    /// </summary>
    [TestFixture]
    public class AgentPositionPrivacyTests
    {
        /// <summary>The reader of 10.0.x, copied from <c>AgentPosition.Unpack</c> at <c>v10.0.1</c> (the keys it knows, each tested with <c>ContainsKey</c>): the unchanged reader a 10.1 update has to pass through.</summary>
        private sealed class TenZeroReader
        {
            public UUID AgentID;
            public ulong RegionHandle;
            public uint CircuitCode;
            public UUID SessionID;
            public float Far;
            public Vector3 Position, Velocity, Center, Size, AtAxis;
            public bool ChangedGrid;
            public byte[] Throttles;

            public void Unpack(OSDMap args)
            {
                if (args.ContainsKey("region_handle"))
                    UInt64.TryParse(args["region_handle"].AsString(), out RegionHandle);
                if (args.ContainsKey("circuit_code"))
                    UInt32.TryParse((string)args["circuit_code"].AsString(), out CircuitCode);
                if (args.ContainsKey("agent_uuid"))
                    AgentID = args["agent_uuid"].AsUUID();
                if (args.ContainsKey("session_uuid"))
                    SessionID = args["session_uuid"].AsUUID();
                if (args.ContainsKey("position"))
                    Vector3.TryParse(args["position"].AsString(), out Position);
                if (args.ContainsKey("velocity"))
                    Vector3.TryParse(args["velocity"].AsString(), out Velocity);
                if (args.ContainsKey("center"))
                    Vector3.TryParse(args["center"].AsString(), out Center);
                if (args.ContainsKey("size"))
                    Vector3.TryParse(args["size"].AsString(), out Size);
                if (args.ContainsKey("at_axis"))
                    Vector3.TryParse(args["at_axis"].AsString(), out AtAxis);
                if (args.ContainsKey("left_axis"))
                    Vector3.TryParse(args["left_axis"].AsString(), out AtAxis);
                if (args.ContainsKey("up_axis"))
                    Vector3.TryParse(args["up_axis"].AsString(), out AtAxis);
                if (args.ContainsKey("changed_grid"))
                    ChangedGrid = args["changed_grid"].AsBoolean();
                if (args.ContainsKey("far"))
                    Far = (float)(args["far"].AsReal());
                if (args.ContainsKey("throttles"))
                    Throttles = args["throttles"].AsBinary();
            }
        }

        private static AgentPosition Update(ParcelPrivacyReport report)
        {
            return new AgentPosition
            {
                AgentID = UUID.Random(), RegionHandle = Utils.UIntsToLong(256000, 256256), CircuitCode = 7001, SessionID = UUID.Random(),
                Position = new Vector3(250.5f, 128f, 40.25f), Velocity = new Vector3(1f, 2f, 3f), Center = new Vector3(5f, 6f, 7f), Size = new Vector3(0f, 0f, 1.9f),
                AtAxis = new Vector3(1f, 0f, 0f), Far = 96f, Throttles = new byte[] { 1, 2, 3, 4 }, ChangedGrid = true,
                ParcelPrivacy = report,
            };
        }

        private static OSDMap ThroughJson(OSDMap map)
        {
            return (OSDMap)OSDParser.DeserializeJson(OSDParser.SerializeJsonString(map));   // what the REST client sends and the endpoint reads
        }

        [Test]
        public void WithoutAReportThereIsNoMember()
        {
            OSDMap map = Update(null).Pack();

            Assert.That(map.ContainsKey("parcel_privacy"), Is.False, "the open record is no field: the update is the bytes 10.0.x sends");
        }

        [Test]
        public void TheMapHoldsTheZoneTheParcelTheOptionsAndTheGroupUnderTheNamesOfTheRecord()
        {
            ParcelPrivacyReport report = new ParcelPrivacyReport { Zone = UUID.Random(), Parcel = UUID.Random(), AnyAVSounds = false, GroupAVSounds = true, Group = UUID.Random() };

            OSDMap map = (OSDMap)Update(report).Pack()["parcel_privacy"];

            Assert.That(map["zone"].AsUUID(), Is.EqualTo(report.Zone));
            Assert.That(map["parcel"].AsUUID(), Is.EqualTo(report.Parcel));
            Assert.That(map["any_av_sounds"].AsString(), Is.EqualTo("0"));
            Assert.That(map["group_av_sounds"].AsString(), Is.EqualTo("1"));
            Assert.That(map["group"].AsUUID(), Is.EqualTo(report.Group));
            Assert.That(map["any_av_sounds"].Type, Is.EqualTo(OSDType.String), "text: the JSON writer of the REST client leaves a false boolean or a zero out of a map, which would read as allowed");
            Assert.That(map["zone"].Type, Is.EqualTo(OSDType.UUID));
        }

        [Test]
        public void AnIdThatIsZeroIsAbsentFromTheMap()
        {
            ParcelPrivacyReport report = new ParcelPrivacyReport { Zone = UUID.Zero, Parcel = UUID.Random(), AnyAVSounds = false, GroupAVSounds = false, Group = UUID.Zero };

            OSDMap map = (OSDMap)Update(report).Pack()["parcel_privacy"];

            Assert.That(map.ContainsKey("zone"), Is.False, "absent is the open zone");
            Assert.That(map.ContainsKey("group"), Is.False);
            Assert.That(map.ContainsKey("parcel"), Is.True);
        }

        [Test]
        public void TheReportSurvivesTheWire()
        {
            ParcelPrivacyReport report = new ParcelPrivacyReport { Zone = UUID.Random(), Parcel = UUID.Random(), AnyAVSounds = false, GroupAVSounds = true, Group = UUID.Random() };

            AgentPosition read = new AgentPosition();
            read.Unpack(ThroughJson(Update(report).Pack()));

            Assert.That(read.ParcelPrivacy, Is.Not.Null);
            Assert.That(read.ParcelPrivacy.Zone, Is.EqualTo(report.Zone));
            Assert.That(read.ParcelPrivacy.Parcel, Is.EqualTo(report.Parcel));
            Assert.That(read.ParcelPrivacy.AnyAVSounds, Is.False);
            Assert.That(read.ParcelPrivacy.GroupAVSounds, Is.True);
            Assert.That(read.ParcelPrivacy.Group, Is.EqualTo(report.Group));
        }

        [Test]
        public void AnUpdateWithoutTheFieldReadsAsNoReportWhichIsOpenWithEveryAvatarSoundAllowed()
        {
            AgentPosition read = new AgentPosition();
            read.Unpack(ThroughJson(Update(null).Pack()));

            Assert.That(read.ParcelPrivacy, Is.Null, "an update of 10.0.x, or one from an open parcel");
        }

        [Test]
        public void AMapThatNamesNoOptionAllowsEveryAvatarSound()
        {
            OSDMap args = Update(null).Pack();
            args["parcel_privacy"] = new OSDMap { ["zone"] = OSD.FromUUID(UUID.Random()) };

            AgentPosition read = new AgentPosition();
            read.Unpack(args);

            Assert.That(read.ParcelPrivacy.AnyAVSounds, Is.True);
            Assert.That(read.ParcelPrivacy.GroupAVSounds, Is.True);
        }

        [TestCase("string")]
        [TestCase("array")]
        [TestCase("integer")]
        [TestCase("unknown")]
        public void AFieldOfTheWrongFormIsIgnoredAndNeverAParseFailure(string form)
        {
            OSDMap args = Update(null).Pack();
            args["parcel_privacy"] = form switch
            {
                "string" => OSD.FromString("closed"),
                "array" => new OSDArray { OSD.FromString("closed") },
                "integer" => OSD.FromInteger(7),
                _ => new OSD(),
            };

            AgentPosition read = new AgentPosition();
            Assert.DoesNotThrow(() => read.Unpack(args));
            Assert.That(read.ParcelPrivacy, Is.Null, "read as no report");
            Assert.That(read.Far, Is.EqualTo(96f), "the rest of the update is read as ever");
        }

        [Test]
        public void ARegionOfTenZeroXReadsAnUpdateWithTheFieldExactlyAsItReadsOneWithout()
        {
            AgentPosition with = Update(new ParcelPrivacyReport { Zone = UUID.Random(), Parcel = UUID.Random(), AnyAVSounds = false, GroupAVSounds = false, Group = UUID.Random() });
            OSDMap wire = ThroughJson(with.Pack());
            OSDMap without = ThroughJson(wire);
            without.Remove("parcel_privacy");

            TenZeroReader a = new TenZeroReader(), b = new TenZeroReader();
            Assert.DoesNotThrow(() => a.Unpack(wire), "skipped, not a parse failure: the reader tests each key it knows and has no loop over the others");
            b.Unpack(without);

            Assert.That(a.AgentID, Is.EqualTo(b.AgentID));
            Assert.That(a.RegionHandle, Is.EqualTo(b.RegionHandle));
            Assert.That(a.CircuitCode, Is.EqualTo(b.CircuitCode));
            Assert.That(a.SessionID, Is.EqualTo(b.SessionID));
            Assert.That(a.Position, Is.EqualTo(b.Position));
            Assert.That(a.Velocity, Is.EqualTo(b.Velocity));
            Assert.That(a.Center, Is.EqualTo(b.Center));
            Assert.That(a.Size, Is.EqualTo(b.Size));
            Assert.That(a.AtAxis, Is.EqualTo(b.AtAxis));
            Assert.That(a.Far, Is.EqualTo(b.Far));
            Assert.That(a.ChangedGrid, Is.EqualTo(b.ChangedGrid));
            Assert.That(a.Throttles, Is.EqualTo(b.Throttles));
            Assert.That(a.Position, Is.EqualTo(with.Position), "and what it read is what was sent");
        }

        [Test]
        public void AnUpdateOfTenZeroXIsReadByThisRegionAsItIs()
        {
            // what 10.0.x sends is this region's Pack without the field (the golden of the open update is that: Halcyon.WireGoldens.Tests, interregion/agent-position-open.json)
            AgentPosition sent = Update(null);
            AgentPosition read = new AgentPosition();
            read.Unpack(ThroughJson(sent.Pack()));

            Assert.That(read.AgentID, Is.EqualTo(sent.AgentID));
            Assert.That(read.Position, Is.EqualTo(sent.Position));
            Assert.That(read.Far, Is.EqualTo(sent.Far));
            Assert.That(read.ParcelPrivacy, Is.Null);
        }
    }
}
