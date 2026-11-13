using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using NUnit.Framework;

namespace Chattel.IntegrationTests;

[TestFixture, Category("Integration")]
public class WhipServerTests
{
    private IFutureDockerImage _image = null!;
    private IContainer _container = null!;

    [OneTimeSetUp]
    public async Task StartServer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(TestContext.CurrentContext.TestDirectory, "Whip"))
            .WithDockerfile("Dockerfile")
            .Build();
        try
        {
            await _image.CreateAsync(timeout.Token);
            _container = new ContainerBuilder().WithImage(_image)
                .WithPortBinding(32700, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(32700))
                .Build();
            await _container.StartAsync(timeout.Token);
        }
        catch
        {
            if (_container != null) await _container.DisposeAsync();
            await _image.DisposeAsync();
            throw;
        }
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (_container != null) await _container.DisposeAsync();
        if (_image != null) await _image.DisposeAsync();
    }

    private AssetServerWHIP Connect() => new("integration", _container.Hostname,
        _container.GetMappedPublicPort(32700), "chattel-integration-only");

    [Test]
    public async Task RealServerRoundTripMissingReadAndRestartPersistence()
    {
        var asset = StorageTests.NewAsset();
        try
        {
            using (var server = (IDisposable)Connect())
            {
                var backend = (AssetServerWHIP)server;
                await new ChattelWriter(new ChattelConfiguration(backend)).PutAssetAsync(asset)
                    .WaitAsync(TimeSpan.FromSeconds(20));
                var reader = new ChattelReader(new ChattelConfiguration(backend));
                Assert.That(await reader.GetAssetAsync(asset.Id).WaitAsync(TimeSpan.FromSeconds(20)), Is.EqualTo(asset));
                Assert.That(await reader.GetAssetAsync(Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(20)), Is.Null);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await _container.StopAsync(timeout.Token);
            await _container.StartAsync(timeout.Token);
            using var reopened = (IDisposable)Connect();
            Assert.That(await ((AssetServerWHIP)reopened).RequestAssetAsync(asset.Id).WaitAsync(TimeSpan.FromSeconds(20)), Is.EqualTo(asset));
        }
        catch
        {
            var logs = await _container.GetLogsAsync();
            TestContext.Error.WriteLine(logs.Stdout + logs.Stderr);
            throw;
        }
    }
}
