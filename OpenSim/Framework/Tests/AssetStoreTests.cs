/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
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
using Chattel;
using InWorldz.Data.Assets.Stratus;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// AssetStore against Chattel's local storage: real reads and writes, no asset server.
    /// The behaviours that matter are that nothing is remembered between calls (no cache of
    /// hits or of misses) and that the access rules still apply.
    /// </summary>
    [TestFixture]
    public class AssetStoreTests
    {
        private string m_directory;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-assetstore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private AssetStore NewStore()
        {
            return new AssetStore(new ChattelConfiguration(m_directory));
        }

        private static AssetBase NewAsset(AssetType type)
        {
            AssetBase asset = new AssetBase(UUID.Random(), "test asset");
            asset.Description = "made by a test";
            asset.Type = (sbyte)type;
            asset.Data = new byte[] { 1, 2, 3, 4, 5 };
            return asset;
        }

        [Test]
        public void StoredAssetReadsBackUnchanged()
        {
            AssetStore store = NewStore();
            AssetBase asset = NewAsset(AssetType.Texture);

            store.AddAsset(asset, AssetRequestInfo.InternalRequest());
            AssetBase read = store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest());

            Assert.IsNotNull(read);
            Assert.AreEqual(asset.FullID, read.FullID);
            Assert.AreEqual(asset.Name, read.Name);
            Assert.AreEqual(asset.Description, read.Description);
            Assert.AreEqual(asset.Type, read.Type);
            CollectionAssert.AreEqual(asset.Data, read.Data);
        }

        [Test]
        public void MissingAssetIsNullAndNotRemembered()
        {
            AssetBase asset = NewAsset(AssetType.Sound);
            AssetStore reader = NewStore();

            Assert.IsNull(reader.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()));

            // The asset arrives through a different store instance, as it would when another
            // simulator uploads it. The first instance must see it on the very next read: the
            // old asset cache remembered the miss for five minutes.
            NewStore().AddAsset(asset, AssetRequestInfo.InternalRequest());

            Assert.IsNotNull(reader.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()));
        }

        [Test]
        public void StoringTheSameAssetTwiceIsNotAnError()
        {
            AssetStore store = NewStore();
            AssetBase asset = NewAsset(AssetType.Texture);

            store.AddAsset(asset, AssetRequestInfo.InternalRequest());

            Assert.DoesNotThrow(() => store.AddAsset(asset, AssetRequestInfo.InternalRequest()));
        }

        [Test]
        public void CallbackFetchDeliversTheAsset()
        {
            AssetStore store = NewStore();
            AssetBase asset = NewAsset(AssetType.Animation);
            store.AddAsset(asset, AssetRequestInfo.InternalRequest());

            AssetBase delivered = null;
            int calls = 0;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                store.GetAsset(asset.FullID, delegate(UUID id, AssetBase a) { delivered = a; Interlocked.Increment(ref calls); done.Set(); },
                    AssetRequestInfo.InternalRequest());

                Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(10)), "callback was not invoked");
            }

            Assert.AreEqual(1, calls);
            Assert.IsNotNull(delivered);
            Assert.AreEqual(asset.FullID, delivered.FullID);
        }

        [Test]
        public void CallbackFetchOfMissingAssetDeliversNullOnce()
        {
            AssetStore store = NewStore();

            AssetBase delivered = NewAsset(AssetType.Texture);
            int calls = 0;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                store.GetAsset(UUID.Random(), delegate(UUID id, AssetBase a) { delivered = a; Interlocked.Increment(ref calls); done.Set(); },
                    AssetRequestInfo.InternalRequest());

                Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(10)), "callback was not invoked");
            }

            Thread.Sleep(100);
            Assert.AreEqual(1, calls);
            Assert.IsNull(delivered);
        }

        [Test]
        public void ObjectAssetsAreNotHandedToNetworkRequests()
        {
            AssetStore store = NewStore();
            AssetBase asset = NewAsset(AssetType.Object);
            store.AddAsset(asset, AssetRequestInfo.InternalRequest());

            Assert.IsNotNull(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()));
            Assert.IsNull(store.GetAsset(asset.FullID, AssetRequestInfo.GenericNetRequest()));
        }

        [Test]
        public void ObjectAssetsCannotBeStoredByNetworkRequests()
        {
            AssetStore store = NewStore();

            Assert.Throws<NotSupportedException>(() => store.AddAsset(NewAsset(AssetType.Object), AssetRequestInfo.GenericNetRequest()));
        }

        [Test]
        public void ConfigurationWithoutAnyStorageIsRejected()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Network");

            Assert.Throws<Exception>(() => AssetStore.FromConfig(source));
        }

        [Test]
        public void ConfigurationWithLocalStorageOnlyWorks()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Assets").Set("LocalStoragePath", m_directory);

            AssetStore store = AssetStore.FromConfig(source);
            AssetBase asset = NewAsset(AssetType.Texture);
            store.AddAsset(asset, AssetRequestInfo.InternalRequest());

            Assert.IsNotNull(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()));
        }

        [TestCase("", 0)]
        [TestCase("   ", 0)]
        [TestCase("temporary", 1)]
        [TestCase("Local", 1)]
        [TestCase("local, temporary", 2)]
        [TestCase("local+temporary", 1)]
        [TestCase(" Local + Temporary ,", 1)]
        public void UploadExclusionsAreParsedOneFilterPerItem(string text, int count)
        {
            Assert.AreEqual(count, AssetStore.ParseUploadExclusions(text).Count);
        }

        [Test]
        public void UploadExclusionFiltersMatchTheNamedFlags()
        {
            StratusAsset local = new StratusAsset { Id = Guid.NewGuid(), Local = true };
            StratusAsset temp = new StratusAsset { Id = Guid.NewGuid(), Temporary = true };
            StratusAsset both = new StratusAsset { Id = Guid.NewGuid(), Local = true, Temporary = true };

            Assert.IsTrue(AssetStore.ParseUploadExclusions("temporary")[0].MatchAsset(temp));
            Assert.IsFalse(AssetStore.ParseUploadExclusions("temporary")[0].MatchAsset(local));
            Assert.IsTrue(AssetStore.ParseUploadExclusions("local+temporary")[0].MatchAsset(both));
            Assert.IsFalse(AssetStore.ParseUploadExclusions("local+temporary")[0].MatchAsset(local));
        }

        [TestCase("baked")]
        [TestCase("local+nonsense")]
        public void AnUnknownUploadExclusionIsRejected(string text)
        {
            Assert.Throws<Exception>(() => AssetStore.ParseUploadExclusions(text));
        }

        [Test]
        public void ExcludingAssetsFromTheAssetServerNeedsLocalStorage()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Network").Set("asset_server_url", "whip://secret@localhost:32700");
            source.AddConfig("Assets").Set("NotSentToAssetServer", "temporary");

            Exception e = Assert.Throws<Exception>(() => AssetStore.FromConfig(source));
            StringAssert.Contains("LocalStoragePath", e.Message);
        }

        [Test]
        public void MalformedServerUrlIsRejected()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Network").Set("asset_server_url", "http://example.invalid/");

            Assert.Throws<Exception>(() => AssetStore.FromConfig(source));
        }
    }
}
