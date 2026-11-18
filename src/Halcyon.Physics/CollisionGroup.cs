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

namespace Halcyon.Physics
{
    /// <summary>
    /// Flags that represent collision groups and the types that they collide with
    /// </summary>
    [Flags]
    internal enum CollisionGroupFlag
    {
        None =              0,
        Normal =            (1 << 0),
        PhysicalPhantom =   (1 << 1),
        Ground =            (1 << 2),
        Character =         (1 << 3),
        Trigger =           (1 << 4)
    }

    /// <summary>
    /// Which contact notifications a part asks for. These were PhysX pair flags in filter word 0;
    /// the values are PhysX's so that the meaning of the old code is unchanged.
    /// </summary>
    [Flags]
    internal enum ContactNotify : uint
    {
        None =          0,
        TouchFound =    (1 << 2),
        TouchPersists = (1 << 3),
        TouchLost =     (1 << 4),
        ContactPoints = (1 << 8),
    }

    /// <summary>
    /// A special instruction for every contact a part makes. This was filter word 1.
    /// </summary>
    internal enum ShapeCommand : uint
    {
        None = 0,

        /// <summary>
        /// Contacts with anything except the ground are thrown away (used while a prim is
        /// unstable, so that it settles on the ground rather than exploding a pile).
        /// </summary>
        KillNonGroundContacts = 1,

        /// <summary>The prim is not given continuous collision detection.</summary>
        DisableCCD = 2,
    }

    /// <summary>
    /// What happens to a contact between two parts.
    /// </summary>
    internal enum ContactDecision
    {
        /// <summary>The engine resolves the contact: the parts push each other apart.</summary>
        Resolve,

        /// <summary>
        /// The contact is reported (if either part asks) but not resolved: the parts pass through
        /// each other. PhysX cleared eRESOLVE_CONTACTS; Jolt's equivalent is to mark the contact
        /// as a sensor contact in the contact callback.
        /// </summary>
        DoNotResolve,

        /// <summary>The contact is discarded altogether and nothing is reported.</summary>
        Kill,
    }

    /// <summary>
    /// The collision filter of one part: what PhysX kept as the four words of a shape's filter
    /// data. Each part of a linkset has its own.
    /// </summary>
    internal struct CollisionFilter
    {
        public ContactNotify Notify;
        public ShapeCommand Command;
        public CollisionGroupFlag Group;
        public CollisionGroupFlag CollidesWith;

        public CollisionFilter(ContactNotify notify, ShapeCommand command, CollisionGroupFlag group)
        {
            Notify = notify;
            Command = command;
            Group = group;
            CollidesWith = CollisionGroup.CollidesWith[group];
        }

        public CollisionFilter WithGroup(CollisionGroupFlag group)
        {
            return new CollisionFilter(Notify, Command, group);
        }

        public CollisionFilter WithCommand(ShapeCommand command)
        {
            return new CollisionFilter(Notify, command, Group);
        }

        public CollisionFilter WithNotify(ContactNotify notify)
        {
            return new CollisionFilter(notify, Command, Group);
        }
    }

    internal static class CollisionGroup
    {
        static public readonly Dictionary<CollisionGroupFlag, CollisionGroupFlag> CollidesWith
            = new Dictionary<CollisionGroupFlag, CollisionGroupFlag>
        {
            {CollisionGroupFlag.None, CollisionGroupFlag.None},
            {CollisionGroupFlag.Normal, CollisionGroupFlag.Normal | CollisionGroupFlag.Ground | CollisionGroupFlag.Character},
            {CollisionGroupFlag.PhysicalPhantom, CollisionGroupFlag.Ground},
            {CollisionGroupFlag.Character, CollisionGroupFlag.Normal | CollisionGroupFlag.Ground | CollisionGroupFlag.Character },
            {CollisionGroupFlag.Ground, CollisionGroupFlag.Normal | CollisionGroupFlag.Character | CollisionGroupFlag.PhysicalPhantom },
            {CollisionGroupFlag.Trigger, CollisionGroupFlag.None}
        };

        /// <summary>
        /// The rules of the native filter shader the plugin ran under PhysX
        /// (<c>StandardFilterShader</c> in PhysX.Net's <c>SceneDesc.cpp</c>), in managed code.
        /// </summary>
        /// <remarks>
        /// A part with <see cref="ShapeCommand.KillNonGroundContacts"/> keeps only its contacts
        /// with the ground. Otherwise two parts collide only if each one's group is in the other's
        /// mask; if they do not agree, the contact still exists (and is reported if asked for) but
        /// is not resolved.
        /// </remarks>
        public static ContactDecision Decide(in CollisionFilter a, in CollisionFilter b)
        {
            if (a.Command == ShapeCommand.KillNonGroundContacts || b.Command == ShapeCommand.KillNonGroundContacts)
            {
                if (a.Group != CollisionGroupFlag.Ground && b.Group != CollisionGroupFlag.Ground)
                    return ContactDecision.Kill;
            }
            else if ((a.Group & b.CollidesWith) == 0 || (b.Group & a.CollidesWith) == 0)
            {
                return ContactDecision.DoNotResolve;
            }

            return ContactDecision.Resolve;
        }

        /// <summary>
        /// The notifications a contact between two parts produces: what either part asked for.
        /// </summary>
        public static ContactNotify NotifyFor(in CollisionFilter a, in CollisionFilter b)
        {
            return a.Notify | b.Notify;
        }

        /// <summary>
        /// Whether a pair that collides gets continuous collision detection, under the old
        /// CCD filter shader's rule: unless either part has turned it off.
        /// </summary>
        public static bool WantsCCD(in CollisionFilter a, in CollisionFilter b)
        {
            return a.Command != ShapeCommand.DisableCCD && b.Command != ShapeCommand.DisableCCD;
        }
    }
}
