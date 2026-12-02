using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using NUnit.Framework;

namespace Chattel.IntegrationTests;

[TestFixture, Category("Integration")]
public class WhipServerTests
{
    private IContainer _container = null!;

    /// <summary>
    /// Builds the server image with the docker CLI and tags it by the content of what it is built
    /// from, so it is built once and every later run (and every later session) finds it in the
    /// layer cache in about two seconds. Testcontainers' own Dockerfile builder removed the image
    /// again at teardown, so the compile started from nothing every time. The image is left in
    /// place on purpose; `docker rmi` the tag to force a rebuild.
    /// </summary>
    private static async Task<string> BuildImage(string directory, CancellationToken token)
    {
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            File.ReadAllBytes(Path.Combine(directory, "Dockerfile"))
                .Concat(File.ReadAllBytes(Path.Combine(directory, "whip.cfg"))).ToArray()))[..12].ToLowerInvariant();
        string tag = "chattel-whip-integration:" + hash;

        var start = new System.Diagnostics.ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { "build", "--tag", tag, directory })
            start.ArgumentList.Add(argument);

        using var process = System.Diagnostics.Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(token);
        Task<string> errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("docker build failed:\n" + await output + await errors);

        return tag;
    }

    [OneTimeSetUp]
    public async Task StartServer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try
        {
            string tag = await BuildImage(Path.Combine(TestContext.CurrentContext.TestDirectory, "Whip"), timeout.Token);
            _container = new ContainerBuilder().WithImage(tag)
                .WithPortBinding(32700, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(32700))
                .Build();
            await _container.StartAsync(timeout.Token);
        }
        catch
        {
            if (_container != null) await _container.DisposeAsync();
            throw;
        }
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (_container != null) await _container.DisposeAsync();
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
