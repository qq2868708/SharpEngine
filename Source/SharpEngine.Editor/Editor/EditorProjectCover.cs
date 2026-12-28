using System.Text.Json;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Bottom-up BGRA pixel buffer used for project cover cropping and encoding.</summary>
public sealed record ProjectCoverFrame(int Width, int Height, byte[] BgraPixels);

/// <summary>Crops, downscales, and atomically persists automatic project cover thumbnails under Saved/AutoScreenshot.png.</summary>
public static class EditorProjectCover
{
    public const string AutoCoverRelativePath = "Saved/AutoScreenshot.png";
    public const int DefaultCoverWidth = 640;
    public const int DefaultCoverHeight = 360;

    public static string GetAutoCoverPath(string ProjectRoot)
    {
        if (string.IsNullOrWhiteSpace(ProjectRoot))
        {
            throw new ArgumentException("Project root is required", nameof(ProjectRoot));
        }
        return Path.Combine(Path.GetFullPath(ProjectRoot), "Saved", "AutoScreenshot.png");
    }

    internal static byte[] EncodeViewportCoverPng(
        NativeUiFrame Frame,
        UiRect? ViewportRect,
        int TargetWidth = DefaultCoverWidth,
        int TargetHeight = DefaultCoverHeight)
    {
        return EncodeViewportCoverPng(
            new ProjectCoverFrame(checked((int)Frame.Width), checked((int)Frame.Height), Frame.BgraPixels),
            ViewportRect,
            TargetWidth,
            TargetHeight);
    }

    public static byte[] EncodeViewportCoverPng(
        ProjectCoverFrame Frame,
        UiRect? ViewportRect,
        int TargetWidth = DefaultCoverWidth,
        int TargetHeight = DefaultCoverHeight)
    {
        var Resized = CropAndResizeBgra(Frame, ViewportRect, TargetWidth, TargetHeight);
        return UiPngEncoder.Encode(new NativeUiFrame(
            checked((uint)Resized.Width),
            checked((uint)Resized.Height),
            Resized.BgraPixels));
    }

    public static ProjectCoverFrame CropAndResizeBgra(
        ProjectCoverFrame Frame,
        UiRect? ViewportRect,
        int TargetWidth = DefaultCoverWidth,
        int TargetHeight = DefaultCoverHeight)
    {
        var SourceWidth = Frame.Width;
        var SourceHeight = Frame.Height;
        var ExpectedLength = checked(SourceWidth * SourceHeight * 4);
        if (SourceWidth <= 0 || SourceHeight <= 0 || Frame.BgraPixels.Length != ExpectedLength)
        {
            throw new InvalidDataException("Native UI frame dimensions do not match pixel buffer length");
        }
        if (TargetWidth <= 0 || TargetHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(TargetWidth), "Target cover dimensions must be positive");
        }

        var CropLeft = 0;
        var CropTop = 0;
        var CropWidth = SourceWidth;
        var CropHeight = SourceHeight;

        if (ViewportRect.HasValue)
        {
            var Rect = ViewportRect.Value;
            var ClampedLeft = Math.Clamp((int)MathF.Floor(Rect.X), 0, SourceWidth - 1);
            var ClampedTop = Math.Clamp((int)MathF.Floor(Rect.Y), 0, SourceHeight - 1);
            var ClampedRight = Math.Clamp((int)MathF.Ceiling(Rect.X + Rect.Width), ClampedLeft + 1, SourceWidth);
            var ClampedBottom = Math.Clamp((int)MathF.Ceiling(Rect.Y + Rect.Height), ClampedTop + 1, SourceHeight);
            var CandidateWidth = ClampedRight - ClampedLeft;
            var CandidateHeight = ClampedBottom - ClampedTop;
            if (CandidateWidth >= 64 && CandidateHeight >= 64)
            {
                CropLeft = ClampedLeft;
                CropTop = ClampedTop;
                CropWidth = CandidateWidth;
                CropHeight = CandidateHeight;
                if (CropHeight >= 220)
                {
                    var TopOverlayInset = Math.Min(42, (int)MathF.Round(CropHeight * 0.12f));
                    CropTop += TopOverlayInset;
                    CropHeight -= TopOverlayInset;
                }
            }
        }

        var TargetAspect = (float)TargetWidth / TargetHeight;
        var SourceAspect = (float)CropWidth / CropHeight;
        if (SourceAspect > TargetAspect)
        {
            var FittedWidth = Math.Clamp((int)MathF.Round(CropHeight * TargetAspect), 1, CropWidth);
            CropLeft += (CropWidth - FittedWidth) / 2;
            CropWidth = FittedWidth;
        }
        else if (SourceAspect < TargetAspect)
        {
            var FittedHeight = Math.Clamp((int)MathF.Round(CropWidth / TargetAspect), 1, CropHeight);
            CropTop += (CropHeight - FittedHeight) / 2;
            CropHeight = FittedHeight;
        }

        var OutputWidth = Math.Min(TargetWidth, CropWidth);
        var OutputHeight = Math.Min(TargetHeight, CropHeight);
        var OutputPixels = new byte[checked(OutputWidth * OutputHeight * 4)];
        var SourceStride = SourceWidth * 4;
        var OutputStride = OutputWidth * 4;
        var ScaleX = (float)CropWidth / OutputWidth;
        var ScaleY = (float)CropHeight / OutputHeight;

        for (var DestTopY = 0; DestTopY < OutputHeight; DestTopY++)
        {
            var SampleTopStart = CropTop + (DestTopY * ScaleY);
            var SampleTopEnd = CropTop + ((DestTopY + 1) * ScaleY);
            var MinTopY = Math.Clamp((int)MathF.Floor(SampleTopStart), CropTop, CropTop + CropHeight - 1);
            var MaxTopY = Math.Clamp((int)MathF.Ceiling(SampleTopEnd) - 1, MinTopY, CropTop + CropHeight - 1);
            var DestBottomY = OutputHeight - 1 - DestTopY;
            var DestRowOffset = DestBottomY * OutputStride;

            for (var DestX = 0; DestX < OutputWidth; DestX++)
            {
                var SampleLeftStart = CropLeft + (DestX * ScaleX);
                var SampleLeftEnd = CropLeft + ((DestX + 1) * ScaleX);
                var MinX = Math.Clamp((int)MathF.Floor(SampleLeftStart), CropLeft, CropLeft + CropWidth - 1);
                var MaxX = Math.Clamp((int)MathF.Ceiling(SampleLeftEnd) - 1, MinX, CropLeft + CropWidth - 1);

                long SumB = 0;
                long SumG = 0;
                long SumR = 0;
                var Count = 0;
                for (var SampleTopY = MinTopY; SampleTopY <= MaxTopY; SampleTopY++)
                {
                    var SrcBottomY = SourceHeight - 1 - SampleTopY;
                    var SrcRowOffset = SrcBottomY * SourceStride;
                    for (var SampleX = MinX; SampleX <= MaxX; SampleX++)
                    {
                        var SrcPixelOffset = SrcRowOffset + (SampleX * 4);
                        SumB += Frame.BgraPixels[SrcPixelOffset];
                        SumG += Frame.BgraPixels[SrcPixelOffset + 1];
                        SumR += Frame.BgraPixels[SrcPixelOffset + 2];
                        Count++;
                    }
                }

                var DestPixelOffset = DestRowOffset + (DestX * 4);
                if (Count > 0)
                {
                    OutputPixels[DestPixelOffset] = (byte)(SumB / Count);
                    OutputPixels[DestPixelOffset + 1] = (byte)(SumG / Count);
                    OutputPixels[DestPixelOffset + 2] = (byte)(SumR / Count);
                }
                OutputPixels[DestPixelOffset + 3] = 255;
            }
        }

        return new ProjectCoverFrame(OutputWidth, OutputHeight, OutputPixels);
    }

    public static string WriteAutoCoverPng(string ProjectRoot, byte[] PngBytes)
    {
        if (PngBytes is null || PngBytes.Length == 0)
        {
            throw new ArgumentException("PNG bytes are required", nameof(PngBytes));
        }

        var DestinationPath = GetAutoCoverPath(ProjectRoot);
        var SavedDirectory = Path.GetDirectoryName(DestinationPath);
        if (!string.IsNullOrWhiteSpace(SavedDirectory))
        {
            Directory.CreateDirectory(SavedDirectory);
        }

        var TemporaryPath = DestinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(TemporaryPath, PngBytes);
            File.Move(TemporaryPath, DestinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(TemporaryPath))
            {
                try
                {
                    File.Delete(TemporaryPath);
                }
                catch
                {
                }
            }
        }
        return DestinationPath;
    }
}

public sealed partial class EditorRuntime
{
    internal bool TrySaveProjectAutoCover()
    {
        if (string.IsNullOrWhiteSpace(_projectRoot) || PlayState != EditorPlayState.Stopped || !HasLiveUi)
        {
            return false;
        }

        try
        {
            var FrameId = ReadCurrentMainFrameId();
            if (FrameId == 0)
            {
                return false;
            }

            var Frame = _nativeApi.ReadUiFrame(FrameId, "main");
            if (Frame is null || Frame.Width == 0 || Frame.Height == 0)
            {
                return false;
            }

            UiRect? Viewport = null;
            UiRect MainViewport;
            if (TryGetMainViewportRect(out MainViewport) && MainViewport.Width >= 64.0f && MainViewport.Height >= 64.0f)
            {
                Viewport = MainViewport;
            }

            var PngBytes = EditorProjectCover.EncodeViewportCoverPng(Frame, Viewport);
            EditorProjectCover.WriteAutoCoverPng(_projectRoot, PngBytes);
            return true;
        }
        catch (Exception Error)
        {
            SharpLog.Warning("Editor", $"Automatic project cover capture skipped: {Error.Message}");
            return false;
        }
    }

    private ulong ReadCurrentMainFrameId()
    {
        var SnapshotJson = DescribeUiJson();
        using var Document = JsonDocument.Parse(SnapshotJson);
        JsonElement FrameIdElement;
        if (!Document.RootElement.TryGetProperty("frameId", out FrameIdElement))
        {
            return 0;
        }
        ulong FrameId;
        if (!FrameIdElement.TryGetUInt64(out FrameId))
        {
            return 0;
        }
        return FrameId;
    }
}
