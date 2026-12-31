// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using NUnit.Framework;

namespace Halcyon.Region.Tests.ClientStack
{
    /// <summary>
    /// The wait of the region being left (docs/crossings.md, "Where <c>prepare</c> goes"): <see cref="LLClientView.PauseUpdatesAndFlush"/> returns as soon as the circuit's task queue holds nothing, and otherwise asks the outgoing
    /// side for a queue-empty pass at once, instead of waiting for the next one of <c>MIN_CALLBACK_MS</c> (30 ms). The view and its circuit are built without a socket or a scene (a view needs a UDP server to be built the
    /// usual way, which none of this touches): no queue-empty callback ever fires in these tests unless a test fires it, so a pause that waits for one runs into the 3 second timeout.
    /// </summary>
    [TestFixture]
    public class PauseUpdatesAndFlushTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        /// <summary>Much longer than anything the fast path takes, much shorter than the pause's 3 second timeout.</summary>
        private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(750);

        /// <summary>For a callback that nothing else would run: the thread pool of a loaded machine may take seconds to come to it.</summary>
        private static readonly TimeSpan ThreadPoolPatience = TimeSpan.FromSeconds(30);

        private FireAndForgetMethod savedMethod;
        private LLClientView view;
        private LLUDPClient circuit;

        [SetUp]
        public void SetUp()
        {
            savedMethod = Util.FireAndForgetMethod;
            Util.FireAndForgetMethod = FireAndForgetMethod.QueueUserWorkItem;

            circuit = (LLUDPClient)RuntimeHelpers.GetUninitializedObject(typeof(LLUDPClient));
            Set(circuit, "m_packetOutboxes", NewOutboxes());
            Set(circuit, "m_nextPackets", new OutgoingPacket[LLUDPClient.THROTTLE_CATEGORY_COUNT]);
            Set(circuit, "m_nextOnQueueEmpty", Environment.TickCount & int.MaxValue); // a callback is due

            view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            Set(view, "m_udpClient", circuit);
            Set(view, "m_avatarTerseUpdates", new C5.HashedLinkedList<LibreMetaverse.Packets.ImprovedTerseObjectUpdatePacket.ObjectDataBlock>());
        }

        [TearDown]
        public void TearDown()
        {
            Util.FireAndForgetMethod = savedMethod;
        }

        private static LocklessQueue<OutgoingPacket>[] NewOutboxes()
        {
            LocklessQueue<OutgoingPacket>[] outboxes = new LocklessQueue<OutgoingPacket>[LLUDPClient.THROTTLE_CATEGORY_COUNT];
            for (int i = 0; i < outboxes.Length; i++)
                outboxes[i] = new LocklessQueue<OutgoingPacket>();
            return outboxes;
        }

        private static void Set(object target, string field, object value)
        {
            target.GetType().GetField(field, Instance).SetValue(target, value);
        }

        private static T Get<T>(object target, string field)
        {
            return (T)target.GetType().GetField(field, Instance).GetValue(target);
        }

        private LocklessQueue<OutgoingPacket> TaskOutbox
        {
            get { return Get<LocklessQueue<OutgoingPacket>[]>(circuit, "m_packetOutboxes")[(int)ThrottleOutPacketType.Task]; }
        }

        private static OutgoingPacket SomePacket()
        {
            return (OutgoingPacket)RuntimeHelpers.GetUninitializedObject(typeof(OutgoingPacket));
        }

        private static bool CompletesWithin(Task task, TimeSpan time)
        {
            return task.Wait(time);
        }

        /// <summary>What the outgoing loop does when the Task queue is empty: <c>LLUDPClient.BeginFireQueueEmpty</c>, and then the view's callback.</summary>
        private void FireQueueEmpty(ThrottleOutPacketTypeFlags categories)
        {
            typeof(LLClientView).GetMethod("EmptyQueueProcessUpdates", Instance).Invoke(view, new object[] { categories });
        }

        [Test]
        public void ANothingQueuedPauseDoesNotWaitForTheNextQueueEmptyCallback()
        {
            Task flushed = view.PauseUpdatesAndFlush();

            Assert.That(CompletesWithin(flushed, Patience), Is.True, "the task queue held nothing, so there was nothing to wait for");
        }

        [Test]
        public void APauseWithPacketsStillInTheTaskQueueWaitsUntilTheyAreSentAndThenForNoTimer()
        {
            TaskOutbox.Enqueue(SomePacket());

            Task flushed = view.PauseUpdatesAndFlush();

            Assert.That(CompletesWithin(flushed, TimeSpan.FromMilliseconds(200)), Is.False, "a packet queued before the pause has not gone out yet");

            // the outgoing loop sends it, finds the queue empty and fires the callback (the request below is what makes that immediate)
            TaskOutbox.Dequeue(out OutgoingPacket sent);
            FireQueueEmpty(ThrottleOutPacketTypeFlags.Task);

            Assert.That(CompletesWithin(flushed, Patience), Is.True, "the callback after the queue emptied releases the pause");
        }

        [Test]
        public void APacketHeldBackForTheThrottleCountsAsStillQueued()
        {
            Get<OutgoingPacket[]>(circuit, "m_nextPackets")[(int)ThrottleOutPacketType.Task] = SomePacket();

            Task flushed = view.PauseUpdatesAndFlush();

            Assert.That(CompletesWithin(flushed, TimeSpan.FromMilliseconds(200)), Is.False);
        }

        [Test]
        public void ACallbackAlreadyRunningWhenTheViewIsPausedIsWaitedFor()
        {
            // 0 is "FireQueueEmpty is running": it may be about to queue packets, so an empty queue proves nothing yet
            Set(circuit, "m_nextOnQueueEmpty", 0);

            Task flushed = view.PauseUpdatesAndFlush();

            Assert.That(CompletesWithin(flushed, TimeSpan.FromMilliseconds(200)), Is.False);

            FireQueueEmpty(ThrottleOutPacketTypeFlags.Task);

            Assert.That(CompletesWithin(flushed, Patience), Is.True);
        }

        [Test]
        public void APauseThatWaitsAsksTheCircuitForAQueueEmptyPassAtOnce()
        {
            int fired = 0;
            circuit.OnQueueEmpty += categories => Interlocked.Increment(ref fired);
            TaskOutbox.Enqueue(SomePacket());

            _ = view.PauseUpdatesAndFlush();

            // the last callback ran just now: without the request the next one is 30 ms away
            Set(circuit, "m_nextOnQueueEmpty", (Environment.TickCount & int.MaxValue) + 30);
            TaskOutbox.Dequeue(out OutgoingPacket sent);
            InvokeBeginFireQueueEmpty(ThrottleOutPacketTypeFlags.Task);

            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref fired) == 1, ThreadPoolPatience), Is.True, "the pause's request fires the callback before its interval is over");
        }

        [Test]
        public void ARequestIsNotSpentOnACallbackThatDoesNotCoverTheTaskQueue()
        {
            int fired = 0;
            circuit.OnQueueEmpty += categories => Interlocked.Increment(ref fired);
            TaskOutbox.Enqueue(SomePacket());
            _ = view.PauseUpdatesAndFlush();
            Set(circuit, "m_nextOnQueueEmpty", (Environment.TickCount & int.MaxValue) + 30);

            InvokeBeginFireQueueEmpty(ThrottleOutPacketTypeFlags.Texture);
            Thread.Sleep(100);
            Assert.That(Volatile.Read(ref fired), Is.EqualTo(0), "a queue that is not the Task queue is not asked for early");

            InvokeBeginFireQueueEmpty(ThrottleOutPacketTypeFlags.Task);
            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref fired) == 1, ThreadPoolPatience), Is.True, "the request is still there for the Task queue");
        }

        [Test]
        public void WithNoRequestTheCallbackKeepsItsThirtyMillisecondInterval()
        {
            int fired = 0;
            circuit.OnQueueEmpty += categories => Interlocked.Increment(ref fired);
            Set(circuit, "m_nextOnQueueEmpty", (Environment.TickCount & int.MaxValue) + 10000);

            InvokeBeginFireQueueEmpty(ThrottleOutPacketTypeFlags.Task);
            Thread.Sleep(100);

            Assert.That(Volatile.Read(ref fired), Is.EqualTo(0), "the interval paces prim updates for every viewer and is unchanged");
        }

        [Test]
        public void ResumingAfterTheFastPathLeavesTheViewAbleToPauseAgain()
        {
            Assert.That(CompletesWithin(view.PauseUpdatesAndFlush(), Patience), Is.True);

            view.ResumeUpdates(null);
            Assert.That(Get<int>(view, "_updatesPaused"), Is.EqualTo(0));

            Assert.That(CompletesWithin(view.PauseUpdatesAndFlush(), Patience), Is.True, "a second crossing of the same circuit");
        }

        private void InvokeBeginFireQueueEmpty(ThrottleOutPacketTypeFlags categories)
        {
            typeof(LLUDPClient).GetMethod("BeginFireQueueEmpty", Instance).Invoke(circuit, new object[] { categories });
        }
    }
}
