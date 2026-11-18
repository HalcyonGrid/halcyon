/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using log4net;
using System.Reflection;

namespace Halcyon.Physics.Debugging
{
    /// <summary>
    /// The physics console's contact dump: counts, for a quarter of a second, the contacts of
    /// every dynamic object, to find what is slowing the simulation.
    /// </summary>
    /// <remarks>
    /// Keyed by the objects' root prims; the terrain and anything else that is not a prim
    /// appears as "(object)", as under PhysX.
    /// </remarks>
    internal class ContactDebugManager
    {
        public delegate void DataCallback(IEnumerable<KeyValuePair<object, int>> data);

        private const int SAMPLE_TIME_MS = 250;

        private JoltScene _scene;
        private uint _contactDebugStartedAt;
        private bool _setShapeDebugNextFrame;
        private Dictionary<object, int> _contactCounts = new Dictionary<object, int>();

        public event DataCallback OnDataReady;

        public ContactDebugManager(JoltScene scene)
        {
            _scene = scene;
        }

        /// <summary>
        /// Whether contact data is being collected
        /// </summary>
        public bool Collecting
        {
            get { return _contactDebugStartedAt != 0; }
        }

        /// <summary>
        /// Begins collecting contact data for all dynamic prims
        /// </summary>
        public void BeginCollectingContactData()
        {
            _contactDebugStartedAt = (uint)Environment.TickCount;
            if (_contactDebugStartedAt == 0) _contactDebugStartedAt = 1;
            _contactCounts.Clear();

            _setShapeDebugNextFrame = true;
        }

        /// <summary>
        /// Stops collecting contact data for prims
        /// </summary>
        public void CancelContactDataCollection()
        {
            _contactDebugStartedAt = 0;
            _contactCounts.Clear();

            foreach (var dynPrim in _scene.DynamicPrims)
            {
                dynPrim.StopDebuggingCollisionContactsSync();
            }
        }

        /// <summary>
        /// When contact debugging is enabled, prims forward their contacts found and persisting to this
        /// debug manager instance instead of processing them.
        /// </summary>
        /// <param name="actor1">One side: a root prim, or another object for the terrain</param>
        /// <param name="actor2">The other side</param>
        /// <param name="contactCount">The contact points between them</param>
        public void AnalyzeContactChange(object actor1, object actor2, int contactCount)
        {
            if (_contactDebugStartedAt == 0) return;

            int currCount;
            if (_contactCounts.TryGetValue(actor1, out currCount))
            {
                currCount += contactCount;
            }
            else
            {
                currCount = contactCount;
            }

            _contactCounts[actor1] = currCount;

            if (_contactCounts.TryGetValue(actor2, out currCount))
            {
                currCount += contactCount;
            }
            else
            {
                currCount = contactCount;
            }

            _contactCounts[actor2] = currCount;
        }

        /// <summary>
        /// A frame has passed, if enough time has passed, we analyze the contact information and
        /// attempt to disable misbehaving collisions
        /// </summary>
        public void OnFramePassed()
        {
            if (_contactDebugStartedAt == 0) return;

            if (_setShapeDebugNextFrame)
            {
                foreach (var dynPrim in _scene.DynamicPrims)
                {
                    dynPrim.DebugCollisionContactsSync();
                }

                _setShapeDebugNextFrame = false;
                return;
            }


            uint timePassed = (uint)Environment.TickCount - _contactDebugStartedAt;
            if (timePassed > SAMPLE_TIME_MS)
            {
                // The PhysX engine called back once per entry, each time with all of them.
                DataCallback callback = OnDataReady;
                if (callback != null)
                {
                    callback(_contactCounts);
                }

                CancelContactDataCollection();
            }
        }
    }
}
