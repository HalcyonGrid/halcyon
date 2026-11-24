using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>The closed sets of the check log.</summary>
    internal static class CheckLogSchema
    {
        public const int Schema = 1;

        /// <summary>
        /// How one run of one check ended. <c>complete</c> is the only one that is not a failure. <c>incomplete</c>: the patch dropped chat lines (so the run's lines may be missing some) or the driver did; <c>log-limit</c>: the
        /// chat file reached its bound; <c>refused</c>: the viewer was not where the run was for (not in the world, another grid); <c>fault</c>: the viewer or the region broke what the run needed.
        /// </summary>
        public static IReadOnlyList<string> Outcomes { get; } = new[] { "complete", "uncompiled", "no-start", "timeout", "stalled", "stopped", "refused", "no-capability", "rez-failed", "fault", "log-limit", "incomplete" };

        /// <summary>The outcomes that name what ended them: a <c>reason</c> (a code of <see cref="HarnessCodes"/>) is written only for these.</summary>
        public static IReadOnlyList<string> OutcomesWithReason { get; } = new[] { "fault", "rez-failed", "no-capability" };
    }

    /// <summary>
    /// The check log (brief 66): <c>&lt;run&gt;.check.jsonl</c> in the owner's private directory, one JSON object a line: a header, one <c>check</c> line per run of a check, and the run's outcome. **A closed schema of labels, counts and
    /// booleans, each checked against its set or alphabet before it is written, and an error names the slot and never the value. It holds no text of any line, no name, no id and no position**: what the harness said is in the chat file.
    /// </summary>
    internal sealed class CheckLogWriter : IDisposable
    {
        private static readonly Regex RunPattern = new Regex("^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex IdPattern = new Regex("^[0-9]{2}[a-z]?-[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex SuffixPattern = new Regex("^(?:-[a-z0-9]{1,16})?\\z", RegexOptions.CultureInvariant);

        private readonly TextWriter _output;

        public CheckLogWriter(TextWriter output, string run, string grid, string viewer, bool attended)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
            if (run == null || !RunPattern.IsMatch(run) || !SignatureWriter.IsLabel(grid) || !SignatureWriter.IsViewerBuild(viewer))
                throw Fail("header");
            Write("{\"type\":\"header\",\"schema\":" + CheckLogSchema.Schema.ToString(CultureInfo.InvariantCulture) + ",\"run\":\"" + run + "\",\"grid\":\"" + grid + "\",\"viewer\":\"" + viewer + "\",\"attended\":" + (attended ? "true" : "false") + "}");
        }

        private static InvalidOperationException Fail(string slot)
        {
            return new InvalidOperationException("The check log's " + slot + " is not in the closed schema (its value is not shown).");
        }

        private static string Int(long v)
        {
            return Math.Max(0, v).ToString(CultureInfo.InvariantCulture);
        }

        private static string Bool(bool v)
        {
            return v ? "true" : "false";
        }

        private void Write(string line)
        {
            _output.Write(line);
            _output.Write('\n');
            _output.Flush();
        }

        /// <summary>One run of one check. <paramref name="compiled"/> is null when no script was put. <paramref name="reason"/> is null, or a code of the closed set of <see cref="HarnessCodes"/> (never the viewer's words) naming what ended a fault, a failed rez or a missing capability.</summary>
        public void Check(string id, string suffix, string outcome, int lines, int debug, int dropped, int puts, int created, bool? compiled, int compileErrors, int seconds, bool deleted, string reason = null)
        {
            if (id == null || !IdPattern.IsMatch(id))
                throw Fail("check id");
            if (suffix == null || !SuffixPattern.IsMatch(suffix))
                throw Fail("check suffix");
            if (outcome == null || !CheckLogSchema.Outcomes.Contains(outcome))
                throw Fail("check outcome");
            if (reason != null && !HarnessCodes.All.Contains(reason))
                throw Fail("check reason");
            Write("{\"type\":\"check\",\"id\":\"" + id + "\",\"suffix\":\"" + suffix + "\",\"outcome\":\"" + outcome + "\",\"lines\":" + Int(lines) + ",\"debug\":" + Int(debug) + ",\"dropped\":" + Int(dropped) + ",\"puts\":" + Int(puts)
                + ",\"created\":" + Int(created) + ",\"compiled\":" + (compiled == null ? "null" : Bool(compiled.Value)) + ",\"compile_errors\":" + Int(compileErrors) + ",\"seconds\":" + Int(seconds) + ",\"deleted\":" + Bool(deleted) + ",\"reason\":" + (reason == null ? "null" : "\"" + reason + "\"") + "}");
        }

        /// <summary>The last line: how the whole bundle ended (<c>complete</c>, or the first outcome that was not).</summary>
        public void Outcome(string outcome)
        {
            if (outcome == null || !CheckLogSchema.Outcomes.Contains(outcome))
                throw Fail("outcome");
            Write("{\"type\":\"outcome\",\"outcome\":\"" + outcome + "\"}");
        }

        public void Dispose()
        {
            _output.Flush();
        }
    }
}
