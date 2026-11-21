using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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

        private AvatarPickerSearch Search(SemaphoreSlim gate = null)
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
                },
                displayNameGate: gate);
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
        public void TheDisplayNameHalfIsSearchedWithTheTextAsTypedAndTheLegacyHalfWithWhatTheUserServiceKeeps()
        {
            Account("Pat", "Jones", "100% pat");

            Search().Find("a_b", 100);
            Search().Find("Jo%hn  Sm!th", 100);

            // The legacy half gets what the user service's search keeps: the letters, marks and digits an account name may hold and one space between the names. The display half gets the text as typed, with only the spaces made
            // regular (brief 62: a display name is any Unicode text, so the user's text is not cut down to ASCII for it). The store escapes LIKE characters itself, so none is a pattern.
            Assert.That(m_legacyQueries, Is.EqualTo(new[] { "ab", "John Smth" }));
            Assert.That(m_displayQueries, Is.EqualTo(new[] { "a_b", "Jo%hn Sm!th" }));
        }

        [Test]
        public void ADisplayNameThatBeginsWithALetterOutsideAsciiIsFoundByThatLetter()
        {
            AgentNames eric = Account("Zed", "Zulu", "\u00c9ric Rouge");
            AgentNames han = Account("Yan", "Yankee", "\u4f60\u597d\u4e16\u754c");

            Assert.That(Search().Find("\u00c9ric", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { eric.Id }),
                "the display half keeps the text as typed: the name beginning with the accented letter is found (and, since brief 62 part B, the legacy half keeps the accent too: an account named Rick is not what it looks for)");
            Assert.That(m_displayQueries, Does.Contain("\u00c9ric"));
            Assert.That(m_legacyQueries, Does.Contain("\u00c9ric"), "account names are Unicode: the legacy half is asked with the letters as typed, not with the text after the accent");
            Assert.That(Search().Find("\u4f60\u597d", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { han.Id }), "a name in a script with no ASCII letter in it is found too");
        }

        [Test]
        public void ATextOfTwoLettersOutsideAsciiSearchesBothHalves()
        {
            AgentNames name = Account("Zed", "Zulu", "\u00e9\u00e9 Star");

            Assert.That(Search().Find("\u00e9\u00e9", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { name.Id }));
            Assert.That(m_legacyQueries, Is.EqualTo(new[] { "\u00e9\u00e9" }), "an account name may hold these letters now (brief 62 part B), so the user service's search is asked with them");
        }

        [Test]
        public void ATextIsComposedBeforeItIsSearchedBecauseDisplayNamesAreStoredComposed()
        {
            Search().Find("Cafe\u0301", 100);

            Assert.That(m_displayQueries, Is.EqualTo(new[] { "Caf\u00e9" }));
        }

        [TestCase("!!")]
        [TestCase("%%")]
        [TestCase("__")]
        [TestCase("\u2728\u2728")]
        [TestCase("a!")]
        [TestCase("%a")]
        [TestCase("..")]
        [TestCase("- -")]
        [TestCase(" a ")]
        public void ATextWithFewerThanTwoCharactersTheLegacySideKeepsIsRefusedWithAnEmptyAnswerAndNoStoreIsAsked(string text)
        {
            Account("Al", "Smith", "Aaa");

            AvatarPickerSearch.Result result = Search().Find(text, 100);

            Assert.That(result.Status, Is.EqualTo(200), "an empty answer, not an error");
            Assert.That(result.Agents, Is.Empty);
            Assert.That(m_legacyQueries, Is.Empty);
            Assert.That(m_displayQueries, Is.Empty);
            Assert.That(m_lookups, Is.EqualTo(0));
        }

        [Test]
        public void ANormalNameAndTwoCharactersAreSearchedAndAFirstAndLastNameWithOneLetterEachToo()
        {
            AgentNames smith = Account("Al", "Smith");

            Assert.That(Search().Find("Al", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { smith.Id }));
            Assert.That(Search().Find("a s", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { smith.Id }), "two characters, one on each side of the space: a narrow search");
            Assert.That(Search().Find("Al Smith", 100).Agents.Select(a => a.Id), Is.EqualTo(new[] { smith.Id }));
        }

        [Test]
        public void TheDisplayNameHalfIsNotAskedWhenTheLegacyHalfAlreadyFillsThePage()
        {
            for (int i = 0; i < 150; i++)
                Account("Alex", "Walker" + i);

            Assert.That(Search().Find("Alex", 100).Agents, Has.Count.EqualTo(100));
            Assert.That(m_displayQueries, Is.Empty, "the legacy half had 100: the scan of display_names is not made");

            Assert.That(Search().Find("Alex", 25).Agents, Has.Count.EqualTo(25));
            Assert.That(m_displayQueries, Is.Empty, "or 25, when that is the page");

            Account("Zed", "Nobody", "Alexandra");
            Search().Find("Alexa", 100);
            Assert.That(m_displayQueries, Has.Count.EqualTo(1), "fewer than a page: the display names are asked");
        }

        [Test]
        public void ConcurrentDisplayNameQueriesAreCappedAndTheOneOverTheCapIsRefusedWithoutWaiting()
        {
            Account("Alexandra", "Walker", "Alexa");
            using (SemaphoreSlim gate = new SemaphoreSlim(2, 2))
            {
                AvatarPickerSearch search = Search(gate);
                gate.Wait();
                gate.Wait();   // both places are taken by searches in flight

                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                AvatarPickerSearch.Result busy = search.Find("Alexa", 100);

                Assert.That(busy.Status, Is.EqualTo(429), "busy: a flood cannot queue up on the shared database");
                Assert.That(busy.Agents, Is.Empty);
                Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1000), "no wait");
                Assert.That(m_displayQueries, Is.Empty, "nothing reached the store");

                gate.Release();
                Assert.That(search.Find("Alexa", 100).Status, Is.EqualTo(200), "a place came free");
                Assert.That(gate.CurrentCount, Is.EqualTo(1), "and was given back");
            }
        }

        [Test]
        public void AFailingDisplayNameStoreGivesItsPlaceBackAndALegacyFilledSearchNeverNeedsOne()
        {
            using (SemaphoreSlim gate = new SemaphoreSlim(1, 1))
            {
                AvatarPickerSearch broken = new AvatarPickerSearch(q => new List<UUID>(), (p, l) => throw new InvalidOperationException("db"), ids => new Dictionary<UUID, AgentNames>(), gate);

                Assert.That(() => broken.Find("Alexa", 100), Throws.InvalidOperationException);
                Assert.That(gate.CurrentCount, Is.EqualTo(1), "the place is given back when the store throws");

                for (int i = 0; i < 100; i++)
                    Account("Alex", "Walker" + i);
                gate.Wait();   // none free
                Assert.That(Search(gate).Find("Alex", 100).Status, Is.EqualTo(200), "the legacy half filled the page: the display half, and so the gate, is not used");
            }
        }

        [TestCase("!!")]
        [TestCase("%%")]
        [TestCase("__")]
        [TestCase("")]
        [TestCase("   ")]
        public void TheUdpPathsRegionPluginAsksTheUserServerNothingForATextWithNothingToSearchFor(string text)
        {
            // The message's path (Scene.ProcessAvatarPickerRequest, the people search): the plugin has no communications manager here, so a text that got as far as the call would throw.
            Halcyon.Region.Communications.OGS1.OGS1UserDataPlugin plugin = new Halcyon.Region.Communications.OGS1.OGS1UserDataPlugin(null, null);

            Assert.That(plugin.GeneratePickerResults(UUID.Zero, text), Is.Empty);
        }

        [Test]
        public void TheProcessWideGateHoldsFourPlaces()
        {
            Assert.That(AvatarPickerSearch.MaxConcurrentDisplayNameQueries, Is.EqualTo(4));
            Assert.That(AvatarPickerSearch.ProcessGate.CurrentCount, Is.EqualTo(4), "none is held between searches");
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
