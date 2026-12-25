using System.Globalization;
using System.Numerics;
using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiWidget("showcase.radial-gauge", "Radial Gauge", "Telemetry")]
public sealed class RadialGaugeWidget : UiWidget
{
    private double ValueStorage = 72.0;
    private double MaxValueStorage = 100.0;
    private string LabelStorage = "REACTOR";
    private string UnitStorage = "%";
    private UiColor AccentColorStorage = new(34, 211, 238, 255);
    private float RingThicknessStorage = 9.0f;

    public RadialGaugeWidget() : base("CustomWidget", "meter")
    {
        Interactive = true;
    }

    [UiProperty(Name = "value")]
    public double Value
    {
        get
        {
            return ValueStorage;
        }
        set
        {
            if (double.IsFinite(value) && Math.Abs(ValueStorage - value) > 0.0001)
            {
                ValueStorage = value;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "maxValue")]
    public double MaxValue
    {
        get
        {
            return MaxValueStorage;
        }
        set
        {
            var Clamped = double.IsFinite(value) ? Math.Max(1.0, value) : 100.0;
            if (Math.Abs(MaxValueStorage - Clamped) > 0.0001)
            {
                MaxValueStorage = Clamped;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "label")]
    public string Label
    {
        get
        {
            return LabelStorage;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(LabelStorage, Next, StringComparison.Ordinal))
            {
                LabelStorage = Next;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "unit")]
    public string Unit
    {
        get
        {
            return UnitStorage;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(UnitStorage, Next, StringComparison.Ordinal))
            {
                UnitStorage = Next;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "accentColor")]
    public UiColor AccentColor
    {
        get
        {
            return AccentColorStorage;
        }
        set
        {
            if (AccentColorStorage != value)
            {
                AccentColorStorage = value;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "ringThickness")]
    public float RingThickness
    {
        get
        {
            return RingThicknessStorage;
        }
        set
        {
            var Clamped = Math.Clamp(value, 3.0f, 24.0f);
            if (MathF.Abs(RingThicknessStorage - Clamped) > 0.01f)
            {
                RingThicknessStorage = Clamped;
                InvalidatePaint();
            }
        }
    }

    public int PaintCount
    {
        get;
        private set;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(136.0f, 122.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        PaintCount++;
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var PanelBg = Theme.ResolveColor("bg.input", new UiColor(15, 23, 36, 255));
        var BorderColor = IsHovered
            ? AccentColorStorage.MultiplyAlpha(0.9f)
            : Theme.ResolveColor("border.subtle", new UiColor(45, 62, 84, 255));
        var PrimaryText = Theme.ResolveColor("text.primary", new UiColor(236, 244, 252, 255));
        var MutedText = Theme.ResolveColor("text.muted", new UiColor(138, 156, 178, 255));
        var TrackColor = Theme.ResolveColor("border.subtle", new UiColor(48, 64, 84, 255)).MultiplyAlpha(0.55f);

        var Bounds = ArrangedBounds;
        var CardRadius = UiCornerRadius.All(10.0f);
        DrawList.AddRoundedRectFilled(Bounds, PanelBg, CardRadius);
        DrawList.AddRoundedRectBorder(Bounds, new UiBorderSpec(1.0f, BorderColor), CardRadius);

        var Ratio = (float)Math.Clamp(ValueStorage / Math.Max(1.0, MaxValueStorage), 0.0, 1.0);
        var CenterX = Bounds.X + Bounds.Width * 0.5f;
        var CenterY = Bounds.Y + Bounds.Height * 0.49f;
        var MaxDiameter = MathF.Min(Bounds.Width - 20.0f, Bounds.Height - 24.0f);
        var OuterRadius = MathF.Max(20.0f, MaxDiameter * 0.46f);
        var Thickness = MathF.Min(RingThicknessStorage, OuterRadius * 0.35f);
        var MidRadius = OuterRadius - Thickness * 0.5f;

        const float StartDegrees = 135.0f;
        const float SweepDegrees = 270.0f;
        const int SegmentCount = 24;
        var Center = new Vector2(CenterX, CenterY);

        DrawList.AddArcStroke(
            Center,
            MidRadius,
            StartDegrees,
            SweepDegrees,
            Thickness,
            TrackColor,
            Segments: 36,
            RoundCaps: true);

        for (var Seg = 0; Seg < SegmentCount; Seg++)
        {
            var SegT = (Seg + 0.5f) / SegmentCount;
            var SegAngle = (StartDegrees + SweepDegrees * SegT) * MathF.PI / 180.0f;
            var CosA = MathF.Cos(SegAngle);
            var SinA = MathF.Sin(SegAngle);
            var TickInner = OuterRadius - Thickness - 3.0f;
            var TickOuter = OuterRadius - Thickness - 0.5f;
            var IsActiveTick = SegT <= Ratio;
            var TickColor = IsActiveTick
                ? AccentColorStorage.MultiplyAlpha(0.85f)
                : TrackColor.MultiplyAlpha(0.65f);
            DrawList.AddLine(
                new Vector2(CenterX + CosA * TickInner, CenterY + SinA * TickInner),
                new Vector2(CenterX + CosA * TickOuter, CenterY + SinA * TickOuter),
                TickColor,
                1.5f);
        }

        if (Ratio > 0.005f)
        {
            var ActiveSweep = SweepDegrees * Ratio;
            DrawList.AddArcStroke(
                Center,
                MidRadius,
                StartDegrees,
                ActiveSweep,
                Thickness + 6.0f,
                AccentColorStorage.MultiplyAlpha(0.24f),
                RoundCaps: true);
            DrawList.AddArcStroke(
                Center,
                MidRadius,
                StartDegrees,
                ActiveSweep,
                Thickness * 0.86f,
                AccentColorStorage,
                RoundCaps: true);

            var TipAngleRad = (StartDegrees + ActiveSweep) * MathF.PI / 180.0f;
            var TipCenter = new Vector2(
                CenterX + MathF.Cos(TipAngleRad) * MidRadius,
                CenterY + MathF.Sin(TipAngleRad) * MidRadius);
            var DotRadius = Thickness * 0.55f;
            DrawList.AddCircleFilled(TipCenter, DotRadius, UiColor.White);
        }

        var FormattedValue = MaxValueStorage >= 500.0
            ? Math.Round(ValueStorage).ToString("0", CultureInfo.InvariantCulture)
            : Math.Round(ValueStorage, 1).ToString("0.#", CultureInfo.InvariantCulture) + UnitStorage;
        var ReadoutRect = new UiRect(Bounds.X + 8.0f, CenterY - 14.0f, Bounds.Width - 16.0f, 24.0f);
        DrawList.AddText(
            ReadoutRect,
            FormattedValue,
            UiFontRole.Bold,
            18.0f,
            PrimaryText,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);

        var LabelRect = new UiRect(Bounds.X + 6.0f, Bounds.Bottom - 22.0f, Bounds.Width - 12.0f, 16.0f);
        DrawList.AddText(
            LabelRect,
            LabelStorage,
            UiFontRole.Bold,
            10.5f,
            MutedText,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Ellipsis);
    }
}
