using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Region archives and linkset data (handoff brief 105 batch S2-1, ADR scripting/0003 point 12): an archive saved by Halcyon carries each object's store in its <c>HalcyonLinksetData</c> element (protected
    /// pairs as their checks) and a load restores it byte for byte; an archive without the element, or with a damaged one, loads the object with an empty store.
    /// </summary>
    [TestFixture]
    public class LinksetDataArchiveTests
    {
        private readonly IConfigSource m_config = CreateConfig();
        private readonly ManualResetEventSlim m_done = new ManualResetEventSlim(false);
        private string m_lastErrorMessage;
        private Scene m_scene;
        private ArchiverModule m_archiver;

        private static IConfigSource CreateConfig()
        {
            var config = new ConfigSource();
            config.AddConfig("Startup");
            return config;
        }

        [SetUp]
        public void SetUp()
        {
            m_scene = NewScene();
        }

        private Scene NewScene()
        {
            m_done.Reset();
            m_lastErrorMessage = null;
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            var terrain = new TerrainModule();
            terrain.Initialize(m_config);
            terrain.AddRegion(scene);
            var serializer = new SerializerModule();
            serializer.Initialize(scene, m_config);
            m_archiver = new ArchiverModule();
            m_archiver.Initialize(scene, m_config);
            scene.EventManager.OnOarFileSaved += SaveCompleted;
            scene.EventManager.OnOarFileLoaded += SaveCompleted;
            return scene;
        }

        [TearDown]
        public void TearDown()
        {
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
        }

        private void SaveCompleted(Guid requestId, string errorMessage)
        {
            m_lastErrorMessage = errorMessage;
            m_done.Set();
        }

        private SceneObjectGroup AddObject(string name, int parts = 1)
        {
            var root = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateBox(), new Vector3(90, 80, 70), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            var group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
                group.AddPart(new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateBox(), new Vector3(91 + i, 80, 70), Quaternion.Identity, Vector3.Zero, false) { Name = name + "." + i });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private byte[] Archive()
        {
            var stream = new MemoryStream();
            m_archiver.ArchiveRegion(stream, Guid.Empty);
            Assert.That(m_done.Wait(20000), Is.True, "The save did not complete");
            Assert.That(string.IsNullOrEmpty(m_lastErrorMessage), Is.True, m_lastErrorMessage);
            return stream.ToArray();
        }

        private void Load(byte[] archive)
        {
            m_done.Reset();
            m_archiver.DearchiveRegion(new MemoryStream(archive), true, Guid.Empty, false, false, null);
            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");
            Assert.That(string.IsNullOrEmpty(m_lastErrorMessage), Is.True, m_lastErrorMessage);
        }

        private void Reload(byte[] archive)
        {
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
            m_scene = NewScene();
            Load(archive);
        }

        [Test]
        public void AnArchiveSavedWithStoresRestoresEachStoreByteForByte()
        {
            SceneObjectGroup plain = AddObject("plain");
            SceneObjectGroup withStore = AddObject("withStore", 3);
            withStore.LinksetData.Write("alpha", "one", out _);
            withStore.LinksetData.Write("é€", "\U0001F600", out _);
            withStore.LinksetData.WriteProtected("secret", "hidden", "pw", out _);
            byte[] store = withStore.LinksetData.ToBytes();
            Assert.That(plain.LinksetData.IsEmpty, Is.True);

            Reload(Archive());

            SceneObjectPart loaded = m_scene.GetSceneObjectPart("withStore");
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.ParentGroup.LinksetData.ToBytes(), Is.EqualTo(store));
            Assert.That(loaded.ParentGroup.LinksetData.ReadProtected("secret", "pw"), Is.EqualTo("hidden"), "a protected pair's check came through, so its pass phrase still opens it");
            Assert.That(loaded.ParentGroup.PartCount, Is.EqualTo(3));
            Assert.That(m_scene.GetSceneObjectPart("plain").ParentGroup.LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void TheArchiveHoldsNoPassPhraseAndNoStoreForAnObjectWithoutOne()
        {
            SceneObjectGroup g = AddObject("withStore");
            g.LinksetData.WriteProtected("secret", "hidden", "hunter2-sentinel", out _);
            AddObject("plain");

            byte[] archive = Archive();

            string text = System.Text.Encoding.Latin1.GetString(archive);
            Assert.That(text, Does.Not.Contain("hunter2-sentinel"));
            Assert.That(Regex.Matches(text, "<HalcyonLinksetData>").Count, Is.EqualTo(1), "only the object with a store has the element");
        }

        private byte[] HandMadeArchive(Func<string, string> change)
        {
            SceneObjectPart part = AddObject("old", 2).RootPart;
            string xml = change(SceneObjectSerializer.ToXml2Format(part.ParentGroup, false));
            string file = string.Format("{0}_{1:000}-{2:000}-{3:000}__{4}.xml", part.Name, Math.Round(part.GroupPosition.X), Math.Round(part.GroupPosition.Y), Math.Round(part.GroupPosition.Z), part.UUID);
            var archive = new MemoryStream();
            var tar = new TarArchiveWriter(archive);
            tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"8\"><assets_included>False</assets_included></archive>");
            tar.WriteFile(ArchiveConstants.OBJECTS_PATH + file, xml);
            tar.Close();
            m_scene.DeleteSceneObject(part.ParentGroup, false);
            return archive.ToArray();
        }

        [Test]
        public void AnOldArchiveWithoutTheElementLoadsWithAnEmptyStore()
        {
            byte[] archive = HandMadeArchive(xml => xml);

            Load(archive);

            SceneObjectPart loaded = m_scene.GetSceneObjectPart("old");
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.ParentGroup.LinksetData.IsEmpty, Is.True);
            Assert.That(loaded.ParentGroup.PartCount, Is.EqualTo(2));
        }

        [Test]
        public void ADamagedElementLoadsTheObjectWithAnEmptyStore()
        {
            byte[] archive = HandMadeArchive(xml => xml.Replace("</SceneObjectGroup>", "<HalcyonLinksetData>AQID</HalcyonLinksetData></SceneObjectGroup>"));

            Load(archive);

            SceneObjectPart loaded = m_scene.GetSceneObjectPart("old");
            Assert.That(loaded, Is.Not.Null, "the object still loads");
            Assert.That(loaded.ParentGroup.LinksetData.IsEmpty, Is.True);
            Assert.That(loaded.ParentGroup.PartCount, Is.EqualTo(2));
        }
    }
}
