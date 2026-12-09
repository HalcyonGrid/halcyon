// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Game-controller input as scripts see it (handoff brief 123 item B8, parity batch S2-4, ADR scripting/0009 points 3, 4 and 11): the three mode functions, which answer from the snapshot that rides with
    /// the <c>game_control</c> event the script is running, and the hook that tells the region's module when a script holds <c>PERMISSION_GAME_CONTROL</c>. A function answers for the avatar of that event
    /// and nothing else: outside the event, in another kind of event, or for another avatar's key, it answers as Second Life does when there is no controller state (minus one, zero, an empty list).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The mode snapshot of the running <c>game_control</c> event if <paramref name="id"/> is that event's avatar; null otherwise.</summary>
        private GameControlSnapshot SnapshotOf(string id)
        {
            PostedEvent running = _thisScript?.ScriptState?.RunningEvent;
            if (running == null || running.EventType != SupportedEventList.Events.GAME_CONTROL || running.GameControl == null || running.Args == null || running.Args.Length < 1)
                return null;
            if (!UUID.TryParse(id, out UUID asked) || asked == UUID.Zero)
                return null;
            return UUID.TryParse(running.Args[0]?.ToString(), out UUID avatar) && avatar == asked ? running.GameControl : null;
        }

        /// <summary>How many values the mode's axes list has: 5 for avatar, mouselook and captive, 7 for flycam and 6 for cursor. A mode the region does not know has as many as the viewer sent.</summary>
        private static int ModeAxisCount(int mode, int sent)
        {
            switch (mode)
            {
                case 0:
                case 1:
                case 3:
                    return 5;
                case 2:
                    return 7;
                case 4:
                    return 6;
                default:
                    return Math.Min(sent, GameControlSnapshot.MaxModeAxes);
            }
        }

        /// <summary>The viewer's mode for the avatar of the running <c>game_control</c> event (a <c>GAME_CONTROL_MODE_*</c> value), or -1 when there is none to give.</summary>
        public int llGetGameControlMode(string id)
        {
            GameControlSnapshot snapshot = SnapshotOf(id);
            return snapshot == null ? -1 : snapshot.Mode;
        }

        /// <summary>
        /// The mode's own axes as floats, as many as the mode has (<c>GAME_CONTROL_AXIS_STRAFE</c> and the like index them; a cursor's are indexes 0 to 5). Values the viewer left out are zero. They are in [-1, 1],
        /// except a cursor's two pixel positions (indexes 2 and 3), which are the viewer's pixels unchanged. An empty list when there is none to give.
        /// </summary>
        public LSL_List llGetGameControlModeAxes(string id)
        {
            GameControlSnapshot snapshot = SnapshotOf(id);
            if (snapshot == null)
                return new LSL_List(new object[0]);

            short[] sent = snapshot.ModeAxes ?? new short[0];
            int count = ModeAxisCount(snapshot.Mode, sent.Length);
            object[] values = new object[count];
            for (int i = 0; i < count; i++)
            {
                short v = i < sent.Length ? sent[i] : (short)0;
                bool pixel = snapshot.Mode == 4 && (i == 2 || i == 3);
                values[i] = pixel ? (float)v : Halcyon.Framework.GameControlState.AxisValue(v);
            }
            return new LSL_List(values);
        }

        /// <summary>The mode's own buttons as an LSL integer (bit 31 is the sign), 0 when there is none to give.</summary>
        public int llGetGameControlModeButtons(string id)
        {
            GameControlSnapshot snapshot = SnapshotOf(id);
            return snapshot == null ? 0 : unchecked((int)snapshot.ModeButtons);
        }

        /// <summary>
        /// Tells the region's game-controller module that this script is back and may hold <c>PERMISSION_GAME_CONTROL</c> from an avatar (its item kept the grant through a restart or a crossing). The module
        /// reads the item's own record and registers it; whether the script gets events is still decided by the item each time an event is sent.
        /// </summary>
        public void NoteGameControlHeldAtLoad()
        {
            World.RequestModuleInterface<IGameControlModule>()?.NoteScriptLoaded(m_host.UUID, m_itemID);
        }

        /// <summary>A grant that includes <c>PERMISSION_GAME_CONTROL</c> is noted for the module; every other change of the permissions is not its business (it checks the item when it sends).</summary>
        private void NoteGameControlGrant(TaskInventoryItem item, UUID granter, int mask)
        {
            if (item != null && granter != UUID.Zero && (mask & ScriptBaseClass.PERMISSION_GAME_CONTROL) != 0)
                World.RequestModuleInterface<IGameControlModule>()?.NoteGrant(granter, m_host.UUID, item.ItemID);
        }
    }
}
