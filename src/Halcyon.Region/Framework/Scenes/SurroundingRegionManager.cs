/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using log4net;
using System.Reflection;
using System.Threading;
using System.Net;
using LibreMetaverse.StructuredData;
using Halcyon.Framework.Servers.HttpServer;
using System.IO;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// Manages communications, monitoring, and events from regions surrounding this one
    /// 
    /// "Surrounding" doesnt necessarily mean touching. We want to have information about regions
    /// that are potentially very distant, but that clients may want to be able to see into from
    /// their present location. This is done by managing a maximum draw distance and using that 
    /// to query neighboring regions.
    /// </summary>
    public class SurroundingRegionManager
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);


        /// <summary>
        /// The maximum draw distance we support for allowing child connections to our surrounding regions
        /// </summary>
        private const int MAX_DRAW_DISTANCE = 512;

        /// <summary>
        /// The number of seconds between sending heartbeats from this region to all neighbors
        /// </summary>
        private const int NEIGHBOR_PING_FREQUENCY_SECS = 300;

        /// <summary>
        /// The number of seconds that a region has to ping us before we consider it timed out
        /// </summary>
        private const int NEIGHBOR_PING_TIMEOUT_SECS = 900;

        /// <summary>
        /// In very rare cases, two neighbor regions may start/register at the exact same time, and the initial
        /// region query will be misssing the neighbors. After a random number of seconds between the min and max 
        /// in this range, a new reconciliation query will be performed adding region(s) to our list that may have
        /// been missing during the initial startup
        /// </summary>
        private readonly Tuple<int, int> NEIGHBOR_RECONCILIATION_TIME_RANGE_SECS = new Tuple<int, int>(300, 600);

        /// <summary>
        /// The type of message we're sending or receiving
        /// </summary>
        private enum MessageType
        {
            Heartbeat,
            Up,
            Down
        }

        /// <summary>
        /// The URL we use to send a heartbeat to our neighbors
        /// </summary>
        private const string HEARTBEAT_HANDLER_URL = "/region2/heartbeat";

        /// <summary>
        /// The URL we use to send an up notice to our neighbors
        /// </summary>
        private const string UP_HANDLER_URL = "/region2/regionup";

        /// <summary>
        /// The URL we use to send a down notice to our neighbors
        /// </summary>
        private const string DOWN_HANDLER_URL = "/region2/regiondown";

        /// <summary>
        /// The timeout in ms for calls to our neighbor regions
        /// </summary>
        private const int NEIGHBOR_HANDLER_TIMEOUT = 5000;


        /// <summary>
        /// The scene we're managing regions for
        /// </summary>
        private Scene _scene;

        /// <summary>
        /// The shared key used for region/region auth
        /// </summary>
        private string _gridSendKey;

        /// <summary>
        /// A dict of regions keyed by their handles of neighbors that we know and are reasonably sure are up
        /// </summary>
        private Dictionary<ulong, KnownNeighborRegion> _knownNeighbors = new Dictionary<ulong, KnownNeighborRegion>();

        /// <summary>
        /// The regions the grid server has registered near this one, with the grid's own host and ports: a neighbour message is believed for its handle only, and never for a host
        /// (handoff brief 64 stage b, item 4).
        /// </summary>
        private RegisteredRegions _registered;

        /// <summary>
        /// The grid's answer to "which regions are registered near this one". The default asks the grid server; a test sets its own.
        /// </summary>
        public RegisteredRegions Registered
        {
            get { return _registered; }
            set { _registered = value; }
        }

        /// <summary>
        /// Timer used to manage up/down checks for regions
        /// </summary>
        private Timer _regionHeartbeatTimer;

        /// <summary>
        /// The time in ticks that we initial queried the database for our neighbors
        /// </summary>
        private ulong _timeNeighborsInitiallyQueried;

        /// <summary>
        /// The number of seconds after which we should reconcile neighbor regions
        /// </summary>
        private ulong _reconcileAfterSecs;

        /// <summary>
        /// Regions that were not available when we sent our 'up' message. These regions should not be reconciled
        /// We will bring them up if we receieve a ping later
        /// </summary>
        private HashSet<ulong> _doaRegions = new HashSet<ulong>();



        /// <summary>
        /// Delegate for monitoring state changes
        /// </summary>
        /// <param name="neighbor">The neighbor that changed</param>
        /// <param name="changeType">Type of change that happened</param>
        public delegate void NeighborStateChange(SimpleRegionInfo neighbor, NeighborStateChangeType changeType);

        /// <summary>
        /// Event that is fired whenever there is a state change
        /// </summary>
        public event NeighborStateChange OnNeighborStateChange;




        public SurroundingRegionManager(Scene myRegion, string gridSendKey)
        {
            _scene = myRegion;
            _gridSendKey = gridSendKey;
            _reconcileAfterSecs = (ulong)Util.RandomClass.Next(NEIGHBOR_RECONCILIATION_TIME_RANGE_SECS.Item1, NEIGHBOR_RECONCILIATION_TIME_RANGE_SECS.Item2);
            _registered = new RegisteredRegions(AskTheGridForRegisteredRegions);
            _regionHeartbeatTimer = new Timer(async (object state) => await DoRegionHeartbeat(state), null, NEIGHBOR_PING_FREQUENCY_SECS * 1000, NEIGHBOR_PING_FREQUENCY_SECS * 1000);

            //register HTTP comms
            _scene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("POST", HEARTBEAT_HANDLER_URL, OnHeartbeatReceived));
            _scene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("POST", UP_HANDLER_URL, OnNeighborRegionUp));
            _scene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("POST", DOWN_HANDLER_URL, OnNeighborRegionDown));

            // the copy of the neighbours' access data moves on the same channel, and follows the neighbours' up and down
            _scene.AccessCopyService.Open(this);
        }

        private string OnHeartbeatReceived(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (CheckAuthorization(httpRequest, httpResponse))
            {
                return UnpackMessageAndCallHandler(request, httpRequest, httpResponse, MessageType.Heartbeat);
            }
            else
            {
                return "Unauthorized";
            }
        }

        private string OnNeighborRegionUp(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (CheckAuthorization(httpRequest, httpResponse))
            {
                return UnpackMessageAndCallHandler(request, httpRequest, httpResponse, MessageType.Up);
            }
            else
            {
                return "Unauthorized";
            }
        }

        private string OnNeighborRegionDown(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (CheckAuthorization(httpRequest, httpResponse))
            {
                return UnpackMessageAndCallHandler(request, httpRequest, httpResponse, MessageType.Down);
            }
            else
            {
                return "Unauthorized";
            }
        }

        private bool CheckAuthorization(OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                return true;
            }
            else
            {
                httpResponse.StatusCode = 401;
                return false;
            }
        }

        /// <summary>
        /// Unpacks the message sent from a neighboring region and acts on it. Only the region handle is taken from the body: the region the message is about must be one the grid server
        /// has registered (a heartbeat or an up message from a handle the grid does not know is refused with <c>403</c>), and what is kept and later called is the grid's record of it, never the
        /// host and ports the body names (handoff brief 64 stage b, item 4).
        /// </summary>
        private string UnpackMessageAndCallHandler(Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse, MessageType type)
        {
            try
            {
                long arrivedAt = _registered.Now();

                // A neighbour's region info is a few hundred bytes: the key has been checked, and no more than the control bound is read (handoff brief 64 stage a).
                byte[] binaryLLSD;
                if (!Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.TryRead(request, httpRequest, Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.ControlBytes, out binaryLLSD))
                {
                    httpResponse.StatusCode = 413;
                    return "Too large";
                }

                OSDMap regionInfoPackage = (OSDMap)OSDParser.DeserializeLLSDBinary(binaryLLSD);
                RegionInfo claimed = new RegionInfo();
                claimed.UnpackRegionInfoData(regionInfoPackage);
                ulong handle = claimed.RegionHandle;

                // A message about this region itself is never one a neighbour sends (and costs no question to the grid server to say so).
                if (handle == _scene.RegionInfo.RegionHandle)
                {
                    _log.WarnFormat("[SURROUNDING REGIONS]: A {0} message from {1} about this region itself refused", type, httpRequest?.RemoteIPEndPoint);
                    httpResponse.StatusCode = 403;
                    return "Unknown region";
                }

                if (type == MessageType.Down)
                {
                    // A region that says it is going away: whatever this region remembers of its address (the lookup cache behind every call to it) is dropped, for any handle (there is nothing to lose by it).
                    _scene.CommsManager.GridService?.ForgetRegionAddress(handle);

                    // A region going away is believed only for a neighbour this region already knows; for anything else there is nothing to forget.
                    SimpleRegionInfo known = GetKnownNeighborByHandle(handle);
                    if (known != null)
                        HandleNeighborDown(known);
                }
                else
                {
                    // A heartbeat from a neighbour already known needs no lookup; everything else is answered from what the grid server says is registered now. An up message always re-reads the grid
                    // (a restarted neighbour may have moved), but not for a neighbour that announced itself within UpMessageInterval: it is answered as a heartbeat (a forged up message about a registered
                    // neighbour was one grid query and one up event each).
                    SimpleRegionInfo knownNow = GetKnownNeighborByHandle(handle);
                    bool upTooSoon = type == MessageType.Up && knownNow != null && UpWasHandledRecently(handle);
                    SimpleRegionInfo registered = ((type == MessageType.Heartbeat || upTooSoon) ? knownNow : null) ?? _registered.Resolve(handle, arrivedAt);
                    if (registered == null)
                    {
                        _log.WarnFormat("[SURROUNDING REGIONS]: A {0} message from {1} about region {2} refused: the grid server has no such region registered near this one", type, httpRequest?.RemoteIPEndPoint, handle);
                        httpResponse.StatusCode = 403;
                        return "Unknown region";
                    }

                    if (type == MessageType.Up && !upTooSoon)
                    {
                        // A region that moved to another process or port announces itself the same way as one that restarted, and its old address would otherwise be called for the lookup cache's whole
                        // lifetime. Only a message the grid confirmed gets here, so a forged one costs nothing: the next call that needs the address asks the grid server.
                        _scene.CommsManager.GridService?.ForgetRegionAddress(handle);
                        RecordUp(handle);
                        HandleNeighborUp(registered);
                    }
                    else
                    {
                        // A heartbeat (or an up message so soon after the last that it is taken for one) leaves a remembered address that is the neighbour's known one alone: a neighbour that has not moved keeps its
                        // answer. One that is another address was learned before the neighbour was last placed, and is dropped.
                        _scene.CommsManager.GridService?.ForgetRegionAddressUnlessItIs(handle, registered.ExternalHostName, registered.HttpPort);
                        HandleNeighborPing(registered);
                    }
                }

                httpResponse.StatusCode = 200;
                return "OK";
            }
            catch (Exception e)
            {
                // The caller gets a fixed message; the exception and the caller's address go to the log (handoff brief 64 stage a).
                _log.ErrorFormat("[SURROUNDING REGIONS]: A neighbour message from {0} could not be handled: {1}", httpRequest?.RemoteIPEndPoint, e);
                httpResponse.StatusCode = 500;
                return "Error";
            }
        }

        /// <summary>How soon after an up message about a neighbour another is believed afresh (the grid read again, the up event raised); sooner, it is answered as a heartbeat.</summary>
        private const int UP_MESSAGE_INTERVAL_MS = 5000;

        private readonly Dictionary<ulong, long> _lastUpHandled = new Dictionary<ulong, long>();

        private bool UpWasHandledRecently(ulong handle)
        {
            lock (_lastUpHandled)
                return _lastUpHandled.TryGetValue(handle, out long at) && Environment.TickCount64 - at < UP_MESSAGE_INTERVAL_MS;
        }

        private void RecordUp(ulong handle)
        {
            lock (_lastUpHandled)
            {
                long now = Environment.TickCount64;
                if (_lastUpHandled.Count >= 1024)
                {
                    // only registered regions get here, so this is a grid of more than a thousand neighbours: forget what is old
                    List<ulong> old = new List<ulong>();
                    foreach (KeyValuePair<ulong, long> pair in _lastUpHandled)
                        if (now - pair.Value >= UP_MESSAGE_INTERVAL_MS)
                            old.Add(pair.Key);
                    foreach (ulong key in old)
                        _lastUpHandled.Remove(key);
                }
                _lastUpHandled[handle] = now;
            }
        }

        /// <summary>One question to the grid server: the regions registered within the draw distance of this one, with the grid's own hosts and ports.</summary>
        private List<SimpleRegionInfo> AskTheGridForRegisteredRegions()
        {
            var grid = _scene.CommsManager.GridService;
            if (grid == null)
                return new List<SimpleRegionInfo>();

            Task<List<SimpleRegionInfo>> task = grid.RequestNeighbors2Async(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, MAX_DRAW_DISTANCE);
            if (!task.Wait(NEIGHBOR_HANDLER_TIMEOUT))
                throw new TimeoutException("The grid server did not answer in time.");
            return task.Result;
        }

        /// <summary>
        /// Sends the region up notification to our known neighbors
        /// </summary>
        public void SendRegionUpToNeighbors()
        {
            List<KnownNeighborRegion> neighborSnap = GetNeighborsSnapshot();

            SendMessageTo(neighborSnap, UP_HANDLER_URL, MessageType.Up);
        }

        /// <summary>
        /// Ends the heartbeat timer and removes the three HTTP handlers (the scene is closing). The timer is rooted by the runtime's timer queue and its callback holds this manager and so the
        /// scene, and a handler holds it from the HTTP server: left behind, each closed region stayed in memory.
        /// </summary>
        public void Close()
        {
            Timer timer = System.Threading.Interlocked.Exchange(ref _regionHeartbeatTimer, null);
            timer?.Dispose();

            _scene.CommsManager.HttpServer.RemoveStreamHandler("POST", HEARTBEAT_HANDLER_URL);
            _scene.CommsManager.HttpServer.RemoveStreamHandler("POST", UP_HANDLER_URL);
            _scene.CommsManager.HttpServer.RemoveStreamHandler("POST", DOWN_HANDLER_URL);
            _scene.AccessCopyService.Close();
        }

        /// <summary>
        /// Sends the region down notification to our known neighbors
        /// </summary>
        public void SendRegionDownToNeighbors()
        {
            List<KnownNeighborRegion> neighborSnap = GetNeighborsSnapshot();

            SendMessageTo(neighborSnap, DOWN_HANDLER_URL, MessageType.Down);
        }

        private async Task DoRegionHeartbeat(object state)
        {
            //do we need to reconcile?
            if (_timeNeighborsInitiallyQueried != 0 &&
                Util.GetLongTickCount() - _timeNeighborsInitiallyQueried >= _reconcileAfterSecs * 1000)
            {
                _timeNeighborsInitiallyQueried = 0;
                await ReconcileNeighborsFromStorage();
            }

            List<KnownNeighborRegion> neighborSnap = GetNeighborsSnapshot();

            //send our heartbeat to everyone else
            SendMessageTo(neighborSnap, HEARTBEAT_HANDLER_URL, MessageType.Heartbeat);

            //now prune regions that we haven't seen a heartbeat from
            List<KnownNeighborRegion> toPrune = new List<KnownNeighborRegion>();
            lock (_knownNeighbors)
            {
                foreach (var kvp in _knownNeighbors)
                {
                    if (Util.GetLongTickCount() - kvp.Value.LastPingReceivedOn > NEIGHBOR_PING_TIMEOUT_SECS * 1000)
                    {
                        toPrune.Add(kvp.Value);
                    }
                }

                foreach (var neighbor in toPrune)
                {
                    _knownNeighbors.Remove(neighbor.RegionInfo.RegionHandle);
                }
            }

            foreach (var neighbor in toPrune)
            {
                // a neighbour that has not been heard from in fifteen minutes: whatever address is remembered for it is not to be trusted when it comes back
                _scene.CommsManager.GridService?.ForgetRegionAddress(neighbor.RegionInfo.RegionHandle);
                TriggerNeighborStateChange(neighbor.RegionInfo, NeighborStateChangeType.NeighborDown);
            }
        }

        /// <summary>
        /// Locks and copies the neighbors list into a new list 
        /// </summary>
        /// <returns></returns>
        public List<KnownNeighborRegion> GetNeighborsSnapshot()
        {
            List<KnownNeighborRegion> neighborSnap;
            lock (_knownNeighbors)
            {
                neighborSnap = new List<KnownNeighborRegion>(_knownNeighbors.Count);
                neighborSnap.AddRange(_knownNeighbors.Values);
            }

            return neighborSnap;
        }

        private void SendMessageTo(List<KnownNeighborRegion> neighborSnap, string url, MessageType messageType)
        {
            try
            {
                List<Task> waitingResults = new List<Task>();
                OSDMap regionInfo = _scene.RegionInfo.PackRegionInfoData();
                byte[] serializedRegionInfo = OSDParser.SerializeLLSDBinary(regionInfo);

                foreach (var neighbor in neighborSnap)
                {
                    var req = GridKeyRequest.Create(neighbor.RegionInfo.InsecurePublicHTTPServerURI + url, _gridSendKey);
                    req.Timeout = NEIGHBOR_HANDLER_TIMEOUT;
                    req.ReadWriteTimeout = NEIGHBOR_HANDLER_TIMEOUT;
                    req.Method = "POST";
                    req.DiscardBody = true;   // the answer is not used

                    waitingResults.Add(this.DoRegionAsyncCall(req, neighbor, messageType, serializedRegionInfo));
                }

                Task.WaitAll(waitingResults.ToArray());
            }
            catch (AggregateException e) //we're catching exceptions in the call, so we really should never see this
            {
                for (int j = 0; j < e.InnerExceptions.Count; j++)
                {
                    _log.ErrorFormat("[REGIONMANAGER]: Error thrown from async call: {0}", e);
                }
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[REGIONMANAGER]: Error thrown while sending heartbeat: {0}", e);
            }
        }

        private async Task<bool> DoRegionAsyncCall(PooledRequest req, KnownNeighborRegion neighbor, MessageType type, byte[] body)
        {
            try
            {
                using (System.IO.Stream reqStream = await req.GetRequestStreamAsync())
                {
                    await reqStream.WriteAsync(body, 0, body.Length);
                }
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[REGIONMANAGER]: Could not post request for {0} to region {1} at {2}: {3}", 
                    type, neighbor.RegionInfo.RegionHandle, Util.RegionHandleToLocationString(neighbor.RegionInfo.RegionHandle), e.Message);
                KillNeighborOnUpMessageFailure(neighbor, type);
                
                return false;
            }

            try
            {
                using (WebResponse response = await req.GetResponseAsync(NEIGHBOR_HANDLER_TIMEOUT))
                {
                    //we dont do anything with the response
                }
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[REGIONMANAGER]: Unable to read response to {0} for region {1} at {2}: {3}", 
                    type, neighbor.RegionInfo.RegionHandle, Util.RegionHandleToLocationString(neighbor.RegionInfo.RegionHandle), e.Message);
                KillNeighborOnUpMessageFailure(neighbor, type);

                return false;
            }

            return true;
        }

        private void KillNeighborOnUpMessageFailure(KnownNeighborRegion neighbor, MessageType type)
        {
            //if this is an "up" message, consider the region crashed and remove it from neighbors
            if (type == MessageType.Up)
            {
                lock (_knownNeighbors)
                {
                    _knownNeighbors.Remove(neighbor.RegionInfo.RegionHandle);
                    _doaRegions.Add(neighbor.RegionInfo.RegionHandle);
                }

                // it did not answer where this region has it: the address is asked of the grid server again at the next call
                _scene.CommsManager.GridService?.ForgetRegionAddress(neighbor.RegionInfo.RegionHandle);
            }
        }

        /// <summary>
        /// Begins a series of async calls to refresh neighbor regions from storage. This should be
        /// called only when we're first coming on line
        /// </summary>
        /// <remarks>
        /// Will throw exceptions if the list can not be loaded
        /// </remarks>
        public async Task RefreshNeighborsFromStorage()
        {
            Task<List<SimpleRegionInfo>> neighborsTask = 
                _scene.CommsManager.GridService.RequestNeighbors2Async(
                    _scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, MAX_DRAW_DISTANCE);
            
            await neighborsTask;

            Dictionary<ulong, KnownNeighborRegion> knownNeighbors = new Dictionary<ulong, KnownNeighborRegion>();
            foreach (var neighbor in neighborsTask.Result)
            {
                var region = new KnownNeighborRegion { LastPingReceivedOn = Util.GetLongTickCount(), RegionInfo = neighbor };
                knownNeighbors.Add(region.RegionInfo.RegionHandle, region);
            }

            //atomic swapout
            _knownNeighbors = knownNeighbors;
            _timeNeighborsInitiallyQueried = Util.GetLongTickCount();

            return;
        }

        /// <summary>
        /// Begins a series of async calls to reconcile our neighbor regions against storage. This function is called
        /// once after startup to ensure that we should have a true list of all regions
        /// </summary>
        /// <remarks>
        /// Will throw exceptions if the list can not be loaded
        /// </remarks>
        private async Task ReconcileNeighborsFromStorage()
        {
            Task<List<SimpleRegionInfo>> neighborsTask =
                _scene.CommsManager.GridService.RequestNeighbors2Async(
                    _scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, MAX_DRAW_DISTANCE);

            List<SimpleRegionInfo> newRegions = await neighborsTask;
            List<SimpleRegionInfo> regionsNowUp = new List<SimpleRegionInfo>();

            lock (_knownNeighbors)
            {
                //add any regions we don't know about
                foreach (var region in newRegions)
                {
                    if (!_knownNeighbors.ContainsKey(region.RegionHandle) && !_doaRegions.Contains(region.RegionHandle))
                    {
                        _knownNeighbors.Add(region.RegionHandle,
                            new KnownNeighborRegion { RegionInfo = region, LastPingReceivedOn = Util.GetLongTickCount() });
                        regionsNowUp.Add(region);
                    }
                }

                _doaRegions.Clear();
            }

            foreach (var region in regionsNowUp)
            {
                TriggerNeighborStateChange(region, NeighborStateChangeType.NeighborUp);
            }
        }

        /// <summary>
        /// Signal that a neighbor has come up
        /// </summary>
        /// <param name="region">The region information</param>
        private void HandleNeighborUp(SimpleRegionInfo region)
        {
            var newNeighbor = new KnownNeighborRegion
            {
                LastPingReceivedOn = Util.GetLongTickCount(),
                RegionInfo = region
            };

            lock (_knownNeighbors)
            {
                _knownNeighbors[region.RegionHandle] = newNeighbor;
            }

            TriggerNeighborStateChange(region, NeighborStateChangeType.NeighborUp);
        }

        /// <summary>
        /// Signal that a neighbor has gone down
        /// </summary>
        /// <param name="region"></param>
        private void HandleNeighborDown(SimpleRegionInfo region)
        {
            lock (_knownNeighbors)
            {
                _knownNeighbors.Remove(region.RegionHandle);
            }

            TriggerNeighborStateChange(region, NeighborStateChangeType.NeighborDown);
        }

        /// <summary>
        /// Signal that we've received a ping from a neighbor
        /// </summary>
        /// <param name="region"></param>
        private void HandleNeighborPing(SimpleRegionInfo region)
        {
            bool newNeighbor = false;

            KnownNeighborRegion neighbor;
            lock (_knownNeighbors)
            {
                if (_knownNeighbors.TryGetValue(region.RegionHandle, out neighbor))
                {
                    neighbor.LastPingReceivedOn = Util.GetLongTickCount();
                }
                else
                {
                    newNeighbor = true;
                    neighbor = new KnownNeighborRegion { LastPingReceivedOn = Util.GetLongTickCount(), RegionInfo = region };
                    _knownNeighbors.Add(neighbor.RegionInfo.RegionHandle, neighbor);
                }
            }

            if (newNeighbor)
            {
                TriggerNeighborStateChange(region, NeighborStateChangeType.NeighborUp);
            }

            TriggerNeighborStateChange(region, NeighborStateChangeType.NeighborPing);
        }
        
        /// <summary>
        /// Triggers the state change event
        /// </summary>
        /// <param name="neighbor"></param>
        /// <param name="neighborStateChangeType"></param>
        private void TriggerNeighborStateChange(SimpleRegionInfo neighbor, NeighborStateChangeType neighborStateChangeType)
        {
            if (neighborStateChangeType != NeighborStateChangeType.NeighborPing)
            {
                _log.InfoFormat("[REGIONMANAGER]: Neighbor region {0} at {1} state change {2}",
                    neighbor.RegionHandle, Util.RegionHandleToLocationString(neighbor.RegionHandle), neighborStateChangeType);
            }

            var stateChangeHandler = this.OnNeighborStateChange;

            if (stateChangeHandler != null)
            {
                stateChangeHandler(neighbor, neighborStateChangeType);
            }
        }

        /// <summary>
        /// Returns a neighbor we know about at x,y or null if there is no known neighbor there
        /// </summary>
        /// <param name="x"></param>
        /// <param name="y"></param>
        /// <returns></returns>
        public SimpleRegionInfo GetKnownNeighborAt(uint x, uint y)
        {
            lock (_knownNeighbors)
            {
                KnownNeighborRegion foundRegion;
                if (_knownNeighbors.TryGetValue(Util.RegionHandleFromLocation(x, y), out foundRegion))
                {
                    return foundRegion.RegionInfo;
                }
                else
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Returns whether or not we know about a neighbor at the given coordinates
        /// </summary>
        /// <param name="x"></param>
        /// <param name="y"></param>
        /// <returns></returns>
        public bool HasKnownNeighborAt(uint x, uint y)
        {
            return GetKnownNeighborAt(x, y) != null;
        }

        /// <summary>
        /// Returns a neighbor we know about by its handle or null if there is no known neighbor there
        /// </summary>
        /// <param name="handle">The region handle</param>
        /// <returns></returns>
        public SimpleRegionInfo GetKnownNeighborByHandle(ulong handle)
        {
            lock (_knownNeighbors)
            {
                KnownNeighborRegion foundRegion;
                if (_knownNeighbors.TryGetValue(handle, out foundRegion))
                {
                    return foundRegion.RegionInfo;
                }
                else
                {
                    return null;
                }
            }
        }

        private SimpleRegionInfo FindKnownNeighbor(uint x, uint y)
        {
            foreach (var region in _knownNeighbors.Values)
            {
                if ((region.RegionInfo.RegionLocX == x) && (region.RegionInfo.RegionLocY == y))
                    return region.RegionInfo;
            }
            return null;
        }

        // Called with _knownNeighbors already locked.
        // Returns true if anything added to visibleNeighbors
        private void AddVisibleRegion(SimpleRegionInfo[,] visibleNeighbors, bool[,] inspected, uint x, uint y, uint xmin, uint xmax, uint ymin, uint ymax)
        {
            if ((x < xmin) || (x > xmax) || (y < ymin) || (y > ymax))
                return;     // off the grid, nothing to do

            // visibleNeighbors[] and inspected[] arrays use 0-based coordinates.
            uint xmap = x - xmin;
            uint ymap = y - ymin;
            if (inspected[xmap, ymap])
                return;     // already did this one

            inspected[xmap, ymap] = true;

            SimpleRegionInfo neighbor = FindKnownNeighbor(x, y);
            if (neighbor == null)
                return;     // region not present

            visibleNeighbors[xmap, ymap] = neighbor;

            AddVisibleNeighbors(visibleNeighbors, inspected, x, y, xmin, xmax, ymin, ymax);
        }

        // Called with _knownNeighbors already locked.
        // Returns true if anything added to visibleNeighbors
        private void AddVisibleNeighbors(SimpleRegionInfo[,] visibleNeighbors, bool[,] inspected, uint x, uint y, uint xmin, uint xmax, uint ymin, uint ymax)
        {
            // Visibility rules are view must pass through at least one horizontal or vertical neighbor.
            AddVisibleRegion(visibleNeighbors, inspected, x, y - 1, xmin, xmax, ymin, ymax);
            AddVisibleRegion(visibleNeighbors, inspected, x, y + 1, xmin, xmax, ymin, ymax);
            AddVisibleRegion(visibleNeighbors, inspected, x - 1, y, xmin, xmax, ymin, ymax);
            AddVisibleRegion(visibleNeighbors, inspected, x + 1, y, xmin, xmax, ymin, ymax);
        }

        /// <summary>
        /// Returns a list of neighbors we are aware of that are within the given client draw distance from any
        /// of our edges
        /// </summary>
        /// <param name="drawDistance">DD in meters</param>
        /// <returns>List of known neighbors</returns>
        public List<SimpleRegionInfo> GetKnownNeighborsWithinClientDD(uint drawDistance, uint maxRange)
        {
            drawDistance = Math.Max(drawDistance, 64);

            drawDistance = Math.Min(drawDistance, MAX_DRAW_DISTANCE);

            uint xmin, xmax, ymin, ymax;
            var regionInfo = _scene.RegionInfo;
            Util.GetDrawDistanceBasedRegionRectangle(drawDistance, maxRange, regionInfo.RegionLocX, regionInfo.RegionLocY, out xmin, out xmax, out ymin, out ymax);

            uint gridsize = xmax - xmin + 1;
            uint center = (xmax - xmin) / 2;
            List<SimpleRegionInfo> neighbors = new List<SimpleRegionInfo>();

            // visibleNeighbors[] and inspected[] arrays use 0-based coordinates.
            SimpleRegionInfo[,] visibleNeighbors = new SimpleRegionInfo[gridsize, gridsize];

            lock (_knownNeighbors)
            {
                foreach (KnownNeighborRegion neighbor in _knownNeighbors.Values)
                {
                    if (Util.IsWithinDDRectangle(neighbor.RegionInfo.RegionLocX, neighbor.RegionInfo.RegionLocY,
                        xmin, xmax, ymin, ymax))
                    {
                        //region within bounds
                        neighbors.Add(neighbor.RegionInfo);
                    }
                }

                // Apply per-presence region visibility filter
                bool[,] inspected = new bool[gridsize, gridsize];   // context for recursive call

                // The starting/center point in the visibility grid is always included.
                visibleNeighbors[center, center] = new SimpleRegionInfo(regionInfo);
                inspected[center, center] = true;

                // Recursively path-find all visible neighbors.
                AddVisibleNeighbors(visibleNeighbors, inspected, regionInfo.RegionLocX, regionInfo.RegionLocY, xmin, xmax, ymin, ymax);
            }

            // Now replace the full list of neighbors with the regions in the filtered visible array.
            neighbors.Clear();
            foreach (var region in visibleNeighbors)
                if ((region != null) && (region.RegionHandle != regionInfo.RegionHandle)) // got one and it's not this one
                    neighbors.Add(region);
            return neighbors;
        }

        /// <summary>
        /// Returns the number of regions that we know about surrounding this region within MAX_DRAW_DISTANCE
        /// </summary>
        /// <returns></returns>
        public int GetKnownNeighborCount()
        {
            lock (_knownNeighbors)
            {
                return _knownNeighbors.Count;
            }
        }

    }
}
