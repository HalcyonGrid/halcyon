using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>Bounded inputs (ADR 0034 point 5, review L2 and L3): every key is built from a namespace and one checked id; values and lifetimes have limits.</summary>
    [TestFixture]
    public sealed class SharedKeysTests
    {
        [Test]
        public void EveryNamespaceTheGridUsesIsListedOnceHereAndNoneIsAPrefixOfAnother()
        {
            string[] names = SharedKeys.All.Select(n => n.Name).ToArray();

            Assert.That(names, Is.Unique);
            foreach (string name in names)
            {
                Assert.That(name, Does.Match("^[a-z]+$"), "a namespace is lower-case letters");
                foreach (string other in names.Where(o => o != name))
                    Assert.That((other + ":").StartsWith(name + ":", StringComparison.Ordinal), Is.False, name + " must not be a prefix of " + other);
            }
        }

        [Test]
        public void TheListHoldsEveryNamespaceFieldAndTheNamesAreTheDocumentedOnes()
        {
            // A namespace added as a field and forgotten in All would escape the prefix test above.
            string[] declared = typeof(SharedKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(SharedKeyNamespace))
                .Select(f => ((SharedKeyNamespace)f.GetValue(null)).Name)
                .OrderBy(n => n).ToArray();

            Assert.That(SharedKeys.All.Select(n => n.Name).OrderBy(n => n), Is.EqualTo(declared));
            Assert.That(declared, Is.EqualTo(new[] { "adminidem", "held", "imrate", "invreg", "msgsrv", "msgsrvidx", "notbefore", "probe", "throttle", "token", "tokenid", "tokens", "websession", "websessiongen", "websessionof", "websignin", "websigninstep", "websigninused" }));
        }

        [Test]
        public void TheBrowserSessionsGenerationIsOneKeyOfItsOwnNamespaceWithNoHyphen()
        {
            // Review L3 of item C4: the generation replaces a scan of the keyspace. One key, named as the messaging servers' index is (an index-style single key).
            Assert.That(SharedKeys.WebSessionGeneration.Key("0").ToString(), Is.EqualTo("halcyon:websessiongen:0"));
            Assert.That(SharedKeys.WebSessionGeneration.Name, Does.Not.Contain("-"));
            Assert.That(SharedKeys.WebSessionGeneration.Rule, Is.EqualTo(SharedKeyRule.Hex));
            Assert.That(SharedKeys.All, Does.Contain(SharedKeys.WebSessionGeneration));
            Assert.That(SharedKeys.WebSession.Prefix, Is.Not.EqualTo(SharedKeys.WebSessionGeneration.Prefix));
        }

        [Test]
        public void TheBrowserSessionsHaveTheirOwnHexNamespacesAndNoneIsTheBridgesOrTheProbes()
        {
            // ADR 0051 decision 10 (brief 123 item C4 stage 1): the sign-in token, its used mark, the session and the account's index; keys are hashes and ids, never the value a browser holds.
            string hash = new string('a', 64);
            Guid account = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

            Assert.That(SharedKeys.WebSignIn.Key(hash).ToString(), Is.EqualTo("halcyon:websignin:" + hash));
            Assert.That(SharedKeys.WebSignInUsed.Key(hash).ToString(), Is.EqualTo("halcyon:websigninused:" + hash));
            Assert.That(SharedKeys.WebSession.Key(hash).ToString(), Is.EqualTo("halcyon:websession:" + hash));
            Assert.That(SharedKeys.WebSessionOf.Key(account).ToString(), Is.EqualTo("halcyon:websessionof:0f8fad5b-d9cb-469f-a165-70867728950e"));
            foreach (SharedKeyNamespace ns in new[] { SharedKeys.WebSignIn, SharedKeys.WebSignInUsed, SharedKeys.WebSession, SharedKeys.WebSessionOf })
            {
                Assert.That(ns.Rule, Is.EqualTo(SharedKeyRule.Hex));
                Assert.That(ns.Prefix, Does.Not.StartWith(SharedKeys.ImRate.Prefix).And.Not.StartWith(SharedKeys.Probe.Prefix));
            }
            Assert.Catch<ArgumentException>(() => SharedKeys.WebSession.Key("Zm9vYmFy"), "a key is built from a hash, never the value the browser holds");
            Assert.That(SharedKeys.WebSignInMaxValueBytes, Is.GreaterThan(100).And.LessThan(SharedKeys.DefaultMaxValueBytes));
            Assert.That(SharedKeys.WebSessionMaxValueBytes, Is.GreaterThan(100).And.LessThan(SharedKeys.DefaultMaxValueBytes));
        }

        [Test]
        public void TheMessagingServerRegistryHasItsOwnNamespacesAndNoneIsTheInstantMessageBridgesOrTheProbes()
        {
            // The bridge's Valkey user is limited to halcyon:imrate:* and halcyon:probe:* and must not be widened (brief 35 stage 3, ACL note): the registry's keys are in neither.
            string hash = new string('a', 32);

            Assert.That(SharedKeys.MessageServer.Key(hash).ToString(), Is.EqualTo("halcyon:msgsrv:" + hash));
            Assert.That(SharedKeys.MessageServerIndex.Key("0").ToString(), Is.EqualTo("halcyon:msgsrvidx:0"));
            foreach (SharedKeyNamespace ns in new[] { SharedKeys.MessageServer, SharedKeys.MessageServerIndex })
            {
                Assert.That(ns.Prefix, Does.Not.StartWith(SharedKeys.ImRate.Prefix).And.Not.StartWith(SharedKeys.Probe.Prefix));
                Assert.That(ns.Rule, Is.EqualTo(SharedKeyRule.Hex));
            }
            Assert.Catch<ArgumentException>(() => SharedKeys.MessageServer.Key("http://127.0.0.1:8006"), "a key is built from a hash, never a URI");
            Assert.That(SharedKeys.MessageServerMaxValueBytes, Is.GreaterThan(3 * 256).And.LessThan(SharedKeys.DefaultMaxValueBytes));
        }

        [Test]
        public void TheUserServersListOfHeldSessionsIsHalcyonHeldAndAnAgentsId()
        {
            // ADR 0048 point 5: halcyon:held:<agent id>, in neither the bridge's ACL (imrate, probe) nor another namespace's.
            Guid agent = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

            Assert.That(SharedKeys.Held.Key(agent).ToString(), Is.EqualTo("halcyon:held:0f8fad5b-d9cb-469f-a165-70867728950e"));
            Assert.That(SharedKeys.Held.Rule, Is.EqualTo(SharedKeyRule.Hex));
            Assert.That(SharedKeys.Held.Prefix, Does.Not.StartWith(SharedKeys.ImRate.Prefix).And.Not.StartWith(SharedKeys.Probe.Prefix));
            Assert.Catch<ArgumentException>(() => SharedKeys.Held.Key("1099511628032000 other"), "a key is built from an id, never free text");
        }

        [Test]
        public void TheInstantMessageBridgesRateCountersHaveTheirOwnWordNamespaceWithTheIdsItBuilds()
        {
            Assert.That(SharedKeys.ImRate.Rule, Is.EqualTo(SharedKeyRule.Word));
            Assert.That(SharedKeys.ImRate.Key("m-a-abc12345").ToString(), Is.EqualTo("halcyon:imrate:m-a-abc12345"));
            Assert.That(SharedKeys.ImRate.Key("k-" + new string('x', 64) + "-" + Guid.NewGuid().ToString("N")), Is.Not.Null, "the longest key the bridge builds");
            Assert.Catch<ArgumentException>(() => SharedKeys.ImRate.Key("f-10.0.0.7"), "an address is hashed first");
        }

        [Test]
        public void AKeyIsRootNamespaceAndId()
        {
            Guid id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

            Assert.That(SharedKeys.Registration.Key(id).ToString(), Is.EqualTo("halcyon:invreg:0f8fad5b-d9cb-469f-a165-70867728950e"));
            Assert.That(SharedKeys.NotBefore.Key(id).ToString(), Is.EqualTo("halcyon:notbefore:0f8fad5b-d9cb-469f-a165-70867728950e"));
            Assert.That(SharedKeys.Token.Key(new string('a', 64)).ToString(), Is.EqualTo("halcyon:token:" + new string('a', 64)));
            Assert.That(SharedKeys.Registration.Prefix, Is.EqualTo("halcyon:invreg:"));
        }

        [TestCase("")]
        [TestCase("with space")]
        [TestCase("line\nbreak")]
        [TestCase("a:b")]
        [TestCase("UPPER")]
        [TestCase("café")]
        [TestCase("a*")]
        public void AHexIdWithAnythingElseIsAnArgumentExceptionAndNotAKey(string id)
        {
            Assert.Catch<ArgumentException>(() => SharedKeys.Token.Key(id));
        }

        [Test]
        public void AnIdOfTheNamespaceLongestIsAcceptedAndOneLongerIsNot()
        {
            Assert.That(SharedKeys.Token.MaxIdLength, Is.EqualTo(128));
            Assert.That(SharedKeys.Token.Key(new string('a', 128)).ToString(), Does.EndWith(new string('a', 128)));
            Assert.Catch<ArgumentException>(() => SharedKeys.Token.Key(new string('a', 129)));
        }

        [Test]
        public void AWordIdTakesLettersDigitsUnderscoreAndHyphenOnly()
        {
            // No namespace uses the rule today; the next consumer's may.
            SharedKeyNamespace word = new SharedKeyNamespace("sample", SharedKeyRule.Word);

            Assert.That(word.Key("Abc_9-x").ToString(), Does.EndWith("Abc_9-x"));
            Assert.Catch<ArgumentException>(() => word.Key("a b"));
            Assert.Catch<ArgumentException>(() => word.Key("a:b"));
        }

        [Test]
        public void TheThrottleNamespaceTakesTheLoginThrottlesKeysButNotControlCharactersOrMoreThan256()
        {
            Assert.That(SharedKeys.Throttle.Rule, Is.EqualTo(SharedKeyRule.Text));
            Assert.That(SharedKeys.Throttle.Key("viewer:pair:3fa4c1:10.0.0.7").ToString(), Is.EqualTo("halcyon:throttle:viewer:pair:3fa4c1:10.0.0.7"));
            Assert.That(SharedKeys.Throttle.Key("name:test admin").ToString(), Is.EqualTo("halcyon:throttle:name:test admin"));
            Assert.That(SharedKeys.Throttle.Key(new string('k', 256)), Is.Not.Null);
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key(new string('k', 257)));
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key("a\nb"));
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key("a\0b"));
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key("café"));
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key(""));
            Assert.Catch<ArgumentException>(() => SharedKeys.Throttle.Key(null));
        }

        [Test]
        public void AGuidKeyUsesTheDForm()
        {
            Assert.That(SharedKeys.Tokens.Key(Guid.Empty).ToString(), Is.EqualTo("halcyon:tokens:00000000-0000-0000-0000-000000000000"));
        }

        [Test]
        public void AValueOverItsLimitIsRefusedAndOneAtTheLimitIsNot()
        {
            SharedKeys.CheckValue(new string('v', SharedKeys.DefaultMaxValueBytes), SharedKeys.DefaultMaxValueBytes);
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckValue(new string('v', SharedKeys.DefaultMaxValueBytes + 1), SharedKeys.DefaultMaxValueBytes));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckValue(new string('v', 257), 256));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckValue(null, 256));
        }

        [Test]
        public void TheLimitIsInBytesNotCharacters()
        {
            // 129 two-byte characters are 258 bytes.
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckValue(new string('é', 129), 256));
            SharedKeys.CheckValue(new string('é', 128), 256);
        }

        [Test]
        public void ALifetimeIsFromAMillisecondTo400Days()
        {
            SharedKeys.CheckTtl(TimeSpan.FromMilliseconds(1));
            SharedKeys.CheckTtl(TimeSpan.FromDays(400));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckTtl(TimeSpan.Zero));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckTtl(TimeSpan.FromTicks(5000)));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckTtl(TimeSpan.FromSeconds(-1)));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckTtl(TimeSpan.FromDays(500)));
            Assert.Catch<ArgumentException>(() => SharedKeys.CheckTtl(TimeSpan.MaxValue));
        }
    }
}
