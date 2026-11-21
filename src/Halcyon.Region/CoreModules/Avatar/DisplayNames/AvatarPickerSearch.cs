// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Data;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// The logic of the <c>AvatarPickerSearch</c> capability (handoff brief 20 session C item 8, <c>docs/display-names.md</c>): a name typed into the viewer's avatar picker finds accounts by their legacy
    /// name (<b>the user service's own search, the one the <c>AvatarPickerRequest</c> message uses</b>, so the two ways agree) and by their display name (a prefix match on the stored names), each account once,
    /// at most <see cref="MaxResults"/>. The answer is the records <c>GetDisplayNames</c> gives, which hold only what is public: the names and dates the viewers already show.
    /// The three stores are delegates, so the rules are tested without a database.
    /// <b>The text is cleaned first</b> (<see cref="PickerNameText"/>: ASCII letters and digits and the space between the names, which is all the legacy search keeps) and both halves get the cleaned text; a text with
    /// fewer than <see cref="MinQueryLength"/> such characters finds nothing. <b>The display-name half is a scan</b> (the column is not indexed): it is made only when the legacy half did not fill the page, and
    /// at most <see cref="MaxConcurrentDisplayNameQueries"/> of them run at once in the whole process, the one over the cap being refused (<c>429</c>) without waiting.
    /// </summary>
    public sealed class AvatarPickerSearch
    {
        /// <summary>The most accounts one search answers: the viewer asks for 100 (<c>page_size=100</c>) and the legacy search stops there too.</summary>
        public const int MaxResults = 100;

        /// <summary>The longest text searched for (a name is at most 31 characters in the viewer; a legacy name pair is shorter than this).</summary>
        public const int MaxQueryLength = 64;

        /// <summary>A search for fewer letters and digits than this (after the text is cleaned) finds nothing: one character would list a slice of the grid's accounts.</summary>
        public const int MinQueryLength = PickerNameText.MinCharacters;

        /// <summary>
        /// How many display-name queries (a <c>LIKE</c> on a column with no index) the whole process runs at once. The per-agent limiter is per region instance, so an agent in many regions as a child agent has
        /// a budget in each: this bounds what a flood can do to the one MySQL the regions share.
        /// </summary>
        public const int MaxConcurrentDisplayNameQueries = 4;

        /// <summary>The process-wide places for display-name queries: every region's module in the process takes from this one.</summary>
        public static readonly SemaphoreSlim ProcessGate = new SemaphoreSlim(MaxConcurrentDisplayNameQueries, MaxConcurrentDisplayNameQueries);

        public sealed class Result
        {
            /// <summary>200; 400 for a text that is too long or has a control character; 429 when the display-name queries are all busy.</summary>
            public int Status;
            public List<AgentNames> Agents = new List<AgentNames>();
        }

        private readonly Func<string, IReadOnlyList<UUID>> m_legacy;
        private readonly Func<string, int, IReadOnlyList<UUID>> m_byDisplayName;
        private readonly Func<IReadOnlyCollection<UUID>, Dictionary<UUID, AgentNames>> m_lookup;
        private readonly SemaphoreSlim m_gate;

        public AvatarPickerSearch(Func<string, IReadOnlyList<UUID>> legacy, Func<string, int, IReadOnlyList<UUID>> byDisplayName, Func<IReadOnlyCollection<UUID>, Dictionary<UUID, AgentNames>> lookup,
                                  SemaphoreSlim displayNameGate = null)
        {
            m_legacy = legacy;
            m_byDisplayName = byDisplayName;
            m_lookup = lookup;
            m_gate = displayNameGate ?? ProcessGate;
        }

        /// <summary>
        /// Searches for <paramref name="names"/> (the viewer turns periods into spaces: "first.last" is "first last"; here too), answering at most <paramref name="pageSize"/> accounts
        /// (a size that is not from 1 to <see cref="MaxResults"/> is the bound). A store that fails throws: the caller answers 500. <b>The legacy half is the exception the interface makes</b>: the region's user-data
        /// plugin turns a failed call to the user server into an empty list (and one Warn line), so a user server that is down gives the display-name matches only (docs/display-names.md, "What a failure looks like").
        /// </summary>
        public Result Find(string names, int pageSize)
        {
            Result result = new Result { Status = 200 };
            if (names == null)
                return result;

            if (names.Length > MaxQueryLength || names.Any(char.IsControl))
                return new Result { Status = 400 };

            // The display names are any Unicode text: that half is searched with the text as typed (only the spaces made regular), so a name that begins with a letter outside ASCII is found by it.
            // The legacy half is the user service's search, which keeps ASCII letters and digits and nothing else: "!!", "%%" or "__" is nothing to search for there (it would have made the pattern '%' of it),
            // and a text with fewer than two letters or digits of any script is nothing for either half.
            string typed = PickerNameText.Typed(names);
            if (PickerNameText.SearchableCharacters(typed) < MinQueryLength)
                return result;

            string legacy = PickerNameText.Clean(typed);

            int limit = pageSize < 1 || pageSize > MaxResults ? MaxResults : pageSize;

            List<UUID> ids = new List<UUID>();
            HashSet<UUID> seen = new HashSet<UUID>();
            if (PickerNameText.Characters(legacy) >= MinQueryLength)
                Add(m_legacy(legacy), ids, seen, limit);

            // The display names are a scan: only when the legacy half left room, and never more than a few at once in the process.
            if (ids.Count < limit)
            {
                if (!m_gate.Wait(0))
                    return new Result { Status = 429 };
                try
                {
                    Add(m_byDisplayName(typed, MaxResults), ids, seen, limit);
                }
                finally
                {
                    m_gate.Release();
                }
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

        private static void Add(IEnumerable<UUID> candidates, List<UUID> ids, HashSet<UUID> seen, int limit)
        {
            if (candidates == null)
                return;
            foreach (UUID id in candidates)
            {
                if (ids.Count >= limit)
                    break;
                if (id != UUID.Zero && seen.Add(id))
                    ids.Add(id);
            }
        }
    }
}
