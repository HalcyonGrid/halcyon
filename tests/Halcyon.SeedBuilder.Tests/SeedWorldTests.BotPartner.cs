using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>The bot partner beside the avatar pair spot (handoff brief 58, stage 1): a second avatar for check 18, made, driven and removed by a script on a touch or on channel 7018.</summary>
    public sealed partial class SeedWorldTests
    {
        private const string BotPartnerText = "Bot partner (check 18): touch, or say /7018 make | walk at me | walk through | follow me | stand | remove";

        private static string BotPartnerSource()
        {
            return Encoding.UTF8.GetString(s_content.Script("bot-partner"));
        }

        [Test]
        public void TheBotPartnerIsABoxBesideTheAvatarPairSpotWithItsHoverTextAndTheScript()
        {
            SceneObjectGroup partner = FieldObject("Bot partner");
            SceneObjectGroup spot = FieldObject("Avatar pair spot");

            Assert.That(partner.RootPart.Text, Is.EqualTo(BotPartnerText));
            Assert.That(partner.RootPart.Text.Length, Is.LessThanOrEqualTo(254));
            Assert.That(partner.RootPart.OwnerID, Is.EqualTo(SeedIdsTestAccount), "the bot is owned by the script's owner: the test account");

            // Beside the spot: the script puts the spot 5 m east of the object.
            Vector3 offset = spot.RootPart.GroupPosition - partner.RootPart.GroupPosition;
            Assert.That(offset.X, Is.EqualTo(5f).Within(0.001), "the script's SPOT offset");
            Assert.That(offset.Y, Is.EqualTo(0f).Within(0.001));
            Assert.That(offset.Z, Is.InRange(-1f, 0f), "the spot is a disc on the ground, the box stands on it");

            TaskInventoryItem script = partner.RootPart.TaskInventory.Values.Single();
            Assert.That(script.Name, Is.EqualTo("bot-partner"));
            Assert.That(script.Type, Is.EqualTo((int)AssetType.LSLText));
            Assert.That(script.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(B.Assets.Any(a => a.Id == script.AssetID && Encoding.UTF8.GetString(a.Data) == BotPartnerSource()), Is.True, "its source is in the archive's assets");
        }

        [Test]
        public void TheBotPartnerScriptListensOnChannel7018ForEveryCommandAndOffersThemInADialog()
        {
            string source = BotPartnerSource();

            Assert.That(source, Does.Contain("integer CHANNEL = 7018;"));
            Assert.That(source, Does.Contain("llListen(CHANNEL"));
            Assert.That(source, Does.Contain("llDialog("));

            foreach (string command in new[] { "make", "walk at me", "walk through", "follow me", "stand", "remove" })
            {
                Assert.That(source, Does.Contain("\"" + command + "\""), command);
                Assert.That(Regex.IsMatch(source, @"\[\s*""make"",\s*""walk at me"",\s*""walk through"",\s*""follow me"",\s*""stand"",\s*""remove""\s*\]"), Is.True, "the dialog's buttons are the commands, in this order");
            }
        }

        [Test]
        public void TheBotPartnerScriptMakesOneBotWithNoOutfitAndAsksTheRegionWhichPartnerExistsInsteadOfRememberingOne()
        {
            string source = BotPartnerSource();

            Assert.That(Regex.IsMatch(source, @"botCreateBot\(FIRST, last, """", at, BOT_CREATE_DEFAULT\)"), Is.True, "an empty outfit: the owner's appearance");
            Assert.That(source, Does.Contain("The partner is already here"), "one at a time");
            Assert.That(source, Does.Contain("botGetAllMyBotsInRegion()"));
            Assert.That(source, Does.Not.Contain("\nkey partner;"), "no key is kept: a bot does not survive a region restart");
            Assert.That(source, Does.Not.Contain("\nkey bot;"));
        }

        [Test]
        public void TheBotPartnerScriptRemovesWhatIsLeftFromBeforeOnAResetAndOnARegionStartAndAfterTenMinutesWithoutACommand()
        {
            string source = BotPartnerSource();

            string stateEntry = Regex.Match(source, @"state_entry\(\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline).Groups["body"].Value;
            Assert.That(stateEntry, Does.Contain("Clean("), "a reset removes the partner left from before");
            Assert.That(source, Does.Contain("CHANGED_REGION_START"));
            Assert.That(source, Does.Contain("integer IDLE_SECONDS = 600;"), "10 minutes");
            Assert.That(source, Does.Contain("botRemoveBot("));
            Assert.That(source, Does.Contain("llSetTimerEvent(0.0)"), "the timer stops when there is no partner");
        }

        [Test]
        public void TheBotPartnerScriptWalksAtWalkingPaceOnFootAndSaysWhatHappenedForEveryCommand()
        {
            string source = BotPartnerSource();

            Assert.That(source, Does.Contain("BOT_TRAVELMODE_WALK"));
            Assert.That(source, Does.Not.Contain("BOT_TRAVELMODE_RUN"));
            Assert.That(source, Does.Contain("BOT_ALLOW_RUNNING, 0"), "follow me on foot");
            Assert.That(source, Does.Contain("botStopMovement("));
            Assert.That(source, Does.Contain("botFollowAvatar("));
            Assert.That(source, Does.Contain("botSetNavigationPoints("));
            Assert.That(source, Does.Contain("BOT_MOVEMENT_TELEPORT_AFTER, 3600.0"), "a bot stopped by the speaker is not dropped on top of them");

            // One reply for each command: a line in local chat.
            Assert.That(Regex.Matches(source, @"Say\(").Count, Is.GreaterThanOrEqualTo(10));
            Assert.That(source, Does.Contain("llSay(0, text)"));
        }

        [Test]
        public void TheDocsNameTheBotPartnerForCheck18()
        {
            string physics = File.ReadAllText(Path.Combine(s_root, "docs", "physics-validation.md"));
            int check = physics.IndexOf("18. **Avatars and avatars.**", StringComparison.Ordinal);
            Assert.That(check, Is.GreaterThan(0));
            string item = physics.Substring(check, physics.IndexOf("19. **Riding.**", check, StringComparison.Ordinal) - check);
            Assert.That(item, Does.Contain("Bot partner").And.Contain("/7018 make"));

            string readme = File.ReadAllText(Path.Combine(s_root, "deploy", "compose", "README.md"));
            Assert.That(readme, Does.Contain("Bot partner"));
        }
    }
}
