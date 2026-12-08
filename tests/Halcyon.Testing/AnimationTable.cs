using System.IO;
using System.Runtime.CompilerServices;
using System.Xml;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// The viewer's built-in animations are read by the region from data/avataranimations.xml in its working directory, which a test run does not have: <see cref="Load"/> puts the repository's table (name, id and state
    /// of every animation) into the region's static one. It adds and never removes, so that a test that needs the table does not depend on the order the fixtures run in.
    /// </summary>
    public static class AnimationTable
    {
        public static void Load([CallerFilePath] string thisFile = "")
        {
            XmlDocument doc = new XmlDocument();
            using (XmlTextReader reader = new XmlTextReader(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "bin", "data", "avataranimations.xml"))))
                doc.Load(reader);
            lock (AnimationSet.Animations)
            {
                foreach (XmlNode node in doc.DocumentElement.ChildNodes)
                {
                    if (node.Attributes?["name"] == null)
                        continue;
                    string name = node.Attributes["name"].Value;
                    UUID id = new UUID(node.InnerText);
                    AnimationSet.Animations.AnimsUUID.TryAdd(name, id);
                    AnimationSet.Animations.AnimsNames.TryAdd(id, name);
                    string state = node.Attributes["state"]?.Value;
                    if (!string.IsNullOrEmpty(state))
                        AnimationSet.Animations.AnimStateNames.TryAdd(id, state);
                }
            }
        }
    }
}
