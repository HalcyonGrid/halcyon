/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.IO;
using Halcyon.Physics.Vehicle;
using System.Collections.Generic;
using NUnit.Framework;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    [TestFixture]
    public class MaterialTests
    {
        // ---- The pair table and the combine rule (ADR physics/0007 item 2) ----

        private static readonly Material Ptfe = new Material(0.04f, 0.04f, 0.3f, 2200f);

        /// <summary>A custom material and a preset, or two customs, combine by the geometric mean, for static friction, dynamic friction and restitution alike.</summary>
        [Test]
        public void CustomMaterialsCombineByTheGeometricMean()
        {
            Material ice = new Material(0.05f, 0.02f, 0.1f, 900f);
            Material rubber = new Material(1.0f, 0.8f, 0.85f, 1150f);   // custom: the same numbers as the preset, but no preset number, so no explicit pair

            Assert.That(Material.CombineStaticFriction(ice, rubber), Is.EqualTo(MathF.Sqrt(0.05f * 1.0f)).Within(1e-6f));
            Assert.That(Material.CombineDynamicFriction(ice, rubber), Is.EqualTo(MathF.Sqrt(0.02f * 0.8f)).Within(1e-6f));
            Assert.That(Material.CombineRestitution(ice, rubber), Is.EqualTo(MathF.Sqrt(0.1f * 0.85f)).Within(1e-6f));
        }

        /// <summary>The literature's pairs show that a slippery side dominates (PTFE on PTFE 0.04, steel on steel 0.74, PTFE on steel 0.04 to 0.2): the geometric mean follows (0.17), an average (0.39) does not.</summary>
        [Test]
        public void ASlipperySideDominates()
        {
            Material steel = new Material(0.74f, 0.42f, 0.8f, 7850f);

            Assert.That(Material.CombineStaticFriction(Ptfe, steel), Is.EqualTo(0.172f).Within(0.001f));
            Assert.That(Material.CombineStaticFriction(Ptfe, steel), Is.LessThan((0.04f + 0.74f) / 2f / 2f), "far from the average, which today's rule gave");
        }

        [Test]
        public void CombiningIsSymmetric()
        {
            foreach (Material a in AllRows())
                foreach (Material b in AllRows())
                {
                    Assert.That(Material.CombineStaticFriction(a, b), Is.EqualTo(Material.CombineStaticFriction(b, a)));
                    Assert.That(Material.CombineDynamicFriction(a, b), Is.EqualTo(Material.CombineDynamicFriction(b, a)));
                    Assert.That(Material.CombineRestitution(a, b), Is.EqualTo(Material.CombineRestitution(b, a)));
                }
        }

        private static IEnumerable<Material> AllRows()
        {
            return new[] { Material.STONE, Material.METAL, Material.GLASS, Material.WOOD, Material.FLESH, Material.PLASTIC, Material.RUBBER, Material.LIGHT, Material.GROUND };
        }

        /// <summary>The four pairs the literature gives are set explicitly and override the rule (static, dynamic).</summary>
        [TestCase(LibreMetaverse.Material.Wood, LibreMetaverse.Material.Metal, 0.6f, 0.49f)]
        [TestCase(LibreMetaverse.Material.Stone, LibreMetaverse.Material.Wood, 0.62f, 0.5f)]
        [TestCase(LibreMetaverse.Material.Plastic, LibreMetaverse.Material.Metal, 0.2f, 0.2f)]
        public void TheExplicitPairsOverrideTheRule(LibreMetaverse.Material a, LibreMetaverse.Material b, float staticFriction, float dynamicFriction)
        {
            Material ma = (Material)Material.FindImpl(a), mb = (Material)Material.FindImpl(b);

            Assert.That(Material.CombineStaticFriction(ma, mb), Is.EqualTo(staticFriction).Within(1e-6f));
            Assert.That(Material.CombineDynamicFriction(ma, mb), Is.EqualTo(dynamicFriction).Within(1e-6f));
            Assert.That(Material.CombineStaticFriction(mb, ma), Is.EqualTo(staticFriction).Within(1e-6f), "either way round");
            Assert.That(Material.CombineDynamicFriction(mb, ma), Is.EqualTo(dynamicFriction).Within(1e-6f));
            Assert.That(Material.CombineRestitution(ma, mb), Is.EqualTo(MathF.Sqrt(ma.Restitution * mb.Restitution)).Within(1e-6f), "restitution of these pairs has no sourced value: the rule");
        }

        [Test]
        public void RubberOnTheTerrainIsConcrete()
        {
            Assert.That(Material.CombineStaticFriction(Material.RUBBER, Material.GROUND), Is.EqualTo(1.0f));
            Assert.That(Material.CombineDynamicFriction(Material.RUBBER, Material.GROUND), Is.EqualTo(0.8f));
            Assert.That(Material.CombineStaticFriction(Material.WOOD, Material.GROUND), Is.EqualTo(MathF.Sqrt(0.5f * 0.6f)).Within(1e-6f), "any other pair with the terrain follows the rule");
        }

        /// <summary>A custom material that happens to have a preset's numbers has no explicit pair: only a preset (or the terrain) does.</summary>
        [Test]
        public void ACustomMaterialHasNoExplicitPair()
        {
            Material customWood = new Material(0.5f, 0.4f, 0.5f, 600f);

            Assert.That(Material.CombineStaticFriction(customWood, Material.METAL), Is.EqualTo(MathF.Sqrt(0.5f * 0.74f)).Within(1e-6f));
            Assert.That(Material.CombineStaticFriction(Material.WOOD, Material.METAL), Is.EqualTo(0.6f));
        }

        /// <summary>The pair table: each preset's own static friction, dynamic friction and restitution, and the terrain's and the avatar's rows.</summary>
        [TestCase(LibreMetaverse.Material.Stone, 0.6f, 0.5f, 0.6f)]
        [TestCase(LibreMetaverse.Material.Metal, 0.74f, 0.42f, 0.8f)]
        [TestCase(LibreMetaverse.Material.Glass, 0.9f, 0.4f, 0.85f)]
        [TestCase(LibreMetaverse.Material.Wood, 0.5f, 0.4f, 0.5f)]
        [TestCase(LibreMetaverse.Material.Flesh, 0.8f, 0.6f, 0.2f)]
        [TestCase(LibreMetaverse.Material.Plastic, 0.3f, 0.25f, 0.6f)]
        [TestCase(LibreMetaverse.Material.Rubber, 1.0f, 0.8f, 0.85f)]
        [TestCase(LibreMetaverse.Material.Light, 0.9f, 0.4f, 0.85f)]
        public void ThePairTableRows(LibreMetaverse.Material which, float staticFriction, float dynamicFriction, float restitution)
        {
            Material m = (Material)Material.FindImpl(which);

            Assert.That(m.StaticFriction, Is.EqualTo(staticFriction));
            Assert.That(m.DynamicFriction, Is.EqualTo(dynamicFriction));
            Assert.That(m.Restitution, Is.EqualTo(restitution));
        }

        [Test]
        public void TheTerrainAndAvatarRows()
        {
            Assert.That((Material.GROUND.StaticFriction, Material.GROUND.DynamicFriction, Material.GROUND.Restitution), Is.EqualTo((0.6f, 0.5f, 0.3f)));
            Assert.That((Material.AVATAR_SHOES.StaticFriction, Material.AVATAR_SHOES.DynamicFriction, Material.AVATAR_SHOES.Restitution), Is.EqualTo((0.7f, 0.6f, 0.15f)));
        }

        /// <summary>Every static value is above its dynamic one or equal to it, as friction is.</summary>
        [Test]
        public void StaticFrictionIsNeverBelowDynamicFriction()
        {
            foreach (Material a in AllRows())
                foreach (Material b in AllRows())
                    Assert.That(Material.CombineStaticFriction(a, b), Is.GreaterThanOrEqualTo(Material.CombineDynamicFriction(a, b)), "a pair of the table");
        }

        /// <summary>The presets have real densities (ADR physics/0007 item 2); light is glass.</summary>
        [TestCase(LibreMetaverse.Material.Stone, 2700f)]
        [TestCase(LibreMetaverse.Material.Metal, 7850f)]
        [TestCase(LibreMetaverse.Material.Glass, 2500f)]
        [TestCase(LibreMetaverse.Material.Wood, 600f)]
        [TestCase(LibreMetaverse.Material.Flesh, 1050f)]
        [TestCase(LibreMetaverse.Material.Plastic, 1200f)]
        [TestCase(LibreMetaverse.Material.Rubber, 1150f)]
        [TestCase(LibreMetaverse.Material.Light, 2500f)]
        public void PresetsAreFoundByViewerMaterialAndHaveRealDensities(LibreMetaverse.Material which, float density)
        {
            Assert.That(Material.FindImpl(which).Density, Is.EqualTo(density));
            Assert.That(Material.FindImpl(which).MaterialPreset, Is.EqualTo((int)which));
        }

        [Test]
        public void LightIsGlass()
        {
            Assert.That(Material.LIGHT.Density, Is.EqualTo(Material.GLASS.Density));
            Assert.That(Material.LIGHT.StaticFriction, Is.EqualTo(Material.GLASS.StaticFriction));
            Assert.That(Material.LIGHT.DynamicFriction, Is.EqualTo(Material.GLASS.DynamicFriction));
            Assert.That(Material.LIGHT.Restitution, Is.EqualTo(Material.GLASS.Restitution));
        }

        /// <summary>
        /// A stored preset resolves to the code's table when loaded (brief 79 rule 2): an object stored while every preset was 1000 kg/m^3, or at the last release's numbers, gets today's.
        /// A custom material keeps its stored values.
        /// </summary>
        [Test]
        public void AStoredPresetTakesTheCodesTableAndACustomMaterialKeepsItsOwn()
        {
            PhysicsProperties old = new PhysicsProperties { MaterialImpl = new Material { MaterialPreset = (int)LibreMetaverse.Material.Stone, Density = 1000f, StaticFriction = 0.5f, DynamicFriction = 0.35f, Restitution = 0.05f } };
            PhysicsProperties custom = new PhysicsProperties { MaterialImpl = new Material(0.3f, 0.2f, 0.1f, 1234f, 1.5f) };

            PhysicsProperties backOld, backCustom;
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream()) { ProtoBuf.Serializer.Serialize(ms, old); backOld = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, ms.ToArray()); }
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream()) { ProtoBuf.Serializer.Serialize(ms, custom); backCustom = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, ms.ToArray()); }

            Assert.That(backOld.MaterialImpl, Is.SameAs(Material.STONE));
            Assert.That(backOld.MaterialImpl.Density, Is.EqualTo(2700f));
            Assert.That(backCustom.MaterialImpl.Density, Is.EqualTo(1234f));
            Assert.That(backCustom.MaterialImpl.StaticFriction, Is.EqualTo(0.3f));
            Assert.That(backCustom.MaterialImpl.GravityMultiplier, Is.EqualTo(1.5f));
        }

        [Test]
        public void APresetDescriptionBecomesTheSharedPreset()
        {
            Material described = new Material { MaterialPreset = (int)LibreMetaverse.Material.Glass };

            Assert.That(described.ToLocalMaterial(), Is.SameAs(Material.GLASS));
            Assert.That(Material.GLASS.Duplicate(), Is.SameAs(Material.GLASS));
        }

        [Test]
        public void ACustomMaterialDuplicatesByValue()
        {
            Material custom = new Material(0.7f, 0.6f, 0.2f, 1500f, 0.5f);

            Material copy = custom.Duplicate();

            Assert.That(copy, Is.Not.SameAs(custom));
            Assert.That(copy.StaticFriction, Is.EqualTo(0.7f));
            Assert.That(copy.DynamicFriction, Is.EqualTo(0.6f));
            Assert.That(copy.Restitution, Is.EqualTo(0.2f));
            Assert.That(copy.Density, Is.EqualTo(1500f));
            Assert.That(copy.GravityMultiplier, Is.EqualTo(0.5f));
            Assert.That(copy.MaterialPreset, Is.EqualTo(Material.NO_PRESET));
            Assert.That(custom.ToLocalMaterial(), Is.SameAs(custom));
        }

        [Test]
        public void PhysicsPropertiesRoundTripWithACustomMaterialAndVehicle()
        {
            // A prim's physics properties are stored as protobuf; this is the stored format.
            PhysicsProperties props = new PhysicsProperties();
            props.Material = new Material(0.7f, 0.6f, 0.2f, 1500f, 0.5f);
            props.Buoyancy = 0.25f;
            props.LockedAxes = new LibreMetaverse.Vector3(1f, 0f, 1f);
            props.MoveTarget = new LibreMetaverse.Vector3(10f, 20f, 30f);
            props.VehicleProps = new VehicleProperties { Type = VehicleType.Car };
            props.VehicleProps.ParamsFloat[FloatParams.VehicleHoverHeight] = 2f;

            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, props);
                bytes = ms.ToArray();
            }

            PhysicsProperties back = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, bytes);

            Assert.That(back.Buoyancy, Is.EqualTo(0.25f));
            Assert.That(back.LockedAxes, Is.EqualTo(new LibreMetaverse.Vector3(1f, 0f, 1f)));
            Assert.That(back.MoveTarget, Is.EqualTo(new LibreMetaverse.Vector3(10f, 20f, 30f)));
            Assert.That(back.MaterialImpl.DynamicFriction, Is.EqualTo(0.6f));
            Assert.That(back.MaterialImpl.MaterialPreset, Is.EqualTo(Material.NO_PRESET));
            Assert.That(back.VehicleProps.Type, Is.EqualTo(VehicleType.Car));
            Assert.That(back.VehicleProps.ParamsFloat[FloatParams.VehicleHoverHeight], Is.EqualTo(2f));
        }

        [Test]
        public void PhysicsPropertiesWithAPresetComeBackAsThePreset()
        {
            PhysicsProperties props = new PhysicsProperties();
            props.Material = Material.METAL;

            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, props);
                bytes = ms.ToArray();
            }

            Assert.That(PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, bytes).MaterialImpl, Is.SameAs(Material.METAL));
        }

        [Test]
        public void UnreadablePhysicsPropertiesFallBack()
        {
            PhysicsProperties props = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, new byte[] { 0xFF, 0xFF, 0xFF });

            Assert.That(props.MaterialImpl, Is.SameAs(Material.WOOD));
        }
    }

    [TestFixture]
    public class CollisionGroupTests
    {
        private static CollisionFilter Filter(CollisionGroupFlag group, ShapeCommand command = ShapeCommand.None)
        {
            return new CollisionFilter(ContactNotify.None, command, group);
        }

        [TestCase(CollisionGroupFlag.Normal, CollisionGroupFlag.Normal, ContactDecision.Resolve)]
        [TestCase(CollisionGroupFlag.Normal, CollisionGroupFlag.Ground, ContactDecision.Resolve)]
        [TestCase(CollisionGroupFlag.Normal, CollisionGroupFlag.Character, ContactDecision.Resolve)]
        [TestCase(CollisionGroupFlag.Character, CollisionGroupFlag.Character, ContactDecision.Resolve)]
        [TestCase(CollisionGroupFlag.PhysicalPhantom, CollisionGroupFlag.Ground, ContactDecision.Resolve)]
        [TestCase(CollisionGroupFlag.PhysicalPhantom, CollisionGroupFlag.Normal, ContactDecision.DoNotResolve)]
        [TestCase(CollisionGroupFlag.PhysicalPhantom, CollisionGroupFlag.Character, ContactDecision.DoNotResolve)]
        [TestCase(CollisionGroupFlag.Trigger, CollisionGroupFlag.Normal, ContactDecision.DoNotResolve)]
        [TestCase(CollisionGroupFlag.Trigger, CollisionGroupFlag.Character, ContactDecision.DoNotResolve)]
        [TestCase(CollisionGroupFlag.Trigger, CollisionGroupFlag.Ground, ContactDecision.DoNotResolve)]
        public void GroupsAndMasksDecideWhetherAContactIsResolved(object groupA, object groupB, object decision)
        {
            // The types are internal to the engine, so NUnit hands them over as object.
            CollisionGroupFlag a = (CollisionGroupFlag)groupA, b = (CollisionGroupFlag)groupB;
            ContactDecision expected = (ContactDecision)decision;

            Assert.That(CollisionGroup.Decide(Filter(a), Filter(b)), Is.EqualTo(expected));
            Assert.That(CollisionGroup.Decide(Filter(b), Filter(a)), Is.EqualTo(expected), "the rule is symmetric");
        }

        [Test]
        public void KillNonGroundContactsKeepsOnlyTheGround()
        {
            CollisionFilter unstable = Filter(CollisionGroupFlag.Normal, ShapeCommand.KillNonGroundContacts);

            Assert.That(CollisionGroup.Decide(unstable, Filter(CollisionGroupFlag.Normal)), Is.EqualTo(ContactDecision.Kill));
            Assert.That(CollisionGroup.Decide(Filter(CollisionGroupFlag.Character), unstable), Is.EqualTo(ContactDecision.Kill));
            Assert.That(CollisionGroup.Decide(unstable, Filter(CollisionGroupFlag.Ground)), Is.EqualTo(ContactDecision.Resolve));
        }

        [Test]
        public void CCDUnlessEitherSideTurnsItOff()
        {
            Assert.That(CollisionGroup.WantsCCD(Filter(CollisionGroupFlag.Normal), Filter(CollisionGroupFlag.Normal)), Is.True);
            Assert.That(CollisionGroup.WantsCCD(Filter(CollisionGroupFlag.Normal, ShapeCommand.DisableCCD), Filter(CollisionGroupFlag.Normal)), Is.False);
        }

        [Test]
        public void NotificationsAreWhatEitherSideAsksFor()
        {
            CollisionFilter a = new CollisionFilter(ContactNotify.TouchFound, ShapeCommand.None, CollisionGroupFlag.Normal);
            CollisionFilter b = new CollisionFilter(ContactNotify.TouchLost, ShapeCommand.None, CollisionGroupFlag.Normal);

            Assert.That(CollisionGroup.NotifyFor(a, b), Is.EqualTo(ContactNotify.TouchFound | ContactNotify.TouchLost));
        }

        [Test]
        public void ChangingTheGroupChangesTheMask()
        {
            CollisionFilter f = Filter(CollisionGroupFlag.Normal).WithGroup(CollisionGroupFlag.PhysicalPhantom);

            Assert.That(f.CollidesWith, Is.EqualTo(CollisionGroupFlag.Ground));
        }
    }
}
