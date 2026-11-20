using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The node limit of <see cref="LlsdGuard"/> is sized from measured frames, not guessed (docs/environment.md, "Size"): the shipped default sky is 105 nodes and the water 26; the most a viewer-made sky can
    /// hold is the default with each of the three atmosphere configurations at the 8 layers we allow, 232 nodes; 300 frames of that size must fit with room to spare.
    /// </summary>
    [TestFixture]
    public class LlsdGuardNodeLimitTests
    {
        private static OSDMap Layer(bool anisotropy)
        {
            OSDMap layer = new OSDMap();
            foreach (string key in new[] { "width", "exp_term", "exp_scale", "linear_term", "constant_term" })
                layer[key] = OSD.FromReal(0.5);
            if (anisotropy)
                layer["anisotropy"] = OSD.FromReal(0.8);
            return layer;
        }

        private static OSDArray Layers(int count, bool anisotropy)
        {
            OSDArray layers = new OSDArray();
            for (int i = 0; i < count; i++)
                layers.Add(Layer(anisotropy));
            return layers;
        }

        /// <summary>The most a viewer-made sky frame holds: every key the viewer writes, and each atmosphere configuration at <see cref="SettingsAsset.MaxLayers"/> layers.</summary>
        private static OSDMap MaximalSky()
        {
            OSDMap sky = DefaultEnvironments.ClearDaySky();
            sky["rayleigh_config"] = Layers(SettingsAsset.MaxLayers, false);
            sky["absorption_config"] = Layers(SettingsAsset.MaxLayers, false);
            sky["mie_config"] = Layers(SettingsAsset.MaxLayers, true);
            return sky;
        }

        /// <summary>A day cycle of <paramref name="frames"/> frames of <paramref name="frame"/>, its tracks full (5 tracks of 56 keys), as a notation document.</summary>
        private static string DayOf(int frames, OSDMap frame)
        {
            OSDMap all = new OSDMap();
            for (int i = 0; i < frames; i++)
                all["frame_" + i] = frame;
            OSDArray tracks = new OSDArray();
            for (int t = 0; t < SettingsAsset.MaxTracks; t++)
            {
                OSDArray track = new OSDArray();
                for (int k = 0; k < SettingsAsset.MaxKeyframesPerTrack; k++)
                    track.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(k / 56.0), ["key_name"] = OSD.FromString("frame_" + (k % frames)) });
                tracks.Add(track);
            }
            return OSDParser.SerializeLLSDNotation(new OSDMap { ["type"] = OSD.FromString("daycycle"), ["name"] = OSD.FromString("Many"), ["tracks"] = tracks, ["frames"] = all });
        }

        [Test]
        public void TheMeasuredFramesAreWhatTheLimitIsSizedFrom()
        {
            Assert.That(LlsdGuard.CountNodes(DefaultEnvironments.ClearDaySky()), Is.EqualTo(105), "the shipped sky frame");
            Assert.That(LlsdGuard.CountNodes(DefaultEnvironments.CalmWater()), Is.EqualTo(26), "the shipped water frame");
            Assert.That(LlsdGuard.CountNodes(MaximalSky()), Is.EqualTo(232), "the largest sky a viewer can make");
            Assert.That(LlsdGuard.CountNodes(MaximalSky()), Is.LessThanOrEqualTo(LlsdGuard.MaxFrameNodes));
        }

        [Test]
        public void ThreeHundredFramesOfTheLargestRealisticSizeFitWithRoomToSpare()
        {
            string body = DayOf(SettingsAsset.MaxFrames, MaximalSky());

            Assert.That(LlsdGuard.TryParse(body, false, out OSD parsed, out string error), Is.True, error);
            int nodes = LlsdGuard.CountNodes(parsed);
            Assert.That(nodes, Is.GreaterThan(SettingsAsset.MaxFrames * 232));
            Assert.That(nodes * 2, Is.LessThanOrEqualTo(LlsdGuard.MaxNodes), "at least double the headroom");
        }

        [Test]
        public void ThreeHundredDefaultSizedFramesPassTheWholeCheckBytesIncluded()
        {
            // The byte limit (512 KiB) is what bounds a day made of default-sized frames: 300 of them are about 470 KB.
            byte[] bytes = Encoding.UTF8.GetBytes("<? llsd/notation ?>\n" + DayOf(SettingsAsset.MaxFrames, DefaultEnvironments.ClearDaySky()));
            Assert.That(bytes.Length, Is.LessThan(SettingsAsset.MaxBytes));

            Assert.That(LlsdGuard.TryParse(bytes, SettingsAsset.MaxBytes, out OSD _, out string error), Is.True, error);
        }

        [Test]
        public void ADocumentOverTheNodeLimitIsRefusedEvenWhenItIsSmallInBytes()
        {
            // Two bytes a node in notation: a quarter of a MiB of "0," would be a quarter of a million values to build.
            string body = "[" + string.Join(",", Enumerable.Repeat("0", LlsdGuard.MaxNodes)) + "]";

            Assert.That(body.Length, Is.LessThan(SettingsAsset.MaxBytes), "within the byte limit");
            Assert.That(LlsdGuard.TryParse(body, false, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("too many"));

            string justWithin = "[" + string.Join(",", Enumerable.Repeat("0", LlsdGuard.MaxNodes - 1)) + "]";
            Assert.That(LlsdGuard.TryParse(justWithin, false, out _, out string within), Is.True, within);
        }
    }
}
