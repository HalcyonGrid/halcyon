using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;

namespace Halcyon.Region.Tests
{
    /// <summary>What the tests of the crossing's authority epoch and forwarded controls (handoff brief 63c-2) share: a presence in a scene, the child agent update of a crossing, an avatar put in transit.</summary>
    internal static class ControlsTestKit
    {
        /// <summary>A presence in the scene, root or child, with the scene view a logged-in agent has.</summary>
        public static ScenePresence Present(Scene scene, MockClientAPI client, bool child)
        {
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = client.AgentId, LocalId = 1000u + (uint)System.Random.Shared.Next(0, 100000), IsChildAgent = child };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            // the connection a logged-in agent has: a crossing's update names its capabilities path
            typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(presence, new Halcyon.Region.Framework.Connection.AvatarConnection(new AgentCircuitData { AgentID = client.AgentId, CapsPath = "caps-" + client.AgentId }, Halcyon.Region.Framework.Connection.EstablishedBy.Login));
            scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        /// <summary>The update a region sends when an avatar crosses out of it: what <c>AgentPutMessage</c> carries, complete enough for a region to take.</summary>
        /// <summary>The chain the crossings of a test belong to unless it says otherwise.</summary>
        public const ulong Chain = 0xC0FFEE;

        public static AgentData CrossingUpdate(UUID agent, ulong from, uint epoch, AgentLocomotionFlags flags = AgentLocomotionFlags.Crossing, uint controlFlags = 0, ulong chain = Chain)
        {
            return new AgentData
            {
                AgentID = agent, RegionHandle = from, SessionID = UUID.Random(), Appearance = new AvatarAppearance(agent), Groups = new AgentGroupData[0], Anims = new[] { new Halcyon.Framework.Animation(UUID.Random(), 1, UUID.Zero) },
                AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = null, RemoteAgents = new List<RemotePresenceInfo>(),
                SerializedAttachments = new List<byte[]>(), Position = new Vector3(2f, 100f, 30f), Velocity = new Vector3(0f, 5f, 0f), Size = new Vector3(0f, 0f, 1.8f),
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, ControlFlags = controlFlags, AtAxis = Vector3.UnitX, LeftAxis = Vector3.UnitY, UpAxis = Vector3.UnitZ, Far = 64f,
                LocomotionFlags = flags, AuthorityEpoch = epoch, AuthorityChain = epoch == 0 ? 0 : chain,
            };
        }

        // A scene made by the test helper has no transit controller (the region's start-up makes it).
        private static object Controller(Scene scene)
        {
            FieldInfo field = typeof(Scene).GetField("m_transitController", BindingFlags.NonPublic | BindingFlags.Instance);
            object controller = field.GetValue(scene);
            if (controller == null)
            {
                controller = new AvatarTransitController(scene);
                field.SetValue(scene, controller);
            }
            return controller;
        }

        /// <summary>The scene's transit controller, made if the scene has none: what a crossing started by an avatar's own position asks for.</summary>
        public static void EnsureTransitController(Scene scene)
        {
            Controller(scene);
        }

        /// <summary>Marks the avatar as being in transit to another region, as the transit controller does while a crossing is sent (nothing is sent).</summary>
        public static void PutInTransit(Scene scene, UUID agent)
        {
            object controller = Controller(scene);
            Dictionary<UUID, InTransitAvatar> table = (Dictionary<UUID, InTransitAvatar>)typeof(AvatarTransitController).GetField("_inTransitAvatars", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
            lock (table)
                table[agent] = new InTransitAvatar((AvatarTransitController)controller, new TransitArguments { UserId = agent, Type = TransitType.OutboundCrossing }, null);
        }

        public static void EndTransit(Scene scene, UUID agent)
        {
            object controller = Controller(scene);
            Dictionary<UUID, InTransitAvatar> table = (Dictionary<UUID, InTransitAvatar>)typeof(AvatarTransitController).GetField("_inTransitAvatars", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
            lock (table)
                table.Remove(agent);
        }

        public static AgentUpdateArgs Update(UUID agent, uint controlFlags, Quaternion? body = null, Vector3? camera = null)
        {
            return new AgentUpdateArgs
            {
                AgentID = agent, ControlFlags = controlFlags, BodyRotation = body ?? Quaternion.Identity, HeadRotation = body ?? Quaternion.Identity, Far = 64f,
                CameraCenter = camera ?? new Vector3(1f, 2f, 3f), CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            };
        }
    }
}
