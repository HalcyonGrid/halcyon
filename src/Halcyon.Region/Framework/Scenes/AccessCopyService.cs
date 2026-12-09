using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.Chat;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using log4net;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The copy of a neighbour's access data moves (ADR 0050 point 4, handoff brief 63d-c stage C3), on the grid-key channel between regions at <see cref="AccessCopy.Path"/>.
    /// <list type="bullet">
    /// <item>As the owner of the land, this region sends each of its eight neighbours the snapshot of the band that faces it (<c>PUT</c>): when the neighbour comes up, and when anything the snapshot holds changes, gathered for
    /// <see cref="AccessCopy.GatherMilliseconds"/> (the first change is sent at once, then no more than one a second). An entry that merely expires is not a change: the holder compares the time itself. Whatever calls
    /// <see cref="Changed"/> says only that something may have changed; the timer builds the snapshot again, and sends when it differs.</item>
    /// <item>As the holder, this region asks each neighbour every <see cref="AccessCopy.CheckSeconds"/> seconds for the version it holds (<c>GET</c> with the version): "the same" (204) confirms the copy, anything else is the
    /// owner's snapshot of that moment and is taken whatever its number. A copy not confirmed for <see cref="AccessCopy.ExpirySeconds"/> is gone (<see cref="AccessCopies"/>).</item>
    /// <item>A neighbour that answers 404 is a build with no such route: nothing more is sent to it, and its copy is dropped, until it comes up again. A neighbour that goes down loses its copy and its state at once.</item>
    /// </list>
    /// The route's checks come in the order of the chat relay's: the grid key from the headers before the body is read (401), the body bound unread (413), the body read (400), the sender a neighbour (403) the grid has
    /// registered (403, or 429 when the lookups of unknown senders are over budget), no more than <see cref="AccessCopy.InboundBurst"/> calls at once from one sender (429). Nothing here is stored, and nothing logged
    /// carries an id from the lists: handles, statuses and counts only (AGENTS.md rule 14).
    /// </summary>
    public sealed class AccessCopyService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>What one neighbour of this region is to the service: the address, what was sent to it, when.</summary>
        private sealed class Neighbour
        {
            public readonly object Gate = new object();
            public ulong Handle;
            public SimpleRegionInfo Info;
            public int FacingX;     // from this region to the neighbour
            public int FacingY;

            // as the owner
            public AccessSnapshot Current;      // the snapshot of the land as it was last looked at, with its version
            public bool Pending;                // Current is not yet with the neighbour
            public bool Rebuild = true;         // something may have changed since Current was made
            public long LastScanAt;
            public long LastPushAt = long.MinValue / 2;
            public bool OverBoundLogged;

            // as the holder
            public long CheckedAt;

            // both
            public bool NoRoute;
        }

        private readonly Scene m_scene;
        private readonly object m_lock = new object();
        private readonly Dictionary<ulong, Neighbour> m_neighbours = new Dictionary<ulong, Neighbour>();
        private readonly Dictionary<ulong, ChatRelayBucket> m_senders = new Dictionary<ulong, ChatRelayBucket>();
        private ChatRelayBucket m_lookups;
        private readonly SemaphoreSlim m_stepping = new SemaphoreSlim(1, 1);
        private SurroundingRegionManager m_manager;
        private EstateSettings m_hookedEstate;
        private EventManager m_hookedEvents;
        private Timer m_timer;
        private bool m_open;
        private bool m_timerEnabled = true;
        private int m_changed;
        private long m_sequence;
        private long m_pushesSent, m_checksSent, m_pushesTaken, m_pushesDropped;

        public AccessCopyService(Scene scene)
        {
            m_scene = scene;
            UtcNow = () => DateTime.UtcNow;
            BoundBytes = InterregionBounds.AccessCopyBytes;
        }

        /// <summary>The wall clock the snapshots are made at, which only a test sets (an entry's expiry).</summary>
        public Func<DateTime> UtcNow { get; set; }

        /// <summary>The most bytes of a snapshot this region sends (and answers a check with): <see cref="InterregionBounds.AccessCopyBytes"/>, which a test lowers.</summary>
        public long BoundBytes { get; set; }

        public long PushesSent { get { return Interlocked.Read(ref m_pushesSent); } }

        public long ChecksSent { get { return Interlocked.Read(ref m_checksSent); } }

        public long PushesTaken { get { return Interlocked.Read(ref m_pushesTaken); } }

        public long PushesDropped { get { return Interlocked.Read(ref m_pushesDropped); } }

        /// <summary>Whether the region's own timer runs the steps (on by default; a test turns it off and calls <see cref="PumpAsync"/> itself).</summary>
        public bool TimerEnabled
        {
            get { lock (m_lock) return m_timerEnabled; }
            set
            {
                lock (m_lock)
                {
                    m_timerEnabled = value;
                    StartOrStopTimer();
                }
            }
        }

        // ---- opening and closing

        /// <summary>The region has its neighbours' manager: the route is there, the events are heard, the timer runs.</summary>
        public void Open(SurroundingRegionManager manager)
        {
            lock (m_lock)
            {
                if (m_open)
                    return;
                m_open = true;
                m_manager = manager;
                m_lookups = new ChatRelayBucket(AccessCopy.UnknownSenderLookupsPerSecond, AccessCopy.UnknownSenderLookupsPerSecond, m_scene.AccessCopies.NowMilliseconds);

                IHttpServer http = m_scene.CommsManager.HttpServer;
                http.AddStreamHandler(new BufferStreamHandler("PUT", AccessCopy.Path, (BufferStreamMethod)HandlePut));
                http.AddStreamHandler(new BufferStreamHandler("GET", AccessCopy.Path, (BufferStreamMethod)HandleGet));

                manager.OnNeighborStateChange += NeighbourChanged;
                m_hookedEvents = m_scene.EventManager;
                m_hookedEvents.OnLandObjectAdded += LandAdded;
                m_hookedEvents.OnLandObjectRemoved += LandRemoved;
                HookEstate();
                StartOrStopTimer();
            }
        }

        /// <summary>The region is closing: the route and the timer are gone, and nothing keeps this service, and so the scene, in memory.</summary>
        public void Close()
        {
            lock (m_lock)
            {
                if (!m_open)
                    return;
                m_open = false;
                StartOrStopTimer();

                m_scene.CommsManager.HttpServer.RemoveStreamHandler("PUT", AccessCopy.Path);
                m_scene.CommsManager.HttpServer.RemoveStreamHandler("GET", AccessCopy.Path);

                if (m_manager != null)
                    m_manager.OnNeighborStateChange -= NeighbourChanged;
                if (m_hookedEvents != null)
                {
                    m_hookedEvents.OnLandObjectAdded -= LandAdded;
                    m_hookedEvents.OnLandObjectRemoved -= LandRemoved;
                }
                if (m_hookedEstate != null)
                    m_hookedEstate.OnSave -= EstateSaved;
                m_manager = null;
                m_hookedEvents = null;
                m_hookedEstate = null;
                m_neighbours.Clear();
                m_senders.Clear();
            }
        }

        private void StartOrStopTimer()
        {
            bool wanted = m_open && m_timerEnabled;
            if (wanted && m_timer == null)
                m_timer = new Timer(OnTimer, null, AccessCopy.StepMilliseconds, AccessCopy.StepMilliseconds);
            else if (!wanted && m_timer != null)
            {
                m_timer.Dispose();
                m_timer = null;
            }
        }

        private async void OnTimer(object state)
        {
            try
            {
                await PumpAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ACCESS COPY]: A step of the copies of region {0} failed ({1})", m_scene.RegionInfo.RegionHandle, e.GetType().Name);
            }
        }

        // ---- what is changed

        /// <summary>
        /// Something the snapshots hold may have changed: a parcel, an estate list, the blacklist, the ground, the entry flags. Costs nothing but a flag; the next step builds the snapshots again, and sends those that
        /// differ. Safe to call from anywhere, under any lock.
        /// </summary>
        public void Changed()
        {
            Volatile.Write(ref m_changed, 1);
        }

        private void LandAdded(ILandObject parcel) { Changed(); }

        private void LandRemoved(UUID globalId) { Changed(); }

        private void EstateSaved(EstateSettings estate, uint listsToSave) { Changed(); }

        /// <summary>The estate's settings are held by the region's info, which a reload replaces: the event is followed to the new one.</summary>
        private void HookEstate()
        {
            EstateSettings estate = m_scene.RegionInfo?.EstateSettings;
            lock (m_lock)
            {
                if (ReferenceEquals(estate, m_hookedEstate))
                    return;
                if (m_hookedEstate != null)
                    m_hookedEstate.OnSave -= EstateSaved;
                m_hookedEstate = estate;
                if (estate != null)
                    estate.OnSave += EstateSaved;
            }
            Changed();
        }

        private void NeighbourChanged(SimpleRegionInfo neighbour, NeighborStateChangeType change)
        {
            if (change == NeighborStateChangeType.NeighborPing)
                return;

            ulong handle = neighbour.RegionHandle;
            lock (m_lock)
            {
                if (!m_open)
                    return;
                if (change == NeighborStateChangeType.NeighborDown)
                    m_neighbours.Remove(handle);
                else if (TryFacing(handle, out int facingX, out int facingY))
                    m_neighbours[handle] = NewNeighbour(handle, neighbour, facingX, facingY);
            }

            // a neighbour that is down has no copy to give: nobody rides along towards it
            if (change == NeighborStateChangeType.NeighborDown)
                m_scene.AccessCopies.Drop(handle);
        }

        private Neighbour NewNeighbour(ulong handle, SimpleRegionInfo info, int facingX, int facingY)
        {
            long now = m_scene.AccessCopies.NowMilliseconds;
            return new Neighbour { Handle = handle, Info = info, FacingX = facingX, FacingY = facingY, CheckedAt = now, LastScanAt = now };
        }

        // ---- the step

        /// <summary>
        /// One step of the region's timer: the neighbours the manager knows (the eight next to this region), what is due to each is sent, and what is asked is answered. A step that is still running when the next is
        /// due is not run twice.
        /// </summary>
        public async Task PumpAsync()
        {
            if (!await m_stepping.WaitAsync(0).ConfigureAwait(false))
                return;
            try
            {
                HookEstate();
                long now = m_scene.AccessCopies.NowMilliseconds;
                m_scene.AccessCopies.ExpireStale();

                bool changed = Interlocked.Exchange(ref m_changed, 0) != 0;
                List<Neighbour> due = Neighbours(now);
                if (changed)
                {
                    foreach (Neighbour neighbour in due)
                    {
                        lock (neighbour.Gate)
                            neighbour.Rebuild = true;
                    }
                }

                await Task.WhenAll(due.Select(n => StepAsync(n, now))).ConfigureAwait(false);
            }
            finally
            {
                m_stepping.Release();
            }
        }

        /// <summary>The neighbours next to this region that the manager knows, each with its state (made when it is first seen), and none for one that is gone.</summary>
        private List<Neighbour> Neighbours(long now)
        {
            SurroundingRegionManager manager;
            lock (m_lock)
                manager = m_manager;
            List<Neighbour> found = new List<Neighbour>(8);
            if (manager == null)
                return found;

            HashSet<ulong> known = new HashSet<ulong>();
            lock (m_lock)
            {
                if (!m_open)
                    return found;
                foreach (KnownNeighborRegion neighbour in manager.GetNeighborsSnapshot())
                {
                    ulong handle = neighbour.RegionInfo.RegionHandle;
                    if (!TryFacing(handle, out int facingX, out int facingY))
                        continue;
                    known.Add(handle);
                    if (!m_neighbours.TryGetValue(handle, out Neighbour state))
                        m_neighbours[handle] = state = NewNeighbour(handle, neighbour.RegionInfo, facingX, facingY);
                    state.Info = neighbour.RegionInfo;
                    found.Add(state);
                }

                foreach (ulong gone in m_neighbours.Keys.Where(h => !known.Contains(h)).ToList())
                    m_neighbours.Remove(gone);
            }
            return found;
        }

        private async Task StepAsync(Neighbour neighbour, long now)
        {
            try
            {
                if (neighbour.NoRoute)
                    return;

                byte[] push = null;
                long pushedSequence = 0;
                lock (neighbour.Gate)
                {
                    if (neighbour.Rebuild || neighbour.Current == null)
                    {
                        // a change is held back until the gathering second since the last push is over; the first one after a quiet time goes at once
                        bool gathering = neighbour.Current != null && now - neighbour.LastPushAt < AccessCopy.GatherMilliseconds;
                        if (!gathering)
                            Refresh(neighbour, now);
                    }
                    else if (now - neighbour.LastScanAt >= AccessCopy.CheckSeconds * 1000L)
                        Refresh(neighbour, now);   // the safety net: a change nothing told this region of

                    if (neighbour.Pending && now - neighbour.LastPushAt >= AccessCopy.GatherMilliseconds)
                    {
                        AccessSnapshot snapshot = neighbour.Current;
                        byte[] body = AccessCopyWire.Write(snapshot);
                        if (body.Length > BoundBytes)
                        {
                            neighbour.Pending = false;
                            LogOverBound(neighbour);
                        }
                        else
                        {
                            neighbour.OverBoundLogged = false;
                            neighbour.LastPushAt = now;
                            push = body;
                            pushedSequence = snapshot.Sequence;
                        }
                    }
                }

                if (push != null)
                    await PushAsync(neighbour, push, pushedSequence).ConfigureAwait(false);

                if (!neighbour.NoRoute && now - CheckReference(neighbour) >= AccessCopy.CheckSeconds * 1000L)
                    await CheckAsync(neighbour, now).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ACCESS COPY]: A step towards region {0} failed ({1})", neighbour.Handle, e.GetType().Name);
            }
        }

        /// <summary>Looks at the land again, and when what the snapshot holds differs from the one last made, makes the next version and marks it as not yet sent. Called under the neighbour's gate.</summary>
        private void Refresh(Neighbour neighbour, long now)
        {
            DateTime nowUtc = UtcNow();
            AccessSnapshot fresh = m_scene.BuildAccessSnapshot(neighbour.FacingX, neighbour.FacingY, 0, RideAlong.Reach, m_scene.AccessStartedUtcTicks, nowUtc);
            neighbour.Rebuild = false;
            neighbour.LastScanAt = now;
            if (neighbour.Current != null && neighbour.Current.SameContentAs(fresh, nowUtc))
                return;

            neighbour.Current = fresh.WithSequence(Interlocked.Increment(ref m_sequence));
            neighbour.Pending = true;
        }

        private void LogOverBound(Neighbour neighbour)
        {
            if (neighbour.OverBoundLogged)
                return;
            neighbour.OverBoundLogged = true;
            m_log.WarnFormat("[ACCESS COPY]: The snapshot of the land for region {0} is over the bound of {1} bytes: it is not sent, and nobody rides along towards that region until it fits", neighbour.Handle, BoundBytes);
        }

        private long CheckReference(Neighbour neighbour)
        {
            return m_scene.AccessCopies.TryGetConfirmedAt(neighbour.Handle, out long confirmedAt) ? Math.Max(confirmedAt, neighbour.CheckedAt) : neighbour.CheckedAt;
        }

        // ---- the owner pushes

        private async Task PushAsync(Neighbour neighbour, byte[] body, long sequence)
        {
            Interlocked.Increment(ref m_pushesSent);
            (int status, _) = await SendAsync(HttpMethod.Put, neighbour.Info, AccessCopy.Path, body).ConfigureAwait(false);

            lock (neighbour.Gate)
            {
                if (status == 200)
                {
                    // delivered, unless the land changed again while it was on its way: then the newer is still to go
                    if (neighbour.Current != null && neighbour.Current.Sequence == sequence)
                        neighbour.Pending = false;
                }
                else if (status == 404)
                    LoseRoute(neighbour);
                else if (status != 429)
                {
                    // the neighbour did not take it (down, or in trouble): its own check, every ten seconds, recovers the copy, and its coming up sends it again
                    if (neighbour.Current != null && neighbour.Current.Sequence == sequence)
                        neighbour.Pending = false;
                    m_log.DebugFormat("[ACCESS COPY]: A push to region {0} was answered {1}", neighbour.Handle, status);
                }
            }
        }

        /// <summary>The neighbour has no route for the copy (a region of the previous minor): left alone until it comes up again.</summary>
        private void LoseRoute(Neighbour neighbour)
        {
            bool first = !neighbour.NoRoute;
            neighbour.NoRoute = true;
            neighbour.Pending = false;
            m_scene.AccessCopies.Drop(neighbour.Handle);
            if (first)
                m_log.WarnFormat("[ACCESS COPY]: Region {0} has no route for the copy of the land (a region of the previous minor): nothing more is sent to it until it comes up again", neighbour.Handle);
        }

        // ---- the holder asks

        private async Task CheckAsync(Neighbour neighbour, long now)
        {
            neighbour.CheckedAt = now;
            m_scene.AccessCopies.TryGetVersion(neighbour.Handle, out long started, out long sequence);
            Interlocked.Increment(ref m_checksSent);

            string path = AccessCopy.Path + "/" + m_scene.RegionInfo.RegionHandle + "/" + started + "/" + sequence;
            (int status, byte[] body) = await SendAsync(HttpMethod.Get, neighbour.Info, path, null).ConfigureAwait(false);
            switch (status)
            {
                case 204:
                    m_scene.AccessCopies.Confirm(neighbour.Handle, started, sequence);
                    break;
                case 200:
                    if (body != null && AccessCopyWire.TryRead(body, out AccessSnapshot snapshot, out _) && snapshot.RegionHandle == neighbour.Handle
                        && snapshot.FacingX == -neighbour.FacingX && snapshot.FacingY == -neighbour.FacingY)
                        m_scene.AccessCopies.Set(neighbour.Handle, snapshot);
                    break;
                case 404:
                    lock (neighbour.Gate)
                        LoseRoute(neighbour);
                    break;
                default:
                    m_log.DebugFormat("[ACCESS COPY]: A check of region {0} was answered {1}", neighbour.Handle, status);
                    break;
            }
        }

        private async Task<(int Status, byte[] Body)> SendAsync(HttpMethod method, SimpleRegionInfo to, string path, byte[] body)
        {
            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(AccessCopy.RequestTimeoutMilliseconds))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(method, to.InsecurePublicHTTPServerURI + path, m_scene.GridSendKey))
                {
                    if (body != null)
                    {
                        request.Content = new ByteArrayContent(body);
                        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    }

                    // A status that is not a success is an answer like any other: the caller reads it.
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if (status != 200)
                            return (status, null);
                        return (status, await ReadBounded(response, cancel.Token).ConfigureAwait(false));
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return (0, null);
            }
        }

        /// <summary>The answer's body, at most <see cref="InterregionBounds.AccessCopyBytes"/>: null when there is more.</summary>
        private static async Task<byte[]> ReadBounded(HttpResponseMessage response, CancellationToken cancel)
        {
            using (Stream stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(chunk.AsMemory(), cancel).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > InterregionBounds.AccessCopyBytes)
                        return null;
                }
                return buffer.ToArray();
            }
        }

        // ---- the route

        /// <summary>
        /// <c>PUT /region2/access</c>: a neighbour pushes the snapshot of its land that faces this region. Answers <c>200</c> with <c>OK</c> (taken) or <c>Older</c> (an older version than the copy held, dropped).
        /// </summary>
        private byte[] HandlePut(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            try
            {
                if (!Authorized(httpRequest))
                    return Reply(httpResponse, 401, "Untrusted");

                if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.AccessCopyBytes, out byte[] body))
                    return Reply(httpResponse, 413, "Too large");

                if (!AccessCopyWire.TryRead(body, out AccessSnapshot snapshot, out _))
                    return Reply(httpResponse, 400, "Invalid");

                ulong sender = snapshot.RegionHandle;
                if (!TryFacing(sender, out int towardsSenderX, out int towardsSenderY))
                    return Reply(httpResponse, 403, "Unknown region");

                // the snapshot is of the band that faces this region: from the sender, the direction of this region
                if (snapshot.FacingX != -towardsSenderX || snapshot.FacingY != -towardsSenderY)
                    return Reply(httpResponse, 403, "Not from there");

                int refusal = CheckSender(sender);
                if (refusal != 0)
                    return Reply(httpResponse, refusal, refusal == 429 ? "Slow down" : "Unknown region");

                switch (m_scene.AccessCopies.Offer(sender, snapshot))
                {
                    case AccessCopyOffer.Older:
                        Interlocked.Increment(ref m_pushesDropped);
                        return Reply(httpResponse, 200, "Older");
                    default:
                        Interlocked.Increment(ref m_pushesTaken);
                        return Reply(httpResponse, 200, "OK");
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ACCESS COPY]: Taking a push in region {0} failed ({1})", m_scene.RegionInfo.RegionHandle, e.GetType().Name);
                return Reply(httpResponse, 500, "Error");
            }
        }

        /// <summary>
        /// <c>GET /region2/access/&lt;holder&gt;/&lt;started&gt;/&lt;sequence&gt;</c>: a neighbour asks whether the version it holds of this region's land is the current one. <c>204</c> and no body for "the same"; otherwise
        /// <c>200</c> and this region's snapshot for that neighbour as it is at this moment.
        /// </summary>
        private byte[] HandleGet(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            try
            {
                if (!Authorized(httpRequest))
                    return Reply(httpResponse, 401, "Untrusted");

                if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.ControlBytes, out _))
                    return Reply(httpResponse, 413, "Too large");

                if (!TryParseCheck(path, out ulong holder, out long started, out long sequence))
                    return Reply(httpResponse, 400, "Invalid");

                if (!TryFacing(holder, out int facingX, out int facingY))
                    return Reply(httpResponse, 403, "Unknown region");

                int refusal = CheckSender(holder);
                if (refusal != 0)
                    return Reply(httpResponse, refusal, refusal == 429 ? "Slow down" : "Unknown region");

                Neighbour neighbour;
                lock (m_lock)
                {
                    if (!m_neighbours.TryGetValue(holder, out neighbour))
                        m_neighbours[holder] = neighbour = NewNeighbour(holder, null, facingX, facingY);   // no address: it is the pump that finds one, for a neighbour the manager knows
                }

                byte[] body;
                lock (neighbour.Gate)
                {
                    // the owner's state at this moment, by construction
                    Refresh(neighbour, m_scene.AccessCopies.NowMilliseconds);
                    AccessSnapshot current = neighbour.Current;
                    if (current.StartedUtcTicks == started && current.Sequence == sequence)
                        return Reply(httpResponse, 204, string.Empty);

                    body = AccessCopyWire.Write(current);
                    if (body.Length > BoundBytes)
                    {
                        LogOverBound(neighbour);
                        return Reply(httpResponse, 413, "Too large");
                    }

                    neighbour.OverBoundLogged = false;
                    neighbour.Pending = false;   // the holder has it now
                }

                httpResponse.StatusCode = 200;
                return body;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ACCESS COPY]: Answering a check in region {0} failed ({1})", m_scene.RegionInfo.RegionHandle, e.GetType().Name);
                return Reply(httpResponse, 500, "Error");
            }
        }

        private bool Authorized(OSHttpRequest httpRequest)
        {
            return Util.CheckHttpAuthorization(m_scene.GridSendKey, httpRequest.Headers);
        }

        private static bool TryParseCheck(string path, out ulong holder, out long started, out long sequence)
        {
            holder = 0;
            started = 0;
            sequence = 0;
            string[] parts = path.Trim('/').Split('/');
            return parts.Length == 5
                && ulong.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out holder)
                && long.TryParse(parts[3], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out started)
                && long.TryParse(parts[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out sequence);
        }

        /// <summary>0 when the sender is a region the grid has registered and has not called too often; otherwise the status to refuse it with (403 or 429).</summary>
        private int CheckSender(ulong sender)
        {
            SurroundingRegionManager manager;
            lock (m_lock)
                manager = m_manager;
            if (manager == null)
                return 403;

            if (manager.GetKnownNeighborByHandle(sender) == null)
            {
                lock (m_lock)
                {
                    if (!m_lookups.TryTake(m_scene.AccessCopies.NowMilliseconds))
                        return 429;   // not "the grid does not know it": this region did not ask (retryable)
                }
                RegisteredRegions registered = manager.Registered;
                if (registered == null || registered.Resolve(sender, registered.Now()) == null)
                    return 403;
            }

            lock (m_lock)
            {
                long now = m_scene.AccessCopies.NowMilliseconds;
                // only adjacent registered regions get here: at most eight senders, so this table stays as small
                if (!m_senders.TryGetValue(sender, out ChatRelayBucket bucket))
                    m_senders[sender] = bucket = new ChatRelayBucket(AccessCopy.InboundBurst, AccessCopy.InboundPerSecond, now);
                return bucket.TryTake(now) ? 0 : 429;
            }
        }

        private static byte[] Reply(OSHttpResponse httpResponse, int status, string word)
        {
            httpResponse.StatusCode = status;
            return System.Text.Encoding.UTF8.GetBytes(word);
        }

        // ---- who is next to whom

        private static uint LocX(ulong handle)
        {
            Utils.LongToUInts(handle, out uint x, out _);
            return x / Constants.RegionSize;
        }

        private static uint LocY(ulong handle)
        {
            Utils.LongToUInts(handle, out _, out uint y);
            return y / Constants.RegionSize;
        }

        /// <summary>Whether the region is one of the eight round this one (never this one), and the direction from this region to it, -1, 0 or 1 on each axis.</summary>
        private bool TryFacing(ulong handle, out int facingX, out int facingY)
        {
            facingX = 0;
            facingY = 0;
            long dx = (long)LocX(handle) - m_scene.RegionInfo.RegionLocX;
            long dy = (long)LocY(handle) - m_scene.RegionInfo.RegionLocY;
            if (dx < -1 || dx > 1 || dy < -1 || dy > 1 || (dx == 0 && dy == 0))
                return false;
            facingX = (int)dx;
            facingY = (int)dy;
            return true;
        }
    }
}
