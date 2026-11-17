using System;
using System.Linq;
using System.Net;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The client address behind a balancer (brief 35 stage 2): <c>ForwardedAddress.Resolve</c> is the one function every trust-guarded
    /// handler's address goes through. The header is believed only from a peer listed in <c>[UserServer] trusted_proxies</c>, and then
    /// the answer is the first entry from the right that is not itself a trusted proxy.
    /// </summary>
    [TestFixture]
    public class ForwardedAddressTests
    {
        private static IPEndPoint Peer(string address, int port = 50000)
        {
            return new IPEndPoint(IPAddress.Parse(address), port);
        }

        private static ForwardedResult Resolve(string peer, string[] header, string proxies)
        {
            return ForwardedAddress.Resolve(Peer(peer), header, TrustedProxies.Parse(proxies));
        }

        private static string Answer(ForwardedResult result)
        {
            return result.Endpoint.Address.ToString();
        }

        // ---- no proxies, or a peer that is not one: the header is not read -------------------------------------------------

        [Test]
        public void NoProxiesConfiguredIsToday_TheHeaderIsIgnored()
        {
            IPEndPoint peer = Peer("203.0.113.7");
            ForwardedResult result = ForwardedAddress.Resolve(peer, new[] { "10.0.0.5" }, TrustedProxies.None);

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NotBehindProxy));
            Assert.That(result.Endpoint, Is.SameAs(peer), "the very object the listener gave, so today's behaviour is byte for byte");
        }

        [Test]
        public void AnEmptySettingIsNoProxies()
        {
            Assert.That(TrustedProxies.Parse("").Count, Is.EqualTo(0));
            Assert.That(TrustedProxies.Parse("  ").Count, Is.EqualTo(0));
            Assert.That(TrustedProxies.Parse(null).Count, Is.EqualTo(0));
        }

        [Test]
        public void APeerThatIsNotAProxyHasItsOwnHeaderIgnored_ASpoofedTrustedAddressIncluded()
        {
            ForwardedResult result = Resolve("203.0.113.7", new[] { "10.0.0.5" }, "192.0.2.10");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NotBehindProxy));
            Assert.That(Answer(result), Is.EqualTo("203.0.113.7"), "a viewer cannot lend itself a trusted address by writing a header");
            Assert.That(result.Endpoint.Port, Is.EqualTo(50000), "the peer's own port is kept when the header is not used");
        }

        [Test]
        public void APeerThatIsNotAProxyWithNoHeaderIsItself()
        {
            Assert.That(Answer(Resolve("203.0.113.7", null, "192.0.2.10")), Is.EqualTo("203.0.113.7"));
            Assert.That(Answer(Resolve("203.0.113.7", Array.Empty<string>(), "192.0.2.10")), Is.EqualTo("203.0.113.7"));
        }

        // ---- a trusted proxy: the rightmost entry that is not a proxy -----------------------------------------------------

        [Test]
        public void AProxyWithOneEntryGivesThatEntry()
        {
            ForwardedResult result = Resolve("192.0.2.10", new[] { "203.0.113.9" }, "192.0.2.10");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.FromHeader));
            Assert.That(Answer(result), Is.EqualTo("203.0.113.9"));
            Assert.That(result.Endpoint.Port, Is.EqualTo(0), "the client's port is not known from a header");
        }

        [Test]
        public void ABalancerChainIsWalkedFromTheRight()
        {
            // client, proxy2 (appended by proxy1), and the peer is proxy1's successor, proxy3.
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "203.0.113.9, 192.0.2.20" }, "192.0.2.0/24")), Is.EqualTo("203.0.113.9"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "203.0.113.9, 192.0.2.20, 192.0.2.21" }, "192.0.2.0/24")), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void AnEntryTheClientWroteItselfIsNeverReached_TheRightmostNonProxyWins()
        {
            // The client sent "X-Forwarded-For: 10.0.0.9"; the balancer appended the real peer, 203.0.113.7.
            ForwardedResult result = Resolve("192.0.2.10", new[] { "10.0.0.9, 203.0.113.7" }, "192.0.2.10");

            Assert.That(Answer(result), Is.EqualTo("203.0.113.7"));
        }

        [Test]
        public void ALeftEntryOfAProxyAddressDoesNotHelpEither()
        {
            // The client wrote a balancer's own address to look like a chain: the balancer still appended the real client to its right.
            ForwardedResult result = Resolve("192.0.2.10", new[] { "192.0.2.10, 203.0.113.7" }, "192.0.2.10");

            Assert.That(Answer(result), Is.EqualTo("203.0.113.7"));
        }

        [Test]
        public void EveryEntryATrustedProxyIsNoClient_TheAddressIsUnknown()
        {
            ForwardedResult result = Resolve("192.0.2.10", new[] { "192.0.2.20, 192.0.2.21" }, "192.0.2.0/24");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader));
            Assert.That(ForwardedAddress.IsUnknown(result.Endpoint), Is.True);
        }

        [Test]
        public void AHeaderThatNamesOnlyTheProxyItselfIsNoClient()
        {
            // A client that writes a proxy's own address and a balancer that passes it through unchanged: a proxy is no client.
            Assert.That(ForwardedAddress.IsUnknown(Resolve("192.0.2.10", new[] { "192.0.2.10" }, "192.0.2.10").Endpoint), Is.True);
        }

        [Test]
        public void ATrustedProxyWithNoUsableHeaderIsUnknown()
        {
            foreach (string[] header in new[] { null, Array.Empty<string>(), new[] { "" }, new[] { "   " }, new string[] { null } })
            {
                ForwardedResult result = Resolve("192.0.2.10", header, "192.0.2.10");

                Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader), "header " + (header == null ? "null" : "[" + string.Join("|", header) + "]"));
                Assert.That(ForwardedAddress.IsUnknown(result.Endpoint), Is.True);
            }
        }

        // ---- malformed values ---------------------------------------------------------------------------------------------

        [TestCase("unknown")]
        [TestCase("_hidden")]
        [TestCase("client.example.com")]
        [TestCase("203.0.113.9, unknown")]
        [TestCase("203.0.113.9,,")]
        [TestCase("203.0.113.9, ")]
        [TestCase("203.0.113")]
        [TestCase("203.0.113.256")]
        [TestCase("127.1")]
        [TestCase("0x7f.0.0.1")]
        [TestCase("010.0.0.1")]
        [TestCase("1.2.3.4.5")]
        [TestCase("1.2.3.4:notaport")]
        [TestCase("1.2.3.4:99999")]
        [TestCase("[2001:db8::1")]
        [TestCase("fe80::1%eth0")]
        [TestCase("0.0.0.0")]
        [TestCase("255.255.255.255")]
        [TestCase("::")]
        public void AnEntryThatIsNotAnAddressMakesTheHeaderUnusable(string entry)
        {
            ForwardedResult result = Resolve("192.0.2.10", new[] { entry }, "192.0.2.10");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader), entry);
            Assert.That(ForwardedAddress.IsUnknown(result.Endpoint), Is.True, entry);
        }

        [Test]
        public void GarbageToTheRightOfAGoodEntryIsUnusable_GarbageNeverReachedIsHarmless()
        {
            // Right of the client: whatever a pass-through proxy left there. Fail closed.
            Assert.That(Resolve("192.0.2.10", new[] { "203.0.113.9, unknown" }, "192.0.2.10").Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader));
            // Left of the client: never reached, so it cannot matter.
            ForwardedResult result = Resolve("192.0.2.10", new[] { "unknown, 203.0.113.9" }, "192.0.2.10");
            Assert.That(Answer(result), Is.EqualTo("203.0.113.9"));
        }

        // Brief 35 stage 2 review F1: the limits apply to the tail the proxy wrote (the rightmost 1,024 characters and 16 entries), never to
        // the whole header, so a client cannot write its way to the unknown address (and out of bans.txt and its own throttle bucket).

        [Test]
        public void PaddingTheClientWroteToTheLeftOfTheProxysEntryDoesNotHideTheClient()
        {
            string padding = new string(' ', ForwardedAddress.MaxHeaderLength + 100);
            ForwardedResult result = Resolve("192.0.2.10", new[] { "198.51.100.1" + padding + ", 203.0.113.9" }, "192.0.2.10");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.FromHeader));
            Assert.That(Answer(result), Is.EqualTo("203.0.113.9"), "the entry the proxy appended");

            string longJunk = new string('x', 5000);
            Assert.That(Answer(Resolve("192.0.2.10", new[] { longJunk + ", 203.0.113.9" }, "192.0.2.10")), Is.EqualTo("203.0.113.9"), "one huge junk entry to the left");
        }

        [Test]
        public void SeventeenOrMoreEntriesWrittenByTheClientDoNotHideTheClient()
        {
            string junk = string.Join(", ", Enumerable.Repeat("unknown", 40));
            ForwardedResult result = Resolve("192.0.2.10", new[] { junk + ", 203.0.113.9" }, "192.0.2.10");

            Assert.That(Answer(result), Is.EqualTo("203.0.113.9"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { string.Join(", ", Enumerable.Range(1, 40).Select(i => "10.0.0." + i)) + ", 203.0.113.9" }, "192.0.2.10")), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void OnlyTheRightmostSixteenEntriesAreConsidered_AChainLongerThanThatIsUnknown()
        {
            // 20 trusted proxies in a row at the right: the 16 the walk may look at are all proxies, so there is no client in the window.
            string proxies = string.Join(", ", Enumerable.Range(1, 20).Select(i => "192.0.2." + i));
            ForwardedResult result = Resolve("192.0.2.200", new[] { "203.0.113.9, " + proxies }, "192.0.2.0/24");

            Assert.That(result.Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader), "the client is beyond the window");
            Assert.That(Answer(Resolve("192.0.2.200", new[] { "203.0.113.9, " + string.Join(", ", Enumerable.Range(1, 15).Select(i => "192.0.2." + i)) }, "192.0.2.0/24")), Is.EqualTo("203.0.113.9"),
                "15 proxies and the client are 16 entries");
        }

        [Test]
        public void AWindowThatItselfIsJunkIsStillUnknown()
        {
            Assert.That(Resolve("192.0.2.10", new[] { "203.0.113.9, " + string.Join(", ", Enumerable.Repeat("unknown", 16)) }, "192.0.2.10").Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader), "16 junk entries at the right");
            Assert.That(Resolve("192.0.2.10", new[] { "203.0.113.9" + new string(' ', ForwardedAddress.MaxHeaderLength) }, "192.0.2.10").Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader),
                "padding at the right (the proxy appended nothing): the tail is white space");
            Assert.That(Resolve("192.0.2.10", new[] { "203.0.113.9, " + new string('x', 2000) }, "192.0.2.10").Outcome, Is.EqualTo(ForwardedOutcome.NoUsableHeader), "one huge entry at the right");
        }

        [Test]
        public void ARightmostWindowOfExactlyTheLimitsIsAllowed()
        {
            string atLimit = new string(' ', ForwardedAddress.MaxHeaderLength - "203.0.113.9".Length) + "203.0.113.9";
            Assert.That(atLimit.Length, Is.EqualTo(ForwardedAddress.MaxHeaderLength));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { atLimit }, "192.0.2.10")), Is.EqualTo("203.0.113.9"));

            string Entries(int n) => string.Join(", ", Enumerable.Range(1, n).Select(i => "203.0.113." + i));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { Entries(16) }, "192.0.2.10")), Is.EqualTo("203.0.113.16"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { Entries(17) }, "192.0.2.10")), Is.EqualTo("203.0.113.17"));
        }

        [Test]
        public void AHeaderOnTwoLinesIsJoinedInOrder()
        {
            // The function is given every line the server saw (the user server's listener gives it the last one only, the admin API's joins them: docs/security.md).
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "10.0.0.9", "203.0.113.7" }, "192.0.2.10")), Is.EqualTo("203.0.113.7"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "203.0.113.7, 192.0.2.20", "192.0.2.21" }, "192.0.2.0/24")), Is.EqualTo("203.0.113.7"));
        }

        [Test]
        public void ALineWrittenByTheClientAfterTheProxysLineCannotWin()
        {
            // The proxy appended its line last; whatever line a client wrote comes earlier. The last line's last entry is the proxy's.
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "10.0.0.1", "203.0.113.55" }, "192.0.2.10")), Is.EqualTo("203.0.113.55"));
        }

        // ---- IPv6, mapped addresses, ports ---------------------------------------------------------------------------------

        [Test]
        public void AnIPv6ClientIsTheAnswer()
        {
            ForwardedResult result = Resolve("192.0.2.10", new[] { "2001:db8::7" }, "192.0.2.10");

            Assert.That(Answer(result), Is.EqualTo("2001:db8::7"));
            Assert.That(result.Endpoint.Address.AddressFamily, Is.EqualTo(System.Net.Sockets.AddressFamily.InterNetworkV6));
        }

        [Test]
        public void AnIPv6ProxyPeerAndRangeWork()
        {
            Assert.That(Answer(Resolve("2001:db8:ffff::1", new[] { "203.0.113.9" }, "2001:db8:ffff::/48")), Is.EqualTo("203.0.113.9"));
            Assert.That(Answer(Resolve("2001:db9::1", new[] { "10.0.0.9" }, "2001:db8:ffff::/48")), Is.EqualTo("2001:db9::1"), "outside the range: the peer, header ignored");
            Assert.That(Answer(Resolve("::1", new[] { "203.0.113.9" }, "::1")), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void AnIPv4MappedIPv6EntryIsTheIPv4Address_SoTheTrustListSeesTheFormItKnows()
        {
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "::ffff:203.0.113.9" }, "192.0.2.10")), Is.EqualTo("203.0.113.9"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "[::ffff:10.0.0.7]:4444" }, "192.0.2.10")), Is.EqualTo("10.0.0.7"));
        }

        [Test]
        public void AMappedPeerMatchesAnIPv4Proxy()
        {
            // A dual-stack listener shows an IPv4 peer as ::ffff:a.b.c.d.
            Assert.That(Answer(Resolve("::ffff:192.0.2.10", new[] { "203.0.113.9" }, "192.0.2.10")), Is.EqualTo("203.0.113.9"));
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "203.0.113.9" }, "::ffff:192.0.2.10")), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void AMappedEntryThatIsAProxyIsSkipped()
        {
            Assert.That(Answer(Resolve("192.0.2.10", new[] { "203.0.113.9, ::ffff:192.0.2.20" }, "192.0.2.0/24")), Is.EqualTo("203.0.113.9"));
        }

        [TestCase("203.0.113.9:51234", "203.0.113.9")]
        [TestCase("[2001:db8::7]:443", "2001:db8::7")]
        [TestCase("[2001:db8::7]", "2001:db8::7")]
        [TestCase(" 203.0.113.9 ", "203.0.113.9")]
        [TestCase("203.0.113.9:0", "203.0.113.9")]
        public void APortInAnEntryIsDropped(string entry, string expected)
        {
            ForwardedResult result = Resolve("192.0.2.10", new[] { entry }, "192.0.2.10");

            Assert.That(Answer(result), Is.EqualTo(expected));
            Assert.That(result.Endpoint.Port, Is.EqualTo(0));
        }

        // ---- the setting ---------------------------------------------------------------------------------------------------

        [Test]
        public void TheSettingTakesAddressesAndRangesSeparatedByCommasOrSpaces()
        {
            TrustedProxies proxies = TrustedProxies.Parse("10.1.0.0/16, 192.0.2.10  ::1,2001:db8::/32");

            Assert.That(proxies.Count, Is.EqualTo(4));
            Assert.That(proxies.Contains(IPAddress.Parse("10.1.200.3")), Is.True);
            Assert.That(proxies.Contains(IPAddress.Parse("10.2.0.1")), Is.False);
            Assert.That(proxies.Contains(IPAddress.Parse("192.0.2.10")), Is.True);
            Assert.That(proxies.Contains(IPAddress.Parse("192.0.2.11")), Is.False, "a bare address is exactly that address, not a prefix");
            Assert.That(proxies.Contains(IPAddress.Parse("::1")), Is.True);
            Assert.That(proxies.Contains(IPAddress.Parse("2001:db8:1::1")), Is.True);
            Assert.That(proxies.Contains(IPAddress.Parse("2001:db9::1")), Is.False);
            Assert.That(proxies.Contains(IPAddress.Parse("::2")), Is.False);
        }

        [Test]
        public void ARangeIsMatchedOnItsBitsNotOnItsText_UnlikeTheTrustList()
        {
            // 10.0.0.0/16 must not match 10.0.100.1 as text prefix matching does: 10.0.100.1 is inside 10.0.0.0/16 by bits, but 10.1.0.1 is not.
            TrustedProxies proxies = TrustedProxies.Parse("10.0.0.0/24");

            Assert.That(proxies.Contains(IPAddress.Parse("10.0.0.255")), Is.True);
            Assert.That(proxies.Contains(IPAddress.Parse("10.0.1.0")), Is.False);
            Assert.That(proxies.Contains(IPAddress.Parse("10.0.0.0")), Is.True);
        }

        [TestCase("10.0.0.0/8, nonsense")]
        [TestCase("proxy.example.com")]
        [TestCase("10.0.0.0/33")]
        [TestCase("10.0.0.0/-1")]
        [TestCase("10.0.0.0/")]
        [TestCase("10.0.0.0/abc")]
        [TestCase("2001:db8::/129")]
        [TestCase("10.0.0")]
        [TestCase("127.1")]
        [TestCase("10.0.0.1:8080")]
        [TestCase("10.0.0.0/0")]
        [TestCase("::/0")]
        [TestCase("0.0.0.0")]
        [TestCase("*")]
        [TestCase("fe80::1%eth0")]
        [TestCase("10.0.0.1/8/8")]
        public void AnInvalidEntryIsAStartUpProblemNotASilentSkip(string text)
        {
            FormatException e = Assert.Throws<FormatException>(() => TrustedProxies.Parse(text));

            Assert.That(e.Message, Does.Contain("trusted_proxies"), "the message names the setting");
        }

        [Test]
        public void RangesWiderThanSlash8OrSlash32AreReportedNotRefused()
        {
            TrustedProxies proxies = TrustedProxies.Parse("10.0.0.0/7, 192.0.2.0/24, 172.16.0.0/12, 8.0.0.0/8, 2001:db8::/31, 2001:db8::/32, ::1, 2000::/3");

            Assert.That(proxies.Count, Is.EqualTo(8), "none is refused");
            Assert.That(proxies.WideRanges, Is.EqualTo(new[] { "10.0.0.0/7", "2001:db8::/31", "2000::/3" }), "as written, in order; /8 and /32 and narrower are not reported");
            Assert.That(TrustedProxies.Parse("192.0.2.10, 10.1.0.0/16").WideRanges, Is.Empty);
            Assert.That(TrustedProxies.None.WideRanges, Is.Empty);
        }

        [Test]
        public void ARangeThatTrustsEveryPeerIsRefused()
        {
            FormatException e = Assert.Throws<FormatException>(() => TrustedProxies.Parse("10.0.0.0/0"));

            Assert.That(e.Message, Does.Contain("every"));
        }

        [Test]
        public void TheUnknownAddressIsNotAnythingATcpPeerOrAnEntryCanBe()
        {
            Assert.That(ForwardedAddress.IsUnknown(new IPEndPoint(ForwardedAddress.Unknown, 0)), Is.True);
            Assert.That(ForwardedAddress.IsUnknown(Peer("127.0.0.1")), Is.False);
            Assert.That(ForwardedAddress.IsUnknown(null), Is.False);
        }
    }
}
