// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// Where an agent was when a session ended: the columns a log-off writes besides <c>agentOnline</c> and <c>logoutTime</c>. A part that is left out is kept as stored: a zero <see cref="Region"/>
    /// (a region that did not say its id) keeps <c>currentRegion</c>, and a null <see cref="Position"/> or <see cref="LookAt"/> keeps that column.
    /// </summary>
    public sealed class AgentLogoffPlace
    {
        /// <summary>The region's id; <see cref="UUID.Zero"/> keeps the stored one.</summary>
        public UUID Region;

        /// <summary>The region's handle, always written.</summary>
        public ulong Handle;

        /// <summary>The final position; null keeps the stored one.</summary>
        public Vector3? Position;

        /// <summary>The final look-at; null keeps the stored one.</summary>
        public Vector3? LookAt;
    }
}
