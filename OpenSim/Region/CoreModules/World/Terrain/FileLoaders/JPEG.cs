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
using Halcyon.Region.Interfaces;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.World.Terrain.FileLoaders
{
    public class JPEG : ITerrainLoader
    {
        #region ITerrainLoader Members

        public string FileExtension
        {
            get { return ".jpg"; }
        }

        public ITerrainChannel LoadFile(string filename)
        {
            throw new NotImplementedException();
        }

        public ITerrainChannel LoadFile(string filename, int x, int y, int fileWidth, int fileHeight, int w, int h)
        {
            throw new NotImplementedException();
        }

        public ITerrainChannel LoadStream(Stream stream)
        {
            throw new NotImplementedException();
        }

        public void SaveFile(string filename, ITerrainChannel map)
        {
            using (FileStream stream = File.Create(filename))
            {
                SaveStream(stream, map);
            }
        }

        /// <summary>
        /// Exports a stream using a SkiaSharp JPEG encoder.
        /// </summary>
        /// <param name="stream">The target stream</param>
        /// <param name="map">The terrain channel being saved</param>
        public void SaveStream(Stream stream, ITerrainChannel map)
        {
            using (SKBitmap colours = CreateBitmapFromMap(map))
            using (SKData data = colours.Encode(SKEncodedImageFormat.Jpeg, 90))
            {
                if (data == null)
                    throw new IOException("Unable to encode the terrain image as JPEG");
                data.SaveTo(stream);
            }
        }

        #endregion

        public override string ToString()
        {
            return "JPEG";
        }

        private static SKBitmap CreateBitmapFromMap(ITerrainChannel map)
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
                        pixels[(map.Height - y - 1) * map.Width + x] = colours[colorindex];
                    }
                }
                bmp.Pixels = pixels;
                return bmp;
            }
        }
    }
}
