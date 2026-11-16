using System.Text;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// What llGetNotecardLine sees of a notecard saved with CRLF (HalcyonGrid/halcyon#5), before and after the save
    /// normalises it. The reader only recognises a header line that is exactly "{" or "}", so a notecard whose header
    /// lines end in CRLF read as empty.
    /// </summary>
    [TestFixture]
    public class NotecardLineEndingTests
    {
        private static byte[] CrLfNotecard(string text)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\r\n{\r\nLLEmbeddedItems version 1\r\n{\r\ncount 0\r\n}\r\nText length "
                + Encoding.UTF8.GetByteCount(text) + "\r\n" + text + "}\r\n");
        }

        private static string[] Lines(byte[] data)
        {
            UUID id = UUID.Random();
            NotecardCache.Cache(id, data);
            int count = NotecardCache.GetLines(id);
            string[] lines = new string[count];
            for (int i = 0; i < count; i++)
                lines[i] = NotecardCache.GetLine(id, i, 0, 1000);
            return lines;
        }

        [Test]
        public void ACrLfNotecardNotNormalisedIsNotReadLineForLine()
        {
            // What was stored before the save normalised: the reader does not find the header, so the text is lost.
            Assert.That(Lines(CrLfNotecard("first line\r\nsecond line")), Is.Not.EqualTo(new[] { "first line", "second line" }));
        }

        [Test]
        public void ACrLfNotecardNormalisedOnSaveReadsLineForLine()
        {
            byte[] saved = TextAssetLineEndings.Normalise((sbyte)AssetType.Notecard, CrLfNotecard("first line\r\nsecond line"));

            Assert.That(Lines(saved), Is.EqualTo(new[] { "first line", "second line" }));
        }
    }
}
