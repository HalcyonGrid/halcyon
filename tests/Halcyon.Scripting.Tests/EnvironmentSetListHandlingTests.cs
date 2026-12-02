using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// How <c>llSetEnvironment</c> hands the script's list to the region (docs/environment.md "llSetEnvironment", review): <b>the list is not copied</b>, so a list of the longest list the VM allows (128 KiB of script memory is about sixteen thousand numbers) costs the call nothing
    /// before the region's checks (where, who, throttle) have had their say, and the 512-item limit stays where it was, after them: a refusal of a huge list is the same answer as any other refusal until the
    /// permission has passed, so the length of a list is no oracle for a script that may not change the environment.
    /// </summary>
    [TestFixture]
    public class EnvironmentSetListHandlingTests
    {
        private Scene world;
        private MockScriptEngine engine;
        private IExtEnvironment environment;

        [SetUp]
        public void Setup()
        {
            ConfigSource configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(9296, 1000, 1000);
            environment = Substitute.For<IExtEnvironment>();
            world.RegisterModuleInterface<IExtEnvironment>(environment);
            engine = new MockScriptEngine(world, configSource);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private LSLSystemAPI Api()
        {
            SceneObjectPart sop = SceneUtil.RandomSOP("Root", 1);
            sop.OwnerID = UUID.Random();
            new SceneObjectGroup(sop);
            return new LSLSystemAPI(engine, sop, sop.LocalId, UUID.Random());
        }

        [Test]
        public void AVeryLongListIsHandedOnAsItIsWithoutACopy()
        {
            object[] items = new object[16_000];
            for (int i = 0; i < items.Length; i++)
                items[i] = i % 2 == 0 ? (object)EnvironmentRule.SKY_GAMMA : 1f;
            LSLList list = new LSLList(items);
            IReadOnlyList<object> received = null;
            environment.SetEnvironment(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<Vector3>(), Arg.Do<IReadOnlyList<object>>(r => received = r), Arg.Any<System.Func<string, UUID?>>(), out Arg.Any<string>())
                .Returns(c => { c[5] = "no"; return EnvironmentStatus.NoPermissions; });

            int status = Api().llSetEnvironment(new Vector3(-1, -1, 0), list);

            Assert.That(status, Is.EqualTo(EnvironmentStatus.NoPermissions), "the region's answer is the script's");
            Assert.That(received, Is.SameAs(list.Data), "the region reads the list the script made; a copy of the longest list the VM allows (128 KiB of script memory is about sixteen thousand numbers) is a cost a stranger's script must not be able to impose");
            Assert.That(received.Count, Is.EqualTo(16_000));
        }

        [Test]
        public void AnEmptyListIsHandedOnToo()
        {
            IReadOnlyList<object> received = null;
            environment.SetEnvironment(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<Vector3>(), Arg.Do<IReadOnlyList<object>>(r => received = r), Arg.Any<System.Func<string, UUID?>>(), out Arg.Any<string>())
                .Returns(c => { c[5] = null; return EnvironmentStatus.Ok; });

            Assert.That(Api().llSetEnvironment(new Vector3(-1, -1, 0), new LSLList()), Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(received, Is.Empty);
        }
    }
}
