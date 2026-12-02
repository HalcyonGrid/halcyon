using System;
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
    /// Bakes on Mesh (handoff brief 15, session 1; docs/bakes-on-mesh.md). A viewer that finds <c>BakesOnMeshEnabled</c> in the region's SimulatorFeatures bakes eleven slots
    /// (the entries 8 to 11, 19 and 20, and 40 to 44 for left arm, left leg and aux 1 to 3) and sends them as it always sent its bakes: the texture entry of an
    /// <c>AgentSetAppearance</c> with a cache id for each slot, and <c>AgentCachedTexture</c> asks first. The harness's client sends those packets itself, as the viewer's
    /// source writes them (<c>LLAgent::sendAgentSetAppearance</c>, <c>LLAgentWearables::queryWearableCache</c>); what a viewer draws from them is the owner's check.
    /// </summary>
    [TestFixture]
    public class BakesOnMeshTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        /// <summary>The slots a Bakes on Mesh viewer bakes, as the viewer numbers its texture entries.</summary>
        private static readonly byte[] Slots = { 8, 9, 10, 11, 19, 20, 40, 41, 42, 43, 44 };

        private sealed class Seen
        {
            public readonly List<(UUID Sender, Primitive.TextureEntry Texture, int CofVersion)> Appearances = new List<(UUID, Primitive.TextureEntry, int)>();
            public readonly List<AgentCachedTextureResponsePacket> CacheAnswers = new List<AgentCachedTextureResponsePacket>();

            public int CountFor(UUID agent) { lock (Appearances) return Appearances.Count(a => a.Sender == agent); }

            public (UUID Sender, Primitive.TextureEntry Texture, int CofVersion) Latest(UUID agent)
            {
                lock (Appearances)
                    return Appearances.Last(a => a.Sender == agent);
            }
        }

        private static async Task<ViewerSession> LogIn(ViewerAccount account, Seen seen)
        {
            ViewerSession viewer = await ViewerSession.LogIn(World, account, prepare: client =>
            {
                client.Network.RegisterCallback(PacketType.AvatarAppearance, (s, e) =>
                {
                    AvatarAppearancePacket p = (AvatarAppearancePacket)e.Packet;
                    byte[] te = p.ObjectData.TextureEntry;
                    lock (seen.Appearances)
                        seen.Appearances.Add((p.Sender.ID, new Primitive.TextureEntry(te, 0, te.Length), p.AppearanceData?.FirstOrDefault()?.CofVersion ?? 0));
                });
                client.Network.RegisterCallback(PacketType.AgentCachedTextureResponse, (s, e) =>
                {
                    lock (seen.CacheAnswers)
                        seen.CacheAnswers.Add((AgentCachedTextureResponsePacket)e.Packet);
                });
            });
            // The client library's appearance manager sends an appearance of its own a few seconds after a login (to sync the COF version); this test is the viewer, so it stops it.
            viewer.Client.Appearance.Dispose();
            return viewer;
        }

        /// <summary>An account whose appearance row exists: a new account is dressed in the default outfit by the console that made it.</summary>
        private static async Task<ViewerAccount> DressedAccount()
        {
            ViewerAccount account = await World.CreateAccount();
            await LoginTests.WaitFor(() => Rows("SELECT COUNT(*) FROM avatarappearance WHERE owner = @a", account) == "1", "the new account's appearance to be stored");
            return account;
        }

        private static string Rows(string sql, ViewerAccount account)
        {
            return GodRezObjectTests.Scalar(sql, account);
        }

        private static Primitive.TextureEntry StoredTexture(ViewerAccount account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT texture FROM avatarappearance WHERE owner = @a", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    byte[] bytes = (byte[])command.ExecuteScalar();
                    return new Primitive.TextureEntry(bytes, 0, bytes.Length);
                }
            }
        }

        private static void StoreTexture(ViewerAccount account, Primitive.TextureEntry texture)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("UPDATE avatarappearance SET texture = @t WHERE owner = @a", connection))
                {
                    command.Parameters.AddWithValue("@t", texture.GetBytes());
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    Assert.That(command.ExecuteNonQuery(), Is.EqualTo(1));
                }
            }
        }

        /// <summary>A texture entry as a viewer packs it: the default avatar texture everywhere and a texture id in each baked slot given.</summary>
        private static Primitive.TextureEntry Baked(IDictionary<byte, UUID> bakes)
        {
            Primitive.TextureEntry texture = new Primitive.TextureEntry(AppearanceManager.DEFAULT_AVATAR_TEXTURE);
            foreach (KeyValuePair<byte, UUID> bake in bakes)
                texture.CreateFace(bake.Key).TextureID = bake.Value;
            return texture;
        }

        private static Dictionary<byte, UUID> AllElevenBakes()
        {
            return Slots.ToDictionary(slot => slot, slot => UUID.Random());
        }

        /// <summary><c>AgentSetAppearance</c>: the entry bytes, the cache ids of the slots given and a visual parameter list of the length a viewer sends.</summary>
        private static void SetAppearance(ViewerSession viewer, byte[] textureEntry, uint serial, IDictionary<byte, UUID> cacheIds)
        {
            viewer.Client.Network.SendPacket(new AgentSetAppearancePacket
            {
                AgentData = new AgentSetAppearancePacket.AgentDataBlock
                {
                    AgentID = viewer.Client.Self.AgentID,
                    SessionID = viewer.Client.Self.SessionID,
                    SerialNum = serial,
                    Size = new Vector3(0.45f, 0.6f, 1.8f),
                },
                WearableData = cacheIds.Select(c => new AgentSetAppearancePacket.WearableDataBlock { TextureIndex = c.Key, CacheID = c.Value }).ToArray(),
                ObjectData = new AgentSetAppearancePacket.ObjectDataBlock { TextureEntry = textureEntry },
                VisualParam = Enumerable.Range(0, AvatarAppearance.VISUALPARAM_COUNT).Select(_ => new AgentSetAppearancePacket.VisualParamBlock { ParamValue = 100 }).ToArray(),
            });
        }

        private static void AskCache(ViewerSession viewer, int serial, IDictionary<byte, UUID> hashes)
        {
            viewer.Client.Network.SendPacket(new AgentCachedTexturePacket
            {
                AgentData = new AgentCachedTexturePacket.AgentDataBlock
                {
                    AgentID = viewer.Client.Self.AgentID,
                    SessionID = viewer.Client.Self.SessionID,
                    SerialNum = serial,
                },
                WearableData = hashes.Select(h => new AgentCachedTexturePacket.WearableDataBlock { TextureIndex = h.Key, ID = h.Value }).ToArray(),
            });
        }

        private static void AssertAllBaked(Primitive.TextureEntry texture, IDictionary<byte, UUID> bakes, string where)
        {
            foreach (KeyValuePair<byte, UUID> bake in bakes)
                Assert.That(texture.FaceTextures[bake.Key]?.TextureID, Is.EqualTo(bake.Value), where + ": slot " + bake.Key);
        }

        [Test]
        public async Task AClientSetsAllElevenBakesASecondClientReceivesThemAndARelogRestoresThem()
        {
            ViewerAccount wearer = await DressedAccount();
            ViewerAccount watcher = await World.CreateAccount();
            Dictionary<byte, UUID> bakes = AllElevenBakes();
            Seen watched = new Seen();

            await using (ViewerSession second = await LogIn(watcher, watched))
            {
                await using (ViewerSession first = await LogIn(wearer, new Seen()))
                {
                    Assert.That(bakes.Count, Is.EqualTo(11));
                    SetAppearance(first, Baked(bakes).GetBytes(), 2, bakes.ToDictionary(b => b.Key, b => UUID.Random()));

                    // The region keeps it (after its three seconds of settling) and tells everyone else in the region. The wait is for the bakes AND the serial: ScenePresence.SetAppearance puts the
                    // texture entry into the appearance before it sets the serial, and the region sends the appearance to a viewer that has just come into view at any time, so an update that
                    // carries the new bakes and the old serial can arrive first (seen once in a whole viewer run, a second after the send, well before the settled update); the next one is complete.
                    await LoginTests.WaitFor(() => watched.CountFor(wearer.Id) > 0 && watched.Latest(wearer.Id).Texture.FaceTextures[44]?.TextureID == bakes[44] && watched.Latest(wearer.Id).CofVersion == 2, "the second client to receive the eleven bakes and the serial");
                    AssertAllBaked(watched.Latest(wearer.Id).Texture, bakes, "as the second client received it");
                    Assert.That(watched.Latest(wearer.Id).CofVersion, Is.EqualTo(2), "the serial the first client sent is the COF version the others are told");
                    await LoginTests.WaitFor(() => Rows("SELECT Serial FROM avatarappearance WHERE owner = @a", wearer) == "2", "the appearance to be stored");
                    AssertAllBaked(StoredTexture(wearer), bakes, "as stored");
                }

                // A relog: the stored appearance is what the region hands to the others, with no client to send it again.
                int before = watched.CountFor(wearer.Id);
                await using (ViewerSession again = await LogIn(wearer, new Seen()))
                {
                    await LoginTests.WaitFor(() => watched.CountFor(wearer.Id) > before, "the second client to receive the restored appearance");
                    AssertAllBaked(watched.Latest(wearer.Id).Texture, bakes, "after the relog");
                }
            }
        }

        [Test]
        public async Task AnAppearanceStoredBeforeBakesOnMeshWithSixBakesStillLoadsAndTheNewSlotsAreEmpty()
        {
            ViewerAccount wearer = await DressedAccount();
            ViewerAccount watcher = await World.CreateAccount();
            Dictionary<byte, UUID> six = AllElevenBakes().Where(b => b.Key < 40).ToDictionary(b => b.Key, b => b.Value);

            // What a row looked like before: the six bakes in a texture entry (the column holds whatever the entry has).
            StoreTexture(wearer, Baked(six));
            Seen watched = new Seen();

            await using (ViewerSession second = await LogIn(watcher, watched))
            await using (ViewerSession first = await LogIn(wearer, new Seen()))
            {
                await LoginTests.WaitFor(() => watched.CountFor(wearer.Id) > 0, "the second client to receive the appearance");
                Primitive.TextureEntry received = watched.Latest(wearer.Id).Texture;

                AssertAllBaked(received, six, "the six old bakes");
                foreach (byte extra in new byte[] { 40, 41, 42, 43, 44 })
                    Assert.That(received.FaceTextures[extra]?.TextureID ?? AppearanceManager.DEFAULT_AVATAR_TEXTURE, Is.EqualTo(AppearanceManager.DEFAULT_AVATAR_TEXTURE), "slot " + extra + " is empty");
                Assert.That(Rows("SELECT COUNT(*) FROM avatarappearance WHERE owner = @a", wearer), Is.EqualTo("1"), "the row was read, not replaced");
            }
        }

        [Test]
        public async Task TheCachedTextureExchangeAnswersEveryBakeAskedAboutAndRemembersTheElevenBakesOfAWornOutfit()
        {
            ViewerAccount wearer = await DressedAccount();
            ViewerAccount other = await World.CreateAccount();
            Dictionary<byte, UUID> bakes = AllElevenBakes();
            Dictionary<byte, UUID> hashes = bakes.ToDictionary(b => b.Key, b => UUID.Random());
            Seen wearerSeen = new Seen();
            Seen otherSeen = new Seen();

            await using (ViewerSession first = await LogIn(wearer, wearerSeen))
            await using (ViewerSession second = await LogIn(other, otherSeen))
            {
                // Nothing is cached for an outfit the grid has not seen: one answer, a block for each slot asked, all the null id.
                AskCache(first, 1, hashes);
                await LoginTests.WaitFor(() => { lock (wearerSeen.CacheAnswers) return wearerSeen.CacheAnswers.Count == 1; }, "the first cache answer");
                AgentCachedTextureResponsePacket empty = wearerSeen.CacheAnswers[0];
                Assert.That(empty.WearableData.Select(w => (int)w.TextureIndex), Is.EquivalentTo(Slots.Select(s => (int)s)));
                Assert.That(empty.WearableData.Select(w => w.TextureID), Is.All.EqualTo(UUID.Zero));

                // The viewer sets the bakes with their cache ids; a cache id given for a slot that is not baked (the head tattoo, entry 26) is not remembered.
                UUID notABake = UUID.Random();
                Dictionary<byte, UUID> withJunk = new Dictionary<byte, UUID>(hashes) { [26] = notABake };
                SetAppearance(first, Baked(bakes).GetBytes(), 2, withJunk);
                await LoginTests.WaitFor(() => Rows("SELECT COUNT(*) FROM cachedbakedtextures WHERE texture IN ('" + string.Join("','", bakes.Values) + "')", wearer) == "11", "the eleven baked textures to be cached");
                Assert.That(Rows("SELECT COUNT(*) FROM cachedbakedtextures WHERE cache = '" + notABake + "'", wearer), Is.EqualTo("0"), "a slot that is not baked is not cached");

                // Anyone wearing the same outfit asks for the same hashes and is told the textures, slot for slot; a non-baked slot asked about gets the null id and an answer.
                Dictionary<byte, UUID> asked = new Dictionary<byte, UUID>(hashes) { [26] = notABake };
                AskCache(second, 1, asked);
                await LoginTests.WaitFor(() => { lock (otherSeen.CacheAnswers) return otherSeen.CacheAnswers.Count == 1; }, "the cache answer of the second client");
                AgentCachedTextureResponsePacket answer = otherSeen.CacheAnswers[0];
                Assert.That(answer.WearableData, Has.Length.EqualTo(12));
                foreach (KeyValuePair<byte, UUID> bake in bakes)
                    Assert.That(answer.WearableData.Single(w => w.TextureIndex == bake.Key).TextureID, Is.EqualTo(bake.Value), "slot " + bake.Key);
                Assert.That(answer.WearableData.Single(w => w.TextureIndex == 26).TextureID, Is.EqualTo(UUID.Zero));
            }
        }

        [Test]
        public async Task ASlotThatHoldsNothingIsNotCachedWhateverCacheIdItCameWith()
        {
            ViewerAccount wearer = await DressedAccount();
            Dictionary<byte, UUID> bakes = AllElevenBakes();
            UUID emptyHash = UUID.Random();

            await using (ViewerSession first = await LogIn(wearer, new Seen()))
            {
                // Aux 3 is left at the default avatar texture, as a viewer leaves a slot it did not bake, and still sent with a cache id.
                Dictionary<byte, UUID> baked = bakes.Where(b => b.Key != 44).ToDictionary(b => b.Key, b => b.Value);
                Dictionary<byte, UUID> ids = baked.ToDictionary(b => b.Key, b => UUID.Random());
                ids[44] = emptyHash;
                SetAppearance(first, Baked(baked).GetBytes(), 2, ids);

                await LoginTests.WaitFor(() => Rows("SELECT COUNT(*) FROM cachedbakedtextures WHERE texture IN ('" + string.Join("','", baked.Values) + "')", wearer) == "10", "the ten baked textures to be cached");
                Assert.That(Rows("SELECT COUNT(*) FROM cachedbakedtextures WHERE cache = '" + emptyHash + "'", wearer), Is.EqualTo("0"), "an empty slot is not cached");
            }
        }

        [Test]
        public async Task AnEmptyTextureEntryLeavesTheBakesAsTheyWereAsTheViewerSaysItDoes()
        {
            ViewerAccount wearer = await DressedAccount();
            Dictionary<byte, UUID> bakes = AllElevenBakes();

            await using (ViewerSession first = await LogIn(wearer, new Seen()))
            {
                SetAppearance(first, Baked(bakes).GetBytes(), 2, new Dictionary<byte, UUID>());
                await LoginTests.WaitFor(() => Rows("SELECT Serial FROM avatarappearance WHERE owner = @a", wearer) == "2", "the bakes to be stored");

                // A viewer still baking sends the entry empty ("the baked texture IDs on the server will be untouched").
                SetAppearance(first, new byte[0], 3, new Dictionary<byte, UUID>());
                await LoginTests.WaitFor(() => Rows("SELECT Serial FROM avatarappearance WHERE owner = @a", wearer) == "3", "the second appearance to be stored");
                AssertAllBaked(StoredTexture(wearer), bakes, "after an empty texture entry");
            }
        }

        [Test]
        public async Task ABakeOfAnyOfTheElevenSlotsIsUploadedThroughUploadBakedTextureAndUsedInTheAppearance()
        {
            ViewerAccount wearer = await DressedAccount();
            ViewerAccount watcher = await World.CreateAccount();
            Seen watched = new Seen();

            await using (ViewerSession second = await LogIn(watcher, watched))
            await using (ViewerSession first = await LogIn(wearer, new Seen()))
            {
                // The viewer composes the arm, encodes it as JPEG 2000 and posts it: the capability does not ask which slot.
                SkiaSharp.SKBitmap bitmap = new SkiaSharp.SKBitmap(64, 64);
                using (SkiaSharp.SKCanvas canvas = new SkiaSharp.SKCanvas(bitmap))
                    canvas.Clear(new SkiaSharp.SKColor(30, 200, 30));
                byte[] j2k = J2K.Encode(bitmap, true);

                LlsdResponse ticket = await first.PostCapability("UploadBakedTexture", new OSDMap());
                Assert.That(ticket.Status, Is.EqualTo(HttpStatusCode.OK), ticket.Raw);
                using (HttpClient http = new HttpClient())
                using (HttpResponseMessage response = await http.PostAsync(new Uri(((OSDMap)ticket.Body)["uploader"].AsString()), new ByteArrayContent(j2k)))
                {
                    OSDMap done = (OSDMap)OSDParser.Deserialize(await response.Content.ReadAsByteArrayAsync());
                    Assert.That(done["state"].AsString(), Is.EqualTo("complete"));
                    UUID leftArm = done["new_asset"].AsUUID();
                    Assert.That(leftArm, Is.Not.EqualTo(UUID.Zero));

                    Dictionary<byte, UUID> bakes = new Dictionary<byte, UUID> { [40] = leftArm };
                    SetAppearance(first, Baked(bakes).GetBytes(), 2, bakes.ToDictionary(b => b.Key, b => UUID.Random()));
                    await LoginTests.WaitFor(() => watched.CountFor(wearer.Id) > 0 && watched.Latest(wearer.Id).Texture.FaceTextures[40]?.TextureID == leftArm, "the second client to see the uploaded left arm bake");
                }
            }
        }
    }
}
