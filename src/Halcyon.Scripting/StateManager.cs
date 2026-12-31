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

using LibreMetaverse;
using System.Threading;
using Halcyon.Phlox.Serialization;
using System.IO;
using log4net;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Framework;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Manages the state of scripts and maintains a list of scripts that need 
    /// state storage to disk. Storage is performed on an time interval basis 
    /// </summary>
    internal class StateManager
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly TimeSpan SAVE_INTERVAL = TimeSpan.FromMinutes(4);
        private const int SLEEP_TIME_MS = 500;

        /// <summary>
        /// The connection to the databases is kept open for the duration of the application
        /// </summary>
        private SqliteConnection _connection;


        ExecutionScheduler _scheduler;

        /// <summary>
        /// Used to lock the collection of dirty scripts and the delay queue
        /// </summary>
        private object _scriptChangeLock = new object();

        /// <summary>
        /// All scripts that have changed since their last save
        /// </summary>
        private Dictionary<UUID, Halcyon.Phlox.VM.Interpreter> _dirtyScripts = new Dictionary<UUID, Halcyon.Phlox.VM.Interpreter>();

        /// <summary>Scripts whose state was asked for because their Running box changed and has not been taken yet (<see cref="ScriptRunFlagChanged"/>).</summary>
        private HashSet<UUID> _runFlagRequested = new HashSet<UUID>();

        /// <summary>
        /// Stores scripts that have been saved and are on the delay list prevnting them from saving again
        /// before SAVE_INTERVAL expires
        /// </summary>
        private IndexedPriorityQueue<UUID, DateTime> _delayQueue = new IndexedPriorityQueue<UUID, DateTime>();

        /// <summary>
        /// Scripts that we now have state for that needs to be written to disk on the next iteration
        /// </summary>
        private Dictionary<UUID, StateDataRequest> _needsSaving = new Dictionary<UUID, StateDataRequest>();



        /// <summary>
        /// Scripts that have been unloaded and thus no longer need to hold state on 
        /// region storage
        /// </summary>
        private List<UUID> _unloadedScripts = new List<UUID>();

        /// <summary>
        /// The thread we're running on
        /// </summary>
        private Thread _executionThread;

        /// <summary>
        /// Whether or not we're running
        /// </summary>
        private bool _running = true;

        /// <summary>Set by <see cref="Stop"/>, which writes what is pending and closes the state file once.</summary>
        private bool _stopped;

        private readonly string _stateDirectory;

        public StateManager(ExecutionScheduler scheduler) : this(scheduler, PhloxConstants.STATE_SAVE_DIR)
        {
        }

        /// <summary>The state file in a directory of the caller's choosing (a test's own).</summary>
        internal StateManager(ExecutionScheduler scheduler, string stateDirectory)
        {
            _scheduler = scheduler;
            _stateDirectory = stateDirectory;
            this.SetupStorage();
        }

        private void SetupStorage()
        {
            Directory.CreateDirectory(_stateDirectory);
            SetupAndOpenDatabase();
        }

        private string GetDBFileName()
        {
            return Path.Combine(_stateDirectory, "script_states.db3");
        }

        private void SetupAndOpenDatabase()
        {
            _connection = new SqliteConnection(
                String.Format("Data Source={0}", this.GetDBFileName()));

            _connection.Open();

            const string INITIALIZED_QUERY =    "SELECT COUNT(*) AS tbl_count " +
                                                "FROM sqlite_master " +
                                                "WHERE type = 'table' AND tbl_name='StateData';";

            using (SqliteCommand cmd = new SqliteCommand(INITIALIZED_QUERY, _connection))
            {
                long count = (long)cmd.ExecuteScalar();

                if (count == 0)
                {
                    const string SETUP_QUERY = "CREATE TABLE StateData (" +
                                                    "   item_id CHARACTER(32) PRIMARY KEY NOT NULL, " +
                                                    "   state_data BLOB " +
                                                    ")";

                    using (SqliteCommand createCmd = new SqliteCommand(SETUP_QUERY, _connection))
                    {
                        createCmd.ExecuteNonQuery();
                    }
                }
            }
        }



        public void ScriptUnloaded(UUID scriptId)
        {
            lock (_unloadedScripts)
            {
                _unloadedScripts.Add(scriptId);
            }
        }

        public void ScriptChanged(Halcyon.Phlox.VM.Interpreter script)
        {
            lock (_scriptChangeLock)
            {
                _dirtyScripts[script.ItemId] = script;
                if (!_delayQueue.ContainsKey(script.ItemId))
                {
                    _delayQueue.Add(script.ItemId, DateTime.Now + SAVE_INTERVAL);
                    _scheduler.RequestStateData(new StateDataRequest(script.ItemId, this.StateAvailable));
                }
            }
        }

        /// <summary>
        /// The script's Running box changed (a viewer's check box, <c>llSetScriptState</c>). Its state is requested at once, whatever the delay since its last
        /// save: a flag that waited for the next save was lost to a restart in between, and a stopped script is never run again to mark itself changed.
        /// </summary>
        public void ScriptRunFlagChanged(Halcyon.Phlox.VM.Interpreter script)
        {
            lock (_scriptChangeLock)
            {
                _dirtyScripts[script.ItemId] = script;
                if (!_delayQueue.ContainsKey(script.ItemId))
                {
                    _delayQueue.Add(script.ItemId, DateTime.Now + SAVE_INTERVAL);
                }

                // A capture asked for by an earlier change that has not been taken yet holds the box as it is when it is taken: one request is enough.
                // (The set is emptied by StateAvailable, which runs for every request whether or not the script was found.)
                if (!_runFlagRequested.Add(script.ItemId))
                    return;
            }

            _scheduler.RequestStateData(new StateDataRequest(script.ItemId, this.StateAvailable));
        }

        /// <summary>For tests: the state waiting to be written for the item, or null.</summary>
        internal SerializedRuntimeState PendingSave(UUID itemId)
        {
            lock (_scriptChangeLock)
            {
                return _needsSaving.TryGetValue(itemId, out StateDataRequest req) ? req.RawStateData as SerializedRuntimeState : null;
            }
        }

        private void StateAvailable(StateDataRequest dataRequest)
        {
            lock (_scriptChangeLock)
            {
                _dirtyScripts.Remove(dataRequest.ItemId);
                _runFlagRequested.Remove(dataRequest.ItemId);

                if (dataRequest.RawStateData != null)
                {
                    _needsSaving[dataRequest.ItemId] = dataRequest;
                }
            }
        }

        /// <summary>
        /// Starts the state manager thread. This thread schedules region object state saves
        /// </summary>
        public virtual void Start()
        {
            if (_executionThread == null)
            {
                _executionThread = new Thread(WorkLoop);
                _executionThread.Priority = EngineInterface.SUBTASK_PRIORITY;
                _executionThread.Start();
            }
        }

        private void WorkLoop()
        {
            try 
            {
                while (_running)
                {
                    DoSaveDirtyScripts();
                    CheckForExpiredScripts();
                    DeleteUnloadedScriptStates();

                    Thread.Sleep(SLEEP_TIME_MS);
                }
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[Phlox]: State manager caught exception and is terminating: {0}", e);
                throw;
            }

        }

        private void DoSaveDirtyScripts()
        {
            List<StateDataRequest> data;
            lock (_scriptChangeLock)
            {
                if (_needsSaving.Count == 0)
                {
                    return;
                }

                data = new List<StateDataRequest>(_needsSaving.Values);
                _needsSaving.Clear();
            }

            lock (_connection)
            {
                //write each state to disk
                using (SqliteTransaction transaction = _connection.BeginTransaction())
                {
                    try
                    {
                        foreach (StateDataRequest req in data)
                        {
                            try
                            {
                                this.SaveStateToDisk(req);
                            }
                            catch (Exception e) when (!(e is SqliteException || e is OutOfMemoryException))
                            {
                                // That state cannot be written; the others still are.
                                _log.ErrorFormat("[Phlox]: Could not save the state of script item {0}: {1}", req.ItemId, e);
                            }
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        private void CheckForExpiredScripts()
        {
            lock (_scriptChangeLock)
            {
                while (_delayQueue.Count > 0)
                {
                    KeyValuePair<UUID, DateTime> kvp = _delayQueue.FindMinItemAndIndex();
                    if (kvp.Value <= DateTime.Now)
                    {
                        _delayQueue.Remove(kvp.Key);

                        if (_dirtyScripts.ContainsKey(kvp.Key))
                        {
                            //if this script is dirty and its wait is expired, we can request a save for it now
                            _delayQueue.Add(kvp.Key, DateTime.Now + SAVE_INTERVAL);
                            _scheduler.RequestStateData(new StateDataRequest(kvp.Key, this.StateAvailable));
                        }

                        //else, this script is expired, but not dirty. just removing it is fine
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        private void DeleteUnloadedScriptStates()
        {
            List<UUID> unloadedScripts;
            lock (_unloadedScripts)
            {
                if (_unloadedScripts.Count == 0)
                {
                    return;
                }

                unloadedScripts = new List<UUID>(_unloadedScripts);
                _unloadedScripts.Clear();
            }

            lock (_scriptChangeLock)
            {
                foreach (UUID uuid in unloadedScripts)
                {
                    _delayQueue.Remove(uuid);
                    _dirtyScripts.Remove(uuid);
                    _needsSaving.Remove(uuid);
                }
            }

            StringBuilder deleteQuery = new StringBuilder();
            deleteQuery.Append("DELETE FROM StateData WHERE item_id IN (");

            for (int i = 0; i < unloadedScripts.Count; i++)
            {
                if (i != 0) deleteQuery.Append(",");

                deleteQuery.Append("'");
                deleteQuery.Append(unloadedScripts[i].Guid.ToString("N"));
                deleteQuery.Append("'");
            }

            deleteQuery.Append(");");

            lock (_connection)
            {
                using (SqliteCommand cmd = new SqliteCommand(deleteQuery.ToString(), _connection))
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Only called during startup, loads the state data for the given item id off the disk
        /// </summary>
        /// <param name="itemId"></param>
        /// <returns></returns>
        public Halcyon.Phlox.VM.RuntimeState LoadStateFromDisk(UUID itemId)
        {
            try
            {
                lock (_connection)
                {
                    const string FIND_CMD = "SELECT state_data FROM StateData WHERE item_id = @itemId";
                    using (SqliteCommand cmd = new SqliteCommand(FIND_CMD, _connection))
                    {
                        SqliteParameter itemIdParam = cmd.CreateParameter();
                        itemIdParam.ParameterName = "@itemId";
                        itemIdParam.Value = itemId.Guid.ToString("N");

                        cmd.Parameters.Add(itemIdParam);

                        using (SqliteDataReader reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                //int bufSz = reader.GetBytes(0, 0, null, 0, 0);
                                byte[] buffer = (byte[])reader[0];//reader.GetBytes(

                                using (MemoryStream stateStream = new MemoryStream(buffer))
                                {
                                    SerializedRuntimeState runstate = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(stateStream);
                                    if (runstate != null)
                                    {
                                        return runstate.ToRuntimeState();
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                _log.ErrorFormat("[Phlox]: Could not load state for {0} script will be reset. Error was {1}",
                    itemId, e);
            }

            return null;
        }

        /// <summary>
        /// The state the object carries for the script, read and left where it is: the loader reads it early (its compiler version says which compiled program to start on) and takes it off the
        /// object, with <see cref="DiscardStateFromPrim"/>, only once the script has started. A script that does not start leaves its state on the object, to be written out with it.
        /// </summary>
        internal Halcyon.Phlox.VM.RuntimeState PeekStateFromPrim(UUID currId, UUID oldId, SceneObjectPart sop)
        {
            string oldIdState = null;
            string newIdState = null;

            byte[] binaryState = null;

            //Old way, the script states are stored in the group
            if (sop.ParentGroup.m_savedScriptState != null &&
                (sop.ParentGroup.m_savedScriptState.TryGetValue(oldId, out oldIdState) ||
                sop.ParentGroup.m_savedScriptState.TryGetValue(currId, out newIdState)))
            {
                string state = oldIdState != null ? oldIdState : newIdState;
                byte[] rawState = Convert.FromBase64String(state);

                return DeserializeScriptState(currId, rawState);
            }
            else if (sop.HasSavedScriptStates &&
                (sop.PeekSavedScriptState(oldId, out binaryState) ||
                sop.PeekSavedScriptState(currId, out binaryState)))
            {
                return DeserializeScriptState(sop.UUID, binaryState);
            }

            return null;
        }

        /// <summary>Takes the state the object carries for the script off it (the one <see cref="PeekStateFromPrim"/> found: the same lookup order), because the script it belongs to has started.</summary>
        internal void DiscardStateFromPrim(UUID currId, UUID oldId, SceneObjectPart sop)
        {
            if (sop.ParentGroup.m_savedScriptState != null &&
                (sop.ParentGroup.m_savedScriptState.ContainsKey(oldId) || sop.ParentGroup.m_savedScriptState.ContainsKey(currId)))
            {
                sop.ParentGroup.m_savedScriptState.Remove(sop.ParentGroup.m_savedScriptState.ContainsKey(oldId) ? oldId : currId);
            }
            else if (sop.HasSavedScriptStates)
            {
                byte[] discarded;
                if (!sop.TryExtractSavedScriptState(oldId, out discarded))
                {
                    sop.TryExtractSavedScriptState(currId, out discarded);
                }
            }
        }

        private static Halcyon.Phlox.VM.RuntimeState DeserializeScriptState(UUID currId, byte[] rawState)
        {
            using (MemoryStream loadStream = new MemoryStream(rawState))
            {
                try
                {
                    SerializedRuntimeState runstate = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(loadStream);
                    if (runstate != null)
                    {
                        return runstate.ToRuntimeState();
                    }
                }
                catch (Halcyon.Phlox.Serialization.SerializationException e)
                {
                    _log.ErrorFormat("[Phlox]: Unable to load script state for {0} from prim data: {1}", currId, e);
                }
            }

            return null;
        }

        private void SaveStateToDisk(StateDataRequest req)
        {
            //serialize the state
            SerializedRuntimeState serState = (SerializedRuntimeState)req.RawStateData;

            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, serState);
                WriteBlobRow(req.ItemId, ms);
            }
        }

        private void WriteBlobRow(UUID uuid, MemoryStream ms)
        {
            const string INSERT_CMD = "INSERT OR REPLACE INTO StateData(item_id, state_data) VALUES(@itemId, @stateBlob)";
            // CreateCommand enlists in the connection's open transaction; Microsoft.Data.Sqlite, unlike
            // System.Data.SQLite, refuses to run a command that is not enlisted while one is pending.
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = INSERT_CMD;

                SqliteParameter itemIdParam = cmd.CreateParameter();
                itemIdParam.ParameterName = "@itemId";
                itemIdParam.Value = uuid.Guid.ToString("N");

                SqliteParameter stateBlobParam = cmd.CreateParameter();
                stateBlobParam.ParameterName = "@stateBlob";
                stateBlobParam.Value = ms.ToArray();

                cmd.Parameters.Add(itemIdParam);
                cmd.Parameters.Add(stateBlobParam);

                cmd.ExecuteNonQuery();
            }
        }

        internal void Stop()
        {
            if (_stopped)
                return;
            _stopped = true;
            _running = false;
            _executionThread?.Join();

            _log.InfoFormat("[Phlox]: Finalizing {0} script states for shutdown", _dirtyScripts.Count + _needsSaving.Count);

            //write all pending script states with direct access since 
            //the execution scheduler is stopped
            foreach (KeyValuePair<UUID, Halcyon.Phlox.VM.Interpreter> script in _dirtyScripts)
            {
                try
                {
                    SerializedRuntimeState runstate = SerializedRuntimeState.FromRuntimeState(script.Value.ScriptState, PhloxConstants.CompilerOutputVersionOf(script.Value.Script));
                    _needsSaving[script.Key] = new StateDataRequest { ItemId = script.Key, RawStateData = runstate };
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    // An engine that ended on an error may hold a state that cannot be written; the others still are.
                    _log.ErrorFormat("[Phlox]: Could not save the state of script item {0}: {1}", script.Key, e);
                }
            }

            DoSaveDirtyScripts();
            DeleteUnloadedScriptStates();

            lock (_connection)
                _connection.Dispose();
        }
    }
}
