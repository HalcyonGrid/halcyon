using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>HTTP_USER_AGENT</c>, <c>HTTP_ACCEPT</c>, <c>HTTP_EXTENDED_ERROR</c> and <c>HTTP_BODY_TRUNCATED</c> as a script sees them: the values, that the options reach the module, and that a list
    /// <c>llHTTPRequest</c> itself finds wrong is answered by a key when the script asked for the extended error and by the null key when it did not. The parser and the response rules are in
    /// <c>HttpRequestOptionsTests</c> (Halcyon.Region.Tests).
    /// </summary>
    [TestFixture]
    public class LslHttpRequestOptionsTests : LslGapFixture
    {
        private sealed class RecordingModule : IHttpRequestModule
        {
            public readonly List<string[]> Started = new List<string[]>();
            public readonly List<string> Failed = new List<string>();
            public int OutstandingRequests { get { return 0; } }
            public float RequestQueueFreeSpacePercentage { get { return 1f; } }

            public UUID StartHttpRequest(UUID sogId, uint localID, UUID itemID, string url, string[] parameters, Dictionary<string, string> headers, string body, UUID regionId)
            {
                Started.Add(parameters);
                return UUID.Random();
            }

            /// <summary>What a throttle says: set it and the module refuses the request with it (the null key), as the module does for a refused request with HTTP_VERBOSE_THROTTLE on.</summary>
            public string Notice;
            public int Offered;

            public UUID StartHttpRequest(UUID sogId, uint localID, UUID itemID, string url, string[] parameters, Dictionary<string, string> headers, string body, UUID regionId, out string throttleNotice)
            {
                Offered++;
                throttleNotice = Notice;
                return Notice != null ? UUID.Zero : StartHttpRequest(sogId, localID, itemID, url, parameters, headers, body, regionId);
            }

            public UUID FailHttpRequest(UUID sogId, uint localID, UUID itemID, string[] parameters, string detail, UUID regionId)
            {
                Failed.Add(detail);
                return HttpRequestOptions.ExtendedErrorRequested(parameters) ? UUID.Random() : UUID.Zero;
            }

            public void StopHttpRequest(uint localID, UUID itemID) { }
            public IServiceRequest GetNextCompletedRequest() { return null; }
        }

        private RecordingModule module;

        [SetUp]
        public void SetUpModule()
        {
            module = new RecordingModule();
            World.RegisterModuleInterface<IHttpRequestModule>(module);
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            object[] g = Run("integer a; integer b; integer c; integer d; default { state_entry() { a = HTTP_USER_AGENT; b = HTTP_ACCEPT; c = HTTP_EXTENDED_ERROR; d = HTTP_BODY_TRUNCATED; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 7, 8, 9, 0 }));
        }

        [Test]
        public void TheNewOptionsReachTheModuleAsTheyAreGiven()
        {
            object[] g = Run(Host(), "string k; default { state_entry() { k = (string)llHTTPRequest(\"http://example.org/\", [HTTP_USER_AGENT, \"My-Script/1.0\", HTTP_ACCEPT, \"application/json\", HTTP_ACCEPT, \"text/*\", HTTP_EXTENDED_ERROR, TRUE], \"\"); } }").ScriptState.Globals;

            Assert.That(module.Started, Has.Count.EqualTo(1));
            Assert.That(module.Started[0], Is.EqualTo(new[] { "7", "My-Script/1.0", "8", "application/json", "8", "text/*", "9", "1" }));
            Assert.That(g[0].ToString(), Is.Not.EqualTo(UUID.Zero.ToString()));
        }

        [Test]
        public void AListThatIsWrongAnswersWithTheNullKeyAndWithTheExtendedErrorWithAKey()
        {
            string[] lists =
            {
                "[HTTP_METHOD]",
                "[HTTP_CUSTOM_HEADER, \"X-Only-A-Name\"]",
            };
            foreach (string list in lists)
            {
                object[] plain = Run(Host(), "string k; default { state_entry() { k = (string)llHTTPRequest(\"http://example.org/\", " + list + ", \"\"); } }").ScriptState.Globals;
                Assert.That(plain[0].ToString(), Is.EqualTo(UUID.Zero.ToString()), list + ": as it was");

                string withFlag = "[HTTP_EXTENDED_ERROR, TRUE, " + list.TrimStart('[');
                object[] extended = Run(Host(), "string k; default { state_entry() { k = (string)llHTTPRequest(\"http://example.org/\", " + withFlag + ", \"\"); } }").ScriptState.Globals;
                Assert.That(extended[0].ToString(), Is.Not.EqualTo(UUID.Zero.ToString()), list + ": a key, and the http_response says what was wrong");
            }

            Assert.That(module.Started, Is.Empty, "nothing started");
            Assert.That(module.Failed.Count, Is.EqualTo(4));
            Assert.That(module.Failed.All(d => d.Length > 0), Is.True);
        }

        [Test]
        public void ARequestAThrottleRefusedSaysSoOnTheDebugChannelOncePerRequestAndTheScriptGetsTheNullKey()
        {
            module.Notice = "llHTTPRequest refused: the object has too many requests waiting (the limit is 10)";

            object[] g = Run(Host(), "string a; string b; default { state_entry() { a = (string)llHTTPRequest(\"http://example.org/\", [], \"\"); b = (string)llHTTPRequest(\"http://example.org/\", [HTTP_VERBOSE_THROTTLE, TRUE], \"\"); } }").ScriptState.Globals;

            Assert.That(g[0].ToString(), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(g[1].ToString(), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(Say.Debug, Is.EqualTo(new[] { module.Notice, module.Notice }));
        }

        [Test]
        public void ARequestNothingRefusedSaysNothingOnTheDebugChannel()
        {
            object[] g = Run(Host(), "string a; default { state_entry() { a = (string)llHTTPRequest(\"http://example.org/\", [], \"\"); } }").ScriptState.Globals;

            Assert.That(g[0].ToString(), Is.Not.EqualTo(UUID.Zero.ToString()));
            Assert.That(module.Offered, Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AThrottleThatDoesNotSpeakLeavesTheDebugChannelEmptyAndTheAnswerTheSame()
        {
            module.Notice = null;

            object[] g = Run(Host(), "string a; default { state_entry() { a = (string)llHTTPRequest(\"http://example.org/\", [HTTP_VERBOSE_THROTTLE, FALSE], \"\"); } }").ScriptState.Globals;

            Assert.That(module.Started[0], Is.EqualTo(new[] { "4", "0" }), "the option reaches the module");
            Assert.That(g[0].ToString(), Is.Not.EqualTo(UUID.Zero.ToString()));
            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
