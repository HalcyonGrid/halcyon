using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Unit {
	[TestFixture]
	public class TestBandwidthLimit {
		private ManualClock _clock;

		[SetUp]
		public void SetUp() {
			_clock = new ManualClock();
		}

		/// <summary>Lets the clock move one retry period each time the sender is waiting, and returns when it is done.</summary>
		private async Task Drive(Task send) {
			var guard = DateTime.UtcNow.AddSeconds(30);

			while (!send.IsCompleted) {
				Assert.Less(DateTime.UtcNow, guard, "the sender never finished");

				if (_clock.PendingTimers > 0) {
					_clock.Advance(ThrottledBody.RETRY_PERIOD);
				}

				await Task.Yield();
			}

			await send;
		}

		#region TokenBucket

		[Test]
		public void TestBucketStartsFullAndHoldsASecondsWorth() {
			var bucket = new TokenBucket(1000, _clock);

			Assert.AreEqual(1000, bucket.MaxBurst);
			Assert.True(bucket.TryRemoveTokens(1000));
			Assert.False(bucket.TryRemoveTokens(1));
		}

		[Test]
		public void TestBucketRefillsWithTime() {
			var bucket = new TokenBucket(1000, _clock);
			bucket.TryRemoveTokens(1000);

			_clock.Advance(TimeSpan.FromMilliseconds(250));

			Assert.False(bucket.TryRemoveTokens(251));
			Assert.True(bucket.TryRemoveTokens(250));
		}

		[Test]
		public void TestBucketNeverHoldsMoreThanTheBurst() {
			var bucket = new TokenBucket(1000, _clock);

			_clock.Advance(TimeSpan.FromHours(1));

			Assert.True(bucket.TryRemoveTokens(1000));
			Assert.False(bucket.TryRemoveTokens(1));
		}

		[Test]
		public void TestBucketBelowAThousandBytesAMillisecondRefillsExactly() {
			// The C++ bucket added a whole token per millisecond at least, so 500 bytes/s was really 1000.
			var bucket = new TokenBucket(500, _clock);
			bucket.TryRemoveTokens(500);

			_clock.Advance(TimeSpan.FromSeconds(1));

			Assert.True(bucket.TryRemoveTokens(500));
			Assert.False(bucket.TryRemoveTokens(1));
		}

		[Test]
		public void TestBucketWithoutALimitIsRefused() {
			Assert.Throws<ArgumentOutOfRangeException>(() => new TokenBucket(0, _clock));
		}

		#endregion

		#region Writing a body


		[Test]
		public async Task TestLimitedBodyTakesAsLongAsTheLimitSays() {
			var data = new byte[5000];
			new Random(1).NextBytes(data);
			var bucket = new TokenBucket(1000, _clock); // 1000 bytes/s; the first 1000 go at once
			var body = new MemoryStream();

			await Drive(ThrottledBody.WriteAsync(body, new[] { new ReadOnlyMemory<byte>(data) }, () => bucket, _clock, CancellationToken.None));

			CollectionAssert.AreEqual(data, body.ToArray());
			Assert.GreaterOrEqual(_clock.Elapsed, TimeSpan.FromSeconds(4)); // 4000 bytes after the burst
			Assert.Less(_clock.Elapsed, TimeSpan.FromSeconds(4.1));
		}

		[Test]
		public async Task TestBodyWithNoLimitIsSentAtOnce() {
			var data = new byte[5000];
			var body = new MemoryStream();

			await Drive(ThrottledBody.WriteAsync(body, new[] { new ReadOnlyMemory<byte>(data) }, () => null, _clock, CancellationToken.None));

			Assert.AreEqual(5000, body.Length);
			Assert.AreEqual(TimeSpan.Zero, _clock.Elapsed);
		}

		[Test]
		public async Task TestSeveralSegmentsShareTheOneLimit() {
			var bucket = new TokenBucket(1000, _clock);
			var body = new MemoryStream();
			var segments = new[] { new ReadOnlyMemory<byte>(new byte[1500]), new ReadOnlyMemory<byte>(new byte[1500]) };

			await Drive(ThrottledBody.WriteAsync(body, segments, () => bucket, _clock, CancellationToken.None));

			Assert.AreEqual(3000, body.Length);
			Assert.GreaterOrEqual(_clock.Elapsed, TimeSpan.FromSeconds(2)); // 2000 bytes after the burst
			Assert.Less(_clock.Elapsed, TimeSpan.FromSeconds(2.1));
		}

		[Test]
		public async Task TestLimitChangedPartWayAppliesToTheRestOfTheTransfer() {
			var body = new MemoryStream();
			var slow = new TokenBucket(1000, _clock);
			var fast = new TokenBucket(1000000, _clock);

			// The slow bucket until the first piece has gone out, then the fast one, as a LIMIT during the transfer would do.
			await Drive(ThrottledBody.WriteAsync(body, new[] { new ReadOnlyMemory<byte>(new byte[5000]) }, () => body.Length == 0 ? slow : fast, _clock, CancellationToken.None));

			Assert.AreEqual(5000, body.Length);
			Assert.Less(_clock.Elapsed, TimeSpan.FromMilliseconds(100));
		}

		[Test]
		public async Task TestLimitRemovedPartWayAppliesToTheRestOfTheTransfer() {
			var body = new MemoryStream();
			var slow = new TokenBucket(1000, _clock);

			await Drive(ThrottledBody.WriteAsync(body, new[] { new ReadOnlyMemory<byte>(new byte[5000]) }, () => body.Length == 0 ? slow : null, _clock, CancellationToken.None));

			Assert.AreEqual(5000, body.Length);
			Assert.AreEqual(TimeSpan.Zero, _clock.Elapsed);
		}

		[Test]
		public async Task TestBodyStopsWhenTheViewerHangsUp() {
			using var cancel = new CancellationTokenSource();
			var bucket = new TokenBucket(1000, _clock);
			var send = ThrottledBody.WriteAsync(new MemoryStream(), new[] { new ReadOnlyMemory<byte>(new byte[5000]) }, () => bucket, _clock, cancel.Token);

			while (_clock.PendingTimers == 0) {
				await Task.Yield();
			}
			cancel.Cancel();

			await Assert.ThrowsAsync<TaskCanceledException>(async () => await send);
		}

		#endregion

		#region The limit a capability is given

		private CapAdministration NewAdmin() {
			TestCapability.SetupCacheAndChattel();
			TestCapability.Options.AdminToken = "t";
			TestCapability.Options.Clock = _clock;
			return new CapAdministration(TestCapability.Options, TestCapability.Reader);
		}

		[TestCase(1000u, 1000)]
		[TestCase(318999u, 318999)]
		[TestCase(319000u, 625000)] // The viewer's slider at its maximum is raised to about 5 Mbit.
		[TestCase(319001u, 625000)]
		[TestCase(624999u, 625000)]
		[TestCase(700000u, 700000)]
		public void TestLimitFromTheViewerSliderRule(uint requested, long expectedBytesPerSecond) {
			var admin = NewAdmin();
			var id = Guid.NewGuid();
			admin.AddCap("t", id);

			admin.LimitCap("t", id, requested);

			Assert.AreEqual(expectedBytesPerSecond, admin.GetBucket(id).MaxBurst);
		}

		[Test]
		public void TestAddCapLimitIsNotRaisedLikeLimitIs() {
			var admin = NewAdmin();
			var id = Guid.NewGuid();

			admin.AddCap("t", id, 319000);

			Assert.AreEqual(319000, admin.GetBucket(id).MaxBurst);
		}

		[Test]
		public void TestNoLimitGivenMeansNoBucket() {
			var admin = NewAdmin();
			var id = Guid.NewGuid();

			admin.AddCap("t", id);
			Assert.IsNull(admin.GetBucket(id));

			admin.AddCap("t", id, 0);
			Assert.IsNull(admin.GetBucket(id));

			admin.LimitCap("t", id, 5000);
			Assert.IsNotNull(admin.GetBucket(id));

			admin.LimitCap("t", id, 0);
			Assert.IsNull(admin.GetBucket(id), "a limit of 0 lifts the limit");
		}

		[Test]
		public void TestNewLimitStartsANewBucket() {
			var admin = NewAdmin();
			var id = Guid.NewGuid();
			admin.AddCap("t", id, 1000);
			var first = admin.GetBucket(id);

			admin.LimitCap("t", id, 2000);

			Assert.AreNotSame(first, admin.GetBucket(id));
			Assert.AreEqual(2000, admin.GetBucket(id).MaxBurst);
		}

		[Test]
		public void TestUnknownCapabilityHasNoBucket() {
			Assert.IsNull(NewAdmin().GetBucket(Guid.NewGuid()));
		}

		#endregion
	}
}
