using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 point 7: a speaker is heard on a parcel that plays a group's members only while it is one of them, so <b>every change of a membership tells the scene to look at who hears whom again</b> once the
    /// viewers' lists of groups are fresh: a join, a leave, a creation (the founder joins) and a group's roles changing (<c>PushGroupData</c>), as <c>UpdateAllClientsWithGroupInfo</c> already does.
    /// The region: a parcel that plays the sounds of <see cref="GroupX"/>'s members only (64 to 128 m) and open land. The speaker wears a looping attachment on the open land and the listener is on the parcel.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyGroupSoundTests
    {
        private PrivacyWorld m_world;
        private PrivacyWorld.Avatar m_speaker, m_listener;
        private SceneObjectPart m_hat;
        private IGroupDataProvider m_groups;
        private FlexiGroupsModule m_module;
        private UUID GroupX;

        /// <summary>Whether the groups service says the speaker is a member: what the viewer's list holds once it has been refreshed.</summary>
        private bool m_serverSaysMember;

        [SetUp]
        public void SetUp()
        {
            GroupX = UUID.Random();
            m_world = new PrivacyWorld();
            m_world.MakeParcel(64, 0, 128, 256, anyAvSounds: false, groupAvSounds: true, group: GroupX);

            m_speaker = m_world.AddAvatar(new Vector3(200f, 100f, 30f), "speaker");
            m_listener = m_world.AddAvatar(new Vector3(100f, 100f, 30f), "listener");
            m_speaker.Viewer.MemberOfGroups = new HashSet<UUID>();
            m_listener.Viewer.MemberOfGroups = new HashSet<UUID>();
            m_speaker.Viewer.OnRefreshGroupMembership = () =>
            {
                m_speaker.Viewer.MemberOfGroups.Clear();
                if (m_serverSaysMember)
                    m_speaker.Viewer.MemberOfGroups.Add(GroupX);
            };

            m_hat = m_world.Wear(m_speaker, "Hat").RootPart;
            m_hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            m_listener.Presence.SceneView.SendPresenceToUs(m_speaker.Presence);

            m_groups = Substitute.For<IGroupDataProvider>();
            m_groups.GetGroupMembers(Arg.Any<GroupRequestID>(), Arg.Any<UUID>(), Arg.Any<bool>()).Returns(_ => new List<GroupMembersData> { new GroupMembersData { AgentID = m_speaker.Id } });
            m_groups.GetGroupRecord(Arg.Any<GroupRequestID>(), Arg.Any<UUID>(), Arg.Any<string>()).Returns((GroupRecord)null);   // no group of that name yet
            m_groups.GetAgentGroupMemberships(Arg.Any<GroupRequestID>(), Arg.Any<UUID>()).Returns(_ => new List<GroupMembershipData>());

            m_module = new FlexiGroupsModule();
            typeof(FlexiGroupsModule).GetField("m_groupsEnabled", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, true);
            typeof(FlexiGroupsModule).GetField("m_groupData", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, m_groups);
            typeof(FlexiGroupsModule).GetField("m_debugEnabled", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, false);
            m_world.Scene.RegisterModuleInterface<IMessageTransferModule>(Substitute.For<IMessageTransferModule>());
            IMoneyModule money = Substitute.For<IMoneyModule>();
            money.GroupCreationCovered(Arg.Any<UUID>()).Returns(true);
            money.ApplyGroupCreationCharge(Arg.Any<UUID>()).Returns(true);
            m_world.Scene.RegisterModuleInterface<IMoneyModule>(money);
            m_module.AddRegion(m_world.Scene);
            m_module.RegionLoaded(m_world.Scene);
            m_module.RootClientOf = id => id == m_speaker.Id ? m_speaker.Viewer : null;

            ForgetUpdates();
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private void ForgetUpdates()
        {
            lock (m_listener.Viewer.PrimitivesSent)
            {
                m_listener.Viewer.PrimitivesSent.Clear();
                m_listener.Viewer.PrimitiveUpdateFlags.Clear();
            }
        }

        private int UpdatesOfTheHat()
        {
            lock (m_listener.Viewer.PrimitivesSent)
                return m_listener.Viewer.PrimitiveUpdateFlags.Count(u => ReferenceEquals(u.Part, m_hat));
        }

        private bool LastUpdateOfTheHatWasWithoutSound()
        {
            lock (m_listener.Viewer.PrimitivesSent)
                return (m_listener.Viewer.PrimitiveUpdateFlags.Last(u => ReferenceEquals(u.Part, m_hat)).Flags & PrimUpdateFlags.WithoutSound) != 0;
        }

        private void TheSpeakerIsAMember()
        {
            m_serverSaysMember = true;
            m_speaker.Viewer.MemberOfGroups.Add(GroupX);
            typeof(Scene).GetMethod("ReconcileAvatarSounds", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(m_world.Scene, null);
            ForgetUpdates();
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithItsSoundWhenTheWearerJoinsTheParcelsGroup()
        {
            m_groups.AddAgentToGroup(Arg.Any<GroupRequestID>(), m_speaker.Id, GroupX, Arg.Any<UUID>(), Arg.Any<bool>()).Returns(true);
            m_serverSaysMember = true;   // the groups service holds the membership from the join on

            m_module.JoinGroupRequest(m_speaker.Viewer, GroupX);

            Assert.That(UpdatesOfTheHat(), Is.EqualTo(1), "sent again, once");
            Assert.That(LastUpdateOfTheHatWasWithoutSound(), Is.False, "the wearer is a member of the group the parcel plays now");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithoutItsSoundWhenTheWearerLeavesTheParcelsGroup()
        {
            TheSpeakerIsAMember();
            m_groups.RemoveAgentFromGroup(Arg.Any<GroupRequestID>(), m_speaker.Id, m_speaker.Id, GroupX).Returns(0);
            m_serverSaysMember = false;

            m_module.LeaveGroupRequest(m_speaker.Viewer, GroupX);

            Assert.That(UpdatesOfTheHat(), Is.EqualTo(1), "sent again, once");
            Assert.That(LastUpdateOfTheHatWasWithoutSound(), Is.True, "the wearer is no member of the parcel's group any more");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithItsSoundWhenTheWearerCreatesTheParcelsGroup()
        {
            m_groups.CreateGroup(Arg.Any<GroupRequestID>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<UUID>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(), m_speaker.Id).Returns(GroupX);
            m_serverSaysMember = true;   // the founder is a member of the group it created

            UUID made = m_module.CreateGroup(m_speaker.Viewer, "The Parcel Group", "charter", true, UUID.Zero, 0, true, true, false);

            Assert.That(made, Is.EqualTo(GroupX), "setup: the group was made (alerts: " + string.Join("; ", m_speaker.Viewer.Alerts) + ")");
            Assert.That(UpdatesOfTheHat(), Is.EqualTo(1), "sent again, once");
            Assert.That(LastUpdateOfTheHatWasWithoutSound(), Is.False, "the founder is a member");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWhenAGroupsRolesChangeAndTheMembersListsAreSentAgain()
        {
            m_serverSaysMember = true;   // the lists the members' viewers hold were stale (the speaker's viewer did not know a membership its service has) and the push brings them up to date

            m_module.PushGroupData(GroupX);

            Assert.That(UpdatesOfTheHat(), Is.EqualTo(1), "sent again, once");
            Assert.That(LastUpdateOfTheHatWasWithoutSound(), Is.False);
        }
    }
}
