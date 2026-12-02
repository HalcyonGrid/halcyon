using System;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// The one line format of a <see cref="ViewerUpdateRecord"/>, shared by the signature (<c>"k":"vrec","t":...</c>) and the driver log (<c>"k":"vrec","tus":...</c>, the wall clock the reducer turns into <c>t</c> and drops). Every field is a
    /// number or a boolean: there is no string in it. The writer refuses a record that is not in the closed shape (the error names the record's place, never a value) and the reader refuses a line that is not.
    /// </summary>
    internal static class ViewerUpdateJson
    {
        /// <summary>The largest magnitude a relative position, velocity or correction may have in a line: a viewer that sent more is not talking about a place a region holds.</summary>
        public const double MaxMagnitude = 1_000_000;

        private static readonly string[] LineKeys = { "k", "t", "tus", "rseq", "pid", "kind", "stale", "org", "snap", "dil", "vel", "acc", "rot", "pos", "pred", "corr" };

        public static void Write(StringBuilder b, ViewerUpdateRecord r, int index)
        {
            if (r.RegionSeq < 0 || r.RegionSeq > ViewerUpdateRecord.MaxRegionSeq)
                throw Fail(index);
            b.Append(",\"rseq\":").Append(r.RegionSeq.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"pid\":").Append(r.PacketId.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"kind\":\"").Append(r.Full ? "full" : "terse").Append('"');
            b.Append(",\"stale\":").Append(r.Stale ? "true" : "false");
            if (r.StartsOrigin)
                b.Append(",\"org\":true");
            if (r.Snap)
                b.Append(",\"snap\":true");
            b.Append(",\"dil\":").Append(Double(r.TimeDilation, index));
            if (r.Stale && (r.Position != null || r.Velocity != null || r.Acceleration != null || r.Rotation != null || r.Predicted != null))
                throw Fail(index);
            if (r.Velocity != null)
                b.Append(",\"vel\":").Append(Floats(r.Velocity, 3, index));
            if (r.Acceleration != null)
                b.Append(",\"acc\":").Append(Floats(r.Acceleration, 3, index));
            if (r.Rotation != null)
                b.Append(",\"rot\":").Append(Floats(r.Rotation, 4, index));
            bool numbers = r.Position != null;
            if ((r.StartsOrigin || r.Snap) && (numbers || r.Predicted != null || r.Correction != null))
                throw Fail(index);
            if (numbers)
            {
                if (r.Predicted == null || r.Correction == null)
                    throw Fail(index);
                b.Append(",\"pos\":").Append(Floats(r.Position, 3, index));
                b.Append(",\"pred\":").Append(Floats(r.Predicted, 3, index));
                b.Append(",\"corr\":").Append(Double(r.Correction.Value, index));
            }
            else if (r.Predicted != null || r.Correction != null)
            {
                throw Fail(index);
            }
        }

        private static InvalidOperationException Fail(int index)
        {
            return new InvalidOperationException("The viewer update record " + index.ToString(CultureInfo.InvariantCulture) + " is not in the closed shape (its numbers are not shown).");
        }

        private static string Double(double v, int index)
        {
            if (!double.IsFinite(v) || Math.Abs(v) > MaxMagnitude)
                throw Fail(index);
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string Floats(float[] values, int count, int index)
        {
            if (values.Length != count)
                throw Fail(index);
            StringBuilder b = new StringBuilder("[");
            for (int i = 0; i < values.Length; i++)
            {
                if (!float.IsFinite(values[i]) || Math.Abs(values[i]) > MaxMagnitude)
                    throw Fail(index);
                if (i > 0)
                    b.Append(',');
                b.Append(values[i].ToString("R", CultureInfo.InvariantCulture));
            }

            return b.Append(']').ToString();
        }

        /// <summary>Reads the fields of a record line; throws <see cref="FormatException"/> for anything outside the closed shape, so the whole line is refused.</summary>
        public static ViewerUpdateRecord Read(JsonElement e)
        {
            // Closed in the strict sense: a key that is not one of the record's (or its line's envelope: the kind, the time) refuses the line, so that nothing in an unknown key is ever carried along.
            foreach (JsonProperty p in e.EnumerateObject())
            {
                if (Array.IndexOf(LineKeys, p.Name) < 0)
                    throw new FormatException();
            }

            ViewerUpdateRecord r = new ViewerUpdateRecord
            {
                RegionSeq = (int)Bounded(e, "rseq", 0, ViewerUpdateRecord.MaxRegionSeq),
                PacketId = Bounded(e, "pid", -(1L << 40), 1L << 40),
                Full = Kind(e),
                Stale = Flag(e, "stale"),
                StartsOrigin = Flag(e, "org"),
                Snap = Flag(e, "snap"),
                TimeDilation = Number(e, "dil", required: true) ?? 0,
                Velocity = Vector(e, "vel", 3),
                Acceleration = Vector(e, "acc", 3),
                Rotation = Vector(e, "rot", 4),
                Position = Vector(e, "pos", 3),
                Predicted = Vector(e, "pred", 3),
                Correction = Number(e, "corr", required: false),
            };
            bool numbers = r.Position != null;
            if (numbers != (r.Predicted != null) || numbers != r.Correction.HasValue)
                throw new FormatException();
            if (numbers && (r.Stale || r.StartsOrigin || r.Snap))
                throw new FormatException();
            if (r.Stale && (r.Velocity != null || r.Acceleration != null || r.Rotation != null))
                throw new FormatException();
            return r;
        }

        private static long Bounded(JsonElement e, string name, long min, long max)
        {
            if (!e.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long l) || l < min || l > max)
                throw new FormatException();
            return l;
        }

        private static bool Kind(JsonElement e)
        {
            if (!e.TryGetProperty("kind", out JsonElement v) || v.ValueKind != JsonValueKind.String)
                throw new FormatException();
            return v.GetString() switch
            {
                "full" => true,
                "terse" => false,
                _ => throw new FormatException(),
            };
        }

        private static bool Flag(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out JsonElement v))
                return false;
            if (v.ValueKind != JsonValueKind.True && v.ValueKind != JsonValueKind.False)
                throw new FormatException();
            return v.ValueKind == JsonValueKind.True;
        }

        private static double? Number(JsonElement e, string name, bool required)
        {
            if (!e.TryGetProperty(name, out JsonElement v))
            {
                if (required)
                    throw new FormatException();
                return null;
            }

            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || !double.IsFinite(d) || Math.Abs(d) > MaxMagnitude)
                throw new FormatException();
            return d;
        }

        private static float[] Vector(JsonElement e, string name, int count)
        {
            if (!e.TryGetProperty(name, out JsonElement v))
                return null;
            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count)
                throw new FormatException();
            float[] values = new float[count];
            int i = 0;
            foreach (JsonElement x in v.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Number || !x.TryGetSingle(out float f) || !float.IsFinite(f) || Math.Abs(f) > MaxMagnitude)
                    throw new FormatException();
                values[i++] = f;
            }

            return values;
        }
    }
}
