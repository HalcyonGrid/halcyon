// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// The one-shot uploader URLs a capability has handed out and not yet been given bytes for (handoff brief 16 review M1). Every uploader is a stream handler on the HTTP server, so a viewer that
    /// asks for one and never uploads would leave one behind for ever: here an agent has at most <see cref="MaxOutstandingPerAgent"/> outstanding (a new one beyond that takes down the agent's oldest),
    /// an uploader dies <see cref="Lifetime"/> after it was made, and all of an agent's go when the agent's capabilities do. <paramref name="remove"/> takes down one handler by its path.
    /// </summary>
    public sealed class UploaderRegistry
    {
        public const int MaxOutstandingPerAgent = 4;

        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

        private sealed class Pending
        {
            public string Path;
            public DateTime Expires;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, List<Pending>> m_pending = new Dictionary<UUID, List<Pending>>();
        private readonly Action<string> m_remove;
        private readonly Func<DateTime> m_now;

        public UploaderRegistry(Action<string> remove, Func<DateTime> now = null)
        {
            m_remove = remove;
            m_now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>Notes an uploader just made for the agent. The handler is already on the server; what this takes down to stay within the limits goes through <c>remove</c>.</summary>
        public void Add(UUID agentId, string path)
        {
            List<string> dead = new List<string>();
            lock (m_lock)
            {
                if (!m_pending.TryGetValue(agentId, out List<Pending> list))
                    m_pending[agentId] = list = new List<Pending>();

                DateTime now = m_now();
                foreach (Pending expired in list.Where(p => p.Expires <= now).ToList())
                {
                    list.Remove(expired);
                    dead.Add(expired.Path);
                }
                while (list.Count >= MaxOutstandingPerAgent)
                {
                    dead.Add(list[0].Path);
                    list.RemoveAt(0);
                }
                list.Add(new Pending { Path = path, Expires = now + Lifetime });
            }

            foreach (string gone in dead)
                m_remove(gone);
        }

        /// <summary>
        /// The bytes arrived at an uploader: is it still the agent's, unused and unexpired? Either way the uploader is finished (one upload per uploader), so its handler is taken down.
        /// </summary>
        public bool Take(UUID agentId, string path)
        {
            bool live = false, found = false;
            lock (m_lock)
            {
                if (m_pending.TryGetValue(agentId, out List<Pending> list))
                {
                    Pending pending = list.FirstOrDefault(p => p.Path == path);
                    if (pending != null)
                    {
                        found = true;
                        list.Remove(pending);
                        live = pending.Expires > m_now();
                        if (list.Count == 0)
                            m_pending.Remove(agentId);
                    }
                }
            }

            if (found)
                m_remove(path);
            return live;
        }

        /// <summary>The agent's capabilities are gone: so are all its uploaders.</summary>
        public void Forget(UUID agentId)
        {
            List<Pending> gone;
            lock (m_lock)
            {
                if (!m_pending.Remove(agentId, out gone))
                    return;
            }

            foreach (Pending pending in gone)
                m_remove(pending.Path);
        }

        public int Outstanding(UUID agentId)
        {
            lock (m_lock)
                return m_pending.TryGetValue(agentId, out List<Pending> list) ? list.Count : 0;
        }
    }
}
