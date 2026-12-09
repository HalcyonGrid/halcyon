using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.Tests
{
    /// <summary>A script engine that records what the game-controller module posts to it (<see cref="IScriptModule.PostGameControl"/>) and does nothing else. Safe to read while a window's task posts.</summary>
    internal sealed class RecordingGameControlEngine : IScriptModule
    {
        private readonly List<(UUID Item, GameControlPost Post)> _posts = new List<(UUID, GameControlPost)>();

        public List<(UUID Item, GameControlPost Post)> Posts
        {
            get { lock (_posts) return _posts.ToList(); }
        }

        public void Clear()
        {
            lock (_posts) _posts.Clear();
        }

        public string ScriptEngineName { get { return "recording"; } }
        public string Name { get { return "RecordingEngine"; } }
        public Type ReplaceableInterface { get { return null; } }
        public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
        public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
        public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }
        public bool PostGameControl(UUID itemID, GameControlPost post) { lock (_posts) _posts.Add((itemID, post)); return true; }
        public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
        public bool PostObjectEvent(uint localId, string name, object[] args) { return true; }
        public void DisableScriptTraces() { }
        public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
        public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
        public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public void Initialize(IConfigSource source) { }
        public void AddRegion(Scene scene) { }
        public void RegionLoaded(Scene scene) { }
        public void RemoveRegion(Scene scene) { }
        public void PostInitialize() { }
        public void Close() { }
    }
}
