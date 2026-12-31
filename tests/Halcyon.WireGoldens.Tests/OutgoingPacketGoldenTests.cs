using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// What the region sends a viewer, byte for byte (D1 part 4): the packets <see cref="LLClientView"/> builds from the library's packet classes, as they leave <c>LLUDPServer.SendPacket</c>
    /// (the library's <c>ToBytes</c> and the zero-coding, before the sequence number and acknowledgements are written into them: <see cref="PacketTap"/>). A viewer parses these with the
    /// message template, so a changed byte is a changed protocol. Golden/libremetaverse/packets/.
    /// </summary>
    [TestFixture]
    public class OutgoingPacketGoldenTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private Scene m_scene;
        private PacketTap m_tap;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Golden.UseTheProcessCulture();
            m_scene = SceneHelper.CreateScene(19301, 1000, 1000);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
            m_tap?.Dispose();
            m_tap = new PacketTap(m_scene, Ids.Id(1), Ids.Id(2));
            LLClientView view = m_tap.View;
            Type viewType = typeof(LLClientView);

            // What the view's field initialisers made, which a view built without a constructor lacks.
            PacketTap.Set(view, "m_primUpdatesLock", new object());
            PacketTap.Set(view, "m_primFullUpdates", Activator.CreateInstance(
                viewType.GetField("m_primFullUpdates", Instance).FieldType,
                Activator.CreateInstance(viewType.GetNestedType("PrimUpdateComparer", BindingFlags.NonPublic), true)));
            PacketTap.Set(view, "m_primTerseUpdates", Activator.CreateInstance(viewType.GetField("m_primTerseUpdates", Instance).FieldType));
            PacketTap.Set(view, "_pastKills", Activator.CreateInstance(viewType.GetField("_pastKills", Instance).FieldType));
            PacketTap.Set(view, "m_pendingOverrides", Activator.CreateInstance(viewType.GetField("m_pendingOverrides", Instance).FieldType));
            PacketTap.Set(view, "m_pendingOverrideIds", Activator.CreateInstance(viewType.GetField("m_pendingOverrideIds", Instance).FieldType));
            PacketTap.Set(view, "m_avatarTerseUpdates", Activator.CreateInstance(
                viewType.GetField("m_avatarTerseUpdates", Instance).FieldType,
                Activator.CreateInstance(viewType.GetNestedType("AvatarUpdateComparer", BindingFlags.NonPublic), true)));
            PacketTap.Set(view, "m_avatarTerseUpdatesPerPacket", 5);
        }

        private static void Check(string name, string actual)
        {
            Assert.That(actual, Is.Not.Empty, "nothing was sent");
            Golden.CheckText("libremetaverse/packets/" + name + ".txt", actual);
        }

        [Test]
        public void ChatFromSimulator()
        {
            Check("chat", m_tap.Capture(() =>
            {
                m_tap.View.SendChatMessage("Hello, wörld ☃ \U0001F600", 1, new Vector3(128.5f, 64.25f, 22f), "Test Resident", Ids.Id(3), Ids.Id(4), 1, 1);
                m_tap.View.SendChatMessage(string.Empty, 0, Vector3.Zero, string.Empty, UUID.Zero, UUID.Zero, 0, 0);
                m_tap.View.SendChatMessage(new string('x', 1100), 2, new Vector3(1, 2, 3), "Object", Ids.Id(5), Ids.Id(4), 2, 1);
            }));
        }

        [Test]
        public void ImprovedInstantMessage()
        {
            Check("instant-message", m_tap.Capture(() =>
            {
                GridInstantMessage im = new GridInstantMessage();
                im.fromAgentID = Ids.Guid(3);
                im.fromAgentName = "Test Resident";
                im.toAgentID = Ids.Guid(1);
                im.dialog = 0;
                im.fromGroup = false;
                im.message = "An instant message é中文";
                im.imSessionID = Guid.Empty;
                im.offline = 0;
                im.Position = new Vector3(10, 20, 30);
                im.binaryBucket = new byte[] { 1, 2, 3, 0, 4 };
                im.ParentEstateID = 1;
                im.RegionID = Ids.Guid(6);
                im.timestamp = 1700000000;
                m_tap.View.SendInstantMessage(im);

                im.imSessionID = Ids.Guid(7);
                im.fromGroup = true;
                im.dialog = 17;
                im.binaryBucket = new byte[0];
                m_tap.View.SendInstantMessage(im);
            }));
        }

        [Test]
        public void GenericMessageAndStreamingMessage()
        {
            Check("generic-message", m_tap.Capture(() =>
            {
                m_tap.View.SendGenericMessage("emptymail", new List<string> { "a", "bü", string.Empty });
                m_tap.View.SendGenericMessage("empty", new List<string>());
                m_tap.View.SendGenericStreamingMessage(0x4000, new byte[] { 0, 0, 1, 2, 3, 0, 0, 0, 255 });
            }));
        }

        [Test]
        public void TeleportMessages()
        {
            Check("teleport", m_tap.Capture(() =>
            {
                m_tap.View.SendTeleportLocationStart();
                m_tap.View.SendLocalTeleport(new Vector3(100, 110, 25), new Vector3(0, 1, 0), 4);
                m_tap.View.SendTeleportFailed("No access ☃");
            }));
        }

        [Test]
        public void CrossingMessages()
        {
            Check("crossing", m_tap.Capture(() =>
            {
                m_tap.View.InformClientOfNeighbour(Utils.UIntsToLong(256000, 256256), new IPEndPoint(IPAddress.Parse("192.0.2.17"), 9101));
                m_tap.View.MoveAgentIntoRegion(m_scene.RegionInfo, new Vector3(255.5f, 128f, 40f), new Vector3(1, 0, 0));
            },
            packet =>
            {
                // the time of the move, which no golden can hold
                if (packet is AgentMovementCompletePacket complete)
                {
                    complete.Data.Timestamp = 1700000000;
                    return true;
                }
                return false;
            }));
        }

        [Test]
        public void KillObjectsAndCoarseLocations()
        {
            Check("kill-and-coarse", m_tap.Capture(() =>
            {
                m_tap.View.SendNonPermanentKillObject(m_scene.RegionInfo.RegionHandle, 1001);
                m_tap.View.SendKillObjects(m_scene.RegionInfo.RegionHandle, new uint[] { 1002, 1003, 1004 });
                m_tap.View.SendCoarseLocationUpdate(new List<UUID> { Ids.Id(1), Ids.Id(8) }, new List<Vector3> { new Vector3(10, 20, 40), new Vector3(250, 3, 2000) });
            }));
        }

        [Test]
        public void MoneyBalance()
        {
            Check("money-balance", m_tap.Capture(() =>
            {
                m_tap.View.SendMoneyBalance(Ids.Id(9), true, "Paid L$50 to Test", 12345, null);
            }));
        }

        [Test]
        public void Animations()
        {
            Check("animations", m_tap.Capture(() =>
            {
                m_tap.View.SendAnimations(new UUID[] { Ids.Id(0x201), Ids.Id(0x202) }, new int[] { 1, 2 }, Ids.Id(3), new UUID[] { UUID.Zero, Ids.Id(0x203) });
                m_tap.View.SendObjectAnimation(Ids.Id(0x204), new UUID[] { Ids.Id(0x205) }, new int[] { 7 });
            }));
        }

        [Test]
        public void AppearancePacket()
        {
            AvatarAppearance appearance = new AvatarAppearance(Ids.Id(3));
            byte[] visualParams = new byte[AvatarAppearance.VISUALPARAM_COUNT];
            for (int i = 0; i < visualParams.Length; i++)
            {
                visualParams[i] = (byte)(i * 7 % 256);
            }
            appearance.VisualParams = visualParams;
            appearance.Texture = Ids.ManyFaces();
            appearance.Serial = 12;

            Check("avatar-appearance", m_tap.Capture(() =>
            {
                m_tap.View.SendAppearance(appearance, new Vector3(0, 0, 0.125f));
            }));
        }

        [Test]
        public void AvatarFullAndTerseUpdates()
        {
            Check("avatar-update", m_tap.Capture(() =>
            {
                m_tap.View.SendAvatarData(m_scene.RegionInfo.RegionHandle, "Test", "Resident", "Founder", Ids.Id(3), 4001, new Vector3(128, 129, 30),
                    Ids.ManyFaces().GetBytes(), 0, new Quaternion(0, 0, 0.7071068f, 0.7071068f), new Vector4(0, 0, 1, 0.5f), new Vector3(1, 2, 3), false);
                m_tap.View.SendAvatarData(m_scene.RegionInfo.RegionHandle, "Sit", "Ting", string.Empty, Ids.Id(8), 4002, new Vector3(5, 6, 7),
                    null, 1234, Quaternion.Identity, Vector4.Zero, Vector3.Zero, true);
            }));

            Check("avatar-terse", m_tap.Capture(() =>
            {
                m_tap.View.SendAvatarTerseUpdate(m_scene.RegionInfo.RegionHandle, 65535, 4001, new Vector3(128, 129, 30), new Vector3(1.5f, -2f, 0.25f),
                    new Vector3(0.5f, 0.25f, -0.125f), new Quaternion(0, 0, 0.7071068f, 0.7071068f), Ids.Id(3), new Vector4(0, 0, 1, 0.5f));
                m_tap.View.SendAvatarTerseUpdate(m_scene.RegionInfo.RegionHandle, 65535, 4002, new Vector3(0.1f, 255.9f, 3000f), Vector3.Zero, Vector3.Zero,
                    new Quaternion(0, 0, 0, 0), Ids.Id(8), Vector4.Zero);
                m_tap.View.FlushPrimUpdates();
            }));
        }

        private SceneObjectPart BuildPart(uint localId, PrimitiveBaseShape shape)
        {
            SceneObjectPart part = new SceneObjectPart(Ids.Id(4), shape, new Vector3(128, 128, 25), new Quaternion(0.1f, 0.2f, 0.3f, 0.927361850f), Vector3.Zero, false);
            part.UUID = Ids.Id((int)localId);
            part.LocalId = localId;
            part.RegionHandle = m_scene.RegionInfo.RegionHandle;
            part.Name = "golden";
            part.Material = 3;
            part.ClickAction = 2;
            part.Text = "Hover é";
            part.TextColor = System.Drawing.Color.FromArgb(200, 10, 20, 30);
            part.ParticleSystem = new Primitive.ParticleSystem
            {
                Pattern = Primitive.ParticleSystem.SourcePattern.Explode,
                PartStartColor = new Color4(1, 0.5f, 0.25f, 1),
                PartEndColor = new Color4(0, 0, 1, 0),
                PartStartScaleX = 0.5f,
                PartStartScaleY = 0.5f,
                PartEndScaleX = 1f,
                PartEndScaleY = 1f,
                BurstRate = 0.1f,
                BurstPartCount = 4,
                BurstRadius = 1.5f,
                MaxAge = 5f,
                PartMaxAge = 3f,
                Texture = Ids.Id(0x301),
                PartDataFlags = Primitive.ParticleSystem.ParticleDataFlags.InterpColor | Primitive.ParticleSystem.ParticleDataFlags.InterpScale
            }.GetBytes();
            part.TextureAnimation = new Primitive.TextureAnimation
            {
                Flags = Primitive.TextureAnimMode.ANIM_ON | Primitive.TextureAnimMode.LOOP,
                Face = 2,
                SizeX = 4,
                SizeY = 4,
                Start = 0,
                Length = 16,
                Rate = 4
            }.GetBytes();
            part.Sound = Ids.Id(0x302);
            part.SoundGain = 0.5f;
            part.SoundOptions = 1;
            part.SoundRadius = 12f;
            PrimitiveBaseShape.PrimMedia unused = null;
            GC.KeepAlive(unused);

            SceneObjectGroup group = new SceneObjectGroup(part);
            typeof(SceneObjectGroup).GetField("m_scene", Instance).SetValue(group, m_scene);
            return part;
        }

        private static PrimitiveBaseShape FullShape()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1.5f, 2.5f, 0.5f);
            shape.Textures = Ids.ManyFaces();
            shape.PathBegin = 100;
            shape.PathEnd = 200;
            shape.PathScaleX = 90;
            shape.PathScaleY = 110;
            shape.PathShearX = 3;
            shape.PathShearY = 252;
            shape.PathSkew = -5;
            shape.PathTaperX = 10;
            shape.PathTaperY = -10;
            shape.PathTwist = 30;
            shape.PathTwistBegin = -30;
            shape.PathRadiusOffset = 4;
            shape.PathRevolutions = 3;
            shape.ProfileBegin = 500;
            shape.ProfileEnd = 700;
            shape.ProfileHollow = 25000;
            shape.State = 9;
            shape.FlexiEntry = true;
            shape.FlexiSoftness = 2;
            shape.FlexiTension = 0.5f;
            shape.FlexiDrag = 0.25f;
            shape.FlexiGravity = 1f;
            shape.FlexiWind = 2f;
            shape.FlexiForceX = 0.5f;
            shape.FlexiForceY = 0.25f;
            shape.FlexiForceZ = 0.125f;
            shape.LightEntry = true;
            shape.LightColorR = 1f;
            shape.LightColorG = 0.5f;
            shape.LightColorB = 0.25f;
            shape.LightColorA = 0.75f;
            shape.LightRadius = 10f;
            shape.LightCutoff = 0.5f;
            shape.LightFalloff = 0.75f;
            shape.ProjectionEntry = true;
            shape.ProjectionTextureUUID = Ids.Id(0x303);
            shape.ProjectionFOV = 1.5f;
            shape.ProjectionFocus = 2f;
            shape.ProjectionAmbiance = 0.1f;
            shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            shape.SetGltfMaterial(0, Ids.Id(0x304));
            shape.SetGltfMaterial(5, Ids.Id(0x305));
            return shape;
        }

        [Test]
        public void PrimFullAndTerseUpdates()
        {
            SceneObjectPart plain = BuildPart(5001, PrimitiveBaseShape.CreateBox());
            SceneObjectPart full = BuildPart(5002, FullShape());
            PrimitiveBaseShape sculpt = PrimitiveBaseShape.CreateSphere();
            sculpt.SetSculptProperties((byte)SculptType.Mesh, Ids.Id(0x306));
            sculpt.SculptEntry = true;
            sculpt.Textures = new Primitive.TextureEntry(Ids.Id(0x100));
            SceneObjectPart mesh = BuildPart(5003, sculpt);

            Check("prim-update", m_tap.Capture(() =>
            {
                m_tap.View.SendPrimitiveToClientImmediate(plain, 0x1234, Vector3.Zero);
                m_tap.View.SendPrimitiveToClientImmediate(full, (uint)(PrimFlags.Touch | PrimFlags.Money | PrimFlags.ObjectOwnerModify), Vector3.Zero);
                m_tap.View.SendPrimitiveToClientImmediate(mesh, 0, Vector3.Zero);
            }));

            Check("prim-terse", m_tap.Capture(() =>
            {
                m_tap.View.SendPrimTerseUpdate(plain);
                m_tap.View.SendPrimTerseUpdate(full);
                m_tap.View.SendPrimTerseUpdate(mesh);
                m_tap.View.FlushPrimUpdates();
            }));
        }

        [Test]
        public void TerrainLayerData()
        {
            float[] map = new float[256 * 256];
            for (int y = 0; y < 256; y++)
            {
                for (int x = 0; x < 256; x++)
                {
                    map[y * 256 + x] = 20f + (float)(Math.Sin(x / 17.0) * 6 + Math.Cos(y / 11.0) * 4) + (x % 7) * 0.125f;
                }
            }

            Check("terrain-layer", m_tap.Capture(() =>
            {
                m_tap.View.SendLayerData(0, 0, map);
                m_tap.View.SendLayerData(9, 3, map);
                m_tap.View.SendLayerData(15, 15, map);
            }));
        }
    }
}
