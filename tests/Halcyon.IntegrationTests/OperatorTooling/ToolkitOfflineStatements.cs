using System;

namespace Halcyon.IntegrationTests.OperatorTooling
{
    /// <summary>
    /// The four SQL statements the website toolkit's offline page runs, built the way the page builds them (read from its source, version
    /// 0.9.7, on 2026-11-16): the count behind its cap of 51, the insert that names fifteen columns, the select that names the same fifteen,
    /// and the delete of every row of an agent. The text of each statement is verbatim; only the values are the test's. The page's own
    /// quoting helper (<c>SQLStr</c>: trim, double a quote that is not the first character, wrap in single quotes) and number helper
    /// (<c>SQLNo</c>) are mirrored here, because the page builds its statements by joining strings.
    /// </summary>
    internal static class ToolkitOfflineStatements
    {
        /// <summary>The fifteen columns the page names, in the order of its insert and select.</summary>
        public static readonly string[] Columns =
        {
            "fromAgentId", "fromAgentName", "toAgentId", "dialogVal", "fromGroupVal", "offlineMessage", "messageId", "xPos", "yPos", "zPos",
            "binaryBucket", "parentEstateId", "regionId", "messageTimestamp", "offlineVal",
        };

        /// <summary>What the page reads from the region's request, before it builds the insert.</summary>
        public sealed class Message
        {
            public string FromAgentId = Guid.NewGuid().ToString();
            public string FromAgentName = "Sender Name";
            public string ToAgentId;
            public int Dialog;
            public string FromGroup = "false";
            public string Text = "hello";
            public string ImSessionId = Guid.NewGuid().ToString();
            public string X = "128", Y = "128", Z = "23";
            public string BinaryBucket = "AAAA";
            public int ParentEstateId = 1;
            public string RegionId = Guid.NewGuid().ToString();
            public long Timestamp = 1700000000;
            public int Offline = 0;
        }

        /// <summary>The page's <c>SQLStr</c>.</summary>
        public static string Str(string value)
        {
            value = value.Trim();
            if (value.Length == 0)
                return "''";
            if (value.IndexOf('\'', 1) > 0)
                value = value.Replace("'", "''");
            return "'" + value + "'";
        }

        /// <summary>The page's cap check: <c>If GetCount("Count") &lt; 51</c>.</summary>
        public static string Count(string toAgentId)
        {
            return "Select Count(toAgentId) as Count " +
                   "From offlines " +
                   "Where toAgentId=" + Str(toAgentId);
        }

        /// <summary>The page's insert. The message text has had <c>&lt;</c> replaced by <c>&amp;lt;</c> before it gets here, as the page does.</summary>
        public static string Insert(Message m)
        {
            string text = m.Text.Replace("<", "&lt;");
            return "Insert into offlines (fromAgentId, fromAgentName, toAgentId, dialogVal," +
                   " fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket," +
                   " parentEstateId, regionId, messageTimestamp, offlineVal) " +
                   "Values (" +
                   Str(m.FromAgentId) + "," +
                   Str(m.FromAgentName) + "," +
                   Str(m.ToAgentId) + "," +
                   m.Dialog + "," +
                   Str(m.FromGroup) + "," +
                   Str(text) + "," +
                   Str(m.ImSessionId) + "," +
                   Str(m.X) + "," +
                   Str(m.Y) + "," +
                   Str(m.Z) + "," +
                   Str(m.BinaryBucket) + "," +
                   m.ParentEstateId + "," +
                   Str(m.RegionId) + "," +
                   m.Timestamp + "," +
                   m.Offline + ")";
        }

        /// <summary>The page's retrieve: no <c>ORDER BY</c>, every column read afterwards by its name.</summary>
        public static string Select(string toAgentId)
        {
            return "Select fromAgentId, fromAgentName, toAgentId, dialogVal," +
                   " fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket," +
                   " parentEstateId, regionId, messageTimestamp, offlineVal " +
                   "From offlines " +
                   "Where toAgentId=" + Str(toAgentId);
        }

        /// <summary>The page's delete of every row of the agent, whether or not anything was delivered.</summary>
        public static string Delete(string toAgentId)
        {
            return "Delete From offlines " +
                   "Where toAgentId=" + Str(toAgentId);
        }
    }
}
