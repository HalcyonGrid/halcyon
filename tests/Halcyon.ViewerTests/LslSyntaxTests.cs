using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The script editor's syntax file through a real simulator, as the viewer fetches it (handoff brief 20 session C item 7, docs/script-editor-syntax.md; Firestorm <c>llsyntaxid.cpp</c>): the simulator
    /// features carry <c>LSLSyntaxId</c>, the two capabilities answer the file generated from Phlox's tables, the id is a hash of the file (so a viewer's cached copy is keyed by content), and a flood is cut.
    /// </summary>
    [TestFixture]
    public class LslSyntaxTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        [Test]
        public async Task TheFeaturesCarryTheIdAndBothCapabilitiesAnswerTheFileThatIdNames()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                LlsdResponse features = await ViewerSession.GetLlsd(await viewer.Capability("SimulatorFeatures"));
                OSDMap map = (OSDMap)features.Body;
                Assert.That(map.ContainsKey("LSLSyntaxId"), Is.True, "the viewer fetches the file only for a region that says which one it is: " + features.Raw);
                UUID id = map["LSLSyntaxId"].AsUUID();
                Assert.That(id, Is.Not.EqualTo(UUID.Zero));

                System.Collections.Generic.IDictionary<string, Uri> offered = await viewer.Capabilities("LSLSyntax", "ScriptDefinitions");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "LSLSyntax", "ScriptDefinitions" }));

                // What the viewer's legacy fetch reads (fetchKeywordsFileCoro): the file, with the schema version it checks.
                LlsdResponse syntax = await ViewerSession.GetLlsd(offered["LSLSyntax"]);
                Assert.That(syntax.Status, Is.EqualTo(HttpStatusCode.OK), syntax.Raw);
                OSDMap file = (OSDMap)syntax.Body;
                Assert.That(file["llsd-lsl-syntax-version"].AsInteger(), Is.EqualTo(2));
                Assert.That(((OSDMap)file["functions"]).Keys, Is.SupersetOf(new[] { "llSay", "llGetEnvironment", "llSetEnvironment", "llStartObjectAnimation", "llSetRenderMaterial", "llSetLinkRenderMaterial", "llGetRenderMaterial", "llSetLinkGLTFOverrides", "llIsLinkGLTFMaterial", "iwGetLastOwner", "halGetLastOwner", "botCreateBot" }));
                Assert.That(((OSDMap)file["constants"]).Keys, Is.SupersetOf(new[] { "PI", "TRUE", "NULL_KEY", "SKY_SUN", "SKY_CLOUD_TEXTURE", "ENV_OK", "ENV_THROTTLE", "PRIM_RENDER_MATERIAL", "PRIM_GLTF_BASE_COLOR", "OVERRIDE_GLTF_BASE_ALPHA", "INVENTORY_MATERIAL", "IW_MATCH_EQUAL", "HAL_MATCH_EQUAL" }));
                Assert.That(((OSDMap)file["events"]).Keys, Is.SupersetOf(new[] { "touch_start", "state_entry", "listen" }));
                OSDMap say = (OSDMap)((OSDMap)file["functions"])["llSay"];
                Assert.That(((OSDArray)say["arguments"]).Cast<OSDMap>().Select(a => a.Keys.Single()), Is.EqualTo(new[] { "channel", "msg" }));

                // The id names this file: the first 16 bytes of its SHA-256, so a viewer's copy for an id never goes stale.
                Assert.That(new UUID(SHA256.HashData(syntax.Bytes), 0), Is.EqualTo(id));

                // What the viewer prefers when both are offered (fetchKeywordsDefsCoro): the same file under its name.
                LlsdResponse definitions = await ViewerSession.GetLlsd(offered["ScriptDefinitions"]);
                Assert.That(definitions.Status, Is.EqualTo(HttpStatusCode.OK), definitions.Raw);
                OSDMap files = (OSDMap)((OSDMap)definitions.Body)["files"];
                Assert.That(files.Keys, Is.EqualTo(new[] { "lsl_keywords.xml" }));
                Assert.That(OSDParser.SerializeLLSDXmlString(files["lsl_keywords.xml"]), Is.EqualTo(OSDParser.SerializeLLSDXmlString(file)));
            }
        }

        [Test]
        public async Task AFloodOfFetchesIsCutAtTooManyRequests()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri cap = await viewer.Capability("LSLSyntax");
                int refused = 0;
                for (int i = 0; i < 20; i++)
                    if ((await ViewerSession.GetLlsd(cap)).Status == (HttpStatusCode)429)
                        refused++;

                Assert.That(refused, Is.GreaterThanOrEqualTo(8), "ten a minute: the rest are refused");
            }
        }
    }
}
