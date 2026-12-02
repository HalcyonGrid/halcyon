using System.Reflection;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>A viewer in a test region (handoff brief 61): a mock client with a scene presence, so that a broadcast and a lookup by agent id reach it.</summary>
    internal static class TerrainTestViewers
    {
        private static int s_nextLocalId = 7000;

        /// <summary>Makes the client a presence of the scene (a root agent unless <paramref name="child"/>) and tells the scene's modules a client has arrived.</summary>
        public static MockClientAPI Arrive(Scene scene, UUID agent, bool child = false)
        {
            MockClientAPI client = new MockClientAPI { AgentId = agent, Scene = scene };
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = agent, LocalId = (uint)System.Threading.Interlocked.Increment(ref s_nextLocalId), IsChildAgent = child };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            scene.SceneContents.AddScenePresence(presence);
            scene.EventManager.TriggerOnNewClient(client);
            return client;
        }
    }
}
