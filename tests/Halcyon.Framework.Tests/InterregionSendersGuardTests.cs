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
        private static readonly string[] s_guarded = { "expect_user", "grid_instant_message", "presence_update_bulk", "terminate_friend", "land_data", "gridwide_host_ban" };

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

        /// <summary>
        /// Handoff brief 64 follow-up, item 1: a request that carries the grid key (or another secret in an <c>Authorization</c> header) never follows a redirect. A file that builds such a request must make it
        /// with <c>GridKeyRequest.Create</c> (which turns redirects off) or turn them off itself (<c>AllowAutoRedirect = false</c>). Returns why <paramref name="text"/> breaks the rule, or null.
        /// </summary>
        internal static string RedirectOffence(string text)
        {
            bool buildsRequest = text.Contains("WebRequest.Create(") || text.Contains("new HttpClient(") || text.Contains("new HttpRequestMessage(");
            bool carriesKey = Regex.IsMatch(text, @"GenerateHttpAuthorization\(|[Gg]ridSendKey|\bgridKey\b|DefaultRequestHeaders\.Authorization|Headers\.Authorization\s*=|\.Headers\[""[Aa]uthorization""\]\s*=|TryAddWithoutValidation\(""Authorization""");
            if (!buildsRequest || !carriesKey)
                return null;
            return text.Contains("AllowAutoRedirect = false") ? null : "builds a request that can carry the grid key or a token and does not turn redirects off (use GridKeyRequest.Create, or AllowAutoRedirect = false)";
        }

        [Test]
        public void EveryRequestThatCarriesTheGridKeyTurnsRedirectsOff()
        {
            List<string> offenders = new List<string>();
            foreach (string file in Sources())
            {
                if (Path.GetFileName(file) == "GridKeyRequest.cs")
                    continue;
                string why = RedirectOffence(File.ReadAllText(file));
                if (why != null)
                    offenders.Add(Path.GetFileName(file) + " " + why);
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }

        /// <summary>
        /// Handoff brief 123 item G5: nothing in src/ sets the process-wide <c>ServicePointManager.ServerCertificateValidationCallback</c>. An <see cref="System.Net.HttpWebRequest"/> made while one is set is not
        /// sent through the runtime's shared client but through one of its own, so every call between regions and to the grid services would open a connection each. A request that needs its own check sets
        /// <c>HttpWebRequest.ServerCertificateValidationCallback</c> on itself (the script HTTP module does), or uses an <c>HttpClient</c> whose handler has one.
        /// </summary>
        internal static string GlobalCertificateCallbackOffence(string text)
        {
            return Regex.IsMatch(text, @"ServicePointManager\s*\.\s*ServerCertificateValidationCallback\s*(\+=|=[^=])")
                ? "sets the global ServicePointManager.ServerCertificateValidationCallback, which stops every HttpWebRequest of the process from sharing connections (set it on the one request instead)"
                : null;
        }

        [Test]
        public void NothingInSrcSetsTheGlobalCertificateCallback()
        {
            List<string> offenders = new List<string>();
            foreach (string file in Sources())
            {
                string why = GlobalCertificateCallbackOffence(File.ReadAllText(file));
                if (why != null)
                    offenders.Add(Path.GetFileName(file) + " " + why);
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }

        /// <summary>
        /// A request to an outside server is checked by <c>OutsideCertificateCheck</c> (the system's validation with no exception, or nothing checked for <c>HTTP_VERIFY_CERT</c> FALSE), and nothing else in
        /// src/ sets a request's certificate callback: a second validator is how a self-signed certificate would be let through again.
        /// </summary>
        [Test]
        public void OnlyOutsideCertificateCheckSetsARequestsCertificateCallback()
        {
            List<string> offenders = new List<string>();
            foreach (string file in Sources())
            {
                string name = Path.GetFileName(file);
                if (name != "OutsideCertificateCheck.cs" && Regex.IsMatch(File.ReadAllText(file), @"\.ServerCertificateValidationCallback\s*(\+=|=[^=])"))
                    offenders.Add(name + " sets a certificate callback of its own (use OutsideCertificateCheck.Apply)");
            }

            Assert.That(offenders, Is.Empty, string.Join("\n", offenders));
        }

        [Test]
        public void OutsideCertificateCheckHasNoExceptionForASelfSignedCertificate()
        {
            string text = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == "OutsideCertificateCheck.cs"));

            Assert.That(text, Does.Not.Contain("UntrustedRoot"));
            Assert.That(text, Does.Not.Contain("Subject"));
            Assert.That(text, Does.Not.Contain("ChainStatus"));
        }

        [Test]
        public void TheGlobalCertificateRuleSeesASetterAndLeavesAPerRequestCheckAlone()
        {
            string[] offending =
            {
                "ServicePointManager.ServerCertificateValidationCallback += ValidateServerCertificate;",
                "ServicePointManager.ServerCertificateValidationCallback = (s, c, ch, e) => true;",
                "ServicePointManager . ServerCertificateValidationCallback+=Check;",
            };
            foreach (string text in offending)
                Assert.That(GlobalCertificateCallbackOffence(text), Is.Not.Null, text);

            string[] fine =
            {
                "request.ServerCertificateValidationCallback = Check;",
                "handler.SslOptions.RemoteCertificateValidationCallback = Check;",
                "if (ServicePointManager.ServerCertificateValidationCallback == null) { }",
                "ServicePointManager.DefaultConnectionLimit = 12;",
            };
            foreach (string text in fine)
                Assert.That(GlobalCertificateCallbackOffence(text), Is.Null, text);
        }

        [Test]
        public void ThePooledRequestCanOnlyEverBeSentOnThePooledNoRedirectClient()
        {
            // PooledRequest carries the grid key like GridKeyRequest.Create's requests, so it must have no way to be given another client (one that follows redirects).
            string text = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == "PooledRequest.cs"));

            Assert.That(text, Does.Contain("GridKeyRequest.Pooled"));
            Assert.That(text, Does.Not.Contain("new HttpClient("), "it makes no client of its own");
            Assert.That(text, Does.Not.Contain("new SocketsHttpHandler"));
            Assert.That(Regex.Matches(text, @"(public|internal|protected)\s+PooledRequest\(").Count, Is.EqualTo(1), "one constructor, taking the address only");
            Assert.That(Regex.IsMatch(text, @"PooledRequest\(\s*string\s+\w+\s*,"), Is.False, "and no client parameter");

            string pooled = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == "GridKeyRequest.cs"));
            Assert.That(pooled, Does.Contain("AllowAutoRedirect = false"));
        }

        [Test]
        public void ACallToAUrlOutsideTheGridKeepsItsOldPath()
        {
            // llSendRemoteData's URL is the script's choice and the external groups service is an operator's: they keep the default proxy and the system's certificate validation (SendOutside), not the pooled client of the calls between
            // Halcyon processes. Every other XmlRpcRequest.Send in src/ is to a Halcyon process.
            string[] outside = { "XMLRPCModule.cs", "XmlRpcGroupData.cs" };
            foreach (string name in outside)
            {
                string text = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == name));
                Assert.That(text, Does.Contain(".SendOutside("), name);
                Assert.That(Regex.IsMatch(text, @"\.Send(WithGridKey)?\("), Is.False, name + " sends through the pooled client");
            }

            string util = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == "Util.cs" && f.Contains(Path.DirectorySeparatorChar + "Halcyon.Framework" + Path.DirectorySeparatorChar)));
            Assert.That(util, Does.Contain("client.SendOutside("), "Util.SendXmlRpcCommand takes any URL");
        }

        [Test]
        public void TheRedirectRuleSeesAKeyCarryingRequestThatFollowsRedirects()
        {
            string[] offending =
            {
                "var r = (HttpWebRequest)WebRequest.Create(u); r.Headers[\"authorization\"] = Util.GenerateHttpAuthorization(_gridSendKey);",
                "var r = (HttpWebRequest)HttpWebRequest.Create(u); r.Headers[HttpRequestHeader.Authorization] = Util.GenerateHttpAuthorization(k);",
                "var c = new HttpClient(); c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(\"Bearer\", t);",
                "var r = (HttpWebRequest)WebRequest.Create(u); string k = scene.GridSendKey;",
            };
            foreach (string text in offending)
                Assert.That(RedirectOffence(text), Is.Not.Null, text);

            string[] fine =
            {
                "var r = GridKeyRequest.Create(u, _gridSendKey);",
                "var r = (HttpWebRequest)WebRequest.Create(u); r.AllowAutoRedirect = false; r.Headers[HttpRequestHeader.Authorization] = Util.GenerateHttpAuthorization(k);",
                "var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }); c.DefaultRequestHeaders.Authorization = null;",
                "var r = (HttpWebRequest)WebRequest.Create(scriptUrl);",
            };
            foreach (string text in fine)
                Assert.That(RedirectOffence(text), Is.Null, text);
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
