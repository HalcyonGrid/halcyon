// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The water normal map of Halcyon's own default water (docs/environment.md, "The texture ids a sky names"): a tangent-space normal map of soft overlapping waves that tiles without a seam. A viewer's water
    /// shader reads the three colour channels as a normal, each from 0..255 to -1..1 (x to the right, y up the picture, z out of the surface), scrolls it along the water and repeats it, so the picture has to
    /// wrap and to lean only a little: a calm sea, not a choppy one. Drawn by code, from nothing but the pixel's position: no random generator, no clock, no input file, so the same code gives the same pixels and
    /// the texture is Halcyon's own work (no licence to carry). A test generates it and compares it with the shipped file.
    /// </summary>
    public static class WaterTextures
    {
        public const int Size = 256;

        /// <summary>
        /// The waves: four octaves of periodic noise, the cells across the picture of each (every count divides the size, so each octave wraps) and the weight of each. The weights halve, so the long swell dominates
        /// and the short ripples ride on it: wavelengths of about 64, 32, 16 and 8 pixels.
        /// </summary>
        private static readonly int[] Cells = { 4, 8, 16, 32 };

        private static readonly double[] Weights = { 1.0, 0.5, 0.25, 0.125 };

        /// <summary>The root mean square of the slope (rise over run) the picture is scaled to: about 8.5 degrees of lean, a calm surface; the steepest pixels are a few times that.</summary>
        public const double TypicalSlope = 0.15;

        /// <summary>The quantisation step (a fraction of the sample range) of the file: the decoded picture is within 1 or 2 levels of the drawn one.</summary>
        public const float NormalStep = 1f / 1024;

        /// <summary>
        /// A normal map of <see cref="Size"/> square, opaque. The height of the water is the sum of the octaves; the normal at a pixel is (-dh/dx, -dh/dy, 1) scaled to unit length, with the slope taken by central
        /// differences across the wrap (so the left edge sees the right edge as its neighbour and the picture tiles), and the whole height scaled so that the root mean square slope is <see cref="TypicalSlope"/>.
        /// </summary>
        public static SKBitmap NormalMap()
        {
            int n = Size;
            double[] height = new double[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double h = 0;
                    for (int octave = 0; octave < Cells.Length; octave++)
                        h += Weights[octave] * Periodic(x * Cells[octave] / (double)n, y * Cells[octave] / (double)n, Cells[octave], (uint)(20 + octave));
                    height[y * n + x] = h;
                }
            }

            double[] slopeX = new double[n * n], slopeY = new double[n * n];
            double sumSquares = 0;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int xa = SkyTextures.Wrap(x - 1, n), xb = SkyTextures.Wrap(x + 1, n), ya = SkyTextures.Wrap(y - 1, n), yb = SkyTextures.Wrap(y + 1, n);
                    double dx = (height[y * n + xb] - height[y * n + xa]) / 2;
                    double dy = (height[yb * n + x] - height[ya * n + x]) / 2;   // the picture's y runs down; the normal's y runs up, so the sign is flipped when the normal is written
                    slopeX[y * n + x] = dx;
                    slopeY[y * n + x] = dy;
                    sumSquares += dx * dx + dy * dy;
                }
            }

            double scale = TypicalSlope / Math.Sqrt(sumSquares / (n * n));
            SKBitmap bitmap = new SKBitmap(new SKImageInfo(n, n, SKColorType.Rgba8888, SKAlphaType.Opaque));
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double nx = -slopeX[y * n + x] * scale, ny = slopeY[y * n + x] * scale, nz = 1;
                    double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    bitmap.SetPixel(x, y, new SKColor(Channel(nx / length), Channel(ny / length), Channel(nz / length), 255));
                }
            }

            return bitmap;
        }

        /// <summary>A component of a unit vector, -1..1, as the byte a viewer reads back as <c>c / 127.5 - 1</c>.</summary>
        private static byte Channel(double v)
        {
            double b = Math.Round((v + 1) * 127.5);
            return (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
        }

        /// <summary>Value noise on a lattice of <paramref name="period"/> cells that wraps, interpolated with the quintic curve so that the slope (which is what the normal reads) is smooth too.</summary>
        private static double Periodic(double x, double y, int period, uint seed)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = Quintic(x - x0), fy = Quintic(y - y0);
            int xa = SkyTextures.Wrap(x0, period), xb = SkyTextures.Wrap(x0 + 1, period), ya = SkyTextures.Wrap(y0, period), yb = SkyTextures.Wrap(y0 + 1, period);
            double top = Lerp(SkyTextures.Lattice(xa, ya, seed), SkyTextures.Lattice(xb, ya, seed), fx);
            double bottom = Lerp(SkyTextures.Lattice(xa, yb, seed), SkyTextures.Lattice(xb, yb, seed), fx);
            return Lerp(top, bottom, fy);
        }

        private static double Quintic(double t) { return t * t * t * (t * (t * 6 - 15) + 10); }

        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        /// <summary>The normal map as a texture file (the same bytes every time): a bare codestream in the layout a viewer decodes (docs/aperture/api.md), three components, the 9/7 filter at a fine step.</summary>
        public static byte[] NormalMapFile()
        {
            using (SKBitmap image = NormalMap())
                return J2K.EncodeLossy(image, SkyTextures.LossyRate, NormalStep);
        }
    }
}
