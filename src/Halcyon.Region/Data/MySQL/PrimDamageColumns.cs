// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The <c>prims.Damage</c>, <c>prims.DamageType</c> and <c>prims.Health</c> columns (handoff brief 123 item B6 stage 1, region upgrade 8, ADR scripting/0010 point 4): the rules that map a prim's
    /// damage, damage type and health to them, kept apart from the SQL so that they are tested without MySQL. They are nullable and a value of 0 is written as NULL, so a prim that was never given any is
    /// NULL on every column (as a region of 10.0.x leaves them). Each prim has its own, on its own row. A NULL, an absent value, one of another type or one that is not a finite number is 0.
    /// </summary>
    internal static class PrimDamageColumns
    {
        public const string DamageName = "Damage";
        public const string DamageTypeName = "DamageType";
        public const string HealthName = "Health";

        /// <summary>The value for the prim's <c>Damage</c> column: null while the prim does no damage.</summary>
        public static object DamageValueFor(SceneObjectPart prim)
        {
            return prim.Damage == 0f ? null : (object)(double)prim.Damage;
        }

        /// <summary>The value for the prim's <c>DamageType</c> column: null while the type is 0.</summary>
        public static object DamageTypeValueFor(SceneObjectPart prim)
        {
            return prim.DamageType == 0 ? null : (object)prim.DamageType;
        }

        /// <summary>The value for the prim's <c>Health</c> column: null while the health is 0.</summary>
        public static object HealthValueFor(SceneObjectPart prim)
        {
            return prim.Health == 0f ? null : (object)(double)prim.Health;
        }

        /// <summary>Installs what the prim's row held. The part's setters cut the amount to -100 to 100 and take 0 for a number that is not finite.</summary>
        public static void Restore(SceneObjectPart prim, object damage, object damageType, object health)
        {
            prim.Damage = AsFloat(damage);
            prim.DamageType = AsInt(damageType);
            prim.Health = AsFloat(health);
        }

        private static float AsFloat(object value)
        {
            try
            {
                return value == null || value is DBNull ? 0f : Convert.ToSingle(value);
            }
            catch (Exception e) when (e is InvalidCastException || e is FormatException || e is OverflowException)
            {
                return 0f;
            }
        }

        private static int AsInt(object value)
        {
            try
            {
                return value == null || value is DBNull ? 0 : Convert.ToInt32(value);
            }
            catch (Exception e) when (e is InvalidCastException || e is FormatException || e is OverflowException)
            {
                return 0;
            }
        }
    }
}
