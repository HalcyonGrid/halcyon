using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.IntegrationTests.Viewer;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// A headless viewer for <see cref="RollingUpgradeComposeTests"/>: a LibreMetaverse client logged in to the Compose grid through the viewer tests' login translator (LibreMetaverse 3 logs in with LLSD and Halcyon answers
    /// the XML-RPC <c>login_to_simulator</c>), with the event queue tap that connects the neighbouring region, and what the checks do with it: walk, fly, ride, fetch and change the inventory through the region's capabilities, send
    /// and receive instant messages. Smaller than the viewer tests' <c>ViewerSession</c>, which belongs to their Testcontainers world.
    /// </summary>
    internal sealed class RollingViewer : IAsyncDisposable
    {
        private static readonly HttpClient s_http = new HttpClient(TestTrust.Handler()) { Timeout = TimeSpan.FromSeconds(60) };

        public const string RegionA = "Test Region A", RegionB = "Test Region B";

        public GridClient Client { get; private set; }
        public EventQueueTap Tap { get; private set; }
        public string Name { get; private set; }
        public UUID Id { get; private set; }
        public Hashtable LoginResponse { get; private set; }
        public Uri SeedCapability { get; private set; }

        /// <summary>Every instant message the viewer was sent, as it arrived (a live one, or an offline one it asked for).</summary>
        public ConcurrentQueue<InstantMessage> Ims { get; } = new ConcurrentQueue<InstantMessage>();

        /// <summary>What the viewer is told after a login: the login URI's answer in full is in <see cref="LoginResponse"/>.</summary>
        private RollingViewer()
        {
        }

        /// <param name="start">"last", "home" or <c>uri:Region&amp;x&amp;y&amp;z</c>.</param>
        /// <param name="context">What the failure message appends (the grid's logs).</param>
        public static async Task<RollingViewer> LogIn(string loginUri, string first, string last, string password, string start, Func<string> context, bool connectNeighbours = true)
        {
            RollingViewer viewer = new RollingViewer { Client = new GridClient(), Name = first + " " + last };
            viewer.Tap = EventQueueTap.Attach(viewer.Client, connectNeighbours);
            viewer.Client.Self.IM += (s, e) => viewer.Ims.Enqueue(e.IM);
            try
            {
                using (LoginTranslator translator = new LoginTranslator(loginUri))
                {
                    LoginParams parameters = viewer.Client.Network.DefaultLoginParams(first, last, password, "HalcyonRollingUpgrade", "1.0.0");
                    parameters.URI = translator.Uri.ToString();
                    parameters.Start = start;
                    using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                    {
                        bool ok = await viewer.Client.Network.LoginAsync(parameters, timeout.Token);
                        Assert.That(ok, Is.True, viewer.Name + " could not log in: " + viewer.Client.Network.LoginStatusCode + " " + viewer.Client.Network.LoginErrorKey + " " + viewer.Client.Network.LoginMessage +
                            "\n" + translator.RawResponse + "\n" + context());
                    }

                    XmlRpcCore.XmlRpcResponse answer = XmlRpcWire.DeserializeResponse(translator.RawResponse);
                    Assert.That(answer.IsFault, Is.False, "The login server sent a fault.\n" + translator.RawResponse);
                    viewer.LoginResponse = (Hashtable)answer.Value;
                }

                viewer.Id = viewer.Client.Self.AgentID;
                viewer.SeedCapability = new Uri((string)viewer.LoginResponse["seed_capability"]);
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                while (!viewer.Client.Network.CurrentSim.HandshakeComplete)
                {
                    Assert.That(DateTime.UtcNow, Is.LessThan(deadline), viewer.Name + ": the region handshake did not finish.\n" + context());
                    await Task.Delay(100);
                }
            }
            catch
            {
                await viewer.DisposeAsync();
                throw;
            }
            return viewer;
        }

        public string Region { get { return Client.Network.CurrentSim?.Name; } }

        public async ValueTask DisposeAsync()
        {
            if (Client == null)
                return;
            try
            {
                if (Client.Network.Connected)
                    await Client.Network.LogoutAsync();
            }
            catch (Exception)
            {
                // The test is over or failing for another reason; the connection goes with the client.
            }
            Client.Dispose();
            Client = null;
        }

        // ---- moving ----

        /// <summary>One AgentUpdate with these flags and the body facing <paramref name="yaw"/> radians (0 is east), as a viewer sends for a held key.</summary>
        private void Send(bool forward, bool fast, bool fly, double yaw)
        {
            AgentManager.AgentMovement movement = Client.Self.Movement;
            movement.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)yaw);
            movement.HeadRotation = movement.BodyRotation;
            movement.Camera.SetPositionOrientation(Client.Self.SimPosition + new Vector3(0, 0, 1), 0f, 0f, (float)yaw);
            movement.AlwaysRun = fast;
            movement.ResetControlFlags();
            movement.Fly = fly;
            movement.AtPos = forward;
            movement.FastAt = forward && fast;
            movement.SendUpdate(false);
        }

        /// <summary>One step of walking: forward (or not) facing east (0) or west (pi), the viewer's key held.</summary>
        public void Step(bool forward, double yaw)
        {
            Client.Self.Movement.UpdateInterval = 0;
            Send(forward, false, false, yaw);
        }

        /// <summary>
        /// Sits on the seed world's ride platform (region A, a 2 m by 2 m by 0.4 m box at 226, 104; clicked "Ride": it leaves two seconds later, drives 60 m east at 2 m/s over the border, and comes back) and waits until
        /// the viewer is in <paramref name="destination"/>, and then until it is back in the region it started in. Returns the seconds from the sit to each crossing (null when it did not happen within the limit).
        /// </summary>
        public async Task<(double? There, double? Back)> RideThePlatformThereAndBack(string destination, TimeSpan limit, Func<string> whereIsThePlatform)
        {
            string home = Region;
            Primitive platform = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (platform == null && DateTime.UtcNow < deadline)
            {
                platform = Client.Network.CurrentSim.ObjectsPrimitives.Values.FirstOrDefault(p => p != null && p.ParentID == 0 && Math.Abs(p.Scale.X - 2f) < 0.05f && Math.Abs(p.Scale.Z - 0.4f) < 0.05f
                    && Math.Abs(p.Position.X - 226f) < 2f && Math.Abs(p.Position.Y - 104f) < 2f);
                if (platform == null)
                    await Task.Delay(250);
            }
            Assert.That(platform, Is.Not.Null, "the ride platform was not among the objects the region sent the viewer: " + whereIsThePlatform());

            Client.Self.RequestSit(platform.ID, Vector3.Zero);
            await Task.Delay(500);
            Client.Self.Sit();
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            double? there = null, back = null;
            while (clock.Elapsed < limit)
            {
                await Task.Delay(250);
                if (there == null && Region == destination && Client.Network.CurrentSim.Connected)
                    there = clock.Elapsed.TotalSeconds;
                if (there != null && Region == home && Client.Network.CurrentSim.Connected)
                {
                    back = clock.Elapsed.TotalSeconds;
                    break;
                }
            }
            // The platform stops at home a few seconds after the border; wait for it, so that the next ride finds it there.
            if (back != null)
                await Task.Delay(TimeSpan.FromSeconds(20));
            return (there, back);
        }

        /// <summary>
        /// Holds forward (east or west) until the viewer's region is <paramref name="destination"/> and it has been there <paramref name="settle"/>, or the time runs out; then lets go. Returns the seconds it took,
        /// or null when it never changed region. The crossing is the first of this session: LibreMetaverse 3.3 does not always finish the second or third of one session (the viewer tests' note).
        /// </summary>
        public async Task<double?> WalkAcross(string destination, bool east, bool run, bool fly, TimeSpan limit)
        {
            Client.Self.Movement.UpdateInterval = 0;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            double yaw = east ? 0.0 : Math.PI;
            double? crossedAt = null;
            while (clock.Elapsed < limit)
            {
                Send(true, run, fly, yaw);
                await Task.Delay(100);
                if (Region == destination && Client.Network.CurrentSim.Connected)
                {
                    crossedAt ??= clock.Elapsed.TotalSeconds;
                    // A few seconds on the far side: the new region keeps sending, the circuit is its own.
                    if (clock.Elapsed.TotalSeconds - crossedAt.Value > 3)
                        break;
                }
            }
            Send(false, false, fly, yaw);
            return crossedAt;
        }

        // ---- inventory ----

        public UUID InventoryRoot
        {
            get
            {
                Hashtable root = (Hashtable)((ArrayList)LoginResponse["inventory-root"])[0];
                return new UUID((string)root["folder_id"]);
            }
        }

        public async Task<Uri> Capability(string name)
        {
            OSDArray names = new OSDArray { OSD.FromString(name) };
            LlsdResult response = await PostLlsd(SeedCapability, names);
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), "The seed capability refused.\n" + response.Raw);
            OSDMap map = (OSDMap)response.Body;
            return map.TryGetValue(name, out OSD url) ? new Uri(url.AsString()) : null;
        }

        /// <summary>What <c>FetchInventoryDescendents2</c> answered for one folder: the status, and the names of its folders and items (with the folders' ids).</summary>
        internal sealed class Listing
        {
            public HttpStatusCode Status { get; set; }
            public string[] Folders { get; set; } = Array.Empty<string>();
            public Dictionary<string, UUID> FolderIds { get; } = new Dictionary<string, UUID>();
            public string[] Items { get; set; } = Array.Empty<string>();
            public string Raw { get; set; } = string.Empty;

            public void Deconstruct(out HttpStatusCode status, out string[] folders, out string[] items)
            {
                status = Status;
                folders = Folders;
                items = Items;
            }
        }

        /// <summary>The folders and items in a folder, as a viewer asks for them.</summary>
        public async Task<Listing> Fetch(UUID folder)
        {
            Uri fetch = await Capability("FetchInventoryDescendents2");
            Assert.That(fetch, Is.Not.Null, "the region offered no FetchInventoryDescendents2");
            return await Fetch(fetch, folder);
        }

        public async Task<Listing> Fetch(Uri capability, UUID folder)
        {
            OSDMap request = new OSDMap
            {
                ["folders"] = new OSDArray
                {
                    new OSDMap
                    {
                        ["folder_id"] = OSD.FromUUID(folder), ["owner_id"] = OSD.FromUUID(Id), ["fetch_folders"] = OSD.FromBoolean(true), ["fetch_items"] = OSD.FromBoolean(true), ["sort_order"] = OSD.FromInteger(0),
                    },
                },
            };
            LlsdResult response = await PostLlsd(capability, request);
            Listing listing = new Listing { Status = response.Status, Raw = response.Raw.Length > 1500 ? response.Raw.Substring(0, 1500) : response.Raw };
            if (response.Status != HttpStatusCode.OK)
                return listing;
            OSDMap body = (OSDMap)((OSDArray)((OSDMap)response.Body)["folders"])[0];
            if (body.ContainsKey("categories"))
            {
                foreach (OSD category in (OSDArray)body["categories"])
                    {
                    OSDMap entry = (OSDMap)category;
                    listing.FolderIds[entry["name"].AsString()] = (entry.ContainsKey("folder_id") ? entry["folder_id"] : entry["category_id"]).AsUUID();
                }
                listing.Folders = listing.FolderIds.Keys.ToArray();
            }
            if (body.ContainsKey("items"))
                listing.Items = ((OSDArray)body["items"]).Select(c => ((OSDMap)c)["name"].AsString()).ToArray();
            return listing;
        }

        /// <summary>The id of a folder in the root of the inventory, by its name.</summary>
        public async Task<UUID> RootFolder(string name)
        {
            Listing root = await Fetch(InventoryRoot);
            Assert.That(root.FolderIds.ContainsKey(name), Is.True, "the root of " + Name + "'s inventory has no folder " + name + ": " + string.Join(", ", root.Folders));
            return root.FolderIds[name];
        }

        /// <summary>Makes a folder with AIS v3 (<c>POST /category/PARENT</c>), as the viewer does; returns its id.</summary>
        public async Task<UUID> CreateFolder(UUID parent, string name)
        {
            Uri ais = await Capability("InventoryAPIv3");
            Assert.That(ais, Is.Not.Null, "the region offered no InventoryAPIv3");
            OSDMap body = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString(name), ["type_default"] = OSD.FromInteger(-1) } } };
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, ais + "/category/" + parent + "?tid=" + UUID.Random()))
            {
                request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                request.Headers.TryAddWithoutValidation("Accept", "application/llsd+xml");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                {
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "AIS create folder: " + Encoding.UTF8.GetString(bytes));
                    OSDMap created = (OSDMap)OSDParser.Deserialize(bytes);
                    return ((OSDArray)created["_created_categories"])[0].AsUUID();
                }
            }
        }

        /// <summary>Moves a folder to another parent through AIS v3 (the client's own call, with the capability the region gave it).</summary>
        public async Task<bool> MoveFolder(UUID folder, UUID newParent)
        {
            return await Client.AisClient.MoveCategoryAsync(folder, newParent);
        }

        // ---- messages ----

        public void RequestOfflineMessages()
        {
            Client.Network.SendPacket(new RetrieveInstantMessagesPacket
            {
                AgentData = new RetrieveInstantMessagesPacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID },
            });
        }

        public async Task<bool> WaitForMessage(string text, TimeSpan limit)
        {
            DateTime deadline = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < deadline)
            {
                if (Ims.Any(i => i.Message == text))
                    return true;
                await Task.Delay(200);
            }
            return false;
        }

        // ---- plumbing ----

        public static async Task<LlsdResult> PostLlsd(Uri capability, OSD body)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, capability))
            {
                request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                request.Headers.TryAddWithoutValidation("Accept", "application/llsd+xml");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return new LlsdResult(response.StatusCode, await response.Content.ReadAsByteArrayAsync());
            }
        }

        internal sealed class LlsdResult
        {
            public HttpStatusCode Status { get; }
            public byte[] Bytes { get; }
            public OSD Body { get; }
            public string Raw { get { return Encoding.UTF8.GetString(Bytes); } }

            public LlsdResult(HttpStatusCode status, byte[] bytes)
            {
                Status = status;
                Bytes = bytes;
                if (bytes.Length > 0)
                {
                    try
                    {
                        // FetchInventoryDescendents2 sends a UTF-8 byte order mark before the LLSD, which viewers read through and LibreMetaverse's parser does not.
                        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                        Body = OSDParser.Deserialize(skip == 0 ? bytes : bytes[skip..]);
                    }
                    catch (Exception)
                    {
                        Body = null;
                    }
                }
            }
        }
    }
}
