using System;
using System.Collections.Generic;
using Halcyon.Data;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Currency;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>[Economy] CurrencyAccount</c> as an account's name, against MySQL (handoff brief 118): the name is resolved through the real <c>users</c> table and its collation, so the claims here are the ones a
    /// stand-in cannot make: a name differing in case and a decomposed spelling find the account stored composed, a single-name account is found by its first name, and the unique key on the name columns
    /// leaves a name at most one account. Needs Docker (the grid's MySQL): <b>written for the controller to run, not run by the worker</b>.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyAccountNameIntegrationTests
    {
        private static readonly ConnectionFactory Connections = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString);

        private static UUID NewAccount(string first, string last)
        {
            Halcyon.Data.MySQL.MySQLUserData users = new Halcyon.Data.MySQL.MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(), FirstName = first, SurName = last, PasswordHash = "hash", PasswordSalt = "salt",
                HomeLocation = new Vector3(128f, 128f, 30f), HomeLookAt = new Vector3(1f, 0f, 0f), Created = 1700000000,
            };
            users.AddNewUserProfile(profile);
            return profile.ID;
        }

        private static string Unique()
        {
            return "Fee" + Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private Halcyon.Region.Framework.Scenes.Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = Halcyon.Testing.SceneHelper.CreateFullScene(19122, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            Halcyon.Testing.SceneHelper.TearDownScene(m_scene);
        }

        private AvatarCurrency ModuleFor(string setting)
        {
            Halcyon.Configuration.ConfigSource config = new Halcyon.Configuration.ConfigSource();
            config.AddConfig("Economy").Set("CurrencyAccount", setting);
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, config);
            currency.UseEconomyDatabase(Connections.GetConnection);
            return currency;
        }

        [Test]
        public void ANameIsResolvedThroughTheUsersTableAndItsCollation()
        {
            string first = Unique();
            UUID bank = NewAccount(first, "Bank");

            Assert.That(ModuleFor(first + " Bank").CurrencyAccountID, Is.EqualTo(bank));
            Assert.That(ModuleFor((first + ".bank").ToLowerInvariant()).CurrencyAccountID, Is.EqualTo(bank), "the column's collation ignores case, as a login does");
        }

        [Test]
        public void ASingleNameAccountAndADecomposedUnicodeNameAreFound()
        {
            string single = Unique();
            UUID treasury = NewAccount(single, "Resident");
            Assert.That(ModuleFor(single).CurrencyAccountID, Is.EqualTo(treasury));

            string composed = Unique() + "é";
            UUID cafe = NewAccount(composed, "Resident");
            Assert.That(ModuleFor(composed.Substring(0, composed.Length - 1) + "é").CurrencyAccountID, Is.EqualTo(cafe), "decomposed text finds the composed name");
        }

        [Test]
        public void ANameNoAccountHasIsRefused()
        {
            Assert.That(ModuleFor(Unique() + " Nobody").CurrencyAccountID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TwoAccountsCannotShareANameSoANameFindsAtMostOneAccount()
        {
            // `users` has a unique key (username, lastname) under the columns' own collation (utf8mb4_unicode_520_ci), which ignores case and accents: the second account below is refused by
            // the database (the data layer logs it and goes on), so "a name that two accounts have" cannot be made here, and the name finds the first account. The module's refusal of two
            // rows is only for a database that lost that key (the stand-in tests cover it).
            string first = Unique();
            UUID one = NewAccount(first, "Twin");
            UUID two = NewAccount(first.ToLowerInvariant(), "twin");

            using (ISimpleDB db = Connections.GetConnection())
            {
                var rows = db.QueryWithResults("SELECT UUID FROM users WHERE username = ?first AND lastname = 'TWIN'", new Dictionary<string, object> { { "?first", first } });
                Assert.That(rows.Count, Is.EqualTo(1), "one row for the name under the collation: the unique key refused the other");
                Assert.That(rows[0]["UUID"], Is.EqualTo(one.ToString()).IgnoreCase);
            }

            Assert.That(two, Is.Not.EqualTo(one));
            Assert.That(ModuleFor(first + " Twin").CurrencyAccountID, Is.EqualTo(one));
        }
    }
}
