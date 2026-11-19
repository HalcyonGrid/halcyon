using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the region keeps for a viewer after llSetPos of an object (ADR physics/0005, Amendment 2026-11-18): one terse
    /// update, with the new position and no velocity. The viewer is left to show the move; the region does not interpolate.
    /// </summary>
    [TestFixture]
    public sealed class SetPositionUpdateTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void SettingTheGroupPositionOfANonPhysicalObjectSchedulesOneTerseUpdateWithTheNewPositionAndNoVelocity()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                shape.Scale = new Vector3(1f, 1f, 1f);
                Vector3 start = new Vector3(100f, 100f, 40f);
                SceneObjectPart part = new SceneObjectPart(UUID.Random(), shape, start, Quaternion.Identity, Vector3.Zero, false);
                part.Name = "Box";
                SceneObjectGroup group = new SceneObjectGroup(part);
                scene.AddNewSceneObject(group, false);

                int terseBefore = part.TerseUpdateCounter;
                int fullBefore = part.FullUpdateCounter;

                // What llSetPos does for the root part of an unattached object.
                Vector3 target = start + new Vector3(10f, 0f, 0f);
                group.UpdateGroupPosition(target, false);

                Assert.That(part.TerseUpdateCounter, Is.EqualTo(terseBefore + 1), "one terse update is asked for");
                Assert.That(part.FullUpdateCounter, Is.EqualTo(fullBefore), "and no full update");

                // The test scene has no parcels, which the group's own move needs to accept a position; the part's
                // setter is the one it ends in.
                part.SetGroupPosition(target, false, false);

                Vector3 position, velocity, acceleration, angularVelocity;
                Quaternion rotation;
                part.GatherTerseUpdate(out position, out rotation, out velocity, out acceleration, out angularVelocity);
                Assert.That(position, Is.EqualTo(target), "it carries the position the script asked for");
                Assert.That(velocity, Is.EqualTo(Vector3.Zero), "and no velocity, for a prim that is not physical");
                Assert.That(acceleration, Is.EqualTo(Vector3.Zero));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
