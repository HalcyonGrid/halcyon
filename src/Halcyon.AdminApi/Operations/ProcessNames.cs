using System;
using System.Globalization;
using System.Text;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// The name of a process in the admin API (<c>GET /v1/process</c>): what <c>confirm</c> must be for a shutdown or restart, and what the audit line and the idempotency record
    /// call the target. <c>&lt;role&gt;-&lt;host&gt;-&lt;port&gt;</c> (<c>simulator-pod-1-9000</c>): the host makes it unique where two processes of one role listen on one port (two pods,
    /// two containers). The characters are the audit line's closed set, and at most 64. A name is a guard against a slip, not a secret: anyone who may read the process
    /// (<c>diagnostics:read</c>) is told it.
    /// </summary>
    public static class ProcessNames
    {
        public const int MaxLength = 64;

        public static string For(string role, string host, int port)
        {
            string tail = "-" + port.ToString(CultureInfo.InvariantCulture);
            int room = Math.Max(1, MaxLength - role.Length - 1 - tail.Length);
            StringBuilder safe = new StringBuilder();
            foreach (char c in host ?? string.Empty)
            {
                bool allowed = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
                safe.Append(allowed ? c : '-');
            }
            string cleaned = safe.Length == 0 ? "host" : safe.ToString();
            if (cleaned.Length > room)
                cleaned = cleaned.Substring(0, room);
            return role + "-" + cleaned + tail;
        }

        /// <summary>The name for this machine: its host name (a pod's name under Kubernetes, a container's id under Compose).</summary>
        public static string ForThisHost(string role, int port)
        {
            return For(role, Environment.MachineName, port);
        }
    }
}
