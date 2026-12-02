using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// The start-up failure policy every service built on the host has (docs/service-host.md, "Exit codes"), checked on the service's own
    /// <see cref="ServiceDefinition{TSettings}"/> with <c>ServiceProgram.Run</c> in process, so it is quick: derive from this in the service's test
    /// project, say how the service starts, and it inherits every case. A start-up that fails ends with its documented exit code and a
    /// <c>Fatal</c> line, and no exception message and no token is ever logged. The cases that need a real process and a signal (the stop and
    /// the drain) are <see cref="ServiceProcessContractTests"/>.
    /// </summary>
    [TestFixture]
    public abstract class ServiceStartupContractTests<TSettings> where TSettings : ServiceSettings
    {
        private const string FaultSecret = "the-secret-in-the-exception-message";

        private string m_directory;

        /// <summary>The service's definition, as its <c>Main</c> passes it to <c>ServiceProgram.Run</c>.</summary>
        protected abstract ServiceDefinition<TSettings> Definition { get; }

        /// <summary>A token that passes the host's checks.</summary>
        protected abstract string Token { get; }

        /// <summary>Everything that starts the service, in the environment (<c>HALCYON__SECTION__KEY</c>): its token and every setting it cannot default. The host adds the port and the address.</summary>
        protected abstract Hashtable ValidEnvironment();

        private string Variable(string key)
        {
            return "HALCYON__" + Definition.Section.ToUpperInvariant() + "__" + key.ToUpperInvariant();
        }

        [SetUp]
        public void MakeADirectory()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-startup-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveIt()
        {
            Directory.Delete(m_directory, true);
        }

        private Hashtable Environment(Action<Hashtable> change = null)
        {
            Hashtable environment = ValidEnvironment();
            environment[Variable("listen_address")] = "127.0.0.1";
            environment[Variable("port")] = "0";
            change?.Invoke(environment);
            return environment;
        }

        private int Run(ServiceDefinition<TSettings> definition, Hashtable environment, string settingsFile = null)
        {
            ServiceRunContext context = new ServiceRunContext { Environment = environment, ConfigureLogging = false, HandleCrashes = false };
            return ServiceProgram.Run(new[] { "-config=" + (settingsFile ?? Path.Combine(m_directory, "not-there.toml")) }, definition, context);
        }

        /// <summary>The service's definition with one more hosted service, which throws what it is told to when it starts.</summary>
        private ServiceDefinition<TSettings> WithAHostedServiceThatThrows(Func<Exception> exception)
        {
            ServiceDefinition<TSettings> original = Definition;
            return new ServiceDefinition<TSettings>(original.Section, original.LogTag, original.ConfigFileName, original.ReadSettings,
                (builder, settings) =>
                {
                    original.Configure(builder, settings);
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Throwing(exception)));
                })
            {
                CommandLineKeys = original.CommandLineKeys,
                SecretKeys = original.SecretKeys,
            };
        }

        private sealed class Throwing : IHostedService
        {
            private readonly Func<Exception> m_exception;

            public Throwing(Func<Exception> exception)
            {
                m_exception = exception;
            }

            public Task StartAsync(CancellationToken cancellationToken)
            {
                throw m_exception();
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }
        }

        [Test]
        public void ARunWithTheValidEnvironmentGetsAsFarAsListeningSoTheOtherCasesFailForTheirOwnReason()
        {
            // Not a start of the real thing (Run waits for SIGTERM); the settings are valid, and a hosted service that throws is the way out.
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(WithAHostedServiceThatThrows(() => new InvalidOperationException(FaultSecret)), Environment());

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.StartFailed), "valid settings reach the hosted services: " + log.Text());
            }
        }

        [TestCase(typeof(InvalidOperationException))]
        [TestCase(typeof(IOException))]
        [TestCase(typeof(SocketException))]
        [TestCase(typeof(TimeoutException))]
        [TestCase(typeof(ArgumentException))]
        public void AHostedServiceThatThrowsWhenItStartsIsExitCodeThreeWhateverTheTypeAndItsMessageIsNeverLogged(Type type)
        {
            using (LogCapture log = new LogCapture())
            {
                Func<Exception> exception = () => type == typeof(SocketException) ? new SocketException(10061) : (Exception)Activator.CreateInstance(type, FaultSecret);
                int exit = Run(WithAHostedServiceThatThrows(exception), Environment());

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.StartFailed), log.Text());
                Assert.That(log.Lines(log4net.Core.Level.Fatal), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("failed to start").And.Contain(type.Name));
                Assert.That(log.Text(), Does.Not.Contain(FaultSecret), "an exception's message is never written");
                Assert.That(log.Text(), Does.Not.Contain(Token));
            }
        }

        /// <summary>The service's definition whose <c>ReadSettings</c> throws: a bad value in <c>new Uri(...)</c>, an enum, a connection-string builder.</summary>
        private ServiceDefinition<TSettings> WithReadSettingsThatThrows(Func<Exception> exception)
        {
            ServiceDefinition<TSettings> original = Definition;
            return new ServiceDefinition<TSettings>(original.Section, original.LogTag, original.ConfigFileName,
                source => throw exception(), original.Configure)
            {
                CommandLineKeys = original.CommandLineKeys,
                SecretKeys = original.SecretKeys,
            };
        }

        [TestCase(typeof(FormatException))]
        [TestCase(typeof(ArgumentException))]
        [TestCase(typeof(InvalidOperationException))]
        [TestCase(typeof(UriFormatException))]
        public void AnExceptionFromReadingTheSettingsIsExitCodeOneAndALineThatNamesTheTypeAndNeverTheMessage(Type type)
        {
            const string secret = "Password=hunter2 is not valid";
            using (LogCapture log = new LogCapture())
            {
                int exit = Run(WithReadSettingsThatThrows(() => (Exception)Activator.CreateInstance(type, secret)), Environment());

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), "an exception there is not a runtime abort (134): " + log.Text());
                Assert.That(log.Lines(log4net.Core.Level.Fatal), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("settings could not be read").And.Contain(type.Name));
                Assert.That(log.Text(), Does.Not.Contain("hunter2"), "an exception's message is never written: it holds the value that was wrong");
                Assert.That(log.Text(), Does.Not.Contain(Token));
            }
        }

        [Test]
        public void AListenAddressThatCannotBeResolvedIsExitCodeTwo()
        {
            using (LogCapture log = new LogCapture())
            {
                Hashtable environment = Environment(e => e[Variable("listen_address")] = "nohost.invalid");

                Assert.That(Run(Definition, environment), Is.EqualTo(ServiceExitCodes.CannotListen), log.Text());
                Assert.That(log.Text(), Does.Contain("nohost.invalid"));
                Assert.That(log.Text(), Does.Not.Contain(Token));
            }
        }

        [Test]
        public void APortThatIsTakenIsExitCodeTwo()
        {
            TcpListener taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            try
            {
                int port = ((IPEndPoint)taken.LocalEndpoint).Port;
                Hashtable environment = Environment(e => e[Variable("port")] = port.ToString());

                Assert.That(Run(Definition, environment), Is.EqualTo(ServiceExitCodes.CannotListen));
            }
            finally
            {
                taken.Stop();
            }
        }

        [Test]
        public void ASettingThatIsAProblemIsExitCodeOneAndAFatalLineThatNamesItAndNeverTheToken()
        {
            using (LogCapture log = new LogCapture())
            {
                Hashtable environment = Environment(e => e[Variable("token")] = "short");

                Assert.That(Run(Definition, environment), Is.EqualTo(ServiceExitCodes.BadConfiguration));
                Assert.That(log.Lines(log4net.Core.Level.Fatal), Is.Not.Empty);
                Assert.That(log.Text(), Does.Contain("[" + Definition.Section + "] token"));
            }
        }

        [Test]
        public void AMistypedNumberIsExitCodeOne()
        {
            using (LogCapture log = new LogCapture())
            {
                Hashtable environment = Environment(e => e[Variable("port")] = "abc");

                Assert.That(Run(Definition, environment), Is.EqualTo(ServiceExitCodes.BadConfiguration));
                Assert.That(log.Text(), Does.Contain("[" + Definition.Section + "] port is not a whole number"));
            }
        }

        [Test]
        public void ATokenWrittenInTheSettingsFileIsExitCodeOneAndTheValueIsNeverLogged()
        {
            string file = Path.Combine(m_directory, "settings.toml");
            File.WriteAllText(file, "[" + Definition.Section + "]\ntoken = \"" + Token + "\"\n");

            using (LogCapture log = new LogCapture())
            {
                Hashtable environment = Environment(e => e.Remove(Variable("token")));

                Assert.That(Run(Definition, environment, file), Is.EqualTo(ServiceExitCodes.BadConfiguration));
                Assert.That(log.Text(), Does.Contain("sets token in [" + Definition.Section + "]"));
                Assert.That(log.Text(), Does.Not.Contain(Token));
            }
        }

        [Test]
        public void ASecretPastedOnALineOfItsOwnIsExitCodeOneAndNothingOfTheLineIsLogged()
        {
            // The parser reads text before the first '=' as a key, and a base64 token's padding as a bad value: that key is the token.
            const string pasted = "dGhpcy1pcy1hLXNlY3JldC10b2tlbg==";
            string file = Path.Combine(m_directory, "settings.toml");
            File.WriteAllText(file, "[" + Definition.Section + "]\n" + pasted + "\n");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Run(Definition, Environment(), file), Is.EqualTo(ServiceExitCodes.BadConfiguration));
                Assert.That(log.Text(), Does.Contain("line 2 is not key = value"));
                Assert.That(log.Text(), Does.Not.Contain("dGhpcy"), "no fragment of the line");
                Assert.That(log.Text(), Does.Not.Contain("tlbg"));
            }
        }

        [Test]
        public void ATomlSyntaxErrorIsExitCodeOneAndNoFragmentOfTheValueIsLogged()
        {
            string file = Path.Combine(m_directory, "settings.toml");
            File.WriteAllText(file, "[" + Definition.Section + "]\ntoken = " + Token + "\n");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Run(Definition, Environment(), file), Is.EqualTo(ServiceExitCodes.BadConfiguration));
                Assert.That(log.Text(), Does.Contain("line 2").And.Contain("'token'"));
                Assert.That(log.Text(), Does.Not.Contain(Token));
                Assert.That(log.Text(), Does.Not.Contain(Token.Substring(0, Math.Min(8, Token.Length))), "nor the start of it");
            }
        }
    }
}
