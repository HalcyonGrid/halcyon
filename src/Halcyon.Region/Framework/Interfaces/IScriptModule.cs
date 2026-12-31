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
using LibreMetaverse;
using System.Collections.Generic;

namespace Halcyon.Region.Framework.Interfaces
{
    public enum StopScriptReason { None, Crossing, Derez };

    public interface IScriptModule: INonSharedRegionModule
    {
        string ScriptEngineName { get; }

        /// <summary>True when the engine has ended on an error of its own: this engine runs no script again (a region that is brought online again, or a restarted process, has a new one).</summary>
        bool HasFailed => false;

        string GetAssemblyName(UUID itemID);
        string GetXMLState(UUID itemID, StopScriptReason stopScriptReason);
        ScriptRuntimeInformation GetScriptInformation(UUID itemId);

        /// <summary>
        /// Whether each script is running (enabled, and not disabled by the parcel or a crossing), asked of the engine in one request.
        /// A script the engine does not have loaded (not yet, or no longer) is not running. Null when the engine cannot answer
        /// in a short time.
        /// </summary>
        IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds);

        /// <summary>
        /// Whether each script's Running box is on, which is not whether it runs now: a parcel that has scripts off, or a crossing in progress, stops it for a while and
        /// leaves the box as it was. A copy of an object starts its scripts with the boxes the original has (issue #69). A script the engine does not have loaded is
        /// absent from the answer. Null when the engine cannot answer in a short time.
        /// </summary>
        IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds);

        bool PostScriptEvent(UUID itemID, string name, Object[] args);

        /// <summary>
        /// An event that reached a script in the region its object left, forwarded here: <paramref name="serializedEvent"/> is the engine's own serialization of the posted event (the
        /// region left's engine wrote it). The engine checks it and posts it to the script, or defers it until the script is loaded. False when it is not an event this engine takes.
        /// </summary>
        bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent);
        bool PostObjectEvent(uint localId, string name, Object[] args);

        /// <summary>
        /// Posts a <c>game_control</c> event to one script (ADR scripting/0009): the engine builds the event from <paramref name="post"/>, keeps the mode's snapshot with it and holds at most one pending event for
        /// each avatar and script. The default does nothing: an engine of another kind has no such event. False when the script is not there to take it.
        /// </summary>
        bool PostGameControl(UUID itemID, GameControlPost post) { return false; }

        /// <summary>
        /// Posts an <c>on_damage</c> or <c>final_damage</c> event to every script of a prim (ADR scripting/0010 point 7): the engine builds the event from <paramref name="post"/> and, for each script, calls
        /// <see cref="DamagePost.Ended"/> once when the event finished, was dropped or the script stopped. Returns the number of scripts the event was posted to (the number of reports to wait for); the
        /// default posts to nobody: an engine of another kind has no such event.
        /// </summary>
        int PostDamageEvent(uint localId, DamagePost post) { return 0; }

        void DisableScriptTraces();

        byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason);

        /// <summary>
        /// Starts again the scripts that a state snapshot with <see cref="StopScriptReason.Derez"/> stopped, for an object that was to be taken into an inventory and was put back because its copy could not be
        /// stored. A script that was not stopped that way is left as it is.
        /// </summary>
        void ResumeAfterDerezStop(IEnumerable<UUID> itemIds);
        Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds);
    }
}
