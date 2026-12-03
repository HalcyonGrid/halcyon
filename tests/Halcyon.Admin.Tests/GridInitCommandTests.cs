using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin grid init</c> as a command line (handoff brief 12 stage 2): the options, the environment, the answers file and the prompts, the exit codes, and that no secret is an option value or is ever
    /// printed. A real run against a database is <c>tests/Halcyon.IntegrationTests/GridInitTests.cs</c>; here every run is a dry run or stops before it needs a server.
    /// </summary>
    [TestFixture]
    public class GridInitCommandTests
    {
        private string m_dir;

        [SetUp]
        public void MakeDirectory() => m_dir = Path.Combine(Path.GetTempPath(), "halcyon-gridinit-cli-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void RemoveDirectory()
        {
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private static readonly Dictionary<string, string> Shell = new Dictionary<string, string> { ["HALCYON_INIT_WHIP_PASSWORD"] = "whip-secret-value-1", ["HALCYON_INIT_DATABASE_ADMIN_PASSWORD"] = "root-secret-value-1", ["HALCYON_INIT_ADMIN_PASSWORD"] = "admin-secret-value-1" };

        private string[] Dry(params string[] more) => new[] { "grid", "init", "--dry-run", "--whip-host", "whip.example.org", "--admin-name", "Grid Owner", "--output", Path.Combine(m_dir, "grid") }.Concat(more).ToArray();

        private static void NoSecretIn(CliResult result)
        {
            foreach (string secret in new[] { "whip-secret-value-1", "root-secret-value-1", "admin-secret-value-1" })
                Assert.That(result.Out + result.Error, Does.Not.Contain(secret));
        }

        [Test]
        public async Task HelpListsEveryOptionItsVariableAndTheSecretsAndNoOptionTakesASecret()
        {
            foreach (string[] args in new[] { new[] { "grid", "init", "--help" }, new[] { "grid" }, new[] { "grid", "--help" } })
            {
                CliResult result = await Cli.Run(args);

                Assert.That(result.Exit, Is.EqualTo(0), string.Join(" ", args));
                foreach (AnswerOption option in AnswerOptions.All)
                    Assert.That(result.Out, Does.Contain("--" + option.Name), option.Name);
                Assert.That(result.Out, Does.Contain("HALCYON_INIT_DATABASE_ADMIN_PASSWORD").And.Contain("--admin-password-file").And.Contain("Secrets (never an option value)"));
                Assert.That(result.Out, Does.Contain("--emit"));
            }

            CliResult top = await Cli.Run("--help");
            Assert.That(top.Out, Does.Contain("grid init"));
        }

        [TestCase("--admin-password", "hunter2")]
        [TestCase("--database-admin-password", "hunter2")]
        [TestCase("--whip-password", "hunter2")]
        [TestCase("--limited-user-password", "hunter2")]
        [TestCase("--xmpp-secret", "hunter2")]
        public async Task NoOptionTakesASecretAndTheValueIsNeverEchoed(string option, string value)
        {
            CliResult result = await Cli.Run(Shell, Dry(option, value));

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("No option takes a secret as its value"));
            Assert.That(result.Out + result.Error, Does.Not.Contain(value));
            Assert.That(Directory.Exists(m_dir), Is.False);
        }

        [TestCase("--no-such-option", "x", "Unknown option")]
        [TestCase("--regions", null, "needs a value")]
        public async Task AWrongCommandLineIsExit2AndNothingIsDone(string option, string value, string message)
        {
            CliResult result = await Cli.Run(Shell, value == null ? Dry(option) : Dry(option, value));

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain(message));
            Assert.That(Directory.Exists(m_dir), Is.False);
        }

        [Test]
        public async Task AnOptionGivenTwiceAPositionalAndAFlagWithAValueAreUsageErrors()
        {
            Assert.That((await Cli.Run(Shell, Dry("--regions", "2", "--regions", "3"))).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(Shell, Dry("loose"))).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(Shell, Dry("--force=yes"))).Exit, Is.EqualTo(2));
        }

        [Test]
        public async Task WhatIsMissingIsNamedAndNothingIsDone()
        {
            CliResult result = await Cli.Run(Shell, new[] { "grid", "init", "--output", Path.Combine(m_dir, "grid") });

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("--whip-host is required").And.Contain("--admin-name is required").And.Contain("nothing was done"));
            Assert.That(Directory.Exists(m_dir), Is.False);
            NoSecretIn(result);
        }

        [Test]
        public async Task HelmIsRefusedWithTheReason()
        {
            CliResult result = await Cli.Run(Shell, Dry("--emit", "helm"));

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("--emit helm is not built").And.Contain("brief 26 stage 4"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public async Task ADryRunPrintsTheStepsTheFilesTheSecretsByNameAndTheNextStepsAndChangesNothing()
        {
            CliResult result = await Cli.Run(Shell, Dry("--emit", "compose,systemd", "--image-tag", "1.0.0", "--services-database-host", "db.internal", "--shared-store", "compose", "--regions", "2", "--region-base-port", "9200"));

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("dry run").And.Contain("nothing was changed"));
            Assert.That(result.Out, Does.Contain("would").And.Contain("the limited account halcyon@%").And.Contain("SELECT, INSERT, UPDATE, DELETE"));
            Assert.That(result.Out, Does.Contain("compose.yaml").And.Contain("systemd/halcyon-region-9201.service").And.Contain("config/region-9200/Regions/region.toml").And.Contain("secrets/secrets.env"));
            Assert.That(result.Out, Does.Contain("any host that can reach the database server may connect as it").And.Contain("Images: ghcr.io/halcyongrid/halcyon-*:1.0.0"));
            Assert.That(result.Out, Does.Contain("GRID_KEY").And.Contain("SHARED_STORE_PASSWORD").And.Contain("a value is never printed"));
            Assert.That(result.Out, Does.Contain("docker compose up --detach --wait").And.Contain("halcyon-admin --url http://127.0.0.1:9701 login --name 'Grid Owner'"));
            Assert.That(result.Out, Does.Contain("region create --name 'halcyon Region 2'").And.Contain("--internal-port 9201"));
            Assert.That(Directory.Exists(m_dir), Is.False);
            NoSecretIn(result);
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public async Task ASecretFileIsReadAndAGroupReadableOneIsWarnedAboutAndNeitherIsPrinted()
        {
            Directory.CreateDirectory(m_dir);
            string file = Path.Combine(m_dir, "whip.pw");
            File.WriteAllText(file, "whip-secret-value-1\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

            CliResult result = await Cli.Run(new Dictionary<string, string>(), new[] { "grid", "init", "--dry-run", "--whip-host", "w", "--admin-name", "Grid Owner", "--whip-password-file", file, "--output", Path.Combine(m_dir, "grid") });

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            if (!OperatingSystem.IsWindows())
                Assert.That(result.Error, Does.Contain("others can read it"));
            NoSecretIn(result);

            CliResult missing = await Cli.Run(new Dictionary<string, string>(), new[] { "grid", "init", "--dry-run", "--whip-host", "w", "--admin-name", "Grid Owner", "--whip-password-file", Path.Combine(m_dir, "absent") });
            Assert.That(missing.Exit, Is.EqualTo(2));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public async Task AnAnswersFileFeedsTheOptionsAndTheCommandLineWinsAndASecretInItIsRefused()
        {
            Directory.CreateDirectory(m_dir);
            string answers = Path.Combine(m_dir, "answers.toml");
            File.WriteAllText(answers, "whip-host = \"from.file\"\nadmin-name = \"File Admin\"\ngrid-nick = \"fromfile\"\nregions = 2\n");

            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_INIT_REGIONS"] = "3", ["HALCYON_INIT_WHIP_PASSWORD"] = "whip-secret-value-1" },
                new[] { "grid", "init", "--dry-run", "--answers", answers, "--grid-nick", "fromflag", "--output", Path.Combine(m_dir, "grid") });

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("halcyon-admin --url http://127.0.0.1:9701 login --name 'File Admin'").And.Contain("region-9002"), "the environment's 3 regions beat the file's 2");
            Assert.That(result.Out, Does.Contain("fromflag Region 1"), "the flag's nick beat the file's");

            File.WriteAllText(answers, "whip-password = \"hunter2-hunter2\"\n");
            CliResult secret = await Cli.Run(Shell, new[] { "grid", "init", "--dry-run", "--answers", answers });
            Assert.That(secret.Exit, Is.EqualTo(2));
            Assert.That(secret.Error, Does.Contain("a secret does not belong in an answers file"));
            Assert.That(secret.Error, Does.Not.Contain("hunter2"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public async Task ATerminalIsAskedForWhatCannotBeGuessedAndNotForWhatCanBeAndNonInteractiveNeverAsks()
        {
            CliResult asked = await Cli.Run(new Dictionary<string, string> { ["HALCYON_INIT_WHIP_PASSWORD"] = "whip-secret-value-1" },
                new[] { "grid", "init", "--dry-run", "--output", Path.Combine(m_dir, "grid") }, input: "whip.example.org\nPrompt Admin\n", terminal: true);

            Assert.That(asked.Exit, Is.EqualTo(0), asked.Error);
            Assert.That(asked.Error, Does.Contain("The WHIP asset server's address:").And.Contain("The first administrator's avatar name"));
            Assert.That(asked.Out, Does.Contain("login --name 'Prompt Admin'"));

            CliResult never = await Cli.Run(new Dictionary<string, string> { ["HALCYON_INIT_WHIP_PASSWORD"] = "whip-secret-value-1" },
                new[] { "grid", "init", "--dry-run", "--non-interactive", "--output", Path.Combine(m_dir, "grid") }, input: "whip.example.org\nPrompt Admin\n", terminal: true);
            Assert.That(never.Exit, Is.EqualTo(2));
            Assert.That(never.Error, Does.Not.Contain("The WHIP asset server's address:"));
        }

        [Test]
        public async Task CtrlCAtAPromptIsExit130AndNothingWasChanged()
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            cancel.Cancel();

            CliResult result = await Cli.Run(new Dictionary<string, string>(), new[] { "grid", "init", "--dry-run" }, terminal: true, reader: new BlockingReader(), cancel: cancel.Token);

            Assert.That(result.Exit, Is.EqualTo(130));
            Assert.That(result.Error, Does.Contain("nothing was changed"));
        }

        private sealed class BlockingReader : TextReader
        {
            public override string ReadLine() => throw new InvalidOperationException("must be read with the token");

            public override System.Threading.Tasks.ValueTask<string> ReadLineAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new System.Threading.Tasks.ValueTask<string>(System.Threading.Tasks.Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => (string)null, cancellationToken));
            }
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public async Task ARunThatCannotReachTheDatabaseIsExit1AndPrintsNoSecret()
        {
            CliResult result = await Cli.Run(Shell, new[] { "grid", "init", "--whip-host", "w", "--admin-name", "Grid Owner", "--database-host", "127.0.0.1", "--database-port", "1", "--output", Path.Combine(m_dir, "grid") });

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("Unable to connect to the database").And.Contain("Nothing was changed"));
            Assert.That(Directory.Exists(m_dir), Is.False);
            NoSecretIn(result);
        }
    }
}
