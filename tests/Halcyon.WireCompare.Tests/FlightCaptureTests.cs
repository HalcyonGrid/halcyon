using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    [TestFixture]
    [UnsupportedOSPlatform("windows")]
    public class FlightCaptureTests
    {
        private const string Sample = "S,50,1,257,23,0,0,946,0,0,0,0,1000";
        private static readonly Guid Probe = Guid.Parse("d1945db6-b9fe-9292-f4cb-0ae06ea58d57");
        private static readonly Guid Other = Guid.Parse("e451b21d-baa2-425d-b7d2-ec2ddd6847a4");

        [Test]
        public async Task The_scenario_saves_only_complete_probe_trials_and_keeps_capturing_guided_trials()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.Grid = "agni",
                options: dir => DriverHarness.DefaultOptions(dir, Path.Combine(dir, "grids"), TextWriter.Null, delay: DriverHarness.PollingDelay));
            await h.WaitForNotice("ready:");
            Assert.That(h.Viewer.Requests.Any(IsChatSubscription), Is.False);
            h.Viewer.Wire("flight-movement");
            await h.WaitForNotice("flight captures go to flight-sl-");
            await h.WaitForNotice("For walking");
            Assert.That(h.Viewer.Requests.Any(r => r.Op is "move" or "fly"), Is.False);
            string file = Directory.GetFiles(h.Directory, "flight-sl-*.txt").Single();
            Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));

            Chat(h, "F36|1|1|begin|walk|-|1", chatType: 1);
            Chat(h, "F36|1|1|data|0|" + Sample + ";", chatType: 1);
            Chat(h, "F36|1|1|end|ok|1|1", chatType: 1);
            Chat(h, "F36|1|2|begin|run|-|1");
            Chat(h, "F36|1|2|data|0|" + Sample + ";private-data;");
            Chat(h, "F36|1|2|end|ok|1|1");
            Chat(h, "F36|1|3|begin|coast|-|1");
            Chat(h, "F36|1|3|data|0|" + Sample + ";", fromId: Other);
            Chat(h, "F36|1|3|end|ok|1|1");
            Chat(h, "F36|1|4|begin|look-up|orbit|0");
            Chat(h, "F36|1|4|data|0|" + Sample + ";");
            Chat(h, "F36|1|4|end|ok|1|1");
            await h.WaitForNotice("flight trial saved");

            h.Viewer.Wire("stop");
            await h.WaitForNotice("INCOMPLETE (stopped)");
            Chat(h, "F36|1|5|begin|carry|-|0");
            Chat(h, "F36|1|5|data|0|E,0,prepare;A,50,Falling Down;" + Sample + ";");
            Chat(h, "F36|1|5|end|stopped|1|1");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count(n => n == "flight trial saved") == 2, "the guided trial's capture acknowledgement");

            Assert.That(File.ReadAllLines(file), Is.EqualTo(new[]
            {
                "F36|1|4|begin|look-up|orbit|0", "F36|1|4|data|0|" + Sample + ";", "F36|1|4|end|ok|1|1",
                "F36|1|5|begin|carry|-|0", "F36|1|5|data|0|E,0,prepare;A,50,Falling Down;" + Sample + ";", "F36|1|5|end|stopped|1|1",
            }));
        }

        [Test]
        public async Task Guided_only_capture_can_be_started_twice_without_opening_a_second_file_or_driving_movement()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.Grid = "aditi");
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("flight-capture");
            await h.WaitForNotice("flight captures go to flight-sl-beta-");
            h.Viewer.Wire("flight-capture");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count(n => n.StartsWith("flight captures go to ", StringComparison.Ordinal)) == 2, "the second capture notice");
            Assert.That(Directory.GetFiles(h.Directory, "flight-sl-beta-*.txt"), Has.Length.EqualTo(1));
            Assert.That(h.Viewer.Requests.Count(IsChatSubscription), Is.EqualTo(1));
            Assert.That(h.Viewer.Requests.Any(r => r.Op is "move" or "fly" or "run"), Is.False);
        }

        private static bool IsChatSubscription(FakeRequest request) => request.Op == "listen" && request.Data.TryGetValue("source", out object source) && Equals(source, "LLChat");

        private static void Chat(DriverHarness h, string text, int chatType = 8, Guid? fromId = null)
        {
            h.Viewer.Send("LLChat", new Dictionary<string, object>
            {
                ["source"] = 2,
                ["chat_type"] = chatType,
                ["from"] = "Flight probe",
                ["from_id"] = fromId ?? Probe,
                ["sender_slurl"] = "private-location",
                ["message"] = text,
            });
        }
    }
}
