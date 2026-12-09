// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Framework
{
    /// <summary>A viewer's game-controller state reached the region (handoff brief 123 item B8, ADR scripting/0009 points 2 and 3). The client stack raises it for a message whose agent and session are the client's own.</summary>
    public delegate void GameControlData(IClientAPI sender, GameControlState state);

    /// <summary>
    /// The whole state a viewer's <c>GameControlData</c> message carries (ADR scripting/0009, What the viewer sends): the six canonical axes, one 32-bit button mask, the viewer's action mode, the mode's
    /// semantic axes and buttons, and the <see cref="Packet"/> number the region uses to drop a late arrival. Immutable: a state is kept and posted by reference.
    /// </summary>
    public sealed class GameControlState
    {
        /// <summary>The canonical axes the region keeps: the left stick, the right stick and the two triggers.</summary>
        public const int AxisCount = 6;

        /// <summary>The most modal axes the region keeps; a viewer sends 5 to 7 (a cursor 6), and a count the region does not know is kept as sent up to this.</summary>
        public const int MaxModeAxes = 16;

        /// <summary>The viewer's sequence number (0 to 255, wrapping), "used to ignore late arrivals".</summary>
        public byte Packet { get; }

        /// <summary>The viewer's mode: 0 avatar, 1 mouselook, 2 flycam, 3 captive, 4 cursor, 5 none; any other byte is kept as sent.</summary>
        public byte ActionMode { get; }

        /// <summary>The six canonical axes as sent (S16), the ones the viewer left out as zero. Never null, always <see cref="AxisCount"/> long.</summary>
        public short[] Axes { get; }

        /// <summary>The canonical buttons, all 32 bits as sent (the bits above 20 have no LSL name and are kept).</summary>
        public uint Buttons { get; }

        /// <summary>The mode's semantic axes as sent, up to <see cref="MaxModeAxes"/>, not padded: the mode functions give the mode's own count.</summary>
        public short[] ModeAxes { get; }

        /// <summary>The mode's semantic buttons, all 32 bits.</summary>
        public uint ModeButtons { get; }

        public GameControlState(byte packet, byte actionMode, short[] axes, uint buttons, short[] modeAxes, uint modeButtons)
        {
            Packet = packet;
            ActionMode = actionMode;
            Axes = new short[AxisCount];
            if (axes != null)
                Array.Copy(axes, Axes, Math.Min(axes.Length, AxisCount));
            Buttons = buttons;
            int count = modeAxes == null ? 0 : Math.Min(modeAxes.Length, MaxModeAxes);
            ModeAxes = new short[count];
            if (count > 0)
                Array.Copy(modeAxes, ModeAxes, count);
            ModeButtons = modeButtons;
        }

        /// <summary>An axis value as a float in [-1, 1]: <c>v / 32767</c>, so that -32768 is -1 and not slightly less.</summary>
        public static float AxisValue(short value)
        {
            float v = value / 32767f;
            return v < -1f ? -1f : v > 1f ? 1f : v;
        }

        /// <summary>
        /// Whether <paramref name="other"/> says the same about every input: the axes, the buttons, the mode and the mode's axes and buttons (ADR scripting/0009 question 2). The <see cref="Packet"/> number is
        /// not an input, and trailing zeros the viewer leaves out are not a difference.
        /// </summary>
        public bool SameInputAs(GameControlState other)
        {
            if (other == null)
                return false;
            return ActionMode == other.ActionMode && Buttons == other.Buttons && ModeButtons == other.ModeButtons && SameValues(Axes, other.Axes) && SameValues(ModeAxes, other.ModeAxes);
        }

        private static bool SameValues(short[] a, short[] b)
        {
            int n = Math.Max(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                short x = i < a.Length ? a[i] : (short)0;
                short y = i < b.Length ? b[i] : (short)0;
                if (x != y)
                    return false;
            }
            return true;
        }
    }
}
