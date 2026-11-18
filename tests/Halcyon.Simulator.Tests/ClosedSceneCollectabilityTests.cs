using System;
using System.Runtime.CompilerServices;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// A region closed in a running process (brief 43 stage 2, H11) must not stay in memory: after the scene is closed and every reference the test holds is dropped, a garbage collection
    /// frees it. The resident memory of a process that takes a region offline and online again grew about 8 MB per cycle; this holds a <see cref="WeakReference"/> to the closed scene to see
    /// whether the scene itself is what is kept (and, if not, what is: see ADR 0037, "Stage 2 as built").
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ClosedSceneCollectabilityTests
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CloseAScene(bool withObjects)
        {
            SceneManager scenes = new SceneManager();
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1700, 1700, UUID.Random(), "Collectable");
            scenes.Add(scene);
            if (withObjects)
            {
                for (int i = 0; i < 20; i++)
                {
                    SceneObjectPart part = SceneUtil.RandomSOP("o" + i, (uint)(100 + i));
                    part.OwnerID = UUID.Random();
                    scene.AddNewSceneObject(new SceneObjectGroup(part), false);
                }
            }

            WeakReference weak = new WeakReference(scene);
            scenes.CloseScene(scene);
            SceneHelper.TearDownScene(scene);
            return weak;
        }

        private static ushort FreePort()
        {
            System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static bool Collected(WeakReference weak)
        {
            for (int i = 0; i < 10 && weak.IsAlive; i++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                System.Threading.Thread.Sleep(200);
            }
            return !weak.IsAlive;
        }

        [Test]
        public void AClosedSceneWithObjectsIsGarbageCollectable()
        {
            WeakReference weak = CloseAScene(withObjects: true);

            Assert.That(Collected(weak), Is.True, "something still holds the closed scene (a static event, a timer, a thread, a module that kept it)");
        }

        [Test]
        public void AClosedSceneWithNoObjectsIsGarbageCollectable()
        {
            WeakReference weak = CloseAScene(withObjects: false);

            Assert.That(Collected(weak), Is.True);
        }
    }
}
