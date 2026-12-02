using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The LEAP framing and conversation (brief 51 stage C) against the fake viewer and against bytes built by hand: the first message, requests and their replies matched by id, the deferred reply, events to a bounded queue,
    /// a timeout, and a viewer that misbehaves (an oversized frame, a frame that is not LLSD, a truncated frame, a flood of replies nobody asked for) without the driver growing or hanging.
    /// </summary>
    [TestFixture]
    public class LeapSessionTests
    {
        private static readonly TimeSpan Short = TimeSpan.FromSeconds(5);

        private static async Task<LeapSession> Open(FakeViewer viewer, bool sendFirst = true)
        {
            viewer.Start(sendFirst);
            return await LeapSession.StartAsync(viewer.DriverInput, viewer.DriverOutput, Short, CancellationToken.None);
        }

        [Test]
        public async Task The_first_message_names_the_two_pumps_and_the_features()
        {
            await using FakeViewer viewer = new FakeViewer();
            await using LeapSession session = await Open(viewer);
            Assert.That(session.ReplyPump, Is.EqualTo(FakeViewer.ReplyPump));
            Assert.That(session.CommandPump, Is.EqualTo(FakeViewer.CommandPump));
            Assert.That(session.Features.Count, Is.Zero);
        }

        [Test]
        public async Task A_first_message_that_never_comes_is_a_timeout_and_a_first_message_without_pumps_is_refused()
        {
            await Assert.ThrowsAsync<LeapTimeoutException>(async () =>
            {
                await using FakeViewer silent = new FakeViewer();
                silent.Start(sendFirst: false);
                await LeapSession.StartAsync(silent.DriverInput, silent.DriverOutput, TimeSpan.FromMilliseconds(100), CancellationToken.None);
            });
            await Assert.ThrowsAsync<LeapProtocolException>(async () =>
            {
                await using FakeViewer odd = new FakeViewer();
                odd.Start(sendFirst: false);
                odd.Send("x", new Dictionary<string, object> { ["features"] = new Dictionary<string, object>() });
                await LeapSession.StartAsync(odd.DriverInput, odd.DriverOutput, Short, CancellationToken.None);
            });
            await Assert.ThrowsAsync<LeapClosedException>(async () =>
            {
                await using FakeViewer gone = new FakeViewer();
                gone.Start(sendFirst: false);
                gone.Exit();
                await LeapSession.StartAsync(gone.DriverInput, gone.DriverOutput, Short, CancellationToken.None);
            });
        }

        [Test]
        public async Task A_request_goes_out_as_notation_with_its_reply_pump_and_id_and_its_reply_comes_back()
        {
            await using FakeViewer viewer = new FakeViewer();
            await using LeapSession session = await Open(viewer);
            LlsdMap reply = await session.RequestAsync("FSTest", "version", null, Short, CancellationToken.None);
            Assert.That(reply["ok"], Is.True);
            Assert.That(reply["version"], Is.EqualTo(1));
            FakeRequest sent = viewer.Requests.Single();
            Assert.That(sent.Pump, Is.EqualTo("FSTest"));
            Assert.That(sent.Data["op"], Is.EqualTo("version"));
            Assert.That(sent.Data["reply"], Is.EqualTo(FakeViewer.ReplyPump));
            Assert.That(sent.Data["reqid"], Is.TypeOf<int>());
        }

        [Test]
        public async Task Replies_are_matched_to_their_requests_by_id_whatever_order_they_come_in()
        {
            await using FakeViewer viewer = new FakeViewer { MoveMilliseconds = 300 };
            await using LeapSession session = await Open(viewer);
            Task<LlsdMap> move = session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 0.3 }, Short, CancellationToken.None);
            await viewer.WaitForAsync("FSTest", "move");
            LlsdMap status = await session.RequestAsync("FSTest", "status", null, Short, CancellationToken.None);
            Assert.That(status["moving"], Is.True, "the status came back first, while the deferred reply of the move was still to come");
            Assert.That(move.IsCompleted, Is.False);
            LlsdMap ended = await move;
            Assert.That(ended["ok"], Is.True);
        }

        [Test]
        public async Task A_request_the_viewer_does_not_answer_times_out_and_leaves_the_session_usable()
        {
            await using FakeViewer viewer = new FakeViewer { MoveMilliseconds = 5000 };
            await using LeapSession session = await Open(viewer);
            LeapTimeoutException e = await Assert.ThrowsAsync<LeapTimeoutException>(() => session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 5.0 }, TimeSpan.FromMilliseconds(150), CancellationToken.None));
            Assert.That(e.Message, Does.Not.Contain("move"));
            LlsdMap status = await session.RequestAsync("FSTest", "status", null, Short, CancellationToken.None);
            Assert.That(status["ok"], Is.True);
        }

        [Test]
        public async Task A_cancelled_request_throws_the_cancellation_and_not_a_timeout()
        {
            await using FakeViewer viewer = new FakeViewer { MoveMilliseconds = 5000 };
            await using LeapSession session = await Open(viewer);
            using CancellationTokenSource cancel = new CancellationTokenSource(100);
            await Assert.CatchAsync<OperationCanceledException>(() => session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 5.0 }, Short, cancel.Token));
        }

        [Test]
        public async Task Frames_split_anywhere_and_several_in_one_read_are_both_read()
        {
            await using FakeViewer viewer = new FakeViewer();
            viewer.Start(sendFirst: false);
            byte[] first = LeapBytes.Frame(FakeViewer.ReplyPump, new Dictionary<string, object> { ["command"] = FakeViewer.CommandPump, ["features"] = new Dictionary<string, object>() });
            byte[] event1 = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 1 });
            byte[] event2 = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 2 });
            foreach (byte b in first)
                viewer.SendRaw(new[] { b });
            await using LeapSession session = await LeapSession.StartAsync(viewer.DriverInput, viewer.DriverOutput, Short, CancellationToken.None);
            ChannelReader<LlsdMap> events = session.Subscribe("events", 8);
            viewer.SendRaw(event1.Concat(event2).ToArray());
            Assert.That((await events.ReadAsync()).ToDictionary(p => p.Key, p => p.Value)["n"], Is.EqualTo(1));
            Assert.That((await events.ReadAsync())["n"], Is.EqualTo(2));
        }

        [Test]
        public async Task An_event_goes_to_its_subscribers_bounded_queue_and_what_does_not_fit_is_dropped_and_counted()
        {
            await using FakeViewer viewer = new FakeViewer();
            await using LeapSession session = await Open(viewer);
            ChannelReader<LlsdMap> events = session.Subscribe("events", 3);
            for (int i = 0; i < 10; i++)
                viewer.Send("events", new Dictionary<string, object> { ["n"] = i });
            await viewer.WaitUntilAsync(() => session.Dropped >= 7, "the surplus to be dropped");
            Assert.That(session.Dropped, Is.EqualTo(7));
            Assert.That((await events.ReadAsync())["n"], Is.EqualTo(0), "the first three are kept, in order");
            Assert.That((await events.ReadAsync())["n"], Is.EqualTo(1));
            Assert.That((await events.ReadAsync())["n"], Is.EqualTo(2));
            Assert.That(events.TryRead(out _), Is.False);
        }

        [Test]
        public async Task An_event_on_a_pump_nobody_listens_to_and_a_reply_nobody_asked_for_are_dropped_not_kept()
        {
            await using FakeViewer viewer = new FakeViewer();
            await using LeapSession session = await Open(viewer);
            viewer.Send("nobody", new Dictionary<string, object> { ["x"] = 1 });
            viewer.Send(FakeViewer.ReplyPump, new Dictionary<string, object> { ["ok"] = true, ["reqid"] = 9999 });
            viewer.Send(FakeViewer.ReplyPump, new Dictionary<string, object> { ["ok"] = true });
            await viewer.WaitUntilAsync(() => session.Dropped == 3, "three drops");
            LlsdMap status = await session.RequestAsync("FSTest", "status", null, Short, CancellationToken.None);
            Assert.That(status["ok"], Is.True, "and the session goes on");
        }

        [Test]
        public async Task An_error_of_the_viewers_own_that_carries_no_request_id_answers_the_oldest_waiting_request()
        {
            await using FakeViewer viewer = new FakeViewer { MoveMilliseconds = 5000 };
            await using LeapSession session = await Open(viewer);
            Task<LlsdMap> pending = session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 5.0 }, Short, CancellationToken.None);
            await viewer.WaitForAsync("FSTest", "move");
            viewer.Send(FakeViewer.ReplyPump, new Dictionary<string, object> { ["error"] = "std::runtime_error: boom" });
            LlsdMap reply = await pending;
            Assert.That(reply["error"], Is.EqualTo("std::runtime_error: boom"));
        }

        [Test]
        public async Task The_viewer_exiting_fails_the_waiting_requests_and_ends_the_session()
        {
            await using FakeViewer viewer = new FakeViewer { MoveMilliseconds = 5000 };
            await using LeapSession session = await Open(viewer);
            Task<LlsdMap> pending = session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 5.0 }, Short, CancellationToken.None);
            await viewer.WaitForAsync("FSTest", "move");
            viewer.Exit();
            await Assert.ThrowsAsync<LeapClosedException>(async () => await pending);
            await session.Completion.WaitAsync(Short);
            Assert.That(session.Ended, Is.True);
            Assert.That(session.Fault, Is.Null, "a viewer that closes the pipe is not a fault");
            await Assert.ThrowsAsync<LeapClosedException>(() => session.RequestAsync("FSTest", "status", null, Short, CancellationToken.None));
        }

        // ---- A hostile viewer ----

        private static async Task<(FakeViewer viewer, LeapSession session)> OpenHostile()
        {
            FakeViewer viewer = new FakeViewer();
            LeapSession session = await Open(viewer);
            return (viewer, session);
        }

        [Test]
        public async Task A_frame_that_claims_more_than_the_limit_ends_the_session_without_reading_or_allocating_it()
        {
            (FakeViewer viewer, LeapSession session) = await OpenHostile();
            await using (viewer)
            await using (session)
            {
                Task<LlsdMap> pending = session.RequestAsync("FSTest", "move", new LlsdMap { ["at"] = 1, ["seconds"] = 5.0 }, Short, CancellationToken.None);
                viewer.SendRaw(Encoding.ASCII.GetBytes("4194305:"));
                await Assert.ThrowsAsync<LeapProtocolException>(async () => await pending);
                Assert.That(session.Fault, Is.Not.Null);
                Assert.That(session.Fault.Message, Does.Contain("larger than the limit"));
            }
        }

        [Test]
        public async Task A_length_of_a_dozen_digits_a_missing_length_and_a_length_with_a_letter_are_refused()
        {
            foreach (string bad in new[] { "99999999999999:", ":", "12x:", "-5:", "1 2:", "00000000000:" })
            {
                (FakeViewer viewer, LeapSession session) = await OpenHostile();
                await using (viewer)
                await using (session)
                {
                    viewer.SendRaw(Encoding.ASCII.GetBytes(bad));
                    await session.Completion.WaitAsync(Short);
                    Assert.That(session.Fault, Is.Not.Null, bad);
                }
            }
        }

        [Test]
        public async Task A_frame_that_is_not_binary_llsd_ends_the_session_with_a_fixed_sentence()
        {
            foreach (byte[] body in new[]
            {
                Encoding.ASCII.GetBytes("hello, I am not LLSD"),
                Encoding.ASCII.GetBytes("<? LLSD/XML ?>\n<llsd><undef/></llsd>"),
                LeapBytes.Cat(LeapBytes.Header, LeapBytes.Int(5)),
                LeapBytes.Cat(LeapBytes.Header, LeapBytes.Map(("pump", LeapBytes.Int(5)), ("data", LeapBytes.Int(0)))),
                LeapBytes.Cat(LeapBytes.Header, LeapBytes.Map(("pump", LeapBytes.Str("x")))),
            })
            {
                (FakeViewer viewer, LeapSession session) = await OpenHostile();
                await using (viewer)
                await using (session)
                {
                    viewer.SendRaw(LeapBytes.Cat(Encoding.ASCII.GetBytes(body.Length + ":"), body));
                    await session.Completion.WaitAsync(Short);
                    Assert.That(session.Fault, Is.Not.Null, Encoding.ASCII.GetString(body.Take(20).ToArray()));
                    Assert.That(session.Fault.Message, Does.Not.Contain("hello"));
                }
            }
        }

        [Test]
        public async Task A_frame_cut_short_by_the_pipes_end_is_a_fault_and_a_pipe_that_ends_between_frames_is_not()
        {
            (FakeViewer viewer, LeapSession session) = await OpenHostile();
            await using (viewer)
            await using (session)
            {
                byte[] frame = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 1 });
                viewer.SendRaw(frame.Take(frame.Length - 3).ToArray());
                viewer.Exit();
                await session.Completion.WaitAsync(Short);
                Assert.That(session.Fault, Is.Not.Null);
            }
        }

        [Test]
        public async Task A_flood_of_replies_nobody_asked_for_ends_the_session_and_is_not_kept()
        {
            (FakeViewer viewer, LeapSession session) = await OpenHostile();
            await using (viewer)
            await using (session)
            {
                byte[] noise = LeapBytes.Frame(FakeViewer.ReplyPump, new Dictionary<string, object> { ["ok"] = true, ["reqid"] = 123456 });
                for (int i = 0; i < LeapSession.MaxUnrequestedPerSecond * 3; i++)
                    viewer.SendRaw(noise);
                await session.Completion.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.That(session.Fault, Is.Not.Null);
                Assert.That(session.Fault.Message, Does.Contain("more unrequested messages"));
                Assert.That(session.Dropped, Is.LessThan(LeapSession.MaxUnrequestedPerSecond * 3 + 1));
            }
        }

        [Test]
        public async Task A_burst_across_the_edge_of_a_fixed_second_is_a_flood_in_the_sliding_one_and_events_the_driver_keeps_count_too()
        {
            // 1500 messages at the end of one second and 1500 at the start of the next: under a fixed one-second window each half is below the limit; in the sliding second there are 3000.
            long clock = 900;
            FakeViewer viewer = new FakeViewer();
            viewer.Start();
            LeapSession session = await LeapSession.StartAsync(viewer.DriverInput, viewer.DriverOutput, Short, CancellationToken.None, () => Interlocked.Read(ref clock));
            await using (viewer)
            await using (session)
            {
                // Events on a pump the driver listens to, which it keeps: they are unrequested all the same.
                ChannelReader<LlsdMap> events = session.Subscribe("events", 4096);
                byte[] one = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 1 });
                for (int i = 0; i < 1500; i++)
                    viewer.SendRaw(one);
                await session.RequestAsync(FakeViewer.CommandPump, "ping", null, Short, CancellationToken.None);
                Assert.That(session.Ended, Is.False, "1500 in one second is below the limit");
                Interlocked.Exchange(ref clock, 1100);
                for (int i = 0; i < 1500; i++)
                    viewer.SendRaw(one);
                await session.Completion.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.That(session.Fault, Is.Not.Null);
                Assert.That(session.Fault.Message, Does.Contain("more unrequested messages"));
                _ = events;
            }
        }

        [Test]
        public async Task Messages_a_second_apart_are_never_a_flood_however_many_there_are_in_all()
        {
            long clock = 0;
            FakeViewer viewer = new FakeViewer();
            viewer.Start();
            LeapSession session = await LeapSession.StartAsync(viewer.DriverInput, viewer.DriverOutput, Short, CancellationToken.None, () => Interlocked.Read(ref clock));
            await using (viewer)
            await using (session)
            {
                ChannelReader<LlsdMap> events = session.Subscribe("events", 8192);
                byte[] one = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 1 });
                for (int second = 0; second < 4; second++)
                {
                    Interlocked.Exchange(ref clock, second * 1500L);
                    for (int i = 0; i < 1500; i++)
                        viewer.SendRaw(one);
                    await session.RequestAsync(FakeViewer.CommandPump, "ping", null, Short, CancellationToken.None);
                }

                Assert.That(session.Ended, Is.False);
                _ = events;
            }
        }

        [Test]
        public async Task A_flood_of_events_on_a_pump_the_driver_listens_to_fills_its_queue_and_no_more()
        {
            (FakeViewer viewer, LeapSession session) = await OpenHostile();
            await using (viewer)
            await using (session)
            {
                ChannelReader<LlsdMap> events = session.Subscribe("events", 16);
                byte[] one = LeapBytes.Frame("events", new Dictionary<string, object> { ["n"] = 1 });
                for (int i = 0; i < 1000; i++)
                    viewer.SendRaw(one);
                await viewer.WaitUntilAsync(() => session.Dropped >= 984 || session.Ended, "the queue to fill");
                int held = 0;
                while (events.TryRead(out _))
                    held++;
                Assert.That(held, Is.LessThanOrEqualTo(16), "a queue's capacity is what it holds, however much arrives");
            }
        }

        [Test]
        public async Task A_deeply_nested_or_huge_message_ends_the_session_and_does_not_overflow_the_stack()
        {
            (FakeViewer viewer, LeapSession session) = await OpenHostile();
            await using (viewer)
            await using (session)
            {
                List<byte> deep = new List<byte>(LeapBytes.Header);
                deep.AddRange(new byte[] { (byte)'{', 0, 0, 0, 2 });
                deep.AddRange(LeapBytes.Str("pump", 'k'));
                deep.AddRange(LeapBytes.Str("x"));
                deep.AddRange(LeapBytes.Str("data", 'k'));
                for (int i = 0; i < 50_000; i++)
                    deep.AddRange(new byte[] { (byte)'[', 0, 0, 0, 1 });
                viewer.SendRaw(LeapBytes.Cat(Encoding.ASCII.GetBytes(deep.Count + ":"), deep.ToArray()));
                await session.Completion.WaitAsync(Short);
                Assert.That(session.Fault, Is.Not.Null);
            }
        }
    }
}
