using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A viewer's session id, its secure session id and its circuit code are credentials: the circuit code with the session id opens a UDP circuit as that agent, and the secure session id
    /// signs the agent's other calls (docs/security.md, "What is never logged"). The admin API's log stream cleans a line by its shape, and a bare UUID has none, so the rule is kept
    /// at the source: <b>no log call names one</b>. This reads every <c>.cs</c> file under <c>src/</c>, finds each log call (<c>m_log.WarnFormat(...)</c> and the like, across lines, to the
    /// call's closing parenthesis) and fails when its arguments or interpolation holes use an identifier that is a session id, a secure session id or a circuit code. String literals are
    /// not read (a message may say "session mismatch"; it may not carry the id), and comments are not code.
    ///
    /// A capability path (the seed, a capability's URL) and an uploader URL are bearer secrets of the same kind: the identifiers that name one (<c>CapsBase</c>, <c>capsPath</c>, <c>uploaderUrl</c>,
    /// <c>uploaderPath</c> and the like) are held out of log calls the same way.
    ///
    /// The one exemption is written into the pattern with its reason, and nothing is allow-listed by file or line: <c>imSessionID</c> is the id of an instant-message conversation (a group
    /// chat or a conference, a value both parties and the group already know and that no call accepts as authority), not a login session.
    /// </summary>
    [TestFixture]
    public class LogSecretGuardTests
    {
        // A log call: a logger-named field or local, one of the log4net level methods, optionally the Format form.
        private static readonly Regex s_call = new Regex(@"\b(?:m_log|_log|s_log|s_Log|log|logger|_logger|Log|LOG|m_fileLog)\s*\.\s*(?:Debug|Info|Warn|Error|Fatal)(?:Format)?\s*\(", RegexOptions.CultureInvariant);

        // An identifier that names a session id, a secure session id or a circuit code, in any case and with any prefix or suffix (m_sessionId, aCircuit.SessionID, UCC.CircuitCode.Code's CircuitCode).
        // Exempt: imSessionID, an instant-message conversation's id (see the class comment). `cc` and `ses` are the abbreviations the code has used for a circuit code and a session.
        private static readonly Regex s_secretName = new Regex(@"^(?!im_?session)(?:\w*session_?id\w*|\w*secure_?session\w*|\w*circuit_?code\w*|cc|ccode|ses|sessionguid|\w*uploader_?(?:url|path)\w*|\w*caps_?(?:base|path|seed|object_?path)\w*|\w*seed_?(?:cap|url)\w*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex s_identifier = new Regex(@"[A-Za-z_]\w*", RegexOptions.CultureInvariant);

        private static IEnumerable<string> Sources()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Halcyon.Phlox" + Path.DirectorySeparatorChar));
        }

        /// <summary>The text with comments and string literals blanked, except the code inside the holes of an interpolated string. Line structure is kept so offsets still give line numbers.</summary>
        internal static string Code(string source)
        {
            StringBuilder code = new StringBuilder(source.Length);
            int i = 0;
            while (i < source.Length)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                char third = i + 2 < source.Length ? source[i + 2] : '\0';
                if (c == '/' && next == '/')
                {
                    while (i < source.Length && source[i] != '\n')
                    {
                        code.Append(' ');
                        i++;
                    }
                }
                else if (c == '/' && next == '*')
                {
                    while (i < source.Length && !(source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/'))
                    {
                        code.Append(source[i] == '\n' ? '\n' : ' ');
                        i++;
                    }
                    code.Append("  ");
                    i += 2;
                }
                else if (c == '"' || (c == '$' && (next == '"' || (next == '@' && third == '"'))) || (c == '@' && (next == '"' || (next == '$' && third == '"'))))
                {
                    i = Literal(source, i, code);
                }
                else if (c == '\'')
                {
                    // a char literal: '\'' and '"' must not start a string
                    int end = i + 1;
                    if (end < source.Length && source[end] == '\\')
                        end++;
                    end += 2;
                    for (int k = i; k < Math.Min(end, source.Length); k++)
                        code.Append(' ');
                    i = Math.Min(end, source.Length);
                }
                else
                {
                    code.Append(c);
                    i++;
                }
            }
            return code.ToString();
        }

        /// <summary>Blanks the literal starting at <paramref name="start"/> (regular, verbatim, interpolated; raw literals are not supported and the repository has none in a log call), keeps interpolation holes; returns the index after it.</summary>
        private static int Literal(string s, int start, StringBuilder code)
        {
            int i = start;
            bool interpolated = false, verbatim = false;
            while (s[i] != '"')
            {
                if (s[i] == '$')
                    interpolated = true;
                else if (s[i] == '@')
                    verbatim = true;
                code.Append(' ');
                i++;
            }
            code.Append(' ');
            i++;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\' && !verbatim)
                {
                    code.Append("  ");
                    i += 2;
                }
                else if (c == '"')
                {
                    if (verbatim && i + 1 < s.Length && s[i + 1] == '"')
                    {
                        code.Append("  ");
                        i += 2;
                        continue;
                    }
                    code.Append(' ');
                    return i + 1;
                }
                else if (interpolated && c == '{')
                {
                    if (i + 1 < s.Length && s[i + 1] == '{')
                    {
                        code.Append("  ");
                        i += 2;
                        continue;
                    }
                    // a hole: code up to the matching brace, which may hold strings of its own
                    int depth = 1;
                    code.Append(' ');
                    i++;
                    int holeStart = i;
                    while (i < s.Length && depth > 0)
                    {
                        if (s[i] == '"')
                        {
                            StringBuilder skipped = new StringBuilder();
                            i = Literal(s, i, skipped);
                            continue;
                        }
                        if (s[i] == '{')
                            depth++;
                        else if (s[i] == '}')
                            depth--;
                        if (depth > 0)
                            i++;
                    }
                    code.Append(Code(s.Substring(holeStart, i - holeStart)));
                    code.Append(' ');
                    i++;
                }
                else
                {
                    code.Append(c == '\n' ? '\n' : ' ');
                    i++;
                }
            }
            return i;
        }

        /// <summary>Every log call in the code with its argument text (to the matching close parenthesis) and its line.</summary>
        internal static IEnumerable<(int Line, string Arguments)> LogCalls(string source)
        {
            string code = Code(source);
            foreach (Match match in s_call.Matches(code))
            {
                int depth = 1;
                int i = match.Index + match.Length;
                int start = i;
                while (i < code.Length && depth > 0)
                {
                    if (code[i] == '(')
                        depth++;
                    else if (code[i] == ')')
                        depth--;
                    i++;
                }
                int line = 1 + source.Take(match.Index).Count(ch => ch == '\n');
                yield return (line, code.Substring(start, Math.Max(0, i - 1 - start)));
            }
        }

        internal static string SecretName(string arguments)
        {
            foreach (Match id in s_identifier.Matches(arguments))
            {
                if (s_secretName.IsMatch(id.Value))
                    return id.Value;
            }
            return null;
        }

        [Test]
        public void NoLogCallNamesASessionIdASecureSessionIdOrACircuitCode()
        {
            List<string> found = new List<string>();
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src") + Path.DirectorySeparatorChar;
            foreach (string file in Sources())
            {
                foreach ((int line, string arguments) in LogCalls(File.ReadAllText(file)))
                {
                    string name = SecretName(arguments);
                    if (name != null)
                        found.Add(file.Substring(root.Length) + ":" + line + " names " + name);
                }
            }

            Assert.That(string.Join("\n", found), Is.Empty, "a log line never carries a session id, a secure session id or a circuit code (docs/security.md, \"What is never logged\"): log the agent id and that the check failed");
        }

        [Test]
        public void TheScannerFindsWhatItShouldAndIgnoresWhatItShould()
        {
            string[] bad =
            {
                "m_log.WarnFormat(\"x {0}\", sessionID);",
                "m_log.ErrorFormat(\"x {0} {1}\",\n    agent, \n    aCircuit.SecureSessionID);",
                "m_log.Debug($\"circuit {circuitCode}\");",
                "_log.Info(\"a\" + m_sessionId);",
                "m_log.WarnFormat(\"cc={0}\", UCC.CircuitCode.Code);",
                "m_log.InfoFormat(\"{0}\", agent.CurrentAgent.SessionID.ToString());",
                "log.Warn(string.Format(\"{0}\", cc));",
                "m_log.Debug($\"{string.Join(\",\", sessionIds)}\");",
                "m_log.DebugFormat(\"seed {0}\", caps.CapsBase + path);",
                "m_log.InfoFormat(\"uploader {0}\", uploaderURL);",
                "m_log.Error($\"to {uploaderPath}\");",
            };
            foreach (string call in bad)
                Assert.That(LogCalls(call).Select(c => SecretName(c.Arguments)).FirstOrDefault(), Is.Not.Null, call);

            string[] fine =
            {
                "m_log.WarnFormat(\"Agent/Session mismatch for {0}\", agentID);",
                "m_log.Warn(\"sessionID and circuitCode are not named here\");",
                "m_log.InfoFormat(\"{0}\", im.imSessionID);",
                "// m_log.WarnFormat(\"x {0}\", sessionID);",
                "/* m_log.WarnFormat(\"x {0}\", sessionID); */ m_log.Info(\"ok\");",
                "m_log.Debug(\"he said \\\"sessionID\\\"\");",
                "m_log.Debug($\"{{sessionID}}\");",
                "var sessionID = x; m_log.Info(\"ok\");",
                "m_log.Info(\"ok\"); Foo(sessionID);",
            };
            foreach (string call in fine)
                Assert.That(LogCalls(call).Select(c => SecretName(c.Arguments)).FirstOrDefault(), Is.Null, call);
        }
    }
}
