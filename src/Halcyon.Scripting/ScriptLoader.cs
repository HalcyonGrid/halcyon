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
using Halcyon.Framework;
using System.IO;

using LibreMetaverse;
using Halcyon.Phlox.VM;
using log4net;
using System.Reflection;
using System.Diagnostics;

using Halcyon.Phlox.Serialization;
using Halcyon.Scripting.Shared.Api;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Loads a script. Searches for it from the most efficient source (bytecode already in memory)
    /// to the least efficient source (asset request and compilation)
    /// </summary>
    internal class ScriptLoader
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        
        private AssetStore _assetCache;

        private ExecutionScheduler _exeScheduler;

        private StateManager _stateManager;
        public StateManager StateManager
        {
            get
            {
                return _stateManager;
            }

            set
            {
                _stateManager = value;
            }
        }
        
        /// <summary>
        /// A script that is loaded into memory with a reference count
        /// </summary>
        private class LoadedScript
        {
            public CompiledScript Script;
            public int RefCount;
        }

        /// <summary>
        /// A compiled program is the script asset and the compiler-output version it was compiled under: an instance restored from a state saved on version 1 and an instance of the same asset that
        /// starts on the current compiler's program are different programs and live side by side (ADR 0047, amendment 2026-11-24).
        /// </summary>
        private readonly record struct ProgramKey(UUID AssetId, int Version)
        {
            public static ProgramKey Of(CompiledScript script)
            {
                return new ProgramKey(script.AssetId, PhloxConstants.CompilerOutputVersionOf(script));
            }
        }

        /// <summary>
        /// Scripts loaded with the script asset UUID and compiler-output version as the key
        /// </summary>
        private Dictionary<ProgramKey, LoadedScript> _loadedScripts = new Dictionary<ProgramKey, LoadedScript>();

        /// <summary>
        /// Scripts waiting to be loaded or unloaded, accessing this list must be done with a lock as requests
        /// come from outside of the engine thread
        /// </summary>
        private LinkedList<LoadUnloadRequest> _outstandingLoadUnloadRequests = new LinkedList<LoadUnloadRequest>();

        /// <summary>
        /// Locks the _waitingForAssetServer list and the _waitingForCompilation queue
        /// </summary>
        private object _assetAndCompileLock = new object();

        /// <summary>
        /// Load requests waiting on the asset server for the script
        /// </summary>
        private Dictionary<UUID, List<LoadUnloadRequest>> _waitingForAssetServer = new Dictionary<UUID, List<LoadUnloadRequest>>();
        
        /// <summary>
        /// Called after an asset has been retrieved from the asset server to wake up the master scheduler
        /// </summary>
        private WorkArrivedDelegate _workArrived;

        private class LoadedAsset
        {
            public uint LocalId;
            public UUID ItemId;
            public UUID AssetId;
            public string ScriptText;
            public List<LoadUnloadRequest> Requests;
        }

        /// <summary>
        /// List of assets waiting for compilation
        /// </summary>
        private Queue<LoadedAsset> _waitingForCompilation = new Queue<LoadedAsset>();

        /// <summary>
        /// Used to measure compilation time
        /// </summary>
        private Stopwatch _stopwatch = new Stopwatch();

        /// <summary>
        /// The parent engine interface
        /// </summary>
        private EngineInterface _engineInterface;

        /// <summary>
        /// Requests for loaded script bytecode get queued here. This list must use locking because
        /// the requests come from outside of the engine thread
        /// </summary>
        private Queue<RetrieveBytecodeRequest> _outstandingBytecodeRequests = new Queue<RetrieveBytecodeRequest>();

        /// <summary>
        /// The number of scripts that have been unloaded that we keep in the cache
        /// </summary>
        private const int MAX_CACHED_UNLOADED_SCRIPTS = 128;

        /// <summary>
        /// Cache that is utilized for scripts that have been unloaded to limit the 
        /// amount of disk thrasing that can happen when scripted objects are repeatedly 
        /// added and deleted from the scene
        /// </summary>
        private LRUCache<ProgramKey, CompiledScript> _unloadedScriptCache = new LRUCache<ProgramKey, CompiledScript>(MAX_CACHED_UNLOADED_SCRIPTS);

        /// <summary>The directory that holds the compile cache of every compiler-output version (<see cref="PhloxConstants.COMPILE_CACHE_ROOT"/>; a test's own).</summary>
        private readonly string _cacheRoot;

        /// <summary>The oldest compiler-output version a saved state may be restored on (<see cref="PhloxConstants.OldestSupportedCompilerOutputVersion"/>; a test lowers or raises it).</summary>
        internal int OldestSupportedVersion = PhloxConstants.OldestSupportedCompilerOutputVersion;

        public ScriptLoader(AssetStore assetCache, ExecutionScheduler exeScheduler,
            WorkArrivedDelegate workArrived, EngineInterface engineInterface)
            : this(assetCache, exeScheduler, workArrived, engineInterface, PhloxConstants.COMPILE_CACHE_ROOT)
        {
        }

        /// <summary>A loader over the compile cache in <paramref name="cacheRoot"/> (a test's own directory).</summary>
        internal ScriptLoader(AssetStore assetCache, ExecutionScheduler exeScheduler,
            WorkArrivedDelegate workArrived, EngineInterface engineInterface, string cacheRoot)
        {
            _assetCache = assetCache;
            _exeScheduler = exeScheduler;
            _workArrived = workArrived;
            _engineInterface = engineInterface;
            _cacheRoot = cacheRoot;
            this.CreateDirectoryStructure();
        }

        private string CurrentCacheDir
        {
            get { return PhloxConstants.CompileCacheDirFor(_cacheRoot, PhloxConstants.CompilerOutputVersion); }
        }

        private void CreateDirectoryStructure()
        {
            Directory.CreateDirectory(this.CurrentCacheDir);
        }

        /// <summary>The most programs one crossed object's arrival gets ready ahead of its scripts (the rest load as they always did).</summary>
        internal const int MAX_PREPARED_PER_OBJECT = 32;

        private readonly Queue<UUID> _outstandingPrepare = new Queue<UUID>();

        /// <summary>
        /// Asks the loader to get the programs of the script assets ready: a crossed object has arrived and its scripts will be asked to load once it is in the region, which is
        /// after the time it takes to build it into the scene. A program that is not loaded, not recently unloaded and not on disk is read and compiled now, and one that is on disk is read now, so that
        /// the load finds it in the cache of unloaded programs instead of doing that work then. Only asks: the work is the loader's, on its own thread.
        /// </summary>
        public void PostPrepareRequest(IEnumerable<UUID> assetIds)
        {
            int count = 0;
            lock (_outstandingPrepare)
            {
                foreach (UUID assetId in assetIds)
                {
                    if (assetId == UUID.Zero || ++count > MAX_PREPARED_PER_OBJECT)
                        continue;
                    _outstandingPrepare.Enqueue(assetId);
                }
            }

            if (count > 0)
                _workArrived();
        }

        public void PostLoadUnloadRequest(LoadUnloadRequest req)
        {
            lock (_outstandingLoadUnloadRequests)
            {
                _outstandingLoadUnloadRequests.AddFirst(req);
            }

            _workArrived();
        }

        public virtual WorkStatus DoWork()
        {
            //programs to get ready ahead of their scripts? (before the loads, which they are for)
            bool prepareStatus = CheckAndPrepareProgram();

            //do we have outstanding unload requests?
            bool lrqStatus = CheckAndPerformLoadUnloadRequest();

            //do we have outstanding asset responses?
            bool compStatus = CheckAndCompileScript();

            //how about requests for compiled script assets?
            bool byteCodeReqStatus = CheckAndRetrieveBytecodes();

            return new WorkStatus
            {
                WorkWasDone = prepareStatus || lrqStatus || compStatus || byteCodeReqStatus,
                WorkIsPending = this.WorkIsPending(), 
                NextWakeUpTime = UInt64.MaxValue
            };
        }

        // Returns true if it found the script loaded and decremented the refcount.
        internal virtual bool PerformUnloadRequest(LoadUnloadRequest unloadReq)
        {
            bool rc = false;

            // Find based on the item ID
            Halcyon.Phlox.VM.Interpreter loadedScript = _exeScheduler.FindScript(unloadReq.ItemId);

            if (loadedScript != null)
            {
                //tell the scheduler the script needs to be pulled
                _exeScheduler.DoUnload(unloadReq.ItemId, unloadReq);

                //tell the async command manager that it needs to remove this script
                AsyncCommandManager.RemoveScript(_engineInterface, unloadReq.LocalId, unloadReq.ItemId, unloadReq.CrossedInto);

                //tell the state manager to remove this script
                _stateManager.ScriptUnloaded(unloadReq.ItemId);

                //decref and unload if refcount is 0 based on the Asset ID and the compiler-output version of the program
                rc = this.ReleaseProgram(loadedScript.Script);
            }

            // Callback here because if the Item ID was not found, the callback would be meaningless
            if (unloadReq.PostUnloadCallback != null)
            {
                // Now call the completion callback (e.g. now that it is safe for the script to be removed in the delete case).
                unloadReq.PostUnloadCallback(unloadReq.Prim, unloadReq.ItemId, unloadReq.CallbackParams.AllowedDrop, unloadReq.CallbackParams.FireEvents, unloadReq.CallbackParams.ReplaceArgs);
            }

            return rc;
        }

        /// <summary>One instance of the program has gone: its count falls, and a program no instance holds moves to the cache of unloaded programs. False when the program was not loaded.</summary>
        internal bool ReleaseProgram(CompiledScript script)
        {
            ProgramKey key = ProgramKey.Of(script);
            LoadedScript reffedScript;
            if (!_loadedScripts.TryGetValue(key, out reffedScript))
                return false;

            if (--reffedScript.RefCount == 0)
            {
                _loadedScripts.Remove(key);
                _unloadedScriptCache.Add(key, script);
            }

            return true;
        }

        /// <summary>For tests: how many instances hold the program of the asset compiled under the version, 0 when it is not loaded.</summary>
        internal int ReferenceCount(UUID assetId, int version)
        {
            return _loadedScripts.TryGetValue(new ProgramKey(assetId, version), out LoadedScript loaded) ? loaded.RefCount : 0;
        }

        private bool CheckAndPrepareProgram()
        {
            UUID assetId;
            lock (_outstandingPrepare)
            {
                if (_outstandingPrepare.Count == 0)
                    return false;
                assetId = _outstandingPrepare.Dequeue();
            }

            try
            {
                this.PrepareProgram(assetId);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Only a head start: the script loads as usual, and says why it cannot. IDs and the exception's type.
                _log.DebugFormat("[Phlox]: Preparing the program of script asset {0} failed ({1}); it loads when the script does", assetId, e.GetType().Name);
            }

            return true;
        }

        /// <summary>
        /// A program the scripts of an arriving object will want. In memory (loaded, or recently unloaded): nothing to do. On disk: read into the cache of unloaded programs, which is where a load looks
        /// before it looks at the disk. Nowhere: fetched and compiled as a load would (<see cref="AssetReceived"/>, <see cref="CheckAndCompileScript"/>), with no request waiting on it, so that the
        /// program ends in that cache; a load that comes while the asset is being fetched joins the wait (<see cref="AddAssetWait"/>) and gets the same compile.
        /// </summary>
        private void PrepareProgram(UUID assetId)
        {
            ProgramKey key = new ProgramKey(assetId, PhloxConstants.CompilerOutputVersion);
            if (_loadedScripts.ContainsKey(key) || _unloadedScriptCache.Contains(key))
                return;

            CompiledScript fromDisk = this.ReadCachedProgram(assetId, UUID.Zero);
            if (fromDisk != null)
            {
                _unloadedScriptCache.Add(key, fromDisk);
                return;
            }

            lock (_assetAndCompileLock)
            {
                if (_waitingForAssetServer.ContainsKey(assetId))
                    return;     // a load is already waiting on it
                _waitingForAssetServer.Add(assetId, new List<LoadUnloadRequest>());
            }

            _assetCache.GetAsset(assetId, delegate(UUID i, AssetBase a) { this.AssetReceived(0, UUID.Zero, i, a); }, AssetRequestInfo.InternalRequest());
        }

        private bool CheckAndCompileScript()
        {
            LoadedAsset loadedScript;
            lock (_assetAndCompileLock)
            {
                if (_waitingForCompilation.Count == 0)
                {
                    return false;
                }

                loadedScript = _waitingForCompilation.Dequeue();
            }


            List<Halcyon.Phlox.Types.ILSLListener> subListeners = new List<Halcyon.Phlox.Types.ILSLListener>();
            foreach (LoadUnloadRequest request in loadedScript.Requests)
            {
                if (request.Listener != null)
                {
                    subListeners.Add(new CompilationListenerAdaptor(request.Listener));
                }
            }

            //perform compilation
            Halcyon.Phlox.Glue.CompilerFrontend frontend;
            if (subListeners.Count == 0)
            {
                frontend = new Halcyon.Phlox.Glue.CompilerFrontend(new LogOutputListener(loadedScript.Requests));
            }
            else
            {
                frontend = new Halcyon.Phlox.Glue.CompilerFrontend(new MulticastCompilerListener(subListeners));
            }

            // Requests whose new version has been handed to BeginScriptRun (which, for a reload, unloads the old
            // version first). Those are not touched again if something later throws.
            HashSet<LoadUnloadRequest> started = new HashSet<LoadUnloadRequest>();

            try
            {
                _stopwatch.Start();
                CompiledScript comp = ScriptingMetrics.TimeCompile(() => frontend.Compile(loadedScript.ScriptText));
                _stopwatch.Stop();

                if (comp != null)
                {
                    comp.AssetId = loadedScript.AssetId;
                    // Everything that is compiled is compiled by the current compiler: a new item, an edit, a reload (never to fit a saved state of an older one).
                    comp.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;

                    //save the script
                    this.CacheCompiledScript(comp);

                    _log.InfoFormat("[Phlox]: Compiled script {0} ({1}ms) in {2}", loadedScript.AssetId, _stopwatch.ElapsedMilliseconds, loadedScript.LocalId);

                    foreach (LoadUnloadRequest request in loadedScript.Requests)
                    {
                        started.Add(request);
                        this.BeginScriptRun(request, comp);
                    }

                    if (loadedScript.Requests.Count == 0)
                    {
                        // Compiled ahead of its scripts (PrepareProgram): nothing runs it yet, and it waits where a program no script holds waits, for the load.
                        _unloadedScriptCache.Add(ProgramKey.Of(comp), comp);
                    }
                    else
                    {
                        _loadedScripts[ProgramKey.Of(comp)] = new LoadedScript { Script = comp, RefCount = loadedScript.Requests.Count };
                    }
                }
                else
                {
                    _log.ErrorFormat("[Phlox]: Compilation failed for {0} item {1} in {2}", loadedScript.AssetId, loadedScript.ItemId, loadedScript.LocalId);
                    this.StopReloadedScriptsWithoutNewVersion(loadedScript.Requests, started);
                }

                return true;
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[Phlox]: Exception while compiling {0} item {1} in {2}: {3}", loadedScript.AssetId, loadedScript.ItemId, loadedScript.LocalId, e);
                this.StopReloadedScriptsWithoutNewVersion(loadedScript.Requests, started);
            }
            finally
            {
                frontend.Listener.CompilationFinished();
                _stopwatch.Reset();
            }

            return false;
        }

        /// <summary>
        /// A saved script whose new version could not be started must not go on running the old one: in Second Life a
        /// script that does not compile is not running, and the viewer's Running box shows it unchecked. A reload
        /// otherwise unloads the old instance only in BeginScriptRun, after a successful compile. Requests that are not
        /// reloads (a new script has no old instance) and requests already handed to BeginScriptRun are left alone.
        /// </summary>
        private void StopReloadedScriptsWithoutNewVersion(IEnumerable<LoadUnloadRequest> requests, ICollection<LoadUnloadRequest> started)
        {
            foreach (LoadUnloadRequest request in requests)
            {
                if (request.RequestType != LoadUnloadRequest.LUType.Reload || started.Contains(request))
                {
                    continue;
                }

                try
                {
                    // Once the instance is out of the scheduler, GetScriptRunning (ScriptRunningRequest) answers false.
                    this.PerformUnloadRequest(request);
                    _log.InfoFormat("[Phlox]: Stopped item {0}: its new version did not compile", request.ItemId);
                }
                catch (Exception e)
                {
                    _log.ErrorFormat("[Phlox]: Could not stop item {0} after its new version failed to compile: {1}", request.ItemId, e);
                }
            }
        }

        /// <summary>
        /// Puts the program in the compile cache. It is written to a file of its own beside its place and renamed over it, so that the file under the program's name is always a whole one, whatever
        /// interrupts the writing and whoever else writes the same program. A program that cannot be cached is logged and runs all the same: it is compiled again when it is next wanted.
        /// </summary>
        private void CacheCompiledScript(CompiledScript comp)
        {
            string scriptPath = this.CachedProgramPath(comp.AssetId);
            string unfinished = scriptPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(scriptPath));

                SerializedScript script = SerializedScript.FromCompiledScript(comp);
                using (FileStream f = new FileStream(unfinished, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    this.WriteProgram(f, script);
                    // On the disk before it takes the name: a rename that outlives the contents after a power cut would leave an empty program.
                    f.Flush(true);
                }

                File.Move(unfinished, scriptPath, true);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                _log.WarnFormat("[Phlox]: The compiled program of script asset {0} could not be written to {1}: {2}", comp.AssetId, scriptPath, e.Message);
                this.DeleteUnfinished(unfinished);
            }
        }

        private void DeleteUnfinished(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Nothing reads a file of this name.
                _log.DebugFormat("[Phlox]: Could not delete {0}: {1}", path, e.Message);
            }
        }

        /// <summary>Writes the program to the open file.</summary>
        internal virtual void WriteProgram(Stream file, SerializedScript script)
        {
            ProtoBuf.Serializer.Serialize(file, script);
        }

        private bool CheckAndPerformLoadUnloadRequest()
        {
            LinkedListNode<LoadUnloadRequest> lrq;
            lock (_outstandingLoadUnloadRequests)
            {
                if (_outstandingLoadUnloadRequests.Count > 0)
                {
                    lrq = _outstandingLoadUnloadRequests.First;
                    _outstandingLoadUnloadRequests.RemoveFirst();
                }
                else
                {
                    return false;
                }
            }

            switch (lrq.Value.RequestType)
            {
                case LoadUnloadRequest.LUType.Load:
                    return this.PerformLoadRequest(lrq.Value);

                case LoadUnloadRequest.LUType.Unload:
                    return this.PerformUnloadRequest(lrq.Value);

                case LoadUnloadRequest.LUType.Reload:
                    return this.PerformReloadRequest(lrq.Value);
            }

            return false;
        }

        private bool PerformReloadRequest(LoadUnloadRequest loadUnloadRequest)
        {
            return this.PerformLoadRequest(loadUnloadRequest);
        }

        private bool PerformLoadRequest(LoadUnloadRequest lrq)
        {
            //look up the asset id
            UUID scriptAssetId = this.FindAssetId(lrq);

            if (scriptAssetId != UUID.Zero)
            {
                try
                {
                    //a saved state of an older compiler runs on the compiled program it was saved on, when that is still there
                    if (TryStartOnProgramOfSavedState(scriptAssetId, lrq))
                    {
                        return true;
                    }

                    //we try to load a script the most efficient way possible.
                    //these if statements are ordered from most efficient to least

                    if (TryStartSharedScript(scriptAssetId, lrq))
                    {
                        return true;
                    }
                    else if (TryStartScriptFromUnloadedCache(scriptAssetId, lrq))
                    {
                        return true;
                    }
                    else if (TryStartScriptFromSerializedData(scriptAssetId, lrq))
                    {
                        return true;
                    }
                    else if (TryStartCachedScript(scriptAssetId, lrq))
                    {
                        return true;
                    }
                    else
                    {
                        SubmitAssetLoadRequest(lrq);
                        return true;
                    }
                }
                catch (LoaderException e)
                {
                    _log.ErrorFormat("[Phlox]: Could not load script: " + e.Message);
                }
            }

            return false;
        }

        /// <summary>
        /// A saved state is a position in the compiled program of the compiler that was current when it was saved (ADR 0047, amendment 2026-11-24), so a state of an older version is restored onto the
        /// program of that version, found where the build that compiled it cached it: a program already loaded, one recently unloaded, <c>v&lt;N&gt;</c> of the compile cache, and for version 1 also the
        /// flat directory a 0.9.x install holds. The state is dropped, and the script starts as a new one on the current compiler's program (which is never compiled to fit a state), when the state is newer
        /// than this build's compiler (a downgrade), older than the oldest this build runs, the old program is not there or does not read, or the state does not fit the program (<see cref="RuntimeStateValidator"/>).
        /// Returns true when the script was started here; false for no state, a state of the current version, and a dropped one (the caller starts it as it starts any script).
        /// </summary>
        private bool TryStartOnProgramOfSavedState(UUID scriptAssetId, LoadUnloadRequest lrq)
        {
            RuntimeState state = this.StateOf(lrq);
            if (state == null)
                return false;

            int stateVersion = state.CompilerOutputVersion == 0 ? 1 : state.CompilerOutputVersion;
            if (stateVersion == PhloxConstants.CompilerOutputVersion)
                return false;

            string reason;
            if (stateVersion > PhloxConstants.CompilerOutputVersion)
            {
                reason = "that is newer than this region's compiler";
            }
            else if (stateVersion < this.OldestSupportedVersion)
            {
                reason = "that is older than the oldest this region runs (" + this.OldestSupportedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            }
            else
            {
                reason = TryStartOlderScript(scriptAssetId, lrq, state, stateVersion);
                if (reason == null)
                    return true;
            }

            // Info, once per script that loses its state: the operator is told that a script restarted, and why.
            _log.InfoFormat("[Phlox]: The saved state of script item {0} (asset {1}) was saved on compiler output version {2}, {3}: the state is not used and the script starts as a new one.",
                lrq.ItemId, scriptAssetId, stateVersion, reason);
            lrq.LoadedState = null;
            return false;
        }

        /// <summary>Starts the script on the program of the older version, restoring <paramref name="state"/>. Null when it did; else why not (the state is not to be used).</summary>
        private string TryStartOlderScript(UUID scriptAssetId, LoadUnloadRequest lrq, RuntimeState state, int version)
        {
            ProgramKey key = new ProgramKey(scriptAssetId, version);
            CompiledScript program;
            string found;

            LoadedScript shared;
            bool wasLoaded = _loadedScripts.TryGetValue(key, out shared);
            bool wasUnloaded = false;
            if (wasLoaded)
            {
                program = shared.Script;
                found = "shared";
            }
            else if (wasUnloaded = _unloadedScriptCache.TryGetValue(key, out program))
            {
                found = "recovered";
            }
            else
            {
                program = this.ReadOlderProgram(scriptAssetId, version, out found);
                if (program == null)
                    return "and the compiled program of that version is not in the cache of this region";
            }

            string problem = RuntimeStateValidator.Check(program, state);
            if (problem != null)
            {
                return "and it does not fit the compiled program of that version (" + problem + ")";
            }

            ClearSerializedScriptData(lrq, scriptAssetId);

            _log.InfoFormat("[Phlox]: Starting {0} script {1} (compiler output version {2}, this region's is {3}) in item {4} owner {5} part {6}, restoring its saved state",
                found, scriptAssetId, version, PhloxConstants.CompilerOutputVersion, lrq.ItemId, lrq.Prim.ParentGroup.OwnerID, lrq.Prim.LocalId);
            BeginScriptRun(lrq, program);

            // Only once the script has started does the program go into the tables, as for every other start: a state that was refused, or a hand-off to the scheduler that threw, leaves nothing behind.
            if (wasLoaded)
            {
                //only adjust ref counts if this is not a reload
                if (lrq.RequestType != LoadUnloadRequest.LUType.Reload)
                {
                    shared.RefCount++;
                }
            }
            else
            {
                if (wasUnloaded)
                {
                    _unloadedScriptCache.Remove(key);
                }
                _loadedScripts[key] = new LoadedScript { Script = program, RefCount = 1 };
            }

            return null;
        }

        /// <summary>
        /// The compiled program of the asset, as the build of that compiler-output version cached it: <c>v&lt;N&gt;/&lt;prefix&gt;/&lt;asset&gt;.plx</c>, and for version 1 the flat <c>&lt;prefix&gt;/&lt;asset&gt;.plx</c> of
        /// a build from before the cache was keyed by version. Null when there is none, or it does not read (logged: it is the one thing an operator can repair).
        /// </summary>
        private CompiledScript ReadOlderProgram(UUID scriptAssetId, int version, out string found)
        {
            List<string> directories = new List<string> { PhloxConstants.CompileCacheDirFor(_cacheRoot, version) };
            if (version == 1)
            {
                directories.Add(PhloxConstants.LegacyCompileCacheDirFor(_cacheRoot));
            }

            foreach (string directory in directories)
            {
                string path = Path.Combine(this.LookupDirectoryFromId(directory, scriptAssetId), scriptAssetId.ToString() + PhloxConstants.COMPILED_SCRIPT_EXTENSION);
                if (!File.Exists(path))
                    continue;

                try
                {
                    CompiledScript program = this.ReadProgram(path, scriptAssetId);
                    program.CompilerOutputVersion = version;
                    found = "cached";
                    return program;
                }
                catch (Exception e)
                {
                    _log.WarnFormat("[Phlox]: The compiled program {0} of script asset {1} could not be read: {2}", path, scriptAssetId, e.Message);
                }
            }

            found = null;
            return null;
        }

        /// <summary>
        /// This function attempts to load a script from the unloaded script cache
        /// </summary>
        /// <param name="scriptAssetId">The asset ID for the script to be loaded</param>
        /// <param name="lrq">The request that is causing the load</param>
        /// <returns></returns>
        private bool TryStartScriptFromUnloadedCache(UUID scriptAssetId, LoadUnloadRequest lrq)
        {
            CompiledScript compiledScript;
            ProgramKey key = new ProgramKey(scriptAssetId, PhloxConstants.CompilerOutputVersion);

            if (_unloadedScriptCache.TryGetValue(key, out compiledScript))
            {
                _log.InfoFormat("[Phlox]: Starting recovered script {0} in item {1} group {2} part {3}", scriptAssetId, lrq.ItemId, lrq.Prim.ParentGroup.LocalId, lrq.Prim.LocalId);

                //remove the script from the unloaded cache for good measure since it is now loaded again
                _unloadedScriptCache.Remove(key);

                //check the part in the load request for this script.
                //even though we're not using the passed in script asset, 
                //we should still do cleanup
                ClearSerializedScriptData(lrq, scriptAssetId);

                BeginScriptRun(lrq, compiledScript);
                _loadedScripts[key] = new LoadedScript { Script = compiledScript, RefCount = 1 };
                return true;
            }

            return false;
        }

        private bool TryStartScriptFromSerializedData(UUID scriptAssetId, LoadUnloadRequest lrq)
        {
            if (lrq.Prim.SerializedScriptByteCode == null) return false;

            byte[] serializedCompiledScript;
            if (lrq.Prim.SerializedScriptByteCode.TryGetValue(scriptAssetId, out serializedCompiledScript))
            {
                //deserialize and load
                using (MemoryStream ms = new MemoryStream(serializedCompiledScript))
                {
                    Halcyon.Phlox.Serialization.SerializedScript script = ProtoBuf.Serializer.Deserialize<Halcyon.Phlox.Serialization.SerializedScript>(ms);
                    if (script == null)
                    {
                        _log.ErrorFormat("[Phlox]: LOADER: Script data contained in prim failed to deserialize");
                        ClearSerializedScriptData(lrq, scriptAssetId);
                        return false;
                    }
                    else
                    {
                        CompiledScript compiledScript = script.ToCompiledScript();
                        // The serialised program carries no version: it comes from this build's own ReserializeScript, which holds only programs of the current compiler (nothing of it crosses a wire:
                        // RemoteObjectRules.DropWireBytecode), and a saved state of another version never reaches here (TryStartOnProgramOfSavedState).
                        compiledScript.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;

                        _log.InfoFormat("[Phlox]: Starting contained script {0} in item {1} group {2} part {3}", scriptAssetId, lrq.ItemId, lrq.Prim.ParentGroup.LocalId, lrq.Prim.LocalId);

                        BeginScriptRun(lrq, compiledScript);
                        _loadedScripts[ProgramKey.Of(compiledScript)] = new LoadedScript { Script = compiledScript, RefCount = 1 };
                        return true;
                    }
                }
            }

            return false;
        }

        internal virtual bool SubmitAssetLoadRequest(LoadUnloadRequest lrq)
        {
            UUID scriptAssetId = this.FindAssetId(lrq);

            if (scriptAssetId != UUID.Zero)
            {
                if (AddAssetWait(scriptAssetId, lrq))
                {
                    _assetCache.GetAsset(scriptAssetId, delegate(UUID i, AssetBase a) { this.AssetReceived(lrq.Prim.LocalId, lrq.ItemId, i, a); }, AssetRequestInfo.InternalRequest());
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// Tracks a wait on the asset server
        /// </summary>
        /// <param name="scriptAssetId"></param>
        /// <param name="lrq"></param>
        /// <returns>True if a request should be sent, false if not (already in progress)</returns>
        internal bool AddAssetWait(UUID scriptAssetId, LoadUnloadRequest lrq)
        {
            lock (_assetAndCompileLock)
            {
                List<LoadUnloadRequest> waitingRequests;
                if (_waitingForAssetServer.TryGetValue(scriptAssetId, out waitingRequests))
                {
                    //we already have another script waiting for load with the same UUID,
                    //add this one to the waiting list
                    waitingRequests.Add(lrq);
                    return false;
                }
                else
                {
                    //the asset was read and is waiting for its compile: the load joins that compile (one compile for the asset, not a second read and a second compile)
                    foreach (LoadedAsset waitingToCompile in _waitingForCompilation)
                    {
                        if (waitingToCompile.AssetId == scriptAssetId)
                        {
                            waitingToCompile.Requests.Add(lrq);
                            return false;
                        }
                    }

                    //no one waiting for this asset yet, create a new entry
                    _waitingForAssetServer.Add(scriptAssetId, new List<LoadUnloadRequest>() { lrq });
                    return true;
                }
            }
        }

        internal void AssetReceived(uint localId, UUID itemId, UUID assetId, AssetBase asset)
        {
            lock (_assetAndCompileLock)
            {
                List<LoadUnloadRequest> waitingRequests;
                if (_waitingForAssetServer.TryGetValue(assetId, out waitingRequests))
                {
                    _waitingForAssetServer.Remove(assetId);

                    if (asset == null)
                    {
                        _log.ErrorFormat("[Phlox]: Asset not found for script {0}", assetId);
                        return;
                    }

                    //we have the asset, verify it, and signal that work has arrived
                    if (asset.Type != (sbyte)AssetType.LSLText)
                    {
                        _log.ErrorFormat("[Phlox]: Invalid asset type received from asset server. " +
                            "Expected LSLText, got {0}", asset.Type);
                        return;
                    }

                    string scriptText = LibreMetaverse.Utils.BytesToString(asset.Data);
                    _waitingForCompilation.Enqueue(new LoadedAsset { LocalId = localId, ItemId = itemId, AssetId = assetId, Requests = waitingRequests, ScriptText = scriptText });
                    _workArrived();
                }
                else
                {
                    _log.ErrorFormat("[Phlox]: Received an asset for a script im not waiting for {0}", assetId);
                }
            }
        }

        /// <summary>
        /// Try to load a script from disk and start it up
        /// </summary>
        /// <param name="scriptAssetId"></param>
        /// <param name="lrq"></param>
        /// <returns></returns>
        private bool TryStartCachedScript(UUID scriptAssetId, LoadUnloadRequest lrq)
        {
            //check in the cache directory for compiled scripts
            CompiledScript script = this.ReadCachedProgram(scriptAssetId, lrq.ItemId);
            if (script != null)
            {
                _log.InfoFormat("[Phlox]: Starting cached script {0} in item {1} owner {2} part {3}", scriptAssetId, lrq.ItemId, lrq.Prim.ParentGroup.OwnerID, lrq.Prim.LocalId);

                BeginScriptRun(lrq, script);
                _loadedScripts[ProgramKey.Of(script)] = new LoadedScript { Script = script, RefCount = 1 };
                return true;
            }

            return false;
        }

        internal virtual void BeginScriptRun(LoadUnloadRequest lrq, CompiledScript script)
        {
            RuntimeState state = AcceptState(script, this.StateOf(lrq), lrq.ItemId);

            //if this is a reload, we unload first
            if (lrq.RequestType == LoadUnloadRequest.LUType.Reload)
            {
                this.PerformUnloadRequest(lrq);
            }

            try
            {
                this.FinishLoading(lrq, script, state);
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[Phlox]: Error when informing scheduler of script load. Script: {0} Item: {1} Group: {2} Part: {3}. {4}", script.AssetId, lrq.ItemId, lrq.Prim.ParentGroup.LocalId, lrq.Prim.LocalId, e);
                throw;
            }

            // The script has started: only now does a state the object carried leave it (used, or refused by AcceptState). Any exit before this point leaves it on the object.
            this.DiscardStateOfPrim(lrq);
        }

        /// <summary>Takes the state the request found on the object off it. Nothing for a state of the region's disk.</summary>
        internal virtual void DiscardStateOfPrim(LoadUnloadRequest lrq)
        {
            if (lrq.StateSource == Halcyon.Region.Framework.ScriptStateSource.PrimData)
            {
                _stateManager.DiscardStateFromPrim(lrq.ItemId, lrq.OldItemId, lrq.Prim);
            }
        }

        /// <summary>Hands the loaded program and the state it restores (null for a new script) to the scheduler, which starts the script.</summary>
        internal virtual void FinishLoading(LoadUnloadRequest lrq, CompiledScript script, RuntimeState state)
        {
            _exeScheduler.FinishedLoading(lrq, script, state);
        }

        /// <summary>
        /// A state that was loaded (from disk, or from the object that crossed in from another region) is used only when it fits the script it will run on: the interpreter trusts its state, and an
        /// exception from a bad one in the scheduler's loop outside a tick would disable the script engine of the region (<see cref="RuntimeStateValidator"/>). A state that does not fit is dropped
        /// and the script starts as a new one, as for a state that could not be read.
        /// </summary>
        internal static RuntimeState AcceptState(CompiledScript script, RuntimeState state, UUID itemId)
        {
            return AcceptState(script, state, itemId, PhloxConstants.CompilerOutputVersionOf(script));
        }

        /// <param name="programVersion">The compiler-output version of the program the state would run on.</param>
        internal static RuntimeState AcceptState(CompiledScript script, RuntimeState state, UUID itemId, int programVersion)
        {
            if (state == null)
                return null;

            // The compiler stamp (ADR 0047 point 3), before anything else is read from the state: a state is a position in the code of the compiler it was saved on, so it is used only on a program of that
            // version. (The loader looks for that program first: TryStartOnProgramOfSavedState; what reaches here from another version is a state whose program was not found.) No version (0) is a state
            // saved before the stamp existed, by the compiler that became version 1.
            int stateVersion = state.CompilerOutputVersion == 0 ? 1 : state.CompilerOutputVersion;
            if (stateVersion != programVersion)
            {
                _log.DebugFormat("[Phlox]: The saved state of script item {0} (asset {1}) was captured under compiler output version {2} and the compiled program it would run on is version {3}: the state is not used and the script starts as a new one.",
                    itemId, script?.AssetId, state.CompilerOutputVersion, programVersion);
                return null;
            }

            string problem = RuntimeStateValidator.Check(script, state);
            if (problem == null)
                return state;

            _log.WarnFormat("[Phlox]: The saved state of script item {0} (asset {1}) is not used: {2}. The script starts as a new one.", itemId, script?.AssetId, problem);
            return null;
        }

        /// <summary>
        /// The current compiler's program of the asset as the compile cache holds it, or null when there is none to use: no file, or one that cannot be read (logged; the caller compiles the script again
        /// from its source, which replaces the file). Whatever reading the file throws says that about the file, except a lack of memory. A file cut at the end of a field reads without an error, so
        /// the program must also name the asset: that name is the last thing written.
        /// </summary>
        /// <param name="itemId">The script item that wants the program; zero when it is read ahead of the items.</param>
        private CompiledScript ReadCachedProgram(UUID scriptAssetId, UUID itemId)
        {
            string scriptPath = this.CachedProgramPath(scriptAssetId);
            if (!File.Exists(scriptPath))
                return null;

            string problem;
            try
            {
                CompiledScript script = this.ReadProgram(scriptPath, scriptAssetId);
                if (script.AssetId == scriptAssetId)
                {
                    script.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;
                    return script;
                }

                problem = "the file is not a whole program of this asset";
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                problem = e.GetType().Name + ": " + e.Message;
            }

            _log.WarnFormat("[Phlox]: The compiled program {0} of script asset {1}{2} could not be read and is compiled again from the source: {3}",
                scriptPath, scriptAssetId, itemId == UUID.Zero ? String.Empty : " (item " + itemId + ")", problem);
            return null;
        }

        private string CachedProgramPath(UUID scriptAssetId)
        {
            return Path.Combine(this.LookupDirectoryFromId(this.CurrentCacheDir, scriptAssetId), scriptAssetId.ToString() + PhloxConstants.COMPILED_SCRIPT_EXTENSION);
        }

        private CompiledScript ReadProgram(string scriptPath, UUID scriptAssetId)
        {
            SerializedScript serScript;
            // Delete sharing: another writer of the same program renames over the file while it is read.
            using (var file = new FileStream(scriptPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                serScript = ProtoBuf.Serializer.Deserialize<SerializedScript>(file);
                if (serScript == null)
                {
                    throw new LoaderException(String.Format("Script {0} failed to deserialize from source at {1}", scriptAssetId,
                        scriptPath));
                }
            }

            return serScript.ToCompiledScript();
        }

        private string LookupDirectoryFromId(string baseDir, UUID id)
        {
            return Path.Combine(baseDir, id.ToString().Substring(0, PhloxConstants.CACHE_PREFIX_LEN));
        }

        /// <summary>
        /// If the script asset is found cached, we start a new instance of it
        /// </summary>
        /// <param name="scriptAssetId"></param>
        /// <returns></returns>
        private bool TryStartSharedScript(UUID scriptAssetId, LoadUnloadRequest loadRequest)
        {
            LoadedScript script;
            if (_loadedScripts.TryGetValue(new ProgramKey(scriptAssetId, PhloxConstants.CompilerOutputVersion), out script))
            {
                //only adjust ref counts if this is not a reload
                if (loadRequest.RequestType != LoadUnloadRequest.LUType.Reload)
                {
                    script.RefCount++;
                }

                //check the part in the load request for this script.
                //even though we're not using the passed in script asset, 
                //we should still do cleanup
                ClearSerializedScriptData(loadRequest, scriptAssetId);

                _log.InfoFormat("[Phlox]: Starting shared script {0} in item {1} owner {2} part {3}", scriptAssetId, loadRequest.ItemId, loadRequest.Prim.ParentGroup.OwnerID, loadRequest.Prim.LocalId);
                BeginScriptRun(loadRequest, script.Script);

                return true;
            }

            return false;
        }

        private void ClearSerializedScriptData(LoadUnloadRequest loadRequest, UUID scriptAssetId)
        {
            Dictionary<UUID, byte[]> dictionary = loadRequest.Prim.SerializedScriptByteCode;
            if (dictionary == null) return;

            if (dictionary.ContainsKey(scriptAssetId))
            {
                dictionary.Remove(scriptAssetId);
            }

            if (dictionary.Count == 0)
            {
                loadRequest.Prim.SerializedScriptByteCode = null;
            }
        }

        /// <summary>
        /// The state of the request, loaded once: the loader needs the state's version to find the program (before the script is started) and again to restore it. A state of the
        /// prim stays on it until the script has started (<see cref="BeginScriptRun"/>). A state the loader decided not to use is dropped from the request (<c>LoadedState</c> is null).
        /// </summary>
        private RuntimeState StateOf(LoadUnloadRequest loadRequest)
        {
            if (!loadRequest.StateWasLoaded)
            {
                loadRequest.LoadedState = this.TryLoadState(loadRequest);
                loadRequest.StateWasLoaded = true;
            }

            return loadRequest.LoadedState;
        }

        /// <summary>
        /// Attempt to load state from the correct source
        /// </summary>
        /// <param name="loadRequest">The request that sparked the script load</param>
        /// <returns>The runtime state or null</returns>
        internal virtual RuntimeState TryLoadState(LoadUnloadRequest loadRequest)
        {
            try
            {
                switch (loadRequest.StateSource)
                {
                    case Halcyon.Region.Framework.ScriptStateSource.RegionLocalDisk:
                        return _stateManager.LoadStateFromDisk(loadRequest.ItemId);

                    case Halcyon.Region.Framework.ScriptStateSource.PrimData:
                        return _stateManager.PeekStateFromPrim(loadRequest.ItemId, loadRequest.OldItemId, loadRequest.Prim);
                }

                return null;
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[Phlox]: Loading script state failed for {0}, {1}",
                    loadRequest.ItemId, e);
            }

            return null;
        }

        private bool WorkIsPending()
        {
            lock (_outstandingLoadUnloadRequests)
            {
                if (_outstandingLoadUnloadRequests.Count > 0 || _waitingForCompilation.Count > 0)
                {
                    return true;
                }
            }

            lock (_outstandingPrepare)
            {
                if (_outstandingPrepare.Count > 0)
                {
                    return true;
                }
            }

            lock (_outstandingBytecodeRequests)
            {
                if (_outstandingBytecodeRequests.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        internal virtual UUID FindAssetId(LoadUnloadRequest lrq)
        {
            TaskInventoryItem item = lrq.Prim.Inventory.GetInventoryItem(lrq.ItemId);
            if (item == null)
            {
                _log.ErrorFormat("[Phlox]: Could not find inventory item {0} in primitive {1} ({2}) to start script",
                    lrq.ItemId, lrq.Prim.Name, lrq.Prim.UUID);
                return UUID.Zero;
            }
            else
            {
                return item.AssetID;
            }
        }

        internal void Stop()
        {
            
        }

        internal void PostRetrieveByteCodeRequest(RetrieveBytecodeRequest rbRequest)
        {
            lock (_outstandingBytecodeRequests)
            {
                _outstandingBytecodeRequests.Enqueue(rbRequest);
            }

            _workArrived();
        }

        private bool CheckAndRetrieveBytecodes()
        {
            List<RetrieveBytecodeRequest> reqs;
            lock (_outstandingBytecodeRequests)
            {
                if (_outstandingBytecodeRequests.Count == 0) return false;

                reqs = new List<RetrieveBytecodeRequest>(_outstandingBytecodeRequests);
                _outstandingBytecodeRequests.Clear();
            }

            foreach (var req in reqs)
            {
                Dictionary<UUID, byte[]> bytecodes = new Dictionary<UUID, byte[]>();

                foreach (UUID id in req.ScriptIds)
                {
                    if (!bytecodes.ContainsKey(id))
                    {
                        LoadedScript script;
                        // Only the current compiler's programs are handed on: what is asked for is bytecode for another region, which compiles for itself (RemoteObjectRules.DropWireBytecode).
                        if (_loadedScripts.TryGetValue(new ProgramKey(id, PhloxConstants.CompilerOutputVersion), out script))
                        {
                            byte[] serializedScript = ReserializeScript(script.Script);
                            bytecodes.Add(id, serializedScript);
                        }
                    }
                }

                req.Bytecodes = bytecodes;
                req.SignalDataReady();
            }

            return true;
        }

        /// <summary>
        /// Reserializes a compiled script into a form again usable to pass over the wire or write to disk
        /// </summary>
        /// <param name="compiledScript"></param>
        /// <returns></returns>
        private byte[] ReserializeScript(CompiledScript compiledScript)
        {
            SerializedScript script = SerializedScript.FromCompiledScript(compiledScript);
            using (MemoryStream memStream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(memStream, script);
                return memStream.ToArray();
            }
        }
    }
}
