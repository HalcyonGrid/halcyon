using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.Framework;
using Halcyon.Data;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Adding or removing an estate manager revokes that avatar's admin API tokens (ADR 0019 point 3, review F5): these tests
    /// drive the estate module's access-delta handler (what the viewer's estate tools send) and fail if either hook line is deleted.
    /// Nothing else the handler does may revoke.
    /// </summary>
    [TestFixture]
    public class EstateManagerHookTests
    {
        private sealed class Recorder : IPrincipalInvalidator
        {
            public List<(UUID User, string Reason)> Calls { get; } = new List<(UUID, string)>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                Calls.Add((userId, reason));
                return RevocationOutcome.Applied;
            }
        }

        /// <summary>The test scene's null store has no estate store; the module saves through one, so give it one that keeps nothing.</summary>
        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private Scene m_scene;
        private EstateManagementModule m_module;
        private MockClientAPI m_client;
        private Recorder m_recorder;
        private IPrincipalInvalidator m_before;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9163, 1000, 1000);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            m_module = new EstateManagementModule();
            m_module.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_recorder = new Recorder();
            m_before = PrincipalInvalidation.Current;
            PrincipalInvalidation.Current = m_recorder;
        }

        [TearDown]
        public void TearDown()
        {
            PrincipalInvalidation.Current = m_before;
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>What the viewer's estate tools send, as the module's handler receives it.</summary>
        private void AccessDelta(Constants.EstateAccessDeltaCommands command, UUID user)
        {
            MethodInfo handler = typeof(EstateManagementModule).GetMethod("handleEstateAccessDeltaRequest", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(handler, Is.Not.Null, "the estate module's access-delta handler was renamed: update this test and keep the hook with it");
            handler.Invoke(m_module, new object[] { m_client, UUID.Random(), (int)command | (int)Constants.EstateAccessDeltaCommands.NoReply, user });
        }

        [Test]
        public void AddingAnEstateManagerRevokesThatAvatarsTokens()
        {
            UUID manager = UUID.Random();

            AccessDelta(Constants.EstateAccessDeltaCommands.AddManager, manager);

            Assert.That(m_recorder.Calls, Has.Count.EqualTo(1));
            Assert.That(m_recorder.Calls[0].User, Is.EqualTo(manager));
            Assert.That(m_recorder.Calls[0].Reason, Does.Contain("added as a manager of estate"));
            Assert.That(m_scene.RegionInfo.EstateSettings.IsEstateManager(manager), Is.True, "and the change itself was made, before the hook");
        }

        [Test]
        public void RemovingAnEstateManagerRevokesThatAvatarsTokens()
        {
            UUID manager = UUID.Random();
            AccessDelta(Constants.EstateAccessDeltaCommands.AddManager, manager);
            m_recorder.Calls.Clear();

            AccessDelta(Constants.EstateAccessDeltaCommands.RemoveManager, manager);

            Assert.That(m_recorder.Calls, Has.Count.EqualTo(1));
            Assert.That(m_recorder.Calls[0].User, Is.EqualTo(manager));
            Assert.That(m_recorder.Calls[0].Reason, Does.Contain("removed as a manager of estate"));
            Assert.That(m_scene.RegionInfo.EstateSettings.IsEstateManager(manager), Is.False);
        }

        [Test]
        public void OtherAccessChangesRevokeNothing()
        {
            UUID someone = UUID.Random();

            AccessDelta(Constants.EstateAccessDeltaCommands.AddUserAsAllowed, someone);
            AccessDelta(Constants.EstateAccessDeltaCommands.BanUser, someone);
            AccessDelta(Constants.EstateAccessDeltaCommands.UnbanUser, someone);
            AccessDelta(Constants.EstateAccessDeltaCommands.RemoveUserAsAllowed, someone);

            Assert.That(m_recorder.Calls, Is.Empty);
        }
    }
}
