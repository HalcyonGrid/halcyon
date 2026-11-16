using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Net.Sockets;
using System.Threading;

namespace Halcyon.Whip.Client
{
    public delegate void AsyncAssetCallback(Asset asset, AssetServerError error);

    /// <summary>
    /// Interface to a remote WHIP asset server.  All public instance methods on this class are
    /// threadsafe
    /// </summary>
    /// <remarks>
    /// The WHIP wire has no request numbers: the server answers the requests of a connection in the order it was
    /// sent them, and an answer carries the asset ID of its request. The client therefore pairs each answer with the
    /// request at the head of its queue, and accepts it only if it is a possible answer to that request (its code and
    /// its asset ID). Any doubt about which request an answer belongs to closes the connection, fails every request
    /// that was waiting on it, and connects again: a connection that may still carry an answer is never used for a
    /// new request. Doubt is: an answer nobody asked for, an answer that does not fit its request, a request that
    /// went unanswered for <see cref="ResponseTimeout"/>, a stalled or malformed answer, and any I/O error.
    /// </remarks>
    public class RemoteServer
    {
        /// <summary>
        /// Time to wait between reconnection attempts
        /// </summary>
        private int RECONNECT_WAIT_TIME = 5000;

        /// <summary>
        /// How long the receive thread sleeps at most between looks at the deadline of the request at the head of the queue
        /// </summary>
        private const int POLL_INTERVAL_MS = 250;

        private const int SEND_TIMEOUT_MS = 10000;

        /// <summary>
        /// How long to wait between attempts to reconnect after the connection was lost. Default 5 s. After a connection
        /// was lost soon after it was made, the first attempt also waits until this long after that connection was made.
        /// </summary>
        public TimeSpan ReconnectDelay
        {
            get { return TimeSpan.FromMilliseconds(RECONNECT_WAIT_TIME); }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(value), "The delay must not be negative.");
                RECONNECT_WAIT_TIME = (int)Math.Min(value.TotalMilliseconds, int.MaxValue);
            }
        }

        private int _responseTimeoutMs = 10000;

        /// <summary>
        /// How long the server may take to start answering a request, counted from the end of sending the request (or from the
        /// end of the answer before it, when that was later); and how long it may stall in the middle of an answer. Default 10 s.
        /// An answer that is being received is not cut off while bytes keep arriving. When it passes, the connection is
        /// closed, because the answer may still come, and every request waiting on it fails.
        /// </summary>
        public TimeSpan ResponseTimeout
        {
            get { return TimeSpan.FromMilliseconds(_responseTimeoutMs); }
            set
            {
                if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(value), "The timeout must be positive.");
                _responseTimeoutMs = (int)Math.Max(1, Math.Min(value.TotalMilliseconds, int.MaxValue));
            }
        }

        /// <summary>
        /// Stores the connection host name
        /// </summary>
        private string _hostName;

        /// <summary>
        /// Stores the connection port
        /// </summary>
        private ushort _port;

        /// <summary>
        /// The password to use for the connection
        /// </summary>
        private string _password;

        /// <summary>
        /// Stores the physical socket used for communication with the asset server. Replaced only by the receive thread,
        /// and only under <see cref="_sendSync"/>.
        /// </summary>
        private volatile Socket _conn;

        /// <summary>
        /// The socket being connected, so that Stop can end an attempt that is waiting on the network
        /// </summary>
        private volatile Socket _pending;

        /// <summary>
        /// Object representing the threads that are waiting on a specific get response
        /// </summary>
        private class ResponseWaiter
        {
            /// <summary>
            /// The event the thread is waiting on
            /// </summary>
            public ManualResetEvent waitEvent = new ManualResetEvent(false);

            /// <summary>
            /// A callback to be fired instead of using the waitevent.  Will ONLY be used for get waiters
            /// </summary>
            public AsyncAssetCallback callBack;
            
            /// <summary>
            /// The type of reqest this was
            /// </summary>
            public ClientRequestMsg.RequestType type;

            /// <summary>
            /// The ID field of the request, as sent
            /// </summary>
            public string uuid;

            /// <summary>
            /// When the request had been sent (Environment.TickCount64); a very late time until then. Read by the receive thread.
            /// </summary>
            public long queuedAt = long.MaxValue / 2;

            /// <summary>
            /// The response returned by the server
            /// </summary>
            public ServerResponseMsg response = null;

            /// <summary>
            /// The asset returned if this is a successful get.  This allows
            /// us to share the asset between callers requesting the same asset
            /// </summary>
            public Asset asset = null;

            /// <summary>
            /// Any exceptions thrown while receiving
            /// </summary>
            public Exception error = null;
        }

        /// <summary>
        /// List of events to be signaled when a get request completes
        /// </summary>
        private Dictionary<string, List<ResponseWaiter>> _getResponseWaiters = new Dictionary<string, List<ResponseWaiter>>();

        /// <summary>
        /// Synchronizes send requests, and the replacement of the connection
        /// </summary>
        private object _sendSync = new object();

        /// <summary>
        /// A list of the waiting requests to match up their responses. All of them were sent on the current connection.
        /// </summary>
        private Queue<ResponseWaiter> _waitingRequests = new Queue<ResponseWaiter>();

        /// <summary>
        /// The thread currently running the recieve proc
        /// </summary>
        private Thread _receiveThread;

        /// <summary>
        /// Is the server stopping?
        /// </summary>
        private volatile bool _stopping = false;

        /// <summary>
        /// Set by Stop, so that a wait to reconnect ends at once
        /// </summary>
        private ManualResetEvent _stopSignal = new ManualResetEvent(false);

        private enum ConnectionState
        {
            /// <summary>There is a connection to send on</summary>
            Connected,

            /// <summary>The connection was lost and the client is making a new one: a request waits for the outcome, up to the response timeout</summary>
            Connecting,

            /// <summary>The connection was lost and the client is not trying at the moment (it is waiting to try again): a request fails at once</summary>
            Resting,
        }

        /// <summary>
        /// Changed only under <see cref="_sendSync"/>, which is pulsed on every change.
        /// </summary>
        private ConnectionState _state = ConnectionState.Resting;

        /// <summary>
        /// Why the last attempt to connect failed, for the requests that fail while the client rests
        /// </summary>
        private string _lastConnectError = "the connection was lost";

        /// <summary>
        /// When the current connection was made, and when the last answer on it was completely received (Environment.TickCount64)
        /// </summary>
        private long _connectedAt;
        private long _lastAnswerAt;


        public string HostName
        {
            get
            {
                return _hostName;
            }
        }


        /// <summary>
        /// Creates a new instance of an asset server remote connection
        /// </summary>
        /// <param name="hostName">The host to connect to</param>
        /// <param name="port">The port number to connect to</param>
        /// <param name="password">The password to use for the connection</param>
        public RemoteServer(string hostName, ushort port, string password)
        {
            _hostName = hostName;
            _port = port;
            _password = password;
        }

        /// <summary>
        /// Starts the receive process
        /// </summary>
        public void Start()
        {
            if (_receiveThread != null && _receiveThread.IsAlive)
            {
                throw new InvalidOperationException("The client is already started, or is still stopping");
            }

            _stopping = false;
            _stopSignal.Reset();

            _conn = this.Connect();
            _connectedAt = _lastAnswerAt = Environment.TickCount64;
            lock (_sendSync)
            {
                this.SetState(ConnectionState.Connected);
            }

            _receiveThread = new Thread(new ThreadStart(ReceiveLoop));
            _receiveThread.IsBackground = true;
            _receiveThread.Name = "WHIP receive " + _hostName + ":" + _port;
            _receiveThread.Start();
        }

        /// <summary>
        /// Stops the receive process. Requests that are waiting fail.
        /// </summary>
        public void Stop()
        {
            if (!_stopping)
            {
                _stopping = true;
                _stopSignal.Set();

                //a send that is blocked holds the lock below, and a connect that is waiting on the network holds the receive thread: end both
                CloseQuietly(_pending);
                CloseQuietly(_conn);

                List<Action> notifications;
                lock (_sendSync)
                {
                    CloseQuietly(_conn);
                    notifications = this.FreeAllWaitersWithError(new AssetServerError("The client was stopped"));
                    Monitor.PulseAll(_sendSync); //releases the requests waiting for a connection; they find the client stopped
                }
                RunNotifications(notifications);

                Thread receiveThread = _receiveThread;
                if (receiveThread != null && receiveThread != Thread.CurrentThread)
                {
                    receiveThread.Join();
                }

                _receiveThread = null;
            }
        }

        /// <summary>
        /// Changes the connection state and wakes the requests waiting on it. The caller holds <see cref="_sendSync"/>.
        /// </summary>
        private void SetState(ConnectionState state)
        {
            _state = state;
            Monitor.PulseAll(_sendSync);
        }

        private static void CloseQuietly(Socket socket)
        {
            if (socket == null) return;

            try { socket.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            try { socket.Close(); } catch (Exception) { }
        }

        /// <summary>
        /// Completes the callback of a GET waiter, if it has one
        /// </summary>
        private static void HandleAsyncResponse(ResponseWaiter waiter, ServerResponseMsg message, Asset asset)
        {
            if (message.Status == ServerResponseMsg.Result.FOUND)
            {
                Dispatch(waiter, asset, null);
            }
            else
            {
                Dispatch(waiter, null, DetermineErrorFromStatus(message));
            }
        }

        private static void CallCallback(ResponseWaiter waiter, AssetServerError error)
        {
            Dispatch(waiter, null, error);
        }

        /// <summary>
        /// Calls the waiter's callback, if it has one, on a thread-pool thread: the receive thread enforces every deadline, so a
        /// callback that blocks, or stops the client, must not run on it. A callback that throws is ignored.
        /// </summary>
        private static void Dispatch(ResponseWaiter waiter, Asset asset, AssetServerError error)
        {
            AsyncAssetCallback callBack = waiter.callBack;
            if (callBack != null)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        callBack(asset, error);
                    }
                    catch (Exception)
                    {
                        // The caller's callback failed; there is nobody to tell.
                    }
                });
            }
        }

        private static void RunNotifications(List<Action> notifications)
        {
            foreach (Action notification in notifications)
            {
                notification();
            }
        }

        private static Asset TryConstructAsset(ServerResponseMsg message, ResponseWaiter topWaiter)
        {
            if (topWaiter.type == ClientRequestMsg.RequestType.GET)
            {
                if (message.Status == ServerResponseMsg.Result.FOUND)
                {
                    Asset asset = new Asset(message.Data);
                    if (!string.Equals(asset.Uuid, topWaiter.uuid, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new AssetProtocolError("The server answered a request for asset " + topWaiter.uuid + " with asset " + asset.Uuid);
                    }

                    return asset;
                }
            }

            return null;
        }

        /// <summary>
        /// Throws if the message cannot be the answer to the request, by its code and its asset ID
        /// </summary>
        private static void CheckAnswersRequest(ServerResponseMsg message, ResponseWaiter waiter)
        {
            ServerResponseMsg.Result status = message.Status;
            bool statusFits;
            bool idMustMatch = true;

            switch (waiter.type)
            {
                case ClientRequestMsg.RequestType.GET:
                    statusFits = status == ServerResponseMsg.Result.FOUND || status == ServerResponseMsg.Result.NOT_FOUND || status == ServerResponseMsg.Result.ERROR;
                    break;
                case ClientRequestMsg.RequestType.PUT:
                    statusFits = status == ServerResponseMsg.Result.OK || status == ServerResponseMsg.Result.ERROR;
                    break;
                case ClientRequestMsg.RequestType.MAINT_PURGELOCALS:
                case ClientRequestMsg.RequestType.STATUS_GET:
                case ClientRequestMsg.RequestType.STORED_ASSET_IDS_GET:
                    //these answer with the zero ID (or, for an error, may echo the request's field), never another request's
                    statusFits = status == ServerResponseMsg.Result.OK || status == ServerResponseMsg.Result.ERROR;
                    idMustMatch = !string.Equals(message.AssetUUID, ZERO_ID_FIELD, StringComparison.Ordinal);
                    break;
                default:
                    statusFits = true;
                    idMustMatch = false;
                    break;
            }

            if (!statusFits)
            {
                throw new AssetProtocolError("The server answered a " + waiter.type + " request with " + status);
            }

            if (idMustMatch && !string.Equals(message.AssetUUID, waiter.uuid, StringComparison.OrdinalIgnoreCase))
            {
                throw new AssetProtocolError("The server answered a " + waiter.type + " request for asset " + waiter.uuid + " with an answer for asset " + message.AssetUUID);
            }
        }

        /// <summary>
        /// Waits until the connection has something to read: an answer, or the end of the connection
        /// </summary>
        /// <returns>False if the client is stopping</returns>
        private bool WaitForAnswer(Socket conn)
        {
            while (!_stopping)
            {
                long wait = POLL_INTERVAL_MS;

                ResponseWaiter head;
                lock (_waitingRequests)
                {
                    head = _waitingRequests.Count > 0 ? _waitingRequests.Peek() : null;
                }

                if (head != null)
                {
                    //the server answers in order, so the answer to the head is due this long after the later of its request and the previous answer
                    long deadline = Math.Max(Volatile.Read(ref head.queuedAt), Volatile.Read(ref _lastAnswerAt)) + _responseTimeoutMs;
                    long remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0)
                    {
                        throw new AssetServerError("The server did not answer a " + head.type + " request within " + _responseTimeoutMs + " ms");
                    }

                    wait = Math.Min(wait, remaining);
                }

                if (conn.Poll((int)Math.Min(wait, int.MaxValue / 1000) * 1000, SelectMode.SelectRead))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Loop that receives traffic on the wire and dispatches results
        /// </summary>
        private void ReceiveLoop()
        {
            //wait for packets on the wire
            while (! _stopping)
            {
                try
                {
                    Socket conn = _conn;
                    if (!this.WaitForAnswer(conn))
                    {
                        break;
                    }

                    //a stall in the middle of an answer ends in a SocketException
                    conn.ReceiveTimeout = _responseTimeoutMs;
                    ServerResponseMsg message = new ServerResponseMsg(conn);
                    Volatile.Write(ref _lastAnswerAt, Environment.TickCount64);

                    //we should have a fully formed message: pair it with the oldest request, if it can be its answer
                    ResponseWaiter topWaiter;
                    lock (_waitingRequests)
                    {
                        if (_waitingRequests.Count == 0)
                        {
                            throw new AssetProtocolError("The server sent an answer nobody asked for: " + message.Status + " for " + message.AssetUUID);
                        }

                        topWaiter = _waitingRequests.Peek();
                    }

                    CheckAnswersRequest(message, topWaiter);

                    //test if this is a successful GET and construct an asset. The answer is the one for this request, so the connection
                    //is sound even if its body is not an asset: that fails this request, and the ones waiting on the same asset, only
                    Asset asset = null;
                    AssetServerError bodyError = null;
                    try
                    {
                        asset = TryConstructAsset(message, topWaiter);
                    }
                    catch (Exception e)
                    {
                        bodyError = new AssetServerError("The server's answer for asset " + topWaiter.uuid + " is not a valid asset: " + e.Message, e);
                    }

                    lock (_waitingRequests)
                    {
                        if (_waitingRequests.Count == 0 || !object.ReferenceEquals(_waitingRequests.Peek(), topWaiter))
                        {
                            //the requests were failed meanwhile, so this answer is not to be trusted to belong to any request
                            throw new AssetProtocolError("The server's answer for " + message.AssetUUID + " arrived after its request was failed");
                        }

                        _waitingRequests.Dequeue();
                    }

                    //notify the root waiter
                    topWaiter.response = message;
                    topWaiter.asset = asset;
                    topWaiter.error = bodyError;
                    topWaiter.waitEvent.Set();

                    //if this is a get request, also notify all the waiters and pull the entry
                    if (topWaiter.type == ClientRequestMsg.RequestType.GET)
                    {
                        this.CallGetWaiters(topWaiter.uuid, message, asset, bodyError);
                    }
                }
                catch (Exception e)
                {
                    if (_stopping)
                    {
                        break;
                    }

                    this.ResetConnection(e);
                }
            } //end while
        }

        /// <summary>
        /// Calls all waiters waiting on the given asset UUID
        /// </summary>
        private void CallGetWaiters(string uuid, ServerResponseMsg message, Asset asset, AssetServerError error)
        {
            List<ResponseWaiter> getWaitList = null;
            lock (_getResponseWaiters)
            {
                if (_getResponseWaiters.TryGetValue(uuid, out getWaitList))
                {
                    //remove the list, everyone is about to be notified
                    _getResponseWaiters.Remove(uuid);
                }
            }

            if (getWaitList == null)
            {
                return;
            }

            foreach (ResponseWaiter waiter in getWaitList)
            {
                waiter.response = message;
                waiter.asset = asset;
                waiter.error = error;
                waiter.waitEvent.Set();
            }

            foreach (ResponseWaiter waiter in getWaitList)
            {
                if (error != null)
                {
                    CallCallback(waiter, error);
                }
                else
                {
                    HandleAsyncResponse(waiter, message, asset);
                }
            }
        }

        /// <summary>
        /// Closes the connection, which may still carry answers, fails every request that was waiting on it, and connects again.
        /// </summary>
        private void ResetConnection(Exception cause)
        {
            //a server that sends us away at once is not asked again at once
            long wait = RECONNECT_WAIT_TIME - (Environment.TickCount64 - _connectedAt);

            //a send that is blocked on this connection holds the lock below; closing the socket ends it
            CloseQuietly(_conn);

            List<Action> notifications;
            lock (_sendSync)
            {
                //closing and failing the waiters are one step to the senders: one that comes after waits for the new connection, or fails
                this.SetState(wait > 0 ? ConnectionState.Resting : ConnectionState.Connecting);
                _lastConnectError = cause.Message;
                CloseQuietly(_conn);
                notifications = this.FreeAllWaitersWithError(cause);
            }
            RunNotifications(notifications);

            while (!_stopping)
            {
                if (wait > 0 && _stopSignal.WaitOne((int)Math.Min(wait, int.MaxValue)))
                {
                    return;
                }

                lock (_sendSync)
                {
                    this.SetState(ConnectionState.Connecting);
                }

                try
                {
                    Socket fresh = this.Connect();
                    lock (_sendSync)
                    {
                        if (_stopping)
                        {
                            CloseQuietly(fresh);
                            return;
                        }

                        _conn = fresh;
                        _connectedAt = _lastAnswerAt = Environment.TickCount64;
                        this.SetState(ConnectionState.Connected);
                    }

                    return;
                }
                catch (Exception e)
                {
                    //just keep retrying
                    wait = RECONNECT_WAIT_TIME;
                    lock (_sendSync)
                    {
                        _lastConnectError = e.Message;
                        this.SetState(ConnectionState.Resting);
                    }
                }
            }
        }

        /// <summary>
        /// Attempts to establish the connection with the remote server
        /// </summary>
        private Socket Connect()
        {
            const int BUF_SZ = 65536;
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) {
                ReceiveBufferSize = BUF_SZ,
                ReceiveTimeout = _responseTimeoutMs,
                SendBufferSize = BUF_SZ,
                SendTimeout = SEND_TIMEOUT_MS,
            };

            _pending = socket;
            try
            {
                if (_stopping)
                {
                    throw new AssetServerError("The client was stopped");
                }

                //establish a socket connection
                socket.Connect(_hostName, _port);

                //read the auth challenge packet to be sent by the server
                AuthChallenge challenge = new AuthChallenge(socket);

                //construct and send a response
                AuthResponse response = new AuthResponse(challenge, _password);
                response.Send(socket);

                //check our status
                AuthStatus status = new AuthStatus(socket);
                if (status.Status != AuthStatus.StatusType.AS_SUCCESS)
                {
                    throw new AuthException("Authentication failed, bad password");
                }
            }
            catch (Exception)
            {
                CloseQuietly(socket);
                throw;
            }
            finally
            {
                _pending = null;
            }

            return socket;
        }

        /// <summary>
        /// Queues a wait for a get message.  Allows us to send only one request and notify
        /// multiple threads of a GET response
        /// </summary>
        /// <returns>True there was already a get request out and there is no need to send another, false if not</returns>
        private bool QueueGetWaiter(ClientRequestMsg request, ResponseWaiter waiter)
        {
            bool requestExisted = false;
            if (request.Type == ClientRequestMsg.RequestType.GET)
            {
                lock (_getResponseWaiters)
                {
                    string uuid = request.GetUuid();

                    //if someone is already waiting for a response, 
                    //make a note, we dont have to send out a request
                    if (_getResponseWaiters.ContainsKey(uuid))
                    {
                        requestExisted = true;
                    }
                    else
                    {
                        _getResponseWaiters.Add(request.GetUuid(), new List<ResponseWaiter>());
                    }

                    //insert us as a waiter
                    _getResponseWaiters[uuid].Add(waiter);
                }
            }

            return requestExisted;
        }


        /// <summary>
        /// Sends the given request to the server
        /// </summary>
        /// <param name="request">The request to send</param>
        /// <exception cref="AssetServerError">The request could not be sent: the client is stopped or the connection is lost</exception>
        private ResponseWaiter SendRequest(ClientRequestMsg request, AsyncAssetCallback callBack)
        {
            ResponseWaiter waiter = new ResponseWaiter();
            waiter.callBack = callBack;
            waiter.type = request.Type;
            waiter.uuid = request.GetUuid();

            Exception sendError = null;
            List<Action> notifications = null;

            //a request made while a new connection is being made waits for the outcome, for as long as it would wait for an answer
            long giveUpAt = Environment.TickCount64 + _responseTimeoutMs;

            lock (_sendSync)
            {
                while (true)
                {
                    if (_stopping)
                    {
                        throw new AssetServerError("The client was stopped");
                    }

                    if (_state == ConnectionState.Connected)
                    {
                        this.SendOnCurrentConnection(request, waiter, out sendError, out notifications);
                        break;
                    }

                    long remaining = giveUpAt - Environment.TickCount64;
                    if (_state == ConnectionState.Resting || remaining <= 0)
                    {
                        throw new AssetServerError("Not connected to the server: " + _lastConnectError);
                    }

                    Monitor.Wait(_sendSync, (int)Math.Min(remaining, int.MaxValue));
                }
            }

            if (sendError != null)
            {
                RunNotifications(notifications);
                throw new AssetServerError("The connection to the server was lost: " + sendError.Message, sendError);
            }

            return waiter;
        }

        /// <summary>
        /// Queues the request's waiter and sends the request. The caller holds <see cref="_sendSync"/> and has seen a connection to be ready.
        /// </summary>
        private void SendOnCurrentConnection(ClientRequestMsg request, ResponseWaiter waiter, out Exception sendError, out List<Action> notifications)
        {
            sendError = null;
            notifications = null;

            //a coalesced GET is queued to the request that is out, which is on the current connection
            if (this.QueueGetWaiter(request, waiter))
            {
                return;
            }

            //we need to enqueue the right waiter here in the right order
            lock (_waitingRequests)
            {
                _waitingRequests.Enqueue(waiter);
            }

            Socket conn = _conn;
            try
            {
                request.Send(conn);

                //the answer is due after the request has gone out; a send that is slow but moving is bounded by the send timeout, not this one
                Volatile.Write(ref waiter.queuedAt, Environment.TickCount64);
            }
            catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is IOException)
            {
                //the connection is lost: every request that waits was sent on it
                //the receive thread finds the connection closed, and makes a new one
                sendError = e;
                _lastConnectError = e.Message;
                this.SetState(ConnectionState.Resting);
                CloseQuietly(conn);
                notifications = this.FreeAllWaitersWithError(e);
            }
        }

        private static AssetServerError DetermineErrorFromStatus(ServerResponseMsg response)
        {
            if (response.Status == ServerResponseMsg.Result.ERROR)
            {
                return new AssetServerError(response.ErrorMessage);
            }

            if (response.Status == ServerResponseMsg.Result.NOT_FOUND)
            {
                return new AssetNotFoundError("Asset " + response.AssetUUID + " was not found");
            }

            return null;
        }

        /// <summary>
        /// Checks the server response for errors and throws an exception if 
        /// there is a problem
        /// </summary>
        /// <param name="serverResponseMsg">The response from the server</param>
        private void CheckThrowError(ResponseWaiter responseWaiter)
        {
            if (responseWaiter.error != null)
            {
                throw new AssetServerError(responseWaiter.error.Message, responseWaiter.error);
            }

            AssetServerError err = DetermineErrorFromStatus(responseWaiter.response);
            if (err != null)
            {
                throw err;
            }
        }

        /// <summary>
        /// Attempts to retrieve the given asset from the server asynchronously
        /// </summary>
        /// <param name="uuid">The asset UUID as a string</param>
        /// <param name="callBack">Called once, on a thread-pool thread, with the asset or with the error: not found, a refusal, or a lost
        /// connection. If the request cannot be sent, the callback is also called with the error and the same error is thrown.</param>
        public void GetAssetAsync(string uuid, AsyncAssetCallback callBack)
        {
            uuid = Util.FixUuid(uuid);

            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.GET, uuid);

            //send request, the receive thread calls back
            this.SendRequest(request, callBack);
        }

        /// <summary>
        /// Attempts to retrieve the given asset from the server synchronously
        /// </summary>
        /// <param name="uuid">The asset UUID as a string</param>
        /// <returns>Asset</returns>
        public Asset GetAsset(string uuid)
        {
            uuid = Util.FixUuid(uuid);

            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.GET, uuid);
            
            //send request and wait for response
            ResponseWaiter responseWaiter = this.SendRequest(request, null);
            responseWaiter.waitEvent.WaitOne();

            //we got a response 
            //is there an error?
            this.CheckThrowError(responseWaiter);

            //no error, return the asset
            return responseWaiter.asset;
        }

        private const string ZERO_UUID = "00000000-0000-0000-0000-000000000000";
        private const string ZERO_ID_FIELD = "00000000000000000000000000000000";

        /// <summary>
        /// Asks the server to purge its local-flagged assets
        /// </summary>
        public void MaintPurgeLocals()
        {
            string uuid = ZERO_UUID;

            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.MAINT_PURGELOCALS, uuid);

            //send request and wait for response
            ResponseWaiter responseWaiter = this.SendRequest(request, null);
            responseWaiter.waitEvent.WaitOne();

            //we got a response 
            //is there an error?
            this.CheckThrowError(responseWaiter);
        }

        public string GetServerStatus()
        {
            string uuid = ZERO_UUID;

            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.STATUS_GET, uuid);

            //send request and wait for response
            ResponseWaiter responseWaiter = this.SendRequest(request, null);
            responseWaiter.waitEvent.WaitOne();

            //we got a response 
            //is there an error?
            this.CheckThrowError(responseWaiter);

            //ErrorMessage takes the status string out of the data field
            return responseWaiter.response.ErrorMessage;
        }

        public string GetAssetIds(string prefix)
        {
            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.STORED_ASSET_IDS_GET, prefix);

            //send request and wait for response
            ResponseWaiter responseWaiter = this.SendRequest(request, null);
            responseWaiter.waitEvent.WaitOne();

            //we got a response 
            //is there an error?
            this.CheckThrowError(responseWaiter);

            //ErrorMessage takes the status string out of the data field
            return responseWaiter.response.ErrorMessage;
        }

        /// <summary>
        /// Stores the given asset on the server
        /// </summary>
        /// <param name="asset">The asset</param>
        /// <exception cref="AssetServerError">The server refused it, or the connection was lost or went unanswered: the asset may or may not be stored</exception>
        public void PutAsset(Asset asset)
        {

            //build the request
            ClientRequestMsg request = new ClientRequestMsg(ClientRequestMsg.RequestType.PUT, asset.Uuid, asset.Serialize().data);

            //send request and wait for response
            ResponseWaiter responseWaiter = this.SendRequest(request, null);
            responseWaiter.waitEvent.WaitOne();

            //we got a response 
            //is there an error?
            this.CheckThrowError(responseWaiter);
        }

        /// <summary>
        /// Fails every waiting request, and returns the notifications to make once no lock is held. The caller holds
        /// <see cref="_sendSync"/>, so that nothing is sent between the close of a connection and this.
        /// </summary>
        private List<Action> FreeAllWaitersWithError(Exception e)
        {
            List<Action> notifications = new List<Action>();

            lock (_waitingRequests)
            {
                foreach (ResponseWaiter waiter in _waitingRequests)
                {
                    waiter.error = e;
                    waiter.waitEvent.Set();
                }

                _waitingRequests.Clear();
            }

            lock (_getResponseWaiters)
            {
                AssetServerError ase = new AssetServerError(e.Message, e);

                foreach (KeyValuePair<string, List<ResponseWaiter>> waiterPair in _getResponseWaiters)
                {
                    foreach (ResponseWaiter waiter in waiterPair.Value)
                    {
                        waiter.error = e;
                        waiter.waitEvent.Set();

                        ResponseWaiter callbackWaiter = waiter;
                        notifications.Add(() => CallCallback(callbackWaiter, ase));
                    }

                }

                _getResponseWaiters.Clear();
            }

            return notifications;
        }
    }
}
