using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.CoreModules.Scripting.WorldComm;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// The combat log (handoff brief 123 item B6 stage 5, ADR scripting/0010 points 11 and 14): the region says each settled damage event and each death on <c>COMBAT_CHANNEL</c> as a JSON array, with
    /// <c>COMBAT_LOG_ID</c> as the speaker's key; at most 1023 bytes a message, at most four a second, a death at once; nobody else may speak with that key; a region may restrict scripts from the channel; a listen
    /// that may not see an avatar named by an event does not get that event; and no JSON is built while nothing listens. The listens are real (<see cref="WorldCommModule"/>), the scripts are played by the test.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CombatLogTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;
        private WorldCommModule m_comm;
        private uint m_nextLocalId = 92000;

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
            m_comm = new WorldCommModule();
            m_comm.Initialize(m_world.Scene, new ConfigSource());
            m_comm.SetWorkArrivedDelegate(() => { });
            m_world.Module.SendHomeSeam = who => { };
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private SceneObjectPart Prim(string name, Vector3 position, UUID? owner = null, UUID? key = null)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), position, Quaternion.Identity, Vector3.Zero, false) { Name = name, LocalId = m_nextLocalId++, OwnerID = owner ?? UUID.Random() };
            if (key.HasValue)
                part.UUID = key.Value;
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        /// <summary>A script's llListen on the combat channel from a prim: any speaker (the filter is the log's key by default).</summary>
        private UUID Listen(SceneObjectPart host, UUID? id = null, int channel = DamageRules.CombatChannel)
        {
            UUID item = UUID.Random();
            m_comm.Listen(host.LocalId, item, host.UUID, channel, string.Empty, id ?? DamageRules.CombatLogId, string.Empty);
            return item;
        }

        /// <summary>What the listens heard since the last call, in order.</summary>
        private List<IWorldCommListenerInfo> Heard()
        {
            List<IWorldCommListenerInfo> heard = new List<IWorldCommListenerInfo>();
            while (m_comm.HasMessages())
                heard.Add(m_comm.GetNextMessage());
            return heard;
        }

        private static List<JsonElement> Events(IEnumerable<IWorldCommListenerInfo> heard)
        {
            List<JsonElement> events = new List<JsonElement>();
            foreach (IWorldCommListenerInfo info in heard)
            {
                using JsonDocument document = JsonDocument.Parse(info.GetMessage());
                Assert.That(document.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array), "a message is a JSON array");
                foreach (JsonElement item in document.RootElement.EnumerateArray())
                    events.Add(item.Clone());
            }
            return events;
        }

        private SceneObjectPart Source(string name = "Sword", float x = 60f)
        {
            return Prim(name, new Vector3(x, 60f, 30f));
        }

        private DamageEvent Event(UUID target, float amount, SceneObjectPart source, int type = 0, bool targetIsObject = false)
        {
            return new DamageEvent
            {
                Target = target, TargetIsObject = targetIsObject, Amount = amount, OriginalAmount = amount, Type = type, Source = DamageSource.Script,
                SourcePart = source?.UUID ?? UUID.Zero, SourceOwner = source?.OwnerID ?? UUID.Zero, SourceInfo = DamageSourceInfo.FromPart(source),
            };
        }

        private void Hit(UUID target, float amount, SceneObjectPart source, int type = 0)
        {
            m_world.Module.Post(Event(target, amount, source, type));
            m_world.Tick();
        }

        // ---- what a line is

        [Test]
        public void ASettledEventIsADamageObjectWithExactlyTheDocumentedFields()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart listener = Prim("Meter", new Vector3(100f, 100f, 30f));
            Listen(listener);
            SceneObjectPart sword = Source();

            Hit(avatar.Id, 12.5f, sword, type: 8);

            List<IWorldCommListenerInfo> heard = Heard();
            Assert.That(heard, Has.Count.EqualTo(1), "one message");
            Assert.That(heard[0].GetChannel(), Is.EqualTo(DamageRules.CombatChannel));
            Assert.That(heard[0].GetID(), Is.EqualTo(DamageRules.CombatLogId), "the speaker's key is COMBAT_LOG_ID");
            Assert.That(heard[0].GetName(), Is.Empty, "and its name is empty");
            JsonElement line = Events(heard).Single();
            Assert.That(line.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "code", "damage", "initial", "type", "source", "target", "owner", "rezzer", "modifications" }));
            Assert.That(line.GetProperty("code").GetString(), Is.EqualTo("DAMAGE"));
            Assert.That(line.GetProperty("damage").GetDouble(), Is.EqualTo(12.5));
            Assert.That(line.GetProperty("initial").GetDouble(), Is.EqualTo(12.5));
            Assert.That(line.GetProperty("type").GetInt32(), Is.EqualTo(8));
            Assert.That(line.GetProperty("source").GetString(), Is.EqualTo(sword.UUID.ToString()));
            Assert.That(line.GetProperty("target").GetString(), Is.EqualTo(avatar.Id.ToString()));
            Assert.That(line.GetProperty("owner").GetString(), Is.EqualTo(sword.OwnerID.ToString()));
            Assert.That(line.GetProperty("rezzer").GetString(), Is.EqualTo(UUID.Zero.ToString()), "the key of the object that rezzed the source, or the null key");
            Assert.That(line.GetProperty("modifications").GetArrayLength(), Is.EqualTo(0));
            Assert.That(avatar.Presence.Health, Is.EqualTo(87.5f), "the damage was applied as it was before");
        }

        [Test]
        public void EachScriptsAdjustmentIsAModificationWithItsTaskTheNewDamageAndTheScriptsName()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup first = m_world.World.Wear(avatar, "Shield");
            first.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectGroup second = m_world.World.Wear(avatar, "Ring", 2);
            second.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source();

            m_world.Module.Post(Event(avatar.Id, 40f, sword));
            m_world.Tick();
            Assert.That(m_engine.OnDamage, Has.Count.EqualTo(2));
            DamagePost post = m_engine.OnDamage[0].Post;
            Assert.That(post.Batch.Adjust(0, 30f, first.RootPart.UUID, "Shield script"), Is.True);
            Assert.That(post.Batch.Adjust(0, 20f, second.RootPart.UUID, "Ring script"), Is.True);
            Assert.That(post.Batch.Adjust(0, 10f, first.RootPart.UUID, "Shield script"), Is.True, "the same script again");
            foreach ((uint _, DamagePost p) in m_engine.Posts.ToList())
                p.Ended();
            m_world.Advance(10);
            m_world.Tick();

            JsonElement line = Events(Heard()).Single();
            Assert.That(line.GetProperty("damage").GetDouble(), Is.EqualTo(10.0), "what was applied");
            Assert.That(line.GetProperty("initial").GetDouble(), Is.EqualTo(40.0), "what the source asked");
            JsonElement[] modifications = line.GetProperty("modifications").EnumerateArray().ToArray();
            Assert.That(modifications.Select(m => m.GetProperty("task_id").GetString()), Is.EqualTo(new[] { first.RootPart.UUID.ToString(), second.RootPart.UUID.ToString() }), "one for each prim, in the order they first changed it");
            Assert.That(modifications[0].EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "task_id", "events" }));
            JsonElement[] firstEvents = modifications[0].GetProperty("events").EnumerateArray().ToArray();
            Assert.That(firstEvents.Select(e => e.GetProperty("new_damage").GetDouble()), Is.EqualTo(new[] { 30.0, 10.0 }));
            Assert.That(firstEvents.Select(e => e.GetProperty("script").GetString()), Is.All.EqualTo("Shield script"));
            Assert.That(firstEvents[0].EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "new_damage", "script" }));
            Assert.That(modifications[1].GetProperty("events").EnumerateArray().Single().GetProperty("script").GetString(), Is.EqualTo("Ring script"));
        }

        [Test]
        public void ADeathIsADeathObjectWithBothPositionsAndIsSaidAtOnceAfterTheDamageLine()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar(40f, 50f, PrivacyWorld.Ground + 2f);
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source("Sword", 70f);
            Hit(avatar.Id, 10f, sword);
            Heard();

            m_world.Advance(5);   // well inside the quarter second that holds back an ordinary line
            Hit(avatar.Id, 95f, sword, type: 5);

            List<JsonElement> events = Events(Heard());
            Assert.That(events.Select(e => e.GetProperty("code").GetString()), Is.EqualTo(new[] { "DAMAGE", "DEATH" }), "the damage first, then the death, in this frame");
            JsonElement death = events[1];
            Assert.That(death.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "code", "type", "source", "source_pos", "target", "target_pos", "owner", "rezzer" }));
            Assert.That(death.GetProperty("type").GetInt32(), Is.EqualTo(5), "the type of the damage that killed");
            Assert.That(death.GetProperty("source").GetString(), Is.EqualTo(sword.UUID.ToString()));
            Assert.That(death.GetProperty("target").GetString(), Is.EqualTo(avatar.Id.ToString()));
            Assert.That(death.GetProperty("owner").GetString(), Is.EqualTo(sword.OwnerID.ToString()));
            double[] source = death.GetProperty("source_pos").EnumerateArray().Select(n => n.GetDouble()).ToArray();
            double[] target = death.GetProperty("target_pos").EnumerateArray().Select(n => n.GetDouble()).ToArray();
            Assert.That(source, Is.EqualTo(new[] { 70.0, 60.0, 30.0 }).Within(0.05), "where the source was");
            Assert.That(target[0], Is.EqualTo(40.0).Within(0.05));
            Assert.That(target[1], Is.EqualTo(50.0).Within(0.05), "where the avatar died");
        }

        [Test]
        public void AnObjectTargetGetsADamageLineAndNeverADeath()
        {
            SceneObjectPart target = Prim("Target", new Vector3(80f, 80f, 30f));
            target.Health = 5f;
            target.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source();

            m_world.Module.Post(Event(target.UUID, 500f, sword, targetIsObject: true));
            m_world.Tick();
            foreach ((uint _, DamagePost p) in m_engine.Posts.ToList())
                p.Ended();
            m_world.Advance(10);
            m_world.Tick();

            List<JsonElement> events = Events(Heard());
            Assert.That(events.Select(e => e.GetProperty("code").GetString()), Is.EqualTo(new[] { "DAMAGE" }), "damage to an object is logged, and an object has no death");
            Assert.That(events[0].GetProperty("target").GetString(), Is.EqualTo(target.UUID.ToString()));
            Assert.That(events[0].GetProperty("damage").GetDouble(), Is.EqualTo(500.0));
        }

        // ---- size and rate

        [Test]
        public void ABatchOfMoreThanAThousandAndTwentyThreeBytesIsSplitIntoValidArraysAndNothingIsLost()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source();

            for (int i = 1; i <= 12; i++)
                m_world.Module.Post(Event(avatar.Id, i / 4f, sword));
            m_world.Tick();

            List<IWorldCommListenerInfo> heard = Heard();
            Assert.That(heard.Count, Is.GreaterThan(1), "twelve lines of this size do not fit one message");
            foreach (IWorldCommListenerInfo message in heard)
            {
                Assert.That(Encoding.UTF8.GetByteCount(message.GetMessage()), Is.LessThanOrEqualTo(1023), "at most 1023 bytes a message");
                using JsonDocument document = JsonDocument.Parse(message.GetMessage());
                Assert.That(document.RootElement.GetArrayLength(), Is.GreaterThan(0));
            }
            Assert.That(Events(heard).Select(e => e.GetProperty("initial").GetDouble()), Is.EqualTo(Enumerable.Range(1, 12).Select(i => i / 4.0)), "every line, in order");
        }

        [Test]
        public void AnEventWithManyAdjustmentsIsTrimmedToFitOneMessage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup shield = m_world.World.Wear(avatar, "Shield");
            shield.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));

            m_world.Module.Post(Event(avatar.Id, 40f, Source()));
            m_world.Tick();
            string longName = new string('S', 200);
            for (int i = 0; i < 40; i++)
                m_engine.OnDamage[0].Post.Batch.Adjust(0, 30f - i / 10f, shield.RootPart.UUID, longName);
            m_engine.OnDamage[0].Post.Ended();
            m_world.Advance(10);
            m_world.Tick();

            List<IWorldCommListenerInfo> heard = Heard();
            Assert.That(heard, Has.Count.EqualTo(1));
            Assert.That(Encoding.UTF8.GetByteCount(heard[0].GetMessage()), Is.LessThanOrEqualTo(1023));
            Assert.That(Events(heard).Single().GetProperty("damage").GetDouble(), Is.EqualTo(26.1).Within(0.001), "the line says what was applied, whatever of the changes it had room for");
        }

        [Test]
        public void TheLogIsSaidAtMostFourTimesASecondAndEveryLineIsSaidInTheEnd()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source();

            List<long> times = new List<long>();
            int lines = 0;
            for (int i = 0; i < 50; i++)   // one small event every 20 ms for a second
            {
                Hit(avatar.Id, 0.5f, sword);
                List<IWorldCommListenerInfo> heard = Heard();
                if (heard.Count > 0)
                    times.Add(m_world.Now);   // a frame's lines that do not fit one message are several messages said together: one time of saying
                lines += Events(heard).Count;
                m_world.Advance(20);
            }

            Assert.That(times.Count, Is.InRange(2, 4), "the region says its log four times a second at most: " + string.Join(", ", times));
            m_world.Advance(300);
            m_world.Tick();
            lines += Events(Heard()).Count;
            Assert.That(lines, Is.EqualTo(50), "what is held back for the batch is said at the next due time");
        }

        [Test]
        public void MoreLinesWaitingThanTheLogHoldsAreDroppedAndCounted()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            SceneObjectPart sword = Source();
            Hit(avatar.Id, 1f, sword);   // the first line is said at once
            Heard();
            m_world.Module.CombatLogCapacity = 3;

            for (int i = 0; i < 5; i++)
                Hit(avatar.Id, 1f, sword);   // inside the quarter second: held

            m_world.Advance(300);
            m_world.Tick();
            Assert.That(Events(Heard()), Has.Count.EqualTo(3), "the three the log holds");
            Assert.That(m_world.Scene.StatsReporter.Measurements.DroppedTotal(DamageDropReason.LogFull), Is.EqualTo(2));
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f - 6f).Within(0.1f), "the damage itself is not dropped (and a little of it has regenerated)");

            List<System.Diagnostics.Metrics.Measurement<long>> measurements = new List<System.Diagnostics.Metrics.Measurement<long>>();
            m_world.Scene.StatsReporter.Measurements.AddDamageDroppedMeasurements(measurements);
            System.Diagnostics.Metrics.Measurement<long> counted = measurements.Single(m => m.Tags.ToArray().Any(t => t.Key == "halcyon.damage.drop.reason" && (string)t.Value == "log_full"));
            Assert.That(counted.Value, Is.EqualTo(2), "halcyon.region.damage.dropped, reason log_full");
        }

        // ---- who may speak, who hears

        [Test]
        public void AListenFilteredOnTheLogsKeyHearsOnlyTheRegionsLines()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            Listen(meter);
            SceneObjectPart speaker = Prim("Chatter", new Vector3(90f, 90f, 30f));

            m_comm.DeliverMessage(ChatTypeEnum.Region, DamageRules.CombatChannel, speaker.Name, speaker.UUID, "[{\"code\":\"DAMAGE\"}]", UUID.Zero);
            Assert.That(Heard(), Is.Empty, "an ordinary object on the channel is not the log");

            Hit(avatar.Id, 5f, Source());
            List<IWorldCommListenerInfo> heard = Heard();
            Assert.That(heard, Has.Count.EqualTo(1));
            Assert.That(heard[0].GetID(), Is.EqualTo(DamageRules.CombatLogId));
        }

        [Test]
        public void ChatOnTheChannelFromAnObjectWhoseKeyIsTheLogsKeyIsDropped()
        {
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            m_comm.Listen(meter.LocalId, UUID.Random(), meter.UUID, DamageRules.CombatChannel, string.Empty, UUID.Zero, string.Empty);   // any speaker
            SceneObjectPart forger = Prim("Forger", new Vector3(90f, 90f, 30f), key: DamageRules.CombatLogId);
            SceneObjectPart honest = Prim("Honest", new Vector3(91f, 90f, 30f));

            m_comm.DeliverMessage(ChatTypeEnum.Region, DamageRules.CombatChannel, forger.Name, forger.UUID, "[{\"code\":\"DEATH\",\"target\":\"x\"}]", UUID.Zero);
            m_comm.DeliverMessage(ChatTypeEnum.Say, DamageRules.CombatChannel, forger.Name, forger.UUID, "forged", UUID.Zero);
            Assert.That(Heard(), Is.Empty, "an object loaded from an archive with that key cannot forge the log");

            m_comm.DeliverMessage(ChatTypeEnum.Region, DamageRules.CombatChannel, honest.Name, honest.UUID, "hello", UUID.Zero);
            Assert.That(Heard().Select(h => h.GetMessage()), Is.EqualTo(new[] { "hello" }), "any other speaker is heard");
        }

        [Test]
        public void TheLogsKeyIsReservedOnTheCombatChannelOnly()
        {
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            m_comm.Listen(meter.LocalId, UUID.Random(), meter.UUID, 77, string.Empty, UUID.Zero, string.Empty);
            SceneObjectPart owner = Prim("Owner of the key", new Vector3(90f, 90f, 30f), key: DamageRules.CombatLogId);

            m_comm.DeliverMessage(ChatTypeEnum.Region, 77, owner.Name, owner.UUID, "on another channel", UUID.Zero);

            Assert.That(Heard().Select(h => h.GetMessage()), Is.EqualTo(new[] { "on another channel" }));
        }

        [Test]
        public void WithRestrictCombatLogAScriptsChatOnTheChannelIsDroppedAndWithItOffItIsHeard()
        {
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            m_comm.Listen(meter.LocalId, UUID.Random(), meter.UUID, DamageRules.CombatChannel, string.Empty, UUID.Zero, string.Empty);
            SceneObjectPart speaker = Prim("Chatter", new Vector3(90f, 90f, 30f));
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Settings(s => s.RestrictCombatLog = true);
            m_comm.DeliverMessage(ChatTypeEnum.Region, DamageRules.CombatChannel, speaker.Name, speaker.UUID, "restricted", UUID.Zero);
            m_comm.DeliverMessage(ChatTypeEnum.Say, DamageRules.CombatChannel, speaker.Name, speaker.UUID, "restricted", UUID.Zero);
            Assert.That(Heard(), Is.Empty, "a script's chat on the channel is dropped silently");

            Hit(avatar.Id, 5f, Source());
            Assert.That(Events(Heard()), Has.Count.EqualTo(1), "the region's own lines are not restricted");
            m_comm.Listen(meter.LocalId, UUID.Random(), meter.UUID, 77, string.Empty, UUID.Zero, string.Empty);
            m_comm.DeliverMessage(ChatTypeEnum.Region, 77, speaker.Name, speaker.UUID, "other channel is free", UUID.Zero);
            Assert.That(Heard().Select(h => h.GetMessage()), Is.EqualTo(new[] { "other channel is free" }));

            m_world.Settings(s => s.RestrictCombatLog = false);
            m_comm.DeliverMessage(ChatTypeEnum.Region, DamageRules.CombatChannel, speaker.Name, speaker.UUID, "heard", UUID.Zero);
            Assert.That(Heard().Select(h => h.GetMessage()), Is.EqualTo(new[] { "heard" }));
        }

        [Test]
        public void AListenForANameDoesNotHearTheLogWhoseNameIsEmpty()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            m_comm.Listen(meter.LocalId, UUID.Random(), meter.UUID, DamageRules.CombatChannel, "Somebody", DamageRules.CombatLogId, string.Empty);

            Hit(avatar.Id, 5f, Source());

            Assert.That(Heard(), Is.Empty, "the log's name is empty: a listen for a name does not hear it");
        }

        // ---- ADR 0049: a listener hears only what it may see

        [Test]
        public void AListenThatMayNotSeeTheTargetDoesNotGetTheEventAndOneInTheSameZoneDoes()
        {
            m_world.World.MakeParcel(0, 0, 64, 256, seeAvs: false);   // a closed strip: its avatars are hidden from the rest
            PrivacyWorld.Avatar inside = m_world.Avatar(10f, 128f, PrivacyWorld.Ground + 1f);
            PrivacyWorld.Avatar outside = m_world.Avatar(150f, 128f, PrivacyWorld.Ground + 1f);
            SceneObjectPart listenerOutside = Prim("Outside", new Vector3(150f, 100f, PrivacyWorld.Ground + 1f));
            SceneObjectPart listenerInside = Prim("Inside", new Vector3(20f, 100f, PrivacyWorld.Ground + 1f));
            SceneObjectPart listenerAbove = Prim("Above", new Vector3(20f, 110f, PrivacyWorld.Line + 20f));
            Listen(listenerOutside);
            Listen(listenerInside);
            Listen(listenerAbove);
            SceneObjectPart sword = Source();

            Hit(inside.Id, 5f, sword);

            Assert.That(Heard().Select(h => h.GetHostID()), Is.EqualTo(new[] { listenerInside.UUID }), "only the listen in the avatar's own zone: not the open land's, and not the one above the closed parcel's line");

            m_world.Advance(300);
            Hit(outside.Id, 5f, sword);
            Assert.That(Heard().Select(h => h.GetHostID()), Is.EquivalentTo(new[] { listenerOutside.UUID, listenerAbove.UUID }), "an avatar in the open zone is the open zone's, wherever its listens are in it, and not the closed parcel's");
        }

        [Test]
        public void TheOwnerOfAListenSeesItsOwnAvatarWhateverTheZone()
        {
            m_world.World.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar inside = m_world.Avatar(10f, 128f, PrivacyWorld.Ground + 1f);
            SceneObjectPart meter = Prim("Own meter", new Vector3(150f, 100f, PrivacyWorld.Ground + 1f), owner: inside.Id);
            Listen(meter);

            Hit(inside.Id, 5f, Source());

            Assert.That(Heard().Select(h => h.GetHostID()), Is.EqualTo(new[] { meter.UUID }), "an owner is never hidden from its own objects");
        }

        [Test]
        public void AnEventWhoseSourceIsTheAttachmentOfAnAvatarTheListenMayNotSeeIsNotDeliveredToIt()
        {
            m_world.World.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar hidden = m_world.Avatar(10f, 128f, PrivacyWorld.Ground + 1f);
            PrivacyWorld.Avatar victim = m_world.Avatar(150f, 128f, PrivacyWorld.Ground + 1f);
            SceneObjectGroup bow = m_world.World.Wear(hidden, "Bow");
            SceneObjectPart listenerOutside = Prim("Outside", new Vector3(160f, 100f, PrivacyWorld.Ground + 1f));
            Listen(listenerOutside);

            m_world.Module.Post(Event(victim.Id, 5f, bow.RootPart));
            m_world.Tick();

            Assert.That(Heard(), Is.Empty, "the line names the wearer, whom this listen may not see");
        }

        [Test]
        public void AnEventIsStillSentToTheListensThatMaySeeEveryoneItNamesWhenAnotherListenMayNot()
        {
            m_world.World.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar inside = m_world.Avatar(10f, 128f, PrivacyWorld.Ground + 1f);
            PrivacyWorld.Avatar outside = m_world.Avatar(150f, 128f, PrivacyWorld.Ground + 1f);
            SceneObjectPart listenerOutside = Prim("Outside", new Vector3(150f, 100f, PrivacyWorld.Ground + 1f));
            Listen(listenerOutside);
            SceneObjectPart sword = Source();

            m_world.Module.Post(Event(inside.Id, 5f, sword));
            m_world.Module.Post(Event(outside.Id, 7f, sword));
            m_world.Tick();

            List<JsonElement> events = Events(Heard());
            Assert.That(events.Select(e => e.GetProperty("target").GetString()), Is.EqualTo(new[] { outside.Id.ToString() }), "the line of the hidden avatar is left out of the message, the other stays");
        }

        // ---- nothing listens

        [Test]
        public void NoJsonIsBuiltWhileNothingListensAndItIsBuiltOnceSomethingDoesAndNoMoreOnceItIsGone()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart sword = Source();
            for (int i = 0; i < 5; i++)
            {
                Hit(avatar.Id, 1f, sword);
                m_world.Advance(300);
            }
            Assert.That(m_world.Module.LogBuilds, Is.EqualTo(0), "nobody listens");

            UUID item = Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            Hit(avatar.Id, 1f, sword);
            int built = m_world.Module.LogBuilds;
            Assert.That(built, Is.GreaterThan(0), "somebody listens");
            Assert.That(Heard(), Is.Not.Empty);

            m_comm.DeleteListener(item);
            m_world.Advance(300);
            Hit(avatar.Id, 1f, sword);
            Assert.That(m_world.Module.LogBuilds, Is.EqualTo(built), "and nobody does again");
            Assert.That(Heard(), Is.Empty);
        }

        [Test]
        public void AListenOnAnotherChannelOrForAnotherSpeakerIsNotAReasonToBuildTheLog()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart meter = Prim("Meter", new Vector3(100f, 100f, 30f));
            Listen(meter, channel: 5);
            Listen(meter, id: UUID.Random());

            Hit(avatar.Id, 1f, Source());

            Assert.That(m_world.Module.LogBuilds, Is.EqualTo(0));
            Assert.That(Heard(), Is.Empty);
        }

        [Test]
        public void ADeathIsLoggedBeforeTheDeathActionRunsSoABotThatIsRemovedIsStillNamed()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Listen(Prim("Meter", new Vector3(100f, 100f, 30f)));
            bool presentWhenSent = false;
            m_world.Module.SendHomeSeam = who => presentWhenSent = Heard().Any(h => h.GetMessage().Contains("DEATH"));

            Hit(avatar.Id, 150f, Source());

            Assert.That(presentWhenSent, Is.True, "the log's line is said before the action");
        }
    }
}
