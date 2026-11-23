using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The comparer on synthetic signatures with known answers (brief 51 stage B): the same, a message on one side only, sizes and counts within and beyond the tolerances, order, acknowledgement and response
    /// timing, a share-safe signature against a full one, a new origin, a damaged or foreign file. Every signature is made by <see cref="Sig"/>; none is real.
    /// </summary>
    [TestFixture]
    public class ComparerTests
    {
        /// <summary>A short walk: an AgentUpdate every 50 ms (control flag forward), the own terse update every 50 ms at 3 m/s, and a handful of event messages. Five seconds.</summary>
        internal static Sig Walk(string grid = "halcyon", int agentSize = 80, string viewer = "viewer-a", bool shareSafe = false, int tres = 0, double terseGapMs = 50, int terseCount = 100, string scenario = "walk-wall")
        {
            Sig s = new Sig(grid, scenario, viewer, shareSafe: shareSafe, tres: tres);
            s.Pkt(0, "out", "UseCircuitCode", 40, 1000, rel: true);
            for (int i = 0; i < 100; i++)
                s.Pkt(i * 50, "out", "AgentUpdate", agentSize, i, shape: Sig.Field("AgentData", "ControlFlags", 1));
            for (int i = 0; i < terseCount; i++)
                s.Own(i * terseGapMs + 5, 0.15 * i, 0, 0, 3, 0, 0, seq: i);
            s.Pkt(2500, "in", "AvatarAnimation", 60, 500);
            return s;
        }

        [Test]
        public void Two_identical_runs_are_the_same()
        {
            CompareResult r = Cmp.Run(Walk(), Walk());
            Assert.That(r.ExitCode, Is.EqualTo(0), r.Refusal);
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Same));
            Assert.That(r.Findings, Is.Empty, string.Join("; ", r.Findings.Select(f => f.Section + "/" + f.Subject + ": " + f.Verdict)));
            Assert.That(r.Report, Does.Contain("Verdict: same"));
        }

        [Test]
        public void A_message_on_one_side_only_is_listed_first_and_is_a_difference()
        {
            Sig a = Walk();
            Sig b = Walk();
            a.Stream("in", "ChatFromSimulator", 12, 1000, 100, 70);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(r.ExitCode, Is.EqualTo(1));
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Different));
            List<Finding> messages = Cmp.Of(r, "Messages");
            Assert.That(messages, Is.Not.Empty);
            Assert.That(messages[0].Subject, Is.EqualTo("ChatFromSimulator (in)"));
            Assert.That(messages[0].Note, Does.StartWith("only on A"));
            Assert.That(messages[0].A, Is.EqualTo("12"));
            Assert.That(messages[0].B, Is.EqualTo("0"));
            Assert.That(messages[0].Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_background_message_on_one_side_only_a_few_times_is_a_tolerable_difference_and_many_is_not()
        {
            Sig few = Walk().Stream("in", "PacketAck", 3, 1000, 100, 30);
            Sig many = Walk().Stream("in", "PacketAck", 9, 1000, 100, 30);
            Assert.That(Cmp.Of(Cmp.Run(few, Walk()), "Messages").Single().Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(Cmp.Of(Cmp.Run(many, Walk()), "Messages").Single().Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_streaming_rate_within_the_tolerance_is_tolerable_and_beyond_it_a_difference()
        {
            // 100 AgentUpdates in about 5 s is 20 a second; 110 in the same time is 22 (tolerance 20 per cent), 160 is 32.
            Sig a = Walk();
            Sig near = Walk();
            near.Stream("out", "AgentUpdate", 10, 25, 450, 80);
            Sig far = Walk();
            far.Stream("out", "AgentUpdate", 60, 25, 80, 80);
            Finding tolerable = Cmp.Of(Cmp.Run(a, near), "Messages").Single(f => f.Subject == "AgentUpdate (out)");
            Assert.That(tolerable.Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(tolerable.Note, Does.Contain("rate"));
            Finding beyond = Cmp.Of(Cmp.Run(a, far), "Messages").Single(f => f.Subject == "AgentUpdate (out)");
            Assert.That(beyond.Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_few_events_are_compared_as_counts()
        {
            Sig a = Walk().Stream("in", "TeleportProgress", 2, 1000, 500, 40);
            Sig b = Walk().Stream("in", "TeleportProgress", 3, 1000, 500, 40);
            Sig c = Walk().Stream("in", "TeleportProgress", 5, 1000, 500, 40);
            Finding one = Cmp.Of(Cmp.Run(a, b), "Messages").Single(f => f.Subject == "TeleportProgress (in)");
            Assert.That(one.Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(one.Note, Does.Contain("count"));
            Assert.That(Cmp.Of(Cmp.Run(a, c), "Messages").Single(f => f.Subject == "TeleportProgress (in)").Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_phase_shorter_than_a_second_compares_counts_not_rates()
        {
            // 8 and 9 packets in a 0.4 s phase: rates 20 and 22.5 a second would be tolerable by rate; as counts a difference of one in eight is within a quarter.
            Sig a = new Sig().Mark(0, "blink").Stream("in", "ObjectProperties", 8, 10, 40, 60).Mark(400, "after");
            Sig b = new Sig().Mark(0, "blink").Stream("in", "ObjectProperties", 9, 10, 40, 60).Mark(400, "after");
            Finding f = Cmp.Of(Cmp.Run(a, b), "Messages", "blink").Single(x => x.Subject == "ObjectProperties (in)");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(f.Note, Does.Contain("short phase"));
        }

        [Test]
        public void A_mean_size_within_the_tolerance_is_tolerable_beyond_it_a_difference_and_equal_is_not_listed()
        {
            CompareResult same = Cmp.Run(Walk(agentSize: 80), Walk(agentSize: 80));
            Assert.That(Cmp.Of(same, "Messages").Where(f => f.Subject.Contains("size")), Is.Empty);

            Finding near = Cmp.Of(Cmp.Run(Walk(agentSize: 80), Walk(agentSize: 84)), "Messages").Single(f => f.Subject == "AgentUpdate (out) mean size");
            Assert.That(near.Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(near.A, Is.EqualTo("80.0 bytes"));
            Assert.That(near.B, Is.EqualTo("84.0 bytes"));

            Finding far = Cmp.Of(Cmp.Run(Walk(agentSize: 80), Walk(agentSize: 120)), "Messages").Single(f => f.Subject == "AgentUpdate (out) mean size");
            Assert.That(far.Verdict, Is.EqualTo(Verdict.Different));
        }

        private static Sig Login(double swapGapMs, bool swapped)
        {
            Sig s = new Sig(scenario: "login-cold").Mark(0, "login-begin");
            s.Pkt(10, "out", "UseCircuitCode", 40, 0, rel: true);
            s.Pkt(60, "out", "CompleteAgentMovement", 40, 1, rel: true);
            double t = 400;
            string first = swapped ? "RegionHandshake" : "AgentMovementComplete";
            string second = swapped ? "AgentMovementComplete" : "RegionHandshake";
            s.Pkt(t, "in", first, 100, 0, rel: true);
            s.Pkt(t + swapGapMs, "in", second, 100, 1, rel: true);
            s.Pkt(t + 800, "in", "AgentDataUpdate", 100, 2, rel: true);
            s.Mark(2000, "after-login");
            return s;
        }

        [Test]
        public void Two_messages_that_swap_places_inside_one_burst_are_tolerable()
        {
            // A: AgentMovementComplete 20 ms before RegionHandshake. B: the other way round, still 20 ms apart: a burst in a different order.
            CompareResult r = Cmp.Run(Login(20, swapped: false), Login(20, swapped: true));
            List<Finding> order = Cmp.Of(r, "Sequence", "login-begin");
            Assert.That(order, Is.Not.Empty);
            Assert.That(order.All(f => f.Verdict != Verdict.Different), Is.True, string.Join("; ", order.Select(f => f.Subject + " " + f.Verdict)));
            Assert.That(order.Any(f => f.Verdict == Verdict.Tolerable), Is.True);
        }

        [Test]
        public void Two_messages_that_swap_places_far_apart_are_a_difference()
        {
            CompareResult r = Cmp.Run(Login(600, swapped: false), Login(600, swapped: true));
            Finding order = Cmp.Of(r, "Sequence", "login-begin").First(f => f.Verdict == Verdict.Different && f.Subject.Contains("order"));
            Assert.That(order.Subject, Does.Contain("AgentMovementComplete"));
            Assert.That(order.Subject, Does.Contain("RegionHandshake"));
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void The_sequence_of_first_occurrences_is_compared_only_in_the_phases_that_start_with_login_or_tp()
        {
            Sig a = new Sig().Mark(0, "walk-here").Stream("in", "AgentDataUpdate", 1, 100, 1).Stream("in", "RegionHandshake", 1, 600, 1).Mark(2000, "walk-end");
            Sig b = new Sig().Mark(0, "walk-here").Stream("in", "RegionHandshake", 1, 100, 1).Stream("in", "AgentDataUpdate", 1, 600, 1).Mark(2000, "walk-end");
            Assert.That(Cmp.Run(a, b).Findings.Where(f => f.Section == "Sequence"), Is.Empty);
        }

        /// <summary>Reliable AgentUpdates out, each acknowledged by an inbound PacketAck after <paramref name="ackMs"/>, with a decoy ack on another circuit.</summary>
        private static Sig Acked(double ackMs, bool decoy = false, bool resend = false)
        {
            Sig s = new Sig();
            for (int i = 0; i < 20; i++)
            {
                double t = i * 100;
                s.Pkt(t, "out", "AgentUpdate", 80, 10 + i, rel: true);
                if (resend)
                    s.Pkt(t + 300, "out", "AgentUpdate", 80, 10 + i, rel: true, res: true);
                s.Pkt(t + ackMs, "in", "PacketAck", 30, i, acked: new long[] { 10 + i });
                if (decoy)
                    s.Pkt(t + 10, "in", "PacketAck", 30, 1000 + i, circ: 2, acked: new long[] { 10 + i });
            }

            return s;
        }

        [Test]
        public void Acknowledgement_times_within_the_tolerance_are_not_a_difference_and_beyond_it_are()
        {
            Assert.That(Cmp.Of(Cmp.Run(Acked(20), Acked(22)), "Timing").All(f => f.Verdict != Verdict.Different), Is.True);
            List<Finding> far = Cmp.Of(Cmp.Run(Acked(20), Acked(250)), "Timing");
            Finding median = far.Single(f => f.Subject == "acknowledgement time (out) median");
            Assert.That(median.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(median.A, Is.EqualTo("20.0 ms"));
            Assert.That(median.B, Is.EqualTo("250.0 ms"));
        }

        [Test]
        public void An_acknowledgement_is_keyed_by_circuit_and_direction()
        {
            // The decoy acknowledges the same sequence numbers on circuit 2, 10 ms after the send. It is not an acknowledgement of circuit 1's packets, so the median stays 100 ms.
            CompareResult r = Cmp.Run(Acked(100, decoy: true), Acked(100, decoy: false));
            Assert.That(Cmp.Of(r, "Timing").Where(f => f.Subject.StartsWith("acknowledgement time (out)", StringComparison.Ordinal)), Is.Empty);
        }

        [Test]
        public void A_resend_reuses_the_sequence_number_and_the_time_runs_from_the_first_send()
        {
            // Every packet is resent 300 ms after its first send, with the same sequence number, and acknowledged 400 ms after the first send (after the resend): the time is 400 ms from the first send, as in the
            // run that never resent. Measured from the resend it would be 100 ms.
            CompareResult r = Cmp.Run(Acked(400, resend: true), Acked(400));
            Assert.That(Cmp.Of(r, "Timing").Where(f => f.Subject.StartsWith("acknowledgement time (out)", StringComparison.Ordinal)), Is.Empty);
        }

        [Test]
        public void A_reliable_packet_that_is_never_acknowledged_is_counted()
        {
            Sig a = Acked(50);
            Sig b = Acked(50);
            b.Pkt(3000, "out", "AgentUpdate", 80, 99, rel: true);
            Finding f = Cmp.Of(Cmp.Run(a, b), "Timing").Single(x => x.Subject == "reliable packets never acknowledged (out)");
            Assert.That(f.A, Is.EqualTo("0"));
            Assert.That(f.B, Is.EqualTo("1"));
        }

        private static Sig Responses(double ms)
        {
            Sig s = new Sig();
            for (int i = 0; i < 4; i++)
            {
                s.Pkt(i * 1000, "out", "CompleteAgentMovement", 40, i, rel: true);
                s.Pkt(i * 1000 + ms, "in", "AgentMovementComplete", 300, i, rel: true);
            }

            return s;
        }

        [Test]
        public void A_response_time_is_the_time_from_the_request_to_the_first_answer()
        {
            CompareResult near = Cmp.Run(Responses(100), Responses(110));
            Assert.That(Cmp.Of(near, "Timing").Where(f => f.Subject.StartsWith("CompleteAgentMovement -> AgentMovementComplete", StringComparison.Ordinal)).All(f => f.Verdict != Verdict.Different), Is.True);
            CompareResult far = Cmp.Run(Responses(100), Responses(900));
            Finding f = Cmp.Of(far, "Timing").Single(x => x.Subject == "CompleteAgentMovement -> AgentMovementComplete median");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Is.EqualTo("100.0 ms"));
            Assert.That(f.B, Is.EqualTo("900.0 ms"));
        }

        [Test]
        public void A_request_that_is_answered_on_one_side_only_is_a_difference()
        {
            Sig unanswered = new Sig();
            for (int i = 0; i < 4; i++)
                unanswered.Pkt(i * 1000, "out", "CompleteAgentMovement", 40, i, rel: true);
            CompareResult r = Cmp.Run(Responses(100), unanswered);
            Finding f = Cmp.Of(r, "Timing").Single(x => x.Subject == "CompleteAgentMovement -> AgentMovementComplete answered");
            Assert.That(f.A, Is.EqualTo("4"));
            Assert.That(f.B, Is.EqualTo("0"));
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void Each_sides_round_trip_is_taken_off_its_response_time()
        {
            // B's network is 200 ms slower: every acknowledgement and every response takes 200 ms longer, and that is the network, so neither is a difference (the server took 80 ms on both).
            Sig a = Acked(20);
            Sig b = Acked(220);
            for (int i = 0; i < 4; i++)
            {
                a.Pkt(5000 + i * 1000, "out", "CompleteAgentMovement", 40, 100 + i);
                a.Pkt(5000 + i * 1000 + 100, "in", "AgentMovementComplete", 300, 100 + i);
                b.Pkt(5000 + i * 1000, "out", "CompleteAgentMovement", 40, 100 + i);
                b.Pkt(5000 + i * 1000 + 300, "in", "AgentMovementComplete", 300, 100 + i);
            }

            CompareResult r = Cmp.Run(a, b);
            Assert.That(Cmp.Of(r, "Timing").Where(f => f.Subject == "CompleteAgentMovement -> AgentMovementComplete median"), Is.Empty, "300 against 100 ms is beyond the tolerance alone; 80 against 80 is the same");
            Assert.That(r.Report, Does.Contain("Round trip"));
        }

        private static Sig WithObjects(bool shareSafe)
        {
            Sig s = Walk(shareSafe: shareSafe);
            for (int i = 0; i < 12; i++)
            {
                if (shareSafe)
                    s.Pkt(300 + i * 400, "in", "ObjectUpdate", null, 700 + i, shape: "\"ObjectData\":{\"o\":[]}");
                else
                    s.Pkt(300 + i * 400, "in", "ObjectUpdate", 1400, 700 + i, shape: "\"ObjectData\":{\"n\":13,\"f\":{\"PCode\":{\"set\":13,\"d\":1,\"min\":9,\"max\":9}}}");
            }

            return s;
        }

        [Test]
        public void A_share_safe_signature_is_compared_on_what_both_hold_and_the_rest_is_not_comparable()
        {
            CompareResult r = Cmp.Run(WithObjects(shareSafe: false), WithObjects(shareSafe: true));
            Assert.That(r.ExitCode, Is.EqualTo(0), "no difference in what both hold: " + string.Join("; ", r.Findings.Select(f => f.Section + "/" + f.Subject + " " + f.Verdict)));
            Finding size = Cmp.Of(r, "Messages").Single(f => f.Subject == "ObjectUpdate (in) mean size");
            Assert.That(size.Verdict, Is.EqualTo(Verdict.NotComparable));
            Assert.That(size.Note, Does.Contain("share-safe"));
            Assert.That(r.Warnings.Any(w => w.Contains("share-safe")), Is.True);
            Assert.That(r.Report, Does.Contain("share-safe"));
            Assert.That(r.Report, Does.Contain("not comparable"));
            Assert.That(r.Findings.Any(f => f.Subject == "ObjectUpdate (in)" && f.Verdict != Verdict.NotComparable), Is.False, "the counts and timings are held by both: they are the same");
        }

        [Test]
        public void The_fields_a_share_safe_signature_dropped_are_not_taken_for_defaults()
        {
            // A holds PCode for ObjectUpdate; B (share-safe) has dropped every field of it. "Set on A, default on B" would be a lie: the field is simply not held.
            CompareResult r = Cmp.Run(WithObjects(shareSafe: false), WithObjects(shareSafe: true));
            Assert.That(Cmp.Of(r, "Shape").Where(f => f.Verdict == Verdict.Different), Is.Empty);
            Assert.That(Cmp.Of(r, "Shape").Any(f => f.Verdict == Verdict.NotComparable && f.Subject.StartsWith("ObjectUpdate", StringComparison.Ordinal)), Is.True);
        }

        [Test]
        public void Two_share_safe_signatures_are_compared_on_what_both_hold()
        {
            CompareResult r = Cmp.Run(WithObjects(shareSafe: true), WithObjects(shareSafe: true));
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Same));
            Assert.That(r.Warnings.Any(w => w.Contains("share-safe")), Is.True);
        }

        [Test]
        public void A_signature_of_another_schema_is_refused()
        {
            Sig old = Walk();
            old.Schema = 2;
            CompareResult r = Cmp.Run(old, Walk());
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Refusal, Does.Contain("schema"));
            Assert.That(r.Refusal, Does.Contain("2"));
            Assert.That(r.Report, Is.Empty);
            Sig newer = Walk();
            newer.Schema = 4;
            Assert.That(Cmp.Run(Walk(), newer).ExitCode, Is.EqualTo(2));
        }

        [Test]
        public void A_truncated_signature_is_refused_whether_it_ends_mid_line_or_between_lines()
        {
            string whole = Walk().Text();
            Assert.That(Cmp.Run(whole.Substring(0, whole.Length / 2), whole).ExitCode, Is.EqualTo(2), "cut in the middle of a line");
            string[] lines = whole.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string cleanCut = string.Join("\n", lines.Take(lines.Length / 2)) + "\n";
            CompareResult r = Cmp.Run(whole, cleanCut);
            Assert.That(r.ExitCode, Is.EqualTo(2), "cut between lines: the header counts more packets than the file holds");
            Assert.That(r.Refusal, Does.Contain("truncated").Or.Contain("incomplete"));
        }

        [Test]
        public void A_file_with_no_header_or_nothing_in_it_is_refused()
        {
            Assert.That(Cmp.Run(string.Empty, Walk().Text()).ExitCode, Is.EqualTo(2));
            Assert.That(Cmp.Run("not a signature at all\n", Walk().Text()).ExitCode, Is.EqualTo(2));
            string noHeader = string.Join("\n", Walk().Text().Split('\n').Skip(1));
            Assert.That(Cmp.Run(noHeader, Walk().Text()).ExitCode, Is.EqualTo(2));
        }

        [Test]
        public void Lines_that_the_closed_schema_refuses_make_the_signature_unusable()
        {
            Sig s = Walk();
            s.Raw("{\"k\":\"pkt\",\"t\":1,\"dir\":\"sideways\",\"name\":\"AgentUpdate\"}");
            CompareResult r = Cmp.Run(s, Walk());
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Refusal, Does.Contain("closed schema").Or.Contain("damaged"));
        }

        [Test]
        public void Records_of_a_kind_this_comparer_does_not_read_are_counted_and_the_rest_is_compared()
        {
            Sig b = Walk();
            b.Raw("{\"k\":\"rec\",\"t\":5,\"x\":1}");
            CompareResult r = Cmp.Run(Walk(), b);
            Assert.That(r.ExitCode, Is.EqualTo(0), r.Refusal);
            Assert.That(r.Warnings.Any(w => w.Contains("kind") && w.Contains("not read")), Is.True);
        }

        [Test]
        public void An_own_update_across_a_new_origin_is_never_paired_with_the_one_before_it()
        {
            Sig s = new Sig();
            for (int i = 0; i < 10; i++)
                s.Own(i * 100, 0.3 * i, 0, 0, 3, 0, 0, seq: i);
            s.Origin(1000);
            for (int i = 0; i < 10; i++)
                s.Own(1000 + i * 100, 0.3 * i, 0, 0, 3, 0, 0, seq: 10 + i);
            LoadedRun loaded = SignatureLoader.Load(new StringReader(s.Text()), Vocabulary.Default);
            Assert.That(loaded.Refusal, Is.Null);
            Assert.That(loaded.Run.Own.Select(o => o.Segment).Distinct().ToArray(), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(loaded.Run.Own.Count(o => o.Segment == 1), Is.EqualTo(10));
            ExtrapolationResult e = Analysis.Extrapolation(loaded.Run.Own);
            Assert.That(e.Pairs, Is.EqualTo(18));
            Assert.That(e.AboveSmall, Is.EqualTo(0));
            CompareResult r = Cmp.Run(s, s);
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Same));
            Assert.That(r.Report, Does.Contain("origin"));
        }

        [Test]
        public void An_own_update_on_another_circuit_starts_a_new_segment_even_without_an_origin_record()
        {
            Sig s = new Sig();
            s.Own(0, 0, 0, 0, 3, 0, 0, circ: 1).Own(100, 0.3, 0, 0, 3, 0, 0, circ: 1).Own(200, 0, 0, 0, 3, 0, 0, circ: 2).Own(300, 0.3, 0, 0, 3, 0, 0, circ: 2);
            LoadedRun loaded = SignatureLoader.Load(new StringReader(s.Text()), Vocabulary.Default);
            Assert.That(loaded.Run.Own.Select(o => o.Segment).ToArray(), Is.EqualTo(new[] { 0, 0, 1, 1 }));
        }

        [Test]
        public void The_own_avatars_movement_is_compared_in_cadence_corrections_stalls_speed_and_path()
        {
            Sig steady = Walk();
            Sig slow = Walk(terseGapMs: 100, terseCount: 50);
            CompareResult r = Cmp.Run(steady, slow);
            List<Finding> own = Cmp.Of(r, "Own avatar");
            Finding mean = own.Single(f => f.Subject == "update interval mean");
            Assert.That(mean.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(mean.A, Is.EqualTo("50.0 ms"));
            Assert.That(mean.B, Is.EqualTo("100.0 ms"));
            Assert.That(own.Any(f => f.Subject == "update interval median" && f.Verdict == Verdict.Different), Is.True);
        }

        [Test]
        public void Corrections_and_stalls_in_one_run_only_are_differences_and_the_largest_are_listed()
        {
            // Twenty updates at 3 m/s, a half-second hole in the middle and a persistent shift of 0.7 m after it.
            Sig a = new Sig();
            Sig b = new Sig();
            for (int i = 0; i < 20; i++)
            {
                a.Own(i * 100, 0.3 * i, 0, 0, 3, 0, 0, seq: i);
                double gap = i >= 10 ? 500 : 0;
                double shift = i >= 10 ? 0.7 : 0;
                b.Own(i * 100 + gap, 0.3 * i + shift + (i >= 10 ? 1.5 : 0), 0, 0, 3, 0, 0, seq: i);
            }

            CompareResult r = Cmp.Run(a, b);
            List<Finding> own = Cmp.Of(r, "Own avatar");
            Assert.That(own.Single(f => f.Subject == "stalls").B, Is.EqualTo("1"));
            Assert.That(own.Single(f => f.Subject == "stalls").A, Is.EqualTo("0"));
            Assert.That(own.Any(f => f.Subject == "corrections above 0.5 m" && f.Verdict == Verdict.Different), Is.True);
            Assert.That(r.Report, Does.Contain("Largest corrections"));
        }

        [Test]
        public void A_run_with_no_own_updates_on_one_side_is_a_difference_and_on_both_is_nothing_to_say()
        {
            Sig none = new Sig().Stream("out", "AgentUpdate", 60, 0, 50, 80);
            Sig some = new Sig().Stream("out", "AgentUpdate", 60, 0, 50, 80);
            for (int i = 0; i < 10; i++)
                some.Own(i * 100, 0.3 * i, 0, 0, 3, 0, 0, seq: i);
            Assert.That(Cmp.Of(Cmp.Run(none, none), "Own avatar"), Is.Empty);
            Assert.That(Cmp.Of(Cmp.Run(some, none), "Own avatar").Any(f => f.Verdict == Verdict.Different), Is.True);
        }

        [Test]
        public void A_coarse_time_resolution_makes_the_cadence_not_comparable()
        {
            CompareResult r = Cmp.Run(Walk(), Walk(tres: 100));
            Assert.That(Cmp.Of(r, "Own avatar").Any(f => f.Subject.StartsWith("update interval", StringComparison.Ordinal) && f.Verdict == Verdict.NotComparable), Is.True);
            Assert.That(r.Warnings.Any(w => w.Contains("time resolution")), Is.True);
        }

        [Test]
        public void A_fine_time_resolution_widens_the_timing_tolerance_by_its_quantum()
        {
            // Gaps of 20 ms against gaps of 28 ms: 8 ms is beyond the 5 ms tolerance, and within it once the 10 ms quantum of the second signature is added.
            Sig a = Walk(terseGapMs: 20, terseCount: 200);
            Assert.That(Cmp.Of(Cmp.Run(a, Walk(terseGapMs: 28, terseCount: 150)), "Own avatar").Single(f => f.Subject == "update interval mean").Verdict, Is.EqualTo(Verdict.Different));
            CompareResult r = Cmp.Run(a, Walk(terseGapMs: 28, terseCount: 150, tres: 10));
            Assert.That(Cmp.Of(r, "Own avatar").Single(f => f.Subject == "update interval mean").Verdict, Is.EqualTo(Verdict.Tolerable));
        }

        [Test]
        public void A_movement_key_that_drops_out_between_two_presses_is_an_input_stutter()
        {
            Sig steady = new Sig();
            Sig stutter = new Sig();
            string on = Sig.Field("AgentData", "ControlFlags", 1);
            string off = "\"AgentData\":{\"n\":1}";
            for (int i = 0; i < 20; i++)
            {
                steady.Pkt(i * 100, "out", "AgentUpdate", 80, i, shape: on);
                bool dropped = i == 8 || i == 9;
                stutter.Pkt(i * 100, "out", "AgentUpdate", 80, i, shape: dropped ? off : on);
            }

            CompareResult r = Cmp.Run(steady, stutter);
            List<Finding> input = Cmp.Of(r, "Input");
            Finding drops = input.Single(f => f.Subject == "key AT_POS drops shorter than 300 ms");
            Assert.That(drops.A, Is.EqualTo("0"));
            Assert.That(drops.B, Is.EqualTo("1"));
            Assert.That(drops.Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(r.Report, Does.Contain("stutter"));
        }

        [Test]
        public void Every_set_always_run_is_listed_with_its_value()
        {
            Sig a = new Sig().Pkt(100, "out", "SetAlwaysRun", 30, 0, shape: Sig.Field("AgentData", "AlwaysRun", 1));
            Sig b = new Sig().Pkt(100, "out", "SetAlwaysRun", 30, 0, shape: Sig.Field("AgentData", "AlwaysRun", 1)).Pkt(900, "out", "SetAlwaysRun", 30, 1);
            CompareResult r = Cmp.Run(a, b);
            Finding f = Cmp.Of(r, "Input").Single(x => x.Subject == "SetAlwaysRun events");
            Assert.That(f.A, Is.EqualTo("1 (on at 100 ms)"));
            Assert.That(f.B, Is.EqualTo("2 (on at 100 ms, off at 900 ms)"));
        }

        private static Sig Animated(params string[][] sets)
        {
            Sig s = new Sig();
            double t = 100;
            foreach (string[] names in sets)
            {
                string list = string.Join(",", names.Select(n => "\"anim:" + n + "\""));
                s.Pkt(t, "in", "AvatarAnimation", 80, (long)t,
                    shape: "\"Sender\":{\"n\":1,\"f\":{\"ID\":{\"set\":1,\"d\":1,\"a\":[\"self\"]}}},\"AnimationList\":{\"n\":" + names.Length + ",\"f\":{\"AnimID\":{\"set\":" + names.Length + ",\"d\":" + names.Length + ",\"a\":[" + list + "]}}}");
                t += 400;
            }

            return s;
        }

        [Test]
        public void The_own_avatars_animation_sequence_is_compared_by_name()
        {
            CompareResult same = Cmp.Run(Animated(new[] { "STAND" }, new[] { "WALK" }, new[] { "STAND" }), Animated(new[] { "STAND" }, new[] { "WALK" }, new[] { "STAND" }));
            Assert.That(Cmp.Of(same, "Own avatar").Where(f => f.Subject.Contains("animations")), Is.Empty);
            CompareResult different = Cmp.Run(Animated(new[] { "STAND" }, new[] { "WALK" }, new[] { "STAND" }), Animated(new[] { "STAND" }, new[] { "RUN" }, new[] { "STAND" }));
            Finding f = Cmp.Of(different, "Own avatar").Single(x => x.Subject == "animations started");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Is.EqualTo("STAND, WALK, STAND"));
            Assert.That(f.B, Is.EqualTo("STAND, RUN, STAND"));
        }

        [Test]
        public void The_reliable_share_and_resends_are_compared_per_direction()
        {
            Sig a = new Sig();
            Sig b = new Sig();
            for (int i = 0; i < 40; i++)
            {
                a.Pkt(i * 50, "in", "ObjectUpdate", 300, i, rel: i % 4 == 0);
                b.Pkt(i * 50, "in", "ObjectUpdate", 300, i, rel: i % 2 == 0, res: i % 10 == 0);
            }

            CompareResult r = Cmp.Run(a, b);
            List<Finding> rel = Cmp.Of(r, "Reliability");
            Finding share = rel.Single(f => f.Subject == "in reliable share");
            Assert.That(share.A, Is.EqualTo("25.0 %"));
            Assert.That(share.B, Is.EqualTo("50.0 %"));
            Assert.That(share.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(rel.Single(f => f.Subject == "in resent").B, Is.EqualTo("4"));
        }

        [Test]
        public void Repeated_sequence_numbers_are_duplicates()
        {
            Sig a = new Sig().Pkt(0, "in", "ObjectUpdate", 300, 5).Pkt(10, "in", "ObjectUpdate", 300, 6);
            Sig b = new Sig().Pkt(0, "in", "ObjectUpdate", 300, 5).Pkt(10, "in", "ObjectUpdate", 300, 5).Pkt(20, "in", "ObjectUpdate", 300, 5).Pkt(30, "in", "ObjectUpdate", 300, 5).Pkt(40, "in", "ObjectUpdate", 300, 5);
            Finding f = Cmp.Of(Cmp.Run(a, b), "Reliability").Single(x => x.Subject == "in repeated sequence numbers");
            Assert.That(f.A, Is.EqualTo("0"));
            Assert.That(f.B, Is.EqualTo("4"));
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_field_set_on_one_side_and_at_its_default_on_the_other_is_a_difference()
        {
            string withFlags = Sig.Field("AgentData", "Flags", 1);
            Sig a = new Sig().Pkt(0, "out", "AgentUpdate", 80, 0, shape: withFlags).Pkt(50, "out", "AgentUpdate", 80, 1, shape: withFlags);
            Sig b = new Sig().Pkt(0, "out", "AgentUpdate", 80, 0).Pkt(50, "out", "AgentUpdate", 80, 1);
            Finding f = Cmp.Of(Cmp.Run(a, b), "Shape").Single(x => x.Subject == "AgentUpdate.AgentData.Flags");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.Note, Does.Contain("set on A, default on B"));
        }

        [Test]
        public void A_constant_that_differs_is_listed_with_both_values_and_one_that_varies_is_not_a_constant()
        {
            Sig a = new Sig().Pkt(0, "in", "RegionHandshakeReply", 40, 0, shape: Sig.Field("RegionInfo", "Flags", 4)).Pkt(50, "in", "RegionHandshakeReply", 40, 1, shape: Sig.Field("RegionInfo", "Flags", 4));
            Sig b = new Sig().Pkt(0, "in", "RegionHandshakeReply", 40, 0, shape: Sig.Field("RegionInfo", "Flags", 8)).Pkt(50, "in", "RegionHandshakeReply", 40, 1, shape: Sig.Field("RegionInfo", "Flags", 8));
            Finding f = Cmp.Of(Cmp.Run(a, b), "Shape").Single(x => x.Subject == "RegionHandshakeReply.RegionInfo.Flags");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Is.EqualTo("constant 4"));
            Assert.That(f.B, Is.EqualTo("constant 8"));

            Sig varying = new Sig().Pkt(0, "in", "RegionHandshakeReply", 40, 0, shape: Sig.Field("RegionInfo", "Flags", 4)).Pkt(50, "in", "RegionHandshakeReply", 40, 1, shape: Sig.Field("RegionInfo", "Flags", 8));
            Assert.That(Cmp.Of(Cmp.Run(a, varying), "Shape").Single(x => x.Subject == "RegionHandshakeReply.RegionInfo.Flags").B, Is.EqualTo("varies"));
            Assert.That(Cmp.Of(Cmp.Run(a, a), "Shape"), Is.Empty);
        }

        [Test]
        public void A_field_that_is_absent_in_some_packets_is_not_a_constant()
        {
            // An absent relative field means 0: present as 4 in one packet and absent in the other, it takes two values.
            Sig a = new Sig().Pkt(0, "in", "RegionHandshakeReply", 40, 0, shape: Sig.Field("RegionInfo", "Flags", 4)).Pkt(50, "in", "RegionHandshakeReply", 40, 1);
            Sig b = new Sig().Pkt(0, "in", "RegionHandshakeReply", 40, 0, shape: Sig.Field("RegionInfo", "Flags", 4)).Pkt(50, "in", "RegionHandshakeReply", 40, 1, shape: Sig.Field("RegionInfo", "Flags", 4));
            Finding f = Cmp.Of(Cmp.Run(a, b), "Shape").Single(x => x.Subject == "RegionHandshakeReply.RegionInfo.Flags");
            Assert.That(f.A, Is.EqualTo("varies"));
            Assert.That(f.B, Is.EqualTo("constant 4"));
        }

        [Test]
        public void Phases_are_the_spans_between_markers_and_are_paired_by_name()
        {
            Sig a = new Sig().Mark(1000, "walk").Mark(3000, "stop");
            Sig b = new Sig().Mark(1000, "walk").Mark(3000, "stop");
            a.Stream("out", "AgentUpdate", 20, 0, 50, 80).Stream("out", "AgentUpdate", 40, 1000, 50, 80).Stream("out", "AgentUpdate", 5, 3000, 400, 80);
            b.Stream("out", "AgentUpdate", 20, 0, 50, 80).Stream("out", "AgentUpdate", 40, 1000, 50, 80).Stream("out", "AgentUpdate", 5, 3000, 400, 80);
            // The phase "walk" in B has twice the traffic.
            b.Stream("out", "AgentUpdate", 40, 1010, 50, 80);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(Cmp.Of(r, "Messages", "walk").Any(f => f.Verdict == Verdict.Different), Is.True);
            Assert.That(Cmp.Of(r, "Messages", "start").Where(f => f.Verdict == Verdict.Different), Is.Empty);
            Assert.That(r.Report, Does.Contain("walk"));
            Assert.That(r.Report, Does.Contain("start"));
        }

        [Test]
        public void A_phase_on_one_side_only_is_not_comparable_and_a_repeated_marker_name_is_numbered()
        {
            Sig a = new Sig().Stream("out", "AgentUpdate", 30, 0, 50, 80).Mark(500, "walk").Stream("out", "AgentUpdate", 30, 600, 50, 80).Mark(1500, "walk").Stream("out", "AgentUpdate", 30, 1600, 50, 80);
            Sig b = new Sig().Stream("out", "AgentUpdate", 30, 0, 50, 80).Mark(500, "walk").Stream("out", "AgentUpdate", 30, 600, 50, 80).Mark(1500, "only-here").Stream("out", "AgentUpdate", 30, 1600, 50, 80);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(r.Report, Does.Contain("walk#2"));
            Assert.That(r.Findings.Any(f => f.Section == "Phases" && f.Subject == "walk#2" && f.Verdict == Verdict.NotComparable), Is.True);
            Assert.That(r.Findings.Any(f => f.Section == "Phases" && f.Subject == "only-here" && f.Verdict == Verdict.NotComparable), Is.True);
        }

        [Test]
        public void The_whole_run_is_compared_too_when_there_are_markers()
        {
            Sig a = new Sig().Mark(100, "one").Stream("out", "AgentUpdate", 30, 200, 50, 80);
            Sig b = new Sig().Mark(100, "one").Stream("out", "AgentUpdate", 30, 200, 50, 80).Stream("out", "ChatFromViewer", 20, 0, 50, 80);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(Cmp.Of(r, "Messages", "(run)").Any(f => f.Subject == "ChatFromViewer (out)"), Is.True);
        }

        [Test]
        public void Two_signatures_with_nothing_in_common_to_compare_are_not_comparable_and_exit_with_a_refusal()
        {
            Sig empty = new Sig();
            CompareResult r = Cmp.Run(empty, empty);
            Assert.That(r.Verdict, Is.EqualTo(Verdict.NotComparable));
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Report, Does.Contain("Verdict: not comparable"));
        }

        [Test]
        public void The_report_header_carries_the_viewer_builds_and_warns_when_they_differ()
        {
            CompareResult different = Cmp.Run(Walk(viewer: "stock-7.2.5"), Walk(viewer: "patched-7.3.0"));
            Assert.That(different.Report, Does.Contain("stock-7.2.5"));
            Assert.That(different.Report, Does.Contain("patched-7.3.0"));
            Assert.That(different.Warnings.Any(w => w.Contains("viewer builds differ")), Is.True);
            Assert.That(different.Report, Does.Contain("viewer builds differ"));

            CompareResult same = Cmp.Run(Walk(viewer: "patched-7.3.0"), Walk(viewer: "patched-7.3.0"));
            Assert.That(same.Warnings.Any(w => w.Contains("viewer builds differ")), Is.False);
            Assert.That(same.Report, Does.Contain("patched-7.3.0"));

            CompareResult unknown = Cmp.Run(Walk(viewer: "unknown"), Walk(viewer: "unknown"));
            Assert.That(unknown.Warnings.Any(w => w.Contains("viewer build is unknown")), Is.True);
        }

        [Test]
        public void The_report_names_the_halcyon_commit_of_a_halcyon_run_and_the_grid_labels()
        {
            CompareResult r = Cmp.Run(Walk("halcyon"), Walk("sl"));
            Assert.That(r.Report, Does.Contain("abc1234"));
            Assert.That(r.Report, Does.Contain("| grid | halcyon | sl |"));
        }

        [Test]
        public void A_different_scenario_is_a_warning_and_the_scenario_option_makes_it_a_refusal()
        {
            Sig a = Walk(scenario: "walk-wall");
            Sig b = Walk(scenario: "walk-flat");
            CompareResult loose = Cmp.Run(a, b);
            Assert.That(loose.Warnings.Any(w => w.Contains("different scenarios")), Is.True);
            Assert.That(loose.ExitCode, Is.Not.EqualTo(2));
            CompareResult strict = Cmp.Run(a, b, scenario: "walk-wall");
            Assert.That(strict.ExitCode, Is.EqualTo(2));
            Assert.That(strict.Refusal, Does.Contain("scenario"));
            Assert.That(Cmp.Run(a, Walk(scenario: "walk-wall"), scenario: "walk-wall").ExitCode, Is.EqualTo(0));
            Assert.That(Cmp.Run(a, a, scenario: "not a label!").ExitCode, Is.EqualTo(2));
        }

        [Test]
        public void The_report_is_deterministic_and_ascii_and_carries_the_ranges_footer()
        {
            Sig a = Walk().Stream("in", "ChatFromSimulator", 5, 100, 400, 70).Stream("in", "ObjectProperties", 9, 200, 300, 90);
            Sig b = Walk(agentSize: 100).Stream("in", "ObjectProperties", 12, 200, 250, 95);
            string first = Cmp.Run(a, b).Report;
            string second = Cmp.Run(a, b).Report;
            Assert.That(second, Is.EqualTo(first));
            Assert.That(first.All(c => c < 128 && (c >= 32 || c == '\n')), Is.True);
            Assert.That(first, Does.Contain("by design"));
            Assert.That(first, Does.Contain("viewer behaviour"));
            Assert.That(first, Does.Contain("candidate defect"));
            Assert.That(first, Does.Contain("network"));
        }

        [Test]
        public void A_negative_time_step_is_counted_and_never_makes_a_negative_duration()
        {
            Sig s = new Sig { KeepOrder = true }.Pkt(100, "out", "AgentUpdate", 80, 0).Pkt(50, "out", "AgentUpdate", 80, 1).Pkt(200, "out", "AgentUpdate", 80, 2);
            CompareResult r = Cmp.Run(s, s);
            Assert.That(r.Warnings.Any(w => w.Contains("earlier than the one before")), Is.True);
            Assert.That(r.Report, Does.Not.Contain("-0."));
            Assert.That(r.ExitCode, Is.EqualTo(0));
        }

        [Test]
        public void A_signature_with_more_phases_than_the_limit_is_refused()
        {
            Sig s = new Sig();
            for (int i = 0; i < Thresholds.MaxPhases + 5; i++)
                s.Mark(i, "m" + i.ToString(CultureInfo.InvariantCulture));
            s.Pkt(1000, "out", "AgentUpdate", 80, 0);
            CompareResult r = Cmp.Run(s, Walk());
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Refusal, Does.Contain("phases"));
        }

        [Test]
        public void The_reader_counts_what_it_refuses_and_what_it_does_not_know()
        {
            string text = new Sig().Pkt(0, "out", "AgentUpdate", 80, 0).Raw("{\"k\":\"zzz\"}").Raw("[1,2]").Raw("{\"k\":\"pkt\",\"name\":\"a b\"}").Raw("not json").Text();
            ReadSummary s = SignatureReader.Stream(new StringReader(text), _ => { }, _ => { });
            Assert.That(s.Rejected, Is.EqualTo(3));
            Assert.That(s.UnknownKinds, Is.EqualTo(1));
            Assert.That(s.HeaderSeen, Is.True);
        }
    }
}
