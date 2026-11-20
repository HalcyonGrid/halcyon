using System;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// <c>AcceptGroupInvite</c> and <c>DeclineGroupInvite</c> as the viewer calls them (handoff brief 20 session B item 3, <c>docs/invitations.md</c>; Firestorm <c>llviewermessage.cpp</c>,
    /// <c>response_group_invitation_coro</c>: <c>POST {cap}</c> with the LLSD <c>{ group }</c>, answered with <c>{ success }</c>). The caller is the capability's agent and the request names only the
    /// group, so an agent can answer only an invitation sent to <i>them</i>.
    /// </summary>
    [TestFixture]
    public class GroupInvitationCapsTests
    {
        private readonly UUID m_caller = UUID.Random();
        private readonly UUID m_group = UUID.Random();

        private sealed class Calls
        {
            public readonly List<(UUID Caller, UUID Group, bool Accept)> Made = new List<(UUID, UUID, bool)>();
            public GroupInvitationCaps.Answer Answer = GroupInvitationCaps.Answer.Done;
            public bool Throw;
        }

        private GroupInvitationCaps Caps(Calls calls, int perMinute = 60)
        {
            return new GroupInvitationCaps(m_caller, new AgentRateLimiter(), perMinute, (caller, group, accept) =>
            {
                calls.Made.Add((caller, group, accept));
                if (calls.Throw)
                    throw new InvalidOperationException("the database said: a secret");
                return calls.Answer;
            });
        }

        private static string Body(OSD group)
        {
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["group"] = group });
        }

        [Test]
        public void AnAcceptNamesTheGroupAndTheCallerIsTheCapabilitysAgent()
        {
            Calls calls = new Calls();
            GroupInvitationCaps.Reply reply = Caps(calls).Handle(true, Body(OSD.FromUUID(m_group)));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.True);
            Assert.That(calls.Made, Is.EqualTo(new[] { (m_caller, m_group, true) }));
        }

        [Test]
        public void ADeclineIsTheSameWithTheOtherFlag()
        {
            Calls calls = new Calls();
            GroupInvitationCaps.Reply reply = Caps(calls).Handle(false, Body(OSD.FromUUID(m_group)));

            Assert.That(reply.Body["success"].AsBoolean(), Is.True);
            Assert.That(calls.Made, Is.EqualTo(new[] { (m_caller, m_group, false) }));
        }

        [Test]
        public void NoInvitationIsASuccessFalseAnswerWhateverTheReason()
        {
            // Never invited, invited somebody else, already answered, expired, role gone, banned: one answer, so a probe learns nothing about other accounts' invitations or a group's bans.
            Calls calls = new Calls { Answer = GroupInvitationCaps.Answer.NoInvitation };
            GroupInvitationCaps.Reply reply = Caps(calls).Handle(true, Body(OSD.FromUUID(m_group)));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["success"].AsBoolean(), Is.False);
            Assert.That(reply.Body.Count, Is.EqualTo(1), "nothing but the flag");
        }

        [Test]
        public void TheGroupMayBeSentAsTextToo()
        {
            Calls calls = new Calls();
            Assert.That(Caps(calls).Handle(true, Body(OSD.FromString(m_group.ToString()))).Status, Is.EqualTo(200));
            Assert.That(calls.Made[0].Group, Is.EqualTo(m_group));
        }

        [TestCase("")]
        [TestCase("not llsd at all")]
        [TestCase("<llsd><array><integer>1</integer></array></llsd>")]
        [TestCase("<llsd><map><key>other</key><string>x</string></map></llsd>")]
        [TestCase("<llsd><map><key>group</key><string>not-an-id</string></map></llsd>")]
        [TestCase("<llsd><map><key>group</key><uuid>00000000-0000-0000-0000-000000000000</uuid></map></llsd>")]
        [TestCase("<llsd><map><key>group</key><map/></map></llsd>")]
        public void ARequestWithoutAUsableGroupIsRefusedBeforeAnythingIsAsked(string body)
        {
            Calls calls = new Calls();
            GroupInvitationCaps.Reply reply = Caps(calls).Handle(true, body);

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(calls.Made, Is.Empty);
        }

        [Test]
        public void ARequestOverTheRateIsAnswered429AndNotActedOn()
        {
            Calls calls = new Calls();
            GroupInvitationCaps caps = Caps(calls, perMinute: 1);

            Assert.That(caps.Handle(true, Body(OSD.FromUUID(m_group))).Status, Is.EqualTo(200));
            Assert.That(caps.Handle(true, Body(OSD.FromUUID(m_group))).Status, Is.EqualTo(429));
            Assert.That(calls.Made, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheDatabaseBeingAwayIs503AndAFailureIsA500ThatLeaksNoText()
        {
            Assert.That(Caps(new Calls { Answer = GroupInvitationCaps.Answer.Unavailable }).Handle(true, Body(OSD.FromUUID(m_group))).Status, Is.EqualTo(503));

            GroupInvitationCaps.Reply failed = Caps(new Calls { Throw = true }).Handle(true, Body(OSD.FromUUID(m_group)));
            Assert.That(failed.Status, Is.EqualTo(500));
            Assert.That(OSDParser.SerializeLLSDXmlString(failed.Body), Does.Not.Contain("secret"));
        }
    }
}
