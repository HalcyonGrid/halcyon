using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The UDP texture path serves bakes only (docs/legacy-viewer-paths.md item 1, brief 19a): Firestorm and Cool VL Viewer fetch every avatar's baked texture from the avatar's region over
    /// <c>RequestImage</c> (<c>FTT_HOST_BAKE</c>, legacy baking) and every other texture over HTTP from <c>ViewerAsset</c>. The harness's client sends <c>RequestImage</c> as the viewer does
    /// (LibreMetaverse's own texture fetch would use HTTP) and reads <c>ImageData</c>, <c>ImagePacket</c> and <c>ImageNotInDatabase</c>.
    /// </summary>
    [TestFixture]
    public class UdpTextureBakesOnlyTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private sealed class ImageState
        {
            public bool NotInDatabase;
            public int Size = -1;
            public int Packets = -1;
            public readonly SortedDictionary<int, byte[]> Parts = new SortedDictionary<int, byte[]>();

            public bool Complete { get { lock (Parts) return Packets > 0 && Parts.Count == Packets; } }

            public byte[] Bytes()
            {
                lock (Parts)
                    return Parts.Values.SelectMany(p => p).ToArray();
            }
        }

        /// <summary>What a viewer's texture pipeline sees come back over UDP, by image ID.</summary>
        private sealed class UdpImages
        {
            private readonly ConcurrentDictionary<UUID, ImageState> m_images = new ConcurrentDictionary<UUID, ImageState>();

            public ImageState Of(UUID id) { return m_images.GetOrAdd(id, _ => new ImageState()); }

            public void Attach(GridClient client)
            {
                client.Network.RegisterCallback(PacketType.ImageData, (s, e) =>
                {
                    ImageDataPacket p = (ImageDataPacket)e.Packet;
                    ImageState state = Of(p.ImageID.ID);
                    lock (state.Parts)
                    {
                        state.Size = (int)p.ImageID.Size;
                        state.Packets = p.ImageID.Packets;
                        state.Parts[0] = p.ImageData.Data;
                    }
                });
                client.Network.RegisterCallback(PacketType.ImagePacket, (s, e) =>
                {
                    ImagePacketPacket p = (ImagePacketPacket)e.Packet;
                    ImageState state = Of(p.ImageID.ID);
                    lock (state.Parts)
                        state.Parts[p.ImageID.Packet] = p.ImageData.Data;
                });
                client.Network.RegisterCallback(PacketType.ImageNotInDatabase, (s, e) =>
                {
                    Of(((ImageNotInDatabasePacket)e.Packet).ImageID.ID).NotInDatabase = true;
                });
            }
        }

        /// <summary>A viewer that has no appearance of its own (the library's appearance manager sends one a few seconds after a login; this test is the viewer, so it stops it).</summary>
        private static async Task<ViewerSession> LogIn(ViewerAccount account, UdpImages images)
        {
            ViewerSession viewer = await ViewerSession.LogIn(World, account, prepare: images.Attach);
            viewer.Client.Appearance.Dispose();
            return viewer;
        }

        /// <summary>One <c>RequestImage</c> block, as the viewer's texture fetch writes it: the full image (discard 0), from the first packet, the baked type for a bake.</summary>
        private static void Request(ViewerSession viewer, UUID id, ImageType type = ImageType.Baked, sbyte discard = 0, float priority = 1013000f)
        {
            viewer.Client.Network.SendPacket(new RequestImagePacket
            {
                AgentData = new RequestImagePacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                RequestImage = new[] { new RequestImagePacket.RequestImageBlock { Image = id, DiscardLevel = discard, DownloadPriority = priority, Packet = 0, Type = (byte)type } },
            });
        }

        private static async Task Answered(ImageState state, string what)
        {
            await LoginTests.WaitFor(() => state.NotInDatabase || state.Complete, what);
        }

        private static void SetAppearance(ViewerSession viewer, UUID bake, byte slot, UUID cacheId)
        {
            Primitive.TextureEntry texture = new Primitive.TextureEntry(AppearanceManager.DEFAULT_AVATAR_TEXTURE);
            texture.CreateFace(slot).TextureID = bake;
            viewer.Client.Network.SendPacket(new AgentSetAppearancePacket
            {
                AgentData = new AgentSetAppearancePacket.AgentDataBlock
                {
                    AgentID = viewer.Client.Self.AgentID,
                    SessionID = viewer.Client.Self.SessionID,
                    SerialNum = 2,
                    Size = new Vector3(0.45f, 0.6f, 1.8f),
                },
                WearableData = new[] { new AgentSetAppearancePacket.WearableDataBlock { TextureIndex = slot, CacheID = cacheId } },
                ObjectData = new AgentSetAppearancePacket.ObjectDataBlock { TextureEntry = texture.GetBytes() },
                VisualParam = Enumerable.Range(0, AvatarAppearance.VISUALPARAM_COUNT).Select(_ => new AgentSetAppearancePacket.VisualParamBlock { ParamValue = 100 }).ToArray(),
            });
        }

        /// <summary>What a viewer does to bake its avatar: composes a texture, encodes it as JPEG 2000 and posts it to <c>UploadBakedTexture</c>; the region stores it and answers with the new asset's ID.</summary>
        private static async Task<(UUID Id, byte[] Data)> UploadBake(ViewerSession viewer)
        {
            SkiaSharp.SKBitmap bitmap = new SkiaSharp.SKBitmap(64, 64);
            using (SkiaSharp.SKCanvas canvas = new SkiaSharp.SKCanvas(bitmap))
                canvas.Clear(new SkiaSharp.SKColor(30, 200, 30));
            byte[] j2k = J2K.Encode(bitmap, true);

            LlsdResponse ticket = await viewer.PostCapability("UploadBakedTexture", new OSDMap());
            Assert.That(ticket.Status, Is.EqualTo(HttpStatusCode.OK), ticket.Raw);
            using (HttpClient http = new HttpClient())
            using (HttpResponseMessage response = await http.PostAsync(new Uri(((OSDMap)ticket.Body)["uploader"].AsString()), new ByteArrayContent(j2k)))
            {
                OSDMap done = (OSDMap)OSDParser.Deserialize(await response.Content.ReadAsByteArrayAsync());
                Assert.That(done["state"].AsString(), Is.EqualTo("complete"));
                return (done["new_asset"].AsUUID(), j2k);
            }
        }

        private static void AssertServed(ImageState state, byte[] expected)
        {
            Assert.That(state.NotInDatabase, Is.False, "the region said the image is not in its database");
            Assert.That(state.Size, Is.EqualTo(expected.Length));
            Assert.That(state.Bytes(), Is.EqualTo(expected));
        }

        /// <summary>(a) Viewer B fetches viewer A's baked texture over UDP, as it does for every avatar it sees: the ID is in A's appearance, which the region sent B.</summary>
        [Test]
        public async Task AViewerFetchesAnotherAvatarsBakedTextureOverUdp()
        {
            AssetBase bake = World.AddTexture("a bake in a stored appearance");
            ViewerAccount wearerAccount = await World.CreateAccount();
            ViewerAccount watcherAccount = await World.CreateAccount();
            UdpImages watcherImages = new UdpImages();

            await using (ViewerSession wearer = await LogIn(wearerAccount, new UdpImages()))
            await using (ViewerSession watcher = await LogIn(watcherAccount, watcherImages))
            {
                // The ID reaches the region only through A's appearance: nobody uploaded it and the cache never named it.
                SetAppearance(wearer, bake.FullID, 8, UUID.Random());
                await Task.Delay(1000);

                Request(watcher, bake.FullID);
                await Answered(watcherImages.Of(bake.FullID), "the bake to arrive over UDP");

                AssertServed(watcherImages.Of(bake.FullID), bake.Data);
            }
        }

        /// <summary>(b) A viewer fetches its own new bake over UDP straight after <c>UploadBakedTexture</c>, before it has sent <c>AgentSetAppearance</c> (Firestorm: <c>LLVOAvatarSelf::setNewBakedTexture</c>).</summary>
        [Test]
        public async Task AViewerFetchesItsOwnBakeOverUdpRightAfterUploadingItAndBeforeItSetsItsAppearance()
        {
            ViewerAccount account = await World.CreateAccount();
            UdpImages images = new UdpImages();

            await using (ViewerSession viewer = await LogIn(account, images))
            {
                (UUID id, byte[] j2k) = await UploadBake(viewer);

                Request(viewer, id);
                await Answered(images.Of(id), "the new bake to arrive over UDP");

                AssertServed(images.Of(id), j2k);
            }
        }

        /// <summary>(c) A texture that is in the store but is no one's bake gets <c>ImageNotInDatabase</c> over UDP, whatever the request says its type is, and is served through <c>ViewerAsset</c>.</summary>
        [Test]
        public async Task ATextureInTheStoreThatIsNoOnesBakeIsRefusedOverUdpAndServedThroughViewerAsset()
        {
            AssetBase texture = World.AddTexture("a scene texture");
            ViewerAccount account = await World.CreateAccount();
            UdpImages images = new UdpImages();

            await using (ViewerSession viewer = await LogIn(account, images))
            {
                // The type field is the viewer's to set and the region ignores it: asked for as a bake, the answer is the same.
                Request(viewer, texture.FullID, ImageType.Normal);
                await Answered(images.Of(texture.FullID), "the answer to the request for a scene texture");

                Assert.That(images.Of(texture.FullID).NotInDatabase, Is.True, "refused with ImageNotInDatabase");
                Assert.That(images.Of(texture.FullID).Parts, Is.Empty, "no image data was sent");

                UUID other = World.AddTexture("another scene texture").FullID;
                Request(viewer, other, ImageType.Baked);
                await Answered(images.Of(other), "the answer to the request for a scene texture asked for as a bake");
                Assert.That(images.Of(other).NotInDatabase, Is.True);

                string cap = (await viewer.Capability("ViewerAsset")).ToString().TrimEnd('/');
                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                using (HttpResponseMessage response = await http.GetAsync(cap + "/?texture_id=" + texture.FullID))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                    Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(texture.Data), "the same texture, through the capability");
                }
            }
        }

        /// <summary>A cancel (discard -1, priority 0) for a texture that is not queued is dropped silently, as before: the refusal is for a request, not for a viewer that changed its mind.</summary>
        [Test]
        public async Task ACancelOfATextureThatIsNotQueuedGetsNoAnswerWhileARequestForItsNeighbourDoes()
        {
            UUID cancelled = World.AddTexture("a texture the viewer stopped wanting").FullID;
            UUID refused = World.AddTexture("a texture the viewer wants").FullID;
            ViewerAccount account = await World.CreateAccount();
            UdpImages images = new UdpImages();

            await using (ViewerSession viewer = await LogIn(account, images))
            {
                Request(viewer, cancelled, ImageType.Normal, discard: -1, priority: 0f);
                Request(viewer, refused, ImageType.Normal);
                await Answered(images.Of(refused), "the answer to the request that was not a cancel");

                Assert.That(images.Of(refused).NotInDatabase, Is.True);
                Assert.That(images.Of(cancelled).NotInDatabase, Is.False, "a cancel is dropped without an answer");
            }
        }

        /// <summary>
        /// The bake cache names a bake (<c>AgentCachedTextureResponse</c>) and the viewer asks for it over UDP at once, before the <c>AgentSetAppearance</c> that holds it: the case the brief's two rules do
        /// not cover, because the ID may be an older bake of the viewer's own, or another agent's (the cache is by hash for the whole grid), that is in no appearance now.
        /// </summary>
        [Test]
        public async Task ABakeTheCacheNamedIsServedOverUdpBeforeTheViewerHasSetItsAppearance()
        {
            AssetBase bake = World.AddTexture("a bake the cache holds");
            UUID hash = UUID.Random();
            ViewerAccount wearerAccount = await World.CreateAccount();
            ViewerAccount askerAccount = await World.CreateAccount();
            UdpImages askerImages = new UdpImages();
            System.Collections.Concurrent.ConcurrentQueue<AgentCachedTextureResponsePacket> answers = new System.Collections.Concurrent.ConcurrentQueue<AgentCachedTextureResponsePacket>();

            await using (ViewerSession wearer = await LogIn(wearerAccount, new UdpImages()))
            {
                SetAppearance(wearer, bake.FullID, 8, hash);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM cachedbakedtextures WHERE texture = '" + bake.FullID + "'", wearerAccount) == "1", "the bake to be cached");
            }

            // The wearer is gone: no presence in the region holds the bake now, so only the cache's answer can make it servable.
            await using (ViewerSession asker = await LogIn(askerAccount, askerImages))
            {
                asker.Client.Network.RegisterCallback(PacketType.AgentCachedTextureResponse, (s, e) => answers.Enqueue((AgentCachedTextureResponsePacket)e.Packet));
                asker.Client.Network.SendPacket(new AgentCachedTexturePacket
                {
                    AgentData = new AgentCachedTexturePacket.AgentDataBlock { AgentID = asker.Client.Self.AgentID, SessionID = asker.Client.Self.SessionID, SerialNum = 1 },
                    WearableData = new[] { new AgentCachedTexturePacket.WearableDataBlock { TextureIndex = 8, ID = hash } },
                });
                await LoginTests.WaitFor(() => !answers.IsEmpty, "the cache's answer");
                Assert.That(answers.First().WearableData.Single().TextureID, Is.EqualTo(bake.FullID), "the premise: the cache named the bake");

                Request(asker, bake.FullID);
                await Answered(askerImages.Of(bake.FullID), "the cached bake to arrive over UDP");

                AssertServed(askerImages.Of(bake.FullID), bake.Data);
            }
        }
    }
}
