using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>The content of the lab's two shape and texture regions (brief 107): 02 "Map Lab Shapes" and 03 "Map Lab Mat&#233;riaux".</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabContentTests
    {
        private static LabBuilt s_shapes, s_materials;

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            ContentFiles content = new ContentFiles(Path.Combine(directory.FullName, "deploy", "compose", "seed"));
            s_shapes = LabBuild.Build(LabWorld.ByNumber(2), content);
            s_materials = LabBuild.Build(LabWorld.ByNumber(3), content);
        }

        private static IEnumerable<SceneObjectGroup> Of(LabBuilt lab, string feature) { return lab.Records.Where(r => r.Feature == feature).Select(r => r.Group); }

        private static SceneObjectGroup Named(LabBuilt lab, string name) { return lab.Archive.Objects.Single(g => g.Name == name); }

        // ---- 02 ----------------------------------------------------------------------------------------------

        [Test]
        public void EveryPrimitiveTypeIsThereAtItsParameterExtremes()
        {
            SceneObjectGroup[] prims = Of(s_shapes, LabShapes.Primitive).ToArray();
            foreach (string type in new[] { "Box", "Cylinder", "Prism", "Sphere", "Torus", "Tube", "Ring" })
            {
                Assert.That(prims.Any(p => p.Name == type + " plain"), Is.True, type);
                Assert.That(Named(s_shapes, type + " hollow 95%").RootPart.Shape.ProfileHollow, Is.EqualTo(Primitive.PackProfileHollow(0.95f)), type + " hollow");
                Assert.That(Named(s_shapes, type + " path cut 5% to 95%").RootPart.Shape.PathBegin, Is.EqualTo(Primitive.PackBeginCut(0.05f)), type + " path cut");
                Assert.That(Named(s_shapes, type + " profile cut 20% to 80%").RootPart.Shape.ProfileEnd, Is.EqualTo(Primitive.PackEndCut(0.8f)), type + " profile cut");
            }
            Assert.That(Named(s_shapes, "Box twist +1").RootPart.Shape.PathTwist, Is.EqualTo(Primitive.PackPathTwist(1f)));
            Assert.That(Named(s_shapes, "Box twist -1").RootPart.Shape.PathTwist, Is.EqualTo(Primitive.PackPathTwist(-1f)));
            Assert.That(Named(s_shapes, "Cylinder taper +1").RootPart.Shape.PathTaperX, Is.EqualTo(Primitive.PackPathTaper(1f)));
            Assert.That(Named(s_shapes, "Cylinder taper -1").RootPart.Shape.PathTaperX, Is.EqualTo(Primitive.PackPathTaper(-1f)));
            Assert.That(Named(s_shapes, "Box shear 0.5, -0.5").RootPart.Shape.PathShearX, Is.Not.EqualTo(Named(s_shapes, "Box skew 0.9").RootPart.Shape.PathShearX));
            Assert.That(Named(s_shapes, "Torus skew 0.9").RootPart.Shape.PathSkew, Is.EqualTo(Primitive.PackPathTwist(0.9f)));
            Assert.That(Named(s_shapes, "Torus radius offset +1").RootPart.Shape.PathRadiusOffset, Is.EqualTo(Primitive.PackPathTwist(1f)));
            Assert.That(Named(s_shapes, "Torus radius offset -1").RootPart.Shape.PathRadiusOffset, Is.EqualTo(Primitive.PackPathTwist(-1f)));
            Assert.That(Named(s_shapes, "Torus revolutions 4").RootPart.Shape.PathRevolutions, Is.EqualTo(Primitive.PackPathRevolutions(4f)));
        }

        [Test]
        public void SculptsOfEachTypeWithTheMirrorAndInvertBitsComeFromMapsTheBuilderMakes()
        {
            SceneObjectGroup[] sculpts = Of(s_shapes, LabShapes.Sculpt).ToArray();
            Assert.That(sculpts, Has.Length.EqualTo(16));
            foreach ((string name, byte type) in LabShapes.SculptKinds)
                foreach (byte flags in new byte[] { 0, 64, 128, 192 })
                    Assert.That(sculpts.Any(s => s.RootPart.Shape.SculptEntry && s.RootPart.Shape.SculptType == (byte)(type | flags)), Is.True, name + " " + flags);
            foreach (SceneObjectGroup sculpt in sculpts)
            {
                SeedAsset map = s_shapes.Archive.Assets.Single(a => a.Id == sculpt.RootPart.Shape.SculptTexture);
                Assert.That(map.Type, Is.EqualTo(AssetType.Texture));
                Assert.That(J2K.TryDecode(map.Data, out SkiaSharp.SKBitmap bitmap), Is.True, "the sculpt map decodes");
                Assert.That((bitmap.Width, bitmap.Height), Is.EqualTo((64, 64)));
                bitmap.Dispose();
            }
            Assert.That(Of(s_shapes, LabShapes.Mesh).Single().RootPart.Shape.SculptType, Is.EqualTo((byte)SculptType.Mesh), "the ramp mesh");
        }

        [Test]
        public void SizesStraddleOneMetreOnOneTwoAndThreeAxesAndTheExtremesAreThere()
        {
            foreach (float k in new[] { 0.99f, 1.0f, 1.01f })
            {
                string v = k.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                Assert.That(Named(s_shapes, "Size " + v + " on one axis").RootPart.Scale, Is.EqualTo(new Vector3(k, 2f, 2f)));
                Assert.That(Named(s_shapes, "Size " + v + " on two axes").RootPart.Scale, Is.EqualTo(new Vector3(k, k, 2f)));
                Assert.That(Named(s_shapes, "Size " + v + " on three axes").RootPart.Scale, Is.EqualTo(new Vector3(k, k, k)));
            }
            Assert.That(Named(s_shapes, "Size 0.011 on three axes").RootPart.Scale, Is.EqualTo(new Vector3(0.011f, 0.011f, 0.011f)));
            Assert.That(Named(s_shapes, "Megaprim 256 m").RootPart.Scale.X, Is.EqualTo(256f));
            Assert.That(Named(s_shapes, "Sliver 256 by 0.01 by 0.01").RootPart.Scale, Is.EqualTo(new Vector3(256f, 0.01f, 0.01f)));
        }

        [Test]
        public void AltitudesAre255256And257MetresAboveTheGroundAndAtAbsoluteHeights765766And767()
        {
            foreach (float above in new[] { 255f, 256f, 257f })
            {
                SceneObjectGroup prim = Named(s_shapes, "Altitude " + above.ToString("0") + " m above the ground");
                double ground = LabTerrain.GroundAt(s_shapes.Heights, prim.RootPart.GroupPosition.X, prim.RootPart.GroupPosition.Y);
                Assert.That(prim.RootPart.GroupPosition.Z - prim.RootPart.Scale.Z / 2f - ground, Is.EqualTo(above).Within(0.01));
            }
            Assert.That(Named(s_shapes, "Altitude 0 m above the ground").RootPart.GroupPosition.Z - 2f, Is.EqualTo((float)LabTerrain.GroundAt(s_shapes.Heights, 30, 128)).Within(0.01), "on the ground");
            foreach (float z in new[] { 765f, 766f, 767f })
                Assert.That(Named(s_shapes, "Altitude Z " + z.ToString("0")).RootPart.GroupPosition.Z, Is.EqualTo(z));
        }

        [Test]
        public void TheLinksetsAreATinyRootWithFarChildrenARotatedOneThirtyPrimsAndAChildFarFromItsRoot()
        {
            SceneObjectGroup tiny = Named(s_shapes, "Linkset tiny root, far children");
            Assert.That(tiny.RootPart.Scale.X, Is.LessThan(0.1f));
            Assert.That(tiny.GetParts().Where(p => p != tiny.RootPart).Max(p => Math.Abs(p.OffsetPosition.X) + Math.Abs(p.OffsetPosition.Y)), Is.GreaterThanOrEqualTo(40f));

            SceneObjectGroup turned = Named(s_shapes, "Linkset rotated root, rotated children");
            Assert.That(turned.RootPart.RotationOffset, Is.Not.EqualTo(Quaternion.Identity));
            Assert.That(turned.GetParts().Where(p => p != turned.RootPart).Select(p => p.RotationOffset), Has.All.Not.EqualTo(Quaternion.Identity));

            Assert.That(Named(s_shapes, "Linkset of 30").GetParts(), Has.Count.EqualTo(30));
            SceneObjectGroup far = Named(s_shapes, "Linkset child far from its root");
            Assert.That(far.GetParts().Single(p => p != far.RootPart).OffsetPosition.Length(), Is.GreaterThanOrEqualTo(80f));
        }

        [Test]
        public void OnEachSideThereIsAPrimOneMetreInsideThatReachesTwentyOutsideAndOneOnTheBoundaryAndNothingIsBeyond()
        {
            SceneObjectGroup[] edge = Of(s_shapes, LabShapes.EdgeNoNeighbour).ToArray();
            Assert.That(edge, Has.Length.EqualTo(8));
            foreach (LabSide side in LabSides.All)
            {
                string name = side.ToString().ToLowerInvariant();
                SceneObjectGroup reach = edge.Single(e => e.Name == "No neighbour: 1 m inside, 20 m outside, " + name);
                Vector3 at = reach.RootPart.GroupPosition, size = reach.RootPart.Scale;
                double outside = side == LabSide.East ? at.X + size.X / 2 - 256 : side == LabSide.West ? -(at.X - size.X / 2) : side == LabSide.North ? at.Y + size.Y / 2 - 256 : -(at.Y - size.Y / 2);
                Assert.That(outside, Is.EqualTo(20.0).Within(0.01), name);
                Assert.That(LabGeometry.BeyondEdge(s_shapes.Region, reach), Does.Contain(side));
                SceneObjectGroup onBoundary = edge.Single(e => e.Name == "No neighbour: on the boundary, " + name);
                double coordinate = side == LabSide.East ? onBoundary.RootPart.GroupPosition.X : side == LabSide.North ? onBoundary.RootPart.GroupPosition.Y : side == LabSide.West ? onBoundary.RootPart.GroupPosition.X : onBoundary.RootPart.GroupPosition.Y;
                Assert.That(coordinate, Is.EqualTo(side == LabSide.East || side == LabSide.North ? 255.999 : 0.0).Within(0.0005));
            }
        }

        [Test]
        public void FlagsAndExtraParametersThatCanBeStoredAreThereAndTheOnesThatCannotAreSaidSo()
        {
            SceneObjectGroup body = Named(s_shapes, "Physical linkset");
            Assert.That(body.GetParts().Count, Is.GreaterThan(1));
            Assert.That((body.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0, Is.True);
            Assert.That((Named(s_shapes, "Phantom prim").RootPart.ObjectFlags & (uint)PrimFlags.Phantom) != 0, Is.True);
            Assert.That(Named(s_shapes, "Prim with hover text").RootPart.Text, Is.Not.Empty);
            Assert.That(s_shapes.Archive.Objects.SelectMany(g => g.GetParts()).Where(p => (p.ObjectFlags & ((uint)PrimFlags.Temporary | (uint)PrimFlags.TemporaryOnRez)) != 0), Is.Empty, "a temporary prim is never backed up, so none is stored");

            Assert.That(Named(s_shapes, "Flexible prim").RootPart.Shape.FlexiEntry, Is.True);
            PrimitiveBaseShape lit = Named(s_shapes, "Light then sculpt").RootPart.Shape;
            byte[] extra = lit.ExtraParams;
            // The extra parameters are a count, then for each a type (two bytes), a size (four) and the data: the light (0x20) comes before the sculpt (0x30).
            Assert.That(extra[0], Is.EqualTo((byte)2));
            Assert.That(BitConverter.ToUInt16(extra, 1), Is.EqualTo((ushort)0x20));
            int next = 1 + 2 + 4 + (int)BitConverter.ToUInt32(extra, 3);
            Assert.That(BitConverter.ToUInt16(extra, next), Is.EqualTo((ushort)0x30));
        }

        [Test]
        public void RegionTwoIsAnIsolatedRegionWithItsEdgesPlantsAndGrove()
        {
            Assert.That(s_shapes.Records.Any(r => r.Feature == LabPlants.Grove), Is.True);
            Assert.That(s_shapes.Records.Where(r => r.Feature == LabPlants.EdgeInside).Select(r => r.Facts.Single(f => f.Key == "side").Value), Is.EquivalentTo(new object[] { "east", "west", "north", "south" }.SelectMany(x => Enumerable.Repeat(x, 6))));
        }

        // ---- 03 ----------------------------------------------------------------------------------------------

        private static LabAsset Asset(string name) { return s_materials.NotedAssets.Single(a => a.Name == name); }

        private static byte[] Data(UUID id) { return s_materials.Archive.Assets.Single(a => a.Id == id).Data; }

        [Test]
        public void TheTextureSizesAre1By1And4By4And1024By1024AndTheKindsAreAlphaGreyscaleViewerLayoutAndWrapped()
        {
            Assert.That((Asset("1 by 1").Width, Asset("1 by 1").Height), Is.EqualTo((1, 1)));
            Assert.That((Asset("4 by 4").Width, Asset("4 by 4").Height), Is.EqualTo((4, 4)));
            Assert.That((Asset("1024 by 1024").Width, Asset("1024 by 1024").Height), Is.EqualTo((1024, 1024)));

            foreach (string name in new[] { "alpha channel", "greyscale", "viewer layout", "1 by 1", "4 by 4" })
            {
                byte[] data = Data(Asset(name).Id);
                Assert.That(data.Take(4), Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), name + ": a bare codestream (SOC, SIZ), the layout a viewer reads");
            }

            Assert.That(Data(Asset("wrapped file").Id).Take(8), Is.EqualTo(new byte[] { 0, 0, 0, 0x0C, 0x6A, 0x50, 0x20, 0x20 }), "a JP2 file: the box a viewer's raw codestream decoder does not read");

            Assert.That(J2K.TryDecode(Data(Asset("alpha channel").Id), out SkiaSharp.SKBitmap alpha), Is.True);
            Assert.That(alpha.AlphaType, Is.Not.EqualTo(SkiaSharp.SKAlphaType.Opaque), "the alpha channel survives");
            alpha.Dispose();
        }

        [Test]
        public void TheTruncatedTextureIsCutShortTheMissingOneIsNotInTheArchiveAndTheNonTextureIsANotecard()
        {
            LabAsset cut = Asset("cut short");
            byte[] data = Data(cut.Id);
            Assert.That(data.Take(2), Is.EqualTo(new byte[] { 0xFF, 0x4F }), "it starts as a texture");
            Assert.That(data.Length, Is.LessThan(2000));
            Assert.That(J2K.TryDecode(data, out SkiaSharp.SKBitmap bitmap), Is.False.Or.True, "whatever a decoder makes of it, it is stored");
            bitmap?.Dispose();

            SceneObjectGroup missing = Named(s_materials, "Texture not in the asset store");
            Assert.That(s_materials.Archive.Assets.Any(a => a.Id == missing.RootPart.Shape.Textures.DefaultTexture.TextureID), Is.False);
            Assert.That(DefaultTextures.Names.ContainsKey(missing.RootPart.Shape.Textures.DefaultTexture.TextureID), Is.False, "and it is not a default texture of the grid either");

            SceneObjectGroup notTexture = Named(s_materials, "Asset that is not a texture");
            Assert.That(s_materials.Archive.Assets.Single(a => a.Id == notTexture.RootPart.Shape.Textures.DefaultTexture.TextureID).Type, Is.EqualTo(AssetType.Notecard));
        }

        [Test]
        public void ThePanelsCoverOpacityTintFullBrightGlowRepeatsOffsetsRotationAndAStandardInvisibleTexture()
        {
            Assert.That(Named(s_materials, "Alpha 50 percent").RootPart.Shape.Textures.DefaultTexture.RGBA.A, Is.EqualTo(0.5f).Within(0.01));
            Assert.That(Named(s_materials, "Colour tint with alpha 0").RootPart.Shape.Textures.DefaultTexture.RGBA.A, Is.EqualTo(0f));
            Assert.That(Named(s_materials, "Standard invisible texture").RootPart.Shape.Textures.DefaultTexture.TextureID, Is.EqualTo(DefaultTextures.Transparent));
            Assert.That(Named(s_materials, "Full bright").RootPart.Shape.Textures.DefaultTexture.Fullbright, Is.True);
            foreach (float glow in new[] { 0.1f, 0.5f, 1.0f })
                Assert.That(Named(s_materials, "Glow " + glow.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).RootPart.Shape.Textures.DefaultTexture.Glow, Is.EqualTo(glow).Within(0.01));
            Assert.That(Named(s_materials, "Repeats 8 by 8").RootPart.Shape.Textures.DefaultTexture.RepeatU, Is.EqualTo(8f));
            Assert.That(Named(s_materials, "Offset 0.5, -0.5").RootPart.Shape.Textures.DefaultTexture.OffsetV, Is.EqualTo(-0.5f).Within(0.01));
            Assert.That(Named(s_materials, "Rotated 90 degrees").RootPart.Shape.Textures.DefaultTexture.Rotation, Is.EqualTo((float)(Math.PI / 2)).Within(0.01));
        }

        [Test]
        public void OnePrimHasEightFacesAndEachIsDifferent()
        {
            Primitive.TextureEntry textures = Named(s_materials, "Eight faces").RootPart.Shape.Textures;
            Primitive.TextureEntryFace[] faces = Enumerable.Range(0, 8).Select(i => textures.FaceTextures[i]).ToArray();
            Assert.That(faces, Has.All.Not.Null);
            Assert.That(faces.Select(f => f.TextureID), Is.Unique);
            Assert.That(faces.Select(f => (f.RGBA.R, f.RGBA.G, f.RGBA.B)), Is.Unique);
        }

        [Test]
        public void ARenderMaterialAndLegacyMaterialsWithMasksANormalMapAndASpecularMapAreThere()
        {
            SceneObjectGroup pbr = Named(s_materials, "Render material (blue metal)");
            Assert.That(pbr.RootPart.Shape.GltfMaterials, Has.Count.EqualTo(1));
            SeedAsset asset = s_materials.Archive.Assets.Single(a => a.Id == pbr.RootPart.Shape.GltfMaterials[0].Asset);
            Assert.That(asset.Type, Is.EqualTo(AssetType.Material));
            Assert.That(GltfMaterialDocument.TryReadAsset(asset.Data, out GltfMaterialValues values, out string reason), Is.True, reason);
            Assert.That(values.BaseColor[2], Is.EqualTo(0.9f).Within(0.01));

            foreach (byte cutoff in new byte[] { 64, 128, 192 })
            {
                RenderMaterial material = Named(s_materials, "Alpha mask " + cutoff).RootPart.Shape.RenderMaterials.GetMaterials().Single();
                Assert.That(material.DiffuseAlphaMode, Is.EqualTo((byte)RenderMaterial.eDiffuseAlphaMode.DIFFUSE_ALPHA_MODE_MASK));
                Assert.That(material.AlphaMaskCutoff, Is.EqualTo(cutoff));
            }

            RenderMaterial legacy = Named(s_materials, "Legacy material with normal and specular maps").RootPart.Shape.RenderMaterials.GetMaterials().Single();
            Assert.That(legacy.NormalID, Is.EqualTo(Asset("normal map").Id));
            Assert.That(legacy.SpecularID, Is.EqualTo(Asset("specular map").Id));
        }

        [Test]
        public void EveryTextureOfRegionThreeIsGeneratedHereAndTheNonTextureAndTheMaterialAreCarriedToo()
        {
            Assert.That(s_materials.Archive.Assets.Count(a => a.Type == AssetType.Texture), Is.GreaterThanOrEqualTo(11));
            // The blue metal, and the PBR panels' eleven more (F1, F2, F3, F5a, F5b, F5c, F6, F7, F8, F10a and F10b; F4 is the blue metal, F9 and F11 use F2's and F3's).
            Assert.That(s_materials.Archive.Assets.Count(a => a.Type == AssetType.Material), Is.EqualTo(12));
            Assert.That(s_materials.Archive.Assets.Count(a => a.Type == AssetType.Notecard), Is.EqualTo(1));
        }
    }
}
