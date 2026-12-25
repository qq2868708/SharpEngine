using System.Globalization;
using System.Numerics;
using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiWidget("showcase.sparkline", "Sparkline Telemetry", "Telemetry")]
public sealed class SparklineChartWidget : UiWidget
{
    private const int Capacity = 48;
    private readonly float[] Samples = new float[Capacity];
    private int SampleHead;
    private int SampleCountValue;
    private string TitleStorage = "TELEMETRY STREAM";
    private UiColor AccentColorStorage = new(34, 211, 238, 255);
    private bool ShowGridStorage = true;

    public SparklineChartWidget() : base("CustomWidget", "img")
    {
        for (var Index = 0; Index < 28; Index++)
        {
            var Wave = 0.48f + 0.24f * MathF.Sin(Index * 0.36f) + 0.12f * MathF.Cos(Index * 0.82f);
            PushSampleInternal(Math.Clamp(Wave, 0.08f, 0.95f));
        }
    }

    [UiProperty(Name = "title")]
    public string Title
    {
        get
        {
            return TitleStorage;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(TitleStorage, Next, StringComparison.Ordinal))
            {
                TitleStorage = Next;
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

    [UiProperty(Name = "showGrid")]
    public bool ShowGrid
    {
        get
        {
            return ShowGridStorage;
        }
        set
        {
            if (ShowGridStorage != value)
            {
                ShowGridStorage = value;
                InvalidatePaint();
            }
        }
    }

    public int SampleCount
    {
        get
        {
            return SampleCountValue;
        }
    }

    public float LatestValue
    {
        get
        {
            if (SampleCountValue == 0)
            {
                return 0.0f;
            }
            var LastIndex = (SampleHead - 1 + Capacity) % Capacity;
            return Samples[LastIndex];
        }
    }

    public int PaintCount
    {
        get;
        private set;
    }

    public void PushSample(float NormalizedSample)
    {
        PushSampleInternal(Math.Clamp(NormalizedSample, 0.02f, 1.0f));
        InvalidatePaint();
    }

    private void PushSampleInternal(float Value)
    {
        Samples[SampleHead] = Value;
        SampleHead = (SampleHead + 1) % Capacity;
        if (SampleCountValue < Capacity)
        {
            SampleCountValue++;
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Width = float.IsFinite(Available.Width) && Available.Width > 0.0f ? Available.Width : 280.0f;
        return new UiSize(Width, 88.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        PaintCount++;
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var PanelBg = Theme.ResolveColor("bg.input", new UiColor(15, 23, 36, 255));
        var BorderColor = Theme.ResolveColor("border.subtle", new UiColor(45, 62, 84, 255));
        var TextMuted = Theme.ResolveColor("text.muted", new UiColor(138, 156, 178, 255));
        var TextPrimary = Theme.ResolveColor("text.primary", new UiColor(236, 244, 252, 255));

        var Bounds = ArrangedBounds;
        var Radius = UiCornerRadius.All(10.0f);
        DrawList.AddRoundedRectFilled(Bounds, PanelBg, Radius);
        DrawList.AddRoundedRectBorder(Bounds, new UiBorderSpec(1.0f, BorderColor), Radius);

        var HeaderRect = new UiRect(Bounds.X + 10.0f, Bounds.Y + 6.0f, MathF.Max(1.0f, Bounds.Width - 20.0f), 16.0f);
        DrawList.AddText(
            HeaderRect,
            TitleStorage,
            UiFontRole.Bold,
            10.5f,
            TextMuted,
            UiTextAlignment.Left,
            UiVerticalAlignment.Center,
            UiTextOverflow.Ellipsis);

        var ReadoutText = (LatestValue * 100.0f).ToString("0.0", CultureInfo.InvariantCulture) + " Hz";
        DrawList.AddText(
            HeaderRect,
            ReadoutText,
            UiFontRole.Mono,
            11.0f,
            AccentColorStorage,
            UiTextAlignment.Right,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);

        var PlotRect = new UiRect(
            Bounds.X + 10.0f,
            Bounds.Y + 26.0f,
            MathF.Max(4.0f, Bounds.Width - 20.0f),
            MathF.Max(8.0f, Bounds.Height - 34.0f));

        if (ShowGridStorage)
        {
            var GridColor = BorderColor.MultiplyAlpha(0.45f);
            for (var Row = 0; Row <= 3; Row++)
            {
                var Y = PlotRect.Y + PlotRect.Height * (Row / 3.0f);
                DrawList.AddLine(new Vector2(PlotRect.X, Y), new Vector2(PlotRect.Right, Y), GridColor, 1.0f);
            }
            for (var Col = 1; Col < 4; Col++)
            {
                var X = PlotRect.X + PlotRect.Width * (Col / 4.0f);
                DrawList.AddLine(new Vector2(X, PlotRect.Y), new Vector2(X, PlotRect.Bottom), GridColor, 1.0f);
            }
        }

        var Count = SampleCountValue;
        if (Count < 2)
        {
            return;
        }

        Span<Vector2> LinePoints = stackalloc Vector2[Count];
        var StepX = PlotRect.Width / Math.Max(1, Count - 1);
        var BarWidth = MathF.Max(2.0f, StepX * 0.52f);
        var StartSlot = (SampleHead - Count + Capacity) % Capacity;

        for (var Index = 0; Index < Count; Index++)
        {
            var Value = Samples[(StartSlot + Index) % Capacity];
            var X = PlotRect.X + Index * StepX;
            var Y = PlotRect.Bottom - Value * PlotRect.Height;
            LinePoints[Index] = new Vector2(X, Y);

            var BarHeight = MathF.Max(2.0f, PlotRect.Bottom - Y);
            var BarRect = new UiRect(X - BarWidth * 0.5f, Y, BarWidth, BarHeight);
            var BarAlpha = 0.12f + Value * 0.24f;
            DrawList.AddRoundedRectFilled(BarRect, AccentColorStorage.MultiplyAlpha(BarAlpha), UiCornerRadius.All(1.5f));
        }

        DrawList.AddPolyline(LinePoints, AccentColorStorage.MultiplyAlpha(0.28f), 4.5f);
        DrawList.AddPolyline(LinePoints, AccentColorStorage, 2.0f);

        var LastPoint = LinePoints[Count - 1];
        DrawList.AddRoundedRectFilled(
            new UiRect(LastPoint.X - 3.5f, LastPoint.Y - 3.5f, 7.0f, 7.0f),
            TextPrimary,
            UiCornerRadius.All(3.5f));
    }
}
