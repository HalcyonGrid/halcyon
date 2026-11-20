// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// The logic of the <c>AvatarPickerSearch</c> capability (handoff brief 20 session C item 8, <c>docs/display-names.md</c>): a name typed into the viewer's avatar picker finds accounts by their legacy
    /// name (<b>the user service's own search, the one the <c>AvatarPickerRequest</c> message uses</b>, so the two ways agree) and by their display name (a prefix match on the stored names), each account once,
    /// at most <see cref="MaxResults"/>. The answer is the records <c>GetDisplayNames</c> gives, which hold only what is public: the names and dates the viewers already show.
    /// The three stores are delegates, so the rules are tested without a database.
    /// </summary>
    public sealed class AvatarPickerSearch
    {
        /// <summary>The most accounts one search answers: the viewer asks for 100 (<c>page_size=100</c>) and the legacy search stops there too.</summary>
        public const int MaxResults = 100;

        /// <summary>The longest text searched for (a name is at most 31 characters in the viewer; a legacy name pair is shorter than this).</summary>
        public const int MaxQueryLength = 64;

        /// <summary>A search for less finds nothing: one character would list a slice of the grid's accounts.</summary>
        public const int MinQueryLength = 2;

        public sealed class Result
        {
            /// <summary>200, or 400 for a text that is too long or has a control character.</summary>
            public int Status;
            public List<AgentNames> Agents = new List<AgentNames>();
        }

        private readonly Func<string, IReadOnlyList<UUID>> m_legacy;
        private readonly Func<string, int, IReadOnlyList<UUID>> m_byDisplayName;
        private readonly Func<IReadOnlyCollection<UUID>, Dictionary<UUID, AgentNames>> m_lookup;

        public AvatarPickerSearch(Func<string, IReadOnlyList<UUID>> legacy, Func<string, int, IReadOnlyList<UUID>> byDisplayName, Func<IReadOnlyCollection<UUID>, Dictionary<UUID, AgentNames>> lookup)
        {
            m_legacy = legacy;
            m_byDisplayName = byDisplayName;
            m_lookup = lookup;
        }

        /// <summary>
        /// Searches for <paramref name="names"/> (the viewer turns periods into spaces: "first.last" is "first last"; here too), answering at most <paramref name="pageSize"/> accounts
        /// (a size that is not from 1 to <see cref="MaxResults"/> is the bound). A store that fails throws: the caller answers 500 and a failure is never an empty result.
        /// </summary>
        public Result Find(string names, int pageSize)
        {
            Result result = new Result { Status = 200 };
            if (names == null)
                return result;

            if (names.Length > MaxQueryLength || names.Any(char.IsControl))
                return new Result { Status = 400 };

            string query = string.Join(" ", names.Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (query.Length < MinQueryLength)
                return result;

            int limit = pageSize < 1 || pageSize > MaxResults ? MaxResults : pageSize;

            List<UUID> ids = new List<UUID>();
            HashSet<UUID> seen = new HashSet<UUID>();
            foreach (UUID id in m_legacy(query).Concat(m_byDisplayName(query, MaxResults)))
            {
                if (id != UUID.Zero && seen.Add(id))
                    ids.Add(id);
                if (ids.Count >= limit)
                    break;
            }

            if (ids.Count == 0)
                return result;

            // One batch for all of them: the picker may ask for a hundred.
            Dictionary<UUID, AgentNames> found = m_lookup(ids);
            foreach (UUID id in ids)
                if (found.TryGetValue(id, out AgentNames agent))
                    result.Agents.Add(agent);
            return result;
        }
    }
}
