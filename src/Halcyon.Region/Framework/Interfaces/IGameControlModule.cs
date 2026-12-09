// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>What <see cref="IGameControlModule.ApplyAsFromViewer"/> did with a state.</summary>
    public enum GameControlOutcome
    {
        /// <summary>Something differed from the last state posted (the first state of an avatar always does): the state was kept and the event posted.</summary>
        Changed,

        /// <summary>Nothing differed (a resend): the state was kept, nothing posted.</summary>
        Unchanged,

        /// <summary>A late arrival by its Packet number: nothing was kept or posted.</summary>
        Late,
    }

    /// <summary>
    /// What one <c>game_control</c> event carries (ADR scripting/0009 points 4 and 11), as the region module builds it and the script engine turns it into the event: the avatar, the canonical button mask as an LSL
    /// integer, the six canonical axes as floats in [-1, 1], and the viewer's mode with the mode's own buttons and axes as sent (the mode functions convert those when a script asks).
    /// </summary>
    public sealed class GameControlPost
    {
        public UUID Avatar;

        /// <summary>The 32-bit button mask as an LSL integer: bit 31 is the sign.</summary>
        public int ButtonLevels;

        /// <summary>Always six values.</summary>
        public float[] Axes;

        public byte Mode;
        public uint ModeButtons;

        /// <summary>The mode's axes as the viewer sent them (S16), up to sixteen.</summary>
        public short[] ModeAxes;
    }

    /// <summary>
    /// The region's game-controller input (ADR scripting/0009 point 8): the module that keeps each avatar's latest state, posts the <c>game_control</c> event, and keeps which scripts hold
    /// <c>PERMISSION_GAME_CONTROL</c> from which avatar. The script engine tells it when a grant that includes the permission is made and when a script that holds one is loaded; the module checks the item's
    /// own record whenever it sends, so a script that lost the permission is never sent an event.
    /// </summary>
    public interface IGameControlModule
    {
        /// <summary>A script (<paramref name="item"/> of the object part <paramref name="part"/>) was granted <c>PERMISSION_GAME_CONTROL</c> by <paramref name="avatar"/>.</summary>
        void NoteGrant(UUID avatar, UUID part, UUID item);

        /// <summary>
        /// A script was loaded: if its item holds the permission from an avatar, it is registered as a grant would have. When this region holds the avatar's authority and a state for it, the script is given one
        /// <c>game_control</c> with that state (ADR scripting/0009 point 7.8).
        /// </summary>
        void NoteScriptLoaded(UUID part, UUID item);

        /// <summary>
        /// Takes <paramref name="state"/> as the viewer's own message for <paramref name="agent"/> (ADR scripting/0009 points 3, 5 and 7.4): drops a late arrival by its Packet number, keeps the state and posts the event to
        /// the region's scripts when it differs from the last one posted. The one place a state is taken, whether the viewer sent it here or a region forwarded it.
        /// </summary>
        GameControlOutcome ApplyAsFromViewer(UUID agent, GameControlState state);

        /// <summary>
        /// Keeps <paramref name="state"/> as the avatar's latest without posting it (ADR scripting/0009 points 7.1 and 7.5): the region does not hold the avatar's authority (the avatar is in transit, or this region
        /// forwards what the viewer sends). False for a late arrival, which is not kept.
        /// </summary>
        bool Keep(UUID agent, GameControlState state);

        /// <summary>The latest state kept for the avatar, or null when there is none.</summary>
        GameControlState LatestOf(UUID agent);

        /// <summary>The avatar is a root of this region again (it arrived, or its crossing was taken back): a state kept meanwhile that differs from the last one posted is posted now.</summary>
        void ResumeAfterTransit(UUID agent);

        /// <summary>Forgets the avatar's state, as when the region left's forwarding window ends or none was opened (ADR scripting/0009 point 7.8). The scripts that hold the permission are not forgotten.</summary>
        void DropState(UUID agent);
    }
}
