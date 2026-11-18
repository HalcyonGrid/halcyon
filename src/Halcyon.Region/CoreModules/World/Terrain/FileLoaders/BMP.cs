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

namespace Halcyon.Region.CoreModules.World.Terrain.FileLoaders
{
    /// <summary>
    /// A generic windows bitmap loader.
    /// Should be capable of reading 24-bit RGB images using the SkiaSharp decoder.
    /// Writing BMP is not supported because SkiaSharp has no BMP encoder.
    /// </summary>
    internal class BMP : GenericImageLoader
    {
        private const string SaveMessage =
            "Saving terrain as BMP is not supported (SkiaSharp cannot encode BMP); use PNG instead.";

        public override void SaveFile(string filename, ITerrainChannel map)
        {
            throw new NotSupportedException(SaveMessage);
        }

        public override void SaveStream(Stream stream, ITerrainChannel map)
        {
            throw new NotSupportedException(SaveMessage);
        }

        /// <summary>
        /// The human readable version of the file format(s) this loader handles
        /// </summary>
        /// <returns></returns>
        public override string ToString()
        {
            return "BMP";
        }
    }
}
