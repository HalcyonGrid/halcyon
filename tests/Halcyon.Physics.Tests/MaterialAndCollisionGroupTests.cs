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

using System.IO;
using Halcyon.Physics.Vehicle;
using NUnit.Framework;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    [TestFixture]
    public class MaterialTests
    {
        [Test]
        public void FrictionAndRestitutionCombineByAverage()
        {
            // PhysX's default combine mode, which the plugin never changed. Jolt's own defaults
            // (geometric mean, maximum) would make rubber on ice grippy and everything bouncier.
            Material ice = new Material(0.05f, 0.02f, 0.1f, 900f);
            Material rubber = Material.RUBBER;

            Assert.That(Material.CombineFriction(ice, rubber), Is.EqualTo((0.02f + 0.87f) / 2f).Within(1e-6f));
            Assert.That(Material.CombineRestitution(ice, rubber), Is.EqualTo((0.1f + 0.9f) / 2f).Within(1e-6f));
        }

        [Test]
        public void CombiningIsSymmetric()
        {
            Assert.That(Material.CombineFriction(Material.GLASS, Material.WOOD), Is.EqualTo(Material.CombineFriction(Material.WOOD, Material.GLASS)));
            Assert.That(Material.CombineRestitution(Material.GLASS, Material.WOOD), Is.EqualTo(Material.CombineRestitution(Material.WOOD, Material.GLASS)));
        }

        /// <summary>Every preset has the same density: PRIM_MATERIAL does not change a mass (Second Life, measured 2026-11-24; ADR physics/0005, Amendment 2026-11-24 (units)).</summary>
        [TestCase(LibreMetaverse.Material.Stone)]
        [TestCase(LibreMetaverse.Material.Metal)]
        [TestCase(LibreMetaverse.Material.Glass)]
        [TestCase(LibreMetaverse.Material.Wood)]
        [TestCase(LibreMetaverse.Material.Flesh)]
        [TestCase(LibreMetaverse.Material.Plastic)]
        [TestCase(LibreMetaverse.Material.Rubber)]
        [TestCase(LibreMetaverse.Material.Light)]
        public void PresetsAreFoundByViewerMaterialAndAllHaveTheSameDensity(LibreMetaverse.Material which)
        {
            Assert.That(Material.FindImpl(which).Density, Is.EqualTo(Material.DEFAULT_DENSITY));
            Assert.That(Material.FindImpl(which).MaterialPreset, Is.EqualTo((int)which));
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
