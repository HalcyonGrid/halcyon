using LibreMetaverse;

namespace Halcyon.Region.CoreModules.World.Wind
{
    /// <summary>
    /// The arrays the physics takes for a wind (<c>JoltScene.SendPhysicsWindData</c>): the currents, the ground field, the field aloft and the terrain's ranges and tops per cell. Zephyr, which has
    /// three zones, sends its own; <see cref="OfOneField"/> is what every other plugin sends (ADR physics/0007 item 6: a region running one of them gets its field in the physics as well, aloft
    /// equal to the ground and no currents, so that the plugin chosen decides the wind the viewer shows and the objects feel alike).
    /// </summary>
    internal sealed class PhysicsWindFeed
    {
        private const int CELLS = 16 * 16;

        public Vector2[] Currents { get; private set; }
        public Vector2[] Ground { get; private set; }
        public Vector2[] Aloft { get; private set; }
        public float[] Ranges { get; private set; }
        public float[] MaxHeights { get; private set; }

        /// <summary>
        /// One field for the ground and aloft, a still sea (an array of zeros: a vehicle that reacts to wind or currents reads all three arrays and none may be missing), and zero terrain ranges and tops
        /// (the ground field then reaches 15 m above the water, and aloft, which is the same field, begins there). The array is the plugin's own and live: the plugin changes it in place.
        /// </summary>
        public static PhysicsWindFeed OfOneField(Vector2[] field)
        {
            return new PhysicsWindFeed
            {
                Currents = new Vector2[CELLS],
                Ground = field,
                Aloft = field,
                Ranges = new float[CELLS],
                MaxHeights = new float[CELLS],
            };
        }

        /// <summary>Gives the physics this feed. The scene's physics is the one place a wind goes.</summary>
        public void SendTo(Halcyon.Region.Framework.Scenes.Scene scene)
        {
            if (scene != null && scene.PhysicsScene != null)
                scene.PhysicsScene.SendPhysicsWindData(Currents, Ground, Aloft, Ranges, MaxHeights);
        }
    }
}
