using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>One check made ready for a bundle: its description, the script (the built harness, or the probe) and the notecards in the order they are put.</summary>
    internal sealed class PreparedCheck
    {
        public LslCheckSpec Spec { get; init; }

        public string ScriptName { get; init; }

        public string ScriptText { get; init; }

        public IReadOnlyList<BundleNotecard> Notecards { get; init; }
    }

    /// <summary>
    /// Writes the bundle the driver reads (<see cref="CheckBundle"/>): **exactly the closed shape its reader takes**, and nothing else, so that a bundle that is wrong is wrong here, before anything is sent, and never in the viewer. What is written is read back
    /// by the driver's own reader before it is kept (an error here is a bug of the writer, said as a fixed sentence).
    /// </summary>
    internal static class LslBundleWriter
    {
        public static string RunId(DateTime utcNow, byte[] random)
        {
            StringBuilder hex = new StringBuilder();
            foreach (byte b in random.Take(4))
                hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + hex;
        }

        /// <summary>The bundle's JSON bytes for the checks, or null with a fixed sentence (too large for the driver's reader, or not in the form it reads).</summary>
        public static byte[] Build(string run, string grid, DateTime createdUtc, IReadOnlyList<PreparedCheck> checks, out string problem)
        {
            problem = null;
            using MemoryStream stream = new MemoryStream();
            using (Utf8JsonWriter w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
            {
                w.WriteStartObject();
                w.WriteNumber("schema", CheckBundle.Schema);
                w.WriteString("run", run);
                w.WriteString("grid", grid);
                w.WriteString("created_utc", createdUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                w.WriteStartArray("checks");
                foreach (PreparedCheck p in checks)
                    WriteCheck(w, p);
                w.WriteEndArray();
                w.WriteEndObject();
            }

            byte[] bytes = stream.ToArray();
            if (bytes.Length > CheckBundle.MaxBytes)
            {
                problem = "The bundle would be larger than the driver reads (4 MiB): choose fewer checks.";
                return null;
            }

            try
            {
                CheckBundle.Parse(bytes, run);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // The reader's refusal is a private exception that names a slot; the slot is the name of a key, never a value.
                problem = "The bundle made is not in the form the driver reads (a bug of the orchestrator, or a description outside what the driver accepts).";
                return null;
            }

            return bytes;
        }

        private static void WriteCheck(Utf8JsonWriter w, PreparedCheck p)
        {
            LslCheckSpec s = p.Spec;
            w.WriteStartObject();
            w.WriteString("id", s.Id);
            w.WriteString("title", s.Title);
            w.WriteStartObject("object");
            w.WriteString("kind", s.ObjectKind);
            if (s.ObjectKind == "box")
            {
                w.WriteStartArray("size");
                foreach (double d in s.Size)
                    w.WriteNumberValue(d);
                w.WriteEndArray();
            }
            else if (s.Item != null)
            {
                w.WriteString("item", s.Item);
            }

            w.WriteString("label", s.Label);
            w.WriteEndObject();
            w.WriteStartArray("notecards");
            foreach (BundleNotecard n in p.Notecards)
            {
                w.WriteStartObject();
                w.WriteString("name", n.Name);
                w.WriteString("description", n.Description);
                w.WriteString("text", n.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            if (p.ScriptText != null)
            {
                w.WriteStartObject("script");
                w.WriteString("name", p.ScriptName);
                w.WriteString("text", p.ScriptText);
                w.WriteEndObject();
            }

            w.WriteString("ready", s.Ready);
            w.WriteString("end", s.End);
            w.WriteNumber("seconds", s.Seconds);
            w.WriteNumber("stall_seconds", s.StallSeconds);
            if (s.PlanBKit != null)
                w.WriteString("plan_b_kit", s.PlanBKit);
            w.WriteStartArray("runs");
            foreach (LslRunSpec run in s.Runs)
            {
                w.WriteStartObject();
                w.WriteString("suffix", run.Suffix);
                if (run.Item != null)
                    w.WriteString("item", run.Item);
                if (!run.PutScript)
                    w.WriteBoolean("put_script", false);
                if (run.Ready != null)
                    w.WriteString("ready", run.Ready);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }
    }
}
