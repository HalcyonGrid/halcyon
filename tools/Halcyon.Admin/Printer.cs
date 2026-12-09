using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Halcyon.Admin
{
    /// <summary>
    /// What halcyon-admin prints. JSON output is the server's answer re-written by a JSON writer (so a string cannot carry a control character to a terminal); table output is
    /// the fields the command's <see cref="ViewSpec"/> names, with everything cleaned by <see cref="Text.Clean"/>. A table shows every outcome field the server gave
    /// (<c>changed</c>, <c>revoked</c>, <c>revocation</c>, <c>note</c>) as it gave it. Nothing here ever prints a request, a header or the token in use.
    /// </summary>
    internal static class Printer
    {
        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions { WriteIndented = true };

        public static void Json(TextWriter output, JsonNode answer)
        {
            output.WriteLine(answer == null ? "null" : answer.ToJsonString(Indented));
        }

        /// <summary>
        /// A copy of a JSON value with every string (and every property name) cleaned by <see cref="Text.Clean"/>: format, bidirectional and control characters become <c>?</c>, as in a table.
        /// For the lines of <c>events tail --json</c>, which are not re-written as a whole answer.
        /// </summary>
        public static JsonNode CleanTree(JsonNode node)
        {
            switch (node)
            {
                case JsonObject obj:
                    JsonObject clean = new JsonObject();
                    foreach (KeyValuePair<string, JsonNode> member in obj)
                        clean[Text.Clean(member.Key, 200)] = CleanTree(member.Value);
                    return clean;
                case JsonArray array:
                    JsonArray items = new JsonArray();
                    foreach (JsonNode item in array)
                        items.Add(CleanTree(item));
                    return items;
                case JsonValue scalar when scalar.TryGetValue(out string text):
                    return JsonValue.Create(Text.Clean(text));
                default:
                    return node?.DeepClone();
            }
        }

        /// <summary>Writes the answer as a table: a record (name and value) or a list (columns).</summary>
        public static void Table(TextWriter output, ViewSpec view, JsonNode answer)
        {
            JsonNode subject = answer;
            if (view.Path != null)
                subject = (answer as JsonObject)?[view.Path];

            if (view.List == null)
            {
                Record(output, view.Columns, subject as JsonObject, view.Whole);
                return;
            }

            JsonObject root = subject as JsonObject;
            JsonArray rows = root?[view.List] as JsonArray;
            Rows(output, view.Columns, rows);

            foreach (string field in view.Footer)
            {
                if (root != null && root.TryGetPropertyValue(field, out JsonNode value) && value != null)
                    output.WriteLine(field + ": " + Cell(value));
            }

            if (root != null && root.TryGetPropertyValue("next", out JsonNode next) && next != null)
            {
                // A list pages by an offset (a number) or, for the names tools, by a cursor (the id the last page ended at, a string).
                bool cursor = next is JsonValue value && value.TryGetValue(out string _);
                output.WriteLine("More: run the command again with " + (cursor ? "--cursor " : "--offset ") + Cell(next) + ".");
            }
        }

        /// <summary>The most characters of a field a record shows whole (<see cref="ViewSpec.Whole"/>): above any field the server makes (an application's note is 500), so a text that is not what it says still cannot fill a screen.</summary>
        public const int WholeTextLimit = 2000;

        private static void Record(TextWriter output, string[] fields, JsonObject record, string[] whole)
        {
            if (record == null)
                return;

            string[] present = fields.Where(f => record.ContainsKey(f)).ToArray();
            int width = present.Length == 0 ? 0 : present.Max(f => f.Length);
            foreach (string field in present)
                output.WriteLine(field.PadRight(width) + "  " + (whole.Contains(field) ? Cell(record[field], WholeTextLimit) : Cell(record[field])));
        }

        private static void Rows(TextWriter output, string[] columns, JsonArray rows)
        {
            if (rows == null || rows.Count == 0)
            {
                output.WriteLine("(none)");
                return;
            }

            string[] shown = columns.Where(c => rows.Any(r => (r as JsonObject)?.ContainsKey(c) == true)).ToArray();
            List<string[]> cells = rows.Select(r => shown.Select(c => Cell((r as JsonObject)?[c])).ToArray()).ToList();
            int[] widths = shown.Select((c, i) => Math.Max(c.Length, cells.Max(row => row[i].Length))).ToArray();

            output.WriteLine(Line(shown, widths));
            foreach (string[] row in cells)
                output.WriteLine(Line(row, widths));
        }

        private static string Line(string[] values, int[] widths)
        {
            StringBuilder line = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                // The last column is not padded: no trailing white space.
                line.Append(i == values.Length - 1 ? values[i] : values[i].PadRight(widths[i] + 2));
            }
            return line.ToString();
        }

        /// <summary>One value as one line of text: a string as it is, a list joined with commas, an object as compact JSON, nothing as a dash.</summary>
        internal static string Cell(JsonNode value, int maxText = 200)
        {
            switch (value)
            {
                case null:
                    return "-";
                case JsonArray array:
                    return array.Count == 0 ? "-" : string.Join(", ", array.Select(item => Cell(item, maxText)));
                case JsonObject obj:
                    return Text.Clean(obj.ToJsonString(), 200);
                case JsonValue scalar:
                    if (scalar.TryGetValue(out string text))
                        return text.Length == 0 ? "-" : Text.Clean(text, maxText);
                    return Text.Clean(scalar.ToJsonString(), 60);
                default:
                    return "-";
            }
        }
    }
}
