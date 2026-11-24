using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using LibreMetaverse;

namespace Halcyon.Phlox.Util
{
    internal class Encoding
    {
        private static readonly CultureInfo _cultureInfo = CultureInfo.InvariantCulture;

        public static int GetInt(byte[] memory, int index)
        {
            int b1 = memory[index++] & 0xFF; // mask off sign-extended bits
            int b2 = memory[index++] & 0xFF;
            int b3 = memory[index++] & 0xFF;
            int b4 = memory[index++] & 0xFF;
            int word = b1 << (8 * 3) | b2 << (8 * 2) | b3 << (8 * 1) | b4;
            return word;
        }

        /// <summary>
        /// Write value at index into a byte array highest to lowest byte
        /// </summary>
        /// <param name="bytes"></param>
        /// <param name="index"></param>
        /// <param name="value"></param>
        public static void WriteInt(IList<byte> bytes, int index, int value)
        {
            bytes[index + 0] = (byte)((value >> (8 * 3)) & 0xFF); // get highest byte
            bytes[index + 1] = (byte)((value >> (8 * 2)) & 0xFF);
            bytes[index + 2] = (byte)((value >> (8 * 1)) & 0xFF);
            bytes[index + 3] = (byte)(value & 0xFF);
        }

        public static int CastToInt(string s)
        {
            int value;

            //if string begins with + remove it (fixes mantis 522)
            if (s != String.Empty && s[0] == '+')
            {
                s = s.Remove(0, 1);
            }

            Regex r = new Regex("(^[ ]*0[xX][0-9A-Fa-f][0-9A-Fa-f]*)|(^[ ]*-?[0-9][0-9]*)");
            Match m = r.Match(s);
            string v = m.Groups[0].Value;

            if (v == String.Empty)
            {
                value = 0;
            }
            else
            {
                try
                {
                    if (v.Contains("x") || v.Contains("X"))
                    {
                        value = int.Parse(v.Substring(2), System.Globalization.NumberStyles.HexNumber, _cultureInfo);
                    }
                    else
                    {
                        value = int.Parse(v, System.Globalization.NumberStyles.Integer, _cultureInfo);
                    }
                }
                catch (OverflowException)
                {
                    value = -1;
                }
            }

            return value;
        }

        public static float CastToFloat(string s)
        {
            float value;

            //if string begins with + remove it (fixes mantis 522)
            if (s != String.Empty && s[0] == '+')
            {
                s = s.Remove(0, 1);
            }

            // C99 hexadecimal floats, 0x1.8p3, are read as well, as Second Life reads them (the LSL wiki's Float page; HalcyonGrid/halcyon#64).
            if (TryCastHexFloat(s, out value))
                return value;

            // inf, infinity and nan, as the C99 strtod reads them (and as Second Life casts them: NaN and the infinities, not 0.0).
            Match special = _specialFloat.Match(s);
            if (special.Success)
            {
                if (special.Groups[2].Success)
                    return float.NaN;
                return special.Groups[1].Value == "-" ? float.NegativeInfinity : float.PositiveInfinity;
            }

            Regex r = new Regex("^ *(\\+|-)?([0-9]+\\.?[0-9]*|\\.[0-9]+)([eE](\\+|-)?[0-9]+)?");
            Match m = r.Match(s);
            string v = m.Groups[0].Value;

            v = v.Trim();

            if (v == String.Empty || v == null)
                v = "0.0";
            else
                if (!v.Contains(".") && !v.ToLowerInvariant().Contains("e"))
                    v = v + ".0";
                else
                    if (v.EndsWith(".", StringComparison.Ordinal))
                        v = v + "0";
            try
            {
                value = float.Parse(v, System.Globalization.NumberStyles.Float, _cultureInfo);
            }
            catch (OverflowException)
            {
                value = float.PositiveInfinity;
            }

            return value;
        }

        // An optional sign, then inf or infinity (group 1 is the sign) or nan with an optional "(chars)" (group 2), in any case; text after it is ignored, as strtod ignores it.
        private static readonly Regex _specialFloat = new Regex("^ *(\\+|-)?(?:inf(?:inity)?|(nan(?:\\([0-9A-Za-z_]*\\))?))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex _hexFloat = new Regex("^ *(\\+|-)?0[xX]([0-9A-Fa-f]*)(?:\\.([0-9A-Fa-f]*))?(?:[pP]([+-]?[0-9]+))?");

        /// <summary>
        /// The C99 strtod form of a hexadecimal number at the start of the text: an optional sign, 0x, hex digits with an
        /// optional point, and an optional binary exponent (p, then decimal digits). At least one hex digit is needed; with
        /// none the text is "0" followed by something else, which the decimal reader takes. Rounds to a double, as strtod does,
        /// and then to a float.
        /// </summary>
        private static bool TryCastHexFloat(string s, out float value)
        {
            value = 0.0f;
            Match m = _hexFloat.Match(s);
            if (!m.Success)
                return false;

            string whole = m.Groups[2].Value;
            string fraction = m.Groups[3].Value;
            if (whole.Length == 0 && fraction.Length == 0)
                return false;

            // 15 hex digits (60 bits) fit a ulong with room to spare; any digit beyond that only counts as a sticky low bit.
            ulong mantissa = 0;
            long exponent = 0;
            bool sticky = false;
            foreach (char c in whole)
            {
                int digit = Convert.ToInt32(c.ToString(), 16);
                if (mantissa >> 60 == 0)
                    mantissa = mantissa * 16 + (ulong)digit;
                else
                {
                    exponent += 4;
                    sticky |= digit != 0;
                }
            }
            foreach (char c in fraction)
            {
                int digit = Convert.ToInt32(c.ToString(), 16);
                if (mantissa >> 60 == 0)
                {
                    mantissa = mantissa * 16 + (ulong)digit;
                    exponent -= 4;
                }
                else
                {
                    sticky |= digit != 0;
                }
            }
            if (sticky)
                mantissa |= 1;

            if (m.Groups[4].Success)
            {
                string digits = m.Groups[4].Value.TrimStart('+', '-').TrimStart('0');
                long binary = digits.Length > 6 ? 1000000 : (digits.Length == 0 ? 0 : long.Parse(digits, _cultureInfo));
                exponent += m.Groups[4].Value[0] == '-' ? -binary : binary;
            }

            double result = Math.ScaleB((double)mantissa, (int)Math.Clamp(exponent, -100000, 100000));
            value = (float)result;
            if (m.Groups[1].Value == "-")
                value = -value;
            return true;
        }

        public static string Vector3ToStringWith5FractionalDigits(Vector3 vPrimitive)
        {
            return String.Format(_cultureInfo, "<{0:0.00000}, {1:0.00000}, {2:0.00000}>", vPrimitive.X, vPrimitive.Y, vPrimitive.Z);
        }

        public static string QuaternionToStringWith5FractionalDigits(Quaternion rPrimitive)
        {
            return String.Format(_cultureInfo, "<{0:0.00000}, {1:0.00000}, {2:0.00000}, {3:0.00000}>",
                rPrimitive.X, rPrimitive.Y, rPrimitive.Z, rPrimitive.W);
        }

        public static string Vector3ToStringWith6FractionalDigits(Vector3 vPrimitive)
        {
            return String.Format(_cultureInfo, "<{0:0.000000}, {1:0.000000}, {2:0.000000}>", vPrimitive.X, vPrimitive.Y, vPrimitive.Z);
        }

        public static string QuaternionToStringWith6FractionalDigits(Quaternion rPrimitive)
        {
            return String.Format(_cultureInfo, "<{0:0.000000}, {1:0.000000}, {2:0.000000}, {3:0.000000}>",
                rPrimitive.X, rPrimitive.Y, rPrimitive.Z, rPrimitive.W);
        }

        public static string FloatToStringWith6FractionalDigits(float f)
        {
            return f.ToString("0.000000", _cultureInfo);
        }
    }
}
