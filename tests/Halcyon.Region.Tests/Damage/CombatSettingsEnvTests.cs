using System.Globalization;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// <c>llGetEnv</c> and the region's combat settings (handoff brief 123 item B6 stage 5, ADR scripting/0010 point 13 and Amendments A5 to A7): the eight names of Second Life and the four <c>hal_</c> names answer their
    /// defaults as text (an unset bound as an empty string) and what a change made, at once, and each answer is a number a script can read back.
    /// </summary>
    [TestFixture]
    public class CombatSettingsEnvTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9341, 1000, 1000, null, null);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [TestCase("allow_damage_adjust", "1")]
        [TestCase("restrict_combat_log", "0")]
        [TestCase("restore_health", "1")]
        [TestCase("invulnerability_time", "0.0")]
        [TestCase("damage_throttle", "0.0")]
        [TestCase("death_action", "0")]
        [TestCase("damage_limit", "0.0")]
        [TestCase("hal_damage_adjust_floor", "")]
        [TestCase("hal_damage_adjust_ceiling", "")]
        [TestCase("hal_heal_throttle", "")]
        [TestCase("hal_impact_damage", "1")]
        public void ARegionWithNoRowAnswersTheDefaultsAsText(string name, string expected)
        {
            Assert.That(m_scene.GetEnv(name), Is.EqualTo(expected));
        }

        [Test]
        public void TheRegenerationRateIsOneSixthByDefaultAndReadsBackAsANumber()
        {
            string text = m_scene.GetEnv("health_regen_rate");

            Assert.That(double.Parse(text, CultureInfo.InvariantCulture), Is.EqualTo(1.0 / 6.0).Within(1e-6), "one point every six seconds");
        }

        [Test]
        public void AChangeIsAnsweredAtOnce()
        {
            m_scene.ChangeCombatSettings(s =>
            {
                s.AllowDamageAdjust = false;
                s.RestrictCombatLog = true;
                s.RestoreHealth = false;
                s.InvulnerabilityTime = 2.5;
                s.DamageThrottle = 30;
                s.HealthRegenRate = 0.25;
                s.DeathAction = 3;
                s.DamageLimit = 75;
                s.DamageAdjustFloor = -20;
                s.DamageAdjustCeiling = 80.5;
                s.HealThrottle = 12;
                s.ImpactDamage = false;
            });

            Assert.That(m_scene.GetEnv("allow_damage_adjust"), Is.EqualTo("0"));
            Assert.That(m_scene.GetEnv("restrict_combat_log"), Is.EqualTo("1"));
            Assert.That(m_scene.GetEnv("restore_health"), Is.EqualTo("0"));
            Assert.That(m_scene.GetEnv("invulnerability_time"), Is.EqualTo("2.5"));
            Assert.That(m_scene.GetEnv("damage_throttle"), Is.EqualTo("30.0"));
            Assert.That(m_scene.GetEnv("health_regen_rate"), Is.EqualTo("0.25"));
            Assert.That(m_scene.GetEnv("death_action"), Is.EqualTo("3"));
            Assert.That(m_scene.GetEnv("damage_limit"), Is.EqualTo("75.0"));
            Assert.That(m_scene.GetEnv("hal_damage_adjust_floor"), Is.EqualTo("-20.0"));
            Assert.That(m_scene.GetEnv("hal_damage_adjust_ceiling"), Is.EqualTo("80.5"));
            Assert.That(m_scene.GetEnv("hal_heal_throttle"), Is.EqualTo("12.0"));
            Assert.That(m_scene.GetEnv("hal_impact_damage"), Is.EqualTo("0"));
        }

        [Test]
        public void AnUnsetBoundIsAnEmptyStringAgainAfterItIsUnset()
        {
            m_scene.ChangeCombatSettings(s => s.DamageAdjustFloor = 5);
            Assert.That(m_scene.GetEnv("hal_damage_adjust_floor"), Is.EqualTo("5.0"));

            m_scene.ChangeCombatSettings(s => s.DamageAdjustFloor = null);

            Assert.That(m_scene.GetEnv("hal_damage_adjust_floor"), Is.EqualTo(string.Empty));
        }

        [Test]
        public void TheNamesAreNotCaseSensitiveAsTheOthersAreNot()
        {
            m_scene.ChangeCombatSettings(s => s.DeathAction = 2);

            Assert.That(m_scene.GetEnv("DEATH_ACTION"), Is.EqualTo("2"));
        }

        [Test]
        public void ANameOfNoSettingStaysEmpty()
        {
            Assert.That(m_scene.GetEnv("hal_no_such_setting"), Is.EqualTo(string.Empty));
        }
    }
}
