using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, item 3: the bounds on the interregion bodies are chosen from what a real avatar and a real object weigh on the wire, not guessed. The test builds them at
    /// the grid's own ceilings (a linkset of 256 prims, each with a full texture entry, media, a particle system and a task inventory; an avatar with a full outfit of 38 attachments,
    /// 20 wearable layers and 253 visual parameters), serialises them exactly as the senders do (the protobuf <c>/object2/</c> and <c>/agent2/</c> bodies, the JSON <c>/object/</c> and
    /// <c>/agent/</c> bodies, the XML-RPC <c>expect_user</c> request) and prints each size (the report quotes them: <c>--logger "console;verbosity=detailed"</c>).
    /// A script's state and bytecode are added as a stated allowance, because the script engine is not part of a unit test: <see cref="InterregionBounds.ScriptAllowanceBytes"/> per script (the VM's memory limit is
    /// 64 KiB, and its bytecode is smaller than its state).
    /// Then the bound of each handler must hold the measured size with at least a factor of <see cref="Headroom"/> to spare.
    /// </summary>
    [TestFixture]
    public class InterregionBodySizeTests
    {
        private const double Headroom = 2.0;
        private readonly Halcyon.Region.Data.Thoosa.Engines.SerializationEngine _engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();

        private static Primitive.TextureEntry RichTexture()
        {
            Primitive.TextureEntry entry = new Primitive.TextureEntry(UUID.Random());
            for (uint face = 0; face < 8; face++)
            {
                Primitive.TextureEntryFace f = entry.CreateFace(face);
                f.TextureID = UUID.Random();
                f.RGBA = new Color4(0.1f * face, 0.5f, 0.5f, 1f);
                f.RepeatU = 2f; f.RepeatV = 3f; f.OffsetU = 0.1f; f.OffsetV = 0.2f; f.Rotation = 0.3f; f.Glow = 0.1f; f.Bump = Bumpiness.Bark; f.Shiny = Shininess.High;
            }
            return entry;
        }

        /// <summary>A linkset: <paramref name="prims"/> prims, each with a texture entry, a media entry (from the shared mock shape), a particle system and <paramref name="itemsPerPrim"/> inventory items.</summary>
        private static SceneObjectGroup Linkset(int prims, int itemsPerPrim)
        {
            SceneObjectPart root = SceneUtil.RandomSOP("Root " + new string('r', 40), 1);
            root.Shape.TextureEntry = RichTexture().GetBytes();
            SceneObjectGroup group = new SceneObjectGroup(root);
            AddItems(root, itemsPerPrim);
            for (int i = 1; i < prims; i++)
            {
                SceneObjectPart child = SceneUtil.RandomSOP("Child prim number " + i + " " + new string('c', 40), (uint)(i + 1));
                child.Shape.TextureEntry = RichTexture().GetBytes();
                group.AddPart(child);
                AddItems(child, itemsPerPrim);
            }
            return group;
        }

        private static void AddItems(SceneObjectPart part, int count)
        {
            for (int i = 0; i < count; i++)
            {
                TaskInventoryItem item = new TaskInventoryItem
                {
                    ItemID = UUID.Random(),
                    AssetID = UUID.Random(),
                    Name = "Inventory item number " + i + " " + new string('i', 30),
                    Description = new string('d', 60),
                    Type = i % 2 == 0 ? 7 : 10,
                    InvType = i % 2 == 0 ? 7 : 10,
                    OwnerID = UUID.Random(),
                    CreatorID = UUID.Random(),
                    CurrentPermissions = 0x7fffffff,
                    BasePermissions = 0x7fffffff,
                    NextPermissions = 0x82000,
                };
                item.ParentPartID = part.UUID;
                part.Inventory.AddInventoryItem(item, false, false);
            }
        }

        private int ProtobufObjectBytes(SceneObjectGroup group, int scripts)
        {
            byte[] sog = _engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.SerializePhysicsShapes | SerializationFlags.SerializeScriptBytecode);
            ObjectPostMessage message = new ObjectPostMessage { Sog = sog, Pos = new Vector3(1, 2, 3), NumAvatars = 0, Avatars = new Guid[0] };
            using (MemoryStream body = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(body, message);
                return (int)body.Length + scripts * InterregionBounds.ScriptAllowanceBytes;
            }
        }

        private static int JsonObjectBytes(SceneObjectGroup group, int scripts)
        {
            OSDMap map = new OSDMap();
            map["sog"] = OSD.FromString(SceneObjectSerializer.ToXml2Format(group, false));
            map["extra"] = OSD.FromString(group.ExtraToXmlString());
            map["pos"] = OSD.FromVector3(new Vector3(1, 2, 3));
            map["avatars"] = OSD.FromInteger(0);
            return Encoding.UTF8.GetByteCount(OSDParser.SerializeJsonString(map)) + scripts * InterregionBounds.ScriptAllowanceBytes * 4 / 3;   // XML holds the state and the bytecode as text (base64): 4/3
        }

        private static AvatarAppearance FullAppearance()
        {
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            appearance.SetAppearance(RichTexture(), AvatarAppearance.GetDefaultVisualParams());
            List<AvatarWearable> wearables = new List<AvatarWearable>();
            for (int i = 0; i < 20; i++)
                wearables.Add(new AvatarWearable(i, UUID.Random(), UUID.Random()));
            appearance.SetWearables(wearables);
            return appearance;
        }

        private AgentData FullAgent(int attachments, int primsPerAttachment, out int scripts)
        {
            AgentData data = new AgentData
            {
                AgentID = UUID.Random(),
                SessionID = UUID.Random(),
                Appearance = FullAppearance(),
                Groups = new AgentGroupData[42],
                Anims = new Halcyon.Framework.Animation[0],
                AgentPrefs = new AgentPreferencesData(),
                Throttles = new byte[28],
                CallbackURI = "http://sim.example.org:9000/agent/" + UUID.Random() + "/1234567890123456789/release/",
                SerializedAttachments = new List<byte[]>(),
                RemoteAgents = new List<RemotePresenceInfo>(),
            };
            for (int i = 0; i < data.Groups.Length; i++)
                data.Groups[i] = new AgentGroupData { GroupID = UUID.Random(), GroupPowers = ulong.MaxValue, AcceptNotices = true };

            scripts = attachments * 2;   // an outfit: two scripts in each attachment is generous
            for (int i = 0; i < attachments; i++)
                data.SerializedAttachments.Add(_engine.SceneObjectSerializer.SerializeGroupToBytes(Linkset(primsPerAttachment, 3), SerializationFlags.FromCrossing | SerializationFlags.SerializeScriptBytecode));
            return data;
        }

        private static int ProtobufAgentBytes(AgentData data, int scripts)
        {
            using (MemoryStream body = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(body, AgentPutMessage.FromAgentData(data));
                return (int)body.Length + scripts * InterregionBounds.ScriptAllowanceBytes;
            }
        }

        private static void Report(string what, long bytes, long bound)
        {
            TestContext.Out.WriteLine("[interregion size] {0,-62} {1,12:N0} bytes   bound {2,12:N0}   headroom x{3:F1}", what, bytes, bound, (double)bound / bytes);
        }

        [Test]
        public void TheObjectBoundsHoldARealObjectAtTheGridsCeilingWithRoomToSpare()
        {
            SceneObjectGroup typical = Linkset(40, 3);
            SceneObjectGroup ceiling = Linkset(256, 6);
            int typicalScripts = 12, ceilingScripts = 100;

            int typicalPb = ProtobufObjectBytes(typical, typicalScripts);
            int ceilingPb = ProtobufObjectBytes(ceiling, ceilingScripts);
            int typicalJson = JsonObjectBytes(typical, typicalScripts);
            int ceilingJson = JsonObjectBytes(ceiling, ceilingScripts);

            Report("/object2/ POST, 40 prims, 12 scripts (protobuf)", typicalPb, InterregionBounds.Object2Bytes);
            Report("/object2/ POST, 256 prims, 100 scripts (protobuf)", ceilingPb, InterregionBounds.Object2Bytes);
            Report("/object/ POST, 40 prims, 12 scripts (JSON around XML)", typicalJson, InterregionBounds.ObjectBytes);
            Report("/object/ POST, 256 prims, 100 scripts (JSON around XML)", ceilingJson, InterregionBounds.ObjectBytes);

            Assert.That(InterregionBounds.Object2Bytes, Is.GreaterThanOrEqualTo(ceilingPb * Headroom));
            Assert.That(InterregionBounds.ObjectBytes, Is.GreaterThanOrEqualTo(ceilingJson * Headroom));
        }

        [Test]
        public void TheAgentBoundsHoldARealAvatarWithAFullOutfitWithRoomToSpare()
        {
            int typicalScripts, ceilingScripts;
            AgentData typical = FullAgent(12, 8, out typicalScripts);
            AgentData ceiling = FullAgent(38, 40, out ceilingScripts);

            int typicalPb = ProtobufAgentBytes(typical, typicalScripts);
            int ceilingPb = ProtobufAgentBytes(ceiling, ceilingScripts);
            // The /agent/ PUT body is the JSON pack of the same data, whose attachments are carried as base64 text.
            int typicalJson = Encoding.UTF8.GetByteCount(OSDParser.SerializeJsonString(typical.Pack())) + typicalScripts * InterregionBounds.ScriptAllowanceBytes * 4 / 3;
            int ceilingJson = Encoding.UTF8.GetByteCount(OSDParser.SerializeJsonString(ceiling.Pack())) + ceilingScripts * InterregionBounds.ScriptAllowanceBytes * 4 / 3;

            Report("/agent2/ PUT, 12 attachments of 8 prims (protobuf)", typicalPb, InterregionBounds.Agent2Bytes);
            Report("/agent2/ PUT, 38 attachments of 40 prims (protobuf)", ceilingPb, InterregionBounds.Agent2Bytes);
            Report("/agent/ PUT, 12 attachments of 8 prims (JSON)", typicalJson, InterregionBounds.AgentBytes);
            Report("/agent/ PUT, 38 attachments of 40 prims (JSON)", ceilingJson, InterregionBounds.AgentBytes);

            Assert.That(InterregionBounds.Agent2Bytes, Is.GreaterThanOrEqualTo(ceilingPb * Headroom));
            Assert.That(InterregionBounds.AgentBytes, Is.GreaterThanOrEqualTo(ceilingJson * Headroom));
        }

        [Test]
        public void TheAgentPostBodyAndTheExpectUserRequestAreSmallAndTheirBoundHoldsThemWithRoomToSpare()
        {
            AgentCircuitData circuit = new AgentCircuitData
            {
                AgentID = UUID.Random(),
                SessionID = UUID.Random(),
                SecureSessionID = UUID.Random(),
                CircuitCode = 123456,
                FirstName = "Firstname",
                LastName = "Lastname-with-a-long-surname",
                CapsPath = UUID.Random().ToString(),
                child = true,
                Appearance = FullAppearance(),
                ClientVersion = "Firestorm-Release 7.3.0.12345 (long channel string for realism)",
            };
            OSDMap post = circuit.PackAgentCircuitData();
            int agentPost = Encoding.UTF8.GetByteCount(OSDParser.SerializeJsonString(new OSDMap { ["args"] = post }));

            System.Collections.Hashtable data = new System.Collections.Hashtable
            {
                ["session_id"] = circuit.SessionID.ToString(),
                ["secure_session_id"] = circuit.SecureSessionID.ToString(),
                ["firstname"] = circuit.FirstName,
                ["lastname"] = circuit.LastName,
                ["agent_id"] = circuit.AgentID.ToString(),
                ["circuit_code"] = circuit.CircuitCode.ToString(),
                ["caps_path"] = circuit.CapsPath,
                ["regionhandle"] = "1234567890123456789",
                ["client_version"] = circuit.ClientVersion,
                ["appearance"] = circuit.Appearance.ToHashTable(),
                ["startpos_x"] = "128", ["startpos_y"] = "128", ["startpos_z"] = "30",
            };
            int expectUser = Encoding.UTF8.GetByteCount(XmlRpcWire.Serialize(new XmlRpcCore.XmlRpcRequest("expect_user", new System.Collections.ArrayList { data, "a-long-random-grid-key-0123456789abcdef0123456789abcdef" })));

            Report("/agent/ POST (AgentCircuitData with a full appearance)", agentPost, InterregionBounds.AgentBytes);
            Report("XML-RPC expect_user (the user server's request)", expectUser, InterregionBounds.XmlRpcControlBytes);

            Assert.That(InterregionBounds.XmlRpcControlBytes, Is.GreaterThanOrEqualTo(expectUser * 8.0), "expect_user is the largest XML-RPC body a region takes from a grid server");
            Assert.That(InterregionBounds.AgentBytes, Is.GreaterThanOrEqualTo(agentPost * Headroom));
        }

        [Test]
        public void TheControlMessagesAreTinyNextToTheirBound()
        {
            // grid_instant_message at the viewer's own text limit (1,023 bytes) with a binary bucket, presence_update_bulk for a 50-friend list (the friends cap is far smaller), terminate_friend, land_data, check.
            System.Collections.Hashtable im = new System.Collections.Hashtable
            {
                ["from_agent_id"] = UUID.Random().ToString(), ["from_agent_session"] = UUID.Zero.ToString(), ["to_agent_id"] = UUID.Random().ToString(), ["im_session_id"] = UUID.Random().ToString(),
                ["timestamp"] = "1700000000", ["from_agent_name"] = new string('n', 63), ["message"] = new string('m', 1023), ["dialog"] = Convert.ToBase64String(new byte[] { 0 }),
                ["from_group"] = "FALSE", ["offline"] = Convert.ToBase64String(new byte[] { 0 }), ["parent_estate_id"] = "1", ["position_x"] = "1", ["position_y"] = "1", ["position_z"] = "1",
                ["region_id"] = UUID.Random().ToString(), ["binary_bucket"] = Convert.ToBase64String(new byte[1024]), ["region_handle"] = "1234567890123456789",
            };
            int imBytes = Encoding.UTF8.GetByteCount(XmlRpcWire.Serialize(new XmlRpcCore.XmlRpcRequest("grid_instant_message", new System.Collections.ArrayList { im })));

            System.Collections.Hashtable presence = new System.Collections.Hashtable { ["agentID"] = UUID.Random().ToString(), ["agentOnline"] = true, ["friendCount"] = 500 };
            for (int i = 0; i < 500; i++)
                presence["friendID_" + i] = UUID.Random().ToString();
            int presenceBytes = Encoding.UTF8.GetByteCount(XmlRpcWire.Serialize(new XmlRpcCore.XmlRpcRequest("presence_update_bulk", new System.Collections.ArrayList { presence })));

            Report("XML-RPC grid_instant_message (1,023-byte text, 1 KiB bucket)", imBytes, InterregionBounds.XmlRpcControlBytes);
            Report("XML-RPC presence_update_bulk (500 friends)", presenceBytes, InterregionBounds.XmlRpcControlBytes);

            Assert.That(InterregionBounds.XmlRpcControlBytes, Is.GreaterThanOrEqualTo(imBytes * 8.0));
            Assert.That(InterregionBounds.XmlRpcControlBytes, Is.GreaterThanOrEqualTo(presenceBytes * 4.0));
        }
    }
}
