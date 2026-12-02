using System;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's short, bounded memory of account names (<see cref="DisplayNameDirectory"/>), which keeps <c>llGetDisplayName</c>, a function scripts call often, off the database.
    /// </summary>
    [TestFixture]
    public class DisplayNameDirectoryTests
    {
        private long now;
        private int loads;
        private readonly Dictionary<UUID, AgentNames> accounts = new Dictionary<UUID, AgentNames>();

        [SetUp]
        public void Setup()
        {
            now = 1_000_000;
            loads = 0;
            accounts.Clear();
        }

        private DisplayNameDirectory Directory(int max = 8, int seconds = 30)
        {
            return new DisplayNameDirectory(id => { loads++; return accounts.TryGetValue(id, out AgentNames names) ? names : null; }, () => now, max, seconds);
        }

        private UUID Account(string first = "Ada", string last = "Lovelace", string stored = "")
        {
            UUID id = UUID.Random();
            accounts[id] = new AgentNames { Id = id, First = first, Last = last, StoredDisplayName = stored };
            return id;
        }

        [Test]
        public void ANameAskedForTwiceIsReadOnce()
        {
            DisplayNameDirectory directory = Directory();
            UUID id = Account(stored: "Captain Nemo");

            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Captain Nemo"));
            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Captain Nemo"));
            Assert.That(loads, Is.EqualTo(1));
        }

        [Test]
        public void AnIdWithNoAccountIsNullAndIsNotAskedAgainWithinTheTime()
        {
            DisplayNameDirectory directory = Directory();
            UUID id = UUID.Random();

            Assert.That(directory.Get(id), Is.Null);
            Assert.That(directory.Get(id), Is.Null);
            Assert.That(loads, Is.EqualTo(1));
        }

        [Test]
        public void TheNullIdIsNeverAsked()
        {
            DisplayNameDirectory directory = Directory();

            Assert.That(directory.Get(UUID.Zero), Is.Null);
            Assert.That(loads, Is.EqualTo(0));
        }

        [Test]
        public void ANameIsReadAgainWhenTheTimeIsUp()
        {
            DisplayNameDirectory directory = Directory(seconds: 30);
            UUID id = Account();
            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Ada Lovelace"));

            accounts[id] = new AgentNames { Id = id, First = "Ada", Last = "Lovelace", StoredDisplayName = "Captain Nemo" };
            now += 29_000;
            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Ada Lovelace"), "inside the time the old name is kept");
            now += 2_000;
            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Captain Nemo"));
            Assert.That(loads, Is.EqualTo(2));
        }

        [Test]
        public void ForgettingANameMakesTheNextAskReadItAtOnce()
        {
            DisplayNameDirectory directory = Directory();
            UUID id = Account();
            directory.Get(id);

            accounts[id] = new AgentNames { Id = id, First = "Ada", Last = "Lovelace", StoredDisplayName = "Captain Nemo" };
            directory.Forget(id);

            Assert.That(directory.Get(id).EffectiveDisplayName, Is.EqualTo("Captain Nemo"));
        }

        [Test]
        public void TheMemoryIsBoundedWhateverIsAskedFor()
        {
            DisplayNameDirectory directory = Directory(max: 8);

            for (int i = 0; i < 1000; i++)
            {
                directory.Get(UUID.Random());
                Assert.That(directory.Count, Is.LessThanOrEqualTo(8));
            }
        }

        [Test]
        public void ANameAskedForJustNowStaysWhenTheMemoryTurnsOver()
        {
            DisplayNameDirectory directory = Directory(max: 8);
            for (int i = 0; i < 20; i++)
                directory.Get(UUID.Random());
            UUID kept = Account();
            directory.Get(kept);
            loads = 0;

            directory.Get(kept);

            Assert.That(loads, Is.EqualTo(0), "remembered");
        }

        [Test]
        public void AFailedReadIsNotRememberedAndReachesTheCaller()
        {
            UUID id = UUID.Random();
            int calls = 0;
            DisplayNameDirectory directory = new DisplayNameDirectory(i => { calls++; if (calls == 1) throw new InvalidOperationException("down"); return new AgentNames { Id = i, First = "Ada", Last = "Lovelace" }; }, () => now);

            Assert.Throws<InvalidOperationException>(() => directory.Get(id));
            Assert.That(directory.Get(id).First, Is.EqualTo("Ada"));
        }
    }
}
