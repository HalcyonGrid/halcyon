// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The options list of <c>llRezObjectWithParams</c> (handoff brief 105 batch S1-4), read once and whole before anything is rezzed, so that a list that is wrong rezzes nothing and uses up no
    /// no-copy item. SECURITY: the list is a script's. An identifier this build does not know, a missing or mistyped
    /// argument, a number that is not finite and a list longer than <see cref="MaxEntries"/> refuse the whole list with one fixed phrase that quotes nothing the script passed; an unknown flag bit is
    /// ignored; the start string is cut at 1024 bytes. A later entry for an identifier replaces an earlier one.
    /// </summary>
    internal sealed class RezParamSet
    {
        // The identifiers are Second Life's (the wiki's table).
        private const int RezParam = 0, RezFlags = 1, RezPos = 2, RezRot = 3, RezVel = 4, RezAccel = 5, RezOmega = 7, RezDamage = 8, RezSound = 9, RezSoundCollide = 10, RezLockAxes = 11, RezDamageType = 12, RezParamString = 13;

        /// <summary>The longest list read (entries, identifiers and arguments together): the largest legal list is under 60, and a longer one is a mistake or an attack.</summary>
        public const int MaxEntries = 512;

        /// <summary>The eight flags of REZ_FLAGS (the REZ_FLAG_* constants): every other bit is ignored.</summary>
        public const int KnownFlags = 0xFF;

        public int StartParam;
        public int Flags;

        public bool HasPos; public Vector3 Pos; public bool PosRelative; public bool PosAtRoot;
        public bool HasRot; public Quaternion Rot; public bool RotRelative;
        public bool HasVel; public Vector3 Vel; public bool VelLocal; public bool VelInherit;
        public bool HasAccel; public Vector3 Accel; public bool AccelLocal;
        public bool HasOmega; public Vector3 OmegaAxis; public bool OmegaLocal; public float OmegaSpin; public float OmegaGain;
        public bool HasSound; public string Sound; public float SoundVolume; public bool SoundLoop;
        public bool HasCollideSound; public string CollideSound; public float CollideVolume;
        public bool HasLockAxes; public Vector3 LockAxes;
        public bool HasDamage; public float Damage;           // the limit of -100 to 100 is applied by the prims that take it, not by the list
        public bool HasDamageType; public int DamageType;
        public string StartString;

        /// <summary>The text shouted on the debug channel when a list is refused: fixed, so that nothing a script passed is echoed.</summary>
        public const string RefusedText = "llRezObjectWithParams: the options list is not valid (an unknown parameter, a missing or wrong argument, or a number that is not finite); nothing was rezzed";

        public static bool TryParse(LSLList options, out RezParamSet set, out string problem)
        {
            set = null;
            problem = RefusedText;
            if (options == null)
            {
                set = new RezParamSet();
                problem = null;
                return true;
            }

            if (options.Length > MaxEntries)
                return false;

            RezParamSet result = new RezParamSet();
            int i = 0;
            while (i < options.Length)
            {
                if (options.GetItemType(i) != VarType.Integer)
                    return false;
                int id = (int)options.Data[i++];
                int remaining = options.Length - i;

                switch (id)
                {
                    case RezParam:
                        if (!Int(options, ref i, out result.StartParam)) return false;
                        break;
                    case RezFlags:
                        if (!Int(options, ref i, out int flags)) return false;
                        result.Flags = flags & KnownFlags;
                        break;
                    case RezPos:
                        if (!Vec(options, ref i, out result.Pos) || !Bool(options, ref i, out result.PosRelative) || !Bool(options, ref i, out result.PosAtRoot)) return false;
                        result.HasPos = true;
                        break;
                    case RezRot:
                        if (!Rotation(options, ref i, out result.Rot) || !Bool(options, ref i, out result.RotRelative)) return false;
                        result.HasRot = true;
                        break;
                    case RezVel:
                        if (!Vec(options, ref i, out result.Vel) || !Bool(options, ref i, out result.VelLocal) || !Bool(options, ref i, out result.VelInherit)) return false;
                        result.HasVel = true;
                        break;
                    case RezAccel:
                        if (!Vec(options, ref i, out result.Accel) || !Bool(options, ref i, out result.AccelLocal)) return false;
                        result.HasAccel = true;
                        break;
                    case RezOmega:
                        if (!Vec(options, ref i, out result.OmegaAxis) || !Bool(options, ref i, out result.OmegaLocal) || !Num(options, ref i, out result.OmegaSpin) || !Num(options, ref i, out result.OmegaGain)) return false;
                        result.HasOmega = true;
                        break;
                    case RezDamage:
                        if (!Num(options, ref i, out result.Damage)) return false;
                        result.HasDamage = true;
                        break;
                    case RezDamageType:
                        if (!Int(options, ref i, out result.DamageType)) return false;
                        result.HasDamageType = true;
                        break;
                    case RezSound:
                        if (!Text(options, ref i, out result.Sound) || !Num(options, ref i, out result.SoundVolume) || !Bool(options, ref i, out result.SoundLoop)) return false;
                        result.HasSound = true;
                        break;
                    case RezSoundCollide:
                        if (!Text(options, ref i, out result.CollideSound) || !Num(options, ref i, out result.CollideVolume)) return false;
                        result.HasCollideSound = true;
                        break;
                    case RezLockAxes:
                        if (!Vec(options, ref i, out result.LockAxes)) return false;
                        result.HasLockAxes = true;
                        break;
                    case RezParamString:
                        if (!Text(options, ref i, out string start)) return false;
                        result.StartString = TextLimits.TruncateUtf8(start, SceneObjectGroupLimit);
                        break;
                    default:
                        return false;
                }
            }

            set = result;
            problem = null;
            return true;
        }

        private const int SceneObjectGroupLimit = Halcyon.Region.Framework.Scenes.SceneObjectGroup.MaxStartStringBytes;

        private static bool Int(LSLList list, ref int i, out int value)
        {
            value = 0;
            if (i >= list.Length || list.GetItemType(i) != VarType.Integer)
                return false;
            value = (int)list.Data[i++];
            return true;
        }

        private static bool Bool(LSLList list, ref int i, out bool value)
        {
            value = false;
            if (!Int(list, ref i, out int number))
                return false;
            value = number != 0;
            return true;
        }

        private static bool Num(LSLList list, ref int i, out float value)
        {
            value = 0f;
            if (i >= list.Length)
                return false;
            VarType type = list.GetItemType(i);
            if (type == VarType.Integer)
                value = (int)list.Data[i++];
            else if (type == VarType.Float)
                value = (float)list.Data[i++];
            else
                return false;
            return float.IsFinite(value);
        }

        private static bool Text(LSLList list, ref int i, out string value)
        {
            value = null;
            if (i >= list.Length)
                return false;
            VarType type = list.GetItemType(i);
            if (type != VarType.String && type != VarType.Key)
                return false;
            value = (string)list.Data[i++];
            return true;
        }

        private static bool Vec(LSLList list, ref int i, out Vector3 value)
        {
            value = Vector3.Zero;
            if (i >= list.Length || list.GetItemType(i) != VarType.Vector)
                return false;
            value = (Vector3)list.Data[i++];
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }

        private static bool Rotation(LSLList list, ref int i, out Quaternion value)
        {
            value = Quaternion.Identity;
            if (i >= list.Length || list.GetItemType(i) != VarType.Rotation)
                return false;
            Quaternion q = (Quaternion)list.Data[i++];
            if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
                return false;
            float length = (float)Math.Sqrt((double)q.X * q.X + (double)q.Y * q.Y + (double)q.Z * q.Z + (double)q.W * q.W);
            value = length > 1e-12f ? new Quaternion(q.X / length, q.Y / length, q.Z / length, q.W / length) : Quaternion.Identity;
            return true;
        }
    }
}
