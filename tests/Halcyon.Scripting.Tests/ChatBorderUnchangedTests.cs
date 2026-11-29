using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Handoff brief 110, part 1: the two things the owner's Second Life check of 2026-11-29 found Halcyon already does as Second Life does, and part 2 must not change. A sensor does not see an avatar in the
    /// neighbouring region (Second Life: measured, not detected), and <c>llRegionSay</c> on channel 0 is refused with an error on the debug channel (Second Life: measured, refused).
    /// </summary>
    [TestFixture]
    public class ChatBorderUnchangedTests : LslGapFixture
    {
        private Scene _neighbour;

        [TearDown]
        public void TearDownNeighbour()
        {
            if (_neighbour != null)
                SceneHelper.TearDownScene(_neighbour);
        }

        private ScenePresence AvatarIn(Scene scene, Vector3 position)
        {
            UUID id = UUID.Random();
            ScenePresence presence = new ScenePresence(scene, 256f, new MockClientAPI { AgentId = id, Scene = scene }) { UUID = id, LocalId = (uint)(scene.RegionInfo.RegionLocX * 10 + 1), IsChildAgent = false, Name = "Some One" };
            presence.AbsolutePosition = position;
            scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private SceneObjectPart Sensor(Vector3 position)
        {
            SceneObjectPart host = Host();
            host.GroupPosition = position;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            return host;
        }

        private string[] EventsPosted()
        {
            return Engine.PostedScriptEvents.Select(e => e.Event.EventName).ToArray();
        }

        [Test]
        public void ASensorSeesAnAvatarOfItsOwnRegion()
        {
            // the control of the next test: 20 m away in the same region, the sensor fires
            SceneObjectPart host = Sensor(new Vector3(240f, 128f, 30f));
            AvatarIn(World, new Vector3(250f, 128f, 30f));

            Run(host, "default { state_entry() { llSensor(\"\", NULL_KEY, AGENT, 96.0, PI); } }");

            Assert.That(EventsPosted(), Is.EqualTo(new[] { "sensor" }));
        }

        [Test]
        public void ASensorDoesNotSeeAnAvatarInTheNeighbouringRegionEvenWhenItIsInRange()
        {
            _neighbour = SceneHelper.CreateFullScene(0, 1001, 1000);
            SceneObjectPart host = Sensor(new Vector3(250f, 128f, 30f));
            AvatarIn(_neighbour, new Vector3(5f, 128f, 30f));   // 11 m away, across the border

            Run(host, "default { state_entry() { llSensor(\"\", NULL_KEY, AGENT, 96.0, PI); } }");

            Assert.That(EventsPosted(), Is.EqualTo(new[] { "no_sensor" }));
        }

        [Test]
        public void ARegionSayOnChannelZeroIsRefusedWithTheRuntimeError()
        {
            Run(Host(), "default { state_entry() { llRegionSay(0, \"nope\"); } }");

            Assert.That(Say.Debug, Is.EqualTo(new[] { "LSL Runtime Error: Cannot use llRegionSay() on channel 0" }));
        }

        [Test]
        public void ARegionSayOnAnotherChannelIsNotAnError()
        {
            Run(Host(), "default { state_entry() { llRegionSay(5, \"fine\"); } }");

            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
