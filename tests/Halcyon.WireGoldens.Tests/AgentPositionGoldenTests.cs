using System.Text;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The child agent update a root region sends a neighbour (<c>AgentPosition</c>, the JSON of the REST client's <c>PUT /agent/</c>), with and without the <c>parcel_privacy</c> map of ADR 0049 point 6. Under ADR 0047
    /// a 10.0.x region reads these bytes by key: the update without the field is exactly 10.0.x's, byte for byte, and the one with it differs only by the one added member. Golden/interregion/.
    /// </summary>
    [TestFixture]
    public class AgentPositionGoldenTests
    {
        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        private static AgentPosition Update(ParcelPrivacyReport report)
        {
            return new AgentPosition
            {
                AgentID = Ids.Id(1),
                RegionHandle = Utils.UIntsToLong(256000, 256256),
                CircuitCode = 7001,
                SessionID = Ids.Id(2),
                Position = new Vector3(250.5f, 128f, 40.25f),
                Velocity = new Vector3(1.5f, 0f, -0.25f),
                Center = new Vector3(250.5f, 128f, 41f),
                Size = new Vector3(0f, 0f, 1.9f),
                AtAxis = new Vector3(1f, 0f, 0f),
                LeftAxis = new Vector3(0f, 1f, 0f),
                UpAxis = new Vector3(0f, 0f, 1f),
                Far = 128f,
                ChangedGrid = false,
                ParcelPrivacy = report,
            };
        }

        private static string Wire(AgentPosition update)
        {
            OSDMap map = update.Pack();
            map["destination_handle"] = OSD.FromString(Utils.UIntsToLong(256256, 256256).ToString());   // what the REST client adds
            return OSDParser.SerializeJsonString(map) + "\n";   // as RegionClient writes it: a member that is false or zero is left out
        }

        private static string Read(string json)
        {
            AgentPosition read = new AgentPosition();
            read.Unpack((OSDMap)OSDParser.DeserializeJson(json));
            StringBuilder text = new StringBuilder();
            text.Append("agent=").Append(read.AgentID).Append(" position=").Append(read.Position).Append(" far=").Append(read.Far).Append('\n');
            if (read.ParcelPrivacy == null)
            {
                text.Append("parcel_privacy: none (the open zone, every avatar sound allowed)\n");
            }
            else
            {
                ParcelPrivacyReport r = read.ParcelPrivacy;
                text.Append("parcel_privacy: zone=").Append(r.Zone).Append(" parcel=").Append(r.Parcel).Append(" any_av_sounds=").Append(r.AnyAVSounds)
                    .Append(" group_av_sounds=").Append(r.GroupAVSounds).Append(" group=").Append(r.Group).Append('\n');
            }
            return text.ToString();
        }

        [Test]
        public void WithoutTheFieldTheUpdateIsTenZeroXs()
        {
            string wire = Wire(Update(null));
            Assert.That(wire, Does.Not.Contain("parcel_privacy"));
            Golden.CheckText("interregion/agent-position-open.json", wire);
            Golden.CheckText("interregion/agent-position-open.read.txt", Read(wire));
        }

        [Test]
        public void OnAClosedParcelTheFieldCarriesTheZoneTheParcelAndTheSoundOptions()
        {
            string wire = Wire(Update(new ParcelPrivacyReport { Zone = Ids.Id(10), Parcel = Ids.Id(10), AnyAVSounds = false, GroupAVSounds = true, Group = Ids.Id(11) }));
            Golden.CheckText("interregion/agent-position-closed.json", wire);
            Golden.CheckText("interregion/agent-position-closed.read.txt", Read(wire));
        }

        [Test]
        public void OnAnOpenParcelWithRestrictedSoundsTheFieldHasNoZone()
        {
            string wire = Wire(Update(new ParcelPrivacyReport { Zone = UUID.Zero, Parcel = Ids.Id(12), AnyAVSounds = false, GroupAVSounds = false, Group = UUID.Zero }));
            Golden.CheckText("interregion/agent-position-open-sounds.json", wire);
            Golden.CheckText("interregion/agent-position-open-sounds.read.txt", Read(wire));
        }
    }
}
