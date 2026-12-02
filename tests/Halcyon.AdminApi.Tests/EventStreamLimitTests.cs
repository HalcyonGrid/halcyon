using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Events;
using Halcyon.AdminApi.Jobs;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 2 of brief 43 stage 1: one administrator may hold at most three event streams (counted in the feed, so the console stream is held to it too), and a stream
    /// lives at most an hour (the client resumes with <c>Last-Event-ID</c>): sixteen streams per process are not for one script to take.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class EventStreamLimitTests
    {
        private sealed record Item(long Number);

        [Test]
        public void TheFeedCountsStreamsPerOwnerAndFreesOneWhenItCloses()
        {
            using EventFeed<Item> feed = new EventFeed<Item>(i => i.Number, 10, 10, maxStreams: 16, perOwner: 3);

            EventStream<Item>[] mine = Enumerable.Range(0, 3).Select(_ => feed.Open(null, "admin-a")).ToArray();
            Assert.That(mine, Has.All.Not.Null);
            Assert.That(feed.TryOpen(null, "admin-a", out EventStream<Item> fourth), Is.EqualTo(OpenResult.TooManyForOwner));
            Assert.That(fourth, Is.Null);
            Assert.That(feed.TryOpen(null, "admin-b", out EventStream<Item> other), Is.EqualTo(OpenResult.Opened), "another administrator has a budget of their own");
            Assert.That(feed.OpenStreams, Is.EqualTo(4));

            mine[0].Dispose();
            Assert.That(feed.TryOpen(null, "admin-a", out EventStream<Item> again), Is.EqualTo(OpenResult.Opened));
            other.Dispose();
            again.Dispose();
            foreach (EventStream<Item> s in mine.Skip(1))
                s.Dispose();
        }

        [Test]
        public void ANullOwnerIsNotCountedAndTheProcessWideCapStillApplies()
        {
            using EventFeed<Item> feed = new EventFeed<Item>(i => i.Number, 10, 10, maxStreams: 2, perOwner: 1);
            using EventStream<Item> a = feed.Open(null);
            using EventStream<Item> b = feed.Open(null);
            Assert.That(feed.TryOpen(null, null, out _), Is.EqualTo(OpenResult.TooManyInTotal));
        }

        private static async Task<HttpResponseMessage> OpenStream(ProcessFixture f, string token)
        {
            using HttpRequestMessage request = AuthFixture.With(HttpMethod.Get, "/v1/events", token);
            return await f.Auth.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        }

        [Test]
        public async Task AFourthEventStreamOfOneAdministratorIsRefusedAndAServiceTokenCountsWithItsCreator()
        {
            using ProcessFixture f = new ProcessFixture();
            string login = await f.Auth.TokenFor("Grid Owner");
            string service = await f.ServiceToken("jobs:read");
            string theirs = await f.ServiceTokenOf("Second Admin", "jobs:read");

            using HttpResponseMessage one = await OpenStream(f, login);
            using HttpResponseMessage two = await OpenStream(f, service);
            using HttpResponseMessage three = await OpenStream(f, service);
            using HttpResponseMessage fourth = await OpenStream(f, login);
            using HttpResponseMessage other = await OpenStream(f, theirs);

            Assert.That(new[] { one, two, three }.Select(r => r.StatusCode), Has.All.EqualTo(HttpStatusCode.OK));
            Assert.That(fourth.StatusCode, Is.EqualTo((HttpStatusCode)429), "three streams for one administrator, whichever token they hold");
            Assert.That((await ApiServerFixture.ReadError(fourth)).Error, Is.EqualTo("too_many_requests"));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            one.Dispose();
            HttpResponseMessage again = null;
            for (int i = 0; i < 50; i++)
            {
                again?.Dispose();
                again = await OpenStream(f, login);
                if (again.StatusCode == HttpStatusCode.OK)
                    break;
                await Task.Delay(100);
            }
            using (again)
                Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK), "closing a stream frees its place");
        }

        [Test]
        public async Task AStreamEndsAtItsMaximumLifetimeAndTheClientResumesWithTheLastEventId()
        {
            using ProcessFixture f = new ProcessFixture(streamLifetime: TimeSpan.FromMilliseconds(1200), countdownWaits: true);
            string token = await f.ServiceToken("jobs:read", "process:control");
            await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 });

            using HttpResponseMessage stream = await OpenStream(f, token);
            using StreamReader reader = new StreamReader(await stream.Content.ReadAsStreamAsync());
            string text = string.Empty;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string line;
            while ((line = await reader.ReadLineAsync(timeout.Token)) != null)
                text += line + "\n";

            Assert.That(text, Does.Contain("event: job"), "it carried events until its lifetime ended");
            string lastId = text.Split('\n').Last(l => l.StartsWith("id: ", StringComparison.Ordinal)).Substring(4);

            // The next stream resumes after the last event the first one delivered: nothing is replayed.
            using HttpRequestMessage resume = AuthFixture.With(HttpMethod.Get, "/v1/events", token);
            resume.Headers.Add("Last-Event-ID", lastId);
            using HttpResponseMessage second = await f.Auth.Http.SendAsync(resume, HttpCompletionOption.ResponseHeadersRead);
            using StreamReader secondReader = new StreamReader(await second.Content.ReadAsStreamAsync());
            string opening = await secondReader.ReadLineAsync(timeout.Token);
            Assert.That(opening, Does.StartWith(":"));
        }
    }
}
