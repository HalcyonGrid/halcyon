using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The region left's side of what reaches a crossed script (handoff brief 109 Part 2, ADR 0045 point 8): a forwarding entry for each script that was unloaded because its object crossed to a region that acknowledged
    /// forwarding, for <see cref="ScriptForwarding.ForwardingSeconds"/> (the time an <c>llHTTPRequest</c> is waited for). Every event that reaches the script while the entry lives is numbered from 1 within the crossing and sent, in
    /// that order, to the region entered: one message at a time for each script, so that they cannot arrive out of order, and no more than <see cref="MaxQueued"/> waiting. The first answer that is not <c>200</c> or
    /// <c>409</c> (a duplicate) ends the entry: the region entered is not there, or does not want them, and the events are dropped as they were before. Nothing is retried.
    /// </summary>
    public sealed class ScriptEventForwarder
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Sends one message to the region the crossing entered and answers with its status and the one word of its answer, or 0 for no answer.</summary>
        public delegate Task<(int Status, string Word)> SendDelegate(ScriptCrossing crossing, ScriptEventsForwardMessage message);

        /// <summary>The most scripts a region forwards for at once. Over that, a script's events are dropped as they were.</summary>
        public const int MaxEntries = 256;

        /// <summary>The most events one script has waiting to be sent: the region entered answers within milliseconds, so more than this is a flood.</summary>
        public const int MaxQueued = 64;

        /// <summary>The most events forwarded for one script in one crossing.</summary>
        public const int MaxEventsPerEntry = 512;

        /// <summary>A message is cut here, so that it is under <see cref="Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.ScriptEventsBytes"/> with room to spare.</summary>
        private const int MaxMessageBytes = 192 * 1024;

        private sealed class Entry
        {
            public ScriptCrossing Crossing;
            public long ExpiresAt;
            public uint NextSequence = 1;
            public int Total;
            public readonly Queue<ForwardedScriptEvent> Queue = new Queue<ForwardedScriptEvent>();
            public bool Sending;
            public bool Ended;
            public TaskCompletionSource<bool> Idle = Completed();
        }

        private readonly Dictionary<UUID, Entry> _entries = new Dictionary<UUID, Entry>();
        private readonly Func<long> _clock;

        /// <summary>How a message gets to the region entered. The scene sets it to its interregion comms.</summary>
        public SendDelegate Transport { get; set; }

        /// <param name="clockMilliseconds">A clock in milliseconds that only has to run on; null for the process's own (<see cref="Environment.TickCount64"/>).</param>
        public ScriptEventForwarder(Func<long> clockMilliseconds = null)
        {
            _clock = clockMilliseconds ?? (() => Environment.TickCount64);
        }

        private static TaskCompletionSource<bool> Completed()
        {
            TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            done.SetResult(true);
            return done;
        }

        /// <summary>The scripts the region forwards for now.</summary>
        public int Count
        {
            get
            {
                lock (_entries)
                {
                    Sweep();
                    return _entries.Count;
                }
            }
        }

        /// <summary>
        /// Starts forwarding for a script that was unloaded because its object crossed to a region that acknowledged the crossing. A script that has an entry already has it replaced. False when the region forwards for
        /// <see cref="MaxEntries"/> scripts already: this script's events are dropped.
        /// </summary>
        public bool Begin(UUID item, ScriptCrossing crossing)
        {
            lock (_entries)
            {
                Sweep();
                if (_entries.TryGetValue(item, out Entry existing))
                    End(item, existing);
                if (_entries.Count >= MaxEntries)
                    return false;

                _entries[item] = new Entry { Crossing = crossing, ExpiresAt = _clock() + ScriptForwarding.ForwardingSeconds * 1000L };
                return true;
            }
        }

        /// <summary>Whether what reaches the script goes to the region entered now.</summary>
        public bool IsForwarding(UUID item)
        {
            lock (_entries)
                return Live(item, out Entry _);
        }

        /// <summary>
        /// Gives an event that reached the script to the region entered. False when the script has no entry (the caller defers or drops the event, as it did). True when the entry has it, which includes an event that is
        /// dropped for being too big or for the queue being full: the caller must not keep it too.
        /// </summary>
        public bool TryForward(UUID item, byte[] serializedEvent)
        {
            lock (_entries)
            {
                if (!Live(item, out Entry entry))
                    return false;

                if (serializedEvent == null || serializedEvent.Length == 0 || serializedEvent.Length > ScriptForwarding.MaxEventBytes || entry.Queue.Count >= MaxQueued || entry.Total >= MaxEventsPerEntry)
                    return true;

                entry.Queue.Enqueue(new ForwardedScriptEvent { Sequence = entry.NextSequence++, Event = serializedEvent });
                entry.Total++;
                if (!entry.Sending)
                {
                    entry.Sending = true;
                    entry.Idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = Task.Run(() => PumpAsync(item, entry));
                }

                return true;
            }
        }

        /// <summary>The script is here again (its object came back, or the crossing failed): what reaches it is its own. What was queued is not sent.</summary>
        public void Remove(UUID item)
        {
            lock (_entries)
            {
                if (_entries.TryGetValue(item, out Entry entry))
                    End(item, entry);
            }
        }

        /// <summary>For tests: completes when nothing is waiting to be sent for the script and nothing is being sent.</summary>
        public Task WhenIdle(UUID item)
        {
            lock (_entries)
                return _entries.TryGetValue(item, out Entry entry) ? entry.Idle.Task : Task.CompletedTask;
        }

        private bool Live(UUID item, out Entry entry)
        {
            if (_entries.TryGetValue(item, out entry))
            {
                if (_clock() < entry.ExpiresAt)
                    return true;
                End(item, entry);
            }

            entry = null;
            return false;
        }

        private void End(UUID item, Entry entry)
        {
            entry.Ended = true;
            entry.Queue.Clear();
            if (_entries.TryGetValue(item, out Entry current) && ReferenceEquals(current, entry))
                _entries.Remove(item);
        }

        private void Sweep()
        {
            long now = _clock();
            List<KeyValuePair<UUID, Entry>> expired = null;
            foreach (KeyValuePair<UUID, Entry> pair in _entries)
            {
                if (now >= pair.Value.ExpiresAt)
                    (expired ??= new List<KeyValuePair<UUID, Entry>>()).Add(pair);
            }

            if (expired != null)
            {
                foreach (KeyValuePair<UUID, Entry> pair in expired)
                    End(pair.Key, pair.Value);
            }
        }

        private async Task PumpAsync(UUID item, Entry entry)
        {
            while (true)
            {
                ScriptEventsForwardMessage message = new ScriptEventsForwardMessage { Crossing = entry.Crossing.CrossingId, Item = item.Guid, Events = new List<ForwardedScriptEvent>() };
                lock (_entries)
                {
                    int bytes = 0;
                    while (!entry.Ended && entry.Queue.Count > 0 && message.Events.Count < ScriptForwarding.MaxEventsPerMessage && (message.Events.Count == 0 || bytes + entry.Queue.Peek().Event.Length <= MaxMessageBytes))
                    {
                        ForwardedScriptEvent next = entry.Queue.Dequeue();
                        bytes += next.Event.Length;
                        message.Events.Add(next);
                    }

                    if (message.Events.Count == 0)
                    {
                        entry.Sending = false;
                        entry.Idle.TrySetResult(true);
                        return;
                    }
                }

                int status;
                try
                {
                    SendDelegate transport = Transport;
                    status = transport == null ? 0 : (await transport(entry.Crossing, message).ConfigureAwait(false)).Status;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    status = 0;
                }

                if (status == 200 || status == 409)
                    continue;

                lock (_entries)
                {
                    End(item, entry);
                    entry.Sending = false;
                    entry.Idle.TrySetResult(true);
                }

                if (m_log.IsDebugEnabled)
                    m_log.DebugFormat("[CROSSING]: forwarding the events of script {0} to its object's region {1} ended: the answer was {2} (the rest are dropped)", item, entry.Crossing.Target?.RegionHandle, status);
                return;
            }
        }
    }
}
