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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Capabilities;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The built aperture executable, as a child process, against the WHIP server: the texture path that the
    /// simulator, Aperture and WHIP make together (ADR 0027), with this test acting as the simulator. It sends
    /// the requests AssetCapsModule sends. No viewer exists in the tests yet, so no simulator registers a
    /// capability here; the headless viewer covers that path.
    /// </summary>
    [TestFixture]
    public class ApertureTests
    {
        private const string Token = "integration-token";

        private string m_runDirectory;
        private ChildProcess m_aperture;
        private HttpClient m_http;
        private AssetBase m_texture;
        private AssetBase m_animation;
        private AssetBase m_notecard;

        [OneTimeSetUp]
        public async Task StartAperture()
        {
            // A texture in WHIP, put there the way the simulator puts assets there.
            m_texture = new AssetBase(UUID.Random(), "aperture test texture");
            m_texture.Type = (sbyte)AssetType.Texture;
            m_texture.Data = new byte[40000];
            new Random().NextBytes(m_texture.Data);
            new byte[] { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A }.CopyTo(m_texture.Data, 0); // JPEG-2000 magic numbers

            m_animation = new AssetBase(UUID.Random(), "aperture test animation");
            m_animation.Type = (sbyte)AssetType.Animation;
            m_animation.Data = new byte[3000];
            new Random().NextBytes(m_animation.Data);

            m_notecard = new AssetBase(UUID.Random(), "aperture test notecard");
            m_notecard.Type = (sbyte)AssetType.Notecard;
            m_notecard.Data = System.Text.Encoding.UTF8.GetBytes("Linden text version 2\n{\n}\nText length 0\n");

            IConfigSource source = new ConfigSource();
            source.AddConfig("Network").Set("asset_server_url", WhipServer.Url);
            AssetStore store = AssetStore.FromConfig(source);
            store.AddAsset(m_texture, AssetRequestInfo.InternalRequest());
            store.AddAsset(m_animation, AssetRequestInfo.InternalRequest());
            store.AddAsset(m_notecard, AssetRequestInfo.InternalRequest());

            // aperture.toml, made from the sample that ships (bin/aperture.sample.toml), as the operator would.
            int port = ChildProcess.FreeTcpPort();
            m_runDirectory = Path.Combine(Path.GetTempPath(), "aperture-it-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_runDirectory);

            string ini = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "aperture.sample.toml"));
            ini = Replace(ini, "AdminToken = \"\"", "AdminToken = \"" + Token + "\"");
            ini = Replace(ini, "#Port = 8000", "Port = " + port);
            ini = Replace(ini, "#Servers = \"\"", "Servers = \"AssetWHIP1\"");
            ini = Replace(ini, "#Type = \"WHIP\"", "Type = \"WHIP\"");
            ini = Replace(ini, "#Host = \"\"", "Host = \"" + WhipServer.Host + "\"");
            ini = Replace(ini, "#Port = 32700", "Port = " + WhipServer.MappedPort);
            ini = Replace(ini, "#Password = \"changeme\"", "Password = \"" + WhipServer.Password + "\"");
            string iniPath = Path.Combine(m_runDirectory, "aperture.toml");
            File.WriteAllText(iniPath, ini);

            m_aperture = new ChildProcess("Halcyon.Aperture", "aperture", m_runDirectory, new[] { "-config=" + iniPath });
            m_http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(30) };

            await m_aperture.WaitForHttp(m_http.BaseAddress + "CAPS/HTT/TEST", TimeSpan.FromSeconds(60));
        }

        [OneTimeTearDown]
        public void StopAperture()
        {
            m_http?.Dispose();
            m_aperture?.Dispose();

            if (m_runDirectory != null && Directory.Exists(m_runDirectory))
            {
                try { Directory.Delete(m_runDirectory, true); } catch (IOException) { }
            }
        }

        private static string Replace(string text, string from, string to)
        {
            Assert.That(text, Does.Contain(from), "aperture.sample.toml no longer has the line this test edits: " + from);
            return text.Replace(from, to);
        }

        #region What the simulator sends, built from the constants of AssetCapsModule

        private static string Constant(string name)
        {
            return (string)typeof(AssetCapsModule).GetField(name, BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue();
        }

        // AssetCapsModule: externalBaseURL + XXX_TOKEN_URL + m_apToken + "/" + capID.ToString() [+ "/" + bwMax.ToString()]
        private Task<HttpResponseMessage> Simulator(string constantName, UUID capId, string bandwidth = null)
        {
            string url = Constant(constantName) + Token + "/" + capId.ToString() + (bandwidth != null ? "/" + bandwidth : "");
            return m_http.GetAsync(url);
        }

        private Task<HttpResponseMessage> AddCap(UUID capId) { return Simulator("ADD_CAPS_TOKEN_URL", capId); }
        private Task<HttpResponseMessage> RemoveCap(UUID capId) { return Simulator("REM_CAPS_TOKEN_URL", capId); }
        private Task<HttpResponseMessage> Pause(UUID capId) { return Simulator("PAUSE_TOKEN_URL", capId); }
        private Task<HttpResponseMessage> Resume(UUID capId) { return Simulator("RESUME_TOKEN_URL", capId); }

        /// <summary>What a region of the previous minor still sends during a rolling upgrade (ADR 0047): this region sends no LIMIT.</summary>
        private Task<HttpResponseMessage> Limit(UUID capId, int bwMax) { return m_http.GetAsync("/CAPS/HTT/LIMIT/" + Token + "/" + capId.ToString() + "/" + bwMax.ToString()); }

        #endregion

        /// <summary>What the viewer is handed: the GetTexture URL, /CAPS/HTT/{capID}, and what it adds to it.</summary>
        private Task<HttpResponseMessage> ViewerGet(UUID capId, string range = null)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/CAPS/HTT/" + capId.ToString() + "/?texture_id=" + m_texture.FullID);
            if (range != null)
                request.Headers.TryAddWithoutValidation("Range", range);
            return m_http.SendAsync(request);
        }

        private async Task WithLogsOnFailure(Func<Task> test)
        {
            try
            {
                await test();
            }
            catch
            {
                TestContext.Error.WriteLine(m_aperture.OutputTail());
                throw;
            }
        }

        [Test]
        public void SimulatorUsesTheUrlsAperturesAnswers()
        {
            Assert.That(Constant("ADD_CAPS_TOKEN_URL"), Is.EqualTo("/CAPS/HTT/ADDCAP/"));
            Assert.That(Constant("REM_CAPS_TOKEN_URL"), Is.EqualTo("/CAPS/HTT/REMCAP/"));
            Assert.That(Constant("PAUSE_TOKEN_URL"), Is.EqualTo("/CAPS/HTT/PAUSE/"));
            Assert.That(Constant("RESUME_TOKEN_URL"), Is.EqualTo("/CAPS/HTT/RESUME/"));
        }

        [Test]
        public async Task UnregisteredCapabilityIsRefused()
        {
            await WithLogsOnFailure(async () =>
            {
                using (HttpResponseMessage response = await ViewerGet(UUID.Random()))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            });
        }

        [Test]
        public async Task RegisteredCapabilityReturnsTheTextureByteForByte()
        {
            await WithLogsOnFailure(async () =>
            {
                UUID capId = UUID.Random();
                using (HttpResponseMessage added = await AddCap(capId))
                    Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                // The whole asset.
                using (HttpResponseMessage whole = await ViewerGet(capId))
                {
                    Assert.That(whole.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(whole.Content.Headers.ContentType.MediaType, Is.EqualTo("image/x-j2c"));
                    Assert.That(await whole.Content.ReadAsByteArrayAsync(), Is.EqualTo(m_texture.Data));
                }

                // What a viewer does: the asset in ranges.
                byte[] assembled = new byte[m_texture.Data.Length];
                for (int from = 0; from < assembled.Length; from += 15000)
                {
                    int to = Math.Min(from + 15000, assembled.Length) - 1;
                    using (HttpResponseMessage part = await ViewerGet(capId, "bytes=" + from + "-" + to))
                    {
                        Assert.That(part.StatusCode, Is.EqualTo(HttpStatusCode.PartialContent));
                        Assert.That(part.Content.Headers.ContentRange.ToString(), Is.EqualTo("bytes " + from + "-" + to + "/" + assembled.Length));
                        (await part.Content.ReadAsByteArrayAsync()).CopyTo(assembled, from);
                    }
                }
                Assert.That(assembled, Is.EqualTo(m_texture.Data));

                (await RemoveCap(capId)).Dispose();
            });
        }

        [Test]
        public async Task FetchWhilePausedWaitsThenCompletesOnResume()
        {
            await WithLogsOnFailure(async () =>
            {
                UUID capId = UUID.Random();
                (await AddCap(capId)).Dispose();
                using (HttpResponseMessage paused = await Pause(capId))
                    Assert.That(paused.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                Task<HttpResponseMessage> fetch = ViewerGet(capId);
                Assert.That(await Task.WhenAny(fetch, Task.Delay(1500)), Is.Not.SameAs(fetch), "the fetch should wait while the capability is paused");

                using (HttpResponseMessage resumed = await Resume(capId))
                    Assert.That(resumed.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                using (HttpResponseMessage response = await fetch.WaitAsync(TimeSpan.FromSeconds(20)))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(m_texture.Data));
                }

                (await RemoveCap(capId)).Dispose();
            });
        }

        [Test]
        public async Task ViewerAssetServesAnAnimationAndNeverANotecard()
        {
            await WithLogsOnFailure(async () =>
            {
                // The ViewerAsset capability is the same URL: the viewer adds "/?{asset type name}_id=" (docs/aperture/api.md).
                UUID capId = UUID.Random();
                (await AddCap(capId)).Dispose();

                using (HttpResponseMessage animation = await m_http.GetAsync("/CAPS/HTT/" + capId + "/?animatn_id=" + m_animation.FullID))
                {
                    Assert.That(animation.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(await animation.Content.ReadAsByteArrayAsync(), Is.EqualTo(m_animation.Data));
                }

                // A notecard is in WHIP and its ID is right, but access to it needs an inventory permission check.
                foreach (string parameter in new[] { "notecard_id", "sound_id", "texture_id" })
                {
                    using (HttpResponseMessage notecard = await m_http.GetAsync("/CAPS/HTT/" + capId + "/?" + parameter + "=" + m_notecard.FullID))
                        Assert.That(notecard.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), parameter);
                }

                (await RemoveCap(capId)).Dispose();
            });
        }

        [Test]
        public async Task LimitIsAcceptedAndStillServes()
        {
            await WithLogsOnFailure(async () =>
            {
                UUID capId = UUID.Random();
                (await AddCap(capId)).Dispose();

                // The viewer's slider at its maximum, as a region of the previous minor sends it: accepted, and it changes nothing (ADR aperture/0001).
                using (HttpResponseMessage limited = await Limit(capId, 319000))
                    Assert.That(limited.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                using (HttpResponseMessage response = await ViewerGet(capId))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(m_texture.Data));
                }

                (await RemoveCap(capId)).Dispose();
            });
        }

        [Test]
        public async Task RemovedCapabilityIsRefusedAgain()
        {
            await WithLogsOnFailure(async () =>
            {
                UUID capId = UUID.Random();
                (await AddCap(capId)).Dispose();
                using (HttpResponseMessage before = await ViewerGet(capId))
                    Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                // The simulator removes the one capability twice, for GetTexture and for GetMesh.
                using (HttpResponseMessage first = await RemoveCap(capId))
                    Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                using (HttpResponseMessage second = await RemoveCap(capId))
                    Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                using (HttpResponseMessage after = await ViewerGet(capId))
                    Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            });
        }

        [Test]
        public async Task WrongTokenIsRefused()
        {
            await WithLogsOnFailure(async () =>
            {
                UUID capId = UUID.Random();
                using (HttpResponseMessage response = await m_http.GetAsync(Constant("ADD_CAPS_TOKEN_URL") + "not-the-token/" + capId))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

                using (HttpResponseMessage fetch = await ViewerGet(capId))
                    Assert.That(fetch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "and the capability was not registered");
            });
        }

        [Test]
        public async Task ApertureIsStillRunningAfterAllOfThat()
        {
            await Task.Delay(100);
            Assert.That(m_aperture.HasExited, Is.False, m_aperture.OutputTail());
        }
    }
}
