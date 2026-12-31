// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Scripting.Shared;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The linkset data functions (ADR scripting/0003, docs/lsl-coverage.md): a key-value store per linkset that the scripts of the linkset share. The store is the
    /// group's (<see cref="SceneObjectGroup.LinksetData"/>); a script reaches the store of the linkset its prim is in and no other, whatever it passes, and nothing here reads another group. The
    /// operations are synchronous, on the script's own thread, with the store's lock held only inside the call, and have no forced delay. Every change posts one <c>linkset_data</c> event to every
    /// script of every prim of the linkset (the writer included), in link order, and marks the group as changed so it is backed up. Nothing here puts a name, a value or a pass phrase in a log or
    /// a debug message: an invalid pattern answers as no match, silently, as the wiki documents (a pattern that
    /// is refused for what it would cost says so, with a fixed message).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The pattern the script last used, kept so that a loop paging through <c>llLinksetDataFindKeys</c> does not compile it on every call (per script: this object is the script's).</summary>
        private LinksetPattern m_linksetPattern;

        /// <summary>How many patterns this script has compiled: a test's view of the cache.</summary>
        internal int LinksetPatternCompilations { get; private set; }

        private LinksetData Store
        {
            get { return m_host.ParentGroup.LinksetData; }
        }

        private LinksetPattern PatternFor(string function, string pattern)
        {
            LinksetPattern cached = m_linksetPattern;
            if (cached != null && string.Equals(cached.Source, pattern, StringComparison.Ordinal))
                return cached;
            LinksetPattern compiled;
            TimeSpan? matchTimeout = Store.PatternMatchTimeout;   // a test seam: null in production
            // Making an expression is work on the script thread: the owner's share of it is asked for first and charged after, as for the other searches of a script's pattern.
            ScriptRegionLimits limits = ScriptRegionLimits.For(World);
            if (!limits.TryBeginThreadTime(m_host.OwnerID))
            {
                ScriptShoutError(function + ": too many calls, wait a moment");
                return null;
            }
            Stopwatch used = Stopwatch.StartNew();
            bool valid = LinksetPattern.TryCreate(pattern, out compiled, matchTimeout ?? TimeSpan.FromMilliseconds(LinksetData.ScanBudgetMilliseconds), out bool repeatsTooMuch);
            limits.ChargeThreadTime(m_host.OwnerID, limits.UsedMs(used));
            if (repeatsTooMuch)
                ScriptShoutError(function + ": the pattern repeats too much");
            if (!valid)
                return null;
            LinksetPatternCompilations++;
            m_linksetPattern = compiled;
            return compiled;
        }

        /// <summary>
        /// What follows a scan: charges the owner for the expressions it made on the way (with a shorter match limit), and says so when it stopped at a name too long for the pattern.
        /// </summary>
        private void AfterScan(string function, LinksetPattern pattern)
        {
            if (pattern.MetNameTooLong)
                ScriptShoutError(function + PatternTooHeavy);
            double ms = pattern.TakeRemakingMs();
            if (ms > 0)
            {
                ScriptRegionLimits limits = ScriptRegionLimits.For(World);
                limits.ChargeThreadTime(m_host.OwnerID, limits.Meter(ms));
            }
        }

        /// <summary>
        /// Marks the group for backup and posts the event to every script of the linkset in link order (the root first, then link numbers ascending; within a prim in the order llMessageLinked uses).
        /// A script whose current state has no handler is dropped by the script engine, so it is not queued to and spends nothing.
        /// </summary>
        private void AfterLinksetChange(LinksetEvent evt, bool markGroupChanged = true)
        {
            if (!evt.Raised)
                return;

            SceneObjectGroup group = m_host.ParentGroup;
            if (markGroupChanged)
                group.HasGroupChanged = true;

            List<SceneObjectPart> parts = group.GetParts().OrderBy(p => p.IsRootPart() ? 0 : p.LinkNum).ToList();
            foreach (SceneObjectPart part in parts)
            {
                TaskInventoryDictionary items = (TaskInventoryDictionary)part.TaskInventory.Clone();
                foreach (TaskInventoryItem item in items.Values)
                {
                    if (item.Type == ScriptBaseClass.INVENTORY_SCRIPT)
                        m_ScriptEngine.PostScriptEvent(item.ItemID, new EventParams("linkset_data", new object[] { evt.Action, evt.Name, evt.Value }, new DetectParams[0]));
                }
            }
        }

        public int llLinksetDataWrite(string name, string value)
        {
            int code = Store.Write(name, value, out LinksetEvent evt);
            AfterLinksetChange(evt);
            return code;
        }

        public int llLinksetDataWriteProtected(string name, string value, string pass)
        {
            int code = Store.WriteProtected(name, value, pass, out LinksetEvent evt);
            AfterLinksetChange(evt);
            return code;
        }

        public string llLinksetDataRead(string name)
        {
            return Store.Read(name);
        }

        public string llLinksetDataReadProtected(string name, string pass)
        {
            return Store.ReadProtected(name, pass);
        }

        public int llLinksetDataDelete(string name)
        {
            int code = Store.Delete(name, out LinksetEvent evt);
            AfterLinksetChange(evt);
            return code;
        }

        public int llLinksetDataDeleteProtected(string name, string pass)
        {
            int code = Store.DeleteProtected(name, pass, out LinksetEvent evt);
            AfterLinksetChange(evt);
            return code;
        }

        /// <summary>[pairs deleted, protected matches that could not be deleted]; [0, 0] for an invalid pattern or a scan over its time, with nothing deleted.</summary>
        public LSL_List llLinksetDataDeleteFound(string pattern, string pass)
        {
            LinksetPattern compiled = PatternFor("llLinksetDataDeleteFound", pattern);
            if (compiled == null)
                return new LSL_List(new List<object> { 0, 0 });
            bool done = Store.TryDeleteFound(compiled, pass, out int deleted, out int protectedMatches, out LinksetEvent evt);
            AfterScan("llLinksetDataDeleteFound", compiled);
            if (!done)
                return new LSL_List(new List<object> { 0, 0 });
            AfterLinksetChange(evt);
            return new LSL_List(new List<object> { deleted, protectedMatches });
        }

        public LSL_List llLinksetDataFindKeys(string pattern, int start, int count)
        {
            LinksetPattern compiled = PatternFor("llLinksetDataFindKeys", pattern);
            if (compiled == null)
                return new LSL_List();
            bool done = Store.TryFindKeys(compiled, start, count, out string[] names);
            AfterScan("llLinksetDataFindKeys", compiled);
            return done ? NameList(names) : new LSL_List();
        }

        public LSL_List llLinksetDataListKeys(int start, int count)
        {
            return NameList(Store.ListKeys(start, count));
        }

        private static LSL_List NameList(string[] names)
        {
            if (names.Length == 0)
                return new LSL_List();
            List<object> members = new List<object>(names.Length);
            foreach (string name in names)
                members.Add(name);
            return new LSL_List(members);
        }

        public int llLinksetDataCountKeys()
        {
            return Store.Count;
        }

        public int llLinksetDataCountFound(string pattern)
        {
            LinksetPattern compiled = PatternFor("llLinksetDataCountFound", pattern);
            if (compiled == null)
                return 0;
            bool done = Store.TryCountFound(compiled, out int count);
            AfterScan("llLinksetDataCountFound", compiled);
            return done ? count : 0;
        }

        public int llLinksetDataAvailable()
        {
            return Store.Available;
        }

        public void llLinksetDataReset()
        {
            bool hadPairs = !Store.IsEmpty;
            LinksetEvent evt = Store.Reset();
            // a reset of an empty store is an event and nothing else: the group's backup schedule is not touched at all
            AfterLinksetChange(evt, markGroupChanged: hadPairs);
        }
    }
}
