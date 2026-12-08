/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Globalization;
using System.IO;
using System.Net;
using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.Imaging;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using log4net;
using SkiaSharp;
using System.Reflection;

namespace Halcyon.Region.CoreModules.Scripting.VectorRender
{
    public class VectorRenderModule : IRegionModule, IDynamicTextureRender
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private string m_name = "VectorRenderModule";
        private Scene m_scene;
        private IDynamicTextureManager m_textureManager;
        
        public VectorRenderModule()
        {
        }

        #region IDynamicTextureRender Members

        public string GetContentType()
        {
            return ("vector");
        }

        public string GetName()
        {
            return m_name;
        }

        public bool SupportsAsynchronous()
        {
            return true;
        }

        public byte[] ConvertUrl(string url, string extraParams)
        {
            return null;
        }

        public byte[] ConvertStream(Stream data, string extraParams)
        {
            return null;
        }

        public bool AsyncConvertUrl(UUID id, string url, string extraParams)
        {
            return false;
        }

        public bool AsyncConvertData(UUID id, string bodyData, string extraParams)
        {
            Draw(bodyData, id, extraParams);
            return true;
        }

        #endregion

        #region IRegionModule Members

        public void Initialize(Scene scene, IConfigSource config)
        {
            if (m_scene == null)
            {
                m_scene = scene;
            }
        }

        public void PostInitialize()
        {
            m_textureManager = m_scene.RequestModuleInterface<IDynamicTextureManager>();
            if (m_textureManager != null)
            {
                m_textureManager.RegisterRender(GetContentType(), this);
            }
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return m_name; }
        }

        public bool IsSharedModule
        {
            get { return true; }
        }

        #endregion

        private void Draw(string data, UUID id, string extraParams)
        {
            byte[] imageJ2000 = new byte[0];

            using (SKBitmap bitmap = RenderBitmap(data, extraParams))
            {
                try
                {
                    imageJ2000 = J2K.Encode(bitmap, true);
                }
                catch (Exception)
                {
                    m_log.Error(
                        "[VECTORRENDERMODULE]: OpenJpeg Encode Failed.  Empty byte data returned!");
                }
            }
            m_textureManager.ReturnData(id, imageJ2000);
        }

        /// <summary>
        /// Interprets the extra parameters and the drawing commands of a "vector" dynamic
        /// texture and returns the resulting bitmap. This is the scene-independent part of
        /// <see cref="Draw"/>.
        /// </summary>
        public static SKBitmap RenderBitmap(string data, string extraParams)
        {
            // We need to cater for old scripts that didnt use extraParams neatly, they use either an integer size which represents both width and height, or setalpha
            // we will now support multiple comma seperated params in the form  width:256,height:512,alpha:255
            int width = 256;
            int height = 256;
            int alpha = 255; // 0 is transparent
            SKColor bgColour = SKColors.White;  // Default background color
            char altDataDelim = ';';

            char[] paramDelimiter = { ',' };
            char[] nvpDelimiter = { ':' };

            extraParams = extraParams.Trim();
            extraParams = extraParams.ToLowerInvariant();

            string[] nvps = extraParams.Split(paramDelimiter);

            int temp = -1;
            foreach (string pair in nvps)
            {
                string[] nvp = pair.Split(nvpDelimiter);
                string name = String.Empty;
                string value = String.Empty;

                if (nvp[0] != null)
                {
                    name = nvp[0].Trim();
                }

                if (nvp.Length == 2)
                {
                    value = nvp[1].Trim();
                }

                switch (name)
                {
                    case "width":
                        temp = parseIntParam(value);
                        if (temp != -1)
                        {
                            if (temp < 1)
                            {
                                width = 1;
                            }
                            else if (temp > 2048)
                            {
                                width = 2048;
                            }
                            else
                            {
                                width = temp;
                            }
                        }
                        break;
                    case "height":
                        temp = parseIntParam(value);
                        if (temp != -1)
                        {
                            if (temp < 1)
                            {
                                height = 1;
                            }
                            else if (temp > 2048)
                            {
                                height = 2048;
                            }
                            else
                            {
                                height = temp;
                            }
                        }
                        break;
                     case "alpha":
                          temp = parseIntParam(value);
                          if (temp != -1)
                          {
                              if (temp < 0)
                              {
                                  alpha = 0;
                              }
                              else if (temp > 255)
                              {
                                  alpha = 255;
                              }
                              else
                              {
                                  alpha = temp;
                              }
                          }
                          // Allow a bitmap w/o the alpha component to be created
                          else if (value.ToLowerInvariant() == "false") {
                               alpha = 256;
                          }
                          break;
                     case "bgcolour":
                         bgColour = ParseColour(value);
                         break;
                     case "altdatadelim":
                         altDataDelim = value.ToCharArray()[0];
                         break;
                     case "":
                         // blank string has been passed do nothing just use defaults
                     break;
                     default: // this is all for backwards compat, all a bit ugly hopfully can be removed in future
                         // could be either set alpha or just an int
                         if (name == "setalpha")
                         {
                             alpha = 0; // set the texture to have transparent background (maintains backwards compat)
                         }
                         else
                         {
                             // this function used to accept an int on its own that represented both
                             // width and height, this is to maintain backwards compat, could be removed
                             // but would break existing scripts
                             temp = parseIntParam(name);
                             if (temp != -1)
                             {
                                 if (temp > 1024)
                                    temp = 1024;

                                 if (temp < 128)
                                     temp = 128;

                                 width = temp;
                                 height = temp;
                             }
                         }
                     break;
                }
            }

            SKBitmap bitmap;

            if (alpha == 256)
            {
                // No alpha channel at all
                bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            }
            else
            {
                bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            }

            using (SKCanvas graph = new SKCanvas(bitmap))
            {
                if (alpha == 256)
                {
                    // A bitmap without alpha starts out black, the background colour is painted over that
                    graph.Clear(SKColors.Black);
                    using (SKPaint bgPaint = new SKPaint { Color = bgColour, Style = SKPaintStyle.Fill })
                    {
                        graph.DrawRect(0, 0, width, height, bgPaint);
                    }
                }
                else if (alpha >= 255)
                {
                    // this is really just to save people filling the
                    // background color in their scripts, only do when fully opaque.
                    // The background is painted over a transparent black surface and the result is
                    // then made fully opaque, so a fully transparent background colour comes out black.
                    graph.Clear(bgColour.Alpha == 0 ? SKColors.Black : bgColour.WithAlpha(255));
                }
                else
                {
                    // Black at the requested transparency
                    graph.Clear(new SKColor(0, 0, 0, (byte)alpha));
                }

                DrawCommands(data, graph, altDataDelim);
            }

            return bitmap;
        }

        /// <summary>
        /// Parses a colour given either as a hexadecimal ARGB value or as a colour name.
        /// </summary>
        private static SKColor ParseColour(string text)
        {
            int hex = 0;
            if (Int32.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex))
            {
                return new SKColor(unchecked((uint)hex));
            }

            // this doesn't fail, it just returns a transparent black if nothing is found
            System.Drawing.Color named = System.Drawing.Color.FromName(text);
            return new SKColor(named.R, named.G, named.B, named.A);
        }

        private static int parseIntParam(string strInt)
        {
            int parsed;
            try
            {
                parsed = Convert.ToInt32(strInt);
            }
            catch (Exception)
            {
                //Ckrinke: Add a WriteLine to remove the warning about 'e' defined but not used
                // m_log.Debug("Problem with Draw. Please verify parameters." + e.ToString());
                parsed = -1;
            }

            return parsed;
        }

        /// <summary>
        /// The font a drawing script has selected. Sizes are in points at 96 dpi, as they were
        /// with System.Drawing, and are converted to pixels for Skia.
        /// </summary>
        private sealed class ScriptFont
        {
            public string Name = "Arial";
            public float Size = 14;
            public bool Bold;
            public bool Italic;
            public bool Underline;
            public bool Strikeout;

            /// <summary>
            /// Creates the Skia font. The requested family may not exist on the host, in which
            /// case Skia's default typeface is used instead.
            /// </summary>
            public SKFont CreateFont()
            {
                return CreateSkFont(Name, Size, Bold, Italic);
            }
        }

        private static SKFont CreateSkFont(string name, float sizeInPoints, bool bold, bool italic)
        {
            SKTypeface typeface = null;
            try
            {
                typeface = SKTypeface.FromFamilyName(
                    name,
                    bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                    SKFontStyleWidth.Normal,
                    italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            }
            catch (Exception)
            {
                // fall through to the default typeface
            }

            // The host often lacks the requested family (Arial, say). GDI+ fell back to a sans serif
            // face, so prefer that to whatever Skia picks when nothing matches.
            if (typeface == null || !String.Equals(typeface.FamilyName, name, StringComparison.OrdinalIgnoreCase))
            {
                SKTypeface sans = null;
                try
                {
                    sans = SKTypeface.FromFamilyName(
                        "sans-serif",
                        bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                        SKFontStyleWidth.Normal,
                        italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
                }
                catch (Exception)
                {
                    // keep whatever we have
                }

                if (sans != null)
                    typeface = sans;
            }

            if (typeface == null)
                typeface = SKTypeface.Default;

            return new SKFont(typeface, sizeInPoints * 96f / 72f);
        }

        public void GetDrawStringSize(string text, string fontName, int fontSize,
                                      out double xSize, out double ySize)
        {
            using (SKFont font = CreateSkFont(fontName, fontSize, false, false))
            {
                xSize = font.MeasureText(text);
                ySize = font.Spacing;
            }
        }

        private static void DrawCommands(string data, SKCanvas graph, char dataDelim)
        {
            System.Drawing.Point startPoint = new System.Drawing.Point(0, 0);
            System.Drawing.Point endPoint = new System.Drawing.Point(0, 0);
            float penWidth = 7;
            SKColor penColour = SKColors.Black;
            ScriptFont myFont = new ScriptFont();

            char[] lineDelimiter = {dataDelim};
            char[] partsDelimiter = {','};
            string[] lines = data.Split(lineDelimiter);

            foreach (string line in lines)
            {
                string nextLine = line.Trim();
                //replace with switch, or even better, do some proper parsing
                if (nextLine.StartsWith("MoveTo", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 6, ref x, ref y);
                    startPoint.X = (int) x;
                    startPoint.Y = (int) y;
                }
                else if (nextLine.StartsWith("LineTo", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 6, ref x, ref y);
                    endPoint.X = (int) x;
                    endPoint.Y = (int) y;
                    using (SKPaint pen = CreatePen(penColour, penWidth))
                    {
                        graph.DrawLine(startPoint.X, startPoint.Y, endPoint.X, endPoint.Y, pen);
                    }
                    startPoint.X = endPoint.X;
                    startPoint.Y = endPoint.Y;
                }
                else if (nextLine.StartsWith("Text", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 4);
                    nextLine = nextLine.Trim();
                    DrawText(graph, nextLine, myFont, penColour, startPoint);
                }
                else if (nextLine.StartsWith("Image", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 5, ref x, ref y);
                    endPoint.X = (int) x;
                    endPoint.Y = (int) y;
                    using (SKBitmap image = ImageHttpRequest(nextLine.Trim()))
                    {
                        if (image != null)
                        {
                            using (SKImage skImage = SKImage.FromBitmap(image))
                            {
                                graph.DrawImage(skImage,
                                    new SKRect(startPoint.X, startPoint.Y, startPoint.X + x, startPoint.Y + y),
                                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                            }
                        }
                    }
                    startPoint.X += endPoint.X;
                    startPoint.Y += endPoint.Y;
                }
                else if (nextLine.StartsWith("Rectangle", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 9, ref x, ref y);
                    endPoint.X = (int) x;
                    endPoint.Y = (int) y;
                    using (SKPaint pen = CreatePen(penColour, penWidth))
                    {
                        graph.DrawRect(startPoint.X, startPoint.Y, endPoint.X, endPoint.Y, pen);
                    }
                    startPoint.X += endPoint.X;
                    startPoint.Y += endPoint.Y;
                }
                else if (nextLine.StartsWith("FillRectangle", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 13, ref x, ref y);
                    endPoint.X = (int) x;
                    endPoint.Y = (int) y;
                    using (SKPaint brush = CreateBrush(penColour))
                    {
                        graph.DrawRect(startPoint.X, startPoint.Y, endPoint.X, endPoint.Y, brush);
                    }
                    startPoint.X += endPoint.X;
                    startPoint.Y += endPoint.Y;
                }
                else if (nextLine.StartsWith("Ellipse", StringComparison.Ordinal))
                {
                    float x = 0;
                    float y = 0;
                    GetParams(partsDelimiter, ref nextLine, 7, ref x, ref y);
                    endPoint.X = (int) x;
                    endPoint.Y = (int) y;
                    using (SKPaint pen = CreatePen(penColour, penWidth))
                    {
                        graph.DrawOval(
                            new SKRect(startPoint.X, startPoint.Y, startPoint.X + endPoint.X, startPoint.Y + endPoint.Y),
                            pen);
                    }
                    startPoint.X += endPoint.X;
                    startPoint.Y += endPoint.Y;
                }
                else if (nextLine.StartsWith("FontSize", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 8);
                    nextLine = nextLine.Trim();
                    myFont.Size = Convert.ToSingle(nextLine, CultureInfo.InvariantCulture);
                    // A new System.Drawing.Font was created here, which dropped any style
                    myFont.Bold = myFont.Italic = myFont.Underline = myFont.Strikeout = false;
                }
                else if (nextLine.StartsWith("FontProp", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 8);
                    nextLine = nextLine.Trim();

                    string [] fprops = nextLine.Split(partsDelimiter);
                    foreach (string prop in  fprops) {

                        switch (prop)
                        {
                            case "B":
                                myFont.Bold = true;
                            break;
                            case "I":
                                myFont.Italic = true;
                            break;
                            case "U":
                                myFont.Underline = true;
                            break;
                            case "S":
                                myFont.Strikeout = true;
                            break;
                            case "R":
                                myFont.Bold = myFont.Italic = myFont.Underline = myFont.Strikeout = false;
                            break;
                        }
                    }
                }
                else if (nextLine.StartsWith("FontName", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 8);
                    myFont.Name = nextLine.Trim();
                    // A new System.Drawing.Font was created here, which dropped any style
                    myFont.Bold = myFont.Italic = myFont.Underline = myFont.Strikeout = false;
                }
                else if (nextLine.StartsWith("PenSize", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 7);
                    nextLine = nextLine.Trim();
                    penWidth = Convert.ToSingle(nextLine, CultureInfo.InvariantCulture);
                }
                else if (nextLine.StartsWith("PenColour", StringComparison.Ordinal))
                {
                    nextLine = nextLine.Remove(0, 9);
                    nextLine = nextLine.Trim();

                    penColour = ParseColour(nextLine);
                }
            }
        }

        /// <summary>
        /// A paint for outlines. System.Drawing did not anti-alias shapes by default, so neither do we.
        /// </summary>
        private static SKPaint CreatePen(SKColor colour, float width)
        {
            return new SKPaint
            {
                Color = colour,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = width,
                StrokeCap = SKStrokeCap.Butt,
                IsAntialias = false
            };
        }

        private static SKPaint CreateBrush(SKColor colour)
        {
            return new SKPaint
            {
                Color = colour,
                Style = SKPaintStyle.Fill,
                IsAntialias = false
            };
        }

        /// <summary>
        /// Draws text with its top left corner at the given point. System.Drawing positioned
        /// strings by their top, Skia positions them by their baseline, hence the ascent offset.
        /// </summary>
        private static void DrawText(SKCanvas graph, string text, ScriptFont scriptFont, SKColor colour,
                                     System.Drawing.Point topLeft)
        {
            using (SKFont font = scriptFont.CreateFont())
            using (SKPaint paint = new SKPaint { Color = colour, Style = SKPaintStyle.Fill, IsAntialias = true })
            {
                SKFontMetrics metrics = font.Metrics;
                float baseline = topLeft.Y - metrics.Ascent;

                foreach (string textLine in text.Split('\n'))
                {
                    string drawn = textLine.TrimEnd('\r');
                    graph.DrawText(drawn, topLeft.X, baseline, font, paint);

                    if (scriptFont.Underline || scriptFont.Strikeout)
                    {
                        float textWidth = font.MeasureText(drawn);
                        using (SKPaint linePaint = new SKPaint { Color = colour, Style = SKPaintStyle.Fill, IsAntialias = false })
                        {
                            if (scriptFont.Underline)
                            {
                                float thickness = Math.Max(1f, metrics.UnderlineThickness ?? font.Size / 14f);
                                float position = metrics.UnderlinePosition ?? font.Size / 10f;
                                graph.DrawRect(topLeft.X, baseline + position, textWidth, thickness, linePaint);
                            }
                            if (scriptFont.Strikeout)
                            {
                                float thickness = Math.Max(1f, metrics.StrikeoutThickness ?? font.Size / 14f);
                                float position = metrics.StrikeoutPosition ?? -font.Size / 4f;
                                graph.DrawRect(topLeft.X, baseline + position, textWidth, thickness, linePaint);
                            }
                        }
                    }

                    baseline += font.Spacing;
                }
            }
        }

        private static void GetParams(char[] partsDelimiter, ref string line, int startLength, ref float x, ref float y)
        {
            line = line.Remove(0, startLength);
            string[] parts = line.Split(partsDelimiter);
            if (parts.Length == 2)
            {
                string xVal = parts[0].Trim();
                string yVal = parts[1].Trim();
                x = Convert.ToSingle(xVal, CultureInfo.InvariantCulture);
                y = Convert.ToSingle(yVal, CultureInfo.InvariantCulture);
            }
            else if (parts.Length > 2)
            {
                string xVal = parts[0].Trim();
                string yVal = parts[1].Trim();
                x = Convert.ToSingle(xVal, CultureInfo.InvariantCulture);
                y = Convert.ToSingle(yVal, CultureInfo.InvariantCulture);

                line = String.Empty;
                for (int i = 2; i < parts.Length; i++)
                {
                    line = line + parts[i].Trim();
                    line = line + " ";
                }
            }
        }

        /// <summary>
        /// Fetches and decodes an image for the Image command. Returns null (after logging)
        /// if it cannot be fetched or decoded, so that one bad URL does not abort the drawing.
        /// </summary>
        private static SKBitmap ImageHttpRequest(string url)
        {
            try
            {
                WebRequest request = HttpWebRequest.Create(url);
                OutsideCertificateCheck.Apply((HttpWebRequest)request);
                using (HttpWebResponse response = (HttpWebResponse) (request).GetResponse())
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        using (Stream responseStream = response.GetResponseStream())
                        using (MemoryStream buffered = new MemoryStream())
                        {
                            responseStream.CopyTo(buffered);
                            SKBitmap image = SKBitmap.Decode(buffered.ToArray());
                            if (image == null)
                                m_log.WarnFormat("[VECTORRENDERMODULE]: Unable to decode the image at {0}", url);
                            return image;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[VECTORRENDERMODULE]: Unable to fetch the image at {0}: {1}", url, e.Message);
            }

            return null;
        }
    }
}
