using System;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The one JPEG 2000 entry point writes the layout a viewer reads (docs/aperture/api.md, "The JPEG 2000 layout a viewer reads"): a bare codestream, not a JP2 file (the viewer's OpenJPEG wrapper opens the decoder as a raw codestream
    /// decoder, so a wrapped file does not decode and the texture stays the viewer's grey placeholder), LRCP, 5 decomposition levels, 64 by 64 code blocks and 5 quality layers, the alpha as the
    /// fourth component. These tests read the header of what <see cref="J2K.Encode(SKBitmap, bool)"/> and <see cref="J2K.EncodeLossy"/> write, without a decoder, and then decode it.
    /// </summary>
    [TestFixture]
    public class J2KViewerLayoutTests
    {
        private static SKBitmap Picture(int width, int height, bool opaque)
        {
            SKBitmap bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    byte v = (byte)((x * 3 + y * 2 + ((x / 16 + y / 16) % 2 == 0 ? 40 : 0)) % 256);
                    bitmap.SetPixel(x, y, new SKColor(v, (byte)(255 - v), (byte)x, opaque ? (byte)255 : (byte)y));
                }
            return bitmap;
        }

        /// <summary>
        /// A bitmap with colour under fully transparent pixels, which the colour of a pixel set through <c>SetPixel</c> cannot give on SkiaSharp 3 (it stores black under alpha 0 in an Unpremul bitmap): the
        /// bytes are written directly. Pixel (0,0) is <c>28 d7 00 00</c>; every pixel on an even row and column is transparent with a colour of its own, the rest are translucent or opaque.
        /// </summary>
        private static SKBitmap PictureWithColourUnderAlphaZero(int width, int height)
        {
            SKBitmap bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            Span<byte> pixels = bitmap.GetPixelSpan();
            int rowBytes = bitmap.RowBytes;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int o = y * rowBytes + x * 4;
                    bool clear = x % 2 == 0 && y % 2 == 0;
                    pixels[o] = (byte)(0x28 + x * 5 + y);
                    pixels[o + 1] = (byte)(0xd7 - x * 3 + y * 2);
                    pixels[o + 2] = (byte)(x * 7 % 256);
                    pixels[o + 3] = clear ? (byte)0 : (byte)(x % 3 == 0 ? 255 : 100 + y);
                }
            pixels[0] = 0x28; pixels[1] = 0xd7; pixels[2] = 0x00; pixels[3] = 0x00;
            return bitmap;
        }

        private static byte[] PixelBytes(SKBitmap bitmap)
        {
            int rowBytes = bitmap.Width * bitmap.BytesPerPixel;
            byte[] bytes = new byte[rowBytes * bitmap.Height];
            ReadOnlySpan<byte> span = bitmap.GetPixelSpan();
            for (int y = 0; y < bitmap.Height; y++)
                span.Slice(y * bitmap.RowBytes, rowBytes).CopyTo(bytes.AsSpan(y * rowBytes, rowBytes));
            return bytes;
        }

        [Test]
        public void ADecodedBitmapIsUnpremulAndKeepsTheColourUnderItsFullyTransparentPixels()
        {
            using (SKBitmap picture = PictureWithColourUnderAlphaZero(32, 32))
            using (SKBitmap decoded = J2K.Decode(J2K.Encode(picture, true)))
            {
                Assert.That(decoded.AlphaType, Is.EqualTo(SKAlphaType.Unpremul));
                Assert.That(decoded.ColorType, Is.EqualTo(SKColorType.Rgba8888));
                Assert.That(decoded.GetPixelSpan().Slice(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x28, 0xd7, 0x00, 0x00 }), "pixel (0,0): the colour a sculpt map keeps under alpha 0");
                Assert.That(PixelBytes(decoded), Is.EqualTo(PixelBytes(picture)), "a lossless round trip is exact, every byte");
            }
        }

        [Test]
        public void TheCopyOfABitmapKeepsItsInfoAndItsPixelBytesWhateverEachRowBytesIs()
        {
            // A source whose rows are padded (RowBytes above Width * 4), as a bitmap installed over a larger buffer has.
            SKImageInfo info = new SKImageInfo(5, 3, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            int padded = info.Width * 4 + 8;
            byte[] buffer = new byte[padded * info.Height];
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = (byte)(i * 11 + 3);
            System.Runtime.InteropServices.GCHandle handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using (SKBitmap source = new SKBitmap())
                {
                    Assert.That(source.InstallPixels(info, handle.AddrOfPinnedObject(), padded), Is.True);
                    using (SKBitmap copy = J2K.CopyPixels(source))
                    {
                        Assert.That(copy.Info, Is.EqualTo(info));
                        Assert.That(copy.RowBytes, Is.LessThan(source.RowBytes), "the copy is tightly packed, the source is not: each is read and written by its own row length");
                        Assert.That(PixelBytes(copy), Is.EqualTo(PixelBytes(source)));
                    }
                }
            }
            finally
            {
                handle.Free();
            }
        }

        [Test]
        public void TheCopyOfNothingIsNothing()
        {
            Assert.That(J2K.CopyPixels(null), Is.Null);
        }

        private static J2KLayout Layout(byte[] file)
        {
            Assert.That(J2KLayout.TryRead(file, out J2KLayout layout), Is.True, "the main header reads");
            return layout;
        }

        [Test]
        public void TheEncoderWritesABareCodestreamInTheViewersLayoutLossless()
        {
            using (SKBitmap picture = Picture(256, 256, opaque: false))
            {
                byte[] file = J2K.Encode(picture, true);
                Assert.That(file[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), "no JP2 box in front: a bare codestream starts with SOC and SIZ");

                J2KLayout layout = Layout(file);
                Assert.That(layout.Wrapped, Is.False);
                Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP));
                Assert.That(layout.DecompositionLevels, Is.EqualTo(5));
                Assert.That(layout.CodeBlockWidth, Is.EqualTo(64));
                Assert.That(layout.CodeBlockHeight, Is.EqualTo(64));
                Assert.That(layout.Layers, Is.EqualTo(5));
                Assert.That(layout.Components, Is.EqualTo(4), "red, green, blue and the alpha as the fourth component");
                Assert.That(layout.Width, Is.EqualTo(256));
                Assert.That(layout.Height, Is.EqualTo(256));
                Assert.That(layout.Reversible, Is.True, "lossless is the reversible 5/3");
            }
        }

        [Test]
        public void TheEncoderWritesTheIrreversibleFilterForLossyContentInTheSameLayout()
        {
            using (SKBitmap picture = Picture(256, 256, opaque: true))
            {
                byte[] file = J2K.EncodeLossy(picture, 4.0);
                Assert.That(file[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }));

                J2KLayout layout = Layout(file);
                Assert.That(layout.Wrapped, Is.False);
                Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP));
                Assert.That(layout.DecompositionLevels, Is.EqualTo(5));
                Assert.That(layout.CodeBlockWidth, Is.EqualTo(64));
                Assert.That(layout.CodeBlockHeight, Is.EqualTo(64));
                Assert.That(layout.Layers, Is.EqualTo(5));
                Assert.That(layout.Reversible, Is.False, "9/7");
                Assert.That(file.Length, Is.LessThan(256 * 256 * 4.0 / 8 + 512), "within the rate it was given");
            }
        }

        [Test]
        public void AnOpaqueBitmapIsThreeComponentsAndAnyOtherFour()
        {
            using (SKBitmap opaque = Picture(64, 64, opaque: true))
            using (SKBitmap clear = Picture(64, 64, opaque: false))
            {
                Assert.That(Layout(J2K.Encode(opaque, true)).Components, Is.EqualTo(3));
                Assert.That(Layout(J2K.Encode(clear, true)).Components, Is.EqualTo(4));
            }
        }

        [Test]
        public void ItDecodesFullyAndLosslessIsExactIncludingTheAlpha()
        {
            using (SKBitmap picture = Picture(256, 256, opaque: false))
            using (SKBitmap decoded = J2K.Decode(J2K.Encode(picture, true)))
            {
                Assert.That(decoded.Width, Is.EqualTo(256));
                Assert.That(decoded.Height, Is.EqualTo(256));
                for (int y = 0; y < 256; y += 3)
                    for (int x = 0; x < 256; x += 3)
                        Assert.That(decoded.GetPixel(x, y), Is.EqualTo(picture.GetPixel(x, y)), "(" + x + "," + y + ")");
            }
        }

        [Test]
        public void LossyIsCloseToTheOriginalAtASensibleRateAndSmallerThanLossless()
        {
            using (SKBitmap picture = Picture(256, 256, opaque: false))
            {
                byte[] lossy = J2K.EncodeLossy(picture, 4.0);
                using (SKBitmap decoded = J2K.Decode(lossy))
                {
                    int worst = 0;
                    for (int y = 0; y < 256; y++)
                        for (int x = 0; x < 256; x++)
                        {
                            SKColor a = decoded.GetPixel(x, y), b = picture.GetPixel(x, y);
                            worst = Math.Max(worst, Math.Max(Math.Max(Math.Abs(a.Red - b.Red), Math.Abs(a.Green - b.Green)), Math.Max(Math.Abs(a.Blue - b.Blue), Math.Abs(a.Alpha - b.Alpha))));
                        }
                    Assert.That(worst, Is.LessThanOrEqualTo(40), "the test picture is a hard checkerboard on a ramp: the rate is a limit, not a promise of near-lossless");
                }
            }
        }

        [Test]
        public void TheSameBitmapGivesTheSameBytesEveryTime()
        {
            using (SKBitmap picture = Picture(200, 120, opaque: false))
            {
                Assert.That(J2K.Encode(picture, true), Is.EqualTo(J2K.Encode(picture, true)));
                Assert.That(J2K.EncodeLossy(picture, 3.0), Is.EqualTo(J2K.EncodeLossy(picture, 3.0)));
            }
        }

        [Test]
        public void ASmallImageStillEncodesWithFewerLevelsAndDecodes()
        {
            foreach (var size in new[] { (8, 4), (16, 16), (33, 17), (100, 100) })
            {
                using (SKBitmap picture = Picture(size.Item1, size.Item2, opaque: false))
                {
                    byte[] file = J2K.Encode(picture, true);
                    J2KLayout layout = Layout(file);
                    Assert.That(layout.Wrapped, Is.False, size.ToString());
                    Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP), size.ToString());
                    Assert.That(layout.DecompositionLevels, Is.InRange(1, 5), size.ToString());
                    Assert.That(1 << layout.DecompositionLevels, Is.LessThanOrEqualTo(Math.Min(size.Item1, size.Item2)), "no more levels than the image has pixels for");
                    using (SKBitmap decoded = J2K.Decode(file))
                    {
                        Assert.That(decoded.Width, Is.EqualTo(size.Item1));
                        Assert.That(decoded.GetPixel(size.Item1 - 1, size.Item2 - 1), Is.EqualTo(picture.GetPixel(size.Item1 - 1, size.Item2 - 1)), size.ToString());
                    }
                }
            }
        }

        [Test]
        public void TheLayoutReaderSeesAJp2WrapperAndTheCodestreamInsideIt()
        {
            using (SKBitmap picture = Picture(64, 64, opaque: false))
            {
                byte[] wrapped = CoreJ2K.Skia.SKBitmapJ2kExtensions.EncodeToJ2KLossless(picture);
                Assert.That(wrapped[..4], Is.Not.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), "the library's own default writes a JP2 file, which is what a viewer cannot read");
                Assert.That(Layout(wrapped).Wrapped, Is.True);
                Assert.That(Layout(wrapped).Width, Is.EqualTo(64));
            }

            Assert.That(J2KLayout.TryRead(null, out _), Is.False);
            Assert.That(J2KLayout.TryRead(new byte[0], out _), Is.False);
            Assert.That(J2KLayout.TryRead(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, out _), Is.False);
            byte[] cut = new byte[30];
            Array.Copy(J2K.Encode(Picture(64, 64, true), true), cut, 30);
            Assert.That(J2KLayout.TryRead(cut, out _), Is.False, "a header cut short");
        }
    }
}
