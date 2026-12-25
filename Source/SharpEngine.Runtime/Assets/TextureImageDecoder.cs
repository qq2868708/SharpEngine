using System.Runtime.InteropServices;

namespace SharpEngine.Assets;

/// <summary>Decoded RGBA8 image buffer with row 0 at the top.</summary>
public sealed class DecodedImageData
{
    public DecodedImageData(int Width, int Height, byte[] RgbaPixels)
    {
        if (Width <= 0 || Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Width), "Image dimensions must be positive");
        }
        ArgumentNullException.ThrowIfNull(RgbaPixels);
        if (RgbaPixels.Length != checked(Width * Height * 4))
        {
            throw new ArgumentException("Pixel buffer length does not match image dimensions", nameof(RgbaPixels));
        }
        this.Width = Width;
        this.Height = Height;
        this.RgbaPixels = RgbaPixels;
    }

    public int Width
    {
        get;
    }

    public int Height
    {
        get;
    }

    public byte[] RgbaPixels
    {
        get;
    }
}

/// <summary>Deterministic RGBA8 texture decoder supporting TGA (pure C#) and PNG/JPEG/BMP (Windows GDI+).</summary>
public static class TextureImageDecoder
{
    public const int MaximumDimension = 8192;
    public const long MaximumPixels = 64L * 1024L * 1024L;
    private const long MaximumFileBytes = 256L * 1024L * 1024L;
    private const int GdiPixelFormat32BppArgb = 0x26200A;

    public static DecodedImageData DecodeFile(string FilePath)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            throw new ArgumentException("Image path is required", nameof(FilePath));
        }
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException("Texture image file was not found", FilePath);
        }
        var Info = new FileInfo(FilePath);
        if (Info.Length <= 0 || Info.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("Texture image file size must be between 1 byte and 256 MiB");
        }

        var Extension = Path.GetExtension(FilePath);
        if (string.Equals(Extension, ".tga", StringComparison.OrdinalIgnoreCase))
        {
            return DecodeTga(File.ReadAllBytes(FilePath));
        }
        if (string.Equals(Extension, ".png", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Extension, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Extension, ".bmp", StringComparison.OrdinalIgnoreCase))
        {
            return DecodeWindowsImage(FilePath);
        }
        throw new InvalidDataException($"Unsupported texture image extension '{Extension}'");
    }

    public static DecodedImageData DecodeTga(byte[] Bytes)
    {
        ArgumentNullException.ThrowIfNull(Bytes);
        if (Bytes.Length < 18)
        {
            throw new InvalidDataException("TGA image header is truncated");
        }

        var IdLength = Bytes[0];
        var ColorMapType = Bytes[1];
        var ImageType = Bytes[2];
        var Width = Bytes[12] | (Bytes[13] << 8);
        var Height = Bytes[14] | (Bytes[15] << 8);
        var BitsPerPixel = Bytes[16];
        var Descriptor = Bytes[17];

        if (ColorMapType != 0 || (ImageType != 2 && ImageType != 10) ||
            (BitsPerPixel != 24 && BitsPerPixel != 32) || (Descriptor & 0xC0) != 0)
        {
            throw new InvalidDataException(
                "TGA texture requires an uncompressed or RLE 24/32-bit image without a color map");
        }
        ValidateDimensions(Width, Height);

        var Offset = 18 + IdLength;
        if (Offset > Bytes.Length)
        {
            throw new InvalidDataException("TGA image ID exceeds file bounds");
        }

        var BytesPerPixel = BitsPerPixel / 8;
        var PixelCount = checked(Width * Height);
        var Pixels = new byte[checked(PixelCount * 4)];
        var FlipHorizontal = (Descriptor & 0x10) != 0;
        var TopOrigin = (Descriptor & 0x20) != 0;
        var IsRle = ImageType == 10;

        var PixelIndex = 0;
        while (PixelIndex < PixelCount)
        {
            var Count = 1;
            var Repeated = false;
            if (IsRle)
            {
                if (Offset >= Bytes.Length)
                {
                    throw new InvalidDataException("TGA RLE packet header is truncated");
                }
                var Packet = Bytes[Offset++];
                Count = (Packet & 0x7F) + 1;
                Repeated = (Packet & 0x80) != 0;
                if (Count > PixelCount - PixelIndex)
                {
                    throw new InvalidDataException("TGA RLE packet exceeds image dimensions");
                }
            }

            byte R = 0;
            byte G = 0;
            byte B = 0;
            byte A = 255;
            if (Repeated)
            {
                ReadTgaSample(Bytes, ref Offset, BytesPerPixel, out R, out G, out B, out A);
            }

            for (var Item = 0; Item < Count; Item++, PixelIndex++)
            {
                if (!Repeated)
                {
                    ReadTgaSample(Bytes, ref Offset, BytesPerPixel, out R, out G, out B, out A);
                }
                var X = PixelIndex % Width;
                var Y = PixelIndex / Width;
                if (FlipHorizontal)
                {
                    X = Width - 1 - X;
                }
                if (!TopOrigin)
                {
                    Y = Height - 1 - Y;
                }
                var Destination = (Y * Width + X) * 4;
                Pixels[Destination] = R;
                Pixels[Destination + 1] = G;
                Pixels[Destination + 2] = B;
                Pixels[Destination + 3] = A;
            }
        }

        return new DecodedImageData(Width, Height, Pixels);
    }

    private static void ReadTgaSample(byte[] Bytes, ref int Offset, int BytesPerPixel,
        out byte R, out byte G, out byte B, out byte A)
    {
        if (Offset + BytesPerPixel > Bytes.Length)
        {
            throw new InvalidDataException("TGA pixel data is truncated");
        }
        B = Bytes[Offset];
        G = Bytes[Offset + 1];
        R = Bytes[Offset + 2];
        A = BytesPerPixel == 4 ? Bytes[Offset + 3] : (byte)255;
        Offset += BytesPerPixel;
    }

    private static DecodedImageData DecodeWindowsImage(string FilePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("PNG/JPEG/BMP decoding currently requires Windows");
        }

        var Startup = new GdiStartupInput
        {
            Version = 1,
        };
        CheckGdiStatus(GdiplusStartup(out var Token, ref Startup, IntPtr.Zero));
        var Bitmap = IntPtr.Zero;
        try
        {
            CheckGdiStatus(GdipCreateBitmapFromFile(FilePath, out Bitmap));
            CheckGdiStatus(GdipGetImageWidth(Bitmap, out var RawWidth));
            CheckGdiStatus(GdipGetImageHeight(Bitmap, out var RawHeight));
            var Width = checked((int)RawWidth);
            var Height = checked((int)RawHeight);
            ValidateDimensions(Width, Height);

            var Rect = new GdiImageRect
            {
                X = 0,
                Y = 0,
                Width = Width,
                Height = Height,
            };
            CheckGdiStatus(GdipBitmapLockBits(Bitmap, ref Rect, 1, GdiPixelFormat32BppArgb, out var Data));
            try
            {
                var RowBytes = checked(Width * 4);
                var RowBuffer = new byte[RowBytes];
                var Rgba = new byte[checked(RowBytes * Height)];
                for (var Row = 0; Row < Height; Row++)
                {
                    Marshal.Copy(IntPtr.Add(Data.Scan0, Row * Data.Stride), RowBuffer, 0, RowBytes);
                    var DestinationRow = Row * RowBytes;
                    for (var X = 0; X < RowBytes; X += 4)
                    {
                        Rgba[DestinationRow + X] = RowBuffer[X + 2];
                        Rgba[DestinationRow + X + 1] = RowBuffer[X + 1];
                        Rgba[DestinationRow + X + 2] = RowBuffer[X];
                        Rgba[DestinationRow + X + 3] = RowBuffer[X + 3];
                    }
                }
                return new DecodedImageData(Width, Height, Rgba);
            }
            finally
            {
                _ = GdipBitmapUnlockBits(Bitmap, ref Data);
            }
        }
        finally
        {
            if (Bitmap != IntPtr.Zero)
            {
                _ = GdipDisposeImage(Bitmap);
            }
            GdiplusShutdown(Token);
        }
    }

    private static void ValidateDimensions(int Width, int Height)
    {
        if (Width <= 0 || Height <= 0 || Width > MaximumDimension || Height > MaximumDimension ||
            (long)Width * Height > MaximumPixels)
        {
            throw new InvalidDataException(
                $"Texture dimensions {Width}x{Height} must be positive and at most {MaximumDimension}x{MaximumDimension}");
        }
    }

    private static void CheckGdiStatus(int Status)
    {
        if (Status != 0)
        {
            throw new InvalidDataException($"Windows image decoding failed (status {Status})");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiStartupInput
    {
        public uint Version;
        public IntPtr DebugCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiImageRect
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiBitmapData
    {
        public uint Width;
        public uint Height;
        public int Stride;
        public int PixelFormat;
        public IntPtr Scan0;
        public UIntPtr Reserved;
    }

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdiplusStartup(out UIntPtr Token, ref GdiStartupInput Input, IntPtr Output);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern void GdiplusShutdown(UIntPtr Token);
    [DllImport("gdiplus.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipCreateBitmapFromFile(string Filename, out IntPtr Bitmap);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageWidth(IntPtr Image, out uint Width);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageHeight(IntPtr Image, out uint Height);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipBitmapLockBits(IntPtr Bitmap, ref GdiImageRect Rect, uint Flags,
        int Format, out GdiBitmapData Data);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipBitmapUnlockBits(IntPtr Bitmap, ref GdiBitmapData Data);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDisposeImage(IntPtr Image);
}
