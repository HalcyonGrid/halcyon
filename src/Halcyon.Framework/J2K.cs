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
                return decoded?.Copy();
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

        /// <summary>
        /// Encodes a bitmap as a JPEG 2000 codestream suitable for a texture asset.
        /// </summary>
        public static byte[] Encode(SKBitmap bitmap, bool lossless)
        {
            return lossless ? bitmap.EncodeToJ2KLossless() : bitmap.EncodeToJ2KHighQuality();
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
