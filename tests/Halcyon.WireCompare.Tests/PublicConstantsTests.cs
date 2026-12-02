using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The allowlist of public ids is the region's own table, not a second opinion.</summary>
    [TestFixture]
    public class PublicConstantsTests
    {
        private static string RepoFile(string relative, [CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", relative));
        }

        [Test]
        public void The_animation_table_equals_the_regions_avataranimations_file()
        {
            XmlDocument doc = new XmlDocument();
            using (XmlTextReader reader = new XmlTextReader(RepoFile(Path.Combine("bin", "data", "avataranimations.xml"))))
                doc.Load(reader);
            var region = doc.DocumentElement.ChildNodes.Cast<XmlNode>()
                .Where(n => n.Attributes?["name"] != null)
                .ToDictionary(n => n.Attributes["name"].Value, n => new UUID(n.InnerText));

            Assert.That(region.Count, Is.GreaterThan(100));
            Assert.That(PublicConstants.Animations.Count, Is.EqualTo(region.Count));
            foreach (var pair in region)
            {
                Assert.That(PublicConstants.Animations.TryGetValue(pair.Key, out UUID id), Is.True, pair.Key);
                Assert.That(id, Is.EqualTo(pair.Value), pair.Key);
                Assert.That(PublicConstants.NameOf(pair.Value), Is.EqualTo("anim:" + pair.Key));
            }
        }

        [Test]
        public void Animation_names_are_all_alias_shaped()
        {
            foreach (string name in PublicConstants.Animations.Keys)
                Assert.That(SignatureWriter.IsAlias("anim:" + name), Is.True, name);
        }

        [Test]
        public void The_default_textures_are_the_ones_the_region_and_the_script_constants_use()
        {
            Assert.That(PublicConstants.NameOf(new UUID("89556747-24cb-43ed-920b-47caed15465f")), Is.EqualTo("tex:plywood"));
            Assert.That(PublicConstants.NameOf(new UUID("5748decc-f629-461c-9a36-a35a221fe21f")), Is.EqualTo("tex:blank"));
            Assert.That(PublicConstants.NameOf(new UUID("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903")), Is.EqualTo("tex:transparent"));
            Assert.That(PublicConstants.NameOf(new UUID("8b5fec65-8d8d-9dc5-cda8-8fdf2716e361")), Is.EqualTo("tex:media"));
            Assert.That(PublicConstants.NameOf(UUID.Zero), Is.EqualTo("null"));
            Assert.That(PublicConstants.AnimationIdByName("no such animation"), Is.EqualTo(UUID.Zero));
        }
    }
}
