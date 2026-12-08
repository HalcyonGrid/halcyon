// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// One animation override of an avatar (llSetAnimationOverride): the state it replaces the animation of, the animation, the name the script gave it (what llGetAnimationOverride answers) and the object that set it.
    /// </summary>
    public class AnimationOverrideEntry
    {
        /// <summary>The state, in Second Life's spelling ("Walking", "Sitting on Ground").</summary>
        public string State;

        /// <summary>The animation asset the viewers are told to play for the state.</summary>
        public UUID AnimID;

        /// <summary>The name the script gave: an item of its prim, or a built-in animation.</summary>
        public string Name;

        /// <summary>The object whose script set the override: the object id the viewers are sent with the animation.</summary>
        public UUID ObjectID;
    }
}
