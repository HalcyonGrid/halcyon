using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using SkiaSharp;
using Caps = Halcyon.Region.CoreModules.Avatar.Profiles.AgentProfileModule.AgentProfileCaps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What the profile capabilities and the UDP messages share (handoff brief 20 item 2, docs/profiles.md): the cleaning and bound of a profile text, the account type, the picture check, the
    /// profile map a viewer reads and the settings' bounds.
    /// </summary>
    [TestFixture]
    public class AgentProfileRulesTests
    {
        [Test]
        public void ATextKeepsItsNewlinesTabsEmojiAndMarksAndLosesWhatIsNotText()
        {
            string text = "Line one\nLine\ttwo \U0001F600 \u0645\u0631\u062D\u0628\u0627\u200F end";
            Assert.That(AvatarProfileRules.TryCleanText(text, 65000, out string clean), Is.True);
            Assert.That(clean, Is.EqualTo(text), "a right-to-left mark is a language's own");

            Assert.That(AvatarProfileRules.TryCleanText("a\0b\u0007c\u001Bd\u007Fe\u0085f\r\ng", 65000, out clean), Is.True);
            Assert.That(clean, Is.EqualTo("abcdef\ng"), "controls, DEL, C1 and the carriage return go; the newline stays");

            Assert.That(AvatarProfileRules.TryCleanText("safe\u202Eesrever\u202C \u2066x\u2069", 65000, out clean), Is.True);
            Assert.That(clean, Is.EqualTo("safeesrever x"), "the bidirectional overrides and isolates go: they make one line read as another");

            Assert.That(AvatarProfileRules.TryCleanText("a" + (char)0xD800 + "b" + (char)0xDC00 + "c\uFFFE\uFFFF", 65000, out clean), Is.True);
            Assert.That(clean, Is.EqualTo("abc"), "an unpaired surrogate and the non-characters go");

            Assert.That(AvatarProfileRules.TryCleanText(null, 65000, out clean), Is.True);
            Assert.That(clean, Is.Empty);
        }

        [Test]
        public void ATextOverTheBoundIsRefusedAndNeverCut()
        {
            Assert.That(AvatarProfileRules.TryCleanText(new string('a', 65000), 65000, out _), Is.True);
            Assert.That(AvatarProfileRules.TryCleanText(new string('a', 65001), 65000, out string clean), Is.False);
            Assert.That(clean, Is.Empty, "nothing of it is kept");

            // The bound is bytes: 16250 four-byte characters are 65000 bytes, and one more is over.
            string four = string.Concat(Enumerable.Repeat("\U0001F600", 16250));
            Assert.That(AvatarProfileRules.TryCleanText(four, 65000, out _), Is.True);
            Assert.That(AvatarProfileRules.TryCleanText(four + "\U0001F600", 65000, out _), Is.False);

            Assert.That(AvatarProfileRules.TryCleanText(new string('a', 400000), 65000, out _), Is.False, "a text far over is refused without being scanned");
            Assert.That(AvatarProfileRules.MaxAboutBytes, Is.LessThan(65535), "a MySQL text column holds 65535 bytes");
            Assert.That(AvatarProfileRules.MaxNotesBytes, Is.LessThan(65535));
        }

        [Test]
        public void TheUdpPathKeepsTheOldTextWhenTheNewOneIsOverTheBound()
        {
            Assert.That(AvatarProfileRules.CleanOrKeep("new\u202E", "old", 100), Is.EqualTo("new"));
            Assert.That(AvatarProfileRules.CleanOrKeep(new string('a', 101), "old", 100), Is.EqualTo("old"));
        }

        [Test]
        public void TheAccountTypeIsTheCaptionOrTheCharterMemberNumberForBothPaths()
        {
            UserProfileData plain = new UserProfileData { CustomType = string.Empty, UserFlags = 0x300 };
            Assert.That(AvatarProfileRules.TryGetCaption(plain, out _, out int member), Is.False);
            Assert.That(member, Is.EqualTo(3));
            Assert.That(AvatarProfileRules.CharterMemberBytes(plain), Is.EqualTo(new byte[] { 3 }));

            UserProfileData captioned = new UserProfileData { CustomType = "Grid Operator", UserFlags = 0x300 };
            Assert.That(AvatarProfileRules.TryGetCaption(captioned, out string caption, out _), Is.True);
            Assert.That(caption, Is.EqualTo("Grid Operator"));
            Assert.That(Encoding.UTF8.GetString(AvatarProfileRules.CharterMemberBytes(captioned)).TrimEnd('\0'), Is.EqualTo("Grid Operator"));
        }

        /// <summary>A picture as a JP2 file (boxes around the codestream): what a client may upload, though Halcyon's own encoder writes a bare codestream (J2K.Encode).</summary>
        private static byte[] Jp2(int width, int height)
        {
            using (SKBitmap bitmap = new SKBitmap(width, height))
            {
                bitmap.Erase(new SKColor(10, 120, 200));
                return CoreJ2K.Skia.SKBitmapJ2kExtensions.EncodeToJ2KLossless(bitmap);
            }
        }

        /// <summary>The same picture as the bare codestream a viewer posts: the payload of the <c>jp2c</c> box.</summary>
        private static byte[] Codestream(int width, int height)
        {
            byte[] file = Jp2(width, height);
            int box = IndexOf(file, Encoding.ASCII.GetBytes("jp2c"));
            Assert.That(box, Is.GreaterThan(3), "the encoder wrote a codestream box");
            return file.Skip(box + 4).ToArray();
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
                if (haystack.Skip(i).Take(needle.Length).SequenceEqual(needle))
                    return i;
            return -1;
        }

        [Test]
        public void APictureThatIsAJpeg2000CodestreamBareOrInAFileWithinTheLimitsIsAccepted()
        {
            Assert.That(ProfileImageRules.TryCheck(Codestream(64, 48), 512 * 1024, 1024, out _, out string reason), Is.True, "bare: " + reason);
            Assert.That(ProfileImageRules.TryCheck(Jp2(64, 48), 512 * 1024, 1024, out _, out reason), Is.True, "in a JP2 file: " + reason);
        }

        [Test]
        public void AJp2FileWhoseBoxesLieIsRefused()
        {
            byte[] file = Jp2(64, 48);
            int box = IndexOf(file, Encoding.ASCII.GetBytes("jp2c")) - 4;

            // The codestream box claims to be longer than the data: refused.
            byte[] longer = (byte[])file.Clone();
            longer[box] = 0x7F;
            Assert.That(ProfileImageRules.TryCheck(longer, 512 * 1024, 1024, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("not a JPEG 2000 codestream"));

            // No codestream box at all: only the signature and one box.
            byte[] none = file.Take(box).ToArray();
            Assert.That(ProfileImageRules.TryCheck(none, 512 * 1024, 1024, out _, out _), Is.False);

            // The signature alone.
            Assert.That(ProfileImageRules.TryCheck(file.Take(12).ToArray(), 512 * 1024, 1024, out _, out _), Is.False);
        }

        [Test]
        public void APictureThatIsNotOneIsRefusedWithAReasonThatNamesNothingOfIt()
        {
            byte[] good = Codestream(64, 48);

            Assert.That(ProfileImageRules.TryCheck(null, 512 * 1024, 1024, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("empty"));
            Assert.That(ProfileImageRules.TryCheck(new byte[0], 512 * 1024, 1024, out _, out _), Is.False);
            Assert.That(ProfileImageRules.TryCheck(good, good.Length - 1, 1024, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("too large"));
            Assert.That(ProfileImageRules.TryCheck(Encoding.ASCII.GetBytes("<html>not a picture at all, just text that is long enough to have a header</html>"), 512 * 1024, 1024, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("not a JPEG 2000 codestream"));
            Assert.That(ProfileImageRules.TryCheck(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }, 512 * 1024, 1024, out _, out _), Is.False, "a header with no body");
        }

        [Test]
        public void ASideOverTheLimitIsRefusedBeforeAnythingIsDecoded()
        {
            byte[] big = Codestream(300, 20);
            Assert.That(ProfileImageRules.TryCheck(big, 512 * 1024, 256, out _, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong size"));
            Assert.That(ProfileImageRules.TryCheck(big, 512 * 1024, 300, out _, out reason), Is.True, reason);

            // A small file that says it is 100000 by 100000 pixels: refused on the header, so no one pays to decode it.
            byte[] lying = (byte[])Codestream(16, 16).Clone();
            lying[10] = 0x86; lying[11] = 0xA0;   // Xsiz: 100000
            lying[14] = 0x86; lying[15] = 0xA0;   // Ysiz: 100000
            Assert.That(ProfileImageRules.TryCheck(lying, 512 * 1024, 1024, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong size"));

            // The same lie in a JP2 file's codestream, and a body cut short (a codestream that cannot be decoded is refused whatever its header says).
            byte[] lyingFile = (byte[])Jp2(16, 16).Clone();
            int at = IndexOf(lyingFile, Encoding.ASCII.GetBytes("jp2c")) + 4;
            lyingFile[at + 10] = 0x86; lyingFile[at + 11] = 0xA0;
            Assert.That(ProfileImageRules.TryCheck(lyingFile, 512 * 1024, 1024, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("wrong size"));

            byte[] garbage = Codestream(16, 16).Take(60).Concat(Enumerable.Repeat((byte)0xAB, 200)).ToArray();
            Assert.That(ProfileImageRules.TryCheck(garbage, 512 * 1024, 1024, out _, out _), Is.False, "a header with a body that is not the picture");
        }

        [Test]
        public void TheProfileMapIsWhatTheViewerReads()
        {
            UUID id = UUID.Random(), image = UUID.Random(), firstLifeImage = UUID.Random(), partner = UUID.Random(), group = UUID.Random(), pick = UUID.Random(), groupImage = UUID.Random();
            UserProfileData profile = new UserProfileData
            {
                ID = id, Image = image, FirstLifeImage = firstLifeImage, Partner = partner, AboutText = "about me", FirstLifeAboutText = "about first life",
                Created = 1_600_000_000, UserFlags = 0x100, CustomType = string.Empty,
            };

            OSDMap map = Caps.Describe(profile, "my note", new[] { new GroupMembershipData { GroupID = group, GroupName = "The Group", GroupPicture = groupImage } },
                new[] { new KeyValuePair<UUID, string>(pick, "A pick") });

            Assert.That(map["id"].AsUUID(), Is.EqualTo(id));
            Assert.That(map["sl_image_id"].AsUUID(), Is.EqualTo(image));
            Assert.That(map["fl_image_id"].AsUUID(), Is.EqualTo(firstLifeImage));
            Assert.That(map["partner_id"].AsUUID(), Is.EqualTo(partner));
            Assert.That(map["sl_about_text"].AsString(), Is.EqualTo("about me"));
            Assert.That(map["fl_about_text"].AsString(), Is.EqualTo("about first life"));
            Assert.That(map["notes"].AsString(), Is.EqualTo("my note"));
            Assert.That(map["member_since"].Type, Is.EqualTo(OSDType.Date));
            Assert.That(map["member_since"].AsDate().ToUniversalTime(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_600_000_000).UtcDateTime));
            Assert.That(map["charter_member"].AsInteger(), Is.EqualTo(1));
            Assert.That(map.ContainsKey("caption"), Is.False, "one or the other");
            Assert.That(map["allow_publish"].AsBoolean(), Is.True, "everyone is in the people search");
            Assert.That(map.ContainsKey("hide_age"), Is.False, "the viewer hides the checkbox for a server that does not say");
            Assert.That(map.ContainsKey("online"), Is.False, "the viewer shows 'undefined' rather than a wrong answer");

            OSDMap g = (OSDMap)((OSDArray)map["groups"])[0];
            Assert.That(g["id"].AsUUID(), Is.EqualTo(group));
            Assert.That(g["name"].AsString(), Is.EqualTo("The Group"));
            Assert.That(g["image_id"].AsUUID(), Is.EqualTo(groupImage));
            OSDMap p = (OSDMap)((OSDArray)map["picks"])[0];
            Assert.That(p["id"].AsUUID(), Is.EqualTo(pick));
            Assert.That(p["name"].AsString(), Is.EqualTo("A pick"));

            profile.CustomType = "Grid Operator";
            OSDMap captioned = Caps.Describe(profile, null, new GroupMembershipData[0], new KeyValuePair<UUID, string>[0]);
            Assert.That(captioned["caption"].AsString(), Is.EqualTo("Grid Operator"));
            Assert.That(captioned.ContainsKey("charter_member"), Is.False);
            Assert.That(captioned["notes"].AsString(), Is.Empty);
        }

        [Test]
        public void TheSettingsDefaultAndAreClamped()
        {
            AgentProfileSettings defaults = AgentProfileSettings.FromConfig(null);
            Assert.That(defaults.Enabled, Is.True);
            Assert.That(defaults.MaxImageBytes, Is.EqualTo(512 * 1024));
            Assert.That(defaults.MaxImageDimension, Is.EqualTo(512));

            AgentProfileSettings wild = AgentProfileSettings.FromConfig(Halcyon.Configuration.TomlConfigSource.Parse(
                "[AgentProfile]\nEnabled = false\nMaxImageBytes = 999999999\nMaxImageDimension = 1\nReadsPerMinute = 0\nWritesPerMinute = 99999\nImageUploadsPerHour = -1\n", "test"));
            Assert.That(wild.Enabled, Is.False);
            Assert.That(wild.MaxImageBytes, Is.EqualTo(4 * 1024 * 1024));
            Assert.That(wild.MaxImageDimension, Is.EqualTo(64));
            Assert.That(wild.ReadsPerMinute, Is.EqualTo(1));
            Assert.That(wild.WritesPerMinute, Is.EqualTo(600));
            Assert.That(wild.ImageUploadsPerHour, Is.EqualTo(1));
        }
    }
}
