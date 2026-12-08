using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What became of one forwarded message of a crossed script's events (handoff brief 109 Part 2): the status and the one word the endpoint answers with (<see cref="ScriptForwardOutcomes"/>). The sender goes on after
    /// <see cref="Taken"/> and <see cref="Stale"/> and stops forwarding for the script after any other answer.
    /// </summary>
    public enum ScriptForwardOutcome
    {
        /// <summary>At least one event was new and was posted to the script engine (<c>200</c>).</summary>
        Taken,
        /// <summary>Every event was already taken or older than the last that was (<c>409</c>): a duplicate, or one that came late.</summary>
        Stale,
        /// <summary>The region holds no window for this script (<c>404</c>): it never took the script's crossing, the window is over, or the item is not one of a crossed object's scripts.</summary>
        UnknownCrossing,
        /// <summary>The window is another crossing's or another object's (<c>403</c>).</summary>
        Refused,
        /// <summary>The script has taken as many events as one crossing allows (<c>429</c>).</summary>
        Full,
        /// <summary>The body is not a message this region takes (<c>400</c>).</summary>
        Malformed,
        /// <summary>The body is over the bound (<c>413</c>); it was not read.</summary>
        TooLarge,
        /// <summary>The grid key is missing or wrong (<c>401</c>); the body was not read.</summary>
        BadKey,
        /// <summary>The region is not one of this process (<c>421</c>).</summary>
        NotHere,
        /// <summary>This region failed in taking a message that read well (<c>500</c>).</summary>
        Failed,
    }

    /// <summary>The status and the one fixed word of each answer of the script events endpoint: nothing of a message is ever in an answer.</summary>
    public static class ScriptForwardOutcomes
    {
        public static int StatusOf(ScriptForwardOutcome outcome)
        {
            switch (outcome)
            {
                case ScriptForwardOutcome.Taken: return 200;
                case ScriptForwardOutcome.Stale: return 409;
                case ScriptForwardOutcome.UnknownCrossing: return 404;
                case ScriptForwardOutcome.Refused: return 403;
                case ScriptForwardOutcome.Full: return 429;
                case ScriptForwardOutcome.Malformed: return 400;
                case ScriptForwardOutcome.TooLarge: return 413;
                case ScriptForwardOutcome.BadKey: return 401;
                case ScriptForwardOutcome.NotHere: return 421;
                default: return 500;
            }
        }

        public static string WordOf(ScriptForwardOutcome outcome)
        {
            switch (outcome)
            {
                case ScriptForwardOutcome.Taken: return "taken";
                case ScriptForwardOutcome.Stale: return "stale";
                case ScriptForwardOutcome.UnknownCrossing: return "unknown";
                case ScriptForwardOutcome.Refused: return "refused";
                case ScriptForwardOutcome.Full: return "full";
                case ScriptForwardOutcome.Malformed: return "malformed";
                case ScriptForwardOutcome.TooLarge: return "Too large";
                case ScriptForwardOutcome.BadKey: return "Untrusted";
                case ScriptForwardOutcome.NotHere: return "Not here";
                default: return "Error";
            }
        }
    }

    /// <summary>
    /// The region entered's record of the crossings it acknowledged (handoff brief 109 Part 2, ADR 0045 point 8): one window for each script of an object that crossed in, holding the object, the crossing's identifier
    /// (the post's nonce) and how far the script's sequence has got. A forwarded message is taken only for a script that has a window, with the crossing and the object the window names; each event is posted at most once and
    /// never behind a higher one. A window lasts <see cref="Seconds"/> from the acceptance (the region left forwards for a minute from its own unload, which is after the acceptance by the time its riders took) and a
    /// region holds at most <see cref="MaxItems"/> of them: over that a crossing is taken and not acknowledged, so nothing is forwarded for it, as for a region of the previous minor.
    /// </summary>
    public sealed class ScriptForwardWindows
    {
        /// <summary>How long a window is open: a minute of forwarding, and the time the region left waits for the riders of a vehicle before it unloads the scripts.</summary>
        public const int Seconds = 180;

        /// <summary>The most windows (scripts) a region holds at once.</summary>
        public const int MaxItems = 1024;

        /// <summary>The most events one script takes in one crossing: a script that is forwarded more than this in a minute is flooding, and the rest is dropped.</summary>
        public const int MaxEventsPerItem = 512;

        /// <summary>The most crossings a script's window holds at once (a script that crosses again and again within the minutes its first regions forward for it): the oldest is dropped past that.</summary>
        public const int MaxCrossingsPerItem = 4;

        /// <summary>One crossing's record: the object it was of, how far its sequence has got and when it ends.</summary>
        private sealed class Crossing
        {
            public UUID Object;
            public long Id;
            public long ExpiresAt;
            public uint Last;
            public int Taken;
        }

        /// <summary>A script's window: a record for each crossing the script came in by that is still open (each region that sends on has its own), and whether the script has left again.</summary>
        private sealed class Window
        {
            public readonly List<Crossing> Crossings = new List<Crossing>();
            public bool Left;
        }

        private readonly Dictionary<UUID, Window> _windows = new Dictionary<UUID, Window>();
        private readonly Func<long> _clock;

        /// <param name="clockMilliseconds">A clock in milliseconds that only has to run on; null for the process's own (<see cref="Environment.TickCount64"/>).</param>
        public ScriptForwardWindows(Func<long> clockMilliseconds = null)
        {
            _clock = clockMilliseconds ?? (() => Environment.TickCount64);
        }

        /// <summary>The scripts that have a window open.</summary>
        public int Count
        {
            get
            {
                lock (_windows)
                {
                    Sweep();
                    return _windows.Count;
                }
            }
        }

        /// <summary>
        /// Opens a window for each script of the object that has crossed in, under this crossing, and the script is arriving. A script that has a window already (the same object crossed again, or crossed back) keeps the
        /// crossings it has that are still open, each with its own sequence (the region that sent on for the earlier crossing goes on doing so for its minute: the script may have crossed on and come back), and the same
        /// crossing again starts its sequence again. False, and nothing opened, when the region would hold more than <see cref="MaxItems"/>: the crossing is then not acknowledged.
        /// </summary>
        public bool Open(UUID objectId, long crossingId, IEnumerable<UUID> items)
        {
            List<UUID> scripts = items.Distinct().ToList();
            lock (_windows)
            {
                Sweep();
                int added = scripts.Count(item => !_windows.ContainsKey(item));
                if (_windows.Count + added > MaxItems)
                    return false;

                long expires = _clock() + Seconds * 1000L;
                foreach (UUID item in scripts)
                {
                    if (!_windows.TryGetValue(item, out Window window))
                        _windows[item] = window = new Window();
                    window.Crossings.RemoveAll(c => c.Object == objectId && c.Id == crossingId);
                    window.Crossings.Add(new Crossing { Object = objectId, Id = crossingId, ExpiresAt = expires });
                    while (window.Crossings.Count > MaxCrossingsPerItem)
                        window.Crossings.RemoveAt(0);
                    window.Left = false;
                }

                return true;
            }
        }

        /// <summary>
        /// Takes the events of one message for the script <paramref name="item"/> of the crossing <paramref name="crossingId"/> of the object <paramref name="objectId"/>, and gives each new one to <paramref name="deliver"/> in the order
        /// it is listed. An event whose sequence is not higher than the last taken is skipped (a duplicate, or one that came behind a later one, which is never posted behind it); a gap is not waited for. The delivery of
        /// the events of one script is done one message at a time, so that the order is the order of the sequence.
        /// </summary>
        public ScriptForwardOutcome Take(UUID objectId, UUID item, long crossingId, IReadOnlyList<ForwardedScriptEvent> events, Func<byte[], bool> deliver)
        {
            lock (_windows)
            {
                if (!_windows.TryGetValue(item, out Window window))
                    return ScriptForwardOutcome.UnknownCrossing;

                SweepWindow(item, window);
                if (window.Crossings.Count == 0)
                {
                    _windows.Remove(item);
                    return ScriptForwardOutcome.UnknownCrossing;
                }

                Crossing crossing = window.Crossings.FirstOrDefault(c => c.Object == objectId && c.Id == crossingId);
                if (crossing == null)
                    return ScriptForwardOutcome.Refused;

                int taken = 0;
                bool full = false;
                foreach (ForwardedScriptEvent forwarded in events)
                {
                    if (forwarded.Sequence <= crossing.Last)
                        continue;

                    if (crossing.Taken >= MaxEventsPerItem)
                    {
                        full = true;
                        break;
                    }

                    crossing.Last = forwarded.Sequence;
                    crossing.Taken++;
                    taken++;
                    deliver(forwarded.Event);
                }

                return taken > 0 ? ScriptForwardOutcome.Taken : full ? ScriptForwardOutcome.Full : ScriptForwardOutcome.Stale;
            }
        }

        /// <summary>Whether the region holds a live window for the script: it is on its way here, or has come, from the region that sends on what reaches it (or has gone on, and the region relays what is sent on for it).</summary>
        public bool IsOpen(UUID item)
        {
            lock (_windows)
            {
                if (!_windows.TryGetValue(item, out Window window))
                    return false;
                SweepWindow(item, window);
                if (window.Crossings.Count > 0)
                    return true;
                _windows.Remove(item);
                return false;
            }
        }

        /// <summary>Whether the script is on its way here or is here: the window is open and the script has not left again. What reaches such a script waits for it to load.</summary>
        public bool IsArriving(UUID item)
        {
            return IsOpen(item) && !HasLeft(item);
        }

        /// <summary>The script has left this region again (it crossed on): the window stays open for its time, so that this region relays what the region it came from sends on, but the script is no longer arriving.</summary>
        public void MarkLeft(UUID item)
        {
            lock (_windows)
            {
                if (_windows.TryGetValue(item, out Window window))
                    window.Left = true;
            }
        }

        /// <summary>Whether the script has a window and has left again.</summary>
        public bool HasLeft(UUID item)
        {
            lock (_windows)
                return _windows.TryGetValue(item, out Window window) && window.Left;
        }

        /// <summary>The script is gone from this region (or has nothing to relay): what is sent on for it is no longer taken here.</summary>
        public void Remove(UUID item)
        {
            lock (_windows)
                _windows.Remove(item);
        }

        private void SweepWindow(UUID item, Window window)
        {
            long now = _clock();
            window.Crossings.RemoveAll(c => now >= c.ExpiresAt);
        }

        private void Sweep()
        {
            List<UUID> expired = null;
            foreach (KeyValuePair<UUID, Window> pair in _windows)
            {
                SweepWindow(pair.Key, pair.Value);
                if (pair.Value.Crossings.Count == 0)
                    (expired ??= new List<UUID>()).Add(pair.Key);
            }

            if (expired != null)
            {
                foreach (UUID item in expired)
                    _windows.Remove(item);
            }
        }
    }
}
