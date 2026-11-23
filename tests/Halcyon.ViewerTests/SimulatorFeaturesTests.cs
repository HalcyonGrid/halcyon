/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>The SimulatorFeatures capability as a viewer reads it (the module's own rules are in Halcyon.Region.Tests).</summary>
    [TestFixture]
    public class SimulatorFeaturesTests
    {
        [Test]
        public async Task TheRegionAnswersWithTheFeaturesItReallyHasAndNoMore()
        {
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                Uri url = await viewer.Capability("SimulatorFeatures");
                Assert.That(url, Is.Not.Null);

                LlsdResponse response = await ViewerSession.GetLlsd(url);
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                OSDMap features = (OSDMap)response.Body;

                Assert.That(features["MeshRezEnabled"].AsBoolean(), Is.True);
                Assert.That(features["MeshUploadEnabled"].AsBoolean(), Is.True, "the sample enables [Mesh] AllowMeshUpload");
                Assert.That(features["AvatarHoverHeightEnabled"].AsBoolean(), Is.True);
                Assert.That(((OSDMap)features["PhysicsShapeTypes"]).Keys.OrderBy(k => k), Is.EqualTo(new[] { "convex", "none", "prim" }));
                Assert.That(features["BakesOnMeshEnabled"].AsBoolean(), Is.True, "the region stores and relays all eleven baked slots (brief 15)");
                OSDMap animated = (OSDMap)features["AnimatedObjects"];
                Assert.That(animated["AnimatedObjectMaxTris"].AsInteger(), Is.GreaterThan(0), "the triangle budget Firestorm reads (llviewerobject.cpp, getAnimatedObjectMaxTris)");
                Assert.That(animated["MaxAgentAnimatedObjectAttachments"].AsInteger(), Is.GreaterThan(0), "the attachment limit Firestorm reads (llagentbenefits.cpp)");
                Assert.That(features["PBRMaterialSwatchEnabled"].AsBoolean(), Is.True, "the viewer's own material swatch preview (brief 17 stage d, ADR 0042 point 4)");
                // The terrain keys are announced, together, because the test world's region database has had region upgrade 4 (handoff brief 61, ADR 0043 point 8); a region whose table is missing announces neither (unit-tested).
                Assert.That(features["PBRTerrainEnabled"].AsBoolean(), Is.True, "terrain PBR: the table is readable and ModifyRegion is served");
                Assert.That(features["PBRTerrainTransformsEnabled"].AsBoolean(), Is.True, "announced with the first, never alone");
                foreach (string absent in new[] { "GLTFEnabled", "god_names" })
                    Assert.That(features.ContainsKey(absent), Is.False, absent);

                OSDMap extras = (OSDMap)features["OpenSimExtras"];
                Assert.That(extras["GridName"].AsString(), Is.EqualTo("Halcyon Grid"), "from [GridInfo] gridname in the sample");
                Assert.That(extras["GridNick"].AsString(), Is.EqualTo("halcyon"));
                Assert.That(extras.ContainsKey("search-server-url"), Is.True);
                Assert.That(extras.ContainsKey("map-server-url"), Is.True);
                Assert.That(extras["destination-guide-url"].AsString(), Is.EqualTo(ViewerWorld.GridPagesPublicUrl + "/destinations"),
                    "[GridPages] public_url is set in this world and [SimulatorFeatures] DestinationGuideURI is not (brief 39)");

                // The same answer reaches the client library, which reads the keys it knows.
                await LoginTests.WaitFor(() => viewer.Client.Network.CurrentSim.Features != null, "LibreMetaverse to read the features");
            }
        }

        [Test]
        public async Task TheLoginScreenAndTheRegionSayTheSameCurrencyAndTheRegionAnnouncesItsPrimLimits()
        {
            // Brief 53 D1 and D2. The two processes have separate settings and the sample sets neither (the world's user server file says hal$, its region the sample's default).
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                Assert.That((string)viewer.LoginResponse["currency"], Is.EqualTo("hal$"), "the login screen shows the grid's symbol, not the viewer's own OS$\n" + viewer.RawLoginResponse);

                OSDMap extras = (OSDMap)((OSDMap)(await ViewerSession.GetLlsd(await viewer.Capability("SimulatorFeatures"))).Body)["OpenSimExtras"];
                Assert.That(extras["currency"].AsString(), Is.EqualTo("hal$"), "the region's own messages use the same symbol");

                // The world's region definition sets no prim limits (SimulatorRunDirectory), so the built-in sizes 256 and 10 apply, not the region's prim count (brief 65); the minimum is SceneObjectPart.MIN_PART_SCALE.
                Assert.That(extras["MinPrimScale"].AsReal(), Is.EqualTo(0.001).Within(1e-6));
                Assert.That(extras["MaxPrimScale"].AsReal(), Is.EqualTo(256));
                Assert.That(extras["MaxPhysPrimScale"].AsReal(), Is.EqualTo(10));
                Assert.That(extras["ExportSupported"].AsBoolean(), Is.True, "the default (brief 53 D6); the override is unit-tested");
            }
        }
    }
}
