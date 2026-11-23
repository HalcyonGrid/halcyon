using System;
using System.Collections.Generic;
using System.Globalization;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>The verdict vocabulary of a comparison (docs/wire-comparison.md, "The verdicts").</summary>
    internal enum Verdict
    {
        /// <summary>Nothing differs, or only by less than the measurement can resolve.</summary>
        Same = 0,

        /// <summary>A difference within the tolerance in <see cref="Thresholds"/>: noted, not a lead.</summary>
        Tolerable = 1,

        /// <summary>A difference beyond the tolerance: a lead into the code (or the viewer, or the network).</summary>
        Different = 2,

        /// <summary>The two signatures do not both hold what this comparison needs (a share-safe signature, a missing record, no common phase). Never counted as a difference.</summary>
        NotComparable = 3,
    }

    internal static class VerdictText
    {
        public static string Of(Verdict v)
        {
            return v switch
            {
                Verdict.Same => "same",
                Verdict.Tolerable => "tolerable difference",
                Verdict.Different => "difference",
                _ => "not comparable",
            };
        }

        /// <summary>The worse of two verdicts on the scale same, tolerable, different. A "not comparable" never makes a comparison worse: it is a statement about what could not be compared.</summary>
        public static Verdict Worse(Verdict a, Verdict b)
        {
            if (a == Verdict.NotComparable)
                return b;
            if (b == Verdict.NotComparable)
                return a;
            return (Verdict)Math.Max((int)a, (int)b);
        }
    }

    /// <summary>
    /// How far two numbers may differ and still be the same measurement: they are <see cref="Verdict.Same"/> when equal, <see cref="Verdict.Tolerable"/> when they differ by no more than the larger of an
    /// absolute amount and a fraction of the larger number (plus any slack the caller adds: the coarser time resolution of a signature, or the difference of the two round trips), and <see cref="Verdict.Different"/>
    /// beyond.
    /// </summary>
    internal readonly struct Tolerance
    {
        public Tolerance(double relative, double absolute, [System.Runtime.CompilerServices.CallerMemberName] string name = null)
        {
            Relative = relative;
            Absolute = absolute;
            Name = name;
        }

        /// <summary>The name of the <see cref="Thresholds"/> member this tolerance is (the compiler fills it in at the declaration).</summary>
        public string Name { get; }

        /// <summary>Called with the name of every tolerance that classifies a pair. Only the tests set it: a section is shown to use the thresholds that are its own.</summary>
        internal static Action<string> Observer { get; set; }

        public double Relative { get; }

        public double Absolute { get; }

        public Verdict Classify(double a, double b, double slack = 0)
        {
            Observer?.Invoke(Name);
            double difference = Math.Abs(a - b);
            if (difference <= Thresholds.EqualWithin)
                return Verdict.Same;
            double allowed = Math.Max(Absolute, Relative * Math.Max(Math.Abs(a), Math.Abs(b))) + slack;
            return difference <= allowed ? Verdict.Tolerable : Verdict.Different;
        }

        public string Describe(string unit)
        {
            string percent = Relative > 0 ? (Relative * 100).ToString("0.#", CultureInfo.InvariantCulture) + " % or " : string.Empty;
            return percent + Absolute.ToString("0.###", CultureInfo.InvariantCulture) + (unit.Length > 0 ? " " + unit : string.Empty);
        }
    }

    internal sealed class ThresholdRow
    {
        public ThresholdRow(string name, string value, string reason)
        {
            Name = name;
            Value = value;
            Reason = reason;
        }

        public string Name { get; }

        public string Value { get; }

        public string Reason { get; }
    }

    /// <summary>
    /// Every threshold of the comparer, in one block, each with the reason for its value (docs/wire-comparison.md, "The thresholds", holds the same table and a test holds the two equal). A figure here is a
    /// judgement about what two runs of the same viewer on the same grid differ by anyway; it is tuned from the owner's first real comparisons, and changing one changes the verdict of a report, never the
    /// numbers in it. Times are in milliseconds and distances in metres unless a name says otherwise.
    /// </summary>
    internal static class Thresholds
    {
        // Messages: counts, rates and sizes.

        /// <summary>A message that occurs this often or less on both sides of a phase is an event, and is compared as a count.</summary>
        public const int EventMaxCount = 5;

        public static readonly Tolerance EventCount = new Tolerance(0, 1);

        /// <summary>A phase shorter than this many seconds on either side compares every message as a count: a rate over a fraction of a second says nothing.</summary>
        public const double ShortPhaseSeconds = 1.0;

        public static readonly Tolerance ShortPhaseCount = new Tolerance(0.25, 2);

        /// <summary>The rate of a message that streams (a count above <see cref="EventMaxCount"/>), per second.</summary>
        public static readonly Tolerance Rate = new Tolerance(0.20, 0.5);

        /// <summary>The mean size of a message in bytes.</summary>
        public static readonly Tolerance MeanSize = new Tolerance(0.10, 8);

        /// <summary>A background message (acknowledgements and pings) that appears on one side only, at most this often, is a tolerable difference: whether one is sent depends on the timing of the run.</summary>
        public const int BackgroundOneSidedMax = 3;

        // Sequence.

        /// <summary>Two messages whose first occurrences are this close on both sides may swap places without it being a difference: they are one burst.</summary>
        public const double OrderWindowMs = 50;

        /// <summary>The time of a message's first occurrence from the start of the phase.</summary>
        public static readonly Tolerance FirstSeen = new Tolerance(0.5, 100);

        // Round trips and responses. The acknowledgement time is the round trip itself and is compared as it is. A response time holds the network once: each side's own median round trip is taken off before the two are compared (the server time). The difference of the two median round trips is added to the tolerance of the first occurrence of a message that arrives (a network is not a grid), and never by more than the cap below.

        /// <summary>The median time from a reliable packet's first send to the acknowledgement that names it.</summary>
        public static readonly Tolerance AckMedian = new Tolerance(0.5, 20);

        public static readonly Tolerance AckTail = new Tolerance(1.0, 50);

        /// <summary>The median server time (the time from a request to its response, less that side's own round trip, never below zero).</summary>
        public static readonly Tolerance Response = new Tolerance(0.5, 50);

        /// <summary>The most the difference of the two round trips may widen a first occurrence by, and the largest round trip that is taken off a response time; beyond it the report says so and the timings are compared as measured.</summary>
        public const double NetworkAllowanceCapMs = 1000;

        // The own avatar.

        /// <summary>A gap between two own updates longer than this, while the avatar was moving at the first of them, is a stall.</summary>
        public const double StallGapMs = 250;

        /// <summary>An update that lands further than this from where the viewer's extrapolation had taken the avatar is a visible correction.</summary>
        public const double CorrectionSmall = 0.1;

        /// <summary>The viewer's own snap threshold (<c>AGENT_POSITION_SNAP</c>).</summary>
        public const double CorrectionSnap = 0.5;

        /// <summary>The region's physics step, 1/45 s, in the viewer's extrapolation.</summary>
        public const double PhysicsStep = 1.0 / 45.0;

        /// <summary>A reported horizontal speed at or above this many metres a second counts as moving.</summary>
        public const double MovingSpeed = 0.5;

        /// <summary>An implied speed below this fraction of the reported one, while moving, is a glide: the viewer paces its walk animation from the reported speed.</summary>
        public const double GlideRatio = 0.5;

        /// <summary>The mean gap between own updates, and its median.</summary>
        public static readonly Tolerance IntervalMean = new Tolerance(0.20, 5);

        /// <summary>The 95th percentile and the longest gap.</summary>
        public static readonly Tolerance IntervalTail = new Tolerance(0.50, 20);

        public static readonly Tolerance Speed = new Tolerance(0.10, 0.2);

        public static readonly Tolerance Distance = new Tolerance(0.10, 0.5);

        /// <summary>The share of update pairs that land beyond <see cref="CorrectionSmall"/>.</summary>
        public static readonly Tolerance CorrectionShareSmall = new Tolerance(0.5, 0.05);

        /// <summary>The share of update pairs that land beyond <see cref="CorrectionSnap"/>.</summary>
        public static readonly Tolerance CorrectionShareSnap = new Tolerance(0.5, 0.02);

        public static readonly Tolerance StallCount = new Tolerance(0, 1);

        public static readonly Tolerance GlideShare = new Tolerance(0.5, 0.05);

        /// <summary>When the coarser of the two signatures' time resolutions is above this, the cadence of the own updates is not compared: a quantum of this size is most of a frame.</summary>
        public const double CoarseTimeMs = 50;

        // What the viewer did with the updates (stage C: the viewer's own record, merged by the driver).

        /// <summary>The share of the viewer's own-avatar updates that it found stale and dropped.</summary>
        public static readonly Tolerance ViewerStaleShare = new Tolerance(0.5, 0.02);

        /// <summary>The 95th percentile and the largest of the viewer's own corrections, in metres.</summary>
        public static readonly Tolerance ViewerCorrectionTail = new Tolerance(0.5, 0.05);

        /// <summary>The snaps of the viewer's record and the changes of circuit it counted.</summary>
        public static readonly Tolerance ViewerSnapCount = new Tolerance(0, 1);

        /// <summary>The mean time dilation the viewer was told, 0 to 1.</summary>
        public static readonly Tolerance ViewerDilation = new Tolerance(0.1, 0.05);
        /// <summary>A signature is reduced for sharing only when its time resolution is at least this many milliseconds: finer times show the viewer's frame rate and the owner's network path, and the report carries them.</summary>
        public const double ShareTimeResolutionMs = 10;

        // Input and reliability.

        /// <summary>A movement key that goes up and comes back down within this long is an input stutter, not a decision of the owner.</summary>
        public const double ShortDropMs = 300;

        public static readonly Tolerance DropCount = new Tolerance(0, 1);

        public static readonly Tolerance SpanCount = new Tolerance(0, 1);

        /// <summary>The share of a direction's packets that are reliable.</summary>
        public static readonly Tolerance ReliableShare = new Tolerance(0, 0.05);

        /// <summary>Resent packets and repeated sequence numbers in one direction.</summary>
        public static readonly Tolerance Resends = new Tolerance(0.25, 2);

        // Report and reader limits.

        /// <summary>Rows of one list in the report; the rest is counted.</summary>
        public const int ListCap = 25;

        public const int LargestCorrections = 10;

        /// <summary>Rows of the shape list of a phase; the rest is counted.</summary>
        public const int ShapeListCap = 100;

        /// <summary>The most distinct messages the order of first occurrences lists for one phase on one side; the rest are counted in a note.</summary>
        public const int MaxSequenceNames = 300;

        /// <summary>A reported horizontal speed at or under this (m/s) is a standing avatar (the encoded velocity's step is 0.004 m/s): a gap in its updates is not a stall.</summary>
        public const double ZeroSpeed = 0.01;

        /// <summary>Two numbers closer than this are equal, whatever the tolerance: the noise of a quotient of floating-point numbers.</summary>
        public const double EqualWithin = 1e-9;

        /// <summary>The most records a signature may hold for the comparer to read it (four times the reducer's default limit).</summary>
        public const int MaxRecords = 2_000_000;

        /// <summary>The longest line, in characters.</summary>
        public const int MaxLineChars = 1 << 20;

        /// <summary>The most bytes of a signature the comparer reads: 384 MiB, about twice the 200 MB a reduce at its default limit of 500000 packets writes for a walking scenario. It bounds the time to read (about a minute for a file this size) more than the memory, which the record and key limits bound.</summary>
        public const long MaxBytes = 384L << 20;

        /// <summary>The most phases (markers) a signature may hold.</summary>
        public const int MaxPhases = 200;

        /// <summary>The most distinct (phase, message, block and field) keys the comparer keeps of one signature. A real signature holds a few thousand per phase; the limit stops a file that spreads its fields over many phases.</summary>
        public const int MaxShapeKeys = 500_000;

        public static IReadOnlyList<ThresholdRow> Table { get; } = BuildTable();

        private static string P(double v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static IReadOnlyList<ThresholdRow> BuildTable()
        {
            return new[]
            {
                new ThresholdRow("EventMaxCount", EventMaxCount.ToString(CultureInfo.InvariantCulture), "a message seen this often or less on both sides of a phase is an event (a login step, a chat line), not a stream: it is compared as a count, because a rate over a phase whose length the owner chose by hand would be an artefact"),
                new ThresholdRow("EventCount", EventCount.Describe("messages"), "a single message more or less is a race at the edge of a phase; two is not"),
                new ThresholdRow("ShortPhaseSeconds", P(ShortPhaseSeconds) + " s", "a rate over less than a second is a count of two or three packets divided by almost nothing"),
                new ThresholdRow("ShortPhaseCount", ShortPhaseCount.Describe("messages"), "in a short phase a count may move with where the owner's keystroke fell"),
                new ThresholdRow("Rate", Rate.Describe("messages/s"), "the same viewer on the same grid varies by about a fifth in a streaming message's rate from the load of the region and the frame rate of the viewer"),
                new ThresholdRow("MeanSize", MeanSize.Describe("bytes"), "a message's size follows its content (object counts, name lengths) and the content of two regions is never equal; a tenth keeps the layout, a different encoding is far beyond it"),
                new ThresholdRow("BackgroundOneSidedMax", BackgroundOneSidedMax.ToString(CultureInfo.InvariantCulture), "PacketAck, StartPingCheck and CompletePingCheck exist or not by the timing of a run; one to three of them on one side only is noise, more is a difference"),
                new ThresholdRow("OrderWindowMs", P(OrderWindowMs) + " ms", "two messages that arrive within 50 ms of each other on both sides are one burst, and a region may send a burst in any order"),
                new ThresholdRow("FirstSeen", FirstSeen.Describe("ms"), "the time of a first occurrence follows the network, the region's load and the owner's hand; half again, or a tenth of a second, is the spread of repeated runs; for a message that arrives, the difference of the two round trips is added (at most NetworkAllowanceCapMs)"),
                new ThresholdRow("AckMedian", AckMedian.Describe("ms"), "the median acknowledgement time is the viewer's own round trip, which measures the network: it is compared as it is, and each side's round trip is what is taken off its response times"),
                new ThresholdRow("AckTail", AckTail.Describe("ms"), "the 95th percentile of the acknowledgement time swings with the network far more than the median does"),
                new ThresholdRow("Response", Response.Describe("ms"), "the server time (the response time less that side's own round trip, never below zero): a region needs time to answer a request (a database read, a lookup), and that time varies by about half from one run to the next"),
                new ThresholdRow("NetworkAllowanceCapMs", P(NetworkAllowanceCapMs) + " ms", "the most the difference of the round trips may widen a first occurrence by, and the largest round trip taken off a response time; a round trip of a second or more is a broken network and says nothing about the grid, so the report warns and compares as measured"),
                new ThresholdRow("StallGapMs", P(StallGapMs) + " ms", "a gap of a quarter of a second between two own updates while the avatar moves is visible as a stop; the viewer's extrapolation covers shorter ones"),
                new ThresholdRow("CorrectionSmall", P(CorrectionSmall) + " m", "a correction of a tenth of a metre or more is visible at the avatar's size"),
                new ThresholdRow("CorrectionSnap", P(CorrectionSnap) + " m", "the viewer's own snap threshold: it counts a jump above this as a position snap"),
                new ThresholdRow("PhysicsStep", "1/45 s", "the region's physics step, which the viewer's extrapolation formula subtracts from the elapsed time"),
                new ThresholdRow("MovingSpeed", P(MovingSpeed) + " m/s", "below half a metre a second the avatar is standing, and a ratio of two speeds near zero says nothing"),
                new ThresholdRow("GlideRatio", P(GlideRatio), "the viewer paces the walk animation from the reported velocity; when the avatar moves at under half of that speed the feet slide"),
                new ThresholdRow("IntervalMean", IntervalMean.Describe("ms"), "the mean and the median gap between own updates differ by about a fifth between two runs of one grid, from the region's frame rate and the avatar's state"),
                new ThresholdRow("IntervalTail", IntervalTail.Describe("ms"), "the 95th percentile and the longest gap are single events and spread more"),
                new ThresholdRow("Speed", Speed.Describe("m/s"), "walking speed is set by the grid and the avatar, and ten per cent is more than the rounding of the encoded velocity"),
                new ThresholdRow("Distance", Distance.Describe("m"), "the path the avatar covers in a phase depends on when the owner pressed and released a key; half a metre is a step of the timing"),
                new ThresholdRow("CorrectionShareSmall", CorrectionShareSmall.Describe("of the pairs"), "a count of corrections is a share of the pairs, because two runs have different numbers of updates"),
                new ThresholdRow("CorrectionShareSnap", CorrectionShareSnap.Describe("of the pairs"), "snaps are rare on a healthy grid, so the absolute allowance is small"),
                new ThresholdRow("StallCount", StallCount.Describe("stalls"), "one stall in a run is a hitch of the network; a second is a pattern"),
                new ThresholdRow("GlideShare", GlideShare.Describe("of the moving pairs"), "a few glides at a start or a stop are in the encoded values, a share beyond that is the region"),
                new ThresholdRow("CoarseTimeMs", P(CoarseTimeMs) + " ms", "when either signature was reduced with a time resolution of more than 50 ms, a quantum is most of a frame and the cadence cannot be compared"),
                new ThresholdRow("ShareTimeResolutionMs", P(ShareTimeResolutionMs) + " ms", "a report is shareable only when both signatures were reduced with a time resolution of at least 10 ms: finer times show the viewer's frame rate (the spacing of the own updates) and the owner's network path (the round trips), and the report prints both at 0.1 ms"),
                new ThresholdRow("ShortDropMs", P(ShortDropMs) + " ms", "a movement key up for under 300 ms between two presses is an input stutter (for example a key path that sends release-and-press pairs), not region behaviour"),
                new ThresholdRow("DropCount", DropCount.Describe("drops"), "one dropped key press can be the owner's own"),
                new ThresholdRow("SpanCount", SpanCount.Describe("spans"), "a movement key's number of presses is the scenario's; one more or less is the owner's hand"),
                new ThresholdRow("ReliableShare", ReliableShare.Describe("of the packets"), "the share of reliable packets in a direction is set by which messages are sent and is steady to a few per cent"),
                new ThresholdRow("Resends", Resends.Describe("packets"), "resends follow packet loss, which a network gives and a grid does not"),
                new ThresholdRow("ViewerStaleShare", ViewerStaleShare.Describe("of the updates"), "the viewer drops an update whose packet is older than one it applied; on a healthy circuit it is rare, so the absolute allowance is small and a share beyond it is reordering or resending"),
                new ThresholdRow("ViewerCorrectionTail", ViewerCorrectionTail.Describe("m"), "the viewer's own correction at the 95th percentile and its largest are single events of the run, and spread by half between two runs of one grid"),
                new ThresholdRow("ViewerSnapCount", ViewerSnapCount.Describe("snaps or circuit changes"), "one snap or one crossing more or less is the owner's hand; two is the grid"),
                new ThresholdRow("ViewerDilation", ViewerDilation.Describe("of the dilation"), "the region's time dilation as the viewer is told is steady to a few per cent on a healthy region"),
                new ThresholdRow("ListCap", ListCap.ToString(CultureInfo.InvariantCulture), "rows of one list in the report (a shape list holds 100): a list is as long as the capture is, so the rest is one row that says how many and carries their worst verdict"),
                new ThresholdRow("ShapeListCap", ShapeListCap.ToString(CultureInfo.InvariantCulture), "rows of the shape list of a phase: a message has dozens of fields and two runs differ in many of them, so the list is longer than the others, and the rest is one row that says how many"),
                new ThresholdRow("LargestCorrections", LargestCorrections.ToString(CultureInfo.InvariantCulture), "the largest corrections a phase lists, with their time and sequence number: enough to find the event in the capture"),
                new ThresholdRow("MaxSequenceNames", MaxSequenceNames.ToString(CultureInfo.InvariantCulture), "the order of first occurrences lists at most this many messages of a phase (the library has a few hundred; a real phase has dozens); a phase with more says how many were left out"),
                new ThresholdRow("ZeroSpeed", P(ZeroSpeed) + " m/s", "a reported horizontal speed at or under a centimetre a second is a standing avatar (the encoded velocity's step is 0.004 m/s): a gap in its updates is not a stall"),
                new ThresholdRow("EqualWithin", EqualWithin.ToString("0.#########", CultureInfo.InvariantCulture), "two numbers closer than this are the same (floating-point noise of a quotient), whatever the tolerance"),
                new ThresholdRow("MaxRecords", MaxRecords.ToString(CultureInfo.InvariantCulture), "the most records (and lines of a kind the reader does not know) a signature may hold: four times the reducer's default limit of 500000 packets, so a signature the reducer wrote is always read and a file that is only long is not"),
                new ThresholdRow("MaxLineChars", MaxLineChars.ToString(CultureInfo.InvariantCulture), "the longest line, in characters: a line the reducer writes is a few kilobytes, so this is two orders above it, and a line that never ends cannot fill the memory"),
                new ThresholdRow("MaxBytes", (MaxBytes >> 20).ToString(CultureInfo.InvariantCulture) + " MiB", "the most characters of a signature the reader takes: about twice the 200 MB a reduce at its default limit writes for a walking scenario. It bounds the time (about a minute for a file this size); the memory is bounded by the record and key limits"),
                new ThresholdRow("MaxPhases", MaxPhases.ToString(CultureInfo.InvariantCulture), "the most phases (markers): a scenario has a dozen, and every phase holds a set of fields of its own"),
                new ThresholdRow("MaxShapeKeys", MaxShapeKeys.ToString(CultureInfo.InvariantCulture), "the most distinct (phase, message, block and field) keys the comparer keeps of one signature: a few tens of megabytes at the limit, where a file that pairs every block with every field of the library in every phase would need gigabytes (only the pairs a message really has are accepted at all)"),
            };
        }
    }
}
