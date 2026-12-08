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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;
using Halcyon.Framework.Materials;
using log4net;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework
{
    public enum ProfileShape : byte
    {
        Circle = 0,
        Square = 1,
        IsometricTriangle = 2,
        EquilateralTriangle = 3,
        RightTriangle = 4,
        HalfCircle = 5
    }

    public enum HollowShape : byte
    {
        Same = 0,
        Circle = 16,
        Square = 32,
        Triangle = 48
    }

    public enum PCodeEnum : byte
    {
        Primitive = 9,
        Avatar = 47,
        Grass = 95,
        NewTree = 111,
        ParticleSystem = 143,
        Tree = 255
    }

    public enum Extrusion : byte
    {
        Straight = 16,
        Curve1 = 32,
        Curve2 = 48,
        Flexible = 128
    }

    [Serializable]
    public class PrimitiveBaseShape
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly UUID DEFAULT_TEXTURE_ID = new UUID("89556747-24cb-43ed-920b-47caed15465f");

        #region Properties

        // TextureEntries
        Primitive.TextureEntry m_textures;

        [XmlIgnore]
        public Primitive.TextureEntry Textures
        {
            get { return m_textures; }
            set
            {
                m_textures = value;
                m_textureEntryBytes = null;  // parallel data no longer in sync
            }
        }

        // Provided for better documentation/readability to document places where byte array accessors are used
        byte[] m_textureEntryBytes;  // persisted byte version of m_textures

        [XmlIgnore]
        public byte[] TextureEntryBytes
        {
            get
            {
                // Already calculated the bytes
                if (m_textureEntryBytes != null)
                    return m_textureEntryBytes;
                // need to recalc the bytes
                return m_textures.GetBytes();
            }
            set
            {
                m_textureEntryBytes = value;
                // Now initialize m_textures to match the byte[] m_textureEntry
                if (value == null)
                    m_textures = new Primitive.TextureEntry(UUID.Zero);
                else
                    m_textures = BytesToTextureEntry(value);
            }
        }

        // Called only during during serialization/deserialization/viewer packets
        // Provided for serialization compatibility, use Textures/TextureEntryBytes instead.
        public byte[] TextureEntry
        {
            get { return TextureEntryBytes; }
            set { TextureEntryBytes = value; }
        }

        public ushort PathBegin { set; get; }
        public byte PathCurve { get; set; }
        public ushort PathEnd { get; set; }
        public sbyte PathRadiusOffset { get; set; }
        public byte PathRevolutions { get; set; }
        public byte PathScaleX { get; set; }
        public byte PathScaleY { get; set; }
        public byte PathShearX { get; set; }
        public byte PathShearY { get; set; }
        public sbyte PathSkew { get; set; }
        public sbyte PathTaperX { get; set; }
        public sbyte PathTaperY { get; set; }
        public sbyte PathTwist { get; set; }
        public sbyte PathTwistBegin { get; set; }
        public byte PCode { get; set; }
        public ushort ProfileBegin { get; set; }
        public ushort ProfileEnd { get; set; }

        public byte ProfileCurve
        {
            get { return (byte)((byte)HollowShape | (byte)ProfileShape); }

            set
            {
                // Handle hollow shape component
                byte hollowShapeByte = (byte)(value & 0xf0);

                if (!Enum.IsDefined(typeof(HollowShape), hollowShapeByte))
                {
                    m_log.WarnFormat(
                        "[SHAPE]: Attempt to set a ProfileCurve with a hollow shape value of {0}, which isn't a valid enum.  Replacing with default shape.",
                        hollowShapeByte);

                    this.HollowShape = HollowShape.Same;
                }
                else
                {
                    this.HollowShape = (HollowShape)hollowShapeByte;
                }

                // Handle profile shape component
                byte profileShapeByte = (byte)(value & 0xf);

                if (!Enum.IsDefined(typeof(ProfileShape), profileShapeByte))
                {
                    m_log.WarnFormat(
                        "[SHAPE]: Attempt to set a ProfileCurve with a profile shape value of {0}, which isn't a valid enum.  Replacing with square.",
                        profileShapeByte);

                    this.ProfileShape = ProfileShape.Square;
                }
                else
                {
                    this.ProfileShape = (ProfileShape)profileShapeByte;
                }
            }
        }

        public ushort ProfileHollow { get; set; }
        public ProfileShape ProfileShape { get; set; }
        public HollowShape HollowShape { get; set; }

        [XmlIgnore]
        public Vector3 Scale { get; set; }

        [XmlElement("Scale")]
        public XmlVector3 XmlScale
        {
            get { return Scale; }
            set { Scale = value; }
        }
        public byte State { get; set; }

        // Physics
        public PhysicsShapeType PreferredPhysicsShape { get; set; }

        // Materials
        [XmlIgnore]
        public RenderMaterials RenderMaterials { get; set; }

        // Used for XML Serialization
        public byte[] RenderMaterialsBytes
        {
            get { return RenderMaterials.ToBytes(); }
            set { RenderMaterials = RenderMaterials.FromBytes(value, 0); }
        }

        // Sculpted
        public bool SculptEntry { get; set; }
        public UUID SculptTexture { get; set; }
        public byte SculptType { get; set; }

        [XmlIgnore]
        public byte[] SculptData { get; set; }

        // Mesh
        public int VertexCount { get; set; }
        public int HighLODBytes { get; set; }
        public int MidLODBytes { get; set; }
        public int LowLODBytes { get; set; }
        public int LowestLODBytes { get; set; }

        // Flexi
        public bool FlexiEntry { get; set; }
        public int FlexiSoftness { get; set; }
        public float FlexiTension { get; set; }
        public float FlexiDrag { get; set; }
        public float FlexiGravity { get; set; }
        public float FlexiWind { get; set; }
        public float FlexiForceX { get; set; }
        public float FlexiForceY { get; set; }
        public float FlexiForceZ { get; set; }

        //Bright n sparkly
        public bool LightEntry { get; set; }
        public float LightColorR { get; set; }
        public float LightColorG { get; set; }
        public float LightColorB { get; set; }

        float _lightColorA = 1f;
        public float LightColorA
        {
            get { return _lightColorA; }
            set { _lightColorA = value; }
        }

        public float LightRadius { get; set; }
        public float LightCutoff { get; set; }
        public float LightFalloff { get; set; }

        float _lightIntensity = 1f;
        public float LightIntensity
        {
            get { return _lightIntensity; }
            set { _lightIntensity = Math.Min(value, 1.0f); }
        }

        // Light Projection Filter
        public bool ProjectionEntry { get; set; }

        /// <summary>
        /// Gets or sets the UUID of the texture the projector emits.
        /// </summary>
        /// <value>The projection texture UUID.</value>
        public UUID ProjectionTextureUUID { get; set; }

        /// <summary>
        /// Gets or sets the projection Field of View in radians.
        /// Valid range is from 0.0 to 3.0. Invalid values are clamped to the valid range.
        /// </summary>
        /// <value>The projection FOV.</value>
        float _projectionFOV;
        public float ProjectionFOV
        {
            get { return _projectionFOV; }
            set { _projectionFOV = Util.Clip(value, 0.0f, 3.0f); }
        }

        /// <summary>
        /// Gets or sets the projection focus - aka how far away from the source prim the texture will be sharp.  Beyond this value the texture and its border will gradually get blurry out to the limit of the effective range.
        /// </summary>
        /// <value>The projection focus distance in meters.</value>
        public float ProjectionFocus { get; set; }

        /// <summary>
        /// Gets or sets the projection ambiance - the brightness of a very blurred edition of the projected texture that is placed on all faces of all objects within the projector's FOV and effective range.
        /// Valid range is from 0.0 on up. Invalid values are clamped to the valid range.
        /// </summary>
        /// <value>The projection ambiance brightness.</value>
        float _projectionAmb;
        public float ProjectionAmbiance
        {
            get { return _projectionAmb; }
            set { _projectionAmb = Math.Max(0.0f, value); }
        }

        /// <summary>
        /// Entries to store media textures on each face
        /// </summary>
        /// Do not change this value directly - always do it through an IMoapModule.
        /// Lock before manipulating.
        public PrimMedia Media { get; set; }

        /// <summary>The extra parameter type of the extended mesh parameter (the viewer's <c>PARAMS_EXTENDED_MESH</c>), whose one field marks a linkset as animated mesh.</summary>
        public const ushort ExtendedMeshParamType = 0x70;

        /// <summary>The one flag the extended mesh parameter defines (the viewer's <c>ANIMATED_MESH_ENABLED_FLAG</c>); every other bit is dropped when read.</summary>
        public const uint AnimatedMeshEnabledFlag = 1;

        /// <summary>The size of the extended mesh parameter's data: one little-endian 32-bit flag word.</summary>
        public const int ExtendedMeshParamSize = 4;

        /// <summary>
        /// The extended mesh parameter's flag word (handoff brief 15, animated mesh). Zero, the default, is "no parameter": it is not in the extra parameters sent
        /// to viewers and not in the object XML, so an object that is not animated is stored and sent exactly as before. Only the root prim's value means anything.
        /// Persisted in the extra parameters bytes (the region database and the Thoosa snapshot) and as <c>ExtendedMeshFlags</c> in object XML.
        /// </summary>
        [DefaultValue(0u)]
        public uint ExtendedMeshFlags
        {
            get { return m_extendedMeshFlags; }
            // Only the defined bit is ever kept, from whatever source: object XML, a stored blob, a viewer's parameter. A word read from storage with other bits
            // set (4294967294, say) is a word with none, so a junk bit never reaches a viewer and never makes the shape differ from one that was never marked.
            set { m_extendedMeshFlags = value & AnimatedMeshEnabledFlag; }
        }

        private uint m_extendedMeshFlags;

        /// <summary>True when the extended mesh parameter marks this prim (when it is a root) as an animated object.</summary>
        [XmlIgnore]
        public bool AnimatedMeshEnabled
        {
            get { return (ExtendedMeshFlags & AnimatedMeshEnabledFlag) != 0; }
        }

        /// <summary>The extra parameter type of a face's PBR material (the viewer's <c>PARAMS_RENDER_MATERIAL</c>): a count byte, then for each entry a face index byte and the 16 bytes of the material asset's id.</summary>
        public const ushort RenderMaterialParamType = 0x80;

        /// <summary>The most entries the parameter holds (the viewer's <c>pack</c> caps the count at 14).</summary>
        public const int MaxGltfMaterialEntries = 14;

        /// <summary>The whole extra parameters field of an object update is one variable block of at most this many bytes (<c>message_template.msg</c>).</summary>
        public const int MaxExtraParamsBytes = 255;

        private const int GltfMaterialEntrySize = 17;   // a face index byte and a 16 byte id

        // Replaced whole, never changed in place: a reader holding the array sees one consistent list.
        private GltfFaceMaterial[] m_gltfMaterials = new GltfFaceMaterial[0];

        /// <summary>
        /// The material asset each face names (handoff brief 17 stage a, ADR 0042 point 1): sorted by face, at most one entry per face, never a null asset, at most 14 entries,
        /// every face below 45. Empty, the default, is "no parameter": it is not in the extra parameters sent to viewers and not in the object XML, so an object with no PBR is stored
        /// and sent exactly as before. Persisted in the extra parameters bytes (the region database and the Thoosa snapshot) and as <c>GltfMaterials</c> in object XML.
        /// </summary>
        [XmlIgnore]
        public IReadOnlyList<GltfFaceMaterial> GltfMaterials
        {
            get { return m_gltfMaterials; }
        }

        /// <summary>
        /// Sets a face's material asset, replacing what it had; the null id removes it (and removing what is not there is no error). Returns false, and changes nothing,
        /// for a face of 45 or more and for a fifteenth entry.
        /// </summary>
        public bool SetGltfMaterial(byte face, UUID asset)
        {
            if (face >= GltfOverride.MaxFaces)
                return false;

            List<GltfFaceMaterial> list = new List<GltfFaceMaterial>(m_gltfMaterials);
            bool had = list.RemoveAll(m => m.Face == face) > 0;
            if (asset != UUID.Zero)
            {
                if (!had && list.Count >= MaxGltfMaterialEntries)
                    return false;
                list.Add(new GltfFaceMaterial(face, asset));
                list.Sort((a, b) => a.Face.CompareTo(b.Face));
            }
            m_gltfMaterials = list.ToArray();
            return true;
        }

        /// <summary>
        /// Would <paramref name="count"/> material entries, with the shape's other extra parameters as they are, still fit the 255 bytes of the extra parameters field whole? (The writer would otherwise cut them.)
        /// What a change that adds materials asks first, so it refuses instead of storing entries that are never sent.
        /// </summary>
        public bool GltfMaterialEntriesFit(int count)
        {
            if (count <= 0)
                return true;
            if (count > MaxGltfMaterialEntries)
                return false;

            // The other parameters as ExtraParamsToBytes counts them: the count byte, and for each a type (2), a size (4) and its data.
            uint length = 1;
            if (FlexiEntry)
                length += 2 + 4 + 16;
            if (LightEntry)
                length += 2 + 4 + 16;
            if (SculptEntry)
                length += 2 + 4 + 17;
            if (ProjectionEntry)
                length += 2 + 4 + 28;
            if (ExtendedMeshFlags != 0)
                length += 2 + 4 + ExtendedMeshParamSize;
            if (m_reflectionProbe)
                length += 2 + 4 + ReflectionProbeParamSize;

            return length + 2 + 4 + 1 + (uint)(GltfMaterialEntrySize * count) <= MaxExtraParamsBytes;
        }

        /// <summary>Removes every face's material.</summary>
        public void ClearGltfMaterials()
        {
            m_gltfMaterials = new GltfFaceMaterial[0];
        }

        // Every read of the entries, from a stored blob or from object XML, comes through here: a face of 45 or more, a null id and a repeated face (the first is kept) are dropped.
        private static GltfFaceMaterial[] StrictGltfMaterials(IEnumerable<KeyValuePair<int, UUID>> entries)
        {
            List<GltfFaceMaterial> list = new List<GltfFaceMaterial>();
            foreach (KeyValuePair<int, UUID> entry in entries)
            {
                if (entry.Key < 0 || entry.Key >= GltfOverride.MaxFaces || entry.Value == UUID.Zero || list.Any(m => m.Face == entry.Key))
                    continue;
                list.Add(new GltfFaceMaterial((byte)entry.Key, entry.Value));
            }
            list.Sort((a, b) => a.Face.CompareTo(b.Face));
            return list.ToArray();
        }

        /// <summary>The object XML form of <see cref="GltfMaterials"/>: one <c>Face</c> per entry with its <c>Index</c> and <c>Asset</c>.</summary>
        public class GltfMaterialsXml
        {
            [XmlElement("Face")]
            public List<GltfFaceXml> Faces = new List<GltfFaceXml>();
        }

        public class GltfFaceXml
        {
            public int Index;
            public UUID Asset;
        }

        /// <summary>
        /// Object XML has no extra parameters blob, so the materials have an element of their own, written only when there is an entry (after <c>ExtendedMeshFlags</c>, so
        /// the order of every existing element is unchanged). Read with the blob's rules: more than 14 entries are ignored as a whole; an entry whose face is 45 or more or below
        /// zero, whose asset is missing or null, or that repeats a face is dropped.
        /// </summary>
        [XmlElement("GltfMaterials")]
        public GltfMaterialsXml XmlGltfMaterials
        {
            get
            {
                GltfMaterialsXml xml = new GltfMaterialsXml();
                foreach (GltfFaceMaterial material in m_gltfMaterials)
                    xml.Faces.Add(new GltfFaceXml { Index = material.Face, Asset = material.Asset });
                return xml;
            }
            set
            {
                if (value == null || value.Faces == null || value.Faces.Count > MaxGltfMaterialEntries)
                {
                    m_gltfMaterials = new GltfFaceMaterial[0];
                    return;
                }
                m_gltfMaterials = StrictGltfMaterials(value.Faces.Where(f => f != null).Select(f => new KeyValuePair<int, UUID>(f.Index, f.Asset)));
            }
        }

        public bool ShouldSerializeXmlGltfMaterials()
        {
            return m_gltfMaterials.Length > 0;
        }

        /// <summary>The extra parameter type of a reflection probe (the viewer's <c>PARAMS_REFLECTION_PROBE</c>): an ambiance (a 32-bit float), a clip distance (a 32-bit float) and a flag byte, little-endian.</summary>
        public const ushort ReflectionProbeParamType = 0x90;

        /// <summary>The size of a reflection probe's data: 4 + 4 + 1 bytes.</summary>
        public const int ReflectionProbeParamSize = 9;

        /// <summary>The probe's flags (the viewer's <c>EFlags</c>, and <c>PRIM_REFLECTION_PROBE_BOX</c>, <c>_DYNAMIC</c> and <c>_MIRROR</c>): a box volume, dynamic objects drawn into it, a mirror.</summary>
        public const byte ReflectionProbeBox = 1;
        public const byte ReflectionProbeDynamic = 2;
        public const byte ReflectionProbeMirror = 4;

        /// <summary>The bits of the probe's flag byte that mean something; the others are dropped from whatever source they come.</summary>
        public const byte ReflectionProbeFlagMask = ReflectionProbeBox | ReflectionProbeDynamic | ReflectionProbeMirror;

        /// <summary>The range of a probe's ambiance (the viewer clamps to it) and of its clip distance, in metres.</summary>
        public const float ReflectionProbeMaxAmbiance = 100f;
        public const float ReflectionProbeMaxClipDistance = 1024f;

        private bool m_reflectionProbe;
        private float m_probeAmbiance;
        private float m_probeClipDistance;
        private byte m_probeFlags;

        /// <summary>True when the prim is a reflection probe (the extra parameter is in use). False, the default, is "no parameter": it is not in the extra parameters sent to viewers and not in object XML.</summary>
        [XmlIgnore]
        public bool ReflectionProbeEntry
        {
            get { return m_reflectionProbe; }
        }

        /// <summary>The brightness the probe adds to the surfaces in its volume, 0 to 100; 0 when the prim is no probe.</summary>
        [XmlIgnore]
        public float ReflectionProbeAmbiance
        {
            get { return m_reflectionProbe ? m_probeAmbiance : 0f; }
        }

        /// <summary>The distance from the probe's centre inside which nothing is drawn into its image, 0 to 1024 metres; 0 when the prim is no probe.</summary>
        [XmlIgnore]
        public float ReflectionProbeClipDistance
        {
            get { return m_reflectionProbe ? m_probeClipDistance : 0f; }
        }

        /// <summary>The probe's flags, a combination of <see cref="ReflectionProbeBox"/>, <see cref="ReflectionProbeDynamic"/> and <see cref="ReflectionProbeMirror"/>; 0 when the prim is no probe.</summary>
        [XmlIgnore]
        public byte ReflectionProbeFlags
        {
            get { return m_reflectionProbe ? m_probeFlags : (byte)0; }
        }

        /// <summary>Makes the prim a reflection probe, or changes it. Out of range values are brought into range (a number that is not a number is 0) and a flag nobody defined is dropped.</summary>
        public void SetReflectionProbe(float ambiance, float clipDistance, int flags)
        {
            m_reflectionProbe = true;
            m_probeAmbiance = ProbeRange(ambiance, ReflectionProbeMaxAmbiance);
            m_probeClipDistance = ProbeRange(clipDistance, ReflectionProbeMaxClipDistance);
            m_probeFlags = (byte)(flags & ReflectionProbeFlagMask);
        }

        /// <summary>Takes the probe off. Nothing of it is kept: a probe that is later turned on again starts from the numbers it is given (what is stored, in a blob or object XML, has no probe's numbers either).</summary>
        public void ClearReflectionProbe()
        {
            m_reflectionProbe = false;
            m_probeAmbiance = 0f;
            m_probeClipDistance = 0f;
            m_probeFlags = 0;
        }

        private static float ProbeRange(float value, float max)
        {
            return float.IsNaN(value) ? 0f : Math.Clamp(value, 0f, max);
        }

        /// <summary>The object XML form of a probe: written, after every other element, only when the prim is a probe.</summary>
        public class ReflectionProbeXml
        {
            public float Ambiance;
            public float ClipDistance;
            public int Flags;
        }

        /// <summary>
        /// Object XML has no extra parameters blob, so a probe has an element of its own, written only when the prim is a probe, after <c>GltfMaterials</c> (so the order of every existing element is unchanged).
        /// Read with the blob's rules: the numbers are brought into range, and an element that is there, even empty, is a probe.
        /// </summary>
        [XmlElement("ReflectionProbe")]
        public ReflectionProbeXml XmlReflectionProbe
        {
            get { return new ReflectionProbeXml { Ambiance = m_probeAmbiance, ClipDistance = m_probeClipDistance, Flags = m_probeFlags }; }
            set
            {
                if (value == null)
                    ClearReflectionProbe();
                else
                    SetReflectionProbe(value.Ambiance, value.ClipDistance, value.Flags);
            }
        }

        public bool ShouldSerializeXmlReflectionProbe()
        {
            return m_reflectionProbe;
        }

        private void ReadReflectionProbeData(byte[] data, int pos)
        {
            SetReflectionProbe(
                System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)),
                System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + 4, 4)),
                data[pos + 8]);
        }

        #endregion

        #region Constructors

        public PrimitiveBaseShape()
        {
            SculptTexture = UUID.Zero;
            SculptData = new byte[0];
            PCode = (byte)PCodeEnum.Primitive;
            ExtraParams = new byte[1];
            Textures = new Primitive.TextureEntry(DEFAULT_TEXTURE_ID);
            RenderMaterials = new RenderMaterials();
        }

        /// <summary>
        /// Construct a PrimitiveBaseShape object from a LibreMetaverse.Primitive object
        /// </summary>
        /// <param name="prim"></param>
        public PrimitiveBaseShape(Primitive prim)
        {
            //            m_log.DebugFormat("[PRIMITIVE BASE SHAPE]: Creating from {0}", prim.ID);
            PCode = (byte)prim.PrimData.PCode;
            ExtraParams = new byte[1];

            State = prim.PrimData.State;
            PathBegin = Primitive.PackBeginCut(prim.PrimData.PathBegin);
            PathEnd = Primitive.PackEndCut(prim.PrimData.PathEnd);
            PathScaleX = Primitive.PackPathScale(prim.PrimData.PathScaleX);
            PathScaleY = Primitive.PackPathScale(prim.PrimData.PathScaleY);
            PathShearX = (byte)Primitive.PackPathShear(prim.PrimData.PathShearX);
            PathShearY = (byte)Primitive.PackPathShear(prim.PrimData.PathShearY);
            PathSkew = Primitive.PackPathTwist(prim.PrimData.PathSkew);
            ProfileBegin = Primitive.PackBeginCut(prim.PrimData.ProfileBegin);
            ProfileEnd = Primitive.PackEndCut(prim.PrimData.ProfileEnd);
            Scale = prim.Scale;
            PathCurve = (byte)prim.PrimData.PathCurve;
            ProfileCurve = (byte)prim.PrimData.ProfileCurve;
            ProfileHollow = Primitive.PackProfileHollow(prim.PrimData.ProfileHollow);
            PathRadiusOffset = Primitive.PackPathTwist(prim.PrimData.PathRadiusOffset);
            PathRevolutions = Primitive.PackPathRevolutions(prim.PrimData.PathRevolutions);
            PathTaperX = Primitive.PackPathTaper(prim.PrimData.PathTaperX);
            PathTaperY = Primitive.PackPathTaper(prim.PrimData.PathTaperY);
            PathTwist = Primitive.PackPathTwist(prim.PrimData.PathTwist);
            PathTwistBegin = Primitive.PackPathTwist(prim.PrimData.PathTwistBegin);

            Textures = prim.Textures;   // also updates TextureEntry (and TextureEntryBytes)

            if (prim.Sculpt != null)
            {
                SculptEntry = (prim.Sculpt.Type != LibreMetaverse.SculptType.None);
                SculptData = prim.Sculpt.GetBytes();
                SculptTexture = prim.Sculpt.SculptTexture;
                SculptType = (byte)prim.Sculpt.Type;
            }
            else
            {
                SculptType = (byte)LibreMetaverse.SculptType.None;
                SculptTexture = UUID.Zero;
                SculptData = new byte[0];
            }

            RenderMaterials = new RenderMaterials();
        }

        #endregion


        private Primitive.TextureEntry BytesToTextureEntry(byte[] data)
        {
            try
            {
                return new Primitive.TextureEntry(data, 0, data.Length);
            }
            catch
            {
                m_log.WarnFormat("[SHAPE]: Failed to decode texture entries, length={0}", (data == null) ? 0 : data.Length);
                return new Primitive.TextureEntry(UUID.Zero);
            }
        }

        public static PrimitiveBaseShape Default
        {
            get
            {
                PrimitiveBaseShape boxShape = CreateBox();

                boxShape.SetScale(0.5f);

                return boxShape;
            }
        }

        public static PrimitiveBaseShape Create()
        {
            PrimitiveBaseShape shape = new PrimitiveBaseShape();
            return shape;
        }

        public static PrimitiveBaseShape CreateBox()
        {
            PrimitiveBaseShape shape = Create();

            shape.PathCurve = (byte) Extrusion.Straight;
            shape.ProfileShape = ProfileShape.Square;
            shape.PathScaleX = 100;
            shape.PathScaleY = 100;

            return shape;
        }

        public static PrimitiveBaseShape CreateSphere()
        {
            PrimitiveBaseShape shape = Create();

            shape.PathCurve = (byte) Extrusion.Curve1;
            shape.ProfileShape = ProfileShape.HalfCircle;
            shape.PathScaleX = 100;
            shape.PathScaleY = 100;

            return shape;
        }

        public static PrimitiveBaseShape CreateCylinder()
        {
            PrimitiveBaseShape shape = Create();

            shape.PathCurve = (byte) Extrusion.Curve1;
            shape.ProfileShape = ProfileShape.Square;

            shape.PathScaleX = 100;
            shape.PathScaleY = 100;

            return shape;
        }

        public void SetScale(float side)
        {
            Scale = new Vector3(side, side, side);
        }

        public void SetHeight(float height)
        {
            Scale = new Vector3(Scale.X, Scale.Y, height);
        }

        public void SetRadius(float radius)
        {
            float diameter = radius * 2f;
            Scale = new Vector3(diameter, diameter, Scale.Z);
        }

        public PrimitiveBaseShape Copy()
        {
            PrimitiveBaseShape shape = (PrimitiveBaseShape)MemberwiseClone();
            shape.TextureEntryBytes = (byte[])TextureEntryBytes.Clone();
            shape.Media = new PrimMedia(Media);
            shape.RenderMaterials = RenderMaterials.Copy();
            shape.m_gltfMaterials = (GltfFaceMaterial[])m_gltfMaterials.Clone();

            return shape;
        }

        public static PrimitiveBaseShape CreateCylinder(float radius, float height)
        {
            PrimitiveBaseShape shape = CreateCylinder();

            shape.SetHeight(height);
            shape.SetRadius(radius);

            return shape;
        }

        public void SetPathRange(Vector3 pathRange)
        {
            PathBegin = Primitive.PackBeginCut(pathRange.X);
            PathEnd = Primitive.PackEndCut(pathRange.Y);
        }

        public void SetPathRange(float begin, float end)
        {
            PathBegin = Primitive.PackBeginCut(begin);
            PathEnd = Primitive.PackEndCut(end);
        }

        public void SetSculptProperties(byte sculptType, UUID SculptTextureUUID)
        {
            SculptType = sculptType;
            SculptTexture = SculptTextureUUID;
        }

        public void SetProfileRange(Vector3 profileRange)
        {
            ProfileBegin = Primitive.PackBeginCut(profileRange.X);
            ProfileEnd = Primitive.PackEndCut(profileRange.Y);
        }

        public void SetProfileRange(float begin, float end)
        {
            ProfileBegin = Primitive.PackBeginCut(begin);
            ProfileEnd = Primitive.PackEndCut(end);
        }

        [XmlIgnore]
        public byte[] ExtraParams
        {
            get
            {
                return ExtraParamsToBytes();
            }
            set
            {
                ReadInExtraParamsBytes(value);
            }
        }



        /// <summary>
        /// Calculate a hash value over fields that can affect the underlying physics shape.
        /// Things like RenderMaterials and TextureEntry data are not included.
        /// </summary>
        /// <param name="size"></param>
        /// <param name="lod"></param>
        /// <returns>ulong - a calculated hash value</returns>
        public ulong GetMeshKey(Vector3 size, float lod)
        {
            ulong hash = 5381;

            hash = djb2(hash, this.PathCurve);
            hash = djb2(hash, (byte)((byte)this.HollowShape | (byte)this.ProfileShape));
            hash = djb2(hash, this.PathBegin);
            hash = djb2(hash, this.PathEnd);
            hash = djb2(hash, this.PathScaleX);
            hash = djb2(hash, this.PathScaleY);
            hash = djb2(hash, this.PathShearX);
            hash = djb2(hash, this.PathShearY);
            hash = djb2(hash, (byte)this.PathTwist);
            hash = djb2(hash, (byte)this.PathTwistBegin);
            hash = djb2(hash, (byte)this.PathRadiusOffset);
            hash = djb2(hash, (byte)this.PathTaperX);
            hash = djb2(hash, (byte)this.PathTaperY);
            hash = djb2(hash, this.PathRevolutions);
            hash = djb2(hash, (byte)this.PathSkew);
            hash = djb2(hash, this.ProfileBegin);
            hash = djb2(hash, this.ProfileEnd);
            hash = djb2(hash, this.ProfileHollow);

            // TODO: Separate scale out from the primitive shape data (after
            // scaling is supported at the physics engine level)
            byte[] scaleBytes = size.GetBytes();
            for (int i = 0; i < scaleBytes.Length; i++)
                hash = djb2(hash, scaleBytes[i]);

            // Include LOD in hash, accounting for endianness
            byte[] lodBytes = new byte[4];
            Buffer.BlockCopy(BitConverter.GetBytes(lod), 0, lodBytes, 0, 4);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(lodBytes, 0, 4);
            }
            for (int i = 0; i < lodBytes.Length; i++)
                hash = djb2(hash, lodBytes[i]);

            // include sculpt UUID
            if (this.SculptEntry)
            {
                scaleBytes = this.SculptTexture.GetBytes();
                for (int i = 0; i < scaleBytes.Length; i++)
                    hash = djb2(hash, scaleBytes[i]);

                hash = djb2(hash, this.SculptType);
            }

            return hash;
        }

        private ulong djb2(ulong hash, byte c)
        {
            return ((hash << 5) + hash) + (ulong)c;
        }

        private ulong djb2(ulong hash, ushort c)
        {
            hash = ((hash << 5) + hash) + (ulong)((byte)c);
            return ((hash << 5) + hash) + (ulong)(c >> 8);
        }

        public byte[] ExtraParamsToBytes()
        {
//            m_log.DebugFormat("[EXTRAPARAMS]: Called ExtraParamsToBytes()");

            bool hasSculptEntry = false;

            ushort FlexiEP = 0x10;
            ushort LightEP = 0x20;
            ushort SculptEP = 0x30;
            ushort ProjectionEP = 0x40;

            int i = 0;
            uint TotalBytesLength = 1; // ExtraParamsNum

            uint ExtraParamsNum = 0;
            if (FlexiEntry)
            {
                ExtraParamsNum++;
                TotalBytesLength += 16;// data
                TotalBytesLength += 2 + 4; // type
            }

            if (LightEntry)
            {
                ExtraParamsNum++;
                TotalBytesLength += 16;// data
                TotalBytesLength += 2 + 4; // type
            }

            if (SculptEntry)
            {
                hasSculptEntry = true;
                ExtraParamsNum++;
                TotalBytesLength += 17;// data
                TotalBytesLength += 2 + 4; // type
            }

            if (ProjectionEntry)
            {
                ExtraParamsNum++;
                TotalBytesLength += 28;// data
                TotalBytesLength += 2 + 4;// type
            }

            if (ExtendedMeshFlags != 0)
            {
                ExtraParamsNum++;
                TotalBytesLength += ExtendedMeshParamSize;// data
                TotalBytesLength += 2 + 4;// type
            }

            if (m_reflectionProbe)
            {
                ExtraParamsNum++;
                TotalBytesLength += ReflectionProbeParamSize;// data
                TotalBytesLength += 2 + 4;// type
            }

            // A face's PBR material is the last parameter, written only when there is an entry. The whole field is at most 255 bytes: if the entries would not fit,
            // they are dropped from the highest face down until they do (only a hostile stored blob can come to this: the worst real prims are 239 and 233 bytes).
            GltfFaceMaterial[] gltfMaterials = m_gltfMaterials;
            int gltfCount = gltfMaterials.Length;
            while (gltfCount > 0 && TotalBytesLength + 2 + 4 + 1 + GltfMaterialEntrySize * gltfCount > MaxExtraParamsBytes)
                gltfCount--;
            if (gltfCount < gltfMaterials.Length)
                m_log.DebugFormat("[SHAPE]: {0} of {1} PBR material entries do not fit the {2} byte extra parameters limit and are not sent or stored in them.", gltfMaterials.Length - gltfCount, gltfMaterials.Length, MaxExtraParamsBytes);
            if (gltfCount > 0)
            {
                ExtraParamsNum++;
                TotalBytesLength += 2 + 4 + 1 + (uint)(GltfMaterialEntrySize * gltfCount);// type, size, count and entries
            }

            byte[] returnbytes = new byte[TotalBytesLength];

            // uint paramlength = ExtraParamsNum;

            // Stick in the number of parameters
            returnbytes[i++] = (byte)ExtraParamsNum;

            if (FlexiEntry)
            {
                byte[] FlexiData = GetFlexiBytes();

                returnbytes[i++] = (byte)(FlexiEP % 256);
                returnbytes[i++] = (byte)((FlexiEP >> 8) % 256);

                returnbytes[i++] = (byte)(FlexiData.Length % 256);
                returnbytes[i++] = (byte)((FlexiData.Length >> 8) % 256);
                returnbytes[i++] = (byte)((FlexiData.Length >> 16) % 256);
                returnbytes[i++] = (byte)((FlexiData.Length >> 24) % 256);
                Array.Copy(FlexiData, 0, returnbytes, i, FlexiData.Length);
                i += FlexiData.Length;
            }

            if (LightEntry)
            {
                byte[] LightData = GetLightBytes();

                returnbytes[i++] = (byte)(LightEP % 256);
                returnbytes[i++] = (byte)((LightEP >> 8) % 256);

                returnbytes[i++] = (byte)(LightData.Length % 256);
                returnbytes[i++] = (byte)((LightData.Length >> 8) % 256);
                returnbytes[i++] = (byte)((LightData.Length >> 16) % 256);
                returnbytes[i++] = (byte)((LightData.Length >> 24) % 256);
                Array.Copy(LightData, 0, returnbytes, i, LightData.Length);
                i += LightData.Length;
            }

            if (hasSculptEntry)
            {
                byte[] SculptData = GetSculptBytes();

                returnbytes[i++] = (byte)(SculptEP % 256);
                returnbytes[i++] = (byte)((SculptEP >> 8) % 256);

                returnbytes[i++] = (byte)(SculptData.Length % 256);
                returnbytes[i++] = (byte)((SculptData.Length >> 8) % 256);
                returnbytes[i++] = (byte)((SculptData.Length >> 16) % 256);
                returnbytes[i++] = (byte)((SculptData.Length >> 24) % 256);
                Array.Copy(SculptData, 0, returnbytes, i, SculptData.Length);
                i += SculptData.Length;
            }

            if (ProjectionEntry)
            {
                byte[] ProjectionData = GetProjectionBytes();

                returnbytes[i++] = (byte)(ProjectionEP % 256);
                returnbytes[i++] = (byte)((ProjectionEP >> 8) % 256);
                returnbytes[i++] = (byte)((ProjectionData.Length) % 256);
                returnbytes[i++] = (byte)((ProjectionData.Length >> 16) % 256);
                returnbytes[i++] = (byte)((ProjectionData.Length >> 20) % 256);
                returnbytes[i++] = (byte)((ProjectionData.Length >> 24) % 256);
                Array.Copy(ProjectionData, 0, returnbytes, i, ProjectionData.Length);
                i += ProjectionData.Length;
            }

            if (ExtendedMeshFlags != 0)
            {
                // type (2 bytes), size (4), then the flag word, all little-endian
                returnbytes[i++] = (byte)(ExtendedMeshParamType % 256);
                returnbytes[i++] = (byte)((ExtendedMeshParamType >> 8) % 256);
                returnbytes[i++] = (byte)ExtendedMeshParamSize;
                returnbytes[i++] = 0;
                returnbytes[i++] = 0;
                returnbytes[i++] = 0;
                returnbytes[i++] = (byte)(ExtendedMeshFlags & 0xFF);
                returnbytes[i++] = (byte)((ExtendedMeshFlags >> 8) & 0xFF);
                returnbytes[i++] = (byte)((ExtendedMeshFlags >> 16) & 0xFF);
                returnbytes[i++] = (byte)((ExtendedMeshFlags >> 24) & 0xFF);
            }

            if (m_reflectionProbe)
            {
                // type (2 bytes), size (4), then the ambiance and the clip distance as floats and the flag byte, all little-endian
                returnbytes[i++] = (byte)(ReflectionProbeParamType & 0xFF);
                returnbytes[i++] = (byte)((ReflectionProbeParamType >> 8) & 0xFF);
                returnbytes[i++] = (byte)ReflectionProbeParamSize;
                returnbytes[i++] = 0;
                returnbytes[i++] = 0;
                returnbytes[i++] = 0;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(returnbytes.AsSpan(i, 4), m_probeAmbiance);
                i += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(returnbytes.AsSpan(i, 4), m_probeClipDistance);
                i += 4;
                returnbytes[i++] = m_probeFlags;
            }

            if (gltfCount > 0)
            {
                // type (2 bytes), size (4) = 1 + 17n, then the count byte and n times the face index byte and the id's 16 bytes, all little-endian
                uint gltfSize = (uint)(1 + GltfMaterialEntrySize * gltfCount);
                returnbytes[i++] = (byte)(RenderMaterialParamType & 0xFF);
                returnbytes[i++] = (byte)((RenderMaterialParamType >> 8) & 0xFF);
                returnbytes[i++] = (byte)(gltfSize & 0xFF);
                returnbytes[i++] = (byte)((gltfSize >> 8) & 0xFF);
                returnbytes[i++] = (byte)((gltfSize >> 16) & 0xFF);
                returnbytes[i++] = (byte)((gltfSize >> 24) & 0xFF);
                returnbytes[i++] = (byte)gltfCount;
                for (int n = 0; n < gltfCount; n++)
                {
                    returnbytes[i++] = gltfMaterials[n].Face;
                    gltfMaterials[n].Asset.GetBytes().CopyTo(returnbytes, i);
                    i += 16;
                }
            }

            if (!FlexiEntry && !LightEntry && !SculptEntry && !ProjectionEntry && ExtendedMeshFlags == 0 && !m_reflectionProbe && gltfCount == 0)
            {
                byte[] returnbyte = new byte[1];
                returnbyte[0] = 0;
                return returnbyte;
            }

            return returnbytes;
        }

        public void ReadInUpdateExtraParam(ushort type, bool inUse, byte[] data)
        {
            const ushort FlexiEP = 0x10;
            const ushort LightEP = 0x20;
            const ushort SculptEP = 0x30;
            const ushort ProjectionEP = 0x40;

            switch (type)
            {
                case FlexiEP:
                    if (!inUse)
                    {
                        FlexiEntry = false;
                        return;
                    }
                    ReadFlexiData(data, 0);
                    break;

                case LightEP:
                    if (!inUse)
                    {
                        LightEntry = false;
                        return;
                    }
                    ReadLightData(data, 0);
                    break;

                case SculptEP:
                    if (!inUse)
                    {
                        SculptEntry = false;
                        return;
                    }
                    ReadSculptData(data, 0);
                    break;
                case ProjectionEP:
                    if (!inUse)
                    {
                        ProjectionEntry = false;
                        return;
                    }
                    ReadProjectionData(data, 0);
                    break;

                case ExtendedMeshParamType:
                    // A viewer's "not animated" is the parameter in use with its flags at zero; either way no flag is left.
                    if (!inUse || data == null || data.Length != ExtendedMeshParamSize)
                    {
                        ExtendedMeshFlags = 0;
                        return;
                    }
                    ReadExtendedMeshData(data, 0);
                    break;

                case ReflectionProbeParamType:
                    if (!inUse)
                    {
                        ClearReflectionProbe();
                        return;
                    }
                    // A parameter that says it is in use without nine bytes to read changes nothing: there is no probe to make of it.
                    if (data != null && data.Length >= ReflectionProbeParamSize)
                        ReadReflectionProbeData(data, 0);
                    break;

                case RenderMaterialParamType:
                    // The viewer never sends this parameter (LLViewerObject::parameterChanged asserts it): a face's material is applied through ModifyMaterialParams, which
                    // checks the asset. A client that sends it must not get round that check, so it changes nothing, in use or not.
                    return;
            }
        }

        /// <summary>Reads the extended mesh parameter's flag word (little-endian), keeping only the flags that are defined.</summary>
        public void ReadExtendedMeshData(byte[] data, int pos)
        {
            ExtendedMeshFlags = Utils.BytesToUInt(data, pos) & AnimatedMeshEnabledFlag;
        }

        public void ReadInExtraParamsBytes(byte[] data)
        {
            if (data == null || data.Length == 1)
                return;

            const ushort FlexiEP = 0x10;
            const ushort LightEP = 0x20;
            const ushort SculptEP = 0x30;
            const ushort ProjectionEP = 0x40;

            bool lGotFlexi = false;
            bool lGotLight = false;
            bool lGotSculpt = false;
            bool lGotFilter = false;
            bool lGotExtendedMesh = false;
            bool lGotGltfMaterials = false;
            bool lGotReflectionProbe = false;

            int i = 0;
            byte extraParamCount = 0;
            if (data.Length > 0)
            {
                extraParamCount = data[i++];
            }

            for (int k = 0; k < extraParamCount; k++)
            {
                if (data.Length - i < 6)
                    break;

                ushort epType = Utils.BytesToUInt16(data, i);
                i += 2;
                uint paramLength = Utils.BytesToUInt(data, i);
                i += 4;

                // A stored blob is not trusted: a parameter that claims more bytes than are left is truncated or hostile, so it and everything after it
                // are ignored (what was read before it stays), and every parameter advances the reader by the length it declares, whatever its type, so
                // one that is not the size its type needs cannot make the next read start in the middle of it.
                if (paramLength > (uint)(data.Length - i))
                    break;
                int length = (int)paramLength;

                switch (epType)
                {
                    case FlexiEP:
                        if (length >= 16)
                        {
                            ReadFlexiData(data, i);
                            lGotFlexi = true;
                        }
                        break;

                    case LightEP:
                        if (length >= 16)
                        {
                            ReadLightData(data, i);
                            lGotLight = true;
                        }
                        break;

                    case SculptEP:
                        if (length >= 17)
                        {
                            ReadSculptData(data, i);
                            lGotSculpt = true;
                        }
                        break;

                    case ProjectionEP:
                        if (length >= 28)
                        {
                            ReadProjectionData(data, i);
                            lGotFilter = true;
                        }
                        break;

                    case ExtendedMeshParamType:
                        // The viewers reject a size other than four (LLNetworkData::isValid); so does this.
                        if (length == ExtendedMeshParamSize)
                        {
                            ReadExtendedMeshData(data, i);
                            lGotExtendedMesh = true;
                        }
                        break;

                    case ReflectionProbeParamType:
                        // The viewers take nine bytes; a stored parameter longer than that is read from its first nine, a shorter one is no probe.
                        if (length >= ReflectionProbeParamSize)
                        {
                            ReadReflectionProbeData(data, i);
                            lGotReflectionProbe = true;
                        }
                        break;

                    case RenderMaterialParamType:
                        if (ReadGltfMaterialData(data, i, length))
                            lGotGltfMaterials = true;
                        break;

                    default:
                        // A parameter this class does not keep: skipped by its own size, so the ones after it are still read.
                        break;
                }

                i += length;
            }

            if (!lGotFlexi)
                FlexiEntry = false;
            if (!lGotLight)
                LightEntry = false;
            if (!lGotSculpt)
                SculptEntry = false;
            if (!lGotFilter)
                ProjectionEntry = false;
            if (!lGotExtendedMesh)
                ExtendedMeshFlags = 0;
            if (!lGotReflectionProbe)
                ClearReflectionProbe();
            if (!lGotGltfMaterials)
                m_gltfMaterials = new GltfFaceMaterial[0];
        }

        // The PBR material parameter, read strictly: only a size of exactly 1 + 17n with n = the count byte, 1 to 14, is taken (anything else is ignored, and the caller still
        // skips it by its length); an entry whose face is 45 or more, whose id is null or that repeats a face (the first is kept) is dropped.
        private bool ReadGltfMaterialData(byte[] data, int pos, int length)
        {
            if (length < 1 + GltfMaterialEntrySize)
                return false;

            int count = data[pos];
            if (count < 1 || count > MaxGltfMaterialEntries || length != 1 + GltfMaterialEntrySize * count)
                return false;

            List<KeyValuePair<int, UUID>> entries = new List<KeyValuePair<int, UUID>>(count);
            int p = pos + 1;
            for (int n = 0; n < count; n++)
            {
                entries.Add(new KeyValuePair<int, UUID>(data[p], new UUID(data, p + 1)));
                p += GltfMaterialEntrySize;
            }
            m_gltfMaterials = StrictGltfMaterials(entries);
            return true;
        }

        public void ReadSculptData(byte[] data, int pos)
        {
            byte[] SculptTextureUUID = new byte[16];
            UUID SculptUUID = UUID.Zero;
            byte SculptTypel;

            // The bounds are checked before anything is read: a truncated parameter is "no sculpt", never an exception.
            if (data != null && pos >= 0 && data.Length - pos >= 17)
            {
                SculptEntry = true;
                SculptTextureUUID = new byte[16];
                SculptTypel = data[16 + pos];
                Array.Copy(data, pos, SculptTextureUUID,0, 16);
                SculptUUID = new UUID(SculptTextureUUID, 0);
            }
            else
            {
                SculptEntry = false;
                SculptUUID = UUID.Zero;
                SculptTypel = 0x00;
            }

            if (SculptEntry)
            {
                if (SculptType != (byte)1 && SculptType != (byte)2 && SculptType != (byte)3 && SculptType != (byte)4)
                    SculptType = 4;
            }

            SculptTexture = SculptUUID;
            SculptType = SculptTypel;
            //m_log.Info("[SCULPT]:" + SculptUUID.ToString());
        }

        public byte[] GetSculptBytes()
        {
            byte[] data = new byte[17];

            SculptTexture.GetBytes().CopyTo(data, 0);
            data[16] = (byte)SculptType;

            return data;
        }

        /// <summary>
        /// Simple routine that clamps a float value to a min/max
        /// </summary>
        /// <param name="b"></param>
        /// <param name="bmin"></param>
        /// <param name="bmax"></param>
        /// <returns>The calculated value in min/max range.</returns>
        private static float llclamp(float b, float bmin, float bmax)
        {
            if (b < bmin) b = bmin;
            if (b > bmax) b = bmax;
            return b;
        }

        /// <summary>
        /// Get Server Weight for a Mesh based on the vertex count against an average # of vertices.
        /// </summary>
        /// <returns>A floating point server weight cost "score" </returns>
        public float GetServerWeight()
        {
            return (GetServerWeight(VertexCount));
        }

        /// <summary>
        /// Get Server Weight for a Mesh based on the vertex count against an average # of vertices.
        /// </summary>
        /// <returns>A floating point server weight cost "score" </returns>
        public static float GetServerWeight(int vertexCount)
        {
            const int AverageVerticesPerPrim = 422;
            return ((float)vertexCount / (float)AverageVerticesPerPrim);
        }

        /// <summary>
        /// Get Streaming Cost for a Mesh based on the byte count (which corresponds to tri-count) for each of the LOD
        /// levels we stored when the mesh was uploaded.
        /// </summary>
        /// <returns>A floating point streaming cost "score" </returns>
        public float GetStreamingCost()
        {
            return (GetStreamingCost(Scale, HighLODBytes, MidLODBytes, LowestLODBytes, LowestLODBytes));
        }

        /// <summary>
        /// Get Streaming Cost for a Mesh based on the byte count (which corresponds to tri-count) for each of the LOD
        /// levels we stored when the mesh was uploaded.
        /// </summary>
        /// <returns>A floating point streaming cost "score" </returns>
        public static float GetStreamingCost(Vector3 scale, int hibytes, int midbytes, int lowbytes, int lowestbytes)
        {
            float streaming_cost = 0.0f;

            const float MAX_AREA = 102932.0f;           // The area of a circle that encompasses a region.
            const float MIN_AREA = 1.0f;                // Minimum area we will consider.
            const float MAX_DISTANCE = 512.0f;          // Distance in meters
            const float METADATA_DISCOUNT = 128.0f;     // Number of bytes to deduct for metadata when determining streaming cost.
            const float MINIMUM_SIZE = 16.0f;           // Minimum number of bytes per LoD block when determining streaming cost
            const float BYTES_PER_TRIANGLE = 16.0f;     // Approximation of bytes per triangle to use for determining mesh streaming cost.
            const float TRIANGLE_BUDGET = 250000.0f;    // Target visible triangle budget to use when estimating streaming cost.
            const float MESH_COST_SCALAR = 15000.0f;    // Prim budget. Prims per region max

            try
            {
                float radius = (Vector3.Mag(scale) / (float)2.0);

                // LOD Distances
                float dlowest = Math.Min(radius / 0.03f, MAX_DISTANCE);
                float dlow = Math.Min(radius / 0.06f, MAX_DISTANCE);
                float dmid = Math.Min(radius / 0.24f, MAX_DISTANCE);

                int bytes_high = hibytes;
                int bytes_mid = midbytes;
                int bytes_low = lowbytes;
                int bytes_lowest = lowestbytes;

                if (bytes_high <= 0)
                    return 0.0f;
                if (bytes_mid <= 0)
                    bytes_mid = bytes_high;
                if (bytes_low <= 0)
                    bytes_low = bytes_mid;
                if (bytes_lowest <= 0)
                    bytes_lowest = bytes_low;

                float triangles_lowest = Math.Max((float)bytes_lowest - METADATA_DISCOUNT, MINIMUM_SIZE) / BYTES_PER_TRIANGLE;
                float triangles_low = Math.Max((float)bytes_low - METADATA_DISCOUNT, MINIMUM_SIZE) / BYTES_PER_TRIANGLE;
                float triangles_mid = Math.Max((float)bytes_mid - METADATA_DISCOUNT, MINIMUM_SIZE) / BYTES_PER_TRIANGLE;
                float triangles_high = Math.Max((float)bytes_high - METADATA_DISCOUNT, MINIMUM_SIZE) / BYTES_PER_TRIANGLE;

                float high_area = Math.Min((float)Math.PI * dmid * dmid, MAX_AREA);
                float mid_area = Math.Min((float)Math.PI * dlow * dlow, MAX_AREA);
                float low_area = Math.Min((float)Math.PI * dlowest * dlowest, MAX_AREA);
                float lowest_area = MAX_AREA;

                lowest_area -= low_area;
                low_area -= mid_area;
                mid_area -= high_area;

                high_area = llclamp(high_area, MIN_AREA, MAX_AREA);
                mid_area = llclamp(mid_area, MIN_AREA, MAX_AREA);
                low_area = llclamp(low_area, MIN_AREA, MAX_AREA);
                lowest_area = llclamp(lowest_area, MIN_AREA, MAX_AREA);

                float total_area = high_area + mid_area + low_area + lowest_area;

                high_area /= total_area;
                mid_area /= total_area;
                low_area /= total_area;
                lowest_area /= total_area;

                float weighted_average = (triangles_high * high_area) + (triangles_mid * mid_area) +
                                         (triangles_low * low_area) + (triangles_lowest * lowest_area);

                streaming_cost = weighted_average / TRIANGLE_BUDGET * MESH_COST_SCALAR;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[MESH]: exception calculating streaming cost: {0}", e);
                streaming_cost = 0.0f;
            }

            return streaming_cost;
        }

        public void ReadFlexiData(byte[] data, int pos)
        {
            if (data != null && pos >= 0 && data.Length-pos >= 16)
            {
                FlexiEntry = true;
                FlexiSoftness = ((data[pos] & 0x80) >> 6) | ((data[pos + 1] & 0x80) >> 7);

                FlexiTension = (float)(data[pos++] & 0x7F) / 10.0f;
                FlexiDrag = (float)(data[pos++] & 0x7F) / 10.0f;
                FlexiGravity = (float)(data[pos++] / 10.0f) - 10.0f;
                FlexiWind = (float)data[pos++] / 10.0f;
                Vector3 lForce = new Vector3(data, pos);
                FlexiForceX = lForce.X;
                FlexiForceY = lForce.Y;
                FlexiForceZ = lForce.Z;
            }
            else
            {
                FlexiEntry = false;
                FlexiSoftness = 0;

                FlexiTension = 0.0f;
                FlexiDrag = 0.0f;
                FlexiGravity = 0.0f;
                FlexiWind = 0.0f;
                FlexiForceX = 0f;
                FlexiForceY = 0f;
                FlexiForceZ = 0f;
            }
        }

        public byte[] GetFlexiBytes()
        {
            byte[] data = new byte[16];
            int i = 0;

            // Softness is packed in the upper bits of tension and drag
            data[i] = (byte)((FlexiSoftness & 2) << 6);
            data[i + 1] = (byte)((FlexiSoftness & 1) << 7);

            data[i++] |= (byte)((byte)(FlexiTension * 10.01f) & 0x7F);
            data[i++] |= (byte)((byte)(FlexiDrag * 10.01f) & 0x7F);
            data[i++] = (byte)((FlexiGravity + 10.0f) * 10.01f);
            data[i++] = (byte)(FlexiWind * 10.01f);
            Vector3 lForce = new Vector3(FlexiForceX, FlexiForceY, FlexiForceZ);
            lForce.GetBytes().CopyTo(data, i);

            return data;
        }

        public void ReadLightData(byte[] data, int pos)
        {
            if (data != null && pos >= 0 && data.Length - pos >= 16)
            {
                LightEntry = true;
                Color4 lColor = new Color4(data, pos, false);
                LightIntensity = Math.Min(lColor.A, 1.0f);
                LightColorA = 1f;
                LightColorR = lColor.R;
                LightColorG = lColor.G;
                LightColorB = lColor.B;

                LightRadius = Utils.BytesToFloat(data, pos + 4);
                LightCutoff = Utils.BytesToFloat(data, pos + 8);
                LightFalloff = Utils.BytesToFloat(data, pos + 12);
            }
            else
            {
                LightEntry = false;
                LightColorA = 1f;
                LightColorR = 0f;
                LightColorG = 0f;
                LightColorB = 0f;
                LightRadius = 0f;
                LightCutoff = 0f;
                LightFalloff = 0f;
                LightIntensity = 0f;
            }
        }

        public byte[] GetLightBytes()
        {
            byte[] data = new byte[16];

            // Alpha channel in color is intensity
            Color4 tmpColor = new Color4(LightColorR,LightColorG,LightColorB, Math.Min(LightIntensity, 1.0f));

            tmpColor.GetBytes().CopyTo(data, 0);
            Utils.FloatToBytes(LightRadius).CopyTo(data, 4);
            Utils.FloatToBytes(LightCutoff).CopyTo(data, 8);
            Utils.FloatToBytes(LightFalloff).CopyTo(data, 12);

            return data;
        }

        public void ReadProjectionData(byte[] data, int pos)
        {
            byte[] projectionTextureUUID = new byte[16];

            if (data != null && pos >= 0 && data.Length - pos >= 28)
            {
                ProjectionEntry = true;
                Array.Copy(data, pos, projectionTextureUUID,0, 16);
                ProjectionTextureUUID = new UUID(projectionTextureUUID, 0);

                ProjectionFOV = Utils.BytesToFloat(data, pos + 16);
                ProjectionFocus = Utils.BytesToFloat(data, pos + 20);
                ProjectionAmbiance = Utils.BytesToFloat(data, pos + 24);
            }
            else
            {
                ProjectionEntry = false;
                ProjectionTextureUUID = UUID.Zero;
                ProjectionFOV = 0f;
                ProjectionFocus = 0f;
                ProjectionAmbiance = 0f;
            }
        }

        public byte[] GetProjectionBytes()
        {
            byte[] data = new byte[28];

            ProjectionTextureUUID.GetBytes().CopyTo(data, 0);
            Utils.FloatToBytes(ProjectionFOV).CopyTo(data, 16);
            Utils.FloatToBytes(ProjectionFocus).CopyTo(data, 20);
            Utils.FloatToBytes(ProjectionAmbiance).CopyTo(data, 24);

            return data;
        }

        /// <summary>
        /// Return a single MaterialID for a given Face
        /// </summary>
        /// <returns>The UUID of the Material or UUID.Zero if none is set</returns>
        public UUID GetMaterialID(int face)
        {
            if (face < 0)
            {
                return Textures.DefaultTexture.MaterialID;
            }
            else
            {
                var faceEntry = Textures.CreateFace((uint)face);
                return faceEntry.MaterialID;
            }
        }

        /// <summary>
        /// Return a list of deduplicated materials ids from the texture entry.
        /// We remove duplicates because a materialid may be used across faces and we only
        /// need to represent it here once.
        /// </summary>
        /// <returns>The List of UUIDs found, possibly empty if no materials are in use.</returns>
        public List<UUID> GetMaterialIDs()
        {
            List<UUID> matIds = new List<UUID>();

            if (Textures != null)
            {
                if ((Textures.DefaultTexture != null) &&
                    (Textures.DefaultTexture.MaterialID != UUID.Zero))
                {
                    matIds.Add(Textures.DefaultTexture.MaterialID);
                }

                foreach (var face in Textures.FaceTextures)
                {
                    if ((face != null) && (face.MaterialID != UUID.Zero))
                    {
                        if (matIds.Contains(face.MaterialID) == false)
                            matIds.Add(face.MaterialID);
                    }
                }
            }

            return matIds;
        }

        /// <summary>
        /// Creates a LibreMetaverse.Primitive and populates it with converted PrimitiveBaseShape values
        /// </summary>
        /// <returns></returns>
        public Primitive ToOmvPrimitive()
        {
            // position and rotation defaults here since they are not available in PrimitiveBaseShape
            return ToOmvPrimitive(new Vector3(0.0f, 0.0f, 0.0f),
                new Quaternion(0.0f, 0.0f, 0.0f, 1.0f));
        }


        /// <summary>
        /// Creates a LibreMetaverse.Primitive and populates it with converted PrimitiveBaseShape values
        /// </summary>
        /// <param name="position"></param>
        /// <param name="rotation"></param>
        /// <returns></returns>
        public Primitive ToOmvPrimitive(Vector3 position, Quaternion rotation)
        {
            LibreMetaverse.Primitive prim = new LibreMetaverse.Primitive();

            prim.Scale = this.Scale;
            prim.Position = position;
            prim.Rotation = rotation;

            if (this.SculptEntry)
            {
                prim.Sculpt = new Primitive.SculptData();
                prim.Sculpt.Type = (LibreMetaverse.SculptType)this.SculptType;
                prim.Sculpt.SculptTexture = this.SculptTexture;
            }

            prim.PrimData.PathShearX = Primitive.UnpackPathShear((sbyte)this.PathShearX);
            prim.PrimData.PathShearY = Primitive.UnpackPathShear((sbyte)this.PathShearY);
            prim.PrimData.PathBegin = (float)this.PathBegin * 2.0e-5f;
            prim.PrimData.PathEnd = 1.0f - (float)this.PathEnd * 2.0e-5f;

            prim.PrimData.PathScaleX = (200 - this.PathScaleX) * 0.01f;
            prim.PrimData.PathScaleY = (200 - this.PathScaleY) * 0.01f;

            prim.PrimData.PathTaperX = this.PathTaperX * 0.01f;
            prim.PrimData.PathTaperY = this.PathTaperY * 0.01f;

            prim.PrimData.PathTwistBegin = this.PathTwistBegin * 0.01f;
            prim.PrimData.PathTwist = this.PathTwist * 0.01f;

            prim.PrimData.ProfileBegin = (float)this.ProfileBegin * 2.0e-5f;
            prim.PrimData.ProfileEnd = 1.0f - (float)this.ProfileEnd * 2.0e-5f;
            prim.PrimData.ProfileHollow = (float)this.ProfileHollow * 2.0e-5f;

            prim.PrimData.profileCurve = this.ProfileCurve;
            prim.PrimData.ProfileHole = (HoleType)this.HollowShape;

            prim.PrimData.PathCurve = (PathCurve)this.PathCurve;
            prim.PrimData.PathRadiusOffset = 0.01f * this.PathRadiusOffset;
            prim.PrimData.PathRevolutions = 1.0f + 0.015f * this.PathRevolutions;
            prim.PrimData.PathSkew = 0.01f * this.PathSkew;

            prim.PrimData.PCode = LibreMetaverse.PCode.Prim;
            prim.PrimData.State = 0;

            if (this.FlexiEntry)
            {
                prim.Flexible = new Primitive.FlexibleData();
                prim.Flexible.Drag = this.FlexiDrag;
                prim.Flexible.Force = new Vector3(this.FlexiForceX, this.FlexiForceY, this.FlexiForceZ);
                prim.Flexible.Gravity = this.FlexiGravity;
                prim.Flexible.Softness = this.FlexiSoftness;
                prim.Flexible.Tension = this.FlexiTension;
                prim.Flexible.Wind = this.FlexiWind;
            }

            if (this.LightEntry)
            {
                prim.Light = new Primitive.LightData();
                prim.Light.Color = new Color4(this.LightColorR, this.LightColorG, this.LightColorB, this.LightColorA);
                prim.Light.Cutoff = this.LightCutoff;
                prim.Light.Falloff = this.LightFalloff;
                prim.Light.Intensity = this.LightIntensity;
                prim.Light.Radius = this.LightRadius;
            }

            prim.Textures = this.Textures;

            prim.Properties = new Primitive.ObjectProperties();
            prim.Properties.Name = "Primitive";
            prim.Properties.Description = String.Empty;
            prim.Properties.CreatorID = UUID.Zero;
            prim.Properties.GroupID = UUID.Zero;
            prim.Properties.OwnerID = UUID.Zero;
            prim.Properties.Permissions = new Permissions();
            prim.Properties.SalePrice = 10;
            prim.Properties.SaleType = new SaleType();

            return prim;
        }

        /// <summary>
        /// Encapsulates a list of media entries.
        /// </summary>
        /// This class is necessary because we want to replace auto-serialization of PrimMedia with something more
        /// OSD like and less vulnerable to change.
        public class PrimMedia : IXmlSerializable
        {
            public const string MEDIA_TEXTURE_TYPE = "sl";

            // keys are 0-based (face number - 1)
//            protected Dictionary<int,MediaEntry> m_MediaList = new Dictionary<int,MediaEntry>();
            [NonSerialized]
            protected MediaEntry[] m_MediaFaces = null;

            public PrimMedia() : base() 
            {
                New(0);
            }
            public PrimMedia(int capacity) : base()
            {
                New(capacity);
            }
            public PrimMedia(MediaEntry[] entries) : base()
            {
                m_MediaFaces = entries.Clone() as MediaEntry[];
            }
            public PrimMedia(PrimMedia other) : base()
            {
                if ((other == null) || (other.m_MediaFaces == null))
                {
                    New(0);
                }
                else
                {
                    lock (this)
                    {
                        m_MediaFaces = other.CopyArray();
                    }
                }
            }

            public int Count
            {
                get { return (m_MediaFaces == null) ? 0 : m_MediaFaces.Length; }
            }

            public MediaEntry this[int face]
            {
                get { lock (this) return m_MediaFaces[face]; }
                set { lock (this) m_MediaFaces[face] = value; }
            }

            public void Resize(int newSize)
            {
                lock (this)
                {
                    if (m_MediaFaces == null)
                    {
                        New(newSize);
                        return;
                    }

                    Array.Resize<MediaEntry>(ref m_MediaFaces, newSize);
                }
            }

            // This should be implemented in LibreMetaverse.MediaEntry but isn't.
            private MediaEntry MediaEntryCopy(MediaEntry entry)
            {
                if (entry == null) return null;

                MediaEntry newEntry = new MediaEntry();
                newEntry.AutoLoop = entry.AutoLoop;
                newEntry.AutoPlay = entry.AutoPlay;
                newEntry.AutoScale = entry.AutoScale;
                newEntry.AutoZoom = entry.AutoZoom;
                newEntry.ControlPermissions = entry.ControlPermissions;
                newEntry.Controls = entry.Controls;
                newEntry.CurrentURL = entry.CurrentURL;
                newEntry.EnableAlternativeImage = entry.EnableAlternativeImage;
                newEntry.EnableWhiteList = entry.EnableWhiteList;
                newEntry.Height = entry.Height;
                newEntry.HomeURL = entry.HomeURL;
                newEntry.InteractOnFirstClick = entry.InteractOnFirstClick;
                newEntry.InteractPermissions = entry.InteractPermissions;
                newEntry.Width = entry.Width;
                if (entry.WhiteList != null)
                    newEntry.WhiteList = (string[])entry.WhiteList.Clone();
                else
                    entry.WhiteList = null;
                newEntry.Width = entry.Width;

                return newEntry;
            }

            public MediaEntry[] CopyArray()
            {
                lock (this)
                {
                    if (m_MediaFaces == null)
                        return null;

                    int len = m_MediaFaces.Length;
                    MediaEntry[] copyFaces = new MediaEntry[len];
                    for (int x=0; x<len; x++)
                    {
                        copyFaces[x] = MediaEntryCopy(m_MediaFaces[x]);
                    }
                    return copyFaces;
                }
            }

            /// <summary>
            /// This method frees the media array if capacity is less than 1 (media list with no entries), otherwise allocates a new array of the specified size.
            /// </summary>
            /// <param name="capacity"></param>
            public void New(int capacity)
            {
                lock (this)
                {
                    // m_MediaList = new Dictionary<int, MediaEntry>();
                    if (capacity <= 0)
                        m_MediaFaces = null;
                    else
                        m_MediaFaces = new MediaEntry[capacity];
                }
            }

            public XmlSchema GetSchema()
            {
                return null;
            }

            public string ToXml()
            {
                lock (this)
                {
                    using (StringWriter sw = new StringWriter())
                    {
                        using (XmlTextWriter xtw = new XmlTextWriter(sw))
                        {
                            xtw.WriteStartElement("OSMedia");
                            xtw.WriteAttributeString("type", MEDIA_TEXTURE_TYPE);
                            xtw.WriteAttributeString("version", "0.1");

                            OSDArray meArray = new OSDArray();
                            lock (this)
                            {
                                if (m_MediaFaces != null)
                                {
                                    foreach (MediaEntry me in m_MediaFaces)
                                    {
                                        OSD osd = (null == me ? new OSD() : me.GetOSD());
                                        meArray.Add(osd);
                                    }
                                }
                            }

                            xtw.WriteStartElement("OSData");
                            xtw.WriteRaw(OSDParser.SerializeLLSDXmlString(meArray));
                            xtw.WriteEndElement();

                            xtw.WriteEndElement();

                            xtw.Flush();
                            return sw.ToString();
                        }
                    }
                }
            }

            public void WriteXml(XmlWriter writer)
            {
                writer.WriteRaw(ToXml());
            }

            public static PrimMedia FromXml(string rawXml)
            {
                PrimMedia ml = new PrimMedia();
                ml.ReadXml(rawXml);
                return ml;
            }

            public void ReadXml(string rawXml)
            {
                if (rawXml.StartsWith("&lt;", StringComparison.Ordinal))
                {
                    rawXml = rawXml.Replace("&lt;", "<").Replace("&gt;", ">");
                }

                using (StringReader sr = new StringReader(rawXml))
                {
                    using (XmlTextReader xtr = new XmlTextReader(sr))
                    {
                        xtr.MoveToContent();

                        string type = xtr.GetAttribute("type");
                        //m_log.DebugFormat("[MOAP]: Loaded media texture entry with type {0}", type);

                        if (type != MEDIA_TEXTURE_TYPE)
                            return;

                        xtr.ReadStartElement("OSMedia");

                        OSDArray osdMeArray = (OSDArray)OSDParser.DeserializeLLSDXml(xtr.ReadInnerXml());
                        lock (this)
                        {
                            this.New(osdMeArray.Count);
                            int index = 0;
                            foreach (OSD osdMe in osdMeArray)
                            {
                                m_MediaFaces[index++] = (osdMe is OSDMap ? MediaEntry.FromOSD(osdMe) : new MediaEntry());
                            }
                        }

                        xtr.ReadEndElement();
                    }
                }
            }

            public void ReadXml(XmlReader reader)
            {
                if (reader.IsEmptyElement)
                    return;

                ReadXml(reader.ReadInnerXml());
            }
        }
    }
}
