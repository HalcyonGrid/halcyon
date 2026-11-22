using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// The parse of the estate tools' <c>texturedetail</c> message (handoff brief 61 stage T2, ADR 0043 point 3): each parameter is <c>"slot id"</c>; garbage is dropped and never throws (the
    /// old parser used <c>Convert.ToInt16</c> and <c>new UUID(string)</c>, which throw on the packet thread), a slot is an integer 0 to 3, a null id is ignored, and a message of more than four
    /// entries is refused whole before anything is parsed.
    /// </summary>
    [TestFixture]
    public class TerrainDetailMessageTests
    {
        private static byte[] Text(string text) { return Encoding.UTF8.GetBytes(text); }

        private static List<KeyValuePair<int, UUID>> Parse(params string[] parameters)
        {
            Assert.That(TerrainDetailMessage.TryParse(parameters.Select(Text).ToList(), out List<KeyValuePair<int, UUID>> entries), Is.True);
            return entries;
        }

        [Test]
        public void FourGoodEntriesAreReadInOrder()
        {
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random(), d = UUID.Random();

            List<KeyValuePair<int, UUID>> entries = Parse("0 " + a, "1 " + b, "2 " + c, "3 " + d);

            Assert.That(entries, Is.EqualTo(new[] { KeyValuePair.Create(0, a), KeyValuePair.Create(1, b), KeyValuePair.Create(2, c), KeyValuePair.Create(3, d) }));
        }

        [Test]
        public void TheViewersParametersEndWithANulByteAndStillParse()
        {
            // Found by the harness: the viewers (and LibreMetaverse) send each parameter as a null-terminated string, as the old parser's Utils.BytesToString read it.
            UUID a = UUID.Random(), b = UUID.Random();
            List<byte[]> parameters = new List<byte[]> { Text("0 " + a + "\0"), Text("3 " + b + "\0") };

            Assert.That(TerrainDetailMessage.TryParse(parameters, out List<KeyValuePair<int, UUID>> entries), Is.True);

            Assert.That(entries, Is.EqualTo(new[] { KeyValuePair.Create(0, a), KeyValuePair.Create(3, b) }));
        }

        [Test]
        public void GarbageIsDroppedWithoutAnException()
        {
            UUID good = UUID.Random();
            string[] garbage =
            {
                "", " ", "x", "0", "0 ", " 0", "0  " + good, "0 " + good + " extra", "a " + good, "0 notauuid", "0 " + good.ToString().Substring(1),
                "-1 " + good, "4 " + good, "99999999999999999999 " + good, "+1 " + good, "1.5 " + good, "1e0 " + good, "\0 \0", new string('9', 10000), "0 " + new string('f', 10000),
            };

            List<KeyValuePair<int, UUID>> entries = Parse(garbage.Concat(new[] { "2 " + good }).Take(4).ToArray());
            Assert.That(entries, Is.Empty, "four garbage entries");

            foreach (string one in garbage)
                Assert.That(Parse(one), Is.Empty, "'" + (one.Length > 30 ? one.Substring(0, 30) : one) + "'");
            Assert.That(Parse("2 " + good), Is.EqualTo(new[] { KeyValuePair.Create(2, good) }));
        }

        [Test]
        public void ANullParameterOrAnInvalidUtf8ParameterIsDroppedWithoutAnException()
        {
            UUID good = UUID.Random();
            List<byte[]> parameters = new List<byte[]> { null, new byte[] { 0xFF, 0xFE, 0x20, 0xC3, 0x28 }, Text("1 " + good) };

            Assert.That(TerrainDetailMessage.TryParse(parameters, out List<KeyValuePair<int, UUID>> entries), Is.True);

            Assert.That(entries, Is.EqualTo(new[] { KeyValuePair.Create(1, good) }));
        }

        [Test]
        public void ANullIdIsIgnored()
        {
            Assert.That(Parse("0 " + UUID.Zero), Is.Empty);
        }

        [Test]
        public void ASlotIsAnIntegerZeroToThree()
        {
            UUID id = UUID.Random();

            Assert.That(Parse("0 " + id, "3 " + id).Select(e => e.Key), Is.EqualTo(new[] { 0, 3 }));
            Assert.That(Parse("4 " + id, "7 " + id, "255 " + id), Is.Empty);
        }

        [Test]
        public void MoreThanFourEntriesRefuseTheMessageWhole()
        {
            UUID id = UUID.Random();
            List<byte[]> five = Enumerable.Range(0, 5).Select(i => Text((i % 4) + " " + id)).ToList();

            Assert.That(TerrainDetailMessage.TryParse(five, out List<KeyValuePair<int, UUID>> entries), Is.False);
            Assert.That(entries, Is.Empty);
        }

        [Test]
        public void MoreThanFourEntriesAreRefusedBeforeAnyIsParsed()
        {
            // Five parameters each a megabyte: the count is checked first, so no parse is spent on them.
            List<byte[]> five = Enumerable.Range(0, 5).Select(i => new byte[1 << 20]).ToList();

            Assert.That(TerrainDetailMessage.TryParse(five, out _), Is.False);
        }

        [Test]
        public void NoParametersIsAnEmptyMessage()
        {
            Assert.That(TerrainDetailMessage.TryParse(new List<byte[]>(), out List<KeyValuePair<int, UUID>> entries), Is.True);
            Assert.That(entries, Is.Empty);
        }
    }
}
