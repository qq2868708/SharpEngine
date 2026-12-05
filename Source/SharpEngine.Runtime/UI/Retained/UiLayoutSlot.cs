namespace SharpEngine.UI;

public enum UiSizeMode : byte
{
    Auto = 0,
    Fixed = 1,
    Fill = 2,
    Percent = 3,
}

public enum UiAlignment : byte
{
    Start = 0,
    Center = 1,
    End = 2,
    Stretch = 3,
}

public readonly record struct UiAxisSize(
    UiSizeMode Mode,
    float Value,
    float Min = 0.0f,
    float Max = float.PositiveInfinity)
{
    public static UiAxisSize Auto
    {
        get
        {
            return new UiAxisSize(UiSizeMode.Auto, 0.0f);
        }
    }

    public static UiAxisSize Fixed(float Pixels, float Min = 0.0f, float Max = float.PositiveInfinity)
    {
        return new UiAxisSize(UiSizeMode.Fixed, Pixels, Min, Max);
    }

    public static UiAxisSize Fill(float Weight = 1.0f, float Min = 0.0f, float Max = float.PositiveInfinity)
    {
        return new UiAxisSize(UiSizeMode.Fill, MathF.Max(0.01f, Weight), Min, Max);
    }

    public static UiAxisSize Percent(float FractionOfParent, float Min = 0.0f, float Max = float.PositiveInfinity)
    {
        return new UiAxisSize(UiSizeMode.Percent, FractionOfParent, Min, Max);
    }

    internal float ClampResult(float Candidate)
    {
        var Lower = MathF.Max(0.0f, Min);
        var Upper = float.IsInfinity(Max) || float.IsNaN(Max) ? float.PositiveInfinity : MathF.Max(Lower, Max);
        return Math.Clamp(Candidate, Lower, Upper);
    }
}

public sealed record UiLayoutSlot
{
    public UiAxisSize Width
    {
        get;
        init;
    } = UiAxisSize.Auto;
    public UiAxisSize Height
    {
        get;
        init;
    } = UiAxisSize.Auto;
    public UiAlignment HorizontalAlignment
    {
        get;
        init;
    } = UiAlignment.Stretch;
    public UiAlignment VerticalAlignment
    {
        get;
        init;
    } = UiAlignment.Stretch;
    public UiThickness Margin
    {
        get;
        init;
    } = UiThickness.Zero;
    public float AnchorX
    {
        get;
        init;
    }
    public float AnchorY
    {
        get;
        init;
    }
    public float OffsetX
    {
        get;
        init;
    }
    public float OffsetY
    {
        get;
        init;
    }
    public bool ClipContent
    {
        get;
        init;
    }
    public int ZOrder
    {
        get;
        init;
    }

    public static UiLayoutSlot Default
    {
        get;
    } = new();
}
