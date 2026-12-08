using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// "Stop Animating Me" (handoff brief 123 item B9b): a viewer takes back the animation permissions it gave. Firestorm sends <c>RevokePermissions</c> with the region's id as the object and the two animation
    /// permission bits (PERMISSION_TRIGGER_ANIMATION and PERMISSION_OVERRIDE_ANIMATIONS), after it stopped every animation and sent an <c>AgentAnimation</c> with a null animation to reset the overrides; its
    /// Animation Explorer sends an object's id. Only the avatar's own viewer can take back what the avatar gave, so the packet's agent and session must be the circuit's. The region clears the bits from every
    /// script that holds them from this avatar (an object named by the packet: that object only; the region's id: every object that is not worn by the avatar, as the wiki says), leaves every other bit and
    /// every other avatar's grants alone, stops what the revoked objects started on the avatar and takes away the overrides they set. No run_time_permissions event is posted (the wiki describes none): the
    /// permissions a script reads with llGetPermissions are the new ones at once.
    /// </summary>
    [TestFixture]
    public class RevokePermissionsTests
    {
        private const int TriggerAnimation = 0x10;
        private const int OverrideAnimations = 0x8000;
        private const int TakeControls = 0x4;
        private const int Attach = 0x20;

        private Scene m_scene;
        private readonly List<(UUID Item, string Name)> m_posted = new List<(UUID, string)>();
        private MockClientAPI m_client;
        private ScenePresence m_avatar;
        private ScenePresence m_other;
        private int m_localId = 92000;

        private sealed class Engine : IScriptModule
        {
            public Action<UUID, string> OnEvent = (id, name) => { };
            public string ScriptEngineName { get { return "recording"; } }
            public string Name { get { return "RecordingEngine"; } }
            public Type ReplaceableInterface { get { return null; } }
            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public bool PostScriptEvent(UUID itemID, string name, object[] args) { OnEvent(itemID, name); return true; }
            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
            public bool PostObjectEvent(uint localId, string name, object[] args) { return true; }
            public void DisableScriptTraces() { }
            public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
            public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public void Initialize(Halcyon.Configuration.IConfigSource source) { }
            public void AddRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void PostInitialize() { }
            public void Close() { }
        }

        [SetUp]
        public void SetUp()
        {
            AnimationTable.Load();
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "revoke");
            m_posted.Clear();
            m_scene.RegisterModuleInterface<IScriptModule>(new Engine { OnEvent = (id, name) => m_posted.Add((id, name)) });
            m_avatar = Avatar(out m_client);
            m_other = Avatar(out _);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ScenePresence Avatar(out MockClientAPI client)
        {
            UUID id = UUID.Random();
            client = new MockClientAPI { AgentId = id, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = (uint)m_localId++, IsChildAgent = false, Firstname = "Ani", Lastname = "Mate" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private sealed class Held
        {
            public SceneObjectGroup Group;
            public SceneObjectPart Part;
            public UUID[] Scripts;
        }

        /// <summary>An object with <paramref name="scripts"/> scripts that each hold <paramref name="mask"/> from <paramref name="granter"/>; worn by the granter when <paramref name="worn"/>.</summary>
        private Held Object(UUID granter, int mask, bool worn = false, int scripts = 1)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)m_localId++);
            host.OwnerID = worn ? granter : UUID.Random();
            m_scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Shape.PCode = (byte)PCode.Prim;
            if (worn)
                host.Shape.State = 6;   // an attachment point
            List<UUID> ids = new List<UUID>();
            for (int i = 0; i < scripts; i++)
            {
                UUID item = UUID.Random();
                ids.Add(item);
                host.Inventory.AddInventoryItem(new TaskInventoryItem
                {
                    ItemID = item, Name = "script" + i, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(),
                    PermsGranter = mask == 0 ? UUID.Zero : granter, PermsMask = mask,
                }, false, false);
            }

            return new Held { Group = host.ParentGroup, Part = host, Scripts = ids.ToArray() };
        }

        private static TaskInventoryItem Item(Held o, int script = 0)
        {
            lock (o.Part.TaskInventory)
                return o.Part.TaskInventory[o.Scripts[script]];
        }

        private static int Mask(Held o, int script = 0) { return Item(o, script).PermsMask; }

        private static UUID Granter(Held o, int script = 0) { return Item(o, script).PermsGranter; }

        private UUID RegionId { get { return m_scene.RegionInfo.RegionID; } }

        private const uint Both = (uint)(TriggerAnimation | OverrideAnimations);

        // ---- the packet: the right agent and session

        private LLClientView View(UUID agent, UUID session, List<(UUID Target, uint Mask)> raised)
        {
            LLClientView view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            typeof(LLClientView).GetField("m_agentId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, agent);
            typeof(LLClientView).GetField("m_sessionId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, session);
            view.OnRevokePermissions += (client, target, mask) => raised.Add((target, mask));
            return view;
        }

        private static RevokePermissionsPacket Packet(UUID agent, UUID session, UUID target, uint mask)
        {
            return new RevokePermissionsPacket
            {
                AgentData = new RevokePermissionsPacket.AgentDataBlock { AgentID = agent, SessionID = session },
                Data = new RevokePermissionsPacket.DataBlock { ObjectID = target, ObjectPermissions = mask },
            };
        }

        private static void Deliver(LLClientView view, Packet packet)
        {
            MethodInfo handler = typeof(LLClientView).GetMethod("HandleRevokePermissions", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(handler, Is.Not.Null, "the view handles the RevokePermissions message");
            handler.Invoke(view, new object[] { view, packet });
        }

        [Test]
        public void AMessageFromTheCircuitsAgentAndSessionIsPassedOn()
        {
            UUID agent = UUID.Random(), session = UUID.Random(), target = UUID.Random();
            List<(UUID, uint)> raised = new List<(UUID, uint)>();

            Deliver(View(agent, session, raised), Packet(agent, session, target, Both));

            Assert.That(raised, Is.EqualTo(new[] { (target, Both) }));
        }

        [Test]
        public void AMessageNamingAnotherAgentIsIgnored()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            List<(UUID, uint)> raised = new List<(UUID, uint)>();

            Deliver(View(agent, session, raised), Packet(UUID.Random(), session, UUID.Random(), Both));

            Assert.That(raised, Is.Empty, "a viewer cannot take back what another avatar gave");
        }

        [Test]
        public void AMessageWithAnotherSessionIsIgnored()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            List<(UUID, uint)> raised = new List<(UUID, uint)>();

            Deliver(View(agent, session, raised), Packet(agent, UUID.Random(), UUID.Random(), Both));

            Assert.That(raised, Is.Empty);
        }

        // ---- what the region does with it

        [Test]
        public void TheRegionsIdRevokesTheTwoBitsFromEveryScriptThatHoldsThemFromTheAvatar()
        {
            Held a = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations | TakeControls);
            Held b = Object(m_avatar.UUID, OverrideAnimations, scripts: 2);

            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(a), Is.EqualTo(TakeControls), "the other permissions stay");
            Assert.That(Granter(a), Is.EqualTo(m_avatar.UUID), "and with them the granter");
            Assert.That(Mask(b, 0), Is.Zero);
            Assert.That(Mask(b, 1), Is.Zero, "every script of the object");
            Assert.That(Granter(b, 0), Is.EqualTo(UUID.Zero), "no permission left, no granter");
        }

        [Test]
        public void TheRegionsIdLeavesAnObjectWornByTheAvatarAlone()
        {
            Held worn = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations, worn: true);

            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(worn), Is.EqualTo(TriggerAnimation | OverrideAnimations), "the wiki: Stop Animating Me releases the permissions of objects that are not attached to the granter");
        }

        [Test]
        public void AnObjectsIdRevokesFromThatObjectAndLeavesTheOthers()
        {
            Held target = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations | Attach);
            Held other = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(target.Part.UUID, Both);

            Assert.That(Mask(target), Is.EqualTo(Attach));
            Assert.That(Mask(other), Is.EqualTo(TriggerAnimation | OverrideAnimations), "the grants of the other objects are the avatar's to keep");
        }

        [Test]
        public void AnObjectsIdRevokesFromAWornObjectToo()
        {
            Held worn = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations, worn: true);

            m_client.RaiseRevokePermissions(worn.Part.UUID, Both);

            Assert.That(Mask(worn), Is.Zero, "named, it is revoked: the avatar asked for that object");
        }

        [Test]
        public void ThePermissionsAnotherAvatarGaveAreNotTheseAvatarsToTake()
        {
            Held theirs = Object(m_other.UUID, TriggerAnimation | OverrideAnimations);
            Held mine = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(RegionId, Both);
            m_client.RaiseRevokePermissions(theirs.Part.UUID, Both);

            Assert.That(Mask(theirs), Is.EqualTo(TriggerAnimation | OverrideAnimations), "by the region or by the object's id, the other avatar's grant is untouched");
            Assert.That(Granter(theirs), Is.EqualTo(m_other.UUID));
            Assert.That(Mask(mine), Is.Zero);
        }

        [Test]
        public void OnlyTheTwoAnimationBitsAreEverRevoked()
        {
            Held o = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations | TakeControls | Attach);

            m_client.RaiseRevokePermissions(RegionId, (uint)(TakeControls | Attach));
            Assert.That(Mask(o), Is.EqualTo(TriggerAnimation | OverrideAnimations | TakeControls | Attach), "a message with none of the supported bits changes nothing");

            m_client.RaiseRevokePermissions(RegionId, 0xFFFFFFFF);
            Assert.That(Mask(o), Is.EqualTo(TakeControls | Attach), "every bit asked for, the ones the region supports are taken and no other");
        }

        [Test]
        public void TheForceSitPermissionIsTakenByARevokeThatAsksForItAndLeftByStopAnimatingMe()
        {
            const int ForceSit = 0x20000;   // HAL_PERMISSION_FORCE_SIT (ADR scripting/0008 point 7)
            Held named = Object(m_avatar.UUID, TriggerAnimation | ForceSit);
            Held other = Object(m_avatar.UUID, TriggerAnimation | ForceSit);

            m_client.RaiseRevokePermissions(RegionId, Both);
            Assert.That(Mask(named), Is.EqualTo(ForceSit), "Stop Animating Me asks for the two animation bits only: the seat permission stays");
            Assert.That(Mask(other), Is.EqualTo(ForceSit));

            m_client.RaiseRevokePermissions(named.Part.UUID, 0xFFFFFFFF);
            Assert.That(Mask(named), Is.Zero, "a revoke of the object with every bit takes the seat permission too");
            Assert.That(Granter(named), Is.EqualTo(UUID.Zero));
            Assert.That(Mask(other), Is.EqualTo(ForceSit), "another object keeps what the avatar gave it");
        }

        [Test]
        public void OneBitAloneIsRevokedAlone()
        {
            Held o = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(RegionId, OverrideAnimations);

            Assert.That(Mask(o), Is.EqualTo(TriggerAnimation));
        }

        [Test]
        public void NoRunTimePermissionsEventIsPosted()
        {
            Held o = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(m_posted, Is.Empty, "the wiki describes the event as a grant's; nothing tells the script, llGetPermissions has the new answer at once");
            Assert.That(Mask(o), Is.Zero);
        }

        // ---- the animations and the overrides of the revoked objects

        [Test]
        public void TheAnimationsARevokedObjectStartedAreStoppedAndOthersKept()
        {
            Held target = Object(m_avatar.UUID, TriggerAnimation);
            Held other = Object(m_avatar.UUID, TriggerAnimation);
            UUID a = AnimationSet.Animations.AnimsUUID["DANCE1"], b = AnimationSet.Animations.AnimsUUID["DANCE2"], c = AnimationSet.Animations.AnimsUUID["DANCE3"];
            m_avatar.AddAnimation(a, target.Part.UUID);
            m_avatar.AddAnimation(b, other.Part.UUID);
            m_avatar.AddAnimation(c, UUID.Zero);   // the viewer's own

            m_client.RaiseRevokePermissions(target.Part.UUID, Both);

            Assert.That(m_avatar.GetAnimationArray(), Does.Not.Contain(a));
            Assert.That(m_avatar.GetAnimationArray(), Does.Contain(b).And.Contain(c));
        }

        [Test]
        public void TheOverridesARevokedObjectSetAreTakenAwayAndOthersKept()
        {
            Held target = Object(m_avatar.UUID, OverrideAnimations);
            Held other = Object(m_avatar.UUID, OverrideAnimations);
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", target.Part.UUID), Is.Empty);
            Assert.That(m_avatar.SetAnimationOverride("Running", AnimationSet.Animations.AnimsUUID["DANCE2"], "dance2", other.Part.UUID), Is.Empty);

            m_client.RaiseRevokePermissions(target.Part.UUID, Both);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("walk"), "the default is back");
            Assert.That(m_avatar.GetAnimationOverrideName("Running"), Is.EqualTo("dance2"));
        }

        [Test]
        public void AnObjectWithOnlyTheOtherBitRevokedKeepsItsOverrides()
        {
            Held target = Object(m_avatar.UUID, OverrideAnimations | TriggerAnimation);
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", target.Part.UUID), Is.Empty);

            m_client.RaiseRevokePermissions(target.Part.UUID, TriggerAnimation);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("dance1"), "the override bit was not revoked: its overrides stay");
        }

        [Test]
        public void ANullAnimationStopResetsTheOverridesOfObjectsNotWornAndKeepsTheWornOnes()
        {
            // the wiki: "Stop Animating Me" resets the overrides of an object that is not attached to the granter; a worn one's stay
            Held loose = Object(m_avatar.UUID, OverrideAnimations);
            Held worn = Object(m_avatar.UUID, OverrideAnimations, worn: true);
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", loose.Part.UUID), Is.Empty);
            Assert.That(m_avatar.SetAnimationOverride("Running", AnimationSet.Animations.AnimsUUID["DANCE2"], "dance2", worn.Part.UUID), Is.Empty);
            Assert.That(m_avatar.SetAnimationOverride("Standing", AnimationSet.Animations.AnimsUUID["DANCE3"], "dance3", UUID.Random()), Is.Empty);

            m_avatar.HandleStopAnim(m_client, UUID.Zero);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("walk"), "the loose object's override is reset");
            Assert.That(m_avatar.GetAnimationOverrideName("Running"), Is.EqualTo("dance2"), "the worn object's override stays");
            Assert.That(m_avatar.GetAnimationOverrideName("Standing"), Is.EqualTo("stand"), "an override of an object that is not in the region (not worn) is reset");
        }

        [Test]
        public void ANullAnimationStopKeepsTheOverridesOfAnObjectWornByThisAvatarOnlyNotAnotherAvatars()
        {
            Held wornByOther = Object(m_other.UUID, OverrideAnimations, worn: true);
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", wornByOther.Part.UUID), Is.Empty);

            m_avatar.HandleStopAnim(m_client, UUID.Zero);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("walk"), "an object another avatar wears is not attached to the granter");
        }

        [Test]
        public void TheRegionsIdRevokeKeepsTheOverridesOfAWornObjectToo()
        {
            Held loose = Object(m_avatar.UUID, OverrideAnimations);
            Held worn = Object(m_avatar.UUID, OverrideAnimations, worn: true);
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", loose.Part.UUID), Is.Empty);
            Assert.That(m_avatar.SetAnimationOverride("Running", AnimationSet.Animations.AnimsUUID["DANCE2"], "dance2", worn.Part.UUID), Is.Empty);

            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("walk"));
            Assert.That(m_avatar.GetAnimationOverrideName("Running"), Is.EqualTo("dance2"), "the worn object keeps its permission and its override");
            Assert.That(Mask(worn), Is.EqualTo(OverrideAnimations));
        }

        [Test]
        public void AStopOfARealAnimationResetsNoOverride()
        {
            Assert.That(m_avatar.SetAnimationOverride("Walking", AnimationSet.Animations.AnimsUUID["DANCE1"], "dance1", UUID.Random()), Is.Empty);

            m_avatar.HandleStopAnim(m_client, AnimationSet.Animations.AnimsUUID["DANCE3"]);

            Assert.That(m_avatar.GetAnimationOverrideName("Walking"), Is.EqualTo("dance1"));
        }

        [Test]
        public void ARevokeForAnUnknownObjectChangesNothing()
        {
            Held o = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(UUID.Random(), Both);

            Assert.That(Mask(o), Is.EqualTo(TriggerAnimation | OverrideAnimations));
        }

        // ---- the cost: one region-wide revoke a second for each avatar (the review of item B9b)

        private long m_clock = 5000000000L;

        private void UseAClock()
        {
            m_avatar.AnimationClock = () => m_clock;
            m_other.AnimationClock = () => m_clock;
        }

        [Test]
        public void ASecondRegionWideRevokeInsideASecondIsDropped()
        {
            UseAClock();
            m_client.RaiseRevokePermissions(RegionId, Both);
            Held later = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);   // granted after the first revoke

            m_clock += TimeSpan.TicksPerSecond / 2;
            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(later), Is.EqualTo(TriggerAnimation | OverrideAnimations), "a viewer sends one for each menu click: a second one inside the second is not worth a scan of the region");
        }

        [Test]
        public void ARegionWideRevokeAfterTheSecondIsDoneAgain()
        {
            UseAClock();
            m_client.RaiseRevokePermissions(RegionId, Both);
            Held later = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_clock += TimeSpan.TicksPerSecond;
            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(later), Is.Zero);
        }

        [Test]
        public void ARepeatedRegionWideRevokeScansOncePerSecond()
        {
            UseAClock();
            Held[] objects = new[] { Object(m_avatar.UUID, TriggerAnimation), Object(m_avatar.UUID, TriggerAnimation), Object(m_avatar.UUID, TriggerAnimation) };
            int scans = 0;
            for (int i = 0; i < 50; i++)
            {
                foreach (Held o in objects)
                    Item(o).PermsMask = TriggerAnimation;   // granted again, so that a scan is seen by what it takes
                m_clock += TimeSpan.TicksPerSecond / 100;
                m_client.RaiseRevokePermissions(RegionId, Both);
                if (Mask(objects[0]) == 0)
                    scans++;
            }

            Assert.That(scans, Is.EqualTo(1), "fifty revokes in half a second: one scan");
        }

        [Test]
        public void TheLimitIsEachAvatarsOwn()
        {
            UseAClock();
            Held mine = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);
            Held theirs = Object(m_other.UUID, TriggerAnimation | OverrideAnimations);
            MockClientAPI otherClient = (MockClientAPI)m_other.ControllingClient;

            m_client.RaiseRevokePermissions(RegionId, Both);
            otherClient.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(mine), Is.Zero);
            Assert.That(Mask(theirs), Is.Zero, "another avatar's revoke is not held back by this one's");
        }

        [Test]
        public void AnObjectsIdIsNeverLimited()
        {
            UseAClock();
            m_client.RaiseRevokePermissions(RegionId, Both);
            Held target = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(target.Part.UUID, Both);

            Assert.That(Mask(target), Is.Zero, "a revoke of one object is cheap and asked for by name");
        }

        [Test]
        public void ARevokeWithNoSupportedBitDoesNotUseUpTheSecond()
        {
            UseAClock();
            Held o = Object(m_avatar.UUID, TriggerAnimation | OverrideAnimations);

            m_client.RaiseRevokePermissions(RegionId, (uint)TakeControls);
            m_client.RaiseRevokePermissions(RegionId, Both);

            Assert.That(Mask(o), Is.Zero);
        }
    }
}
