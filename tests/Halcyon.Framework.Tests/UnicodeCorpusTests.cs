using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Serialization;
using XmlRpcCore;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The round-trip corpus (handoff brief 62, <c>docs/unicode.md</c>) through the framework's paths that carry a person's text: the LLUDP string packers (with the largest string they allow, so a
    /// cut can fall inside a character), the tar archive a region archive is, the region name rule and the XML-RPC wire.
    /// </summary>
    [TestFixture]
    public class UnicodeCorpusTests
    {
        private static string WithoutTerminator(byte[] data)
        {
            string text = Encoding.UTF8.GetString(data);
            return text.TrimEnd('\0');
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void ALluduStringKeepsEveryCorpusEntryAsItIs(string name, string text)
        {
            Assert.That(WithoutTerminator(Util.StringToBytes256(text)), Is.EqualTo(text), name + " in 256");
            Assert.That(WithoutTerminator(Util.StringToBytes1024(text)), Is.EqualTo(text), name + " in 1024");
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void ALongLluduStringIsCutBetweenCharactersNeverInsideOne(string name, string text)
        {
            // The largest string the field allows and then some: the cut falls inside a three-byte or four-byte character for most units.
            foreach (int limit in new[] { 256, 1024 })
            {
                string longText = UnicodeCorpus.RepeatedToUtf8Bytes(text, limit * 3);
                byte[] data = limit == 256 ? Util.StringToBytes256(longText) : Util.StringToBytes1024(longText);

                Assert.That(data.Length, Is.LessThanOrEqualTo(limit), name);
                Assert.That(data[data.Length - 1], Is.EqualTo(0), name + ": a terminating null");

                string back = WithoutTerminator(data);
                Assert.That(back, Is.Not.Empty, name);
                Assert.That(back, Does.Not.Contain("\uFFFD"), name + ": a character was cut in half and came back as a replacement character");
                Assert.That(longText.StartsWith(back, StringComparison.Ordinal), Is.True, name + ": the packed text is a prefix of the text");
                // Nothing more than the one character that did not fit is lost.
                Assert.That(Encoding.UTF8.GetByteCount(back), Is.GreaterThanOrEqualTo(limit - 1 - 4), name);
            }
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void AStringFieldAViewerSendsIsReadAsTheTextItHolds(string name, string text)
        {
            // An object's name and description, an inventory item's and folder's, a script's, a generic message's parameters and a money transfer's description reach the region as a field of
            // UTF-8 bytes and a null: Util.FieldToString used to take every byte above 0x7E for binary and answer a hex dump of the field.
            byte[] field = Encoding.UTF8.GetBytes(text + "\0");

            Assert.That(Util.FieldToString(field), Is.EqualTo(text), name);
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void ANotecardWhoseLineEndingsAreMendedKeepsItsTextAndItsLengthIsInBytes(string name, string text)
        {
            // The notecard's "Text length" is the length of the text in UTF-8 bytes (a viewer writes it so): mending the line breaks rewrites it, and the text between is bytes it never decodes.
            string crlf = text + "\r\n" + text;
            string lf = text + "\n" + text;
            string notecard = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(crlf) + "\n" + crlf + "}\n";

            byte[] mended = TextAssetLineEndings.Normalise((sbyte)LibreMetaverse.AssetType.Notecard, Encoding.UTF8.GetBytes(notecard));

            string back = Encoding.UTF8.GetString(mended);
            Assert.That(back, Is.EqualTo("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(lf) + "\n" + lf + "}\n"), name);
        }

        [Test]
        public void AFieldOfBytesThatIsNotUtf8OrHoldsControlCharactersIsStillADump()
        {
            Assert.That(Util.FieldToString(new byte[] { 0xFF, 0xFE, 0x01, 0x00 }), Does.StartWith("FF FE 01 00"), "bytes that are not text");
            Assert.That(Util.FieldToString(new byte[] { 0x61, 0x01, 0x62, 0x00 }), Does.StartWith("61 01 62 00"), "a control character is not text");
            Assert.That(Util.FieldToString(new byte[] { 0xC3, 0x28, 0x00 }), Does.StartWith("C3 28 00"), "a broken sequence is not text");
            Assert.That(Util.FieldToString(Encoding.UTF8.GetBytes("a\tb\0")), Is.EqualTo("a\tb"));
            Assert.That(Util.FieldToString(Encoding.UTF8.GetBytes("line\r\nbreak\0")), Is.EqualTo("line"), "the text ends at the first line break, as it always did");
        }

        [Test]
        public void AFieldWithNoNullAtTheEndKeepsItsLastCharacter()
        {
            // The last byte was always dropped as the null: a field a client sent without one lost its last character, and one of a multi-byte character was cut inside it.
            Assert.That(Util.FieldToString(Encoding.UTF8.GetBytes("Foo")), Is.EqualTo("Foo"));
            Assert.That(Util.FieldToString(Encoding.UTF8.GetBytes("caf\u00E9")), Is.EqualTo("caf\u00E9"));
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void ATarArchiveKeepsTheNameAndTheTextOfAnEntry(string name, string text)
        {
            // An archive of a region names an object file by the object's name, and the object's XML holds its name and description.
            string shortPath = "objects/" + text + "_001-002-003__id.xml";
            string longPath = "objects/" + UnicodeCorpus.RepeatedToUtf8Bytes(text, 300) + ".xml";
            string content = "<name>" + text + "</name>";

            MemoryStream stream = new MemoryStream();
            TarArchiveWriter writer = new TarArchiveWriter(stream);
            writer.WriteFile(shortPath, content);
            writer.WriteFile(longPath, Encoding.UTF8.GetBytes(content));
            writer.Close();

            TarArchiveReader reader = new TarArchiveReader(new MemoryStream(stream.ToArray()));

            byte[] first = reader.ReadEntry(out string firstPath, out TarArchiveReader.TarEntryType firstType);
            Assert.That(firstPath, Is.EqualTo(shortPath), name + ": the short entry's name");
            Assert.That(Encoding.UTF8.GetString(first), Is.EqualTo(content), name + ": the short entry's text");

            byte[] second = reader.ReadEntry(out string secondPath, out TarArchiveReader.TarEntryType secondType);
            Assert.That(secondPath, Is.EqualTo(longPath), name + ": the long entry's name");
            Assert.That(Encoding.UTF8.GetString(second), Is.EqualTo(content), name + ": the long entry's text");
        }

        [Test]
        public void ATarEntryWhoseNameIsExactlyAHundredBytesInUtf8IsReadBack()
        {
            // Of two-byte characters: a hundred bytes and fifty characters, which a count of characters alone takes for a short name.
            string path = "o/" + new string('\u00E9', 49);
            Assert.That(Encoding.UTF8.GetByteCount(path), Is.EqualTo(100));

            MemoryStream stream = new MemoryStream();
            TarArchiveWriter writer = new TarArchiveWriter(stream);
            writer.WriteFile(path, new byte[] { 1, 2, 3 });
            writer.WriteFile(path + "x", new byte[] { 4 });
            writer.Close();

            TarArchiveReader reader = new TarArchiveReader(new MemoryStream(stream.ToArray()));
            reader.ReadEntry(out string one, out TarArchiveReader.TarEntryType t1);
            reader.ReadEntry(out string two, out TarArchiveReader.TarEntryType t2);
            Assert.That(one, Is.EqualTo(path));
            Assert.That(two, Is.EqualTo(path + "x"));
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void TheXmlRpcWireCarriesEveryCorpusEntry(string name, string text)
        {
            // Characterisation: this path was already right (XmlRpcWire writes UTF-8); the corpus holds it so.
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable value = new Hashtable { { "name", text } };
            response.Value = value;

            byte[] bytes = XmlRpcWire.SerializeToUtf8(response);
            XmlRpcResponse back = XmlRpcWire.DeserializeResponse(Encoding.UTF8.GetString(bytes));
            Assert.That(((Hashtable)back.Value)["name"], Is.EqualTo(text), name);
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void CuttingToALimitInUtf16UnitsNeverLeavesHalfOfASurrogatePair(string name, string text)
        {
            for (int limit = 1; limit < text.Length; limit++)
            {
                string cut = TextLimits.TruncateUtf16(text, limit);
                Assert.That(cut.Length, Is.LessThanOrEqualTo(limit).And.GreaterThanOrEqualTo(limit - 1), name);
                Assert.That(text.StartsWith(cut, StringComparison.Ordinal), Is.True, name);
                Assert.That(cut.Length == 0 || !char.IsHighSurrogate(cut[cut.Length - 1]), Is.True, name + ": a high surrogate with no partner at " + limit);
            }
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void CuttingToALimitInBytesNeverLeavesHalfOfACharacter(string name, string text)
        {
            int bytes = Encoding.UTF8.GetByteCount(text);
            for (int limit = 1; limit <= bytes; limit++)
            {
                string cut = TextLimits.TruncateUtf8(text, limit);
                Assert.That(Encoding.UTF8.GetByteCount(cut), Is.LessThanOrEqualTo(limit), name);
                Assert.That(cut, Is.EqualTo(UnicodeCorpus.PrefixWithinUtf8Bytes(text, limit)), name + " at " + limit);
            }
        }

        [Test]
        public void ACodePointCountCountsAnEmojiOnce()
        {
            Assert.That(TextLimits.CodePointCount("\U0001F600\U0001F41F a"), Is.EqualTo(4));
            Assert.That(TextLimits.CodePointCount(""), Is.EqualTo(0));
            Assert.That(TextLimits.CodePointCount("\uD83Dx"), Is.EqualTo(2), "a lone surrogate is one");
        }

        [Test]
        public void AnInventoryNameCutAtItsLimitKeepsAnEmojiWholeOrDropsIt()
        {
            // 63 letters then an emoji: the sixty-fourth unit is the emoji's first half.
            Halcyon.Framework.InventoryItemBase item = new Halcyon.Framework.InventoryItemBase();
            item.Name = new string('a', 63) + "\U0001F600";

            Assert.That(item.Name, Is.EqualTo(new string('a', 63)));
            Assert.That(char.IsHighSurrogate(item.Name[item.Name.Length - 1]), Is.False);
        }

        [Test]
        public void ARegionNameMayHoldCharactersOutsideTheBasicMultilingualPlane()
        {
            Assert.That(RegionDefinitionRules.IsValidName("\U0001F600\U0001F41F"), Is.True, "two emoji");
            Assert.That(RegionDefinitionRules.IsValidName("\U0001D400\U0001D401 Isle"), Is.True, "mathematical letters");
            Assert.That(RegionDefinitionRules.IsValidName("\U00020000\U00020001"), Is.True, "CJK extension B");
        }

        [Test]
        public void ARegionNameIsCountedInCodePointsNotInUtf16Units()
        {
            // The column counts characters: thirty-two emoji are thirty-two, and thirty-three are too many.
            Assert.That(RegionDefinitionRules.IsValidName(string.Concat(Enumerable.Repeat("\U0001F600", 32))), Is.True);
            Assert.That(RegionDefinitionRules.IsValidName(string.Concat(Enumerable.Repeat("\U0001F600", 33))), Is.False);
            Assert.That(RegionDefinitionRules.IsValidName(new string('a', 32)), Is.True);
            Assert.That(RegionDefinitionRules.IsValidName(new string('a', 33)), Is.False);
            // One emoji is one character, and a name has at least two.
            Assert.That(RegionDefinitionRules.IsValidName("\U0001F600"), Is.False);
        }

        [Test]
        public void ALoneSurrogateInARegionNameIsStillRefused()
        {
            Assert.That(RegionDefinitionRules.IsValidName("ab\uD83D"), Is.False);
            Assert.That(RegionDefinitionRules.IsValidName("\uDE00ab"), Is.False);
        }

        [Test]
        public void AnUnassignedAndAPrivateUseCharacterOutsideTheBasicPlaneAreRefusedToo()
        {
            Assert.That(RegionDefinitionRules.IsValidName("ab\U000F0000"), Is.False, "private use plane 15");
            Assert.That(RegionDefinitionRules.IsValidName("ab\U0001FFFE"), Is.False, "a non-character of plane 1");
            Assert.That(RegionDefinitionRules.IsValidName("ab\U000E0001"), Is.False, "a tag character is a format character");
        }
    }
}
