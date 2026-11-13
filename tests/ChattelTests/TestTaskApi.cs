using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NSubstitute;
using NUnit.Framework;

namespace ChattelTests {
	[TestFixture]
	public class TestTaskApi {
		private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
		private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

		[Test] public async Task MissingAndEmptyReadsReturnNull() {
			var server = Substitute.For<IAssetServer>();
			var reader = new ChattelReader(new ChattelConfiguration(server));
			Assert.That(await reader.GetAssetAsync(Guid.Empty), Is.Null);
			Assert.That(await reader.GetAssetAsync(Guid.NewGuid()), Is.Null);
		}

		[Test] public async Task ReadWaitsAsynchronouslyAndCancellationDoesNotCancelOtherReaders() {
			var server = Substitute.For<IAsyncAssetServer>();
			var entered = Signal<bool>();
			var reply = Signal<StratusAsset?>();
			var asset = new StratusAsset { Id = Guid.NewGuid() };
			server.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return reply.Task; });
			var reader = new ChattelReader(new ChattelConfiguration(server));
			using var cancellation = new CancellationTokenSource();
			var canceled = reader.GetAssetAsync(asset.Id, cancellation.Token);
			await entered.Task.WaitAsync(Timeout);
			var waiting = reader.GetAssetAsync(asset.Id);
			try {
				Assert.That(waiting.IsCompleted, Is.False);
				cancellation.Cancel();
				await Assert.ThrowsAsync<TaskCanceledException>(async () => await canceled.WaitAsync(Timeout));
				Assert.That(waiting.IsCompleted, Is.False);
			}
			finally { reply.TrySetResult(asset); }
			Assert.That(await waiting.WaitAsync(Timeout), Is.SameAs(asset));
			await server.Received(1).RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>());
			Assert.That(server.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAssetServer.RequestAssetSync)), Is.False);
		}

		[Test] public async Task FailedSharedReadIsRemovedAndRetryCanSucceed() {
			var server = Substitute.For<IAsyncAssetServer>();
			var id = Guid.NewGuid();
			server.RequestAssetAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromException<StratusAsset?>(new IOException("offline")));
			var reader = new ChattelReader(new ChattelConfiguration(server));
			await Assert.ThrowsAsync<IOException>(async () => await reader.GetAssetAsync(id).WaitAsync(Timeout));
			var asset = new StratusAsset { Id = id };
			server.RequestAssetAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
			Assert.That(await reader.GetAssetAsync(id).WaitAsync(Timeout), Is.SameAs(asset));
		}

		[Test] public async Task CachePolicyRemainsEffectiveForTaskReads() {
			var directory = Directory.CreateTempSubdirectory("chattel-task-cache-");
			try {
				var server = Substitute.For<IAsyncAssetServer>();
				var local = Substitute.For<IChattelLocalStorage>();
				var asset = new StratusAsset { Id = Guid.NewGuid() };
				server.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
				var reader = new ChattelReader(new ChattelConfiguration(directory.FullName, server), local);
				Assert.That(await reader.GetAssetAsync(asset.Id, ChattelReader.CacheRule.SkipRead | ChattelReader.CacheRule.SkipWrite), Is.SameAs(asset));
				Assert.That(local.ReceivedCalls(), Is.Empty);
				await reader.GetAssetAsync(asset.Id, ChattelReader.CacheRule.SkipRead);
				local.Received(1).StoreAsset(asset);
			}
			finally { directory.Delete(true); }
		}

		[Test] public async Task SerialReadFallbackWaitsForParallelGroup() {
			var first = Substitute.For<IAsyncAssetServer>();
			var second = Substitute.For<IAsyncAssetServer>();
			var backup = Substitute.For<IAsyncAssetServer>();
			var id = Guid.NewGuid();
			var asset = new StratusAsset { Id = id };
			first.RequestAssetAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(null));
			second.RequestAssetAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(null));
			backup.RequestAssetAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
			var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { first, second }, new[] { backup } }));
			Assert.That(await reader.GetAssetAsync(id), Is.SameAs(asset));
			await first.Received(1).RequestAssetAsync(id, Arg.Any<CancellationToken>());
			await second.Received(1).RequestAssetAsync(id, Arg.Any<CancellationToken>());
			await backup.Received(1).RequestAssetAsync(id, Arg.Any<CancellationToken>());
		}

		[Test] public async Task PreCanceledCallsDoNotTouchStorage() {
			var server = Substitute.For<IAsyncAssetServer>();
			var config = new ChattelConfiguration(server);
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();
			await Assert.ThrowsAsync<TaskCanceledException>(async () => await new ChattelReader(config).GetAssetAsync(Guid.NewGuid(), cancellation.Token));
			await Assert.ThrowsAsync<TaskCanceledException>(async () => await new ChattelWriter(config).PutAssetAsync(new StratusAsset { Id = Guid.NewGuid() }, cancellation.Token));
			Assert.That(server.ReceivedCalls(), Is.Empty);
		}

		[Test] public async Task WriteCancellationKeepsPendingRecordUntilSharedWriteCompletes() {
			var directory = Directory.CreateTempSubdirectory("chattel-task-write-");
			var release = Signal<bool>();
			Task? joined = null;
			try {
				var entered = Signal<bool>();
				var server = Substitute.For<IAsyncAssetServer>();
				server.StoreAssetAsync(Arg.Any<StratusAsset>(), Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return release.Task; });
				var file = new FileInfo(Path.Combine(directory.FullName, "pending.cache"));
				var writer = new ChattelWriter(new ChattelConfiguration(directory.FullName, file.FullName, 4, server));
				var asset = new StratusAsset { Id = Guid.NewGuid() };
				using var cancellation = new CancellationTokenSource();
				var canceled = writer.PutAssetAsync(asset, cancellation.Token);
				await entered.Task.WaitAsync(Timeout);
				joined = writer.PutAssetAsync(asset);
				cancellation.Cancel();
				await Assert.ThrowsAsync<TaskCanceledException>(async () => await canceled.WaitAsync(Timeout));
				Assert.That(joined.IsCompleted, Is.False);
				Assert.Throws<ChattelConfigurationException>(() => new WriteCache(file, 4));
				release.SetResult(true);
				await joined.WaitAsync(Timeout);
				Assert.DoesNotThrow(() => new WriteCache(file, 4));
				await server.Received(1).StoreAssetAsync(Arg.Is<StratusAsset>(a => a.Id == asset.Id), Arg.Any<CancellationToken>());
			}
			finally {
				release.TrySetResult(true);
				if (joined != null) { await joined.WaitAsync(Timeout); }
				directory.Delete(true);
			}
		}

		[Test] public async Task FailedSharedWriteReportsSameFailureToAllWaitersAndCanRetry() {
			var server = Substitute.For<IAsyncAssetServer>();
			var entered = Signal<bool>();
			var release = Signal<bool>();
			server.StoreAssetAsync(Arg.Any<StratusAsset>(), Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return release.Task; });
			var writer = new ChattelWriter(new ChattelConfiguration(server));
			var asset = new StratusAsset { Id = Guid.NewGuid() };
			var first = writer.PutAssetAsync(asset);
			await entered.Task.WaitAsync(Timeout);
			var second = writer.PutAssetAsync(asset);
			release.SetException(new IOException("offline"));
			await Assert.ThrowsAsync<AggregateException>(async () => await first.WaitAsync(Timeout));
			await Assert.ThrowsAsync<AggregateException>(async () => await second.WaitAsync(Timeout));
			server.StoreAssetAsync(asset, Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
			await writer.PutAssetAsync(asset).WaitAsync(Timeout);
		}

		[Test] public async Task ParallelWriteGroupSucceedsIfAnyMemberSucceeds() {
			var failed = Substitute.For<IAsyncAssetServer>();
			var good = Substitute.For<IAsyncAssetServer>();
			var unused = Substitute.For<IAsyncAssetServer>();
			var asset = new StratusAsset { Id = Guid.NewGuid() };
			failed.StoreAssetAsync(asset, Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("offline")));
			good.StoreAssetAsync(asset, Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
			var writer = new ChattelWriter(new ChattelConfiguration(new[] { new[] { failed, good }, new[] { unused } }));
			await writer.PutAssetAsync(asset);
			Assert.That(unused.ReceivedCalls(), Is.Empty);
		}

		[Test] public void CallbackIsReentrantAndPropagatesHandlerFailure() {
			var server = Substitute.For<IAssetServer>();
			var asset = new StratusAsset { Id = Guid.NewGuid() };
			server.RequestAssetSync(asset.Id).Returns(asset);
			var reader = new ChattelReader(new ChattelConfiguration(server));
			var thread = Environment.CurrentManagedThreadId;
			reader.GetAssetAsync(asset.Id, result => {
				Assert.That(Environment.CurrentManagedThreadId, Is.EqualTo(thread));
				reader.GetAssetAsync(Guid.Empty, missing => Assert.That(missing, Is.Null));
			});
			Assert.Throws<InvalidOperationException>(() => reader.GetAssetAsync(asset.Id, _ => throw new InvalidOperationException()));
		}

		[Test] public async Task WriterWithoutAnyDestinationFails() {
			var writer = new ChattelWriter(new ChattelConfiguration((IAssetServer)null!));
			var failure = await Assert.ThrowsAsync<AggregateException>(async () => await writer.PutAssetAsync(new StratusAsset { Id = Guid.NewGuid() }));
			Assert.That(failure!.InnerExceptions.Single(), Is.TypeOf<ChattelConfigurationException>());
		}

		[Test] public void InvalidWritesAreRejected() {
			var writer = new ChattelWriter(new ChattelConfiguration(Substitute.For<IAssetServer>()));
			Assert.Throws<ArgumentNullException>(() => { writer.PutAssetAsync(null!); });
			Assert.Throws<ArgumentException>(() => { writer.PutAssetAsync(new StratusAsset()); });
		}
	}
}
