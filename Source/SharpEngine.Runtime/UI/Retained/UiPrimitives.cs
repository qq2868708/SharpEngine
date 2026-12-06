using System.Globalization;
using System.Numerics;

namespace SharpEngine.UI;

public readonly record struct UiThickness(float Left, float Top, float Right, float Bottom)
{
    public float Horizontal
    {
        get
        {
            return Left + Right;
        }
    }

    public float Vertical
    {
        get
        {
            return Top + Bottom;
        }
    }

    public static UiThickness Zero
    {
        get
        {
            return new UiThickness(0.0f, 0.0f, 0.0f, 0.0f);
        }
    }

    public static UiThickness All(float Value)
    {
        return new UiThickness(Value, Value, Value, Value);
    }

    public static UiThickness Symmetric(float Horizontal, float Vertical)
    {
        return new UiThickness(Horizontal, Vertical, Horizontal, Vertical);
    }
}

public readonly record struct UiCornerRadius(float TopLeft, float TopRight, float BottomRight, float BottomLeft)
{
    public static UiCornerRadius Zero
    {
        get
        {
            return new UiCornerRadius(0.0f, 0.0f, 0.0f, 0.0f);
        }
    }

    public bool IsZero
    {
        get
        {
            return TopLeft <= 0.0f && TopRight <= 0.0f && BottomRight <= 0.0f && BottomLeft <= 0.0f;
        }
    }

    public static UiCornerRadius All(float Value)
    {
        return new UiCornerRadius(Value, Value, Value, Value);
    }
}

public enum UiFontRole : uint
{
    Regular = 0,
    Bold = 1,
    Mono = 2,
}

public enum UiTextOverflow : byte
{
    Clip = 0,
    Wrap = 1,
    Ellipsis = 2,
}

public enum UiVerticalAlignment : byte
{
    Top = 0,
    Center = 1,
    Bottom = 2,
}

public enum UiBrushKind : byte
{
    None = 0,
    Solid = 1,
    LinearGradient = 2,
    Image = 3,
    NineSlice = 4,
}

public readonly record struct UiBrush(
    UiBrushKind Kind,
    UiColor Color,
    UiColor EndColor,
    float GradientAngleDegrees,
    string ImageAsset,
    UiThickness NineSliceMargins)
{
    public static UiBrush None
    {
        get
        {
            return new UiBrush(UiBrushKind.None, UiColor.Transparent, UiColor.Transparent, 0.0f, string.Empty, UiThickness.Zero);
        }
    }

    public static UiBrush Solid(UiColor Color)
    {
        return new UiBrush(UiBrushKind.Solid, Color, Color, 0.0f, string.Empty, UiThickness.Zero);
    }

    public static UiBrush LinearGradient(UiColor StartColor, UiColor EndColor, float AngleDegrees = 90.0f)
    {
        return new UiBrush(UiBrushKind.LinearGradient, StartColor, EndColor, AngleDegrees, string.Empty, UiThickness.Zero);
    }

    public static UiBrush Image(string ImageAsset, UiColor? Tint = null)
    {
        var ColorValue = Tint ?? UiColor.White;
        return new UiBrush(UiBrushKind.Image, ColorValue, ColorValue, 0.0f, ImageAsset ?? string.Empty, UiThickness.Zero);
    }

    public static UiBrush NineSlice(string ImageAsset, UiThickness Margins, UiColor? Tint = null)
    {
        var ColorValue = Tint ?? UiColor.White;
        return new UiBrush(UiBrushKind.NineSlice, ColorValue, ColorValue, 0.0f, ImageAsset ?? string.Empty, Margins);
    }
}

public readonly record struct UiBorderSpec(
    float Thickness,
    UiColor Color,
    bool Dashed = false,
    float DashLength = 6.0f,
    float GapLength = 4.0f)
{
    public static UiBorderSpec None
    {
        get
        {
            return new UiBorderSpec(0.0f, UiColor.Transparent);
        }
    }
}

public readonly record struct UiShadowSpec(
    float OffsetX,
    float OffsetY,
    float BlurRadius,
    UiColor Color)
{
    public static UiShadowSpec None
    {
        get
        {
            return new UiShadowSpec(0.0f, 0.0f, 0.0f, UiColor.Transparent);
        }
    }
}

public static class UiColorUtilities
{
    public static UiColor WithAlpha(this UiColor Color, byte Alpha)
    {
        return new UiColor(Color.R, Color.G, Color.B, Alpha);
    }

    public static UiColor MultiplyAlpha(this UiColor Color, float Factor)
    {
        var Clamped = Math.Clamp(Factor, 0.0f, 1.0f);
        var Alpha = (byte)Math.Clamp((int)MathF.Round(Color.A * Clamped), 0, 255);
        return new UiColor(Color.R, Color.G, Color.B, Alpha);
    }

    public static UiColor Lerp(UiColor A, UiColor B, float T)
    {
        var Clamped = Math.Clamp(T, 0.0f, 1.0f);
        return new UiColor(
            (byte)MathF.Round(A.R + (B.R - A.R) * Clamped),
            (byte)MathF.Round(A.G + (B.G - A.G) * Clamped),
            (byte)MathF.Round(A.B + (B.B - A.B) * Clamped),
            (byte)MathF.Round(A.A + (B.A - A.A) * Clamped));
    }

    public static void ToPremultipliedBytes(UiColor Color, out byte R, out byte G, out byte B, out byte A)
    {
        A = Color.A;
        if (A == 255)
        {
            R = Color.R;
            G = Color.G;
            B = Color.B;
            return;
        }
        if (A == 0)
        {
            R = 0;
            G = 0;
            B = 0;
            return;
        }
        R = (byte)((Color.R * A) / 255);
        G = (byte)((Color.G * A) / 255);
        B = (byte)((Color.B * A) / 255);
    }

    public static string ToHex(UiColor Color)
    {
        return Color.A == 255
            ? $"#{Color.R:x2}{Color.G:x2}{Color.B:x2}"
            : $"#{Color.R:x2}{Color.G:x2}{Color.B:x2}{Color.A:x2}";
    }

    public static Vector4 ToNormalizedVector4(UiColor Color)
    {
        return new Vector4(Color.R / 255.0f, Color.G / 255.0f, Color.B / 255.0f, Color.A / 255.0f);
    }

    public static UiColor FromNormalized(float R, float G, float B, float A = 1.0f)
    {
        return new UiColor(
            (byte)Math.Clamp((int)MathF.Round(R * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(G * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(B * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(A * 255.0f), 0, 255));
    }

    public static void ToHsv(UiColor Color, out float Hue, out float Saturation, out float Value)
    {
        var R = Color.R / 255.0f;
        var G = Color.G / 255.0f;
        var B = Color.B / 255.0f;
        var Max = MathF.Max(R, MathF.Max(G, B));
        var Min = MathF.Min(R, MathF.Min(G, B));
        var Delta = Max - Min;
        Value = Max;
        Saturation = Max <= 0.0001f ? 0.0f : Delta / Max;
        if (Delta <= 0.0001f)
        {
            Hue = 0.0f;
            return;
        }
        if (Max == R)
        {
            Hue = ((G - B) / Delta) % 6.0f;
        }
        else if (Max == G)
        {
            Hue = (B - R) / Delta + 2.0f;
        }
        else
        {
            Hue = (R - G) / Delta + 4.0f;
        }
        Hue *= 60.0f;
        if (Hue < 0.0f)
        {
            Hue += 360.0f;
        }
    }

    public static UiColor FromHsv(float Hue, float Saturation, float Value, byte Alpha = 255)
    {
        var H = ((Hue % 360.0f) + 360.0f) % 360.0f;
        var S = Math.Clamp(Saturation, 0.0f, 1.0f);
        var V = Math.Clamp(Value, 0.0f, 1.0f);
        var C = V * S;
        var X = C * (1.0f - MathF.Abs((H / 60.0f) % 2.0f - 1.0f));
        var M = V - C;
        float R = 0.0f;
        float G = 0.0f;
        float B = 0.0f;
        if (H < 60.0f)
        {
            R = C;
            G = X;
        }
        else if (H < 120.0f)
        {
            R = X;
            G = C;
        }
        else if (H < 180.0f)
        {
            G = C;
            B = X;
        }
        else if (H < 240.0f)
        {
            G = X;
            B = C;
        }
        else if (H < 300.0f)
        {
            R = X;
            B = C;
        }
        else
        {
            R = C;
            B = X;
        }
        return FromNormalized(R + M, G + M, B + M, Alpha / 255.0f);
    }

    public static string FormatFloat(float Value)
    {
        return float.IsFinite(Value)
            ? MathF.Round(Value, 3).ToString("0.###", CultureInfo.InvariantCulture)
            : "0";
    }
}

public static class UiRectExtensions
{
    public static bool Contains(this UiRect Rect, float X, float Y)
    {
        return X >= Rect.X && Y >= Rect.Y && X <= Rect.Right && Y <= Rect.Bottom;
    }

    public static UiRect Deflate(this UiRect Rect, UiThickness Padding)
    {
        return new UiRect(
            Rect.X + Padding.Left,
            Rect.Y + Padding.Top,
            MathF.Max(0.0f, Rect.Width - Padding.Horizontal),
            MathF.Max(0.0f, Rect.Height - Padding.Vertical));
    }

    public static UiRect Inflate(this UiRect Rect, float Amount)
    {
        return new UiRect(
            Rect.X - Amount,
            Rect.Y - Amount,
            MathF.Max(0.0f, Rect.Width + Amount * 2.0f),
            MathF.Max(0.0f, Rect.Height + Amount * 2.0f));
    }

    public static UiRect Intersect(this UiRect A, UiRect B)
    {
        var Left = MathF.Max(A.X, B.X);
        var Top = MathF.Max(A.Y, B.Y);
        var Right = MathF.Min(A.Right, B.Right);
        var Bottom = MathF.Min(A.Bottom, B.Bottom);
        return new UiRect(Left, Top, MathF.Max(0.0f, Right - Left), MathF.Max(0.0f, Bottom - Top));
    }
}
