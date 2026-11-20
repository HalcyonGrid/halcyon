using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>AvatarPickerSearch</c> as the avatar picker uses it (handoff brief 20 session C item 8, <c>docs/display-names.md</c>; Firestorm <c>llfloateravatarpicker.cpp</c>,
    /// <c>LLFloaterAvatarPicker::find</c>, <c>findByNameCoro</c>, <c>processResponse</c>): <c>GET {cap}/?page_size=100&amp;names=text</c> answers <c>{ agents: [ the records GetDisplayNames gives ] }</c>.
    /// The legacy-name half is the user service's own search, the one the <c>AvatarPickerRequest</c> message uses, so the two ways agree; the display-name half is a prefix match on the stored display names.
    /// </summary>
    [TestFixture]
    public class AvatarPickerSearchTests
    {
        private readonly Dictionary<UUID, AgentNames> m_accounts = new Dictionary<UUID, AgentNames>();
        private readonly List<string> m_legacyQueries = new List<string>();
        private readonly List<string> m_displayQueries = new List<string>();
        private int m_lookups;

        [SetUp]
        public void SetUp()
        {
            m_accounts.Clear();
            m_legacyQueries.Clear();
            m_displayQueries.Clear();
            m_lookups = 0;
        }

        private AgentNames Account(string first, string last, string display = "")
        {
            AgentNames names = new AgentNames { Id = UUID.Random(), First = first, Last = last, StoredDisplayName = display, Now = 1000 };
            m_accounts[names.Id] = names;
            return names;
        }

        private AvatarPickerSearch Search()
        {
            return new AvatarPickerSearch(
                legacy: query =>
                {
                    m_legacyQueries.Add(query);
                    string[] parts = query.Split(' ');
                    return m_accounts.Values.Where(a => parts.Length > 1
                        ? a.First.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) && a.Last.StartsWith(parts[1], StringComparison.OrdinalIgnoreCase)
                        : a.First.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) || a.Last.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase)).Select(a => a.Id).ToList();
                },
                byDisplayName: (prefix, limit) =>
                {
                    m_displayQueries.Add(prefix);
                    return m_accounts.Values.Where(a => a.StoredDisplayName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(a => a.Id).Take(limit).ToList();
                },
                lookup: ids =>
                {
                    m_lookups++;
                    return ids.Where(m_accounts.ContainsKey).ToDictionary(id => id, id => m_accounts[id]);
                });
        }

        [Test]
        public void ANameFindsAccountsByLegacyNameAndByDisplayNameAndEachOnce()
        {
            AgentNames byLegacy = Account("Maria", "Walker");
            AgentNames byDisplay = Account("Zed", "Nobody", "Mariposa");
            AgentNames both = Account("Mario", "Kart", "Mario K");
            Account("Other", "Person");

            AvatarPickerSearch.Result result = Search().Find("Mari", 100);

            Assert.That(result.Status, Is.EqualTo(200));
            Assert.That(result.Agents.Select(a => a.Id), Is.EquivalentTo(new[] { byLegacy.Id, byDisplay.Id, both.Id }), "an account both ways is listed once");
            Assert.That(result.Agents.Select(a => a.Id).Distinct().Count(), Is.EqualTo(result.Agents.Count));
        }

        [Test]
        public void TheLegacyHalfIsTheUserServicesSearchAndThePeriodAndSpaceFormsAreTheSame()
        {
            Account("John", "Smith");

            AvatarPickerSearch.Result a = Search().Find("john smith", 100);
            AvatarPickerSearch.Result b = Search().Find("john.smith", 100);

            Assert.That(a.Agents, Has.Count.EqualTo(1));
            Assert.That(b.Agents.Select(x => x.Id), Is.EqualTo(a.Agents.Select(x => x.Id)), "the viewer turns periods into spaces; so does the search");
            Assert.That(m_legacyQueries, Is.EqualTo(new[] { "john smith", "john smith" }));
            Assert.That(m_displayQueries, Is.EqualTo(new[] { "john smith", "john smith" }));
        }

        [Test]
        public void TheResultIsBoundedByThePageSizeAndByTheHardBound()
        {
            for (int i = 0; i < 150; i++)
                Account("Alex", "Walker" + i);

            Assert.That(Search().Find("Alex", 25).Agents, Has.Count.EqualTo(25));
            Assert.That(Search().Find("Alex", 100000).Agents, Has.Count.EqualTo(AvatarPickerSearch.MaxResults), "a page size beyond the bound is the bound");
            Assert.That(Search().Find("Alex", 0).Agents, Has.Count.EqualTo(AvatarPickerSearch.MaxResults), "no page size, or a silly one, is the bound");
            Assert.That(Search().Find("Alex", -4).Agents, Has.Count.EqualTo(AvatarPickerSearch.MaxResults));
        }

        [Test]
        public void TheAccountsAreReadInOneBatchNotOneByOne()
        {
            for (int i = 0; i < 40; i++)
                Account("Bea", "Walker" + i);

            Search().Find("Bea", 100);

            Assert.That(m_lookups, Is.EqualTo(1));
        }

        [Test]
        public void ARequestThatIsTooShortOrTooLongOrHasControlCharactersIsAnswerredAsTheViewerExpects()
        {
            Account("Al", "Smith");

            Assert.That(Search().Find("A", 100).Agents, Is.Empty, "one character would list a slice of the grid: nothing is found, and the viewer says not found");
            Assert.That(Search().Find("  ", 100).Agents, Is.Empty);
            Assert.That(Search().Find(null, 100).Agents, Is.Empty);
            Assert.That(Search().Find(new string('a', AvatarPickerSearch.MaxQueryLength + 1), 100).Status, Is.EqualTo(400));
            Assert.That(Search().Find("Al\u0000Smith", 100).Status, Is.EqualTo(400));
            Assert.That(Search().Find("Al\nSmith", 100).Status, Is.EqualTo(400));
            Assert.That(m_legacyQueries, Is.Empty, "none of these reached a store");
        }

        [Test]
        public void ADisplayNameWithWildcardCharactersIsAPrefixNotAPattern()
        {
            Account("Pat", "Jones", "100% pat");

            Search().Find("%", 100);
            Search().Find("a_b", 100);

            // The query as the store receives it is the text the resident typed: the store escapes it for LIKE (tested against MySQL in the harness).
            Assert.That(m_displayQueries, Is.EqualTo(new[] { "a_b" }), "'%' alone is too short; the text is passed on as typed");
        }

        [Test]
        public void TheRecordsAreTheOnesGetDisplayNamesGives()
        {
            AgentNames account = Account("Ann", "Lee", "Annie");

            OSD_ record = new OSD_(DisplayNamesModule.DisplayNameCaps.Describe(Search().Find("Ann", 100).Agents.Single(), DisplayNameSettings.FromConfig(null)));

            Assert.That(record.Get("id"), Is.EqualTo(account.Id.ToString()));
            Assert.That(record.Get("display_name"), Is.EqualTo("Annie"));
            Assert.That(record.Get("username"), Is.EqualTo("ann.lee"));
            Assert.That(record.Get("legacy_first_name"), Is.EqualTo("Ann"));
        }

        [Test]
        public void AFailureOfAStoreIsNotAnAnswerThatLooksLikeNoResults()
        {
            AvatarPickerSearch broken = new AvatarPickerSearch(q => throw new InvalidOperationException("db: secret"), (p, l) => new List<UUID>(), ids => new Dictionary<UUID, AgentNames>());

            Assert.That(() => broken.Find("Ann", 100), Throws.InvalidOperationException, "the handler turns it into a 500 and logs the type only");
        }

        // A tiny reader of an LLSD map's strings, so that this test does not need the whole LLSD namespace.
        private sealed class OSD_
        {
            private readonly LibreMetaverse.StructuredData.OSDMap m_map;
            public OSD_(LibreMetaverse.StructuredData.OSDMap map) { m_map = map; }
            public string Get(string key) { return m_map[key].AsString(); }
        }
    }
}
