using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The grid status: the services' own health, polled with a timeout, held for a bound (brief 39 decision 5, stage 1 item 4).</summary>
    [TestFixture]
    public class StatusServiceTests
    {
        private TempFolder m_folder;
        private FakeTime m_time;
        private readonly List<FakeService> m_fakes = new List<FakeService>();

        [SetUp]
        public void Make()
        {
            m_folder = new TempFolder();
            m_time = new FakeTime();
        }

        [TearDown]
        public async Task Remove()
        {
            foreach (FakeService fake in m_fakes)
                await fake.DisposeAsync();
            m_fakes.Clear();
            m_folder.Dispose();
        }

        private FakeService Fake(FakeBehaviour behaviour)
        {
            FakeService fake = new FakeService(behaviour);
            m_fakes.Add(fake);
            return fake;
        }

        private StatusService Service(IEnumerable<StatusServiceEntry> services, Func<CancellationToken, Task<CoreCounts>> counts = null, Action<GridPagesSettings> tweak = null)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                ContentDir = m_folder.Path,
                Token = "grid-pages-test-token-0123456",
                StatusServices = services.ToList(),
            };
            tweak?.Invoke(settings);
            PageStore pages = new PageStore(settings, m_time, _ => Task.FromResult<IReadOnlyList<string>>(new string[0]));
            return new StatusService(settings, pages, m_time, counts);
        }

        private static StatusServiceEntry Entry(string name, string url)
        {
            return new StatusServiceEntry(name, url);
        }

        [Test]
        public async Task EveryServiceUpIsUp()
        {
            FakeService a = Fake(FakeBehaviour.Healthy);
            FakeService b = Fake(FakeBehaviour.Healthy);
            using (StatusService status = Service(new[] { Entry("user", a.HealthUrl), Entry("grid", b.HealthUrl) }))
            {
                StatusReply reply = await status.GetAsync(CancellationToken.None);

                Assert.That(reply.Version, Is.EqualTo(1));
                Assert.That(reply.Status, Is.EqualTo("up"));
                Assert.That(reply.Services.Select(s => (s.Name, s.Status)), Is.EqualTo(new[] { ("user", "up"), ("grid", "up") }), "in the configured order");
            }
        }

        [Test]
        public async Task OneServiceDownMakesTheGridDegradedAndAllDownMakesItDown()
        {
            FakeService up = Fake(FakeBehaviour.Healthy);
            FakeService unavailable = Fake(FakeBehaviour.Unavailable);
            string nobody = FakeService.NotListening();

            using (StatusService degraded = Service(new[] { Entry("a", up.HealthUrl), Entry("b", unavailable.HealthUrl), Entry("c", nobody) }))
            {
                StatusReply reply = await degraded.GetAsync(CancellationToken.None);

                Assert.That(reply.Status, Is.EqualTo("degraded"));
                Assert.That(reply.Services.Select(s => s.Status), Is.EqualTo(new[] { "up", "down", "down" }), "a 503 and a refused connection are both just down");
            }

            using (StatusService down = Service(new[] { Entry("b", unavailable.HealthUrl), Entry("c", nobody) }))
                Assert.That((await down.GetAsync(CancellationToken.None)).Status, Is.EqualTo("down"));
        }

        [Test]
        public async Task AGridThatListsNothingIsUpBecauseThisProcessIsAnswering()
        {
            using (StatusService status = Service(new StatusServiceEntry[0]))
            {
                StatusReply reply = await status.GetAsync(CancellationToken.None);

                Assert.That(reply.Status, Is.EqualTo("up"));
                Assert.That(reply.Services, Is.Empty);
            }
        }

        [Test]
        public async Task AServiceThatNeverAnswersIsDownAfterTwoSecondsAndDoesNotHoldTheOthersUp()
        {
            FakeService up = Fake(FakeBehaviour.Healthy);
            FakeService hangs = Fake(FakeBehaviour.Hangs);
            using (StatusService status = Service(new[] { Entry("up", up.HealthUrl), Entry("hangs", hangs.HealthUrl) }, tweak: s => { }))
            {
                // The poll's timeout uses the real clock: a fake clock never moves a timer.
                Stopwatch watch = Stopwatch.StartNew();
                StatusReply reply = await StatusFor(status);
                watch.Stop();

                Assert.That(reply.Services.Single(s => s.Name == "hangs").Status, Is.EqualTo("down"));
                Assert.That(reply.Services.Single(s => s.Name == "up").Status, Is.EqualTo("up"));
                Assert.That(reply.Status, Is.EqualTo("degraded"));
                Assert.That(watch.Elapsed, Is.GreaterThan(TimeSpan.FromSeconds(1.5)).And.LessThan(TimeSpan.FromSeconds(6)), "the 2 second timeout holds");
            }
        }

        private static Task<StatusReply> StatusFor(StatusService status)
        {
            return status.GetAsync(CancellationToken.None);
        }

        [Test]
        public async Task TwoRequestsInsideTheBoundMakeOnePollOfEachServiceAndOneAfterItMakesAnother()
        {
            FakeService a = Fake(FakeBehaviour.Healthy);
            using (StatusService status = Service(new[] { Entry("a", a.HealthUrl) }, tweak: s => s.StatusCacheSeconds = 10))
            {
                await status.GetAsync(CancellationToken.None);
                m_time.Advance(TimeSpan.FromSeconds(9));
                await status.GetAsync(CancellationToken.None);
                Assert.That(a.Requests, Is.EqualTo(1));

                m_time.Advance(TimeSpan.FromSeconds(2));
                await status.GetAsync(CancellationToken.None);
                Assert.That(a.Requests, Is.EqualTo(2));
            }
        }

        [Test]
        public async Task ManyRequestsAtOnceShareOnePoll()
        {
            FakeService a = Fake(FakeBehaviour.Healthy);
            using (StatusService status = Service(new[] { Entry("a", a.HealthUrl) }))
            {
                await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => status.GetAsync(CancellationToken.None)));

                Assert.That(a.Requests, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ARequestThatIsCancelledDoesNotSpoilTheSharedAnswer()
        {
            FakeService a = Fake(FakeBehaviour.Healthy);
            using (StatusService status = Service(new[] { Entry("a", a.HealthUrl) }))
            using (CancellationTokenSource gone = new CancellationTokenSource())
            {
                Task<StatusReply> impatient = status.GetAsync(gone.Token);
                gone.Cancel();
                try
                {
                    await impatient;
                }
                catch (OperationCanceledException)
                {
                }

                Assert.That((await status.GetAsync(CancellationToken.None)).Status, Is.EqualTo("up"));
            }
        }

        [Test]
        public async Task TheServicesAnswerToAnotherPollWhenTheyComeBack()
        {
            FakeService a = Fake(FakeBehaviour.Unavailable);
            using (StatusService status = Service(new[] { Entry("a", a.HealthUrl) }))
            {
                Assert.That((await status.GetAsync(CancellationToken.None)).Status, Is.EqualTo("down"));

                a.Behaviour = FakeBehaviour.Healthy;
                m_time.Advance(TimeSpan.FromSeconds(11));
                Assert.That((await status.GetAsync(CancellationToken.None)).Status, Is.EqualTo("up"));
            }
        }

        [Test]
        public async Task TheMessageIsTheStatusMessageFileAndEmptyWithoutOne()
        {
            using (StatusService none = Service(new StatusServiceEntry[0]))
                Assert.That((await none.GetAsync(CancellationToken.None)).Message, Is.Empty);

            m_folder.Write("status-message.txt", "Maintenance at 20:00");
            using (StatusService told = Service(new StatusServiceEntry[0]))
                Assert.That((await told.GetAsync(CancellationToken.None)).Message, Is.EqualTo("Maintenance at 20:00"));
        }

        [Test]
        public async Task TheCountsAreReportedWhenTheDatabaseGivesThemAndLeftOutWhenItDoesNot()
        {
            using (StatusService counted = Service(new StatusServiceEntry[0], _ => Task.FromResult(new CoreCounts(2, 1))))
            {
                StatusReply reply = await counted.GetAsync(CancellationToken.None);

                Assert.That(reply.Regions.Registered, Is.EqualTo(2));
                Assert.That(reply.Agents.Online, Is.EqualTo(1));
            }

            using (StatusService broken = Service(new StatusServiceEntry[0], _ => Task.FromResult<CoreCounts>(null)))
            {
                StatusReply reply = await broken.GetAsync(CancellationToken.None);

                Assert.That(reply.Regions, Is.Null);
                Assert.That(reply.Agents, Is.Null);
            }

            using (StatusService none = Service(new StatusServiceEntry[0], null))
                Assert.That((await none.GetAsync(CancellationToken.None)).Regions, Is.Null);
        }

        [Test]
        public async Task ShowCountsOffNeverAsksTheDatabase()
        {
            int asked = 0;
            using (StatusService status = Service(new StatusServiceEntry[0], _ => { asked++; return Task.FromResult(new CoreCounts(1, 1)); }, s => s.ShowCounts = false))
            {
                StatusReply reply = await status.GetAsync(CancellationToken.None);

                Assert.That(asked, Is.EqualTo(0));
                Assert.That(reply.Regions, Is.Null);
            }
        }

        [Test]
        public async Task ADatabaseThatThrowsIsLeftOutAndTheStatusStillAnswers()
        {
            using (StatusService status = Service(new StatusServiceEntry[0], _ => throw new InvalidOperationException("Server=secret-host;Password=hunter2")))
            {
                StatusReply reply = await status.GetAsync(CancellationToken.None);

                Assert.That(reply.Status, Is.EqualTo("up"));
                Assert.That(reply.Regions, Is.Null);
            }
        }

        [Test]
        public async Task CheckedAtIsTheTimeOfThePollInIsoFormat()
        {
            using (StatusService status = Service(new StatusServiceEntry[0]))
            {
                StatusReply reply = await status.GetAsync(CancellationToken.None);

                Assert.That(reply.CheckedAt, Is.EqualTo("2026-11-16T12:00:00Z"));
            }
        }
    }
}
