/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.CoreModules.Capabilities;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// The region's side of the inventory service's control protocol (ADR inventory/0002 point 4, ADR 0034): what is sent to
    /// the one control URL, in which order, off the caller's thread, with a timeout, and what a failing service costs. Any
    /// copy takes any call (the registrations are in the grid's shared store), so there is nothing per copy to test: no
    /// peers, no probe, no restart re-sync.
    /// </summary>
    [TestFixture]
    public class InventoryServiceRegistrarTests
    {
        private sealed class Recorder : HttpMessageHandler
        {
            public readonly ConcurrentQueue<string> Urls = new ConcurrentQueue<string>();
            public readonly ConcurrentBag<int> Threads = new ConcurrentBag<int>();
            public Func<HttpRequestMessage, HttpStatusCode> Answer = _ => HttpStatusCode.OK;
            public TimeSpan Delay = TimeSpan.Zero;

            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Urls.Enqueue(request.RequestUri.ToString());
                Threads.Add(Environment.CurrentManagedThreadId);
                if (Delay > TimeSpan.Zero)
                    Task.Delay(Delay, cancellationToken).GetAwaiter().GetResult();
                return new HttpResponseMessage(Answer(request));
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(Send(request, cancellationToken));
            }
        }

        private const string Token = "t0ken";
        private Recorder m_http;
        private DateTime m_now;

        [SetUp]
        public void Handler()
        {
            m_http = new Recorder();
            m_now = new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
        }

        private InventoryServiceRegistrar Registrar(string url = "http://a:8005")
        {
            return new InventoryServiceRegistrar(url, Token, m_http, () => m_now, renew: false);
        }

        [Test]
        public void ARegistrationCarriesTheAgentAndTheSecureSessionAndIsNotSentOnTheCallersThread()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar("http://a:8005/"))
            {
                registrar.Register(cap, agent, session);
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            Assert.That(m_http.Urls, Is.EqualTo(new[]
            {
                "http://a:8005/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + agent + "/" + session,
            }));
            Assert.That(m_http.Threads, Has.None.EqualTo(Environment.CurrentManagedThreadId));
        }

        [Test]
        public void ARemovalIsSentAndARenewalQueuedBeforeItDoesNotBringTheCapabilityBack()
        {
            UUID cap = UUID.Random(), kept = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                m_http.Delay = TimeSpan.FromMilliseconds(200);   // so the calls below are queued behind the first
                registrar.Register(cap, UUID.Random(), UUID.Random());
                SpinWait.SpinUntil(() => m_http.Urls.Count == 1, TimeSpan.FromSeconds(5));   // the first is being sent
                registrar.Register(kept, UUID.Random(), UUID.Random());
                registrar.RenewAll();                          // renewals of both, queued
                registrar.Deregister(cap);                     // then the removal
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(registrar.Count, Is.EqualTo(1));
            }

            string[] urls = m_http.Urls.ToArray();
            int removal = Array.FindIndex(urls, u => u.Contains("/REMCAP/" + Token + "/" + cap));
            Assert.That(removal, Is.GreaterThanOrEqualTo(0), "REMCAP was sent");
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/") && u.Contains("/" + cap + "/")), Is.EqualTo(1),
                "the renewal queued before the removal was dropped: " + String.Join("\n", urls));
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/") && u.Contains("/" + kept + "/")), Is.EqualTo(2), "the other was renewed");
        }

        [Test]
        public void AServiceThatFailedIsSkippedFor30SecondsAndTheNextRenewalSendsEverythingAgain()
        {
            bool down = true;
            m_http.Answer = _ => down ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            UUID first = UUID.Random(), second = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                registrar.Register(first, UUID.Random(), UUID.Random());    // fails: skipped for 30 s
                registrar.Register(second, UUID.Random(), UUID.Random());   // skipped, not sent
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1), "skipped after its failure");

                down = false;
                registrar.RenewAll();                                       // inside the 30 s: still not sent
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1), "a failing service is left alone for 30 s");

                m_now += InventoryServiceRegistrar.Backoff;
                registrar.RenewAll();                                       // the renewal is the whole of the repair
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            string[] urls = m_http.Urls.ToArray();
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/" + Token + "/" + first + "/")), Is.EqualTo(2), "the one that failed was sent again");
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/" + Token + "/" + second + "/")), Is.EqualTo(1), "the one that was skipped was sent by the renewal");
        }

        [Test]
        public void ALoginDroppedDuringTheSkipIsSentAsSoonAsTheSkipEndsAndNotAtTheNextRenewal()
        {
            bool down = true;
            m_http.Answer = _ => down ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            UUID early = UUID.Random(), login = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                registrar.Register(early, UUID.Random(), UUID.Random());     // T: fails, skipped for 30 s
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                m_now += TimeSpan.FromSeconds(1);
                registrar.Register(login, UUID.Random(), UUID.Random());     // T+1: dropped by the skip
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1), "nothing was sent during the skip");

                registrar.RecoverIfDue();                                    // T+1: the skip is not over
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1), "nothing is retried inside the skip");

                down = false;
                m_now += InventoryServiceRegistrar.Backoff;                  // T+31: the service is back, no renewal tick is due
                registrar.RecoverIfDue();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            string[] urls = m_http.Urls.ToArray();
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/" + Token + "/" + login + "/")), Is.EqualTo(1), "the login's ADDCAP arrived with no renewal tick");
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/" + Token + "/" + early + "/")), Is.EqualTo(2), "and so did the one that failed");
        }

        [Test]
        public void NothingIsRetriedWhenNothingWasDropped()
        {
            UUID cap = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                registrar.Register(cap, UUID.Random(), UUID.Random());
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                m_now += InventoryServiceRegistrar.Backoff;
                registrar.RecoverIfDue();
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
            }

            Assert.That(m_http.Urls.Count, Is.EqualTo(1), "no dirty flag, no re-send");
        }

        [Test]
        public void ARecoveryThatFailsAgainIsRetriedAfterTheNextSkip()
        {
            bool down = true;
            m_http.Answer = _ => down ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            UUID cap = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                registrar.Register(cap, UUID.Random(), UUID.Random());
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                m_now += InventoryServiceRegistrar.Backoff;
                registrar.RecoverIfDue();                                    // still down: fails, skipped again
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(2));

                down = false;
                m_now += InventoryServiceRegistrar.Backoff;
                registrar.RecoverIfDue();
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(3), "the dirty flag survived the failed recovery");
            }
        }

        [Test]
        public void ASlowAnswerNeverHoldsUpTheCaller()
        {
            m_http.Delay = TimeSpan.FromMilliseconds(1500);
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.Deregister(UUID.Random());
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(500)), "three calls queued while the first is still being answered");
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(15)), Is.True);
            }

            Assert.That(m_http.Urls.Count(u => u.Contains("/ADDCAP/")), Is.EqualTo(2), "and the slow service still heard both");
        }

        [Test]
        public void ACallThatDoesNotAnswerIsGivenUpAfterFiveSeconds()
        {
            m_http.Delay = TimeSpan.FromSeconds(30);
            using (InventoryServiceRegistrar registrar = Registrar())
            {
                DateTime start = DateTime.UtcNow;
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(15)), Is.True);
                Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(10)));
            }
        }

        [Test]
        public void TheRegistrarHasNoProbeNoInstanceHeaderAndTakesOneUrl()
        {
            // The service keeps no registration per copy, so the region neither probes nor re-syncs (ADR 0034): the renewal
            // is the whole of "heals itself".
            Type type = typeof(InventoryServiceRegistrar);
            Assert.That(type.GetMethod("ProbeAll"), Is.Null);
            Assert.That(type.GetField("InstanceHeader"), Is.Null);
            Assert.That(type.GetField("ProbeInterval"), Is.Null);
            Assert.That(type.GetConstructors().Single().GetParameters()[0].ParameterType, Is.EqualTo(typeof(string)), "one URL");
        }

        private static IConfigSource Config(string inventoryService)
        {
            return TomlConfigSource.Parse("[InventoryService]\n" + inventoryService, "test");
        }

        [Test]
        public void TheModuleReadsOneControlUrl()
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004/\"\ncontrol_url = \"http://10.0.0.5:8005/\"\ntoken = \"t\"\n"));
            Assert.That(settings.Problem, Is.Null);
            Assert.That(settings.PublicUrl, Is.EqualTo("http://127.0.0.1:8004"));
            Assert.That(settings.ControlUrl, Is.EqualTo("http://10.0.0.5:8005"));
            Assert.That(settings.Token, Is.EqualTo("t"));
        }

        [Test]
        public void TheOldControlUrlsKeyIsNotAcceptedUnderAnotherNameAndTheWarningSaysSo()
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_urls = [\"http://10.0.0.5:8005\"]\ntoken = \"t\"\n"));
            Assert.That(settings.ControlUrl, Is.Null, "control_urls was never released and is gone");
            Assert.That(settings.Problem, Does.Contain("[InventoryService] control_urls").And.Contain("[InventoryService] control_url "));
        }

        [Test]
        public void AMissingSettingIsOneWarningNamingControlUrl()
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(Config("public_url = \"http://127.0.0.1:8004\"\ntoken = \"t\"\n"));
            Assert.That(settings.Problem, Does.Contain("public_url, control_url and token"));
            Assert.That(settings.Problem, Does.Not.Contain("control_urls"));
        }

        [TestCase("http://alice:pw@10.0.0.5:8005")]
        [TestCase("http://:pw@10.0.0.5:8005")]
        [TestCase("http://10.0.0.5:8005?x=1")]
        [TestCase("http://10.0.0.5:8005/#qq7")]
        public void AControlUrlWithUserInfoAQueryOrAFragmentIsOneProblemThatQuotesNoneOfIt(string url)
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_url = \"" + url + "\"\ntoken = \"t\"\n"));
            Assert.That(settings.ControlUrl, Is.Null);
            Assert.That(settings.Problem, Does.Contain("control_url"));
            Assert.That(settings.Problem, Does.Not.Contain("pw").And.Not.Contain("alice").And.Not.Contain("x=1").And.Not.Contain("qq7"));
        }

        [Test]
        public void APathPrefixIsAllowed()
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_url = \"https://lb.example.org/inventory-control/\"\ntoken = \"t\"\n"));
            Assert.That(settings.Problem, Is.Null);
            Assert.That(settings.ControlUrl, Is.EqualTo("https://lb.example.org/inventory-control"));
        }

        [TestCase("http://10.0.0.5:8005", true)]
        [TestCase("http://inventory-lb:8005", true)]
        [TestCase("http://127.0.0.1:8005", false)]
        [TestCase("http://localhost:8005", false)]
        [TestCase("http://[::1]:8005", false)]
        [TestCase("https://10.0.0.5:8005", false)]
        public void PlainHttpToAHostThatIsNotLoopbackIsWarnedOnceBecauseTheTokenTravelsInThePath(string url, bool warns)
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_url = \"" + url + "\"\ntoken = \"t\"\n"));
            Assert.That(settings.Problem, Is.Null);
            if (warns)
                Assert.That(settings.Warning, Does.Contain("token").And.Contain("https"));
            else
                Assert.That(settings.Warning, Is.Null);
        }

        [Test]
        public void TheOldKeyIsReportedSoTheModuleLogsItAtErrorLevel()
        {
            Assert.That(InventoryServiceSettings.Read(Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_urls = [\"http://10.0.0.5:8005\"]\ntoken = \"t\"\n")).OldKeyUsed, Is.True);
            Assert.That(InventoryServiceSettings.Read(Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_url = \"http://127.0.0.1:8005\"\ntoken = \"t\"\n")).OldKeyUsed, Is.False);
        }

        [Test]
        public void ANotAnHttpUrlIsAProblem()
        {
            InventoryServiceSettings settings = InventoryServiceSettings.Read(
                Config("public_url = \"http://127.0.0.1:8004\"\ncontrol_url = \"10.0.0.5:8005\"\ntoken = \"t\"\n"));
            Assert.That(settings.Problem, Does.Contain("control_url").And.Contain("http"));
        }
    }
}
