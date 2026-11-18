using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Halcyon.Configuration
{
    /// <summary>
    /// How a value turns into text and back. Text is what the sections hold; typed TOML literals are written and read
    /// only when they round-trip exactly (ADR 0016 decision 6), so a value such as <c>0123</c>, <c>1.50</c> or <c>yes</c>
    /// is never changed by passing through TOML.
    /// </summary>
    public static class ConfigValues
    {
        /// <summary>The text a native value is stored as. A float always shows a decimal point: <c>1.0</c>, not <c>1</c>.</summary>
        public static string ToText(object value)
        {
            if (value == null)
                return null;

            string text = value as string;
            if (text != null)
                return text;

            if (value is bool)
                return (bool)value ? "true" : "false";
            if (value is double)
                return DoubleText((double)value);
            if (value is float)
                return DoubleText((double)(float)value);
            if (value is DateTime)
                return ((DateTime)value).ToString("o", CultureInfo.InvariantCulture);
            if (value is DateTimeOffset)
                return ((DateTimeOffset)value).ToString("o", CultureInfo.InvariantCulture);
            if (value is IFormattable)
                return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);

            IEnumerable sequence = value as IEnumerable;
            if (sequence != null)
            {
                // An array is its elements joined with commas: the form in which code in the wild splits lists.
                StringBuilder joined = new StringBuilder();
                bool first = true;
                foreach (object element in sequence)
                {
                    if (!first)
                        joined.Append(',');
                    joined.Append(ToText(element));
                    first = false;
                }
                return joined.ToString();
            }

            return value.ToString();
        }

        /// <summary>
        /// The TOML value to write for stored text: a boolean, integer or float when its canonical text is exactly
        /// <paramref name="text"/>, otherwise the string.
        /// </summary>
        public static object ToTomlValue(string text)
        {
            if (text == "true")
                return true;
            if (text == "false")
                return false;

            long integer;
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out integer)
                && integer.ToString(CultureInfo.InvariantCulture) == text)
            {
                return integer;
            }

            if (text.Length > 2 && text.IndexOf('.') > 0)
            {
                double number;
                if (double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)
                    && !double.IsInfinity(number) && !double.IsNaN(number) && DoubleText(number) == text)
                {
                    return number;
                }
            }

            return text;
        }

        internal static string DoubleText(double value)
        {
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOfAny(new[] { '.', 'E', 'e', 'N', 'I' }) < 0)
                text += ".0";
            return text;
        }

        internal static bool IsSecretName(string key)
        {
            if (key == null)
                return false;

            string lower = key.ToLowerInvariant();
            return lower.Contains("password") || lower.Contains("secret") || lower.Contains("token")
                || lower.Contains("key") || lower.Contains("connection_string") || lower.Contains("credential");
        }
    }
}
