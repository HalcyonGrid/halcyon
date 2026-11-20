// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a request to apply a face's material or set its override came to.</summary>
    public enum GltfChange
    {
        /// <summary>Done (or already as asked: nothing changed and nobody is told).</summary>
        Applied,
        /// <summary>The prim is not in a live object: nothing changed.</summary>
        ObjectGone,
        /// <summary>The face is below -1 or at or past the prim's face count: nothing changed.</summary>
        BadFace,
        /// <summary>An override for a face that has no material: nothing changed.</summary>
        NoMaterialOnFace,
        /// <summary>The override cannot be kept (a face of 45 or more, a number that is not finite): nothing changed.</summary>
        BadOverride,
        /// <summary>The prim's overrides would not fit one <c>GenericStreamingMessage</c> (<see cref="GltfOverrideMessage.MaxBytes"/>): nothing changed.</summary>
        OverrideTooLarge,
        /// <summary>The prim would hold more than 14 materials, or its extra parameters would pass 255 bytes: nothing changed.</summary>
        TooManyMaterials,
    }

    /// <summary>
    /// The region's one way to change a face's PBR material and override (handoff brief 17 stage d, ADR 0042 point 5, docs/pbr-materials.md "Applying a material: who may, and which assets"): the
    /// <c>ModifyMaterialParams</c> capability calls it, and stage 17f's LSL functions will. It holds the invariants and nothing about who may ask: permission and the asset rule are the caller's
    /// (<see cref="MaterialAssetUse"/>), because a viewer and a script are held to different ones.
    /// </summary>
    public sealed class GltfMaterialService
    {
        private readonly Scene m_scene;
        private readonly object m_lock = new object();

        public GltfMaterialService(Scene scene, PbrMaterialSettings settings)
        {
            m_scene = scene;
            Settings = settings;
        }

        public PbrMaterialSettings Settings { get; }

        /// <summary>
        /// How many faces a prim has, for the checks: its own count (<see cref="SceneObjectPart.GetNumberOfSides"/>), never more than 45. A seam for tests only: a real prim has at most nine faces, so the
        /// limits that only more faces can reach (14 materials, 7168 bytes of override message) are tested with a larger count.
        /// </summary>
        internal Func<SceneObjectPart, int> FaceCountOf { get; set; } = part => Math.Min(part.GetNumberOfSides(), GltfOverride.MaxFaces);

        /// <summary>The per-agent count of entries sent to <c>ModifyMaterialParams</c> in a minute.</summary>
        public AgentRateLimiter Limiter { get; } = new AgentRateLimiter();

        /// <summary>
        /// Applies <paramref name="assetId"/> to <paramref name="side"/> of the prim (every face for <c>-1</c>), or removes the material with the null id, and <b>replaces</b> the face's override with
        /// <paramref name="gltfOverride"/> (none when it is null or empty; the face of the record is set here). All the faces or none.
        /// </summary>
        public GltfChange SetMaterial(SceneObjectPart part, int side, UUID assetId, GltfOverride gltfOverride)
        {
            if (!IsLive(part))
                return GltfChange.ObjectGone;
            int faceCount = FaceCountOf(part);
            if (!TryFaces(side, faceCount, out List<int> faces))
                return GltfChange.BadFace;

            lock (m_lock)
            {
                PrimitiveBaseShape shape = part.Shape;
                RenderMaterials render = shape.RenderMaterials ?? (shape.RenderMaterials = new RenderMaterials());

                // The prim as it would be, built on copies and checked whole before anything is written: all the faces or none.
                SortedDictionary<int, UUID> materials = new SortedDictionary<int, UUID>(shape.GltfMaterials.ToDictionary(m => (int)m.Face, m => m.Asset));
                foreach (int face in faces)
                {
                    if (assetId == UUID.Zero)
                        materials.Remove(face);
                    else
                        materials[face] = assetId;
                }
                if (materials.Count > PrimitiveBaseShape.MaxGltfMaterialEntries || !shape.GltfMaterialEntriesFit(materials.Count))
                    return GltfChange.TooManyMaterials;

                List<GltfOverride> overrides = render.GetOverrides();
                overrides.RemoveAll(o => faces.Contains((int)o.Face));
                if (assetId != UUID.Zero && gltfOverride != null)
                {
                    foreach (int face in faces)
                    {
                        GltfOverride copy = gltfOverride.Copy();
                        copy.Face = (uint)face;
                        if (!copy.Normalise())
                            return GltfChange.BadOverride;
                        if (!copy.IsEmpty)
                            overrides.Add(copy);
                    }
                }
                overrides.Sort((a, b) => a.Face.CompareTo(b.Face));
                if (!GltfOverrideMessage.Fits(overrides, faceCount))
                    return GltfChange.OverrideTooLarge;

                bool materialsChanged = !shape.GltfMaterials.Select(m => (int)m.Face).SequenceEqual(materials.Keys) || !shape.GltfMaterials.Select(m => m.Asset).SequenceEqual(materials.Values);
                bool overridesChanged = !render.GetOverrides().SequenceEqual(overrides);
                if (!materialsChanged && !overridesChanged)
                    return GltfChange.Applied;

                foreach (int face in faces)
                {
                    shape.SetGltfMaterial((byte)face, assetId);
                    render.RemoveOverride((uint)face);
                }
                foreach (GltfOverride record in overrides.Where(o => faces.Contains((int)o.Face)))
                    render.SetOverride(record);

                MarkChanged(part, materialsChanged);
                return GltfChange.Applied;
            }
        }

        /// <summary>
        /// Replaces the override of <paramref name="side"/> of the prim (every face for <c>-1</c>) with <paramref name="gltfOverride"/>, the face's whole override; none clears it. An override is for a face
        /// that has a material: a face without one is refused, except under <c>-1</c>, which sets the faces that have one (and is refused when none does).
        /// </summary>
        public GltfChange SetOverride(SceneObjectPart part, int side, GltfOverride gltfOverride)
        {
            if (!IsLive(part))
                return GltfChange.ObjectGone;
            int faceCount = FaceCountOf(part);
            if (!TryFaces(side, faceCount, out List<int> faces))
                return GltfChange.BadFace;

            lock (m_lock)
            {
                PrimitiveBaseShape shape = part.Shape;
                RenderMaterials render = shape.RenderMaterials ?? (shape.RenderMaterials = new RenderMaterials());
                HashSet<int> withMaterial = new HashSet<int>(shape.GltfMaterials.Select(m => (int)m.Face));

                GltfOverride normalised = null;
                if (gltfOverride != null)
                {
                    normalised = gltfOverride.Copy();
                    normalised.Face = 0;
                    if (!normalised.Normalise())
                        return GltfChange.BadOverride;
                    if (normalised.IsEmpty)
                        normalised = null;
                }

                // Clearing is for any face (there is nothing to refuse). Setting is for the faces that have a material: one face without is refused; every face (-1) sets those that have one, and
                // is refused when none does.
                List<int> targets = faces;
                if (normalised != null)
                {
                    targets = faces.Where(withMaterial.Contains).ToList();
                    if (targets.Count == 0 || (side != -1 && targets.Count != faces.Count))
                        return GltfChange.NoMaterialOnFace;
                }

                List<GltfOverride> overrides = render.GetOverrides();
                overrides.RemoveAll(o => faces.Contains((int)o.Face));
                if (normalised != null)
                {
                    foreach (int face in targets)
                    {
                        GltfOverride copy = normalised.Copy();
                        copy.Face = (uint)face;
                        overrides.Add(copy);
                    }
                }
                overrides.Sort((a, b) => a.Face.CompareTo(b.Face));
                if (!GltfOverrideMessage.Fits(overrides, faceCount))
                    return GltfChange.OverrideTooLarge;

                if (render.GetOverrides().SequenceEqual(overrides))
                    return GltfChange.Applied;

                foreach (int face in faces)
                    render.RemoveOverride((uint)face);
                foreach (GltfOverride record in overrides.Where(o => faces.Contains((int)o.Face)))
                    render.SetOverride(record);

                MarkChanged(part, false);
                return GltfChange.Applied;
            }
        }

        /// <summary>
        /// Sends the prim as it is to one viewer (a refused request: this puts the viewer's prediction back) and to no one else. Nothing is sent for a prim the viewer was never sent: a refusal is not
        /// a way to ask for objects that are out of view.
        /// </summary>
        public void SendAsItIs(UUID agentId, SceneObjectPart part)
        {
            if (part == null || part.ParentGroup == null || part.ParentGroup.IsDeleted)
                return;

            ScenePresence presence = m_scene.GetScenePresence(agentId);
            if (presence == null || presence.IsDeleted || presence.IsInTransit || presence.SceneView == null || !presence.SceneView.HasSentPart(part.LocalId))
                return;

            part.SendFullUpdate(presence.ControllingClient, presence.GenerateClientFlags(part.UUID), PrimUpdateFlags.ExtraData);
            // Stage 17e: the override message of the prim goes to this viewer here too (the prim as it is: its whole override set, or an empty one).
        }

        /// <summary>Is <paramref name="side"/> a face of the prim: <c>-1</c> for every face, or below its face count? What a caller asks before it spends anything on the rest of an entry.</summary>
        public bool SideIsValid(SceneObjectPart part, int side)
        {
            return part != null && TryFaces(side, FaceCountOf(part), out _);
        }

        private static bool IsLive(SceneObjectPart part)
        {
            return part != null && part.ParentGroup != null && !part.ParentGroup.IsDeleted && part.ParentGroup.Scene != null;
        }

        /// <summary>The faces <paramref name="side"/> names: one, or every face of the prim for <c>-1</c>. False for any other number below zero and for a face at or past the face count.</summary>
        private static bool TryFaces(int side, int faceCount, out List<int> faces)
        {
            faces = new List<int>();
            if (side == -1)
            {
                for (int face = 0; face < faceCount; face++)
                    faces.Add(face);
                return faces.Count > 0;
            }
            if (side < 0 || side >= faceCount)
                return false;
            faces.Add(side);
            return true;
        }

        /// <summary>
        /// The one place a change is marked: the object is saved with its next backup, and a change of a material goes to every viewer that has the prim as a full update with the extra data (the
        /// <c>0x80</c> parameter is part of it). <b>Stage 17e marks the prim for the override message here</b> (<paramref name="materialsChanged"/> false and an override changed is the case that has
        /// no object update to ride on).
        /// </summary>
        private static void MarkChanged(SceneObjectPart part, bool materialsChanged)
        {
            part.ParentGroup.HasGroupChanged = true;
            if (materialsChanged)
                part.ScheduleFullUpdate(PrimUpdateFlags.ExtraData);
        }
    }
}
