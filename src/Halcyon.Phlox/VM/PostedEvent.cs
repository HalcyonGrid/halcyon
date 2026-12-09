using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Halcyon.Phlox.Types;

namespace Halcyon.Phlox.VM
{
    /// <summary>
    /// What a queued <c>game_control</c> event keeps of the viewer's mode (ADR scripting/0009 point 11): the mode, the mode's own buttons and its axes as the viewer sent them (S16, up to sixteen), for the three
    /// mode functions to read while the event runs. It is written as an optional field of the queued event, so a script's saved state keeps it and a region of the previous minor release skips it.
    /// </summary>
    public class GameControlSnapshot
    {
        public const int MaxModeAxes = 16;

        /// <summary>0 to 255: the viewer's mode as sent (0 avatar, 1 mouselook, 2 flycam, 3 captive, 4 cursor, 5 none).</summary>
        public int Mode;

        public uint ModeButtons;

        public short[] ModeAxes;
    }

    public class PostedEvent
    {
        public const int NO_TRANSITION = -1;

        public SupportedEventList.Events EventType;
        public object[] Args;
        public DetectVariables[] DetectVars;
        public int TransitionToState = NO_TRANSITION;

        /// <summary>The mode snapshot of a <c>game_control</c> event; null for every other event, and for one that was written by a region that does not know it.</summary>
        public GameControlSnapshot GameControl;

        public void Normalize()
        {
            if (Args != null)
            {
                for (int i = 0; i < Args.Length; i++)
                {
                    object obj = Args[i];

                    object[] objarr = obj as object[];
                    if (objarr != null)
                    {
                        Args[i] = new LSLList(objarr);
                    }
                }
            }
        }
    }
}
