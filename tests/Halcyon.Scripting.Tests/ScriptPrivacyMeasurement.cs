using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Scripting.WorldComm;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.Api;
using Halcyon.Scripting.Shared.Api.Plugins;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The measurements of what a script's view costs (ADR 0049 points 8 and 9), taken once, by hand, with <c>dotnet test --filter ScriptPrivacyMeasurement</c>: a sensor sweep over 64 avatars with and
    /// without the comparison of zones, one read of an avatar (<c>llGetAgentInfo</c>) with the zone, and one avatar's line to 50 listens that match it with and without the zone. The figures are in
    /// <c>docs/crossings.md</c>; they are on mock viewers and a script engine that records the events it is given, so what a real engine spends on running a script is on top.
    /// </summary>
    [TestFixture]
    [Explicit("A measurement: prints the cost of the script's view of an avatar")]
    public class ScriptPrivacyMeasurement : ScriptPrivacyFixture
    {
        private static double Microseconds(Stopwatch clock, int rounds)
        {
            return clock.Elapsed.TotalMilliseconds * 1000.0 / rounds;
        }

        private SensorRepeat Plugin(SceneObjectPart host)
        {
            LSLSystemAPI api = ApiFor(host);
            AsyncCommandManager commands = (AsyncCommandManager)typeof(LSLSystemAPI).GetField("AsyncCommands", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(api);
            return commands.SensorRepeatPlugin;
        }

        [Test]
        public void ASensorSweepOverSixtyFourAvatarsWithAndWithoutTheComparisonOfZones()
        {
            SceneObjectPart host = Object(Outside, Owner, "Sensor");
            for (int i = 0; i < 64; i++)
            {
                Vector3 position = i % 2 == 0 ? new Vector3(100f + i % 8, 100f + i / 8, 30f) : new Vector3(20f + i % 8, 100f + i / 8, 30f);   // half on the closed parcel, half open
                Resident(position, "Av" + i, "Test");
            }
            SensorRepeat plugin = Plugin(host);

            const int rounds = 2000;
            for (int i = 0; i < 200; i++)
                plugin.SenseOnce(host.LocalId, UUID.Random(), "", UUID.Zero, 1, 96.0, Math.PI, host);
            Engine.PostedScriptEvents.Clear();
            Stopwatch whole = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                plugin.SenseOnce(host.LocalId, UUID.Random(), "", UUID.Zero, 1, 96.0, Math.PI, host);
                if (i % 100 == 99)
                    Engine.PostedScriptEvents.Clear();
            }
            whole.Stop();

            ScenePresence[] avatars = World.GetScenePresences().ToArray();
            int seen = 0;
            Stopwatch comparison = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                ScriptPrivacy.Viewpoint view = ScriptPrivacy.From(host);
                foreach (ScenePresence avatar in avatars)
                    if (view.Sees(avatar)) seen++;
            }
            comparison.Stop();

            TestContext.Out.WriteLine("sensor sweep over " + avatars.Length + " avatars, half on a closed parcel: whole sweep " + Microseconds(whole, rounds).ToString("F1") + " us; the zone of the object once and "
                + avatars.Length + " comparisons alone " + Microseconds(comparison, rounds).ToString("F1") + " us (" + (Microseconds(comparison, rounds) * 1000.0 / avatars.Length).ToString("F0") + " ns an avatar); seen per sweep " + seen / rounds);
        }

        [Test]
        public void OneReadOfAnAvatarWithTheZone()
        {
            SceneObjectPart host = Object(Outside, Owner, "Reader");
            PrivacyWorld.Avatar avatar = Resident(Outside2, "Ina", "Inside");
            LSLSystemAPI api = ApiFor(host);
            string key = avatar.Id.ToString();

            const int rounds = 200000;
            for (int i = 0; i < 2000; i++)
                api.llGetAgentInfo(key);
            Stopwatch whole = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                api.llGetAgentInfo(key);
            whole.Stop();

            int may = 0;
            Stopwatch zone = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
                if (ScriptPrivacy.MaySense(host, avatar.Presence)) may++;
            zone.Stop();

            TestContext.Out.WriteLine("llGetAgentInfo of an avatar on open land: " + (Microseconds(whole, rounds) * 1000.0).ToString("F0") + " ns the whole call, " + (Microseconds(zone, rounds) * 1000.0).ToString("F0")
                + " ns the zone of the object, the zone of the avatar and the comparison alone");
        }

        [Test]
        public void OneAvatarLineToFiftyMatchingListensWithAndWithoutTheZone()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            using PrivacyWorld land = new PrivacyWorld(process.Scene);
            land.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar speaker = land.AddAvatar(new Vector3(70f, 128f, 30f), "Sally Speaker");
            for (int i = 0; i < 50; i++)
                process.AddListen(process.Scene, process.AddPrim(new Vector3(72f + i % 5, 120f + i / 5, 30f), "Ear " + i), 5);
            WorldCommModule comm = process.Comms[process.Scene];
            Vector3 position = speaker.Presence.AbsolutePosition;

            const int rounds = 2000;
            for (int i = 0; i < 100; i++)
            {
                comm.DeliverMessage(ChatTypeEnum.Say, 5, "Sally Speaker", speaker.Id, "hello", position, UUID.Zero);
                process.HeardBy(process.Scene);
            }

            Stopwatch without = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                comm.DeliverMessage(ChatTypeEnum.Say, 5, "Sally Speaker", speaker.Id, "hello", position, UUID.Zero);
                if (i % 20 == 19) process.HeardBy(process.Scene);
            }
            without.Stop();
            process.HeardBy(process.Scene);

            Stopwatch with = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                comm.DeliverAvatarMessage(ChatTypeEnum.Say, 5, "Sally Speaker", speaker.Id, "hello", position, ScriptPrivacy.ZoneOf(speaker.Presence), UUID.Zero);
                if (i % 20 == 19) process.HeardBy(process.Scene);
            }
            with.Stop();

            TestContext.Out.WriteLine("one avatar line to 50 matching listens: " + Microseconds(without, rounds).ToString("F1") + " us without the zone (what an object's line costs), " + Microseconds(with, rounds).ToString("F1")
                + " us with it: " + ((Microseconds(with, rounds) - Microseconds(without, rounds)) * 1000.0 / 50.0).ToString("F0") + " ns more for each listen");
        }
    }
}
