using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Halcyon.StarterOutfit
{
    /// <summary>One visual parameter of the standard avatar: what the avatar definition file says about it.</summary>
    public sealed class VisualParam
    {
        public int Id;
        public string Name;

        /// <summary>0 tweakable, 1 driven by another parameter, 3 tweakable but never sent to other viewers. A wearable stores groups 0 and 3 only.</summary>
        public int Group;

        public string Wearable;
        public double Min;
        public double Max;

        /// <summary>The definition's <c>value_default</c>, or 0 where it has none (all such parameters have 0 in their range).</summary>
        public double Default;

        public string LabelMin;
        public string LabelMax;

        internal List<BoneChange> Bones = new List<BoneChange>();
        internal List<Driven> Drives = new List<Driven>();

        /// <summary>The name as a settings-file key: lower case, words joined by underscores, then the id (<c>height_33</c>, <c>torso_muscles_649</c>).</summary>
        public string Key
        {
            get
            {
                string name = new string(Name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
                return name + "_" + Id.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>What a skeleton parameter adds to one bone for each unit of its weight.</summary>
    internal struct BoneChange
    {
        public string Bone;
        public double[] Scale;
        public double[] Offset;
    }

    /// <summary>A driver parameter's rule for one driven parameter (the definition's <c>driven</c> element: the weights are the driver's, the result runs between the driven parameter's own limits).</summary>
    internal struct Driven
    {
        public int Id;
        public double? Min1;
        public double? Max1;
        public double? Max2;
        public double? Min2;
    }

    /// <summary>
    /// The standard avatar's definition (visual parameters and skeleton) as read from the avatar definition files the LibreMetaverse package carries
    /// (<c>linden/character/avatar_lad.xml</c> and <c>avatar_skeleton.xml</c>, copied to the output directory of every project that references it).
    /// The files are read when the generator or its tests run and nothing from them is copied into the outfit.
    /// </summary>
    public sealed class AvatarModel
    {
        private readonly Dictionary<int, VisualParam> m_params = new Dictionary<int, VisualParam>();
        private readonly Dictionary<string, Bone> m_bones = new Dictionary<string, Bone>();

        private sealed class Bone
        {
            public double[] Position;
            public double[] Scale;
        }

        private AvatarModel()
        {
        }

        /// <summary>Reads the definition from <paramref name="characterDirectory"/>, by default <c>linden/character</c> next to the running assembly.</summary>
        public static AvatarModel Load(string characterDirectory = null)
        {
            string directory = characterDirectory ?? Path.Combine(AppContext.BaseDirectory, "linden", "character");
            string lad = Path.Combine(directory, "avatar_lad.xml");
            string skeleton = Path.Combine(directory, "avatar_skeleton.xml");
            if (!File.Exists(lad) || !File.Exists(skeleton))
                throw new InvalidOperationException("The avatar definition files (avatar_lad.xml, avatar_skeleton.xml) are not in " + directory + "; they come with the LibreMetaverse package.");

            AvatarModel model = new AvatarModel();
            model.ReadSkeleton(XDocument.Load(skeleton).Root);
            model.ReadParams(XDocument.Load(lad).Root);
            return model;
        }

        private void ReadSkeleton(XElement root)
        {
            foreach (XElement bone in root.Descendants("bone"))
            {
                string name = (string)bone.Attribute("name");
                if (name == null || bone.Attribute("pos") == null || m_bones.ContainsKey(name))
                    continue;

                m_bones[name] = new Bone { Position = Vector((string)bone.Attribute("pos")), Scale = Vector((string)bone.Attribute("scale") ?? "1 1 1") };
            }
        }

        private void ReadParams(XElement root)
        {
            foreach (XElement p in root.Descendants("param"))
            {
                if (p.Attribute("id") == null)
                    continue;

                int id = int.Parse((string)p.Attribute("id"), CultureInfo.InvariantCulture);
                if (m_params.ContainsKey(id))
                    continue;

                double min = Number(p, "value_min", 0);
                double max = Number(p, "value_max", 1);
                VisualParam param = new VisualParam
                {
                    Id = id,
                    Name = (string)p.Attribute("name") ?? "",
                    Group = (int)Number(p, "group", 0),
                    Wearable = (string)p.Attribute("wearable"),
                    Min = min,
                    Max = max,
                    Default = Number(p, "value_default", Math.Max(min, Math.Min(max, 0))),
                    LabelMin = (string)p.Attribute("label_min"),
                    LabelMax = (string)p.Attribute("label_max"),
                };

                foreach (XElement bone in p.Elements("param_skeleton").Elements("bone"))
                {
                    param.Bones.Add(new BoneChange
                    {
                        Bone = (string)bone.Attribute("name"),
                        Scale = Vector((string)bone.Attribute("scale") ?? "0 0 0"),
                        Offset = Vector((string)bone.Attribute("offset") ?? "0 0 0"),
                    });
                }

                foreach (XElement driven in p.Elements("param_driver").Elements("driven"))
                {
                    param.Drives.Add(new Driven
                    {
                        Id = int.Parse((string)driven.Attribute("id"), CultureInfo.InvariantCulture),
                        Min1 = Optional(driven, "min1"),
                        Max1 = Optional(driven, "max1"),
                        Max2 = Optional(driven, "max2"),
                        Min2 = Optional(driven, "min2"),
                    });
                }

                m_params[id] = param;
            }
        }

        private static double[] Vector(string text)
        {
            return text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        private static double Number(XElement e, string attribute, double fallback)
        {
            string text = (string)e.Attribute(attribute);
            return text == null ? fallback : double.Parse(text, CultureInfo.InvariantCulture);
        }

        private static double? Optional(XElement e, string attribute)
        {
            string text = (string)e.Attribute(attribute);
            return text == null ? (double?)null : double.Parse(text, CultureInfo.InvariantCulture);
        }

        /// <summary>The parameters a wearable of this kind (<c>shape</c>, <c>skin</c>, <c>hair</c>, <c>eyes</c>, <c>shirt</c>, <c>pants</c>, ...) stores, in id order: groups 0 and 3.</summary>
        public IReadOnlyList<VisualParam> Tweakable(string wearable)
        {
            return m_params.Values.Where(p => p.Wearable == wearable && (p.Group == 0 || p.Group == 3)).OrderBy(p => p.Id).ToList();
        }

        /// <summary>The parameter with this id, or null.</summary>
        public VisualParam Find(int id)
        {
            return m_params.TryGetValue(id, out VisualParam p) ? p : null;
        }

        /// <summary>
        /// The avatar's height in metres for a shape whose parameters have these values (parameters not named are at their defaults; each value is clamped to its range, as the
        /// viewer does). The bones' scales and positions are the skeleton file's, changed by every parameter that touches a bone (<c>weight * delta</c>), with the shape's
        /// driver parameters (male, head size, ...) setting the parameters they drive first. The height is then the viewer's own sum, <c>LLAvatarAppearance::computeBodySize</c>, the
        /// formula the viewer shows in its shape editor: pelvis-to-foot, plus sqrt(2) times the skull's height scaled by the head, plus each joint's height scaled by its parent.
        /// </summary>
        public double BodyHeight(IReadOnlyDictionary<int, double> shape)
        {
            Dictionary<int, double> weights = m_params.ToDictionary(p => p.Key, p => p.Value.Default);
            foreach (KeyValuePair<int, double> set in shape)
            {
                VisualParam p = Find(set.Key);
                if (p != null)
                    weights[set.Key] = Math.Max(p.Min, Math.Min(p.Max, set.Value));
            }

            // Drivers first (a driven parameter may itself drive others, so follow the chain from every parameter that was set).
            foreach (int id in shape.Keys.Where(k => m_params.ContainsKey(k)).OrderBy(k => k))
                Drive(id, weights, 0);
            foreach (VisualParam p in m_params.Values.Where(p => p.Drives.Count > 0 && !shape.ContainsKey(p.Id)).OrderBy(p => p.Id))
                Drive(p.Id, weights, 0);

            Dictionary<string, double[]> scale = m_bones.ToDictionary(b => b.Key, b => (double[])b.Value.Scale.Clone());
            Dictionary<string, double[]> position = m_bones.ToDictionary(b => b.Key, b => (double[])b.Value.Position.Clone());
            foreach (VisualParam p in m_params.Values)
            {
                double w = weights[p.Id];
                foreach (BoneChange change in p.Bones)
                {
                    if (!scale.ContainsKey(change.Bone))
                        continue;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        scale[change.Bone][axis] += w * change.Scale[axis];
                        position[change.Bone][axis] += w * change.Offset[axis];
                    }
                }
            }

            double Z(string bone) => position[bone][2];
            double S(string bone) => scale[bone][2];

            double pelvisToFoot = Z("mHipLeft") * S("mPelvis") - Z("mKneeLeft") * S("mHipLeft") - Z("mAnkleLeft") * S("mKneeLeft") - Z("mFootLeft") * S("mAnkleLeft");
            return pelvisToFoot
                + Math.Sqrt(2) * (Z("mSkull") * S("mHead"))
                + Z("mHead") * S("mNeck")
                + Z("mNeck") * S("mChest")
                + Z("mChest") * S("mTorso")
                + Z("mTorso") * S("mPelvis");
        }

        private void Drive(int driverId, Dictionary<int, double> weights, int depth)
        {
            VisualParam driver = m_params[driverId];
            if (depth > 8)
                throw new InvalidOperationException("The avatar definition's driver chain from parameter " + driverId + " does not end.");

            double input = weights[driverId];
            foreach (Driven rule in driver.Drives)
            {
                if (!m_params.TryGetValue(rule.Id, out VisualParam driven))
                    continue;

                double min1 = rule.Min1 ?? driver.Min;
                double max1 = rule.Max1 ?? driver.Max;
                double max2 = rule.Max2 ?? driver.Max;
                double min2 = rule.Min2 ?? driver.Max;
                double lo = driven.Min;
                double hi = driven.Max;
                double result;

                if (input <= min1)
                    result = (min1 == max1 && min1 <= driver.Min) ? hi : lo;
                else if (input <= max1)
                    result = lo + (input - min1) / (max1 - min1) * (hi - lo);
                else if (input <= max2)
                    result = hi;
                else if (input <= min2)
                    result = hi + (input - max2) / (min2 - max2) * (lo - hi);
                else
                    result = (max2 == min2 && max2 >= driver.Max) ? hi : lo;

                weights[rule.Id] = result;
                if (driven.Drives.Count > 0)
                    Drive(rule.Id, weights, depth + 1);
            }
        }
    }
}
