/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Security.Cryptography;
using System.Text;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Framework.Communications.Services;
using OpenSim.Client.Linden;
using Halcyon.Data.Inventory.MySQL;

namespace Halcyon.IntegrationTests.OperatorTooling
{
    /// <summary>
    /// Writes an account the way the website toolkit's Register page does (raw SQL into users, agents,
    /// userpreferences and inventoryfolders), then reads it back through the simulator's own
    /// user data layer and logs in through its own login code. A canary, not a guard: ADR 0018.
    ///
    /// The website's password formula, from its GridLib.CodePassword:
    ///     passwordHash = lowercase-hex( md5( lowercase-hex( md5( UTF-8 password ) ) + ":" + passwordSalt ) )
    /// and it always registers with passwordSalt = "" (empty). A viewer sends "$1$" + lowercase-hex(md5(password)),
    /// which is the inner md5; the simulator then does the outer one.
    ///
    /// Brief 13 changes how passwords are stored (ADR 0021). These tests must keep passing unchanged
    /// through that: they are its safety net.
    /// </summary>
    [TestFixture]
    public class WebsiteAccountTests
    {
        private const string NoPass = "NoPass";

        // The simulator's grid-mode login (the base class) and its standalone one both authenticate.
        private static readonly string[] s_services = { "grid", "standalone" };

        /// <summary>Just enough of a login service to call the real AuthenticateUser.</summary>
        private sealed class GridModeLoginService : LoginService
        {
            public GridModeLoginService() : base(null, null, null, null, null) { }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        private static MySQLUserData s_users;

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        // ---- the website's side -------------------------------------------------------------

        /// <summary>GridLib.CodePassword</summary>
        public static string WebsiteHash(string password, string salt)
        {
            return Md5Hex(Md5Hex(password) + ":" + salt);
        }

        private static string Md5Hex(string text)
        {
            return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        internal static void Execute(string sql, params (string Name, object Value)[] parameters)
        {
            using (var connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (var command = new MySqlCommand(sql, connection))
                {
                    foreach (var p in parameters)
                        command.Parameters.AddWithValue(p.Name, p.Value);
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>Register.aspx.vb: the users insert, then agents, userpreferences and the starting folders.</summary>
        internal static UUID RegisterLikeTheWebsite(string first, string last, string password, string email, int godLevel = 0)
        {
            UUID id = UUID.Random();
            const string zero = "00000000-0000-0000-0000-000000000000";

            Execute(
                "INSERT INTO users (UUID,username,lastname,passwordHash,passwordSalt,homeRegion," +
                "homeLocationX,homeLocationY,homeLocationZ,homeLookAtX,homeLookAtY,homeLookAtZ," +
                "created,lastLogin,profileImage,profileFirstImage,WebLoginKey,homeRegionID,iz_level,email," +
                "userInventoryURI,userAssetURI,profileAboutText,profileFirstText" + (godLevel > 0 ? ",godlevel" : "") + ") " +
                "VALUES (@id,@first,@last,@hash,@salt,0,128,128,20,0,0,0,UNIX_TIMESTAMP(),0,@zero,@zero,@zero,@zero,0,@email,'','','',''" +
                (godLevel > 0 ? ",@god" : "") + ")",
                ("@id", id.ToString()), ("@first", first), ("@last", last), ("@hash", WebsiteHash(password, "")), ("@salt", ""),
                ("@zero", zero), ("@email", email), ("@god", godLevel));

            Execute(
                "INSERT INTO agents (UUID,agentIP,agentPort,agentOnline,loginTime,logoutTime,sessionID,secureSessionID," +
                "currentRegion,currentHandle,currentPos,currentLookAt) " +
                "VALUES (@id,'127.0.0.1',0,0,0,0,@s1,@s2,@zero,0,'<128,128,20>','<0,0,0>')",
                ("@id", id.ToString()), ("@s1", Guid.NewGuid().ToString()), ("@s2", Guid.NewGuid().ToString()), ("@zero", zero));

            Execute("INSERT INTO userpreferences (user_id,recv_ims_via_email,listed_in_directory) VALUES (@id,1,1)", ("@id", id.ToString()));

            CreateStartingFolders(id);
            return id;
        }

        // GridLib.CreateInvFolders: name, type, version. The root is type 8, version 13; the rest hang off it.
        private static readonly (string Name, int Type)[] s_startingFolders =
        {
            ("Animations", 20), ("Body Parts", 13), ("Calling Cards", 2), ("Clothing", 5), ("Current Outfit", 46),
            ("Favorites", 23), ("Gestures", 21), ("Landmarks", 3), ("Lost And Found", 16), ("Notecards", 7),
            ("Objects", 6), ("My Outfits", 48), ("Photo Album", 15), ("Scripts", 10), ("Sounds", 1), ("Textures", 0), ("Trash", 14),
        };

        private static void CreateStartingFolders(UUID owner)
        {
            string root = Guid.NewGuid().ToString();
            const string insert = "INSERT INTO inventoryfolders (folderName,type,version,folderID,agentID,parentFolderID) VALUES (@n,@t,@v,@f,@a,@p)";

            Execute(insert, ("@n", "My Inventory"), ("@t", 8), ("@v", 13), ("@f", root), ("@a", owner.ToString()),
                ("@p", "00000000-0000-0000-0000-000000000000"));

            foreach (var folder in s_startingFolders)
                Execute(insert, ("@n", folder.Name), ("@t", folder.Type), ("@v", 1), ("@f", Guid.NewGuid().ToString()),
                    ("@a", owner.ToString()), ("@p", root));
        }

        internal static string UniqueSurname()
        {
            return "Web" + Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        // ---- the simulator's side -----------------------------------------------------------

        private static UserProfileData ReadProfile(string first, string last)
        {
            return s_users.GetUserByName(first, last);
        }

        private static bool CanLogIn(string service, string first, string last, string passwordAsSent)
        {
            UserProfileData profile = ReadProfile(first, last);
            Assert.That(profile, Is.Not.Null, "the simulator cannot read the account the website wrote");

            if (service == "grid")
                return new GridModeLoginService().AuthenticateUser(profile, passwordAsSent);

            var standalone = new LLStandaloneLoginService(null, null, null, null, new NetworkServersInfo(1000, 1000), true, null, null);
            return standalone.AuthenticateUser(profile, passwordAsSent);
        }

        /// <summary>What a stock viewer sends: "$1$" and the md5 of the password.</summary>
        private static string AsViewerSends(string password)
        {
            return "$1$" + Md5Hex(password);
        }

        // ---- tests --------------------------------------------------------------------------

        [Test]
        public void WebsiteHashFormulaIsMd5OfMd5AndSalt()
        {
            // md5("password") = 5f4dcc3b5aa765d61d8327deb882cf99; md5 of that with ":" and an empty salt:
            Assert.That(WebsiteHash("password", ""), Is.EqualTo("481d54e75f53379df619b4576030a101"));
        }

        [Test]
        public void AccountTheWebsiteRegisteredReadsBackThroughTheSimulatorsUserData()
        {
            string last = UniqueSurname();
            UUID id = RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org", godLevel: 250);

            UserProfileData profile = ReadProfile("Webby", last);

            Assert.That(profile, Is.Not.Null);
            Assert.That(profile.ID, Is.EqualTo(id));
            Assert.That(profile.FirstName, Is.EqualTo("Webby"));
            Assert.That(profile.SurName, Is.EqualTo(last));
            Assert.That(profile.Email, Is.EqualTo("webby@example.org"));
            Assert.That(profile.PasswordHash, Is.EqualTo(WebsiteHash("s3cret", "")));
            Assert.That(profile.PasswordSalt, Is.EqualTo(""));
            Assert.That(profile.GodLevel, Is.EqualTo(250), "the website grants the grid owner godlevel 250 this way");
            Assert.That(s_users.GetUserByUUID(id), Is.Not.Null);
        }

        [Test]
        public void WebsiteRegisteredUserCanLogInWithTheirPassword([ValueSource(nameof(s_services))] string service)
        {
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");

            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.True, "viewer form: $1$ + md5");
            Assert.That(CanLogIn(service, "Webby", last, "s3cret"), Is.True, "clear text, as a web login form sends it");
        }

        [Test]
        public void WrongPasswordCannotLogIn([ValueSource(nameof(s_services))] string service)
        {
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");

            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("wrong")), Is.False);
            Assert.That(CanLogIn(service, "Webby", last, "wrong"), Is.False);
            Assert.That(CanLogIn(service, "Webby", last, ""), Is.False);
        }

        [Test]
        public void NoPassAccountCannotLogInWithAnyPassword([ValueSource(nameof(s_services))] string service)
        {
            // The website's "reference account": passwordHash = 'NoPass'.
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");
            Execute("UPDATE users SET passwordHash=@h WHERE username='Webby' AND lastname=@l", ("@h", NoPass), ("@l", last));

            Assert.That(ReadProfile("Webby", last).PasswordHash, Is.EqualTo(NoPass));
            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.False);
            Assert.That(CanLogIn(service, "Webby", last, "s3cret"), Is.False);
            Assert.That(CanLogIn(service, "Webby", last, NoPass), Is.False);
            Assert.That(CanLogIn(service, "Webby", last, ""), Is.False);
        }

        [Test]
        public void NoPassAccountCannotBeEnteredByPresentingTheMarkerAsTheHash([ValueSource(nameof(s_services))] string service)
        {
            // The login code also accepts a password whose "$1$" form equals the stored hash outright
            // (a pass-the-hash clause for web logins, ADR 0021). For a NoPass account that would be
            // the string "NoPass", which a hand-built client could send.
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");
            Execute("UPDATE users SET passwordHash=@h WHERE username='Webby' AND lastname=@l", ("@h", NoPass), ("@l", last));

            Assert.That(CanLogIn(service, "Webby", last, "$1$" + NoPass), Is.False);
        }

        [Test]
        public void BlockedAccountCannotLogInUntilUnblocked([ValueSource(nameof(s_services))] string service)
        {
            // UserForm.aspx.vb "Block Account": passwordSalt = email. The website's "Unblock": passwordSalt = "".
            // The simulator has no notion of "blocked": the salt changes what the hash must be, so the stored
            // hash no longer matches and no password works. The marker's meaning is the website's own.
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");
            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.True);

            Execute("UPDATE users SET passwordSalt=email WHERE username='Webby' AND lastname=@l", ("@l", last));
            Assert.That(ReadProfile("Webby", last).PasswordSalt, Is.EqualTo("webby@example.org"));
            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.False);

            Execute("UPDATE users SET passwordSalt='' WHERE username='Webby' AND lastname=@l", ("@l", last));
            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.True);
        }

        [Test]
        public void PasswordResetByTheWebsiteWorks([ValueSource(nameof(s_services))] string service)
        {
            // ConfirmReset.aspx.vb: update users set passwordHash = CodePassword(new, ""), passwordSalt = "".
            string last = UniqueSurname();
            RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");

            Execute("UPDATE users SET passwordHash=@h, passwordSalt=@s WHERE username='Webby' AND lastname=@l",
                ("@h", WebsiteHash("n3wpass", "")), ("@s", ""), ("@l", last));

            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("n3wpass")), Is.True);
            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("s3cret")), Is.False);

            // A grid that does use a salt: the same formula with that salt.
            Execute("UPDATE users SET passwordHash=@h, passwordSalt=@s WHERE username='Webby' AND lastname=@l",
                ("@h", WebsiteHash("n3wpass", "0123abcd")), ("@s", "0123abcd"), ("@l", last));

            Assert.That(CanLogIn(service, "Webby", last, AsViewerSends("n3wpass")), Is.True);
        }

        [Test]
        public void StartingFoldersTheWebsiteCreatesAreTheAvatarsInventory()
        {
            string last = UniqueSurname();
            UUID id = RegisterLikeTheWebsite("Webby", last, "s3cret", "webby@example.org");

            var inventory = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            List<InventoryFolderBase> skeleton = inventory.GetInventorySkeleton(id);

            Assert.That(skeleton.Count, Is.EqualTo(1 + s_startingFolders.Length));

            InventoryFolderBase root = skeleton[0];
            Assert.That(root.Name, Is.EqualTo("My Inventory"));
            Assert.That(root.ParentID, Is.EqualTo(UUID.Zero));

            foreach (var expected in s_startingFolders)
            {
                InventoryFolderBase folder = skeleton.SingleOrDefault(f => f.Name == expected.Name);
                Assert.That(folder, Is.Not.Null, expected.Name);
                Assert.That(folder.ParentID, Is.EqualTo(root.ID), expected.Name);
                Assert.That((int)folder.Type, Is.EqualTo(expected.Type), expected.Name);
            }

            // Clothing, Current Outfit, My Outfits and Trash are the ones the viewer asks for by type.
            Assert.That(inventory.FindFolderForType(id, (AssetType)5)?.Name, Is.EqualTo("Clothing"));
            Assert.That(inventory.FindFolderForType(id, (AssetType)46)?.Name, Is.EqualTo("Current Outfit"));
            Assert.That(inventory.FindFolderForType(id, (AssetType)14)?.Name, Is.EqualTo("Trash"));
        }
    }
}
