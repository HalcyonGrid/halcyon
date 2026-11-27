using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CoreJ2K.Skia;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What the profile picture check costs the region and what it stores (brief 20 session A review, items 1 and 5): the header's tile size and count are read before anything is decoded, a body that ends
    /// before its declared end is never decoded, decodes are limited in number and time, and what is stored is the bare codestream cut at its end marker.
    /// </summary>
    [TestFixture]
    public class ProfileImageRulesTests
    {
        private const int MaxBytes = 512 * 1024;

        private static ProfileImageDecodeGate NewGate(int slots = 2) { return new ProfileImageDecodeGate(slots, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30)); }

        private static SKBitmap Picture(int width, int height)
        {
            SKBitmap bitmap = new SKBitmap(width, height);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    bitmap.SetPixel(x, y, new SKColor((byte)(x * 3), (byte)(y * 5), (byte)(x + y), 255));
            return bitmap;
        }

        /// <summary>A real JP2 file of a picture, with the tile size asked for (0: the encoder's own).</summary>
        private static byte[] Jp2(int width, int height, int tile = 0)
        {
            using (SKBitmap bitmap = Picture(width, height))
            {
                if (tile == 0)
                    return CoreJ2K.Skia.SKBitmapJ2kExtensions.EncodeToJ2KLossless(bitmap);
                return bitmap.EncodeToJ2K(new CoreJ2K.Configuration.J2KEncoderConfiguration().WithLossless().WithFileFormat(true).WithTiles(t => t.SetSize(tile, tile)));
            }
        }

        private static byte[] Bare(byte[] jp2)
        {
            int box = IndexOf(jp2, Encoding.ASCII.GetBytes("jp2c"));
            Assert.That(box, Is.GreaterThan(3), "the encoder wrote a codestream box");
            return jp2.Skip(box + 4).ToArray();
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
                if (haystack.Skip(i).Take(needle.Length).SequenceEqual(needle))
                    return i;
            return -1;
        }

        private static void Put32(byte[] data, int at, uint value)
        {
            data[at] = (byte)(value >> 24); data[at + 1] = (byte)(value >> 16); data[at + 2] = (byte)(value >> 8); data[at + 3] = (byte)value;
        }

        /// <summary>The header of a small real picture with a size and tiling it does not have: what a forged upload looks like.</summary>
        private static byte[] Forged(uint width, uint height, uint tileWidth, uint tileHeight)
        {
            byte[] data = Bare(Jp2(64, 48));
            Put32(data, 8, width); Put32(data, 12, height);
            Put32(data, 24, tileWidth); Put32(data, 28, tileHeight);
            return data;
        }

        [Test]
        public void ATinyTileSizeThatMakesTensOfThousandsOfTilesIsRefusedOnTheHeaderWithoutADecode()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] forged = Forged(1024, 1024, 5, 5);   // 263 bytes or so that cost a decoder gigabytes of tile state: 41,616 tiles
            Assert.That(forged.Length, Is.LessThan(2000));

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool ok = ProfileImageRules.TryCheck(forged, MaxBytes, 1024, gate, out byte[] stored, out string reason);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(ok, Is.False);
            Assert.That(stored, Is.Null);
            Assert.That(reason, Is.EqualTo("wrong tiling"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(0), "nothing was decoded");
            Assert.That(allocated, Is.LessThan(1024 * 1024), "the refusal costs nothing worth measuring");
        }

        [Test]
        public void ATileSideUnder64OfAnImageThatIsNotSmallerIsRefusedAndASmallImageMayHaveASmallTile()
        {
            ProfileImageDecodeGate gate = NewGate();
            Assert.That(ProfileImageRules.TryCheck(Forged(128, 128, 32, 128), MaxBytes, 1024, gate, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong tiling"), "32 is under 64 for an image 128 wide");
            Assert.That(ProfileImageRules.TryCheck(Forged(128, 128, 128, 63), MaxBytes, 1024, gate, out _, out reason), Is.False, "the height counts as well");
            Assert.That(gate.DecodesStarted, Is.EqualTo(0));

            // An image 16 wide is smaller than 64: its tile may be 16 or less. This one is a real picture cut in 16 pixel tiles.
            byte[] small = Jp2(32, 16, 16);
            Assert.That(ProfileImageRules.TryCheck(small, MaxBytes, 1024, gate, out _, out reason), Is.True, reason);
        }

        [Test]
        public void ThePictureAtTheLargestSizeTheSettingAllowsIsDecodedUnderTheLimitsItIsGiven()
        {
            // The decoder's own limits are made from the setting: a legal picture at the edge of it must not be refused by them. 512 by 512 is the default maximum; an alpha channel makes four components.
            ProfileImageDecodeGate gate = NewGate();
            using (SKBitmap bitmap = Picture(512, 512))
            {
                byte[] jp2 = J2K.Encode(bitmap, true);
                Assert.That(jp2.Length, Is.LessThan(MaxBytes * 2));
                Assert.That(ProfileImageRules.TryCheck(jp2, jp2.Length, 512, gate, out byte[] stored, out string reason), Is.True, reason);
                Assert.That(J2K.TryDecode(stored, out SKBitmap decoded), Is.True);
                using (decoded)
                    Assert.That((decoded.Width, decoded.Height), Is.EqualTo((512, 512)));
            }

            Assert.That(ProfileImageRules.TryCheck(Jp2(64, 64), MaxBytes, 64, gate, out _, out string small), Is.True, "and at the smallest the setting can be: " + small);
        }

        [Test]
        public void ATileSideOf64IsAccepted()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] tiled = Jp2(128, 128, 64);
            Assert.That(ProfileImageRules.TryCheck(tiled, MaxBytes, 1024, gate, out byte[] stored, out string reason), Is.True, reason);
            Assert.That(gate.DecodesStarted, Is.EqualTo(1));
            Assert.That(J2K.TryDecode(stored, out SKBitmap bitmap), Is.True);
            using (bitmap)
                Assert.That((bitmap.Width, bitmap.Height), Is.EqualTo((128, 128)));
        }

        [Test]
        public void MoreThan256TilesAreRefusedAndExactly256Are()
        {
            ProfileImageDecodeGate gate = NewGate();
            // 17 by 18 tiles of 64: 306.
            Assert.That(ProfileImageRules.TryCheck(Forged(17 * 64, 18 * 64, 64, 64), MaxBytes, 2048, gate, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong tiling"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(0));

            // 16 by 16 is 256: past the tiling check. The forged body holds one tile of the 256 it declares, so it is refused as a body that ends early, never on the count.
            Assert.That(ProfileImageRules.TryCheck(Forged(16 * 64, 16 * 64, 64, 64), MaxBytes, 2048, gate, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("truncated"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(0));
        }

        [Test]
        public void ABodyThatHoldsFewerTilesThanItsHeaderDeclaresIsRefusedBeforeADecode()
        {
            ProfileImageDecodeGate gate = NewGate();
            Assert.That(ProfileImageRules.TryCheck(Forged(128, 128, 64, 64), MaxBytes, 1024, gate, out _, out string reason), Is.False, "the body has one tile and the header says four");
            Assert.That(reason, Is.EqualTo("truncated"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(0));
        }

        [Test]
        public void ATileGridThatDoesNotCoverTheImageIsRefused()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] data = Forged(256, 256, 128, 128);
            Put32(data, 32, 200);   // XTOsiz past the image's own offset (0): the grid would start inside the picture
            Assert.That(ProfileImageRules.TryCheck(data, MaxBytes, 1024, gate, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong tiling"));

            data = Forged(256, 256, 0, 128);   // a tile of no width
            Assert.That(ProfileImageRules.TryCheck(data, MaxBytes, 1024, gate, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong tiling"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(0));
        }

        [Test]
        public void ABodyThatEndsBeforeItsDeclaredEndIsRefusedAndNeverDecoded()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] whole = Bare(Jp2(96, 64));
            Assert.That(ProfileImageRules.TryCheck(whole, MaxBytes, 1024, gate, out _, out string reason), Is.True, reason);
            int started = gate.DecodesStarted;

            foreach (int cut in new[] { 1, 2, 3, 10, whole.Length / 2 })
            {
                byte[] truncated = whole.Take(whole.Length - cut).ToArray();
                Assert.That(ProfileImageRules.TryCheck(truncated, MaxBytes, 1024, gate, out byte[] stored, out reason), Is.False, "cut by " + cut);
                Assert.That(reason, Is.EqualTo("truncated"), "cut by " + cut);
                Assert.That(stored, Is.Null);
            }

            byte[] noBody = whole.Take(whole.Length).ToArray();
            int sot = IndexOf(noBody, new byte[] { 0xFF, 0x90 });
            Assert.That(sot, Is.GreaterThan(40));
            Assert.That(ProfileImageRules.TryCheck(noBody.Take(sot).ToArray(), MaxBytes, 1024, gate, out _, out reason), Is.False, "a header and no tile at all");
            Assert.That(reason, Is.EqualTo("truncated"));
            Assert.That(gate.DecodesStarted, Is.EqualTo(started), "no truncated body reached the decoder");
        }

        [Test]
        public void AJp2WrapperIsDroppedAndOnlyTheBareCodestreamIsStoredAndItDecodesToTheSameSize()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] file = Jp2(96, 64);
            Assert.That(file.Take(12).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 12, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A }), "this is a JP2 file");

            Assert.That(ProfileImageRules.TryCheck(file, MaxBytes, 1024, gate, out byte[] stored, out string reason), Is.True, reason);
            Assert.That(stored.Take(4).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), "a bare codestream starts at its SOC and SIZ");
            Assert.That(stored.TakeLast(2).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0xD9 }), "and ends at its EOC");
            Assert.That(stored.Length, Is.LessThan(file.Length));
            Assert.That(J2K.TryDecode(stored, out SKBitmap bitmap), Is.True);
            using (bitmap)
                Assert.That((bitmap.Width, bitmap.Height), Is.EqualTo((96, 64)));
        }

        [Test]
        public void BoxesAfterTheCodestreamAndTrailingBytesOfABareUploadAreDropped()
        {
            ProfileImageDecodeGate gate = NewGate();
            byte[] bare = Bare(Jp2(96, 64));

            byte[] withGarbage = bare.Concat(Encoding.ASCII.GetBytes("<script>trailing garbage that is not part of the picture</script>")).ToArray();
            Assert.That(ProfileImageRules.TryCheck(withGarbage, MaxBytes, 1024, gate, out byte[] stored, out string reason), Is.True, reason);
            Assert.That(stored, Is.EqualTo(bare), "the garbage after the end marker is not stored");

            // A JP2 file with a box after its codestream box.
            byte[] file = Jp2(96, 64);
            byte[] extra = new byte[] { 0, 0, 0, 20, (byte)'x', (byte)'m', (byte)'l', (byte)' ', 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
            byte[] wrapped = file.Concat(extra).ToArray();
            int box = IndexOf(file, Encoding.ASCII.GetBytes("jp2c")) - 4;
            // The codestream box of the encoder's file runs to the end (length 0) or has its own length: either way the box after it must not be kept.
            Assert.That(ProfileImageRules.TryCheck(wrapped, MaxBytes, 1024, gate, out stored, out reason), Is.True, reason);
            Assert.That(stored.TakeLast(2).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0xD9 }));
            Assert.That(IndexOf(stored, Encoding.ASCII.GetBytes("xml ")), Is.EqualTo(-1));
            Assert.That(box, Is.GreaterThan(0));
        }

        [Test]
        public void ADecodeThatCannotGetASlotIsBusyAndNothingIsDecoded()
        {
            ProfileImageDecodeGate gate = new ProfileImageDecodeGate(1, TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(30));
            using (gate.TryEnter())
            {
                Assert.That(ProfileImageRules.TryCheck(Jp2(64, 48), MaxBytes, 1024, gate, out byte[] stored, out string reason), Is.False);
                Assert.That(reason, Is.EqualTo(ProfileImageRules.BusyReason));
                Assert.That(stored, Is.Null);
            }

            Assert.That(ProfileImageRules.TryCheck(Jp2(64, 48), MaxBytes, 1024, gate, out _, out string again), Is.True, "the slot is free again: " + again);
        }

        [Test]
        public void TwentyParallelEntriesNeverRunMoreThanTheLimitAndTheRestAreTurnedAway()
        {
            ProfileImageDecodeGate gate = new ProfileImageDecodeGate(2, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(30));
            using (ManualResetEventSlim release = new ManualResetEventSlim())
            using (CountdownEvent inside = new CountdownEvent(2))
            {
                int busy = 0;
                Task[] tasks = Enumerable.Range(0, 20).Select(_ => Task.Factory.StartNew(() =>
                {
                    IDisposable slot = gate.TryEnter();
                    if (slot == null)
                    {
                        Interlocked.Increment(ref busy);
                        return;
                    }

                    using (slot)
                    {
                        inside.Signal();
                        release.Wait(TimeSpan.FromSeconds(10));
                    }
                }, TaskCreationOptions.LongRunning)).ToArray();

                Assert.That(inside.Wait(TimeSpan.FromSeconds(10)), Is.True, "two entered");
                Thread.Sleep(600);   // longer than the wait: whoever did not get a slot has given up
                Assert.That(Volatile.Read(ref busy), Is.EqualTo(18), "the other eighteen were told it is busy");
                release.Set();
                Task.WaitAll(tasks);
            }

            Assert.That(gate.PeakConcurrent, Is.EqualTo(2), "never more than the limit at once");
            Assert.That(gate.DecodesStarted, Is.EqualTo(2));
        }

        [Test]
        public void TwentyParallelForgedPicturesThatPassTheHeaderNeverDecodeMoreThanTheLimitAtOnce()
        {
            // A real picture's header and tile structure with its entropy-coded body overwritten: it passes every check made before the decoder and the decoder refuses it.
            byte[] real = Bare(Jp2(256, 256));
            byte[] forged = (byte[])real.Clone();
            int sod = IndexOf(forged, new byte[] { 0xFF, 0x93 });
            Assert.That(sod, Is.GreaterThan(0));
            for (int i = sod + 2; i < forged.Length - 2; i++)
                forged[i] = (byte)(i * 31);

            ProfileImageDecodeGate gate = new ProfileImageDecodeGate(2, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            long before = GC.GetTotalAllocatedBytes(false);
            Parallel.For(0, 20, new ParallelOptions { MaxDegreeOfParallelism = 20 }, index => ProfileImageRules.TryCheck(forged, MaxBytes, 512, gate, out _, out _));
            long allocated = GC.GetTotalAllocatedBytes(false) - before;

            Assert.That(gate.PeakConcurrent, Is.LessThanOrEqualTo(2));
            Assert.That(gate.DecodesStarted, Is.EqualTo(20), "each got its turn within the wait");
            Assert.That(allocated, Is.LessThan(20L * 64 * 1024 * 1024), "twenty small forged pictures do not allocate gigabytes: at most 64 MiB each");
        }

        [Test]
        public void ADecodeThatOutlastsItsBudgetIsStoppedAndRefused()
        {
            ProfileImageDecodeGate gate = new ProfileImageDecodeGate(2, TimeSpan.FromSeconds(1), TimeSpan.Zero);
            byte[] big = Jp2(512, 512);
            Assert.That(ProfileImageRules.TryCheck(big, MaxBytes, 512, gate, out byte[] stored, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("took too long"));
            Assert.That(stored, Is.Null);
        }

        [Test]
        public void AnUploadThatFindsEveryDecodeSlotTakenIsAnswered503WithStateErrorAndStoresNothing()
        {
            ProfileImageDecodeGate shared = ProfileImageDecodeGate.Shared;
            List<IDisposable> held = new List<IDisposable>();
            try
            {
                for (int i = 0; i < shared.Limit; i++)
                    held.Add(shared.TryEnter());
                Assert.That(held, Has.All.Not.Null);

                // Nothing past the check is touched (no scene, no store): the answer is made before an asset is made.
                AgentProfileModule.AgentProfileCaps caps = new AgentProfileModule.AgentProfileCaps(null, AgentProfileSettings.FromConfig(null), null, LibreMetaverse.UUID.Random(), null, null, null, null, new object());
                (string body, int status) = caps.AcceptUpload(Jp2(64, 48), true);

                Assert.That(status, Is.EqualTo(503));
                LibreMetaverse.StructuredData.OSDMap answer = (LibreMetaverse.StructuredData.OSDMap)LibreMetaverse.StructuredData.OSDParser.DeserializeLLSDXml(body);
                Assert.That(answer["state"].AsString(), Is.EqualTo("error"));
                Assert.That(answer["message"].AsString(), Is.EqualTo(ProfileImageRules.BusyReason));
                Assert.That(answer.ContainsKey("new_asset"), Is.False);
            }
            finally
            {
                foreach (IDisposable slot in held)
                    slot?.Dispose();
            }
        }

        [Test]
        public void TheSettingsForTheDecodeGateAndTheLowerDimensionDefaultAreClamped()
        {
            AgentProfileSettings defaults = AgentProfileSettings.FromConfig(null);
            Assert.That(defaults.MaxConcurrentImageDecodes, Is.EqualTo(2));
            Assert.That(defaults.MaxImageDimension, Is.EqualTo(512), "the viewer sends at most 256: LLProfileImagePicker::notify, MAX_DIM");

            AgentProfileSettings low = AgentProfileSettings.FromConfig(Halcyon.Configuration.TomlConfigSource.Parse("[AgentProfile]\nMaxConcurrentImageDecodes = 0\n", "test"));
            AgentProfileSettings high = AgentProfileSettings.FromConfig(Halcyon.Configuration.TomlConfigSource.Parse("[AgentProfile]\nMaxConcurrentImageDecodes = 999\n", "test"));
            Assert.That(low.MaxConcurrentImageDecodes, Is.EqualTo(1));
            Assert.That(high.MaxConcurrentImageDecodes, Is.EqualTo(16));
        }
    }
}
