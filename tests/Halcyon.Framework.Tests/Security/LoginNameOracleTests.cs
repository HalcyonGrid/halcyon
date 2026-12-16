using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.Security
{
    /// <summary>
    /// A visitor must not be able to tell which names are accounts by how the login throttle counts them (a review of 2026-12-16). The user table reads the spellings of a name that differ by accents and case as one name, so
    /// every such spelling of an account shares the account's counter; the spellings of a name that is no account must share one too. After the same failures under one spelling, an accent variant and a case variant of
    /// an <b>unknown</b> name must be throttled, and slowed, exactly as the same variants of a <b>real</b> name are. Each test runs the same script against a real name and an unknown one and holds the two observations equal.
    /// </summary>
    [TestFixture]
    public class LoginNameOracleTests
    {
        private static readonly TimeSpan Slowing = TimeSpan.FromMilliseconds(250);

        private string m_directory;
        private string m_savedDirectory;

        /// <summary>A login service whose account lookup is the user table's: a name is found when its first and last name read alike under the collation (here <see cref="NameFold"/> stands in for it; the real key is tested against MySQL).</summary>
        private sealed class TableLogin : LoginService
        {
            public readonly List<UserProfileData> Accounts = new List<UserProfileData>();
            public int PasswordChecks;
            public readonly MemoryThrottleCounters Counters = new MemoryThrottleCounters();

            public TableLogin() : base(null, null, null, null, null)
            {
                Throttle = Limits(Counters);
            }

            public override UserProfileData GetTheUser(string firstname, string lastname)
            {
                return Accounts.FirstOrDefault(a => NameFold.Key(a.FirstName, a.SurName) == NameFold.Key(firstname, lastname));
            }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                PasswordChecks++;
                outcome = PasswordOutcome.Rejected;
                return false;
            }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            protected override void SpendTheTimeOfACheck() { }
        }

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-name-oracle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static LoginThrottle Limits(MemoryThrottleCounters counters)
        {
            // Three failures from one address at one name, then refused; the name's failures from anywhere slow the answer to a failure after the second.
            return new LoginThrottle(counters, new ThrottleLimits(3, 1000, TimeSpan.FromMinutes(15)) { DelayAfterNameFailures = 2, DelayStep = Slowing, DelayMax = Slowing }, "viewer");
        }

        private static string Accented(string text)
        {
            return text.Replace("a", "á").Replace("e", "é").Replace("i", "í").Replace("o", "ó").Replace("u", "ú");
        }

        /// <summary>The accent variant and the case variant of a name, as one first and last name each.</summary>
        private static (string First, string Last)[] Variants(string first, string last)
        {
            return new[] { (Accented(first), Accented(last)), (first.ToUpperInvariant(), last.ToLowerInvariant()), (first + "  ", last) };
        }

        private static Hashtable Request(string first, string last)
        {
            return new Hashtable { { "first", first }, { "last", last }, { "start", "last" }, { "version", "Test Viewer 1.0" }, { "passwd", "$1$wrong" } };
        }

        private static IPEndPoint From(int host)
        {
            return new IPEndPoint(IPAddress.Parse("192.0.2." + host), 40000);
        }

        private static string Message(XmlRpcResponse response)
        {
            return (string)((Hashtable)response.Value)["message"];
        }

        /// <summary>One viewer login with a wrong password: whether the throttle refused it, and whether the answer was held back.</summary>
        private static (bool Refused, bool Slowed) Viewer(TableLogin login, string first, string last, IPEndPoint from)
        {
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { Request(first, last), "unused", new Uri("http://localhost:8002/") });
            Stopwatch clock = Stopwatch.StartNew();
            string message = Message(login.XmlRpcLoginMethod(request, from));
            return (message.StartsWith("Too many login attempts"), clock.Elapsed >= Slowing - TimeSpan.FromMilliseconds(60));
        }

        /// <summary>
        /// Three failures at one spelling from one address, then each variant from that address (the pair's refusal) and from an address of its own (the name's slowing).
        /// </summary>
        private static List<(bool Refused, bool Slowed)> Script(Func<string, string, IPEndPoint, (bool Refused, bool Slowed)> attempt, string first, string last, bool asciiOnly = false)
        {
            for (int i = 0; i < 3; i++)
                Assert.That(attempt(first, last, From(10)).Refused, Is.False, "failure " + i);

            List<(bool, bool)> seen = new List<(bool, bool)>();
            int host = 20;
            // The old web login page strips every character outside ASCII letters, digits and a few marks before it reads a name, so an accent can never reach its lookup: only the case and the spaces vary there.
            foreach ((string f, string l) in asciiOnly ? Variants(first, last).Skip(1) : Variants(first, last))
            {
                seen.Add((attempt(f, l, From(10)).Refused, false));
                seen.Add((false, attempt(f, l, From(host++)).Slowed));
            }
            return seen;
        }

        private static UserProfileData Account(string first, string last)
        {
            return new UserProfileData { ID = UUID.Random(), FirstName = first, SurName = last };
        }

        [Test]
        public void TheViewerLoginThrottlesAndSlowsTheVariantsOfAnUnknownNameAsItDoesThoseOfARealOne()
        {
            TableLogin real = new TableLogin();
            real.Accounts.Add(Account("Alice", "Jones"));
            TableLogin unknown = new TableLogin();
            unknown.Accounts.Add(Account("Alice", "Jones"));

            List<(bool Refused, bool Slowed)> ofReal = Script((f, l, from) => Viewer(real, f, l, from), "Alice", "Jones");
            List<(bool Refused, bool Slowed)> ofUnknown = Script((f, l, from) => Viewer(unknown, f, l, from), "Nobody", "Here");

            Assert.That(ofReal.Select(o => o.Refused), Is.EqualTo(new[] { true, false, true, false, true, false }), "the real name's variants are refused from the address that failed, and not from a new one");
            Assert.That(ofReal.Select(o => o.Slowed), Is.EqualTo(new[] { false, true, false, true, false, true }), "and the answer to a failure at them is held back by the name's failures");
            Assert.That(ofUnknown, Is.EqualTo(ofReal), "an unknown name's variants are counted exactly as a real name's");
        }

        [Test]
        public void ANameThatIsNotTheSameNameIsNotCountedWithIt()
        {
            TableLogin login = new TableLogin();
            for (int i = 0; i < 3; i++)
                Viewer(login, "Nobody", "Here", From(10));

            Assert.That(Viewer(login, "Nobody", "There", From(10)).Refused, Is.False, "another last name");
            Assert.That(Viewer(login, "Nobod", "yHere", From(10)).Refused, Is.False, "the same letters split elsewhere");
            Assert.That(Viewer(login, "Nobody", "Here", From(10)).Refused, Is.True, "the same name");
        }

        // ---- the old web login page ----

        private static (bool Refused, bool Slowed) OldPage(TableLogin login, string first, string last, IPEndPoint from)
        {
            // A try the throttle refuses counts no failure against its address; one it lets through, and the password fails, counts one.
            long before = login.Counters.GetAsync(login.Throttle.AddressKey(from.Address)).Result;
            Hashtable headers = new Hashtable { ["remote_addr"] = from.ToString() };
            Hashtable query = new Hashtable { ["show_login_form"] = "TRUE", ["username"] = first, ["lastname"] = last, ["password"] = "wrong", ["headers"] = headers };
            Stopwatch clock = Stopwatch.StartNew();
            login.ProcessHTMLLogin(query);
            TimeSpan took = clock.Elapsed;
            return (login.Counters.GetAsync(login.Throttle.AddressKey(from.Address)).Result == before, took >= Slowing - TimeSpan.FromMilliseconds(60));
        }

        [Test]
        public void TheOldWebLoginPageThrottlesAndSlowsTheVariantsOfAnUnknownNameAsItDoesThoseOfARealOne()
        {
            TableLogin real = new TableLogin();
            real.Accounts.Add(Account("Alice", "Jones"));
            TableLogin unknown = new TableLogin();
            unknown.Accounts.Add(Account("Alice", "Jones"));

            List<(bool Refused, bool Slowed)> ofReal = Script((f, l, from) => OldPage(real, f, l, from), "Alice", "Jones", asciiOnly: true);
            List<(bool Refused, bool Slowed)> ofUnknown = Script((f, l, from) => OldPage(unknown, f, l, from), "Nobody", "Here", asciiOnly: true);

            Assert.That(ofReal.Select(o => o.Refused), Is.EqualTo(new[] { true, false, true, false }));
            Assert.That(ofReal.Select(o => o.Slowed), Is.EqualTo(new[] { false, true, false, true }));
            Assert.That(ofUnknown, Is.EqualTo(ofReal), "an unknown name's variants are counted exactly as a real name's");
        }

        // ---- the account page ----

        [Test]
        public void TheAccountPageCountsByTheAccountSoNoSpellingOfItsNameIsCountedApart()
        {
            TableLogin login = new TableLogin();
            MemoryThrottleCounters counters = login.Counters;
            UserProfileData alice = Account("Alice", "Jones");
            login.Accounts.Add(alice);

            for (int i = 0; i < 3; i++)
                Assert.That(login.CheckAccountPassword(alice, "wrong", IPAddress.Parse("192.0.2.10")), Is.False);
            int checks = login.PasswordChecks;

            // The sign-in on the pages, under an accent variant, is the same account from the same address: refused before any password is looked at.
            Assert.That(login.CheckSignInPassword(Accented("Alice"), Accented("Jones"), "wrong", IPAddress.Parse("192.0.2.10"), out UserProfileData found), Is.EqualTo(SignInPasswordResult.Refused));
            Assert.That(login.PasswordChecks, Is.EqualTo(checks), "no password was checked: the page and the sign-in count one account");
            Assert.That(counters.GetAsync(login.Throttle.PairKey(LoginSubject.ForAccount(alice.ID.Guid), IPAddress.Parse("192.0.2.10"))).Result, Is.GreaterThan(3));
        }
    }
}
