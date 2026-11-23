/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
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
using System.IO;
using System.Threading;
using Halcyon.Testing;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;

namespace Halcyon.Region.Tests.CoreModules
{
    [TestFixture]
    public class ArchiverTests
    {
        private readonly IConfigSource m_config = CreateConfig();
        private readonly ManualResetEventSlim m_done = new ManualResetEventSlim(false);
        private Guid m_lastRequestId;
        private string m_lastErrorMessage;
        private Scene m_scene;
        private ArchiverModule m_archiver;
        private SerializerModule m_serializer;
        private TerrainModule m_terrain;

        private static IConfigSource CreateConfig()
        {
            var config = new ConfigSource();
            config.AddConfig("Startup");
            return config;
        }

        [SetUp]
        public void SetUp()
        {
            m_done.Reset();
            m_lastRequestId = Guid.Empty;
            m_lastErrorMessage = null;
            m_scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            InitializeModules();
        }

        private void InitializeModules()
        {
            // The modules a region needs to be archived: terrain and the object serializer.
            m_terrain = new TerrainModule();
            m_terrain.Initialize(m_config);
            m_terrain.AddRegion(m_scene);
            m_serializer = new SerializerModule();
            m_serializer.Initialize(m_scene, m_config);
            m_archiver = new ArchiverModule();
            m_archiver.Initialize(m_scene, m_config);
        }

        [TearDown]
        public void TearDown()
        {
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
        }

        private void SaveCompleted(Guid requestId, string errorMessage)
        {
            m_lastRequestId = requestId;
            m_lastErrorMessage = errorMessage;
            m_done.Set();
        }

        private SceneObjectPart AddPart(Scene scene, string name, UUID ownerId, PrimitiveBaseShape shape,
            Vector3 groupPosition, Quaternion rotationOffset, Vector3 offsetPosition)
        {
            var part = new SceneObjectPart(ownerId, shape, groupPosition, rotationOffset, offsetPosition, false) { Name = name };
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        private static string ObjectFileName(SceneObjectPart part)
        {
            return string.Format(
                "{0}_{1:000}-{2:000}-{3:000}__{4}.xml",
                part.Name,
                Math.Round(part.GroupPosition.X), Math.Round(part.GroupPosition.Y), Math.Round(part.GroupPosition.Z),
                part.UUID);
        }

        /// <summary>
        /// Test saving a V0.2 region archive.
        /// </summary>
        [Test]
        public void TestSaveOarV0p2()
        {
            SceneObjectPart part1 = AddPart(m_scene, "My Little Pony", UUID.Parse("00000000-0000-0000-0000-000000000015"),
                PrimitiveBaseShape.CreateSphere(), new Vector3(10, 20, 30), new Quaternion(20, 30, 40, 50), new Vector3(5, 10, 15));
            SceneObjectPart part2 = AddPart(m_scene, "Action Man", UUID.Parse("00000000-0000-0000-0000-000000000016"),
                PrimitiveBaseShape.CreateCylinder(), new Vector3(90, 80, 70), new Quaternion(60, 70, 80, 90), new Vector3(20, 25, 30));

            var archiveWriteStream = new MemoryStream();
            m_scene.EventManager.OnOarFileSaved += SaveCompleted;

            Guid requestId = new Guid("00000000-0000-0000-0000-808080808080");
            m_archiver.ArchiveRegion(archiveWriteStream, requestId);

            Assert.That(m_done.Wait(20000), Is.True, "The save did not complete");
            Assert.That(m_lastRequestId, Is.EqualTo(requestId));

            var tar = new TarArchiveReader(new MemoryStream(archiveWriteStream.ToArray()));

            bool gotControlFile = false;
            bool gotObject1File = false;
            bool gotObject2File = false;
            string expectedObject1FileName = ObjectFileName(part1);
            string expectedObject2FileName = ObjectFileName(part2);

            string filePath;
            TarArchiveReader.TarEntryType tarEntryType;

            while (tar.ReadEntry(out filePath, out tarEntryType) != null)
            {
                if (ArchiveConstants.CONTROL_FILE_PATH == filePath)
                {
                    gotControlFile = true;
                }
                else if (filePath.StartsWith(ArchiveConstants.OBJECTS_PATH))
                {
                    string fileName = filePath.Remove(0, ArchiveConstants.OBJECTS_PATH.Length);

                    if (fileName.StartsWith(part1.Name))
                    {
                        Assert.That(fileName, Is.EqualTo(expectedObject1FileName));
                        gotObject1File = true;
                    }
                    else if (fileName.StartsWith(part2.Name))
                    {
                        Assert.That(fileName, Is.EqualTo(expectedObject2FileName));
                        gotObject2File = true;
                    }
                }
            }

            Assert.That(gotControlFile, Is.True, "No control file in archive");
            Assert.That(gotObject1File, Is.True, "No object1 file in archive");
            Assert.That(gotObject2File, Is.True, "No object2 file in archive");
        }

        /// <summary>
        /// An archive keeps every character of an object's name and description (handoff brief 62): the tar entry is named by the object's name and the XML holds both texts, and both were written as
        /// ASCII, so every accent, script and emoji came out as a question mark. The objects are saved, removed from the region and loaded back by their ids.
        /// </summary>
        [Test]
        public void AnOarKeepsTheNonAsciiNamesAndDescriptionsOfObjects()
        {
            var parts = new System.Collections.Generic.List<(UnicodeCorpus.Entry Entry, SceneObjectPart Part)>();
            int index = 0;
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                SceneObjectPart part = AddPart(m_scene, entry.Text, UUID.Parse("00000000-0000-0000-0000-000000000015"), PrimitiveBaseShape.CreateSphere(),
                    new Vector3(10 + index, 20, 30), Quaternion.Identity, Vector3.Zero);
                part.Description = entry.Text + " description";
                parts.Add((entry, part));
                index++;
            }

            var archiveWriteStream = new MemoryStream();
            m_scene.EventManager.OnOarFileSaved += SaveCompleted;
            m_archiver.ArchiveRegion(archiveWriteStream, Guid.NewGuid());
            Assert.That(m_done.Wait(20000), Is.True, "The save did not complete");
            Assert.That(m_lastErrorMessage, Is.Null.Or.Empty);

            // The entries are named by the object's name.
            var tar = new TarArchiveReader(new MemoryStream(archiveWriteStream.ToArray()));
            var entries = new System.Collections.Generic.List<string>();
            var objectsOnly = new MemoryStream();
            var rewritten = new TarArchiveWriter(objectsOnly);
            byte[] data;
            while ((data = tar.ReadEntry(out string filePath, out TarArchiveReader.TarEntryType type)) != null)
            {
                if (filePath.StartsWith(ArchiveConstants.OBJECTS_PATH, StringComparison.Ordinal))
                {
                    entries.Add(filePath.Substring(ArchiveConstants.OBJECTS_PATH.Length));
                    rewritten.WriteFile(filePath, data);
                }
                else if (filePath == ArchiveConstants.CONTROL_FILE_PATH)
                {
                    rewritten.WriteFile(filePath, data);
                }
            }

            rewritten.Close();

            foreach ((UnicodeCorpus.Entry entry, SceneObjectPart part) in parts)
                Assert.That(entries, Does.Contain(ObjectFileName(part)), entry.Name + ": the archive entry's name");

            // Removed, then loaded back: the names and descriptions are what they were.
            foreach ((UnicodeCorpus.Entry entry, SceneObjectPart part) in parts)
                m_scene.DeleteSceneObject(part.ParentGroup, false);
            m_done.Reset();
            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(objectsOnly.ToArray()), false, false, null);
            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");
            Assert.That(m_lastErrorMessage, Is.Null);

            foreach ((UnicodeCorpus.Entry entry, SceneObjectPart original) in parts)
            {
                SceneObjectPart loaded = m_scene.GetSceneObjectPart(entry.Text);
                Assert.That(loaded, Is.Not.Null, entry.Name + ": an object of that name is in the region again");
                Assert.That(loaded.Name, Is.EqualTo(entry.Text), entry.Name + ": the name");
                Assert.That(loaded.Description, Is.EqualTo(entry.Text + " description"), entry.Name + ": the description");
            }
        }

        [Test]
        public void AnEntryWithAZeroWidthCharacterInsideTheObjectsFolderNameIsNotAnObject()
        {
            // A culture-sensitive StartsWith("objects/") ignores a zero-width character, so this entry would have been read as an object.
            var archiveWriteStream = new MemoryStream();
            var tar = new TarArchiveWriter(archiveWriteStream);
            tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"2\"/>");

            string name = "hostileobject";
            SceneObjectPart part = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateCylinder(), new Vector3(90, 80, 70), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            string xml = SceneObjectSerializer.ToXml2Format(group, false);
            string hostilePath = ArchiveConstants.OBJECTS_PATH.Insert(4, "\u200B") + ObjectFileName(part);
            tar.WriteFile(hostilePath, xml);
            tar.Close();

            m_scene.DeleteSceneObject(group, false);
            Assert.That(m_scene.GetSceneObjectPart(name), Is.Null);

            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(archiveWriteStream.ToArray()), false, false, null);
            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");

            Assert.That(m_scene.GetSceneObjectPart(name), Is.Null, "an entry that is not in the objects folder is not an object");
        }

        [Test]
        public void AnOarWrittenBeforeNamesWereUtf8WithQuestionMarksForTheTextItLostStillLoads()
        {
            // What the old writer made of an object named "Café": the text is gone and a question mark is in its place, in the entry's name and in the object's XML.
            var archiveWriteStream = new MemoryStream();
            var tar = new TarArchiveWriter(archiveWriteStream);
            tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"2\"/>");

            string name = "Caf?";
            SceneObjectPart part = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateCylinder(), new Vector3(90, 80, 70), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            tar.WriteFile(ArchiveConstants.OBJECTS_PATH + ObjectFileName(part), SceneObjectSerializer.ToXml2Format(group, false));
            tar.Close();

            m_scene.DeleteSceneObject(group, false);
            Assert.That(m_scene.GetSceneObjectPart(name), Is.Null);

            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(archiveWriteStream.ToArray()), false, false, null);
            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");
            Assert.That(m_lastErrorMessage, Is.Null);

            Assert.That(m_scene.GetSceneObjectPart(name), Is.Not.Null, "the object is loaded under the name the file has");
        }

        /// <summary>
        /// Test loading a V0.2 region archive.
        /// </summary>
        [Test]
        public void TestLoadOarV0p2()
        {
            var archiveWriteStream = new MemoryStream();
            var tar = new TarArchiveWriter(archiveWriteStream);

            // Put in a random blank directory to check that this doesn't upset the load process
            tar.WriteDir("ignoreme");

            // Also check that direct entries which will also have a file entry containing that directory doesn't
            // upset load
            tar.WriteDir(ArchiveConstants.TERRAINS_PATH);

            tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"2\"/>");

            string part1Name = "object1";
            Vector3 groupPosition = new Vector3(90, 80, 70);
            Quaternion rotationOffset = new Quaternion(60, 70, 80, 90);
            Vector3 offsetPosition = new Vector3(20, 25, 30);

            // Build the object in a scratch region, serialize it, and load it into the test region.
            SceneObjectPart part1 = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateCylinder(), groupPosition, rotationOffset, offsetPosition, false) { Name = part1Name };
            SceneObjectGroup object1 = new SceneObjectGroup(part1);
            m_scene.AddNewSceneObject(object1, false);

            tar.WriteFile(ArchiveConstants.OBJECTS_PATH + ObjectFileName(part1), SceneObjectSerializer.ToXml2Format(object1, false));
            tar.Close();

            // Remove it, so that finding it after the load proves the archive put it there.
            m_scene.DeleteSceneObject(object1, false);
            Assert.That(m_scene.GetSceneObjectPart(part1Name), Is.Null);

            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(archiveWriteStream.ToArray()), false, false, null);

            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");
            Assert.That(m_lastErrorMessage, Is.Null);

            SceneObjectPart object1PartLoaded = m_scene.GetSceneObjectPart(part1Name);

            Assert.That(object1PartLoaded, Is.Not.Null, "object1 was not loaded");
            Assert.That(object1PartLoaded.Name, Is.EqualTo(part1Name), "object1 names not identical");
            Assert.That(object1PartLoaded.GroupPosition, Is.EqualTo(groupPosition), "object1 group position not equal");
            Assert.That(
                object1PartLoaded.RotationOffset, Is.EqualTo(rotationOffset), "object1 rotation offset not equal");
            Assert.That(
                object1PartLoaded.OffsetPosition, Is.EqualTo(offsetPosition), "object1 offset position not equal");
        }

        /// <summary>
        /// Test merging a V0.2 region archive into an existing scene
        /// </summary>
        [Test]
        public void TestMergeOarV0p2()
        {
            var archiveWriteStream = new MemoryStream();

            string part2Name = "objectMerge";
            Vector3 part2GroupPosition = new Vector3(90, 80, 70);

            // Create an oar file that we can use for the merge
            AddPart(m_scene, part2Name, UUID.Zero, PrimitiveBaseShape.CreateCylinder(),
                part2GroupPosition, new Quaternion(60, 70, 80, 90), new Vector3(20, 25, 30));

            m_scene.EventManager.OnOarFileSaved += SaveCompleted;
            m_archiver.ArchiveRegion(archiveWriteStream);
            Assert.That(m_done.Wait(20000), Is.True, "The save did not complete");

            // A second region with a different object, into which the archive is merged
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
            m_done.Reset();
            m_scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            InitializeModules();

            string part1Name = "objectExisting";
            Vector3 part1GroupPosition = new Vector3(80, 70, 60);
            AddPart(m_scene, part1Name, UUID.Zero, PrimitiveBaseShape.CreateCylinder(),
                part1GroupPosition, new Quaternion(50, 60, 70, 80), new Vector3(15, 20, 25));

            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(archiveWriteStream.ToArray()), true, Guid.Empty, false, false, null);
            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");

            SceneObjectPart object1Existing = m_scene.GetSceneObjectPart(part1Name);
            Assert.That(object1Existing, Is.Not.Null, "object1 was not present after merge");
            Assert.That(object1Existing.GroupPosition, Is.EqualTo(part1GroupPosition), "object1 group position not equal after merge");

            SceneObjectPart object2PartMerged = m_scene.GetSceneObjectPart(part2Name);
            Assert.That(object2PartMerged, Is.Not.Null, "object2 was not present after merge");
            Assert.That(object2PartMerged.GroupPosition, Is.EqualTo(part2GroupPosition), "object2 group position not equal after merge");
        }

        /// <summary>
        /// Issues 92 and 111: an archive made by OpenSim. Its object files carry the physics shape type as an element of the part (Halcyon writes it inside the shape), and a mesh
        /// object is a shape with a mesh sculpt type and the mesh asset's id. The object loaded keeps its mesh and gets the shape type the archive gave it.
        /// </summary>
        [Test]
        public void AnOpenSimArchivesMeshObjectLoadsWithItsMeshAndItsPhysicsShapeType()
        {
            UUID mesh = UUID.Random();
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SculptEntry = true;
            shape.SculptType = (byte)SculptType.Mesh;
            shape.SculptTexture = mesh;
            SceneObjectPart part = new SceneObjectPart(UUID.Zero, shape, new Vector3(90, 80, 70), Quaternion.Identity, Vector3.Zero, false) { Name = "mesh object" };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);

            // as OpenSim writes it: the type on the part, no such element inside the shape
            string xml = SceneObjectSerializer.ToXml2Format(group, false);
            xml = System.Text.RegularExpressions.Regex.Replace(xml, "<PreferredPhysicsShape>[^<]*</PreferredPhysicsShape>", string.Empty);
            int end = xml.IndexOf("</SceneObjectPart>", StringComparison.Ordinal);
            xml = xml.Insert(end, "<PhysicsShapeType>2</PhysicsShapeType>");

            var archive = new MemoryStream();
            var tar = new TarArchiveWriter(archive);
            tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"8\"><assets_included>False</assets_included></archive>");
            tar.WriteFile(ArchiveConstants.OBJECTS_PATH + ObjectFileName(part), xml);
            tar.Close();
            m_scene.DeleteSceneObject(group, false);

            m_scene.EventManager.OnOarFileLoaded += SaveCompleted;
            m_archiver.DearchiveRegion(new MemoryStream(archive.ToArray()), false, false, null);

            Assert.That(m_done.Wait(20000), Is.True, "The load did not complete");
            Assert.That(m_lastErrorMessage, Is.Null);
            SceneObjectPart loaded = m_scene.GetSceneObjectPart("mesh object");
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.Shape.SculptType & 0x3F, Is.EqualTo((int)SculptType.Mesh), "still a mesh");
            Assert.That(loaded.Shape.SculptTexture, Is.EqualTo(mesh), "the same mesh asset");
            Assert.That(loaded.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.ConvexHull), "the type the archive gave it");
        }
    }
}
