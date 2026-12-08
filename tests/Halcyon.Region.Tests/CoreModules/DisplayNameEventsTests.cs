using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Caps = Halcyon.Region.CoreModules.Avatar.DisplayNames.DisplayNamesModule.DisplayNameCaps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The events a viewer reads a display name change from, in the shape its handlers read (handoff brief 20 item 1): <c>SetDisplayNameReply</c> (<c>LLSetDisplayNameReply</c>: a body with
    /// <c>status</c>, <c>reason</c> and <c>content</c>, whose <c>error_tag</c> names one of the viewer's own notifications) and <c>DisplayNameUpdate</c> (<c>LLDisplayNameUpdate</c>: <c>agent_id</c>,
    /// <c>old_display_name</c> and the <c>agent</c> record), and the record itself (<c>LLAvatarName::fromLLSD</c>).
    /// </summary>
    [TestFixture]
    public class DisplayNameEventsTests
    {
        private static readonly DisplayNameSettings Settings = DisplayNameSettings.FromConfig(null);

        private static AgentNames Agent(string stored = "", long next = 0)
        {
            return new AgentNames { Id = UUID.Random(), First = "Ada", Last = "Lovelace", StoredDisplayName = stored, NextChangeAt = next, Now = 1_700_000_000 };
        }

        [Test]
        public void TheRecordIsWhatTheViewerReadsAndADefaultNameIsTheLegacyName()
        {
            AgentNames plain = Agent();
            OSDMap row = Caps.Describe(plain, Settings);

            Assert.That(row["id"].AsUUID(), Is.EqualTo(plain.Id));
            Assert.That(row["username"].AsString(), Is.EqualTo("ada.lovelace"));
            Assert.That(row["display_name"].AsString(), Is.EqualTo("Ada Lovelace"));
            Assert.That(row["legacy_first_name"].AsString(), Is.EqualTo("Ada"));
            Assert.That(row["legacy_last_name"].AsString(), Is.EqualTo("Lovelace"));
            Assert.That(row["is_display_name_default"].AsBoolean(), Is.True);
            Assert.That(row["display_name_expires"].Type, Is.EqualTo(OSDType.Date));
            Assert.That(row["display_name_next_update"].Type, Is.EqualTo(OSDType.Date));
            Assert.That(row["display_name_expires"].AsDate().ToUniversalTime(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000 + 600).UtcDateTime));

            OSDMap set = Caps.Describe(Agent("The Countess", 1_700_600_000), Settings);
            Assert.That(set["display_name"].AsString(), Is.EqualTo("The Countess"));
            Assert.That(set["is_display_name_default"].AsBoolean(), Is.False);
            Assert.That(set["display_name_next_update"].AsDate().ToUniversalTime(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_700_600_000).UtcDateTime));
        }

        [Test]
        public void ABlockedAccountsNextUpdateIsMoreThanAYearAway()
        {
            // The viewer reads a next update more than a year ahead as "blocked" (LLPanelProfileSecondLife::onAvatarNameCacheSetName).
            AgentNames blocked = Agent("Name", DisplayNameStore.BlockedAt);
            Assert.That(blocked.IsBlocked, Is.True);
            Assert.That(Caps.Describe(blocked, Settings)["display_name_next_update"].AsDate().ToUniversalTime(), Is.GreaterThan(DateTime.UtcNow.AddYears(50)).Or.GreaterThan(DateTime.UtcNow.AddYears(1)));
            Assert.That(Agent("Name", DisplayNameStore.BlockedAt - 1).IsBlocked, Is.False);
        }

        [Test]
        public void TheReplyOfASuccessCarriesTheNewName()
        {
            AgentNames after = Agent("The Countess");
            OSDMap eventMap = (OSDMap)Caps.ReplyEvent(new Caps.ChangeResult { Status = 200, Reason = "OK", After = after, Before = "Ada Lovelace" });

            Assert.That(eventMap["message"].AsString(), Is.EqualTo("SetDisplayNameReply"));
            OSDMap body = (OSDMap)eventMap["body"];
            Assert.That(body["status"].AsInteger(), Is.EqualTo(200));
            Assert.That(body["reason"].AsString(), Is.EqualTo("OK"));
            Assert.That(((OSDMap)body["content"])["display_name"].AsString(), Is.EqualTo("The Countess"));
        }

        [TestCase("a\u200Bb", "AgentDisplayNameSetInvalidUnicode")]
        [TestCase("!!!", "AgentDisplayNameSetOnlyPunctuation")]
        public void ARefusedNameNamesTheViewersOwnNotification(string name, string tag)
        {
            Caps.ChangeResult refused = Caps.CheckName(name, Settings, out _, out _);
            Assert.That(refused, Is.Not.Null);
            Assert.That(refused.Status, Is.EqualTo(400));
            Assert.That(refused.ErrorTag, Is.EqualTo(tag));

            OSDMap body = (OSDMap)((OSDMap)Caps.ReplyEvent(refused))["body"];
            Assert.That(body["status"].AsInteger(), Is.EqualTo(400));
            Assert.That(((OSDMap)body["content"])["error_tag"].AsString(), Is.EqualTo(tag));
        }

        [Test]
        public void ATooLongNameGetsATextInEnglishBecauseTheViewerHasNoNotificationWithTheLength()
        {
            Caps.ChangeResult refused = Caps.CheckName(new string('x', 32), Settings, out _, out _);
            Assert.That(refused.Status, Is.EqualTo(400));
            Assert.That(refused.ErrorTag, Is.Null);

            OSDMap content = (OSDMap)((OSDMap)((OSDMap)Caps.ReplyEvent(refused))["body"])["content"];
            Assert.That(((OSDMap)content["error_description"])["en"].AsString(), Does.Contain("31"));
        }

        [Test]
        public void AnAllowedNameAndAResetAreNotRefusedHere()
        {
            Assert.That(Caps.CheckName("Fine Name", Settings, out DisplayNameRules.Verdict verdict, out string name), Is.Null);
            Assert.That(verdict, Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo("Fine Name"));

            Assert.That(Caps.CheckName("", Settings, out verdict, out _), Is.Null);
            Assert.That(verdict, Is.EqualTo(DisplayNameRules.Verdict.Reset));
        }

        [Test]
        public void TheUpdateEventNamesWhoChangedWhatTheyWereCalledAndTheirRecord()
        {
            AgentNames after = Agent("The Countess", 1_700_604_800);
            OSDMap eventMap = (OSDMap)Caps.UpdateEvent(new Caps.ChangeResult { Status = 200, After = after, Before = "Ada Lovelace" }, Settings);

            Assert.That(eventMap["message"].AsString(), Is.EqualTo("DisplayNameUpdate"));
            OSDMap body = (OSDMap)eventMap["body"];
            Assert.That(body["agent_id"].AsUUID(), Is.EqualTo(after.Id));
            Assert.That(body["old_display_name"].AsString(), Is.EqualTo("Ada Lovelace"));
            Assert.That(((OSDMap)body["agent"])["display_name"].AsString(), Is.EqualTo("The Countess"));
            Assert.That(((OSDMap)body["agent"])["id"].AsUUID(), Is.EqualTo(after.Id));
        }

        [Test]
        public void TheUpdateOfANameChangeIsSentOnlyToTheViewersThatMaySeeTheAvatarThatChanged()
        {
            using PrivacyWorld world = new PrivacyWorld();
            world.MakeParcel(0, 0, 64, 256, seeAvs: false);   // a closed parcel in the west
            RecordingEventQueue queue = new RecordingEventQueue();
            world.Scene.RegisterModuleInterface<IEventQueue>(queue);
            PrivacyWorld.Avatar changer = world.AddAvatar(new Vector3(30f, 128f, 30f), "changer");
            PrivacyWorld.Avatar sameParcel = world.AddAvatar(new Vector3(40f, 128f, 30f), "same parcel");
            PrivacyWorld.Avatar outside = world.AddAvatar(new Vector3(150f, 128f, 30f), "outside");
            PrivacyWorld.Avatar child = world.AddChildAgent("child");   // an avatar of a neighbouring region: it is on no parcel of this one and its zone is the open one

            Caps caps = new Caps(world.Scene, Settings, null, changer.Id, null, null);
            caps.Announce(new Caps.ChangeResult { Status = 200, Before = "Ada Lovelace", After = new AgentNames { Id = changer.Id, First = "Ada", Last = "Lovelace", StoredDisplayName = "The Countess", NextChangeAt = 1, Now = 1_700_000_000 } });

            List<UUID> told = queue.Enqueued.Where(e => ((OSDMap)e.Event)["message"].AsString() == "DisplayNameUpdate").Select(e => e.Agent).ToList();
            Assert.That(told, Is.EquivalentTo(new[] { changer.Id, sameParcel.Id }), "a viewer that may not see the avatar is not told its new name (the update carries its id, its old name and its record)");
            Assert.That(told, Does.Not.Contain(outside.Id).And.Not.Contain(child.Id));
        }

        [Test]
        public void TheUpdateOfANameChangeGoesToEveryViewerWhenNoParcelIsClosed()
        {
            using PrivacyWorld world = new PrivacyWorld();
            RecordingEventQueue queue = new RecordingEventQueue();
            world.Scene.RegisterModuleInterface<IEventQueue>(queue);
            PrivacyWorld.Avatar changer = world.AddAvatar(new Vector3(30f, 128f, 30f), "changer");
            PrivacyWorld.Avatar other = world.AddAvatar(new Vector3(150f, 128f, 30f), "other");
            PrivacyWorld.Avatar child = world.AddChildAgent("child");

            Caps caps = new Caps(world.Scene, Settings, null, changer.Id, null, null);
            caps.Announce(new Caps.ChangeResult { Status = 200, Before = "Ada Lovelace", After = new AgentNames { Id = changer.Id, First = "Ada", Last = "Lovelace", StoredDisplayName = "The Countess", NextChangeAt = 1, Now = 1_700_000_000 } });

            Assert.That(queue.Enqueued.Select(e => e.Agent), Is.EquivalentTo(new[] { changer.Id, other.Id, child.Id }));
        }
    }
}
