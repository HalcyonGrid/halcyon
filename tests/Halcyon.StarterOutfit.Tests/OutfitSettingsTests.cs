using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.StarterOutfit;
using NUnit.Framework;
using Tomlyn;
using Tomlyn.Model;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>The parameter file: every visual parameter in it is named, in its range and in the right section.</summary>
    [TestFixture]
    public class OutfitSettingsTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly string[] Wearables = { "shape", "skin", "hair", "eyes", "shirt", "pants" };

        [Test]
        public void TheShippedFileParses()
        {
            OutfitSettings settings = OutfitSettings.Load(Repo.ParameterFile, Model);

            Assert.That(settings.Revision, Is.GreaterThanOrEqualTo(1));
            foreach (string wearable in Wearables)
            {
                Assert.That(settings.Names[wearable], Is.Not.Empty, wearable + " has a name");
                Assert.That(settings.Parameters[wearable].Count, Is.EqualTo(Model.Tweakable(wearable).Count), wearable + " lists every parameter the definition gives it");
            }
        }

        /// <summary>
        /// The brief's check, made without the generator's own parser: every key of the six sections is a parameter of the section's wearable and its value is inside
        /// the range LibreMetaverse's compiled table gives it (a second source next to the definition file the generator reads).
        /// </summary>
        [Test]
        public void EveryVisualParameterInTheFileIsInsideItsLegalRange()
        {
            TomlTable root = TomlSerializer.Deserialize<TomlTable>(Repo.ParameterText);
            int checkedCount = 0;

            foreach (string wearable in Wearables)
            {
                TomlTable section = (TomlTable)root[wearable];
                foreach (KeyValuePair<string, object> entry in section)
                {
                    Match m = Regex.Match(entry.Key, @"^[a-z0-9_]+_(\d+)$");
                    Assert.That(m.Success, Is.True, "[" + wearable + "] " + entry.Key + " is name_id");
                    int id = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    Assert.That(LibreMetaverse.VisualParams.Params.ContainsKey(id), Is.True, "[" + wearable + "] " + entry.Key + ": no such parameter");
                    LibreMetaverse.VisualParam range = LibreMetaverse.VisualParams.Params[id];
                    double value = Convert.ToDouble(entry.Value, CultureInfo.InvariantCulture);

                    Assert.That(value, Is.InRange((double)range.MinValue, (double)range.MaxValue), "[" + wearable + "] " + entry.Key + " is outside " + range.MinValue + " to " + range.MaxValue);
                    checkedCount++;
                }
            }

            Assert.That(checkedCount, Is.GreaterThan(160), "the file lists all of them (169 at the time of writing)");
        }

        private static string Replace(string line, string with)
        {
            string text = Repo.ParameterText;
            Assert.That(text, Does.Contain(line), "the test's own premise: the shipped file has the line " + line);
            return text.Replace(line, with);
        }

        [Test]
        public void AValueOutsideItsRangeIsRefusedNamingTheKeyAndTheRange()
        {
            string text = Replace("\nheight_33 = ", "\nheight_33 = 9.0 #");

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("[shape] height_33").And.Contain("-2.3").And.Contain("2"));
        }

        [Test]
        public void ANameThatDoesNotBelongToItsIdIsRefused()
        {
            string text = Replace("\nheight_33 = ", "\nhight_33 = ");

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("hight_33").And.Contain("height_33"));
        }

        [Test]
        public void AParameterOfAnotherWearableIsRefused()
        {
            // Pigment (111) is a skin parameter.
            string text = Replace("[eyes]\n", "[eyes]\npigment_111 = 0.5\n");

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("[eyes] pigment_111").And.Contain("not a parameter of"));
        }

        [Test]
        public void AMissingParameterIsRefused()
        {
            string text = Regex.Replace(Repo.ParameterText, @"^eye_lightness_98 = .*\n", "", RegexOptions.Multiline);

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("[eyes]").And.Contain("eye_lightness_98").And.Contain("missing"));
        }

        [Test]
        public void ADuplicateKeyIsRefusedByTheStrictParser()
        {
            string text = Replace("[eyes]\n", "[eyes]\neye_color_99 = 0.2\n");

            Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
        }

        [Test]
        public void ABadColourIsRefused()
        {
            string text = Replace("main = \"#6F8FAF\"", "main = \"blue\"");

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("[shirt_texture] main").And.Contain("#RRGGBB"));
        }

        [Test]
        public void ATextureSettingOutsideItsRangeIsRefused()
        {
            string text = Replace("weave_period = 4\n# How strongly", "weave_period = 40\n# How strongly");

            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse(text, Model));
            Assert.That(e.Message, Does.Contain("[shirt_texture] weave_period"));
        }

        [Test]
        public void ASyntaxErrorIsAnOutfitExceptionWithTheLine()
        {
            OutfitException e = Assert.Throws<OutfitException>(() => OutfitSettings.Parse("[shape\nheight_33 = 1", Model));
            Assert.That(e.Message, Does.Contain("outfit.toml"));
        }

        [Test]
        public void TheColoursAndTexturesAreRead()
        {
            OutfitSettings settings = OutfitSettings.Load(Repo.ParameterFile, Model);

            Assert.That(settings.ShirtTexture.Main.R, Is.EqualTo(0x6F));
            Assert.That(settings.ShirtTexture.Main.G, Is.EqualTo(0x8F));
            Assert.That(settings.ShirtTexture.Main.B, Is.EqualTo(0xAF));
            Assert.That(settings.ShirtTexture.WeavePeriod, Is.InRange(2, 8));
            Assert.That(settings.PantsTexture.Stitch.R, Is.EqualTo(0xC9));
        }
    }
}
