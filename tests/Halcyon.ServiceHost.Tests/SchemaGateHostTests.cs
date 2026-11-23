using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.ServiceHost.Tests.Contract;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The schema gate on the host (ADR 0047 point 8, handoff brief 65 R3): after the settings are valid and before anything is built or listens, a service that names its databases
    /// (<see cref="ServiceDefinition{TSettings}.SchemaTargets"/>) has each one read once. A refusal is one <c>Fatal</c> line and exit code 1 (the configuration code), not the 3 of a hosted
    /// service that failed to start; a database it cannot reach is one warning and the start goes on. The reading is replaced here (<see cref="ServiceRunContext.ReadSchema"/>), so no server is needed.
    /// </summary>
    [TestFixture]
    public class SchemaGateHostTests
    {
        private const string Secret = "Server=db.example.invalid;Database=secret_schema;User ID=halcyon;Password=hunter2";

        private static SchemaState Level(string series, int level, params (string, int)[] more)
        {
            return new SchemaState(true, Enumerable.Range(1, level).Select(v => new KeyValuePair<string, int>(series, v)).Concat(more.Select(m => new KeyValuePair<string, int>(m.Item1, m.Item2))));
        }

        private sealed class Throwing : IHostedService
        {
            public Task StartAsync(CancellationToken cancellationToken)
            {
                throw new InvalidOperationException("the hosted service started");
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }
        }

        /// <summary>The test service, naming one database; a hosted service that throws is how a run that got past the gate ends (the settings were valid, so it reached the hosted services).</summary>
        private static ServiceDefinition<TestSettings> Definition(bool databaseListed = true, Func<TestSettings, IEnumerable<SchemaTarget>> targets = null)
        {
            ServiceDefinition<TestSettings> original = TestService.Definition();
            return new ServiceDefinition<TestSettings>(original.Section, original.LogTag, original.ConfigFileName, original.ReadSettings,
                (builder, settings) =>
                {
                    original.Configure(builder, settings);
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Throwing()));
                })
            {
                CommandLineKeys = original.CommandLineKeys,
                SchemaTargets = databaseListed ? targets ?? (_ => new[] { SchemaTarget.Core(Secret) }) : null,
            };
        }

        private static int Run(ServiceDefinition<TestSettings> definition, Func<string, SchemaState> read)
        {
            Hashtable environment = new Hashtable
            {
                { "HALCYON__TESTSERVICE__TOKEN", TestSettings.GoodToken },
                { "HALCYON__TESTSERVICE__LISTEN_ADDRESS", "127.0.0.1" },
                { "HALCYON__TESTSERVICE__PORT", "0" },
            };
            ServiceRunContext context = new ServiceRunContext { Environment = environment, ConfigureLogging = false, HandleCrashes = false, ReadSchema = read };
            return ServiceProgram.Run(new[] { "-config=" + Path.Combine(Path.GetTempPath(), "halcyon-no-such-settings.toml") }, definition, context);
        }

        private const int GotPastTheGate = ServiceExitCodes.StartFailed;

        [Test]
        public void ADatabaseBelowTheLevelIsExitCodeOneWithOneFatalLineThatNamesTheSeriesAndTheCommandAndNothingElse()
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), _ => Level("core", SchemaRequirements.Core - 3));

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), "the configuration code: a restart does not help; and not the 3 of a hosted service that fails: " + log.Text());
                Assert.That(log.Lines(log4net.Core.Level.Fatal), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("core database schema is at upgrade " + (SchemaRequirements.Core - 3)).And.Contain("needs upgrade " + SchemaRequirements.Core)
                    .And.Contain("hc-database --upgrade --type core"));
                Assert.That(log.Text(), Does.Not.Contain("hunter2").And.Not.Contain("db.example.invalid").And.Not.Contain("secret_schema").And.Not.Contain("hosted service"));
            }
        }

        [Test]
        public void ADatabaseWithNoSchemaVersionTableIsRefusedTheSameWay()
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), _ => SchemaState.NoTable);

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), log.Text());
                Assert.That(log.Text(), Does.Contain("upgrade 0").And.Contain("hc-database --upgrade --type core"));
            }
        }

        [Test]
        public void ADatabaseOfANewerMajorIsRefused()
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), _ => Level("core", SchemaRequirements.Core + 5, ("major", Halcyon.VersionInfo.MajorInterfaceVersion + 1)));

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), log.Text());
                Assert.That(log.Text(), Does.Contain("Halcyon " + (Halcyon.VersionInfo.MajorInterfaceVersion + 1)).And.Contain("newer major"));
            }
        }

        [TestCase(0, "the level it needs")]
        [TestCase(4, "a newer level of its own major (the rollback)")]
        public void ADatabaseAtOrAboveTheLevelIsNeverRefusedAndTheStartGoesOn(int above, string what)
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), _ => Level("core", SchemaRequirements.Core + above, ("major", Halcyon.VersionInfo.MajorInterfaceVersion)));

                Assert.That(exit, Is.EqualTo(GotPastTheGate), what + ": " + log.Text());
            }
        }

        [Test]
        public void ADatabaseThatCannotBeReadIsOneWarningAndTheStartGoesOnAsItDidBeforeTheGate()
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), _ => throw new TimeoutException("Unable to connect to any of the specified MySQL hosts: db.example.invalid hunter2"));

                Assert.That(exit, Is.EqualTo(GotPastTheGate), log.Text());
                Assert.That(log.Lines(log4net.Core.Level.Warn).Where(l => l.Contains("could not be checked")).ToList(), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("could not be checked").And.Contain("TimeoutException"));
                Assert.That(log.Text(), Does.Not.Contain("hunter2").And.Not.Contain("db.example.invalid"), "the exception's message is never written");
            }
        }

        [Test]
        public void AServiceThatNamesNoDatabaseIsNotChecked()
        {
            int reads = 0;

            int exit = Run(Definition(databaseListed: false), _ => { reads++; return SchemaState.NoTable; });

            Assert.That(exit, Is.EqualTo(GotPastTheGate));
            Assert.That(reads, Is.EqualTo(0));
        }

        [Test]
        public void ADatabaseIsReadOnceBeforeTheHostedServicesStart()
        {
            // "Before listening and before any region loads": the gate runs before the service is built, so before any hosted service of it starts.
            List<string> order = new List<string>();
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(), connection => { order.Add("read"); return Level("core", SchemaRequirements.Core); });

                Assert.That(exit, Is.EqualTo(GotPastTheGate), log.Text());
                Assert.That(order, Is.EqualTo(new[] { "read" }));
            }
        }

        [Test]
        public void ATargetListThatThrowsIsExitCodeOneAndTheTypeOnlyIsLogged()
        {
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(Definition(targets: _ => throw new FormatException("Password=hunter2 is not valid")), _ => SchemaState.NoTable);

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), log.Text());
                Assert.That(log.Text(), Does.Contain("FormatException").And.Not.Contain("hunter2"));
            }
        }
    }
}
