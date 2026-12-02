using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Framework.Materials;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The encoder of the override message (handoff brief 17 stage a, ADR 0042 point 4): LLSD notation with the viewer's short keys, and the observer's limits as invariants
    /// (7168 bytes, a face below 45, at most four texture ids, an alpha mode of 0 to 2). The expected texts are written by hand from the shapes the viewer reads
    /// (<c>LLGLTFMaterial::applyOverrideLLSD</c>, <c>LLSDNotationFormatter</c>), not produced by the encoder.
    /// </summary>
    [TestFixture]
    public class GltfOverrideMessageTests
    {
        private const string TextureA = "11111111-2222-3333-4444-555555555555";
        private const string TextureNone = "ffffffff-ffff-ffff-ffff-ffffffffffff";

        private static string Text(uint localId, int faceCount, params GltfOverride[] overrides)
        {
            return Encoding.ASCII.GetString(GltfOverrideMessage.Encode(localId, overrides, faceCount));
        }

        [Test]
        public void TheLimitIsTheViewersBuffer()
        {
            Assert.That(GltfOverrideMessage.MaxBytes, Is.EqualTo(7168));
        }

        [Test]
        public void ANoOverrideMessageClearsEveryFace()
        {
            Assert.That(Text(1, 9), Is.EqualTo("{'id':i1,'te':[],'od':[]}"));
        }

        [Test]
        public void ATwoFaceSetEncodesAsTheViewerReadsIt()
        {
            GltfOverride face0 = new GltfOverride { Face = 0, Metallic = 0.5f, Roughness = 0f };
            GltfOverride face3 = new GltfOverride
            {
                Face = 3,
                BaseColorTexture = new Guid(TextureA),
                EmissiveTexture = new Guid(TextureNone),
                BaseColor = new[] { 1f, 0.5f, 0.25f, 1f },
                Emissive = new[] { 0f, 0f, 0.5f },
                AlphaMode = 2,
                AlphaCutoff = 0.25f,
                DoubleSided = true,
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 0.5f, -0.5f }, Rotation = 1.5f },
            };

            Assert.That(Text(1234, 9, face0, face3),
                Is.EqualTo("{'id':i1234,'te':[i0,i3],'od':[" +
                    "{'mf':r0.5,'rf':r0}," +
                    "{'tex':[u" + TextureA + ",!,!,u" + TextureNone + "],'bc':[r1,r0.5,r0.25,r1],'ec':[r0,r0,r0.5],'am':i2,'ac':r0.25,'ds':1,'ti':[{'o':[r0.5,r-0.5],'r':r1.5}]}" +
                    "]}"));
        }

        [Test]
        public void ABooleanIsOneOrZero()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, DoubleSided = true }), Does.Contain("'ds':1"));
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, DoubleSided = false }), Does.Contain("'ds':0"));
        }

        [Test]
        public void FacesAreInAscendingOrderWhateverTheOrderGiven()
        {
            string text = Text(7, 9,
                new GltfOverride { Face = 5, Metallic = 0.5f },
                new GltfOverride { Face = 1, Metallic = 0.25f },
                new GltfOverride { Face = 3, Metallic = 0.75f });
            Assert.That(text, Is.EqualTo("{'id':i7,'te':[i1,i3,i5],'od':[{'mf':r0.25},{'mf':r0.75},{'mf':r0.5}]}"));
        }

        [Test]
        public void ATextureArrayHasAGapForEveryIdThatIsNotThere()
        {
            Guid a = new Guid(TextureA);
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, NormalTexture = a }), Does.Contain("'tex':[!,u" + TextureA + "]"));
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, EmissiveTexture = a }), Does.Contain("'tex':[!,!,!,u" + TextureA + "]"));
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, BaseColorTexture = a, MetallicRoughnessTexture = a }), Does.Contain("'tex':[u" + TextureA + ",!,u" + TextureA + "]"));
        }

        [Test]
        public void ATextureArrayNeverHasMoreThanFourEntries()
        {
            Guid a = new Guid(TextureA);
            string text = Text(1, 9, new GltfOverride { Face = 0, BaseColorTexture = a, NormalTexture = a, MetallicRoughnessTexture = a, EmissiveTexture = a });
            int start = text.IndexOf("'tex':[", StringComparison.Ordinal);
            string array = text.Substring(start, text.IndexOf(']', start) - start);
            Assert.That(array.Split(',').Length, Is.EqualTo(4));
        }

        [Test]
        public void ATransformArrayHasAGapForEveryTextureWithNoTransform()
        {
            string text = Text(1, 9, new GltfOverride { Face = 0, EmissiveTransform = new GltfTextureTransform { Scale = new[] { 2f, 2f } } });
            Assert.That(text, Is.EqualTo("{'id':i1,'te':[i0],'od':[{'ti':[!,!,!,{'s':[r2,r2]}]}]}"));
        }

        [Test]
        public void AllFourTransformsWithEveryPartAreWrittenInTheViewersOrder()
        {
            GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { 1f, 2f }, Scale = new[] { 3f, 4f }, Rotation = 5f };
            string text = Text(1, 9, new GltfOverride { Face = 0, BaseColorTransform = t, NormalTransform = t, MetallicRoughnessTransform = t, EmissiveTransform = t });
            string one = "{'o':[r1,r2],'s':[r3,r4],'r':r5}";
            Assert.That(text, Is.EqualTo("{'id':i1,'te':[i0],'od':[{'ti':[" + one + "," + one + "," + one + "," + one + "]}]}"));
        }

        [Test]
        public void TheAlphaModeIsClampedToTheViewersThree()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, AlphaMode = 7 }), Does.Contain("'am':i2"));
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, AlphaMode = -4 }), Does.Contain("'am':i0"));
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, AlphaMode = int.MaxValue }), Does.Contain("'am':i2"));
        }

        [Test]
        public void EncodingDoesNotChangeTheRecordsItIsGiven()
        {
            GltfOverride o = new GltfOverride { Face = 0, AlphaMode = 7, Metallic = 4f };
            Text(1, 9, o);
            Assert.That(o.AlphaMode, Is.EqualTo(7));
            Assert.That(o.Metallic, Is.EqualTo(4f));
        }

        [Test]
        public void AFaceAtOrAboveTheFaceCountIsLeftOut()
        {
            GltfOverride four = new GltfOverride { Face = 4, Metallic = 0.5f };
            GltfOverride five = new GltfOverride { Face = 5, Metallic = 0.5f };
            Assert.That(Text(1, 5, four, five), Is.EqualTo("{'id':i1,'te':[i4],'od':[{'mf':r0.5}]}"));
            Assert.That(Text(1, 4, four, five), Is.EqualTo("{'id':i1,'te':[],'od':[]}"));
            Assert.That(Text(1, 0, four, five), Is.EqualTo("{'id':i1,'te':[],'od':[]}"));
        }

        [Test]
        public void AFaceOfFortyFiveOrMoreIsLeftOutWhateverTheFaceCount()
        {
            GltfOverride f44 = new GltfOverride { Face = 44, Metallic = 0.5f };
            GltfOverride f45 = new GltfOverride { Face = 45, Metallic = 0.5f };
            GltfOverride big = new GltfOverride { Face = uint.MaxValue, Metallic = 0.5f };
            Assert.That(Text(1, 1000, f44, f45, big), Is.EqualTo("{'id':i1,'te':[i44],'od':[{'mf':r0.5}]}"));
        }

        [Test]
        public void ARecordThatCannotBeNormalisedIsLeftOut()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, Metallic = float.NaN }, new GltfOverride { Face = 1, Metallic = 0.5f }),
                Is.EqualTo("{'id':i1,'te':[i1],'od':[{'mf':r0.5}]}"));
        }

        [Test]
        public void AnEmptyRecordIsLeftOut()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 2 }), Is.EqualTo("{'id':i1,'te':[],'od':[]}"));
        }

        [Test]
        public void TwoRecordsForOneFaceAreOneEntryTheFirstGiven()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 2, Metallic = 0.25f }, new GltfOverride { Face = 2, Metallic = 0.75f }),
                Is.EqualTo("{'id':i1,'te':[i2],'od':[{'mf':r0.25}]}"));
        }

        [Test]
        public void TheLocalIdIsASigned32BitInteger()
        {
            Assert.That(Text(0, 9), Does.StartWith("{'id':i0,"));
            Assert.That(Text(2147483647u, 9), Does.StartWith("{'id':i2147483647,"));
            Assert.That(Text(2147483648u, 9), Does.StartWith("{'id':i-2147483648,"));
            Assert.That(Text(uint.MaxValue, 9), Does.StartWith("{'id':i-1,"));
        }

        [Test]
        public void ARealIsTheShortestTextThatReadsBackAsTheSameSinglePrecisionValue()
        {
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, Metallic = 0.1f }), Does.Contain("'mf':r0.1}"), "not 0.10000000149011612");
            Assert.That(Text(1, 9, new GltfOverride { Face = 0, Metallic = 1f / 3f }), Does.Contain("'mf':r0.33333334}"));

            Random random = new Random(17);
            for (int n = 0; n < 500; n++)
            {
                float value = (float)random.NextDouble();
                string text = Text(1, 9, new GltfOverride { Face = 0, Roughness = value });
                int start = text.IndexOf("'rf':r", StringComparison.Ordinal) + 6;
                string number = text.Substring(start, text.IndexOf('}', start) - start);
                Assert.That(number.Length, Is.LessThanOrEqualTo(12), number + ": nine significant digits at most, never a double's seventeen");
                Assert.That(float.Parse(number, CultureInfo.InvariantCulture), Is.EqualTo(value));
            }
        }

        [Test]
        public void TheTextIsTheSameInAnyCulture()
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.That(Text(1, 9, new GltfOverride { Face = 0, Metallic = 0.5f }), Does.Contain("'mf':r0.5}"));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Test]
        public void TheMessageIsPlainAscii()
        {
            byte[] bytes = GltfOverrideMessage.Encode(5, new[] { GltfOverrideTests.Full() }, 9);
            Assert.That(bytes.All(b => b >= 0x20 && b < 0x7f), Is.True);
        }

        // ---- the size limit ----

        // Of the single-precision values sampled below (every one in range for every field), the one whose shortest round-trip text is longest.
        private static readonly float LongestPositiveReal = FindLongestPositiveReal();

        private static float FindLongestPositiveReal()
        {
            float best = 1.0e-38f;
            int bestLength = 0;
            // Three places in the range 0 to 1 (the smallest normals, about 1e-10, about 0.1), a few hundred thousand neighbouring values at each.
            foreach (int start in new[] { 0x00800000, 0x2E000000, 0x3DCCCCCD })
            {
                for (int bits = start; bits < start + 300000; bits++)
                {
                    float candidate = BitConverter.Int32BitsToSingle(bits);
                    int length = candidate.ToString("R", CultureInfo.InvariantCulture).Length;
                    if (length > bestLength)
                    {
                        best = candidate;
                        bestLength = length;
                    }
                }
            }
            return best;
        }

        private static GltfOverride Longest(uint face)
        {
            // The longest text each field can have: a different texture id in each slot and the real with the most characters that is still in range.
            float longColour = LongestPositiveReal;
            float longTransform = -LongestPositiveReal;
            GltfTextureTransform transform = new GltfTextureTransform
            {
                Offset = new[] { longTransform, longTransform },
                Scale = new[] { longTransform, longTransform },
                Rotation = longTransform,
            };
            return new GltfOverride
            {
                Face = face,
                BaseColorTexture = Guid.NewGuid(),
                NormalTexture = Guid.NewGuid(),
                MetallicRoughnessTexture = Guid.NewGuid(),
                EmissiveTexture = Guid.NewGuid(),
                BaseColor = new[] { longColour, longColour, longColour, longColour },
                Emissive = new[] { longColour, longColour, longColour },
                Metallic = longColour,
                Roughness = longColour,
                AlphaMode = 2,
                AlphaCutoff = longColour,
                DoubleSided = true,
                BaseColorTransform = transform.Copy(),
                NormalTransform = transform.Copy(),
                MetallicRoughnessTransform = transform.Copy(),
                EmissiveTransform = transform.Copy(),
            };
        }

        [Test]
        public void TheWorstCaseOfNineFacesIsMeasured()
        {
            GltfOverride[] nine = Enumerable.Range(0, 9).Select(i => Longest((uint)i)).ToArray();
            // The size the brief asks to be measured: nine faces, every field present, every number at its longest, the longest local id.
            int whole = GltfOverrideMessage.EncodedSize(nine, 9);
            int one = GltfOverrideMessage.EncodedSize(new[] { nine[0] }, 9);
            TestContext.Out.WriteLine("worst case, nine faces, every field at its longest text: " + whole + " bytes; one such face: " + one + " bytes; the limit: " + GltfOverrideMessage.MaxBytes);

            // What Encode writes is never more than the limit, whatever the set.
            Assert.That(GltfOverrideMessage.Encode(0x80000000u, nine, 9).Length, Is.LessThanOrEqualTo(GltfOverrideMessage.MaxBytes));
            Assert.That(GltfOverrideMessage.Fits(nine, 9), Is.EqualTo(whole <= GltfOverrideMessage.MaxBytes));
        }

        [Test]
        public void TheSizeOfASetIsTheLengthOfItsMessageWhenItFits()
        {
            GltfOverride[] set = { GltfOverrideTests.Full(), new GltfOverride { Face = 5, Metallic = 0.5f } };
            Assert.That(GltfOverrideMessage.EncodedSize(set, 9), Is.EqualTo(GltfOverrideMessage.Encode(0x80000000u, set, 9).Length), "measured with the longest local id, which is what the id of -2147483648 is");
            Assert.That(GltfOverrideMessage.EncodedSize(set, 9), Is.GreaterThanOrEqualTo(GltfOverrideMessage.Encode(1u, set, 9).Length));
        }

        [Test]
        public void ASetThatDoesNotFitIsRefusedByFitsAndStillEncodesWithinTheLimit()
        {
            GltfOverride[] many = Enumerable.Range(0, 40).Select(i => Longest((uint)i)).ToArray();
            Assert.That(GltfOverrideMessage.Fits(many, 40), Is.False);

            byte[] bytes = GltfOverrideMessage.Encode(uint.MaxValue, many, 40);
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(GltfOverrideMessage.MaxBytes), "the viewer copies into a 7168-byte buffer: never more");
            string text = Encoding.ASCII.GetString(bytes);
            Assert.That(text, Does.StartWith("{'id':i-1,'te':[i0,i1,i2"), "the lowest faces are kept");
            Assert.That(text, Does.Not.Contain("i39"), "the highest faces are the ones dropped");
        }

        [Test]
        public void TheSizeOfTheMessageIsNeverAboveTheLimitForAnySetOfRecords()
        {
            Random random = new Random(3);
            for (int n = 0; n < 50; n++)
            {
                List<GltfOverride> set = new List<GltfOverride>();
                int count = random.Next(1, 60);
                for (int i = 0; i < count; i++)
                    set.Add(Longest((uint)random.Next(0, 60)));
                Assert.That(GltfOverrideMessage.Encode((uint)random.Next(), set, random.Next(0, 70)).Length, Is.LessThanOrEqualTo(GltfOverrideMessage.MaxBytes));
            }
        }

        [Test]
        public void ASetAtTheEdgeFitsAndOneByteOverDoesNot()
        {
            // A face of 18 faces each carrying only a long texture id and a few reals: grow the set until the next face would break the limit.
            List<GltfOverride> set = new List<GltfOverride>();
            uint face = 0;
            while (GltfOverrideMessage.Fits(set.Concat(new[] { Longest(face) }).ToList(), 45))
                set.Add(Longest(face++));

            Assert.That(set.Count, Is.GreaterThan(0));
            Assert.That(GltfOverrideMessage.Fits(set, 45), Is.True);
            Assert.That(GltfOverrideMessage.Encode(uint.MaxValue, set, 45).Length, Is.LessThanOrEqualTo(GltfOverrideMessage.MaxBytes));
            Assert.That(GltfOverrideMessage.Fits(set.Concat(new[] { Longest(face) }).ToList(), 45), Is.False);
        }

        [Test]
        public void ARealisticSetFits()
        {
            Assert.That(GltfOverrideMessage.Fits(new[] { GltfOverrideTests.Full() }, 9), Is.True);
            Assert.That(GltfOverrideMessage.Fits(new GltfOverride[0], 9), Is.True);
        }

        [Test]
        public void FitsCountsOnlyTheFacesThatWouldBeSent()
        {
            // Forty faces of the longest records do not fit; the same forty with a face count of one is one face.
            GltfOverride[] many = Enumerable.Range(0, 40).Select(i => Longest((uint)i)).ToArray();
            Assert.That(GltfOverrideMessage.Fits(many, 40), Is.False);
            Assert.That(GltfOverrideMessage.Fits(many, 1), Is.True);
        }
    }
}
