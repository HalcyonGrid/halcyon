using System;
using System.Globalization;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.StarterOutfit
{
    /// <summary>
    /// Whether a checked-in file is what a regeneration writes. Text files must match byte for byte. The JPEG 2000 textures are compared by their decoded pixels, because the encoder's bytes can differ
    /// across platforms (floating point in the wavelet transform and the quantisation) and CoreJ2K versions while the picture a viewer shows stays the same; the tolerance is small enough that any change of
    /// a parameter (a colour, a cut position, a weave number) still shows up, so the check still catches a parameter file edited without a regeneration.
    /// </summary>
    public static class OutfitCompare
    {
        /// <summary>The largest difference in any colour channel (of 255) between two decoded pixels for them to count as the same: a few rounding steps of the lossy coder, far below any colour a parameter changes.</summary>
        public const int MaxChannelDifference = 4;

        /// <summary>The largest mean difference per colour channel over the whole image: a colour edit of one level everywhere gives 1, rounding noise a small fraction of it.</summary>
        public const double MaxMeanDifference = 0.25;

        /// <summary>Null when the checked-in bytes are what the regeneration wrote, else why not.</summary>
        public static string Difference(OutfitFile regenerated, byte[] checkedIn)
        {
            if (checkedIn.AsSpan().SequenceEqual(regenerated.Bytes))
                return null;

            if (!regenerated.Path.EndsWith(".jp2", StringComparison.Ordinal))
                return "its bytes differ";

            return PixelDifference(regenerated.Bytes, checkedIn);
        }

        private static string PixelDifference(byte[] regenerated, byte[] checkedIn)
        {
            if (!J2K.TryDecode(checkedIn, out SKBitmap theirs))
                return "it is not a decodable JPEG 2000 picture";

            using (theirs)
            using (SKBitmap ours = J2K.Decode(regenerated))
            {
                if (theirs.Width != ours.Width || theirs.Height != ours.Height)
                    return "the picture size is " + theirs.Width + " x " + theirs.Height + ", a regeneration writes " + ours.Width + " x " + ours.Height;

                long total = 0;
                int largest = 0;
                for (int y = 0; y < ours.Height; y++)
                {
                    for (int x = 0; x < ours.Width; x++)
                    {
                        SKColor a = ours.GetPixel(x, y);
                        SKColor b = theirs.GetPixel(x, y);
                        int dr = Math.Abs(a.Red - b.Red);
                        int dg = Math.Abs(a.Green - b.Green);
                        int db = Math.Abs(a.Blue - b.Blue);
                        total += dr + dg + db;
                        largest = Math.Max(largest, Math.Max(dr, Math.Max(dg, db)));
                    }
                }

                double mean = total / (3.0 * ours.Width * ours.Height);
                if (largest > MaxChannelDifference || mean > MaxMeanDifference)
                {
                    return "the decoded pixels differ (largest channel difference " + largest.ToString(CultureInfo.InvariantCulture) + " of " + MaxChannelDifference
                        + " allowed, mean " + mean.ToString("0.000", CultureInfo.InvariantCulture) + " of " + MaxMeanDifference.ToString("0.00", CultureInfo.InvariantCulture) + " allowed)";
                }

                return null;
            }
        }
    }
}
