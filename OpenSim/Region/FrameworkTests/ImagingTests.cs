using System;
using System.IO;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Scripting.DynamicTexture;
using OpenSim.Region.CoreModules.Scripting.VectorRender;
using OpenSim.Region.CoreModules.World.Terrain.FileLoaders;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Interfaces;
using SkiaSharp;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// Headless checks of the SkiaSharp based image handling: the JPEG 2000 facade, the vector
    /// drawing texture, dynamic texture blending and the terrain image loaders.
    /// </summary>
    [TestFixture]
    public class ImagingTests
    {
        private static SKBitmap Solid(int width, int height, SKColor colour)
        {
            SKBitmap bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (SKCanvas canvas = new SKCanvas(bitmap))
                canvas.Clear(colour);
            return bitmap;
        }

        private static void AssertPixel(SKBitmap bitmap, int x, int y, SKColor expected, int tolerance)
        {
            SKColor actual = bitmap.GetPixel(x, y);
            Assert.That(Math.Abs(actual.Red - expected.Red), Is.LessThanOrEqualTo(tolerance), "red at " + x + "," + y + ": " + actual);
            Assert.That(Math.Abs(actual.Green - expected.Green), Is.LessThanOrEqualTo(tolerance), "green at " + x + "," + y + ": " + actual);
            Assert.That(Math.Abs(actual.Blue - expected.Blue), Is.LessThanOrEqualTo(tolerance), "blue at " + x + "," + y + ": " + actual);
        }

        [Test]
        public void J2KLosslessRoundTripKeepsSizeAndPixels()
        {
            using (SKBitmap source = new SKBitmap(new SKImageInfo(8, 4, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                using (SKCanvas canvas = new SKCanvas(source))
                {
                    canvas.Clear(new SKColor(10, 20, 30, 255));
                    using (SKPaint paint = new SKPaint { Color = new SKColor(200, 100, 50, 255) })
                        canvas.DrawRect(4, 0, 4, 4, paint);
                }

                byte[] encoded = J2K.Encode(source, true);
                Assert.That(encoded.Length, Is.GreaterThan(0));

                using (SKBitmap decoded = J2K.Decode(encoded))
                {
                    Assert.AreEqual(8, decoded.Width);
                    Assert.AreEqual(4, decoded.Height);
                    AssertPixel(decoded, 1, 1, new SKColor(10, 20, 30), 0);
                    AssertPixel(decoded, 6, 2, new SKColor(200, 100, 50), 0);
                }
            }
        }

        [Test]
        public void VectorRenderDrawsFilledRectangleAndText()
        {
            // Opaque PenColour is AARRGGBB, as the script commands have always taken it.
            string commands = "PenColour FFFF0000; MoveTo 10,10; FillRectangle 20,20; " +
                              "PenColour FF000000; FontName NoSuchFontAnywhere; FontSize 8; MoveTo 2,40; Text hello";

            using (SKBitmap rendered = VectorRenderModule.RenderBitmap(commands, "width:64,height:64"))
            {
                byte[] j2k = J2K.Encode(rendered, true);

                using (SKBitmap bitmap = J2K.Decode(j2k))
                {
                    Assert.AreEqual(64, bitmap.Width);
                    Assert.AreEqual(64, bitmap.Height);
                    AssertPixel(bitmap, 20, 20, new SKColor(255, 0, 0), 0);
                    AssertPixel(bitmap, 60, 5, SKColors.White, 0);
                    AssertPixel(bitmap, 5, 5, SKColors.White, 0);
                }
            }
        }

        [Test]
        public void VectorRenderHonoursBackgroundAndOutlineCommands()
        {
            string commands = "PenSize 1; PenColour blue; MoveTo 0,0; LineTo 31,0; Ellipse 10,10";

            using (SKBitmap bitmap = VectorRenderModule.RenderBitmap(commands, "width:32,height:32,bgcolour:yellow"))
            {
                Assert.AreEqual(32, bitmap.Width);
                Assert.AreEqual(32, bitmap.Height);
                AssertPixel(bitmap, 31, 31, SKColors.Yellow, 0);
                AssertPixel(bitmap, 15, 15, SKColors.Yellow, 0);
            }
        }

        [Test]
        public void VectorRenderTransparentBackgroundHasAlpha()
        {
            using (SKBitmap bitmap = VectorRenderModule.RenderBitmap("", "width:16,height:16,alpha:0"))
            {
                Assert.AreEqual(0, bitmap.GetPixel(3, 3).Alpha);
            }
        }

        [Test]
        public void DynamicTextureBlendPutsFrontOverBack()
        {
            DynamicTextureModule.DynamicTextureUpdater updater = new DynamicTextureModule.DynamicTextureUpdater();

            byte[] front;
            byte[] back;
            using (SKBitmap red = Solid(4, 4, new SKColor(255, 0, 0)))
                front = J2K.Encode(red, true);
            using (SKBitmap blue = Solid(4, 4, new SKColor(0, 0, 255)))
                back = J2K.Encode(blue, true);

            // Opaque front covers the back completely
            using (SKBitmap blended = J2K.Decode(updater.BlendTextures(front, back, false, 255)))
            {
                Assert.AreEqual(4, blended.Width);
                Assert.AreEqual(4, blended.Height);
                AssertPixel(blended, 2, 2, new SKColor(255, 0, 0), 0);
            }

            // Front made fully transparent shows only the back
            using (SKBitmap blended = J2K.Decode(updater.BlendTextures(front, back, true, 0)))
            {
                AssertPixel(blended, 2, 2, new SKColor(0, 0, 255), 0);
            }

            // Half transparent front gives a mix of both
            using (SKBitmap blended = J2K.Decode(updater.BlendTextures(front, back, true, 128)))
            {
                AssertPixel(blended, 2, 2, new SKColor(128, 0, 127), 3);
            }
        }

        [Test]
        public void DynamicTextureBlendOfGarbageReturnsNull()
        {
            DynamicTextureModule.DynamicTextureUpdater updater = new DynamicTextureModule.DynamicTextureUpdater();
            Assert.IsNull(updater.BlendTextures(new byte[] { 1, 2, 3 }, new byte[] { 4, 5, 6 }, false, 255));
        }

        [Test]
        public void TerrainPngRoundTripKeepsHeights()
        {
            const int size = 16;
            TerrainChannel map = new TerrainChannel(size, size);
            for (int x = 0; x < size; x++)
                for (int y = 0; y < size; y++)
                    map[x, y] = (x * size + y) / (float)(size * size) * 128f;

            string path = Path.Combine(Path.GetTempPath(), "halcyon-terrain-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                GenericImageLoader loader = new GenericImageLoader();
                loader.SaveFile(path, map);

                ITerrainChannel loaded = loader.LoadFile(path);
                Assert.AreEqual(size, loaded.Width);
                Assert.AreEqual(size, loaded.Height);

                // 8-bit greyscale quantises 0..128m into 255 steps, about half a metre each
                for (int x = 0; x < size; x++)
                    for (int y = 0; y < size; y++)
                        Assert.AreEqual(map[x, y], loaded[x, y], 0.6, "height at {0},{1}", x, y);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestCase("BMP", true)]
        [TestCase("GIF", true)]
        [TestCase("TIFF", false)]
        public void UnsupportedTerrainFormatsThrowNotSupported(string format, bool canLoad)
        {
            Type type = typeof(GenericImageLoader).Assembly.GetType(
                "OpenSim.Region.CoreModules.World.Terrain.FileLoaders." + format);
            Assert.IsNotNull(type);
            GenericImageLoader loader = (GenericImageLoader)Activator.CreateInstance(type);

            TerrainChannel map = new TerrainChannel(4, 4);
            Assert.Throws<NotSupportedException>(() => loader.SaveStream(new MemoryStream(), map));

            if (!canLoad)
                Assert.Throws<NotSupportedException>(() => loader.LoadStream(new MemoryStream()));
        }
    }
}
