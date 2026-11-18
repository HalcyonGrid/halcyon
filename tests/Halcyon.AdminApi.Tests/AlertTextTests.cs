using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 6 of brief 43 stage 1: an alert is at most 230 characters (what a viewer shows without cutting it), carries no format, bidirectional, zero-width, control,
    /// surrogate, private-use or unassigned character, and a countdown puts the time left first so it is never the part that is cut.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class AlertTextTests
    {
        [Test]
        public void AnOrdinaryTextIsAccepted()
        {
            Assert.That(AlertText.Problem("Restart in 5 minutes: back at 12:00 (UTC)."), Is.Null);
            Assert.That(AlertText.Problem("Grüße aus Zürich — 日本語 😀"), Is.Null, "letters, marks, symbols and a real surrogate pair are text");
            Assert.That(AlertText.Problem(new string('x', 230)), Is.Null, "230 is the limit");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase(null)]
        public void NothingToSayIsRefused(string text)
        {
            Assert.That(AlertText.Problem(text), Is.Not.Null);
        }

        [Test]
        public void MoreThanTheLimitIsRefusedWithAClearError()
        {
            string problem = AlertText.Problem(new string('x', 231));
            Assert.That(problem, Does.Contain("230"));
            Assert.That(AlertText.Problem(new string('x', 201), 200), Does.Contain("200"));
        }

        [TestCase("zero\u200bwidth", "ZERO WIDTH SPACE (Cf)")]
        [TestCase("zero\u200dwidth joiner", "ZWJ (Cf)")]
        [TestCase("bidi \u202eevil", "RIGHT-TO-LEFT OVERRIDE (Cf)")]
        [TestCase("bidi \u2066isolate", "LEFT-TO-RIGHT ISOLATE (Cf)")]
        [TestCase("word\u2060joiner", "WORD JOINER (Cf)")]
        [TestCase("soft\u00adhyphen", "SOFT HYPHEN (Cf)")]
        [TestCase("a\nb", "line feed (Cc)")]
        [TestCase("a\tb", "tab (Cc)")]
        [TestCase("a\u001bb", "escape (Cc)")]
        [TestCase("a\u0000b", "NUL (Cc)")]
        [TestCase("a\u0085b", "NEL (Cc)")]
        [TestCase("a\u2028b", "line separator (Zl)")]
        [TestCase("a\u2029b", "paragraph separator (Zp)")]
        [TestCase("a\ue000b", "private use (Co)")]
        [TestCase("a\u0378b", "unassigned (Cn)")]
        public void AnInvisibleOrControllingCharacterIsRefused(string text, string what)
        {
            Assert.That(AlertText.Problem(text), Is.Not.Null, what);
        }

        [Test]
        public void AnUnpairedSurrogateIsRefused()
        {
            // Built in code: an attribute argument cannot carry one (it becomes U+FFFD on the way).
            Assert.That(AlertText.Problem("a" + (char)0xD800 + "b"), Is.Not.Null, "a lone high surrogate");
            Assert.That(AlertText.Problem("a" + (char)0xDC00 + "b"), Is.Not.Null, "a lone low surrogate");
            Assert.That(AlertText.Problem("a" + (char)0xD83D), Is.Not.Null, "a high surrogate at the end");
        }

        // ---- a countdown's text, through the process routes ----

        [Test]
        public async Task ACountdownsTimeLeftComesFirstSoItIsNeverTheCutPart()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control");
            string message = new string('m', 200);

            (HttpStatusCode status, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 86400, message });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Accepted));
            for (int i = 0; i < 100 && f.Alerts.Count == 0; i++)
                await Task.Delay(20);
            string text = f.Alerts[0];
            Assert.That(text, Does.StartWith("In 1440 minutes: m"));
            Assert.That(text.Length, Is.LessThanOrEqualTo(230), "the longest countdown text with the longest message still fits");
            f.Gate.Release(10);
        }

        [Test]
        public async Task ACountdownsMessageFollowsTheSameRulesAndIs200CharactersAtMost()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");

            foreach (string bad in new[] { new string('m', 201), "zero\u200bwidth", "bidi\u202eevil", "line\nbreak", "tab\there" })
            {
                (HttpStatusCode status, System.Text.Json.JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60, message = bad });
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), bad.Length > 50 ? "too long" : bad);
                Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            }
            await Task.Delay(100);
            Assert.That(f.StopCount, Is.EqualTo(0));
            Assert.That(f.Alerts, Is.Empty);
        }

        [Test]
        public async Task AMessageWithNoCountdownIsRefusedAloudNotDroppedInSilence()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode noDelay, System.Text.Json.JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, message = "Back soon" });
            (HttpStatusCode zero, _, _) = await f.Call(HttpMethod.Post, "/v1/process/shutdown", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 0, message = "Back soon" });

            Assert.That(noDelay, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("delaySeconds"));
            Assert.That(zero, Is.EqualTo(HttpStatusCode.BadRequest));
            await Task.Delay(100);
            Assert.That(f.StopCount, Is.EqualTo(0), "refused, so nothing stopped");
        }
    }
}
