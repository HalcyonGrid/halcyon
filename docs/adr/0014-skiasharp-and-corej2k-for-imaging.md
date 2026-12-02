# 0014. SkiaSharp and CoreJ2K for imaging; texture layer boundaries are estimated

- Status: Accepted
- Date: 2026-11-11

## Context

Image work used GDI+ (`System.Drawing.Bitmap`, `Graphics`) and two JPEG 2000 codecs, native OpenJPEG and managed CSJ2K, both reached through LibreMetaverse 1.x. `System.Drawing.Common` throws on Linux since .NET 7, and LibreMetaverse 3 dropped both codecs in favour of CoreJ2K.

The texture sender also asked the codec where each quality layer of a texture ends, so that it could stop sending once a viewer had enough data for the detail level it wanted. Two decoder modules and a disk cache existed for that.

## Decision

- SkiaSharp is the bitmap library. CoreJ2K (with CoreJ2K.Skia) is the JPEG 2000 codec. `OpenSim.Framework.J2K` is the only code that calls the codec.
- Sculpt map decoding, the script texture modules (vector rendering, dynamic textures, load image URL) and the terrain image loaders are ported. `System.Drawing.Common` is removed; `System.Drawing.Color`, `Point` and `Rectangle` remain, since they are part of .NET and portable.
- CoreJ2K does not report quality layer boundaries. They are estimated from the data length, using the fallback table both old decoder modules already had. The two modules and the cache collapse into one module that does no decoding.

## Consequences

- These features work on Linux and are covered by headless tests.
- Terrain can no longer be saved as BMP, GIF or TIFF, or loaded from TIFF; the loaders say so and name PNG.
- Texture streaming over UDP sends by estimated boundaries. A viewer that gets too little for a detail level asks for more; one that gets too much wastes some bandwidth. Viewers that fetch textures over HTTP are unaffected. Exact boundaries would need a codestream parser.
- Vector-rendered text depends on the fonts installed on the host; a font a script asks for by name falls back to the default if absent. Output is visually equivalent to the GDI+ version, not pixel-identical, and has not been compared in a viewer.

## Evidence

- Commits d21a1f6a, 817a2411, 0b862f5b, 5629d52b. `OpenSim/Framework/J2K.cs`, `OpenSim/Region/FrameworkTests/ImagingTests.cs`.
