using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a face stores for PBR materials (handoff brief 17 stage a, ADR 0042 points 1 and 2): the material is the viewer's own extra parameter 0x80, written last and
    /// only when there is one, in the region database blob, the Thoosa snapshot and, as an element of its own, object XML; the overrides ride in the render materials
    /// record. An object with no PBR is stored byte for byte as it was (the golden values below were captured from the code before this change).
    /// </summary>
    [TestFixture]
    public class GltfMaterialStorageTests
    {
        private static readonly UUID A = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID B = new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        private static readonly UUID C = new UUID("01234567-89ab-cdef-0123-456789abcdef");

        // A box with every other extra parameter: flexible, light, sculpt, projection, and the animated mesh mark. 112 bytes, captured before this change.
        private const string EveryOtherParameterHex =
            "051000100000008F1469020000803F00000040000040402000100000007F3FBF7F0000A0400000003F0000403F300011000000123456781234123412341234567890120540001C000000ABCDEFAB1234123412341234567890120000803F000000400000003F70000400000001000000";

        // The Thoosa snapshot of a plain box, and of the same with one legacy material, captured before this change.
        private const string PlainSnapshotHex =
            "080112508955674724CB43ED920B47CAED15465F0000000000000000803F000000803F000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001A010028104864506478099A0100A8010195020000803F950200000000950200000000950200000000AD020000803FC20300";
        private static readonly string OneLegacyMaterialSnapshotHex = PlainSnapshotHex.Remove(PlainSnapshotHex.Length - 2) + "67" +
            "0A650A1209CE1FC254FCA9702711C49F0FA0D7CA9F7F124F0A12091111111122223333114444555555555555250000803F2D0000803F3A1209AAAAAAAABBBBCCCC11DDDDEEEEEEEEEEEE550000803F5D0000803F68FF0170FF0178FF018001FF01880133980101";

        // The top-level elements of that box's object XML, in order, captured before this change.
        private const string EveryOtherParameterElements =
            "TextureEntry,PathBegin,PathCurve,PathEnd,PathRadiusOffset,PathRevolutions,PathScaleX,PathScaleY,PathShearX,PathShearY,PathSkew,PathTaperX,PathTaperY,PathTwist,PathTwistBegin,PCode,ProfileBegin,ProfileEnd,ProfileCurve,ProfileHollow,ProfileShape,HollowShape,Scale,State,PreferredPhysicsShape,RenderMaterialsBytes,SculptEntry,SculptTexture,SculptType,VertexCount,HighLODBytes,MidLODBytes,LowLODBytes,LowestLODBytes,FlexiEntry,FlexiSoftness,FlexiTension,FlexiDrag,FlexiGravity,FlexiWind,FlexiForceX,FlexiForceY,FlexiForceZ,LightEntry,LightColorR,LightColorG,LightColorB,LightColorA,LightRadius,LightCutoff,LightFalloff,LightIntensity,ProjectionEntry,ProjectionTextureUUID,ProjectionFOV,ProjectionFocus,ProjectionAmbiance,ExtendedMeshFlags";

        private static PrimitiveBaseShape EveryOtherParameter()
        {
            PrimitiveBaseShape full = PrimitiveBaseShape.CreateBox();
            full.FlexiEntry = true;
            full.FlexiSoftness = 2;
            full.FlexiTension = 1.5f;
            full.FlexiDrag = 2f;
            full.FlexiGravity = 0.5f;
            full.FlexiWind = 0.25f;
            full.FlexiForceX = 1;
            full.FlexiForceY = 2;
            full.FlexiForceZ = 3;
            full.LightEntry = true;
            full.LightColorR = 0.5f;
            full.LightColorG = 0.25f;
            full.LightColorB = 0.75f;
            full.LightRadius = 5f;
            full.LightCutoff = 0.5f;
            full.LightFalloff = 0.75f;
            full.LightIntensity = 0.5f;
            full.SculptEntry = true;
            full.SculptTexture = new UUID("12345678-1234-1234-1234-123456789012");
            full.SculptType = 5;
            full.ProjectionEntry = true;
            full.ProjectionTextureUUID = new UUID("abcdefab-1234-1234-1234-123456789012");
            full.ProjectionFOV = 1f;
            full.ProjectionFocus = 2f;
            full.ProjectionAmbiance = 0.5f;
            full.ExtendedMeshFlags = 1;
            return full;
        }

        private static byte[] Entry(byte face, UUID id)
        {
            return new[] { face }.Concat(id.GetBytes()).ToArray();
        }

        // ---- the blob: what is written ----

        [Test]
        public void ABoxWithNoMaterialStillHasTheEmptyBlob()
        {
            // Characterisation: green before the change, and it must stay so.
            Assert.That(PrimitiveBaseShape.CreateBox().ExtraParams, Is.EqualTo(new byte[] { 0 }));
        }

        [Test]
        public void ABoxWithEveryOtherParameterAndNoMaterialIsByteForByteWhatItWas()
        {
            // Characterisation: green before the change, and it must stay so.
            Assert.That(Convert.ToHexString(EveryOtherParameter().ExtraParams), Is.EqualTo(EveryOtherParameterHex));
        }

        [Test]
        public void ABoxWhoseMaterialsWereAllRemovedIsTheEmptyBlobAgain()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            Assert.That(shape.SetGltfMaterial(3, A), Is.True);
            Assert.That(shape.ExtraParams, Is.Not.EqualTo(new byte[] { 0 }));
            shape.SetGltfMaterial(3, UUID.Zero);
            Assert.That(shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));

            shape.SetGltfMaterial(1, A);
            shape.SetGltfMaterial(2, B);
            shape.ClearGltfMaterials();
            Assert.That(shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));
            Assert.That(Convert.ToHexString(EveryOtherParameterWithAndWithoutAMaterial()), Is.EqualTo(EveryOtherParameterHex));
        }

        private static byte[] EveryOtherParameterWithAndWithoutAMaterial()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetGltfMaterial(4, A);
            shape.SetGltfMaterial(4, UUID.Zero);
            return shape.ExtraParams;
        }

        [Test]
        public void OneFaceIsWrittenInTheViewersLayout()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(2, A);

            // count 1; type 0x0080 and size 18 (1 + 17), little-endian; the entry count 1; face 2 and the 16 bytes of the id.
            byte[] expected = new byte[] { 1, 0x80, 0x00, 18, 0, 0, 0, 1 }.Concat(Entry(2, A)).ToArray();
            Assert.That(shape.ExtraParams, Is.EqualTo(expected));
        }

        [Test]
        public void ThreeFacesAreWrittenSortedByFaceWhateverTheOrderTheyWereSet()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(5, C);
            shape.SetGltfMaterial(0, A);
            shape.SetGltfMaterial(3, B);

            // size 52 (1 + 3 * 17) is 0x34.
            byte[] expected = new byte[] { 1, 0x80, 0x00, 0x34, 0, 0, 0, 3 }.Concat(Entry(0, A)).Concat(Entry(3, B)).Concat(Entry(5, C)).ToArray();
            Assert.That(shape.ExtraParams, Is.EqualTo(expected));
            Assert.That(shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 0, 3, 5 }));
        }

        [Test]
        public void SettingAFacesMaterialAgainReplacesItAndANullIdRemovesIt()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(1, A);
            shape.SetGltfMaterial(2, B);
            shape.SetGltfMaterial(1, C);
            Assert.That(shape.GltfMaterials.Count, Is.EqualTo(2));
            Assert.That(shape.GltfMaterials[0].Asset, Is.EqualTo(C));

            shape.SetGltfMaterial(1, UUID.Zero);
            Assert.That(shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2 }));
            shape.SetGltfMaterial(7, UUID.Zero);   // removing what is not there is not an error
            Assert.That(shape.GltfMaterials.Count, Is.EqualTo(1));
        }

        [Test]
        public void AFaceOfFortyFiveOrMoreIsRefusedAndTheFifteenthEntryToo()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            Assert.That(shape.SetGltfMaterial(44, A), Is.True);
            Assert.That(shape.SetGltfMaterial(45, A), Is.False);
            Assert.That(shape.SetGltfMaterial(255, A), Is.False);
            Assert.That(shape.GltfMaterials.Count, Is.EqualTo(1));

            shape = PrimitiveBaseShape.CreateBox();
            for (byte face = 0; face < 14; face++)
                Assert.That(shape.SetGltfMaterial(face, A), Is.True);
            Assert.That(shape.SetGltfMaterial(14, A), Is.False, "more than 14 is not a parameter the viewers accept");
            Assert.That(shape.SetGltfMaterial(3, B), Is.True, "but a face that already has one can be changed");
            Assert.That(shape.GltfMaterials.Count, Is.EqualTo(14));
        }

        [Test]
        public void TheParameterIsWrittenLastAfterTheExtendedMeshMark()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetGltfMaterial(1, A);
            shape.SetGltfMaterial(6, B);

            byte[] without = Convert.FromHexString(EveryOtherParameterHex);
            byte[] expected = new byte[] { 6 }.Concat(without.Skip(1)).Concat(new byte[] { 0x80, 0x00, 35, 0, 0, 0, 2 }).Concat(Entry(1, A)).Concat(Entry(6, B)).ToArray();

            Assert.That(shape.ExtraParams, Is.EqualTo(expected));
            Assert.That(without.Skip(without.Length - 10).Take(2), Is.EqualTo(new byte[] { 0x70, 0x00 }), "the mark is the last parameter without it, so the material follows it");
        }

        [Test]
        public void TheCountByteCountsTheParameter()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.FlexiEntry = true;
            shape.SetGltfMaterial(0, A);
            Assert.That(shape.ExtraParams[0], Is.EqualTo(2));
        }

        // ---- the blob: what is read ----

        private static byte[] Param(ushort type, int declaredLength, byte[] data)
        {
            byte[] bytes = new byte[6 + data.Length];
            bytes[0] = (byte)(type & 0xFF);
            bytes[1] = (byte)(type >> 8);
            bytes[2] = (byte)(declaredLength & 0xFF);
            bytes[3] = (byte)((declaredLength >> 8) & 0xFF);
            bytes[4] = (byte)((declaredLength >> 16) & 0xFF);
            bytes[5] = (byte)((declaredLength >> 24) & 0xFF);
            Array.Copy(data, 0, bytes, 6, data.Length);
            return bytes;
        }

        private static byte[] Blob(int count, params byte[][] parts)
        {
            return new byte[] { (byte)count }.Concat(parts.SelectMany(p => p)).ToArray();
        }

        private static byte[] Material(byte declaredCount, params byte[][] entries)
        {
            return new[] { declaredCount }.Concat(entries.SelectMany(e => e)).ToArray();
        }

        private static byte[] MaterialParam(byte declaredCount, params byte[][] entries)
        {
            byte[] data = Material(declaredCount, entries);
            return Param(0x80, data.Length, data);
        }

        private static byte[] LightData()
        {
            return new PrimitiveBaseShape { LightEntry = true, LightRadius = 5f, LightIntensity = 0.5f }.GetLightBytes();
        }

        private static PrimitiveBaseShape Read(byte[] blob)
        {
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            Assert.DoesNotThrow(() => read.ExtraParams = blob);
            return read;
        }

        [Test]
        public void ABlobWithTheParameterIsReadBackAndWrittenAgainByteForByte()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetGltfMaterial(1, A);
            shape.SetGltfMaterial(6, B);

            PrimitiveBaseShape read = Read(shape.ExtraParams);

            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 6 }));
            Assert.That(read.GltfMaterials[0].Asset, Is.EqualTo(A));
            Assert.That(read.GltfMaterials[1].Asset, Is.EqualTo(B));
            Assert.That(read.ExtraParams, Is.EqualTo(shape.ExtraParams));
            Assert.That(read.AnimatedMeshEnabled && read.FlexiEntry && read.LightEntry && read.SculptEntry && read.ProjectionEntry, Is.True, "the other parameters are intact");
        }

        [Test]
        public void ABlobWithoutTheParameterLeavesTheShapeWithNoMaterial()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(1, A);
            shape.ExtraParams = Blob(1, Param(0x20, 16, LightData()));
            Assert.That(shape.GltfMaterials, Is.Empty);
            Assert.That(shape.LightEntry, Is.True);
        }

        [Test]
        public void ABlobWithAnUnknownParameterBeforeTheMaterialIsStillReadToTheEnd()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x55, 3, new byte[] { 9, 9, 9 }), MaterialParam(1, Entry(4, A))));
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 4 }));
        }

        [Test]
        public void TheParameterBeforeAnotherOneDoesNotHideIt()
        {
            PrimitiveBaseShape read = Read(Blob(2, MaterialParam(1, Entry(4, A)), Param(0x20, 16, LightData())));
            Assert.That(read.GltfMaterials.Count, Is.EqualTo(1));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.LightRadius, Is.EqualTo(5f));
        }

        [Test]
        public void FourteenEntriesAreTheMostAndAreAccepted()
        {
            byte[][] entries = Enumerable.Range(0, 14).Select(i => Entry((byte)i, UUID.Random())).ToArray();
            PrimitiveBaseShape read = Read(Blob(1, MaterialParam(14, entries)));
            Assert.That(read.GltfMaterials.Count, Is.EqualTo(14));
        }

        [Test]
        public void FifteenEntriesAreIgnoredAsAWholeAndTheNextParameterIsStillRead()
        {
            byte[][] entries = Enumerable.Range(0, 15).Select(i => Entry((byte)i, UUID.Random())).ToArray();
            PrimitiveBaseShape read = Read(Blob(2, MaterialParam(15, entries), Param(0x20, 16, LightData())));
            Assert.That(read.GltfMaterials, Is.Empty);
            Assert.That(read.LightEntry, Is.True);
        }

        [Test]
        public void AnEntryCountOfZeroIsIgnored()
        {
            PrimitiveBaseShape read = Read(Blob(2, MaterialParam(0), Param(0x20, 16, LightData())));
            Assert.That(read.GltfMaterials, Is.Empty);
            Assert.That(read.LightEntry, Is.True);
        }

        [Test]
        public void ASizeThatIsNotOnePlusSeventeenTimesTheCountIsIgnoredAndTheNextParameterIsStillRead()
        {
            byte[] oneEntryAndAnExtraByte = Material(1, Entry(1, A)).Concat(new byte[] { 7 }).ToArray();   // 19 bytes
            byte[] countSaysTwoOnlyOneThere = Material(2, Entry(1, A));                                       // 18 bytes
            byte[] countSaysOneButTwoThere = Material(1, Entry(1, A), Entry(2, B));                           // 35 bytes
            byte[] justTheCount = new byte[] { 1 };                                                          // 1 byte

            foreach (byte[] data in new[] { oneEntryAndAnExtraByte, countSaysTwoOnlyOneThere, countSaysOneButTwoThere, justTheCount })
            {
                PrimitiveBaseShape read = Read(Blob(2, Param(0x80, data.Length, data), Param(0x20, 16, LightData())));
                Assert.That(read.GltfMaterials, Is.Empty, "size " + data.Length);
                Assert.That(read.LightEntry, Is.True, "and the reader was not thrown off by it: size " + data.Length);
            }
        }

        [Test]
        public void AParameterOfSizeZeroIsIgnoredAndTheNextParameterIsStillRead()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x80, 0, new byte[0]), Param(0x20, 16, LightData())));
            Assert.That(read.GltfMaterials, Is.Empty);
            Assert.That(read.LightEntry, Is.True);
        }

        [Test]
        public void AFaceOfFortyFiveOrMoreIsDroppedAndTheOthersKept()
        {
            PrimitiveBaseShape read = Read(Blob(1, MaterialParam(4, Entry(44, A), Entry(45, B), Entry(200, B), Entry(1, C))));
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 44 }), "sorted by face, 44 kept, 45 and 200 dropped");
        }

        [Test]
        public void ANullIdIsDroppedAndTheOthersKept()
        {
            PrimitiveBaseShape read = Read(Blob(1, MaterialParam(2, Entry(1, UUID.Zero), Entry(2, A))));
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void ARepeatedFaceKeepsTheFirstEntry()
        {
            PrimitiveBaseShape read = Read(Blob(1, MaterialParam(3, Entry(2, A), Entry(2, B), Entry(1, C))));
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(read.GltfMaterials[1].Asset, Is.EqualTo(A));
        }

        [Test]
        public void ATruncatedParameterIsIgnoredWithoutAnErrorAndTheEarlierOnesSurvive()
        {
            // Declared whole, cut short by the end of the blob.
            byte[] data = Material(2, Entry(1, A), Entry(2, B));
            byte[] cut = Blob(2, Param(0x20, 16, LightData()), Param(0x80, data.Length, data.Take(20).ToArray()));
            PrimitiveBaseShape read = Read(cut);
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AParameterThatClaimsFourGigabytesStopsTheReadAndKeepsTheEarlierOnes()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x20, 16, LightData()), Param(0x80, -1, Material(1, Entry(1, A)))));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AParameterThatClaimsMoreThanIsLeftIsIgnored()
        {
            byte[] data = Material(1, Entry(1, A));
            PrimitiveBaseShape read = Read(Blob(2, Param(0x20, 16, LightData()), Param(0x80, data.Length + 1, data)));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.GltfMaterials, Is.Empty);
        }

        [Test]
        public void EveryTruncationOfABlobWithAMaterialReadsWithoutAnError()
        {
            PrimitiveBaseShape full = EveryOtherParameter();
            for (byte face = 0; face < 8; face++)
                full.SetGltfMaterial(face, UUID.Random());
            byte[] blob = full.ExtraParams;

            for (int length = 0; length <= blob.Length; length++)
                Read(blob.Take(length).ToArray());
        }

        [Test]
        public void TheEntriesAreNeverAnExceptionWhateverIsInTheBytes()
        {
            Random random = new Random(11);
            for (int n = 0; n < 2000; n++)
            {
                byte[] noise = new byte[random.Next(0, 80)];
                random.NextBytes(noise);
                if (noise.Length > 0)
                    noise[0] = (byte)random.Next(1, 4);
                if (noise.Length > 2 && random.Next(2) == 0)
                {
                    noise[1] = 0x80;
                    noise[2] = 0;
                }
                Read(noise);
            }
        }

        // ---- the 255-byte bound ----

        [Test]
        public void TheWorstRealPrimIsWithinTheBoundAndKeptWhole()
        {
            // A nine-face prim with flexible, light, projection and a material on every face: 239 bytes (ADR 0042, the spike).
            PrimitiveBaseShape prim = PrimitiveBaseShape.CreateBox();
            prim.FlexiEntry = true;
            prim.LightEntry = true;
            prim.ProjectionEntry = true;
            for (byte face = 0; face < 9; face++)
                prim.SetGltfMaterial(face, UUID.Random());

            Assert.That(prim.ExtraParams.Length, Is.EqualTo(239));
            Assert.That(Read(prim.ExtraParams).GltfMaterials.Count, Is.EqualTo(9));
        }

        [Test]
        public void TheWorstRealMeshIsWithinTheBoundAndKeptWhole()
        {
            // An eight-face mesh with sculpt, light, projection, the animated mesh mark and eight materials: 233 bytes.
            PrimitiveBaseShape mesh = PrimitiveBaseShape.CreateBox();
            mesh.SculptEntry = true;
            mesh.SculptTexture = UUID.Random();
            mesh.SculptType = 5;
            mesh.LightEntry = true;
            mesh.ProjectionEntry = true;
            mesh.ExtendedMeshFlags = 1;
            for (byte face = 0; face < 8; face++)
                mesh.SetGltfMaterial(face, UUID.Random());

            Assert.That(mesh.ExtraParams.Length, Is.EqualTo(233));
            Assert.That(Read(mesh.ExtraParams).GltfMaterials.Count, Is.EqualTo(8));
        }

        [Test]
        public void EveryParameterWithNineFacesIsTwoHundredSeventyTwoBytesCutToFitHighestFacesFirst()
        {
            PrimitiveBaseShape hostile = EveryOtherParameter();
            for (byte face = 0; face < 9; face++)
                hostile.SetGltfMaterial(face, UUID.Random());

            byte[] blob = hostile.ExtraParams;

            Assert.That(blob.Length, Is.EqualTo(255), "272 bytes whole; eight entries fit exactly, a ninth does not");
            PrimitiveBaseShape read = Read(blob);
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(Enumerable.Range(0, 8)), "face 8, the highest, is the one dropped");
            Assert.That(read.AnimatedMeshEnabled && read.FlexiEntry && read.LightEntry && read.SculptEntry && read.ProjectionEntry, Is.True, "the other parameters are untouched");
            Assert.That(hostile.GltfMaterials.Count, Is.EqualTo(9), "the shape itself still holds all nine: only what is written is cut");
        }

        [Test]
        public void FourteenEntriesWithEveryOtherParameterAreCutToFitAndNeverOverTheBound()
        {
            PrimitiveBaseShape hostile = Read(Blob(6, Param(0x10, 16, EveryOtherParameter().GetFlexiBytes()), Param(0x20, 16, LightData()),
                Param(0x30, 17, EveryOtherParameter().GetSculptBytes()), Param(0x40, 28, EveryOtherParameter().GetProjectionBytes()),
                Param(0x70, 4, new byte[] { 1, 0, 0, 0 }), MaterialParam(14, Enumerable.Range(0, 14).Select(i => Entry((byte)i, UUID.Random())).ToArray())));
            Assert.That(hostile.GltfMaterials.Count, Is.EqualTo(14), "the premise: a stored blob like this is accepted");

            byte[] blob = hostile.ExtraParams;

            Assert.That(blob.Length, Is.LessThanOrEqualTo(255));
            Assert.That(Read(blob).GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(Enumerable.Range(0, 8)));
        }

        [Test]
        public void AShapeThatFitsIsNotCutWhateverTheFacesAre()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(44, A);
            shape.SetGltfMaterial(0, B);
            Assert.That(Read(shape.ExtraParams).GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 0, 44 }));
        }

        // ---- ObjectExtraParams ----

        private static SceneObjectPart PartWithMaterials()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(1, A);
            shape.SetGltfMaterial(4, B);
            return Group(shape).RootPart;   // a part in a group, as every part a client changes is
        }

        [Test]
        public void AClientsMaterialParameterChangesNothing()
        {
            // The viewer never sends it (LLViewerObject::parameterChanged asserts so); a client that does must not get round the asset rule of a later stage.
            SceneObjectPart part = PartWithMaterials();
            byte[] before = part.Shape.ExtraParams;

            byte[] hostile = Material(1, Entry(9, C));
            part.UpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, true, hostile);
            Assert.That(part.Shape.ExtraParams, Is.EqualTo(before), "in use, a different face");

            part.UpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, true, Material(2, Entry(1, C), Entry(4, C)));
            Assert.That(part.Shape.ExtraParams, Is.EqualTo(before), "in use, the same faces with another asset");

            part.UpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, false, new byte[0]);
            Assert.That(part.Shape.ExtraParams, Is.EqualTo(before), "not in use: it does not remove either");

            part.UpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, true, null);
            Assert.That(part.Shape.ExtraParams, Is.EqualTo(before), "and no data is no error");
        }

        [Test]
        public void AClientsMaterialParameterDoesNotEvenMarkTheObjectChangedForABackup()
        {
            SceneObjectPart part = PartWithMaterials();
            part.ParentGroup.HasGroupChanged = false;

            part.UpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, true, Material(1, Entry(9, C)));

            Assert.That(part.ParentGroup.HasGroupChanged, Is.False);
        }

        [Test]
        public void AClientsMaterialParameterChangesNothingOnAShapeWithNoMaterialEither()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.ReadInUpdateExtraParam(PrimitiveBaseShape.RenderMaterialParamType, true, Material(1, Entry(0, A)));
            Assert.That(shape.GltfMaterials, Is.Empty);
            Assert.That(shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));
        }

        [Test]
        public void TheMaterialsSurviveTheShapeCopyThatAnotherParameterUpdateMakes()
        {
            SceneObjectPart part = PartWithMaterials();

            part.UpdateExtraParam(0x20, true, LightData());

            Assert.That(part.Shape.LightEntry, Is.True, "the update itself was applied");
            Assert.That(part.Shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 4 }));
            Assert.That(part.Shape.GltfMaterials[0].Asset, Is.EqualTo(A));
            Assert.That(part.Shape.GltfMaterials[1].Asset, Is.EqualTo(B));
        }

        [Test]
        public void TheShapeCopyHasItsOwnList()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(1, A);
            PrimitiveBaseShape copy = shape.Copy();
            Assert.That(copy.GltfMaterials.Count, Is.EqualTo(1));

            copy.SetGltfMaterial(2, B);
            copy.SetGltfMaterial(1, UUID.Zero);

            Assert.That(shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1 }));
            Assert.That(copy.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2 }));

            shape.SetGltfMaterial(3, C);
            Assert.That(copy.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void TheShapeCopyCarriesTheOverrides()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            Assert.That(shape.Copy().RenderMaterials.GetOverride(1).Metallic, Is.EqualTo(0.5f));
        }

        // ---- object XML ----

        private static string Xml(PrimitiveBaseShape shape)
        {
            using (StringWriter writer = new StringWriter())
            {
                new XmlSerializer(typeof(PrimitiveBaseShape)).Serialize(writer, shape);
                return writer.ToString();
            }
        }

        private static PrimitiveBaseShape FromXml(string xml)
        {
            return (PrimitiveBaseShape)new XmlSerializer(typeof(PrimitiveBaseShape)).Deserialize(new StringReader(xml));
        }

        private static string[] ElementNames(string xml)
        {
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(xml);
            return doc.DocumentElement.ChildNodes.Cast<XmlNode>().Where(n => n is XmlElement).Select(n => n.Name).ToArray();
        }

        private static string WithElement(string element)
        {
            return Xml(PrimitiveBaseShape.CreateBox()).Replace("</PrimitiveBaseShape>", element + "</PrimitiveBaseShape>");
        }

        private static string Face(string index, string guid)
        {
            return "<Face><Index>" + index + "</Index><Asset><Guid>" + guid + "</Guid></Asset></Face>";
        }

        [Test]
        public void ObjectXmlWithNoMaterialHasNoElementForIt()
        {
            Assert.That(Xml(PrimitiveBaseShape.CreateBox()), Does.Not.Contain("GltfMaterials"));
            Assert.That(Xml(EveryOtherParameter()), Does.Not.Contain("GltfMaterials"));
        }

        [Test]
        public void ObjectXmlWithMaterialsHasTheElementWithAFacePerEntry()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetGltfMaterial(5, B);
            shape.SetGltfMaterial(2, A);

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(Xml(shape));
            XmlNode element = doc.DocumentElement.SelectSingleNode("GltfMaterials");

            Assert.That(element, Is.Not.Null);
            XmlNodeList faces = element.SelectNodes("Face");
            Assert.That(faces.Count, Is.EqualTo(2));
            Assert.That(faces[0].SelectSingleNode("Index").InnerText, Is.EqualTo("2"), "ascending by face");
            Assert.That(faces[0].SelectSingleNode("Asset/Guid").InnerText, Is.EqualTo(A.ToString()));
            Assert.That(faces[1].SelectSingleNode("Index").InnerText, Is.EqualTo("5"));
            Assert.That(faces[1].SelectSingleNode("Asset/Guid").InnerText, Is.EqualTo(B.ToString()));
        }

        [Test]
        public void TheMaterialsRoundTripThroughObjectXml()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetGltfMaterial(5, B);
            shape.SetGltfMaterial(2, A);

            PrimitiveBaseShape read = FromXml(Xml(shape));

            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2, 5 }));
            Assert.That(read.GltfMaterials[0].Asset, Is.EqualTo(A));
            Assert.That(read.GltfMaterials[1].Asset, Is.EqualTo(B));
            Assert.That(read.ExtraParams, Is.EqualTo(shape.ExtraParams));
        }

        [Test]
        public void ObjectXmlFromBeforeReadsAsNoMaterial()
        {
            PrimitiveBaseShape read = FromXml(Xml(PrimitiveBaseShape.CreateBox()));
            Assert.That(read.GltfMaterials, Is.Empty);
        }

        [Test]
        public void TheExistingElementsKeepTheirOrderAndTheNewOneComesAfterThem()
        {
            string[] before = EveryOtherParameterElements.Split(',');
            Assert.That(ElementNames(Xml(EveryOtherParameter())), Is.EqualTo(before), "without a material: exactly the elements, in the order, of before");

            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetGltfMaterial(1, A);
            Assert.That(ElementNames(Xml(shape)), Is.EqualTo(before.Concat(new[] { "GltfMaterials" })), "with one: the same, then the new element, after ExtendedMeshFlags");
        }

        [Test]
        public void HostileElementContentsAreReadStrictly()
        {
            string xml = WithElement("<GltfMaterials>" +
                Face("200", A.ToString()) +
                Face("45", A.ToString()) +
                Face("3", UUID.Zero.ToString()) +
                Face("2", A.ToString()) +
                Face("2", B.ToString()) +
                Face("-1", C.ToString()) +
                Face("44", C.ToString()) +
                "<Face><Index>7</Index></Face>" +
                "</GltfMaterials>");

            PrimitiveBaseShape read = FromXml(xml);

            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 2, 44 }), "face 200 and 45, the null id, the repeat, -1 and the face with no asset are all dropped");
            Assert.That(read.GltfMaterials[0].Asset, Is.EqualTo(A), "the first of a repeated face is the one kept");
        }

        [Test]
        public void MoreThanFourteenElementsAreIgnoredAsAWhole()
        {
            string xml = WithElement("<GltfMaterials>" + string.Concat(Enumerable.Range(0, 15).Select(i => Face(i.ToString(), UUID.Random().ToString()))) + "</GltfMaterials>");
            Assert.That(FromXml(xml).GltfMaterials, Is.Empty);
        }

        [Test]
        public void AnEmptyElementIsNoMaterial()
        {
            Assert.That(FromXml(WithElement("<GltfMaterials />")).GltfMaterials, Is.Empty);
        }

        [Test]
        public void TheWholeObjectXmlOfAGroupWithMaterialsAndOverridesRoundTrips()
        {
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            group.RootPart.Shape.SetGltfMaterial(1, A);
            group.RootPart.Shape.SetGltfMaterial(3, B);
            group.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f, BaseColorTexture = C.Guid });
            group.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 3, DoubleSided = true });

            SceneObjectGroup read = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true));

            Assert.That(read.RootPart.Shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(read.RootPart.Shape.RenderMaterials, Is.EqualTo(group.RootPart.Shape.RenderMaterials));
            Assert.That(read.RootPart.Shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(2));
        }

        [Test]
        public void ObjectXmlOfAGroupWithNoPbrIsTheSameWithTheMaterialsTakenOffAgain()
        {
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            string plain = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true);

            group.RootPart.Shape.SetGltfMaterial(1, A);
            group.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            Assert.That(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true), Is.Not.EqualTo(plain));

            group.RootPart.Shape.ClearGltfMaterials();
            group.RootPart.Shape.RenderMaterials.ClearOverrides();
            Assert.That(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true), Is.EqualTo(plain));
        }

        // ---- Thoosa ----

        [Test]
        public void TheThoosaSnapshotOfAPlainBoxIsByteForByteWhatItWas()
        {
            Assert.That(Convert.ToHexString(Snapshot(PrimitiveBaseShape.CreateBox())), Is.EqualTo(PlainSnapshotHex));
        }

        [Test]
        public void TheThoosaSnapshotOfABoxWithALegacyMaterialIsByteForByteWhatItWas()
        {
            PrimitiveBaseShape box = PrimitiveBaseShape.CreateBox();
            box.RenderMaterials.AddMaterial(new RenderMaterial(new UUID("11111111-2222-3333-4444-555555555555"), new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
            Assert.That(Convert.ToHexString(Snapshot(box)), Is.EqualTo(OneLegacyMaterialSnapshotHex));
        }

        [Test]
        public void TheThoosaSnapshotOfABoxWhosePbrWasTakenOffAgainIsByteForByteWhatItWas()
        {
            PrimitiveBaseShape box = PrimitiveBaseShape.CreateBox();
            box.SetGltfMaterial(2, A);
            box.RenderMaterials.SetOverride(new GltfOverride { Face = 2, Metallic = 0.5f });
            Assert.That(Convert.ToHexString(Snapshot(box)), Is.Not.EqualTo(PlainSnapshotHex));

            box.ClearGltfMaterials();
            box.RenderMaterials.ClearOverrides();
            Assert.That(Convert.ToHexString(Snapshot(box)), Is.EqualTo(PlainSnapshotHex));
        }

        [Test]
        public void TheThoosaBytesOfAGroupWithNoPbrDoNotChange()
        {
            // The same group written twice, once after a material and an override were put on and taken off again: length and bytes.
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            byte[] plain = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);

            group.RootPart.Shape.SetGltfMaterial(1, A);
            group.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            byte[] withPbr = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);
            group.RootPart.Shape.ClearGltfMaterials();
            group.RootPart.Shape.RenderMaterials.ClearOverrides();
            byte[] after = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);

            Assert.That(withPbr.Length, Is.GreaterThan(plain.Length));
            Assert.That(after.Length, Is.EqualTo(plain.Length));
            Assert.That(after, Is.EqualTo(plain));
        }

        [Test]
        public void AGroupWithMaterialsAndOverridesRoundTripsThroughThoosa()
        {
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            group.RootPart.Shape.SetGltfMaterial(1, A);
            group.RootPart.Shape.SetGltfMaterial(3, B);
            group.RootPart.Shape.RenderMaterials.SetOverride(GltfOverrideStorageSample());
            group.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 3, Roughness = 0f });

            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None));

            Assert.That(read.RootPart.Shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(read.RootPart.Shape.GltfMaterials[0].Asset, Is.EqualTo(A));
            Assert.That(read.RootPart.Shape.RenderMaterials, Is.EqualTo(group.RootPart.Shape.RenderMaterials));
            Assert.That(read.RootPart.Shape.RenderMaterials.GetOverride(3).Roughness, Is.EqualTo(0f), "an explicit zero is still present");
        }

        private static GltfOverride GltfOverrideStorageSample()
        {
            return new GltfOverride
            {
                Face = 1,
                BaseColorTexture = C.Guid,
                BaseColor = new[] { 0.5f, 0.25f, 0.125f, 1f },
                Metallic = 0.5f,
                AlphaMode = 1,
                DoubleSided = true,
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 0.5f, 0.25f }, Rotation = 1f },
            };
        }

        private static byte[] Snapshot(PrimitiveBaseShape shape)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, PrimShapeSnapshot.FromShape(shape));
                return ms.ToArray();
            }
        }

        private static SceneObjectGroup Group(PrimitiveBaseShape shape)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Zero, shape, new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Root";
            return new SceneObjectGroup(root);
        }
    }
}
