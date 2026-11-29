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


using System.IO;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    public interface ITerrainModule
    {
        void LoadFromFile(string filename);
        void SaveToFile(string filename);

        /// <summary>
        /// Loads one section of a larger terrain file. False when this region is not inside the tile the file covers (nothing was loaded).
        /// </summary>
        bool LoadFromFile(string filename, int fileWidth, int fileHeight, int fileStartX, int fileStartY);

        /// <summary>
        /// Saves the heightmap through a temporary file that is renamed when it is complete: a failed save leaves nothing under the name. With <paramref name="overwrite"/> false an existing file is never
        /// replaced (<see cref="IOException"/>). An extension with no format, or a format that cannot save, is a <c>TerrainException</c>.
        /// </summary>
        void SaveToFile(string filename, bool overwrite);

        /// <summary>The lowest and the highest height of the heightmap now.</summary>
        (double Min, double Max) HeightRange();

        /// <summary>Sets every height to a value.</summary>
        void Fill(double value);

        /// <summary>Raises every height by an amount in meters.</summary>
        void Elevate(double amount);

        /// <summary>Lowers every height by an amount in meters.</summary>
        void Lower(double amount);

        /// <summary>Multiplies every height by a factor.</summary>
        void Multiply(double factor);

        /// <summary>Mirrors the heightmap about the X or Y axis; false (and nothing changed) for any other direction.</summary>
        bool Flip(string direction);

        /// <summary>Rescales the heights to fit between two values. A flat heightmap is a <c>TerrainException</c>.</summary>
        void Rescale(double min, double max);

        /// <summary>Saves the current terrain as the revert map.</summary>
        void Bake();

        /// <summary>Loads the revert map into the heightmap.</summary>
        void Revert();
        
        /// <summary>
        /// A scripted terrain change (llModifyLand). <paramref name="size"/> is the brush's size class (0 small, 1 medium, 2 large: what a viewer's brush sends as its size) and
        /// <paramref name="radius"/> the brush's radius in metres.
        /// </summary>
        void ModifyTerrain(UUID user, Vector3 pos, byte size, byte action, UUID agentId, float radius);
        bool SetTerrain(UUID user, int x1, int y1, int x2, int y2, float height);   // returns false for invalid args

        /// <summary>
        /// Taint the terrain. This will lead to sending the terrain data to the clients again.
        /// Use this if you change terrain data outside of the terrain module (e.g. in osTerrainSetHeight)
        /// </summary>
        void TaintTerrain();
        
        /// <summary>
        /// Load a terrain from a stream.
        /// </summary>
        /// <param name="filename">
        /// Only required here to identify the image type.  Not otherwise used in the loading itself.
        /// </param>
        /// <param name="stream"></param>
        void LoadFromStream(string filename, Stream stream);

        /// <summary>
        /// Save a terrain to a stream.
        /// </summary>
        /// <param name="filename">
        /// Only required here to identify the image type.  Not otherwise used in the saving itself.
        /// </param>
        /// <param name="stream"></param>
        void SaveToStream(string filename, Stream stream);

    }
}
