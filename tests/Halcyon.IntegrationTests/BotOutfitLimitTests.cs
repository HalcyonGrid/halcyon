using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The limit on the outfits one owner may keep (finding 5 of the review of bot outfits and the god functions), held by the
    /// store itself: the count and the write are made under one lock per owner, in one transaction, so scripts that start
    /// together, in one region or several, cannot all see room and all write.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class BotOutfitLimitTests
    {
        private static MySQLUserData s_users;

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static BotOutfitStoreResult Save(UUID owner, string name, int limit, float height = 1.7f)
        {
            return s_users.AddOrUpdateBotOutfit(owner, name, new AvatarAppearance(owner) { AvatarHeight = height }, limit);
        }

        [Test]
        public void ANewNameIsRefusedAtTheLimitAndNothingIsWritten()
        {
            UUID owner = UUID.Random();
            Assert.That(Save(owner, "One", 2), Is.EqualTo(BotOutfitStoreResult.Stored));
            Assert.That(Save(owner, "Two", 2), Is.EqualTo(BotOutfitStoreResult.Stored));

            BotOutfitStoreResult third = Save(owner, "Three", 2);

            Assert.That(third, Is.EqualTo(BotOutfitStoreResult.LimitReached));
            Assert.That(s_users.GetBotOutfitsByOwner(owner), Is.EquivalentTo(new[] { "One", "Two" }));
        }

        [Test]
        public void ReplacingAnOutfitAtTheLimitAddsNoneWhateverTheCaseOrTheAccentsTheDatabaseIgnores()
        {
            UUID owner = UUID.Random();
            Save(owner, "Guard", 1);

            Assert.That(Save(owner, "Guard", 1, 2.0f), Is.EqualTo(BotOutfitStoreResult.Stored));
            Assert.That(Save(owner, "GUARD", 1, 2.1f), Is.EqualTo(BotOutfitStoreResult.Stored), "the key is case insensitive: the same row");
            Assert.That(Save(owner, "Guärd", 1, 2.2f), Is.EqualTo(BotOutfitStoreResult.Stored), "and accent insensitive: the same row too");
            Assert.That(s_users.GetBotOutfitsByOwner(owner), Has.Count.EqualTo(1));
        }

        [Test]
        public void AnOwnerAlreadyOverTheLimitKeepsWhatTheyHaveAndMayOverwriteButNotAdd()
        {
            UUID owner = UUID.Random();
            for (int i = 0; i < 4; i++)
                Save(owner, "Outfit " + i, int.MaxValue);

            Assert.That(Save(owner, "Another", 2), Is.EqualTo(BotOutfitStoreResult.LimitReached));
            Assert.That(Save(owner, "Outfit 3", 2), Is.EqualTo(BotOutfitStoreResult.Stored));
            Assert.That(s_users.GetBotOutfitsByOwner(owner), Has.Count.EqualTo(4));
        }

        [Test]
        public void TheLimitIsPerOwner()
        {
            UUID first = UUID.Random(), second = UUID.Random();
            Save(first, "One", 1);

            Assert.That(Save(second, "One", 1), Is.EqualTo(BotOutfitStoreResult.Stored));
        }

        [Test]
        public void ScriptsThatStartTogetherCannotOvershootTheLimit()
        {
            // twenty writes of twenty different new names, at once, from as many connections as the pool gives: the check and
            // the write were separate, so each saw room (a count below the limit) and all of them wrote
            UUID owner = UUID.Random();
            const int limit = 5;
            var results = new BotOutfitStoreResult[20];
            using (var start = new ManualResetEventSlim(false))
            {
                Task[] writers = Enumerable.Range(0, results.Length).Select(i => Task.Factory.StartNew(() =>
                {
                    start.Wait();
                    results[i] = Save(owner, "Parallel " + i, limit);
                }, TaskCreationOptions.LongRunning)).ToArray();
                start.Set();
                Task.WaitAll(writers);
            }

            Assert.That(s_users.GetBotOutfitsByOwner(owner), Has.Count.EqualTo(limit), "the limit holds");
            Assert.That(results.Count(r => r == BotOutfitStoreResult.Stored), Is.EqualTo(limit));
            Assert.That(results.Count(r => r == BotOutfitStoreResult.LimitReached), Is.EqualTo(results.Length - limit),
                "every other write was told why, and none was reported as stored or failed");
        }
    }
}
