// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The UDP texture path serves bakes only (docs/legacy-viewer-paths.md item 1, brief 19a): <see cref="Scene.IsServableBake"/> says yes to an ID in one of the eleven bake slots of the current
    /// appearance of any presence in the scene, root or child, to an ID an agent now in the scene uploaded through <c>UploadBakedTexture</c> (the last 22) or was told by the bake cache, and no to
    /// everything else, whether or not the asset store holds it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ServableBakeTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>A presence whose appearance holds <paramref name="texture"/> in entry <paramref name="slot"/> and the default avatar texture everywhere else.</summary>
        private UUID Present(bool child, int slot, UUID texture)
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = (uint)(900 + m_scene.SceneContents.GetRootAgentCount() + m_scene.SceneContents.GetChildAgentCount()), IsChildAgent = child };
            AvatarAppearance appearance = new AvatarAppearance(id);
            appearance.Texture = new Primitive.TextureEntry(AppearanceManager.DEFAULT_AVATAR_TEXTURE);
            appearance.Texture.CreateFace((uint)slot).TextureID = texture;
            presence.Appearance = appearance;
            m_scene.SceneContents.AddScenePresence(presence);
            return id;
        }

        [Test]
        public void ABakeInTheAppearanceOfARootPresenceIsServable()
        {
            UUID bake = UUID.Random();
            Present(child: false, slot: 8, texture: bake);

            Assert.That(m_scene.IsServableBake(bake), Is.True);
        }

        [Test]
        public void ABakeInTheAppearanceOfAChildPresenceIsServable()
        {
            UUID bake = UUID.Random();
            Present(child: true, slot: 11, texture: bake);

            Assert.That(m_scene.IsServableBake(bake), Is.True);
        }

        [Test]
        public void EveryOneOfTheElevenBakeSlotsCountsBakesOnMeshIncluded()
        {
            foreach (byte slot in AvatarAppearance.BAKE_INDICES)
            {
                UUID bake = UUID.Random();
                Present(child: false, slot: slot, texture: bake);

                Assert.That(m_scene.IsServableBake(bake), Is.True, "slot " + slot);
            }
            Assert.That(AvatarAppearance.BAKE_INDICES, Has.Length.EqualTo(11));
        }

        [Test]
        public void AnIdThatSitsOnlyInANonBakeFaceSlotIsNotServable()
        {
            UUID notABake = UUID.Random();
            Present(child: false, slot: 26, texture: notABake);   // the head tattoo, a face that is not baked

            Assert.That(m_scene.IsServableBake(notABake), Is.False);
        }

        [Test]
        public void AnIdTheAssetStoreHoldsThatIsNoOnesBakeIsNotServable()
        {
            AssetBase stored = new AssetBase(UUID.Random(), "a texture in the store") { Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3 } };
            m_scene.CommsManager.AssetCache.AddAsset(stored, AssetRequestInfo.InternalRequest());
            Present(child: false, slot: 8, texture: UUID.Random());

            Assert.That(m_scene.CommsManager.AssetCache.GetAsset(stored.FullID, AssetRequestInfo.InternalRequest()), Is.Not.Null, "the premise: the store has it");
            Assert.That(m_scene.IsServableBake(stored.FullID), Is.False);
        }

        [Test]
        public void TheNullIdIsNeverServableEvenWhenASlotHoldsIt()
        {
            Present(child: false, slot: 8, texture: UUID.Zero);

            Assert.That(m_scene.IsServableBake(UUID.Zero), Is.False);
        }

        [Test]
        public void ABakeThatAPresenceNoLongerWearsIsNotServable()
        {
            UUID old = UUID.Random();
            UUID agent = Present(child: false, slot: 9, texture: old);
            m_scene.GetScenePresence(agent).Appearance.Texture.CreateFace(9).TextureID = UUID.Random();

            Assert.That(m_scene.IsServableBake(old), Is.False, "the appearance is read when the request arrives: no cache to invalidate");
        }

        [Test]
        public void AnUploadedBakeIsServableUntilTheAgentLeavesTheScene()
        {
            UUID agent = Present(child: false, slot: 8, texture: UUID.Random());
            UUID uploaded = UUID.Random();
            m_scene.BakeUploads.RecordUpload(agent, uploaded);

            Assert.That(m_scene.IsServableBake(uploaded), Is.True, "before the appearance reaches the region");

            m_scene.RemoveClient(agent);

            Assert.That(m_scene.IsServableBake(uploaded), Is.False, "the set goes with the presence");
        }

        [Test]
        public void AnUploadIsRememberedForTwentyTwoNewerOnesAndThenForgotten()
        {
            UUID agent = Present(child: false, slot: 8, texture: UUID.Random());
            UUID[] ids = Enumerable.Range(0, 23).Select(_ => UUID.Random()).ToArray();
            foreach (UUID id in ids)
                m_scene.BakeUploads.RecordUpload(agent, id);

            Assert.That(m_scene.IsServableBake(ids[0]), Is.False, "pushed out by the 22 after it");
            for (int i = 1; i < 23; i++)
                Assert.That(m_scene.IsServableBake(ids[i]), Is.True, "upload " + i + " of 23: the last 22 stay");
        }

        [Test]
        public void TheLimitIsPerAgentSoAnotherAgentsUploadsDoNotPushOutMine()
        {
            UUID mine = Present(child: false, slot: 8, texture: UUID.Random());
            UUID other = Present(child: false, slot: 9, texture: UUID.Random());
            UUID kept = UUID.Random();
            m_scene.BakeUploads.RecordUpload(mine, kept);
            for (int i = 0; i < 100; i++)
                m_scene.BakeUploads.RecordUpload(other, UUID.Random());

            Assert.That(m_scene.IsServableBake(kept), Is.True);
        }

        [Test]
        public void ABakeTheCacheToldTheAgentAboutIsServableUntilTheAgentLeavesAndDoesNotCountAgainstTheUploads()
        {
            UUID agent = Present(child: false, slot: 8, texture: UUID.Random());
            UUID uploaded = UUID.Random();
            m_scene.BakeUploads.RecordUpload(agent, uploaded);
            UUID[] hits = Enumerable.Range(0, 11).Select(_ => UUID.Random()).ToArray();
            foreach (UUID hit in hits)
                m_scene.BakeUploads.RecordCacheHit(agent, hit);

            Assert.That(hits.All(m_scene.IsServableBake), Is.True);
            Assert.That(m_scene.IsServableBake(uploaded), Is.True, "eleven hits did not push the upload out");

            m_scene.RemoveClient(agent);

            Assert.That(hits.Any(m_scene.IsServableBake), Is.False);
        }
    }
}
