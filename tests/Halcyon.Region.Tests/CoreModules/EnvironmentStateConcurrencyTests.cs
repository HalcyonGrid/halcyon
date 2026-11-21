using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.Null;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <see cref="EnvironmentState"/> under load (docs/environment.md "llSetEnvironment", review): the database write of a change happens <b>outside the lock readers take</b>, so a slow store cannot stall the frame
    /// loop (<c>ParcelVersion</c>), <c>llGetEnvironment</c> or the capability; changes are still one at a time, so a script's set racing a person's edit loses neither, and the person's edit clears the layer as
    /// documented. A change is visible only after it is stored.
    /// </summary>
    [TestFixture]
    public class EnvironmentStateConcurrencyTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private readonly UUID m_region = UUID.Random();
        private readonly UUID m_parcel = UUID.Random();
        private NullDataStore m_inner;
        private IRegionDataStore m_store;
        private ManualResetEventSlim m_inStore;
        private ManualResetEventSlim m_releaseStore;
        private int m_storeCalls;
        private volatile bool m_slow;
        private EnvironmentState m_state;

        [SetUp]
        public void SetUp()
        {
            m_inner = new NullDataStore();
            m_inStore = new ManualResetEventSlim(false);
            m_releaseStore = new ManualResetEventSlim(false);
            m_slow = false;
            m_storeCalls = 0;

            m_store = Substitute.For<IRegionDataStore>();
            m_store.LoadRegionExtEnvironment(Arg.Any<UUID>()).Returns(c => m_inner.LoadRegionExtEnvironment(c.Arg<UUID>()));
            m_store.LoadParcelExtEnvironments(Arg.Any<UUID>()).Returns(c => m_inner.LoadParcelExtEnvironments(c.Arg<UUID>()));
            m_store.When(s => s.StoreRegionExtEnvironment(Arg.Any<StoredEnvironment>())).Do(c => Write(() => m_inner.StoreRegionExtEnvironment(c.Arg<StoredEnvironment>())));
            m_store.When(s => s.StoreParcelExtEnvironment(Arg.Any<StoredEnvironment>())).Do(c => Write(() => m_inner.StoreParcelExtEnvironment(c.Arg<StoredEnvironment>())));

            m_state = new EnvironmentState(m_region, m_store, id => null);
            Assert.That(m_state.Load(), Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            m_releaseStore.Set();
        }

        /// <summary>A store write: instant, or (when <c>m_slow</c>) held in the database until the test lets it finish.</summary>
        private void Write(Action write)
        {
            Interlocked.Increment(ref m_storeCalls);
            if (m_slow)
            {
                m_inStore.Set();
                Assert.That(m_releaseStore.Wait(Patience), Is.True, "the test never released the store");
            }
            write();
        }

        private static ScriptEnvironmentChange Gamma(float value)
        {
            return ScriptEnvironmentRules.Parse(new object[] { EnvironmentRule.SKY_GAMMA, value }, s => null);
        }

        private static string Body(string dayName)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(dayName);
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        private static double GammaOfFirstFrame(OSDMap env)
        {
            OSDMap day = (OSDMap)env["day_cycle"];
            OSD key = ((OSDArray)((OSDArray)day["tracks"])[1])[0];
            return ((OSDMap)((OSDMap)day["frames"])[((OSDMap)key)["key_name"].AsString()])["gamma"].AsReal();
        }

        private Task<EnvironmentUpdate> SlowSet(float value)
        {
            m_slow = true;
            Task<EnvironmentUpdate> set = Task.Run(() => m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(value)));
            Assert.That(m_inStore.Wait(Patience), Is.True, "the set never reached the store");
            return set;
        }

        [Test]
        public void AReaderIsNotBlockedWhileAScriptsChangeIsInTheStore()
        {
            double before = GammaOfFirstFrame(m_state.Describe(UUID.Zero, -1));
            Task<EnvironmentUpdate> set = SlowSet(7f);

            // The set is in the store now (a slow database). Everything a frame, a script or the capability reads must still answer.
            Task reads = Task.Run(() =>
            {
                m_state.ParcelVersion(m_parcel);
                m_state.RegionVersion.ToString();
                m_state.AllowParcelOverride.ToString();
                m_state.HasOwnEnvironment(UUID.Zero);
                m_state.SlotAt(500);
                m_state.Resolve(UUID.Zero, out _, out _, out _, out _);
                Assert.That(GammaOfFirstFrame(m_state.Describe(UUID.Zero, -1)), Is.EqualTo(before), "and shows the environment as it was: a change is visible only once it is stored");
                m_state.RegionAsLegacy();
            });
            bool answered = reads.Wait(TimeSpan.FromSeconds(3));
            m_releaseStore.Set();

            Assert.That(answered, Is.True, "a reader waited for a change that was in the database");
            Assert.That(set.Wait(Patience), Is.True);
            Assert.That(set.Result.Ok && set.Result.Changed, Is.True);
            Assert.That(GammaOfFirstFrame(m_state.Describe(UUID.Zero, -1)), Is.EqualTo(7), "once stored, it is seen");
        }

        [Test]
        public void AReaderIsNotBlockedByAPersonsChangeInTheStoreEither()
        {
            m_slow = true;
            Task<EnvironmentUpdate> apply = Task.Run(() => m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body("Slow")));
            Assert.That(m_inStore.Wait(Patience), Is.True);

            bool answered = Task.Run(() => m_state.ParcelVersion(m_parcel)).Wait(TimeSpan.FromSeconds(3));
            m_releaseStore.Set();

            Assert.That(answered, Is.True);
            Assert.That(apply.Wait(Patience), Is.True);
            Assert.That(apply.Result.Ok, Is.True);
        }

        [Test]
        public void AScriptsSetThatIsInTheStoreWhenAPersonEditsLosesNothingAndThePersonsEditClearsTheLayer()
        {
            int start = m_state.RegionVersion;
            Task<EnvironmentUpdate> set = SlowSet(7f);

            // A person saves a day while the script's change is being written. It waits its turn; it is not lost, and it is not overwritten by the script's row.
            Task<EnvironmentUpdate> person = Task.Run(() => m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body("Persons day")));
            Thread.Sleep(200);
            Assert.That(person.IsCompleted, Is.False, "changes are one at a time");
            m_slow = false;
            m_releaseStore.Set();

            Assert.That(set.Wait(Patience) && person.Wait(Patience), Is.True);
            Assert.That(set.Result.Ok, Is.True);
            Assert.That(person.Result.Ok, Is.True);
            StoredEnvironment row = m_inner.LoadRegionExtEnvironment(m_region);
            Assert.That(row.Version, Is.EqualTo(start + 2), "two changes, two versions: none lost");
            Assert.That(m_state.RegionVersion, Is.EqualTo(start + 2));
            Assert.That(row.ScriptOverrides, Is.Null, "the person's edit came after the script's and cleared the layer, as documented");
            Assert.That(row.DayName, Is.EqualTo("Persons day"));
            OSDMap shown = m_state.Describe(UUID.Zero, -1);
            Assert.That(GammaOfFirstFrame(shown), Is.Not.EqualTo(7));
            Assert.That(shown["day_names"].AsString(), Is.EqualTo("Persons day"));
        }

        [Test]
        public void APersonsEditThatIsInTheStoreWhenAScriptSetsKeepsThePersonsDayAndLayersOnIt()
        {
            int start = m_state.RegionVersion;
            m_slow = true;
            Task<EnvironmentUpdate> person = Task.Run(() => m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body("Persons day")));
            Assert.That(m_inStore.Wait(Patience), Is.True);
            Task<EnvironmentUpdate> set = Task.Run(() => m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f)));
            Thread.Sleep(200);
            m_slow = false;
            m_releaseStore.Set();

            Assert.That(person.Wait(Patience) && set.Wait(Patience), Is.True);
            StoredEnvironment row = m_inner.LoadRegionExtEnvironment(m_region);
            Assert.That(row.Version, Is.EqualTo(start + 2));
            Assert.That(row.DayName, Is.EqualTo("Persons day"), "the script's change was made on the person's day, not on the one before it");
            Assert.That(row.ScriptOverrides, Is.Not.Null);
            OSDMap shown = m_state.Describe(UUID.Zero, -1);
            Assert.That(GammaOfFirstFrame(shown), Is.EqualTo(7));
        }

        [Test]
        public void ManyScriptsAndPeopleChangingTheSameScopeAtOnceLoseNoUpdateAndLeaveTheStoreAndTheMemoryAlike()
        {
            int start = m_state.RegionVersion;
            int changes = 0;
            List<Task> tasks = new List<Task>();
            for (int t = 0; t < 6; t++)
            {
                int thread = t;
                tasks.Add(Task.Run(() =>
                {
                    for (int i = 0; i < 40; i++)
                    {
                        EnvironmentUpdate update = m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(1f + (thread * 40 + i) % 19));
                        Assert.That(update.Ok, Is.True);
                        if (update.Changed)
                            Interlocked.Increment(ref changes);
                    }
                }));
            }
            for (int t = 0; t < 2; t++)
            {
                int person = t;
                tasks.Add(Task.Run(() =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        EnvironmentUpdate update = m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body("Day " + person + "-" + i));
                        Assert.That(update.Ok, Is.True);
                        Interlocked.Increment(ref changes);
                    }
                }));
            }
            Assert.That(Task.WaitAll(tasks.ToArray(), Patience), Is.True);

            StoredEnvironment row = m_inner.LoadRegionExtEnvironment(m_region);
            Assert.That(row.Version, Is.EqualTo(start + changes), "every change that changed something has a version of its own");
            Assert.That(m_state.RegionVersion, Is.EqualTo(row.Version), "memory and database agree");
            EnvironmentState reloaded = new EnvironmentState(m_region, m_inner, id => null);
            Assert.That(reloaded.Load(), Is.True);
            Assert.That(reloaded.Describe(UUID.Zero, -1).ToString(), Is.EqualTo(m_state.Describe(UUID.Zero, -1).ToString()), "what a restart would read is what is shown");
        }

        [Test]
        public void TheEffectiveDayIsMadeOncePerChangeAndNotOnEveryRead()
        {
            Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f)).Ok, Is.True);

            m_state.Resolve(UUID.Zero, out OSDMap first, out _, out _, out _);
            m_state.Resolve(UUID.Zero, out OSDMap second, out _, out _, out _);
            OSDMap shownFirst = m_state.Describe(UUID.Zero, -1);
            OSDMap shownSecond = m_state.Describe(UUID.Zero, -1);

            Assert.That(second, Is.SameAs(first), "a read hands out the layered day that the change made");
            Assert.That(shownSecond["day_cycle"], Is.SameAs(shownFirst["day_cycle"]));
            Assert.That(shownSecond["day_hash"].AsInteger(), Is.EqualTo(shownFirst["day_hash"].AsInteger()));

            Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(8f)).Ok, Is.True);
            m_state.Resolve(UUID.Zero, out OSDMap changed, out _, out _, out _);
            Assert.That(changed, Is.Not.SameAs(first), "and a change makes the next one");
        }

        [Test]
        public void ARowReplacedWhileAChangeWasInTheStoreRefusesTheChangeAndPublishesNothing()
        {
            // The state is loaded again from the database (a restart's path) while a script's change is being written: its publish finds that what it was made from is gone, and refuses
            // (nothing wrong is shown; the next change is made from what the database holds).
            Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(3f)).Ok, Is.True, "the region has a row to be replaced");
            Task<EnvironmentUpdate> set = SlowSet(7f);
            Assert.That(m_state.Load(), Is.True);
            m_slow = false;
            m_releaseStore.Set();

            Assert.That(set.Wait(Patience), Is.True);
            Assert.That(set.Result.Ok, Is.False, "refused");
            Assert.That(set.Result.Status, Is.EqualTo(409));
        }
    }
}
