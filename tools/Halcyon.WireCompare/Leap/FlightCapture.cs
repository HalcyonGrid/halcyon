using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Leap
{
    internal static class FlightScenarios
    {
        public static readonly string[] Ladder = { "fall-low", "fall-mid", "fall-high" };

        public static bool Has(string scenario) => scenario is "flight-movement" or "flight-drops" || Array.IndexOf(Ladder, scenario) >= 0;
    }

    /// <summary>The two acknowledgements for a single confirmed drop. Only the probe that reported the floor can report the hover.</summary>
    internal sealed class FlightDropSignal(string marker)
    {
        private Guid _sender;

        public string Marker { get; } = marker;
        public TaskCompletionSource<bool> Floor { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Hover { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Accept(Guid sender, string status)
        {
            if (status == "floor" && _sender == Guid.Empty)
            {
                _sender = sender;
                Floor.TrySetResult(true);
            }
            else if (status == "hover" && _sender == sender)
                Hover.TrySetResult(true);
            else if (status == "failed" && (_sender == Guid.Empty || _sender == sender))
            {
                Floor.TrySetResult(false);
                Hover.TrySetResult(false);
            }
        }
    }

    /// <summary>Writes only complete flight probe records from the probe's owner chat. Sender metadata is used to match a trial and is discarded.</summary>
    internal sealed class FlightCapture
    {
        public const string Scenario = "flight-movement";

        /// <summary>True for the scenarios whose run saves the probe's records: the flight scenarios' and the fall ladder's three (the same probe, the same file, the same capture). A method of its own class so that asking costs no regex.</summary>
        public static bool IsCaptured(string scenario) => FlightScenarios.Has(scenario);
        private const int MaxSamples = 270;
        private const int MaxChunks = 64;
        private const int MaxBytes = 2 * 1024 * 1024;
        private const int ChatSourceObject = 2;
        private const int ChatTypeOwner = 8;

        private static readonly Regex Frame = Pattern(@"F36\|1\|([1-9][0-9]{0,8})\|(begin|data|end)\|([^\r\n]*)");
        private static readonly Regex Begin = Pattern(@"(?:(?:walk|run|coast|climb|descend|carry|release-off)\|-|look-(?:up|down)\|(?:orbit|steer|mouse)|(?:short|long|recover)\|(?:terrain|prim)|fall\|(?:still|held)-(?:0p5|1p5|[0-9]{1,2}))\|[01]");
        private static readonly Regex End = Pattern(@"(?:ok|moving-at-start|wrong-camera-mode|released-too-early|release-before-flight-off|forward-pressed-again|input-during-drop|left-course|stopped|lost-permissions|avatar-unavailable|timeout)\|([0-9]{1,3})\|([0-9]{1,2})");
        private static readonly Regex Sample = Pattern(@"S,[0-9]{1,5},[0-9]{1,2},[0-9]{1,4}(?:,-?[0-9]{1,9}){8},[0-9]{1,4}");
        private static readonly Regex Edge = Pattern(@"K,[0-9]{1,5},[0-9]{1,2},[0-9]{1,2}");
        private static readonly Regex Event = Pattern(@"E,[0-9]{1,5},(?:prepare|start-cue|held|action-cue|released|look-end|flight-off|contact)");
        private static readonly Regex Ground = Pattern(@"G,[0-9]{1,5},-?[0-9]{1,6}");
        private static readonly Regex AnimationList = Pattern(@"L,[0-9]{1,5},(?:[0-9a-f]{8}(?:\+[0-9a-f]{8}){0,15})?");
        private static readonly Regex Animation = Pattern(@"A,[0-9]{1,5},(?:Crouching|CrouchWalking|Falling(?: Down)?|Flying(?:Slow)?|Hovering(?: Up| Down)?|Jumping|Landing|PreJumping|Running|Sitting(?: on Ground)?|Soft Landing|Standing(?: Up)?|Striding|Taking Off|Turning (?:Left|Right)|Walking)?");

        private readonly List<string> _lines = new();
        private Guid _sender;
        private string _trial;
        private int _chunks;
        private int _samples;
        private FlightDropSignal _drop;

        private static Regex Pattern(string value) => new Regex(@"\A" + value + @"\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        public FlightDropSignal WatchDrop(string marker)
        {
            FlightDropSignal drop = new(marker);
            Volatile.Write(ref _drop, drop);
            return drop;
        }

        public void ForgetDrop(FlightDropSignal drop) => Interlocked.CompareExchange(ref _drop, null, drop);

        public async Task CollectAsync(ChannelReader<LlsdMap> messages, TextWriter output, TextWriter log, Func<CancellationToken, Task> saved, CancellationToken cancellation)
        {
            int bytes = 0;
            try
            {
                using (output)
                {
                    await foreach (LlsdMap message in messages.ReadAllAsync(cancellation).ConfigureAwait(false))
                    {
                        string trial = Accept(message, log);
                        if (trial == null)
                            continue;
                        bytes += trial.Length + 1;
                        if (bytes > MaxBytes)
                        {
                            log.WriteLine("halcyon-wire: flight capture reached its size limit.");
                            break;
                        }

                        await output.WriteLineAsync(trial).ConfigureAwait(false);
                        await output.FlushAsync().ConfigureAwait(false);
                        await saved(cancellation).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
                log.WriteLine("halcyon-wire: the flight capture could not be written.");
            }
            catch (Exception e) when (e is LeapClosedException or LeapProtocolException)
            {
            }

            if (_trial != null)
                Drop(log);
        }

        private readonly HashSet<string> _misnamed = new();

        /// <summary>An owner-say that looks like the probe's but comes from an object of another name: said once per name in the viewer log, so that a wrongly named prim is not a silent failure. The name is the owner's own object's, cut to printable ASCII.</summary>
        private void NoteMisnamed(LlsdMap message, TextWriter log)
        {
            if (message["source"] is not ChatSourceObject || message["chat_type"] is not ChatTypeOwner
                || message["from"] is not string name || name == "Flight probe"
                || message["message"] is not string text || !text.StartsWith("F36", StringComparison.Ordinal) || _misnamed.Count >= 8)
                return;
            string shown = new string(name.Take(40).Select(c => c >= ' ' && c <= '~' ? c : '?').ToArray());
            if (_misnamed.Add(shown))
                log.WriteLine("halcyon-wire: flight probe lines came from an object named '" + shown + "', so they were ignored: the prim must be named exactly Flight probe (capital F, one space).");
        }

        private string Accept(LlsdMap message, TextWriter log)
        {
            NoteMisnamed(message, log);
            if (message["source"] is not ChatSourceObject || message["chat_type"] is not ChatTypeOwner
                || message["from"] is not "Flight probe" || message["from_id"] is not Guid sender || sender == Guid.Empty
                || message["message"] is not string text || text.Length > 920)
                return null;

            if (text.StartsWith("F36-DROP|", StringComparison.Ordinal))
            {
                FlightDropSignal drop = Volatile.Read(ref _drop);
                string[] fields = text.Split('|', 3);
                if (drop != null && fields.Length == 3 && fields[1] == drop.Marker
                    && (fields[2] != "hover" || (_trial != null && _sender == sender)))
                    drop.Accept(sender, fields[2]);
                return null;
            }

            if (!text.StartsWith("F36|", StringComparison.Ordinal))
                return null;

            Match frame = Frame.Match(text);
            if (!frame.Success)
                return null;
            string trial = frame.Groups[1].Value;
            string kind = frame.Groups[2].Value;
            string payload = frame.Groups[3].Value;
            if (kind == "begin")
            {
                if (!Begin.IsMatch(payload))
                    return null;
                if (_trial != null)
                    Drop(log);
                _sender = sender;
                _trial = trial;
                _chunks = 0;
                _samples = 0;
                _lines.Add(text);
                return null;
            }

            if (_sender != sender || _trial != trial)
                return null;
            if (kind == "data")
            {
                if (ReadChunk(payload))
                    _lines.Add(text);
                else
                    Drop(log);
                return null;
            }

            Match end = End.Match(payload);
            if (!end.Success || _samples != ReadNumber(end.Groups[1].Value) || _chunks != ReadNumber(end.Groups[2].Value))
            {
                Drop(log);
                return null;
            }

            _lines.Add(text);
            string result = string.Join('\n', _lines);
            Clear();
            return result;
        }

        private bool ReadChunk(string payload)
        {
            string[] parts = payload.Split('|', 2);
            if (parts.Length != 2 || _chunks >= MaxChunks || parts[0] != _chunks.ToString(CultureInfo.InvariantCulture) || !parts[1].EndsWith(';'))
                return false;

            foreach (string row in parts[1][..^1].Split(';'))
            {
                if (Sample.IsMatch(row))
                    _samples++;
                else if (!Event.IsMatch(row) && !Edge.IsMatch(row) && !Animation.IsMatch(row) && !Ground.IsMatch(row) && !AnimationList.IsMatch(row))
                    return false;
            }

            _chunks++;
            return _samples <= MaxSamples;
        }

        private static int ReadNumber(string number) => int.Parse(number, CultureInfo.InvariantCulture);

        private void Drop(TextWriter log)
        {
            log.WriteLine("halcyon-wire: an incomplete flight capture was dropped. Repeat that trial.");
            Clear();
        }

        private void Clear()
        {
            _trial = null;
            _lines.Clear();
        }
    }
}
