using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, item 3: a region refuses <c>expect_user</c>, <c>grid_instant_message</c>, <c>presence_update_bulk</c>, <c>terminate_friend</c>, <c>land_data</c> and <c>check</c> without the grid key
    /// in the <c>Authorization</c> header, so <b>every sender in src/ must send it</b>: a sender that forgot would silently break logins, instant messages or friends. The senders are found by what they
    /// are, a call to one of those methods, and none may use the plain <c>Send</c>; and none of the methods may be registered in the body-dispatched table (which cannot see a header before the body
    /// is read). The behaviour of each sender is also covered where it can be driven (the extension in <c>XmlRpcSendWithGridKeyTests</c>, <c>MessageTransferSenderTests</c>, the instant-message bridge's
    /// <c>GridClientTests</c>) and, end to end, by the viewer tests that log in, send an IM and make friends.
    /// </summary>
    [TestFixture]
    public class InterregionSendersGuardTests
    {
        private static readonly string[] s_guarded = { "expect_user", "grid_instant_message", "presence_update_bulk", "terminate_friend", "land_data", "check", "gridwide_host_ban" };

        /// <summary>
        /// The user server's <c>check_auth_session</c> (handoff brief 64 stage b, item 1): the region calls it to verify the session of an arriving avatar, with the grid key in the header,
        /// which the user server checks before it reads the body. Its sender is held to the same rule as the senders above; its registration is not <c>InterregionXmlRpc</c> (that is the region's).
        /// </summary>
        private static readonly string[] s_senderGuarded = s_guarded.Concat(new[] { "check_auth_session" }).ToArray();

        private static IEnumerable<string> Sources()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
            string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(obj) && !f.Contains(bin))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Halcyon.Phlox" + Path.DirectorySeparatorChar));
        }

        [Test]
        public void NoSenderOfAGuardedMethodUsesThePlainSend()
        {
            Regex plainSend = new Regex(@"\.Send\(\s*Util\.XmlRpcRequestURI\(", RegexOptions.CultureInvariant);
            List<string> offenders = new List<string>();

            foreach (string file in Sources())
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!plainSend.IsMatch(lines[i]))
                        continue;

                    // The method is named a few lines above the call (a local called methodName or METHOD_NAME, or the literal in the request's constructor).
                    string window = string.Join("\n", lines.Skip(Math.Max(0, i - 15)).Take(16));
                    foreach (string method in s_senderGuarded)
                    {
                        if (window.Contains("\"" + method + "\""))
                            offenders.Add(Path.GetFileName(file) + ":" + (i + 1) + " sends " + method + " with no grid key");
                    }
                }
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }

        [Test]
        public void EverySenderOfAGuardedMethodIsKnownByName()
        {
            // The senders that exist today. A new one is added here deliberately, with the header it sends.
            Dictionary<string, string[]> expected = new Dictionary<string, string[]>
            {
                ["expect_user"] = new[] { "UserLoginService.cs" },
                ["grid_instant_message"] = new[] { "MessageTransferModule.cs", "GridClient.cs" },
                ["presence_update_bulk"] = new[] { "FriendsModule.cs" },
                ["terminate_friend"] = new[] { "FriendsModule.cs" },
                ["land_data"] = new[] { "OGS1GridServices.cs" },
                ["check_auth_session"] = new[] { "AuthClient.cs" },
            };

            Regex call = new Regex(@"(SendWithGridKey\(|CallAsync\()", RegexOptions.CultureInvariant);
            foreach (KeyValuePair<string, string[]> pair in expected)
            {
                List<string> found = new List<string>();
                foreach (string file in Sources())
                {
                    string text = File.ReadAllText(file);
                    if (!text.Contains("\"" + pair.Key + "\"") || !call.IsMatch(text))
                        continue;
                    // A file that only registers the handler is not a sender.
                    if (Regex.IsMatch(text, "(SendWithGridKey\\(|CallAsync\\([^;]*\"" + pair.Key + "\")") && !found.Contains(Path.GetFileName(file)))
                        found.Add(Path.GetFileName(file));
                }

                Assert.That(found, Is.SupersetOf(pair.Value), pair.Key + " is sent from " + string.Join(", ", pair.Value) + " with the grid key");
            }
        }

        [Test]
        public void AGuardedMethodIsNeverRegisteredInTheBodyDispatchedTable()
        {
            Regex register = new Regex(@"AddXmlRPCHandler\(\s*""(" + string.Join("|", s_guarded) + @")""", RegexOptions.CultureInvariant);
            List<string> offenders = new List<string>();

            foreach (string file in Sources())
            {
                foreach (Match m in register.Matches(File.ReadAllText(file)))
                    offenders.Add(Path.GetFileName(file) + " registers " + m.Groups[1].Value + " where the header cannot be checked before the body is read");
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }

        [Test]
        public void TheUserServersSessionCheckIsOnlyEverRegisteredWithTheGridKeyGuard()
        {
            // The body-dispatched table cannot see a header before it has read the body, and a stream handler with no Authorize answers anyone.
            string file = Sources().Single(f => Path.GetFileName(f) == "UserLoginService.cs");
            string text = File.ReadAllText(file);

            Assert.That(text, Does.Not.Contain("AddXmlRPCHandler(\"check_auth_session\""), "check_auth_session is not in the body-dispatched table");
            Regex registration = new Regex(@"new\s+XmlRpcStreamHandler\(\s*""POST"",\s*Util\.XmlRpcRequestPrefix\(\s*""check_auth_session""[^;]*;", RegexOptions.CultureInvariant | RegexOptions.Singleline);
            Match match = registration.Match(text);
            Assert.That(match.Success, Is.True, "check_auth_session has a stream handler");
            Assert.That(match.Value, Does.Contain("Authorize"), "and it checks the grid key from the headers");
        }

        [Test]
        public void EveryGuardedMethodsStreamHandlerIsMadeByInterregionXmlRpc()
        {
            Regex plainRegistration = new Regex(@"new\s+XmlRpcStreamHandler\(\s*""POST"",\s*Util\.XmlRpcRequestPrefix\(\s*""(" + string.Join("|", s_guarded) + @")""", RegexOptions.CultureInvariant);
            List<string> offenders = new List<string>();

            foreach (string file in Sources())
            {
                foreach (Match m in plainRegistration.Matches(File.ReadAllText(file)))
                    offenders.Add(Path.GetFileName(file) + " registers " + m.Groups[1].Value + " without the guard");
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }
    }
}
