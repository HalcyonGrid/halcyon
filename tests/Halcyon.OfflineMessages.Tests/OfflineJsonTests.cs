using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>Reading a request body (brief 37 decision 4): the repair of a lone surrogate, the size-limited read, and the strict field readers.</summary>
    [TestFixture]
    public class OfflineJsonTests
    {
        private static string Repaired(string json)
        {
            return Encoding.UTF8.GetString(OfflineJson.ReplaceLoneSurrogateEscapes(Encoding.UTF8.GetBytes(json)));
        }

        [Test]
        public void ALoneHighOrLowSurrogateEscapeBecomesTheReplacementCharacterAndAPairIsKept()
        {
            Assert.That(Repaired("\"a\\ud800b\""), Is.EqualTo("\"a\\ufffdb\""));
            Assert.That(Repaired("\"a\\uDC00b\""), Is.EqualTo("\"a\\ufffdb\""));
            Assert.That(Repaired("\"a\\ud83d\\ude00b\""), Is.EqualTo("\"a\\ud83d\\ude00b\""), "a pair is an emoji");
            Assert.That(Repaired("\"\\ud83d\\ud83d\\ude00\""), Is.EqualTo("\"\\ufffd\\ud83d\\ude00\""), "the first of three is alone");
            Assert.That(Repaired("\"\\ude00\\ud83d\""), Is.EqualTo("\"\\ufffd\\ufffd\""), "a pair the wrong way round");
            Assert.That(Repaired("\"\\ud800"), Is.EqualTo("\"\\ufffd"), "at the very end");
        }

        [Test]
        public void AnEscapedBackslashFollowedByUIsNotAnEscapeAndOtherEscapesAreLeftAlone()
        {
            string text = "\"\\\\ud800 \\n \\\" \\u00e9 \\u0041\"";

            Assert.That(Repaired(text), Is.EqualTo(text));
        }

        [Test]
        public void ARepairedBodyParsesAndTheStringIsTheReplacementCharacter()
        {
            using (JsonDocument document = OfflineJson.ParseObject(Encoding.UTF8.GetBytes("{\"message\":\"x\\ud800y\"}")))
            {
                Assert.That(document, Is.Not.Null);
                Assert.That(document.RootElement.GetProperty("message").GetString(), Is.EqualTo("x\uFFFDy"));
            }
        }

        [TestCase("")]
        [TestCase("not json")]
        [TestCase("[1]")]
        [TestCase("\"a string\"")]
        [TestCase("{\"a\":")]
        [TestCase("{\"a\":[[[[[[[[[[[[[[[[[[[[1]]]]]]]]]]]]]]]]]]]}")]
        public void ABodyThatIsNotAnObjectOrNotJsonIsNullAndNeverAnException(string body)
        {
            Assert.That(OfflineJson.ParseObject(Encoding.UTF8.GetBytes(body)), Is.Null);
        }

        [Test]
        public void InvalidUtf8InAStringIsABadRequestAndNeverAnException()
        {
            using (JsonDocument document = OfflineJson.ParseObject(new byte[] { 0x7B, 0x22, 0x61, 0x22, 0x3A, 0x22, 0x78, 0xFF, 0xFE, 0x79, 0x22, 0x7D }))
            {
                Assert.That(document, Is.Not.Null, "the document parses; the string cannot be read");
                Assert.That(OfflineJson.TryString(document.RootElement, "a", "", out _), Is.False);
                Assert.That(OfflineJson.TryGuid(document.RootElement, "a", out _), Is.False);
            }
        }

        [Test]
        public async System.Threading.Tasks.Task TheBodyIsReadUpToTheLimitAndNullPastIt()
        {
            Assert.That((await OfflineJson.ReadBodyAsync(new MemoryStream(new byte[100]), 100, CancellationToken.None)).Length, Is.EqualTo(100));
            Assert.That(await OfflineJson.ReadBodyAsync(new MemoryStream(new byte[101]), 100, CancellationToken.None), Is.Null);
            Assert.That((await OfflineJson.ReadBodyAsync(new MemoryStream(), 100, CancellationToken.None)).Length, Is.EqualTo(0));
        }

        [Test]
        public void TheFieldReadersAreStrictAboutKindRangeAndGuids()
        {
            using (JsonDocument document = JsonDocument.Parse("{\"id\":\"6F1C4A52-3A7E-4F0B-9C64-0D6F3F2A8B11\",\"n\":300,\"s\":5,\"b\":\"yes\",\"ids\":[1,2,\"x\"],\"f\":1e999}"))
            {
                JsonElement root = document.RootElement;

                Assert.That(OfflineJson.TryGuid(root, "id", out string guid), Is.True);
                Assert.That(guid, Is.EqualTo("6f1c4a52-3a7e-4f0b-9c64-0d6f3f2a8b11"), "lower case with hyphens");
                Assert.That(OfflineJson.TryGuid(root, "missing", out _), Is.False);
                Assert.That(OfflineJson.TryGuid(root, "s", out _), Is.False, "a number is not a GUID");
                Assert.That(OfflineJson.TryLong(root, "n", 0, 0, 255, out _), Is.False, "out of range");
                Assert.That(OfflineJson.TryLong(root, "missing", 7, 0, 255, out long defaulted), Is.True);
                Assert.That(defaulted, Is.EqualTo(7));
                Assert.That(OfflineJson.TryLong(root, "id", 0, 0, 255, out _), Is.False, "a string is not a number");
                Assert.That(OfflineJson.TryBool(root, "b", false, out _), Is.False, "\"yes\" is not a boolean");
                Assert.That(OfflineJson.TryIds(root, "ids", 10, out _), Is.False, "a string among the ids");
                Assert.That(OfflineJson.TryFloat(root, "f", out _), Is.False, "not finite");
            }
        }

        [Test]
        public void TheIdListHasALimitAndAnIdStartsAtOne()
        {
            using (JsonDocument document = JsonDocument.Parse("{\"a\":[1,2,3],\"z\":[0],\"neg\":[-1]}"))
            {
                Assert.That(OfflineJson.TryIds(document.RootElement, "a", 3, out var ids), Is.True);
                Assert.That(ids, Is.EqualTo(new long[] { 1, 2, 3 }));
                Assert.That(OfflineJson.TryIds(document.RootElement, "a", 2, out _), Is.False);
                Assert.That(OfflineJson.TryIds(document.RootElement, "z", 5, out _), Is.False);
                Assert.That(OfflineJson.TryIds(document.RootElement, "neg", 5, out _), Is.False);
                Assert.That(OfflineJson.TryIds(document.RootElement, "absent", 5, out var none), Is.True);
                Assert.That(none, Is.Empty);
            }
        }

        [Test]
        public void ABucketMustBeBase64OrEmpty()
        {
            Assert.That(OfflineJson.IsBase64(""), Is.True);
            Assert.That(OfflineJson.IsBase64(Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 })), Is.True);
            Assert.That(OfflineJson.IsBase64("***"), Is.False);
            Assert.That(OfflineJson.IsBase64("AAA"), Is.False, "padding is required");
        }
    }
}
