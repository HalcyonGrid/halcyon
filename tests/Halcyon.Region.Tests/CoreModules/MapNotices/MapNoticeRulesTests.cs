using System;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, the rules: the service lists in <c>info.pushNotifyEvents</c> what it wants (<c>ValidatedPrimDBUpdate</c>, <c>TerrainUpdate</c>, <c>EnvironmentUpdate</c>) and in
    /// <c>pCodesToIgnore</c> the prim codes it does not. <c>Environment</c> is sent only when <c>EnvironmentUpdate</c> is advertised (an older service answers 400 to it); region start and stop always are.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeRulesTests : MapNoticeFixture
    {
        private static string Events(params string[] names)
        {
            return "[" + string.Join(",", names.Select(n => "\"" + n + "\"")) + "]";
        }

        [Test]
        public void TheRulesAreReadFromTheServicesJson()
        {
            MapRules rules = MapRules.Parse(MapServiceStandIn.RulesJson(MapServiceStandIn.AllEvents, "[95,143]"));

            Assert.That(rules.WantsPrim, Is.True);
            Assert.That(rules.WantsTerrain, Is.True);
            Assert.That(rules.WantsEnvironment, Is.True);
            Assert.That(rules.PCodesToIgnore, Is.EquivalentTo(new uint[] { 95, 143 }));
            Assert.That(rules.Ignores(95), Is.True);
            Assert.That(rules.Ignores(9), Is.False);
        }

        [Test]
        public void ARulesDocumentWithoutTheEnvironmentEventDoesNotWantTheEnvironment()
        {
            MapRules rules = MapRules.Parse(MapServiceStandIn.RulesJson(Events("ValidatedPrimDBUpdate", "TerrainUpdate"), "null"));

            Assert.That(rules.WantsEnvironment, Is.False);
            Assert.That(rules.WantsPrim, Is.True);
            Assert.That(rules.WantsTerrain, Is.True);
            Assert.That(rules.PCodesToIgnore, Is.Empty);
        }

        [Test]
        public void AnyDbUpdateWantsPrimsAndTerrainAndNotTheEnvironment()
        {
            MapRules rules = MapRules.Parse(MapServiceStandIn.RulesJson(Events("AnyDBUpdate"), "null"));

            Assert.That(rules.WantsPrim, Is.True);
            Assert.That(rules.WantsTerrain, Is.True);
            Assert.That(rules.WantsEnvironment, Is.False, "the environment has its own name, and an older service answers 400 to it");
        }

        [TestCase("")]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("{}")]
        [TestCase("{\"info\":{}}")]
        [TestCase("{\"info\":{\"pushNotifyEvents\":\"EnvironmentUpdate\"}}")]
        public void ATextThatIsNotARulesDocumentIsNotRules(string text)
        {
            Assert.That(MapRules.Parse(text), Is.Null);
        }

        [Test]
        public async Task EnvironmentIsWithheldWhenTheServiceDoesNotAdvertiseIt()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson(Events("ValidatedPrimDBUpdate", "TerrainUpdate"), "null");
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(1), "an environment change alone sends nothing");

            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "TerrainElevation" }), "and it is left out of a notice that has other things in it");
        }

        [Test]
        public async Task EnvironmentIsSentWhenTheServiceAdvertisesIt()
        {
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Environment" }));
        }

        [Test]
        public async Task EnvironmentIsWithheldWhenTheRulesCouldNotBeRead()
        {
            Service.Rules = () => null;   // 500
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            await Quiet();
            Assert.That(Service.Updates.Skip(1).Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "TerrainTexture" }),
                "without rules the service is not known to understand Environment; terrain and prims, which every service takes, are sent");
        }

        [Test]
        public async Task AChangeTheServiceDoesNotWantIsNotSent()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson(Events("ValidatedPrimDBUpdate"), "null");
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(1), "the service did not ask for terrain");
        }

        [Test]
        public async Task StartAndStopAreSentWhateverTheRulesSay()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson("[]", "null");
            MapNoticeModule module = await StartOnline();

            module.RemoveRegion(Scene);

            Assert.That(Service.Updates.Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart", "RegionStop" }));
        }

        [Test]
        public async Task APrimWhoseCodeTheServiceIgnoresIsNotSent()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson(MapServiceStandIn.AllEvents, "[9]");   // 9 is a prim
            await StartOnline();

            AddPrim(Scene);
            Scene.Backup(true);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(1));
        }

        [Test]
        public async Task APrimWhoseCodeIsNotIgnoredIsSent()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson(MapServiceStandIn.AllEvents, "[95,111]");   // grass and a new tree
            await StartOnline();

            AddPrim(Scene);
            Scene.Backup(true);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Prim" }));
        }

        [Test]
        public async Task TheRulesAreReadAgainFromTimeToTime()
        {
            Service.Rules = () => MapServiceStandIn.RulesJson(Events("ValidatedPrimDBUpdate", "TerrainUpdate"), "null");
            await StartOnline(settings => settings.RulesRefresh = TimeSpan.FromMilliseconds(200));
            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(1), "not advertised yet");

            Service.Rules = () => MapServiceStandIn.RulesJson(MapServiceStandIn.AllEvents, "null");   // the service is upgraded
            await Task.Delay(700);
            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Environment" }));
            Assert.That(Service.RulesRequests.Length, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public async Task RulesThatCannotBeReadLaterKeepTheLastOnesInForce()
        {
            await StartOnline(settings => settings.RulesRefresh = TimeSpan.FromMilliseconds(200));
            Service.Rules = () => null;
            await Task.Delay(700);

            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Environment" }), "the rules known are not forgotten because one read failed");
        }
    }
}
