using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A region's combat settings survive a store and a load (handoff brief 123 item B6 stage 2, region database upgrade 8, ADR scripting/0010 points 2 and 13 and Amendments A5 to A7): no row means the
    /// defaults and the switch off, a row holds the thirteen values (the three of <c>hal_</c> settings that can be unset as NULL), a store replaces the whole row, and the other regions' rows are left alone.
    /// </summary>
    [TestFixture]
    public class RegionCombatStoreTests
    {
        private MySQLDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            m_store.Dispose();
        }

        private static void Execute(string sql, params (string, object)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static RegionCombatSettings Sample()
        {
            return new RegionCombatSettings
            {
                EntireRegionDamage = true,
                AllowDamageAdjust = false,
                RestrictCombatLog = true,
                RestoreHealth = false,
                InvulnerabilityTime = 12.5,
                DamageThrottle = 30,
                HealthRegenRate = 2.25,
                DeathAction = 2,
                DamageLimit = 75,
                DamageAdjustFloor = -20,
                DamageAdjustCeiling = 80.5,
                HealThrottle = 15,
                ImpactDamage = false,
            };
        }

        [Test]
        public void NoRowIsNull()
        {
            Assert.That(m_store.LoadRegionCombat(UUID.Random()), Is.Null, "no row: the caller uses the defaults and the switch off");
        }

        [Test]
        public void AllThirteenValuesRoundTrip()
        {
            UUID region = UUID.Random();

            m_store.StoreRegionCombat(region, Sample());
            RegionCombatSettings back = m_store.LoadRegionCombat(region);

            Assert.That(back, Is.Not.Null);
            Assert.That(back.EntireRegionDamage, Is.True);
            Assert.That(back.AllowDamageAdjust, Is.False);
            Assert.That(back.RestrictCombatLog, Is.True);
            Assert.That(back.RestoreHealth, Is.False);
            Assert.That(back.InvulnerabilityTime, Is.EqualTo(12.5));
            Assert.That(back.DamageThrottle, Is.EqualTo(30));
            Assert.That(back.HealthRegenRate, Is.EqualTo(2.25));
            Assert.That(back.DeathAction, Is.EqualTo(2));
            Assert.That(back.DamageLimit, Is.EqualTo(75));
            Assert.That(back.DamageAdjustFloor, Is.EqualTo(-20));
            Assert.That(back.DamageAdjustCeiling, Is.EqualTo(80.5));
            Assert.That(back.HealThrottle, Is.EqualTo(15));
            Assert.That(back.ImpactDamage, Is.False);
        }

        [Test]
        public void TheDefaultsRoundTripAsTheDefaultsAndTheUnsetOnesStayUnset()
        {
            UUID region = UUID.Random();

            m_store.StoreRegionCombat(region, new RegionCombatSettings());
            RegionCombatSettings back = m_store.LoadRegionCombat(region);

            Assert.That(back.EntireRegionDamage, Is.False);
            Assert.That(back.AllowDamageAdjust, Is.True);
            Assert.That(back.RestoreHealth, Is.True);
            Assert.That(back.HealthRegenRate, Is.EqualTo(RegionCombatSettings.DefaultHealthRegenRate).Within(1e-12));
            Assert.That(back.DamageAdjustFloor, Is.Null);
            Assert.That(back.DamageAdjustCeiling, Is.Null);
            Assert.That(back.HealThrottle, Is.Null);
            Assert.That(back.ImpactDamage, Is.True);
        }

        [Test]
        public void AStoreReplacesTheWholeRowAndAnUnsetValueClearsAStoredOne()
        {
            UUID region = UUID.Random();
            m_store.StoreRegionCombat(region, Sample());

            RegionCombatSettings second = new RegionCombatSettings { EntireRegionDamage = true };
            m_store.StoreRegionCombat(region, second);
            RegionCombatSettings back = m_store.LoadRegionCombat(region);

            Assert.That(back.EntireRegionDamage, Is.True);
            Assert.That(back.DamageAdjustFloor, Is.Null, "the floor of the first store is gone");
            Assert.That(back.HealThrottle, Is.Null);
            Assert.That(back.DeathAction, Is.EqualTo(0));
            Assert.That(back.ImpactDamage, Is.True);
        }

        [Test]
        public void OnlyThatRegionsRowChanges()
        {
            UUID region = UUID.Random();
            UUID other = UUID.Random();
            m_store.StoreRegionCombat(other, Sample());

            m_store.StoreRegionCombat(region, new RegionCombatSettings { DeathAction = 3 });

            Assert.That(m_store.LoadRegionCombat(other).DeathAction, Is.EqualTo(2));
            Assert.That(m_store.LoadRegionCombat(region).DeathAction, Is.EqualTo(3));
        }

        [Test]
        public void TheTimeOfTheChangeIsKept()
        {
            UUID region = UUID.Random();
            m_store.StoreRegionCombat(region, Sample());

            Execute("UPDATE regioncombat SET updated = 0 WHERE region_id = @id", ("@id", region.ToString()));
            m_store.StoreRegionCombat(region, Sample());

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT updated FROM regioncombat WHERE region_id = @id";
                    command.Parameters.AddWithValue("@id", region.ToString());
                    Assert.That(System.Convert.ToInt64(command.ExecuteScalar()), Is.GreaterThan(0), "a store writes the time of the change, in seconds");
                }
            }
        }

        [Test]
        public void StoringCombatSettingsNeverTouchesTheLegacyRegionSettings()
        {
            UUID region = UUID.Random();
            RegionSettings settings = m_store.LoadRegionSettings(region);
            settings.AllowDamage = true;
            m_store.StoreRegionSettings(settings);

            m_store.StoreRegionCombat(region, new RegionCombatSettings { EntireRegionDamage = false });

            Assert.That(m_store.LoadRegionSettings(region).AllowDamage, Is.True, "the old setting is the old column: the new switch is its own row");
        }
    }
}
