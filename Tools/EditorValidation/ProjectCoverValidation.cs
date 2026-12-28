using System.Buffers.Binary;
using SharpEngine.Editor;
using SharpEngine.UI;

internal static class ProjectCoverValidation
{
    internal static void Run(string TemporaryRoot, Action<bool, string> Require)
    {
        var CoverRoot = Path.Combine(TemporaryRoot, "ProjectCoverValidation");
        Directory.CreateDirectory(CoverRoot);

        const int SourceWidth = 1280;
        const int SourceHeight = 720;
        var Pixels = new byte[SourceWidth * SourceHeight * 4];
        var Viewport = new UiRect(240.0f, 80.0f, 800.0f, 520.0f);

        for (var TopY = 0; TopY < SourceHeight; TopY++)
        {
            var BottomY = SourceHeight - 1 - TopY;
            var RowOffset = BottomY * SourceWidth * 4;
            for (var X = 0; X < SourceWidth; X++)
            {
                var PixelOffset = RowOffset + (X * 4);
                var InsideViewport = X >= 240 && X < 1040 && TopY >= 80 && TopY < 600;
                if (!InsideViewport)
                {
                    Pixels[PixelOffset] = 16;
                    Pixels[PixelOffset + 1] = 18;
                    Pixels[PixelOffset + 2] = 22;
                    Pixels[PixelOffset + 3] = 255;
                    continue;
                }

                var TopHalf = TopY < 340;
                Pixels[PixelOffset] = TopHalf ? (byte)220 : (byte)40;
                Pixels[PixelOffset + 1] = TopHalf ? (byte)160 : (byte)180;
                Pixels[PixelOffset + 2] = TopHalf ? (byte)40 : (byte)230;
                Pixels[PixelOffset + 3] = 255;
            }
        }

        var Frame = new ProjectCoverFrame(SourceWidth, SourceHeight, Pixels);
        var Resized = EditorProjectCover.CropAndResizeBgra(Frame, Viewport, 640, 360);
        Require(Resized.Width == 640 && Resized.Height == 360,
            $"EditorProjectCover must produce a 640x360 cropped cover frame (got {Resized.Width}x{Resized.Height})");

        var TopSampleOffset = (Resized.Height - 1 - 16) * Resized.Width * 4 + (320 * 4);
        var BottomSampleOffset = 16 * Resized.Width * 4 + (320 * 4);
        Require(Resized.BgraPixels[TopSampleOffset] > 200 && Resized.BgraPixels[TopSampleOffset + 2] < 80,
            "EditorProjectCover top scanline must preserve top-half viewport color without vertical inversion");
        Require(Resized.BgraPixels[BottomSampleOffset + 2] > 200 && Resized.BgraPixels[BottomSampleOffset] < 80,
            "EditorProjectCover bottom scanline must preserve bottom-half viewport color without vertical inversion");
        Require(Resized.BgraPixels[TopSampleOffset + 3] == 255 && Resized.BgraPixels[BottomSampleOffset + 3] == 255,
            "EditorProjectCover must emit opaque alpha pixels");

        var PngBytes = EditorProjectCover.EncodeViewportCoverPng(Frame, Viewport, 640, 360);
        Require(PngBytes.Length > 64 &&
                PngBytes[0] == 137 &&
                PngBytes[1] == 80 &&
                PngBytes[2] == 78 &&
                PngBytes[3] == 71,
            "EditorProjectCover.EncodeViewportCoverPng must emit a valid PNG header");
        var EncodedWidth = BinaryPrimitives.ReadUInt32BigEndian(PngBytes.AsSpan(16, 4));
        var EncodedHeight = BinaryPrimitives.ReadUInt32BigEndian(PngBytes.AsSpan(20, 4));
        Require(EncodedWidth == 640 && EncodedHeight == 360,
            $"Encoded auto cover PNG dimensions must be 640x360 (got {EncodedWidth}x{EncodedHeight})");

        var SavedPath = EditorProjectCover.WriteAutoCoverPng(CoverRoot, PngBytes);
        var ExpectedPath = Path.Combine(CoverRoot, "Saved", "AutoScreenshot.png");
        Require(string.Equals(Path.GetFullPath(SavedPath), Path.GetFullPath(ExpectedPath), StringComparison.OrdinalIgnoreCase) &&
                File.Exists(ExpectedPath) &&
                new FileInfo(ExpectedPath).Length == PngBytes.Length,
            "EditorProjectCover.WriteAutoCoverPng must atomically write Saved/AutoScreenshot.png");
    }
}
