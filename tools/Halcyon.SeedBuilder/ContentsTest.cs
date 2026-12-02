using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The contents test box of region A (the owner's request of 2026-11-19, for GitHub issue 71, "Prim contents stop at 26 items in Firestorm"): one box whose task inventory holds <see cref="ItemCount"/> items,
    /// far more than the 26 a viewer once stopped at, so that opening its Contents (Edit, Content tab) shows at once whether the list is whole. It stands at (120, 136) beside the welcome sign (128, 136), clear of every other station.
    /// <para>The items are named <c>Item 001 kind</c> to <c>Item 100 kind</c> and are mixed on purpose: mostly notecards (one small shared asset), five scripts that do nothing, and two each of textures, sounds, animations and
    /// gestures (default assets of the grid: nothing large is added to the archive) and objects (two small boxes). Every tenth item from the fifth is no-copy, from the sixth no-modify, from the seventh no-transfer (the name says so);
    /// item 040 has a name of 63 characters, the most a viewer allows, 041 has spaces and accents, 042 has many spaces, and 098 is 63 characters again.</para>
    /// </summary>
    public static class ContentsTest
    {
        /// <summary>The name of the box, and the label of its hover text.</summary>
        public const string ObjectName = "Contents test: 100 items";

        /// <summary>How many items the box holds.</summary>
        public const int ItemCount = 100;

        /// <summary>The hover text: the label, and what to do and what to see.</summary>
        public const string HoverText = ObjectName + "\nOpen Contents (Edit > Content tab): all 100 items should list (bug: the list used to stop at 26)";

        /// <summary>Where the box stands, region A metres (the middle of the box, on the ground): 8 m west of the welcome sign, 8 m north of the border path.</summary>
        public const float X = 120f, Y = 136f;

        /// <summary>The longest name a viewer lets an item have.</summary>
        public const int MaxNameLength = 63;

        private static readonly UUID UiClick = new UUID("4c8c3c77-de8d-bde2-b9b8-32635e0fd4a6");
        private static readonly UUID UiAlert = new UUID("ed124764-705d-d497-167a-182cd9fa2e6c");
        private static readonly UUID Tpose = new UUID("9e06424c-0178-82eb-ff21-6c0e4e5a7e6d");
        private static readonly UUID PlaceMarker = new UUID("8ceccb12-5aee-3584-e4a5-66973a844296");
        private static readonly UUID Clap = new UUID("712e81fd-a215-498c-ab1a-caf1f5bf950d");
        private static readonly UUID Surprised = new UUID("dbaf104b-cba8-4df7-b5d3-0cb57d0d63b2");

        /// <summary>The default assets of the grid the items use besides the textures (<see cref="DefaultTextures"/>): sounds, animations and gestures, each with the name the asset set gives it. A test holds them to <c>bin/assets</c>.</summary>
        public static IReadOnlyDictionary<UUID, string> DefaultAssetNames { get; } = new Dictionary<UUID, string>
        {
            [UiClick] = "UISndClick",
            [UiAlert] = "UISndAlert",
            [Tpose] = "tpose",
            [PlaceMarker] = "place_marker",
            [Clap] = "clap",
            [Surprised] = "suprised",
        };

        private const uint Copy = (uint)PermissionMask.Copy, Modify = (uint)PermissionMask.Modify, Transfer = (uint)PermissionMask.Transfer;

        internal static void Build(RegionBuilder b)
        {
            SceneObjectGroup box = b.Add(ObjectName, RegionBuilder.Box(), new Vector3(1f, 1f, 1f), new Vector3(X, Y, SeedWorld.OnGround(1f)));
            RegionBuilder.Colour(box.RootPart, 0.85f, 0.25f, 0.85f);
            RegionBuilder.HoverText(box.RootPart, HoverText, 255, 200, 255);

            for (int number = 1; number <= ItemCount; number++)
                AddItem(b, box.RootPart, number);
        }

        // What the numbered item is: the kind by number, the permission suffix by the last digit, and the odd names.
        private static void AddItem(RegionBuilder b, SceneObjectPart part, int number)
        {
            string prefix = "Item " + number.ToString("000") + " ";
            uint permissions = RegionBuilder.Full;
            string suffix = String.Empty;
            switch (number % 10)
            {
                case 5: permissions &= ~Copy; suffix = " (no copy)"; break;
                case 6: permissions &= ~Modify; suffix = " (no mod)"; break;
                case 7: permissions &= ~Transfer; suffix = " (no transfer)"; break;
            }

            TaskInventoryItem item;
            switch (number)
            {
                case 10: case 30: case 50: case 70: case 90:
                    item = b.AddScript(part, "contents-test", prefix + "script" + suffix, permissions);
                    break;
                case 20:
                    item = b.AddItem(part, prefix + "texture (plywood)", AssetType.Texture, InventoryType.Texture, DefaultTextures.Plywood, permissions);
                    break;
                case 60:
                    item = b.AddItem(part, prefix + "texture (bricks)", AssetType.Texture, InventoryType.Texture, DefaultTextures.Bricks, permissions);
                    break;
                case 25: case 75:
                    item = b.AddItem(part, prefix + "sound" + suffix, AssetType.Sound, InventoryType.Sound, number == 25 ? UiClick : UiAlert, permissions);
                    break;
                case 35: case 85:
                    item = b.AddItem(part, prefix + "animation" + suffix, AssetType.Animation, InventoryType.Animation, number == 35 ? Tpose : PlaceMarker, permissions);
                    break;
                case 45: case 95:
                    item = b.AddItem(part, prefix + "gesture" + suffix, AssetType.Gesture, InventoryType.Gesture, number == 45 ? Clap : Surprised, permissions);
                    break;
                case 55: case 65:
                    item = b.AddObjectItem(part, prefix + "object" + suffix, new Vector3(0.25f, 0.25f, 0.25f), permissions);
                    break;
                default:
                    item = b.AddNotecard(part, "contents-test", prefix + "notecard" + NoteName(number, suffix), permissions);
                    break;
            }

            item.Description = "Contents test item " + number + " of " + ItemCount;
        }

        // The notecards' odd names: 40 and 98 are 63 characters, 41 has accents and spaces, 42 has many spaces; the rest say their permissions, if they have any.
        private static string NoteName(int number, string suffix)
        {
            switch (number)
            {
                case 40:
                    return Fit("Item 040 notecard", ", a long name that fills the limit of 63 characters ", '.');
                case 98:
                    return Fit("Item 098 notecard", " (long name again, to the last of the 63 characters) ", '-');
                case 41:
                    return ", spaces + accents: café déjà ñ";
                case 42:
                    return ":    many     spaces     here";
                default:
                    return suffix;
            }
        }

        // The name of exactly MaxNameLength characters: what is before, what is added, and the filler.
        private static string Fit(string before, string added, char filler)
        {
            string name = before + added;
            return (name.PadRight(MaxNameLength, filler)).Substring(before.Length, MaxNameLength - before.Length);
        }

        /// <summary>The manifest's account of the box in <paramref name="region"/> (its name, item count, hover text and place), or null for a region that has none.</summary>
        public static object Manifest(BuiltRegion region)
        {
            SceneObjectGroup box = region.Objects.FirstOrDefault(o => o.RootPart.Name == ObjectName);
            if (box == null)
                return null;

            return new
            {
                name = box.RootPart.Name,
                items = box.RootPart.TaskInventory.Count,
                text = box.RootPart.Text,
                x = box.RootPart.GroupPosition.X,
                y = box.RootPart.GroupPosition.Y,
            };
        }
    }
}
