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

using LibreMetaverse;
using Halcyon.Configuration;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.CoreModules.Agent.TextureSender
{
    /// <summary>
    /// Tells the texture sender where the quality layers of a JPEG 2000 texture begin and end,
    /// so that it can stop sending once a client has enough data for the detail it asked for.
    /// </summary>
    /// <remarks>
    /// There used to be two of these, one over native OpenJPEG and one over CSJ2K, plus a disk
    /// cache of their results. Neither library survives in LibreMetaverse 3, and its replacement
    /// (CoreJ2K) does not report layer boundaries, so the boundaries are estimated from the
    /// length of the data. That is instant, which is why nothing is cached or queued here.
    /// </remarks>
    public class J2KDecoderModule : IRegionModule, IJ2KDecoder
    {
        public string Name { get { return "J2KDecoderModule"; } }
        public bool IsSharedModule { get { return true; } }

        public void Initialize(Scene scene, IConfigSource source)
        {
            scene.RegisterModuleInterface<IJ2KDecoder>(this);
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
        }

        public void BeginDecode(UUID assetID, byte[] j2kData, DecodedCallback callback)
        {
            J2KLayerInfo[] layers;
            Decode(assetID, j2kData, out layers);
            callback(assetID, layers);
        }

        public bool Decode(UUID assetID, byte[] j2kData)
        {
            J2KLayerInfo[] layers;
            return Decode(assetID, j2kData, out layers);
        }

        public bool Decode(UUID assetID, byte[] j2kData, out J2KLayerInfo[] layers)
        {
            if (j2kData == null || j2kData.Length == 0)
            {
                // Tells the sender there is only full quality.
                layers = new J2KLayerInfo[0];
                return false;
            }

            layers = J2K.CreateDefaultLayers(j2kData.Length);
            return true;
        }
    }
}
