using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// A script engine that records the damage events posted to prims (handoff brief 123 item B6 stage 3): each post with the prim it went to, and how many scripts the engine says it posted to. The test plays the
    /// scripts: it reads and changes the batch through <see cref="DamagePost.Batch"/> and calls <see cref="DamagePost.Ended"/> as the engine does when a script's handler finished.
    /// </summary>
    public sealed class RecordingDamageScripts : IScriptModule
    {
        public readonly List<(uint LocalId, DamagePost Post)> Posts = new List<(uint, DamagePost)>();

        /// <summary>How many scripts a prim has, for the answer the engine gives; the default is one.</summary>
        public Func<uint, DamagePost, int> Respond = (localId, post) => 1;

        public int PostDamageEvent(uint localId, DamagePost post)
        {
            lock (Posts)
                Posts.Add((localId, post));
            return Respond(localId, post);
        }

        public List<(uint LocalId, DamagePost Post)> Of(string eventName)
        {
            lock (Posts)
                return Posts.Where(p => p.Post.EventName == eventName).ToList();
        }

        public List<(uint LocalId, DamagePost Post)> OnDamage { get { return Of("on_damage"); } }

        public List<(uint LocalId, DamagePost Post)> FinalDamage { get { return Of("final_damage"); } }

        public string ScriptEngineName { get { return "recording"; } }
        public string Name { get { return "RecordingDamageScripts"; } }
        public Type ReplaceableInterface { get { return null; } }
        public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
        public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
        public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }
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
