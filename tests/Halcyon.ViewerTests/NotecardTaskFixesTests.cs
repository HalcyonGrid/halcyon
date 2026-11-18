/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */


using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;
using static Halcyon.IntegrationTests.Viewer.GroupTestKit;
using static Halcyon.IntegrationTests.Viewer.NotecardTaskCapabilityTests;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The fixes the security review of brief 48 stage 3 asked for, in the paths beside the new capability: what a task item's asset transfer will serve, and the
    /// UDP update of a task notecard. Each was red before its fix.
    /// </summary>
    [TestFixture]
    public class NotecardTaskFixesTests
    {
        // ---- 1: the transfer of a task item's asset serves that item's asset and no other ----

        /// <summary>
        /// Mallory may edit a notecard in his own box, and a task script or notecard was served on that alone: the asset ID he named was never compared with the item's,
        /// so he could read any asset by ID (a no-mod script, a no-copy notecard, the asset behind an embedded item). Now only the item's own asset.
        /// </summary>
        [Test]
        public async Task AnEditorOfATaskItemCannotReadAnotherAssetThroughIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount mallory = await World.CreateAccount();
            UUID aliceNote = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("alices secret"), Full, Full, Full);
            byte[] secret = Notecard("Alice's secret text");

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession malloryViewer = await ViewerSession.LogIn(World, mallory))
            {
                UUID secretAsset = await SaveThroughCapability(aliceViewer, aliceNote, secret);
                Primitive box = await RezBox(malloryViewer, mallory);
                UUID ownNote = await CreateTaskNotecard(malloryViewer, box.ID, Unique("mallorys note"));
                UUID ownScript = await CreateTaskScript(malloryViewer, box.ID, Unique("mallorys script"));
                UUID ownNoteAsset = await TaskAsset(malloryViewer, box.ID, ownNote);
                UUID ownScriptAsset = await TaskAsset(malloryViewer, box.ID, ownScript);

                (int control, int size) = await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownNote, ownNoteAsset, AssetType.Notecard);
                Assert.That(control, Is.EqualTo(0), "his own notecard's own asset is served (control)");
                Assert.That(size, Is.GreaterThan(0));
                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownScript, ownScriptAsset, AssetType.LSLText)).Status, Is.EqualTo(0), "and his script's (control)");

                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownNote, secretAsset, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "another asset by his notecard item");
                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownScript, secretAsset, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "another asset by his script item");
            }
        }

        /// <summary>
        /// A member of the group that owns an object edits its items, but <c>RequestTaskInventory</c> tells only the item's owner its asset ID, so the viewer asks for the
        /// asset with a zero ID (it had no way to open a group's notecard). The region answers with the item's own asset, for an editor only.
        /// </summary>
        [Test]
        public async Task AGroupEditorOfAGroupOwnedItemOpensItWithTheZeroAssetIdTheViewerHas()
        {
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await NewResident("Bob", false))
            await using (Resident carol = await NewResident("Carol", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: true, groupMask: PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move);

                (int status, int size) = await FetchInventoryAsset(bob.Session, group, box.ID, note, UUID.Zero, AssetType.Notecard);
                Assert.That(status, Is.EqualTo(0), "the editor gets the notecard though the viewer was told no asset ID");
                Assert.That(size, Is.GreaterThan(0));

                Assert.That((await FetchInventoryAsset(carol.Session, group, box.ID, note, UUID.Zero, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "a stranger gets nothing for a zero ID either");
            }
        }
    }
}
