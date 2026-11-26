// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The texture of Halcyon's own default sky that a viewer's cloud shader needs: a seamless noise (docs/environment.md). The shader reads the red channel as a height field, wraps it
    /// (the viewer sets the address mode to repeat) and shifts it along the sky, so a cloud texture has to tile and to vary smoothly around the middle of its range; a picture of one cloud
    /// does not, and draws hard-edged blobs in a repeating pattern. Drawn by code, from nothing but the pixel's position: no random generator, no clock, no input file, so the same code
    /// gives the same pixels and the texture is Halcyon's own work (no licence to carry). A test generates it and compares it with the shipped file.
    /// </summary>
    public static class SkyTextures
    {
        public const int CloudSize = 256;

        /// <summary>Octaves of periodic value noise: cells across the texture for each, and the weight of each (falling by about half). Every cell count divides the size, so each octave tiles.</summary>
        private static readonly int[] Cells = { 8, 16, 32, 64, 128 };

        private const double Spread = 0.17;   // the standard deviation of the result around 0.5: the shader makes a cloud where the noise is above about half, in a band of a tenth either way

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
                    double v = 0, weight = 1, total = 0;
                    for (int octave = 0; octave < Cells.Length; octave++)
                    {
                        v += weight * Periodic(x * Cells[octave] / (double)n, y * Cells[octave] / (double)n, Cells[octave], (uint)octave);
                        total += weight;
                        weight *= 0.55;
                    }

                    v /= total;
                    value[y * n + x] = v;
                    sum += v;
                    sumSquares += v * v;
                }
            }

            double mean = sum / value.Length;
            double deviation = Math.Sqrt(Math.Max(1e-12, sumSquares / value.Length - mean * mean));

            SKBitmap bitmap = new SKBitmap(new SKImageInfo(n, n, SKColorType.Rgba8888, SKAlphaType.Opaque));
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double v = 0.5 + (value[y * n + x] - mean) / deviation * Spread;
                    byte b = (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
                    bitmap.SetPixel(x, y, new SKColor(b, b, b, 255));
                }
            }
            return bitmap;
        }

        /// <summary>Value noise on a lattice of <paramref name="period"/> cells that wraps, smoothly interpolated.</summary>
        private static double Periodic(double x, double y, int period, uint seed)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = Smooth(x - x0), fy = Smooth(y - y0);
            int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period), ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);
            double top = Lerp(Lattice(xa, ya, seed), Lattice(xb, ya, seed), fx);
            double bottom = Lerp(Lattice(xa, yb, seed), Lattice(xb, yb, seed), fx);
            return Lerp(top, bottom, fy);
        }

        private static int Wrap(int i, int period) { return ((i % period) + period) % period; }

        private static double Smooth(double t) { return t * t * (3 - 2 * t); }

        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        /// <summary>A number in [0, 1) that is a function of the lattice point and the seed (an integer hash).</summary>
        private static double Lattice(int x, int y, uint seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)y * 668265263u + (seed + 1u) * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return h / 4294967296.0;
            }
        }
    }
}
