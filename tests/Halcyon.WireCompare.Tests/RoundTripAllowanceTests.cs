using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// What the round trip does to a timing (brief 51 stage B review): a response time that a viewer measures holds the network once, so each side's own round trip is taken off before the two are compared (the server
    /// time); the difference of the two round trips was once added to the tolerance in both directions, which hid a server five times slower. A first occurrence is widened by the difference only where the message
    /// arrives, and never by more than <see cref="Thresholds.NetworkAllowanceCapMs"/>, with a warning when it would have been.
    /// </summary>
    [TestFixture]
    public class RoundTripAllowanceTests
    {
        private const string ChatPair = "ChatFromViewer -> ChatFromSimulator median";

        /// <summary>Twenty reliable AgentUpdates out, each acknowledged after <paramref name="rttMs"/>: the round trip.</summary>
        private static Sig Base(double rttMs, string scenario = "walk-wall", bool login = false)
        {
            Sig s = new Sig(scenario: scenario);
            if (login)
                s.Mark(0, "login-begin");
            for (int i = 0; i < 20; i++)
            {
                double t = 10 + i * 100;
                s.Pkt(t, "out", "AgentUpdate", 80, 10 + i, rel: true);
                s.Pkt(t + rttMs, "in", "PacketAck", 30, i, acked: new long[] { 10 + i });
            }

            return s;
        }

        private static Sig WithChat(Sig s, double responseMs)
        {
            for (int i = 0; i < 4; i++)
            {
                s.Pkt(5000 + i * 1000, "out", "ChatFromViewer", 60, 100 + i);
                s.Pkt(5000 + i * 1000 + responseMs, "in", "ChatFromSimulator", 70, 200 + i);
            }

            return s;
        }

        private static Finding Chat(CompareResult r)
        {
            return Cmp.Of(r, "Timing").SingleOrDefault(f => f.Subject == ChatPair);
        }

        [Test]
        public void A_server_five_times_slower_is_a_difference_though_the_other_side_has_the_slower_network()
        {
            // A: round trip 1 ms, answer in 250 ms: the server took 249. B: round trip 200 ms, answer in 250 ms: the server took 50. Widened by the difference of the round trips (199 ms) the pair read "same".
            CompareResult r = Cmp.Run(WithChat(Base(1), 250), WithChat(Base(200), 250));
            Finding chat = Chat(r);
            Assert.That(chat, Is.Not.Null);
            Assert.That(chat.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(chat.A, Is.EqualTo("249.0 ms"), "the time the server took, the round trip taken off");
            Assert.That(chat.B, Is.EqualTo("50.0 ms"));
            Assert.That(chat.Note, Does.Contain("250.0 ms").And.Contain("1.0 ms").And.Contain("200.0 ms"), "the measured response times and round trips are in the note");
        }

        [Test]
        public void The_same_server_behind_two_networks_is_not_a_difference_and_a_near_one_is_tolerable()
        {
            // Response 51 ms behind a 1 ms network and 250 ms behind a 200 ms one: the server took 50 on both. That is the network, not the grid.
            CompareResult same = Cmp.Run(WithChat(Base(1), 51), WithChat(Base(200), 250));
            Assert.That(Chat(same), Is.Null, "the same server time is not listed");
            // 61 behind 1 is 60; 250 behind 200 is 50: ten milliseconds apart, within the tolerance.
            Finding near = Chat(Cmp.Run(WithChat(Base(1), 61), WithChat(Base(200), 250)));
            Assert.That(near.Verdict, Is.EqualTo(Verdict.Tolerable));
        }

        [Test]
        public void A_time_that_never_left_the_viewer_has_no_round_trip_to_take_off()
        {
            // The region asks and the viewer answers: the time between is the viewer's own, and the network is not in it.
            Sig Handshake(double rtt)
            {
                Sig s = Base(rtt);
                for (int i = 0; i < 4; i++)
                {
                    s.Pkt(5000 + i * 1000, "in", "RegionHandshake", 300, 300 + i, rel: true);
                    s.Pkt(5000 + i * 1000 + 100, "out", "RegionHandshakeReply", 40, 400 + i, rel: true);
                }

                return s;
            }

            CompareResult r = Cmp.Run(Handshake(1), Handshake(200));
            Assert.That(Cmp.Of(r, "Timing").Where(f => f.Subject.StartsWith("RegionHandshake ->", StringComparison.Ordinal)), Is.Empty, "100 ms on both: the same");
        }

        [Test]
        public void A_round_trip_beyond_the_cap_is_not_taken_off_and_the_report_says_so()
        {
            // B's acknowledgements come 1e9 ms late (a huge gap). Taken off, B's server time would be nothing and A's real 100 ms a "difference" of the network's making; the raw 100 and 100 are the same.
            CompareResult r = Cmp.Run(WithChat(Base(20), 100), WithChat(Base(1e9), 100));
            Assert.That(Chat(r), Is.Null, "compared as measured: 100 ms and 100 ms");
            Assert.That(r.Warnings.Any(w => w.Contains("round trip") && w.Contains("1000 ms")), Is.True, string.Join("; ", r.Warnings));
            Assert.That(r.Report, Does.Contain("round trip").And.Contain("1000 ms"));
        }

        private static Sig LoginRun(double rttMs, string name, string dir, double atMs)
        {
            Sig s = Base(rttMs, "login-cold", login: true);
            s.Pkt(atMs, dir, name, 100, 900, rel: true);
            return s;
        }

        [Test]
        public void A_message_that_arrives_is_widened_by_the_difference_of_the_round_trips()
        {
            // RegionHandshake first arrives at 100 ms on A and 300 ms on B, whose network is 200 ms slower: the difference is the network's.
            CompareResult r = Cmp.Run(LoginRun(20, "RegionHandshake", "in", 100), LoginRun(220, "RegionHandshake", "in", 300));
            Finding f = Cmp.Of(r, "Sequence", "login-begin").SingleOrDefault(x => x.Subject == "RegionHandshake first occurrence");
            Assert.That(f, Is.Not.Null);
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Tolerable), "200 ms apart is beyond the tolerance alone (100 ms or half) and within it with the network's 200 ms");
        }

        [Test]
        public void A_message_the_viewer_sends_is_not_widened_because_no_network_is_in_when_it_sends_it()
        {
            // The viewer sent CompleteAgentMovement at 100 ms on A and at 300 ms on B: its own timing, whatever the network is.
            CompareResult r = Cmp.Run(LoginRun(20, "CompleteAgentMovement", "out", 100), LoginRun(220, "CompleteAgentMovement", "out", 300));
            Finding f = Cmp.Of(r, "Sequence", "login-begin").Single(x => x.Subject == "CompleteAgentMovement first occurrence");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
        }

        [Test]
        public void A_huge_gap_between_a_send_and_its_acknowledgement_widens_nothing_beyond_the_cap_and_is_warned_about()
        {
            // B's acknowledgements are 1e9 ms late. Widened by that difference every first occurrence would be "tolerable"; the cap holds it to 1000 ms and the report says it was held.
            CompareResult r = Cmp.Run(LoginRun(20, "RegionHandshake", "in", 100), LoginRun(1e9, "RegionHandshake", "in", 5100));
            Finding f = Cmp.Of(r, "Sequence", "login-begin").Single(x => x.Subject == "RegionHandshake first occurrence");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different), "5000 ms apart, and the most the network may excuse is 1000 ms");
            Assert.That(r.Warnings.Any(w => w.Contains("capped") && w.Contains("1000 ms")), Is.True, string.Join("; ", r.Warnings));
            Assert.That(r.Report, Does.Contain("capped"));

            // Just under the cap is not capped, and says nothing.
            CompareResult near = Cmp.Run(LoginRun(20, "RegionHandshake", "in", 100), LoginRun(520, "RegionHandshake", "in", 700));
            Assert.That(near.Warnings.Any(w => w.Contains("capped")), Is.False);
        }

        [Test]
        public void The_cap_is_a_named_threshold()
        {
            Assert.That(Thresholds.NetworkAllowanceCapMs, Is.EqualTo(1000));
            Assert.That(Thresholds.Table.Select(t => t.Name), Does.Contain("NetworkAllowanceCapMs"));
        }
    }
}
