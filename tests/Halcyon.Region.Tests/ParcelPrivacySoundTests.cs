using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.CoreModules.World.Sound;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 point 7 and stage 5: the avatar sounds. A sound whose source is an avatar (a gesture, a sound from inventory, the snapshot sound, and every sound of a prim of an attachment) is heard by a listener only
    /// when the listener may see the speaker (a hidden avatar's sounds are not delivered) and both the parcel the speaker is on and the parcel the listener is on allow the speaker by "allow avatar sounds:
    /// everyone" and "group" (the speaker is a member of the parcel's group). A sound of an object that is not worn is an object sound and is never affected.
    /// <para>
    /// The region, west to east: a QUIET parcel (0 to 64 m: neither option, so no one's sounds), a GROUP parcel (64 to 128 m: group members only, group <see cref="GroupX"/>), a CLOSED parcel (128 to 192 m: it hides
    /// its avatars and allows every sound) and the open rest. Members of <see cref="GroupX"/>: <c>openMember</c>, <c>groupMember</c> and <c>closedB</c>.
    /// </para>
    /// </summary>
    [TestFixture]
    public class ParcelPrivacySoundTests
    {
        private static readonly UUID GroupX = UUID.Random();

        private PrivacyWorld m_world;
        private SoundModule m_module;
        private PrivacyWorld.Avatar m_openMember, m_openOther, m_quiet, m_groupMember, m_groupOther, m_closedA, m_closedB;
        private Dictionary<string, PrivacyWorld.Avatar> m_all;

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
            m_module = new SoundModule();
            m_module.Initialize(m_world.Scene, new ConfigSource());
            m_world.MakeParcel(0, 0, 64, 256, anyAvSounds: false, groupAvSounds: false);
            m_world.MakeParcel(64, 0, 128, 256, anyAvSounds: false, groupAvSounds: true, group: GroupX);
            m_world.MakeParcel(128, 0, 192, 256, seeAvs: false);

            m_openMember = Add("openMember", 200f, 100f, true);
            m_openOther = Add("openOther", 220f, 100f, false);
            m_quiet = Add("quiet", 30f, 128f, false);
            m_groupMember = Add("groupMember", 90f, 100f, true);
            m_groupOther = Add("groupOther", 100f, 100f, false);
            m_closedA = Add("closedA", 140f, 128f, false);
            m_closedB = Add("closedB", 150f, 128f, true);
            m_all = new[] { m_openMember, m_openOther, m_quiet, m_groupMember, m_groupOther, m_closedA, m_closedB }.ToDictionary(a => a.Presence.Name);
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private PrivacyWorld.Avatar Add(string name, float x, float y, bool memberOfGroupX)
        {
            PrivacyWorld.Avatar avatar = m_world.AddAvatar(new Vector3(x, y, 30f), name);
            avatar.Viewer.MemberOfGroups = memberOfGroupX ? new HashSet<UUID> { GroupX } : new HashSet<UUID>();
            m_world.Scene.EventManager.TriggerOnNewClient(avatar.Viewer);   // the sound module hears the viewer's sound triggers
            return avatar;
        }

        private static object Call(object target, string method, params object[] args)
        {
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(info, Is.Not.Null, method + " exists");
            return info.Invoke(target, args);
        }

        /// <summary>What the groups hook does after any change of a membership: the scene looks at who hears whom again.</summary>
        private void MembershipsChanged()
        {
            Call(m_world.Scene, "ReconcileAvatarSounds");
        }

        // ---- who heard what

        private static bool HearsTriggered(PrivacyWorld.Avatar listener, UUID sound)
        {
            lock (listener.Viewer.TriggeredSounds)
                return listener.Viewer.TriggeredSounds.Any(s => s.SoundId == sound);
        }

        private static bool HearsAttached(PrivacyWorld.Avatar listener, UUID sound)
        {
            return listener.Viewer.AttachedSounds.Any(s => s.SoundId == sound);
        }

        private List<string> WhoHeardTriggered(UUID sound)
        {
            return m_all.Where(a => HearsTriggered(a.Value, sound)).Select(a => a.Key).OrderBy(n => n).ToList();
        }

        private List<string> WhoHeardAttached(UUID sound)
        {
            return m_all.Where(a => HearsAttached(a.Value, sound)).Select(a => a.Key).OrderBy(n => n).ToList();
        }

        private static List<string> Names(params string[] names)
        {
            return names.OrderBy(n => n).ToList();
        }

        /// <summary>A gesture, as the viewer sends it: the sound trigger with null owner and object ids.</summary>
        private UUID Gesture(PrivacyWorld.Avatar speaker)
        {
            UUID sound = UUID.Random();
            speaker.Viewer.RaiseSoundTrigger(sound, UUID.Zero, UUID.Zero, UUID.Zero, 1f, speaker.Presence.AbsolutePosition, m_world.Scene.RegionInfo.RegionHandle);
            return sound;
        }

        /// <summary>The reference of the rule, written from the record's words and not from the code: which listener hears which speaker.</summary>
        private static string Kind(PrivacyWorld.Avatar a)
        {
            float x = a.Presence.AbsolutePosition.X;
            return x < 64f ? "quiet" : x < 128f ? "group" : x < 192f ? "closed" : "open";
        }

        private static bool Allows(string kind, bool speakerIsMember)
        {
            return kind == "quiet" ? false : kind == "group" ? speakerIsMember : true;
        }

        private static bool Expected(PrivacyWorld.Avatar listener, PrivacyWorld.Avatar speaker)
        {
            bool member = speaker.Viewer.MemberOfGroups.Contains(GroupX);
            bool sees = (Kind(listener) == "closed") == (Kind(speaker) == "closed");
            return sees && Allows(Kind(speaker), member) && Allows(Kind(listener), member);
        }

        // ---- a viewer's own sound trigger: the ids are the sender's

        [Test]
        public void AGesturesSoundIsSentWithTheSendersIdsWhateverTheViewerWrote()
        {
            UUID sound = UUID.Random();
            m_openMember.Viewer.RaiseSoundTrigger(sound, UUID.Zero, UUID.Zero, UUID.Zero, 1f, new Vector3(200, 100, 30), 0);

            (UUID owner, UUID obj) = m_openOther.Viewer.TriggeredSoundSpeakers.Single();
            Assert.That(owner, Is.EqualTo(m_openMember.Id), "the owner id is the sending agent: the viewer's mute by owner and its gesture-sound switch work");
            Assert.That(obj, Is.EqualTo(m_openMember.Id), "the object id equals the owner id, which is how a viewer recognises a gesture sound (ids set on sim)");
        }

        [Test]
        public void AnIdAViewerWritesForTheOwnerOrTheObjectIsReplacedNotTrusted()
        {
            UUID sound = UUID.Random();
            m_openMember.Viewer.RaiseSoundTrigger(sound, m_quiet.Id, m_closedA.Id, UUID.Random(), 1f, new Vector3(200, 100, 30), 0);

            (UUID owner, UUID obj) = m_openOther.Viewer.TriggeredSoundSpeakers.Single();
            Assert.That(owner, Is.EqualTo(m_openMember.Id), "the speaker is the sending agent, never an id in the packet");
            Assert.That(obj, Is.EqualTo(m_openMember.Id));
            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")), "and the rule is applied to the sender (open, a member), not to the ids the packet named (quiet, closedA)");
        }

        // ---- the rule: everyone

        [Test]
        public void OnOpenLandEveryoneWhoMaySeeTheSpeakerAndWhoseParcelAllowsItHearsAGesture()
        {
            UUID sound = Gesture(m_openMember);

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")),
                "the quiet parcel hears no one, the closed parcel's avatars do not see the speaker; the group parcel's two hear a member");
        }

        [Test]
        public void ASpeakerOnTheSameClosedParcelIsHeardByTheOthersOnItAndNoOneOutside()
        {
            UUID sound = Gesture(m_closedA);

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("closedA", "closedB")), "a hidden avatar's sounds are not delivered to the viewers it is hidden from (ADR 0049 question 1)");
        }

        [Test]
        public void AListenerOnAClosedParcelHearsNothingFromOutsideEither()
        {
            UUID sound = Gesture(m_openMember);

            Assert.That(HearsTriggered(m_closedA, sound), Is.False);
            Assert.That(HearsTriggered(m_closedB, sound), Is.False, "a member of the group too: it cannot see the speaker, so it does not hear it");
        }

        // ---- the rule: the speaker's parcel ("allow sounds to be played by")

        [Test]
        public void AParcelThatAllowsNoOnesSoundsMutesItsOwnAvatarsForEveryone()
        {
            UUID sound = Gesture(m_quiet);

            Assert.That(WhoHeardTriggered(sound), Is.Empty, "not even the speaker hears it: no one is exempt");
        }

        [Test]
        public void TheOwnerOfAMutedParcelIsMutedToo()
        {
            ILandObject parcel = m_world.Land.GetLandObject(30f, 128f);
            parcel.landData.OwnerID = m_quiet.Id;

            UUID sound = Gesture(m_quiet);

            Assert.That(WhoHeardTriggered(sound), Is.Empty, "the land owner's sounds are muted like everyone's (ADR 0049 question 4)");
        }

        [Test]
        public void AGroupOnlyParcelPlaysAMembersSoundAndNotANonMembers()
        {
            UUID member = Gesture(m_groupMember);
            UUID other = Gesture(m_groupOther);

            Assert.That(WhoHeardTriggered(member), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")), "a member plays for everyone whose parcel allows a member");
            Assert.That(WhoHeardTriggered(other), Is.Empty, "a non-member's sound plays for no one, the speaker's parcel not allowing it");
        }

        // ---- the rule: the listener's parcel ("heard in the parcel")

        [Test]
        public void AListenerOnAMutedParcelHearsNoAvatarSoundFromOutside()
        {
            UUID sound = Gesture(m_openOther);

            Assert.That(HearsTriggered(m_quiet, sound), Is.False);
            Assert.That(HearsTriggered(m_openMember, sound), Is.True, "while the listeners on open land do");
        }

        [Test]
        public void AListenerOnAGroupOnlyParcelHearsAMembersSoundFromOutsideAndNotANonMembers()
        {
            UUID member = Gesture(m_openMember);
            UUID other = Gesture(m_openOther);

            Assert.That(HearsTriggered(m_groupOther, member), Is.True, "any listener on the parcel, a member or not, hears a speaker who is a member");
            Assert.That(HearsTriggered(m_groupOther, other), Is.False);
            Assert.That(HearsTriggered(m_groupMember, other), Is.False, "and a member of the group does not hear a non-member either: the test is the speaker's membership");
        }

        [Test]
        public void ASoundNeedsBothParcelsAndEitherMuteStopsIt()
        {
            // the speaker on a group parcel (a member: its parcel allows it) heard by the quiet parcel (which allows no one)
            UUID sound = Gesture(m_groupMember);

            Assert.That(HearsTriggered(m_quiet, sound), Is.False, "the listener's parcel mutes it");
            Assert.That(HearsTriggered(m_openOther, sound), Is.True, "both parcels allow it for the open listener");
        }

        [Test]
        public void GroupMembershipIsAnyMembershipNotTheActiveGroup()
        {
            // the client's list of groups is what decides, as for the parcel's group access: the avatar's active group is not asked
            Assert.That(m_openMember.Viewer.ActiveGroupId, Is.Not.EqualTo(GroupX), "the speaker's active group is not the parcel's");

            UUID sound = Gesture(m_openMember);

            Assert.That(HearsTriggered(m_groupOther, sound), Is.True);
        }

        [Test]
        public void AParcelWithGroupOnAndNoGroupAllowsNoOne()
        {
            ILandObject parcel = m_world.MakeParcel(224, 0, 256, 256, anyAvSounds: false, groupAvSounds: true);   // no group set
            PrivacyWorld.Avatar speaker = Add("noGroupSpeaker", 230f, 50f, true);
            m_all["noGroupSpeaker"] = speaker;

            UUID sound = Gesture(speaker);

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names()), "group-only with no group allows no one");
        }

        [Test]
        public void TheRuleHoldsForEverySpeakerAndListenerPairOfTheWorld()
        {
            foreach (PrivacyWorld.Avatar speaker in m_all.Values.ToList())
            {
                UUID sound = Gesture(speaker);
                foreach (PrivacyWorld.Avatar listener in m_all.Values)
                    Assert.That(HearsTriggered(listener, sound), Is.EqualTo(Expected(listener, speaker)), speaker.Presence.Name + " heard by " + listener.Presence.Name);
            }
        }

        // ---- a child agent hears by the parcel its root region reports

        [Test]
        public void AChildAgentWithNoReportHearsAsOnOpenLand()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("child");

            UUID sound = Gesture(m_openMember);

            Assert.That(HearsTriggered(child, sound), Is.True, "with none reported its parcel allows everyone");
        }

        [Test]
        public void AChildAgentOnAMutedParcelOfItsRootRegionHearsNoAvatarSound()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("child");
            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Zero, UUID.Random(), false, false, UUID.Zero));

            UUID sound = Gesture(m_openMember);

            Assert.That(HearsTriggered(child, sound), Is.False);
        }

        [Test]
        public void AChildAgentOnAGroupParcelOfItsRootRegionHearsAMemberOfThatGroupOnly()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("child");
            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Zero, UUID.Random(), false, true, GroupX));

            UUID member = Gesture(m_openMember);
            UUID other = Gesture(m_openOther);

            Assert.That(HearsTriggered(child, member), Is.True);
            Assert.That(HearsTriggered(child, other), Is.False);
        }

        [Test]
        public void AChildAgentWhoseRootIsOnAClosedParcelHearsNoAvatarOfThisRegion()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("child");
            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Random(), UUID.Random(), true, true, UUID.Zero));

            UUID sound = Gesture(m_openMember);

            Assert.That(HearsTriggered(child, sound), Is.False, "its zone is a parcel of another region: it sees none of this region's avatars, so it hears none");
        }

        // ---- a worn prim's sounds: llTriggerSound, llPlaySound, llLoopSound, collisions, llAdjustSoundVolume, llPreloadSound

        private SceneObjectPart Worn(PrivacyWorld.Avatar wearer, byte attachmentPoint = 1)
        {
            return m_world.Wear(wearer, "Speaker", attachmentPoint).RootPart;
        }

        [Test]
        public void ATriggeredSoundOfAWornPrimFollowsTheRuleWithTheWearerAsTheSpeaker()
        {
            SceneObjectPart hat = Worn(m_openMember);
            UUID sound = UUID.Random();

            hat.SendSound(sound, 1f, (byte)SoundFlags.None, true);

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void ATriggeredSoundOfAWornPrimOfAMutedParcelsAvatarPlaysForNoOne()
        {
            SceneObjectPart hat = Worn(m_quiet);
            UUID sound = UUID.Random();

            hat.SendSound(sound, 1f, (byte)SoundFlags.None, true);

            Assert.That(WhoHeardTriggered(sound), Is.Empty);
        }

        [Test]
        public void ATriggeredSoundOfAHiddenAvatarsAttachmentIsNotDeliveredOutsideItsParcel()
        {
            SceneObjectPart hat = Worn(m_closedA);
            UUID sound = UUID.Random();

            hat.SendSound(sound, 1f, (byte)SoundFlags.None, true);

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("closedA", "closedB")));
        }

        [Test]
        public void ACollisionSoundOfAWornPrimFollowsTheRule()
        {
            SceneObjectPart hat = Worn(m_groupOther);
            hat.CollisionSound = UUID.Random();
            hat.CollisionSoundVolume = 1f;

            // what a collision start does (HandleGenericCollisionEvent)
            hat.SendSound(hat.CollisionSound.ToString(), hat.CollisionSoundVolume, true, (byte)0);

            Assert.That(WhoHeardTriggered(hat.CollisionSound), Is.Empty, "a non-member on a group-only parcel: its sounds play for no one");
        }

        [Test]
        public void AnAttachedSoundMessageGoesOnlyToThoseWhoMayHearTheWearer()
        {
            SceneObjectPart hat = Worn(m_openMember);
            UUID sound = UUID.Random();

            hat.UpdateSound(sound, 1f, SoundFlags.Loop);

            Assert.That(WhoHeardAttached(sound), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void AStopGoesToThoseWhoMayHearAndAListenerThatWasNotSentTheLoopHasNothingToStop()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            foreach (PrivacyWorld.Avatar a in m_all.Values)
                a.Viewer.AttachedSounds.Clear();

            hat.UpdateSound(UUID.Zero, 0f, SoundFlags.Stop);

            Assert.That(m_all.Where(a => a.Value.Viewer.AttachedSounds.Any(s => (s.Flags & (byte)SoundFlags.Stop) != 0)).Select(a => a.Key).OrderBy(n => n),
                Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void AVolumeChangeOfAWornPrimsLoopGoesOnlyToThoseWhoMayHearTheWearer()
        {
            SceneObjectPart hat = Worn(m_openMember);

            hat.AdjustSoundGain(0.5);

            Assert.That(m_all.Where(a => a.Value.Viewer.SoundGainChanges.Count > 0).Select(a => a.Key).OrderBy(n => n), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void APreloadOfAWornPrimsSoundGoesOnlyToThoseWhoMayHearTheWearer()
        {
            SceneObjectPart hat = Worn(m_openMember);

            hat.PreloadSound(UUID.Random().ToString());

            Assert.That(m_all.Where(a => a.Value.Viewer.PreloadedSounds.Count > 0).Select(a => a.Key).OrderBy(n => n), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void ALimitedTriggeredSoundOfAWornPrimFollowsTheRuleAndTheBox()
        {
            SceneObjectPart hat = Worn(m_openMember);
            UUID sound = UUID.Random();

            hat.SendSoundLimited(sound, 1f, new Vector3(80f, 0f, 0f), new Vector3(256f, 256f, 100f));   // the box holds the group parcel's two, the closed parcel's two and the open parcel's two

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("openMember", "openOther", "groupMember", "groupOther")));
        }

        [Test]
        public void ALimitedTriggeredSoundOfAMutedAvatarsAttachmentPlaysForNoOne()
        {
            SceneObjectPart hat = Worn(m_quiet);
            UUID sound = UUID.Random();

            hat.SendSoundLimited(sound, 1f, new Vector3(0f, 0f, 0f), new Vector3(256f, 256f, 100f));

            Assert.That(WhoHeardTriggered(sound), Is.Empty);
        }

        [Test]
        public void ASoundOfAnAttachmentWhoseWearerIsNotInTheRegionIsDropped()
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Orphan", 77000);
            part.OwnerID = UUID.Random();
            part.Shape.PCode = (byte)PCode.Prim;
            part.Shape.State = 1;
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            UUID sound = UUID.Random();

            part.SendSound(sound, 1f, (byte)SoundFlags.None, true);
            part.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);

            Assert.That(WhoHeardTriggered(sound), Is.Empty, "an attachment with no avatar to speak for it is not an object sound");
            Assert.That(m_all.Values.Any(a => a.Viewer.AttachedSounds.Count > 0), Is.False);
        }

        // ---- a HUD

        [Test]
        public void AHudsSoundReachesOnlyItsWearer()
        {
            SceneObjectPart hud = Worn(m_openMember, 31);
            UUID sound = UUID.Random();

            hud.UpdateSound(sound, 1f, SoundFlags.None);

            Assert.That(WhoHeardAttached(sound), Is.EqualTo(Names("openMember")));
        }

        [Test]
        public void AHudsTriggeredSoundReachesOnlyItsWearerWhateverTheParcelsAllow()
        {
            SceneObjectPart hud = Worn(m_openMember, 31);
            UUID sound = UUID.Random(), limited = UUID.Random();

            hud.SendSound(sound, 1f, (byte)SoundFlags.None, true);
            hud.SendSoundLimited(limited, 1f, new Vector3(0f, 0f, 0f), new Vector3(256f, 256f, 100f));

            Assert.That(WhoHeardTriggered(sound), Is.EqualTo(Names("openMember")), "a HUD is its wearer's: no other avatar hears it, on open land or not");
            Assert.That(WhoHeardTriggered(limited), Is.EqualTo(Names("openMember")));
        }

        [Test]
        public void AHudsSoundIsMutedForItsWearerOnAParcelThatAllowsNoOnesSounds()
        {
            SceneObjectPart hud = Worn(m_quiet, 31);
            UUID sound = UUID.Random();

            hud.UpdateSound(sound, 1f, SoundFlags.None);

            Assert.That(WhoHeardAttached(sound), Is.Empty, "a script on an attachment is an avatar sound: the parcel's option mutes it, a HUD's too");
        }

        // ---- object sounds are not touched

        [Test]
        public void ASoundOfAnObjectThatIsNotWornIsHeardByEveryoneWhateverTheParcels()
        {
            // the parcel's "restrict gesture and object sounds to this parcel" bit is the viewer's and the region filters nothing by it
            m_world.Land.GetLandObject(200f, 100f).landData.Flags |= (uint)ParcelFlags.SoundLocal;
            SceneObjectPart prim = SceneUtil.RandomSOP("Speaker", 78000);
            prim.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(prim);
            m_world.Scene.AddNewSceneObject(group, false);
            group.AbsolutePosition = new Vector3(200f, 100f, 30f);
            UUID triggered = UUID.Random(), looped = UUID.Random();

            prim.SendSound(triggered, 1f, (byte)SoundFlags.None, true);
            prim.UpdateSound(looped, 1f, SoundFlags.Loop);
            prim.AdjustSoundGain(0.5);
            prim.PreloadSound(UUID.Random().ToString());

            Assert.That(WhoHeardTriggered(triggered), Is.EqualTo(m_all.Keys.OrderBy(n => n).ToList()), "the muted and the hidden avatars hear an object");
            Assert.That(WhoHeardAttached(looped), Is.EqualTo(m_all.Keys.OrderBy(n => n).ToList()));
            Assert.That(m_all.Values.All(a => a.Viewer.SoundGainChanges.Count == 1 && a.Viewer.PreloadedSounds.Count == 1), Is.True);
        }

        // ---- a looping sound in the object update

        private static bool LastUpdateWasWithoutSound(PrivacyWorld.Avatar listener, SceneObjectPart part)
        {
            lock (listener.Viewer.PrimitivesSent)
            {
                (object Part, PrimUpdateFlags Flags) last = listener.Viewer.PrimitiveUpdateFlags.Last(u => ReferenceEquals(u.Part, part));
                return (last.Flags & PrimUpdateFlags.WithoutSound) != 0;
            }
        }

        private static int Updates(PrivacyWorld.Avatar listener, SceneObjectPart part)
        {
            lock (listener.Viewer.PrimitivesSent)
                return listener.Viewer.PrimitiveUpdateFlags.Count(u => ReferenceEquals(u.Part, part));
        }

        private void IntroduceWearer(PrivacyWorld.Avatar wearer, params PrivacyWorld.Avatar[] listeners)
        {
            foreach (PrivacyWorld.Avatar listener in listeners)
                listener.Presence.SceneView.SendPresenceToUs(wearer.Presence);
        }

        private static void ForgetUpdates(PrivacyWorld.Avatar a)
        {
            lock (a.Viewer.PrimitivesSent)
            {
                a.Viewer.PrimitivesSent.Clear();
                a.Viewer.PrimitiveUpdateFlags.Clear();
            }
        }

        [Test]
        public void TheObjectUpdateOfALoopingAttachmentCarriesNoSoundForAListenerWhoMayNotHearItAndTheSoundForOthers()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);

            foreach (PrivacyWorld.Avatar a in new[] { m_openOther, m_quiet, m_groupOther })
                hat.SendFullUpdateToClient(a.Viewer, 0, PrimUpdateFlags.FullUpdate);

            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.True, "the quiet parcel allows no avatar sound: the update carries none (sound id zero)");
            Assert.That(LastUpdateWasWithoutSound(m_openOther, hat), Is.False);
            Assert.That(LastUpdateWasWithoutSound(m_groupOther, hat), Is.False, "a member's sound is allowed on the group parcel");
        }

        [Test]
        public void AnAttachmentWithNoLoopIsSentAsBefore()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.Sound = UUID.Zero;   // the test prim comes with a random sound

            hat.SendFullUpdateToClient(m_quiet.Viewer, 0, PrimUpdateFlags.FullUpdate);

            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.False, "nothing to leave out");
        }

        [Test]
        public void ALoopingObjectThatIsNotWornIsSentWithItsSoundToEveryone()
        {
            SceneObjectPart prim = SceneUtil.RandomSOP("Speaker", 79000);
            prim.OwnerID = UUID.Random();
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(prim), false);
            prim.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);

            prim.SendFullUpdateToClient(m_quiet.Viewer, 0, PrimUpdateFlags.FullUpdate);

            Assert.That(LastUpdateWasWithoutSound(m_quiet, prim), Is.False);
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithItsSoundWhenTheListenerWalksOutOfTheMutedParcel()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_openMember, m_quiet);
            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.True, "the first meeting sent it without");
            ForgetUpdates(m_quiet);

            m_world.MoveTo(m_quiet, new Vector3(210f, 128f, 30f));

            Assert.That(Updates(m_quiet, hat), Is.EqualTo(1), "sent again, once");
            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.False, "with its sound");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithoutItsSoundWhenTheListenerWalksIntoTheMutedParcel()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            m_world.MoveTo(m_quiet, new Vector3(210f, 128f, 30f));
            IntroduceWearer(m_openMember, m_quiet);
            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.False);
            ForgetUpdates(m_quiet);

            m_world.MoveTo(m_quiet, new Vector3(30f, 128f, 30f));

            Assert.That(Updates(m_quiet, hat), Is.EqualTo(1));
            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.True, "a viewer stops a loop whose object update carries no sound");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainToEveryListenerWhenItsWearerWalksOutOfTheMutedParcel()
        {
            SceneObjectPart hat = Worn(m_quiet);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_quiet, m_openOther, m_groupOther);
            Assert.That(LastUpdateWasWithoutSound(m_openOther, hat), Is.True, "the speaker's parcel allows no one");
            ForgetUpdates(m_openOther);
            ForgetUpdates(m_groupOther);

            m_world.MoveTo(m_quiet, new Vector3(210f, 128f, 30f));

            Assert.That(LastUpdateWasWithoutSound(m_openOther, hat), Is.False, "now the listener on open land may hear it");
            Assert.That(Updates(m_groupOther, hat), Is.EqualTo(0), "the group parcel's listener still may not hear it (the wearer is not a member): nothing changed for it, nothing is sent");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWhenTheParcelsOptionsChange()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_openMember, m_quiet);
            ForgetUpdates(m_quiet);

            ILandObject parcel = m_world.Land.GetLandObject(30f, 128f);
            LandData changed = parcel.landData.Copy();
            changed.AnyAVSounds = true;
            m_world.Land.UpdateLandObject(parcel.landData.LocalID, changed);

            Assert.That(Updates(m_quiet, hat), Is.EqualTo(1));
            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.False, "the land holder switched \"everyone\" on");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWhenTheWearerJoinsTheParcelsGroup()
        {
            SceneObjectPart hat = Worn(m_openOther);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_openOther, m_groupMember);
            Assert.That(LastUpdateWasWithoutSound(m_groupMember, hat), Is.True, "the group parcel plays members only and the wearer is not one");
            ForgetUpdates(m_groupMember);

            m_openOther.Viewer.MemberOfGroups.Add(GroupX);
            MembershipsChanged();

            Assert.That(Updates(m_groupMember, hat), Is.EqualTo(1));
            Assert.That(LastUpdateWasWithoutSound(m_groupMember, hat), Is.False);
        }

        [Test]
        public void ALoopingAttachmentIsNotSentAgainWhenNothingAboutHearingChanged()
        {
            SceneObjectPart hat = Worn(m_openMember);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_openMember, m_openOther, m_quiet);
            ForgetUpdates(m_openOther);
            ForgetUpdates(m_quiet);

            m_world.MoveTo(m_openOther, new Vector3(215f, 128f, 30f));   // from one open place to another
            MembershipsChanged();

            Assert.That(Updates(m_openOther, hat), Is.EqualTo(0));
            Assert.That(Updates(m_quiet, hat), Is.EqualTo(0));
        }

        [Test]
        public void ALoopingAttachmentIsShownWithItsSoundDecidedAtTheMomentItsWearerIsShownAgain()
        {
            SceneObjectPart hat = Worn(m_closedA);
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);

            m_world.MoveTo(m_closedA, new Vector3(210f, 100f, 30f));   // out of the closed parcel: the listener on the quiet parcel may see the wearer, and may not hear it

            Assert.That(LastUpdateWasWithoutSound(m_quiet, hat), Is.True);
            Assert.That(LastUpdateWasWithoutSound(m_openOther, hat), Is.False);
        }

        // ---- the land and the groups change who hears whom (review of the build)

        private void AbandonedOrReclaimed(Action<LandManagementModule, int, IClientAPI> act)
        {
            SceneObjectPart hat = Worn(m_groupMember);   // a member of the group the parcel plays sounds for, on that parcel
            hat.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop);
            IntroduceWearer(m_groupMember, m_groupOther);
            Assert.That(LastUpdateWasWithoutSound(m_groupOther, hat), Is.False, "setup: a member's sound is allowed on the group parcel");
            ForgetUpdates(m_groupOther);
            int epoch = (int)typeof(Scene).GetProperty("LandEpoch", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_world.Scene);

            ILandObject parcel = m_world.Land.GetLandObject(100f, 100f);
            act(m_world.Land, parcel.landData.LocalID, m_groupMember.Viewer);

            Assert.That((int)typeof(Scene).GetProperty("LandEpoch", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_world.Scene), Is.Not.EqualTo(epoch), "the land changed: the epoch of the zone records moved");
            Assert.That(parcel.landData.GroupID, Is.EqualTo(UUID.Zero), "setup: the parcel has no group now");
            Assert.That(Updates(m_groupOther, hat), Is.EqualTo(1), "the parcel plays members of its group only and has none: the loop is sent again, once");
            Assert.That(LastUpdateWasWithoutSound(m_groupOther, hat), Is.True, "without its sound");
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithoutItsSoundWhenTheParcelIsAbandoned()
        {
            AbandonedOrReclaimed((land, id, viewer) => land.handleParcelAbandonRequest(id, viewer));
        }

        [Test]
        public void ALoopingAttachmentIsSentAgainWithoutItsSoundWhenTheParcelIsReclaimed()
        {
            AbandonedOrReclaimed((land, id, viewer) => land.handleParcelReclaim(id, viewer));
        }
    }
}
