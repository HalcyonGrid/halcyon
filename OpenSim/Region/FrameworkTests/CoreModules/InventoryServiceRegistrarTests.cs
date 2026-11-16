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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.CoreModules.Capabilities;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// The region's side of the inventory service's control protocol (ADR inventory/0002 point 4): what is sent, in which
    /// order, off the caller's thread, with a timeout, and what a failing copy of the service costs.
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

            /// <summary>Per host: how long it takes to answer, on top of <see cref="Delay"/>.</summary>
            public readonly ConcurrentDictionary<string, TimeSpan> HostDelay = new ConcurrentDictionary<string, TimeSpan>();

            /// <summary>Per host: the process it names itself as (the header a real copy sends on every answer); none for a host not listed.</summary>
            public readonly ConcurrentDictionary<string, string> Instance = new ConcurrentDictionary<string, string>();

            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Urls.Enqueue(request.RequestUri.ToString());
                Threads.Add(Environment.CurrentManagedThreadId);
                TimeSpan delay = Delay;
                if (HostDelay.TryGetValue(request.RequestUri.Host, out TimeSpan hostDelay))
                    delay += hostDelay;
                if (delay > TimeSpan.Zero)
                    Task.Delay(delay, cancellationToken).GetAwaiter().GetResult();
                HttpResponseMessage response = new HttpResponseMessage(Answer(request));
                if (Instance.TryGetValue(request.RequestUri.Host, out string id))
                    response.Headers.TryAddWithoutValidation(InventoryServiceRegistrar.InstanceHeader, id);
                return response;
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

        private InventoryServiceRegistrar Registrar(params string[] peers)
        {
            return new InventoryServiceRegistrar(peers, Token, m_http, () => m_now, renew: false);
        }

        [Test]
        public void ARegistrationIsSentToEveryCopyWithTheAgentAndTheSecureSessionAndNotOnTheCallersThread()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar("http://a:8005", "http://b:8005/"))
            {
                registrar.Register(cap, agent, session);
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            // Each copy has its queue and its thread, so the order between copies is not fixed.
            Assert.That(m_http.Urls, Is.EquivalentTo(new[]
            {
                "http://a:8005/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + agent + "/" + session,
                "http://b:8005/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + agent + "/" + session,
            }));
            Assert.That(m_http.Threads, Has.None.EqualTo(Environment.CurrentManagedThreadId));
        }

        [Test]
        public void ARemovalIsSentAndARenewalQueuedBeforeItDoesNotBringTheCapabilityBack()
        {
            UUID cap = UUID.Random(), kept = UUID.Random();
            using (InventoryServiceRegistrar registrar = Registrar("http://a:8005"))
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
        public void ACopyThatFailedIsSkippedFor30SecondsWhileTheOthersStillHearEverything()
        {
            m_http.Answer = request => request.RequestUri.Host == "down" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            using (InventoryServiceRegistrar registrar = Registrar("http://down:8005", "http://up:8005"))
            {
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count(u => u.StartsWith("http://down")), Is.EqualTo(1), "skipped after its failure");
                Assert.That(m_http.Urls.Count(u => u.StartsWith("http://up")), Is.EqualTo(2));

                m_now += InventoryServiceRegistrar.PeerBackoff;
                registrar.RenewAll();
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count(u => u.StartsWith("http://down")), Is.EqualTo(2), "tried again after 30 s");
            }
        }

        [Test]
        public void ACopyThatAnswersSlowlyDelaysOnlyItself()
        {
            m_http.HostDelay["slow"] = TimeSpan.FromMilliseconds(1500);
            using (InventoryServiceRegistrar registrar = Registrar("http://slow:8005", "http://fast:8005"))
            {
                DateTime start = DateTime.UtcNow;
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());

                Assert.That(SpinWait.SpinUntil(() => m_http.Urls.Count(u => u.StartsWith("http://fast")) == 2, TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromMilliseconds(1000)), "the fast copy was not held up by the slow one's answers");
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(m_http.Urls.Count(u => u.StartsWith("http://slow")), Is.EqualTo(2), "and the slow one still heard both");
            }
        }

        [Test]
        public void ACopyThatRestartedIsSentEveryLiveRegistrationAtOnce()
        {
            m_http.Instance["a"] = "process-1";
            m_http.Instance["b"] = "process-1";
            UUID[] caps = { UUID.Random(), UUID.Random(), UUID.Random() };
            using (InventoryServiceRegistrar registrar = Registrar("http://a:8005", "http://b:8005"))
            {
                foreach (UUID cap in caps)
                    registrar.Register(cap, UUID.Random(), UUID.Random());
                registrar.ProbeAll();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(m_http.Urls.Count(u => u.Contains("/ADDCAP/")), Is.EqualTo(6), "three registrations to each of two copies, nothing repeated");

                // Copy a restarts: the same address, a new process, an empty registry.
                m_http.Instance["a"] = "process-2";
                registrar.ProbeAll();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            string[] urls = m_http.Urls.ToArray();
            Assert.That(urls.Count(u => u.StartsWith("http://a") && u.Contains("/ADDCAP/")), Is.EqualTo(6), "a was sent all three again");
            Assert.That(urls.Count(u => u.StartsWith("http://b") && u.Contains("/ADDCAP/")), Is.EqualTo(3), "b was not");
            foreach (UUID cap in caps)
                Assert.That(urls.Count(u => u.StartsWith("http://a") && u.Contains("/ADDCAP/" + Token + "/" + cap + "/")), Is.EqualTo(2));
        }

        [Test]
        public void ACopyThatCameBackAfterFailingIsSentEverythingAtItsNextProbeAndNotBefore()
        {
            bool aIsDown = true;
            m_http.Answer = request => request.RequestUri.Host == "a" && aIsDown ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            using (InventoryServiceRegistrar registrar = Registrar("http://a:8005"))
            {
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());   // fails: skipped for 30 s
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());   // skipped, never sent
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1));

                aIsDown = false;
                registrar.ProbeAll();                                              // inside the 30 s: not sent either
                registrar.WaitUntilIdle(TimeSpan.FromSeconds(10));
                Assert.That(m_http.Urls.Count, Is.EqualTo(1), "a failed copy is left alone for 30 s");

                m_now += InventoryServiceRegistrar.PeerBackoff;
                registrar.ProbeAll();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            string[] urls = m_http.Urls.ToArray();
            Assert.That(urls.Count(u => u.EndsWith("/CAPS/INV/TEST")), Is.EqualTo(1));
            Assert.That(urls.Count(u => u.Contains("/ADDCAP/")), Is.EqualTo(3), "the one that failed, then both of the live ones once the copy answered");
        }

        [Test]
        public void ACopyThatNamesNoProcessIsNeverJudgedRestarted()
        {
            // An older copy of the service sends no header: the renewal alone keeps it complete, as before.
            using (InventoryServiceRegistrar registrar = Registrar("http://old:8005"))
            {
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                registrar.ProbeAll();
                registrar.ProbeAll();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            }

            Assert.That(m_http.Urls.Count(u => u.Contains("/ADDCAP/")), Is.EqualTo(1));
        }

        [Test]
        public void ACallThatDoesNotAnswerIsGivenUpAfterFiveSeconds()
        {
            m_http.Delay = TimeSpan.FromSeconds(30);
            using (InventoryServiceRegistrar registrar = Registrar("http://slow:8005"))
            {
                DateTime start = DateTime.UtcNow;
                registrar.Register(UUID.Random(), UUID.Random(), UUID.Random());
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(15)), Is.True);
                Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(10)));
            }
        }
    }
}
