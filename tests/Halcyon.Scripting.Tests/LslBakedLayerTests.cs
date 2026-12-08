using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The eleven baked layer texture ids, <c>IMG_USE_BAKED_*</c> (handoff brief 123 item B5, parity batch S1-9). A viewer reads one of them on a face as "draw the bake of the avatar wearing this here" and
    /// resolves it itself: the region only has to carry the id, as it carries any texture id. These tests pin the constants' values (the ids every viewer knows), that a face given one keeps it through the
    /// calls that set and read a face's texture, and that the one rule that hides a texture id from a script (a prim the owner cannot copy, modify and transfer, and a texture not in its inventory) does not hide these.
    /// </summary>
    [TestFixture]
    public class LslBakedLayerTests : LslGapFixture
    {
        private static readonly (string Name, string Id)[] Layers =
        {
            ("IMG_USE_BAKED_HEAD", "5a9f4a74-30f2-821c-b88d-70499d3e7183"),
            ("IMG_USE_BAKED_UPPER", "ae2de45c-d252-50b8-5c6e-19f39ce79317"),
            ("IMG_USE_BAKED_LOWER", "24daea5f-0539-cfcf-047f-fbc40b2786ba"),
            ("IMG_USE_BAKED_EYES", "52cc6bb6-2ee5-e632-d3ad-50197b1dcb8a"),
            ("IMG_USE_BAKED_SKIRT", "43529ce8-7faa-ad92-165a-bc4078371687"),
            ("IMG_USE_BAKED_HAIR", "09aac1fb-6bce-0bee-7d44-caac6dbb6c63"),
            ("IMG_USE_BAKED_LEFTARM", "ff62763f-d60a-9855-890b-0c96f8f8cd98"),
            ("IMG_USE_BAKED_LEFTLEG", "8e915e25-31d1-cc95-ae08-d58a47488251"),
            ("IMG_USE_BAKED_AUX1", "9742065b-19b5-297c-858a-29711d539043"),
            ("IMG_USE_BAKED_AUX2", "03642e83-2bd1-4eb9-34b4-4c47ed586d2d"),
            ("IMG_USE_BAKED_AUX3", "edd51b77-fc10-ce7a-4b3d-011dfc349e4f"),
        };

        /// <summary>A box of six faces: the test kit's random prim has a shape with one.</summary>
        private new SceneObjectPart Host()
        {
            SceneObjectPart host = base.Host();
            host.Shape = PrimitiveBaseShape.CreateBox();
            return host;
        }

        [Test]
        public void TheElevenConstantsAreTheIdsEveryViewerKnows()
        {
            string globals = string.Join(" ", Layers.Select((l, i) => "string g" + i + ";"));
            string body = string.Join(" ", Layers.Select((l, i) => "g" + i + " = " + l.Name + ";"));

            object[] values = Run(globals + " default { state_entry() { " + body + " } }").ScriptState.Globals;

            Assert.That(values.Select(v => v.ToString()), Is.EqualTo(Layers.Select(l => l.Id)));
        }

        [Test]
        public void TheConstantsAreStringsLikeSecondLifesAndSetAFaceAsAKeyToo()
        {
            // string and key convert both ways in a script, so a script that holds one in a key variable, or compares it with llGetTexture's answer, works.
            Assert.That(Compiles("key k = IMG_USE_BAKED_HEAD; default { state_entry() { llSetTexture(IMG_USE_BAKED_HEAD, 0); if (llGetTexture(0) == IMG_USE_BAKED_HEAD) k = NULL_KEY; } }"), Is.True);
        }

        [Test]
        public void AFaceGivenOneKeepsItWhicheverCallSetsIt()
        {
            SceneObjectPart host = Host();
            host.OwnerMask = 0x7FFFFFFFu;
            string body = "llSetTexture(IMG_USE_BAKED_HEAD, 0); a = llGetTexture(0); " +
                "llSetPrimitiveParams([PRIM_TEXTURE, 1, IMG_USE_BAKED_UPPER, <1, 1, 0>, <0, 0, 0>, 0.0]); b = llList2String(llGetPrimitiveParams([PRIM_TEXTURE, 1]), 0); " +
                "llSetLinkTexture(LINK_THIS, IMG_USE_BAKED_AUX3, 2); c = llGetTexture(2);";

            object[] g = Run(host, "string a; string b; string c; default { state_entry() { " + body + " } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { "5a9f4a74-30f2-821c-b88d-70499d3e7183", "ae2de45c-d252-50b8-5c6e-19f39ce79317", "edd51b77-fc10-ce7a-4b3d-011dfc349e4f" }));
            Assert.That(host.Shape.Textures.GetFace(0).TextureID, Is.EqualTo(new UUID("5a9f4a74-30f2-821c-b88d-70499d3e7183")));
            Assert.That(host.Shape.Textures.GetFace(1).TextureID, Is.EqualTo(new UUID("ae2de45c-d252-50b8-5c6e-19f39ce79317")));
            Assert.That(host.Shape.Textures.GetFace(2).TextureID, Is.EqualTo(new UUID("edd51b77-fc10-ce7a-4b3d-011dfc349e4f")));
        }

        [Test]
        public void EveryLayerSetOnEveryFaceIsReadBackWhole()
        {
            SceneObjectPart host = Host();
            host.OwnerMask = 0x7FFFFFFFu;
            string body = string.Join(" ", Layers.Select((l, i) => "llSetTexture(" + l.Name + ", " + (i % host.GetNumberOfSides()) + "); g" + i + " = llGetTexture(" + (i % host.GetNumberOfSides()) + ");"));

            // a box has six faces, so the seventh layer goes on face 0 again: each is read straight after its own set
            object[] g = Run(host, string.Join(" ", Layers.Select((l, i) => "string g" + i + ";")) + " default { state_entry() { " + body + " } }").ScriptState.Globals;

            Assert.That(g.Select(v => v.ToString()), Is.EqualTo(Layers.Select(l => l.Id)));
        }

        [Test]
        public void ThePrimsOwnerWhoCannotCopyModifyAndTransferItStillReadsTheId()
        {
            // llGetTexture answers the null key for a texture the object's owner has no full rights on and that is not in the prim; a baked layer is no asset to hide.
            SceneObjectPart host = Host();
            host.OwnerMask = 0;
            string body = "llSetTexture(IMG_USE_BAKED_LOWER, 0); a = llGetTexture(0); b = llList2String(llGetPrimitiveParams([PRIM_TEXTURE, 0]), 0);";

            object[] g = Run(host, "string a; string b; default { state_entry() { " + body + " } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { "24daea5f-0539-cfcf-047f-fbc40b2786ba", "24daea5f-0539-cfcf-047f-fbc40b2786ba" }));
        }

        [Test]
        public void AnyOtherTextureOfThatPrimIsStillHiddenAsItWas()
        {
            SceneObjectPart host = Host();
            host.OwnerMask = 0;
            UUID other = UUID.Random();
            Primitive.TextureEntry te = host.Shape.Textures;
            te.CreateFace(0).TextureID = other;
            host.UpdateTexture(te);

            object[] g = Run(host, "string a; default { state_entry() { a = llGetTexture(0); } }").ScriptState.Globals;

            Assert.That(g[0].ToString(), Is.EqualTo(UUID.Zero.ToString()), "the rule is untouched: only the eleven ids are let through");
        }

        [Test]
        public void ANeighbourOfALayerIdIsNotALayer()
        {
            // one digit off is an ordinary texture id and keeps the rule
            SceneObjectPart host = Host();
            host.OwnerMask = 0;
            string nearly = "5a9f4a74-30f2-821c-b88d-70499d3e7184";

            object[] g = Run(host, "string a; default { state_entry() { llSetTexture(\"" + nearly + "\", 0); a = llGetTexture(0); } }").ScriptState.Globals;

            Assert.That(g[0].ToString(), Is.EqualTo(UUID.Zero.ToString()));
        }
    }
}
