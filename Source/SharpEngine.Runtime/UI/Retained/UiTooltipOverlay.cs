namespace SharpEngine.UI;

public sealed class UiTooltipOverlayWidget : UiWidget
{
    private const float HorizontalPadding = 8.0f;
    private const float VerticalPadding = 5.0f;

    private UiWidget? TrackedWidgetValue;
    private string PendingText = string.Empty;
    private UiRect PendingAnchorRect;
    private float HoverElapsedSeconds;
    private bool VisibleTooltipState;
    private UiRect ComputedTooltipBounds;

    public UiTooltipOverlayWidget() : base("TooltipOverlay", "tooltip")
    {
        Id = "__tooltip-overlay";
        HitTestVisible = false;
        Interactive = false;
        Focusable = false;
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
            ZOrder = 1000,
        };
    }

    public float HoverDelaySeconds
    {
        get;
        set;
    } = 0.45f;

    public float OffsetX
    {
        get;
        set;
    } = 0.0f;

    public float OffsetY
    {
        get;
        set;
    } = 6.0f;

    public float EdgeMargin
    {
        get;
        set;
    } = 6.0f;

    public float MaxWidth
    {
        get;
        set;
    } = 320.0f;

    public bool AutoTrackHostHover
    {
        get;
        set;
    } = true;

    public bool IsTooltipVisible
    {
        get
        {
            return VisibleTooltipState && !string.IsNullOrEmpty(PendingText);
        }
    }

    public string ActiveText
    {
        get
        {
            return IsTooltipVisible ? PendingText : string.Empty;
        }
    }

    public UiRect TooltipBounds
    {
        get
        {
            return ComputedTooltipBounds;
        }
    }

    public UiWidget? TrackedWidget
    {
        get
        {
            return TrackedWidgetValue;
        }
    }

    public static UiRect ComputeClampedBounds(
        UiRect AnchorRect,
        UiSize TooltipSize,
        UiRect ViewportBounds,
        float OffsetX = 0.0f,
        float OffsetY = 6.0f,
        float EdgeMargin = 6.0f)
    {
        var SafeMargin = MathF.Max(0.0f, EdgeMargin);
        var MaxW = MathF.Max(1.0f, ViewportBounds.Width - SafeMargin * 2.0f);
        var MaxH = MathF.Max(1.0f, ViewportBounds.Height - SafeMargin * 2.0f);
        var Width = MathF.Min(MathF.Max(1.0f, TooltipSize.Width), MaxW);
        var Height = MathF.Min(MathF.Max(1.0f, TooltipSize.Height), MaxH);

        var DesiredX = AnchorRect.X + OffsetX;
        var DesiredY = AnchorRect.Bottom + OffsetY;
        if (DesiredY + Height + SafeMargin > ViewportBounds.Bottom)
        {
            var AboveY = AnchorRect.Y - Height - OffsetY;
            if (AboveY >= ViewportBounds.Y + SafeMargin)
            {
                DesiredY = AboveY;
            }
        }

        var MinX = ViewportBounds.X + SafeMargin;
        var MinY = ViewportBounds.Y + SafeMargin;
        var MaxX = MathF.Max(MinX, ViewportBounds.Right - SafeMargin - Width);
        var MaxY = MathF.Max(MinY, ViewportBounds.Bottom - SafeMargin - Height);

        return new UiRect(
            Math.Clamp(DesiredX, MinX, MaxX),
            Math.Clamp(DesiredY, MinY, MaxY),
            Width,
            Height);
    }

    public void TrackHover(UiWidget? Target, string? Text, UiRect AnchorRect)
    {
        var NextText = Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(NextText))
        {
            Hide();
            return;
        }

        var TargetChanged = !ReferenceEquals(TrackedWidgetValue, Target) ||
            !string.Equals(PendingText, NextText, StringComparison.Ordinal);
        TrackedWidgetValue = Target;
        PendingText = NextText;
        PendingAnchorRect = AnchorRect;

        if (TargetChanged)
        {
            HoverElapsedSeconds = 0.0f;
            var WasVisible = VisibleTooltipState;
            VisibleTooltipState = HoverDelaySeconds <= 0.0f;
            if (VisibleTooltipState || WasVisible)
            {
                RecomputeBounds();
                InvalidatePaint();
            }
        }
        else if (VisibleTooltipState)
        {
            RecomputeBounds();
            InvalidatePaint();
        }
    }

    public void ShowImmediate(string Text, UiRect AnchorRect)
    {
        var NextText = Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(NextText))
        {
            Hide();
            return;
        }
        TrackedWidgetValue = null;
        PendingText = NextText;
        PendingAnchorRect = AnchorRect;
        HoverElapsedSeconds = MathF.Max(0.0f, HoverDelaySeconds);
        VisibleTooltipState = true;
        RecomputeBounds();
        InvalidatePaint();
    }

    public void ShowImmediate(string Text, float AnchorX, float AnchorY)
    {
        ShowImmediate(Text, new UiRect(AnchorX, AnchorY, 0.0f, 0.0f));
    }

    public void Hide()
    {
        var WasActive = VisibleTooltipState || !string.IsNullOrEmpty(PendingText) || TrackedWidgetValue is not null;
        TrackedWidgetValue = null;
        PendingText = string.Empty;
        PendingAnchorRect = default;
        HoverElapsedSeconds = 0.0f;
        VisibleTooltipState = false;
        ComputedTooltipBounds = default;
        if (WasActive)
        {
            InvalidatePaint();
        }
    }

    public void Tick(float DeltaSeconds)
    {
        if (string.IsNullOrEmpty(PendingText) || VisibleTooltipState)
        {
            return;
        }
        var Step = float.IsFinite(DeltaSeconds) ? MathF.Max(0.0f, DeltaSeconds) : 0.0f;
        HoverElapsedSeconds += Step;
        if (HoverElapsedSeconds >= MathF.Max(0.0f, HoverDelaySeconds))
        {
            VisibleTooltipState = true;
            RecomputeBounds();
            InvalidatePaint();
        }
    }

    public override UiWidget? HitTest(float X, float Y)
    {
        return null;
    }

    internal override string? DescribeText()
    {
        return IsTooltipVisible ? PendingText : null;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return Available;
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        RecomputeBounds(Bounds);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        if (!IsTooltipVisible || ComputedTooltipBounds.Width <= 0.0f || ComputedTooltipBounds.Height <= 0.0f)
        {
            return;
        }

        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Bg = Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var Border = Theme.ResolveColor("border.subtle", Fallback["border.subtle"]);
        var TextColor = Theme.ResolveColor("text.primary", Fallback["text.primary"]);
        var ShadowColor = Theme.ResolveColor("shadow.card", new UiColor(0, 0, 0, 160));
        var FontSize = ResolveFontSize();
        var Radius = UiCornerRadius.All(4.0f);

        DrawList.AddShadow(ComputedTooltipBounds, Radius, new UiShadowSpec(0.0f, 4.0f, 12.0f, ShadowColor));
        DrawList.AddRoundedRectFilled(ComputedTooltipBounds, Bg, Radius);
        DrawList.AddRoundedRectBorder(ComputedTooltipBounds, new UiBorderSpec(1.0f, Border), Radius);

        var Inner = ComputedTooltipBounds.Deflate(UiThickness.Symmetric(HorizontalPadding, VerticalPadding));
        DrawList.AddText(
            Inner,
            PendingText,
            UiFontRole.Regular,
            FontSize,
            TextColor,
            UiTextAlignment.Left,
            UiVerticalAlignment.Center,
            UiTextOverflow.Wrap);
    }

    internal override void AdvanceAnimation(float DeltaSeconds, ref bool KeepAnimating)
    {
        if (AutoTrackHostHover && Host is not null)
        {
            SyncAutoTrackedHover(Host);
        }
        if (!string.IsNullOrEmpty(PendingText) && !VisibleTooltipState)
        {
            Tick(DeltaSeconds);
            if (!VisibleTooltipState)
            {
                KeepAnimating = true;
            }
        }
        base.AdvanceAnimation(DeltaSeconds, ref KeepAnimating);
    }

    private void SyncAutoTrackedHover(UiHost TargetHost)
    {
        if (TargetHost.ActivePopup is not null)
        {
            if (VisibleTooltipState || !string.IsNullOrEmpty(PendingText))
            {
                Hide();
            }
            return;
        }
        var Hovered = FindHoveredWidget(TargetHost.Root);
        UiWidget? TooltipOwner = null;
        string? TooltipText = null;
        for (var Cursor = Hovered; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (!string.IsNullOrWhiteSpace(Cursor.Tooltip))
            {
                TooltipOwner = Cursor;
                TooltipText = Cursor.Tooltip;
                break;
            }
        }
        if (TooltipOwner is not null && !string.IsNullOrWhiteSpace(TooltipText))
        {
            TrackHover(TooltipOwner, TooltipText, TooltipOwner.ArrangedBounds);
        }
        else if (TrackedWidgetValue is not null)
        {
            Hide();
        }
    }

    private void RecomputeBounds()
    {
        var Viewport = ArrangedBounds;
        if ((Viewport.Width <= 0.0f || Viewport.Height <= 0.0f) &&
            Host is not null && Host.ViewportWidth > 0.0f && Host.ViewportHeight > 0.0f)
        {
            var Scale = MathF.Max(0.01f, Host.EffectiveScale);
            Viewport = new UiRect(0.0f, 0.0f, Host.ViewportWidth / Scale, Host.ViewportHeight / Scale);
        }
        RecomputeBounds(Viewport);
    }

    private void RecomputeBounds(UiRect ViewportBounds)
    {
        if (string.IsNullOrEmpty(PendingText) || ViewportBounds.Width <= 0.0f || ViewportBounds.Height <= 0.0f)
        {
            ComputedTooltipBounds = default;
            return;
        }

        var FontSize = ResolveFontSize();
        var MaxTextWidth = MathF.Max(32.0f, MathF.Min(MaxWidth, ViewportBounds.Width - EdgeMargin * 2.0f) - HorizontalPadding * 2.0f);
        var Measured = UiFontEngine.Shared.MeasureText(
            PendingText,
            UiFontRole.Regular,
            FontSize,
            MaxTextWidth,
            UiTextOverflow.Wrap);
        var BoxSize = new UiSize(
            MathF.Ceiling(Measured.Width) + HorizontalPadding * 2.0f,
            MathF.Max(22.0f, MathF.Ceiling(Measured.Height) + VerticalPadding * 2.0f));
        ComputedTooltipBounds = ComputeClampedBounds(
            PendingAnchorRect,
            BoxSize,
            ViewportBounds,
            OffsetX,
            OffsetY,
            EdgeMargin);
    }

    private float ResolveFontSize()
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        float SmSize;
        return Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 11.5f;
    }

    private static UiWidget? FindHoveredWidget(UiWidget? Node)
    {
        if (Node is null || !Node.Visible)
        {
            return null;
        }
        for (var Index = Node.Children.Count - 1; Index >= 0; Index--)
        {
            var ChildHovered = FindHoveredWidget(Node.Children[Index]);
            if (ChildHovered is not null)
            {
                return ChildHovered;
            }
        }
        return Node.IsHovered ? Node : null;
    }
}
