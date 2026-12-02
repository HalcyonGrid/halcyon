using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The one place a face's PBR material and override change (handoff brief 17 stage d, ADR 0042 point 5): one face or every face, the invariants (a face below the prim's face count, the override message
    /// within 7168 bytes, the materials within 14 entries and the extra parameters within 255 bytes, an override only on a face that has a material), all the faces or none, what is marked changed
    /// and what is sent, and the refusal's re-send to the asker only. Who may ask, and which assets may be named, are the callers' (the capability's tests and <see cref="MaterialAssetUseTests"/>).
    /// </summary>
    [TestFixture]
    public class GltfMaterialServiceTests
    {
        private Scene m_scene;
        private GltfMaterialService m_service;
        private readonly UUID m_owner = UUID.Random();
        private int m_nextLocalId = 6000;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9372, 1000, 1000);
            new SceneViewModule().AddRegion(m_scene);
            m_service = m_scene.GltfMaterials;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Rez(Action<PrimitiveBaseShape> shape = null, int children = 0)
        {
            PrimitiveBaseShape rootShape = PrimitiveBaseShape.CreateBox();
            shape?.Invoke(rootShape);
            SceneObjectPart root = new SceneObjectPart(m_owner, rootShape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "root", OwnerID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
                group.AddPart(new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i, OwnerID = m_owner });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static void Mesh(PrimitiveBaseShape shape)
        {
            shape.SculptEntry = true;
            shape.SculptType = (byte)SculptType.Mesh;
            shape.VertexCount = 300;
        }

        /// <summary>A box with a hollow and a cut: nine faces.</summary>
        private static void NineFaces(PrimitiveBaseShape shape)
        {
            shape.ProfileHollow = 20000;
            shape.ProfileBegin = 5000;
        }

        private static GltfOverride Metal(float metallic)
        {
            return new GltfOverride { Metallic = metallic };
        }

        /// <summary>An override with every field present and every number at a long text: about 790 bytes of message for each face it is on.</summary>
        private static GltfOverride Heavy()
        {
            GltfTextureTransform Transform() => new GltfTextureTransform { Offset = new[] { 0.123456789f, -0.234567891f }, Scale = new[] { 1.23456789f, 2.34567891f }, Rotation = 0.345678912f };
            return new GltfOverride
            {
                BaseColorTexture = Guid.NewGuid(), NormalTexture = Guid.NewGuid(), MetallicRoughnessTexture = Guid.NewGuid(), EmissiveTexture = Guid.NewGuid(),
                BaseColor = new[] { 0.123456789f, 0.234567891f, 0.345678912f, 0.456789123f }, Emissive = new[] { 0.567891234f, 0.678912345f, 0.789123456f },
                Metallic = 0.891234567f, Roughness = 0.912345678f, AlphaMode = 2, AlphaCutoff = 0.123456789f, DoubleSided = true,
                BaseColorTransform = Transform(), NormalTransform = Transform(), MetallicRoughnessTransform = Transform(), EmissiveTransform = Transform(),
            };
        }

        private static UUID Asset(int n)
        {
            return new UUID("00000000-0000-0000-0000-" + n.ToString("D12"));
        }

        private static string Faces(SceneObjectPart part)
        {
            return string.Join(",", part.Shape.GltfMaterials.Select(m => m.Face + ":" + m.Asset.ToString().Substring(24).TrimStart((char)48)));
        }

        // ---- applying a material

        [Test]
        public void AMaterialIsAppliedToOneFaceAndTheObjectIsMarkedChangedAndSentToViewersWithItsExtraData()
        {
            SceneObjectGroup group = Rez();
            group.HasGroupChanged = false;
            int updates = group.RootPart.FullUpdateCounter;

            Assert.That(m_service.SetMaterial(group.RootPart, 2, Asset(1), null), Is.EqualTo(GltfChange.Applied));

            Assert.That(Faces(group.RootPart), Is.EqualTo("2:1"));
            Assert.That(group.HasGroupChanged, Is.True, "stored with the object at the next backup");
            Assert.That(group.RootPart.FullUpdateCounter, Is.GreaterThan(updates), "a full update carrying the extra parameters goes to the viewers that have the prim");
            byte[] blob = group.RootPart.Shape.ExtraParams;
            Assert.That(blob[0], Is.EqualTo(1), "one extra parameter");
            Assert.That(blob.Skip(1).Take(2).ToArray(), Is.EqualTo(new byte[] { 0x80, 0x00 }), "the viewer's type 0x80");
        }

        [Test]
        public void SideMinusOneAppliesToEveryFaceOfThePrim()
        {
            SceneObjectGroup group = Rez();

            Assert.That(m_service.SetMaterial(group.RootPart, -1, Asset(1), null), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.RootPart.GetNumberOfSides(), Is.EqualTo(6));
            Assert.That(Faces(group.RootPart), Is.EqualTo("0:1,1:1,2:1,3:1,4:1,5:1"));
        }

        [Test]
        public void ANineFacePrimAndAnEightFaceMeshTakeAMaterialOnEveryFace()
        {
            SceneObjectGroup nine = Rez(NineFaces);
            SceneObjectGroup mesh = Rez(Mesh);

            Assert.That(nine.RootPart.GetNumberOfSides(), Is.EqualTo(9));
            Assert.That(m_service.SetMaterial(nine.RootPart, -1, Asset(1), null), Is.EqualTo(GltfChange.Applied));
            Assert.That(nine.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(9));
            Assert.That(m_service.SetMaterial(nine.RootPart, 9, Asset(1), null), Is.EqualTo(GltfChange.BadFace));

            Assert.That(mesh.RootPart.GetNumberOfSides(), Is.EqualTo(8));
            Assert.That(m_service.SetMaterial(mesh.RootPart, -1, Asset(2), null), Is.EqualTo(GltfChange.Applied));
            Assert.That(mesh.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(8));
        }

        [TestCase(6, TestName = "AFaceAtTheFaceCountIsRefused")]
        [TestCase(7, TestName = "AFacePastTheFaceCountIsRefused")]
        [TestCase(45, TestName = "AFaceOf45IsRefused")]
        [TestCase(200, TestName = "AFaceOf200IsRefused")]
        [TestCase(-2, TestName = "AFaceBelowMinusOneIsRefused")]
        [TestCase(int.MinValue, TestName = "TheSmallestSideIsRefused")]
        public void AFaceThePrimDoesNotHaveIsRefusedAndNothingChanges(int side)
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(9), null);
            group.HasGroupChanged = false;

            Assert.That(m_service.SetMaterial(group.RootPart, side, Asset(1), Heavy()), Is.EqualTo(GltfChange.BadFace));
            Assert.That(m_service.SetOverride(group.RootPart, side, Metal(0.5f)), Is.EqualTo(GltfChange.BadFace));

            Assert.That(Faces(group.RootPart), Is.EqualTo("0:9"));
            Assert.That(group.HasGroupChanged, Is.False);
        }

        [Test]
        public void ARefusedFaceInASetOfFacesChangesNoneOfThem()
        {
            // With the face count raised (a test seam) so that fifteen faces exist, the fifteenth material does not fit the viewers' parameter (at most 14): none of the fifteen is applied.
            m_service.FaceCountOf = part => 45;
            SceneObjectGroup group = Rez();

            Assert.That(m_service.SetMaterial(group.RootPart, -1, Asset(1), null), Is.EqualTo(GltfChange.TooManyMaterials));

            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty, "all or none");
        }

        [Test]
        public void AFifteenthMaterialOnOnePrimIsRefused()
        {
            m_service.FaceCountOf = part => 45;
            SceneObjectGroup group = Rez();
            for (int face = 0; face < 14; face++)
                Assert.That(m_service.SetMaterial(group.RootPart, face, Asset(face + 1), null), Is.EqualTo(GltfChange.Applied));

            Assert.That(m_service.SetMaterial(group.RootPart, 14, Asset(99), null), Is.EqualTo(GltfChange.TooManyMaterials));
            Assert.That(m_service.SetMaterial(group.RootPart, 3, Asset(99), null), Is.EqualTo(GltfChange.Applied), "changing a face that has one is not a new entry");
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(14));
        }

        [Test]
        public void TheExtraParametersFieldStaysWithin255BytesWhateverTheOtherParametersAre()
        {
            // A mesh with a flexible, a light, a projection and the animated mesh mark has 112 bytes of parameters; eight materials make it exactly 255 and a ninth would not be sent.
            m_service.FaceCountOf = part => 45;
            SceneObjectGroup group = Rez(shape =>
            {
                Mesh(shape);
                shape.FlexiEntry = true;
                shape.LightEntry = true;
                shape.ProjectionEntry = true;
                shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            });
            for (int face = 0; face < 8; face++)
                Assert.That(m_service.SetMaterial(group.RootPart, face, Asset(face + 1), null), Is.EqualTo(GltfChange.Applied), "face " + face);
            Assert.That(group.RootPart.Shape.ExtraParams.Length, Is.EqualTo(255));

            Assert.That(m_service.SetMaterial(group.RootPart, 8, Asset(9), null), Is.EqualTo(GltfChange.TooManyMaterials), "the ninth would be stored and never sent");
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(8));
            Assert.That(m_service.SetMaterial(group.RootPart, 7, Asset(70), null), Is.EqualTo(GltfChange.Applied), "a face that has one may change it");
        }

        [Test]
        public void TheMaterialEntriesFitCheckAgreesWithWhatTheWriterWrites()
        {
            foreach (bool flexi in new[] { false, true })
            foreach (bool light in new[] { false, true })
            foreach (bool projection in new[] { false, true })
            foreach (bool mesh in new[] { false, true })
            foreach (bool animated in new[] { false, true })
            {
                PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                shape.FlexiEntry = flexi;
                shape.LightEntry = light;
                shape.ProjectionEntry = projection;
                if (mesh) Mesh(shape);
                if (animated) shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
                for (int count = 0; count <= 14; count++)
                {
                    for (int face = 0; face < 14; face++)
                        shape.SetGltfMaterial((byte)face, face < count ? Asset(face + 1) : UUID.Zero);
                    bool written = shape.ReadBackMaterialCount() == count;
                    Assert.That(shape.GltfMaterialEntriesFit(count), Is.EqualTo(written), "flexi " + flexi + " light " + light + " projection " + projection + " mesh " + mesh + " animated " + animated + " count " + count);
                }
            }
        }

        [Test]
        public void ApplyingAMaterialReplacesTheFacesOverrideWithTheOneGivenAndNoneForNull()
        {
            SceneObjectGroup group = Rez();
            Assert.That(m_service.SetMaterial(group.RootPart, 1, Asset(1), Metal(0.25f)), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(1).Metallic, Is.EqualTo(0.25f));

            Assert.That(m_service.SetMaterial(group.RootPart, 1, Asset(2), new GltfOverride { Roughness = 0.5f }), Is.EqualTo(GltfChange.Applied));
            GltfOverride now = group.RootPart.Shape.RenderMaterials.GetOverride(1);
            Assert.That(now.Roughness, Is.EqualTo(0.5f));
            Assert.That(now.Metallic, Is.Null, "replaced, not merged: the viewer sends the face's whole override");

            Assert.That(m_service.SetMaterial(group.RootPart, 1, Asset(3), null), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(1), Is.Null, "a material with no override given has none");
            Assert.That(Faces(group.RootPart), Is.EqualTo("1:3"));
        }

        [Test]
        public void AnEmptyOverrideIsNoOverride()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), Metal(0.25f));

            Assert.That(m_service.SetMaterial(group.RootPart, 0, Asset(1), new GltfOverride()), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        [Test]
        public void TheOverrideOfEveryFaceIsSetWithSideMinusOneAndTheRecordPassedInIsNotKept()
        {
            SceneObjectGroup group = Rez();
            GltfOverride given = Metal(0.5f);

            Assert.That(m_service.SetMaterial(group.RootPart, -1, Asset(1), given), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 0, 1, 2, 3, 4, 5 }));
            given.Metallic = 0.9f;
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(3).Metallic, Is.EqualTo(0.5f), "the prim keeps a copy of its own");
        }

        [Test]
        public void RemovingAMaterialRemovesItsOverrideToo()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), Metal(0.25f));
            m_service.SetMaterial(group.RootPart, 1, Asset(2), Metal(0.75f));

            Assert.That(m_service.SetMaterial(group.RootPart, 0, UUID.Zero, Metal(0.9f)), Is.EqualTo(GltfChange.Applied), "an override given with a removal is ignored");

            Assert.That(Faces(group.RootPart), Is.EqualTo("1:2"));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1 }));

            Assert.That(m_service.SetMaterial(group.RootPart, -1, UUID.Zero, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
            Assert.That(group.RootPart.Shape.ExtraParams, Is.EqualTo(new byte[] { 0 }), "no parameter at all again");
        }

        [Test]
        public void TheLegacyMaterialsOfTheFaceAreNeverTouched()
        {
            SceneObjectGroup group = Rez();
            RenderMaterial legacy = new RenderMaterial(UUID.Random(), UUID.Random());
            group.RootPart.Shape.RenderMaterials.AddMaterial(legacy);
            byte[] before = group.RootPart.Shape.RenderMaterials.ToBytes();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);
            m_service.SetMaterial(group.RootPart, 0, UUID.Zero, null);

            Assert.That(group.RootPart.Shape.RenderMaterials.ToBytes(), Is.EqualTo(before), "applying a PBR material leaves the legacy materials as they were: a viewer that does not draw PBR shows them");
        }

        [Test]
        public void ApplyingTheSameMaterialAndOverrideAgainChangesNothingAndTellsNoOne()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 1, Asset(1), Metal(0.25f));
            group.HasGroupChanged = false;
            int updates = group.RootPart.FullUpdateCounter;

            Assert.That(m_service.SetMaterial(group.RootPart, 1, Asset(1), Metal(0.25f)), Is.EqualTo(GltfChange.Applied));
            Assert.That(m_service.SetOverride(group.RootPart, 1, Metal(0.25f)), Is.EqualTo(GltfChange.Applied));
            Assert.That(m_service.SetMaterial(group.RootPart, 4, UUID.Zero, null), Is.EqualTo(GltfChange.Applied), "removing what is not there");

            Assert.That(group.HasGroupChanged, Is.False);
            Assert.That(group.RootPart.FullUpdateCounter, Is.EqualTo(updates));
        }

        [Test]
        public void AChildPrimTakesAMaterialOnItsOwnFacesAndTheRootIsUnchanged()
        {
            SceneObjectGroup group = Rez(children: 1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);

            Assert.That(m_service.SetMaterial(child, 3, Asset(1), Metal(0.5f)), Is.EqualTo(GltfChange.Applied));

            Assert.That(Faces(child), Is.EqualTo("3:1"));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
            Assert.That(child.Shape.RenderMaterials.GetOverride(3).Metallic, Is.EqualTo(0.5f));
        }

        [Test]
        public void APrimThatIsNotInALiveObjectIsRefused()
        {
            SceneObjectPart loose = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(1, 1, 1), Quaternion.Identity, Vector3.Zero, false);
            SceneObjectGroup gone = Rez();
            m_scene.DeleteSceneObject(gone, true);

            Assert.That(m_service.SetMaterial(null, 0, Asset(1), null), Is.EqualTo(GltfChange.ObjectGone));
            Assert.That(m_service.SetMaterial(loose, 0, Asset(1), null), Is.EqualTo(GltfChange.ObjectGone));
            Assert.That(m_service.SetMaterial(gone.RootPart, 0, Asset(1), null), Is.EqualTo(GltfChange.ObjectGone));
            Assert.That(m_service.SetOverride(gone.RootPart, 0, Metal(1)), Is.EqualTo(GltfChange.ObjectGone));
        }

        // ---- setting an override

        [Test]
        public void AnOverrideIsSetOnAFaceThatHasAMaterialAndReplacesWhatItHadWhole()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 2, Asset(1), Metal(0.25f));
            group.HasGroupChanged = false;
            int updates = group.RootPart.FullUpdateCounter;

            Assert.That(m_service.SetOverride(group.RootPart, 2, new GltfOverride { Roughness = 0.75f }), Is.EqualTo(GltfChange.Applied));

            GltfOverride now = group.RootPart.Shape.RenderMaterials.GetOverride(2);
            Assert.That(now.Roughness, Is.EqualTo(0.75f));
            Assert.That(now.Metallic, Is.Null, "the viewer sends the face's whole override: replaced");
            Assert.That(group.HasGroupChanged, Is.True, "an override is stored with the object");
            Assert.That(group.RootPart.FullUpdateCounter, Is.EqualTo(updates), "an override change is not an object update: the override message is stage 17e's, to viewers that have the prim");
            Assert.That(Faces(group.RootPart), Is.EqualTo("2:1"), "the material is untouched");
        }

        [Test]
        public void AnOverrideForAFaceWithNoMaterialIsRefusedAndNothingChanges()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);
            group.HasGroupChanged = false;

            Assert.That(m_service.SetOverride(group.RootPart, 3, Metal(0.5f)), Is.EqualTo(GltfChange.NoMaterialOnFace));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
            Assert.That(group.HasGroupChanged, Is.False);
        }

        [Test]
        public void ClearingAnOverrideNeedsNoMaterialAndNullAndEmptyClear()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), Metal(0.25f));
            m_service.SetMaterial(group.RootPart, 1, Asset(1), Metal(0.25f));

            Assert.That(m_service.SetOverride(group.RootPart, 0, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(m_service.SetOverride(group.RootPart, 1, new GltfOverride()), Is.EqualTo(GltfChange.Applied));
            Assert.That(m_service.SetOverride(group.RootPart, 4, null), Is.EqualTo(GltfChange.Applied), "nothing to clear on a face with no material");

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
            Assert.That(Faces(group.RootPart), Is.EqualTo("0:1,1:1"), "the materials stay");
        }

        [Test]
        public void SideMinusOneSetsTheOverrideOfTheFacesThatHaveAMaterialAndRefusesWhenNoneHasOne()
        {
            SceneObjectGroup group = Rez();
            Assert.That(m_service.SetOverride(group.RootPart, -1, Metal(0.5f)), Is.EqualTo(GltfChange.NoMaterialOnFace), "no face has a material");
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);

            m_service.SetMaterial(group.RootPart, 1, Asset(1), null);
            m_service.SetMaterial(group.RootPart, 4, Asset(2), null);
            Assert.That(m_service.SetOverride(group.RootPart, -1, Metal(0.5f)), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1, 4 }), "only the faces that have a material");
            Assert.That(m_service.SetOverride(group.RootPart, -1, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        [Test]
        public void AnOverrideThatCannotBeKeptIsRefused()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);

            Assert.That(m_service.SetOverride(group.RootPart, 0, new GltfOverride { Metallic = float.NaN }), Is.EqualTo(GltfChange.BadOverride));
            Assert.That(m_service.SetMaterial(group.RootPart, 0, Asset(2), new GltfOverride { Roughness = float.PositiveInfinity }), Is.EqualTo(GltfChange.BadOverride));

            Assert.That(Faces(group.RootPart), Is.EqualTo("0:1"), "the refused apply did not apply its material either");
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        // ---- the observer's limit: 7168 bytes for the whole override message

        [Test]
        public void AnOverrideThatWouldBreakTheMessageLimitIsRefusedAndThePrimStaysAsItWas()
        {
            m_service.FaceCountOf = part => 45;   // a real prim has at most nine faces and nine of the longest overrides are 6855 bytes: the limit is only reachable with more faces
            SceneObjectGroup group = Rez();
            int accepted = 0;
            for (int face = 0; face < 14; face++)
            {
                Assert.That(m_service.SetMaterial(group.RootPart, face, Asset(face + 1), null), Is.EqualTo(GltfChange.Applied));
            }
            group.HasGroupChanged = false;

            GltfChange result = GltfChange.Applied;
            for (int face = 0; face < 14 && result == GltfChange.Applied; face++)
            {
                result = m_service.SetOverride(group.RootPart, face, Heavy());
                if (result == GltfChange.Applied)
                    accepted++;
            }

            Assert.That(result, Is.EqualTo(GltfChange.OverrideTooLarge));
            Assert.That(accepted, Is.InRange(8, 13), "a dozen or so of the longest overrides fit");
            Assert.That(GltfOverrideMessage.Fits(group.RootPart.Shape.RenderMaterials.GetOverrides(), 45), Is.True, "what is stored always fits");
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(accepted), "the refused one left no trace");
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride((uint)accepted), Is.Null);
        }

        [Test]
        public void AnApplyWithAnOverrideThatBreaksTheLimitAppliesNoMaterialEither()
        {
            m_service.FaceCountOf = part => 45;
            SceneObjectGroup group = Rez();

            Assert.That(m_service.SetMaterial(group.RootPart, -1, Asset(1), Heavy()), Is.EqualTo(GltfChange.TooManyMaterials), "forty-five faces: too many materials first");
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);

            m_service.FaceCountOf = part => 12;
            Assert.That(m_service.SetMaterial(group.RootPart, -1, Asset(1), Heavy()), Is.EqualTo(GltfChange.OverrideTooLarge), "twelve faces of the longest override are over 7168 bytes: refused whole");
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        // ---- stage 17f: the two changes a script makes that a viewer's request cannot say (read each face's own override, change part of it)

        private static GltfOverride WithTransformAndMetal()
        {
            return new GltfOverride
            {
                Metallic = 0.25f, BaseColor = new[] { 0.5f, 0.5f, 0.5f, 0.5f }, BaseColorTexture = Guid.NewGuid(),
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 0.5f, 0.25f }, Scale = new[] { 2f, 3f }, Rotation = 1f },
                NormalTransform = new GltfTextureTransform { Scale = new[] { 4f, 5f } },
            };
        }

        [Test]
        public void ChangeOverrideChangesPartOfEachFacesOwnOverrideAndKeepsTheRest()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), new GltfOverride { Metallic = 0.25f });
            m_service.SetMaterial(group.RootPart, 1, Asset(1), new GltfOverride { Roughness = 0.75f });

            Assert.That(m_service.ChangeOverride(group.RootPart, -1, o => o.Emissive = new[] { 1f, 0f, 0f }), Is.EqualTo(GltfChange.Applied));

            RenderMaterials render = group.RootPart.Shape.RenderMaterials;
            Assert.That(render.GetOverride(0).Metallic, Is.EqualTo(0.25f), "face 0 kept its own value");
            Assert.That(render.GetOverride(0).Roughness, Is.Null);
            Assert.That(render.GetOverride(1).Roughness, Is.EqualTo(0.75f), "face 1 kept its own value");
            Assert.That(render.GetOverride(1).Metallic, Is.Null);
            Assert.That(render.GetOverride(0).Emissive, Is.EqualTo(new[] { 1f, 0f, 0f }));
            Assert.That(render.GetOverride(1).Emissive, Is.EqualTo(new[] { 1f, 0f, 0f }));
            Assert.That(render.GetOverride(2), Is.Null, "a face with no material takes none under -1");
        }

        [Test]
        public void ChangeOverrideHandsTheCallerACopyAndNothingIsStoredWhenTheCallerThrows()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), Metal(0.25f));
            GltfOverride stored = group.RootPart.Shape.RenderMaterials.GetOverride(0);

            m_service.ChangeOverride(group.RootPart, 0, o => o.Metallic = 0.9f);

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(0).Metallic, Is.EqualTo(0.9f));
            Assert.That(stored.Metallic, Is.EqualTo(0.25f), "the record that was stored is not edited in place");
            Assert.That(() => m_service.ChangeOverride(group.RootPart, 0, o => throw new InvalidOperationException()), Throws.InvalidOperationException);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(0).Metallic, Is.EqualTo(0.9f));
        }

        [Test]
        public void ChangeOverrideOnAFaceWithNoMaterialIsRefusedAndClearingIsNot()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);
            group.HasGroupChanged = false;

            Assert.That(m_service.ChangeOverride(group.RootPart, 3, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.NoMaterialOnFace));
            Assert.That(m_service.ChangeOverride(group.RootPart, -1, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.Applied), "face 0 has one");
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 0 }));

            Assert.That(m_service.ChangeOverride(group.RootPart, 3, o => { }), Is.EqualTo(GltfChange.Applied), "a change that leaves nothing is a clear: any face");
            Assert.That(m_service.ChangeOverride(group.RootPart, 0, o => o.Metallic = null), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty, "an override that is left with nothing in it is dropped");
        }

        [Test]
        public void ChangeOverrideRefusesWhenNoFaceHasAMaterialUnderMinusOne()
        {
            SceneObjectGroup group = Rez();

            Assert.That(m_service.ChangeOverride(group.RootPart, -1, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.NoMaterialOnFace));
            Assert.That(m_service.ChangeOverride(group.RootPart, 6, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.BadFace));
            Assert.That(m_service.ChangeOverride(group.RootPart, -2, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.BadFace));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        [Test]
        public void ChangeOverrideNormalisesAndRefusesWhatCannotBeKeptAndChangesNoFace()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, -1, Asset(1), null);
            group.HasGroupChanged = false;

            Assert.That(m_service.ChangeOverride(group.RootPart, -1, o => o.Roughness = float.NaN), Is.EqualTo(GltfChange.BadOverride));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
            Assert.That(group.HasGroupChanged, Is.False);

            Assert.That(m_service.ChangeOverride(group.RootPart, 0, o => o.Roughness = 7f), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(0).Roughness, Is.EqualTo(1f), "clamped as every override is");
        }

        [Test]
        public void ChangeOverrideThatWouldBreakTheMessageLimitOnTheLastFaceChangesNoFace()
        {
            m_service.FaceCountOf = part => 12;
            SceneObjectGroup group = Rez();
            // The first nine faces already hold a long override; the change makes all twelve long, which is over 7168 bytes.
            for (int face = 0; face < 12; face++)
                m_service.SetMaterial(group.RootPart, face, Asset(face + 1), null);
            for (int face = 0; face < 8; face++)
                Assert.That(m_service.SetOverride(group.RootPart, face, Heavy()), Is.EqualTo(GltfChange.Applied));
            List<GltfOverride> before = group.RootPart.Shape.RenderMaterials.GetOverrides();
            group.HasGroupChanged = false;

            Assert.That(m_service.ChangeOverride(group.RootPart, -1, o => { GltfOverride heavy = Heavy(); o.BaseColorTexture = heavy.BaseColorTexture; o.NormalTexture = heavy.NormalTexture; o.MetallicRoughnessTexture = heavy.MetallicRoughnessTexture;
                o.EmissiveTexture = heavy.EmissiveTexture; o.BaseColor = heavy.BaseColor; o.Emissive = heavy.Emissive; o.Metallic = heavy.Metallic; o.Roughness = heavy.Roughness; o.AlphaMode = heavy.AlphaMode;
                o.AlphaCutoff = heavy.AlphaCutoff; o.DoubleSided = heavy.DoubleSided; o.BaseColorTransform = heavy.BaseColorTransform; o.NormalTransform = heavy.NormalTransform;
                o.MetallicRoughnessTransform = heavy.MetallicRoughnessTransform; o.EmissiveTransform = heavy.EmissiveTransform; }), Is.EqualTo(GltfChange.OverrideTooLarge));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.EqualTo(before), "none of the twelve faces changed");
            Assert.That(group.HasGroupChanged, Is.False);
        }

        [Test]
        public void ChangeOverrideThatChangesNothingMarksNothing()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), Metal(0.25f));
            group.HasGroupChanged = false;

            Assert.That(m_service.ChangeOverride(group.RootPart, 0, o => o.Metallic = 0.25f), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.HasGroupChanged, Is.False);
        }

        [Test]
        public void ChangeOverrideOnAPrimThatIsGoneIsRefused()
        {
            SceneObjectGroup group = Rez();
            m_scene.DeleteSceneObject(group, true);

            Assert.That(m_service.ChangeOverride(group.RootPart, 0, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.ObjectGone));
        }

        [Test]
        public void ANewMaterialKeepingTransformsKeepsEachFacesTransformsAndDropsEverythingElse()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), WithTransformAndMetal());
            m_service.SetMaterial(group.RootPart, 1, Asset(1), new GltfOverride { BaseColorTransform = new GltfTextureTransform { Rotation = 2f }, Roughness = 0.5f });

            Assert.That(m_service.SetMaterialKeepingTransforms(group.RootPart, -1, Asset(2)), Is.EqualTo(GltfChange.Applied));

            Assert.That(Faces(group.RootPart), Is.EqualTo("0:2,1:2,2:2,3:2,4:2,5:2"));
            GltfOverride face0 = group.RootPart.Shape.RenderMaterials.GetOverride(0);
            Assert.That(face0.BaseColorTransform.Rotation, Is.EqualTo(1f));
            Assert.That(face0.BaseColorTransform.Scale, Is.EqualTo(new[] { 2f, 3f }));
            Assert.That(face0.BaseColorTransform.Offset, Is.EqualTo(new[] { 0.5f, 0.25f }));
            Assert.That(face0.NormalTransform.Scale, Is.EqualTo(new[] { 4f, 5f }), "every texture's transform stays");
            Assert.That(face0.Metallic, Is.Null, "the factors go");
            Assert.That(face0.BaseColor, Is.Null);
            Assert.That(face0.BaseColorTexture, Is.Null, "the override textures go");
            GltfOverride face1 = group.RootPart.Shape.RenderMaterials.GetOverride(1);
            Assert.That(face1.BaseColorTransform.Rotation, Is.EqualTo(2f), "each face keeps its own");
            Assert.That(face1.Roughness, Is.Null);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(2), Is.Null, "a face that had no override has none");
        }

        [Test]
        public void ANewMaterialKeepingTransformsIsAllFacesOrNoneAndRemovalKeepsOnlyTheTransforms()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), WithTransformAndMetal());
            group.HasGroupChanged = false;

            Assert.That(m_service.SetMaterialKeepingTransforms(group.RootPart, 6, Asset(2)), Is.EqualTo(GltfChange.BadFace));
            Assert.That(Faces(group.RootPart), Is.EqualTo("0:1"));
            Assert.That(group.HasGroupChanged, Is.False);

            Assert.That(m_service.SetMaterialKeepingTransforms(group.RootPart, 0, UUID.Zero), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
            GltfOverride kept = group.RootPart.Shape.RenderMaterials.GetOverrides().Single();
            Assert.That(kept.BaseColorTransform.Scale, Is.EqualTo(new[] { 2f, 3f }), "removing a material keeps the face's texture transforms (Second Life, beta grid, case clears-null)");
            Assert.That(kept.NormalTransform.Scale, Is.EqualTo(new[] { 4f, 5f }));
            Assert.That(kept.Metallic, Is.Null, "and nothing else");
            Assert.That(kept.BaseColor, Is.Null);
            Assert.That(kept.BaseColorTexture, Is.Null);

            // The viewer's way, SetMaterial, still takes the whole override with a removed material.
            m_service.SetMaterial(group.RootPart, 0, Asset(1), WithTransformAndMetal());
            Assert.That(m_service.SetMaterial(group.RootPart, 0, UUID.Zero, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty, "no material, no override, transforms included");
        }

        [Test]
        public void ChangeOverrideOfAScriptKeepsOnlyTheTransformsOnAFaceWithNoMaterialAndTheViewersWayRefusesIt()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 1, Asset(1), null);

            // The viewer's rule: an override is for a face that has a material.
            Assert.That(m_service.ChangeOverride(group.RootPart, 0, o => o.Metallic = 0.5f), Is.EqualTo(GltfChange.NoMaterialOnFace));

            // A script's: what is left on a face with no material is its texture transforms.
            Action<GltfOverride> change = o =>
            {
                o.Metallic = 0.5f;
                o.BaseColorTexture = Guid.NewGuid();
                o.NormalTransform = new GltfTextureTransform { Scale = new[] { 4f, 5f } };
            };
            Assert.That(m_service.ChangeOverride(group.RootPart, -1, change, true), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(1).Metallic, Is.EqualTo(0.5f), "the face with a material has the whole change");
            GltfOverride bare = group.RootPart.Shape.RenderMaterials.GetOverride(0);
            Assert.That(bare.NormalTransform.Scale, Is.EqualTo(new[] { 4f, 5f }));
            Assert.That(bare.Metallic, Is.Null);
            Assert.That(bare.BaseColorTexture, Is.Null);

            // A change that gives a face with no material no transform keeps nothing new there, and is no refusal.
            Assert.That(m_service.ChangeOverride(group.RootPart, 3, o => o.Roughness = 0.5f, true), Is.EqualTo(GltfChange.Applied));
            GltfOverride still = group.RootPart.Shape.RenderMaterials.GetOverride(3);
            Assert.That(still.Roughness, Is.Null);
            Assert.That(still.NormalTransform.Scale, Is.EqualTo(new[] { 4f, 5f }), "what the face had is still there");
            Assert.That(m_service.ChangeOverride(group.RootPart, 5, o => { o.NormalTransform = null; o.Roughness = 0.5f; }, true), Is.EqualTo(GltfChange.Applied));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(5), Is.Null, "a face with nothing and no transform to give");
        }

        [Test]
        public void ANewMaterialKeepingTransformsThatIsTheSameChangesNothingButTheFactors()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), new GltfOverride { BaseColorTransform = new GltfTextureTransform { Rotation = 2f } });
            group.HasGroupChanged = false;

            Assert.That(m_service.SetMaterialKeepingTransforms(group.RootPart, 0, Asset(1)), Is.EqualTo(GltfChange.Applied));

            Assert.That(group.HasGroupChanged, Is.False, "the same material and only transforms: as it was");
        }

        // ---- the client's extra parameter still changes nothing

        [Test]
        public void ObjectExtraParamsOfType0x80StillChangesNothing()
        {
            m_scene.Permissions.OnEditObject += (objectId, editorId, scene, mask) => true;   // permitted: it is the rule about the parameter that is tested
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 1, Asset(1), null);
            byte[] hostile = new byte[1 + 17];
            hostile[0] = 1;
            hostile[1] = 3;
            Asset(77).GetBytes().CopyTo(hostile, 2);
            group.HasGroupChanged = false;

            m_scene.SceneContents.UpdateExtraParam(m_owner, group.RootPart.LocalId, PrimitiveBaseShape.RenderMaterialParamType, true, hostile);

            Assert.That(Faces(group.RootPart), Is.EqualTo("1:1"));
            Assert.That(group.HasGroupChanged, Is.False);
        }

        // ---- telling viewers: the refusal's re-send goes to the asker only

        private ScenePresence Present(MockClientAPI client)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private MockClientAPI Viewer(params SceneObjectPart[] seen)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence presence = Present(client);
            foreach (SceneObjectPart part in seen)
                presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate);
            client.PrimitivesSent.Clear();
            return client;
        }

        [Test]
        public void ARefusedRequestPutsThePrimBackForTheAskerAndForNoOneElse()
        {
            SceneObjectGroup group = Rez();
            MockClientAPI asker = Viewer(group.RootPart);
            MockClientAPI bystander = Viewer(group.RootPart);

            m_service.SendAsItIs(asker.AgentId, group.RootPart);

            Assert.That(asker.PrimitivesSent.Count, Is.EqualTo(1), "the prim as it is: the viewer's prediction is replaced");
            Assert.That(bystander.PrimitivesSent, Is.Empty, "no one else is sent anything for a refused entry");
        }

        [Test]
        public void ThePrimIsNotSentToAnAgentThatWasNeverSentItNorToOneWhoIsNotHere()
        {
            SceneObjectGroup group = Rez();
            MockClientAPI stranger = Viewer();   // a viewer that has not been sent the prim: a refusal is not a way to ask for objects out of view

            m_service.SendAsItIs(stranger.AgentId, group.RootPart);
            m_service.SendAsItIs(UUID.Random(), group.RootPart);
            m_service.SendAsItIs(stranger.AgentId, null);

            Assert.That(stranger.PrimitivesSent, Is.Empty);
        }

        [Test]
        public void AnAppliedMaterialIsNotSentToTheAskerByTheServiceItself()
        {
            // The scene's own update loop sends a full update to every viewer that has the prim, the one that asked included: the service sends nothing of its own for a change.
            SceneObjectGroup group = Rez();
            MockClientAPI asker = Viewer(group.RootPart);

            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);

            Assert.That(asker.PrimitivesSent, Is.Empty);
        }

        [Test]
        public void AnAgentMayReadItsInventoryForARequestThirtyTimesAMinuteAndAnotherAgentStillMay()
        {
            UUID a = UUID.Random(), b = UUID.Random();

            Assert.That(Enumerable.Range(0, 30).Select(_ => m_service.TryTakeInventoryRead(a)), Is.All.True);
            Assert.That(m_service.TryTakeInventoryRead(a), Is.False, "the 31st in the minute");
            Assert.That(m_service.TryTakeInventoryRead(b), Is.True);
        }

        // ---- the shape's lock (brief 17 review, finding 6): an apply must not be lost to a concurrent extra-parameter edit

        [Test]
        public void AnOverrideSetWhileAViewersExtraParametersAreEditedIsNeverLost()
        {
            // UpdateExtraParam copies the shape, changes the copy and assigns it; the service changes the shape in place. Without one lock an apply that lands between the copy and the assignment is reported applied
            // and then lost. One thread edits the light parameter (what a viewer's ObjectExtraParams does); the other sets face 0's override to a rising value and publishes each value after the set returned. After
            // each edit the first thread reads what the face holds: it must be at least what had been published before the read, or an applied value was lost.
            const int Iterations = 2000;
            SceneObjectGroup group = Rez();
            SceneObjectPart part = group.RootPart;
            Assert.That(m_service.SetMaterial(part, 0, Asset(1), null), Is.EqualTo(GltfChange.Applied));
            int published = 0;
            int lost = 0;
            System.Threading.Barrier start = new System.Threading.Barrier(2);

            System.Threading.Tasks.Task setter = System.Threading.Tasks.Task.Run(() =>
            {
                start.SignalAndWait();
                for (int i = 1; i <= Iterations; i++)
                {
                    GltfChange change = m_service.SetOverride(part, 0, Metal(i / 4000f));
                    if (change != GltfChange.Applied)
                        throw new InvalidOperationException("the set was " + change);
                    System.Threading.Volatile.Write(ref published, i);
                }
            });
            System.Threading.Tasks.Task editor = System.Threading.Tasks.Task.Run(() =>
            {
                start.SignalAndWait();
                for (int i = 0; i < Iterations; i++)
                {
                    part.UpdateExtraParam(0x20, false, null);   // the light parameter, off
                    int seen = System.Threading.Volatile.Read(ref published);
                    float held;
                    lock (m_service.ShapeLock)
                        held = part.Shape.RenderMaterials.GetOverrides().FirstOrDefault(o => o.Face == 0)?.Metallic ?? 0f;   // none yet before the first set
                    if (held < seen / 4000f - 1e-6f)
                        System.Threading.Interlocked.Increment(ref lost);
                }
            });
            System.Threading.Tasks.Task.WaitAll(setter, editor);

            Assert.That(lost, Is.EqualTo(0), "an applied override was lost to a concurrent extra-parameter edit " + lost + " times of " + Iterations);
            Assert.That(part.Shape.RenderMaterials.GetOverrides().Single(o => o.Face == 0).Metallic, Is.EqualTo(Iterations / 4000f).Within(1e-6f), "the face holds the last value set");
        }

        // ---- the wait gate (brief 17 review, finding 2): a request that waits for an arriving item holds an HTTP thread, so one request of an agent waits at a time and four of the region

        [Test]
        public void AnAgentWaitsOnceAtATimeAndAnotherAgentStillMay()
        {
            UUID a = UUID.Random(), b = UUID.Random();

            Assert.That(m_service.TryEnterWait(a), Is.True);
            Assert.That(m_service.TryEnterWait(a), Is.False, "a second request of the same agent that would wait is refused");
            Assert.That(m_service.TryEnterWait(b), Is.True, "another agent's still waits");

            m_service.LeaveWait(a);
            Assert.That(m_service.TryEnterWait(a), Is.True, "and the agent waits again once its wait is left");
        }

        [Test]
        public void AtMostFourRequestsOfTheRegionWaitAtOnceAndALeftWaitFreesASlot()
        {
            UUID[] agents = Enumerable.Range(0, 5).Select(_ => UUID.Random()).ToArray();

            Assert.That(agents.Take(4).Select(m_service.TryEnterWait), Is.All.True);
            Assert.That(m_service.TryEnterWait(agents[4]), Is.False, "a fifth agent's is refused at once");

            m_service.LeaveWait(agents[0]);
            Assert.That(m_service.TryEnterWait(agents[4]), Is.True);
            Assert.That(m_service.TryEnterWait(agents[0]), Is.False, "the four are full again");
        }

        [Test]
        public void LeavingAWaitThatWasNeverEnteredFreesNothing()
        {
            UUID[] agents = Enumerable.Range(0, 4).Select(_ => UUID.Random()).ToArray();
            foreach (UUID agent in agents)
                m_service.TryEnterWait(agent);

            m_service.LeaveWait(UUID.Random());

            Assert.That(m_service.TryEnterWait(UUID.Random()), Is.False, "the region still has four waiting");
        }
    }

    /// <summary>The one test-only view of how many material entries a shape's extra parameters carry when written.</summary>
    internal static class ShapeExtraParamsReader
    {
        public static int ReadBackMaterialCount(this PrimitiveBaseShape shape)
        {
            PrimitiveBaseShape read = PrimitiveBaseShape.CreateBox();
            read.ReadInExtraParamsBytes(shape.ExtraParams);
            return read.GltfMaterials.Count;
        }
    }
}
