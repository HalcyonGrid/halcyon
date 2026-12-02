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
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The inventory skeleton a viewer is given at login (handoff brief 27): the system folders Firestorm 6.6.16
    /// and later can no longer create are the server's to create.
    /// </summary>
    [TestFixture]
    public class InventoryLoginTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly (string Name, int Type)[] s_viewerFolders =
        {
            ("Favorites", 23), ("Current Outfit", 46), ("My Outfits", 48), ("Received Items", 50), ("Settings", 56), ("Materials", 57),
        };

        private static Hashtable[] Skeleton(ViewerSession viewer)
        {
            return ((ArrayList)viewer.LoginResponse["inventory-skeleton"]).Cast<Hashtable>().ToArray();
        }

        [Test]
        public async Task ANewAccountIsGivenTheRootTwentyFoldersAndTheOutfitsFolderIncludingTheSixTheViewerLooksFor()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Hashtable[] folders = Skeleton(viewer);
                string rootId = (string)((Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0])["folder_id"];

                Assert.That(folders.Length, Is.EqualTo(22), "the 21 of the skeleton and the default outfit's folder in My Outfits");
                foreach ((string name, int type) in s_viewerFolders)
                {
                    Hashtable folder = folders.SingleOrDefault(f => (int)f["type_default"] == type);
                    Assert.That(folder, Is.Not.Null, name + " is missing");
                    Assert.That((string)folder["name"], Is.EqualTo(name));
                    Assert.That((string)folder["parent_id"], Is.EqualTo(rootId));
                }
            }
        }

        [Test]
        public async Task AnAccountFromBeforeTheChangeGetsTheSixAtItsNextLoginAndTheLoginAfterThatCreatesNothing()
        {
            ViewerAccount account = await World.CreateAccount();

            // Make it the account a Halcyon of last month made: the root and 14 folders.
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("DELETE FROM inventoryfolders WHERE agentID = @a AND type IN (23,46,48,50,56,57)", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    Assert.That(command.ExecuteNonQuery(), Is.EqualTo(6));
                }
            }

            string[] firstLogin;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Hashtable[] folders = Skeleton(viewer);
                Assert.That(folders.Length, Is.EqualTo(22), "the six were added before the skeleton was read (and the outfit's folder is the 22nd)");
                foreach ((string name, int type) in s_viewerFolders)
                    Assert.That(folders.Count(f => (int)f["type_default"] == type), Is.EqualTo(1), name);
                firstLogin = folders.Select(f => (string)f["folder_id"]).OrderBy(x => x).ToArray();
            }

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                string[] secondLogin = Skeleton(viewer).Select(f => (string)f["folder_id"]).OrderBy(x => x).ToArray();
                Assert.That(secondLogin, Is.EqualTo(firstLogin), "the second login made no new folder");
            }
        }

        [Test]
        public async Task AnAccountWhoseRootWasMovedCanLogInAgainBecauseTheLoginRepairsIt()
        {
            ViewerAccount account = await World.CreateAccount();

            // What a bad folder message did to the account of the issue: the root moved under one of its own folders, so no folder has a zero parent.
            string rootId;
            string objectsId;
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                rootId = Scalar(connection, "SELECT folderID FROM inventoryfolders WHERE agentID = @a AND parentFolderID = '00000000-0000-0000-0000-000000000000'", account);
                objectsId = Scalar(connection, "SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", account);
                using (MySqlCommand command = new MySqlCommand("UPDATE inventoryfolders SET parentFolderID = @p WHERE folderID = @f", connection))
                {
                    command.Parameters.AddWithValue("@p", objectsId);
                    command.Parameters.AddWithValue("@f", rootId);
                    command.ExecuteNonQuery();
                }
            }

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Hashtable[] folders = Skeleton(viewer);
                Assert.That(folders.Length, Is.EqualTo(22), "the 21 of the skeleton and the default outfit's folder in My Outfits");
                Assert.That((string)((Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0])["folder_id"], Is.EqualTo(rootId));
                Hashtable root = folders.Single(f => (string)f["folder_id"] == rootId);
                Assert.That((string)root["parent_id"], Is.EqualTo("00000000-0000-0000-0000-000000000000"));
            }
        }

        private static string Scalar(MySqlConnection connection, string sql, ViewerAccount account)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@a", account.Id.ToString());
                return Convert.ToString(command.ExecuteScalar());
            }
        }
    }
}
