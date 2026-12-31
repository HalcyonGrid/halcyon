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

using System.Xml.Serialization;
using LibreMetaverse;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Framework
{
    public class KeyframeAnimation
    {
        public enum Modes
        {
            Forward = 0,
            Loop = 1,
            PingPong = 2,
            Reverse = 3,
        }

        public enum Commands
        {
            Play = 0,
            Stop = 1,
            Pause = 2,
        }

        public enum Data
        {
            Rotation = 1,
            Translation = 2,
            Both = 3
        }

        public KeyframeAnimation()
        {
            CurrentAnimationPosition = 0;
            PingPongForwardMotion = true;
            CurrentMode = Modes.Forward;
            TimeLastTick = 0;
            TimeElapsed = 0;
            TimeList = new TimeSpan[0];
            InitialPosition = Vector3.Zero;
            PositionList = new Vector3[0];
            InitialRotation = Quaternion.Identity;
            RotationList = new Quaternion[0];
        }

        /// <summary>
        /// The keyframe a motion starts from: the first, and for a reverse motion the last. A stopped motion is back at it.
        /// </summary>
        public int StartPosition
        {
            get
            {
                int count = TimeList == null ? 0 : TimeList.Length;
                return CurrentMode == Modes.Reverse && count > 0 ? count - 1 : 0;
            }
        }

        /// <summary>
        /// A motion that runs once, forward or in reverse, and ends. A loop and a ping-pong never do.
        /// </summary>
        public bool IsOneShot
        {
            get { return CurrentMode == Modes.Forward || CurrentMode == Modes.Reverse; }
        }

        /// <summary>
        /// Leaves the motion as <c>KFM_CMD_STOP</c> does: stopped and back at its first keyframe, with no time run on it. A one-shot motion that has run
        /// to its last keyframe is left this way, so a stored one is not started by a load; <c>KFM_CMD_PLAY</c> plays it again from the prim's place.
        /// </summary>
        public void Stop()
        {
            CurrentCommand = Commands.Stop;
            CurrentAnimationPosition = StartPosition;
            TimeElapsed = 0;
            TimeLastTick = 0;
        }

        /// <summary>
        /// Brings <see cref="CurrentAnimationPosition"/> inside the keyframes. A motion that ran once is left past its last keyframe (before its first, in
        /// reverse) by the region that stored it, and so is stopped where the prim stands. A loop or a ping-pong that was stored with a position outside the
        /// keyframes is put on the nearest one and runs on. Returns whether anything was changed.
        /// </summary>
        public bool RepairPosition()
        {
            if (TimeList == null)
                TimeList = new TimeSpan[0];
            int count = TimeList.Length;
            if (count == 0)
            {
                CurrentAnimationPosition = 0;
                return false;
            }
            if (CurrentAnimationPosition >= 0 && CurrentAnimationPosition < count)
                return false;

            if (IsOneShot)
                Stop();
            else
                CurrentAnimationPosition = CurrentAnimationPosition < 0 ? 0 : count - 1;
            return true;
        }

        /// <summary>
        /// The translation of a keyframe: none when the motion has no position list or the list has no entry for it.
        /// </summary>
        public Vector3 PositionAt(int keyframe)
        {
            return PositionList != null && keyframe >= 0 && keyframe < PositionList.Length ? PositionList[keyframe] : Vector3.Zero;
        }

        /// <summary>
        /// The rotation of a keyframe: none when the motion has no rotation list or the list has no entry for it.
        /// </summary>
        public Quaternion RotationAt(int keyframe)
        {
            return RotationList != null && keyframe >= 0 && keyframe < RotationList.Length ? RotationList[keyframe] : Quaternion.Identity;
        }

        public int CurrentAnimationPosition { get; set; }
        public bool PingPongForwardMotion { get; set; }
        public Modes CurrentMode { get; set; }
        public Commands CurrentCommand { get; set; }
        public int TimeLastTick { get; set; }
        public int TimeElapsed { get; set; }
        public TimeSpan[] TimeList { get; set; }

        [XmlIgnore]
        public Vector3 InitialPosition { get; set; }

        [XmlElement("InitialPosition")]
        public XmlVector3 XmlInitialPosition
        {
            get { return InitialPosition; }
            set { InitialPosition = value; }
        }

        [XmlIgnore]
        public Vector3[] PositionList { get; set; }

        [XmlArray("PositionList"), XmlArrayItem("Vector3")]
        public XmlVector3[] XmlPositionList
        {
            get { return XmlVector3.FromArray(PositionList); }
            set { PositionList = XmlVector3.ToArray(value); }
        }

        [XmlIgnore]
        public Quaternion InitialRotation { get; set; }

        [XmlElement("InitialRotation")]
        public XmlQuaternion XmlInitialRotation
        {
            get { return InitialRotation; }
            set { InitialRotation = value; }
        }

        [XmlIgnore]
        public Quaternion[] RotationList { get; set; }

        [XmlArray("RotationList"), XmlArrayItem("Quaternion")]
        public XmlQuaternion[] XmlRotationList
        {
            get { return XmlQuaternion.FromArray(RotationList); }
            set { RotationList = XmlQuaternion.ToArray(value); }
        }
    }
}
