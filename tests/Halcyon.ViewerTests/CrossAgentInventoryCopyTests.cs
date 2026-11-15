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
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The UDP CopyInventoryItem packet names the agent to copy from (OldAgentID). A viewer may copy from the library
    /// and from itself, never from another agent: item IDs are not secret (a worn attachment's goes to every viewer
    /// that sees it) and the copy ignored Transfer (handoff brief 29).
    /// </summary>
    [TestFixture]
    public class CrossAgentInventoryCopyTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        // Copy and Modify, no Transfer: a worn copy/no-transfer attachment. Next owner may do anything.
        private const uint CopyNoTransfer = 0x8000 | 0x4000;
        private const uint All = 0x8000 | 0x4000 | 0x2000;

        // An item of the library's textures: copyable by anyone.
        private static readonly UUID s_libraryItem = new UUID("00000000-0000-2222-4444-100000001000");

        private static string Scalar(MySqlConnection connection, string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                foreach ((string name, object value) in parameters)
                    command.Parameters.AddWithValue(name, value);
                return Convert.ToString(command.ExecuteScalar());
            }
        }

        /// <summary>Puts an item in the agent's Objects folder, as a worn attachment is, and returns its item ID and its asset ID.</summary>
        private static (UUID Item, UUID Asset) GiveItem(ViewerAccount owner, uint current, uint next, string name)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                string folder = Scalar(connection, "SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", ("@a", owner.Id.ToString()));
                UUID item = UUID.Random();
                UUID asset = UUID.Random();
                using (MySqlCommand command = new MySqlCommand(
                    "INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                    "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions) " +
                    "VALUES (@asset, 6, @name, '', @next, @current, 6, @owner, @current, 0, 1, @item, @owner, @folder, 0)", connection))
                {
                    command.Parameters.AddWithValue("@asset", asset.ToString());
                    command.Parameters.AddWithValue("@name", name);
                    command.Parameters.AddWithValue("@next", next);
                    command.Parameters.AddWithValue("@current", current);
                    command.Parameters.AddWithValue("@owner", owner.Id.ToString());
                    command.Parameters.AddWithValue("@item", item.ToString());
                    command.Parameters.AddWithValue("@folder", folder);
                    command.ExecuteNonQuery();
                }

                return (item, asset);
            }
        }

        private static string FolderOf(ViewerAccount owner)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                return Scalar(connection, "SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", ("@a", owner.Id.ToString()));
            }
        }

        /// <summary>The number of items of the agent whose asset is the one given.</summary>
        private static long CountOf(ViewerAccount owner, UUID asset)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                return Convert.ToInt64(Scalar(connection, "SELECT COUNT(*) FROM inventoryitems WHERE avatarID = @a AND assetID = @s", ("@a", owner.Id.ToString()), ("@s", asset.ToString())));
            }
        }

        /// <summary>What a viewer sends to copy an item: the source agent and item are the viewer's to name.</summary>
        private static void SendCopy(ViewerSession viewer, UUID sourceAgent, UUID sourceItem, string intoFolder, string name)
        {
            CopyInventoryItemPacket packet = new CopyInventoryItemPacket
            {
                AgentData = new CopyInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                InventoryData = new[]
                {
                    new CopyInventoryItemPacket.InventoryDataBlock
                    {
                        CallbackID = 0,
                        OldAgentID = sourceAgent,
                        OldItemID = sourceItem,
                        NewFolderID = new UUID(intoFolder),
                        NewName = Utils.StringToBytes(name),
                    },
                },
            };
            viewer.Client.Network.SendPacket(packet);
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Waited for " + what + ".\n" + World.Logs());
                await Task.Delay(100);
            }
        }

        [Test]
        public async Task AnAgentCannotCopyAnotherAgentsItemByNamingTheOwnerInTheCopyPacket()
        {
            ViewerAccount victim = await World.CreateAccount();
            ViewerAccount thief = await World.CreateAccount();
            (UUID attachment, UUID attachmentAsset) = GiveItem(victim, CopyNoTransfer, All, "worn hair");
            (UUID own, UUID ownAsset) = GiveItem(thief, CopyNoTransfer, All, "my own hat");

            await using (ViewerSession victimViewer = await ViewerSession.LogIn(World, victim))
            await using (ViewerSession thiefViewer = await ViewerSession.LogIn(World, thief))
            {
                string thiefFolder = FolderOf(thief);

                // The attempt, then a copy of the thief's own item. The region handles one agent's inventory packets in order,
                // so once the second copy exists the first was dealt with.
                SendCopy(thiefViewer, victim.Id, attachment, thiefFolder, "stolen hair");
                SendCopy(thiefViewer, thief.Id, own, thiefFolder, "my own hat copy");
                await WaitFor(() => CountOf(thief, ownAsset) == 2, "the thief's copy of their own item");

                Assert.That(CountOf(thief, attachmentAsset), Is.EqualTo(0), "The victim's copy/no-transfer item was copied into another agent's inventory.");
                Assert.That(CountOf(victim, attachmentAsset), Is.EqualTo(1), "The victim's item is untouched.");
            }
        }

        [Test]
        public async Task AnAgentCanStillCopyAnItemOfTheLibrary()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                // What a viewer does for a library item: the library's owner is not the agent. Its asset ID is in the library file.
                UUID libraryAsset = new UUID("00000000-0000-2222-3333-100000001000");
                SendCopy(viewer, new UUID("11111111-1111-0000-0000-000100bba000"), s_libraryItem, FolderOf(account), "library copy");
                await WaitFor(() => CountOf(account, libraryAsset) == 1, "the copy of the library item");
            }
        }
    }
}
