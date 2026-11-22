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
    /// Review of brief 61 stage b: the terrain capability's GET had no <c>MaxRequestBytes</c>, so <c>RestStreamHandler</c> buffered a body of any size before the handler's own rate limit was asked.
    /// A capability URL is a resident's own, so any logged-in resident could do that to the simulator. The rule, kept at the source: <b>every capability handler built from
    /// <c>RestStreamHandler</c>, <c>BinaryStreamHandler</c> or <c>RestHTTPHandler</c> sets <c>MaxRequestBytes</c></b> (a GET too: <c>RestStreamHandler.BodylessRequestBytes</c>), every
    /// <c>RegisterUploader</c> says its bound, and a capability handler class of its own is on the list below with the reason it bounds itself or never reads a body.
    /// The handlers are registered inside modules that need a whole region to run, so this reads the sources (as <see cref="LogSecretGuardTests"/> does) instead of enumerating
    /// <c>CapsHandlers</c> at run time.
    /// </summary>
    [TestFixture]
    public class CapabilityBodyBoundGuardTests
    {
        // A handler constructed in a file that registers capabilities, and its bound or the lack of it.
        private static readonly Regex s_construct = new Regex(@"new\s+(?:[\w.]+\.)?(RestStreamHandler|BinaryStreamHandler|RestHTTPHandler)\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex s_registers = new Regex(@"\.(RegisterHandler|RegisterAdditionalVerb)\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex s_uploader = new Regex(@"\.(RegisterUploader|RegisterUploaderWithStatus)\s*\(", RegexOptions.CultureInvariant);

        /// <summary>
        /// Constructions that are deliberately unbounded, by "File.cs: normalised start of the construction", each with its reason. Empty on purpose: a new entry is a decision.
        /// </summary>
        private static readonly Dictionary<string, string> s_unboundedAllowed = new Dictionary<string, string>();

        /// <summary>
        /// The capability handler classes written by hand (not built from the three framework classes), with why a body cannot be buffered. A new class fails the test until it is here.
        /// </summary>
        private static readonly Dictionary<string, string> s_ownHandlers = new Dictionary<string, string>
        {
            ["ReadOfflineMessagesHandler"] = "asynchronous GET: the body is never read",
            ["EventQueueGetRequestHandler"] = "asynchronous poll: its body is read through AsyncHttpRequest with the 1 KiB bound (EventQueueGetModule.MaxPollBytes)",
            ["GroupMemberDataHandler"] = "reads its body with BinaryStreamHandler.TryReadBounded at 4 KiB, after its rate limit",
            ["ConsoleHandler"] = "reads its body with BinaryStreamHandler.TryReadBounded at 16 KiB (RegionConsoleModule.MaxLineBytes)",
        };

        private static IEnumerable<string> Sources()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
            string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(obj) && !f.Contains(bin))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Halcyon.Phlox" + Path.DirectorySeparatorChar));
        }

        private static string Normalised(string text)
        {
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        /// <summary>The index just after the parenthesis that closes the one opened at <paramref name="open"/> (strings blanked by the caller).</summary>
        private static int Close(string code, int open)
        {
            int depth = 0;
            for (int i = open; i < code.Length; i++)
            {
                if (code[i] == '(') depth++;
                else if (code[i] == ')' && --depth == 0) return i + 1;
            }
            return code.Length;
        }

        /// <summary>The constructions in a file that registers capabilities and set no bound, as "normalised start of the construction".</summary>
        internal static List<string> Unbounded(string source)
        {
            List<string> found = new List<string>();
            string code = LogSecretGuardTests.Code(source);
            if (!s_registers.IsMatch(code))
                return found;

            foreach (Match m in s_construct.Matches(code))
            {
                int end = Close(code, m.Index + m.Length - 1);
                string after = code.Substring(end, Math.Min(400, code.Length - end));
                bool initialiser = Regex.IsMatch(after, @"^\s*\{[^{}]*\bMaxRequestBytes\s*=");
                bool assigned = false;
                Match variable = Regex.Match(code.Substring(Math.Max(0, m.Index - 120), Math.Min(120, m.Index)), @"(\w+)\s*=\s*$");
                if (variable.Success)
                    assigned = Regex.IsMatch(code, @"\b" + Regex.Escape(variable.Groups[1].Value) + @"\s*\.\s*MaxRequestBytes\s*=");
                if (initialiser || assigned)
                    continue;

                // The original text (strings kept) names it for the allow-list.
                found.Add(Normalised(source.Substring(m.Index, Math.Min(end, source.Length) - m.Index)));
            }
            return found;
        }

        /// <summary>Uploader registrations that name no bound (a call with a single argument).</summary>
        internal static List<string> UnboundedUploaders(string source)
        {
            List<string> found = new List<string>();
            string code = LogSecretGuardTests.Code(source);
            foreach (Match m in s_uploader.Matches(code))
            {
                int end = Close(code, m.Index + m.Length - 1);
                string arguments = code.Substring(m.Index + m.Length, end - (m.Index + m.Length) - 1);
                int depth = 0;
                bool second = false;
                foreach (char c in arguments)
                {
                    if (c == '(' || c == '{' || c == '[') depth++;
                    else if (c == ')' || c == '}' || c == ']') depth--;
                    else if (c == ',' && depth == 0) second = true;
                }
                // The method's own declaration is not a call: it is "RegisterUploader(Func<...> accept, int maxRequestBytes = 0)" and is excluded by being in Caps.cs.
                if (!second)
                    found.Add(Normalised(source.Substring(m.Index, end - m.Index)));
            }
            return found;
        }

        [Test]
        public void EveryCapabilityHandlerBuiltFromTheFrameworkClassesSetsABound()
        {
            List<string> failures = new List<string>();
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src") + Path.DirectorySeparatorChar;
            foreach (string file in Sources())
            {
                string name = Path.GetFileName(file);
                foreach (string construction in Unbounded(File.ReadAllText(file)))
                {
                    string key = name + ": " + (construction.Length > 90 ? construction.Substring(0, 90) : construction);
                    if (!s_unboundedAllowed.Keys.Any(k => key.StartsWith(k, StringComparison.Ordinal)))
                        failures.Add(file.Substring(root.Length) + ": " + construction);
                }
            }

            Assert.That(failures, Is.Empty, "set MaxRequestBytes (RestStreamHandler.BodylessRequestBytes for a GET), or add the construction to s_unboundedAllowed with a reason");
        }

        [Test]
        public void EveryUploaderSaysHowMuchItTakes()
        {
            List<string> failures = new List<string>();
            foreach (string file in Sources().Where(f => !f.EndsWith("Caps.cs", StringComparison.Ordinal)))
                failures.AddRange(UnboundedUploaders(File.ReadAllText(file)).Select(c => Path.GetFileName(file) + ": " + c));

            Assert.That(failures, Is.Empty, "pass maxRequestBytes to RegisterUploader");
        }

        [Test]
        public void EveryCapabilityHandlerClassOfItsOwnIsOnTheListWithItsReason()
        {
            Regex declared = new Regex(@"class\s+(\w+)\s*:\s*[^{]*\b(BaseStreamHandler|BaseRequestHandler|IAsyncRequestHandler|IStreamedRequestHandler|BaseHTTPHandler)\b");
            // Not capabilities: the grid-side, health and status handlers, and the framework's own classes.
            string[] notCapabilities = { "XMPPHTTPStreamHandler", "PostXMPPStreamHandler", "HealthHttpHandler", "SimStatusHandler", "BufferStreamHandler", "BinaryStreamHandler", "RestStreamHandler",
                "AsyncRequestHandler", "GenericStreamHandler", "XmlRpcStreamHandler", "RestHTTPHandler" };
            List<string> own = new List<string>();
            foreach (string file in Sources().Where(f => f.Contains(Path.DirectorySeparatorChar + "Halcyon.Region" + Path.DirectorySeparatorChar)))
                foreach (Match m in declared.Matches(LogSecretGuardTests.Code(File.ReadAllText(file))))
                    own.Add(m.Groups[1].Value);

            Assert.That(own.Except(notCapabilities).Except(s_ownHandlers.Keys), Is.Empty, "a new handler class: say how it bounds its body in s_ownHandlers");
            Assert.That(s_ownHandlers.Keys.Except(own), Is.Empty, "a class on the list that no longer exists");
        }

        // ---- the scanner itself (a guard that cannot fail is worth nothing)

        [Test]
        public void TheScannerFlagsAConstructionWithNoBound()
        {
            const string source = "void R(Caps caps) { caps.RegisterHandler(\"A\", new RestStreamHandler(\"GET\", p, h.Get)); }";

            Assert.That(Unbounded(source), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheScannerAcceptsAnInitialiserAndAnAssignment()
        {
            const string initialiser = "void R(Caps caps) { caps.RegisterHandler(\"A\", new RestStreamHandler(\"GET\", p, (a, b) => f(a, b)) { MaxRequestBytes = 5 }); }";
            const string assigned = "void R(Caps caps) { var g = new RestStreamHandler(\"GET\", p, h.Get); g.MaxRequestBytes = 5; caps.RegisterHandler(\"A\", g); }";

            Assert.That(Unbounded(initialiser), Is.Empty);
            Assert.That(Unbounded(assigned), Is.Empty);
        }

        [Test]
        public void TheScannerIgnoresAFileThatRegistersNoCapability()
        {
            Assert.That(Unbounded("void R(IHttpServer s) { s.AddStreamHandler(new BinaryStreamHandler(\"POST\", p, h)); }"), Is.Empty);
        }

        [Test]
        public void TheScannerFlagsAnUploaderWithNoBound()
        {
            Assert.That(UnboundedUploaders("x = m_Caps.RegisterUploader(uploader.uploaderCaps);"), Has.Count.EqualTo(1));
            Assert.That(UnboundedUploaders("x = m_Caps.RegisterUploader(uploader.uploaderCaps, Caps.MaxUploadBytes);"), Is.Empty);
        }
    }
}
