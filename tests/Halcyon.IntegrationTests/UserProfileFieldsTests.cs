// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Data.MySQL;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A region keeps a copy of each profile for minutes, and the user server writes the same row at log-in and log-off. A profile update wrote
    /// every column from the caller's copy, so a home set in one region came back as the old one when the profile text was saved in another
    /// region whose copy was older. An update now writes only the columns it names.
    /// </summary>
    [TestFixture]
    public class UserProfileFieldsTests
    {
        private MySQLUserData m_users;

        [OneTimeSetUp]
        public void Storage()
        {
            m_users = new MySQLUserData();
            m_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private UserProfileData NewAccount()
        {
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(), FirstName = "Fields", PasswordHash = "hash", PasswordSalt = "salt", HomeRegionX = 1000, HomeRegionY = 1000,
                HomeLocation = new Vector3(128f, 128f, 30f), HomeLookAt = new Vector3(1f, 0f, 0f), Created = 1700000000, AboutText = "before", GodLevel = 0,
            };
            profile.SurName = "Profile" + profile.ID.ToString().Substring(0, 8);
            m_users.AddNewUserProfile(profile);
            return m_users.GetUserByUUID(profile.ID);
        }

        [Test]
        public void AProfileTextSavedFromAnOlderCopyKeepsAHomeAndAGodLevelStoredSince()
        {
            UserProfileData account = NewAccount();
            UserProfileData regionB = m_users.GetUserByUUID(account.ID);   // the second region's copy, read now

            UserProfileData regionA = m_users.GetUserByUUID(account.ID);
            regionA.HomeRegionX = 1001;
            regionA.HomeRegionID = UUID.Random();
            regionA.HomeLocation = new Vector3(10f, 20f, 30f);
            Assert.That(m_users.UpdateUserProfile(regionA, UserProfileFields.Home), Is.True);
            UserProfileData god = m_users.GetUserByUUID(account.ID);
            god.GodLevel = 200;
            m_users.UpdateUserProfile(god, UserProfileFields.All);         // an operator's full write, as a 10.0.0 region's request makes

            regionB.AboutText = "after";
            regionB.Image = UUID.Random();
            Assert.That(m_users.UpdateUserProfile(regionB, UserProfileFields.AboutText | UserProfileFields.Image), Is.True);

            UserProfileData back = m_users.GetUserByUUID(account.ID);
            Assert.That(back.AboutText, Is.EqualTo("after"));
            Assert.That(back.Image, Is.EqualTo(regionB.Image));
            Assert.That(back.HomeRegionID, Is.EqualTo(regionA.HomeRegionID), "the home set in the first region is kept");
            Assert.That(back.HomeRegion, Is.EqualTo(regionA.HomeRegion));
            Assert.That(back.HomeLocation, Is.EqualTo(regionA.HomeLocation));
            Assert.That(back.GodLevel, Is.EqualTo(200), "and so is the god level");
        }

        [Test]
        public void TheRepairOfAHomeRegionIdIsWrittenOnlyWhileTheStoredHomeIsTheOneRepaired()
        {
            UserProfileData account = NewAccount();
            UserProfileData stale = m_users.GetUserByUUID(account.ID);

            UserProfileData moved = m_users.GetUserByUUID(account.ID);
            moved.HomeRegionX = 1002;
            moved.HomeRegionID = UUID.Random();
            m_users.UpdateUserProfile(moved, UserProfileFields.Home);

            stale.HomeRegionID = UUID.Random();                              // a repair of the old home's ID, from the older copy
            m_users.UpdateUserProfile(stale, UserProfileFields.HomeRegionId);
            Assert.That(m_users.GetUserByUUID(account.ID).HomeRegionID, Is.EqualTo(moved.HomeRegionID), "the home set since is not repaired");

            UserProfileData now = m_users.GetUserByUUID(account.ID);
            now.HomeRegionID = UUID.Random();
            m_users.UpdateUserProfile(now, UserProfileFields.HomeRegionId);
            Assert.That(m_users.GetUserByUUID(account.ID).HomeRegionID, Is.EqualTo(now.HomeRegionID), "the current home's ID is repaired");
        }

        [Test]
        public void ALogOffWritesOnlyTheLastLogInTime()
        {
            UserProfileData account = NewAccount();
            UserProfileData atLogIn = m_users.GetUserByUUID(account.ID);

            UserProfileData edited = m_users.GetUserByUUID(account.ID);
            edited.AboutText = "edited while online";
            m_users.UpdateUserProfile(edited, UserProfileFields.AboutText);

            atLogIn.LastLogin = 1800000000;
            m_users.UpdateUserProfile(atLogIn, UserProfileFields.LastLogin);

            UserProfileData back = m_users.GetUserByUUID(account.ID);
            Assert.That(back.LastLogin, Is.EqualTo(1800000000));
            Assert.That(back.AboutText, Is.EqualTo("edited while online"));
        }

    }
}
