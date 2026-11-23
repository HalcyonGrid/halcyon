using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Issue #62 and the finding of the crossing measurements that a login restored one of ten worn attachments: objects the avatar attached from the world (an ObjectAttach, "Attach To" on a rezzed
    /// object, which is what the crossing harness does) are worn again after a log out and in. The worn list is saved by the region a few seconds after a change; the region saved it only for
    /// an attachment worn from the inventory, so an object attached from the world was worn again only if something else had saved the list after it.
    /// </summary>
    [TestFixture]
    public class WornAttachmentsLoginTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly AttachmentPoint[] Points =
        {
            AttachmentPoint.Chest, AttachmentPoint.Skull, AttachmentPoint.LeftShoulder, AttachmentPoint.RightShoulder, AttachmentPoint.LeftHand, AttachmentPoint.RightHand,
        };

        private static int Worn(ViewerSession viewer)
        {
            GridClient client = viewer.Client;
            return client.Network.CurrentSim.ObjectsPrimitives.Values.Count(p => p.ParentID == client.Self.LocalID);
        }

        private static async Task<Primitive> RezBox(ViewerSession viewer, HashSet<UUID> known)
        {
            GridClient client = viewer.Client;
            Primitive found = null;
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (known)
                {
                    if (found == null && e.Prim.ParentID == 0 && !known.Contains(e.Prim.ID) && (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0)
                        found = e.Prim;
                }
            };
            client.Objects.ObjectUpdate += handler;
            try
            {
                client.Objects.AddPrim(client.Network.CurrentSim, RegionTests.Box(), UUID.Zero, client.Self.SimPosition + new Vector3(0, 0, 2), new Vector3(0.3f, 0.3f, 0.3f), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (known) return found != null; }, "the rezzed box to be sent to the viewer");
                lock (known)
                {
                    known.Add(found.ID);
                    return found;
                }
            }
            finally
            {
                client.Objects.ObjectUpdate -= handler;
            }
        }

        [Test]
        public async Task ObjectsAttachedFromTheWorldAreWornAgainAtTheNextLogin()
        {
            const int count = 5;
            ViewerAccount account = await World.CreateAccount();
            HashSet<UUID> known = new HashSet<UUID>();

            await using (GodRezObjectTests.Visitor first = await GodRezObjectTests.Visitor.Enter(account, null))
            {
                GridClient client = first.Viewer.Client;
                for (int i = 0; i < count; i++)
                {
                    Primitive box = await RezBox(first.Viewer, known);
                    Simulator sim = client.Network.CurrentSim;
                    // the 0x80 bit of the attachment point is the viewer's "add"
                    client.Objects.AttachObject(sim, box.LocalID, (AttachmentPoint)((byte)Points[i] | 0x80), Quaternion.Identity);
                    await LoginTests.WaitFor(() => Worn(first.Viewer) >= i + 1, "attachment " + (i + 1) + " to be worn", 40);
                }

                Assert.That(Worn(first.Viewer), Is.EqualTo(count), "the setup: all are worn in this session");
                // the region saves the list a few seconds after the last change; the avatar logs out before most sessions would stop
                await Task.Delay(1000);
            }

            // the log out has saved the objects; the next login rezzes what the worn list holds
            await Task.Delay(5000);
            await using (GodRezObjectTests.Visitor second = await GodRezObjectTests.Visitor.Enter(account, null))
            {
                await Task.Delay(8000);
                Assert.That(Worn(second.Viewer), Is.EqualTo(count), "every attachment worn at the log out is worn at the next login");
            }
        }
    }
}
