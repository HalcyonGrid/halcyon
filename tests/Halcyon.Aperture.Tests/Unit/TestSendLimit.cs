using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Chattel.Stratus;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Unit {
	/// <summary>
	/// The server's send limit ([Server] MaxSendBytesPerSecond, ADR aperture/0001): shared round-robin between the capabilities that are sending, and within
	/// a capability given to its oldest reply first, in small pieces taken in turn. Replies are written as Kestrel writes them (<see cref="AssetReply"/> on an
	/// <see cref="HttpContext"/>), on a clock the test moves.
	/// </summary>
	[TestFixture]
	public class TestSendLimit {
		private const int PIECE = 16 * 1024;

		private ManualClock _clock;
		private CapAdministration _caps;
		private IServiceProvider _services;

		[SetUp]
		public void SetUp() {
			_clock = new ManualClock();
		}

		private void Server(long bytesPerSecond) {
			var options = new ApertureOptions { AdminToken = "t", Clock = _clock, MaxSendBytesPerSecond = bytesPerSecond };
			_caps = new CapAdministration(options, null);
			_services = new ServiceCollection().AddSingleton(options).AddSingleton(_caps).BuildServiceProvider();
		}

		private Guid Cap() {
			var id = Guid.NewGuid();
			_caps.AddCap("t", id);
			return id;
		}

		/// <summary>Answers a viewer's request for a mesh of <paramref name="size"/> bytes on <paramref name="cap"/>, into <paramref name="body"/>.</summary>
		private Task Send(Guid cap, int size, Stream body = null, CancellationToken aborted = default) {
			var asset = new StratusAsset { Id = Guid.NewGuid(), Type = 49, Data = new byte[size] };
			var context = new DefaultHttpContext { RequestServices = _services, RequestAborted = aborted };
			context.Response.Body = body ?? new MemoryStream();
			return AssetReply.Create(cap, asset, null, false, ApertureMetrics.Mesh).ExecuteAsync(context);
		}

		/// <summary>
		/// Until <paramref name="done"/>: waits until every reply that is sending (<paramref name="sending"/>) is waiting for a turn (a turn's continuation, and
		/// the next request for a turn, run on the thread pool, and the clock must not move while one is on its way), then moves the clock to the next timer.
		/// </summary>
		private async Task Drive(Func<bool> done, Func<int> sending) {
			var guard = DateTime.UtcNow.AddSeconds(60);

			while (!done()) {
				await Settle(sending, guard);

				if (!done()) {
					_clock.AdvanceToNextTimer();
				}
			}
		}

		private async Task Settle(Func<int> sending, DateTime guard) {
			while (_caps.SendLimit.Waiting != sending()) {
				Assert.Less(DateTime.UtcNow, guard, "the replies never all came to wait for a turn");
				await Task.Delay(1);
			}
		}

		/// <summary>The part of the response that writes the body, over a pipe that the test reads as the connection would.</summary>
		private sealed class PipedBody : IHttpResponseBodyFeature {
			public PipedBody(PipeWriter writer) => Writer = writer;

			public PipeWriter Writer { get; }

			public Stream Stream => Writer.AsStream();

			public void DisableBuffering() { }

			public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

			public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) => throw new NotSupportedException();

			public Task CompleteAsync() => Task.CompletedTask;
		}

		/// <summary>
		/// A reply with no send limit is one write of the whole body. The pipe holds that write open, as a connection does that has taken only a part, until the viewer goes: whatever a
		/// machine's sockets take in one go, the end of the connection is what ends the write.
		/// </summary>
		[Test]
		public async Task AReplyWhoseConnectionEndsDuringItsWriteIsCountedAsAbortedAndItsBytesAsNotSent() {
			Server(0);
			using var requests = new MetricCollector<long>(null, ApertureMetrics.MeterName, "halcyon.aperture.requests");
			using var sent = new MetricCollector<long>(null, ApertureMetrics.MeterName, "halcyon.aperture.sent");
			var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64 * 1024, resumeWriterThreshold: 32 * 1024, useSynchronizationContext: false));
			var context = new DefaultHttpContext { RequestServices = _services };
			context.Features.Set<IHttpResponseBodyFeature>(new PipedBody(pipe.Writer));
			var asset = new StratusAsset { Id = Guid.NewGuid(), Type = 49, Data = new byte[1024 * 1024] };

			var send = AssetReply.Create(Cap(), asset, null, false, ApertureMetrics.Mesh).ExecuteAsync(context);
			var part = await pipe.Reader.ReadAsync();
			pipe.Reader.AdvanceTo(part.Buffer.GetPosition(4096));
			Assert.That(send.IsCompleted, Is.False, "the connection has taken 4 KiB of the body");
			await pipe.Reader.CompleteAsync(); // what the server does with the body of a connection that ended

			await send.WaitAsync(TimeSpan.FromSeconds(30));
			Assert.That(requests.GetMeasurementSnapshot().Select(m => (string)m.Tags["halcyon.outcome"]), Is.EqualTo(new[] { ApertureMetrics.Aborted }));
			Assert.That(sent.GetMeasurementSnapshot(), Is.Empty);
		}

		private static int Running(params Task[] sends) => sends.Count(send => !send.IsCompleted);

		/// <summary>
		/// Takes every write and remembers the size of each write the reply made: the response's pipe writes what one write gave it to the stream, in buffers
		/// of its own, and then flushes.
		/// </summary>
		private sealed class RecordingStream : MemoryStream {
			public readonly List<int> Writes = new List<int>();
			private int _sinceFlush;

			public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
				Interlocked.Add(ref _sinceFlush, buffer.Length);
				return base.WriteAsync(buffer, cancellationToken);
			}

			public override Task FlushAsync(CancellationToken cancellationToken) {
				var written = Interlocked.Exchange(ref _sinceFlush, 0);
				if (written > 0) {
					lock (Writes) {
						Writes.Add(written);
					}
				}

				return base.FlushAsync(cancellationToken);
			}
		}

		/// <summary>A viewer that has stopped reading: a write never completes until the viewer hangs up.</summary>
		private sealed class StalledStream : MemoryStream {
			public int Writes;

			public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
				Interlocked.Increment(ref Writes);
				await Task.Delay(Timeout.Infinite, cancellationToken);
			}
		}

		[Test]
		public async Task ALargeReplyAmongAStreamOfSmallOnesFinishesInItsFairShare() {
			const long limit = 200000;
			Server(limit);
			var large = Cap();
			var small = Cap();
			TimeSpan? largeDone = null;
			var smallDone = 0;

			var largeSend = Send(large, 520000).ContinueWith(_ => largeDone = _clock.Elapsed, TaskContinuationOptions.ExecuteSynchronously);

			// The small ones: four at a time, a new one as each finishes, at sizes that are not a whole number of pieces.
			async Task Stream() {
				while (largeDone == null) {
					await Send(small, 20000);
					Interlocked.Increment(ref smallDone);
				}
			}
			var streams = Enumerable.Range(0, 4).Select(_ => Stream()).ToArray();

			// Sending: the large reply until it is done, and each stream of small ones until it stops (between two of its replies it is about to ask again).
			int sending() => (largeDone == null ? 1 : 0) + Running(streams);
			await Drive(() => largeDone != null, sending);
			await Drive(() => streams.All(stream => stream.IsCompleted), sending);
			await largeSend;

			// Two capabilities are sending, so each has half the limit, however many replies the other has at once.
			var fair = TimeSpan.FromSeconds(520000.0 / (limit / 2.0));
			Assert.That(largeDone.Value, Is.GreaterThan(fair * 0.85).And.LessThan(fair * 1.15));
			Assert.That(smallDone, Is.GreaterThanOrEqualTo(20), "the small ones went on arriving meanwhile, with the other half");
		}

		/// <summary>
		/// One large reply on each capability in <paramref name="caps"/>, each followed on its capability by a steady stream of small ones (two at a time, a
		/// new one as each finishes); returns when each large reply finished.
		/// </summary>
		private async Task<TimeSpan[]> LargeFirstThenSmallOnes(long limit, int caps) {
			Server(limit);
			var ids = Enumerable.Range(0, caps).Select(_ => Cap()).ToArray();
			var largeDone = new TimeSpan?[caps];
			var smallDone = 0;

			// The large replies first: each has asked for its next turn before any small one asks.
			var largeSends = Enumerable.Range(0, caps).Select(i => Send(ids[i], 520000).ContinueWith(_ => largeDone[i] = _clock.Elapsed, TaskContinuationOptions.ExecuteSynchronously)).ToArray();
			await Settle(() => Running(largeSends), DateTime.UtcNow.AddSeconds(60));

			async Task Stream(int i) {
				while (largeDone.Any(done => done == null)) {
					await Send(ids[i], 20000);
					Interlocked.Increment(ref smallDone);
				}
			}
			var streams = Enumerable.Range(0, caps).SelectMany(i => new[] { Stream(i), Stream(i) }).ToArray();

			int sending() => Running(largeSends) + Running(streams);
			await Drive(() => largeDone.All(done => done != null), sending);
			await Drive(() => streams.All(stream => stream.IsCompleted), sending);
			await Task.WhenAll(largeSends);

			return largeDone.Select(done => done.Value).ToArray();
		}

		[Test]
		public async Task ACapabilitysOldestReplyIsSentFirst() {
			const long limit = 200000;

			var largeDone = await LargeFirstThenSmallOnes(limit, 1);

			// The small replies came after it, so they wait behind it: the large one has the whole limit, however many small ones the viewer opens.
			var alone = TimeSpan.FromSeconds(520000.0 / limit);
			Assert.That(largeDone[0], Is.GreaterThan(alone * 0.85).And.LessThan(alone * 1.15));
		}

		[Test]
		public async Task EachCapabilitysOldestReplyIsSentFirstWithinItsShare() {
			const long limit = 200000;

			var largeDone = await LargeFirstThenSmallOnes(limit, 2);

			// Two capabilities: each has half the limit, and within it the large reply that came first.
			var half = TimeSpan.FromSeconds(2 * 520000.0 / limit);
			foreach (var done in largeDone) {
				Assert.That(done, Is.GreaterThan(half * 0.85).And.LessThan(half * 1.15));
			}
		}

		[Test]
		public async Task ALimitedReplyIsWrittenInPiecesOfAtMost16KiB() {
			Server(1000000);
			var body = new RecordingStream();

			var send = Send(Cap(), 520000, body);
			await Drive(() => send.IsCompleted, () => Running(send));
			await send;

			Assert.That(body.Length, Is.EqualTo(520000));
			Assert.That(body.Writes.Max(), Is.LessThanOrEqualTo(PIECE));
		}

		[Test]
		public async Task AViewerThatStopsReadingDoesNotHoldUpTheOthers() {
			const long limit = 100000;
			Server(limit);
			using var hangUp = new CancellationTokenSource();
			var stalled = new StalledStream();

			var stuck = Send(Cap(), 500000, stalled, hangUp.Token);
			var other = Send(Cap(), 200000);
			await Drive(() => other.IsCompleted, () => Running(other)); // the stalled one waits on its viewer, not for a turn
			await other;

			Assert.That(stalled.Writes, Is.EqualTo(1), "the stalled reply had its first piece and is waiting on the viewer, not on a turn");
			// The other has nearly the whole limit: all but the one piece the stalled reply took.
			Assert.That(_clock.Elapsed, Is.GreaterThan(TimeSpan.FromSeconds(1.5)).And.LessThan(TimeSpan.FromSeconds(2.3)));
			Assert.That(stuck.IsCompleted, Is.False);

			hangUp.Cancel();
			await stuck.WaitAsync(TimeSpan.FromSeconds(10));
		}

		[Test]
		public async Task AViewerThatHangsUpGivesItsTurnBackAtOnce() {
			Server(10000);
			using var hangUp = new CancellationTokenSource();

			var leaving = Send(Cap(), 100000, aborted: hangUp.Token);
			await Settle(() => 1, DateTime.UtcNow.AddSeconds(60));
			Assert.That(leaving.IsCompleted, Is.False, "it is waiting for a turn");
			var before = _clock.Elapsed;

			hangUp.Cancel();
			await leaving.WaitAsync(TimeSpan.FromSeconds(10));

			Assert.That(_clock.Elapsed, Is.EqualTo(before), "it left without waiting for its turn");
			Assert.That(_clock.PendingTimers, Is.EqualTo(0), "and nobody waits for a turn it would have had");

			var next = Send(Cap(), 10000);
			await Drive(() => next.IsCompleted, () => Running(next));
			Assert.That(_clock.Elapsed - before, Is.LessThan(TimeSpan.FromSeconds(1.1)), "the next viewer has the whole limit");
		}

		[Test]
		public async Task TheOldestReplyThatHangsUpLetsTheNextOfItsCapabilityGoAtOnce() {
			Server(10000);
			var cap = Cap();
			using var hangUp = new CancellationTokenSource();

			// The oldest reply has its first piece and waits at the head of its capability for the next; a newer one waits behind it.
			var leaving = Send(cap, 100000, aborted: hangUp.Token);
			await Settle(() => 1, DateTime.UtcNow.AddSeconds(60));
			var next = Send(cap, 10000);
			await Settle(() => 2, DateTime.UtcNow.AddSeconds(60));
			var before = _clock.Elapsed;

			hangUp.Cancel();
			await leaving.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.That(_clock.Elapsed, Is.EqualTo(before), "it left without waiting for its turn");

			await Drive(() => next.IsCompleted, () => Running(next));
			Assert.That(_clock.Elapsed - before, Is.LessThan(TimeSpan.FromSeconds(1.1)), "the next reply of the capability had the turn at once");
		}

		[Test]
		public async Task TheSegmentsOfAMultipartReplyAreWrittenInOrderUnderTheOneLimit() {
			Server(1000);
			var body = new RecordingStream();
			var data = new byte[3000];
			new Random(1).NextBytes(data);
			var segments = new[] { new ReadOnlyMemory<byte>(data, 0, 1500), new ReadOnlyMemory<byte>(data, 1500, 1500) };

			var writer = PipeWriter.Create(body);
			var send = ThrottledBody.WriteAsync(writer, segments, _caps.SendLimit, Cap(), CancellationToken.None);
			await Drive(() => send.IsCompleted, () => Running(send));
			Assert.That(await send, Is.True);

			CollectionAssert.AreEqual(data, body.ToArray());
			// A piece and 50 ms worth go at once; the rest at 1,000 bytes a second.
			Assert.That(_clock.Elapsed, Is.EqualTo(TimeSpan.Zero), "3,000 bytes are within what goes at once");

			var more = ThrottledBody.WriteAsync(writer, new[] { new ReadOnlyMemory<byte>(new byte[20000]) }, _caps.SendLimit, Cap(), CancellationToken.None);
			await Drive(() => more.IsCompleted, () => Running(more));
			Assert.That(_clock.Elapsed.TotalSeconds, Is.EqualTo((20000 + 3000 - (PIECE + 50)) / 1000.0).Within(0.01));
		}

		[Test]
		public async Task WithNoLimitAReplyIsWrittenStraightOut() {
			Server(0);
			var body = new RecordingStream();

			await Send(Cap(), 5000000, body);

			Assert.That(body.Length, Is.EqualTo(5000000));
			Assert.That(body.Writes.Count, Is.EqualTo(1));
			Assert.That(_clock.Elapsed, Is.EqualTo(TimeSpan.Zero));
			Assert.That(_clock.PendingTimers, Is.EqualTo(0));
		}
	}
}
