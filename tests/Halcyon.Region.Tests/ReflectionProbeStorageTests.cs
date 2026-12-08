using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a prim stores for a reflection probe (handoff brief 123 item B5, parity batch S1-8): the viewer's own extra parameter 0x90, nine bytes (an ambiance and a clip distance as little-endian floats, then
    /// a flag byte), written between the animated mesh mark and the PBR materials and only when the prim is a probe, in the region database blob, the Thoosa snapshot (a crossing) and, as an element of its own
    /// after every other, object XML. A prim that is no probe is stored byte for byte as it was (the golden values below are the ones the PBR storage tests hold, from the code before). A region of 10.0.x reads
    /// the parameter without harm, as one it does not keep (it skips an unknown type by its size), and saves the object without it.
    /// </summary>
    [TestFixture]
    public class ReflectionProbeStorageTests
    {
        private static readonly UUID A = new UUID("11111111-2222-3333-4444-555555555555");

        // A box with every other extra parameter: flexible, light, sculpt, projection, and the animated mesh mark. 112 bytes, as in the PBR storage tests.
        private const string EveryOtherParameterHex =
            "051000100000008F1469020000803F00000040000040402000100000007F3FBF7F0000A0400000003F0000403F300011000000123456781234123412341234567890120540001C000000ABCDEFAB1234123412341234567890120000803F000000400000003F70000400000001000000";

        private const string PlainSnapshotHex =
            "080112508955674724CB43ED920B47CAED15465F0000000000000000803F000000803F000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001A010028104864506478099A0100A8010195020000803F950200000000950200000000950200000000AD020000803FC20300";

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

        // The probe's nine bytes as the viewer packs them: the ambiance and the clip distance as little-endian floats, then the flags.
        private static byte[] ProbeData(float ambiance, float clip, byte flags)
        {
            return BitConverter.GetBytes(ambiance).Concat(BitConverter.GetBytes(clip)).Concat(new[] { flags }).ToArray();
        }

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

        private static byte[] ProbeParam(float ambiance, float clip, byte flags)
        {
            return Param(0x90, 9, ProbeData(ambiance, clip, flags));
        }

        private static byte[] Blob(int count, params byte[][] parts)
        {
            return new byte[] { (byte)count }.Concat(parts.SelectMany(p => p)).ToArray();
        }

        private static PrimitiveBaseShape Read(byte[] blob)
        {
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            Assert.DoesNotThrow(() => read.ExtraParams = blob);
            return read;
        }

        private static SceneObjectGroup Group(PrimitiveBaseShape shape)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Zero, shape, new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Root";
            return new SceneObjectGroup(root);
        }

        // ---- the shape's own rules ----

        [Test]
        public void ABoxIsNoProbeAndReadsAllZero()
        {
            PrimitiveBaseShape box = PrimitiveBaseShape.CreateBox();
            Assert.That(box.ReflectionProbeEntry, Is.False);
            Assert.That((box.ReflectionProbeAmbiance, box.ReflectionProbeClipDistance, box.ReflectionProbeFlags), Is.EqualTo((0f, 0f, (byte)0)));
        }

        [Test]
        public void AProbeKeepsWhatItWasGiven()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(0.5f, 10f, PrimitiveBaseShape.ReflectionProbeBox | PrimitiveBaseShape.ReflectionProbeMirror);

            Assert.That(shape.ReflectionProbeEntry, Is.True);
            Assert.That((shape.ReflectionProbeAmbiance, shape.ReflectionProbeClipDistance, shape.ReflectionProbeFlags), Is.EqualTo((0.5f, 10f, (byte)5)));
        }

        [TestCase(500f, -5f, 255, 100f, 0f, (byte)7, TestName = "OutOfRangeIsBroughtIntoRange")]
        [TestCase(-1f, 5000f, 8, 0f, 1024f, (byte)0, TestName = "BelowAndAboveTheOtherWay")]
        [TestCase(float.NaN, float.NaN, 3, 0f, 0f, (byte)3, TestName = "NotANumberIsZero")]
        [TestCase(float.PositiveInfinity, float.NegativeInfinity, -1, 100f, 0f, (byte)7, TestName = "InfinityIsTheEnd")]
        public void ValuesAreBroughtIntoTheViewersRange(float ambiance, float clip, int flags, float expectedAmbiance, float expectedClip, byte expectedFlags)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(ambiance, clip, flags);

            Assert.That((shape.ReflectionProbeAmbiance, shape.ReflectionProbeClipDistance, shape.ReflectionProbeFlags), Is.EqualTo((expectedAmbiance, expectedClip, expectedFlags)));
        }

        [Test]
        public void ATakenOffProbeKeepsNothingAndTurnedOnAgainStartsFromWhatItIsGiven()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(5f, 6f, 7);
            shape.ClearReflectionProbe();

            Assert.That(shape.ReflectionProbeEntry, Is.False);
            Assert.That((shape.ReflectionProbeAmbiance, shape.ReflectionProbeClipDistance, shape.ReflectionProbeFlags), Is.EqualTo((0f, 0f, (byte)0)));

            shape.SetReflectionProbe(1f, 2f, 0);
            Assert.That((shape.ReflectionProbeAmbiance, shape.ReflectionProbeClipDistance, shape.ReflectionProbeFlags), Is.EqualTo((1f, 2f, (byte)0)));
        }

        [Test]
        public void TheShapeCopyHasItsOwnProbe()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(1f, 2f, 1);
            PrimitiveBaseShape copy = shape.Copy();
            Assert.That((copy.ReflectionProbeEntry, copy.ReflectionProbeAmbiance, copy.ReflectionProbeClipDistance, copy.ReflectionProbeFlags), Is.EqualTo((true, 1f, 2f, (byte)1)));

            copy.SetReflectionProbe(9f, 8f, 4);
            shape.ClearReflectionProbe();
            Assert.That((copy.ReflectionProbeAmbiance, copy.ReflectionProbeClipDistance, copy.ReflectionProbeFlags), Is.EqualTo((9f, 8f, (byte)4)));
            Assert.That(shape.ReflectionProbeEntry, Is.False);
        }

        // ---- the blob: what is written ----

        [Test]
        public void ABoxWithNoProbeIsByteForByteWhatItWas()
        {
            Assert.That(PrimitiveBaseShape.CreateBox().ExtraParams, Is.EqualTo(new byte[] { 0 }));
            Assert.That(Convert.ToHexString(EveryOtherParameter().ExtraParams), Is.EqualTo(EveryOtherParameterHex));
        }

        [Test]
        public void ABoxWhoseProbeWasTakenOffIsTheEmptyBlobAgain()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(1f, 2f, 3);
            Assert.That(shape.ExtraParams, Is.Not.EqualTo(new byte[] { 0 }));
            shape.ClearReflectionProbe();
            Assert.That(shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));

            PrimitiveBaseShape full = EveryOtherParameter();
            full.SetReflectionProbe(1f, 2f, 3);
            full.ClearReflectionProbe();
            Assert.That(Convert.ToHexString(full.ExtraParams), Is.EqualTo(EveryOtherParameterHex));
        }

        [Test]
        public void AProbeIsWrittenInTheViewersLayout()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(0.5f, 10f, 5);

            // one parameter; type 0x90 and size 9, little-endian; 0.5f, 10f; the flags
            Assert.That(Convert.ToHexString(shape.ExtraParams), Is.EqualTo("01" + "9000" + "09000000" + "0000003F" + "00002041" + "05"));
        }

        [Test]
        public void TheParameterComesAfterTheAnimatedMeshMarkBeforeTheMaterialsAndIsCounted()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetReflectionProbe(0.5f, 10f, 5);
            shape.SetGltfMaterial(1, A);

            byte[] blob = shape.ExtraParams;
            string hex = Convert.ToHexString(blob);

            Assert.That(blob[0], Is.EqualTo(7), "five others, the probe and the material");
            Assert.That(hex, Does.StartWith("07"));
            int mesh = hex.IndexOf("700004000000" + "01000000", StringComparison.Ordinal);
            int probe = hex.IndexOf("9000" + "09000000" + "0000003F" + "00002041" + "05", StringComparison.Ordinal);
            int material = hex.IndexOf("8000" + "12000000", StringComparison.Ordinal);
            Assert.That(mesh, Is.GreaterThan(0));
            Assert.That(probe, Is.EqualTo(mesh + "700004000000".Length + "01000000".Length), "straight after the mark");
            Assert.That(material, Is.EqualTo(probe + "9000".Length + "09000000".Length + 18), "and straight before the materials");
        }

        [Test]
        public void ABoxWithEveryOtherParameterAndAProbeKeepsTheOthersByteForByte()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetReflectionProbe(0.5f, 10f, 5);

            string hex = Convert.ToHexString(shape.ExtraParams);

            Assert.That(hex.Substring(2, EveryOtherParameterHex.Length - 2), Is.EqualTo(EveryOtherParameterHex.Substring(2)), "every other parameter is where it was");
            Assert.That(hex, Is.EqualTo("06" + EveryOtherParameterHex.Substring(2) + "9000" + "09000000" + "0000003F" + "00002041" + "05"));
        }

        // ---- the blob: what is read ----

        [Test]
        public void ABlobWithTheParameterIsReadBackAndWrittenAgainByteForByte()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetReflectionProbe(12.5f, 300f, 6);
            shape.SetGltfMaterial(2, A);

            PrimitiveBaseShape read = Read(shape.ExtraParams);

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 12.5f, 300f, (byte)6)));
            Assert.That(read.ExtraParams, Is.EqualTo(shape.ExtraParams));
            Assert.That(read.AnimatedMeshEnabled && read.FlexiEntry && read.LightEntry && read.SculptEntry && read.ProjectionEntry && read.GltfMaterials.Count == 1, Is.True, "the other parameters are intact");
        }

        [Test]
        public void ABlobWithoutTheParameterLeavesTheShapeNoProbe()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(1f, 2f, 3);

            shape.ExtraParams = EveryOtherParameter().ExtraParams;

            Assert.That(shape.ReflectionProbeEntry, Is.False);
            Assert.That(shape.FlexiEntry, Is.True, "the blob was read");
        }

        [Test]
        public void TheParameterBeforeAnotherOneDoesNotHideIt()
        {
            PrimitiveBaseShape read = Read(Blob(2, ProbeParam(1f, 2f, 3), Param(0x70, 4, new byte[] { 1, 0, 0, 0 })));

            Assert.That(read.ReflectionProbeEntry, Is.True);
            Assert.That(read.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void AnUnknownParameterBeforeTheProbeIsStillReadToTheEnd()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x95, 3, new byte[] { 9, 9, 9 }), ProbeParam(1f, 2f, 3)));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 1f, 2f, (byte)3)));
        }

        [Test]
        public void AParameterShorterThanNineBytesIsIgnoredAndTheNextOneIsStillRead()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x90, 8, new byte[8]), Param(0x70, 4, new byte[] { 1, 0, 0, 0 })));

            Assert.That(read.ReflectionProbeEntry, Is.False);
            Assert.That(read.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void AParameterLongerThanNineBytesIsReadFromItsFirstNineAndTheNextOneIsStillRead()
        {
            byte[] data = ProbeData(2f, 3f, 1).Concat(new byte[] { 0xAA, 0xBB, 0xCC }).ToArray();
            PrimitiveBaseShape read = Read(Blob(2, Param(0x90, 12, data), Param(0x70, 4, new byte[] { 1, 0, 0, 0 })));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 2f, 3f, (byte)1)));
            Assert.That(read.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void StoredNumbersOutOfRangeAreBroughtIntoRangeWhenRead()
        {
            PrimitiveBaseShape read = Read(Blob(1, ProbeParam(float.NaN, 1e30f, 0xFF)));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 0f, 1024f, (byte)7)));
            Assert.That(Read(read.ExtraParams).ExtraParams, Is.EqualTo(read.ExtraParams), "and what is written then reads back the same");
        }

        [Test]
        public void ATruncatedParameterIsIgnoredWithoutAnErrorAndTheEarlierOnesSurvive()
        {
            byte[] whole = Blob(2, Param(0x70, 4, new byte[] { 1, 0, 0, 0 }), ProbeParam(1f, 2f, 3));
            for (int cut = 0; cut < whole.Length; cut++)
                Read(whole.Take(cut).ToArray());

            PrimitiveBaseShape read = Read(whole.Take(whole.Length - 1).ToArray());
            Assert.That(read.AnimatedMeshEnabled, Is.True);
            Assert.That(read.ReflectionProbeEntry, Is.False);
        }

        // ---- the 255-byte bound ----

        [Test]
        public void AProbeTakesFifteenBytesOfTheRoomTheMaterialsShare()
        {
            PrimitiveBaseShape plain = EveryOtherParameter();
            Assert.That(plain.GltfMaterialEntriesFit(8), Is.True, "the premise: 112 + 7 + 8 times 17 is exactly 255");

            plain.SetReflectionProbe(1f, 2f, 3);

            Assert.That(plain.GltfMaterialEntriesFit(7), Is.True);
            Assert.That(plain.GltfMaterialEntriesFit(8), Is.False);
        }

        [Test]
        public void AProbeIsNeverCutAndTheHighestMaterialsGiveWayToIt()
        {
            PrimitiveBaseShape hostile = EveryOtherParameter();
            hostile.SetReflectionProbe(1f, 2f, 3);
            for (byte face = 0; face < 9; face++)
                hostile.SetGltfMaterial(face, UUID.Random());

            byte[] blob = hostile.ExtraParams;
            PrimitiveBaseShape read = Read(blob);

            Assert.That(blob.Length, Is.LessThanOrEqualTo(255));
            Assert.That(read.ReflectionProbeEntry, Is.True);
            Assert.That(read.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(Enumerable.Range(0, 7)), "two faces, the highest, are what does not fit");
        }

        [Test]
        public void TheWorstRealPrimWithAProbeIsStillWithinTheBound()
        {
            PrimitiveBaseShape prim = PrimitiveBaseShape.CreateBox();
            prim.FlexiEntry = true;
            prim.LightEntry = true;
            prim.ProjectionEntry = true;
            prim.SetReflectionProbe(1f, 2f, 3);
            for (byte face = 0; face < 9; face++)
                prim.SetGltfMaterial(face, UUID.Random());

            Assert.That(prim.ExtraParams.Length, Is.EqualTo(254), "239 and the probe's 15");
            Assert.That(Read(prim.ExtraParams).GltfMaterials.Count, Is.EqualTo(9));
        }

        // ---- ObjectExtraParams: what a viewer sends ----

        [Test]
        public void AViewersProbeParameterMakesThePrimAProbe()
        {
            SceneObjectPart part = Group(PrimitiveBaseShape.CreateBox()).RootPart;
            part.ParentGroup.HasGroupChanged = false;

            part.UpdateExtraParam(0x90, true, ProbeData(0.75f, 20f, 3));

            Assert.That((part.Shape.ReflectionProbeEntry, part.Shape.ReflectionProbeAmbiance, part.Shape.ReflectionProbeClipDistance, part.Shape.ReflectionProbeFlags), Is.EqualTo((true, 0.75f, 20f, (byte)3)));
            Assert.That(part.ParentGroup.HasGroupChanged, Is.True, "it is marked for the backup, and a full update is scheduled");
        }

        [Test]
        public void AViewersParameterNotInUseTakesTheProbeOff()
        {
            SceneObjectPart part = Group(PrimitiveBaseShape.CreateBox()).RootPart;
            part.UpdateExtraParam(0x90, true, ProbeData(0.75f, 20f, 3));

            part.UpdateExtraParam(0x90, false, new byte[0]);

            Assert.That(part.Shape.ReflectionProbeEntry, Is.False);
            Assert.That(part.Shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));
        }

        [Test]
        public void AViewersParameterWithNoUsableDataChangesNothing()
        {
            SceneObjectPart part = Group(PrimitiveBaseShape.CreateBox()).RootPart;
            part.UpdateExtraParam(0x90, true, ProbeData(0.75f, 20f, 3));
            byte[] before = part.Shape.ExtraParams;

            part.UpdateExtraParam(0x90, true, null);
            part.UpdateExtraParam(0x90, true, new byte[8]);
            part.UpdateExtraParam(0x90, true, new byte[0]);

            Assert.That(part.Shape.ExtraParams, Is.EqualTo(before));

            PrimitiveBaseShape none = PrimitiveBaseShape.CreateBox();
            none.ReadInUpdateExtraParam(0x90, true, new byte[8]);
            Assert.That(none.ReflectionProbeEntry, Is.False, "and a prim that is no probe stays none");
        }

        [Test]
        public void AViewersProbeParameterIsBroughtIntoRange()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();

            shape.ReadInUpdateExtraParam(0x90, true, ProbeData(float.NaN, 5000f, 0xF5));

            Assert.That((shape.ReflectionProbeAmbiance, shape.ReflectionProbeClipDistance, shape.ReflectionProbeFlags), Is.EqualTo((0f, 1024f, (byte)5)));
        }

        [Test]
        public void TheProbeSurvivesTheShapeCopyThatAnotherParameterUpdateMakes()
        {
            SceneObjectPart part = Group(PrimitiveBaseShape.CreateBox()).RootPart;
            part.UpdateExtraParam(0x90, true, ProbeData(0.75f, 20f, 3));

            part.UpdateExtraParam(0x20, true, new PrimitiveBaseShape { LightEntry = true, LightRadius = 5f, LightIntensity = 0.5f }.GetLightBytes());

            Assert.That(part.Shape.LightEntry, Is.True, "the update itself was applied");
            Assert.That((part.Shape.ReflectionProbeEntry, part.Shape.ReflectionProbeAmbiance, part.Shape.ReflectionProbeClipDistance, part.Shape.ReflectionProbeFlags), Is.EqualTo((true, 0.75f, 20f, (byte)3)));
        }

        [Test]
        public void AViewersOtherParameterDoesNotTouchAProbe()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(1f, 2f, 3);

            shape.ReadInUpdateExtraParam(0x70, true, new byte[] { 1, 0, 0, 0 });
            shape.ReadInUpdateExtraParam(0x10, false, new byte[0]);

            Assert.That(shape.ReflectionProbeEntry, Is.True);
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

        [Test]
        public void ObjectXmlWithNoProbeHasNoElementForIt()
        {
            Assert.That(Xml(PrimitiveBaseShape.CreateBox()), Does.Not.Contain("ReflectionProbe"));
            Assert.That(Xml(EveryOtherParameter()), Does.Not.Contain("ReflectionProbe"));
        }

        [Test]
        public void ObjectXmlWithAProbeHasTheElementWithItsThreeValues()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SetReflectionProbe(0.5f, 10f, 5);

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(Xml(shape));
            XmlNode element = doc.DocumentElement.SelectSingleNode("ReflectionProbe");

            Assert.That(element, Is.Not.Null);
            Assert.That(element.SelectSingleNode("Ambiance").InnerText, Is.EqualTo("0.5"));
            Assert.That(element.SelectSingleNode("ClipDistance").InnerText, Is.EqualTo("10"));
            Assert.That(element.SelectSingleNode("Flags").InnerText, Is.EqualTo("5"));
        }

        [Test]
        public void TheProbeRoundTripsThroughObjectXml()
        {
            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetReflectionProbe(12.5f, 300f, 6);

            PrimitiveBaseShape read = FromXml(Xml(shape));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 12.5f, 300f, (byte)6)));
            Assert.That(read.ExtraParams, Is.EqualTo(shape.ExtraParams));
        }

        [Test]
        public void ObjectXmlFromBeforeReadsAsNoProbe()
        {
            Assert.That(FromXml(Xml(PrimitiveBaseShape.CreateBox())).ReflectionProbeEntry, Is.False);
        }

        [Test]
        public void TheExistingElementsKeepTheirOrderAndTheNewOneComesAfterThemAndAfterTheMaterials()
        {
            string[] before = EveryOtherParameterElements.Split(',');
            Assert.That(ElementNames(Xml(EveryOtherParameter())), Is.EqualTo(before), "without a probe: exactly the elements, in the order, of before");

            PrimitiveBaseShape shape = EveryOtherParameter();
            shape.SetReflectionProbe(1f, 2f, 3);
            Assert.That(ElementNames(Xml(shape)), Is.EqualTo(before.Concat(new[] { "ReflectionProbe" })));

            shape.SetGltfMaterial(1, A);
            Assert.That(ElementNames(Xml(shape)), Is.EqualTo(before.Concat(new[] { "GltfMaterials", "ReflectionProbe" })), "the materials, then the probe");
        }

        [Test]
        public void HostileElementContentsAreBroughtIntoRange()
        {
            PrimitiveBaseShape read = FromXml(WithElement("<ReflectionProbe><Ambiance>1e30</Ambiance><ClipDistance>-4</ClipDistance><Flags>2147483647</Flags></ReflectionProbe>"));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 100f, 0f, (byte)7)));
        }

        [Test]
        public void AnEmptyElementIsAProbeWithTheNumbersAtZero()
        {
            PrimitiveBaseShape read = FromXml(WithElement("<ReflectionProbe />"));

            Assert.That((read.ReflectionProbeEntry, read.ReflectionProbeAmbiance, read.ReflectionProbeClipDistance, read.ReflectionProbeFlags), Is.EqualTo((true, 0f, 0f, (byte)0)));
        }

        [Test]
        public void TheWholeObjectXmlOfAGroupWithAProbeRoundTripsAndIsThePlainOneWithTheProbeTakenOff()
        {
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            string plain = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true);

            group.RootPart.Shape.SetReflectionProbe(0.5f, 10f, 5);
            string with = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true);
            Assert.That(with, Is.Not.EqualTo(plain));
            SceneObjectGroup read = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(with);
            Assert.That((read.RootPart.Shape.ReflectionProbeEntry, read.RootPart.Shape.ReflectionProbeAmbiance, read.RootPart.Shape.ReflectionProbeClipDistance, read.RootPart.Shape.ReflectionProbeFlags),
                Is.EqualTo((true, 0.5f, 10f, (byte)5)));

            group.RootPart.Shape.ClearReflectionProbe();
            Assert.That(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true), Is.EqualTo(plain));
        }

        // ---- Thoosa ----

        private static byte[] Snapshot(PrimitiveBaseShape shape)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, PrimShapeSnapshot.FromShape(shape));
                return ms.ToArray();
            }
        }

        [Test]
        public void TheThoosaSnapshotOfAPlainBoxIsByteForByteWhatItWas()
        {
            Assert.That(Convert.ToHexString(Snapshot(PrimitiveBaseShape.CreateBox())), Is.EqualTo(PlainSnapshotHex));
        }

        [Test]
        public void TheThoosaSnapshotOfABoxWhoseProbeWasTakenOffIsByteForByteWhatItWas()
        {
            PrimitiveBaseShape box = PrimitiveBaseShape.CreateBox();
            box.SetReflectionProbe(1f, 2f, 3);
            Assert.That(Convert.ToHexString(Snapshot(box)), Is.Not.EqualTo(PlainSnapshotHex));

            box.ClearReflectionProbe();
            Assert.That(Convert.ToHexString(Snapshot(box)), Is.EqualTo(PlainSnapshotHex));
        }

        [Test]
        public void AGroupWithAProbeRoundTripsThroughThoosaAndSoThroughACrossingAndTheRegionDatabase()
        {
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            group.RootPart.Shape.SetReflectionProbe(0.5f, 10f, 5);

            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None));

            Assert.That((read.RootPart.Shape.ReflectionProbeEntry, read.RootPart.Shape.ReflectionProbeAmbiance, read.RootPart.Shape.ReflectionProbeClipDistance, read.RootPart.Shape.ReflectionProbeFlags),
                Is.EqualTo((true, 0.5f, 10f, (byte)5)));
        }

        [Test]
        public void TheThoosaBytesOfAGroupWithNoProbeDoNotChange()
        {
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            byte[] plain = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);

            group.RootPart.Shape.SetReflectionProbe(1f, 2f, 3);
            byte[] withProbe = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);
            group.RootPart.Shape.ClearReflectionProbe();
            byte[] after = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);

            Assert.That(withProbe.Length, Is.GreaterThan(plain.Length));
            Assert.That(after, Is.EqualTo(plain));
        }

        [Test]
        public void ACopyOfTheObjectKeepsTheProbe()
        {
            SceneObjectGroup group = Group(PrimitiveBaseShape.CreateBox());
            group.RootPart.Shape.SetReflectionProbe(0.5f, 10f, 5);

            PrimitiveBaseShape copy = group.RootPart.Shape.Copy();

            Assert.That((copy.ReflectionProbeEntry, copy.ReflectionProbeAmbiance, copy.ReflectionProbeClipDistance, copy.ReflectionProbeFlags), Is.EqualTo((true, 0.5f, 10f, (byte)5)));
        }
    }
}
