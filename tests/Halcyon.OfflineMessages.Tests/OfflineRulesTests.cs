using System;
using System.Linq;
using System.Text;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>
    /// The pure rules of the offline message service (brief 37 decisions 6, 13 and 15): which dialogs are stored, how long each class
    /// lives, how text is cleaned on the way in, and how size is measured. No database: <see cref="OfflineRules"/> is a static class.
    /// </summary>
    [TestFixture]
    public class OfflineRulesTests
    {
        private static byte D(InstantMessageDialog dialog) { return (byte)dialog; }

        [TestCase(InstantMessageDialog.MessageFromAgent)]
        [TestCase(InstantMessageDialog.MessageFromObject)]
        [TestCase(InstantMessageDialog.FriendshipOffered)]
        [TestCase(InstantMessageDialog.FriendshipAccepted)]
        [TestCase(InstantMessageDialog.FriendshipDeclined)]
        [TestCase(InstantMessageDialog.InventoryOffered)]
        [TestCase(InstantMessageDialog.InventoryAccepted)]
        [TestCase(InstantMessageDialog.InventoryDeclined)]
        [TestCase(InstantMessageDialog.TaskInventoryOffered)]
        [TestCase(InstantMessageDialog.GroupInvitation)]
        [TestCase(InstantMessageDialog.GroupNotice)]
        public void TheDialogsTheBriefNamesAreStored(InstantMessageDialog dialog)
        {
            Assert.That(OfflineRules.IsAllowed(D(dialog), fromGroup: false), Is.True, dialog.ToString());
        }

        [TestCase(InstantMessageDialog.StartTyping)]
        [TestCase(InstantMessageDialog.StopTyping)]
        [TestCase(InstantMessageDialog.RequestTeleport)]
        [TestCase(InstantMessageDialog.RequestLure)]
        [TestCase(InstantMessageDialog.BusyAutoResponse)]
        [TestCase(InstantMessageDialog.GroupVote)]
        public void TypingTeleportLuresAndEverythingElseAreNotStored(InstantMessageDialog dialog)
        {
            Assert.That(OfflineRules.IsAllowed(D(dialog), fromGroup: false), Is.False, dialog.ToString());
        }

        [Test]
        public void EveryDialogNumberNotOnTheListIsRefusedWhateverItsValue()
        {
            // The list is by name (the values come from the library), and a number that is no dialog at all is refused too.
            byte[] allowed =
            {
                D(InstantMessageDialog.MessageFromAgent), D(InstantMessageDialog.MessageFromObject),
                D(InstantMessageDialog.FriendshipOffered), D(InstantMessageDialog.FriendshipAccepted), D(InstantMessageDialog.FriendshipDeclined),
                D(InstantMessageDialog.InventoryOffered), D(InstantMessageDialog.InventoryAccepted), D(InstantMessageDialog.InventoryDeclined),
                D(InstantMessageDialog.TaskInventoryOffered), D(InstantMessageDialog.GroupInvitation), D(InstantMessageDialog.GroupNotice),
            };

            for (int dialog = 0; dialog <= 255; dialog++)
                Assert.That(OfflineRules.IsAllowed((byte)dialog, false), Is.EqualTo(allowed.Contains((byte)dialog)), "dialog " + dialog);
        }

        [Test]
        public void AGroupMessageIsStoredOnlyAsAnInvitationOrANoticeNeverAsGroupChat()
        {
            Assert.That(OfflineRules.IsAllowed(D(InstantMessageDialog.GroupInvitation), fromGroup: true), Is.True);
            Assert.That(OfflineRules.IsAllowed(D(InstantMessageDialog.GroupNotice), fromGroup: true), Is.True);
            Assert.That(OfflineRules.IsAllowed(D(InstantMessageDialog.MessageFromAgent), fromGroup: true), Is.False, "group chat");
            Assert.That(OfflineRules.IsAllowed(D(InstantMessageDialog.InventoryOffered), fromGroup: true), Is.False);
        }

        [Test]
        public void TheTimeToLiveIsPerClass()
        {
            OfflineSettings settings = new OfflineSettings { TtlDays = 30, TtlDaysSystem = 90, TtlDaysObject = 7 };

            Assert.That(OfflineRules.TtlDays(D(InstantMessageDialog.MessageFromAgent), settings), Is.EqualTo(30), "a plain message");
            Assert.That(OfflineRules.TtlDays(D(InstantMessageDialog.MessageFromObject), settings), Is.EqualTo(7), "a message from an object");
            foreach (InstantMessageDialog system in new[]
            {
                InstantMessageDialog.FriendshipOffered, InstantMessageDialog.FriendshipAccepted, InstantMessageDialog.FriendshipDeclined,
                InstantMessageDialog.InventoryOffered, InstantMessageDialog.InventoryAccepted, InstantMessageDialog.InventoryDeclined,
                InstantMessageDialog.TaskInventoryOffered, InstantMessageDialog.GroupInvitation, InstantMessageDialog.GroupNotice,
            })
                Assert.That(OfflineRules.TtlDays(D(system), settings), Is.EqualTo(90), system.ToString());
        }

        [Test]
        public void APlainMessageAndTheSystemClassMakeRoomAndAMessageFromAnObjectDoesNot()
        {
            Assert.That(OfflineRules.IsPlain(D(InstantMessageDialog.MessageFromAgent)), Is.True);
            Assert.That(OfflineRules.IsPlain(D(InstantMessageDialog.MessageFromObject)), Is.False);
            Assert.That(OfflineRules.IsPlain(D(InstantMessageDialog.GroupNotice)), Is.False);
            Assert.That(OfflineRules.MakesRoom(D(InstantMessageDialog.GroupNotice)), Is.True, "a notice may take a plain message's place");
            Assert.That(OfflineRules.MakesRoom(D(InstantMessageDialog.InventoryOffered)), Is.True);
            Assert.That(OfflineRules.MakesRoom(D(InstantMessageDialog.MessageFromAgent)), Is.True, "a plain message may take a plain message's (or an object's) place");
            Assert.That(OfflineRules.MakesRoom(D(InstantMessageDialog.MessageFromObject)), Is.False, "a message from an object at the cap is refused");
            Assert.That(OfflineRules.MakesRoom(D(InstantMessageDialog.StartTyping)), Is.False);
        }

        [Test]
        public void TheSystemClassIsEveryAllowedDialogThatIsNeitherPlainNorFromAnObjectAndIsCappedAtHalfTheBox()
        {
            byte[] expected =
            {
                D(InstantMessageDialog.FriendshipOffered), D(InstantMessageDialog.FriendshipAccepted), D(InstantMessageDialog.FriendshipDeclined),
                D(InstantMessageDialog.InventoryOffered), D(InstantMessageDialog.InventoryAccepted), D(InstantMessageDialog.InventoryDeclined),
                D(InstantMessageDialog.TaskInventoryOffered), D(InstantMessageDialog.GroupInvitation), D(InstantMessageDialog.GroupNotice),
            };

            Assert.That(OfflineRules.SystemDialogs, Is.EquivalentTo(expected));
            foreach (int dialog in Enumerable.Range(0, 256))
                Assert.That(OfflineRules.IsSystem((byte)dialog), Is.EqualTo(expected.Contains((byte)dialog)), "dialog " + dialog);
            Assert.That(OfflineRules.MaxSystemPerAgent(200), Is.EqualTo(100));
            Assert.That(OfflineRules.MaxSystemPerAgent(3), Is.EqualTo(1));
            Assert.That(OfflineRules.MaxSystemPerAgent(1), Is.EqualTo(1), "never zero: a box of one still takes a friend offer");
        }

        [TestCase(InstantMessageDialog.RequestTeleport)]
        [TestCase(InstantMessageDialog.RequestLure)]
        [TestCase(InstantMessageDialog.GodLikeRequestTeleport)]
        [TestCase(InstantMessageDialog.StartTyping)]
        [TestCase(InstantMessageDialog.StopTyping)]
        [TestCase(InstantMessageDialog.GroupInvitationAccept)]
        [TestCase(InstantMessageDialog.SessionSend)]
        [TestCase(InstantMessageDialog.GroupVote)]
        public void ADialogOffTheListIsNeverClaimableEvenIfARowOfThatDialogIsInTheTable(InstantMessageDialog dialog)
        {
            Assert.That(OfflineRules.IsDeliverable(D(dialog)), Is.False, dialog.ToString());
            Assert.That(OfflineRules.AllowedDialogs, Does.Not.Contain(D(dialog)));
        }

        [Test]
        public void TheClaimsAllowListIsExactlyTheDialogsAStoreAccepts()
        {
            foreach (int dialog in Enumerable.Range(0, 256))
                Assert.That(OfflineRules.IsDeliverable((byte)dialog), Is.EqualTo(OfflineRules.IsAllowed((byte)dialog, false) || OfflineRules.IsAllowed((byte)dialog, true)), "dialog " + dialog);
            Assert.That(OfflineStore.ClaimSql, Does.Contain("dialogVal IN (" + string.Join(",", OfflineRules.AllowedDialogs) + ")"), "an allow-list in the claim, not an exclusion of five");
            Assert.That(OfflineStore.ClaimSql, Does.Not.Contain("NOT IN"));
        }

        // text on the way in

        [Test]
        public void ControlCharactersGoAndTabLineFeedAndCarriageReturnStay()
        {
            StringBuilder all = new StringBuilder();
            for (char c = '\u0000'; c <= '\u001F'; c++)
                all.Append(c);
            all.Append('\u007F');

            string cleaned = OfflineRules.CleanText("a" + all + "b");

            Assert.That(cleaned, Is.EqualTo("a\t\n\rb"));
        }

        [Test]
        public void TheNonCharactersAreRemovedBecauseTheyEndAnXmlWriter()
        {
            // U+FFFE and U+FFFF cannot be written by an XML writer (ReadOfflineMsgs answers LLSD XML: one such message made the whole answer invalid), and U+FDD0 to U+FDEF are the other
            // Unicode non-characters of the Basic Multilingual Plane.
            Assert.That(OfflineRules.CleanText("a￿b"), Is.EqualTo("ab"));
            Assert.That(OfflineRules.CleanText("a￾b"), Is.EqualTo("ab"));
            for (char c = '﷐'; c <= '﷯'; c++)
                Assert.That(OfflineRules.CleanText("a" + c + "b"), Is.EqualTo("ab"), ((int)c).ToString("X4"));
            Assert.That(OfflineRules.CleanText("�﷏ﷰ"), Is.EqualTo("�﷏ﷰ"), "the neighbours are ordinary characters");
            Assert.That(OfflineRules.CleanName("An￿ne", 64), Is.EqualTo("Anne"), "a name is cleaned like text");
        }

        [Test]
        public void EverythingElseIsKeptAsItWasSent()
        {
            string text = "A & B <b> \"q\" 'a' &amp; &lt; \r\n line two\t\U0001F600 café 中文 \u0085 ​";

            Assert.That(OfflineRules.CleanText(text), Is.EqualTo(text), "no escaping, no trimming, no normalising: text is stored as it was sent");
        }

        [Test]
        public void ALoneSurrogateIsReplacedAndAPairIsKept()
        {
            Assert.That(OfflineRules.CleanText("a\uD800b"), Is.EqualTo("a�b"));
            Assert.That(OfflineRules.CleanText("a\uDC00b"), Is.EqualTo("a�b"));
            Assert.That(OfflineRules.CleanText("a\uD800"), Is.EqualTo("a�"));
            Assert.That(OfflineRules.CleanText("😀"), Is.EqualTo("\U0001F600"));
            Assert.That(OfflineRules.CleanText("\uDE00\uD83D"), Is.EqualTo("��"), "a pair the wrong way round is two lone surrogates");
        }

        [Test]
        public void ANameIsCleanedAndCutAtSixtyFourCodePointsNeverInTheMiddleOfAnEmoji()
        {
            Assert.That(OfflineRules.CleanName("Ann\u0007e Smith", 64), Is.EqualTo("Anne Smith"));
            Assert.That(OfflineRules.CleanName(new string('x', 100), 64), Has.Length.EqualTo(64));

            string emoji = string.Concat(Enumerable.Repeat("\U0001F600", 70));
            string cut = OfflineRules.CleanName(emoji, 64);
            Assert.That(new System.Globalization.StringInfo(cut).LengthInTextElements, Is.EqualTo(64));
            Assert.That(cut.EnumerateRunes().Count(), Is.EqualTo(64), "64 code points, whole");
            Assert.That(OfflineRules.CleanText(cut), Is.EqualTo(cut), "no half of a surrogate pair is left");
        }

        [Test]
        public void ANameLosesTheBidiControlsAndTheNextLineCharacterThatSpoofAnotherNameAndAMessageKeepsThem()
        {
            string spoof = "Eve\u202EnaH\u202C \u2066x\u2069 \u200Ey\u200F z\u0085w";

            Assert.That(OfflineRules.CleanName(spoof, 64), Is.EqualTo("EvenaH x y zw"));
            foreach (char c in new[] { '\u202A', '\u202B', '\u202C', '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069', '\u200E', '\u200F', '\u0085' })
                Assert.That(OfflineRules.CleanName("a" + c + "b", 64), Is.EqualTo("ab"), ((int)c).ToString("X4"));
            Assert.That(OfflineRules.CleanText(spoof), Is.EqualTo(spoof), "message text is as sent but for the control characters it already loses");
            Assert.That(OfflineRules.CleanName("caf\u00E9 \U0001F600 \u4E2D", 64), Is.EqualTo("caf\u00E9 \U0001F600 \u4E2D"), "ordinary names are untouched");
        }

        [Test]
        public void SizeIsMeasuredInUtf8BytesNotCharacters()
        {
            Assert.That(OfflineRules.Utf8Bytes("abc"), Is.EqualTo(3));
            Assert.That(OfflineRules.Utf8Bytes("é"), Is.EqualTo(2));
            Assert.That(OfflineRules.Utf8Bytes("中"), Is.EqualTo(3));
            Assert.That(OfflineRules.Utf8Bytes("\U0001F600"), Is.EqualTo(4));
        }

        // numbers the toolkit stores as text

        [TestCase("128", 128f)]
        [TestCase("128.5", 128.5f)]
        [TestCase("-0.25", -0.25f)]
        [TestCase("1.5E+2", 150f)]
        [TestCase("", 0f)]
        [TestCase("not a number", 0f)]
        [TestCase("NaN", 0f)]
        [TestCase("Infinity", 0f)]
        public void APositionReadFromTheToolkitsTextColumnsIsAFiniteNumberOrZero(string stored, float expected)
        {
            Assert.That(OfflineRules.ParsePosition(stored), Is.EqualTo(expected));
        }

        [Test]
        public void APositionIsWrittenWithTheInvariantCultureAndReadsBackExactly()
        {
            string old = System.Threading.Thread.CurrentThread.CurrentCulture.Name;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            try
            {
                string text = OfflineRules.FormatPosition(128.25f);

                Assert.That(text, Is.EqualTo("128.25"), "a comma would be read by the toolkit's page as another number");
                Assert.That(OfflineRules.ParsePosition(text), Is.EqualTo(128.25f));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(old);
            }
        }

        [Test]
        public void ARowTheToolkitWroteHasItsLessThanSignsRestoredAndOnlyThen()
        {
            Assert.That(OfflineRules.ReadStoredMessage("a &lt;b&gt; &amp;", writtenByTheToolkit: true), Is.EqualTo("a <b&gt; &amp;"),
                "the page replaced '<' with '&lt;' and nothing else, so that is all that is undone");
            Assert.That(OfflineRules.ReadStoredMessage("a &lt;b&gt; &amp;", writtenByTheToolkit: false), Is.EqualTo("a &lt;b&gt; &amp;"),
                "a row the service wrote is text as it was sent: a literal &lt; stays");
        }
    }
}
