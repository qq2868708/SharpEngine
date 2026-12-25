namespace SharpEngine.UI;

public sealed class CanvasWidget : UiWidget
{
    public CanvasWidget() : base("Canvas", "group")
    {
    }

    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        var ContentAvailable = new UiSize(
            MathF.Max(0.0f, Available.Width - Padding.Horizontal),
            MathF.Max(0.0f, Available.Height - Padding.Vertical));
        var MaxRight = 0.0f;
        var MaxBottom = 0.0f;
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            var ChildSize = Child.Measure(ContentAvailable);
            if (!Child.Visible)
            {
                continue;
            }
            var Right = Child.Slot.OffsetX + ChildSize.Width;
            var Bottom = Child.Slot.OffsetY + ChildSize.Height;
            if (Right > MaxRight)
            {
                MaxRight = Right;
            }
            if (Bottom > MaxBottom)
            {
                MaxBottom = Bottom;
            }
        }
        return new UiSize(MaxRight + Padding.Horizontal, MaxBottom + Padding.Vertical);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Content = Bounds.Deflate(Padding);
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Arrange(new UiRect(Content.X, Content.Y, 0.0f, 0.0f), ChildClip);
                continue;
            }
            var W = Child.Slot.Width.Mode == UiSizeMode.Percent
                ? Child.Slot.Width.ClampResult(Content.Width * MathF.Max(0.0f, Child.Slot.Width.Value)) + Child.Slot.Margin.Horizontal
                : Child.Slot.Width.Mode == UiSizeMode.Fill
                    ? Content.Width
                    : Child.DesiredSize.Width;
            var H = Child.Slot.Height.Mode == UiSizeMode.Percent
                ? Child.Slot.Height.ClampResult(Content.Height * MathF.Max(0.0f, Child.Slot.Height.Value)) + Child.Slot.Margin.Vertical
                : Child.Slot.Height.Mode == UiSizeMode.Fill
                    ? Content.Height
                    : Child.DesiredSize.Height;

            var AnchorOriginX = Content.X + Child.Slot.AnchorX * Content.Width;
            var AnchorOriginY = Content.Y + Child.Slot.AnchorY * Content.Height;
            var Left = AnchorOriginX + Child.Slot.OffsetX - Child.Slot.AnchorX * W;
            var Top = AnchorOriginY + Child.Slot.OffsetY - Child.Slot.AnchorY * H;
            Child.ArrangeSlot(new UiRect(Left, Top, W, H), ChildClip, true, true);
        }
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

internal static class UiStackLayoutHelper
{
    internal static UiSize MeasureStack(
        IReadOnlyList<UiWidget> Children,
        UiThickness Padding,
        float Gap,
        bool Horizontal,
        UiSize Available)
    {
        var ContentW = MathF.Max(0.0f, Available.Width - Padding.Horizontal);
        var ContentH = MathF.Max(0.0f, Available.Height - Padding.Vertical);
        var VisibleCount = 0;
        var TotalMain = 0.0f;
        var MaxCross = 0.0f;
        var TotalFillWeight = 0.0f;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Measure(new UiSize(0.0f, 0.0f));
                continue;
            }
            VisibleCount++;
            var MainAxis = Horizontal ? Child.Slot.Width : Child.Slot.Height;
            if (MainAxis.Mode == UiSizeMode.Fill)
            {
                TotalFillWeight += MathF.Max(0.01f, MainAxis.Value);
                continue;
            }
            var ChildAvail = new UiSize(ContentW, ContentH);
            var Measured = Child.Measure(ChildAvail);
            TotalMain += Horizontal ? Measured.Width : Measured.Height;
            var Cross = Horizontal ? Measured.Height : Measured.Width;
            if (Cross > MaxCross)
            {
                MaxCross = Cross;
            }
        }

        var TotalGap = VisibleCount > 1 ? Gap * (VisibleCount - 1) : 0.0f;
        var MainAvail = Horizontal ? ContentW : ContentH;
        var RemainingMain = MathF.Max(0.0f, MainAvail - TotalMain - TotalGap);

        if (TotalFillWeight > 0.0f)
        {
            for (var I = 0; I < Children.Count; I++)
            {
                var Child = Children[I];
                if (!Child.Visible)
                {
                    continue;
                }
                var MainAxis = Horizontal ? Child.Slot.Width : Child.Slot.Height;
                if (MainAxis.Mode != UiSizeMode.Fill)
                {
                    continue;
                }
                var Share = RemainingMain * (MathF.Max(0.01f, MainAxis.Value) / TotalFillWeight);
                var Budget = Horizontal ? new UiSize(Share, ContentH) : new UiSize(ContentW, Share);
                var Measured = Child.Measure(Budget);
                TotalMain += Share;
                var Cross = Horizontal ? Measured.Height : Measured.Width;
                if (Cross > MaxCross)
                {
                    MaxCross = Cross;
                }
            }
        }

        TotalMain += TotalGap;
        return Horizontal
            ? new UiSize(TotalMain + Padding.Horizontal, MaxCross + Padding.Vertical)
            : new UiSize(MaxCross + Padding.Horizontal, TotalMain + Padding.Vertical);
    }

    internal static void ArrangeStack(
        IReadOnlyList<UiWidget> Children,
        UiRect Bounds,
        UiRect ChildClip,
        UiThickness Padding,
        float Gap,
        bool Horizontal)
    {
        var Content = Bounds.Deflate(Padding);
        var VisibleCount = 0;
        var NonFillMain = 0.0f;
        var TotalFillWeight = 0.0f;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                continue;
            }
            VisibleCount++;
            var MainAxis = Horizontal ? Child.Slot.Width : Child.Slot.Height;
            if (MainAxis.Mode == UiSizeMode.Fill)
            {
                TotalFillWeight += MathF.Max(0.01f, MainAxis.Value);
            }
            else if (MainAxis.Mode == UiSizeMode.Percent)
            {
                var Extent = Horizontal ? Content.Width : Content.Height;
                var MarginSum = Horizontal ? Child.Slot.Margin.Horizontal : Child.Slot.Margin.Vertical;
                NonFillMain += MainAxis.ClampResult(Extent * MathF.Max(0.0f, MainAxis.Value)) + MarginSum;
            }
            else
            {
                NonFillMain += Horizontal ? Child.DesiredSize.Width : Child.DesiredSize.Height;
            }
        }

        var TotalGap = VisibleCount > 1 ? Gap * (VisibleCount - 1) : 0.0f;
        var MainExtent = Horizontal ? Content.Width : Content.Height;
        var RemainingMain = MathF.Max(0.0f, MainExtent - NonFillMain - TotalGap);

        var Cursor = Horizontal ? Content.X : Content.Y;
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Arrange(new UiRect(Content.X, Content.Y, 0.0f, 0.0f), ChildClip);
                continue;
            }
            var MainAxis = Horizontal ? Child.Slot.Width : Child.Slot.Height;
            float AllocatedMain;
            if (MainAxis.Mode == UiSizeMode.Fill)
            {
                var Weight = MathF.Max(0.01f, MainAxis.Value);
                AllocatedMain = RemainingMain * (Weight / MathF.Max(0.01f, TotalFillWeight));
            }
            else if (MainAxis.Mode == UiSizeMode.Percent)
            {
                var MarginSum = Horizontal ? Child.Slot.Margin.Horizontal : Child.Slot.Margin.Vertical;
                AllocatedMain = MainAxis.ClampResult(MainExtent * MathF.Max(0.0f, MainAxis.Value)) + MarginSum;
            }
            else
            {
                AllocatedMain = Horizontal ? Child.DesiredSize.Width : Child.DesiredSize.Height;
            }

            var SlotRect = Horizontal
                ? new UiRect(Cursor, Content.Y, AllocatedMain, Content.Height)
                : new UiRect(Content.X, Cursor, Content.Width, AllocatedMain);
            Child.ArrangeSlot(SlotRect, ChildClip, Horizontal, !Horizontal);
            Cursor += AllocatedMain + Gap;
        }
    }
}

public sealed class HorizontalStackWidget : UiWidget
{
    public HorizontalStackWidget() : base("HorizontalStack", "group")
    {
    }

    public float Gap
    {
        get;
        set;
    }
    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        return UiStackLayoutHelper.MeasureStack(Children, Padding, Gap, Horizontal: true, Available);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        UiStackLayoutHelper.ArrangeStack(Children, Bounds, ChildClip, Padding, Gap, Horizontal: true);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class VerticalStackWidget : UiWidget
{
    public VerticalStackWidget() : base("VerticalStack", "group")
    {
    }

    public float Gap
    {
        get;
        set;
    }
    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        return UiStackLayoutHelper.MeasureStack(Children, Padding, Gap, Horizontal: false, Available);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        UiStackLayoutHelper.ArrangeStack(Children, Bounds, ChildClip, Padding, Gap, Horizontal: false);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class OverlayWidget : UiWidget
{
    public OverlayWidget() : base("Overlay", "group")
    {
    }

    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        var InnerAvail = new UiSize(
            MathF.Max(0.0f, Available.Width - Padding.Horizontal),
            MathF.Max(0.0f, Available.Height - Padding.Vertical));
        var Inner = base.MeasureCore(InnerAvail);
        return new UiSize(Inner.Width + Padding.Horizontal, Inner.Height + Padding.Vertical);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        base.ArrangeCore(Bounds.Deflate(Padding), ChildClip);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class ScrollViewWidget : UiWidget
{
    private const float DefaultScrollbarWidth = 8.0f;
    private float ScrollXValue;
    private float ScrollYValue;
    private float ExtentWidth;
    private float ExtentHeight;
    private bool DraggingVerticalThumb;
    private float DragStartY;
    private float DragStartScrollY;

    public ScrollViewWidget() : base("ScrollView", "group")
    {
        Interactive = true;
        Slot = Slot with
        {
            ClipContent = true,
        };
    }

    public bool AllowVertical
    {
        get;
        set;
    } = true;
    public bool AllowHorizontal
    {
        get;
        set;
    }
    public float WheelStep
    {
        get;
        set;
    } = 36.0f;

    public float ScrollX
    {
        get
        {
            return ScrollXValue;
        }
        set
        {
            var Clamped = ClampScrollX(value);
            if (MathF.Abs(Clamped - ScrollXValue) > 0.01f)
            {
                ScrollXValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public float ScrollY
    {
        get
        {
            return ScrollYValue;
        }
        set
        {
            var Clamped = ClampScrollY(value);
            if (MathF.Abs(Clamped - ScrollYValue) > 0.01f)
            {
                ScrollYValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public void RevealRect(UiRect ChildRect)
    {
        var ViewTop = ArrangedBounds.Y;
        var ViewBottom = ArrangedBounds.Bottom;
        if (ChildRect.Y < ViewTop)
        {
            ScrollY = ScrollYValue + (ChildRect.Y - ViewTop);
        }
        else if (ChildRect.Bottom > ViewBottom)
        {
            ScrollY = ScrollYValue + (ChildRect.Bottom - ViewBottom);
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var ChildAvailW = AllowHorizontal ? 100000.0f : MathF.Max(0.0f, Available.Width);
        var ChildAvailH = AllowVertical ? 100000.0f : MathF.Max(0.0f, Available.Height);
        var MaxW = 0.0f;
        var MaxH = 0.0f;
        for (var I = 0; I < Children.Count; I++)
        {
            var Measured = Children[I].Measure(new UiSize(ChildAvailW, ChildAvailH));
            if (Measured.Width > MaxW)
            {
                MaxW = Measured.Width;
            }
            if (Measured.Height > MaxH)
            {
                MaxH = Measured.Height;
            }
        }
        ExtentWidth = MaxW;
        ExtentHeight = MaxH;
        return new UiSize(
            MathF.Min(Available.Width, MaxW),
            MathF.Min(Available.Height, MaxH));
    }

    private float ResolveScrollbarWidth()
    {
        var TrackPart = ResolvePartStyle("scrollbarTrack");
        var ThumbPart = ResolvePartStyle("scrollbarThumb");
        var Size = TrackPart?.Size ?? ThumbPart?.Size ?? DefaultScrollbarWidth;
        return Math.Clamp(Size, 4.0f, 24.0f);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        ScrollXValue = ClampScrollX(ScrollXValue);
        ScrollYValue = ClampScrollY(ScrollYValue);

        var HasVScroll = AllowVertical && ExtentHeight > Bounds.Height + 0.5f;
        var BarWidth = ResolveScrollbarWidth();
        var ContentW = HasVScroll ? MathF.Max(0.0f, Bounds.Width - BarWidth - 2.0f) : Bounds.Width;
        var VirtualW = AllowHorizontal ? MathF.Max(ContentW, ExtentWidth) : ContentW;
        var VirtualH = AllowVertical ? MathF.Max(Bounds.Height, ExtentHeight) : Bounds.Height;

        var Shifted = new UiRect(
            Bounds.X - ScrollXValue,
            Bounds.Y - ScrollYValue,
            VirtualW,
            VirtualH);
        var InnerClip = Bounds.Intersect(ChildClip);
        for (var I = 0; I < Children.Count; I++)
        {
            Children[I].Arrange(Shifted, InnerClip);
        }
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }

    protected override void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
    {
        base.PaintChildren(DrawList, CurrentClip);
        if (AllowVertical && ExtentHeight > ArrangedBounds.Height + 0.5f && ArrangedBounds.Height > 16.0f)
        {
            var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
            var Fallback = UiThemeTokens.DefaultDark.Colors;
            var Appearance = ResolveAppearance();
            var TrackPart = ResolvePartStyle("scrollbarTrack");
            var ThumbPart = ResolvePartStyle("scrollbarThumb");
            var BarWidth = ResolveScrollbarWidth();
            var TrackRect = new UiRect(
                ArrangedBounds.Right - BarWidth - 1.0f,
                ArrangedBounds.Y + 2.0f,
                BarWidth,
                ArrangedBounds.Height - 4.0f);
            var DefaultTrackColor = Theme.ResolveColor("bg.input", Fallback["bg.input"]).MultiplyAlpha(0.75f);
            PaintPartBox(
                DrawList,
                TrackRect,
                TrackPart,
                UiBrush.Solid(DefaultTrackColor),
                UiColor.Transparent,
                0.0f,
                BarWidth * 0.5f,
                Appearance.Opacity,
                Host?.TextureResolver);

            var ThumbRect = ComputeVerticalThumbRect(TrackRect);
            var DefaultThumbColor = DraggingVerticalThumb
                ? Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.92f)
                : Theme.ResolveColor("border.subtle", Fallback["border.subtle"]).MultiplyAlpha(0.88f);
            if (ThumbPart is not null && DraggingVerticalThumb && ThumbPart.Background.HasValue)
            {
                var AccentColor = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]);
                var ActiveThumb = ThumbPart with
                {
                    Background = ThumbPart.Background.Value with
                    {
                        Color = UiColorUtilities.Lerp(ThumbPart.Background.Value.Color, AccentColor, 0.35f),
                        EndColor = UiColorUtilities.Lerp(ThumbPart.Background.Value.EndColor, AccentColor, 0.35f),
                    },
                };
                PaintPartBox(
                    DrawList,
                    ThumbRect,
                    ActiveThumb,
                    UiBrush.Solid(DefaultThumbColor),
                    UiColor.Transparent,
                    0.0f,
                    BarWidth * 0.5f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
            else
            {
                PaintPartBox(
                    DrawList,
                    ThumbRect,
                    ThumbPart,
                    UiBrush.Solid(DefaultThumbColor),
                    UiColor.Transparent,
                    0.0f,
                    BarWidth * 0.5f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
        }
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        if (AllowVertical && ExtentHeight > ArrangedBounds.Height + 0.5f && MathF.Abs(WheelY) > 0.001f)
        {
            ScrollY = ScrollYValue + WheelY * WheelStep;
            return true;
        }
        if (AllowHorizontal && ExtentWidth > ArrangedBounds.Width + 0.5f && MathF.Abs(WheelX) > 0.001f)
        {
            ScrollX = ScrollXValue + WheelX * WheelStep;
            return true;
        }
        return false;
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1 || !AllowVertical || ExtentHeight <= ArrangedBounds.Height + 0.5f)
        {
            return false;
        }
        var BarWidth = ResolveScrollbarWidth();
        var TrackRect = new UiRect(
            ArrangedBounds.Right - BarWidth - 1.0f,
            ArrangedBounds.Y + 2.0f,
            BarWidth,
            ArrangedBounds.Height - 4.0f);
        if (!TrackRect.Contains(X, Y))
        {
            return false;
        }
        DraggingVerticalThumb = true;
        DragStartY = Y;
        DragStartScrollY = ScrollYValue;
        Host?.CapturePointer(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (!DraggingVerticalThumb)
        {
            return false;
        }
        var TrackHeight = MathF.Max(1.0f, ArrangedBounds.Height - 4.0f);
        var MaxScroll = MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height);
        var ThumbHeight = MathF.Max(20.0f, TrackHeight * (ArrangedBounds.Height / MathF.Max(1.0f, ExtentHeight)));
        var UsableTrack = MathF.Max(1.0f, TrackHeight - ThumbHeight);
        var DeltaY = Y - DragStartY;
        ScrollY = DragStartScrollY + (DeltaY / UsableTrack) * MaxScroll;
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (!DraggingVerticalThumb)
        {
            return false;
        }
        DraggingVerticalThumb = false;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerCancel()
    {
        DraggingVerticalThumb = false;
        return true;
    }

    private UiRect ComputeVerticalThumbRect(UiRect TrackRect)
    {
        var Ratio = ArrangedBounds.Height / MathF.Max(1.0f, ExtentHeight);
        var ThumbH = Math.Clamp(TrackRect.Height * Ratio, 20.0f, TrackRect.Height);
        var MaxScroll = MathF.Max(1.0f, ExtentHeight - ArrangedBounds.Height);
        var Travel = TrackRect.Height - ThumbH;
        var Offset = (ScrollYValue / MaxScroll) * Travel;
        return new UiRect(TrackRect.X, TrackRect.Y + Offset, TrackRect.Width, ThumbH);
    }

    private float ClampScrollX(float Candidate)
    {
        var Max = AllowHorizontal ? MathF.Max(0.0f, ExtentWidth - ArrangedBounds.Width) : 0.0f;
        return Math.Clamp(Candidate, 0.0f, Max);
    }

    private float ClampScrollY(float Candidate)
    {
        var Max = AllowVertical ? MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height) : 0.0f;
        return Math.Clamp(Candidate, 0.0f, Max);
    }
}

public sealed class WrapStackWidget : UiWidget
{
    public WrapStackWidget() : base("WrapStack", "group")
    {
    }

    public float Gap
    {
        get;
        set;
    } = 4.0f;
    public float RowGap
    {
        get;
        set;
    } = 4.0f;
    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        var InnerW = MathF.Max(0.0f, Available.Width - Padding.Horizontal);
        var InnerH = MathF.Max(0.0f, Available.Height - Padding.Vertical);
        var CursorX = 0.0f;
        var RowHeight = 0.0f;
        var TotalHeight = 0.0f;
        var MaxRowWidth = 0.0f;
        var LineItemCount = 0;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            var Measured = Child.Measure(new UiSize(InnerW, InnerH));
            if (!Child.Visible)
            {
                continue;
            }
            var NextX = LineItemCount == 0 ? Measured.Width : CursorX + Gap + Measured.Width;
            if (LineItemCount > 0 && NextX > InnerW + 0.5f)
            {
                MaxRowWidth = MathF.Max(MaxRowWidth, CursorX);
                TotalHeight += RowHeight + RowGap;
                CursorX = Measured.Width;
                RowHeight = Measured.Height;
                LineItemCount = 1;
            }
            else
            {
                CursorX = NextX;
                RowHeight = MathF.Max(RowHeight, Measured.Height);
                LineItemCount++;
            }
        }
        if (LineItemCount > 0)
        {
            MaxRowWidth = MathF.Max(MaxRowWidth, CursorX);
            TotalHeight += RowHeight;
        }
        return new UiSize(MaxRowWidth + Padding.Horizontal, TotalHeight + Padding.Vertical);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Content = Bounds.Deflate(Padding);
        var Line = new List<UiWidget>();
        var CursorX = 0.0f;
        var CursorY = Content.Y;
        var RowHeight = 0.0f;

        void FlushRow()
        {
            if (Line.Count == 0)
            {
                return;
            }
            var ItemX = Content.X;
            for (var Index = 0; Index < Line.Count; Index++)
            {
                var Entry = Line[Index];
                var W = Entry.DesiredSize.Width;
                Entry.ArrangeSlot(new UiRect(ItemX, CursorY, W, RowHeight), ChildClip, false, false);
                ItemX += W + Gap;
            }
            CursorY += RowHeight + RowGap;
            Line.Clear();
            CursorX = 0.0f;
            RowHeight = 0.0f;
        }

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Arrange(new UiRect(Content.X, Content.Y, 0.0f, 0.0f), ChildClip);
                continue;
            }
            var W = Child.DesiredSize.Width;
            var H = Child.DesiredSize.Height;
            var NextX = Line.Count == 0 ? W : CursorX + Gap + W;
            if (Line.Count > 0 && NextX > Content.Width + 0.5f)
            {
                FlushRow();
            }
            CursorX = Line.Count == 0 ? W : CursorX + Gap + W;
            RowHeight = MathF.Max(RowHeight, H);
            Line.Add(Child);
        }
        FlushRow();
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class UniformGridWidget : UiWidget
{
    public UniformGridWidget() : base("UniformGrid", "grid")
    {
    }

    public int Columns
    {
        get;
        set;
    } = 4;
    public float Gap
    {
        get;
        set;
    } = 4.0f;
    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Cols = Math.Max(1, Columns);
        var InnerW = MathF.Max(0.0f, Available.Width - Padding.Horizontal);
        var CellW = MathF.Max(0.0f, (InnerW - Gap * (Cols - 1)) / Cols);
        var VisibleCount = 0;
        var MaxCellH = 0.0f;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            var Measured = Child.Measure(new UiSize(CellW, Available.Height));
            if (!Child.Visible)
            {
                continue;
            }
            VisibleCount++;
            if (Measured.Height > MaxCellH)
            {
                MaxCellH = Measured.Height;
            }
        }
        if (VisibleCount == 0)
        {
            return new UiSize(Padding.Horizontal, Padding.Vertical);
        }
        var Rows = (VisibleCount + Cols - 1) / Cols;
        var TotalH = Rows * MaxCellH + Math.Max(0, Rows - 1) * Gap + Padding.Vertical;
        return new UiSize(Available.Width > 0.0f ? Available.Width : Cols * CellW + Gap * (Cols - 1) + Padding.Horizontal, TotalH);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Content = Bounds.Deflate(Padding);
        var Cols = Math.Max(1, Columns);
        var CellW = MathF.Max(0.0f, (Content.Width - Gap * (Cols - 1)) / Cols);
        var MaxCellH = 0.0f;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                continue;
            }
            if (Child.DesiredSize.Height > MaxCellH)
            {
                MaxCellH = Child.DesiredSize.Height;
            }
        }

        var CellIndex = 0;
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Arrange(new UiRect(Content.X, Content.Y, 0.0f, 0.0f), ChildClip);
                continue;
            }
            var Col = CellIndex % Cols;
            var Row = CellIndex / Cols;
            var X = Content.X + Col * (CellW + Gap);
            var Y = Content.Y + Row * (MaxCellH + Gap);
            Child.ArrangeSlot(new UiRect(X, Y, CellW, MaxCellH), ChildClip, true, true);
            CellIndex++;
        }
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class SplitPanelWidget : UiWidget
{
    private const float DefaultSplitterThickness = 6.0f;
    private float SplitRatioValue = 0.5f;
    private float MinFirstSizeValue = 80.0f;
    private float MinSecondSizeValue = 80.0f;
    private float SplitterThicknessValue = DefaultSplitterThickness;
    private bool VerticalValue;
    private UiRect SplitterRectValue;
    private bool HasActiveSplitter;
    private bool SplitterHovered;
    private bool DraggingSplitter;
    private float DragStartAxis;
    private float DragStartRatio;
    private float DragUsableAxis;

    public SplitPanelWidget() : base("SplitPanel", "group")
    {
        Interactive = true;
    }

    public bool Vertical
    {
        get
        {
            return VerticalValue;
        }
        set
        {
            if (VerticalValue != value)
            {
                VerticalValue = value;
                InvalidateLayout();
            }
        }
    }

    public float SplitRatio
    {
        get
        {
            return SplitRatioValue;
        }
        set
        {
            var Clamped = Math.Clamp(value, 0.05f, 0.95f);
            if (MathF.Abs(SplitRatioValue - Clamped) > 0.0005f)
            {
                SplitRatioValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public float MinFirstSize
    {
        get
        {
            return MinFirstSizeValue;
        }
        set
        {
            var Clamped = MathF.Max(0.0f, value);
            if (MathF.Abs(MinFirstSizeValue - Clamped) > 0.01f)
            {
                MinFirstSizeValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public float MinSecondSize
    {
        get
        {
            return MinSecondSizeValue;
        }
        set
        {
            var Clamped = MathF.Max(0.0f, value);
            if (MathF.Abs(MinSecondSizeValue - Clamped) > 0.01f)
            {
                MinSecondSizeValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public float SplitterThickness
    {
        get
        {
            return SplitterThicknessValue;
        }
        set
        {
            var Clamped = Math.Clamp(value, 2.0f, 24.0f);
            if (MathF.Abs(SplitterThicknessValue - Clamped) > 0.01f)
            {
                SplitterThicknessValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.Zero;

    public override UiWidget? HitTest(float X, float Y)
    {
        if (!Visible || !ClipBounds.Contains(X, Y))
        {
            return null;
        }
        for (var I = Children.Count - 1; I >= 0; I--)
        {
            var Hit = Children[I].HitTest(X, Y);
            if (Hit is not null)
            {
                return Hit;
            }
        }
        if (HasActiveSplitter)
        {
            var HitRect = SplitterRectValue.Inflate(2.0f);
            if (HitRect.Contains(X, Y))
            {
                return this;
            }
        }
        return null;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var ContentAvailable = new UiSize(
            MathF.Max(0.0f, Available.Width - Padding.Horizontal),
            MathF.Max(0.0f, Available.Height - Padding.Vertical));

        var VisiblePair = FindFirstTwoVisibleChildren();
        if (VisiblePair.First is null)
        {
            return new UiSize(Padding.Horizontal, Padding.Vertical);
        }
        if (VisiblePair.Second is null)
        {
            var SingleSize = VisiblePair.First.Measure(ContentAvailable);
            return new UiSize(SingleSize.Width + Padding.Horizontal, SingleSize.Height + Padding.Vertical);
        }

        var FiniteAxis = VerticalValue ? float.IsFinite(ContentAvailable.Height) : float.IsFinite(ContentAvailable.Width);
        if (!FiniteAxis)
        {
            var FirstMeasured = VisiblePair.First.Measure(ContentAvailable);
            var SecondMeasured = VisiblePair.Second.Measure(ContentAvailable);
            return CombineMeasuredSizes(FirstMeasured, SecondMeasured);
        }

        var TotalAxis = VerticalValue ? ContentAvailable.Height : ContentAvailable.Width;
        var PaneSizes = ComputePaneSizes(TotalAxis);
        var FirstAvail = VerticalValue
            ? new UiSize(ContentAvailable.Width, PaneSizes.First)
            : new UiSize(PaneSizes.First, ContentAvailable.Height);
        var SecondAvail = VerticalValue
            ? new UiSize(ContentAvailable.Width, PaneSizes.Second)
            : new UiSize(PaneSizes.Second, ContentAvailable.Height);
        var FirstSize = VisiblePair.First.Measure(FirstAvail);
        var SecondSize = VisiblePair.Second.Measure(SecondAvail);
        return CombineMeasuredSizes(FirstSize, SecondSize);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Content = Bounds.Deflate(Padding);
        var InnerClip = Bounds.Intersect(ChildClip);
        var VisiblePair = FindFirstTwoVisibleChildren();
        HasActiveSplitter = false;
        SplitterRectValue = default;

        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!ReferenceEquals(Child, VisiblePair.First) && !ReferenceEquals(Child, VisiblePair.Second))
            {
                Child.Arrange(new UiRect(Content.X, Content.Y, 0.0f, 0.0f), InnerClip);
            }
        }

        if (VisiblePair.First is null)
        {
            return;
        }
        if (VisiblePair.Second is null)
        {
            VisiblePair.First.Arrange(Content, Content.Intersect(InnerClip));
            return;
        }

        var AxisTotal = VerticalValue ? Content.Height : Content.Width;
        var PaneSizes = ComputePaneSizes(AxisTotal);
        HasActiveSplitter = true;

        var EffectiveThickness = ResolveSplitterThickness();
        UiRect FirstRect;
        UiRect SecondRect;
        if (VerticalValue)
        {
            FirstRect = new UiRect(Content.X, Content.Y, Content.Width, PaneSizes.First);
            SplitterRectValue = new UiRect(Content.X, Content.Y + PaneSizes.First, Content.Width, EffectiveThickness);
            SecondRect = new UiRect(Content.X, SplitterRectValue.Bottom, Content.Width, PaneSizes.Second);
        }
        else
        {
            FirstRect = new UiRect(Content.X, Content.Y, PaneSizes.First, Content.Height);
            SplitterRectValue = new UiRect(Content.X + PaneSizes.First, Content.Y, EffectiveThickness, Content.Height);
            SecondRect = new UiRect(SplitterRectValue.Right, Content.Y, PaneSizes.Second, Content.Height);
        }

        VisiblePair.First.Arrange(FirstRect, FirstRect.Intersect(InnerClip));
        VisiblePair.Second.Arrange(SecondRect, SecondRect.Intersect(InnerClip));
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        if (!HasActiveSplitter || SplitterRectValue.Width <= 0.0f || SplitterRectValue.Height <= 0.0f)
        {
            return;
        }
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var BaseStyle = ResolveInteractiveStyle();
        var SplitterPart = BaseStyle.GetPart("splitter");
        var GripPart = BaseStyle.GetPart("grip");

        UiBrush DefaultBarBrush;
        if (DraggingSplitter)
        {
            DefaultBarBrush = BaseStyle.Pressed?.Background
                ?? UiBrush.Solid(Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.85f));
        }
        else if (SplitterHovered)
        {
            DefaultBarBrush = BaseStyle.Hovered?.Background
                ?? UiBrush.Solid(Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.75f));
        }
        else
        {
            DefaultBarBrush = UiBrush.Solid(Theme.ResolveColor("border.subtle", Fallback["border.subtle"]).MultiplyAlpha(0.7f));
        }

        var EffectiveSplitterPart = (DraggingSplitter || SplitterHovered) && SplitterPart is not null
            ? SplitterPart with
            {
                Background = DraggingSplitter
                    ? BaseStyle.Pressed?.Background ?? UiBrush.Solid(Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.85f))
                    : BaseStyle.Hovered?.Background ?? UiBrush.Solid(Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.75f)),
            }
            : SplitterPart;
        PaintPartBox(
            DrawList,
            SplitterRectValue,
            EffectiveSplitterPart,
            DefaultBarBrush,
            UiColor.Transparent,
            0.0f,
            0.0f,
            Appearance.Opacity,
            Host?.TextureResolver);

        var DefaultGripColor = Theme.ResolveColor("text.muted", Fallback["text.muted"]);
        var GripThickness = Math.Clamp(
            GripPart?.Size ?? 2.0f,
            1.0f,
            MathF.Max(1.0f, MathF.Min(SplitterRectValue.Width, SplitterRectValue.Height)));
        if (VerticalValue && SplitterRectValue.Width > 32.0f)
        {
            var GripW = MathF.Min(42.0f, SplitterRectValue.Width * 0.25f);
            var GripRect = new UiRect(
                SplitterRectValue.X + (SplitterRectValue.Width - GripW) * 0.5f,
                SplitterRectValue.Y + (SplitterRectValue.Height - GripThickness) * 0.5f,
                GripW,
                GripThickness);
            PaintPartBox(
                DrawList,
                GripRect,
                GripPart,
                UiBrush.Solid(DefaultGripColor),
                UiColor.Transparent,
                0.0f,
                GripThickness * 0.5f,
                Appearance.Opacity,
                Host?.TextureResolver);
        }
        else if (!VerticalValue && SplitterRectValue.Height > 32.0f)
        {
            var GripH = MathF.Min(42.0f, SplitterRectValue.Height * 0.25f);
            var GripRect = new UiRect(
                SplitterRectValue.X + (SplitterRectValue.Width - GripThickness) * 0.5f,
                SplitterRectValue.Y + (SplitterRectValue.Height - GripH) * 0.5f,
                GripThickness,
                GripH);
            PaintPartBox(
                DrawList,
                GripRect,
                GripPart,
                UiBrush.Solid(DefaultGripColor),
                UiColor.Transparent,
                0.0f,
                GripThickness * 0.5f,
                Appearance.Opacity,
                Host?.TextureResolver);
        }
    }

    internal protected override void OnHoverChanged(bool IsHovered)
    {
        if (SplitterHovered != IsHovered)
        {
            SplitterHovered = IsHovered;
            InvalidatePaint();
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1 || !HasActiveSplitter)
        {
            return false;
        }
        var HitRect = SplitterRectValue.Inflate(2.0f);
        if (!HitRect.Contains(X, Y))
        {
            return false;
        }
        var Content = ArrangedBounds.Deflate(Padding);
        var AxisTotal = VerticalValue ? Content.Height : Content.Width;
        DragUsableAxis = MathF.Max(1.0f, AxisTotal - ResolveSplitterThickness());
        DragStartAxis = VerticalValue ? Y : X;
        DragStartRatio = SplitRatioValue;
        DraggingSplitter = true;
        Host?.CapturePointer(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (!DraggingSplitter)
        {
            return false;
        }
        var CurrentAxis = VerticalValue ? Y : X;
        var Delta = CurrentAxis - DragStartAxis;
        var Content = ArrangedBounds.Deflate(Padding);
        var AxisTotal = VerticalValue ? Content.Height : Content.Width;
        var Usable = MathF.Max(1.0f, AxisTotal - ResolveSplitterThickness());
        var MinFirst = MathF.Min(MinFirstSizeValue, Usable);
        var MaxFirst = MathF.Max(MinFirst, Usable - MathF.Min(MinSecondSizeValue, Usable));
        var TargetFirst = Math.Clamp(DragStartRatio * Usable + Delta, MinFirst, MaxFirst);
        SplitRatio = TargetFirst / Usable;
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (!DraggingSplitter)
        {
            return false;
        }
        DraggingSplitter = false;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerCancel()
    {
        DraggingSplitter = false;
        SplitterHovered = false;
        InvalidatePaint();
        return true;
    }

    private (UiWidget? First, UiWidget? Second) FindFirstTwoVisibleChildren()
    {
        UiWidget? First = null;
        UiWidget? Second = null;
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                continue;
            }
            if (First is null)
            {
                First = Child;
            }
            else
            {
                Second = Child;
                break;
            }
        }
        return (First, Second);
    }

    private float ResolveSplitterThickness()
    {
        var SplitterPart = ResolvePartStyle("splitter");
        if (SplitterPart?.Size.HasValue == true)
        {
            return Math.Clamp(SplitterPart.Size.Value, 2.0f, 24.0f);
        }
        return SplitterThicknessValue;
    }

    private (float First, float Second) ComputePaneSizes(float AxisTotal)
    {
        var Usable = MathF.Max(0.0f, AxisTotal - ResolveSplitterThickness());
        var MinFirst = MathF.Min(MinFirstSizeValue, Usable);
        var MaxFirst = MathF.Max(MinFirst, Usable - MathF.Min(MinSecondSizeValue, Usable));
        var First = Math.Clamp(Usable * SplitRatioValue, MinFirst, MaxFirst);
        var Second = MathF.Max(0.0f, Usable - First);
        return (First, Second);
    }

    private UiSize CombineMeasuredSizes(UiSize FirstSize, UiSize SecondSize)
    {
        var Thickness = ResolveSplitterThickness();
        if (VerticalValue)
        {
            var Width = MathF.Max(FirstSize.Width, SecondSize.Width) + Padding.Horizontal;
            var Height = FirstSize.Height + SecondSize.Height + Thickness + Padding.Vertical;
            return new UiSize(Width, Height);
        }
        else
        {
            var Width = FirstSize.Width + SecondSize.Width + Thickness + Padding.Horizontal;
            var Height = MathF.Max(FirstSize.Height, SecondSize.Height) + Padding.Vertical;
            return new UiSize(Width, Height);
        }
    }
}
