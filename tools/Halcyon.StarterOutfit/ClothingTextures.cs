using System;
using System.Collections.Generic;
using SkiaSharp;

namespace Halcyon.StarterOutfit
{
    /// <summary>
    /// The two clothing textures, drawn by code on the standard 512 x 512 upper and lower body layouts (docs/starter-outfit.md). Everything is a function of the pixel's
    /// position, the settings and the garment's length parameters; there is no random generator, no clock and no input file, so the same settings give the same pixels.
    /// <para>
    /// The layout facts below were measured on the standard template's length masks (the viewer cuts a garment's sleeve, hem, collar and waist where a mask's value passes
    /// the parameter's setting) and are the reason the trim follows the parameters. They are the part of this file that only a viewer can confirm: the tables say where the
    /// parameters cut, and a texture that is wrong there still looks like cloth, only with trim in the wrong place.
    /// </para>
    /// </summary>
    public static class ClothingTextures
    {
        public const int Size = 512;

        // Upper body layout: the torso (front on the left half, back on the right half) is the top 312 rows; the two arms are strips along the bottom, one from row 312 to 398 and
        // one from 398 to 512, the shoulder at the left end and the wrist towards the right. Each table is (position, mask value) with the value falling along the position: the
        // viewer shows the garment where the mask is at least 1 minus the parameter.
        private static readonly double[][] SleeveMaskA = { new[] { 0, 0.80 }, new[] { 32, 0.75 }, new[] { 64, 0.69 }, new[] { 96, 0.60 }, new[] { 128, 0.54 }, new[] { 160, 0.47 }, new[] { 192, 0.43 }, new[] { 224, 0.37 }, new[] { 256, 0.31 }, new[] { 288, 0.25 }, new[] { 320, 0.15 }, new[] { 352, 0.0 } };
        private static readonly double[][] SleeveMaskB = { new[] { 0, 0.80 }, new[] { 96, 0.80 }, new[] { 128, 0.70 }, new[] { 160, 0.62 }, new[] { 192, 0.53 }, new[] { 224, 0.47 }, new[] { 256, 0.43 }, new[] { 288, 0.37 }, new[] { 320, 0.31 }, new[] { 352, 0.25 }, new[] { 384, 0.14 }, new[] { 416, 0.0 } };
        private const int ArmStripsTop = 312;
        private const int ArmStripsSplit = 398;

        // The shirt's hem, by row.
        private static readonly double[][] HemMask = { new[] { 150, 1.0 }, new[] { 160, 0.95 }, new[] { 176, 0.88 }, new[] { 192, 0.77 }, new[] { 208, 0.66 }, new[] { 224, 0.55 }, new[] { 240, 0.41 }, new[] { 256, 0.33 }, new[] { 272, 0.24 }, new[] { 288, 0.12 }, new[] { 304, 0.03 }, new[] { 312, 0.0 } };

        // The neck openings, by depth below the top edge: the front at x 130 and the back at x 389, 133 pixels wide at the top edge and narrowing to a point.
        private static readonly double[][] CollarFrontMask = { new[] { 0, 0.10 }, new[] { 10, 0.14 }, new[] { 20, 0.20 }, new[] { 30, 0.21 }, new[] { 40, 0.26 }, new[] { 50, 0.31 }, new[] { 60, 0.36 }, new[] { 70, 0.42 }, new[] { 80, 0.49 }, new[] { 90, 0.57 }, new[] { 100, 0.65 } };
        private static readonly double[][] CollarBackMask = { new[] { 0, 0.10 }, new[] { 10, 0.16 }, new[] { 20, 0.21 }, new[] { 30, 0.26 }, new[] { 40, 0.28 }, new[] { 50, 0.35 }, new[] { 60, 0.42 }, new[] { 70, 0.47 }, new[] { 80, 0.48 }, new[] { 90, 0.55 }, new[] { 100, 0.63 } };
        private const double CollarFrontCentre = 130;
        private const double CollarBackCentre = 389;
        private const double CollarHalfWidth = 66;

        // Lower body layout: the legs run down from row 48 (the pelvis above them is cut by the waist), the legs end at the right at column 440, beyond which are the feet.
        private static readonly double[][] PantsLengthMask = { new[] { 48, 1.0 }, new[] { 64, 0.95 }, new[] { 80, 0.94 }, new[] { 96, 0.92 }, new[] { 112, 0.89 }, new[] { 128, 0.85 }, new[] { 144, 0.80 }, new[] { 160, 0.76 }, new[] { 176, 0.72 }, new[] { 192, 0.68 }, new[] { 208, 0.63 }, new[] { 224, 0.59 }, new[] { 240, 0.56 }, new[] { 256, 0.53 }, new[] { 272, 0.52 }, new[] { 288, 0.47 }, new[] { 304, 0.43 }, new[] { 320, 0.40 }, new[] { 336, 0.40 }, new[] { 352, 0.35 }, new[] { 368, 0.31 }, new[] { 384, 0.29 }, new[] { 400, 0.25 }, new[] { 416, 0.21 }, new[] { 432, 0.18 }, new[] { 448, 0.18 }, new[] { 464, 0.12 }, new[] { 480, 0.06 }, new[] { 496, 0.02 }, new[] { 512, 0.0 } };

        // The waist is cut by a mask that rises from row 0 to row 44; the pants show where it is at least 1 minus the waist parameter. It falls with the row, so it is listed as the
        // inverse of a falling table: (row, mask) rising here, which Crossing handles.
        private static readonly double[][] WaistMask = { new[] { 0, 0.20 }, new[] { 4, 0.20 }, new[] { 8, 0.27 }, new[] { 12, 0.35 }, new[] { 16, 0.40 }, new[] { 20, 0.49 }, new[] { 24, 0.57 }, new[] { 28, 0.68 }, new[] { 32, 0.78 }, new[] { 36, 0.87 }, new[] { 40, 0.97 }, new[] { 44, 1.0 } };
        private const int PantsLegsRight = 440;

        public static SKBitmap Shirt(ShirtTextureSettings texture, IReadOnlyDictionary<int, double> shirt)
        {
            double sleeve = shirt[800];
            double bottom = shirt[801];
            double collarFront = shirt[802];
            double collarBack = shirt[781];

            double cutA = Crossing(SleeveMaskA, 1 - sleeve);
            double cutB = Crossing(SleeveMaskB, 1 - sleeve);
            double hemY = Crossing(HemMask, 1 - bottom);
            double depthFront = Math.Max(4, Crossing(CollarFrontMask, 1 - collarFront));
            double depthBack = Math.Max(4, Crossing(CollarBackMask, 1 - collarBack));

            Weave weave = new Weave(texture.WeavePeriod, false);
            double[] main = { texture.Main.R, texture.Main.G, texture.Main.B };
            double[] trim = { texture.Trim.R, texture.Trim.G, texture.Trim.B };
            double[] thread = Scale(main, 0.70);
            int collarWidth = texture.CollarWidth;
            int cuffWidth = texture.CuffWidth;

            SKBitmap bitmap = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    double[] colour = Cloth(main, weave, texture.WeaveContrast, texture.Slub, x, y, 1);

                    if (y >= ArmStripsTop)
                    {
                        // The cuff: a knitted band along the arm that ends where the sleeve does, with the seam where it joins the sleeve and a darker rim at the very end.
                        double cut = y < ArmStripsSplit ? cutA : cutB;
                        double along = cut - x;
                        if (cuffWidth > 0)
                        {
                            double band = Edge(along, 0, cuffWidth);
                            if (band > 0)
                            {
                                double[] knit = Knit(trim, weave, x, y, true);
                                knit = Scale(knit, 1 - 0.10 * Math.Exp(-along / 3.0));
                                colour = Mix(colour, knit, band);
                                colour = Mix(colour, Scale(trim, 0.80), Line(along, 0.0, 1.4) * 0.8);
                            }

                            colour = Mix(colour, thread, Dashed(along - cuffWidth - 1.5, y, 1.8));
                            colour = Mix(colour, thread, Dashed(along - cuffWidth - 4.5, y, 1.8) * 0.7);
                        }
                    }
                    else
                    {
                        // The hem: the cloth turned up and stitched twice, a little darker over the fold.
                        double fromHem = hemY - y;
                        if (fromHem > 0 && fromHem < 14)
                        {
                            colour = Scale(colour, 1 - 0.06 * Smooth(fromHem, 0, 2) * (1 - Smooth(fromHem, 11, 13)));
                            colour = Mix(colour, thread, Dashed(fromHem - 8, x, 1.8));
                            colour = Mix(colour, thread, Dashed(fromHem - 11, x, 1.8) * 0.8);
                        }

                        // The collar: a ribbed band round each neck opening, with a stitch line at its outer edge.
                        foreach ((double centre, double depth) neck in new[] { (CollarFrontCentre, depthFront), (CollarBackCentre, depthBack) })
                        {
                            if (collarWidth <= 0)
                                continue;

                            double outer = InNeck(x, y, neck.centre, neck.depth, collarWidth);
                            double inner = InNeck(x, y, neck.centre, neck.depth, 0);
                            double ring = Clamp(outer - inner, 0, 1);
                            if (ring > 0)
                            {
                                double[] knit = Knit(trim, weave, x, y, false);
                                colour = Mix(colour, knit, ring);
                            }
                        }
                    }

                    bitmap.SetPixel(x, y, ToColor(colour));
                }
            }

            return bitmap;
        }

        public static SKBitmap Pants(PantsTextureSettings texture, IReadOnlyDictionary<int, double> pants)
        {
            double waist = pants[814];
            double length = pants[815];

            double waistTop = CrossingRising(WaistMask, 1 - waist);
            double cutY = Crossing(PantsLengthMask, 1 - length);

            Weave weave = new Weave(texture.WeavePeriod, true);
            double[] main = { texture.Main.R, texture.Main.G, texture.Main.B };
            double[] stitch = { texture.Stitch.R, texture.Stitch.G, texture.Stitch.B };
            int band = texture.WaistbandWidth;

            SKBitmap bitmap = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    double[] colour = Cloth(main, weave, texture.WeaveContrast, texture.Slub, x, y, 2);

                    // The waistband: a slightly heavier band under the waist edge, topstitched along both its edges.
                    double below = y - waistTop;
                    if (band > 0 && below >= 0 && below <= band + 1)
                    {
                        colour = Scale(colour, 0.90 + 0.10 * Smooth(below, band - 1, band + 1));
                        colour = Mix(colour, stitch, Dashed(below - 2, x, 2.0) * 0.95);
                        colour = Mix(colour, stitch, Dashed(below - band + 2, x, 2.0) * 0.95);
                    }

                    // The hem: turned up and topstitched twice, a little darker over the fold.
                    double fromHem = cutY - y;
                    if (fromHem > 0 && fromHem < 16)
                    {
                        colour = Scale(colour, 1 - 0.07 * Smooth(fromHem, 0, 2) * (1 - Smooth(fromHem, 13, 15)));
                        colour = Mix(colour, stitch, Dashed(fromHem - 10, x, 2.0) * 0.95);
                        colour = Mix(colour, stitch, Dashed(fromHem - 13.5, x, 2.0) * 0.8);
                    }

                    bitmap.SetPixel(x, y, ToColor(colour));
                }
            }

            return bitmap;
        }

        // --- the cloth ---

        /// <summary>The cloth at a pixel: the main colour times the weave, the slow shade of the yarn and the thread-to-thread variation.</summary>
        private static double[] Cloth(double[] main, Weave weave, double contrast, double slub, int x, int y, int seed)
        {
            double h = weave.Half;
            int ix = (int)Math.Floor(x / h);
            int iy = (int)Math.Floor(y / h);

            double brightness = 1
                + contrast * weave.Shade(x, y)
                + contrast * 0.30 * (Hash(ix, iy, seed) - 0.5)
                + slub * 2 * (Noise(x / 37.0, y / 37.0, seed + 10) - 0.5)
                + slub * 1.0 * (Noise(x / 5.0, y / 190.0, seed + 20) - 0.5)
                + slub * 0.5 * (Noise(x / 190.0, y / 5.0, seed + 30) - 0.5);
            return Scale(main, brightness);
        }

        /// <summary>A knitted band (the collar and the cuffs): fine ribs running along the band, in the trim colour.</summary>
        private static double[] Knit(double[] trim, Weave weave, int x, int y, bool ribsAlongX)
        {
            double along = ribsAlongX ? y : x;
            double rib = 0.5 + 0.5 * Math.Cos(2 * Math.PI * along / 3.0);
            double grain = Hash(x, y, 91) - 0.5;
            return Scale(trim, 1 - 0.07 * rib + 0.025 * grain);
        }

        /// <summary>
        /// How far inside the neck opening a pixel is, 0 to 1 over its edge, for an opening of this depth widened by <paramref name="grow"/> pixels: a U that is 132 pixels wide at the
        /// top edge and narrows to a point <paramref name="depth"/> pixels down.
        /// </summary>
        private static double InNeck(int x, int y, double centre, double depth, double grow)
        {
            double d = depth + grow;
            double half = (CollarHalfWidth + grow) * Math.Pow(Math.Max(0, 1 - y / d), 0.9);
            double inside = half - Math.Abs(x - centre);
            double down = d - y;
            return Clamp(Math.Min(inside, down) + 0.5, 0, 1);
        }

        // --- the weave ---

        /// <summary>
        /// A weave's brightness pattern over one repeat, centred on zero and scaled so that the lowest point is -0.5 and the highest 0.5: the plain weave
        /// is threads over and under one another in a checkerboard of rounded crowns, the twill diagonal ribs. The caller scales it by the contrast.
        /// </summary>
        private sealed class Weave
        {
            private readonly int m_period;
            private readonly bool m_twill;
            private readonly double[] m_tile;

            public Weave(int period, bool twill)
            {
                m_period = period;
                m_twill = twill;
                Half = period / 2.0;
                m_tile = new double[period * period];

                double min = double.MaxValue;
                double max = double.MinValue;
                double sum = 0;
                for (int y = 0; y < period; y++)
                {
                    for (int x = 0; x < period; x++)
                    {
                        double v = Raw(x, y);
                        m_tile[y * period + x] = v;
                        min = Math.Min(min, v);
                        max = Math.Max(max, v);
                        sum += v;
                    }
                }

                double mean = sum / (period * period);
                double span = Math.Max(1e-9, max - min);
                for (int i = 0; i < m_tile.Length; i++)
                    m_tile[i] = (m_tile[i] - mean) / span;
            }

            /// <summary>Half a period: a thread's width.</summary>
            public double Half { get; }

            public double Shade(int x, int y)
            {
                return m_tile[(y % m_period) * m_period + (x % m_period)];
            }

            private double Raw(int x, int y)
            {
                double px = x + 0.5;
                double py = y + 0.5;
                if (m_twill)
                {
                    double rib = 0.5 + 0.5 * Math.Cos(2 * Math.PI * (px + py) / m_period);
                    double thread = 0.85 + 0.15 * Math.Cos(2 * Math.PI * px / Half);
                    return rib * thread;
                }

                double tx = px / Half;
                double ty = py / Half;
                int ix = (int)Math.Floor(tx);
                int iy = (int)Math.Floor(ty);
                double fx = tx - ix;
                double fy = ty - iy;
                bool horizontalOnTop = ((ix + iy) & 1) == 0;
                double across = Math.Pow(Math.Sin(Math.PI * (horizontalOnTop ? fy : fx)), 0.6);
                double along = 0.75 + 0.25 * Math.Sin(Math.PI * (horizontalOnTop ? fx : fy));
                return across * along * (horizontalOnTop ? 1.0 : 0.88);
            }
        }

        // --- stitches, edges and tables ---

        /// <summary>How much a line of the given width covers a pixel that is <paramref name="distance"/> pixels from its centre.</summary>
        private static double Line(double distance, double centre, double width)
        {
            return Clamp(width / 2 + 0.5 - Math.Abs(distance - centre), 0, 1);
        }

        /// <summary>A stitch line (3 pixels of thread, 2 of gap) at <paramref name="distance"/> 0, running along the other axis at <paramref name="along"/>.</summary>
        private static double Dashed(double distance, int along, double width)
        {
            double cover = Line(distance, 0, width);
            if (cover <= 0)
                return 0;
            return along % 5 < 3 ? cover : 0;
        }

        /// <summary>1 inside [from, to], falling to 0 over half a pixel at each end.</summary>
        private static double Edge(double position, double from, double to)
        {
            return Clamp(position - from + 0.5, 0, 1) * Clamp(to - position + 0.5, 0, 1);
        }

        private static double Smooth(double x, double a, double b)
        {
            double t = Clamp((x - a) / (b - a), 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>
        /// The position at which a table's mask value (falling along the position) drops below <paramref name="threshold"/>: where the viewer's cut for that parameter falls. At or above the first
        /// value it is the first position; at or below the last, the last.
        /// </summary>
        private static double Crossing(double[][] table, double threshold)
        {
            if (threshold >= table[0][1])
                return table[0][0];
            for (int i = 1; i < table.Length; i++)
            {
                if (threshold >= table[i][1])
                {
                    double span = table[i - 1][1] - table[i][1];
                    double t = span <= 0 ? 0 : (table[i - 1][1] - threshold) / span;
                    return table[i - 1][0] + t * (table[i][0] - table[i - 1][0]);
                }
            }

            return table[table.Length - 1][0];
        }

        /// <summary>The position at which a table's mask value, rising along the position, reaches <paramref name="threshold"/> (the first position when the mask starts above it).</summary>
        private static double CrossingRising(double[][] table, double threshold)
        {
            if (threshold <= table[0][1])
                return table[0][0];
            for (int i = 1; i < table.Length; i++)
            {
                if (threshold <= table[i][1])
                {
                    double span = table[i][1] - table[i - 1][1];
                    double t = span <= 0 ? 0 : (threshold - table[i - 1][1]) / span;
                    return table[i - 1][0] + t * (table[i][0] - table[i - 1][0]);
                }
            }

            return table[table.Length - 1][0];
        }

        // --- colour and noise ---

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        private static double[] Scale(double[] c, double f)
        {
            return new[] { c[0] * f, c[1] * f, c[2] * f };
        }

        private static double[] Mix(double[] a, double[] b, double t)
        {
            if (t <= 0)
                return a;
            t = Math.Min(1, t);
            return new[] { a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t };
        }

        private static SKColor ToColor(double[] c)
        {
            return new SKColor((byte)Math.Round(Clamp(c[0], 0, 255)), (byte)Math.Round(Clamp(c[1], 0, 255)), (byte)Math.Round(Clamp(c[2], 0, 255)));
        }

        private static uint Mix32(uint a)
        {
            a ^= a >> 16;
            a *= 0x7feb352d;
            a ^= a >> 15;
            a *= 0x846ca68b;
            a ^= a >> 16;
            return a;
        }

        /// <summary>A repeatable value in [0, 1) for a lattice point and a seed (an integer hash: no random generator, whose sequence a runtime may change).</summary>
        private static double Hash(int x, int y, int seed)
        {
            uint h = Mix32((uint)x * 0x9E3779B1u ^ (uint)seed * 0x85EBCA6Bu);
            h = Mix32(h + (uint)y * 0xC2B2AE35u);
            return h / 4294967296.0;
        }

        /// <summary>Smooth value noise in [0, 1): the hash at the four corners of the cell, blended.</summary>
        private static double Noise(double x, double y, int seed)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            double fx = x - x0;
            double fy = y - y0;
            fx = fx * fx * (3 - 2 * fx);
            fy = fy * fy * (3 - 2 * fy);
            double top = Hash(x0, y0, seed) * (1 - fx) + Hash(x0 + 1, y0, seed) * fx;
            double bottom = Hash(x0, y0 + 1, seed) * (1 - fx) + Hash(x0 + 1, y0 + 1, seed) * fx;
            return top * (1 - fy) + bottom * fy;
        }
    }
}
