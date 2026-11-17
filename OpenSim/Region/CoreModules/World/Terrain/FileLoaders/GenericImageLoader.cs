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
using System.IO;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Interfaces;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.World.Terrain.FileLoaders
{
    /// <summary>
    /// A virtual class designed to have methods overloaded,
    /// this class provides an interface for a generic image
    /// saving and loading mechanism, but does not specify the
    /// format. It should not be insubstantiated directly.
    /// Images are read and written with SkiaSharp, which can decode PNG, JPEG,
    /// BMP and GIF and can encode PNG and JPEG (and WEBP).
    /// </summary>
    public class GenericImageLoader : ITerrainLoader
    {
        #region ITerrainLoader Members

        public string FileExtension
        {
            get { return ".gsd"; }
        }

        /// <summary>
        /// Loads a file from a specified filename on the disk,
        /// parses the image using the SkiaSharp decoders
        /// then returns a terrain channel. Values are
        /// returned based on HSL brightness between 0m and 128m
        /// </summary>
        /// <param name="filename">The target image to load</param>
        /// <returns>A terrain channel generated from the image.</returns>
        public virtual ITerrainChannel LoadFile(string filename)
        {
            if (!File.Exists(filename))
                throw new FileNotFoundException("Terrain image not found", filename);

            using (SKBitmap bitmap = SKBitmap.Decode(filename))
            {
                if (bitmap == null)
                    throw new ArgumentException("Unable to decode image file " + filename);
                return LoadBitmap(bitmap);
            }
        }

        public ITerrainChannel LoadFile(string filename, int x, int y, int fileWidth, int fileHeight, int w, int h)
        {
            throw new NotImplementedException();
        }

        public virtual ITerrainChannel LoadStream(Stream stream)
        {
            using (SKBitmap bitmap = SKBitmap.Decode(stream))
            {
                if (bitmap == null)
                    throw new ArgumentException("Unable to decode image stream");
                return LoadBitmap(bitmap);
            }
        }

        protected virtual ITerrainChannel LoadBitmap(SKBitmap bitmap)
        {
            ITerrainChannel retval = new TerrainChannel(bitmap.Width, bitmap.Height);

            int x;
            for (x = 0; x < bitmap.Width; x++)
            {
                int y;
                for (y = 0; y < bitmap.Height; y++)
                {
                    SKColor c = bitmap.GetPixel(x, bitmap.Height - y - 1);

                    // HSL lightness, which is what System.Drawing.Color.GetBrightness() returned
                    float max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                    float min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                    retval[x, y] = ((max + min) / 2f / 255f) * 128;
                }
            }

            return retval;
        }

        /// <summary>
        /// Exports a file to a image on the disk using a SkiaSharp encoder.
        /// </summary>
        /// <param name="filename">The target filename</param>
        /// <param name="map">The terrain channel being saved</param>
        public virtual void SaveFile(string filename, ITerrainChannel map)
        {
            using (FileStream stream = File.Create(filename))
            {
                SaveStream(stream, map);
            }
        }

        /// <summary>
        /// Exports a stream using a SkiaSharp encoder.
        /// </summary>
        /// <param name="stream">The target stream</param>
        /// <param name="map">The terrain channel being saved</param>
        public virtual void SaveStream(Stream stream, ITerrainChannel map)
        {
            using (SKBitmap colours = CreateGrayscaleBitmapFromMap(map))
            using (SKData data = colours.Encode(SKEncodedImageFormat.Png, 100))
            {
                if (data == null)
                    throw new IOException("Unable to encode the terrain image as PNG");
                data.SaveTo(stream);
            }
        }

        #endregion

        public override string ToString()
        {
            return "SKIA";
        }

        /// <summary>
        /// Protected method, generates a grayscale bitmap
        /// image from a specified terrain channel.
        /// </summary>
        /// <param name="map">The terrain channel to export to bitmap</param>
        /// <returns>An SKBitmap containing a grayscale image</returns>
        protected static SKBitmap CreateGrayscaleBitmapFromMap(ITerrainChannel map)
        {
            SKBitmap bmp = new SKBitmap(new SKImageInfo(map.Width, map.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));

            const int pallete = 256;

            SKColor[] pixels = new SKColor[map.Width * map.Height];
            for (int y = 0; y < map.Height; y++)
            {
                for (int x = 0; x < map.Width; x++)
                {
                    // 512 is the largest possible height before colours clamp
                    int colorindex = (int) (Math.Max(Math.Min(1.0, map[x, y] / 128.0), 0.0) * (pallete - 1));

                    // Handle error conditions
                    SKColor colour = (colorindex > pallete - 1 || colorindex < 0)
                        ? SKColors.Red
                        : new SKColor((byte) colorindex, (byte) colorindex, (byte) colorindex);
                    pixels[(map.Height - y - 1) * map.Width + x] = colour;
                }
            }
            bmp.Pixels = pixels;
            return bmp;
        }

        /// <summary>
        /// Protected method, generates a coloured bitmap
        /// image from a specified terrain channel.
        /// </summary>
        /// <param name="map">The terrain channel to export to bitmap</param>
        /// <returns>An SKBitmap containing a coloured image</returns>
        protected static SKBitmap CreateBitmapFromMap(ITerrainChannel map)
        {
            using (SKBitmap gradientmapLd = SKBitmap.Decode("defaultstripe.png"))
            {
                if (gradientmapLd == null)
                    throw new FileNotFoundException("Unable to load the terrain colour gradient defaultstripe.png");

                int pallete = gradientmapLd.Height;

                SKBitmap bmp = new SKBitmap(new SKImageInfo(map.Width, map.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
                SKColor[] colours = new SKColor[pallete];

                for (int i = 0; i < pallete; i++)
                {
                    colours[i] = gradientmapLd.GetPixel(0, i);
                }

                SKColor[] pixels = new SKColor[map.Width * map.Height];
                for (int y = 0; y < map.Height; y++)
                {
                    for (int x = 0; x < map.Width; x++)
                    {
                        // 512 is the largest possible height before colours clamp
                        int colorindex = (int) (Math.Max(Math.Min(1.0, map[x, y] / 512.0), 0.0) * (pallete - 1));

                        // Handle error conditions
                        SKColor colour = (colorindex > pallete - 1 || colorindex < 0) ? SKColors.Red : colours[colorindex];
                        pixels[(map.Height - y - 1) * map.Width + x] = colour;
                    }
                }
                bmp.Pixels = pixels;
                return bmp;
            }
        }
    }
}
