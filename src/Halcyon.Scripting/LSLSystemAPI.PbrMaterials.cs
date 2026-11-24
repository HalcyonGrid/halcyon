// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_Key = Halcyon.Phlox.Types.LSLKeyValue;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// PBR (glTF) materials from LSL (handoff brief 17 stage f, ADR 0042 point 7, docs/pbr-materials.md "What a script sees"): <c>PRIM_RENDER_MATERIAL</c> and the four <c>PRIM_GLTF_*</c> rules of
    /// <c>llSetPrimitiveParams</c> and its relatives and of the gets, <c>llSetRenderMaterial</c>, <c>llSetLinkRenderMaterial</c>, <c>llGetRenderMaterial</c>, <c>llSetLinkGLTFOverrides</c> and
    /// <c>llIsLinkGLTFMaterial</c>. Every change goes through <see cref="GltfMaterialService"/>, the one apply path a viewer's request also takes, so the invariants, the storage, the marking, the
    /// coalescing and the messages to the viewers are the same for a script as for a viewer.
    /// <para>
    /// <b>Security.</b> The material a script may name is held to <see cref="MaterialAssetUse.MayNameHeld"/>: the <b>name</b> of a material item (asset type 57, inventory type 26) in the script's <b>own prim's</b>
    /// contents, or a key the linkset already holds (a face of it, or a material item in any prim's contents) or the blank material, or the null key to remove one; the asset is then read through the asset
    /// store and checked. Nothing else: a script handed a key it has no right to cannot apply it, and cannot make the region read it. An override's texture is a texture item of the prim or any key, as
    /// <c>PRIM_TEXTURE</c> takes (it is the viewer's own override path: a texture id carries no right). A refusal is an error on the debug channel that is a fixed phrase and never echoes a name, a key or a number.
    /// </para>
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The keyword file's delay for <c>llSetRenderMaterial</c> and <c>llSetLinkRenderMaterial</c> (0.2 s). The gets, <c>llSetLinkGLTFOverrides</c> and <c>llIsLinkGLTFMaterial</c> have none.</summary>
        private const int RenderMaterialDelayMs = 200;

        // The fixed phrases: none of them carries anything the script passed.
        private const string GltfMaterialRefused = "that material cannot be used: it must be a material in this prim's inventory, or a key this object already holds";
        private const string GltfTextureRefused = "that texture is not a texture in this prim's inventory or a key";
        private const string GltfValuesInvalid = "the parameters are too few or of the wrong type";
        private const string GltfNoMaterialOnFace = "the face has no material to override";
        private const string GltfBadValue = "a value cannot be kept";
        private const string GltfTooLarge = "the object cannot hold that";

        private static readonly Guid GltfNoTexture = GltfOverride.OverrideToNoTexture;

        // ---- the functions

        /// <summary>
        /// The face a script means. Second Life (beta grid, cases lsrm-face-minus-2, prm-face-minus-2, o-face-minus-2, len-*-minus-2): any face below -1 is <c>ALL_SIDES</c>, for a set and for a get. A face
        /// past the last face is a face that does not exist (a set changes nothing).
        /// </summary>
        private static int GltfFace(int face)
        {
            return face < ScriptBaseClass.ALL_SIDES ? ScriptBaseClass.ALL_SIDES : face;
        }

        public void llSetRenderMaterial(string material, int face)
        {
            MaterialAssetUse use = null;
            SetRenderMaterial("llSetRenderMaterial", new List<object> { m_host }, material, face, ref use);
            ScriptSleep(RenderMaterialDelayMs);
        }

        public void llSetLinkRenderMaterial(int link, string material, int face)
        {
            MaterialAssetUse use = null;
            // Second Life (beta grid, case lslrm-root): on an object of one prim only link 0 (and LINK_THIS) is a prim; link 1 does nothing. A child prim's link number never was this one.
            bool noSuchLink = link > 0 && m_host.ParentGroup != null && m_host.ParentGroup.PartCount == 1;
            SetRenderMaterial("llSetLinkRenderMaterial", noSuchLink ? new List<object>() : GetLinkParts(link, false), material, face, ref use);
            ScriptSleep(RenderMaterialDelayMs);
        }

        public string llGetRenderMaterial(int face)
        {
            return RenderMaterialOf(m_host, face == ScriptBaseClass.ALL_SIDES ? 0 : face);
        }

        public void llSetLinkGLTFOverrides(int link, int face, LSL_List parameters)
        {
            const string function = "llSetLinkGLTFOverrides";
            if (!TryReadOverrideList(parameters, out Action<GltfOverride> change))
            {
                ShoutGltf(function, GltfValuesInvalid);
                return;
            }
            ApplyOverrideChange(function, GetLinkParts(link, false), GltfFace(face), change);
        }

        public int llIsLinkGLTFMaterial(int link, int face)
        {
            // A link number that names one prim (the wiki): a flag that means several prims, a link that does not exist and a seated avatar are FALSE.
            if (link == ScriptBaseClass.LINK_SET || link == ScriptBaseClass.LINK_ALL_OTHERS || link == ScriptBaseClass.LINK_ALL_CHILDREN)
                return ScriptBaseClass.FALSE;
            SceneObjectPart part = GetLinkParts(link, false).OfType<SceneObjectPart>().FirstOrDefault();
            if (part == null)
                return ScriptBaseClass.FALSE;

            HashSet<byte> withMaterial = new HashSet<byte>(part.Shape.GltfMaterials.Select(m => m.Face));
            int sides = part.GetNumberOfSides();
            if (face == ScriptBaseClass.ALL_SIDES)
                return sides > 0 && Enumerable.Range(0, sides).All(f => withMaterial.Contains((byte)f)) ? ScriptBaseClass.TRUE : ScriptBaseClass.FALSE;
            return face >= 0 && face < sides && withMaterial.Contains((byte)face) ? ScriptBaseClass.TRUE : ScriptBaseClass.FALSE;
        }

        private void ShoutGltf(string function, string phrase)
        {
            ScriptShoutError(function + ": " + phrase);
        }

        // ---- a material

        /// <summary>
        /// Applies the material a script names to the faces of the prims (the same apply path as a viewer's, keeping each face's texture transforms and clearing the rest of its override, as the wiki's page of the function describes). A face that does not exist fails silently; any other refusal is one error, a fixed phrase.
        /// </summary>
        private void SetRenderMaterial(string function, IEnumerable<object> links, string material, int face, ref MaterialAssetUse use)
        {
            face = GltfFace(face);
            if (!TryResolveMaterial(material, out UUID asset, ref use))
            {
                ShoutGltf(function, GltfMaterialRefused);
                return;
            }

            HashSet<GltfChange> refused = new HashSet<GltfChange>();
            foreach (SceneObjectPart part in links.OfType<SceneObjectPart>())
                refused.Add(World.GltfMaterials.SetMaterialKeepingTransforms(part, face, asset));
            ShoutRefusals(function, refused);
        }

        /// <summary>
        /// The asset a script's material string means: the name of a material item in <b>the script's own prim's</b> contents (an item of that name that is not a material is skipped, as
        /// <c>llStartObjectAnimation</c> skips one that is not an animation), which must be a stored, valid material (<see cref="MaterialAssetUse.MayNameHeld"/>); else a key, which the null key makes a
        /// removal. <b>A key is taken as it is</b>, whether or not it names a material or anything the object holds: Second Life (beta grid, cases prm-key-foreign, prm-key-of-a-texture, lsrm-key-foreign,
        /// lslrm-key-foreign) accepts the key of a material that is not in the contents and the key of a texture, and reads it back as that key (the earlier rule, that a script may only name a key the
        /// linkset already holds, is gone). The region reads nothing for it; a viewer that cannot fetch it shows the face as it shows any material it cannot fetch.
        /// </summary>
        private bool TryResolveMaterial(string material, out UUID asset, ref MaterialAssetUse use)
        {
            asset = UUID.Zero;
            if (m_host.ParentGroup == null || material == null)
                return false;

            UUID named = ContentsAsset(m_host, material, (int)AssetType.Material, Scene.MaterialInventoryType);
            if (named == UUID.Zero)
            {
                if (!UUID.TryParse(material, out asset))
                    return false;
                return true;
            }

            // One rule for the whole call (made by the first rule that names a material): each distinct item is read from the store once for the call, as for a viewer's request. Nothing is kept across calls (rule 7).
            use = use ?? World.NewScriptMaterialAssetUse();
            if (!use.MayNameHeld(m_host.ParentGroup, named))
                return false;
            asset = named;
            return true;
        }

        /// <summary>The asset of the first item of the prim with this name that has this asset type (and inventory type, when one is given), or the null id. An item of another type with the name is skipped.</summary>
        private static UUID ContentsAsset(SceneObjectPart part, string name, int assetType, int inventoryType = -1)
        {
            lock (part.TaskInventory)
            {
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                {
                    if (item.Name == name && item.Type == assetType && (inventoryType < 0 || item.InvType == inventoryType) && item.AssetID != UUID.Zero)
                        return item.AssetID;
                }
            }
            return UUID.Zero;
        }

        /// <summary>
        /// What a get tells a script about an asset: the name of the item of the prim that holds it, else its key when the owner has every permission on the object, else the null key (the wiki's pages of the
        /// get functions say a key is hidden from an owner who lacks full permissions on the object, unless the material is in the prim's inventory).
        /// </summary>
        private string NameOrKeyOf(SceneObjectPart part, UUID asset, int assetType)
        {
            if (asset == UUID.Zero)
                return UUID.Zero.ToString();

            lock (part.TaskInventory)
            {
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                {
                    // Second Life (beta grid, case prm-key-of-a-texture): the key of a texture the prim holds reads back as that item's name; any item that holds the asset names it.
                    if (item.AssetID == asset)
                        return item.Name;
                }
            }
            return IsFullPerm(part.OwnerMask) ? asset.ToString() : UUID.Zero.ToString();
        }

        /// <summary>
        /// What a read of an override's texture tells a script: the texture's <b>key</b>, of type key (Second Life, beta grid, cases n-normal, n-tex-key, n-tex-null-key: an override's texture reads back as a key, the
        /// null key for an override to no image), when the owner has every permission on the object or the item that holds it is itself full permission (as <c>llGetInventoryKey</c>'s rule); the null key otherwise.
        /// </summary>
        private LSL_Key TextureKeyOf(SceneObjectPart part, UUID asset)
        {
            if (asset == UUID.Zero)
                return new LSL_Key(UUID.Zero);
            if (IsFullPerm(part.OwnerMask))
                return new LSL_Key(asset);

            lock (part.TaskInventory)
            {
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                {
                    if (item.AssetID == asset && item.Type == (int)AssetType.Texture && IsFullPerm(item.CurrentPermissions))
                        return new LSL_Key(asset);
                }
            }
            return new LSL_Key(UUID.Zero);
        }

        private string RenderMaterialOf(SceneObjectPart part, int face)
        {
            if (face < 0 || face >= part.GetNumberOfSides())
                return UUID.Zero.ToString();
            foreach (GltfFaceMaterial held in part.Shape.GltfMaterials)
            {
                if (held.Face == face)
                    return NameOrKeyOf(part, held.Asset, (int)AssetType.Material);
            }
            return UUID.Zero.ToString();
        }

        private void ShoutRefusals(string function, IEnumerable<GltfChange> results)
        {
            foreach (GltfChange result in results.Distinct())
            {
                switch (result)
                {
                    case GltfChange.NoMaterialOnFace:
                        ShoutGltf(function, GltfNoMaterialOnFace);
                        break;
                    case GltfChange.BadOverride:
                        ShoutGltf(function, GltfBadValue);
                        break;
                    case GltfChange.OverrideTooLarge:
                    case GltfChange.TooManyMaterials:
                        ShoutGltf(function, GltfTooLarge);
                        break;
                    // Applied; a face that does not exist and a prim that is gone fail silently.
                }
            }
        }

        private void ApplyOverrideChange(string function, IEnumerable<object> links, int face, Action<GltfOverride> change)
        {
            HashSet<GltfChange> results = new HashSet<GltfChange>();
            foreach (SceneObjectPart part in links.OfType<SceneObjectPart>())
                results.Add(World.GltfMaterials.ChangeOverride(part, face, change, true));
            ShoutRefusals(function, results);
        }

        // ---- the rules of llSetPrimitiveParams and its relatives

        private static string GltfRuleName(int code)
        {
            switch (code)
            {
                case ScriptBaseClass.PRIM_RENDER_MATERIAL: return "PRIM_RENDER_MATERIAL";
                case ScriptBaseClass.PRIM_GLTF_NORMAL: return "PRIM_GLTF_NORMAL";
                case ScriptBaseClass.PRIM_GLTF_EMISSIVE: return "PRIM_GLTF_EMISSIVE";
                case ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS: return "PRIM_GLTF_METALLIC_ROUGHNESS";
                default: return "PRIM_GLTF_BASE_COLOR";
            }
        }

        /// <summary>How many values follow a rule's code: the face, then the rule's own.</summary>
        private static int GltfRuleLength(int code)
        {
            switch (code)
            {
                case ScriptBaseClass.PRIM_RENDER_MATERIAL: return 2;
                case ScriptBaseClass.PRIM_GLTF_NORMAL: return 5;
                case ScriptBaseClass.PRIM_GLTF_EMISSIVE: return 6;
                case ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS: return 7;
                default: return 10;
            }
        }

        /// <summary>
        /// One <c>PRIM_RENDER_MATERIAL</c> or <c>PRIM_GLTF_*</c> rule of a set: reads its values (all of them, or the rule is an error and nothing is changed) and applies it to the faces of the targets. Returns
        /// false when the rule was malformed, which ends the call as the other rules' shortage does.
        /// </summary>
        private bool SetGltfPrimParam(int code, LSL_List rules, ref int idx, IEnumerable<object> links, ref MaterialAssetUse use)
        {
            string rule = GltfRuleName(code);
            int count = GltfRuleLength(code);
            if (rules.Length - idx < count)
            {
                ShoutGltf(rule, GltfValuesInvalid);
                return false;
            }

            int face = GltfFace(rules.GetLSLIntegerItem(idx++));
            object[] values = new object[count - 1];
            Array.Copy(rules.Data, idx, values, 0, values.Length);
            idx += values.Length;

            if (code == ScriptBaseClass.PRIM_RENDER_MATERIAL)
            {
                string material = values[0] as string;
                if (material == null)
                {
                    ShoutGltf(rule, GltfValuesInvalid);
                    return false;
                }
                SetRenderMaterial(rule, links, material, face, ref use);
                return true;
            }

            if (!TryReadTextureRule(code, values, out Action<GltfOverride> change, out string refusal))
            {
                ShoutGltf(rule, refusal);
                return false;
            }
            ApplyOverrideChange(rule, links, face, change);
            return true;
        }

        /// <summary>
        /// Reads the values of a <c>PRIM_GLTF_*</c> rule. Each is its type or <c>""</c>, which clears it (the wiki: an empty string clears an override); a texture is the name of a
        /// texture item of the prim, or a key (the null key overrides to no image). The change replaces every value of the rule's own texture and leaves the rest of the face's override as it was.
        /// </summary>
        private bool TryReadTextureRule(int code, object[] values, out Action<GltfOverride> change, out string refusal)
        {
            change = null;
            refusal = GltfValuesInvalid;
            if (!TryTexture(values[0], out Guid? texture, out bool badTexture) || !TryVector(values[1], out LSL_Vector? repeats) || !TryVector(values[2], out LSL_Vector? offsets) || !TryFloat(values[3], out float? rotation))
                return false;
            if (badTexture)
            {
                // A name that is no texture of the prim is not a refusal in Second Life (beta grid, cases n-tex-no-such, n-tex-material): the rule is applied and its texture is an override to no image (it reads
                // back as the null key). The debug channel still hears of it.
                ShoutGltf(GltfRuleName(code), GltfTextureRefused);
            }
            GltfTextureTransform transform = Transform(repeats, offsets, rotation);

            switch (code)
            {
                case ScriptBaseClass.PRIM_GLTF_NORMAL:
                    change = o => { o.NormalTexture = texture; o.NormalTransform = transform?.Copy(); };
                    return true;

                case ScriptBaseClass.PRIM_GLTF_EMISSIVE:
                    if (!TryVector(values[4], out LSL_Vector? emissive))
                        return false;
                    change = o => { o.EmissiveTexture = texture; o.EmissiveTransform = transform?.Copy(); o.Emissive = emissive.HasValue ? new[] { emissive.Value.X, emissive.Value.Y, emissive.Value.Z } : null; };
                    return true;

                case ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS:
                    if (!TryFloat(values[4], out float? metallic) || !TryFloat(values[5], out float? roughness))
                        return false;
                    change = o => { o.MetallicRoughnessTexture = texture; o.MetallicRoughnessTransform = transform?.Copy(); o.Metallic = metallic; o.Roughness = roughness; };
                    return true;

                default:
                    if (!TryVector(values[4], out LSL_Vector? tint) || !TryFloat(values[5], out float? alpha) || !TryInt(values[6], out int? alphaMode) || !TryFloat(values[7], out float? cutoff) || !TryInt(values[8], out int? doubleSided))
                        return false;
                    change = o =>
                    {
                        o.BaseColorTexture = texture;
                        o.BaseColorTransform = transform?.Copy();
                        o.BaseColor = BaseColorOf(tint, alpha);
                        o.AlphaMode = alphaMode;
                        o.AlphaCutoff = cutoff;
                        o.DoubleSided = doubleSided.HasValue ? doubleSided.Value != 0 : (bool?)null;
                    };
                    return true;
            }
        }

        /// <summary>
        /// The base colour override from its two halves, which the apply path keeps as one value (the wiki calls them coupled: an override of one gives the other an override too, with the defaults &lt;1,1,1&gt; and 1.0): neither is none;
        /// either gives the other its default.
        /// </summary>
        private static float[] BaseColorOf(LSL_Vector? tint, float? alpha)
        {
            if (!tint.HasValue && !alpha.HasValue)
                return null;
            LSL_Vector color = tint ?? new LSL_Vector(1f, 1f, 1f);
            return new[] { color.X, color.Y, color.Z, alpha ?? 1f };
        }

        private static GltfTextureTransform Transform(LSL_Vector? repeats, LSL_Vector? offsets, float? rotation)
        {
            GltfTextureTransform transform = new GltfTextureTransform
            {
                // Second Life (beta grid, cases n-repeats-beyond, n-repeats-far, n-offsets-beyond): repeats and offsets are kept as given, not clamped to the wiki's ranges (the apply path's own bound is a magnitude of a million).
                Scale = repeats.HasValue ? new[] { repeats.Value.X, repeats.Value.Y } : null,
                Offset = offsets.HasValue ? new[] { offsets.Value.X, offsets.Value.Y } : null,
                Rotation = rotation,
            };
            return transform.IsEmpty ? null : transform;
        }

        // The slots: a value of the right type, or "" (which is null here: clear it). A false return is a value of the wrong type.

        private static bool TryVector(object value, out LSL_Vector? result)
        {
            result = null;
            if (value is LSL_Vector vector)
                result = vector;
            else if (!(value is string text && text.Length == 0))
                return false;
            return true;
        }

        private static bool TryFloat(object value, out float? result)
        {
            result = null;
            if (value is float f)
                result = f;
            else if (value is int i)
                result = i;
            else if (!(value is string text && text.Length == 0))
                return false;
            return true;
        }

        private static bool TryInt(object value, out int? result)
        {
            result = null;
            if (value is int i)
                result = i;
            else if (value is float f)
                result = (int)f;
            else if (!(value is string text && text.Length == 0))
                return false;
            return true;
        }

        /// <summary>
        /// A texture of an override: <c>""</c> clears it; a name is a texture item of this prim; anything else is a key, the null key being an override to no image. Any key is kept as it is: an override's
        /// texture is the viewer's own path (a texture id carries no right, and the apply path stores no more than the id). Text that is neither (a name no texture item has) is an override to no image,
        /// <paramref name="refusedAsTexture"/> telling the caller to say so.
        /// </summary>
        private bool TryTexture(object value, out Guid? result, out bool refusedAsTexture)
        {
            result = null;
            refusedAsTexture = false;
            string text = value as string;
            if (text == null)
                return false;
            if (text.Length == 0)
                return true;

            UUID named = ContentsAsset(m_host, text, (int)AssetType.Texture);
            if (named != UUID.Zero)
            {
                result = named.Guid;
                return true;
            }
            if (!UUID.TryParse(text, out UUID key))
            {
                refusedAsTexture = true;
                result = GltfNoTexture;
                return true;
            }
            result = key == UUID.Zero ? GltfNoTexture : key.Guid;
            return true;
        }

        // ---- llSetLinkGLTFOverrides' list

        /// <summary>
        /// Reads the list of override codes and values of <c>llSetLinkGLTFOverrides</c> whole: an unknown code, a missing value or a value of the wrong type refuses the call and nothing is applied. A later
        /// pair for the same code wins. A value of <c>""</c> clears that override. The base colour and the alpha are coupled (<see cref="BaseColorOf"/>): a call that clears one and does not set the other
        /// clears both.
        /// </summary>
        private bool TryReadOverrideList(LSL_List parameters, out Action<GltfOverride> change)
        {
            change = null;
            Dictionary<int, object> given = new Dictionary<int, object>();
            object[] data = parameters.Data;
            for (int i = 0; i < data.Length; i += 2)
            {
                if (!(data[i] is int code) || i + 1 >= data.Length)
                    return false;
                object value = data[i + 1];
                bool valid;
                switch (code)
                {
                    case ScriptBaseClass.OVERRIDE_GLTF_BASE_COLOR_FACTOR:
                    case ScriptBaseClass.OVERRIDE_GLTF_EMISSIVE_FACTOR:
                        valid = TryVector(value, out _);
                        break;
                    case ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA:
                    case ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MASK:
                    case ScriptBaseClass.OVERRIDE_GLTF_METALLIC_FACTOR:
                    case ScriptBaseClass.OVERRIDE_GLTF_ROUGHNESS_FACTOR:
                        valid = TryFloat(value, out _);
                        break;
                    case ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MODE:
                    case ScriptBaseClass.OVERRIDE_GLTF_BASE_DOUBLE_SIDED:
                        valid = TryInt(value, out _);
                        break;
                    default:
                        return false;
                }
                if (!valid)
                    return false;
                given[code] = value;
            }

            change = o =>
            {
                bool colorGiven = given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_BASE_COLOR_FACTOR, out object color);
                bool alphaGiven = given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA, out object alpha);
                if (colorGiven || alphaGiven)
                {
                    // The half the call does not mention keeps what the face has (the default when it has none).
                    float[] current = o.BaseColor;
                    LSL_Vector? tint = current != null ? new LSL_Vector(current[0], current[1], current[2]) : (LSL_Vector?)null;
                    float? opacity = current != null ? current[3] : (float?)null;
                    if (colorGiven)
                        TryVector(color, out tint);
                    if (alphaGiven)
                        TryFloat(alpha, out opacity);
                    bool clearsOnlyHalf = (colorGiven && !alphaGiven && !tint.HasValue) || (alphaGiven && !colorGiven && !opacity.HasValue);
                    o.BaseColor = clearsOnlyHalf ? null : BaseColorOf(tint, opacity);
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MODE, out object mode))
                {
                    TryInt(mode, out int? m);
                    o.AlphaMode = m;
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MASK, out object mask))
                {
                    TryFloat(mask, out float? f);
                    o.AlphaCutoff = f;
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_BASE_DOUBLE_SIDED, out object sided))
                {
                    TryInt(sided, out int? s);
                    o.DoubleSided = s.HasValue ? s.Value != 0 : (bool?)null;
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_METALLIC_FACTOR, out object metallic))
                {
                    TryFloat(metallic, out float? f);
                    o.Metallic = f;
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_ROUGHNESS_FACTOR, out object roughness))
                {
                    TryFloat(roughness, out float? f);
                    o.Roughness = f;
                }
                if (given.TryGetValue(ScriptBaseClass.OVERRIDE_GLTF_EMISSIVE_FACTOR, out object emissive))
                {
                    TryVector(emissive, out LSL_Vector? v);
                    o.Emissive = v.HasValue ? new[] { v.Value.X, v.Value.Y, v.Value.Z } : null;
                }
            };
            return true;
        }

        // ---- the gets

        /// <summary>
        /// One <c>PRIM_RENDER_MATERIAL</c> or <c>PRIM_GLTF_*</c> rule of a get, for the prims the call targets (an avatar is not a prim with faces and adds nothing). For one face the rule's values, for
        /// <c>ALL_SIDES</c> (and any face below it: <see cref="GltfFace"/>) each face's in turn. A face past the last one is, as Second Life answers it (beta grid, cases len-*-6 and len-*-45), a face with
        /// nothing set for a <c>PRIM_GLTF_*</c> rule and no value at all for <c>PRIM_RENDER_MATERIAL</c>. What an override read gives is <see cref="AddOverrideValues"/>'s.
        /// </summary>
        private void GetGltfPrimParam(int code, int face, IEnumerable<object> parts, List<object> res)
        {
            face = GltfFace(face);
            foreach (SceneObjectPart part in parts.OfType<SceneObjectPart>())
            {
                int sides = part.GetNumberOfSides();
                IEnumerable<int> faces = face == ScriptBaseClass.ALL_SIDES ? Enumerable.Range(0, sides) : new[] { face };
                foreach (int f in faces)
                {
                    if (code == ScriptBaseClass.PRIM_RENDER_MATERIAL)
                    {
                        if (f < sides)
                            res.Add(RenderMaterialOf(part, f));
                    }
                    else
                        AddOverrideValues(code, part, f < sides ? part.Shape.RenderMaterials?.GetOverride((uint)f) ?? new GltfOverride() : new GltfOverride(), res);
                }
            }
        }

        private void AddOverrideValues(int code, SceneObjectPart part, GltfOverride o, List<object> res)
        {
            GltfTextureTransform t;
            Guid? texture;
            switch (code)
            {
                case ScriptBaseClass.PRIM_GLTF_NORMAL: t = o.NormalTransform; texture = o.NormalTexture; break;
                case ScriptBaseClass.PRIM_GLTF_EMISSIVE: t = o.EmissiveTransform; texture = o.EmissiveTexture; break;
                case ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS: t = o.MetallicRoughnessTransform; texture = o.MetallicRoughnessTexture; break;
                default: t = o.BaseColorTransform; texture = o.BaseColorTexture; break;
            }

            // Second Life (beta grid, 17-gltf): a get returns the override, not the effective value, so a value the face does not override is the empty string, for every slot but the texture transforms (which read
            // their defaults); a texture override is a key (the null key for an override to no image).
            res.Add(texture.HasValue ? (object)TextureKeyOf(part, texture.Value == GltfNoTexture ? UUID.Zero : new UUID(texture.Value)) : string.Empty);
            res.Add(t?.Scale != null ? new LSL_Vector(t.Scale[0], t.Scale[1], 0f) : new LSL_Vector(1f, 1f, 0f));
            res.Add(t?.Offset != null ? new LSL_Vector(t.Offset[0], t.Offset[1], 0f) : LSL_Vector.Zero);
            res.Add(t?.Rotation ?? 0f);

            switch (code)
            {
                case ScriptBaseClass.PRIM_GLTF_EMISSIVE:
                    res.Add(o.Emissive != null ? (object)new LSL_Vector(o.Emissive[0], o.Emissive[1], o.Emissive[2]) : string.Empty);
                    break;
                case ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS:
                    res.Add(o.Metallic.HasValue ? (object)o.Metallic.Value : string.Empty);
                    res.Add(o.Roughness.HasValue ? (object)o.Roughness.Value : string.Empty);
                    break;
                case ScriptBaseClass.PRIM_GLTF_BASE_COLOR:
                    // The tint and the alpha are one stored value (BaseColorOf): an override of either gives the other its default, and neither is the empty string for both.
                    res.Add(o.BaseColor != null ? (object)new LSL_Vector(o.BaseColor[0], o.BaseColor[1], o.BaseColor[2]) : string.Empty);
                    res.Add(o.BaseColor != null ? (object)o.BaseColor[3] : string.Empty);
                    res.Add(o.AlphaMode.HasValue ? (object)o.AlphaMode.Value : string.Empty);
                    res.Add(o.AlphaCutoff.HasValue ? (object)o.AlphaCutoff.Value : string.Empty);
                    res.Add(o.DoubleSided.HasValue ? (object)(o.DoubleSided.Value ? 1 : 0) : string.Empty);
                    break;
            }
        }
    }
}
