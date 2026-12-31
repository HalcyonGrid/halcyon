using System;
using ProtoBuf;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The viewer's game-controller state as the region that holds it forwards it (ADR scripting/0009 point 7.2): field 14 of <see cref="ControlsForwardMessage"/>. It is the whole latest state, <b>raw and
    /// unconverted</b> as the viewer sent it (S16 axes, U32 button masks, the mode as a byte) with the last accepted <c>Packet</c> number, so that the region entered goes on checking late arrivals from it. It is input,
    /// never a position, a velocity or a force. Fields are added at new numbers, never renumbered.
    /// </summary>
    [ProtoContract]
    public class ForwardedGameControl
    {
        /// <summary>The six canonical axes (S16): left stick, right stick and the two triggers.</summary>
        [ProtoMember(1, DataFormat = DataFormat.ZigZag)]
        public short[] Axes;

        /// <summary>The canonical buttons, all 32 bits.</summary>
        [ProtoMember(2)]
        public uint Buttons;

        /// <summary>The viewer's mode; a byte in the viewer's message, a varint here.</summary>
        [ProtoMember(3)]
        public uint ActionMode;

        /// <summary>The mode's semantic axes (S16), up to <see cref="GameControlState.MaxModeAxes"/>.</summary>
        [ProtoMember(4, DataFormat = DataFormat.ZigZag)]
        public short[] ModeAxes;

        [ProtoMember(5)]
        public uint ModeButtons;

        /// <summary>The viewer's last accepted <c>Packet</c> number (0 to 255).</summary>
        [ProtoMember(6)]
        public uint Packet;

        public static ForwardedGameControl From(GameControlState state)
        {
            if (state == null)
                return null;
            return new ForwardedGameControl
            {
                Axes = (short[])state.Axes.Clone(), Buttons = state.Buttons, ActionMode = state.ActionMode, ModeAxes = (short[])state.ModeAxes.Clone(), ModeButtons = state.ModeButtons, Packet = state.Packet,
            };
        }

        /// <summary>The state as the region takes it: a mode or a Packet number above a byte is cut to 255, and more values than the region keeps are ignored, as for a viewer's own message.</summary>
        public GameControlState ToState()
        {
            return new GameControlState((byte)Math.Min(Packet, 255u), (byte)Math.Min(ActionMode, 255u), Axes, Buttons, ModeAxes, ModeButtons);
        }

        static ForwardedGameControl()
        {
            ProtoBuf.Serializer.PrepareSerializer<ForwardedGameControl>();
        }
    }
}
