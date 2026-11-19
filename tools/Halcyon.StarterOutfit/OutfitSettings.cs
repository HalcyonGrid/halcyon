using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;

namespace Halcyon.StarterOutfit
{
    /// <summary>The parameter file or the avatar definition is wrong; the message names the key.</summary>
    public sealed class OutfitException : Exception
    {
        public OutfitException(string message) : base(message)
        {
        }
    }

    /// <summary>A colour of a texture, 8 bits a channel.</summary>
    public struct Rgb
    {
        public byte R;
        public byte G;
        public byte B;

        public Rgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    public sealed class ShirtTextureSettings
    {
        public Rgb Main;
        public Rgb Trim;
        public int WeavePeriod;
        public double WeaveContrast;
        public double Slub;
        public int CuffWidth;
        public int CollarWidth;
    }

    public sealed class PantsTextureSettings
    {
        public Rgb Main;
        public Rgb Stitch;
        public int WeavePeriod;
        public double WeaveContrast;
        public double Slub;
        public int WaistbandWidth;
    }

    /// <summary>The parameter file (<c>deploy/starter-outfit/outfit.toml</c>), read and checked against the avatar definition.</summary>
    public sealed class OutfitSettings
    {
        /// <summary>The six wearables, in the order of their slots in the outfit: shape 0, skin 1, hair 2, eyes 3, shirt 4, pants 5.</summary>
        public static readonly string[] Wearables = { "shape", "skin", "hair", "eyes", "shirt", "pants" };

        public int Revision;

        /// <summary>The wearable names by slot: shape, skin, hair, eyes, shirt, pants.</summary>
        public IReadOnlyDictionary<string, string> Names;

        /// <summary>The value of every visual parameter of each wearable (by slot), by parameter id.</summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<int, double>> Parameters;

        public ShirtTextureSettings ShirtTexture;
        public PantsTextureSettings PantsTexture;

        public static OutfitSettings Load(string path, AvatarModel model)
        {
            return Parse(File.ReadAllText(path), model, Path.GetFileName(path));
        }

        public static OutfitSettings Parse(string toml, AvatarModel model, string sourceName = "outfit.toml")
        {
            TomlTable root;
            try
            {
                Tomlyn.Parsing.SyntaxParser.ParseStrict(toml, sourceName);
                root = TomlSerializer.Deserialize<TomlTable>(toml, new TomlSerializerOptions { SourceName = sourceName, DuplicateKeyHandling = TomlDuplicateKeyHandling.Error });
            }
            catch (TomlException e)
            {
                throw new OutfitException(sourceName + "(" + e.Line + "," + e.Column + "): " + e.Message);
            }

            string[] known = new[] { "outfit", "names", "shirt_texture", "pants_texture" }.Concat(Wearables).ToArray();
            foreach (string name in root.Keys)
            {
                if (!known.Contains(name))
                    throw new OutfitException("[" + name + "] is not a section of the outfit file (the sections are " + string.Join(", ", known) + ").");
            }

            OutfitSettings settings = new OutfitSettings();

            TomlTable outfit = Section(root, "outfit", "revision");
            settings.Revision = Integer(outfit, "outfit", "revision", 1, 1000000);

            TomlTable names = Section(root, "names", Wearables);
            settings.Names = Wearables.ToDictionary(w => w, w => Text(names, "names", w));

            Dictionary<string, IReadOnlyDictionary<int, double>> parameters = new Dictionary<string, IReadOnlyDictionary<int, double>>();
            foreach (string wearable in Wearables)
                parameters[wearable] = ReadParameters(root, wearable, model);
            settings.Parameters = parameters;

            TomlTable shirt = Section(root, "shirt_texture", "main", "trim", "weave_period", "weave_contrast", "slub", "cuff_width", "collar_width");
            settings.ShirtTexture = new ShirtTextureSettings
            {
                Main = Colour(shirt, "shirt_texture", "main"),
                Trim = Colour(shirt, "shirt_texture", "trim"),
                WeavePeriod = Integer(shirt, "shirt_texture", "weave_period", 2, 8),
                WeaveContrast = Number(shirt, "shirt_texture", "weave_contrast", 0, 0.4),
                Slub = Number(shirt, "shirt_texture", "slub", 0, 0.1),
                CuffWidth = Integer(shirt, "shirt_texture", "cuff_width", 0, 80),
                CollarWidth = Integer(shirt, "shirt_texture", "collar_width", 0, 40),
            };

            TomlTable pants = Section(root, "pants_texture", "main", "stitch", "weave_period", "weave_contrast", "slub", "waistband_width");
            settings.PantsTexture = new PantsTextureSettings
            {
                Main = Colour(pants, "pants_texture", "main"),
                Stitch = Colour(pants, "pants_texture", "stitch"),
                WeavePeriod = Integer(pants, "pants_texture", "weave_period", 2, 8),
                WeaveContrast = Number(pants, "pants_texture", "weave_contrast", 0, 0.4),
                Slub = Number(pants, "pants_texture", "slub", 0, 0.1),
                WaistbandWidth = Integer(pants, "pants_texture", "waistband_width", 0, 60),
            };

            return settings;
        }

        private static IReadOnlyDictionary<int, double> ReadParameters(TomlTable root, string wearable, AvatarModel model)
        {
            if (!root.TryGetValue(wearable, out object found) || !(found is TomlTable section))
                throw new OutfitException("[" + wearable + "] is missing from the outfit file.");

            Dictionary<int, double> values = new Dictionary<int, double>();
            foreach (KeyValuePair<string, object> entry in section)
            {
                string key = entry.Key;
                Match m = Regex.Match(key, @"^[a-z0-9_]+_(\d+)$");
                if (!m.Success)
                    throw new OutfitException("[" + wearable + "] " + key + ": a parameter's key is its name, in lower case, and its id (height_33).");

                int id = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                VisualParam p = model.Find(id);
                if (p == null)
                    throw new OutfitException("[" + wearable + "] " + key + ": the avatar definition has no parameter " + id + ".");
                if (p.Wearable != wearable || (p.Group != 0 && p.Group != 3))
                    throw new OutfitException("[" + wearable + "] " + key + ": parameter " + id + " (" + p.Name + ") is not a parameter of a " + wearable + (p.Wearable != null ? " (it belongs to " + p.Wearable + ")" : "") + ".");
                if (key != p.Key)
                    throw new OutfitException("[" + wearable + "] " + key + ": parameter " + id + " is named " + p.Key + ".");

                double value = Number(section, wearable, key, p.Min, p.Max);
                values[id] = value;
            }

            foreach (VisualParam p in model.Tweakable(wearable))
            {
                if (!values.ContainsKey(p.Id))
                    throw new OutfitException("[" + wearable + "] " + p.Key + " is missing: every parameter of the wearable is listed (its default is " + p.Default.ToString(CultureInfo.InvariantCulture) + ").");
            }

            return values;
        }

        private static TomlTable Section(TomlTable root, string name, params string[] keys)
        {
            if (!root.TryGetValue(name, out object found) || !(found is TomlTable table))
                throw new OutfitException("[" + name + "] is missing from the outfit file.");

            foreach (string key in keys)
            {
                if (!table.ContainsKey(key))
                    throw new OutfitException("[" + name + "] " + key + " is missing.");
            }

            foreach (string key in table.Keys)
            {
                if (!keys.Contains(key))
                    throw new OutfitException("[" + name + "] " + key + " is not a setting of the section.");
            }

            return table;
        }

        private static string Text(TomlTable table, string section, string key)
        {
            if (!(table[key] is string text) || text.Trim().Length == 0 || text.Length > 63)
                throw new OutfitException("[" + section + "] " + key + " must be a text of 1 to 63 characters.");
            return text;
        }

        private static double Number(TomlTable table, string section, string key, double min, double max)
        {
            object raw = table[key];
            double value;
            if (raw is long l)
                value = l;
            else if (raw is double d)
                value = d;
            else
                throw new OutfitException("[" + section + "] " + key + " must be a number.");

            if (value < min || value > max || double.IsNaN(value))
                throw new OutfitException("[" + section + "] " + key + " = " + value.ToString(CultureInfo.InvariantCulture) + " is outside its range " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ".");
            return value;
        }

        private static int Integer(TomlTable table, string section, string key, int min, int max)
        {
            if (!(table[key] is long value))
                throw new OutfitException("[" + section + "] " + key + " must be a whole number.");
            if (value < min || value > max)
                throw new OutfitException("[" + section + "] " + key + " = " + value.ToString(CultureInfo.InvariantCulture) + " is outside its range " + min + " to " + max + ".");
            return (int)value;
        }

        private static Rgb Colour(TomlTable table, string section, string key)
        {
            string text = table[key] as string;
            if (text == null || !Regex.IsMatch(text, "^#[0-9A-Fa-f]{6}$"))
                throw new OutfitException("[" + section + "] " + key + " must be a colour written #RRGGBB (for example \"#6F8FAF\").");
            return new Rgb(Convert.ToByte(text.Substring(1, 2), 16), Convert.ToByte(text.Substring(3, 2), 16), Convert.ToByte(text.Substring(5, 2), 16));
        }
    }
}
