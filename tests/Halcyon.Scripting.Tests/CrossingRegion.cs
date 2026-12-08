using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// One region of a script crossing test (handoff brief 109): a full test scene, the real script engine (<see cref="EngineInterface"/>, its loader, scheduler and master thread) and an object with
    /// one script, loaded from an asset as a region loads it. The parts of the world a script reaches for outside the engine are recorders: chat (what the script said on <c>llRegionSay</c>, which
    /// is how the tests see a script run), listens, and the HTTP and XML-RPC modules (which a bare scene does not have). Two of these are the two regions of a crossing.
    /// </summary>
    public sealed class CrossingRegion : IDisposable
    {
        /// <summary>A script's <c>llRegionSay</c> lines, in order, with the time (<see cref="System.Diagnostics.Stopwatch"/> ticks) each arrived.</summary>
        public sealed class Comm : IWorldComm
        {
            public readonly ConcurrentQueue<(string Text, long Timestamp)> Said = new ConcurrentQueue<(string, long)>();
            public readonly List<(int Handle, int Channel, string Name, string Key, string Message)> Listens = new List<(int, int, string, string, string)>();
            private int _nextHandle = 100;

            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg)
            {
                lock (Listens)
                {
                    int handle = _nextHandle++;
                    Listens.Add((handle, channel, name, id.ToString(), msg));
                    return handle;
                }
            }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID)
            {
                if (channel == 7)
                    Said.Enqueue((msg, System.Diagnostics.Stopwatch.GetTimestamp()));
            }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        /// <summary>The HTTP module of a region: requests are recorded and complete when the test says so.</summary>
        public sealed class Http : IHttpRequestModule
        {
            public readonly List<(UUID ReqId, uint LocalId, UUID ItemId)> Started = new List<(UUID, uint, UUID)>();
            /// <summary>The region each request was started in (what the engine of a script passes the module).</summary>
            public readonly List<UUID> StartedIn = new List<UUID>();
            public readonly List<(uint LocalId, UUID ItemId)> Stopped = new List<(uint, UUID)>();
            public readonly ConcurrentQueue<IServiceRequest> Completed = new ConcurrentQueue<IServiceRequest>();

            public int OutstandingRequests { get { return 0; } }
            public float RequestQueueFreeSpacePercentage { get { return 100f; } }
            public UUID StartHttpRequest(UUID sogId, uint localID, UUID itemID, string url, string[] parameters, Dictionary<string, string> headers, string body, UUID regionId)
            {
                lock (Started)
                {
                    UUID id = UUID.Random();
                    Started.Add((id, localID, itemID));
                    StartedIn.Add(regionId);
                    return id;
                }
            }
            public UUID FailHttpRequest(UUID sogId, uint localID, UUID itemID, string[] parameters, string detail, UUID regionId)
            {
                return UUID.Zero;
            }
            public void StopHttpRequest(uint localID, UUID itemID)
            {
                lock (Stopped)
                    Stopped.Add((localID, itemID));
            }
            public IServiceRequest GetNextCompletedRequest()
            {
                return Completed.TryDequeue(out IServiceRequest request) ? request : null;
            }
        }

        /// <summary>The XML-RPC module of a region: it holds nothing, and says which scripts had their channels deleted (what a script's removal does, a crossing's included).</summary>
        public sealed class NoXmlRpc : IXMLRPC
        {
            public readonly List<UUID> ChannelsDeleted = new List<UUID>();
            public UUID OpenXMLRPCChannel(uint localID, UUID itemID, UUID channelID) { return UUID.Zero; }
            public void CloseXMLRPCChannel(UUID channelKey) { }
            public bool hasRequests() { return false; }
            public void RemoteDataReply(string channel, string message_id, string sdata, int idata) { }
            public bool IsEnabled() { return false; }
            public IXmlRpcRequestInfo GetNextCompletedRequest() { return null; }
            public void RemoveCompletedRequest(UUID id) { }
            public void DeleteChannels(UUID itemID) { lock (ChannelsDeleted) ChannelsDeleted.Add(itemID); }
            public UUID SendRemoteData(uint localID, UUID itemID, string channel, string dest, int idata, string sdata) { return UUID.Zero; }
            public IServiceRequest GetNextCompletedSRDRequest() { return null; }
            public void RemoveCompletedSRDRequest(UUID id) { }
            public void CancelSRDRequests(UUID itemID) { }
            public int Port { get { return 0; } }
        }

        private sealed class NoUrls : IUrlModule
        {
            public UUID RequestURL(IScriptModule engine, SceneObjectPart host, UUID itemID) { return UUID.Zero; }
            public UUID RequestSecureURL(IScriptModule engine, SceneObjectPart host, UUID itemID) { return UUID.Zero; }
            public void ReleaseURL(string url) { }
            public void HttpResponse(UUID request, int status, string body) { }
            public void HttpContentType(UUID request, string type) { }
            public string GetHttpHeader(UUID request, string header) { return string.Empty; }
            public int GetFreeUrls() { return 0; }
            public void ScriptRemoved(UUID itemID) { }
            public void ObjectRemoved(UUID objectID) { }
        }

        /// <summary>One parcel under the whole region, owned by the object's owner, so that the region lets the object's scripts run.</summary>
        private sealed class OwnedLand : NoParcelsLandChannel
        {
            private readonly Halcyon.Region.CoreModules.World.Land.LandObject _land;
            public OwnedLand(UUID owner, Scene scene) { _land = new Halcyon.Region.CoreModules.World.Land.LandObject(owner, false, scene); }
            public override ILandObject GetLandObject(float x, float y) { return _land; }
        }

        public readonly UUID Owner = UUID.Random();
        public readonly Scene Scene;
        public readonly EngineInterface Engine;
        public readonly Comm Chat = new Comm();
        public readonly Http HttpModule;
        public readonly NoXmlRpc XmlRpc = new NoXmlRpc();

        /// <summary>The messages this region's forwarder sent to the region entered (the harness's transport is the other region's scene: no HTTP), with the answer each got.</summary>
        public readonly List<(Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage Message, int Status)> ForwardedMessages = new List<(Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage, int)>();
        public SceneObjectGroup Group;
        public SceneObjectPart Part;
        public TaskInventoryItem Item;

        /// <summary>The log lines of the engine while the region lives (a failing test says what the engine said).</summary>
        public readonly log4net.Appender.MemoryAppender Log = new log4net.Appender.MemoryAppender();
        private readonly log4net.Core.Level _previousLevel;

        public string LogText()
        {
            return string.Join("\n", Log.GetEvents().Select(e => e.RenderedMessage));
        }

        /// <param name="sharedHttp">The HTTP module the regions of the process share (the real one is shared: one queue of completed requests), or null for a module of this region's own.</param>
        public CrossingRegion(uint locX, string name, Http sharedHttp = null)
        {
            HttpModule = sharedHttp ?? new Http();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            _previousLevel = repository.Root.Level;
            repository.Root.AddAppender(Log);
            repository.Root.Level = log4net.Core.Level.Debug;
            repository.Configured = true;

            Scene = SceneHelper.CreateFullScene(1000, locX, 1000, UUID.Random(), name);
            Scene.RegisterModuleInterface<IWorldComm>(Chat);
            Scene.RegisterModuleInterface<IHttpRequestModule>(HttpModule);
            Scene.RegisterModuleInterface<IXMLRPC>(XmlRpc);
            Scene.RegisterModuleInterface<IUrlModule>(new NoUrls());
            Scene.LandChannel = new OwnedLand(Owner, Scene);

            ConfigSource config = new ConfigSource();
            config.AddConfig("Phlox");
            Engine = new EngineInterface();
            Engine.Initialize(config);
            Engine.AddRegion(Scene);
        }

        /// <summary>Puts a new object holding the script in the region, without starting it. The script's asset is stored where the engine reads it from.</summary>
        public void RezObject(UUID itemId, UUID assetId, string source)
        {
            Group = BuildObject(itemId, assetId, source, true);
            Part = Group.RootPart;
            Item = Part.Inventory.GetInventoryItem(itemId);
        }

        /// <summary>An object holding the script, made for this region: in the scene when <paramref name="inScene"/> (as <see cref="RezObject"/> puts it), or not yet, as an object that has arrived from another region is until the region adds it.</summary>
        public SceneObjectGroup BuildObject(UUID itemId, UUID assetId, string source, bool inScene)
        {
            Scene.CommsManager.AssetCache.AddAsset(
                new AssetBase(assetId, "script", (sbyte)AssetType.LSLText, UUID.Zero.ToString()) { Data = System.Text.Encoding.UTF8.GetBytes(source) }, AssetRequestInfo.InternalRequest());

            UUID owner = Owner;
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(128, 128, 30), Quaternion.Identity, Vector3.Zero, false) { Name = "crossing box" };
            part.OwnerID = owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            if (inScene)
                Scene.AddNewSceneObject(group, false);
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = itemId, AssetID = assetId, Name = "script", OwnerID = owner, CreatorID = owner, ParentID = part.UUID, ParentPartID = part.UUID,
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, BasePermissions = 0x7fffffff, CurrentPermissions = 0x7fffffff,
            };
            part.Inventory.AddInventoryItem(item, false, false);
            return group;
        }

        /// <summary>
        /// The object has crossed to <paramref name="entered"/>, which took it (its message was answered 200): this region's forwarder sends what reaches the scripts to that region's scene, which has opened a window for each script
        /// (<paramref name="acknowledged"/>), or the region entered is one of the previous minor that took the object and said nothing of forwarding. What the sender does with the object's scripts when the object is deleted here follows.
        /// </summary>
        /// <param name="crossingId">The crossing's identifier (the post's nonce): a script that crosses more than once has one for each crossing.</param>
        public void CrossedTo(CrossingRegion entered, bool acknowledged, long crossingId = 0x5EED5EED)
        {
            if (!acknowledged)
            {
                Group.ScriptCrossing = ScriptCrossing.NotForwarded;
                Scene.ScriptEventForwarder.Transport = (crossing, message) =>
                {
                    lock (ForwardedMessages)
                        ForwardedMessages.Add((message, -1));
                    return System.Threading.Tasks.Task.FromResult((0, (string)null));
                };
                return;
            }

            entered.Scene.OpenScriptForwardWindows(entered.Group.UUID, crossingId, entered.Part.Inventory.GetScripts().Select(s => s.ItemID));
            Group.ScriptCrossing = new ScriptCrossing(entered.Scene.RegionInfo, entered.Group.UUID, crossingId);
            Scene.ScriptEventForwarder.Transport = (crossing, message) =>
            {
                ScriptForwardOutcome outcome = entered.Scene.IncomingForwardedScriptEvents(crossing.ObjectId, message);
                lock (ForwardedMessages)
                    ForwardedMessages.Add((message, ScriptForwardOutcomes.StatusOf(outcome)));
                return System.Threading.Tasks.Task.FromResult((ScriptForwardOutcomes.StatusOf(outcome), ScriptForwardOutcomes.WordOf(outcome)));
            };
        }

        /// <summary>Starts the object's scripts as a region starts a crossed object's: from the state the object carries (none: a new script), with the flag of a crossing.</summary>
        public void StartScripts(ScriptStartFlags flags)
        {
            Group.CreateScriptInstances(null, flags, Scene.DefaultScriptEngine, (int)ScriptStateSource.PrimData, null);
        }

        /// <summary>
        /// Takes the compiled program of the script asset out of the compile cache on disk, which every engine of the process shares: what is left is the state of a region process that has never run the
        /// script (the first crossing of a script into a region, which compiles it there).
        /// </summary>
        public static void ForgetCompiledProgram(UUID assetId)
        {
            string directory = System.IO.Path.Combine(PhloxConstants.COMPILE_CACHE_DIR, assetId.ToString().Substring(0, PhloxConstants.CACHE_PREFIX_LEN));
            string file = System.IO.Path.Combine(directory, assetId.ToString() + PhloxConstants.COMPILED_SCRIPT_EXTENSION);
            if (System.IO.File.Exists(file))
                System.IO.File.Delete(file);
        }

        /// <summary>How many times the engines of the process have said they compiled the asset.</summary>
        public int Compiles(UUID assetId)
        {
            return Log.GetEvents().Count(e => e.RenderedMessage.StartsWith("[Phlox]: Compiled script " + assetId));
        }

        /// <summary>What the script has said so far.</summary>
        public List<string> Said { get { return Chat.Said.Select(s => s.Text).ToList(); } }

        public bool WaitFor(string said, int milliseconds = 20000)
        {
            return System.Threading.SpinWait.SpinUntil(() => Chat.Said.Any(s => s.Text == said), milliseconds);
        }

        public void Dispose()
        {
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            repository.Root.RemoveAppender(Log);
            repository.Root.Level = _previousLevel;
            try { Engine.RemoveRegion(Scene); } catch (Exception) { }
            try { SceneHelper.TearDownScene(Scene); } catch (Exception) { }
        }
    }
}
