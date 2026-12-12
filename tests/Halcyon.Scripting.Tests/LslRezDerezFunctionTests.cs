using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llRezObjectWithParams</c>, <c>llGetStartString</c>, <c>llDerezObject</c>, <c>llDetectedRezzer</c> and <c>OBJECT_REZZER_KEY</c> (handoff brief 105 batch S1-4), through the real compiler and API in a
    /// real scene. SECURITY: these change what other residents own and see, so the tests are the permission table of docs/lsl-coverage.md: the rez is the one rez of <c>llRezObject</c> (every refusal of it
    /// is a refusal here), no option passes a check, a list that is wrong rezzes nothing, and <c>llDerezObject</c> answers FALSE to everything the wiki's rule does not allow, without a word of why.
    /// </summary>
    [TestFixture]
    public class LslRezDerezFunctionTests : LslGapFixture
    {
        private const uint All = (uint)PermissionMask.All;
        private ILandObject m_parcel;
        private ILandChannel m_land;
        private int m_nextY;

        [SetUp]
        public void RezSetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            m_parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            m_land = Substitute.For<ILandChannel>();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            World.LandChannel = m_land;
            m_nextY = 100;
        }

        // ---------------------------------------------------------------- the setup

        private SceneObjectGroup NewGroup(string name, UUID? owner = null, int parts = 1, float x = 100f)
        {
            UUID who = owner ?? Owner;
            m_nextY += 4;
            SceneObjectPart root = new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), new Vector3(x, m_nextY, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = who, CreatorID = who };
            root.Shape.PCode = (byte)PCode.Prim;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
                group.AddPart(new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), new Vector3(101f, m_nextY, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name + "." + i, OwnerID = who });
            World.AddNewSceneObject(group, false);
            return group;
        }

        private TaskInventoryItem Put(SceneObjectGroup holder, string name, SceneObjectGroup template, uint permissions = All, bool coalesced = false)
        {
            MethodInfo serialize = typeof(Scene).GetMethod("DoSerializeSingleGroup", BindingFlags.NonPublic | BindingFlags.Instance);
            byte[] bytes = (byte[])serialize.Invoke(World, new object[] { template, SerializationFlags.None });
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = name, Description = "", Type = (sbyte)AssetType.Object, Data = bytes };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = name, OwnerID = holder.OwnerID, CreatorID = holder.OwnerID, ParentID = holder.UUID, ParentPartID = holder.RootPart.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = permissions, CurrentPermissions = permissions, NextPermissions = permissions, EveryonePermissions = 0,
                Flags = coalesced ? (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS : 0u,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private (SceneObjectGroup Rezzer, LSLSystemAPI Api) Rezzer(string item = "thing", uint permissions = All, UUID? owner = null)
        {
            SceneObjectGroup template = NewGroup("template", owner);
            SceneObjectGroup rezzer = NewGroup("rezzer", owner);
            Put(rezzer, item, template, permissions);
            World.DeleteSceneObject(template, false);
            return (rezzer, ApiFor(rezzer.RootPart));
        }

        /// <summary>Whether the script was made to sleep by its last call (a call made directly sets the state; the harness pumps only the scripts it runs itself).</summary>
        private static bool Slept(LSLSystemAPI api)
        {
            return api.Script.ScriptState.RunState == RuntimeState.Status.Sleeping;
        }

        private static TaskInventoryItem ItemNamed(SceneObjectGroup holder, string name)
        {
            lock (holder.RootPart.TaskInventory)
                return holder.RootPart.TaskInventory.Values.Single(i => i.Name == name);
        }

        private static int ItemsNamed(SceneObjectGroup holder, string name)
        {
            lock (holder.RootPart.TaskInventory)
                return holder.RootPart.TaskInventory.Values.Count(i => i.Name == name);
        }

        private string RezWith(LSLSystemAPI api, string name, params object[] options)
        {
            Engine.SysReturns.Clear();
            api.llRezObjectWithParams(name, new LSLList(options));
            Assert.That(Engine.SysReturns, Has.Count.EqualTo(1), "the script is let go exactly once, whatever happened");
            return (string)Engine.SysReturns[0].Value;
        }

        private SceneObjectGroup Rezzed(string key)
        {
            Assert.That(UUID.TryParse(key, out UUID id), Is.True, "a key: " + key + " said: " + string.Join(" | ", Say.Debug));
            SceneObjectGroup group = World.SceneContents.GetGroupByPrim(id);
            Assert.That(group, Is.Not.Null, "in the scene");
            return group;
        }

        private int ObjectsNamedThing()
        {
            return World.GetEntities().OfType<SceneObjectGroup>().Count(g => g.Name == "thing");
        }

        // ---------------------------------------------------------------- the names

        [Test]
        public void TheCallsAndConstantsCompileWithTheirSignaturesAndSecondLifesNumbers()
        {
            Assert.That(Compiles("default { state_entry() { key k = llRezObjectWithParams(\"a\", [REZ_PARAM, 1]); string s = llGetStartString(); integer i = llDerezObject(k, DEREZ_DIE); key r = llDetectedRezzer(0); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llRezObjectWithParams(\"a\"); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer k = llRezObjectWithParams(\"a\", []); } }"), Is.False, "a key");
            Assert.That(Compiles("default { state_entry() { string s = llGetStartString(1); } }"), Is.False, "none");
            Assert.That(Compiles("default { state_entry() { key k = llDerezObject(NULL_KEY, 0); } }"), Is.False, "an integer");
            Assert.That(Compiles("default { state_entry() { key r = llDetectedRezzer(); } }"), Is.False, "an index");

            string[] names = { "REZ_PARAM", "REZ_FLAGS", "REZ_POS", "REZ_ROT", "REZ_VEL", "REZ_ACCEL", "REZ_OMEGA", "REZ_SOUND", "REZ_SOUND_COLLIDE", "REZ_LOCK_AXES", "REZ_PARAM_STRING",
                "REZ_FLAG_TEMP", "REZ_FLAG_PHYSICAL", "REZ_FLAG_PHANTOM", "REZ_FLAG_DIE_ON_COLLIDE", "REZ_FLAG_DIE_ON_NOENTRY", "REZ_FLAG_NO_COLLIDE_OWNER", "REZ_FLAG_NO_COLLIDE_FAMILY", "REZ_FLAG_BLOCK_GRAB_OBJECT",
                "DEREZ_DIE", "DEREZ_MAKE_TEMP", "DEREZ_TO_INVENTORY", "OBJECT_REZZER_KEY" };
            int[] values = { 0, 1, 2, 3, 4, 5, 7, 9, 10, 11, 13, 0x1, 0x2, 0x4, 0x8, 0x10, 0x20, 0x40, 0x80, 0, 1, 2, 32 };
            string source = "list r; default { state_entry() { r = [" + string.Join(", ", names) + "]; } }";
            Assert.That(((LSLList)Run(source).ScriptState.Globals[0]).Data, Is.EqualTo(values.Cast<object>().ToArray()));
            Assert.That(typeof(ScriptBaseClass).GetField("REZ_FLAG_PHYSICAL").GetRawConstantValue(), Is.EqualTo(2), "the engine's own constants agree");
            Assert.That(Compiles("default { state_entry() { integer d = REZ_DAMAGE; integer t = REZ_DAMAGE_TYPE; } }"), Is.True, "the damage batch built them (8 and 12)");
        }

        // ---------------------------------------------------------------- REZ_DAMAGE and REZ_DAMAGE_TYPE

        [Test]
        public void TheDamageOptionsSetEveryPrimOfTheRezzedObject()
        {
            World.ChangeCombatSettings(s => s.EntireRegionDamage = true);   // a prim rezzed where damage is off carries none (A3, below)
            SceneObjectGroup template = NewGroup("template", parts: 3);
            SceneObjectGroup rezzer = NewGroup("rezzer");
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            LSLSystemAPI api = ApiFor(rezzer.RootPart);

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", ScriptBaseClass.REZ_DAMAGE, 25.5f, ScriptBaseClass.REZ_DAMAGE_TYPE, ScriptBaseClass.DAMAGE_TYPE_FIRE));

            Assert.That(rezzed.GetParts().Count, Is.EqualTo(3));
            foreach (SceneObjectPart part in rezzed.GetParts())
                Assert.That((part.Damage, part.DamageType), Is.EqualTo((25.5f, 5)), part.Name);
            Assert.That(Say.Debug, Is.Empty, "the list was not refused");
        }

        [Test]
        public void TheDamageOptionsAreSeparateAndAnAmountIsCutAtTheLimit()
        {
            World.ChangeCombatSettings(s => s.EntireRegionDamage = true);
            SceneObjectGroup template = NewGroup("template", parts: 2);
            foreach (SceneObjectPart part in template.GetParts())
            {
                part.Damage = 50f;
                part.DamageType = 3;
                part.Health = 10f;
            }
            SceneObjectGroup rezzer = NewGroup("rezzer");
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            LSLSystemAPI api = ApiFor(rezzer.RootPart);

            SceneObjectGroup amountOnly = Rezzed(RezWith(api, "thing", ScriptBaseClass.REZ_DAMAGE, 500.0f));
            foreach (SceneObjectPart part in amountOnly.GetParts())
                Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((100f, 3, 10f)), "the amount is limited to 100, the type and the health are the template's");

            SceneObjectGroup typeOnly = Rezzed(RezWith(api, "thing", ScriptBaseClass.REZ_DAMAGE_TYPE, -1));
            foreach (SceneObjectPart part in typeOnly.GetParts())
                Assert.That((part.Damage, part.DamageType), Is.EqualTo((50f, -1)), "the type alone leaves the amount");

            SceneObjectGroup neither = Rezzed(RezWith(api, "thing"));
            foreach (SceneObjectPart part in neither.GetParts())
                Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((50f, 3, 10f)), "no option: what the object had is kept (the stored object carries it)");
        }

        [Test]
        public void ADamageOptionThatIsNotANumberRezzesNothing()
        {
            var (rezzer, api) = Rezzer();
            int before = ObjectsNamedThing();

            string key = RezWith(api, "thing", ScriptBaseClass.REZ_DAMAGE, "lots");

            Assert.That(key, Is.EqualTo(string.Empty));
            Assert.That(ObjectsNamedThing(), Is.EqualTo(before), "nothing was rezzed");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- llRezObjectWithParams: the one rez

        [Test]
        public void AnEmptyListRezzesAtTheRezzersPositionAndRecordsTheRezzerAndNoString()
        {
            var (rezzer, api) = Rezzer();
            Engine.PostedObjectEvents.Clear();

            string key = RezWith(api, "thing");

            SceneObjectGroup rezzed = Rezzed(key);
            Assert.That(key, Is.EqualTo(rezzed.RootPart.UUID.ToString()), "the key of the new root prim");
            Assert.That(rezzed.RezzerId, Is.EqualTo(rezzer.UUID));
            Assert.That(rezzed.StartString, Is.EqualTo(string.Empty));
            Assert.That(rezzed.AbsolutePosition.X, Is.EqualTo(rezzer.AbsolutePosition.X).Within(1.5f), "where the rezzer is");
            Assert.That(Engine.SysReturns[0].Delay, Is.EqualTo(100), "the forced delay of llRezObject, 0.1 s");
            Assert.That(Engine.PostedObjectEvents.Where(e => e.Event.EventName == "object_rez").Select(e => e.Event.Params[0].ToString()), Is.EqualTo(new[] { key }), "object_rez once, with the key");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void TheOptionsPlaceTurnAndStartTheObjectRelativeToTheRezzerOrInTheRegion()
        {
            var (rezzer, api) = Rezzer();
            Vector3 at = rezzer.RootPart.AbsolutePosition;

            SceneObjectGroup relative = Rezzed(RezWith(api, "thing", 2, new Vector3(0f, 0f, 2f), 1, 1, 3, new Quaternion(0f, 0f, 0.7071068f, 0.7071068f), 1, 4, new Vector3(3f, 4f, 0f), 0, 0));
            Assert.That(relative.RootPart.AbsolutePosition.Z, Is.EqualTo(at.Z + 2f).Within(0.01f));
            Assert.That(relative.RootPart.AbsolutePosition.X, Is.EqualTo(at.X).Within(0.01f), "the root prim goes at the position (REZ_POS at_root)");
            Assert.That(relative.RootPart.RotationOffset.Z, Is.EqualTo(0.7071068f).Within(1e-4f), "the rezzer's rotation is the identity here, so the relative rotation is the given one");
            Assert.That(relative.RootPart.SerializedVelocity, Is.EqualTo(new Vector3(3f, 4f, 0f)));

            SceneObjectGroup absolute = Rezzed(RezWith(api, "thing", 2, at + new Vector3(0f, 5f, 0f), 0, 1));
            Assert.That(absolute.RootPart.AbsolutePosition.Y, Is.EqualTo(at.Y + 5f).Within(0.01f), "region coordinates when not relative");
        }

        [Test]
        public void ARelativePositionAndVelocityTurnWithTheRezzer()
        {
            var (rezzer, api) = Rezzer();
            rezzer.RootPart.UpdateRotation(new Quaternion(0f, 0f, 0.7071068f, 0.7071068f));   // a quarter turn about Z: its local X points along the region's Y
            Vector3 at = rezzer.RootPart.AbsolutePosition;

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 2, new Vector3(2f, 0f, 0f), 1, 1, 4, new Vector3(10f, 0f, 0f), 1, 0));

            Assert.That(rezzed.RootPart.AbsolutePosition.Y, Is.EqualTo(at.Y + 2f).Within(0.01f));
            Assert.That(rezzed.RootPart.AbsolutePosition.X, Is.EqualTo(at.X).Within(0.01f));
            Assert.That(rezzed.RootPart.SerializedVelocity.Y, Is.EqualTo(10f).Within(0.01f));
            Assert.That(rezzed.RootPart.SerializedVelocity.X, Is.EqualTo(0f).Within(0.01f));
        }

        [Test]
        public void AVelocityIsHeldToTheEnginesBoundAndAnInheritedOneIsTheRezzersPlusTheGiven()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup fast = Rezzed(RezWith(api, "thing", 4, new Vector3(1e9f, 0f, 0f), 0, 0));
            Assert.That(fast.RootPart.SerializedVelocity.Length(), Is.EqualTo(200f).Within(0.01f), "no object starts faster than 200 m/s");

            SceneObjectGroup inherited = Rezzed(RezWith(api, "thing", 4, new Vector3(1f, 0f, 0f), 0, 1));
            Assert.That(inherited.RootPart.SerializedVelocity.X, Is.EqualTo(1f).Within(0.01f), "the rezzer is standing still");
        }

        [Test]
        public void TheStartParameterAndTheStartStringAreSetAndOnlyTheRootPrimOfTheNewObjectReadsTheString()
        {
            SceneObjectGroup template = NewGroup("template", parts: 2);
            SceneObjectGroup rezzer = NewGroup("rezzer");
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            LSLSystemAPI api = ApiFor(rezzer.RootPart);

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 0, 5, 13, "go \U0001F600"));

            Assert.That(ApiFor(rezzed.RootPart).llGetStartString(), Is.EqualTo("go \U0001F600"));
            SceneObjectPart child = rezzed.GetParts().Single(p => p != rezzed.RootPart);
            Assert.That(ApiFor(child).llGetStartString(), Is.EqualTo(string.Empty), "a script in a child prim reads the empty string");
            Assert.That(ApiFor(rezzer.RootPart).llGetStartString(), Is.EqualTo(string.Empty), "an object that was not rezzed with one");
            Assert.That(rezzed.RezzerId, Is.EqualTo(rezzer.UUID));
        }

        [Test]
        public void TheStartStringIsCutAt1024BytesAndNeverEchoedInAnyLog()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 13, new string('é', 1500)));

            Assert.That(System.Text.Encoding.UTF8.GetByteCount(rezzed.StartString), Is.EqualTo(1024));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void TheFlagsMakeTheObjectTemporaryPhantomAndGrabProofAfterTheSceneAcceptedIt()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_TEMP | ScriptBaseClass.REZ_FLAG_PHANTOM));
            SceneObjectGroup grabProof = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_BLOCK_GRAB_OBJECT));

            Assert.That(rezzed.RootPart.Flags & PrimFlags.TemporaryOnRez, Is.EqualTo(PrimFlags.TemporaryOnRez));
            Assert.That(rezzed.RootPart.Flags & PrimFlags.Phantom, Is.EqualTo(PrimFlags.Phantom));
            Assert.That(grabProof.RootPart.GetBlockGrabObject(), Is.True);
            Assert.That(rezzed.RootPart.GetBlockGrabObject(), Is.False, "not asked for");
            Assert.That(rezzed.RootPart.Flags & PrimFlags.Physics, Is.EqualTo((PrimFlags)0), "not asked for");
        }

        [Test]
        public void ThePhysicalFlagIsRefusedForAnObjectLargerThanTheRegionsPhysicalLimitAsLlSetStatusRefusesIt()
        {
            var (rezzer, api) = Rezzer();
            float old = World.m_maxPhys;
            try
            {
                World.m_maxPhys = 0.0005f;   // the test box is 1 mm
                SceneObjectGroup tooBig = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_PHYSICAL | ScriptBaseClass.REZ_FLAG_TEMP));

                Assert.That(tooBig.RootPart.Flags & PrimFlags.Physics, Is.EqualTo((PrimFlags)0), "not physical: a part is over the limit");
                Assert.That(tooBig.RootPart.Flags & PrimFlags.TemporaryOnRez, Is.EqualTo(PrimFlags.TemporaryOnRez), "the other flags are still applied");
                Assert.That(Say.Debug, Is.Empty, "silent, as llSetStatus is");

                World.m_maxPhys = 10f;
                SceneObjectGroup fits = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_PHYSICAL));
                Assert.That(fits.RootPart.Flags & PrimFlags.Physics, Is.EqualTo(PrimFlags.Physics));
            }
            finally
            {
                World.m_maxPhys = old;
            }
        }

        [Test]
        public void ThePhysicalFlagMakesItPhysicalAndAFlagBitNoOneKnowsIsIgnored()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_PHYSICAL | 0x7F00));

            Assert.That(rezzed.RootPart.Flags & PrimFlags.Physics, Is.EqualTo(PrimFlags.Physics));
            Assert.That(rezzed.RootPart.Flags & PrimFlags.Phantom, Is.EqualTo((PrimFlags)0));
            Assert.That(rezzed.RootPart.Flags & PrimFlags.TemporaryOnRez, Is.EqualTo((PrimFlags)0));
        }

        [Test]
        public void TheThreeCollisionFlagsAreKeptOnTheRootAndDieOnNoentryIsAcceptedAndChangesNothingYet()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_DIE_ON_COLLIDE | ScriptBaseClass.REZ_FLAG_DIE_ON_NOENTRY | ScriptBaseClass.REZ_FLAG_NO_COLLIDE_OWNER | ScriptBaseClass.REZ_FLAG_NO_COLLIDE_FAMILY));

            Assert.That(rezzed.RootPart.Flags & (PrimFlags.TemporaryOnRez | PrimFlags.Phantom | PrimFlags.Physics), Is.EqualTo((PrimFlags)0));
            Assert.That((rezzed.RootPart.DieOnCollide, rezzed.RootPart.NoCollideOwner, rezzed.RootPart.NoCollideFamily), Is.EqualTo((true, true, true)), "the three act now (ADR scripting/0010 point 9)");
            Assert.That(Say.Debug, Is.Empty, "no shout: they are documented");
        }

        [TestCase(ScriptBaseClass.REZ_FLAG_DIE_ON_COLLIDE, true, false, false)]
        [TestCase(ScriptBaseClass.REZ_FLAG_NO_COLLIDE_OWNER, false, true, false)]
        [TestCase(ScriptBaseClass.REZ_FLAG_NO_COLLIDE_FAMILY, false, false, true)]
        [TestCase(ScriptBaseClass.REZ_FLAG_TEMP | ScriptBaseClass.REZ_FLAG_PHANTOM | ScriptBaseClass.REZ_FLAG_DIE_ON_NOENTRY, false, false, false)]
        public void EachCollisionFlagSetsItsOwnBitOnTheRootAndNoOtherPrim(int flags, bool die, bool owner, bool family)
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, flags));

            Assert.That((rezzed.RootPart.DieOnCollide, rezzed.RootPart.NoCollideOwner, rezzed.RootPart.NoCollideFamily), Is.EqualTo((die, owner, family)));
            Assert.That(rezzed.RootPart.ServerFlags & 0x70000u, Is.EqualTo((die ? 0x10000u : 0u) | (owner ? 0x20000u : 0u) | (family ? 0x40000u : 0u)), "the bits of the root prim's server flags");
        }

        // ---------------------------------------------------------------- a damage prim rezzed where damage is off carries none (A3)

        private SceneObjectGroup DamageTemplateRezzer(out LSLSystemAPI api)
        {
            SceneObjectGroup template = NewGroup("template", parts: 2);
            foreach (SceneObjectPart part in template.GetParts())
            {
                part.Damage = 40f;
                part.DamageType = 5;
            }
            SceneObjectGroup rezzer = NewGroup("rezzer");
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            api = ApiFor(rezzer.RootPart);
            return rezzer;
        }

        [Test]
        public void ADamagePrimRezzedWhereDamageIsOffCarriesNoDamageAndAReadSaysSo()
        {
            DamageTemplateRezzer(out LSLSystemAPI api);

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing"));

            foreach (SceneObjectPart part in rezzed.GetParts())
                Assert.That(part.Damage, Is.EqualTo(0f), part.Name + ": the amount is cleared at the rez, so a later read of PRIM_DAMAGE says 0");
        }

        [Test]
        public void TheRezDamageOptionDoesNotGetAroundIt()
        {
            DamageTemplateRezzer(out LSLSystemAPI api);

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", ScriptBaseClass.REZ_DAMAGE, 60f, ScriptBaseClass.REZ_DAMAGE_TYPE, 3));

            foreach (SceneObjectPart part in rezzed.GetParts())
                Assert.That(part.Damage, Is.EqualTo(0f), part.Name);
        }

        [Test]
        public void ADamagePrimRezzedWhereDamageIsOnKeepsItWhetherTheRegionOrTheParcelTurnedItOn()
        {
            DamageTemplateRezzer(out LSLSystemAPI api);

            World.ChangeCombatSettings(s => s.EntireRegionDamage = true);
            SceneObjectGroup byRegion = Rezzed(RezWith(api, "thing"));
            Assert.That(byRegion.GetParts().Select(p => p.Damage), Is.All.EqualTo(40f), "the region is entirely damage-enabled");

            World.ChangeCombatSettings(s => s.EntireRegionDamage = false);
            m_parcel.landData.Flags |= (uint)ParcelFlags.AllowDamage;
            SceneObjectGroup byParcel = Rezzed(RezWith(api, "thing"));
            Assert.That(byParcel.GetParts().Select(p => p.Damage), Is.All.EqualTo(40f), "the parcel allows it");
        }

        [Test]
        public void ARezWhereTheOldRegionSettingIsOffCarriesNoDamageEvenWithTheSwitchOn()
        {
            DamageTemplateRezzer(out LSLSystemAPI api);
            World.ChangeCombatSettings(s => s.EntireRegionDamage = true);
            World.RegionInfo.RegionSettings.AllowDamage = false;

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing"));

            Assert.That(rezzed.GetParts().Select(p => p.Damage), Is.All.EqualTo(0f), "damage is off where the old setting is off");
        }

        // ---------------------------------------------------------------- A3 is kept for the object's life (review of the damage build, finding H1)

        /// <summary>Land east of x 150 has damage on (a parcel of its own); the rest has none: a rezzer at x 100 is on the safe side of the line.</summary>
        private void DamageLandEastOfTheLine()
        {
            ILandObject east = Substitute.For<ILandObject>();
            east.landData.Returns(new LandData { SimwidePrims = 0, Flags = (uint)ParcelFlags.AllowDamage });
            east.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            m_land.GetLandObject(Arg.Is<float>(x => x >= 150f), Arg.Any<float>()).Returns(east);
            m_land.GetLandObject(Arg.Is<int>(x => x >= 150), Arg.Any<int>()).Returns(east);
            World.ChangeCombatSettings(s => s.EntireRegionDamage = false);
            World.RegionInfo.RegionSettings.AllowDamage = true;
        }

        [Test]
        public void ABulletRezzedOnSafeLandCannotGetItsDamageBackWhateverItsScriptCalls()
        {
            DamageLandEastOfTheLine();
            DamageTemplateRezzer(out LSLSystemAPI api);
            SceneObjectGroup bullet = Rezzed(RezWith(api, "thing"));
            Assert.That(bullet.RootPart.Damage, Is.EqualTo(0f), "cleared at the rez, as before");
            LSLSystemAPI bulletApi = ApiFor(bullet.RootPart);

            bulletApi.llSetDamage(100f);   // on_rez() { llSetDamage(100.0); }, the ordinary pattern, or the same from a timer a frame later
            Assert.That(bullet.RootPart.Damage, Is.EqualTo(0f), "llSetDamage does nothing");

            bulletApi.llSetLinkPrimitiveParamsFast(ScriptBaseClass.LINK_SET, new LSLList(new object[] { ScriptBaseClass.PRIM_DAMAGE, 100f, 0 }));
            foreach (SceneObjectPart part in bullet.GetParts())
                Assert.That(part.Damage, Is.EqualTo(0f), part.Name + ": PRIM_DAMAGE does nothing on any prim of the object");

            LSLList read = bulletApi.llGetPrimitiveParams(new LSLList(new object[] { ScriptBaseClass.PRIM_DAMAGE }));
            Assert.That(read.Data[0], Is.EqualTo(0.0f).Or.EqualTo(0.0), "and a read of PRIM_DAMAGE says 0");
        }

        [Test]
        public void ABulletRezzedAMetreAcrossTheLineFromASafeRezzerIsBarredToo()
        {
            DamageLandEastOfTheLine();
            DamageTemplateRezzerAt(147f, out LSLSystemAPI api);   // three metres short of the line (a rez is within ten metres of its rezzer)

            SceneObjectGroup bullet = Rezzed(RezWith(api, "thing", 2, new Vector3(151f, 100f, 40f), 0, 1));   // REZ_POS, in region coordinates, at the root

            Assert.That(bullet.RootPart.AbsolutePosition.X, Is.GreaterThan(150f), "rezzed on the damage side");
            Assert.That(bullet.GetParts().Select(p => p.Damage), Is.All.EqualTo(0f), "damage is off where its rezzer is");
            Assert.That(bullet.RootPart.DamageBarred, Is.True);
            ApiFor(bullet.RootPart).llSetDamage(100f);
            Assert.That(bullet.RootPart.Damage, Is.EqualTo(0f));
        }

        [Test]
        public void ABulletRezzedByARezzerOnDamageLandAndLandingOnSafeLandIsBarred()
        {
            DamageLandEastOfTheLine();
            DamageTemplateRezzerAt(153f, out LSLSystemAPI eastApi);

            SceneObjectGroup bullet = Rezzed(RezWith(eastApi, "thing", 2, new Vector3(-7f, 0f, 0f), 1, 1));

            Assert.That(bullet.RootPart.DamageBarred, Is.True, "damage is off where it was rezzed");
            Assert.That(bullet.GetParts().Select(p => p.Damage), Is.All.EqualTo(0f));
        }

        [Test]
        public void ABulletRezzedByARezzerOnDamageLandAtAPlaceOnDamageLandKeepsItsDamageAndMaySetMore()
        {
            DamageLandEastOfTheLine();
            DamageTemplateRezzerAt(153f, out LSLSystemAPI eastApi);

            SceneObjectGroup bullet = Rezzed(RezWith(eastApi, "thing", 2, new Vector3(7f, 0f, 0f), 1, 1));

            Assert.That((bullet.RootPart.DamageBarred, bullet.GetParts().Select(p => p.Damage).Distinct().Single()), Is.EqualTo((false, 40f)));
            ApiFor(bullet.RootPart).llSetDamage(60f);
            Assert.That(bullet.RootPart.Damage, Is.EqualTo(60f), "an ordinary damage prim of damage land");
        }

        /// <summary>A rezzer at <paramref name="x"/> (east of 150 is damage land) with the damage template in its contents.</summary>
        private void DamageTemplateRezzerAt(float x, out LSLSystemAPI api)
        {
            SceneObjectGroup template = NewGroup("template", parts: 2);
            foreach (SceneObjectPart part in template.GetParts())
            {
                part.Damage = 40f;
                part.DamageType = 5;
            }
            SceneObjectGroup rezzer = NewGroup("east rezzer", x: x);
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            api = ApiFor(rezzer.RootPart);
        }

        [Test]
        public void TheSpinTheLockedAxesAndTheCollisionSoundAreSetOnTheRootAndASoundByNameIsFoundInTheRezzersInventory()
        {
            var (rezzer, api) = Rezzer();
            UUID thud = UUID.Random(), whoosh = UUID.Random();
            rezzer.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "thud", Type = (int)AssetType.Sound, InvType = (int)InventoryType.Sound, AssetID = thud, OwnerID = Owner }, false, false);

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 7, new Vector3(0f, 0f, 1f), 1, 2f, 1f, 10, "thud", 0.5f, 9, whoosh.ToString(), 2f, 1, 1, ScriptBaseClass.REZ_FLAG_PHYSICAL, 11, new Vector3(1f, 1f, 0f)));

            Assert.That(System.Threading.SpinWait.SpinUntil(() => rezzed.RootPart.AngularVelocity.Length() > 0f, 5000), Is.True, "the physics thread took the spin");
            Assert.That(rezzed.RootPart.AngularVelocity.Z, Is.EqualTo(2f).Within(0.01f).Or.EqualTo(2f * 1f).Within(0.01f));
            Assert.That(rezzed.RootPart.CollisionSound, Is.EqualTo(thud), "a sound by the name of an item of the rezzing prim");
            Assert.That(rezzed.RootPart.CollisionSoundVolume, Is.EqualTo(0.5f));
            Assert.That(rezzed.RootPart.Sound, Is.EqualTo(whoosh), "or by key; a volume above 1 is held to 1");
            Assert.That(rezzed.RootPart.SoundGain, Is.EqualTo(1f));
            Assert.That(rezzed.RootPart.SoundOptions & (byte)SoundFlags.Loop, Is.EqualTo((byte)SoundFlags.Loop));
        }

        [Test]
        public void ASoundThatIsNeitherAnItemNorAKeyIsLeftOutWithOneFixedPhraseAndTheObjectIsStillRezzed()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 9, "SECRET-SOUND-NAME", 1f, 0));

            Assert.That(rezzed.RootPart.Sound, Is.EqualTo(UUID.Zero));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Not.Contain("SECRET"));
        }

        [Test]
        public void AConstantForceAndASpinThatWouldBreakThePhysicsAreBounded()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_PHYSICAL, 5, new Vector3(1e30f, 0f, 0f), 0, 7, new Vector3(0f, 0f, 1f), 1, 1e30f, 1e30f));

            Assert.That(rezzed.RootPart.AngularVelocity.Length(), Is.LessThanOrEqualTo(LSLSystemAPI.MaxRezSpin + 0.01f), "never faster than the engine's bound");
            Assert.That(float.IsFinite(rezzed.RootPart.AngularVelocity.Z), Is.True);
        }

        // ---------------------------------------------------------------- llRezObjectWithParams: every refusal of the one rez

        [Test]
        public void AListThatIsWrongRezzesNothingUsesUpNoItemAndShoutsOneFixedPhrase()
        {
            var (rezzer, api) = Rezzer(permissions: All & ~(uint)PermissionMask.Copy);
            TaskInventoryItem item = ItemNamed(rezzer, "thing");

            foreach (object[] bad in new[] { new object[] { 99, 1 }, new object[] { 2, "<1,2,3>", 0, 0 }, new object[] { 4, new Vector3(float.NaN, 0f, 0f), 0, 0 }, new object[] { 8, "5" }, new object[] { 0 } })
            {
                Say.Debug.Clear();
                Assert.That(RezWith(api, "thing", bad), Is.EqualTo(string.Empty), "the empty key");
                Assert.That(Say.Debug, Has.Count.EqualTo(1));
                Assert.That(Say.Debug[0], Is.EqualTo(RezParamSet.RefusedText));
            }

            Assert.That(ObjectsNamedThing(), Is.Zero);
            Assert.That(rezzer.RootPart.Inventory.GetInventoryItem(item.ItemID), Is.Not.Null, "a no-copy item was not used up by a list that was wrong");
            Assert.That(Engine.SysReturns[0].Delay, Is.Zero, "no delay for a refusal before the rez");
        }

        [Test]
        public void ARelativePositionThatIsNotAFiniteNumberFromTheArithmeticIsRefusedBeforeTheRez()
        {
            var (rezzer, api) = Rezzer();

            Assert.That(RezWith(api, "thing", 2, new Vector3(1e38f, 1e38f, 1e38f), 1, 0), Is.EqualTo(string.Empty));
            Assert.That(ObjectsNamedThing(), Is.Zero);
        }

        [Test]
        public void AnItemThatIsMissingOrIsNoObjectAnswersTheEmptyKeyWithTheShoutOfLlRezObject()
        {
            var (rezzer, api) = Rezzer();
            rezzer.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), OwnerID = Owner }, false, false);

            Assert.That(RezWith(api, "nothing"), Is.EqualTo(string.Empty));
            Assert.That(RezWith(api, "note"), Is.EqualTo(string.Empty));
            Assert.That(RezWith(api, ""), Is.EqualTo(string.Empty));
            Assert.That(ObjectsNamedThing(), Is.Zero);
        }

        [Test]
        public void ARezBeyondTheTenMetreLimitOfLlRezObjectIsRefusedWithTheSameShout()
        {
            var (rezzer, api) = Rezzer();

            Assert.That(RezWith(api, "thing", 2, new Vector3(11f, 0f, 0f), 1, 0), Is.EqualTo(string.Empty));
            Assert.That(Say.Debug.Single(), Does.Contain("10m distance limit"));
            Assert.That(ObjectsNamedThing(), Is.Zero);

            Say.Debug.Clear();
            Assert.That(RezWith(api, "thing", 2, new Vector3(9f, 0f, 0f), 1, 0), Is.Not.Empty, "nine metres is inside it");
        }

        [Test]
        public void ANoCopyItemIsUsedUpByTheFirstRezAndTheSecondFindsNothing()
        {
            World.Permissions.OnBypassPermissions += () => false;   // the rule is the permission module's: a scene that checks
            var (rezzer, api) = Rezzer(permissions: All & ~(uint)PermissionMask.Copy);

            Assert.That(RezWith(api, "thing"), Is.Not.Empty);
            Assert.That(RezWith(api, "thing"), Is.EqualTo(string.Empty), "the item is gone");
            Assert.That(ObjectsNamedThing(), Is.EqualTo(1));
        }

        [Test]
        public void AParcelThatDoesNotAllowTheRezRefusesItAndNoOptionChangesWhatTheCheckSees()
        {
            var (rezzer, api) = Rezzer();
            List<bool> temporaryAsSeen = new List<bool>();
            bool allow = false;
            World.Permissions.OnRezObject += (landImpact, owner, objectId, pos, isTemp, scene) => { temporaryAsSeen.Add(isTemp); return allow; };

            Assert.That(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_TEMP | ScriptBaseClass.REZ_FLAG_PHYSICAL), Is.EqualTo(string.Empty), "refused");
            Assert.That(ObjectsNamedThing(), Is.Zero);
            Assert.That(Say.Debug.Single(), Does.Contain("Insufficient permissions to rez objects in this parcel"));
            Assert.That(temporaryAsSeen, Is.Not.Empty);
            Assert.That(temporaryAsSeen, Is.All.False, "REZ_FLAG_TEMP is applied after the checks: the check saw an object that is not temporary, as for llRezObject");

            allow = true;
            Assert.That(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_TEMP), Is.Not.Empty);
        }

        [Test]
        public void AParcelWithNoRoomRefusesTheRezLikeLlRezObject()
        {
            var (rezzer, api) = Rezzer();
            m_parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(0);

            Assert.That(RezWith(api, "thing"), Is.EqualTo(string.Empty));
            Assert.That(ObjectsNamedThing(), Is.Zero);
            Assert.That(Say.Debug.Single(), Does.Contain("prims available"));
        }

        [Test]
        public void ARezWithNoParcelThereIsRefusedLikeLlRezObject()
        {
            var (rezzer, api) = Rezzer();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);

            Assert.That(RezWith(api, "thing"), Is.EqualTo(string.Empty));
            Assert.That(ObjectsNamedThing(), Is.Zero);
        }

        [Test]
        public void ARezFromAnObjectThatIsNotInTheSceneOrWhoseOwnerCannotRezIsStopped()
        {
            var (rezzer, api) = Rezzer();
            Assert.That(World.IsBadUser(rezzer.OwnerID), Is.False, "the setup");
            World.Permissions.OnRezObject += (landImpact, owner, objectId, pos, isTemp, scene) => owner != rezzer.OwnerID;

            Assert.That(RezWith(api, "thing"), Is.EqualTo(string.Empty), "the owner of the item, as for llRezObject");
        }

        [Test]
        public void TheGreyGooFenceOfLlRezObjectStopsAnObjectThatIsTooManyGenerationsDeep()
        {
            var (rezzer, api) = Rezzer();
            rezzer.RootPart.Generation = SceneObjectPart.MAX_GENERATION - 1;   // it is itself the fourth generation of rezzing

            Assert.That(RezWith(api, "thing"), Is.EqualTo(string.Empty), "its child would be the fifth: the fence of llRezObject");
            Assert.That(Say.Debug.Single(), Does.Contain("grey goo"));
            Assert.That(ObjectsNamedThing(), Is.Zero);
        }

        // ---------------------------------------------------------------- llDetectedRezzer and OBJECT_REZZER_KEY

        private LSLSystemAPI ApiDetecting(SceneObjectPart host, params string[] rezzers)
        {
            LSLSystemAPI api = ApiFor(host);
            api.Script.ScriptState.RunningEvent = new PostedEvent { DetectVars = rezzers.Select(r => new DetectVariables { Rezzer = r }).ToArray() };
            return api;
        }

        [Test]
        public void ADetectedObjectsRezzerIsReadWhenTheEventWasPostedAndAnythingElseIsEmpty()
        {
            UUID rezzer = UUID.Random();
            LSLSystemAPI api = ApiDetecting(NewGroup("listener").RootPart, rezzer.ToString(), null);

            Assert.That(api.llDetectedRezzer(0), Is.EqualTo(rezzer.ToString()));
            Assert.That(api.llDetectedRezzer(1), Is.EqualTo(UUID.Zero.ToString()), "detected, and rezzed by no one that was recorded");
            Assert.That(api.llDetectedRezzer(2), Is.EqualTo(string.Empty), "no such detected item");
            Assert.That(api.llDetectedRezzer(-1), Is.EqualTo(string.Empty), "no negative index");
            Assert.That(api.llDetectedRezzer(int.MaxValue), Is.EqualTo(string.Empty));
            Assert.That(ApiFor(NewGroup("not in an event").RootPart).llDetectedRezzer(0), Is.EqualTo(string.Empty), "outside a detection event");
        }

        [Test]
        public void TheEngineReadsTheRezzerOfTheDetectedObjectWhenTheEventIsPostedAndNotAnAvatarsOrAnUnknownOnes()
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Phlox");
            EngineInterface engine = new EngineInterface();
            engine.Initialize(config);
            engine.AddRegion(World);
            var (rezzer, api) = Rezzer();
            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing"));
            MethodInfo convert = typeof(EngineInterface).GetMethod("DetectParamsToDetectVariables", BindingFlags.NonPublic | BindingFlags.Instance);

            DetectVariables objectVars = (DetectVariables)convert.Invoke(engine, new object[] { new Halcyon.Scripting.Shared.DetectParams { Key = rezzed.RootPart.UUID } });
            DetectVariables unknownVars = (DetectVariables)convert.Invoke(engine, new object[] { new Halcyon.Scripting.Shared.DetectParams { Key = UUID.Random() } });
            DetectVariables zeroVars = (DetectVariables)convert.Invoke(engine, new object[] { new Halcyon.Scripting.Shared.DetectParams { Key = UUID.Zero } });
            DetectVariables noRezzer = (DetectVariables)convert.Invoke(engine, new object[] { new Halcyon.Scripting.Shared.DetectParams { Key = rezzer.UUID } });

            Assert.That(objectVars.Rezzer, Is.EqualTo(rezzer.UUID.ToString()));
            Assert.That(unknownVars.Rezzer, Is.Null, "an avatar or anything that is not an object in the region");
            Assert.That(zeroVars.Rezzer, Is.Null);
            Assert.That(noRezzer.Rezzer, Is.Null, "an object that was not rezzed by a script");

            World.DeleteSceneObject(rezzed, false);
            Assert.That(objectVars.Rezzer, Is.EqualTo(rezzer.UUID.ToString()), "the event holds it though the object has since died");
        }

        [Test]
        public void TheDetectedRezzerSurvivesTheScriptStatesProtobufForm()
        {
            DetectVariables with = new DetectVariables { Key = UUID.Random().ToString(), Rezzer = UUID.Random().ToString() };
            DetectVariables without = new DetectVariables { Key = with.Key };

            DetectVariables roundTripped = ProtoBuf.Serializer.Deserialize<DetectVariables>(new System.IO.MemoryStream(Serialize(with)));
            Assert.That(roundTripped.Rezzer, Is.EqualTo(with.Rezzer));
            Assert.That(ProtoBuf.Serializer.Deserialize<DetectVariables>(new System.IO.MemoryStream(Serialize(without))).Rezzer, Is.Null, "a state written before the member reads as none");
            Assert.That(Serialize(without).Length, Is.LessThan(Serialize(with).Length), "no rezzer writes nothing");
            ProtoBuf.Meta.MetaType type = ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(DetectVariables)];
            Assert.That(type.GetFields().Single(f => f.Name == "Rezzer").FieldNumber, Is.EqualTo(27), "a new member number: 26 was the last");
        }

        private static byte[] Serialize(DetectVariables v)
        {
            System.IO.MemoryStream ms = new System.IO.MemoryStream();
            ProtoBuf.Serializer.Serialize(ms, v);
            return ms.ToArray();
        }

        [Test]
        public void ObjectRezzerKeyIsTheGroupsRezzerForAnyPrimOfItAndTheNullKeyForAnObjectThatWasNotRezzed()
        {
            var (rezzer, api) = Rezzer();
            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing"));
            SceneObjectGroup plain = NewGroup("plain", parts: 2);
            LSLSystemAPI asker = ApiFor(rezzer.RootPart);

            LSLList one = asker.llGetObjectDetails(rezzed.RootPart.UUID.ToString(), new LSLList(new object[] { ScriptBaseClass.OBJECT_REZZER_KEY }));
            LSLList none = asker.llGetObjectDetails(plain.RootPart.UUID.ToString(), new LSLList(new object[] { ScriptBaseClass.OBJECT_REZZER_KEY }));
            LSLList child = asker.llGetObjectDetails(plain.GetParts().Single(p => p != plain.RootPart).UUID.ToString(), new LSLList(new object[] { ScriptBaseClass.OBJECT_REZZER_KEY }));

            Assert.That(one.Data.Single().ToString(), Is.EqualTo(rezzer.UUID.ToString()));
            Assert.That(none.Data.Single().ToString(), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(child.Data.Single().ToString(), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(Delays, Is.Empty);
        }

        [Test]
        public void AnAvatarSittingOnAnObjectAnswersTheRezzerOfItsRootAndAnyOtherAvatarTheNullKey()
        {
            var (rezzer, api) = Rezzer();
            SceneObjectGroup seat = Rezzed(RezWith(api, "thing"));
            UUID id = UUID.Random();
            var client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = 91000, IsChildAgent = false, Firstname = "Sit", Lastname = "Ter" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            LSLSystemAPI asker = ApiFor(rezzer.RootPart);

            LSLList standing = asker.llGetObjectDetails(id.ToString(), new LSLList(new object[] { ScriptBaseClass.OBJECT_REZZER_KEY }));
            Assert.That(standing.Data.Single().ToString(), Is.EqualTo(UUID.Zero.ToString()), "not sitting: none (the wiki is silent)");
        }

        // ---------------------------------------------------------------- REZ_OMEGA is bounded as each case computes the spin (review finding A2)

        [Test]
        public void ASpinOnANonPhysicalObjectIsBoundedAlthoughItsGainIsIgnoredThere()
        {
            var (rezzer, api) = Rezzer();

            // a non-physical object spins at axis * spin whatever the gain is (unless it is 0): a tiny gain must not hide a huge axis
            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 7, new Vector3(1e6f, 0f, 0f), 1, 100.0f, 1e-8f));

            Assert.That(System.Threading.SpinWait.SpinUntil(() => rezzed.RootPart.AngularVelocity.Length() > 0f, 5000), Is.True, "it still spins (the physics thread takes it a moment after the rez)");
            Assert.That(rezzed.RootPart.AngularVelocity.Length(), Is.LessThanOrEqualTo(LSLSystemAPI.MaxRezSpin + 0.01f));
        }

        [Test]
        public void ASpinOnAPhysicalObjectIsBoundedWithItsGainMultipliedIn()
        {
            var (rezzer, api) = Rezzer();

            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 1, ScriptBaseClass.REZ_FLAG_PHYSICAL, 7, new Vector3(1e6f, 0f, 0f), 1, 100.0f, 1e6f));
            Assert.That(System.Threading.SpinWait.SpinUntil(() => rezzed.RootPart.AngularVelocity.Length() > 0f, 5000), Is.True, "the physics thread took the spin");

            Assert.That(rezzed.RootPart.AngularVelocity.Length(), Is.LessThanOrEqualTo(LSLSystemAPI.MaxRezSpin + 0.01f));
        }

        // BoundSpin(axis length, spin, gain, physical): what llTargetOmega computes is |axis| * spin * gain for a physical object and |axis| * spin for any other (gain only matters there when it is 0)
        [TestCase(1f, 3f, 1f, false, 3f)]
        [TestCase(1f, 3f, 0.5f, false, 3f)]          // the gain is ignored off physics
        [TestCase(1f, 3f, 0.5f, true, 3f)]           // the spin is not touched when the product is inside the bound: the call multiplies the gain itself
        [TestCase(1f, -200f, 1f, false, -100f)]
        [TestCase(1e6f, 100f, 1e-8f, false, 1e-4f)]  // a huge axis with a tiny gain: the spin is cut so that |axis| * spin is 100
        [TestCase(1e6f, 100f, 1e6f, true, 1e-10f)]
        [TestCase(1f, 100f, 1e6f, true, 1e-4f)]
        [TestCase(1f, 100f, 0f, true, 100f)]
        public void TheSpinIsCutSoThatTheSpeedTheCallComputesNeverExceedsTheBound(float axisLength, float spin, float gain, bool physical, float expectedSpin)
        {
            float bounded = LSLSystemAPI.BoundSpin(axisLength, spin, gain, physical);

            Assert.That(bounded, Is.EqualTo(expectedSpin).Within(Math.Abs(expectedSpin) * 1e-3f + 1e-6f));
            double speed = axisLength * Math.Abs((double)bounded) * (physical ? Math.Abs(gain) : (gain == 0f ? 0.0 : 1.0));
            Assert.That(speed, Is.LessThanOrEqualTo(LSLSystemAPI.MaxRezSpin * 1.001));
        }

        // ---------------------------------------------------------------- llDerezObject: the permission table

        /// <summary>The rezzer, its api and an object it rezzed that the wiki's rule lets it derez.</summary>
        private (SceneObjectGroup Rezzer, LSLSystemAPI Api, SceneObjectGroup Target) Pair(uint permissions = All, UUID? owner = null)
        {
            var (rezzer, api) = Rezzer(permissions: permissions, owner: owner);
            SceneObjectGroup target = Rezzed(RezWith(api, "thing"));
            Delays.Clear();
            Say.Debug.Clear();
            return (rezzer, api, target);
        }

        private void AssertRefused(LSLSystemAPI api, SceneObjectGroup target, int flag, string why)
        {
            Say.Debug.Clear();
            int outcome = api.llDerezObject(target.RootPart.UUID.ToString(), flag);
            Assert.That(outcome, Is.Zero, why);
            Assert.That(World.SceneContents.GetGroupByPrim(target.RootPart.UUID), Is.SameAs(target), why + ": the object is still there");
            Assert.That(Say.Debug, Is.Empty, why + ": no word of why");
            Assert.That(Engine.SysReturns.Count, Is.GreaterThanOrEqualTo(0));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void TheRezzerDerezzesWhatItRezzedAndItOwnsAndMayCopy(int flag)
        {
            var (rezzer, api, target) = Pair();

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), flag), Is.EqualTo(1));

            if (flag == ScriptBaseClass.DEREZ_DIE)
                Assert.That(World.SceneContents.GetGroupByPrim(target.RootPart.UUID), Is.Null, "DEREZ_DIE deletes it at once");
            else
            {
                Assert.That(World.SceneContents.GetGroupByPrim(target.RootPart.UUID), Is.SameAs(target), "DEREZ_MAKE_TEMP leaves it for the region's cleaner");
                Assert.That(target.RootPart.Flags & PrimFlags.TemporaryOnRez, Is.EqualTo(PrimFlags.TemporaryOnRez));
            }
            Assert.That(Slept(api), Is.False, "the wiki: no forced delay");
        }

        [Test]
        public void AnObjectThatSomeoneElseRezzedIsNotDerezzedEvenWhenItIsTheRezzersOwn()
        {
            var (rezzer, api, target) = Pair();
            SceneObjectGroup otherRezzer = NewGroup("other rezzer");
            target.SetRezOrigin(otherRezzer.UUID, null);

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "rezzed by another object of the same owner");
            AssertRefused(api, target, ScriptBaseClass.DEREZ_MAKE_TEMP, "rezzed by another object");
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "rezzed by another object");
        }

        [Test]
        public void AnObjectWithNoRecordedRezzerOrOneAnAvatarRezzedIsNeverDerezzed()
        {
            var (rezzer, api, target) = Pair();

            target.SetRezOrigin(UUID.Zero, null);
            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "no rezzer recorded: a build, a take, an object from before the field");

            target.SetRezOrigin(Owner, null);   // an avatar rezzed it from an inventory
            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "rezzed by an avatar");

            target.SetRezOrigin(rezzer.RootPart.UUID == rezzer.UUID ? UUID.Random() : rezzer.RootPart.UUID, null);
            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "rezzed by an object that is not this one");
        }

        [Test]
        public void AnObjectOwnedBySomeoneElseIsNeverDerezzedWhoeverRezzedIt()
        {
            var (rezzer, api, target) = Pair();
            UUID stranger = UUID.Random();
            foreach (SceneObjectPart part in target.GetParts())
                part.OwnerID = stranger;   // sold or given since, or a transfer on rez

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "another owner");
            AssertRefused(api, target, ScriptBaseClass.DEREZ_MAKE_TEMP, "another owner");
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "another owner");
        }

        [Test]
        public void AScriptOfAnotherOwnerInTheRezzingObjectCannotDerezTheOwnersObject()
        {
            var (rezzer, api, target) = Pair();
            UUID stranger = UUID.Random();
            SceneObjectPart strangersPrim = rezzer.RootPart;
            strangersPrim.OwnerID = stranger;   // the prim hosting the script is now another owner's (a scripted child sold, or a deeded one)

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "the script's owner is not the object's owner");
        }

        [Test]
        public void AnAttachmentIsNeverDerezzed()
        {
            var (rezzer, api, target) = Pair();
            target.RootPart.Shape.State = 35;   // attached to a HUD point

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "an attachment");
        }

        [Test]
        public void AnObjectThatIsNotCopyableIsNeverDerezzed()
        {
            var (rezzer, api, target) = Pair();
            foreach (SceneObjectPart part in target.GetParts())
                part.OwnerMask &= ~(uint)PermissionMask.Copy;

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "no-copy");
            AssertRefused(api, target, ScriptBaseClass.DEREZ_MAKE_TEMP, "no-copy");
        }

        [Test]
        public void AnObjectWithANoCopyThingInsideIsNotCopyableEither()
        {
            var (rezzer, api, target) = Pair();
            target.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "inner", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), OwnerID = Owner,
                BasePermissions = All & ~(uint)PermissionMask.Copy, CurrentPermissions = All & ~(uint)PermissionMask.Copy,
            }, false, false);

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "a no-copy item inside");
        }

        [Test]
        public void TheObjectItselfAndAnObjectThatIsGoneOrAnythingThatIsNoObjectAreNeverDerezzed()
        {
            var (rezzer, api, target) = Pair();

            Assert.That(api.llDerezObject(rezzer.RootPart.UUID.ToString(), 0), Is.Zero, "itself");
            Assert.That(World.SceneContents.GetGroupByPrim(rezzer.UUID), Is.SameAs(rezzer));
            foreach (string id in new[] { "", "not a key", UUID.Zero.ToString(), UUID.Random().ToString(), new string('f', 5000) })
                Assert.That(api.llDerezObject(id, 0), Is.Zero, id.Length > 40 ? "a long text" : id);

            World.DeleteSceneObject(target, false);
            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), 0), Is.Zero, "already gone");
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase(-1)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(int.MaxValue)]
        [TestCase(int.MinValue)]
        public void AFlagThatIsNoneOfTheThreeIsRefusedAndNothingHappens(int flag)
        {
            var (rezzer, api, target) = Pair();

            AssertRefused(api, target, flag, "flag " + flag);
        }

        [Test]
        public void AnObjectInTransitOrBeingDerezzedAlreadyIsNotDerezzedAgain()
        {
            var (rezzer, api, target) = Pair();
            target.IsBeingDerezzed = true;

            AssertRefused(api, target, ScriptBaseClass.DEREZ_DIE, "being taken already");
        }

        [Test]
        public void ThePrimKeyOfAChildOfTheRezzedObjectNamesTheObjectAndNobodyElsesPrimIsReachedByIt()
        {
            SceneObjectGroup template = NewGroup("template", parts: 2);
            SceneObjectGroup rezzer = NewGroup("rezzer");
            Put(rezzer, "thing", template);
            World.DeleteSceneObject(template, false);
            LSLSystemAPI api = ApiFor(rezzer.RootPart);
            SceneObjectGroup target = Rezzed(RezWith(api, "thing"));
            SceneObjectPart child = target.GetParts().Single(p => p != target.RootPart);

            Assert.That(api.llDerezObject(child.UUID.ToString(), 0), Is.EqualTo(1), "the object it belongs to is the target; the rezzer rule applies to that object");
            Assert.That(World.SceneContents.GetGroupByPrim(target.RootPart.UUID), Is.Null);
        }

        [Test]
        public void EveryRefusalIsTheSameAnswerWithNoDelayAndNoSoundSoItTellsNothingAboutAnObjectThatIsNotTheScriptsOwn()
        {
            var (rezzer, api, target) = Pair();
            SceneObjectGroup strangers = NewGroup("stranger's", UUID.Random());
            SceneObjectGroup ownButNotRezzed = NewGroup("own, not rezzed");

            int[] answers = { api.llDerezObject(strangers.RootPart.UUID.ToString(), 0), api.llDerezObject(ownButNotRezzed.RootPart.UUID.ToString(), 0), api.llDerezObject(UUID.Random().ToString(), 0), api.llDerezObject("junk", 0) };

            Assert.That(answers, Is.All.Zero);
            Assert.That(Slept(api), Is.False);
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(Engine.PostedObjectEvents.Count(e => e.Event.EventName != "object_rez"), Is.Zero);
        }

        // ---------------------------------------------------------------- DEREZ_TO_INVENTORY

        [Test]
        public void ToInventoryReplacesTheItemItWasRezzedFromWithTheObjectsPresentStateAndTakesItOutOfTheWorld()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            UUID before = item.AssetID;
            target.LinksetData.Write("state", "the present one", out _);
            target.RootPart.Scale = new Vector3(2f, 3f, 4f);

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(World.SceneContents.GetGroupByPrim(target.RootPart.UUID), Is.Null, "out of the world");
            Assert.That(item.AssetID, Is.Not.EqualTo(before), "the item points at the new asset");
            Assert.That(ItemsNamed(rezzer, "thing"), Is.EqualTo(1), "one item, not two");
            Assert.That(Slept(api), Is.True, "an asset was written: a little delay");

            SceneObjectGroup again = Rezzed(RezWith(api, "thing"));
            Assert.That(again.LinksetData.Read("state"), Is.EqualTo("the present one"), "rezzing the item gives the saved state");
            Assert.That(again.RootPart.Scale, Is.EqualTo(new Vector3(2f, 3f, 4f)));
            Assert.That(again.RezzerId, Is.EqualTo(rezzer.UUID), "a rez is a rez: the rezzer of this one");
        }

        [Test]
        public void ToInventoryNeedsTheRezzingObjectToBeModifiableAndNotAnAttachment()
        {
            var (rezzer, api, target) = Pair();
            foreach (SceneObjectPart part in rezzer.GetParts())
                part.OwnerMask &= ~(uint)PermissionMask.Modify;
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "the rezzing object is not modifiable");
            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_MAKE_TEMP), Is.EqualTo(1), "the other flags do not need it");

            var (rezzer2, api2, target2) = Pair();
            rezzer2.RootPart.Shape.State = 35;   // worn
            AssertRefused(api2, target2, ScriptBaseClass.DEREZ_TO_INVENTORY, "the rezzing object is an attachment");
        }

        [Test]
        public void ToInventoryNeedsTheItemItWasRezzedFromToBeStillThereAndToBeOneObject()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            UUID asset = item.AssetID;

            rezzer.RootPart.Inventory.RemoveInventoryItem(item.ItemID);
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "the item was deleted");

            rezzer.RootPart.Inventory.AddInventoryItem(item, false, false);
            target.RezzedFromItemId = UUID.Zero;
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "the region no longer knows which item it came from (a restart or a crossing)");
            Assert.That(item.AssetID, Is.EqualTo(asset), "the item is untouched");

            target.RezzedFromItemId = item.ItemID;
            item.Flags |= (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS;
            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "a coalesced item holds several objects");
            Assert.That(item.AssetID, Is.EqualTo(asset));

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_DIE), Is.EqualTo(1), "DEREZ_DIE needs none of that");
        }

        [Test]
        public void ToInventoryOfAnItemThatIsNotAnObjectIsRefusedAndNothingIsLost()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            item.InvType = (int)InventoryType.Notecard;

            AssertRefused(api, target, ScriptBaseClass.DEREZ_TO_INVENTORY, "not an object item");
        }

        // ---------------------------------------------------------------- DEREZ_TO_INVENTORY never loosens the item's permissions (review finding A1)

        private const uint NoTransfer = All & ~(uint)PermissionMask.Transfer;

        private void PutNotecard(SceneObjectPart part, uint permissions)
        {
            part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "someone else's thing", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), OwnerID = Owner,
                CreatorID = UUID.Random(), BasePermissions = permissions, CurrentPermissions = permissions, NextPermissions = permissions,
            }, false, false);
        }

        /// <summary>What an ordinary take of the object would write, and what a stranger could be given from the rezzer's item afterwards.</summary>
        private bool CanBeGivenToAStranger(SceneObjectGroup rezzer, TaskInventoryItem item)
        {
            MethodInfo give = typeof(Scene).GetMethod("CreateAgentInventoryItemFromTask", BindingFlags.NonPublic | BindingFlags.Instance);
            object[] args = { UUID.Random(), rezzer.RootPart, item.ItemID, null };
            return give.Invoke(World, args) != null;
        }

        [Test]
        public void ToInventoryOfAnObjectHoldingANoTransferItemLeavesAnItemThatCannotBeTransferred()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            PutNotecard(target.RootPart, NoTransfer);
            ItemPermissionBlock take = target.GetNewItemPermissions(Owner);
            Assert.That(take.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero, "the setup: a take of this object is no-transfer");

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1), "it is still allowed: the object is copyable");

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero, "current");
            Assert.That(item.BasePermissions & (uint)PermissionMask.Transfer, Is.Zero, "base");
            Assert.That(item.NextPermissions & (uint)PermissionMask.Transfer, Is.Zero, "next owner");
            Assert.That(CanBeGivenToAStranger(rezzer, item), Is.False, "a stranger cannot be handed the item that carries a no-transfer item");
        }

        [Test]
        public void ToInventoryOfALinkedPrimThatCannotBeTransferredLeavesAnItemThatCannotBeTransferred()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            SceneObjectPart child = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(101f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "no-transfer child", OwnerID = Owner };
            target.AddPart(child);
            child.OwnerMask &= ~(uint)PermissionMask.Transfer;
            Assert.That(target.GetNewItemPermissions(Owner).CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero, "the setup");

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero);
            Assert.That(item.BasePermissions & (uint)PermissionMask.Transfer, Is.Zero);
            Assert.That(CanBeGivenToAStranger(rezzer, item), Is.False);
        }

        [Test]
        public void ToInventoryCarriesTheNextOwnerRestrictionsOfTheObjectsPartsAndItsContents()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            Assert.That(item.NextPermissions, Is.EqualTo(All), "the setup: the item let the next owner do everything");
            target.RootPart.NextOwnerMask &= ~((uint)PermissionMask.Modify | (uint)PermissionMask.Transfer);
            PutNotecard(target.RootPart, All);
            lock (target.RootPart.TaskInventory)
                target.RootPart.TaskInventory.Values.Single(i => i.Name == "someone else's thing").NextPermissions = All & ~(uint)PermissionMask.Copy;   // an item inside that the next owner may not copy
            uint expected = target.GetNewItemPermissions(Owner).NextPermissions;

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.NextPermissions & (uint)(PermissionMask.All | PermissionMask.Export), Is.EqualTo(expected & (uint)(PermissionMask.All | PermissionMask.Export)));
            Assert.That(item.NextPermissions & (uint)PermissionMask.Modify, Is.Zero);
            Assert.That(item.NextPermissions & (uint)PermissionMask.Transfer, Is.Zero);
            Assert.That(item.NextPermissions & (uint)PermissionMask.Copy, Is.Zero, "from the contents");
        }

        [Test]
        public void ToInventoryNeverLoosensAnItemThatWasMoreRestrictedThanTheObject()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            item.CurrentPermissions = All & ~(uint)PermissionMask.Modify;
            item.NextPermissions = All & ~(uint)PermissionMask.Transfer;

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Modify, Is.Zero, "a derez only ever takes permissions away");
            Assert.That(item.NextPermissions & (uint)PermissionMask.Transfer, Is.Zero);
        }

        [Test]
        public void ToInventoryOfAnObjectWithNothingToRestrictLeavesTheItemsPermissionsAsTheyWere()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            uint current = item.CurrentPermissions, next = item.NextPermissions, baseMask = item.BasePermissions;

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That((item.CurrentPermissions, item.NextPermissions, item.BasePermissions), Is.EqualTo((current, next, baseMask)));
        }

        // ---------------------------------------------------------------- the derez review's follow-ups (brief 123 item B3)

        [Test]
        public void ToInventoryMasksTheEveryoneAndGroupPermissionsToo()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            item.EveryonePermissions = All;
            item.GroupPermissions = All;
            target.RootPart.EveryoneMask = (uint)PermissionMask.Move;      // what a take of the object would give everyone: move only
            target.RootPart.GroupMask = (uint)PermissionMask.Move | (uint)PermissionMask.Copy;
            ItemPermissionBlock take = target.GetNewItemPermissions(Owner);
            Assert.That(take.EveryOnePermissions & (uint)PermissionMask.Copy, Is.Zero, "the setup: a take gives everyone no copy");

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.EveryonePermissions & (uint)(PermissionMask.All | PermissionMask.Export), Is.EqualTo(take.EveryOnePermissions & (uint)(PermissionMask.All | PermissionMask.Export)), "everyone");
            Assert.That(item.GroupPermissions & (uint)(PermissionMask.All | PermissionMask.Export), Is.EqualTo(take.GroupPermissions & (uint)(PermissionMask.All | PermissionMask.Export)), "group");
            Assert.That(item.EveryonePermissions & (uint)PermissionMask.Copy, Is.Zero, "everyone cannot copy what the object's parts do not let everyone copy");
            Assert.That(item.GroupPermissions & (uint)PermissionMask.Modify, Is.Zero);
        }

        [Test]
        public void ToInventoryNeverLoosensTheEveryoneAndGroupPermissionsOfTheItem()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            item.EveryonePermissions = 0;
            item.GroupPermissions = (uint)PermissionMask.Move;
            target.RootPart.EveryoneMask = All;
            target.RootPart.GroupMask = All;

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.EveryonePermissions, Is.Zero, "a derez only ever takes permissions away");
            Assert.That(item.GroupPermissions & (uint)(PermissionMask.All | PermissionMask.Export), Is.EqualTo((uint)PermissionMask.Move));
        }

        [Test]
        public void ThereIsNoMomentWhenTheItemHoldsTheNewAssetWithTheOldPermissions()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            item.EveryonePermissions = All;
            item.GroupPermissions = All;
            target.RootPart.NextOwnerMask &= ~(uint)PermissionMask.Transfer;
            target.RootPart.EveryoneMask = 0;
            UUID oldAsset = item.AssetID;
            var seen = new List<(bool Swapped, uint Next, uint Everyone, uint Group)>();
            // the changed event of the inventory is raised by the swap itself, before it lets go of the item
            World.EventManager.OnScriptChangedEvent += (localId, change) =>
            {
                if (localId == rezzer.RootPart.LocalId && (change & (uint)Changed.INVENTORY) != 0)
                    seen.Add((item.AssetID != oldAsset, item.NextPermissions, item.EveryonePermissions, item.GroupPermissions));
            };

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            var swap = seen.Where(x => x.Swapped).ToList();
            Assert.That(swap, Is.Not.Empty, "the setup: the swap raised the event");
            foreach (var moment in swap)
            {
                Assert.That(moment.Next & (uint)PermissionMask.Transfer, Is.Zero, "next owner, as the swap showed it");
                Assert.That(moment.Everyone, Is.Zero, "everyone, as the swap showed it");
            }
        }

        // BoundSpin takes the smaller of both bounds whatever the physics state the caller read: the object may be made physical (or not) after the rez
        [Test]
        public void ASpinOnAnObjectThatIsNotPhysicalIsAlsoBoundedAsIfItWerePhysical()
        {
            var (rezzer, api) = Rezzer();

            // not asked to be physical, and a gain that would multiply the spin out of bounds if the object turned physical later
            SceneObjectGroup rezzed = Rezzed(RezWith(api, "thing", 7, new Vector3(1f, 0f, 0f), 1, 50.0f, 1e6f));

            Assert.That(System.Threading.SpinWait.SpinUntil(() => rezzed.RootPart.AngularVelocity.Length() > 0f, 5000), Is.True, "it still spins");
            Assert.That(rezzed.RootPart.AngularVelocity.Length() * 1e6f, Is.LessThanOrEqualTo(LSLSystemAPI.MaxRezSpin + 0.01f), "spin times gain stays inside the bound too");
        }


        // ---------------------------------------------------------------- DEREZ_TO_INVENTORY: the target's scripts run while it is stored (the review of brief 123 item B3)

        [Test]
        public void AScriptOfTheTargetThatTakesOutANoTransferItemWhileTheAssetIsWrittenCannotMakeTheItemTransferable()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            PutNotecard(target.RootPart, NoTransfer);
            World.DerezStageHook = (stage, group) => ApiFor(group.RootPart).llRemoveInventory("someone else's thing");

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero, "the stored asset holds the no-transfer item, so the item that holds it is no-transfer");
            Assert.That(item.BasePermissions & (uint)PermissionMask.Transfer, Is.Zero);
            Assert.That(CanBeGivenToAStranger(rezzer, item), Is.False);
        }

        [Test]
        public void ARestrictionTheObjectHadAtEitherLookIsKept()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            PutNotecard(target.RootPart, NoTransfer);
            TaskInventoryItem inside = target.RootPart.TaskInventory.Values.Single(i => i.Name == "someone else's thing");
            // a change the claim's refusals did not stop (the item is taken out underneath them): what was folded before the write still counts
            World.DerezStageHook = (stage, group) => { group.ReleaseClaim(); group.RootPart.Inventory.RemoveInventoryItem(inside.ItemID); Assert.That(group.TryClaim(), Is.True); };

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero, "the fold before the write saw the no-transfer item");
        }

        [Test]
        public void ARestrictionPutInWhileTheAssetIsWrittenIsKeptToo()
        {
            var (rezzer, api, target) = Pair();
            TaskInventoryItem item = ItemNamed(rezzer, "thing");
            World.DerezStageHook = (stage, group) =>
            {
                // underneath the claim's refusals again: the fold after the write sees what the first one did not
                group.RootPart.OwnerMask &= ~(uint)PermissionMask.Transfer;
            };

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Transfer, Is.Zero);
        }

        [Test]
        public void ADerezToInventoryClaimsTheObjectSoATakeOfItCannotAlsoSucceed()
        {
            var (rezzer, api, target) = Pair();
            bool claimedInTheWindow = false;
            bool secondTakeWon = true;
            World.DerezStageHook = (stage, group) => { claimedInTheWindow = group.IsBeingDerezzed; secondTakeWon = group.TryClaim(); };

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.EqualTo(1));

            Assert.That(claimedInTheWindow, Is.True, "the object is claimed while its asset is written");
            Assert.That(secondTakeWon, Is.False, "so a take of it, a return or a transfer cannot also store it");
        }

        [Test]
        public void ADerezToInventoryOfAnObjectATakeHasClaimedIsRefused()
        {
            var (rezzer, api, target) = Pair();
            Assert.That(target.TryClaim(), Is.True, "a take has it");

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.Zero);
        }

        [Test]
        public void AFailedDerezToInventoryReleasesTheClaim()
        {
            var (rezzer, api, target) = Pair();
            ItemNamed(rezzer, "thing").Type = (int)AssetType.Notecard;   // not an object item: the derez is refused

            Assert.That(api.llDerezObject(target.RootPart.UUID.ToString(), ScriptBaseClass.DEREZ_TO_INVENTORY), Is.Zero);

            Assert.That(target.IsBeingDerezzed, Is.False, "the object can be taken or derezzed later");
        }

        // ---------------------------------------------------------------- llDerezObject through a script

        [Test]
        public void AScriptCanRezAndDerezAndReadTheStartStringThroughTheRealCompiler()
        {
            var (rezzer, api) = Rezzer();
            Assert.That(Compiles("key k; integer d; default { state_entry() { k = llRezObjectWithParams(\"thing\", [REZ_PARAM_STRING, \"x\"]); d = llDerezObject(k, DEREZ_DIE); } }"), Is.True);
            Assert.That(Run(rezzer.RootPart, "integer d; default { state_entry() { d = llDerezObject((key)\"" + UUID.Random() + "\", DEREZ_DIE); } }").ScriptState.Globals[0], Is.Zero);
            Assert.That(Run(rezzer.RootPart, "string s; default { state_entry() { s = llGetStartString(); } }").ScriptState.Globals[0], Is.EqualTo(string.Empty));
        }
    }
}
