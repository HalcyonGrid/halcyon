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

using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using System.Threading;

namespace Halcyon.Scripting
{
    internal class LoadUnloadRequest
    {
        public enum LUType
        {
            Load,
            Unload,
            Reload
        }

        internal class UnloadCallbackParams
        {
            public SceneObjectPart Prim;
            public UUID ItemId;
            public ReplaceItemArgs ReplaceArgs;
            public bool AllowedDrop;
            public bool FireEvents;
        }

        public LUType RequestType;
        public UUID OldItemId;
        public uint LocalId;
        public int? StartParam;
        public bool PostOnRez;
        public bool ChangedRegionStart;
        public ScriptStateSource StateSource;
        /// <summary>The state loaded for the request (null for none, or for one the loader decided not to use), once <see cref="StateWasLoaded"/>: the loader reads it once, to find the program it was saved on.</summary>
        public Halcyon.Phlox.VM.RuntimeState LoadedState;
        public bool StateWasLoaded;
        public ICompilationListener Listener;
        public bool StartLocalDisabled;
        public bool StartGlobalDisabled;
        public bool FromCrossing;
        /// <summary>For an unload because the script's object crossed to another region: where it went (<see cref="Halcyon.Region.Framework.ScriptCrossing"/>). Null for any other unload, which cancels what the script has asked for as it always did.</summary>
        public Halcyon.Region.Framework.ScriptCrossing CrossedInto;
        /// <summary>For a script that came with a crossed object or an attachment: how long it had been stopped when it was sent (handoff brief 109). Null for any other start, and for a sender that says nothing.</summary>
        public CrossingStop? ScriptsStopped;
        /// <summary>When the request was made, for the measurement of a crossed script's start (handoff brief 63c-0, docs/crossings.md).</summary>
        public long QueuedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        public EventManager.ScriptPostUnloadDelegate PostUnloadCallback = null; 
        // if non-null, ensure Prim and ItemId are set.
        // if CalbackParams.ReplacementItem is not null, also initialize AllowedDrop and FireEvents.
        public UnloadCallbackParams CallbackParams;

        // more convenient / backwards-compatibility access
        public SceneObjectPart Prim { get { return CallbackParams.Prim; } }
        public UUID ItemId { get { return CallbackParams.ItemId; } }
    }
}
