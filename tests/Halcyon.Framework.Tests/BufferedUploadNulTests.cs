using System.Text;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>The one NUL a 7.2.5 viewer appends to a buffered upload (<c>LLBufferedAssetUploadInfo::prepareUpload</c> writes length() + 1 bytes): dropped from a script, a notecard or a gesture, exactly once, and never from anything else.</summary>
    [TestFixture]
    public class BufferedUploadNulTests
    {
        private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }

        [TestCase((sbyte)AssetType.LSLText)]
        [TestCase((sbyte)AssetType.Notecard)]
        [TestCase((sbyte)AssetType.Gesture)]
        public void OneTrailingNulOfATextAssetIsDropped(sbyte type)
        {
            Assert.That(BufferedUploadNul.StripOne(type, Bytes("default {}\n\0")), Is.EqualTo(Bytes("default {}\n")));
        }

        [TestCase((sbyte)AssetType.LSLText)]
        [TestCase((sbyte)AssetType.Notecard)]
        [TestCase((sbyte)AssetType.Gesture)]
        public void ABodyWithNoTrailingNulIsTheSameArray(sbyte type)
        {
            byte[] body = Bytes("default {}\n");
            Assert.That(BufferedUploadNul.StripOne(type, body), Is.SameAs(body));
        }

        [Test]
        public void OnlyOneOfTwoIsDroppedAndOneInsideTheTextStays()
        {
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, Bytes("a\0\0")), Is.EqualTo(Bytes("a\0")));
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, Bytes("a\0b\0")), Is.EqualTo(Bytes("a\0b")));
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, Bytes("a\0b")), Is.EqualTo(Bytes("a\0b")));
        }

        [Test]
        public void AnEmptyOrNullBodyAndALoneNulAreHandled()
        {
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, null), Is.Null);
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, new byte[0]), Is.Empty);
            Assert.That(BufferedUploadNul.StripOne((sbyte)AssetType.LSLText, new byte[] { 0 }), Is.Empty);
        }

        [TestCase((sbyte)AssetType.Texture)]
        [TestCase((sbyte)AssetType.Sound)]
        [TestCase((sbyte)AssetType.Animation)]
        [TestCase((sbyte)AssetType.Object)]
        [TestCase((sbyte)AssetType.Clothing)]
        [TestCase((sbyte)AssetType.Bodypart)]
        [TestCase((sbyte)AssetType.Settings)]
        [TestCase((sbyte)AssetType.Material)]
        public void AnyOtherAssetTypeKeepsItsBytes(sbyte type)
        {
            byte[] body = new byte[] { 1, 2, 3, 0 };
            Assert.That(BufferedUploadNul.StripOne(type, body), Is.SameAs(body));
        }
    }
}
