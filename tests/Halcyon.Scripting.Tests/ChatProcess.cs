using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.Chat;
using Halcyon.Region.CoreModules.Scripting.WorldComm;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Tests;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What one simulator process holds of chat (handoff brief 110): its regions (full test scenes, each with its own HTTP server on a free port), the one <see cref="ChatModule"/> the process has for all of them,
    /// and a <see cref="WorldCommModule"/> (the listens) per region. Two of these are two processes on a grid; two regions of one of these are two regions co-hosted in a process. Avatars are mock clients that record
    /// the chat lines their viewers would show, and a listen records what it heard.
    /// </summary>
    public sealed class ChatProcess : IDisposable
    {
        public const string GridKey = "test";   // what a full test scene gives its region manager (SceneHelper.CreateFullScene)

        /// <summary>What a script's listen heard: what the script's <c>listen</c> event is called with.</summary>
        public readonly record struct Heard(int Channel, string Name, UUID Id, string Message);

        public readonly List<Scene> Scenes = new List<Scene>();
        public readonly ChatModule Chat = new ChatModule();
        public readonly Dictionary<Scene, WorldCommModule> Comms = new Dictionary<Scene, WorldCommModule>();
        public readonly IConfigSource Config = new ConfigSource();

        private uint _nextLocalId = 70000;

        /// <param name="regions">The regions this process hosts, by grid location.</param>
        public ChatProcess(params (uint X, uint Y)[] regions) : this(null, regions)
        {
        }

        /// <param name="configure">Changes the module configuration (the <c>[Chat]</c> section) before the modules read it.</param>
        public ChatProcess(Action<IConfigSource> configure, params (uint X, uint Y)[] regions)
        {
            Config.AddConfig("Chat");
            Config.AddConfig("Network").Set("grid_send_key", GridKey);
            configure?.Invoke(Config);

            foreach ((uint x, uint y) in regions)
                AddRegion(x, y);
        }

        private readonly HashSet<Scene> _closed = new HashSet<Scene>();

        /// <summary>Brings a region up in this process (a region started later, or one that came back after it was closed).</summary>
        public Scene AddRegion(uint x, uint y)
        {
            Scene scene = SceneHelper.CreateFullScene(0, x, y, UUID.Random(), "Chat " + x + "," + y);
            // What a neighbour is told to call this region at (the real regions get it from their configuration).
            scene.RegionInfo.ExternalHostName = "127.0.0.1";
            scene.RegionInfo.HttpPort = Port(scene);
            scene.GridSendKey = GridKey;
            Scenes.Add(scene);

            WorldCommModule comm = new WorldCommModule();
            comm.Initialize(scene, Config);
            comm.SetWorkArrivedDelegate(() => { });
            Comms[scene] = comm;

            Chat.Initialize(scene, Config);
            return scene;
        }

        /// <summary>Closes a region of this process as the simulator does (<c>Scene.Close</c>) and takes it out of <see cref="Scenes"/>: the module is not told, as in the simulator.</summary>
        public void CloseRegion(Scene scene)
        {
            scene.Close();
            ((BaseHttpServer)scene.CommsManager.HttpServer).Stop();
            Scenes.Remove(scene);
            Comms.Remove(scene);
            _closed.Add(scene);
        }

        public static uint Port(Scene scene)
        {
            return ((BaseHttpServer)scene.CommsManager.HttpServer).Port;
        }

        public Scene Scene
        {
            get { return Scenes[0]; }
        }

        /// <summary>A root agent standing at <paramref name="position"/> (region coordinates) in the scene.</summary>
        public MockClientAPI AddAvatar(Scene scene, Vector3 position, string name = "Mock User")
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = scene };
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = id, LocalId = _nextLocalId++, IsChildAgent = false, Name = name };
            presence.RegisterToEvents();
            presence.AbsolutePosition = position;
            scene.SceneContents.AddScenePresence(presence);
                return client;
        }

        public MockClientAPI AddAvatar(Vector3 position, string name = "Mock User")
        {
            return AddAvatar(Scene, position, name);
        }

        /// <summary>A prim standing at <paramref name="position"/> in the scene: a speaker, or the host of a listen.</summary>
        public SceneObjectPart AddPrim(Scene scene, Vector3 position, string name = "Object")
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, _nextLocalId++);
            part.OwnerID = UUID.Random();
            part.GroupPosition = position;
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        public SceneObjectPart AddPrim(Vector3 position, string name = "Object")
        {
            return AddPrim(Scene, position, name);
        }

        /// <summary>A script's listen on a prim: what <c>llListen</c> makes. Returns the handle.</summary>
        public int AddListen(Scene scene, SceneObjectPart host, int channel, string name = "", UUID? id = null, string message = "")
        {
            return Comms[scene].Listen(host.LocalId, UUID.Random(), host.UUID, channel, name, id ?? UUID.Zero, message);
        }

        /// <summary>Everything the scene's listens heard since the last call, in order.</summary>
        public List<Heard> HeardBy(Scene scene)
        {
            List<Heard> heard = new List<Heard>();
            WorldCommModule comm = Comms[scene];
            while (comm.HasMessages())
            {
                IWorldCommListenerInfo info = comm.GetNextMessage();
                heard.Add(new Heard(info.GetChannel(), info.GetName(), info.GetID(), info.GetMessage()));
            }
            return heard;
        }

        /// <summary>An avatar's viewer types a line: what the viewer's chat packet becomes, as the client stack raises it.</summary>
        public void AvatarSays(MockClientAPI avatar, string text, ChatTypeEnum type = ChatTypeEnum.Say, int channel = 0, SceneObjectPart dialogOf = null)
        {
            Scene scene = (Scene)avatar.Scene;
            OSChatMessage message = new OSChatMessage
            {
                Channel = channel, From = string.Empty, Message = text, Type = type, Scene = scene, IsScriptDialogReply = dialogOf != null, DialogObjectId = dialogOf?.UUID ?? UUID.Zero,
                SenderUUID = avatar.AgentId, DestinationUUID = UUID.Zero, Position = scene.GetScenePresence(avatar.AgentId).AbsolutePosition,
            };
            Chat.OnChatFromClientInternal(avatar, message).GetAwaiter().GetResult();
        }

        /// <summary>A script's <c>llSay</c>, <c>llWhisper</c> or <c>llShout</c> from the prim: what the LSL function does.</summary>
        public void ObjectSays(SceneObjectPart prim, string text, ChatTypeEnum type = ChatTypeEnum.Say, int channel = 0)
        {
            Scene scene = (Scene)prim.ParentGroup.Scene;
            LSLSystemAPI.ChatFromObject(channel, text, type, scene, prim, UUID.Zero);
        }

        private readonly Dictionary<Scene, LandManagementModule> _land = new Dictionary<Scene, LandManagementModule>();

        /// <summary>
        /// The region's land, made as a region makes it: one parcel over the whole region, owned by its estate owner, open in every way. The scene's land channel is the real one from here on, so chat
        /// finds the parcel each avatar stands in.
        /// </summary>
        public LandManagementModule LandOf(Scene scene)
        {
            if (!_land.TryGetValue(scene, out LandManagementModule land))
            {
                land = new LandManagementModule();
                typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(land, scene);
                scene.LandChannel = new LandChannel(scene, land);
                land.ResetSimLandObjects();
                _land[scene] = land;
            }
            return land;
        }

        /// <summary>A parcel over the square (metres, west and south corner included, east and north excluded) with <c>SeeAVs</c> as given; it takes its cells from whatever parcel was there.</summary>
        public ILandObject MakeParcel(Scene scene, int west, int south, int east, int north, bool seeAvs = true)
        {
            LandManagementModule land = LandOf(scene);
            LandObject parcel = new LandObject(UUID.Random(), false, scene);
            parcel.setLandBitmap(parcel.getSquareLandBitmap(west, south, east, north));
            parcel.landData.SeeAVs = seeAvs;
            return land.AddLandObject(parcel);
        }

        /// <summary>What the owner of the parcel at a point does in About Land: the setting is changed on the parcel the region holds.</summary>
        public void SetSeeAvs(Scene scene, float x, float y, bool seeAvs)
        {
            ILandObject parcel = LandOf(scene).GetLandObject(x, y);
            LandData changed = parcel.landData.Copy();
            changed.SeeAVs = seeAvs;
            LandOf(scene).UpdateLandObject(parcel.landData.LocalID, changed);
        }

        private readonly Dictionary<Scene, List<SimpleRegionInfo>> _gridRecords = new Dictionary<Scene, List<SimpleRegionInfo>>();

        /// <summary>
        /// Makes two processes neighbours the way a grid does: each region's grid record names the other, and each is told the other is up (the same message a neighbour sends), so each knows
        /// the other as a registered neighbour at the address the grid gave.
        /// </summary>
        public static void BecomeNeighbours(ChatProcess first, ChatProcess second)
        {
            foreach (Scene a in first.Scenes)
                foreach (Scene b in second.Scenes)
                {
                    first.Introduce(a, b);
                    second.Introduce(b, a);
                }
        }

        /// <summary>Tells <paramref name="told"/> that <paramref name="up"/> is a registered neighbour that is up (the grid's record and the up message).</summary>
        public void Introduce(Scene told, Scene up)
        {
            RegionInfo record = new RegionInfo
            {
                ExternalHostName = up.RegionInfo.ExternalHostName,
                InternalEndPoint = up.RegionInfo.InternalEndPoint,
                HttpPort = up.RegionInfo.HttpPort,
                OutsideIP = up.RegionInfo.ExternalHostName,
                RegionID = up.RegionInfo.RegionID,
                RegionLocX = up.RegionInfo.RegionLocX,
                RegionLocY = up.RegionInfo.RegionLocY,
            };
            if (!_gridRecords.TryGetValue(told, out List<SimpleRegionInfo> records))
                _gridRecords[told] = records = new List<SimpleRegionInfo>();
            records.Add(record);
            // The grid server's answer to "which regions are registered near this one", from the list.
            told.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo>(records));

            using (HttpClient http = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + Port(told) + "/region2/regionup"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(GridKey));
                request.Content = new ByteArrayContent(OSDParser.SerializeLLSDBinary(record.PackRegionInfoData()));
                using (HttpResponseMessage response = http.SendAsync(request).GetAwaiter().GetResult())
                    if ((int)response.StatusCode != 200)
                        throw new InvalidOperationException("The up message was answered " + (int)response.StatusCode);
            }
        }

        /// <summary>Waits (up to five seconds) until <paramref name="condition"/> holds; returns whether it did.</summary>
        public static bool Eventually(Func<bool> condition, int milliseconds = 5000)
        {
            return SpinWait.SpinUntil(condition, milliseconds);
        }

        public void Dispose()
        {
            Chat.Close();
            foreach (Scene scene in Scenes)
                SceneHelper.TearDownScene(scene);
            foreach (Scene scene in _closed)
                ((BaseHttpServer)scene.CommsManager.HttpServer).Stop();
        }
    }
}
