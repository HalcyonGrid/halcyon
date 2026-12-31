using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// What every service built on the host answers over HTTP, checked on the service's own <see cref="ServiceDefinition{TSettings}"/> in process
    /// on a free port: derive from this in the service's test project, say how its settings are made and which route needs the token, and the service
    /// inherits <see cref="HealthContract"/>, <see cref="TokenContract"/> (with a rotation) and <see cref="PathContract"/> without calling any of
    /// them. With <see cref="ServiceStartupContractTests{TSettings}"/> (how a start-up fails, in process) and <see cref="ServiceProcessContractTests"/>
    /// (the real executable and its signals) it is the third of the three base classes that make a new service's tests its golden file, its own
    /// routes and three short derived classes.
    /// <para>
    /// The service needs no database for this: the settings it is given must be enough for <c>app.Start()</c>, and a service that opens a store in a
    /// hosted service has to give it one that starts (a stand-in) or an in-memory one. The derived class's own tests use <see cref="App"/>,
    /// <see cref="BaseUrl"/> and <see cref="ServiceToken"/>.
    /// </para>
    /// </summary>
    [TestFixture]
    public abstract class ServiceContractTests<TSettings> where TSettings : ServiceSettings
    {
        /// <summary>The service's definition, as its <c>Main</c> passes it to <c>ServiceProgram.Run</c>.</summary>
        protected abstract ServiceDefinition<TSettings> Definition { get; }

        /// <summary>
        /// The service's settings with everything it needs to start and a token that passes the host's checks (24 characters or more, not one
        /// character repeated), and nothing else. The host sets the listen address and the port (a free one) and, for the rotation case, a previous token.
        /// </summary>
        protected abstract TSettings ValidSettings();

        /// <summary>A route of the service that needs the token and answers <c>GET</c> with 200 (<c>/offline/v1/status</c>).</summary>
        protected abstract string ServiceRoute { get; }

        /// <summary>
        /// What the service's exempt routes (<see cref="ServiceAppBuilder.ExemptFromToken"/>) answer with no token: one probe for each declared route, with a status that is
        /// not 401. A service that declares none (the default, and the offline service) leaves this empty and the contract then proves that every path it might leave open
        /// needs the token.
        /// </summary>
        protected virtual IEnumerable<ExemptProbe> ExemptProbes()
        {
            return Enumerable.Empty<ExemptProbe>();
        }

        /// <summary>
        /// True when the service declared <see cref="ServiceAppBuilder.AnswerUnknownPaths"/> (the grid pages): a path that matches no endpoint is then a <c>404</c> with no token asked, and the contract proves
        /// that a path that matches one the token protects is still the one <c>401</c>, in every spelling. False by default: every unknown path is the <c>401</c>.
        /// </summary>
        protected virtual bool UnknownPathsAre404 { get { return false; } }

        /// <summary>The running service, started before each test and disposed after it.</summary>
        protected ServiceApp App { get; private set; }

        /// <summary>Where it listens: <c>http://127.0.0.1:port</c>, no trailing slash.</summary>
        protected string BaseUrl { get; private set; }

        /// <summary>The token <see cref="ValidSettings"/> gave it.</summary>
        protected string ServiceToken { get; private set; }

        private static string UrlOf(ServiceApp app)
        {
            return app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1").TrimEnd('/');
        }

        private TSettings Settings()
        {
            TSettings settings = ValidSettings();
            settings.ListenAddress = "127.0.0.1";
            settings.Port = 0;
            Assert.That(settings.Problems(), Is.Empty, "ValidSettings() must be settings the service starts with");
            return settings;
        }

        [SetUp]
        public void StartTheService()
        {
            TSettings settings = Settings();
            ServiceToken = settings.Token;
            App = ServiceProgram.CreateApp(Definition, settings);
            App.Start();
            BaseUrl = UrlOf(App);
        }

        [TearDown]
        public void StopTheService()
        {
            App?.Dispose();
        }

        [Test]
        public async Task TheHealthEndpointsAreTheContractAndTheServiceRouteKeepsAnsweringWhileItDrains()
        {
            await HealthContract.Assert(BaseUrl, App.Health.BeginShutdown, BaseUrl + ServiceRoute, ServiceToken);
        }

        [Test]
        public async Task TheServiceRouteNeedsTheTokenAndRefusesEveryWrongOneIdentically()
        {
            await TokenContract.Assert(BaseUrl + ServiceRoute, ServiceToken);
        }

        [Test]
        public async Task DuringARotationEitherTokenIsLetThroughAndAThirdGetsTheIdenticalRefusal()
        {
            TSettings settings = Settings();
            string previous = settings.Token + "-the-previous-one";
            settings.PreviousToken = previous;
            Assert.That(settings.Problems(), Is.Empty);

            using (ServiceApp rotating = ServiceProgram.CreateApp(Definition, settings))
            {
                rotating.Start();

                await TokenContract.Assert(UrlOf(rotating) + ServiceRoute, settings.Token, previousToken: previous);
            }
        }

        [Test]
        public async Task NothingButTheHealthPathsIsOpenWhateverTheMethodAndHoweverThePathIsWritten()
        {
            await PathContract.AssertEverythingButTheHealthPathsIsRefusedIdentically(BaseUrl, ServiceRoute, UnknownPathsAre404);
        }

        [Test]
        public async Task OnlyTheRoutesTheServiceDeclaredAreExemptFromTheTokenAndNothingNearThemIs()
        {
            await ExemptContract.Assert(BaseUrl, ServiceToken, App.TokenExemptions, ExemptProbes(), UnknownPathsAre404, ServiceRoute);
        }
    }
}
