using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Sound;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The measurements of the senders' check (ADR 0049 point 3), taken once, by hand, with <c>dotnet test --filter ParcelPrivacyMeasurement</c>: what asking the rule costs a message about an avatar, and
    /// what the coarse location tick costs when each viewer is sent a list of its own. The viewers are mock clients that only record what they are sent, so what a real one spends on building and queueing
    /// a packet is not in the figures; the numbers are in <c>docs/crossings.md</c>.
    /// </summary>
    [TestFixture]
    [Explicit("A measurement: prints the cost of the privacy check of the senders")]
    public class ParcelPrivacyMeasurement
    {
        private const int Observers = 64;

        private static double Microseconds(Stopwatch clock, int rounds)
        {
            return clock.Elapsed.TotalMilliseconds * 1000.0 / rounds;
        }

        private static object Call(object target, string method)
        {
            return target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Invoke(target, null);
        }

        [Test]
        public void SixtyFourObserversTerseUpdatesOfOneAvatarAndWhatTheChecksOfThemCost()
        {
            using PrivacyWorld world = new PrivacyWorld();
            PrivacyWorld.Avatar subject = world.AddAvatar(new Vector3(100f, 100f, 30f));
            for (int i = 1; i < Observers; i++)
                world.AddAvatar(new Vector3(100f + i % 8, 100f + i / 8, 30f));
            ScenePresence[] observers = world.Scene.GetScenePresences().ToArray();

            const int rounds = 2000;
            for (int i = 0; i < 200; i++)
                subject.Presence.SendTerseUpdateToAllClients();   // warm up
            Stopwatch whole = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                subject.Presence.SendTerseUpdateToAllClients();
            whole.Stop();

            int allowed = 0;
            for (int i = 0; i < 200; i++)
                foreach (ScenePresence observer in observers)
                    if (ParcelPrivacy.MaySee(observer, subject.Presence)) allowed++;
            Stopwatch check = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                foreach (ScenePresence observer in observers)
                    if (ParcelPrivacy.MaySee(observer, subject.Presence)) allowed++;
            check.Stop();

            Stopwatch refresh = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                subject.Presence.RefreshPrivacy();
            refresh.Stop();

            TestContext.Out.WriteLine(
                "One avatar's terse update to " + observers.Length + " mock viewers: " + Microseconds(whole, rounds).ToString("F1") + " microseconds the whole send (the refresh of the sender's zone, the " + observers.Length +
                " checks and " + observers.Length + " recorded updates); the " + observers.Length + " checks alone: " + Microseconds(check, rounds).ToString("F2") + " microseconds (" +
                (Microseconds(check, rounds) * 1000.0 / observers.Length).ToString("F1") + " ns a check); one refresh of the sender's zone in the steady state: " + (Microseconds(refresh, rounds) * 1000.0).ToString("F0") + " ns.");
            Assert.That(Microseconds(check, rounds), Is.LessThan(Microseconds(whole, rounds)));
        }

        [Test]
        public void AnAvatarWithTenAttachmentsWalksInAndOutOfAClosedParcelBesideSixtyThreeViewers()
        {
            using PrivacyWorld world = new PrivacyWorld();
            world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar walker = world.AddAvatar(new Vector3(100f, 128f, 30f));
            for (int i = 0; i < 10; i++)
                world.Wear(walker, "Attachment " + i, (byte)(i + 1));
            PrivacyWorld.Avatar[] others = new PrivacyWorld.Avatar[Observers - 1];
            for (int i = 0; i < others.Length; i++)
            {
                others[i] = world.AddAvatar(new Vector3(120f + i % 8, 100f + i / 8, 30f));
                others[i].Presence.SceneView.SendPresenceToUs(walker.Presence);
                walker.Presence.SceneView.SendPresenceToUs(others[i].Presence);
            }

            Vector3 inside = new Vector3(60f, 128f, 30f), outside = new Vector3(100f, 128f, 30f);
            for (int i = 0; i < 20; i++)
            {
                world.MoveTo(walker, inside);
                world.MoveTo(walker, outside);
            }

            const int rounds = 200;
            Stopwatch walkIn = new Stopwatch(), walkOut = new Stopwatch();
            for (int i = 0; i < rounds; i++)
            {
                walkIn.Start();
                world.MoveTo(walker, inside);
                walkIn.Stop();
                walkOut.Start();
                world.MoveTo(walker, outside);
                walkOut.Stop();
            }

            Stopwatch quiet = Stopwatch.StartNew();
            for (int i = 0; i < rounds * 10; i++)
                world.MoveTo(walker, outside);   // the same cell: the steady state of a walking avatar
            quiet.Stop();

            TestContext.Out.WriteLine(
                "One avatar with 10 attachments walks in and out of a closed parcel beside " + others.Length + " viewers: " + Microseconds(walkIn, rounds).ToString("F0") + " microseconds in (" + others.Length +
                " kills of 11 avatar and prim ids, and the avatar's viewer losing the " + others.Length + " others), " + Microseconds(walkOut, rounds).ToString("F0") + " microseconds out (" + others.Length +
                " full shows of the avatar with its attachments and as many for the others); a move inside one cell, where nothing changes: " + (Microseconds(quiet, rounds * 10) * 1000.0).ToString("F0") + " ns.");
            Assert.That(Microseconds(walkIn, rounds), Is.LessThan(50000.0));
        }

        private static (double Shared, double PerObserver) CoarseTick(bool halfClosed)
        {
            using PrivacyWorld world = new PrivacyWorld();
            world.MakeParcel(0, 0, 128, 256, seeAvs: false);
            for (int i = 0; i < Observers; i++)
            {
                bool west = halfClosed && i % 2 == 0;
                world.AddAvatar(new Vector3(west ? 20f + i % 16 : 140f + i % 16, 40f + i * 2f, 30f));
            }

            const int rounds = 300;
            for (int i = 0; i < 30; i++)
                Call(world.Scene, "UpdateCoarseLocations");
            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                Call(world.Scene, "UpdateCoarseLocations");
            clock.Stop();
            return (Microseconds(clock, rounds), 0);
        }

        [Test]
        public void TheCoarseLocationTickOfSixtyFourAvatarsHalfOfThemOnAClosedParcel()
        {
            double open = CoarseTick(false).Shared;
            double half = CoarseTick(true).Shared;

            TestContext.Out.WriteLine(
                "The coarse location tick with " + Observers + " avatars: " + open.ToString("F0") + " microseconds with every avatar open (the one shared list), " + half.ToString("F0") +
                " microseconds with half of them on a closed parcel (a list for each viewer: " + Observers + " viewers by " + Observers + " avatars comparisons).");
            Assert.That(half, Is.LessThan(5000.0), "a tick that runs a few times a second");
        }

        /// <summary>Four parcels of 16 listeners each: open, group-only for one group, group-only for another, and open again (a mute would only make the sound cheaper).</summary>
        private static (PrivacyWorld World, SoundModule Module, PrivacyWorld.Avatar Wearer, SceneObjectPart Hat, PrivacyWorld.Avatar[] Listeners, UUID Group1) SoundWorld()
        {
            PrivacyWorld world = new PrivacyWorld();
            SoundModule module = new SoundModule();
            module.Initialize(world.Scene, new ConfigSource());
            UUID group1 = UUID.Random(), group2 = UUID.Random();
            world.MakeParcel(64, 0, 128, 256, anyAvSounds: false, groupAvSounds: true, group: group1);
            world.MakeParcel(128, 0, 192, 256, anyAvSounds: false, groupAvSounds: true, group: group2);
            PrivacyWorld.Avatar wearer = world.AddAvatar(new Vector3(20f, 128f, 30f), "Wearer");
            wearer.Viewer.MemberOfGroups = new HashSet<UUID> { group1 };   // a member of the first group, not the second
            SceneObjectGroup hat = world.Wear(wearer);
            PrivacyWorld.Avatar[] listeners = new PrivacyWorld.Avatar[Observers];
            float[] xs = { 30f, 90f, 150f, 220f };
            for (int i = 0; i < Observers; i++)
            {
                listeners[i] = world.AddAvatar(new Vector3(xs[i % 4] + i / 4 % 4, 40f + i * 3f, 30f));
                listeners[i].Viewer.MemberOfGroups = new HashSet<UUID>();
            }
            return (world, module, wearer, hat.RootPart, listeners, group1);
        }

        [Test]
        public void OneAttachmentSoundToSixtyFourListenersOnFourParcelsWithTheGroupTest()
        {
            var (world, module, wearer, hat, listeners, group1) = SoundWorld();
            using (world)
            {
                UUID sound = UUID.Random();
                SceneObjectPart plain = SceneUtil.RandomSOP("Object", 91000);   // the same sound from an object that is not worn: no rule
                plain.OwnerID = UUID.Random();
                world.Scene.AddNewSceneObject(new SceneObjectGroup(plain), false);

                const int rounds = 3000;
                for (int i = 0; i < 300; i++)
                {
                    module.TriggerSound(sound, wearer.Id, hat.UUID, UUID.Zero, 1f, Vector3.Zero, 0);
                    module.TriggerSound(sound, wearer.Id, plain.UUID, UUID.Zero, 1f, Vector3.Zero, 0);
                }
                foreach (PrivacyWorld.Avatar l in listeners) { l.Viewer.TriggeredSounds.Clear(); }
                module.TriggerSound(sound, wearer.Id, hat.UUID, UUID.Zero, 1f, Vector3.Zero, 0);
                int heard = listeners.Count(l => l.Viewer.TriggeredSounds.Count == 1);
                foreach (PrivacyWorld.Avatar l in listeners) { l.Viewer.TriggeredSounds.Clear(); }

                int askedBefore = wearer.Viewer.IsGroupMemberCalls;
                Stopwatch worn = Stopwatch.StartNew();
                for (int i = 0; i < rounds; i++)
                {
                    module.TriggerSound(sound, wearer.Id, hat.UUID, UUID.Zero, 1f, Vector3.Zero, 0);
                    if (i % 100 == 99)
                        foreach (PrivacyWorld.Avatar l in listeners) l.Viewer.TriggeredSounds.Clear();
                }
                worn.Stop();
                int asked = wearer.Viewer.IsGroupMemberCalls - askedBefore;
                foreach (PrivacyWorld.Avatar l in listeners) l.Viewer.TriggeredSounds.Clear();

                Stopwatch unworn = Stopwatch.StartNew();
                for (int i = 0; i < rounds; i++)
                {
                    module.TriggerSound(sound, wearer.Id, plain.UUID, UUID.Zero, 1f, Vector3.Zero, 0);
                    if (i % 100 == 99)
                        foreach (PrivacyWorld.Avatar l in listeners) l.Viewer.TriggeredSounds.Clear();
                }
                unworn.Stop();

                TestContext.Out.WriteLine(
                    "One sound of a worn prim to " + listeners.Length + " listeners on four parcels (open, group-only twice, open) with the speaker a member of one of the two groups: " + Microseconds(worn, rounds).ToString("F2") +
                    " microseconds with the sound rule (" + (asked / (double)rounds).ToString("F1") + " asks of the speaker's membership a sound, " + heard + " of " + listeners.Length + " listeners hear it); the same sound of an object that is not worn, with no rule: " +
                    Microseconds(unworn, rounds).ToString("F2") + " microseconds. The rule costs " + ((Microseconds(worn, rounds) - Microseconds(unworn, rounds)) * 1000.0 / listeners.Length).ToString("F0") + " ns a listener.");
                Assert.That(asked / (double)rounds, Is.LessThanOrEqualTo(2.0), "the membership is asked once for each distinct group of the listeners' parcels, not for each listener");
            }
        }

        [Test]
        public void TheDecisionOfWhatAnAttachmentsObjectUpdateCarriesAsItsSoundAndTheReconcileOfWhoHearsWhom()
        {
            var (world, module, wearer, hat, listeners, group1) = SoundWorld();
            using (world)
            {
                hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
                foreach (PrivacyWorld.Avatar l in listeners) l.Presence.SceneView.SendPresenceToUs(wearer.Presence);

                const int rounds = 20000;
                int withheld = 0;
                Stopwatch decide = Stopwatch.StartNew();
                for (int i = 0; i < rounds; i++)
                    if (ParcelPrivacy.WithholdsAttachmentSound(hat.ParentGroup, listeners[i % listeners.Length].Viewer)) withheld++;
                decide.Stop();

                // a second wearer with a loop, so that the pass has 2 wearers; the pass when nothing changed (the cost of a membership change that changes nothing), and the pass when it changes one wearer for the listeners of one parcel
                for (int i = 0; i < 50; i++)
                    Call(world.Scene, "ReconcileAvatarSounds");
                const int passes = 500;
                Stopwatch steady = Stopwatch.StartNew();
                for (int i = 0; i < passes; i++)
                    Call(world.Scene, "ReconcileAvatarSounds");
                steady.Stop();

                int before = listeners.Sum(l => l.Viewer.PrimitiveUpdateFlags.Count);
                wearer.Viewer.MemberOfGroups.Remove(group1);   // the wearer leaves the first group: the 16 listeners of the first group parcel stop hearing it
                Stopwatch changed = Stopwatch.StartNew();
                Call(world.Scene, "ReconcileAvatarSounds");
                changed.Stop();
                int resent = listeners.Sum(l => l.Viewer.PrimitiveUpdateFlags.Count) - before;

                TestContext.Out.WriteLine(
                    "The decision of what an attachment's object update carries as its sound: " + (Microseconds(decide, rounds) * 1000.0).ToString("F0") + " ns an update (" + withheld + " of " + rounds + " asked were withheld); the pass of who hears whom, with " +
                    listeners.Length + " listeners and one wearer with a loop, when nothing changed: " + Microseconds(steady, passes).ToString("F1") + " microseconds; when the wearer left a group, " + (changed.Elapsed.TotalMilliseconds * 1000.0).ToString("F0") +
                    " microseconds, " + resent + " attachment updates sent again.");
                Assert.That(resent, Is.GreaterThan(0));
            }
        }
    }
}
