using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The reads of an avatar's health (handoff brief 123 item B6 stage 1, ADR scripting/0010 points 3, 4 and 14): <c>llGetHealth</c> and <c>OBJECT_HEALTH</c> answer the health of a root avatar, and
    /// <c>OBJECT_DAMAGE</c> and <c>OBJECT_DAMAGE_TYPE</c> answer 0 for an avatar. An avatar the script may not see (ADR 0049 point 8) is answered as a key that is not in the region: the rows of
    /// <c>ScriptPrivacyReadsTests</c> hold that for both reads, and this class holds what the reads say for an avatar that is seen.
    /// </summary>
    [TestFixture]
    public class LslDamageAvatarReadsTests : ScriptPrivacyFixture
    {
        private PrivacyWorld.Avatar m_av;
        private SceneObjectPart m_host;

        [SetUp]
        public void SetUpAvatarAndHost()
        {
            m_av = Resident(Outside2, "Ina", "Open");
            m_host = Object(Outside, Owner, "Reader");
        }

        [Test]
        public void AnAvatarAnswersItsHealthAFullOneAt100()
        {
            Assert.That(Ask(m_host, "(string)llGetHealth(\"" + m_av.Id + "\")"), Is.EqualTo("100.000000"));
            Assert.That(Ask(m_host, "(string)llList2Float(llGetObjectDetails(\"" + m_av.Id + "\", [OBJECT_HEALTH]), 0)"), Is.EqualTo("100.000000"));
        }

        [Test]
        public void AnAvatarAnswersTheHealthItHasNow()
        {
            m_av.Presence.Scene.DamageClock = () => 5_000_000;   // a fixed clock: the health regenerates by the time that passes, and the test reads it twice
            m_av.Presence.Health = 42.5f;

            Assert.That(Ask(m_host, "(string)llGetHealth(\"" + m_av.Id + "\")"), Is.EqualTo("42.500000"));
            Assert.That(Ask(m_host, "(string)llList2Float(llGetObjectDetails(\"" + m_av.Id + "\", [OBJECT_HEALTH]), 0)"), Is.EqualTo("42.500000"));
        }

        [Test]
        public void AnAvatarHasNoDamageOrDamageTypeOfItsOwn()
        {
            Assert.That(Ask(m_host, "(string)llList2Float(llGetObjectDetails(\"" + m_av.Id + "\", [OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]), 0) + \", \" + (string)llList2Integer(llGetObjectDetails(\"" + m_av.Id + "\", [OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]), 1)"), Is.EqualTo("0.000000, 0"), "0.0 and 0");
        }

        [Test]
        public void AKeyThatIsNotThereAnswersZeroAndAnEmptyList()
        {
            string nobody = UUID.Random().ToString();

            Assert.That(Ask(m_host, "(string)llGetHealth(\"" + nobody + "\")"), Is.EqualTo("0.000000"));
            Assert.That(Ask(m_host, "llList2CSV(llGetObjectDetails(\"" + nobody + "\", [OBJECT_HEALTH]))"), Is.EqualTo(""));
        }

        [Test]
        public void AnObjectAnswersItsPrimHealthAndAnAttachmentTheOneOfItsPrim()
        {
            SceneObjectPart target = Object(Outside2 + new Vector3(5f, 0f, 0f), Owner, "Target");
            target.Health = 250f;
            SceneObjectGroup hat = Land.Wear(m_av, "Hat");
            hat.RootPart.Health = 9f;

            Assert.That(Ask(m_host, "(string)llGetHealth(\"" + target.UUID + "\")"), Is.EqualTo("250.000000"));
            Assert.That(Ask(m_host, "(string)llGetHealth(\"" + hat.RootPart.UUID + "\")"), Is.EqualTo("9.000000"), "an attachment is a prim with its own health, not its wearer's");
        }
    }
}
