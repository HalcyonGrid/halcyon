using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.Avatar.Friends;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a friendship offer must pass before it is recorded, and what becomes of an accepted offer whose friendship cannot be made (review of brief 20 session B, finding 6): an agent makes at most
    /// <c>[Friends] OffersPerMinute</c> offers, an offer is recorded only for an account, and an offer that was taken but not honoured is put back.
    /// </summary>
    [TestFixture]
    public class FriendOfferRulesTests
    {
        private static FriendOfferRules Rules(List<(UUID From, UUID To)> recorded, int perMinute = 10, Func<UUID, bool> exists = null, bool recordThrows = false)
        {
            return new FriendOfferRules(new AgentRateLimiter(), perMinute, exists ?? (_ => true), (from, to) =>
            {
                if (recordThrows) throw new InvalidOperationException("the database is away");
                recorded.Add((from, to));
            });
        }

        [Test]
        public void AnAgentMakesTenOffersAMinuteAndTheEleventhIsNeitherRecordedNorSent()
        {
            List<(UUID, UUID)> recorded = new List<(UUID, UUID)>();
            FriendOfferRules rules = Rules(recorded);
            UUID agent = UUID.Random();

            for (int i = 0; i < 10; i++)
                Assert.That(rules.Take(agent, UUID.Random()), Is.EqualTo(OfferIntake.Recorded), "offer " + i);

            Assert.That(rules.Take(agent, UUID.Random()), Is.EqualTo(OfferIntake.TooFast));
            Assert.That(recorded, Has.Count.EqualTo(10));
            Assert.That(rules.Take(UUID.Random(), UUID.Random()), Is.EqualTo(OfferIntake.Recorded), "another agent's minute is its own");
        }

        [Test]
        public void NothingIsRecordedForAnIdThatIsNoAccount()
        {
            List<(UUID, UUID)> recorded = new List<(UUID, UUID)>();
            UUID real = UUID.Random();
            FriendOfferRules rules = Rules(recorded, exists: id => id == real);

            Assert.That(rules.Take(UUID.Random(), UUID.Random()), Is.EqualTo(OfferIntake.NoSuchAccount));
            Assert.That(recorded, Is.Empty);
            Assert.That(rules.Take(UUID.Random(), real), Is.EqualTo(OfferIntake.Recorded));
        }

        [Test]
        public void ARecordThatCannotBeWrittenIsUnavailableAndAnAccountLookupThatFailsIsToo()
        {
            Assert.That(Rules(new List<(UUID, UUID)>(), recordThrows: true).Take(UUID.Random(), UUID.Random()), Is.EqualTo(OfferIntake.Unavailable));
            Assert.That(Rules(new List<(UUID, UUID)>(), exists: _ => throw new TimeoutException()).Take(UUID.Random(), UUID.Random()), Is.EqualTo(OfferIntake.Unavailable));
        }

        [Test]
        public void OffersPerMinuteIsASettingFromOneToSixHundredTenByDefault()
        {
            Assert.That(FriendSettings.FromConfig(null).OffersPerMinute, Is.EqualTo(10));
            foreach ((string value, int expected) in new[] { ("0", 1), ("-4", 1), ("3", 3), ("600", 600), ("9000", 600) })
            {
                ConfigSource source = new ConfigSource();
                source.AddConfig("Friends").Set("OffersPerMinute", value);
                Assert.That(FriendSettings.FromConfig(source).OffersPerMinute, Is.EqualTo(expected), value);
            }
        }

        // ---- an accepted offer whose friendship cannot be made is put back ----

        [Test]
        public void AnOfferTakenAndNotHonouredBecauseTheFriendshipFailsIsPutBack()
        {
            int putBack = 0, completed = 0;
            List<Exception> failures = new List<Exception>();

            FriendshipCaps.Answer answer = FriendOfferRules.Accept(
                () => FriendshipCaps.Answer.Done, () => false,
                () => { completed++; throw new InvalidOperationException("the friendship could not be stored"); },
                () => putBack++, failures.Add);

            Assert.That(answer, Is.EqualTo(FriendshipCaps.Answer.Unavailable), "the viewer is told to try again");
            Assert.That(putBack, Is.EqualTo(1), "the offer is on record again");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failures, Has.Count.EqualTo(1));
        }

        [Test]
        public void ASuccessfulAcceptancePutsNothingBackAndAnOfferFromAFriendIsUsedUpWithNothingMade()
        {
            int putBack = 0, completed = 0;
            Assert.That(FriendOfferRules.Accept(() => FriendshipCaps.Answer.Done, () => false, () => completed++, () => putBack++, _ => { }), Is.EqualTo(FriendshipCaps.Answer.Done));
            Assert.That(new[] { completed, putBack }, Is.EqualTo(new[] { 1, 0 }));

            completed = 0;
            Assert.That(FriendOfferRules.Accept(() => FriendshipCaps.Answer.Done, () => true, () => completed++, () => putBack++, _ => { }), Is.EqualTo(FriendshipCaps.Answer.Done));
            Assert.That(new[] { completed, putBack }, Is.EqualTo(new[] { 0, 0 }), "already friends: nothing is made and nothing is put back");
        }

        [Test]
        public void NoOfferMeansNothingIsDoneAndAFailedPutBackIsLoggedNotThrown()
        {
            int completed = 0, putBack = 0;
            Assert.That(FriendOfferRules.Accept(() => FriendshipCaps.Answer.NoOffer, () => false, () => completed++, () => putBack++, _ => { }), Is.EqualTo(FriendshipCaps.Answer.NoOffer));
            Assert.That(new[] { completed, putBack }, Is.EqualTo(new[] { 0, 0 }));

            List<Exception> failures = new List<Exception>();
            Assert.That(FriendOfferRules.Accept(() => FriendshipCaps.Answer.Done, () => false, () => throw new InvalidOperationException(), () => throw new TimeoutException(), failures.Add),
                Is.EqualTo(FriendshipCaps.Answer.Unavailable));
            Assert.That(failures, Has.Count.EqualTo(2), "both failures are reported");
        }
    }
}
