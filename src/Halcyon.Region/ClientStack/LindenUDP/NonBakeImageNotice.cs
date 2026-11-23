// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Threading;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// What a circuit does when a viewer asks for a texture over UDP that is not a bake (<c>RequestImage</c>, docs/legacy-viewer-paths.md item 1): the region answers
    /// <c>ImageNotInDatabase</c> at once, and this writes one Debug line for the circuit, the first time, naming the agent and never the texture. Nothing is logged or counted per request:
    /// a viewer whose HTTP textures are switched off asks for every texture in a scene.
    /// </summary>
    public sealed class NonBakeImageNotice
    {
        private readonly Func<string> m_who;
        private readonly Action<string> m_debug;
        private int m_noted;

        /// <param name="who">The agent's name and ID, as it is written in the line (read when a line is written: the name is not known when the circuit is made).</param>
        /// <param name="debug">Writes a Debug line.</param>
        public NonBakeImageNotice(Func<string> who, Action<string> debug)
        {
            m_who = who;
            m_debug = debug;
        }

        /// <summary>A request for a texture that is not a bake was refused.</summary>
        public void Refused()
        {
            if (Interlocked.Exchange(ref m_noted, 1) == 0)
                m_debug(m_who() + " asked for a texture over UDP that is not a baked texture; the region answers only bakes over UDP, every other texture comes from the viewer asset capability (docs/legacy-viewer-paths.md)");
        }
    }
}
