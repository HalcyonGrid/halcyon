using System;
using System.Collections;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.WebSession
{
    /// <summary>
    /// The login answer's two fields that let a grid's pages sign the account in (ADR 0051 decision 10, brief 123 item C4 stage 1): <c>openid_url</c> and <c>openid_token</c>, present together or not at all; a service that
    /// issues them is asked once per successful login, and a failure of it is a login without the fields, never a failed login.
    /// </summary>
    [TestFixture]
    public class LoginWebSignInTests
    {
        private static readonly UUID Account = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        private sealed class Issuer : IWebSignInIssuer
        {
            public WebSignIn Answer;
            public bool Throw;
            public int Calls;
            public UUID LastAccount;
            public UUID LastSession;

            public WebSignIn Issue(UUID account, UUID loginSession)
            {
                Calls++;
                LastAccount = account;
                LastSession = loginSession;
                if (Throw)
                    throw new InvalidOperationException("the shared store is away");
                return Answer;
            }
        }

        private sealed class TestLogin : LoginService
        {
            public TestLogin() : base(null, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        private static Hashtable Fields(LoginResponse response)
        {
            return (Hashtable)response.ToXmlRpcResponse().Value;
        }

        private static LoginResponse Response()
        {
            return new LoginResponse { Firstname = "Test", Lastname = "User", AgentID = Account, SessionID = Session, CurrencySymbol = String.Empty };
        }

        [Test]
        public void TheFieldsAreWrittenTogetherWhenBothAreSet()
        {
            LoginResponse response = Response();
            response.OpenIdUrl = "https://grid.example.org/session";
            response.OpenIdToken = "token=" + new string('A', 43);

            Hashtable fields = Fields(response);

            Assert.That(fields["openid_url"], Is.EqualTo("https://grid.example.org/session"));
            Assert.That(fields["openid_token"], Is.EqualTo("token=" + new string('A', 43)));
        }

        [TestCase(null, null)]
        [TestCase("", "")]
        [TestCase("https://grid.example.org/session", null)]
        [TestCase(null, "token=abc")]
        [TestCase("https://grid.example.org/session", "")]
        public void NeitherFieldIsWrittenUnlessBothAreSet(string url, string token)
        {
            LoginResponse response = Response();
            response.OpenIdUrl = url;
            response.OpenIdToken = token;

            Hashtable fields = Fields(response);

            Assert.That(fields.ContainsKey("openid_url"), Is.False);
            Assert.That(fields.ContainsKey("openid_token"), Is.False);
        }

        [Test]
        public void ASuccessfulLoginAsksTheIssuerOnceForThatAccountAndSession()
        {
            Issuer issuer = new Issuer { Answer = new WebSignIn("https://grid.example.org/session", "token=" + new string('B', 43)) };
            TestLogin login = new TestLogin { WebSignIn = issuer };
            LoginResponse response = Response();

            login.AddWebSignIn(response, Account, Session);

            Assert.That(issuer.Calls, Is.EqualTo(1));
            Assert.That(issuer.LastAccount, Is.EqualTo(Account));
            Assert.That(issuer.LastSession, Is.EqualTo(Session));
            Assert.That(Fields(response)["openid_url"], Is.EqualTo("https://grid.example.org/session"));
        }

        [Test]
        public void WithNoIssuerTheAnswerHasNoFields()
        {
            TestLogin login = new TestLogin();
            LoginResponse response = Response();

            login.AddWebSignIn(response, Account, Session);

            Assert.That(Fields(response).ContainsKey("openid_url"), Is.False);
        }

        [Test]
        public void AnIssuerThatHasNothingToGiveLeavesTheAnswerAlone()
        {
            Issuer issuer = new Issuer { Answer = null };
            TestLogin login = new TestLogin { WebSignIn = issuer };
            LoginResponse response = Response();

            login.AddWebSignIn(response, Account, Session);

            Assert.That(issuer.Calls, Is.EqualTo(1));
            Assert.That(Fields(response).ContainsKey("openid_token"), Is.False);
        }

        [Test]
        public void AnIssuerThatThrowsIsALoginWithoutTheFieldsNeverAFailedLogin()
        {
            Issuer issuer = new Issuer { Throw = true };
            TestLogin login = new TestLogin { WebSignIn = issuer };
            LoginResponse response = Response();

            Assert.That(() => login.AddWebSignIn(response, Account, Session), Throws.Nothing);

            Assert.That(Fields(response).ContainsKey("openid_url"), Is.False);
        }

        [Test]
        public void AnAnswerThatCarriesAnEmptyTokenIsNotWritten()
        {
            Issuer issuer = new Issuer { Answer = new WebSignIn("https://grid.example.org/session", "") };
            TestLogin login = new TestLogin { WebSignIn = issuer };
            LoginResponse response = Response();

            login.AddWebSignIn(response, Account, Session);

            Assert.That(Fields(response).ContainsKey("openid_url"), Is.False);
        }
    }
}
