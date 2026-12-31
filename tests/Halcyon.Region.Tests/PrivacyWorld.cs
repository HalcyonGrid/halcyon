using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region for the tests of ADR 0049 (a closed parcel hides its avatars): a flat ground at <see cref="Ground"/> metres, the real land channel, the scene views, and avatars that are roots with a viewer
    /// that records what it is sent. The ground is flat so that the 50 m line of a parcel is one height everywhere (<see cref="Line"/>).
    /// </summary>
    public sealed class PrivacyWorld : IDisposable
    {
        public const float Ground = 21f;

        /// <summary>The height above which a closed parcel hides no one: the ground and 50 m.</summary>
        public const float Line = Ground + 50f;

        public readonly Scene Scene;
        public readonly LandManagementModule Land;
        private uint m_nextLocalId = 90000;

        /// <summary>An avatar of the world: the presence and the viewer that records what it was sent.</summary>
        public sealed class Avatar
        {
            public ScenePresence Presence;
            public MockClientAPI Viewer;
            public UUID Id { get { return Viewer.AgentId; } }
            public uint LocalId { get { return Presence.LocalId; } }
        }

        private readonly bool m_ownsScene;

        public PrivacyWorld(uint x = 1000, uint y = 1000) : this(SceneHelper.CreateFullScene(0, x, y, UUID.Random(), "Privacy " + x + "," + y), true)
        {
        }

        /// <summary>A world whose region keeps what it stores in <paramref name="store"/> (a test that counts the calls to it).</summary>
        public PrivacyWorld(uint x, uint y, IRegionDataStore store) : this(SceneHelper.CreateFullScene(0, x, y, UUID.Random(), "Privacy " + x + "," + y, null, store), true)
        {
        }

        /// <summary>The land, the flat ground and the scene views of this world, made on a scene a fixture already has (the script tests': a script engine is bound to its scene); the fixture tears the scene down.</summary>
        public PrivacyWorld(Scene scene) : this(scene, false)
        {
        }

        private PrivacyWorld(Scene scene, bool ownsScene)
        {
            Scene = scene;
            m_ownsScene = ownsScene;
            double[,] flat = new double[256, 256];
            for (int i = 0; i < 256; i++)
                for (int j = 0; j < 256; j++)
                    flat[i, j] = Ground;
            Scene.Heightmap = new TerrainChannel(flat);
            new SceneViewModule().AddRegion(Scene);

            Land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Land, Scene);
            Scene.LandChannel = new LandChannel(Scene, Land);
            Land.ResetSimLandObjects();
        }

        public void Dispose()
        {
            if (m_ownsScene)
                SceneHelper.TearDownScene(Scene);
        }

        /// <summary>A parcel over the rectangle (parcel cells are 4 m), as About Land makes one: the options are set on the parcel the region holds.</summary>
        public ILandObject MakeParcel(int west, int south, int east, int north, bool seeAvs = true, bool anyAvSounds = true, bool groupAvSounds = true, UUID? group = null)
        {
            LandObject parcel = new LandObject(UUID.Random(), false, Scene);
            parcel.setLandBitmap(parcel.getSquareLandBitmap(west, south, east, north));
            parcel.landData.SeeAVs = seeAvs;
            parcel.landData.AnyAVSounds = anyAvSounds;
            parcel.landData.GroupAVSounds = groupAvSounds;
            if (group.HasValue)
                parcel.landData.GroupID = group.Value;
            return Land.AddLandObject(parcel);
        }

        /// <summary>What the holder of the parcel at a point does in About Land.</summary>
        public void SetSeeAvs(float x, float y, bool seeAvs)
        {
            ILandObject parcel = Land.GetLandObject(x, y);
            LandData changed = parcel.landData.Copy();
            changed.SeeAVs = seeAvs;
            Land.UpdateLandObject(parcel.landData.LocalID, changed);
        }

        /// <summary>A root avatar with a viewer at <paramref name="position"/>, fully in the region, as a logged-in resident is. With <paramref name="useCulling"/> its scene view picks what to send by the draw distance, as the region's does.</summary>
        public Avatar AddAvatar(Vector3 position, string name = null, bool useCulling = false, UUID? id = null)
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = id ?? UUID.Random(), Scene = Scene };
            ScenePresence presence = new ScenePresence(Scene, 256f, viewer) { UUID = viewer.AgentId, LocalId = m_nextLocalId++, IsChildAgent = false, Name = name ?? "Avatar " + m_nextLocalId };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, useCulling));
            presence.Appearance = new AvatarAppearance(viewer.AgentId);
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            presence.RegisterToEvents();
            presence.AbsolutePosition = position;
            Scene.SceneContents.AddScenePresence(presence);
            presence.RemoveFromPhysicalScene();   // the physics step would send terse updates from its own thread in between a test's moves: the tests move the avatars themselves
            presence.RefreshPrivacy();
            return new Avatar { Presence = presence, Viewer = viewer };
        }

        /// <summary>A child agent with a viewer: a resident whose avatar is in a neighbouring region.</summary>
        public Avatar AddChildAgent(string name = null, UUID? id = null)
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = id ?? UUID.Random(), Scene = Scene };
            ScenePresence presence = new ScenePresence(Scene, 256f, viewer) { UUID = viewer.AgentId, LocalId = m_nextLocalId++, IsChildAgent = true, Name = name ?? "Child " + m_nextLocalId };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            presence.Appearance = new AvatarAppearance(viewer.AgentId);
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            presence.AbsolutePosition = new Vector3(128f, 128f, 30f);
            Scene.SceneContents.AddScenePresence(presence);
            return new Avatar { Presence = presence, Viewer = viewer };
        }

        /// <summary>Moves the avatar to a position and has the scene look at its zone, as its frame does.</summary>
        public void MoveTo(Avatar avatar, Vector3 position)
        {
            avatar.Presence.AbsolutePosition = position;
            avatar.Presence.RefreshPrivacy();
        }

        /// <summary>An attachment of the avatar: a prim worn at the chest, in the scene and in the avatar's list, owned by the wearer.</summary>
        public SceneObjectGroup Wear(Avatar wearer, string name = "Hat", byte attachmentPoint = 1)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, m_nextLocalId++);
            part.OwnerID = wearer.Id;
            part.Shape.PCode = (byte)PCode.Prim;
            part.Shape.State = attachmentPoint;
            SceneObjectGroup group = new SceneObjectGroup(part);
            wearer.Presence.AddAttachment(group);
            Scene.AddNewSceneObject(group, false);
            return group;
        }
    }
}
