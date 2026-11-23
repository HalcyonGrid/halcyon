// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The baked textures an agent now in a scene has that its appearance may not hold yet, so that the UDP texture path (<c>RequestImage</c>, docs/legacy-viewer-paths.md item 1) serves them.
    /// Firestorm asks for its own new bake as soon as <c>UploadBakedTexture</c> answers (<c>LLVOAvatarSelf::setNewBakedTexture</c>) and for a bake the cache named as soon as
    /// <c>AgentCachedTextureResponse</c> arrives, both before the <c>AgentSetAppearance</c> that puts the ID in the appearance reaches the region. Two lists per agent, each the last
    /// <see cref="PerAgent"/> IDs, first in first out: the IDs the agent uploaded (two per slot) and the IDs the bake cache told it. Dropped when the agent's presence leaves the scene; no timer.
    /// </summary>
    public sealed class BakeUploads
    {
        /// <summary>How many IDs of each kind are remembered for one agent: two per bake slot (eleven slots, a new bake and the one it replaces).</summary>
        public const int PerAgent = 22;

        private sealed class Remembered
        {
            public readonly Queue<UUID> Uploaded = new Queue<UUID>();
            public readonly Queue<UUID> CacheHits = new Queue<UUID>();
        }

        private readonly Dictionary<UUID, Remembered> m_agents = new Dictionary<UUID, Remembered>();

        /// <summary>The agent uploaded a baked texture and the region stored it as <paramref name="asset"/>.</summary>
        public void RecordUpload(UUID agent, UUID asset)
        {
            Record(agent, asset, r => r.Uploaded);
        }

        /// <summary>The bake cache told the agent that <paramref name="asset"/> is the bake for one of its hashes.</summary>
        public void RecordCacheHit(UUID agent, UUID asset)
        {
            Record(agent, asset, r => r.CacheHits);
        }

        private void Record(UUID agent, UUID asset, System.Func<Remembered, Queue<UUID>> list)
        {
            if (asset == UUID.Zero)
                return;

            lock (m_agents)
            {
                if (!m_agents.TryGetValue(agent, out Remembered remembered))
                    m_agents[agent] = remembered = new Remembered();

                Queue<UUID> queue = list(remembered);
                if (queue.Contains(asset))
                    return;
                queue.Enqueue(asset);
                while (queue.Count > PerAgent)
                    queue.Dequeue();
            }
        }

        /// <summary>Whether any agent now in the scene uploaded <paramref name="asset"/> or was told of it by the bake cache.</summary>
        public bool Contains(UUID asset)
        {
            lock (m_agents)
            {
                foreach (Remembered remembered in m_agents.Values)
                {
                    if (remembered.Uploaded.Contains(asset) || remembered.CacheHits.Contains(asset))
                        return true;
                }
            }
            return false;
        }

        /// <summary>The agent's presence left the scene.</summary>
        public void Forget(UUID agent)
        {
            lock (m_agents)
                m_agents.Remove(agent);
        }
    }
}
