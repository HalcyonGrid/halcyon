using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.Api;
using Halcyon.Scripting.Shared.Api.Plugins;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a sensor detects of an avatar on a closed parcel (ADR 0049 point 8, stage 6): <c>llSensor</c> and <c>llSensorRepeat</c> (for an avatar by type, by name, by user name and by key) detect an avatar only
    /// in the zone of the script's object, read at each sweep, and answer <c>no_sensor</c> when nothing else is there; <c>botSensor</c> is the bot looking, with the bot's zone. A sensor event's data is what the
    /// sweep found, so what <c>llDetected*</c> answers in it is as the sensor.
    /// </summary>
    [TestFixture]
    public class ScriptPrivacySensorTests : ScriptPrivacyFixture
    {
        private PrivacyWorld.Avatar m_av;
        private SceneObjectPart m_host;

        [SetUp]
        public void SetUpAvatarAndSensor()
        {
            m_av = Resident(Outside2, "Ina", "Inside");
            m_host = Object(Outside, Owner, "Sensor");
            Engine.PostedScriptEvents.Clear();
        }

        private SensorRepeat Plugin()
        {
            LSLSystemAPI api = ApiFor(m_host);
            AsyncCommandManager commands = (AsyncCommandManager)typeof(LSLSystemAPI).GetField("AsyncCommands", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(api);
            return commands.SensorRepeatPlugin;
        }

        /// <summary>The keys the script was told of by one <c>llSensor</c> (none: <c>no_sensor</c>).</summary>
        private (string Event, UUID[] Keys) Sense(string call, SceneObjectPart host = null)
        {
            Engine.PostedScriptEvents.Clear();
            Run(host ?? m_host, "default { state_entry() { " + call + " } }");
            var events = SensorEvents();
            Assert.That(events, Has.Count.EqualTo(1), "one sweep, one event");
            return (events[0].Name, events[0].Keys);
        }

        private const string AllAgents = "llSensor(\"\", NULL_KEY, AGENT, 96.0, PI);";

        private void Place(Vector3 script, Vector3 avatar)
        {
            MoveObject(m_host, script);
            Land.MoveTo(m_av, avatar);
        }

        [Test]
        public void ASensorDetectsAnAvatarInItsOwnZoneAndNoOneInAnother()
        {
            Place(Outside, Outside2);
            Assert.That(Sense(AllAgents).Keys, Is.EqualTo(new[] { m_av.Id }), "both on open land");

            Place(Outside, Inside);
            Assert.That(Sense(AllAgents), Is.EqualTo(("no_sensor", new UUID[0])), "a script outside a closed parcel does not sense the avatar on it: no_sensor when nothing else is");

            Place(Inside, Outside2);
            Assert.That(Sense(AllAgents), Is.EqualTo(("no_sensor", new UUID[0])), "a script on a closed parcel does not sense an avatar outside it");

            Place(Inside, new Vector3(40f, 100f, 30f));
            Assert.That(Sense(AllAgents).Keys, Is.EqualTo(new[] { m_av.Id }), "both on the closed parcel");

            Place(Outside, InsideAbove);
            Assert.That(Sense(AllAgents).Keys, Is.EqualTo(new[] { m_av.Id }), "above the line an avatar on a closed parcel is open");
        }

        [Test]
        public void ASensorByKeyByNameAndByUserNameFindsNoHiddenAvatar()
        {
            Place(Outside, Inside);

            Assert.That(Sense("llSensor(\"\", \"" + m_av.Id + "\", AGENT, 96.0, PI);").Event, Is.EqualTo("no_sensor"), "by key");
            Assert.That(Sense("llSensor(\"Ina Inside\", NULL_KEY, AGENT, 96.0, PI);").Event, Is.EqualTo("no_sensor"), "by legacy name");
            Assert.That(Sense("llSensor(\"ina.inside\", NULL_KEY, AGENT_BY_USERNAME, 96.0, PI);").Event, Is.EqualTo("no_sensor"), "by user name");

            Place(Outside, Outside2);
            Assert.That(Sense("llSensor(\"\", \"" + m_av.Id + "\", AGENT, 96.0, PI);").Keys, Is.EqualTo(new[] { m_av.Id }), "the setup: by key");
            Assert.That(Sense("llSensor(\"Ina Inside\", NULL_KEY, AGENT, 96.0, PI);").Keys, Is.EqualTo(new[] { m_av.Id }), "the setup: by name");
            Assert.That(Sense("llSensor(\"ina.inside\", NULL_KEY, AGENT_BY_USERNAME, 96.0, PI);").Keys, Is.EqualTo(new[] { m_av.Id }), "the setup: by user name");
        }

        [Test]
        public void ASensorDetectsTheOthersOfItsZoneAndOnlyThem()
        {
            PrivacyWorld.Avatar onTheParcel = Resident(Inside, "Una", "Parcel");
            PrivacyWorld.Avatar open = Resident(new Vector3(120f, 140f, 30f), "Olga", "Open");
            Place(Outside, Outside2);

            Assert.That(Sense(AllAgents).Keys.OrderBy(k => k).ToArray(), Is.EqualTo(new[] { m_av.Id, open.Id }.OrderBy(k => k).ToArray()));

            MoveObject(m_host, Inside);
            Assert.That(Sense(AllAgents).Keys, Is.EqualTo(new[] { onTheParcel.Id }));
        }

        [Test]
        public void ASensorRepeatSweepsReadTheZoneAtEachSweepAndSeeAWalkAcrossTheLine()
        {
            Place(Outside, Outside2);
            SensorRepeat plugin = Plugin();
            Run(m_host, "default { state_entry() { llSensorRepeat(\"\", NULL_KEY, AGENT, 96.0, PI, 0.001); } }");
            Engine.PostedScriptEvents.Clear();

            // The repeater is also swept by the script engine's own command thread (AsyncCommandManager's loop, process-wide), so a sweep may run between the test's own calls, and one that began before a move may
            // land after it. Each phase therefore sweeps until a sweep reports what the zones now are: what is proved is that the repeater reads the zones at each sweep, with no new llSensorRepeat.
            void SweepUntil(string expected)
            {
                int before = SensorEvents().Count;
                string last = null;
                for (int attempt = 0; attempt < 400; attempt++)
                {
                    Thread.Sleep(5);
                    plugin.CheckSenseRepeaterEvents();
                    var events = SensorEvents();
                    if (events.Count > before)
                    {
                        last = events[events.Count - 1].Name + ":" + events[events.Count - 1].Keys.Length;
                        if (last == expected)
                            break;
                    }
                }
                Assert.That(last, Is.EqualTo(expected), "each sweep reads the zones as they are");
            }

            SweepUntil("sensor:1");
            Land.MoveTo(m_av, Inside);          // the avatar walks onto the parcel between two sweeps
            SweepUntil("no_sensor:0");
            Land.MoveTo(m_av, Outside2);        // and off it
            SweepUntil("sensor:1");

            plugin.UnSetSenseRepeaterEvents(m_host.LocalId, Engine.PostedScriptEvents.Count > 0 ? Engine.PostedScriptEvents[0].ItemId : UUID.Zero);
        }

        [Test]
        public void AnAttachmentsSensorSeesWhatItsWearerSeesAsTheWearerWalksOntoTheParcel()
        {
            PrivacyWorld.Avatar wearer = Resident(Outside, "Fred", "Friend");
            SceneObjectGroup radar = Land.Wear(wearer, "Radar");
            radar.RootPart.OwnerID = wearer.Id;
            Land.MoveTo(m_av, Inside);
            Land.MoveTo(wearer, Outside);

            Assert.That(Sense(AllAgents, radar.RootPart).Event, Is.EqualTo("no_sensor"), "a radar worn on open land does not sense the avatar on the closed parcel (nor its own wearer)");

            Land.MoveTo(wearer, new Vector3(40f, 100f, 30f));
            Assert.That(Sense(AllAgents, radar.RootPart).Keys, Is.EqualTo(new[] { m_av.Id }), "worn on the parcel it senses what the wearer sees");
        }

        [Test]
        public void AnOwnersObjectSensesItsOwnerOnAClosedParcelAndNoOneElseThere()
        {
            PrivacyWorld.Avatar owner = Resident(Inside, "Olga", "Owner");
            Land.MoveTo(m_av, new Vector3(40f, 100f, 30f));
            SceneObjectPart pet = Object(Outside, owner.Id, "Pet");

            Assert.That(Sense(AllAgents, pet).Keys, Is.EqualTo(new[] { owner.Id }), "the owner is never hidden from their own objects; another avatar on the parcel is");
        }

        [Test]
        public void AVehiclesSensorSeesItsRiderWhoseSeatHasCrossedIntoAClosedParcel()
        {
            SceneObjectPart vehicle = Object(Outside, Owner, "Vehicle");
            Land.MoveTo(m_av, Inside);
            SitOn(m_av.Presence, vehicle);

            Assert.That(Sense(AllAgents, vehicle).Keys, Is.EqualTo(new[] { m_av.Id }), "the sitter relationship");
            Assert.That(Sense(AllAgents, m_host).Event, Is.EqualTo("no_sensor"), "and another object outside the parcel does not sense the rider");
        }

        [Test]
        public void ABotsSensorIsTheBotLookingWithTheBotsZone()
        {
            PrivacyWorld.Avatar bot = Resident(Outside, "Bo", "Bot");
            bot.Presence.IsBot = true;
            Land.MoveTo(m_av, Inside);
            SensorRepeat plugin = Plugin();

            Engine.PostedScriptEvents.Clear();
            plugin.SenseOnce(m_host.LocalId, UUID.Random(), "", UUID.Zero, 1, 96.0, Math.PI, bot.Presence);   // a bot on open land looks for agents
            Assert.That(SensorEvents().Single().Keys.Contains(m_av.Id), Is.False, "a bot on open land does not sense an avatar on a closed parcel");

            Land.MoveTo(bot, new Vector3(40f, 100f, 30f));
            Engine.PostedScriptEvents.Clear();
            plugin.SenseOnce(m_host.LocalId, UUID.Random(), "", UUID.Zero, 1, 96.0, Math.PI, bot.Presence);
            Assert.That(SensorEvents().Single().Keys, Does.Contain(m_av.Id), "a bot on the parcel does");
        }
    }
}
