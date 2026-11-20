using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.Avatar.Friends;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>AcceptFriendship</c> and <c>DeclineFriendship</c> as the viewer calls them (handoff brief 20 session B item 3, <c>docs/invitations.md</c>; Firestorm <c>llviewermessage.cpp</c>,
    /// <c>accept_friendship_coro</c> and <c>decline_friendship_coro</c>: <c>POST {cap}?from={id}&amp;agent_name="..."</c> and <c>DELETE {cap}?from={id}</c>, answered with <c>{ success }</c>).
    /// The caller is the capability's agent and nobody else; the only thing a request names is who the offer came from.
    /// </summary>
    [TestFixture]
    public class FriendshipCapsTests
    {
        private readonly UUID m_caller = UUID.Random();
        private readonly UUID m_inviter = UUID.Random();

        private static NameValueCollection Query(params (string Key, string Value)[] pairs)
        {
            NameValueCollection query = new NameValueCollection();
            foreach ((string key, string value) in pairs)
                query.Add(key, value);
            return query;
        }

        private sealed class Calls
        {
            public readonly List<(UUID Caller, UUID From, string What)> Made = new List<(UUID, UUID, string)>();
            public FriendshipCaps.Answer Accept = FriendshipCaps.Answer.Done;
            public FriendshipCaps.Answer Decline = FriendshipCaps.Answer.Done;
            public bool ThrowOnAccept;
        }

        private FriendshipCaps Caps(Calls calls, int perMinute = 60, AgentRateLimiter limiter = null)
        {
            FriendSettings settings = FriendSettings.FromConfig(null);
            return new FriendshipCaps(m_caller, settings, limiter ?? new AgentRateLimiter(), perMinute,
                (caller, from) =>
                {
                    calls.Made.Add((caller, from, "accept"));
                    if (calls.ThrowOnAccept)
                        throw new InvalidOperationException("the database said: a secret");
                    return calls.Accept;
                },
                (caller, from) => { calls.Made.Add((caller, from, "decline")); return calls.Decline; });
        }

        [Test]
        public void AnAcceptNamesTheOfferingAccountAndTheCallerIsTheCapabilitysAgent()
        {
            Calls calls = new Calls();
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, Query(("from", m_inviter.ToString()), ("agent_name", "\"Someone Else\"")));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.True);
            Assert.That(calls.Made, Is.EqualTo(new[] { (m_caller, m_inviter, "accept") }), "the invitee is the agent of the capability: the request names nobody else");
        }

        [Test]
        public void ADeclineIsTheSameWithTheOtherVerb()
        {
            Calls calls = new Calls();
            FriendshipCaps.Reply reply = Caps(calls).Handle(false, Query(("from", m_inviter.ToString())));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.True);
            Assert.That(calls.Made, Is.EqualTo(new[] { (m_caller, m_inviter, "decline") }));
        }

        [Test]
        public void NoOfferIsASuccessFalseAnswerAndTheSameWhateverTheReason()
        {
            // Never made, made to somebody else, already answered, expired: one answer, so a probe learns nothing about the other accounts' offers.
            Calls calls = new Calls { Accept = FriendshipCaps.Answer.NoOffer };
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, Query(("from", UUID.Random().ToString())));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.False);
            Assert.That(reply.Body.Count, Is.EqualTo(1), "nothing but the flag");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not-an-id")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public void ARequestWithoutAUsableOfferingAccountIsRefusedBeforeAnythingIsAsked(string from)
        {
            Calls calls = new Calls();
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, from == null ? Query() : Query(("from", from)));

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(calls.Made, Is.Empty);
        }

        [Test]
        public void AnOfferToOneselfIsRefusedBeforeAnythingIsAsked()
        {
            Calls calls = new Calls();
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, Query(("from", m_caller.ToString())));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.False);
            Assert.That(calls.Made, Is.Empty);
        }

        [Test]
        public void TheOfferingAccountIsReadOnceAndASecondFromParameterDoesNotChangeWhoIsMeant()
        {
            // "from" twice (a smuggling attempt): the first is not silently preferred over the second, and the request is refused.
            Calls calls = new Calls();
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, Query(("from", m_inviter.ToString()), ("from", UUID.Random().ToString())));

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(calls.Made, Is.Empty);
        }

        [Test]
        public void ARequestOverTheRateIsAnswered429AndNotActedOn()
        {
            Calls calls = new Calls();
            FriendshipCaps caps = Caps(calls, perMinute: 2);

            Assert.That(caps.Handle(true, Query(("from", m_inviter.ToString()))).Status, Is.EqualTo(200));
            Assert.That(caps.Handle(true, Query(("from", m_inviter.ToString()))).Status, Is.EqualTo(200));
            FriendshipCaps.Reply third = caps.Handle(true, Query(("from", m_inviter.ToString())));

            Assert.That(third.Status, Is.EqualTo(429));
            Assert.That(calls.Made, Has.Count.EqualTo(2));
        }

        [Test]
        public void TheDatabaseBeingAwayIs503AndANoOfferIsNotMistakenForIt()
        {
            Calls calls = new Calls { Accept = FriendshipCaps.Answer.Unavailable };
            Assert.That(Caps(calls).Handle(true, Query(("from", m_inviter.ToString()))).Status, Is.EqualTo(503));
        }

        [Test]
        public void AFailureIsA500ThatSaysNothingOfTheCauseAndLeaksNoText()
        {
            Calls calls = new Calls { ThrowOnAccept = true };
            FriendshipCaps.Reply reply = Caps(calls).Handle(true, Query(("from", m_inviter.ToString())));

            Assert.That(reply.Status, Is.EqualTo(500));
            Assert.That(OSDParser.SerializeLLSDXmlString(reply.Body), Does.Not.Contain("secret"));
        }

        [Test]
        public void TheSettingsHaveTheDocumentedDefaultsAndBounds()
        {
            FriendSettings defaults = FriendSettings.FromConfig(null);
            Assert.That(defaults.OfferTtlDays, Is.EqualTo(30));
            Assert.That(defaults.MaxOffersPerAgent, Is.EqualTo(200));
            Assert.That(defaults.RequestsPerMinute, Is.EqualTo(60));

            IConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("Friends");
            config.Set("OfferTtlDays", "100000");
            config.Set("MaxOffersPerAgent", "0");
            config.Set("RequestsPerMinute", "-5");
            FriendSettings clamped = FriendSettings.FromConfig(source);
            Assert.That(clamped.OfferTtlDays, Is.EqualTo(365));
            Assert.That(clamped.MaxOffersPerAgent, Is.EqualTo(1));
            Assert.That(clamped.RequestsPerMinute, Is.EqualTo(1));
        }
    }
}
