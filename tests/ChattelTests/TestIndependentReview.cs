using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NSubstitute;
using NUnit.Framework;

namespace ChattelTests;

[TestFixture]
public class TestIndependentReview
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [TestCase(false)]
    [TestCase(true)]
    public async Task FirstSuccessfulReplicaReturnsWhileSiblingIsUnfinished(bool lateFailure)
    {
        var slow = Substitute.For<IAsyncAssetServer>();
        var fast = Substitute.For<IAsyncAssetServer>();
        var backup = Substitute.For<IAsyncAssetServer>();
        var entered = Signal<bool>();
        var slowReply = Signal<StratusAsset?>();
        var fastReply = Signal<StratusAsset?>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        slow.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return slowReply.Task; });
        fast.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(fastReply.Task);
        var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { slow, fast }, new[] { backup } }));
        var read = reader.GetAssetAsync(asset.Id);
        try
        {
            await entered.Task.WaitAsync(Timeout);
            fastReply.SetResult(asset);
            Assert.That(await read.WaitAsync(Timeout), Is.SameAs(asset));
            Assert.That(slowReply.Task.IsCompleted, Is.False);
            Assert.That(backup.ReceivedCalls(), Is.Empty);
            // The winning read must leave the shared dictionary even while its sibling runs.
            Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(Timeout), Is.SameAs(asset));
            await fast.Received(2).RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>());
        }
        finally
        {
            if (lateFailure) slowReply.TrySetException(new IOException("late failure"));
            else slowReply.TrySetResult(null);
            await read.WaitAsync(Timeout);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedReplicaDoesNotHideHealthyReplica(bool synchronousFailure)
    {
        var bad = Substitute.For<IAsyncAssetServer>();
        var good = Substitute.For<IAsyncAssetServer>();
        var entered = Signal<bool>();
        var reply = Signal<StratusAsset?>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        bad.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            entered.TrySetResult(true);
            if (synchronousFailure) throw new IOException("offline");
            return Task.FromException<StratusAsset?>(new IOException("offline"));
        });
        good.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(reply.Task);
        var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { bad, good } }));
        var read = reader.GetAssetAsync(asset.Id);
        await entered.Task.WaitAsync(Timeout);
        reply.SetResult(asset);
        Assert.That(await read.WaitAsync(Timeout), Is.SameAs(asset));
    }

    [Test] public async Task FailedGroupFallsBackToHealthyGroup()
    {
        var bad = Substitute.For<IAsyncAssetServer>();
        var good = Substitute.For<IAsyncAssetServer>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        bad.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<StratusAsset?>(new IOException("offline")));
        good.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
        var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { bad }, new[] { good } }));
        Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(Timeout), Is.SameAs(asset));
    }

    [Test] public async Task MissingReplicaDoesNotTriggerFallbackWhileSiblingCanSucceed()
    {
        var missing = Substitute.For<IAsyncAssetServer>();
        var good = Substitute.For<IAsyncAssetServer>();
        var backup = Substitute.For<IAsyncAssetServer>();
        var reply = Signal<StratusAsset?>();
        var entered = Signal<bool>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        missing.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(null));
        good.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return reply.Task; });
        var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { missing, good }, new[] { backup } }));
        var read = reader.GetAssetAsync(asset.Id);
        try
        {
            await entered.Task.WaitAsync(Timeout);
            Assert.That(read.IsCompleted, Is.False);
            Assert.That(backup.ReceivedCalls(), Is.Empty);
        }
        finally { reply.TrySetResult(asset); }
        Assert.That(await read.WaitAsync(Timeout), Is.SameAs(asset));
        Assert.That(backup.ReceivedCalls(), Is.Empty);
    }

    [Test] public async Task GroupDeadlineAllowsFallbackAndLateReplyCannotOverwriteCache()
    {
        var directory = Directory.CreateTempSubdirectory("chattel-review-read-");
        var reply = Signal<StratusAsset?>();
        try
        {
            var stalled = Substitute.For<IAsyncAssetServer>();
            var backup = Substitute.For<IAsyncAssetServer>();
            var local = Substitute.For<IChattelLocalStorage>();
            var asset = new StratusAsset { Id = Guid.NewGuid() };
            var lateAsset = new StratusAsset { Id = asset.Id };
            stalled.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(reply.Task);
            backup.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
            var config = new ChattelConfiguration(directory.FullName, new[] { new[] { stalled }, new[] { backup } })
            {
                ReadGroupTimeout = TimeSpan.FromMilliseconds(100)
            };
            var reader = new ChattelReader(config, local);
            Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(Timeout), Is.SameAs(asset));
            Assert.That(reply.Task.IsCompleted, Is.False);
            reply.SetResult(lateAsset);
            Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(Timeout), Is.SameAs(lateAsset));
            // Only a new read can cache the late replica, after the first winner.
            Received.InOrder(() => { local.StoreAsset(asset); local.StoreAsset(lateAsset); });
            local.Received(2).StoreAsset(Arg.Any<StratusAsset>());
            await backup.Received(1).RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>());
        }
        finally { reply.TrySetResult(null); directory.Delete(true); }
    }

    [Test] public async Task TimedOutSharedReadIsRemovedAfterOneCallerCancels()
    {
        var server = Substitute.For<IAsyncAssetServer>();
        var reply = Signal<StratusAsset?>();
        var entered = Signal<bool>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        server.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return reply.Task; });
        var config = new ChattelConfiguration(server) { ReadGroupTimeout = TimeSpan.FromMilliseconds(100) };
        var reader = new ChattelReader(config);
        using var cancellation = new CancellationTokenSource();
        var first = reader.GetAssetAsync(asset.Id, cancellation.Token);
        var second = reader.GetAssetAsync(asset.Id);
        await entered.Task.WaitAsync(Timeout);
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAsync<TaskCanceledException>(async () => await first.WaitAsync(Timeout));
            await Assert.ThrowsAsync<TimeoutException>(async () => await second.WaitAsync(Timeout));
            server.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<StratusAsset?>(asset));
            Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(Timeout), Is.SameAs(asset));
        }
        finally { reply.TrySetResult(null); }
    }

    [Test] public async Task JoiningCallbackCompletesBeforeReturningOnItsCallingThread()
    {
        var server = Substitute.For<IAsyncAssetServer>();
        var reply = Signal<StratusAsset?>();
        var entered = Signal<bool>();
        var registering = Signal<bool>();
        var asset = new StratusAsset { Id = Guid.NewGuid() };
        server.RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>()).Returns(_ => { entered.TrySetResult(true); return reply.Task; });
        var reader = new ChattelReader(new ChattelConfiguration(server));
        var owner = reader.GetAssetAsync(asset.Id);
        await entered.Task.WaitAsync(Timeout);
        var registration = Task.Run(() =>
        {
            var thread = Environment.CurrentManagedThreadId;
            StratusAsset? found = null;
            registering.SetResult(true);
            reader.GetAssetAsync(asset.Id, result =>
            {
                Assert.That(Environment.CurrentManagedThreadId, Is.EqualTo(thread));
                found = result;
            });
            Assert.That(found, Is.SameAs(asset), "A synchronous consumer reads this value immediately after return.");
        });
        try
        {
            await registering.Task.WaitAsync(Timeout);
            Assert.That(await Task.WhenAny(registration, Task.Delay(100)), Is.Not.SameAs(registration));
        }
        finally { reply.TrySetResult(asset); }
        await registration.WaitAsync(Timeout);
        Assert.That(await owner.WaitAsync(Timeout), Is.SameAs(asset));
        await server.Received(1).RequestAssetAsync(asset.Id, Arg.Any<CancellationToken>());
    }

    [Test] public void ReadGroupDeadlineMustBeFiniteAndPositive()
    {
        var config = new ChattelConfiguration(Substitute.For<IAssetServer>());
        Assert.That(config.ReadGroupTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => config.ReadGroupTimeout = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => config.ReadGroupTimeout = System.Threading.Timeout.InfiniteTimeSpan);
        Assert.Throws<ArgumentOutOfRangeException>(() => config.ReadGroupTimeout = TimeSpan.MaxValue);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReplayAcceptsConfirmedDuplicateAndClearsOnlyOriginalRecord(bool synchronousFailure)
    {
        var directory = Directory.CreateTempSubdirectory("chattel-review-replay-");
        try
        {
            var server = Substitute.For<IAsyncAssetServer>();
            var asset = new StratusAsset { Id = Guid.NewGuid(), Data = new byte[] { 1, 2, 3 } };
            var file = Path.Combine(directory.FullName, "pending.cache");
            var config = new ChattelConfiguration(directory.FullName, file, 4, server);
            server.StoreAssetAsync(Arg.Any<StratusAsset>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("lost acknowledgement")));
            var writer = new ChattelWriter(config);
            await Assert.ThrowsAsync<AggregateException>(async () => await writer.PutAssetAsync(asset).WaitAsync(Timeout));
            var pending = File.ReadAllBytes(file);
            var statusOffset = Enumerable.Range(0, 4).Select(i => 8 + 17 * i).Single(i => pending[i] == 1);
            server.StoreAssetAsync(Arg.Any<StratusAsset>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                if (synchronousFailure) throw new AssetExistsException(asset.Id);
                return Task.FromException(new AssetExistsException(asset.Id));
            });
            Assert.DoesNotThrow(() => new ChattelWriter(config));
            pending[statusOffset] = 0;
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(pending));
            Assert.DoesNotThrow(() => new WriteCache(new FileInfo(file), 4));
            await server.Received(2).StoreAssetAsync(Arg.Is<StratusAsset>(a => a.Id == asset.Id), Arg.Any<CancellationToken>());
        }
        finally { directory.Delete(true); }
    }

    [Test] public void ReplayDoesNotAcceptAggregateContainingDuplicateAndUnrelatedFailure()
    {
        var directory = Directory.CreateTempSubdirectory("chattel-review-replay-error-");
        try
        {
            var server = Substitute.For<IAsyncAssetServer>();
            var asset = new StratusAsset { Id = Guid.NewGuid() };
            var file = Path.Combine(directory.FullName, "pending.cache");
            var config = new ChattelConfiguration(directory.FullName, file, 4, server);
            new AssetStorageSimpleFolderTree(config).StoreAsset(asset);
            new WriteCache(new FileInfo(file), 4).WriteNode(asset);
            var pending = File.ReadAllBytes(file);
            server.StoreAssetAsync(Arg.Any<StratusAsset>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(
                new AggregateException(new AssetExistsException(asset.Id), new IOException("offline"))));
            var failure = Assert.Throws<AggregateException>(() => new ChattelWriter(config));
            Assert.That(failure!.Flatten().InnerExceptions.Any(e => e is IOException), Is.True);
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(pending));
        }
        finally { directory.Delete(true); }
    }
}
