using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.VM;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Runs the Phlox command-line compiler (tools/Halcyon.Phlox.CompilerRunner) in a stock .NET runtime
    /// container, with no SDK and nothing of the repository but the runner's build output, and checks that
    /// what it writes loads and runs in the VM. Needs Docker, like the rest of this project.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public sealed class CompilerContainerTests
    {
        private const string RuntimeImage = "mcr.microsoft.com/dotnet/runtime:11.0.0";
        private const string ValidSource = "integer answer = 6 * 7; default { state_entry() { } }";
        private string runnerOutput;

        [OneTimeSetUp]
        public void LocateCompilerRunner()
        {
            // .../artifacts/bin/Halcyon.IntegrationTests/<configuration>/ -> .../artifacts/bin/Halcyon.Phlox.CompilerRunner/<configuration>/
            var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            runnerOutput = Path.Combine(testOutput.Parent.Parent.FullName, "Halcyon.Phlox.CompilerRunner", testOutput.Name);
            Assert.That(File.Exists(Path.Combine(runnerOutput, "CompilerRunner.dll")), Is.True,
                "CompilerRunner build output not found at " + runnerOutput);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task PublishedCompilerCompilesFileAndStdinToExecutableSerializedScript(bool useStdin)
        {
            await using var container = NewContainer(ValidSource);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await container.StartAsync(timeout.Token);

            var result = useStdin
                ? await container.ExecAsync(new[] { "/bin/sh", "-c", "dotnet /app/CompilerRunner.dll compile - --output /tmp/result.plx < /tmp/input.lsl" }, timeout.Token)
                : await container.ExecAsync(new[] { "dotnet", "/app/CompilerRunner.dll", "compile", "/tmp/input.lsl", "--output", "/tmp/result.plx" }, timeout.Token);

            Assert.That(result.ExitCode, Is.Zero, result.Stderr);
            byte[] bytes = await container.ReadFileAsync("/tmp/result.plx", timeout.Token);
            using var serialized = new MemoryStream(bytes);
            var script = ProtoBuf.Serializer.Deserialize<SerializedScript>(serialized).ToCompiledScript();
            Assert.That(script.ByteCode, Is.Not.Empty);
            Assert.That(script.StateEvents, Has.Length.EqualTo(1));

            // Exercise the serialized artifact through the actual VM as well as the compiler.
            var interpreter = new Interpreter(script, null);
            int steps = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running && steps++ < 1000)
            {
                interpreter.Tick();
            }
            Assert.That(interpreter.ScriptState.RunState, Is.Not.EqualTo(RuntimeState.Status.Running), "VM failed to halt within 1000 steps.");
            Assert.That(interpreter.ScriptState.Globals, Is.EqualTo(new object[] { 42 }));
        }

        [TestCase("default { state_entry( { }")]
        [TestCase("default { state_entry() { missing = 1; } }")]
        public async Task InvalidSourceReturnsFailureWithoutCreatingOutput(string source)
        {
            await using var container = NewContainer(source);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await container.StartAsync(timeout.Token);
            var result = await container.ExecAsync(new[] { "dotnet", "/app/CompilerRunner.dll", "/tmp/input.lsl", "-o", "/tmp/result.plx" }, timeout.Token);
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Stderr, Does.Contain("error:"));
            var outputCheck = await container.ExecAsync(new[] { "/bin/sh", "-c", "test ! -e /tmp/result.plx" }, timeout.Token);
            Assert.That(outputCheck.ExitCode, Is.Zero);
        }

        [Test]
        public async Task FailedCompilationPreservesExistingOutputAndDefaultOutputUsesInputExtension()
        {
            await using var container = NewContainer(ValidSource);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await container.StartAsync(timeout.Token);
            var valid = await container.ExecAsync(new[] { "dotnet", "/app/CompilerRunner.dll", "/tmp/input.lsl" }, timeout.Token);
            Assert.That(valid.ExitCode, Is.Zero, valid.Stderr);
            byte[] original = await container.ReadFileAsync("/tmp/input.plx", timeout.Token);

            var invalid = await container.ExecAsync(new[] { "/bin/sh", "-c", "printf '%s' 'default {' | dotnet /app/CompilerRunner.dll - -o /tmp/input.plx" }, timeout.Token);
            Assert.That(invalid.ExitCode, Is.EqualTo(1));
            Assert.That(await container.ReadFileAsync("/tmp/input.plx", timeout.Token), Is.EqualTo(original));
        }

        [Test]
        public async Task HelpAndInvalidArgumentsHaveDocumentedExitCodes()
        {
            await using var container = NewContainer(ValidSource);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await container.StartAsync(timeout.Token);
            var help = await container.ExecAsync(new[] { "dotnet", "/app/CompilerRunner.dll", "--help" }, timeout.Token);
            Assert.That(help.ExitCode, Is.Zero);
            Assert.That(help.Stdout, Does.Contain("Usage: CompilerRunner"));

            var invalid = await container.ExecAsync(new[] { "dotnet", "/app/CompilerRunner.dll", "--output" }, timeout.Token);
            Assert.That(invalid.ExitCode, Is.EqualTo(2));
            Assert.That(invalid.Stderr, Does.Contain("output path"));
        }

        private IContainer NewContainer(string source)
        {
            return new ContainerBuilder(RuntimeImage)
                .WithEntrypoint("/bin/sh")
                .WithCommand("-c", "sleep infinity")
                .WithResourceMapping(new DirectoryInfo(runnerOutput), "/app")
                .WithResourceMapping(Encoding.UTF8.GetBytes(source), "/tmp/input.lsl")
                .Build();
        }
    }
}
