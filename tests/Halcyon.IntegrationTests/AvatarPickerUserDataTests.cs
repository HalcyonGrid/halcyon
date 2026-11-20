using System;
using System.Linq;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The user data layer's name search against the real MySQL (brief 20 session C review): a text with no letter or digit in it is the pattern <c>LIKE '%'</c> in the statement the layer used to build, and
    /// the user server answers whatever the region sends it. Now it finds nothing, and a name still finds its account.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AvatarPickerUserDataTests
    {
        private MySQLUserData m_users;
        private UserProfileData m_profile;

        [OneTimeSetUp]
        public void SetUp()
        {
            m_users = new MySQLUserData();
            m_users.Initialize(HalcyonDatabase.CoreConnectionString);
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            m_profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = "Picker" + tag,
                SurName = "Pickee" + tag,
                PasswordHash = "hash",
                PasswordSalt = "salt",
                HomeLocation = new Vector3(128f, 128f, 30f),
                HomeLookAt = new Vector3(1f, 0f, 0f),
                Created = 1700000000,
            };
            m_users.AddNewUserProfile(m_profile);
        }

        [TestCase("")]
        [TestCase(" ")]
        [TestCase("%")]
        [TestCase("!!")]
        [TestCase("__")]
        [TestCase("éé")]
        [TestCase("- -")]
        public void ATextWithNothingInItThatCanBeSearchedForFindsNothingNotTheFirstHundredAccounts(string query)
        {
            Assert.That(m_users.GeneratePickerResults(UUID.Zero, query), Is.Empty);
        }

        [Test]
        public void AnEmptyWordInFrontOfAWordIsNotAWildcardForTheFirstName()
        {
            // " Pickee..." used to be the first name '%' and the last name "Pickee...%": every first name.
            string last = m_profile.SurName;

            Assert.That(m_users.GeneratePickerResults(UUID.Zero, "!! " + last.Substring(0, 8)).Select(a => a.AvatarID), Does.Contain(m_profile.ID), "the junk word is dropped, the name is searched as one word");
            Assert.That(m_users.GeneratePickerResults(UUID.Zero, "Nobody " + last.Substring(0, 8)), Is.Empty, "a first name that is not this one, with this last name");
        }

        [Test]
        public void ANameFindsItsAccountByFirstAndLastPrefixAndAWildcardTheClientTypedIsNotOne()
        {
            Assert.That(m_users.GeneratePickerResults(UUID.Zero, m_profile.FirstName.Substring(0, 9)).Select(a => a.AvatarID), Does.Contain(m_profile.ID));
            Assert.That(m_users.GeneratePickerResults(UUID.Zero, m_profile.FirstName.Substring(0, 9) + " " + m_profile.SurName.Substring(0, 9)).Select(a => a.AvatarID), Does.Contain(m_profile.ID));
            Assert.That(m_users.GeneratePickerResults(UUID.Zero, "Pic%").Select(a => a.AvatarID), Does.Contain(m_profile.ID), "the percent sign is dropped, as the region's own cleaning does: the prefix is 'Pic'");
        }
    }
}
