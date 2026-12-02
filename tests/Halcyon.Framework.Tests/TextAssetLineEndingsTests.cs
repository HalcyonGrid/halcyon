using System;
using System.IO;
using System.Linq;
using System.Text;
using Chattel;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Scripts and notecards are stored with "\n" only, as in Second Life (HalcyonGrid/halcyon#3 and #5).
    /// The unit cases are on the normaliser; the store cases are on <see cref="AssetStore.AddAsset"/>, the one place
    /// every save path (UDP and Xfer upload, the capabilities, task inventory updates) goes through.
    /// </summary>
    [TestFixture]
    public class TextAssetLineEndingsTests
    {
        private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }
        private static string Text(byte[] b) { return Encoding.UTF8.GetString(b); }

        private static byte[] Notecard(string text, string eol = "\n")
        {
            // The header's own line endings follow eol too; the count is of the text's bytes as given.
            return Bytes("Linden text version 2" + eol + "{" + eol + "LLEmbeddedItems version 1" + eol + "{" + eol + "count 0" + eol + "}" + eol
                + "Text length " + Encoding.UTF8.GetByteCount(text) + eol + text + "}" + eol);
        }

        // ---- the normaliser

        [Test]
        public void AScriptWithCrLfEndingsComesOutWithLf()
        {
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, Bytes("default\r\n{\r\n    state_entry()\r\n    {\r\n    }\r\n}\r\n"));
            Assert.That(Text(result), Is.EqualTo("default\n{\n    state_entry()\n    {\n    }\n}\n"));
        }

        [Test]
        public void AStringLiteralSpanningLinesHoldsOneNewline()
        {
            // The script of the issues: "Halo" then a line break then "Whirld" in one literal.
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, Bytes("string str = \"Halo\r\nWhirld\";\r\n"));
            Assert.That(Text(result), Is.EqualTo("string str = \"Halo\nWhirld\";\n"));
        }

        [Test]
        public void AScriptThatIsAlreadyLfIsTheSameArray()
        {
            byte[] data = Bytes("default\n{\n}\n");
            Assert.That(TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, data), Is.SameAs(data));
        }

        [Test]
        public void ALoneCarriageReturnBecomesALineFeedAndTheEscapeSpelledOutIsLeftAlone()
        {
            string source = "string a = \"x\\r\\ny\";\rstring b = \"p\rq\";\r\n";
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, Bytes(source));
            Assert.That(Text(result), Is.EqualTo("string a = \"x\\r\\ny\";\nstring b = \"p\nq\";\n"));
        }

        [Test]
        public void AScriptWithOldMacLineEndingsOnlyBecomesLf()
        {
            Assert.That(Text(TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, Bytes("default\r{\r\r}\r"))), Is.EqualTo("default\n{\n\n}\n"));
        }

        [Test]
        public void ARunOfCarriageReturnsBeforeALineFeedIsOneLineBreak()
        {
            Assert.That(Text(TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, Bytes("a\r\r\nb\rc"))), Is.EqualTo("a\nb\nc"));
        }

        [Test]
        public void AScriptsTrailingNulAndMultibyteTextSurvive()
        {
            byte[] data = Bytes("// héllo €\r\nx\r\n").Append((byte)0).ToArray();
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, data);
            Assert.That(result, Is.EqualTo(Bytes("// héllo €\nx\n").Append((byte)0).ToArray()));
        }

        [TestCase(AssetType.Texture)]
        [TestCase(AssetType.LSLBytecode)]
        [TestCase(AssetType.Sound)]
        [TestCase(AssetType.Object)]
        [TestCase(AssetType.Gesture)]
        [TestCase(AssetType.Landmark)]
        public void OtherAssetTypesAreNeverTouched(AssetType type)
        {
            byte[] data = Bytes("a\r\nb\r\n");
            Assert.That(TextAssetLineEndings.Normalise((sbyte)type, data), Is.SameAs(data));
        }

        [Test]
        public void ANotecardsTextLengthIsRewrittenToTheNewByteCount()
        {
            string text = "line one\r\nline two €\r\nthree";
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, Notecard(text));

            string expectedText = "line one\nline two €\nthree";
            Assert.That(Text(result), Is.EqualTo(Text(Notecard(expectedText))));
            Assert.That(Text(result), Does.Contain("Text length " + Encoding.UTF8.GetByteCount(expectedText) + "\n"));
        }

        [Test]
        public void ANotecardWholeInCrLfAlsoGetsLfHeaders()
        {
            string text = "one\r\ntwo";
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, Notecard(text, "\r\n"));
            Assert.That(Text(result), Is.EqualTo(Text(Notecard("one\ntwo"))));
        }

        [Test]
        public void ANotecardWholeInOldMacLineEndingsAlsoGetsLf()
        {
            string text = "one\rtwo";
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, Notecard(text, "\r"));
            Assert.That(Text(result), Is.EqualTo(Text(Notecard("one\ntwo"))));
        }

        [Test]
        public void ANotecardWhoseCountIsWrongStillGetsItsTextNormalisedToTheLastBrace()
        {
            // A count that left out the carriage returns would end inside the text; the text runs to the closing brace.
            byte[] bad = Bytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 5\none\r\ntwo}\n");
            byte[] result = TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, bad);
            Assert.That(Text(result), Is.EqualTo(Text(Notecard("one\ntwo"))));
        }

        [Test]
        public void ANotecardWithNoTextLengthLineIsLeftAlone()
        {
            byte[] data = Bytes("not a notecard\r\n");
            Assert.That(TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, data), Is.SameAs(data));
        }

        [Test]
        public void ANotecardWithNoCarriageReturnsIsTheSameArray()
        {
            byte[] data = Notecard("one\ntwo");
            Assert.That(TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, data), Is.SameAs(data));
        }

        [Test]
        public void NullDataIsNull()
        {
            Assert.That(TextAssetLineEndings.Normalise((sbyte)AssetType.LSLText, null), Is.Null);
        }

        // ---- the store

        private string m_directory;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-crlf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private AssetBase Saved(AssetType type, byte[] data, out AssetBase passed)
        {
            AssetStore store = new AssetStore(new ChattelConfiguration(m_directory));
            passed = new AssetBase(UUID.Random(), "test") { Description = "", Type = (sbyte)type, Data = data };
            store.AddAsset(passed, AssetRequestInfo.GenericNetRequest());
            return store.GetAsset(passed.FullID, AssetRequestInfo.InternalRequest());
        }

        [Test]
        public void AScriptSavedThroughTheStoreReadsBackWithLf()
        {
            AssetBase stored = Saved(AssetType.LSLText, Bytes("string str = \"Halo\r\nWhirld\";\r\ndefault { state_entry() { llOwnerSay(str); } }\r\n"), out AssetBase passed);
            Assert.That(Text(stored.Data), Is.EqualTo("string str = \"Halo\nWhirld\";\ndefault { state_entry() { llOwnerSay(str); } }\n"));
            Assert.That(passed.Data, Is.EqualTo(stored.Data), "the caller's asset holds what was stored, so a compile of it sees the same text");
        }

        [Test]
        public void ANotecardSavedThroughTheStoreReadsBackWithLfAndACorrectLength()
        {
            AssetBase stored = Saved(AssetType.Notecard, Notecard("a\r\nb\r\n"), out _);
            Assert.That(Text(stored.Data), Is.EqualTo(Text(Notecard("a\nb\n"))));
        }

        [Test]
        public void ATextureSavedThroughTheStoreIsUntouched()
        {
            byte[] data = Bytes("\r\n\r\n");
            AssetBase stored = Saved(AssetType.Texture, data, out _);
            Assert.That(stored.Data, Is.EqualTo(data));
        }
    }
}
