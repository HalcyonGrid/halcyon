using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>An asset the archive carries (a script, a notecard, a mesh, an object): written to <c>assets/</c> and stored by the region when the archive is loaded.</summary>
    public sealed record SeedAsset(UUID Id, AssetType Type, byte[] Data);

    /// <summary>One region of the world as built: its objects, the assets they use that the archive must carry, and its land.</summary>
    public sealed class BuiltRegion
    {
        /// <summary>The region's name, as in <c>deploy/compose/config/regions</c>.</summary>
        public string Name { get; init; }

        /// <summary>The file the archive is written to, <c>region-a.oar</c>.</summary>
        public string ArchiveName { get; init; }

        /// <summary>0 for the region at the west, 1 for the one beside it to the east (-1 for the one west of region A, in the crossing harness's earlier neighbours).</summary>
        public int Column { get; init; }

        /// <summary>0 for the row of regions A and B; 1 for the region north of A and -1 for the one south of it (the harness's earlier neighbours).</summary>
        public int Row { get; init; }

        /// <summary>The objects (root parts with their links).</summary>
        public IReadOnlyList<SceneObjectGroup> Objects { get; init; }

        /// <summary>The assets the objects use that are not default assets of the grid.</summary>
        public IReadOnlyList<SeedAsset> Assets { get; init; }

        /// <summary>The land, <c>[x, y]</c> in metres, x to the east.</summary>
        public float[,] Heights { get; init; }

        /// <summary>The name the archive's terrain and settings entries carry, when it is not <see cref="Name"/> (an entry name is ASCII in a tar header; null means <see cref="Name"/>).</summary>
        public string EntryName { get; init; }

        /// <summary>The region settings the archive carries (a settings entry), or null for none: the seed world's two regions carry none and keep the region's own.</summary>
        public LabSettings Settings { get; init; }

        /// <summary>The four terrain material ids (assets of type 57 the archive carries) of a terrain material set, or null for none.</summary>
        public UUID[] TerrainMaterials { get; init; }

        /// <summary>The terrain material overrides (the face of each is its slot, 0 to 3), or none.</summary>
        public IReadOnlyList<Halcyon.Framework.Materials.GltfOverride> TerrainMaterialOverrides { get; init; } = Array.Empty<Halcyon.Framework.Materials.GltfOverride>();

        /// <summary>The objects that were captured from the developer grid (<see cref="Captured"/>), a part of <see cref="Objects"/>.</summary>
        public IReadOnlyList<CapturedObject> Captured { get; init; } = Array.Empty<CapturedObject>();

        /// <summary>The terrain samples a captured terrain patch wrote over the builder's own ground.</summary>
        public int TerrainPatchSamples { get; init; }

        /// <summary>The objects the builder made itself: <see cref="Objects"/> without the captured ones (a captured copy of a station has the station's name, and is not the station).</summary>
        public IReadOnlyList<SceneObjectGroup> Seeded
        {
            get { return Objects.Where(o => !Captured.Any(c => c.Group == o)).ToArray(); }
        }

        /// <summary>The region's environment as the archive's <c>environment/</c> entry (LLSD XML), or null for the default (no entry).</summary>
        public string EnvironmentXml { get; init; }

        /// <summary>The prims in all the objects: what the region's database holds a row for.</summary>
        public int PrimCount
        {
            get { return Objects.Sum(o => o.GetParts().Count); }
        }
    }

    /// <summary>The region settings of a lab region's archive that differ from a new region's: the water height and the four terrain textures.</summary>
    public sealed record LabSettings(double WaterHeight, UUID[] TerrainTextures);

    /// <summary>
    /// The shorthand the world is built with: a prim of a shape at a place (in region metres), more prims linked to it, hover text, a sit target, and what is inside (a script, a notecard, an object). Everything is
    /// owned and created by the test account, with every permission for the owner and the next owner unless a method says otherwise, and every identifier is made from names (<see cref="SeedIds"/>).
    /// </summary>
    public sealed class RegionBuilder
    {
        /// <summary>The permissions of everything the world makes: copy, modify, transfer and move (and export for the owner, as a new prim has it).</summary>
        internal const uint Full = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move);

        private readonly string m_name;
        private readonly ContentFiles m_content;
        private readonly List<SceneObjectGroup> m_objects = new List<SceneObjectGroup>();
        private readonly Dictionary<UUID, SeedAsset> m_assets = new Dictionary<UUID, SeedAsset>();

        /// <summary>The seconds since 1970 every part and item of the world says it was made at (fixed, so that a rebuild writes the same text).</summary>
        public const int CreationDate = 1_700_000_000;

        public RegionBuilder(string regionName, ContentFiles content)
        {
            m_name = regionName;
            m_content = content;
        }

        public IReadOnlyList<SceneObjectGroup> Objects { get { return m_objects; } }

        public IReadOnlyCollection<SeedAsset> Assets { get { return m_assets.Values; } }

        public ContentFiles Content { get { return m_content; } }

        // ---- shapes -----------------------------------------------------------------------------------------

        public static PrimitiveBaseShape Box() { return PrimitiveBaseShape.CreateBox(); }

        // The viewer's cylinder: a circle swept straight. (PrimitiveBaseShape.CreateCylinder() is a square profile on a curved path, a torus-like shape, not a cylinder.)
        public static PrimitiveBaseShape Cylinder() { return Shapes.Cylinder(); }

        public static PrimitiveBaseShape Sphere() { return PrimitiveBaseShape.CreateSphere(); }

        // ---- objects ----------------------------------------------------------------------------------------

        /// <summary>A new object: one prim of <paramref name="shape"/>, <paramref name="size"/> metres, its centre at <paramref name="position"/> (region metres).</summary>
        public SceneObjectGroup Add(string name, PrimitiveBaseShape shape, Vector3 size, Vector3 position)
        {
            SceneObjectPart root = NewPart(name, name, shape, size);
            root.GroupPosition = position;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_objects.Add(group);
            return group;
        }

        private readonly List<CapturedObject> m_captured = new List<CapturedObject>();

        /// <summary>An object made elsewhere (a captured one: <see cref="Captured"/>), added as it is.</summary>
        public SceneObjectGroup AddGroup(SceneObjectGroup group)
        {
            m_objects.Add(group);
            return group;
        }

        /// <summary>The captured objects of this region, in the order they were added.</summary>
        public IReadOnlyList<CapturedObject> CapturedObjects { get { return m_captured; } }

        /// <summary>Notes a captured object (already added by <see cref="AddGroup"/>).</summary>
        public void NoteCaptured(CapturedObject captured)
        {
            m_captured.Add(captured);
        }

        /// <summary>A prim linked to <paramref name="group"/>, its centre at <paramref name="position"/> (region metres). The root of every object here has no rotation, so the offset is the difference.</summary>
        public SceneObjectPart Link(SceneObjectGroup group, string name, PrimitiveBaseShape shape, Vector3 size, Vector3 position)
        {
            SceneObjectPart part = NewPart(group.RootPart.Name + "/" + name, name, shape, size);
            part.GroupPosition = group.RootPart.GroupPosition;
            part.OffsetPosition = position - group.RootPart.GroupPosition;
            group.AddPart(part);
            return part;
        }

        private SceneObjectPart NewPart(string key, string name, PrimitiveBaseShape shape, Vector3 size)
        {
            shape.Scale = size;
            SceneObjectPart part = new SceneObjectPart(SeedIds.TestAccount, shape, Vector3.Zero, Quaternion.Identity, Vector3.Zero, false);
            part.Name = name;
            part.UUID = SeedIds.Named(m_name + "/part/" + key + "/" + CountOf(key));
            part.CreatorID = SeedIds.TestAccount;
            part.LastOwnerID = SeedIds.TestAccount;
            part.CreationDate = CreationDate;
            part.Rezzed = DateTime.UnixEpoch.AddSeconds(CreationDate);
            part.Material = 3; // wood, as a new prim
            part.BaseMask = Full | (uint)PermissionMask.Export;
            part.OwnerMask = Full | (uint)PermissionMask.Export;
            part.NextOwnerMask = Full;
            part.EveryoneMask = 0;
            part.GroupMask = 0;
            return part;
        }

        private readonly Dictionary<string, int> m_keyCounts = new Dictionary<string, int>();

        // Two parts with the same name in one object (or two objects with one name) still get different identifiers, and always the same ones.
        private int CountOf(string key)
        {
            m_keyCounts.TryGetValue(key, out int count);
            m_keyCounts[key] = count + 1;
            return count;
        }

        // ---- looks ------------------------------------------------------------------------------------------

        /// <summary>The colour of every face of the part that has no colour of its own.</summary>
        public static void Colour(SceneObjectPart part, float red, float green, float blue, float alpha = 1f)
        {
            Primitive.TextureEntry textures = part.Shape.Textures;
            textures.DefaultTexture.RGBA = new Color4(red, green, blue, alpha);
            part.Shape.Textures = textures;
        }

        /// <summary>Hover text above the part, opaque, in the given colour (255 at most for each). The text is cut at 254 characters by the part itself.</summary>
        public static void HoverText(SceneObjectPart part, string text, byte red = 255, byte green = 255, byte blue = 255)
        {
            part.Text = text;
            // The simulator keeps the alpha inverted (llSetText's 1.0 is 0 here): 0 is fully opaque.
            part.TextColor = Color.FromArgb(0, red, green, blue);
        }

        /// <summary>The object is physical: it falls, rolls and is pushed.</summary>
        public static void Physical(SceneObjectGroup group)
        {
            group.RootPart.ObjectFlags |= (uint)PrimFlags.Physics;
        }

        /// <summary>The object is phantom: things pass through it (it is still solid to the eye).</summary>
        public static void Phantom(SceneObjectGroup group)
        {
            group.RootPart.ObjectFlags |= (uint)PrimFlags.Phantom;
        }

        /// <summary>The object cannot be copied by anyone (by its owner and by the next owner): taking it removes it from the world, rezzing it removes it from the inventory.</summary>
        public static void NoCopy(SceneObjectGroup group)
        {
            foreach (SceneObjectPart part in group.GetParts())
            {
                part.BaseMask &= ~(uint)PermissionMask.Copy;
                part.OwnerMask &= ~(uint)PermissionMask.Copy;
                part.NextOwnerMask &= ~(uint)PermissionMask.Copy;
            }
        }

        /// <summary>Puts a default texture of the grid, with whatever <paramref name="configure"/> sets on it (repeats, offsets, rotation, colour, glow, full bright), on every face of the part that has none of its own.</summary>
        public static void Texture(SceneObjectPart part, UUID textureId, Action<Primitive.TextureEntryFace> configure = null)
        {
            Primitive.TextureEntry textures = part.Shape.Textures;
            textures.DefaultTexture.TextureID = textureId;
            configure?.Invoke(textures.DefaultTexture);
            part.Shape.Textures = textures;
        }

        // ---- inside -----------------------------------------------------------------------------------------

        /// <summary>A script from the content directory, in the part's inventory; it starts when the region starts the object.</summary>
        public TaskInventoryItem AddScript(SceneObjectPart part, string scriptName, string itemName = null, uint permissions = Full)
        {
            byte[] source = m_content.Script(scriptName);
            UUID assetId = SeedIds.ForContent("script/" + scriptName, source);
            m_assets[assetId] = new SeedAsset(assetId, AssetType.LSLText, source);
            return AddItem(part, itemName ?? scriptName, AssetType.LSLText, InventoryType.LSL, assetId, permissions);
        }

        /// <summary>A notecard from the content directory, in the part's inventory.</summary>
        public TaskInventoryItem AddNotecard(SceneObjectPart part, string cardName, string itemName, uint permissions = Full)
        {
            byte[] card = Notecard(m_content.Notecard(cardName));
            UUID assetId = SeedIds.ForContent("notecard/" + cardName, card);
            m_assets[assetId] = new SeedAsset(assetId, AssetType.Notecard, card);
            return AddItem(part, itemName, AssetType.Notecard, InventoryType.Notecard, assetId, permissions);
        }

        /// <summary>A notecard of the given text (made by the builder, not read from the content directory) in the part's inventory.</summary>
        public TaskInventoryItem AddNotecardText(SceneObjectPart part, string itemName, string text, uint permissions = Full)
        {
            byte[] card = Notecard(text);
            UUID assetId = SeedIds.ForContent("notecard-text/" + itemName, card);
            m_assets[assetId] = new SeedAsset(assetId, AssetType.Notecard, card);
            return AddItem(part, itemName, AssetType.Notecard, InventoryType.Notecard, assetId, permissions);
        }

        /// <summary>
        /// A small box in the part's inventory as an object item, with every permission: what a giver hands over. The object is stored in the asset's XML form, the one a region reads from an inventory
        /// object that is not in the binary form.
        /// </summary>
        public TaskInventoryItem AddObjectItem(SceneObjectPart part, string itemName, Vector3 size, uint permissions = Full)
        {
            SceneObjectPart cube = NewPart("gift/" + part.UUID + "/" + itemName, itemName, PrimitiveBaseShape.CreateBox(), size);
            cube.GroupPosition = Vector3.Zero;
            SceneObjectGroup gift = new SceneObjectGroup(cube);
            byte[] xml = new UTF8Encoding(false).GetBytes(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToOriginalXmlFormat(gift, false));
            UUID assetId = SeedIds.ForContent("object/" + itemName, xml);
            m_assets[assetId] = new SeedAsset(assetId, AssetType.Object, xml);
            return AddItem(part, itemName, AssetType.Object, InventoryType.Object, assetId, permissions);
        }

        /// <summary>An item of any type in the part's inventory, for an asset the archive carries or a default asset of the grid.</summary>
        public TaskInventoryItem AddItem(SceneObjectPart part, string name, AssetType type, InventoryType inventoryType, UUID assetId, uint permissions)
        {
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = SeedIds.Named(m_name + "/item/" + part.UUID + "/" + name),
                AssetID = assetId,
                Name = name,
                Description = String.Empty,
                Type = (int)type,
                InvType = (int)inventoryType,
                CreatorID = SeedIds.TestAccount,
                OwnerID = SeedIds.TestAccount,
                LastOwnerID = SeedIds.TestAccount,
                BasePermissions = permissions | (uint)PermissionMask.Export,
                CurrentPermissions = permissions,
                NextPermissions = permissions,
                EveryonePermissions = 0,
                GroupPermissions = 0,
                ParentPartID = part.UUID,
                ParentID = part.UUID,
                CreationDate = (uint)CreationDate,
                AcquiredDate = (uint)CreationDate, // a fixed time, or the stamp of the clock would make every build of the same sources differ (SeedWorldTests.TheSameSourcesGiveTheSameArchive)
            };
            part.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        /// <summary>Carries an asset in the archive.</summary>
        public void AddAsset(SeedAsset asset)
        {
            m_assets[asset.Id] = asset;
        }

        /// <summary>The bytes of a notecard asset with the text in it and no embedded items.</summary>
        public static byte[] Notecard(string text)
        {
            text = text.Replace("\r\n", "\n");
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            string document = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + bytes.Length + "\n" + text + "}\n";
            return new UTF8Encoding(false).GetBytes(document);
        }

        /// <summary>A lab region's archive: its own land, entry name and settings.</summary>
        public BuiltRegion FinishLab(string archiveName, string entryName, float[,] heights, LabSettings settings, UUID[] terrainMaterials = null, string environmentXml = null,
            IReadOnlyList<Halcyon.Framework.Materials.GltfOverride> terrainOverrides = null, int terrainPatchSamples = 0)
        {
            return new BuiltRegion
            {
                Name = m_name,
                ArchiveName = archiveName,
                EntryName = entryName,
                Column = 0,
                Objects = m_objects.ToArray(),
                Assets = m_assets.Values.OrderBy(a => a.Id.ToString(), StringComparer.Ordinal).ToArray(),
                Heights = heights,
                Settings = settings,
                TerrainMaterials = terrainMaterials,
                TerrainMaterialOverrides = terrainOverrides ?? Array.Empty<Halcyon.Framework.Materials.GltfOverride>(),
                EnvironmentXml = environmentXml,
                Captured = m_captured.ToArray(),
                TerrainPatchSamples = terrainPatchSamples,
            };
        }

        public BuiltRegion Finish(string archiveName, int column, int row = 0)
        {
            float[,] heights = TerrainModel.Heights(column, row);
            int patched = Captured.ApplyTerrain(m_content, archiveName.Replace(".oar", ""), heights);
            return new BuiltRegion
            {
                Name = m_name,
                ArchiveName = archiveName,
                Column = column,
                Row = row,
                Objects = m_objects.ToArray(),
                Assets = m_assets.Values.OrderBy(a => a.Id.ToString(), StringComparer.Ordinal).ToArray(),
                Heights = heights,
                Captured = m_captured.ToArray(),
                TerrainPatchSamples = patched,
            };
        }
    }
}
