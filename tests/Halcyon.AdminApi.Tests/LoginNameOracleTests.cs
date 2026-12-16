using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The admin API login must count the spellings of a name that is no account's as it counts those of an account (a review of 2026-12-16): the user table reads accents and case as one name, so a caller must not tell
    /// the accounts from the other names by whether a variant of a name it failed at shares the counter. The same script runs against a real name and an unknown one and the two observations are held equal.
    /// </summary>
    [TestFixture]
    public class LoginNameOracleTests
    {
        private static readonly TimeSpan Slowing = TimeSpan.FromMilliseconds(250);

        private static async Task<(bool Throttled, bool Slowed)> Observe(AuthFixture auth, string name, IPAddress from)
        {
            Stopwatch clock = Stopwatch.StartNew();
            AdminLogin.Outcome outcome = await auth.Login.LoginAsync(name, "guess", from, auth.Store);
            return (outcome.Throttled, clock.Elapsed >= Slowing - TimeSpan.FromMilliseconds(60));
        }

        private static async Task<List<(bool Throttled, bool Slowed)>> Run(string name, string[] variants)
        {
            // Three failures from one address at one name, then refused; the name's failures from anywhere slow the answer to a failure after the second.
            using AuthFixture auth = new AuthFixture(limits: new ThrottleLimits(3, 1000, TimeSpan.FromMinutes(15)) { DelayAfterNameFailures = 2, DelayStep = Slowing, DelayMax = Slowing });
            auth.Login.FailureFloor = TimeSpan.Zero;

            IPAddress attacker = IPAddress.Parse("203.0.113.7");
            for (int i = 0; i < 3; i++)
                Assert.That((await Observe(auth, name, attacker)).Throttled, Is.False, "failure " + i);

            List<(bool, bool)> seen = new List<(bool, bool)>();
            int host = 20;
            foreach (string variant in variants)
            {
                seen.Add((await Observe(auth, variant, attacker)).Throttled ? (true, false) : (false, false));
                seen.Add((false, (await Observe(auth, variant, IPAddress.Parse("203.0.113." + host++))).Slowed));
            }
            return seen;
        }

        [Test]
        public async Task TheVariantsOfAnUnknownNameAreThrottledAndSlowedAsThoseOfARealNameAre()
        {
            List<(bool Throttled, bool Slowed)> real = await Run("Grid Owner", new[] { "Gríd Ówner", "GRID OWNER", "  grid   öwner " });
            List<(bool Throttled, bool Slowed)> unknown = await Run("Nobody Here", new[] { "Nóbódy Hére", "NOBODY HERE", "  nobody   hëre " });

            Assert.That(real.Select(o => o.Throttled), Is.EqualTo(new[] { true, false, true, false, true, false }), "a real name's variants are refused from the address that failed, and not from a new one");
            Assert.That(real.Select(o => o.Slowed), Is.EqualTo(new[] { false, true, false, true, false, true }), "and a failure at them is held back by the name's failures");
            Assert.That(unknown, Is.EqualTo(real), "an unknown name's variants are counted exactly as a real name's");
        }

        [Test]
        public async Task ANameThatIsNotTheSameNameIsNotCountedWithIt()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 1000));
            auth.Login.FailureFloor = TimeSpan.Zero;
            IPAddress attacker = IPAddress.Parse("203.0.113.7");
            for (int i = 0; i < 3; i++)
                await Observe(auth, "Nobody Here", attacker);

            Assert.That((await Observe(auth, "Nobody There", attacker)).Throttled, Is.False);
            Assert.That((await Observe(auth, "Nobod yHere", attacker)).Throttled, Is.False, "the same letters split elsewhere");
            Assert.That((await Observe(auth, "Nobody Here", attacker)).Throttled, Is.True);
        }
    }
}
