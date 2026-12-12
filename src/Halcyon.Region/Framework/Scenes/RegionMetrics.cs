using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Threading;
using Halcyon.Region.CoreModules.Avatar.Combat;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A region's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Region</c> meter). Every instrument carries <c>halcyon.region.id</c>
    /// and <c>halcyon.region.name</c>, the process's regions being the one attribute that may hold an ID.
    /// <para>
    /// The histograms are recorded once per frame, with a <see cref="TagList"/> made once per scene. The observable instruments are made
    /// once per process, here, and their callbacks enumerate the registry of live scenes' <see cref="RegionMeasurements"/>: plain
    /// fields written by the frame loop and the network threads, read with no lock and no call into the scene graph (ADR 0038
    /// point 6). A scene registers when it starts and is removed when it closes, so a closed region's series stop.
    /// </para>
    /// </summary>
    public static class RegionMetrics
    {
        public const string MeterName = "Halcyon.Region";

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly Meter Meter = new Meter(MeterName, typeof(RegionMetrics).Assembly.GetName().Version?.ToString());

        /// <summary>The regions of this process that are running, by region ID.</summary>
        private static readonly ConcurrentDictionary<UUID, RegionMeasurements> Live = new ConcurrentDictionary<UUID, RegionMeasurements>();

        /// <summary>Seconds, from 5 ms to 0.5 s: a frame is 31 ms when the region is keeping up.</summary>
        private static readonly InstrumentAdvice<double> FrameBuckets = new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = new double[] { 0.005, 0.01, 0.02, 0.031, 0.05, 0.075, 0.1, 0.2, 0.5 },
        };

        public static readonly Histogram<double> FrameDuration = Meter.CreateHistogram<double>(
            "halcyon.region.frame.duration", "s", "How long one frame of the region's heartbeat took", null, FrameBuckets);

        public static readonly Histogram<double> FramePhaseDuration = Meter.CreateHistogram<double>(
            "halcyon.region.frame.phase.duration", "s", "How long one phase of a frame took", null, FrameBuckets);

        public static readonly ObservableCounter<long> Frames = Meter.CreateObservableCounter<long>(
            "halcyon.region.frames", () => Observe("halcyon.region.frames", m => m.Frames), "{frame}", "Frames the region's heartbeat has run");

        public static readonly ObservableGauge<double> TimeDilation = Meter.CreateObservableGauge<double>(
            "halcyon.region.time_dilation", () => Observe("halcyon.region.time_dilation", m => (double)m.TimeDilation), "1", "The last frame's time dilation, 1 when the region keeps up");

        public static readonly ObservableGauge<int> Agents = Meter.CreateObservableGauge<int>(
            "halcyon.region.agents", ObserveAgents, "{agent}", "Agents in the region, by presence");

        public static readonly ObservableGauge<int> Objects = Meter.CreateObservableGauge<int>(
            "halcyon.region.objects", ObserveObjects, "{prim}", "Prims in the region, all and active");

        public static readonly ObservableGauge<int> ActiveScripts = Meter.CreateObservableGauge<int>(
            "halcyon.region.scripts.active", () => Observe("halcyon.region.scripts.active", m => m.ActiveScripts), "{script}", "Scripts running in the region");

        public static readonly ObservableCounter<long> UdpPackets = Meter.CreateObservableCounter<long>(
            "halcyon.region.udp.packets", ObservePackets, "{packet}", "UDP packets exchanged with viewers, since the region started");

        public static readonly ObservableGauge<long> UdpUnacked = Meter.CreateObservableGauge<long>(
            "halcyon.region.udp.unacked", () => Observe("halcyon.region.udp.unacked", m => NonNegativeUnacked(m)), "By", "Bytes sent to viewers and not yet acknowledged");

        /// <summary>Seconds, from 5 ms to 20 s: a crossing that keeps up takes tens of milliseconds, one that waits for a viewer or a neighbour takes seconds, and the handoff gives up at 10 s.</summary>
        private static readonly InstrumentAdvice<double> CrossingBuckets = new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = new double[] { 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.35, 0.5, 0.75, 1, 1.5, 2, 3, 5, 10, 20 },
        };

        public static readonly Counter<long> Crossings = Meter.CreateCounter<long>(
            "halcyon.region.crossings", "{crossing}", "Crossings that began in this region, by kind, outcome and the class of the reason one did not complete");

        public static readonly Histogram<double> CrossingDuration = Meter.CreateHistogram<double>(
            "halcyon.region.crossing.duration", "s", "How long a crossing that began in this region took, from its start to its end, by kind and outcome", null, CrossingBuckets);

        public static readonly Histogram<double> CrossingPhaseDuration = Meter.CreateHistogram<double>(
            "halcyon.region.crossing.phase.duration", "s", "How long one phase of a crossing took in this region, by kind and phase", null, CrossingBuckets);

        /// <summary>Seconds, from 1 ms to 1 s: the delay of a control forwarded to the region an avatar crossed into.</summary>
        private static readonly InstrumentAdvice<double> ControlsDelayBuckets = new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = new double[] { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1 },
        };

        public static readonly ObservableCounter<long> CrossingControls = Meter.CreateObservableCounter<long>(
            "halcyon.region.crossing.controls", ObserveControls, "{message}",
            "The viewer's controls forwarded from the region an avatar crossed out of to the region it entered (handoff brief 63c-2), by direction and outcome, since the region started");

        public static readonly Histogram<double> CrossingControlsDelay = Meter.CreateHistogram<double>(
            "halcyon.region.crossing.controls.delay", "s", "From the region left receiving the viewer's update to the region entered applying it, without the network between them (handoff brief 63c-2)", null, ControlsDelayBuckets);

        public static readonly ObservableCounter<long> CrossingProvisional = Meter.CreateObservableCounter<long>(
            "halcyon.region.crossing.provisional", ObserveProvisional, "{avatar}",
            "Avatars the region simulated before their viewer arrived (handoff brief 63c-3), by what became of them, since the region started");

        public static readonly ObservableCounter<long> CrossingAuthorityMessages = Meter.CreateObservableCounter<long>(
            "halcyon.region.crossing.authority_messages", ObserveAuthorityMessages, "{message}",
            "Cancels and epoch queries between the region an avatar left and the region it entered (handoff brief 63c-3), by kind, direction and answer, since the region started");

        public static readonly ObservableCounter<long> CrossingEpochRefused = Meter.CreateObservableCounter<long>(
            "halcyon.region.crossing.epoch_refused", () => Observe("halcyon.region.crossing.epoch_refused", m => m.EpochRefused), "{crossing}",
            "Crossings and teleports into this region that were refused because their authority epoch was not higher than the one held for the avatar, since the region started");

        public static readonly ObservableCounter<long> ChatRelayedOut = Meter.CreateObservableCounter<long>(
            "halcyon.region.chat.relayed_out", () => Observe("halcyon.region.chat.relayed_out", m => m.ChatRelayedOut), "{message}",
            "Chat messages this region sent to a neighbouring region in another process (handoff brief 110), since the region started");

        public static readonly ObservableCounter<long> ChatRelayedIn = Meter.CreateObservableCounter<long>(
            "halcyon.region.chat.relayed_in", () => Observe("halcyon.region.chat.relayed_in", m => m.ChatRelayedIn), "{message}",
            "Chat messages this region took from a neighbouring region in another process and delivered, since the region started");

        public static readonly ObservableCounter<long> ChatRelayDropped = Meter.CreateObservableCounter<long>(
            "halcyon.region.chat.dropped", () => Observe("halcyon.region.chat.dropped", m => m.ChatRelayDropped), "{message}",
            "Chat messages for a neighbouring region that were not delivered, or that this region refused from one (queue full, refused, neighbour not there, over the rate), since the region started");

        public static readonly ObservableCounter<long> SoundDropped = Meter.CreateObservableCounter<long>(
            "halcyon.region.sound.dropped", () => Observe("halcyon.region.sound.dropped", m => m.SoundDropped), "{sound}",
            "Sound packets dropped because the object that sent them was over 22 sounds a second, since the region started");

        public static readonly ObservableCounter<long> DamageEvents = Meter.CreateObservableCounter<long>(
            "halcyon.region.damage.events", ObserveDamage, "{event}",
            "Damage events the region applied to an avatar (a heal counts as one), by where they came from, since the region started");

        public static readonly ObservableCounter<long> DamageDroppedEvents = Meter.CreateObservableCounter<long>(
            "halcyon.region.damage.dropped", ObserveDamageDropped, "{event}",
            "Damage events the region dropped after it had accepted them (its inbox was full, a target already had 256 waiting, the target left, or the region's throttle left nothing of it), by reason, since the region started");

        public static readonly ObservableCounter<long> Deaths = Meter.CreateObservableCounter<long>(
            "halcyon.region.deaths", () => Observe("halcyon.region.deaths", m => m.Deaths), "{death}",
            "Avatars whose health fell to 0 in the region, since the region started");

        /// <summary>The attribute value of <c>halcyon.frame.phase</c> for the periodic work of a frame (updates, events, backup, terrain, land).</summary>
        public const string PhaseOther = "other";

        private static int s_negativeUnackedLogged;

        /// <summary>
        /// The unacknowledged-bytes total as reported. It cannot be negative (every byte taken off was added first, and a closed client takes
        /// back exactly what it owed), so a negative value is a bug somewhere; it is reported as 0 and logged once, so that it is seen
        /// rather than masked.
        /// </summary>
        private static long NonNegativeUnacked(RegionMeasurements region)
        {
            long value = region.UnackedBytes;
            if (value >= 0)
                return value;

            if (Interlocked.Exchange(ref s_negativeUnackedLogged, 1) == 0)
                m_log.ErrorFormat("[METRICS]: The unacknowledged bytes of region {0} came to {1}, which cannot be. Reporting 0.", region.RegionId, value);
            return 0;
        }

        /// <summary>Adds a scene to what the observable instruments read. A region restarted under the same ID replaces its old entry.</summary>
        internal static void Register(RegionMeasurements measurements)
        {
            Live[measurements.RegionId] = measurements;
        }

        /// <summary>Removes a scene's entry: its series stop. Only the entry that was registered is removed, not a restarted region's new one.</summary>
        internal static void Unregister(RegionMeasurements measurements)
        {
            Live.TryRemove(new KeyValuePair<UUID, RegionMeasurements>(measurements.RegionId, measurements));
        }

        /// <summary>How many regions are registered (tests).</summary>
        internal static int LiveRegionCount
        {
            get { return Live.Count; }
        }

        // The callbacks. Each reads fields only. One that throws is logged once and returns nothing: a metrics fault never reaches the
        // exporter's thread as an exception (ADR 0038 point 6).

        private static readonly ConcurrentDictionary<string, bool> Complained = new ConcurrentDictionary<string, bool>();

        /// <summary>Says once per instrument, at debug level, that recording it failed. Recording never throws.</summary>
        internal static void Complain(string instrument, Exception e)
        {
            if (Complained.TryAdd("record:" + instrument, true))
                m_log.DebugFormat("[METRICS]: Recording {0} failed ({1}).", instrument, e.GetType().Name);
        }

        internal static IEnumerable<Measurement<T>> Safe<T>(string instrument, Func<IEnumerable<Measurement<T>>> read) where T : struct
        {
            try
            {
                return read();
            }
            catch (Exception e)
            {
                if (Complained.TryAdd(instrument, true))
                    m_log.ErrorFormat("[METRICS]: Reading {0} failed ({1}); it reports nothing from now on while the fault lasts.", instrument, e.GetType().Name);
                return Array.Empty<Measurement<T>>();
            }
        }

        private static IEnumerable<Measurement<T>> Observe<T>(string instrument, Func<RegionMeasurements, T> value) where T : struct
        {
            return Safe<T>(instrument, () =>
            {
                List<Measurement<T>> measurements = new List<Measurement<T>>(Live.Count);
                foreach (RegionMeasurements region in Live.Values)
                    measurements.Add(new Measurement<T>(value(region), region.Tags));
                return measurements;
            });
        }

        private static IEnumerable<Measurement<int>> ObserveAgents()
        {
            return Safe<int>("halcyon.region.agents", () =>
            {
                List<Measurement<int>> measurements = new List<Measurement<int>>(Live.Count * 2);
                foreach (RegionMeasurements region in Live.Values)
                {
                    measurements.Add(new Measurement<int>(region.RootAgents, region.RootAgentTags));
                    measurements.Add(new Measurement<int>(region.ChildAgents, region.ChildAgentTags));
                }
                return measurements;
            });
        }

        private static IEnumerable<Measurement<int>> ObserveObjects()
        {
            return Safe<int>("halcyon.region.objects", () =>
            {
                List<Measurement<int>> measurements = new List<Measurement<int>>(Live.Count * 2);
                foreach (RegionMeasurements region in Live.Values)
                {
                    measurements.Add(new Measurement<int>(region.Objects, region.AllObjectTags));
                    measurements.Add(new Measurement<int>(region.ActiveObjects, region.ActiveObjectTags));
                }
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObserveControls()
        {
            return Safe<long>("halcyon.region.crossing.controls", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>();
                foreach (RegionMeasurements region in Live.Values)
                    region.AddControlsMeasurements(measurements);
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObserveDamage()
        {
            return Safe<long>("halcyon.region.damage.events", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>();
                foreach (RegionMeasurements region in Live.Values)
                    region.AddDamageMeasurements(measurements);
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObserveDamageDropped()
        {
            return Safe<long>("halcyon.region.damage.dropped", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>();
                foreach (RegionMeasurements region in Live.Values)
                    region.AddDamageDroppedMeasurements(measurements);
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObserveProvisional()
        {
            return Safe<long>("halcyon.region.crossing.provisional", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>();
                foreach (RegionMeasurements region in Live.Values)
                    region.AddProvisionalMeasurements(measurements);
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObserveAuthorityMessages()
        {
            return Safe<long>("halcyon.region.crossing.authority_messages", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>();
                foreach (RegionMeasurements region in Live.Values)
                    region.AddAuthorityMeasurements(measurements);
                return measurements;
            });
        }

        private static IEnumerable<Measurement<long>> ObservePackets()
        {
            return Safe<long>("halcyon.region.udp.packets", () =>
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>(Live.Count * 2);
                foreach (RegionMeasurements region in Live.Values)
                {
                    measurements.Add(new Measurement<long>(region.PacketsReceived, region.ReceiveTags));
                    measurements.Add(new Measurement<long>(region.PacketsSent, region.TransmitTags));
                }
                return measurements;
            });
        }
    }

    /// <summary>
    /// What one scene's metrics read and write (brief 45 decisions 6 to 8): the counts the frame loop already computes, the totals the
    /// network threads add to, and the tag lists made once. A plain object of fields, so an observable callback takes no lock and calls
    /// nothing in the scene. Owned by the scene's <see cref="SimStatsReporter"/>; the reporter's own fields reset every three seconds
    /// for the viewer's statistics bar, these never do.
    /// </summary>
    public sealed class RegionMeasurements
    {
        public readonly UUID RegionId;

        internal readonly TagList Tags;
        internal readonly TagList RootAgentTags;
        internal readonly TagList ChildAgentTags;
        internal readonly TagList AllObjectTags;
        internal readonly TagList ActiveObjectTags;
        internal readonly TagList ReceiveTags;
        internal readonly TagList TransmitTags;
        private readonly TagList m_otherPhaseTags;

        private long m_frames;
        private double m_frameMs;
        private double m_otherMs;
        private float m_timeDilation;
        private int m_rootAgents;
        private int m_childAgents;
        private int m_objects;
        private int m_activeObjects;
        private int m_activeScripts;
        private long m_packetsReceived;
        private long m_packetsSent;
        private long m_unackedBytes;
        private long m_chatRelayedOut;
        private long m_chatRelayedIn;
        private long m_chatRelayDropped;
        private long m_soundDropped;
        private long m_epochRefused;
        private readonly long[] m_controls = new long[2 * ControlsOutcomes.Count];
        private readonly TagList[] m_controlTags = new TagList[2 * ControlsOutcomes.Count];
        private readonly long[] m_damage = new long[DamageSources];
        private readonly TagList[] m_damageTags = new TagList[DamageSources];
        private long m_deaths;
        private readonly long[] m_damageDropped = new long[Enum.GetValues(typeof(DamageDropReason)).Length];
        private readonly TagList[] m_damageDroppedTags = new TagList[Enum.GetValues(typeof(DamageDropReason)).Length];
        private readonly long[] m_provisional = new long[Enum.GetValues(typeof(ProvisionalOutcome)).Length];
        private readonly TagList[] m_provisionalTags = new TagList[Enum.GetValues(typeof(ProvisionalOutcome)).Length];
        // kind (2) x direction (2) x answer
        private readonly long[] m_authority = new long[4 * CrossingAuthorityNames.AnswerCount];
        private readonly TagList[] m_authorityTags = new TagList[4 * CrossingAuthorityNames.AnswerCount];

        public RegionMeasurements(UUID regionId, string regionName)
        {
            RegionId = regionId;
            Sampler = new SimStatsSampler(this);

            Tags = new TagList
            {
                { "halcyon.region.id", regionId.ToString() },
                { "halcyon.region.name", regionName },
            };
            RootAgentTags = With("halcyon.agent.presence", "root");
            ChildAgentTags = With("halcyon.agent.presence", "child");
            AllObjectTags = With("halcyon.object.state", "all");
            ActiveObjectTags = With("halcyon.object.state", "active");
            ReceiveTags = With("network.io.direction", "receive");
            TransmitTags = With("network.io.direction", "transmit");
            m_otherPhaseTags = With("halcyon.frame.phase", RegionMetrics.PhaseOther);

            for (int source = 0; source < DamageSources; source++)
                m_damageTags[source] = With("halcyon.damage.source", ((DamageSource)source).ToString().ToLowerInvariant());
            for (int reason = 0; reason < m_damageDroppedTags.Length; reason++)
                m_damageDroppedTags[reason] = With("halcyon.damage.drop.reason", DropReasonName((DamageDropReason)reason));
            for (int outcome = 0; outcome < m_provisionalTags.Length; outcome++)
                m_provisionalTags[outcome] = With("halcyon.provisional.outcome", CrossingAuthorityNames.Of((ProvisionalOutcome)outcome));
            for (int kind = 0; kind < 2; kind++)
                for (int direction = 0; direction < 2; direction++)
                    for (int answer = 0; answer < CrossingAuthorityNames.AnswerCount; answer++)
                    {
                        TagList tags = With("halcyon.crossing.message", CrossingAuthorityNames.Of((CrossingMessageKind)kind));
                        tags.Add("halcyon.controls.direction", direction == 0 ? "sent" : "received");
                        tags.Add("halcyon.crossing.answer", CrossingAuthorityNames.Of((CrossingAnswer)answer));
                        m_authorityTags[(kind * 2 + direction) * CrossingAuthorityNames.AnswerCount + answer] = tags;
                    }

            for (int direction = 0; direction < 2; direction++)
            {
                for (int outcome = 0; outcome < ControlsOutcomes.Count; outcome++)
                {
                    TagList tags = With("halcyon.controls.direction", direction == (int)ControlsDirection.Sent ? "sent" : "received");
                    tags.Add("halcyon.controls.outcome", ControlsOutcomes.Name((ControlsOutcome)outcome));
                    m_controlTags[direction * ControlsOutcomes.Count + outcome] = tags;
                }
            }
        }

        private TagList With(string key, string value)
        {
            TagList list = Tags;
            list.Add(key, value);
            return list;
        }

        /// <summary>How the frames' length is smoothed for <c>llGetSimStats</c>: each frame moves the figure a tenth of the way to its own, about the last second of frames at the heartbeat's rate. One writer, the frame loop.</summary>
        private const double FrameSmoothing = 0.1;

        /// <summary>The frame's length in milliseconds, smoothed (see <see cref="FrameSmoothing"/>); 0 before the first frame.</summary>
        internal double FrameMs { get { return Volatile.Read(ref m_frameMs); } }

        /// <summary>The <c>other</c> phase's length in milliseconds, smoothed the same way.</summary>
        internal double OtherMs { get { return Volatile.Read(ref m_otherMs); } }

        /// <summary>The rates <c>llGetSimStats</c> answers, made from the totals above; its first window starts when the measurements are made, with the region.</summary>
        public readonly SimStatsSampler Sampler;

        internal long Frames { get { return Volatile.Read(ref m_frames); } }
        internal float TimeDilation { get { return Volatile.Read(ref m_timeDilation); } }
        internal int RootAgents { get { return Volatile.Read(ref m_rootAgents); } }
        internal int ChildAgents { get { return Volatile.Read(ref m_childAgents); } }
        internal int Objects { get { return Volatile.Read(ref m_objects); } }
        internal int ActiveObjects { get { return Volatile.Read(ref m_activeObjects); } }
        internal int ActiveScripts { get { return Volatile.Read(ref m_activeScripts); } }
        internal long PacketsReceived { get { return Interlocked.Read(ref m_packetsReceived); } }
        internal long PacketsSent { get { return Interlocked.Read(ref m_packetsSent); } }
        internal long UnackedBytes { get { return Interlocked.Read(ref m_unackedBytes); } }
        internal long ChatRelayedOut { get { return Interlocked.Read(ref m_chatRelayedOut); } }
        internal long ChatRelayedIn { get { return Interlocked.Read(ref m_chatRelayedIn); } }
        internal long ChatRelayDropped { get { return Interlocked.Read(ref m_chatRelayDropped); } }
        internal long SoundDropped { get { return Interlocked.Read(ref m_soundDropped); } }
        internal long EpochRefused { get { return Interlocked.Read(ref m_epochRefused); } }

        /// <summary>Forwarded controls by direction and outcome (tests).</summary>
        internal long ControlsTotal(ControlsDirection direction, ControlsOutcome outcome)
        {
            return Interlocked.Read(ref m_controls[(int)direction * ControlsOutcomes.Count + (int)outcome]);
        }

        /// <summary>The totals that are not zero, with their tags made once: a series appears when its first message does.</summary>
        internal void AddControlsMeasurements(List<Measurement<long>> into)
        {
            for (int i = 0; i < m_controls.Length; i++)
            {
                long total = Interlocked.Read(ref m_controls[i]);
                if (total != 0)
                    into.Add(new Measurement<long>(total, m_controlTags[i]));
            }
        }

        private static readonly int DamageSources = Enum.GetValues(typeof(DamageSource)).Length;

        internal long Deaths { get { return Interlocked.Read(ref m_deaths); } }

        /// <summary>Damage events applied, by source (tests).</summary>
        internal long DamageTotal(DamageSource source)
        {
            return Interlocked.Read(ref m_damage[(int)source]);
        }

        internal void AddDamageMeasurements(List<Measurement<long>> into)
        {
            for (int i = 0; i < m_damage.Length; i++)
            {
                long total = Interlocked.Read(ref m_damage[i]);
                if (total != 0)
                    into.Add(new Measurement<long>(total, m_damageTags[i]));
            }
        }

        /// <summary>What became of provisional avatars, by outcome (tests).</summary>
        internal long ProvisionalTotal(ProvisionalOutcome outcome)
        {
            return Interlocked.Read(ref m_provisional[(int)outcome]);
        }

        /// <summary>Cancels and queries by kind, direction and answer (tests).</summary>
        internal long AuthorityMessagesTotal(CrossingMessageKind kind, ControlsDirection direction, CrossingAnswer answer)
        {
            return Interlocked.Read(ref m_authority[((int)kind * 2 + (int)direction) * CrossingAuthorityNames.AnswerCount + (int)answer]);
        }

        internal void AddProvisionalMeasurements(List<Measurement<long>> into)
        {
            for (int i = 0; i < m_provisional.Length; i++)
            {
                long total = Interlocked.Read(ref m_provisional[i]);
                if (total != 0)
                    into.Add(new Measurement<long>(total, m_provisionalTags[i]));
            }
        }

        internal void AddAuthorityMeasurements(List<Measurement<long>> into)
        {
            for (int i = 0; i < m_authority.Length; i++)
            {
                long total = Interlocked.Read(ref m_authority[i]);
                if (total != 0)
                    into.Add(new Measurement<long>(total, m_authorityTags[i]));
            }
        }

        /// <summary>Starts being observed: called when the scene starts.</summary>
        public void Register()
        {
            RegionMetrics.Register(this);
        }

        /// <summary>Stops being observed: called when the scene closes.</summary>
        public void Unregister()
        {
            RegionMetrics.Unregister(this);
        }

        /// <summary>Once per frame, from the heartbeat thread, which is the only writer of these fields.</summary>
        public void RecordFrame(TimeSpan frame, TimeSpan other)
        {
            Volatile.Write(ref m_frames, m_frames + 1);
            Volatile.Write(ref m_frameMs, Smooth(m_frameMs, frame.TotalMilliseconds, m_frames == 1));
            Volatile.Write(ref m_otherMs, Smooth(m_otherMs, other.TotalMilliseconds, m_frames == 1));
            try
            {
                RegionMetrics.FrameDuration.Record(frame.TotalSeconds, Tags);
                RegionMetrics.FramePhaseDuration.Record(other.TotalSeconds, m_otherPhaseTags);
            }
            catch (Exception e)
            {
                // A metrics fault must not reach the frame loop. Logged once, at debug level.
                RegionMetrics.Complain("halcyon.region.frame.duration", e);
            }
        }

        /// <summary>
        /// One phase of a crossing, after it ended (handoff brief 63). Crossings are rare, a handful a minute in a busy region, so each is one
        /// record with a tag list made here: this is not a hot path.
        /// </summary>
        private static double Smooth(double current, double sample, bool first)
        {
            return first ? sample : current + (sample - current) * FrameSmoothing;
        }

        public void RecordCrossingPhase(CrossingKind kind, CrossingPhase phase, TimeSpan duration)
        {
            try
            {
                TagList tags = Tags;
                tags.Add("halcyon.crossing.kind", CrossingNames.Of(kind));
                tags.Add("halcyon.crossing.phase", CrossingNames.Of(phase));
                RegionMetrics.CrossingPhaseDuration.Record(duration.TotalSeconds, tags);
            }
            catch (Exception e)
            {
                RegionMetrics.Complain("halcyon.region.crossing.phase.duration", e);
            }
        }

        /// <summary>A crossing that began here ended, one way or another: counted by kind, outcome and reason class, and its whole duration recorded when it is known (an object returned home has none).</summary>
        public void RecordCrossing(CrossingKind kind, CrossingOutcome outcome, CrossingReason reason, TimeSpan? total)
        {
            try
            {
                TagList counted = Tags;
                counted.Add("halcyon.crossing.kind", CrossingNames.Of(kind));
                counted.Add("halcyon.outcome", CrossingNames.Of(outcome));
                counted.Add("halcyon.crossing.reason", CrossingNames.Of(reason));
                RegionMetrics.Crossings.Add(1, counted);

                if (total.HasValue)
                {
                    TagList timed = Tags;
                    timed.Add("halcyon.crossing.kind", CrossingNames.Of(kind));
                    timed.Add("halcyon.outcome", CrossingNames.Of(outcome));
                    RegionMetrics.CrossingDuration.Record(total.Value.TotalSeconds, timed);
                }
            }
            catch (Exception e)
            {
                RegionMetrics.Complain("halcyon.region.crossings", e);
            }
        }

        public void SetTimeDilation(float value) { Volatile.Write(ref m_timeDilation, value); }
        public void SetRootAgents(int count) { Volatile.Write(ref m_rootAgents, count); }
        public void SetChildAgents(int count) { Volatile.Write(ref m_childAgents, count); }
        public void SetObjects(int count) { Volatile.Write(ref m_objects, count); }
        public void SetActiveObjects(int count) { Volatile.Write(ref m_activeObjects, count); }
        public void SetActiveScripts(int count) { Volatile.Write(ref m_activeScripts, count); }

        // The network threads. A cumulative total updated with one Interlocked add, where the per-client counters already are: never a
        // Counter.Add per packet (brief 45 decision 7).

        public void PacketReceived() { Interlocked.Increment(ref m_packetsReceived); }
        public void PacketSent() { Interlocked.Increment(ref m_packetsSent); }
        public void UnackedChanged(int delta) { Interlocked.Add(ref m_unackedBytes, delta); }

        // Chat relayed to and from the neighbouring regions (handoff brief 110): totals added with one Interlocked add per message and published by the observable counters, never a Counter.Add.

        // Forwarded controls (handoff brief 63c-2): at most 40 a second for one avatar and for a few seconds after a crossing, so one Interlocked add on a total, published by the observable counter, never a Counter.Add.

        public void ControlsCounted(ControlsDirection direction, ControlsOutcome outcome) { Interlocked.Increment(ref m_controls[(int)direction * ControlsOutcomes.Count + (int)outcome]); }
        public void EpochWasRefused() { Interlocked.Increment(ref m_epochRefused); }

        // Damage (handoff brief 123 item B6): one Interlocked add on a total for each event applied and each death, published by observable counters.
        public void DamageCounted(DamageSource source) { Interlocked.Increment(ref m_damage[(int)source]); }
        public void DeathCounted() { Interlocked.Increment(ref m_deaths); }
        public void DamageDropped(DamageDropReason reason) { Interlocked.Increment(ref m_damageDropped[(int)reason]); }

        /// <summary>Damage events dropped for a reason (tests).</summary>
        internal long DroppedTotal(DamageDropReason reason) { return Interlocked.Read(ref m_damageDropped[(int)reason]); }

        private static string DropReasonName(DamageDropReason reason)
        {
            switch (reason)
            {
                case DamageDropReason.InboxFull: return "inbox_full";
                case DamageDropReason.WaitingFull: return "waiting_full";
                case DamageDropReason.Throttled: return "throttled";
                case DamageDropReason.LogFull: return "log_full";
                default: return "target_left";
            }
        }

        internal void AddDamageDroppedMeasurements(List<Measurement<long>> into)
        {
            for (int i = 0; i < m_damageDropped.Length; i++)
            {
                long total = Interlocked.Read(ref m_damageDropped[i]);
                if (total != 0)
                    into.Add(new Measurement<long>(total, m_damageDroppedTags[i]));
            }
        }

        // The provisional root and its cancels and queries (handoff brief 63c-3): a few a crossing, one Interlocked add on a total each, published by observable counters.
        public void ProvisionalCounted(ProvisionalOutcome outcome) { Interlocked.Increment(ref m_provisional[(int)outcome]); }
        public void AuthorityMessageCounted(CrossingMessageKind kind, ControlsDirection direction, CrossingAnswer answer) { Interlocked.Increment(ref m_authority[((int)kind * 2 + (int)direction) * CrossingAuthorityNames.AnswerCount + (int)answer]); }

        /// <summary>The delay of one forwarded control that changed the keys (and of the first of a window): at most a few a crossing, so a record is fine here.</summary>
        public void RecordControlsDelay(TimeSpan delay)
        {
            try
            {
                RegionMetrics.CrossingControlsDelay.Record(delay.TotalSeconds, Tags);
            }
            catch (Exception e)
            {
                RegionMetrics.Complain("halcyon.region.crossing.controls.delay", e);
            }
        }

        public void ChatWasRelayedOut() { Interlocked.Increment(ref m_chatRelayedOut); }
        public void ChatWasRelayedIn() { Interlocked.Increment(ref m_chatRelayedIn); }
        public void ChatWasDropped() { Interlocked.Increment(ref m_chatRelayDropped); }

        /// <summary>A sound packet dropped by an object's rate limit (<see cref="SoundRateLimit"/>): one Interlocked add on a total, published by the observable counter, never a Counter.Add per sound.</summary>
        public void SoundWasDropped() { Interlocked.Increment(ref m_soundDropped); }

        /// <summary>The value a client's unacknowledged-bytes count holds once the client is closed: nothing is added to it after that.</summary>
        private const int UnackedClosed = int.MinValue;

        /// <summary>
        /// Adds to one client's unacknowledged-bytes count and, in the same step, to the region's total (which may be null), unless the
        /// client has closed. Both change together or neither does, so a client that leaves takes exactly what it owed out of the total.
        /// </summary>
        public static void AddUnacked(RegionMeasurements total, ref int clientBytes, int delta)
        {
            while (true)
            {
                int current = Volatile.Read(ref clientBytes);
                if (current == UnackedClosed)
                    return;

                if (Interlocked.CompareExchange(ref clientBytes, current + delta, current) == current)
                {
                    total?.UnackedChanged(delta);
                    return;
                }
            }
        }

        /// <summary>Closes one client's count: what it still owed leaves the region's total, and nothing is added to either afterwards.</summary>
        public static void CloseUnacked(RegionMeasurements total, ref int clientBytes)
        {
            int owed = Interlocked.Exchange(ref clientBytes, UnackedClosed);
            if (owed != UnackedClosed)
                total?.UnackedChanged(-owed);
        }
    }
}
