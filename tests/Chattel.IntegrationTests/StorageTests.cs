using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NSubstitute;
using NUnit.Framework;

namespace Chattel.IntegrationTests;

[TestFixture, Category("Integration")]
public class StorageTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp() => _directory = Directory.CreateTempSubdirectory("chattel-integration-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_directory, true);

    internal static StratusAsset NewAsset() => new()
    {
        Id = Guid.NewGuid(), Name = "integration", Description = "round trip",
        CreateTime = new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc),
        Type = 7, Data = new byte[] { 0, 1, 2, 127, 255 }
    };

    [Test]
    public async Task LocalDiskSurvivesReopeningAndCallbackReads()
    {
        var asset = NewAsset();
        await new ChattelWriter(new ChattelConfiguration(_directory)).PutAssetAsync(asset);
        Assert.That(Directory.GetFiles(_directory, "*.pbasset", SearchOption.AllDirectories), Has.Length.EqualTo(1));
        var reader = new ChattelReader(new ChattelConfiguration(_directory));
        var result = await reader.GetAssetAsync(asset.Id);
        Assert.That(result, Is.EqualTo(asset));
        reader.GetAssetAsync(asset.Id, read => Assert.That(read, Is.EqualTo(asset)));
        Assert.That(await reader.GetAssetAsync(Guid.NewGuid()), Is.Null);
    }

    [Test]
    public async Task FailedUploadPersistsAndRestartReplaysThenReadsFromLocalDisk()
    {
        var server = Substitute.For<IAssetServer>();
        var config = new ChattelConfiguration(_directory, Path.Combine(_directory, "pending.cache"), 4, server);
        var asset = NewAsset();
        var offline = true;
        server.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ =>
        {
            if (offline) throw new IOException("offline");
        });
        var writer = new ChattelWriter(config);
        await Assert.ThrowsAsync<AggregateException>(async () =>
            await writer.PutAssetAsync(asset).WaitAsync(TimeSpan.FromSeconds(10)));
        var pending = File.ReadAllBytes(config.WriteCacheFile!.FullName);
        Assert.That(pending.Skip(8).Where((_, i) => i % 17 == 0), Does.Contain((byte)1));
        server.ClearReceivedCalls();
        offline = false;
        _ = new ChattelWriter(config);
        server.Received(1).StoreAssetSync(Arg.Is<StratusAsset>(a => a.Equals(asset)));
        Assert.That(File.ReadAllBytes(config.WriteCacheFile!.FullName).Skip(8).Where((_, i) => i % 17 == 0), Is.All.Zero);
        server.ClearReceivedCalls();
        Assert.That(await new ChattelReader(config).GetAssetAsync(asset.Id), Is.EqualTo(asset));
        server.DidNotReceive().RequestAssetSync(Arg.Any<Guid>());
    }
}
