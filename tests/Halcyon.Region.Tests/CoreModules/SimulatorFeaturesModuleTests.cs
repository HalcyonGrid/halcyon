using System;
using System.Linq;
using Halcyon.Configuration;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Region.CoreModules.Capabilities;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What the SimulatorFeatures capability tells viewers. A viewer takes each key at its word, so a key is present
    /// only when Halcyon does the thing (handoff brief 14 item 5; docs/viewer-support.md has the keys Firestorm reads).
    /// </summary>
    [TestFixture]
    public class SimulatorFeaturesModuleTests
    {
        private static OSDMap Features(string toml)
        {
            SimulatorFeaturesModule module = new SimulatorFeaturesModule();
            module.Initialize(TomlConfigSource.Parse(toml, "test"));
            return module.GetFeatures();
        }

        [Test]
        public void TheDefaultsAnnounceOnlyWhatHalcyonDoes()
        {
            OSDMap features = Features("[Startup]\n");

            Assert.That(features["MeshRezEnabled"].AsBoolean(), Is.True, features.ToString());
            Assert.That(features["AvatarHoverHeightEnabled"].AsBoolean(), Is.True);
            Assert.That(features["DynamicPathfindingEnabled"].AsBoolean(), Is.False);
            Assert.That(features["BakesOnMeshEnabled"].AsBoolean(), Is.True, "the region stores and relays all eleven baked slots (brief 15)");

            // Animated mesh (brief 15 session 2): the two limits Firestorm reads, from AnimatedObjects (llagentbenefits.cpp, llviewerobject.cpp).
            OSDMap animated = (OSDMap)features["AnimatedObjects"];
            Assert.That(animated["AnimatedObjectMaxTris"].AsInteger(), Is.EqualTo(100000));
            Assert.That(animated["MaxAgentAnimatedObjectAttachments"].AsInteger(), Is.EqualTo(2));

            OSDMap shapes = (OSDMap)features["PhysicsShapeTypes"];
            Assert.That(shapes.Keys.OrderBy(k => k), Is.EqualTo(new[] { "convex", "none", "prim" }));

            // Features of other briefs, and of Second Life only: absent, not false, so a viewer cannot mistake them for an answer.
            // PBR materials (brief 17 stage d, ADR 0042 point 4): the viewer's own swatch preview of a material. The editor and the PBR tab are gated on the two UpdateMaterial* capabilities (llmaterialeditor.cpp,
            // capabilitiesAvailable), not on this; GLTFEnabled is the viewer's glTF scene switch (llviewermenu.cpp, enable_gltf) and stays unannounced. The terrain keys are another feature (brief 61): this module alone never announces them; TerrainModifyRegionModule adds both, together, only when the region's table is readable (TerrainModifyRegionTests).
            Assert.That(features["PBRMaterialSwatchEnabled"].AsBoolean(), Is.True);

            foreach (string key in new[] { "GLTFEnabled", "PBRTerrainEnabled",
                "PBRTerrainTransformsEnabled", "MaxTextureResolution", "LuaScriptsEnabled", "VoiceServerType", "god_names", "HostName" })
                Assert.That(features.ContainsKey(key), Is.False, key + " is announced but Halcyon does not provide it.");
        }

        [Test]
        public void TheAnimatedObjectLimitsAreTheOperatorsAndSwitchingItOffRemovesTheKey()
        {
            OSDMap animated = (OSDMap)Features("[AnimatedObjects]\nMaxTriangles = 50000\nMaxAgentAttachments = 5\n")["AnimatedObjects"];
            Assert.That(animated["AnimatedObjectMaxTris"].AsInteger(), Is.EqualTo(50000));
            Assert.That(animated["MaxAgentAnimatedObjectAttachments"].AsInteger(), Is.EqualTo(5));

            Assert.That(Features("[AnimatedObjects]\nEnabled = false\n").ContainsKey("AnimatedObjects"), Is.False, "a region that does none does not say so");
        }

        [Test]
        public void MeshUploadNeedsTheUploadCapabilityToBeOn()
        {
            Assert.That(Features("[Mesh]\nAllowMeshUpload = true\n")["MeshUploadEnabled"].AsBoolean(), Is.True);
            Assert.That(Features("[Mesh]\nAllowMeshUpload = false\n")["MeshUploadEnabled"].AsBoolean(), Is.False);

            // Unset, the upload is on (the owner's decision, 2026-11-18): with no [Mesh] section, and with a [Mesh] section that leaves the key out.
            Assert.That(Features("[Startup]\n")["MeshUploadEnabled"].AsBoolean(), Is.True);
            Assert.That(Features("[Mesh]\n")["MeshUploadEnabled"].AsBoolean(), Is.True);
        }

        [Test]
        public void SwitchingMeshOffSwitchesRezAndUploadOff()
        {
            OSDMap features = Features("[SimulatorFeatures]\nMeshEnabled = false\n[Mesh]\nAllowMeshUpload = true\n");

            Assert.That(features["MeshRezEnabled"].AsBoolean(), Is.False);
            Assert.That(features["MeshUploadEnabled"].AsBoolean(), Is.False);
            Assert.That(features["MeshXferEnabled"].AsBoolean(), Is.False);
        }

        [Test]
        public void MaterialsAreAnnouncedOnlyWhileTheModuleIsOn()
        {
            Assert.That(Features("[Startup]\n").ContainsKey("RenderMaterialsCapability"), Is.True);
            Assert.That(Features("[RenderMaterials]\nEnabled = false\n").ContainsKey("RenderMaterialsCapability"), Is.False);
            Assert.That(Features("[RenderMaterials]\nEnabled = false\n").ContainsKey("MaxMaterialsPerTransaction"), Is.False);
        }

        [Test]
        public void TheGridAndItsServicesComeFromTheConfiguration()
        {
            OSDMap extras = (OSDMap)Features(
                "[GridInfo]\ngridname = \"Test Grid\"\ngridnick = \"tg\"\nlogin = \"http://login.example:8002/\"\neconomy = \"http://pay.example/\"\n" +
                "[SimulatorFeatures]\nMapImageServerURI = \"http://map.example\"\nSearchServerURI = \"http://search.example/\"\nDestinationGuideURI = \"http://guide.example/\"\n")["OpenSimExtras"];

            Assert.That(extras["GridName"].AsString(), Is.EqualTo("Test Grid"));
            Assert.That(extras["GridNick"].AsString(), Is.EqualTo("tg"));
            Assert.That(extras["GridURL"].AsString(), Is.EqualTo("http://login.example:8002/"));
            Assert.That(extras["currency-base-uri"].AsString(), Is.EqualTo("http://pay.example/"));
            Assert.That(extras["map-server-url"].AsString(), Is.EqualTo("http://map.example/"));
            Assert.That(extras["search-server-url"].AsString(), Is.EqualTo("http://search.example/"));
            Assert.That(extras["destination-guide-url"].AsString(), Is.EqualTo("http://guide.example/"));
            Assert.That(extras["ExportSupported"].AsBoolean(), Is.True);
            Assert.That(extras["say-range"].AsInteger(), Is.EqualTo(30));
        }

        [Test]
        public void ExportIsSupportedByDefaultAndAGridCanSwitchItOff()
        {
            // Brief 53 D6 (owner, 2026-11-19): default true, a per-grid override, documented (docs/viewer-support.md, "Export permission and ExportSupported").
            // The key is always sent, with a value: a viewer that finds none treats the grid as not supporting export.
            Assert.That(((OSDMap)Features("[Startup]\n")["OpenSimExtras"])["ExportSupported"].AsBoolean(), Is.True, "no [SimulatorFeatures] section");
            Assert.That(((OSDMap)Features("[SimulatorFeatures]\n")["OpenSimExtras"])["ExportSupported"].AsBoolean(), Is.True, "a section that leaves the key out");
            Assert.That(((OSDMap)Features("[SimulatorFeatures]\nExportSupported = true\n")["OpenSimExtras"])["ExportSupported"].AsBoolean(), Is.True);

            OSDMap overridden = (OSDMap)Features("[SimulatorFeatures]\nExportSupported = false\n")["OpenSimExtras"];
            Assert.That(overridden.ContainsKey("ExportSupported"), Is.True, "false is announced, not left out");
            Assert.That(overridden["ExportSupported"].AsBoolean(), Is.False);
        }

        [Test]
        public void TheDestinationGuideIsThePagesDestinationsUrlWhenOnlyThePublicUrlIsSet()
        {
            OSDMap extras = (OSDMap)Features("[GridPages]\npublic_url = \"http://pages.example:8009/\"\n")["OpenSimExtras"];

            Assert.That(extras["destination-guide-url"].AsString(), Is.EqualTo("http://pages.example:8009/destinations"));
        }

        [Test]
        public void TheOperatorsOwnDestinationGuideWinsOverThePagesUrl()
        {
            OSDMap extras = (OSDMap)Features("[SimulatorFeatures]\nDestinationGuideURI = \"http://guide.example/\"\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n")["OpenSimExtras"];

            Assert.That(extras["destination-guide-url"].AsString(), Is.EqualTo("http://guide.example/"));
        }

        [Test]
        public void AnInvalidPublicUrlAddsNoDestinationGuide()
        {
            OSDMap extras = (OSDMap)Features("[GridPages]\npublic_url = \"not a url\"\n")["OpenSimExtras"];

            Assert.That(extras.ContainsKey("destination-guide-url"), Is.False);
        }

        [Test]
        public void ASettingThatIsNotConfiguredIsNotAnnounced()
        {
            OSDMap extras = (OSDMap)Features("[Startup]\n")["OpenSimExtras"];

            foreach (string key in new[] { "GridName", "GridNick", "GridURL", "currency-base-uri", "map-server-url", "search-server-url", "destination-guide-url" })
                Assert.That(extras.ContainsKey(key), Is.False, key);
        }
    }
}
