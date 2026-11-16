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

            Assert.That(m_http.Urls, Is.EqualTo(new[]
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
