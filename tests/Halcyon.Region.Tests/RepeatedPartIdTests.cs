using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Tests.CoreModules;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 89 item 3: an object asset that repeats a part's id is read, not refused. The first part of an id is kept, a later one is dropped, the reader that knows the asset's id says so in one
    /// warning (the asset id and the number of parts dropped), and what is saved is strict (no repeats). The XML here is made by the tests from objects the tests build.
    /// </summary>
    [TestFixture]
    public class RepeatedPartIdTests
    {
        private static readonly Regex ChildInOriginalFormat = new Regex("<Part>.*?</Part>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private static SceneObjectGroup ThreePartObject()
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false) { Name = "root" };
            SceneObjectGroup group = new SceneObjectGroup(root);
            group.AddPart(new SceneObjectPart(root.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(11f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false) { Name = "first child" });
            group.AddPart(new SceneObjectPart(root.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(12f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false) { Name = "second child" });
            return group;
        }

        /// <summary>The object's XML with the first child's block written a second time after the last child, under the same id but another name: a part's id that appears twice.</summary>
        private static string WithARepeatedChild(SceneObjectGroup group, string format, out int expectedPartCount)
        {
            expectedPartCount = group.PartCount;
            string xml = format == "original" ? SceneObjectSerializer.ToOriginalXmlFormat(group, false) : SceneObjectSerializer.ToXml2Format(group, false);
            string block = format == "original"
                ? ChildInOriginalFormat.Match(xml).Value
                : Regex.Matches(xml, "<SceneObjectPart.*?</SceneObjectPart>", RegexOptions.Singleline).Cast<Match>().Skip(1).First().Value;
            string repeated = Regex.Replace(block, "<Name>[^<]*</Name>", "<Name>a later part with the first one's id</Name>");
            Assert.That(repeated, Is.Not.EqualTo(block), "the setup: the repeat has another name");
            return xml.Insert(xml.IndexOf("</OtherParts>", StringComparison.Ordinal), repeated);
        }

        private static SceneObjectGroup Read(string xml, string format)
        {
            return format == "original" ? SceneObjectSerializer.FromOriginalXmlFormat(xml) : SceneObjectSerializer.FromXml2Format(xml);
        }

        [TestCase("original")]
        [TestCase("xml2")]
        public void ARepeatedChildIdKeepsTheFirstPartAndDropsTheLaterOne(string format)
        {
            string xml = WithARepeatedChild(ThreePartObject(), format, out int partCount);

            SceneObjectGroup read = Read(xml, format);

            Assert.That(read, Is.Not.Null, "the object is read, not refused");
            Assert.That(read.PartCount, Is.EqualTo(partCount));
            Assert.That(read.GetParts().Select(p => p.Name).OrderBy(n => n), Is.EqualTo(new[] { "first child", "root", "second child" }), "the first part of the id is the one kept");
            Assert.That(read.RepeatedPartsDropped, Is.EqualTo(1));
        }

        [Test]
        public void APartThatRepeatsTheRootsIdIsDropped()
        {
            SceneObjectGroup group = ThreePartObject();
            string xml = SceneObjectSerializer.ToOriginalXmlFormat(group, false);
            string child = ChildInOriginalFormat.Match(xml).Value;
            string asRoot = Regex.Replace(child, "<UUID><Guid>[^<]*</Guid></UUID>", "<UUID><Guid>" + group.RootPart.UUID + "</Guid></UUID>").Replace(Regex.Match(child, "<Name>[^<]*</Name>").Value, "<Name>imposter</Name>");
            Assert.That(asRoot, Does.Contain(group.RootPart.UUID.ToString()), "the setup: the repeat has the root's id");

            SceneObjectGroup read = SceneObjectSerializer.FromOriginalXmlFormat(xml.Insert(xml.IndexOf("</OtherParts>", StringComparison.Ordinal), asRoot));

            Assert.That(read, Is.Not.Null);
            Assert.That(read.PartCount, Is.EqualTo(3));
            Assert.That(read.GetParts().Any(p => p.Name == "imposter"), Is.False);
            Assert.That(read.RootPart.Name, Is.EqualTo("root"));
            Assert.That(read.RepeatedPartsDropped, Is.EqualTo(1));
        }

        [TestCase("original")]
        [TestCase("xml2")]
        public void AnObjectWithoutRepeatsIsReadAsItWasAndDropsNothing(string format)
        {
            SceneObjectGroup group = ThreePartObject();
            string xml = format == "original" ? SceneObjectSerializer.ToOriginalXmlFormat(group, false) : SceneObjectSerializer.ToXml2Format(group, false);

            SceneObjectGroup read = Read(xml, format);

            Assert.That(read.PartCount, Is.EqualTo(3));
            Assert.That(read.RepeatedPartsDropped, Is.EqualTo(0));
            Assert.That(read.GetParts().OrderBy(p => p.LinkNum).Select(p => p.Name), Is.EqualTo(group.GetParts().OrderBy(p => p.LinkNum).Select(p => p.Name)), "the link order is as written");
        }

        [Test]
        public void WhatIsSavedAfterTheReadHasNoRepeat()
        {
            string xml = WithARepeatedChild(ThreePartObject(), "original", out _);
            SceneObjectGroup read = SceneObjectSerializer.FromOriginalXmlFormat(xml);

            SceneObjectGroup again = SceneObjectSerializer.FromOriginalXmlFormat(SceneObjectSerializer.ToOriginalXmlFormat(read, false));

            Assert.That(again.RepeatedPartsDropped, Is.EqualTo(0), "the saved form is strict");
            Assert.That(again.PartCount, Is.EqualTo(3));
        }

        [Test]
        public void AThoosaObjectThatRepeatsAChildIdIsReadToo()
        {
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(ThreePartObject(), SerializationFlags.None);
            SceneObjectPartSnapshot repeat = snapshot.ChildParts[0];
            snapshot.ChildParts = snapshot.ChildParts.Concat(new[] { repeat }).ToArray();

            SceneObjectGroup read = snapshot.ToSceneObjectGroup();

            Assert.That(read.PartCount, Is.EqualTo(3));
            Assert.That(read.RepeatedPartsDropped, Is.EqualTo(1));
        }

        [Test]
        public void TheWarningNamesTheAssetAndTheCountAndAnObjectWithoutRepeatsGivesNone()
        {
            UUID asset = UUID.Random();
            SceneObjectGroup read = SceneObjectSerializer.FromOriginalXmlFormat(WithARepeatedChild(ThreePartObject(), "original", out _));
            SceneObjectGroup clean = SceneObjectSerializer.FromOriginalXmlFormat(SceneObjectSerializer.ToOriginalXmlFormat(ThreePartObject(), false));

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                SceneObjectSerializer.WarnAboutRepeatedParts(asset, read);
                SceneObjectSerializer.WarnAboutRepeatedParts(UUID.Random(), clean);
                SceneObjectSerializer.WarnAboutRepeatedParts(UUID.Random(), null);

                Assert.That(log.Messages, Is.EqualTo(new[] { "[SERIALIZER]: Object asset " + asset + " repeats a part's id: the first part of each id is kept and 1 later part was dropped." }));
            }
        }

        private static AssetBase ObjectAsset(string xml)
        {
            // the rez and the gatherer read an object asset through the serialization engine the simulator registers at start-up
            ProviderRegistry.Instance.RegisterInterface<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            return new AssetBase { FullID = UUID.Random(), Name = "object", Type = (sbyte)AssetType.Object, Data = System.Text.Encoding.UTF8.GetBytes(xml) };
        }

        [Test]
        public void AnObjectAssetThatRepeatsAPartIdIsRezzedAndWarnedOnceWithItsAssetId()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                AssetBase asset = ObjectAsset(WithARepeatedChild(ThreePartObject(), "original", out _));
                scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
                // the read every rez makes (a prim's content item, an inventory item): the object comes out whole
                InventoryItemBase item = new InventoryItemBase { ID = UUID.Random(), AssetID = asset.FullID, Name = "the object", AssetType = (int)AssetType.Object, InvType = (int)InventoryType.Object, CurrentPermissions = (uint)PermissionMask.All };

                using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
                {
                    SceneObjectGroup rezzed = scene.GetObjectFromItem(item);

                    Assert.That(rezzed, Is.Not.Null);
                    Assert.That(rezzed.PartCount, Is.EqualTo(3));
                    Assert.That(scene.AddNewSceneObject(rezzed, false), Is.True, "and goes into the region");
                    Assert.That(log.Messages.Where(m => m.Contains(asset.FullID.ToString())).ToList(), Has.Count.EqualTo(1), "one warning, with the asset's id");
                    Assert.That(log.Messages.Single(m => m.Contains(asset.FullID.ToString())), Does.Contain("1 later part was dropped"));
                }
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void ASaveGathersTheAssetsOfAnObjectAssetThatRepeatsAPartIdAndWarnsOnceWithItsAssetId()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup inner = ThreePartObject();
                UUID texture = UUID.Random();
                inner.GetParts().First(p => p.Name == "second child").Shape.TextureEntry = new Primitive.TextureEntry(texture).GetBytes();
                AssetBase asset = ObjectAsset(WithARepeatedChild(inner, "original", out _));
                scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
                Dictionary<UUID, int> gathered = new Dictionary<UUID, int>();

                using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
                {
                    new UuidGatherer(scene.CommsManager.AssetCache).GatherAssetUuids(asset.FullID, AssetType.Object, gathered);

                    Assert.That(gathered.ContainsKey(texture), Is.True, "the save finds what the object's parts use");
                    Assert.That(log.Messages.Where(m => m.Contains(asset.FullID.ToString())).ToList(), Has.Count.EqualTo(1));
                }
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
