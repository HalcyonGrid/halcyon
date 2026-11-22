using System.IO;
using Halcyon.Framework.Serialization;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="TarArchiveReader.RetainLimit"/> (review of brief 61 stage b): a reader told to keep at most so many bytes of an entry reads the rest and throws it away, so a caller that wants only the
    /// start of an entry (a terrain materials entry: 64 KiB and one) never holds the whole of it, and the next entry is still read from the right place.
    /// </summary>
    [TestFixture]
    public class TarRetainLimitTests
    {
        private static byte[] Archive(params (string Path, byte[] Data)[] entries)
        {
            MemoryStream stream = new MemoryStream();
            TarArchiveWriter writer = new TarArchiveWriter(stream);
            foreach ((string path, byte[] data) in entries)
                writer.WriteFile(path, data);
            writer.Close();
            return stream.ToArray();
        }

        [Test]
        public void AnEntryOverTheLimitIsCutAtItAndTheNextIsReadFromTheRightPlace()
        {
            byte[] big = new byte[1024 * 1024 + 123];
            for (int i = 0; i < big.Length; i++)
                big[i] = (byte)(i % 251);
            byte[] after = { 9, 8, 7 };
            TarArchiveReader reader = new TarArchiveReader(new MemoryStream(Archive(("big.bin", big), ("after.bin", after))))
            {
                RetainLimit = path => path == "big.bin" ? 100 : int.MaxValue,
            };

            byte[] first = reader.ReadEntry(out string firstPath, out _);
            byte[] second = reader.ReadEntry(out string secondPath, out _);

            Assert.That(firstPath, Is.EqualTo("big.bin"));
            Assert.That(first, Has.Length.EqualTo(100), "no more than the limit is kept");
            Assert.That(first, Is.EqualTo(big[..100]), "and it is the start of the entry");
            Assert.That(secondPath, Is.EqualTo("after.bin"));
            Assert.That(second, Is.EqualTo(after), "the reader is where the next header is");
        }

        [Test]
        public void ALimitOfZeroKeepsNothingButTheEntryIsStillThereAndTheArchiveDoesNotEnd()
        {
            TarArchiveReader reader = new TarArchiveReader(new MemoryStream(Archive(("a.bin", new byte[5000]), ("b.bin", new byte[] { 1 }))))
            {
                RetainLimit = path => path == "a.bin" ? 0 : int.MaxValue,
            };

            byte[] first = reader.ReadEntry(out string firstPath, out _);

            Assert.That(first, Is.Not.Null.And.Empty, "null would mean the end of the archive");
            Assert.That(firstPath, Is.EqualTo("a.bin"));
            Assert.That(reader.ReadEntry(out string secondPath, out _), Is.EqualTo(new byte[] { 1 }));
            Assert.That(secondPath, Is.EqualTo("b.bin"));
        }

        [Test]
        public void WithNoLimitAnEntryIsReadWhole()
        {
            byte[] data = new byte[3000];
            TarArchiveReader reader = new TarArchiveReader(new MemoryStream(Archive(("a.bin", data))));

            Assert.That(reader.ReadEntry(out _, out _), Has.Length.EqualTo(3000));
        }
    }
}
