using System;
using System.Text.RegularExpressions;
using Halcyon.AdminApi.Tokens;

namespace Halcyon.AdminApi.Operations
{
    public enum AuditOutcome
    {
        Ok,
        Refused,
        Failed,

        /// <summary>Written <b>before</b> an operation that declares <see cref="OperationSpec.AuditFirst"/> runs, so a change that can reduce what is logged is itself on the record first.</summary>
        Started,
    }

    /// <summary>
    /// The one place an operation's audit line is written (ADR 0037 decision 10), so no route formats its own:
    /// <c>[ADMIN-API] user &lt;id&gt; token &lt;tokenId&gt; kind &lt;user|service&gt; op &lt;op&gt; target &lt;target&gt; outcome &lt;ok|refused|failed&gt; job &lt;id|-&gt;</c>.
    /// It names the administrator by id, never by name, and carries <b>no free text</b>: not an alert's message, a kick's reason, a name an operator typed, a
    /// password, a token, a hash or a capability path. The operation and the target are checked against a closed character set before they are written
    /// (a value outside it is written as <c>(invalid)</c>), so no request field can forge a second line. The one exception is a content route's file name
    /// (<c>file &lt;name&gt;</c>), which is safe because the file-name rules (decision 8) have refused every character outside their set already, and the id of the agent, owner
    /// or user an operation acts on (<c>subject &lt;uuid&gt;</c>), which is a <see cref="Guid"/> and so cannot carry text, and the <c>detail</c> of a bulk operation: <c>key=value</c> words (a state
    /// word, whole numbers) that the route builds from its own constants and counts, never from a field an operator typed, checked against a closed set before they are written.
    /// </summary>
    public static class AdminAudit
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(typeof(AdminAudit));

        /// <summary>
        /// The name of the audit logger. The console appender is told to show it whatever its threshold (<c>AnsiConsoleAppender.AlwaysShow</c>), so raising the console's level, which
        /// <c>PUT /v1/diagnostics/log-level</c> may do, never hides an audit line from the terminal, <c>docker logs</c> or the log stream.
        /// </summary>
        public static readonly string LoggerName = typeof(AdminAudit).FullName;

        // Letters, digits and ".", "_", "-", ":" (a region id, a process name, "all"): no space, no control character, no quote.
        private static readonly Regex s_word = new Regex("^[A-Za-z0-9._:-]{1,64}\\z", RegexOptions.CultureInvariant);

        // The detail of a bulk operation: words of letters, digits and ".", "_", ":", "-", "=" separated by single spaces, at most 200 characters.
        private static readonly Regex s_detail = new Regex("^[A-Za-z0-9._:=-]+( [A-Za-z0-9._:=-]+)*\\z", RegexOptions.CultureInvariant);

        // The content file-name rule of ADR 0037 decision 8: one segment of letters, digits, "-", "_" and ".", at most 255 characters.
        private static readonly Regex s_file = new Regex("^[A-Za-z0-9_-][A-Za-z0-9._-]{0,254}\\z", RegexOptions.CultureInvariant);

        /// <param name="op">The operation's name, a constant of the route ("process.restart").</param>
        /// <param name="target">A region id, a process name or <c>all</c>; never text an operator typed.</param>
        /// <param name="jobId">The job the operation started, or null.</param>
        /// <param name="file">A content file's name, already validated by the file-name rules; null for every other operation.</param>
        /// <param name="subject">The id of the agent, owner or user acted on (never a name); written as <c>subject &lt;id&gt;</c>.</param>
        /// <param name="detail">The filter and the counts of a bulk operation (<c>state=waiting rejected=3</c>), built by the route from constants and numbers; null for every other operation.</param>
        public static void Write(PrincipalDocument principal, string op, string target, AuditOutcome outcome, string jobId = null, string file = null, Guid? subject = null, string detail = null)
        {
            try
            {
                string who = principal == null
                    ? "user - token - kind -"
                    : "user " + principal.UserId.ToString("D") + " token " + principal.TokenId + " kind " + principal.Kind.ToString().ToLowerInvariant();
                string line = "[ADMIN-API] " + who + " op " + Word(op) + " target " + Word(target) + " outcome " + outcome.ToString().ToLowerInvariant()
                    + " job " + (jobId == null ? "-" : Word(jobId))
                    + (file == null ? String.Empty : " file " + (s_file.IsMatch(file) ? file : "(invalid)"))
                    + (subject == null ? String.Empty : " subject " + subject.Value.ToString("D"))
                    + (detail == null ? String.Empty : " detail " + (detail.Length <= 200 && s_detail.IsMatch(detail) ? detail : "(invalid)"));
                m_log.Info(line);
            }
            catch (Exception)
            {
                // An audit line is never worth failing an operation for.
            }
        }

        /// <summary>
        /// An audit line whose outcome is a word of the route's own closed set (the password check's <c>good</c>, <c>good-recovery-code</c>, <c>second-factor</c>, <c>refused</c> and <c>unavailable</c>, ADR 0052 point 4) in place of
        /// <see cref="AuditOutcome"/>; the same line otherwise. <paramref name="target"/> is an account's id or <c>-</c>. The outcome is checked against the same closed character set as an operation and a target, so no request field can forge a line.
        /// </summary>
        public static void WriteWord(PrincipalDocument principal, string op, string target, string outcome)
        {
            try
            {
                string who = principal == null
                    ? "user - token - kind -"
                    : "user " + principal.UserId.ToString("D") + " token " + principal.TokenId + " kind " + principal.Kind.ToString().ToLowerInvariant();
                m_log.Info("[ADMIN-API] " + who + " op " + Word(op) + " target " + Word(target) + " outcome " + Word(outcome) + " job -");
            }
            catch (Exception)
            {
                // An audit line is never worth failing an operation for.
            }
        }

        private static string Word(string value)
        {
            return value != null && s_word.IsMatch(value) ? value : "(invalid)";
        }
    }
}
