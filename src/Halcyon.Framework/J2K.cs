/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using CoreJ2K.Skia;
using SkiaSharp;

namespace Halcyon.Framework
{
    /// <summary>
    /// Byte range of one quality layer inside a JPEG 2000 codestream.
    /// </summary>
    public struct J2KLayerInfo
    {
        public int Start;
        public int End;
    }

    /// <summary>
    /// The one place the simulator touches a JPEG 2000 codec (CoreJ2K, decoding to and
    /// encoding from SkiaSharp bitmaps).
    /// </summary>
    public static class J2K
    {
        /// <summary>
        /// Decodes a JPEG 2000 codestream. Throws on malformed data.
        /// </summary>
        public static SKBitmap Decode(byte[] j2kData)
        {
            using (SKBitmap decoded = SKBitmapJ2kExtensions.FromJ2KBytes(j2kData))
            {
                // CoreJ2K hands back a bitmap whose pixels can be overwritten by the next
                // decode, so take a private copy for the caller.
                return CopyPixels(decoded);
            }
        }

        /// <summary>
        /// A new bitmap of the source's own <see cref="SKImageInfo"/> (colour type and alpha type unchanged) holding a copy of its pixel bytes, or null for a null source. It is not
        /// <see cref="SKBitmap.Copy()"/>: for an Unpremul bitmap that sets the colour of every pixel with alpha 0 to black (<c>28 d7 00 00</c> becomes <c>00 00 00 00</c>, on SkiaSharp 3 and 4 alike), and a
        /// sculpt map reads the colour of a transparent pixel as a vertex. The rows are copied one by one, each bitmap by its own <see cref="SKBitmap.RowBytes"/>.
        /// </summary>
        internal static SKBitmap CopyPixels(SKBitmap source)
        {
            if (source == null)
                return null;

            SKBitmap copy = new SKBitmap(source.Info);
            try
            {
                ReadOnlySpan<byte> from = source.GetPixelSpan();
                Span<byte> to = copy.GetPixelSpan();
                int rowLength = Math.Min(source.Info.Width * source.Info.BytesPerPixel, Math.Min(source.RowBytes, copy.RowBytes));
                for (int y = 0; y < source.Height && y * source.RowBytes + rowLength <= from.Length && y * copy.RowBytes + rowLength <= to.Length; y++)
                    from.Slice(y * source.RowBytes, rowLength).CopyTo(to.Slice(y * copy.RowBytes, rowLength));
                return copy;
            }
            catch
            {
                copy.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Decodes a JPEG 2000 codestream, returning false instead of throwing.
        /// </summary>
        public static bool TryDecode(byte[] j2kData, out SKBitmap bitmap)
        {
            bitmap = null;
            if (j2kData == null || j2kData.Length == 0)
                return false;

            try
            {
                bitmap = Decode(j2kData);
                return bitmap != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Decodes a codestream at a reduced resolution, as a viewer does for a texture it draws small or far away (its discard level is the decoder's reduce factor: the picture halved that many times,
        /// rounded up), and says what size came out. False for anything that does not decode at that level.
        /// </summary>
        public static bool TryDecodeReduced(byte[] j2kData, int reduce, out int width, out int height)
        {
            width = height = 0;
            if (j2kData == null || j2kData.Length == 0 || reduce < 0 || !J2KLayout.TryRead(j2kData, out J2KLayout layout) || reduce > layout.DecompositionLevels)
                return false;

            try
            {
                // CoreJ2K numbers resolution levels from the smallest picture (0) up to the whole one (the number of decomposition levels), where a viewer's reduce factor counts down from the whole one.
                CoreJ2K.J2kDecodeResult result = CoreJ2K.J2kImage.DecodeBytes(j2kData, new CoreJ2K.Configuration.J2KDecoderConfiguration().WithResolutionLevel(layout.DecompositionLevels - reduce));
                using (CoreJ2K.Util.InterleavedImage image = result.Image)
                {
                    if (image == null)
                        return false;
                    width = image.Width;
                    height = image.Height;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Decodes a codestream that came from someone who is not trusted, only to learn that it decodes and how big it is: the decoder refuses (<c>false</c>) what would be more than
        /// <paramref name="maxPixels"/> pixels or <paramref name="maxMemoryBytes"/> of working memory or more than <paramref name="maxTileComponents"/> tile-components before it allocates for them,
        /// uses one thread, and stops with an <see cref="OperationCanceledException"/> soon after <paramref name="cancel"/> is cancelled (CoreJ2K observes the token while it decodes). False for anything
        /// that does not decode.
        /// </summary>
        public static bool TryDecodeUntrusted(byte[] j2kData, long maxPixels, long maxMemoryBytes, long maxTileComponents, System.Threading.CancellationToken cancel, out int width, out int height)
        {
            width = height = 0;
            if (j2kData == null || j2kData.Length == 0)
                return false;

            try
            {
                CoreJ2K.Configuration.J2KDecoderConfiguration config = new CoreJ2K.Configuration.J2KDecoderConfiguration()
                    .WithLimits(CoreJ2K.DecoderLimits.Strict.WithMaxPixels(maxPixels).WithMaxMemoryBytes(maxMemoryBytes).WithMaxTileComponents(maxTileComponents))
                    .WithMaxDegreeOfParallelism(1)
                    .WithCancellationToken(cancel);
                CoreJ2K.J2kDecodeResult result = CoreJ2K.J2kImage.DecodeBytes(j2kData, config);
                using (CoreJ2K.Util.InterleavedImage image = result.Image)
                {
                    if (image == null)
                        return false;
                    width = image.Width;
                    height = image.Height;
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The rate, in bits per pixel over all components, that <see cref="Encode(SKBitmap, bool)"/> uses when it is not asked for lossless.</summary>
        public const double DefaultLossyBitsPerPixel = 4.0;

        /// <summary>The decomposition levels, quality layers and code block side of every texture Halcyon writes (docs/aperture/api.md, "The JPEG 2000 layout a viewer reads").</summary>
        public const int ViewerLevels = 5, ViewerLayers = 5, ViewerBlockSide = 64;

        /// <summary>
        /// Encodes a bitmap as a JPEG 2000 texture asset in the layout a viewer reads: <b>a bare codestream</b>, never a JP2 file (a viewer's OpenJPEG wrapper opens the decoder as a raw codestream decoder, so a
        /// wrapped file does not decode and the texture shows as the viewer's grey placeholder), progression LRCP, 5 decomposition levels (fewer for an image too small for them), 64 by 64 code blocks, 5 quality layers,
        /// one tile, the red, green and blue colour-transformed and the alpha, if the bitmap is not opaque, the fourth component. Lossless is the reversible 5/3 filter; otherwise the irreversible 9/7 at
        /// <see cref="DefaultLossyBitsPerPixel"/>. The same bitmap gives the same bytes every time.
        /// </summary>
        public static byte[] Encode(SKBitmap bitmap, bool lossless)
        {
            return lossless ? EncodeLayout(bitmap, 0) : EncodeLayout(bitmap, DefaultLossyBitsPerPixel);
        }

        /// <summary>
        /// Encodes as <see cref="Encode(SKBitmap, bool)"/> does, lossy (the irreversible 9/7), with the whole file limited to <paramref name="bitsPerPixel"/> bits for each pixel (all components together:
        /// 4 is about one bit short of a 24 bit picture kept near-lossless for smooth content).
        /// </summary>
        public static byte[] EncodeLossy(SKBitmap bitmap, double bitsPerPixel)
        {
            if (!(bitsPerPixel > 0))
                throw new ArgumentOutOfRangeException(nameof(bitsPerPixel), "a lossy rate is above zero; lossless is Encode(bitmap, true)");
            return EncodeLayout(bitmap, bitsPerPixel, 0);
        }

        public static byte[] EncodeLossy(SKBitmap bitmap, double bitsPerPixel, float step)
        {
            return EncodeLayout(bitmap, bitsPerPixel, step);
        }

        private static byte[] EncodeLayout(SKBitmap bitmap, double bitsPerPixel, float step = 0)
        {
            if (bitmap == null)
                throw new ArgumentNullException(nameof(bitmap));

            bool lossless = bitsPerPixel <= 0;

            // A level halves the image, so an image of 16 pixels has four at most; the viewer's own encoder does the same for a small image.
            int smallest = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height));
            int levels = Math.Max(1, Math.Min(ViewerLevels, (int)Math.Floor(Math.Log2(smallest))));

            // The rate of each layer, cumulative, in bits per pixel: the whole rate, and fractions of it down to a sixteenth, so that a fetch of the first part of the file is the picture at low quality.
            // Lossless has no rate: its layers are fixed rates, and a last layer takes the rest.
            float[] layers;
            if (lossless)
            {
                layers = new[] { 0.5f, 1f, 2f, 3f };   // the encoder adds the layer that holds everything else: five in all for a picture that needs more than three bits a pixel
            }
            else
            {
                layers = new float[ViewerLayers];
                for (int i = 0; i < ViewerLayers; i++)
                    layers[i] = (float)(bitsPerPixel / (1 << (ViewerLayers - 1 - i)));
            }

            CoreJ2K.Configuration.J2KEncoderConfiguration config = new CoreJ2K.Configuration.J2KEncoderConfiguration()
                .WithFileFormat(false)
                .WithProgression(p => p.WithOrder(CoreJ2K.Configuration.ProgressionOrder.LRCP).WithQualityLayers(layers))
                .WithWavelet(w => (lossless ? w.UseReversible53() : w.UseIrreversible97()).WithDecompositionLevels(levels))
                .WithCodeBlocks(c => c.SetSize(ViewerBlockSide, ViewerBlockSide));
            if (lossless)
                config = config.WithLossless();
            else
                config = config.WithBitrate((float)bitsPerPixel);
            if (step > 0 && !lossless)
                config = config.WithQuantization(q => q.WithBaseStepSize(step));

            return bitmap.EncodeToJ2K(config);
        }

        /// <summary>
        /// Estimates quality layer boundaries from the codestream length alone.
        /// </summary>
        /// <remarks>
        /// CoreJ2K does not expose where each quality layer ends, so the texture sender
        /// maps discard levels to byte ranges with this approximation, which assumes the
        /// five-layer layout Second Life viewers upload. A viewer that receives too few
        /// bytes for a discard level simply asks for more.
        /// </remarks>
        public static J2KLayerInfo[] CreateDefaultLayers(int j2kLength)
        {
            J2KLayerInfo[] layers = new J2KLayerInfo[5];

            for (int i = 0; i < layers.Length; i++)
                layers[i] = new J2KLayerInfo();

            // These default layer sizes are based on a small sampling of real-world texture data
            // with extra padding thrown in for good measure. This is a worst case fallback plan
            // and may not gracefully handle all real world data
            layers[0].Start = 0;
            layers[1].Start = (int)((float)j2kLength * 0.02f);
            layers[2].Start = (int)((float)j2kLength * 0.05f);
            layers[3].Start = (int)((float)j2kLength * 0.20f);
            layers[4].Start = (int)((float)j2kLength * 0.50f);

            layers[0].End = layers[1].Start - 1;
            layers[1].End = layers[2].Start - 1;
            layers[2].End = layers[3].Start - 1;
            layers[3].End = layers[4].Start - 1;
            layers[4].End = j2kLength;

            return layers;
        }
    }
}
