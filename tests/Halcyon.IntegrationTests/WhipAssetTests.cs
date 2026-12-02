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
using System.Diagnostics;
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// AssetStore against a real WHIP server: the first time bytes from this code have gone
    /// over a WHIP socket on .NET 11 (ADR assets/0002).
    /// </summary>
    [TestFixture]
    public class WhipAssetTests
    {
        private static AssetStore StoreFor(string assetServerUrl)
        {
            IConfigSource source = new ConfigSource();
            IConfig network = source.AddConfig("Network");
            network.Set("asset_server_url", assetServerUrl);

            // No [Assets] LocalStoragePath: every read and write goes to the server.
            return AssetStore.FromConfig(source);
        }

        private static AssetBase NewAsset(AssetType type = AssetType.Texture)
        {
            AssetBase asset = new AssetBase(UUID.Random(), "whip test asset");
            asset.Description = "made by a test";
            asset.Type = (sbyte)type;
            asset.Data = new byte[2048];
            new Random().NextBytes(asset.Data);
            asset.Metadata.CreationDate = new DateTime(2020, 5, 17, 3, 4, 5, DateTimeKind.Utc);
            return asset;
        }

        private static AssetBase Read(AssetStore store, UUID id)
        {
            return store.GetAsset(id, AssetRequestInfo.InternalRequest());
        }

        private static void Store(AssetStore store, AssetBase asset)
        {
            store.AddAsset(asset, AssetRequestInfo.InternalRequest());
        }

        private static async Task WithLogsOnFailure(Action test)
        {
            try
            {
                test();
            }
            catch
            {
                TestContext.Error.WriteLine("--- WHIP server log ---\n" + await WhipServer.Logs());
                throw;
            }
        }

        [Test]
        public async Task StoredAssetReadsBackWithEveryField()
        {
            await WithLogsOnFailure(() =>
            {
                AssetStore store = StoreFor(WhipServer.Url);
                AssetBase asset = NewAsset();
                asset.Temporary = false;
                asset.Local = false;

                Store(store, asset);
                AssetBase read = Read(store, asset.FullID);

                Assert.That(read, Is.Not.Null);
                Assert.That(read.FullID, Is.EqualTo(asset.FullID));
                Assert.That(read.Name, Is.EqualTo(asset.Name));
                Assert.That(read.Description, Is.EqualTo(asset.Description));
                Assert.That(read.Type, Is.EqualTo(asset.Type));
                Assert.That(read.Local, Is.EqualTo(asset.Local));
                Assert.That(read.Temporary, Is.EqualTo(asset.Temporary));
                Assert.That(read.Data, Is.EqualTo(asset.Data));
                Assert.That(read.Metadata.CreationDate, Is.EqualTo(asset.Metadata.CreationDate));
            });
        }

        [Test]
        public async Task MissingAssetIsNullAndAnswersPromptly()
        {
            await WithLogsOnFailure(() =>
            {
                AssetStore store = StoreFor(WhipServer.Url);

                Stopwatch watch = Stopwatch.StartNew();
                AssetBase read = Read(store, UUID.Random());
                watch.Stop();

                Assert.That(read, Is.Null);
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "A miss must not wait for a timeout.");
            });
        }

        [Test]
        public async Task StoringTheSameAssetTwiceIsNotAnError()
        {
            await WithLogsOnFailure(() =>
            {
                AssetStore store = StoreFor(WhipServer.Url);
                AssetBase asset = NewAsset(AssetType.Sound);

                Store(store, asset);

                Assert.DoesNotThrow(() => Store(store, asset));
                Assert.That(Read(store, asset.FullID), Is.Not.Null);
            });
        }

        /// <summary>
        /// The regression test for the bug the removal of the asset cache was meant to fix: one
        /// simulator misses, another uploads, and the first must see the asset on its next read
        /// rather than five minutes later.
        /// </summary>
        [Test]
        public async Task MissThroughOneStoreIsNotRememberedWhenAnotherStoreWrites()
        {
            await WithLogsOnFailure(() =>
            {
                AssetStore a = StoreFor(WhipServer.Url);
                AssetStore b = StoreFor(WhipServer.Url);
                AssetBase asset = NewAsset();

                Assert.That(Read(a, asset.FullID), Is.Null, "The asset does not exist yet.");

                Store(b, asset);

                AssetBase read = Read(a, asset.FullID);
                Assert.That(read, Is.Not.Null, "The very next read through the first store must find what the second one stored.");
                Assert.That(read.Data, Is.EqualTo(asset.Data));
            });
        }

        [Test]
        public async Task ReadAndWriteServersCanBeNamedSeparately()
        {
            await WithLogsOnFailure(() =>
            {
                string url = "R:" + WhipServer.Url + ",W:" + WhipServer.Url;
                AssetStore store = StoreFor(url);
                AssetBase asset = NewAsset(AssetType.Animation);

                Store(store, asset);

                AssetBase read = Read(store, asset.FullID);
                Assert.That(read, Is.Not.Null);
                Assert.That(read.Data, Is.EqualTo(asset.Data));

                // And a plain store pointed at the same server sees it too.
                Assert.That(Read(StoreFor(WhipServer.Url), asset.FullID), Is.Not.Null);
            });
        }
    }
}
