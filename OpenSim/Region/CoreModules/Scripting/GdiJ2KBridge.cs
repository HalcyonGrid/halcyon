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

using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using OpenSim.Framework;
using SkiaSharp;

namespace OpenSim.Region.CoreModules.Scripting
{
    /// <summary>
    /// TEMPORARY. Lets the three GDI+ based modules (dynamic textures, vector rendering, load
    /// image URL) keep compiling against the SkiaSharp based <see cref="J2K"/> codec until they
    /// are ported to SkiaSharp themselves. System.Drawing only works on Windows, so those
    /// modules do not function on Linux until that port lands; delete this class with it.
    /// </summary>
    internal static class GdiJ2KBridge
    {
        public static byte[] EncodeFromImage(Bitmap bitmap, bool lossless)
        {
            using (MemoryStream png = new MemoryStream())
            {
                bitmap.Save(png, ImageFormat.Png);
                using (SKBitmap sk = SKBitmap.Decode(png.ToArray()))
                    return J2K.Encode(sk, lossless);
            }
        }

        public static bool DecodeToImage(byte[] j2kData, out Image image)
        {
            image = null;

            SKBitmap sk;
            if (!J2K.TryDecode(j2kData, out sk))
                return false;

            using (sk)
            using (SKData png = sk.Encode(SKEncodedImageFormat.Png, 100))
            {
                image = Image.FromStream(new MemoryStream(png.ToArray()));
                return true;
            }
        }
    }
}
