// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The texture of Halcyon's own default sky that a viewer's cloud shader needs: a seamless noise (docs/environment.md). The shader (<c>cloudsF.glsl</c>) reads the red channel as a height field, wraps it
    /// (the viewer sets the address mode to repeat) and shifts it along the sky: it adds one sample of the texture over the dome (about one tile across it, at the sky's cloud scale) to a second sample of the same
    /// texture at sixteen times that frequency (so about fifteen tiles across the dome), multiplies the sum by ten around its middle and smooths the result, so a cloud is where the sum is above the middle and its edge
    /// is where the texture crosses it. A texture whose largest features are strong, or that has one dominant size of feature, shows as the same blobs again and again; a picture of one cloud does not tile at all.
    /// Drawn by code, from nothing but the pixel's position: no random generator, no clock, no input file, so the same code gives the same pixels and the texture is Halcyon's own work (no licence to carry).
    /// A test generates it and compares it with the shipped file.
    /// </summary>
    public static class SkyTextures
    {
        public const int CloudSize = 512;

        /// <summary>
        /// Octaves of periodic gradient noise: cells across the texture for each (two, so a wavelength of half the tile, up to 128, a wavelength of four texels) and the weight of each. The weights rise from the largest
        /// features to a peak at 16 cells, then fall: the shader looks at the texture at two scales and the sixteen times finer one repeats the tile about fifteen times over the sky, so the largest features are kept faint
        /// and the weight sits at the middle scales, where no one size of feature dominates. Every cell count divides the size, so each octave tiles.
        /// </summary>
        private static readonly int[] CloudCells = { 2, 4, 8, 16, 32, 64, 128 };
        private static readonly double[] CloudWeights = { 0.4, 0.6, 0.85, 1.0, 0.65, 0.3, 0.12 };

        /// <summary>How far each octave's lookup is moved by the octave below it, in the cells of the octave being looked up: the lattice is bent so that its straight rows never line up (domain warping). Periodic, as the fields that move it are.</summary>
        private const double CloudWarp = 0.5;

        /// <summary>
        /// The standard deviation of the result around 0.5, after the tails are eased in. The shader makes a cloud where the sum of its two samples is above the middle and goes from clear to solid over a tenth of a
        /// unit, so a narrow spread (0.10; the first generator's was 0.17) puts about a quarter of the sky in the gradual part of that range (the first generator's put about a seventh), instead of a hard edge between solid and clear.
        /// </summary>
        private const double CloudSpread = 0.10;

        /// <summary>The gradient directions of the noise, sixteen unit vectors a sixteenth of a turn apart (written out, so that no sine or cosine, which machines round differently, is in the result).</summary>
        private static readonly (double X, double Y)[] Directions =
        {
            (1.0, 0.0), (0.923879533, 0.382683432), (0.707106781, 0.707106781), (0.382683432, 0.923879533), (0.0, 1.0), (-0.382683432, 0.923879533), (-0.707106781, 0.707106781), (-0.923879533, 0.382683432),
            (-1.0, 0.0), (-0.923879533, -0.382683432), (-0.707106781, -0.707106781), (-0.382683432, -0.923879533), (0.0, -1.0), (0.382683432, -0.923879533), (0.707106781, -0.707106781), (0.923879533, -0.382683432),
        };

        /// <summary>A grey seamless noise of mean 0.5, opaque, <see cref="CloudSize"/> square.</summary>
        public static SKBitmap CloudNoise()
        {
            int n = CloudSize;
            double[] value = new double[n * n];
            double sum = 0, sumSquares = 0;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double v = 0, warpX = 0, warpY = 0;
                    for (int octave = 0; octave < CloudCells.Length; octave++)
                    {
                        int cells = CloudCells[octave];
                        double px = x * cells / (double)n, py = y * cells / (double)n;
                        v += CloudWeights[octave] * Gradient(px + warpX, py + warpY, cells, 20u + (uint)octave);

                        // The fields that bend the next octave's lookup: this octave's lattice, two other seeds, in the next octave's cells (the next lookup moves by this many of its own cells).
                        warpX = CloudWarp * 2 * Gradient(px, py, cells, 120u + (uint)octave);
                        warpY = CloudWarp * 2 * Gradient(px, py, cells, 220u + (uint)octave);
                    }

                    value[y * n + x] = v;
                    sum += v;
                    sumSquares += v * v;
                }
            }

            double mean = sum / value.Length;
            double deviation = Math.Sqrt(Math.Max(1e-12, sumSquares / value.Length - mean * mean));

            // Ease the tails in (a value far from the middle is pulled toward it: x / (1 + |x| / 3)), then scale to the spread, so that the field has a broad, flat-topped histogram and few extremes.
            double[] eased = new double[value.Length];
            double easedSumSquares = 0;
            for (int i = 0; i < value.Length; i++)
            {
                double z = (value[i] - mean) / deviation;
                z /= 1 + Math.Abs(z) / 3;
                eased[i] = z;
                easedSumSquares += z * z;
            }

            double easedDeviation = Math.Sqrt(Math.Max(1e-12, easedSumSquares / eased.Length));

            SKBitmap bitmap = new SKBitmap(new SKImageInfo(n, n, SKColorType.Rgba8888, SKAlphaType.Opaque));
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double v = 0.5 + eased[y * n + x] / easedDeviation * CloudSpread;
                    byte b = (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
                    bitmap.SetPixel(x, y, new SKColor(b, b, b, 255));
                }
            }
            return bitmap;
        }

        /// <summary>Gradient noise on a lattice of <paramref name="period"/> cells that wraps, smoothly (quintic) interpolated: about -0.7 to 0.7, mean 0.</summary>
        private static double Gradient(double x, double y, int period, uint seed)
        {
            double fx0 = Math.Floor(x), fy0 = Math.Floor(y);
            double fx = x - fx0, fy = y - fy0;
            int x0 = (int)fx0, y0 = (int)fy0;
            int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period), ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);
            double n00 = Corner(xa, ya, seed, fx, fy), n10 = Corner(xb, ya, seed, fx - 1, fy);
            double n01 = Corner(xa, yb, seed, fx, fy - 1), n11 = Corner(xb, yb, seed, fx - 1, fy - 1);
            double u = Quintic(fx), v = Quintic(fy);
            return Lerp(Lerp(n00, n10, u), Lerp(n01, n11, u), v);
        }

        private static double Corner(int ix, int iy, uint seed, double dx, double dy)
        {
            (double X, double Y) g = Directions[Hash(ix, iy, seed) >> 28];
            return g.X * dx + g.Y * dy;
        }

        private static double Quintic(double t) { return t * t * t * (t * (t * 6 - 15) + 10); }

        /// <summary>A well mixed 32-bit number that is a function of the lattice point and the seed (two rounds of the murmur3 finaliser, the second after the row is folded in: the first generator's single weak round left lattice rows alike, which showed as a cross of bright spots recurring across the tile).</summary>
        internal static uint Hash(int x, int y, uint seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + ((uint)y * 668265263u + (seed + 1u) * 2246822519u);
                h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16;
                h += (uint)y * 2654435761u;
                h ^= h >> 15; h *= 0x2c1b3c6du; h ^= h >> 12; h *= 0x297a2d39u; h ^= h >> 15;
                return h;
            }
        }

        internal static int Wrap(int i, int period) { return ((i % period) + period) % period; }

        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        /// <summary>A number in [0, 1) that is a function of the lattice point and the seed (an integer hash).</summary>
        internal static double Lattice(int x, int y, uint seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)y * 668265263u + (seed + 1u) * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return h / 4294967296.0;
            }
        }

        #region The halo, the rainbow, the star bloom and the moon of Halcyon's skies

        // A sky names these by Halcyon's own ids (DefaultEnvironments), never by an id a viewer has built in (docs/environment.md, docs/asset-provenance.md). The halo, the rainbow and the bloom are drawn here
        // from the pixel's position alone, with only addition, subtraction, multiplication, division and square roots (which every machine rounds alike), so the same code gives the same pixels everywhere.

        /// <summary>The size of the halo, the rainbow and the bloom.</summary>
        public const int Size = 256;

        /// <summary>The moon image: one picture, two discs.</summary>
        public const int MoonImageSize = 512;

        private static double Clamp01(double x) { return x < 0 ? 0 : x > 1 ? 1 : x; }

        private static double SmoothStep(double from, double to, double x) { double t = Clamp01((x - from) / (to - from)); return t * t * (3 - 2 * t); }

        /// <summary>A smooth bump of width <paramref name="width"/> either side of <paramref name="centre"/>: 1 in the middle, 0 at the ends and beyond.</summary>
        private static double Bump(double x, double centre, double width)
        {
            double t = (x - centre) / width;
            double q = 1 - t * t;
            return q <= 0 ? 0 : q * q;
        }

        private static byte Channel(double v) { return (byte)Math.Round(Clamp01(v) * 255); }

        private static SKBitmap NewImage(int width, int height) { return new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul)); }

        /// <summary>
        /// Writes a pixel, and writes a fully transparent one as transparent black. SkiaSharp 3 stored black under an alpha of 0 whatever colour the pixel was given, SkiaSharp 4 keeps the colour; the shipped files
        /// (<c>bloom.j2c</c>, the moon) and the hashes that pin the images hold black there, and the colour under nothing is never seen, so the pictures do not change with the library.
        /// </summary>
        private static void Put(SKBitmap image, int x, int y, SKColor colour) { image.SetPixel(x, y, colour.Alpha == 0 ? new SKColor(0, 0, 0, 0) : colour); }

        /// <summary>
        /// The halo around the sun (<c>skyF.glsl</c>, <c>halo22</c>): the shader reads the column at x = 0 at v = sqrt(1 - d * d), d the cosine of the angle to the sun, so v is the sine of the angle and a halo at 22 degrees
        /// is a ring at v = 0.375 (a texture coordinate of 1 is the top of the picture). The colour is added to the sky, so the picture is black wherever there is no halo; the ring is a little red on the side
        /// nearer the sun and blue on the other, as an ice halo is. Every column is the same. The alpha is the ring's brightness.
        /// </summary>
        public static SKBitmap Halo()
        {
            SKBitmap image = NewImage(Size, Size);
            for (int y = 0; y < Size; y++)
            {
                double v = 1.0 - (y + 0.5) / Size;
                double t = (v - 0.375) / 0.045;
                double ring = Bump(v, 0.375, 0.045) + 0.12 * Bump(v, 0.375, 0.17);
                double red = ring * (1 - 0.30 * Clamp01(t)), green = ring * (1 - 0.10 * Math.Abs(Clamp01(t) - Clamp01(-t))), blue = ring * (1 - 0.30 * Clamp01(-t));
                SKColor c = new SKColor(Channel(red), Channel(green), Channel(blue), Channel(ring));
                for (int x = 0; x < Size; x++)
                    Put(image, x, y, c);
            }
            return image;
        }

        /// <summary>
        /// The rainbow (<c>skyF.glsl</c>, <c>rainbow</c>): the shader reads it at v from 0.175 (the outer edge of the bow, red) to 0.25 (the inner edge, violet), stretches the part above 0.25 over the interior, and
        /// reads v = 0 where there is no bow, so the picture is black below 0.175, spectral from 0.175 to 0.25, and a faint white light above that which fades away. The shader's x is a droplet size, which this
        /// picture ignores. The colours are brightness values the shader raises to a power, so they are bright here and dimmed by the sky's moisture level. The alpha is the brightest channel.
        /// </summary>
        public static SKBitmap Rainbow()
        {
            SKBitmap image = NewImage(Size, Size);
            for (int y = 0; y < Size; y++)
            {
                double v = 1.0 - (y + 0.5) / Size;
                double s = (v - 0.175) / 0.075;
                double band = SmoothStep(0.172, 0.19, v) * (1 - SmoothStep(0.245, 0.262, v));
                double light = 0.10 * SmoothStep(0.17, 0.2, v) * (1 - SmoothStep(0.25, 0.6, v));
                double red = Math.Min(1, Bump(s, 0.05, 0.35) + 0.45 * Bump(s, 1.0, 0.3)) * band * 0.95 + light;
                double green = Bump(s, 0.45, 0.35) * band * 0.95 + light;
                double blue = Math.Min(1, Bump(s, 0.8, 0.35) + 0.5 * Bump(s, 1.0, 0.3)) * band * 0.95 + light;
                SKColor c = new SKColor(Channel(red), Channel(green), Channel(blue), Channel(Math.Max(red, Math.Max(green, blue))));
                for (int x = 0; x < Size; x++)
                    Put(image, x, y, c);
            }
            return image;
        }

        /// <summary>
        /// The bloom a viewer draws for each star (<c>LLDrawPoolWLSky::renderStarsDeferred</c>: the texture's alpha is added to what is behind it, and it is clamped, so the edge has to be clear): white, with a soft
        /// radial falloff in the alpha, (1 - r * r) cubed, 1 in the middle and 0 at the edge.
        /// </summary>
        public static SKBitmap Bloom()
        {
            SKBitmap image = NewImage(Size, Size);
            double half = Size / 2.0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    double dx = (x + 0.5 - half) / half, dy = (y + 0.5 - half) / half;
                    double q = 1 - (dx * dx + dy * dy);
                    double a = q <= 0 ? 0 : q * q * q;
                    Put(image, x, y, new SKColor(255, 255, 255, Channel(a)));
                }
            }
            return image;
        }

        // The layout of the moon image: a large disc low on the left (the Moon's near side) and a small one high on the right (its far side), on nothing.
        private const int NearX = 200, NearY = 312, NearRadius = 180, FarX = 420, FarY = 92, FarRadius = 77;

        /// <summary>
        /// The moon a viewer draws (<c>moonF.glsl</c>: a quad whose texture is multiplied by the moon's brightness and blended by its alpha, and whose pixels of alpha 2/255 or less are discarded): one 512 by 512
        /// image holding two discs, the Moon's near side large and the far side small, from a global colour map of the Moon, which is NASA's CGI Moon Kit (docs/asset-provenance.md): <paramref name="map"/> is an
        /// equirectangular map, longitude increasing to the right from -180 to 180 degrees across the width with 0 in the middle, latitude 90 to -90 degrees down the height, north up (as the Kit's maps are).
        /// Each disc is an orthographic view of the sphere as seen from outside, the near side centred on longitude 0 and the far side on 180, both at latitude 0 with north up and east to the right: a pixel at (u, w) of the disc (u to the right, w up, scaled to a radius of 1) is the point of longitude
        /// lon0 + atan2(u, z) and latitude asin(w), z = sqrt(1 - u * u - w * w), sampled bilinearly (wrapping in longitude), and darkened toward the limb by 0.6 + 0.4 z so that each reads as a sphere. The edge is one pixel of
        /// anti-aliasing in the alpha. The large disc is 360 pixels across, centred at (200, 312), the small one 154 across, at (420, 92); outside them the pixel is the grey 0x55 of alpha 0 that the shader's comment names.
        /// </summary>
        public static SKBitmap TwoMoons(SKBitmap map)
        {
            SKBitmap image = NewImage(MoonImageSize, MoonImageSize);
            for (int y = 0; y < MoonImageSize; y++)
            {
                for (int x = 0; x < MoonImageSize; x++)
                {
                    SKColor c = Disc(map, x + 0.5, y + 0.5, NearX, NearY, NearRadius, 0.0);
                    if (c.Alpha == 0)
                        c = Disc(map, x + 0.5, y + 0.5, FarX, FarY, FarRadius, Math.PI);
                    Put(image, x, y, c);
                }
            }
            return image;
        }

        /// <summary>The colour of the pixel at (<paramref name="px"/>, <paramref name="py"/>) for the disc centred at (cx, cy), or the clear grey where the disc does not reach it.</summary>
        private static SKColor Disc(SKBitmap map, double px, double py, double cx, double cy, double radius, double centreLongitude)
        {
            double dx = px - cx, dy = py - cy;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double coverage = Clamp01(radius - distance + 0.5);
            if (coverage <= 0)
                return new SKColor(0x55, 0x55, 0x55, 0);

            double u = dx / radius, w = -dy / radius;
            double q = u * u + w * w;
            if (q > 0.9995)
            {
                double scale = Math.Sqrt(0.9995 / q);
                u *= scale; w *= scale;
                q = 0.9995;
            }

            double z = Math.Sqrt(1 - q);
            double longitude = centreLongitude + Math.Atan2(u, z), latitude = Math.Asin(w);
            double mx = (longitude / (2 * Math.PI) + 0.5) * map.Width - 0.5, my = (0.5 - latitude / Math.PI) * map.Height - 0.5;
            SKColor sample = Bilinear(map, mx, my);
            double shade = 0.6 + 0.4 * z;
            return new SKColor(Channel(sample.Red / 255.0 * shade), Channel(sample.Green / 255.0 * shade), Channel(sample.Blue / 255.0 * shade), Channel(coverage));
        }

        private static SKColor Bilinear(SKBitmap map, double x, double y)
        {
            int w = map.Width, h = map.Height;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = x - x0, fy = y - y0;
            int xa = Wrap(x0, w), xb = Wrap(x0 + 1, w), ya = Math.Max(0, Math.Min(h - 1, y0)), yb = Math.Max(0, Math.Min(h - 1, y0 + 1));
            SKColor a = map.GetPixel(xa, ya), b = map.GetPixel(xb, ya), c = map.GetPixel(xa, yb), d = map.GetPixel(xb, yb);
            return new SKColor(Mix(a.Red, b.Red, c.Red, d.Red, fx, fy), Mix(a.Green, b.Green, c.Green, d.Green, fx, fy), Mix(a.Blue, b.Blue, c.Blue, d.Blue, fx, fy));
        }

        private static byte Mix(byte a, byte b, byte c, byte d, double fx, double fy)
        {
            return (byte)Math.Round(Lerp(Lerp(a, b, fx), Lerp(c, d, fx), fy));
        }

        #endregion

        #region The files a viewer reads

        // A viewer's JPEG 2000 reader takes a bare codestream (Halcyon.Framework.J2K writes one, LRCP, 5 levels, 64 by 64 blocks, 5 layers), so every file here is the one J2K layout: the smooth pictures (the cloud
        // noise, the bloom and the moon) in the irreversible 9/7 with a quantisation step fine enough that the decoded picture is within a few levels of the drawn one, the halo and the rainbow (whose black has to
        // stay black and which are tiny) in the reversible 5/3. The rate is a ceiling that the step stays well under, so it never cuts a picture short.

        /// <summary>The ceiling, in bits per pixel over all components, of the lossy files: above what any of them needs at its quantisation step.</summary>
        public const double LossyRate = 8.0;

        /// <summary>The quantisation steps (a fraction of the sample range) of the lossy files; the decoded picture is within 1 level of the drawn cloud noise and bloom and 4 of the moon.</summary>
        public const float CloudStep = 1f / 512, BloomStep = 1f / 512, MoonStep = 1f / 256;

        /// <summary>The cloud noise as a texture file (the same bytes every time).</summary>
        public static byte[] CloudNoiseFile()
        {
            using (SKBitmap image = CloudNoise())
                return J2K.EncodeLossy(image, LossyRate, CloudStep);
        }

        /// <summary>The halo as a texture file: lossless, so that the black around the ring stays black.</summary>
        public static byte[] HaloFile()
        {
            using (SKBitmap image = Halo())
                return J2K.Encode(image, true);
        }

        /// <summary>The rainbow as a texture file: lossless.</summary>
        public static byte[] RainbowFile()
        {
            using (SKBitmap image = Rainbow())
                return J2K.Encode(image, true);
        }

        /// <summary>The star bloom as a texture file.</summary>
        public static byte[] BloomFile()
        {
            using (SKBitmap image = Bloom())
                return J2K.EncodeLossy(image, LossyRate, BloomStep);
        }

        /// <summary>A moon image (<see cref="TwoMoons"/>) as a texture file.</summary>
        public static byte[] MoonFile(SKBitmap moon)
        {
            return J2K.EncodeLossy(moon, LossyRate, MoonStep);
        }

        #endregion
    }
}
