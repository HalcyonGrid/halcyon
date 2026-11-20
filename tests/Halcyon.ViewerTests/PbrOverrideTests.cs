using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A face's PBR override reaches the other viewers (handoff brief 17 stage e, ADR 0042 point 4, docs/pbr-materials.md "Telling the viewers"). The owner's viewer sets it through
    /// <c>ModifyMaterialParams</c> as <c>ObjectManager.SetMaterialOverrideAsync</c> does; every viewer that has the prim is sent a <c>GenericStreamingMessage</c> of method 0x4175 (the
    /// data is LLSD notation, read here from the packet as well as through LibreMetaverse's own <c>GLTFMaterialOverrideReceived</c>, which parses it as the viewer does), the object
    /// update does not carry it, and a viewer that arrives later is sent it after the object update.
    /// </summary>
    [TestFixture]
    public class PbrOverrideTests
    {
        private const ushort Method = 0x4175;

        [OneTimeSetUp]
        public void StoreTheBlankMaterial()
        {
            World.Assets.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "Blank Material", Type = (sbyte)AssetType.Material,
                Data = File.ReadAllBytes(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "assets", "MaterialsAssetSet", "blank-material.llsd")),
            }, AssetRequestInfo.InternalRequest());
        }

        /// <summary>A viewer that records, in the order they arrived, every object update (the cube's local id) and every <c>GenericStreamingMessage</c> (its method and text).</summary>
        private sealed class Watcher : IAsyncDisposable
        {
            public ViewerSession Viewer { get; private set; }
            private readonly List<(int Order, string Kind, uint Local, string Text)> m_events = new List<(int, string, uint, string)>();
            private readonly Dictionary<UUID, uint> m_local = new Dictionary<UUID, uint>();
            private int m_order;

            // What LibreMetaverse made of the override messages: the colour it parsed for a face, by local id.
            private readonly List<(uint Local, int Face, AssetMaterial Material)> m_parsed = new List<(uint, int, AssetMaterial)>();

            public static async Task<Watcher> Enter(ViewerAccount account)
            {
                Watcher watcher = new Watcher();
                watcher.Viewer = await ViewerSession.LogIn(World, account, prepare: client =>
                {
                    client.Network.RegisterCallback(PacketType.ObjectUpdate, (s, e) =>
                    {
                        foreach (ObjectUpdatePacket.ObjectDataBlock block in ((ObjectUpdatePacket)e.Packet).ObjectData)
                        {
                            lock (watcher.m_events)
                            {
                                watcher.m_local[block.FullID] = block.ID;
                                watcher.m_events.Add((watcher.m_order++, "update", block.ID, ""));
                            }
                        }
                    });
                    client.Network.RegisterCallback(PacketType.GenericStreamingMessage, (s, e) =>
                    {
                        GenericStreamingMessagePacket pack = (GenericStreamingMessagePacket)e.Packet;
                        string text = Encoding.ASCII.GetString(pack.DataBlock.Data);
                        uint local = 0;
                        System.Text.RegularExpressions.Match id = System.Text.RegularExpressions.Regex.Match(text, @"'id':i(-?\d+)");
                        if (id.Success)
                            local = unchecked((uint)int.Parse(id.Groups[1].Value));
                        lock (watcher.m_events)
                            watcher.m_events.Add((watcher.m_order++, "m" + pack.MethodData.Method.ToString("x"), local, text));
                    });
                    client.Objects.GLTFMaterialOverrideReceived += (s, e) =>
                    {
                        lock (watcher.m_events)
                        {
                            foreach (KeyValuePair<int, AssetMaterial> face in e.Override.FaceOverrides)
                                watcher.m_parsed.Add((e.Override.LocalID, face.Key, face.Value));
                        }
                    };
                });
                // Arriving takes a moment: objects are sent to a viewer that has finished.
                await Task.Delay(3000);
                return watcher;
            }

            public bool HasSeen(UUID prim) { lock (m_events) return m_local.ContainsKey(prim); }

            public uint LocalOf(UUID prim) { lock (m_events) return m_local[prim]; }

            /// <summary>The override messages (method 0x4175) the viewer was sent for the cube, in order.</summary>
            public List<string> Messages(UUID prim)
            {
                lock (m_events)
                {
                    uint local = m_local[prim];
                    return m_events.Where(e => e.Kind == "m4175" && e.Local == local).Select(e => e.Text).ToList();
                }
            }

            /// <summary>Messages of every other method the viewer was sent: none is expected.</summary>
            public int OtherMethods() { lock (m_events) return m_events.Count(e => e.Kind.StartsWith("m") && e.Kind != "m4175"); }

            /// <summary>True when the first override message for the cube came after the first object update for it (the viewer keeps one that comes first, so this is the region's choice, and it is the better one).</summary>
            public bool MessageCameAfterTheUpdate(UUID prim)
            {
                lock (m_events)
                {
                    uint local = m_local[prim];
                    int update = m_events.First(e => e.Kind == "update" && e.Local == local).Order;
                    int message = m_events.First(e => e.Kind == "m4175" && e.Local == local).Order;
                    return message > update;
                }
            }

            public AssetMaterial ParsedFace(UUID prim, int face)
            {
                lock (m_events)
                {
                    uint local = m_local[prim];
                    return m_parsed.LastOrDefault(p => p.Local == local && p.Face == face).Material;
                }
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private static async Task<(UUID Item, UUID Asset)> MakeMaterial(ViewerSession viewer, ViewerAccount account, float metallic)
        {
            AssetMaterial material = new AssetMaterial { MetallicFactor = metallic, RoughnessFactor = 0.75f };
            material.TextureIds[0] = World.AddTexture("pbr override").FullID;
            var result = await viewer.Client.Inventory.CreateMaterialAsync(material, Unique("a material"), "test", Permissions.FullPermissions, FolderOfType(account, FolderType.Texture));
            Assert.That(result.Success, Is.True, result.Status + " " + result.Error);
            return (result.ItemID, result.AssetID);
        }

        private static async Task<Primitive> CubeWithMaterial(ViewerSession owner, ViewerAccount account)
        {
            (_, UUID asset) = await MakeMaterial(owner, account, 0.25f);
            Primitive cube = await RezBox(owner, account);
            Assert.That(await owner.Client.Objects.ApplyMaterialAsync(owner.Client.Network.CurrentSim, cube.ID, 0, asset, null), Is.True, World.Logs());
            return cube;
        }

        private static async Task<bool> Override(ViewerSession owner, UUID prim, AssetMaterial value)
        {
            return await owner.Client.Objects.SetMaterialOverrideAsync(owner.Client.Network.CurrentSim, prim, 0, value);
        }

        private static AssetMaterial Orange()
        {
            return new AssetMaterial { BaseColorFactor = new Color4(0.5f, 0.25f, 0.125f, 1f) };
        }

        private const string OrangeText = "'bc':[r0.5,r0.25,r0.125,r1]";

        [Test]
        public async Task AnOverrideTheOwnerSetsReachesAViewerInViewAndOneThatArrivesLaterAfterTheObjectUpdateAndTheOwnerWhoLogsBackIn()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            ViewerAccount carol = await World.CreateAccount();
            UUID cubeId;
            await using (Watcher b = await Watcher.Enter(bob))
            {
                await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
                {
                    Primitive cube = await CubeWithMaterial(owner, alice);
                    cubeId = cube.ID;
                    await LoginTests.WaitFor(() => b.HasSeen(cubeId), "B to be sent the cube");
                    Assert.That(b.Messages(cubeId), Is.Empty, "a cube with a material and no override has nothing to say");

                    Assert.That(await Override(owner, cubeId, Orange()), Is.True, World.Logs());

                    await LoginTests.WaitFor(() => b.Messages(cubeId).Count > 0, "B to be sent the override as a GenericStreamingMessage (method 0x4175)");
                    string text = b.Messages(cubeId).Last();
                    Assert.That(text, Does.StartWith("{'id':i" + b.LocalOf(cubeId) + ",'te':[i0],'od':[{"), "the cube's local id and face 0");
                    Assert.That(text, Does.Contain(OrangeText));
                    await LoginTests.WaitFor(() => b.ParsedFace(cubeId, 0) != null, "LibreMetaverse to have parsed it");
                    Assert.That(b.ParsedFace(cubeId, 0).BaseColorFactor, Is.EqualTo(new Color4(0.5f, 0.25f, 0.125f, 1f)), "as the viewer reads it: face 0 has the colour");
                    Assert.That(b.OtherMethods(), Is.EqualTo(0));

                    // C logs in afterwards, sees the cube for the first time, and is told the override after the object update.
                    await using (Watcher c = await Watcher.Enter(carol))
                    {
                        await LoginTests.WaitFor(() => c.HasSeen(cubeId), "C to be sent the cube");
                        await LoginTests.WaitFor(() => c.Messages(cubeId).Count > 0, "C to be sent the override too");
                        Assert.That(c.Messages(cubeId).Last(), Does.Contain(OrangeText));
                        Assert.That(c.MessageCameAfterTheUpdate(cubeId), Is.True, "after the object update");
                    }
                }

                // A logs out and in, and is sent the cube again with its override.
                await using (Watcher again = await Watcher.Enter(alice))
                {
                    await LoginTests.WaitFor(() => again.HasSeen(cubeId), "the owner, back, to be sent the cube");
                    await LoginTests.WaitFor(() => again.Messages(cubeId).Count > 0, "the owner, back, to be sent the override");
                    Assert.That(again.Messages(cubeId).Last(), Does.Contain(OrangeText));
                    Assert.That(again.MessageCameAfterTheUpdate(cubeId), Is.True);
                }
            }
        }

        [Test]
        public async Task ClearingTheOverrideSendsTheViewerAnEmptyTeAndAViewerThatArrivesAfterwardsIsSentNothing()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            ViewerAccount carol = await World.CreateAccount();
            await using (Watcher b = await Watcher.Enter(bob))
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            {
                Primitive cube = await CubeWithMaterial(owner, alice);
                await LoginTests.WaitFor(() => b.HasSeen(cube.ID), "B to be sent the cube");
                Assert.That(await Override(owner, cube.ID, Orange()), Is.True);
                await LoginTests.WaitFor(() => b.Messages(cube.ID).Count == 1, "B to be sent the override");

                Assert.That(await owner.Client.Objects.ClearMaterialOverrideAsync(owner.Client.Network.CurrentSim, cube.ID, 0), Is.True, World.Logs());

                await LoginTests.WaitFor(() => b.Messages(cube.ID).Count == 2, "B to be sent the empty set");
                Assert.That(b.Messages(cube.ID).Last(), Is.EqualTo("{'id':i" + b.LocalOf(cube.ID) + ",'te':[],'od':[]}"));
                await LoginTests.WaitFor(() => b.ParsedFace(cube.ID, 0) == null, "LibreMetaverse to have dropped the face's override");

                await using (Watcher c = await Watcher.Enter(carol))
                {
                    await LoginTests.WaitFor(() => c.HasSeen(cube.ID), "C to be sent the cube");
                    await Task.Delay(1500);
                    Assert.That(c.Messages(cube.ID), Is.Empty, "a cube with no override is sent nothing");
                }
            }
        }

        [Test]
        public async Task AThousandChangesByTheOwnersViewerCostAnotherViewerABoundedNumberOfMessagesAndTheLastStateIsTheOneItEndsWith()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            await using (Watcher b = await Watcher.Enter(bob))
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            {
                Primitive cube = await CubeWithMaterial(owner, alice);
                await LoginTests.WaitFor(() => b.HasSeen(cube.ID), "B to be sent the cube");

                // One change a request, each a different value: the viewer's own pace, inside the region's limit of 2000 entries a minute.
                Stopwatch clock = Stopwatch.StartNew();
                for (int i = 0; i < 1000; i++)
                {
                    float metallic = i == 999 ? 0.5f : 0.1f + (i % 80) / 100f;
                    Assert.That(await Override(owner, cube.ID, new AssetMaterial { MetallicFactor = metallic }), Is.True, "change " + i + World.Logs());
                }
                clock.Stop();

                await LoginTests.WaitFor(() => b.Messages(cube.ID).LastOrDefault()?.Contains("'mf':r0.5") == true, "B to end with the last state");
                await Task.Delay(1500);
                int messages = b.Messages(cube.ID).Count;
                int intervals = (int)(clock.Elapsed.TotalMilliseconds / 250) + 2;
                TestContext.Out.WriteLine("1000 changes in " + clock.Elapsed.TotalSeconds.ToString("F1") + " s: " + messages + " messages (at most " + intervals + " allowed by the interval)");
                Assert.That(messages, Is.LessThanOrEqualTo(intervals), "at most one message for the cube each interval of 250 ms");
                Assert.That(messages, Is.LessThan(1000), "not one for each change");
                Assert.That(b.Messages(cube.ID).Last(), Does.Contain("'mf':r0.5"));
            }
        }
    }
}
