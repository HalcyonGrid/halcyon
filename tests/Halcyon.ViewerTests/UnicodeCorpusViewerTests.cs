using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The round-trip corpus (handoff brief 62, <c>docs/unicode.md</c>) through the paths a viewer reaches: local chat, an instant message, an object's name and description, an inventory folder's name,
    /// and a script that says text and computes with it. Every entry must come back as the characters that were sent: an accent, a script, an emoji, a character outside the Basic Multilingual Plane,
    /// a direction mark. Two viewers log in to the shared region; one speaks and the other hears.
    /// </summary>
    [TestFixture]
    public class UnicodeCorpusViewerTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private GodRezObjectTests.Visitor m_speaker;
        private GodRezObjectTests.Visitor m_listener;
        private readonly List<InstantMessage> m_instantMessages = new List<InstantMessage>();

        [OneTimeSetUp]
        public async Task TwoViewersInOneRegion()
        {
            ViewerAccount speaker = await World.CreateAccount();
            ViewerAccount listener = await World.CreateAccount();
            m_speaker = await GodRezObjectTests.Visitor.Enter(speaker, null);
            m_listener = await GodRezObjectTests.Visitor.Enter(listener, null);
            m_listener.Viewer.Client.Self.IM += (s, e) => { lock (m_instantMessages) m_instantMessages.Add(e.IM); };
        }

        [OneTimeTearDown]
        public async Task LogOut()
        {
            await m_speaker.DisposeAsync();
            await m_listener.DisposeAsync();
        }

        /// <summary>Waits for the condition and says whether it came true: the tests list everything that is wrong, so a timeout is not an exception.</summary>
        private static async Task<bool> Poll(Func<bool> condition, int seconds)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                await Task.Delay(100);
            }

            return condition();
        }

        private Task<bool> Heard(string text)
        {
            return Poll(() => m_listener.HasHeard(text), 15);
        }

        [Test]
        public async Task LocalChatCarriesEveryCorpusEntryToAnotherViewerAsItWasSaid()
        {
            List<string> missing = new List<string>();
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                string said = entry.Name + ": " + entry.Text;
                m_speaker.Viewer.Client.Self.Chat(said, 0, ChatType.Normal);
                if (!await Heard(said))
                    missing.Add(entry.Name + " (heard: " + string.Join(" | ", m_listener.Heard.Where(h => h.StartsWith(entry.Name, StringComparison.Ordinal))) + ")");
            }

            Assert.That(missing, Is.Empty, "chat that did not arrive as it was said");
        }

        [Test]
        public async Task ALongChatLineIsCutBetweenCharactersAndNeverInsideOne()
        {
            // The largest line chat allows is 1023 bytes; a line of three-byte and four-byte characters is cut at the last whole character that fits.
            string line = "long: " + UnicodeCorpus.RepeatedToUtf8Bytes("\u4F60\U0001F600", 1500);
            m_speaker.Viewer.Client.Self.Chat(line, 0, ChatType.Normal);

            await Poll(() => m_listener.HeardStartingWith("long: ") != null, 15);
            string heard = m_listener.HeardStartingWith("long: ");

            Assert.That(heard, Is.Not.Null, "the line was heard");
            Assert.That(heard, Does.Not.Contain("\uFFFD"), "no character was cut in half");
            Assert.That(line.StartsWith(heard, StringComparison.Ordinal), Is.True, "what was heard is the start of what was said");
            Assert.That(Encoding.UTF8.GetByteCount(heard), Is.LessThanOrEqualTo(1023));
        }

        [Test]
        public async Task AnInstantMessageCarriesEveryCorpusEntryToAnotherViewerAsItWasSent()
        {
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
                m_speaker.Viewer.Client.Self.InstantMessage(m_listener.Account.Id, entry.Name + ": " + entry.Text);

            List<string> missing = new List<string>();
            await Poll(() => { lock (m_instantMessages) return UnicodeCorpus.All.All(e => m_instantMessages.Any(m => m.Message == e.Name + ": " + e.Text)); }, 20);
            lock (m_instantMessages)
            {
                foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
                {
                    if (!m_instantMessages.Any(m => m.Message == entry.Name + ": " + entry.Text))
                        missing.Add(entry.Name);
                }
            }

            Assert.That(missing, Is.Empty);
        }

        [Test]
        public async Task AnObjectKeepsTheNameAndTheDescriptionAViewerGaveIt()
        {
            Primitive box = await GodRezObjectTests.RezBox(m_speaker.Viewer, m_speaker.Account);
            Simulator sim = m_speaker.Viewer.Client.Network.CurrentSim;
            List<string> wrong = new List<string>();

            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                string name = entry.Text;
                string description = entry.Text + " desc";
                m_speaker.Viewer.Client.Objects.SetName(sim, box.LocalID, name);
                m_speaker.Viewer.Client.Objects.SetDescription(sim, box.LocalID, description);
                await Task.Delay(300);

                lock (m_speaker.Properties)
                    m_speaker.Properties.Remove(box.ID);
                m_speaker.Viewer.Client.Objects.SelectObject(sim, box.LocalID, true);
                await Poll(() =>
                {
                    lock (m_speaker.Properties)
                        return m_speaker.Properties.TryGetValue(box.ID, out Primitive.ObjectProperties p) && p.Name == name && p.Description == description;
                }, 3);

                Primitive.ObjectProperties seen;
                lock (m_speaker.Properties)
                    m_speaker.Properties.TryGetValue(box.ID, out seen);
                if (seen == null || seen.Name != name || seen.Description != description)
                    wrong.Add(entry.Name + " (name was '" + seen?.Name + "', description '" + seen?.Description + "')");
            }

            Assert.That(wrong, Is.Empty, "an object whose name or description did not come back as it was given");
        }

        [Test]
        public async Task AnInventoryFolderKeepsTheNameAViewerGaveIt()
        {
            UUID root = m_speaker.Viewer.Client.Inventory.Store.RootFolder.UUID;
            List<string> wrong = new List<string>();

            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                string name = UnicodeCorpus.PrefixWithinUtf8Bytes(entry.Text, 60);
                UUID folder = m_speaker.Viewer.Client.Inventory.CreateFolder(root, name, FolderType.None);
                await Task.Delay(300);

                string stored = null;
                for (int attempt = 0; attempt < 20 && stored == null; attempt++)
                {
                    stored = Convert.ToString(NotecardTestKit.Scalar("SELECT folderName FROM inventoryfolders WHERE folderID = @f", ("@f", folder.ToString())));
                    if (string.IsNullOrEmpty(stored))
                    {
                        stored = null;
                        await Task.Delay(250);
                    }
                }

                if (stored != name)
                    wrong.Add(entry.Name + " (stored '" + stored + "')");
            }

            Assert.That(wrong, Is.Empty, "a folder whose name was not stored as it was given");
        }

        [Test]
        public async Task AScriptSaysAndComputesWithEveryCorpusEntryAndTheViewerHearsTheCharacters()
        {
            StringBuilder body = new StringBuilder();
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                string literal = entry.Text;
                body.Append("        llSay(0, \"lit:").Append(entry.Name).Append(':').Append(literal).Append("\");\n");
                body.Append("        llSay(0, \"b64:").Append(entry.Name).Append(':').Append("\" + llBase64ToString(llStringToBase64(\"").Append(literal).Append("\")));\n");
                body.Append("        llSay(0, \"url:").Append(entry.Name).Append(':').Append("\" + llUnescapeURL(llEscapeURL(\"").Append(literal).Append("\")));\n");
            }

            string script = "default\n{\n    state_entry()\n    {\n        llSay(0, \"ready\");\n" + body + "    }\n}\n";
            await GodRezObjectTests.InstallScript(m_speaker, script);
            // The last line the script says is the url line of the last entry: wait for that, not for an earlier line (the others were said before it).
            UnicodeCorpus.Entry last = UnicodeCorpus.All[UnicodeCorpus.All.Count - 1];
            Assert.That(await Poll(() => m_speaker.HasHeard("url:" + last.Name + ":" + last.Text), 20), Is.True, "the script said its last line");

            List<string> missing = new List<string>();
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                foreach (string kind in new[] { "lit", "b64", "url" })
                {
                    string expected = kind + ":" + entry.Name + ":" + entry.Text;
                    if (!m_speaker.HasHeard(expected))
                        missing.Add(expected);
                }
            }

            Assert.That(missing, Is.Empty, "text a script said that did not reach the viewer as the characters it was given");
        }
    }
}
