using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The default of <c>[Startup] serverside_object_permissions</c> is <b>true</b> (docs/configuration.md, docs/security.md): a configuration that never sets the key enforces permissions. With the key
    /// false the operator has chosen that every server-side check is off (who may change the region environment, estate settings, parcels and inventory included), and the region says so once at start.
    /// </summary>
    [TestFixture]
    public class PermissionsDefaultTests
    {
        private Scene m_scene;
        private readonly UUID m_stranger = UUID.Random();
        private readonly UUID m_estateOwner = UUID.Random();
        private ILandObject m_parcel;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9283, 1000, 1000, UUID.Random(), "Permissions Default Region");
            m_scene.RegionInfo.EstateSettings.EstateOwner = m_estateOwner;
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(new LandData { GlobalID = UUID.Random(), OwnerID = UUID.Random() });
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private void Load(bool? serverSide)
        {
            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            if (serverSide.HasValue)
                startup.Set("serverside_object_permissions", serverSide.Value);
            new PermissionsModule().Initialize(m_scene, source);
        }

        [Test]
        public void AModuleBuiltWithNoKeyEnforcesAStrangerMayNotIssueAnEstateCommand()
        {
            Load(null);

            Assert.That(m_scene.Permissions.CanIssueEstateCommand(m_stranger, false), Is.False);
            Assert.That(m_scene.Permissions.CanIssueEstateCommand(m_estateOwner, false), Is.True, "the estate owner still may");
        }

        [Test]
        public void AModuleBuiltWithNoKeyEnforcesAStrangerMayNotEditAParcel()
        {
            Load(null);

            Assert.That(m_scene.Permissions.CanEditParcel(m_stranger, m_parcel, (GroupPowers)ExtEnvironmentModule.LandEnvironmentPower), Is.False);
            Assert.That(m_scene.Permissions.CanEditParcel(m_parcel.landData.OwnerID, m_parcel, (GroupPowers)ExtEnvironmentModule.LandEnvironmentPower), Is.True, "the owner still may");
        }

        [Test]
        public void WithTheKeyFalseEveryCheckIsOffAndTheRegionSaysSoOnce()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Load(false);

                Assert.That(m_scene.Permissions.CanIssueEstateCommand(m_stranger, false), Is.True, "the operator's explicit choice");
                Assert.That(m_scene.Permissions.CanEditParcel(m_stranger, m_parcel, (GroupPowers)ExtEnvironmentModule.LandEnvironmentPower), Is.True);

                string[] warnings = log.Messages.Where(m => m.Contains("serverside_object_permissions")).ToArray();
                Assert.That(warnings, Has.Length.EqualTo(1), "exactly one warning");
                Assert.That(warnings[0], Does.Contain("environment").And.Contain("estate").And.Contain("parcels").And.Contain("inventory"));
            }
        }

        [Test]
        public void WithTheKeyTrueOrAbsentNothingIsWarnedAbout()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Load(true);
                Load(null);

                Assert.That(log.Messages.Where(m => m.Contains("serverside_object_permissions")), Is.Empty);
            }
        }
    }
}
