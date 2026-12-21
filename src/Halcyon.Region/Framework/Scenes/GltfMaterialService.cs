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
    /// <c>ModifyMaterialParams</c> capability calls it, and so do the LSL functions of stage 17f. It holds the invariants and nothing about who may ask: permission and the asset rule are the caller's
    /// (<see cref="MaterialAssetUse"/>), because a viewer and a script are held to different ones.
    /// </summary>
    public sealed class GltfMaterialService
    {
        private readonly Scene m_scene;
        private readonly object m_lock = new object();
        // The prims whose overrides changed, the viewers' queues and the budget: animated mesh's, shared (PerViewerSendQueue).
        private readonly PerViewerSendQueue m_queue;

        public GltfMaterialService(Scene scene, PbrMaterialSettings settings)
        {
            m_scene = scene;
            Settings = settings;
            m_queue = new PerViewerSendQueue(scene, settings.UpdateIntervalMs, settings.MaxMessagesPerViewerPerInterval);
        }

        public PbrMaterialSettings Settings { get; }

        /// <summary>
        /// The one lock for a prim's shape: this service changes <c>part.Shape</c> in place under it, and <see cref="SceneObjectPart.UpdateExtraParam"/> (which copies the shape, changes the copy and assigns it)
        /// holds it from the copy to the assignment, so an apply is never lost to a concurrent extra-parameter edit. Nothing else takes it, and nothing calls out of the region while it is held.
        /// </summary>
        internal object ShapeLock { get { return m_lock; } }

        /// <summary>
        /// How many faces a prim has, for the checks: its own count (<see cref="SceneObjectPart.GetNumberOfSides"/>), never more than 45. A seam for tests only: a real prim has at most nine faces, so the
        /// limits that only more faces can reach (14 materials, 7168 bytes of override message) are tested with a larger count.
        /// </summary>
        internal Func<SceneObjectPart, int> FaceCountOf { get; set; } = part => Math.Min(part.GetNumberOfSides(), GltfOverride.MaxFaces);

        /// <summary>How many override messages the region has sent through the queue (not the first sends, not a refusal's echo), to all viewers.</summary>
        public long MessagesSent
        {
            get { return m_queue.MessagesSent; }
        }

        /// <summary>How many prims are waiting to be told to a viewer, over all viewers (what the per-viewer budget has not yet sent).</summary>
        public int QueuedForViewers
        {
            get { return m_queue.Queued; }
        }

        /// <summary>Called every frame by the region: sends what changed once <see cref="PbrMaterialSettings.UpdateIntervalMs"/> has passed since the last send.</summary>
        public void OnFrame()
        {
            if (m_queue.IntervalHasPassed())
                Flush();
        }

        /// <summary>
        /// One interval's send, now whatever the interval: the prims whose overrides changed since the last one are queued for each viewer that has been sent them, and each viewer is sent
        /// the prims at the head of its queue, no more than <see cref="PbrMaterialSettings.MaxMessagesPerViewerPerInterval"/> of them, each as it is when its turn comes.
        /// </summary>
        public void Flush()
        {
            m_queue.Flush((presence, part) =>
            {
                if (ParcelPrivacy.MaySeeAttachment(presence, part.ParentGroup))   // an attachment's overrides only to a viewer that may see its wearer (ADR 0049 point 2)
                    SendOverridesTo(presence.ControllingClient, part);
            });
        }

        /// <summary>
        /// Tells the viewer the prim's whole override set as one <c>GenericStreamingMessage</c> (method <see cref="OverrideMethod"/>), at the prim's turn in the circuit's pull when the client has one: an empty set says the prim has none, which clears what
        /// the viewer holds. The set is read from the prim's shape as it is now (the shape object is replaced by a copy when the extra parameters are set, so it is never kept), through
        /// <see cref="GltfOverrideMessage.Encode"/>, which holds the observer's limits whatever is stored.
        /// </summary>
        public void SendOverridesTo(IClientAPI client, SceneObjectPart part)
        {
            if (client is IPacedOverrideClient paced)
            {
                // a viewer's circuit makes the message when its turn comes, after the prim's update (brief 123); the prim is read then
                paced.QueuePrimOverrides(part);
                return;
            }
            SendOverridesNow(client, part);
        }

        /// <summary>The message itself, made from the prim as it is and sent at once: what the circuit's pull calls when a prim's turn comes, and what a client without a circuit is sent.</summary>
        internal void SendOverridesNow(IClientAPI client, SceneObjectPart part)
        {
            RenderMaterials render = part.Shape.RenderMaterials;
            List<GltfOverride> overrides = render == null ? new List<GltfOverride>() : render.GetOverrides();
            client.SendGenericStreamingMessage(OverrideMethod, GltfOverrideMessage.Encode(part.LocalId, overrides, FaceCountOf(part)));
        }

        /// <summary>True when the prim has an override a viewer should be told of (what a viewer that is sent the prim for the first time is sent; a prim with none is sent nothing).</summary>
        public static bool HasOverrides(SceneObjectPart part)
        {
            RenderMaterials render = part.Shape.RenderMaterials;
            return render != null && render.HasOverrides;
        }

        /// <summary>The method number of the <c>GenericStreamingMessage</c> that carries a prim's PBR overrides (<c>llgenericstreamingmessage.h</c>, <c>METHOD_GLTF_MATERIAL_OVERRIDE</c>).</summary>
        public const ushort OverrideMethod = 0x4175;

        /// <summary>At most this many requests of one agent wait for an arriving item at a time (a constant, not a setting).</summary>
        public const int MaxWaitingRequestsPerAgent = 1;

        /// <summary>At most this many requests of the region wait for an arriving item at a time (a constant, not a setting).</summary>
        public const int MaxWaitingRequestsPerRegion = 4;

        private readonly object m_waitLock = new object();
        private readonly Dictionary<UUID, int> m_waiting = new Dictionary<UUID, int>();
        private int m_waitingInRegion;

        /// <summary>
        /// The gate on the wait for an arriving item (<see cref="MaterialAssetUse"/>): the wait sleeps on an HTTP thread, which also serves every other capability and the health endpoints, so a request waits only if
        /// the agent has none waiting (<see cref="MaxWaitingRequestsPerAgent"/>) and the region has fewer than <see cref="MaxWaitingRequestsPerRegion"/>. True when it may; it must then <see cref="LeaveWait"/>.
        /// A request that is refused is refused as if the item never came.
        /// </summary>
        public bool TryEnterWait(UUID agentId)
        {
            lock (m_waitLock)
            {
                m_waiting.TryGetValue(agentId, out int own);
                if (own >= MaxWaitingRequestsPerAgent || m_waitingInRegion >= MaxWaitingRequestsPerRegion)
                    return false;

                m_waiting[agentId] = own + 1;
                m_waitingInRegion++;
                return true;
            }
        }

        /// <summary>Leaves a wait <see cref="TryEnterWait"/> allowed. Leaving a wait that was not entered changes nothing.</summary>
        public void LeaveWait(UUID agentId)
        {
            lock (m_waitLock)
            {
                if (!m_waiting.TryGetValue(agentId, out int own))
                    return;

                if (own <= 1)
                    m_waiting.Remove(agentId);
                else
                    m_waiting[agentId] = own - 1;
                m_waitingInRegion--;
            }
        }

        /// <summary>The per-agent count of entries sent to <c>ModifyMaterialParams</c> in a minute.</summary>
        public AgentRateLimiter Limiter { get; } = new AgentRateLimiter();

        /// <summary>How many times in a minute a request of one agent may read the agent's inventory to look for a material item (a constant, not a setting).</summary>
        public const int InventoryReadsPerAgentPerMinute = 30;

        private readonly AgentRateLimiter m_inventoryReads = new AgentRateLimiter();

        /// <summary>
        /// Counts one read of the agent's inventory (and the library) for the rule that lets an agent name a material item of its own (<see cref="MaterialAssetUse"/>): the read is a database read of every folder and, when
        /// the asset is not in a material folder, of every item, so a request may make it once and an agent <see cref="InventoryReadsPerAgentPerMinute"/> times a minute. False over that: rule 4 does not hold for the request.
        /// </summary>
        public bool TryTakeInventoryRead(UUID agentId)
        {
            return m_inventoryReads.TryTake(agentId, InventoryReadsPerAgentPerMinute);
        }

        /// <summary>
        /// Applies <paramref name="assetId"/> to <paramref name="side"/> of the prim (every face for <c>-1</c>), or removes the material with the null id, and <b>replaces</b> the face's override with
        /// <paramref name="gltfOverride"/> (none when it is null or empty; the face of the record is set here). All the faces or none.
        /// </summary>
        public GltfChange SetMaterial(SceneObjectPart part, int side, UUID assetId, GltfOverride gltfOverride)
        {
            return SetMaterialCore(part, side, assetId, (face, current) => gltfOverride);
        }

        /// <summary>
        /// Applies <paramref name="assetId"/> to <paramref name="side"/> (every face for <c>-1</c>, the null id removes the material) as <see cref="SetMaterial"/> does, but each face's override is
        /// not the same one: it becomes what that face's own override has of its texture transforms (offset, scale and rotation of each of the four textures) and nothing else, which is what a script's
        /// <c>llSetRenderMaterial</c> does (the wiki: it clears the rest of the face's override). <b>Removing a material keeps the transforms too</b> (Second Life, beta grid, case clears-null): the face has
        /// then no material and an override that holds nothing but its texture transforms. All the faces or none, with every invariant of <see cref="SetMaterial"/>.
        /// </summary>
        public GltfChange SetMaterialKeepingTransforms(SceneObjectPart part, int side, UUID assetId)
        {
            return SetMaterialCore(part, side, assetId, (face, current) => TransformsOnly(current), true);
        }

        private static GltfOverride TransformsOnly(GltfOverride current)
        {
            if (current == null)
                return null;
            return new GltfOverride
            {
                BaseColorTransform = current.BaseColorTransform == null ? null : current.BaseColorTransform.Copy(),
                NormalTransform = current.NormalTransform == null ? null : current.NormalTransform.Copy(),
                MetallicRoughnessTransform = current.MetallicRoughnessTransform == null ? null : current.MetallicRoughnessTransform.Copy(),
                EmissiveTransform = current.EmissiveTransform == null ? null : current.EmissiveTransform.Copy(),
            };
        }

        /// <param name="overrideFor">The override a face gets, given the face and the override it holds now (null when it has none): called under the service's lock and never given a record to keep.</param>
        private GltfChange SetMaterialCore(SceneObjectPart part, int side, UUID assetId, Func<int, GltfOverride, GltfOverride> overrideFor, bool overrideAlsoOnRemoval = false)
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
                List<GltfOverride> held = overrides.ToList();
                overrides.RemoveAll(o => faces.Contains((int)o.Face));
                if (assetId != UUID.Zero || overrideAlsoOnRemoval)
                {
                    foreach (int face in faces)
                    {
                        GltfOverride given = overrideFor(face, held.FirstOrDefault(o => o.Face == (uint)face));
                        if (given == null)
                            continue;
                        GltfOverride copy = given.Copy();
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

                MarkChanged(part, materialsChanged, overridesChanged);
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

                MarkChanged(part, false, true);
                return GltfChange.Applied;
            }
        }

        /// <summary>
        /// Changes part of the override of <paramref name="side"/> (every face for <c>-1</c>): <paramref name="change"/> is called once for each face with a copy of that face's own override (an empty one
        /// when it has none) and edits it, so a script that sets one texture's values leaves the others as that face had them. What is left passes <see cref="GltfOverride.Normalise"/> and replaces the face's
        /// override (none when nothing is left in it). An override is for a face that has a material: a face without one is refused when the change leaves something on it, except under <c>-1</c>,
        /// which changes the faces that have one (and is refused when it leaves something on none of them); a change that leaves nothing is a clear and is allowed on any face. All the faces or none, with
        /// every invariant of <see cref="SetOverride"/>; <paramref name="change"/> is called under the service's lock and must not call back into it.
        /// <para>
        /// With <paramref name="transformsWithoutMaterial"/> (a script's: Second Life, beta grid, case n-no-material) a face that has no material is not refused: what is left of the change on it is its texture
        /// transforms, which the face keeps, and nothing else (a face with no material cannot hold a texture or a factor).
        /// </para>
        /// </summary>
        public GltfChange ChangeOverride(SceneObjectPart part, int side, Action<GltfOverride> change, bool transformsWithoutMaterial = false)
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
                List<GltfOverride> held = render.GetOverrides();

                // Each face's new override, on copies: nothing is written until every face has been through the change and the checks.
                Dictionary<int, GltfOverride> changed = new Dictionary<int, GltfOverride>();
                bool wanted = false;
                bool placed = false;
                foreach (int face in faces)
                {
                    GltfOverride copy = held.FirstOrDefault(o => o.Face == (uint)face)?.Copy() ?? new GltfOverride();
                    change(copy);
                    copy.Face = (uint)face;
                    if (transformsWithoutMaterial && !withMaterial.Contains(face))
                    {
                        copy = TransformsOnly(copy) ?? new GltfOverride();
                        copy.Face = (uint)face;
                    }
                    if (!copy.Normalise())
                        return GltfChange.BadOverride;
                    if (copy.IsEmpty)
                    {
                        changed[face] = null;
                        continue;
                    }
                    if (transformsWithoutMaterial && !withMaterial.Contains(face))
                    {
                        // Kept as it is: the transforms of a face with no material.
                        changed[face] = copy;
                        continue;
                    }
                    wanted = true;
                    if (withMaterial.Contains(face))
                    {
                        changed[face] = copy;
                        placed = true;
                    }
                    else if (side != -1)
                        return GltfChange.NoMaterialOnFace;
                }
                if (wanted && !placed)
                    return GltfChange.NoMaterialOnFace;

                List<GltfOverride> overrides = held.ToList();
                overrides.RemoveAll(o => changed.ContainsKey((int)o.Face));
                overrides.AddRange(changed.Values.Where(o => o != null));
                overrides.Sort((a, b) => a.Face.CompareTo(b.Face));
                if (!GltfOverrideMessage.Fits(overrides, faceCount))
                    return GltfChange.OverrideTooLarge;

                if (held.SequenceEqual(overrides))
                    return GltfChange.Applied;

                foreach (int face in changed.Keys)
                    render.RemoveOverride((uint)face);
                foreach (GltfOverride record in overrides.Where(o => changed.ContainsKey((int)o.Face)))
                    render.SetOverride(record);

                MarkChanged(part, false, true);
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
            if (!ParcelPrivacy.MaySeeAttachment(presence, part.ParentGroup))
                return;

            part.SendFullUpdate(presence.ControllingClient, presence.GenerateClientFlags(part.UUID), PrimUpdateFlags.ExtraData);
            // And its override message: the prim as it is, its whole set or an empty one, which puts the viewer's predicted override right as the object update puts the rest.
            SendOverridesTo(presence.ControllingClient, part);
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
        /// The one place a change is marked: the object is saved with its next backup, a change of a material goes to every viewer that has the prim as a full update with the extra data (the
        /// <c>0x80</c> parameter is part of it), and a change of an override marks the prim for the override message, which the object update cannot carry. That includes a material that was
        /// replaced or removed and took its face's override with it: the viewer keeps a face's override across a new material id, so it has to be told the set is smaller.
        /// </summary>
        private void MarkChanged(SceneObjectPart part, bool materialsChanged, bool overridesChanged)
        {
            part.ParentGroup.HasGroupChanged = true;
            if (materialsChanged)
                part.ScheduleFullUpdate(PrimUpdateFlags.ExtraData);
            if (overridesChanged)
                m_queue.Mark(part);
            // CHANGED_RENDER_MATERIAL: the face's material id or its override changed (the wiki), whoever changed it: a script or a viewer's edit.
            if (materialsChanged || overridesChanged)
                part.TriggerScriptChangedEvent(Changed.RENDER_MATERIAL);
        }
    }
}
