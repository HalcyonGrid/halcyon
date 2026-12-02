using System;
using System.Drawing;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An OpenSim archive writes the hover text colour of a part as <c>Color</c> (R, G, B, A, the alpha as Halcyon keeps it: 255 minus the text's transparency), where Halcyon writes
    /// <c>XmlColorType</c>. The OpenSim element is read when Halcyon's own is absent, Halcyon's own archives keep precedence, and nothing writes the OpenSim form. The part XML here is
    /// written by the tests (nothing comes from an archive).
    /// </summary>
    [TestFixture]
    public class ImportedHoverTextColorTests
    {
        private static readonly Regex OwnColour = new Regex("<XmlColorType>[^<]*</XmlColorType>", RegexOptions.CultureInvariant);

        private static SceneObjectPart Part(Color textColor)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false) { Name = "sign", Text = "floating" };
            part.TextColor = textColor;
            return part;
        }

        private static string Xml(SceneObjectPart part)
        {
            return SceneObjectSerializer.ToOriginalXmlFormat(new SceneObjectGroup(part), false);
        }

        private static string OpenSimColour(int r, int g, int b, int a)
        {
            return "<Color><R>" + r + "</R><G>" + g + "</G><B>" + b + "</B><A>" + a + "</A></Color>";
        }

        /// <summary>The part's XML with <paramref name="element"/> added at the end of the part and, when <paramref name="withoutOwn"/>, Halcyon's own colour element taken out (a part as OpenSim writes it).</summary>
        private static string With(SceneObjectPart part, string element, bool withoutOwn)
        {
            string xml = Xml(part);
            Assert.That(OwnColour.IsMatch(xml), Is.True, "the setup: Halcyon writes its own colour element");
            if (withoutOwn)
                xml = OwnColour.Replace(xml, string.Empty);
            int end = xml.IndexOf("</SceneObjectPart>", StringComparison.Ordinal);
            return xml.Insert(end, element);
        }

        private static SceneObjectPart Read(string xml)
        {
            SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(xml);
            Assert.That(loaded, Is.Not.Null, "the part is read");
            return loaded.RootPart;
        }

        private static void AssertColour(SceneObjectPart part, int a, int r, int g, int b)
        {
            Assert.That(new[] { (int)part.TextColor.A, part.TextColor.R, part.TextColor.G, part.TextColor.B }, Is.EqualTo(new[] { a, r, g, b }));
        }

        [Test]
        public void WhiteTextOfAnOpenSimPartIsWhite()
        {
            string xml = With(Part(Color.FromArgb(0, 0, 0, 0)), OpenSimColour(255, 255, 255, 255), withoutOwn: true);

            AssertColour(Read(xml), 255, 255, 255, 255);
        }

        [Test]
        public void AColouredTextOfAnOpenSimPartKeepsEveryChannel()
        {
            string xml = With(Part(Color.FromArgb(0, 0, 0, 0)), OpenSimColour(10, 200, 30, 128), withoutOwn: true);

            AssertColour(Read(xml), 128, 10, 200, 30);
        }

        [Test]
        public void WhenBothElementsArePresentHalcyonsOwnWins()
        {
            // OpenSim's white would show if the imported element won
            string xml = With(Part(Color.FromArgb(255, 1, 2, 3)), OpenSimColour(255, 255, 255, 255), withoutOwn: false);

            AssertColour(Read(xml), 255, 1, 2, 3);
        }

        [Test]
        public void WhenNeitherElementIsPresentTheColourIsTheDefault()
        {
            SceneObjectPart plain = Read(OwnColour.Replace(Xml(Part(Color.FromArgb(0, 0, 0, 0))), string.Empty));
            SceneObjectPart fresh = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false);

            Assert.That(plain.TextColor, Is.EqualTo(fresh.TextColor), "no element, no change from what a new part has");
        }

        [Test]
        public void AColourThatIsNotNumbersIsIgnoredAndTheObjectIsStillRead()
        {
            string xml = With(Part(Color.FromArgb(0, 0, 0, 0)), "<Color><R>abc</R><G>2.5</G><B></B><A>300</A></Color>", withoutOwn: true);

            SceneObjectPart read = Read(xml);

            Assert.That(read.Text, Is.EqualTo("floating"));
            Assert.That(new[] { (int)read.TextColor.A, read.TextColor.R, read.TextColor.G, read.TextColor.B }, Is.EqualTo(new[] { 255, 0, 0, 0 }), "the default (black), not half of the imported colour");
        }

        [Test]
        public void ASavedPartWritesHalcyonsFormOnlyAndRoundTrips()
        {
            string xml = With(Part(Color.FromArgb(0, 0, 0, 0)), OpenSimColour(255, 255, 255, 255), withoutOwn: true);
            SceneObjectPart read = Read(xml);

            string saved = Xml(read);

            Assert.That(saved, Does.Not.Contain("<Color>"), "nothing writes the OpenSim form");
            Assert.That(saved, Does.Contain("<XmlColorType>"));
            AssertColour(Read(saved), 255, 255, 255, 255);
        }
    }
}
