using System.Text;
using SharpEngine.Assets;

namespace SharpEngine.UI;

internal readonly record struct UiResolvedAppearance(
    UiBrush Background,
    UiColor BorderColor,
    float BorderThickness,
    UiColor TextColor,
    float CornerRadius,
    UiThickness Padding,
    UiFontRole FontRole,
    float FontSize,
    float Opacity,
    UiShadowSpec Shadow,
    UiTextAlignment TextAlignment,
    UiVerticalAlignment VerticalAlignment,
    UiTextOverflow TextOverflow,
    UiColor AccentColor);

public abstract class UiWidget
{
    private readonly List<UiWidget> ChildList = new();
    private readonly List<string> ClassList = new();
    private readonly List<UiBehaviorBase> AttachedBehaviors = new();
    private bool VisibleValue = true;
    private bool EnabledValue = true;
    private UiLayoutSlot SlotValue = UiLayoutSlot.Default;
    private UiInteractiveStyle? StyleValue;
    private UiLocalStyleOverrides LocalStyleValue = UiLocalStyleOverrides.Empty;
    private string? BoundStyleIdValue;
    private UiStylePresetData? BoundStylePresetValue;
    private UiWidgetLocalStyleData? BoundLocalStyleSourceValue;
    private UiThemeTokens? AppliedThemeValue;

    protected UiWidget(string Tag, string Role)
    {
        this.Tag = Tag;
        this.Role = Role;
    }

    public string Id
    {
        get;
        set;
    } = string.Empty;
    public string? SemanticId
    {
        get;
        set;
    }
    public string Tag
    {
        get;
        protected set;
    }
    public string Role
    {
        get;
        protected set;
    }
    public string Tooltip
    {
        get;
        set;
    } = string.Empty;
    public string? ActionName
    {
        get;
        set;
    }
    public bool Focusable
    {
        get;
        set;
    }
    public bool Interactive
    {
        get;
        set;
    }
    public bool HitTestVisible
    {
        get;
        set;
    } = true;

    public bool Visible
    {
        get
        {
            return VisibleValue;
        }
        set
        {
            if (VisibleValue != value)
            {
                VisibleValue = value;
                InvalidateLayout();
            }
        }
    }

    public bool Enabled
    {
        get
        {
            return EnabledValue;
        }
        set
        {
            if (EnabledValue != value)
            {
                EnabledValue = value;
                InvalidatePaint();
            }
        }
    }

    public UiLayoutSlot Slot
    {
        get
        {
            return SlotValue;
        }
        set
        {
            var Next = value ?? UiLayoutSlot.Default;
            if (!Equals(SlotValue, Next))
            {
                SlotValue = Next;
                InvalidateLayout();
            }
        }
    }

    public UiInteractiveStyle? Style
    {
        get
        {
            return StyleValue;
        }
        set
        {
            BoundStyleIdValue = null;
            BoundStylePresetValue = null;
            if (!Equals(StyleValue, value))
            {
                StyleValue = value;
                InvalidateLayout();
            }
        }
    }

    public UiLocalStyleOverrides LocalStyle
    {
        get
        {
            return LocalStyleValue;
        }
        set
        {
            BoundLocalStyleSourceValue = null;
            var Next = value ?? UiLocalStyleOverrides.Empty;
            if (!Equals(LocalStyleValue, Next))
            {
                LocalStyleValue = Next;
                InvalidateLayout();
            }
        }
    }

    internal string? BoundStyleId
    {
        get
        {
            return BoundStyleIdValue;
        }
    }

    internal UiStylePresetData? BoundStylePreset
    {
        get
        {
            return BoundStylePresetValue;
        }
    }

    internal UiWidgetLocalStyleData? BoundLocalStyleSource
    {
        get
        {
            return BoundLocalStyleSourceValue;
        }
    }

    internal UiThemeTokens? AppliedTheme
    {
        get
        {
            return AppliedThemeValue;
        }
    }

    internal void SetBoundStyle(
        string StyleId,
        UiStylePresetData Preset,
        UiInteractiveStyle Resolved,
        UiThemeTokens Theme)
    {
        BoundStyleIdValue = StyleId;
        BoundStylePresetValue = Preset;
        AppliedThemeValue = Theme;
        if (!Equals(StyleValue, Resolved))
        {
            StyleValue = Resolved;
            InvalidateLayout();
        }
    }

    internal void SetBoundLocalStyle(
        UiWidgetLocalStyleData Source,
        UiLocalStyleOverrides Resolved,
        UiThemeTokens Theme)
    {
        BoundLocalStyleSourceValue = Source;
        AppliedThemeValue = Theme;
        var Next = Resolved ?? UiLocalStyleOverrides.Empty;
        if (!Equals(LocalStyleValue, Next))
        {
            LocalStyleValue = Next;
            InvalidateLayout();
        }
    }

    protected virtual void OnThemeChanged(UiThemeTokens Theme)
    {
    }

    internal void ReapplyThemeRecursive(UiThemeTokens Theme)
    {
        ArgumentNullException.ThrowIfNull(Theme);
        ReapplyThemeSelf(Theme);
        for (var I = 0; I < ChildList.Count; I++)
        {
            ChildList[I].ReapplyThemeRecursive(Theme);
        }
    }

    private void ReapplyThemeSelf(UiThemeTokens Theme)
    {
        if (BoundStylePresetValue is not null)
        {
            var StyleId = BoundStyleIdValue ?? StyleValue?.StyleId ?? string.Empty;
            StyleValue = UiStyleAsset.ToInteractiveStyle(StyleId, BoundStylePresetValue, Theme);
        }
        if (BoundLocalStyleSourceValue is not null)
        {
            LocalStyleValue = BoundLocalStyleSourceValue.ToOverrides(Theme);
        }
        AppliedThemeValue = Theme;
        OnThemeChanged(Theme);
    }

    public IReadOnlyList<string> Classes
    {
        get
        {
            return ClassList;
        }
    }

    public IReadOnlyList<UiWidget> Children
    {
        get
        {
            return ChildList;
        }
    }

    public IReadOnlyList<UiBehaviorBase> Behaviors
    {
        get
        {
            return AttachedBehaviors;
        }
    }

    public UiWidget? Parent
    {
        get;
        internal set;
    }
    public UiHost? Host
    {
        get;
        internal set;
    }
    public Func<float, float, IReadOnlyList<UiPopupMenuItem>?>? ContextMenuRequested
    {
        get;
        set;
    }
    public event Action<float, float>? RightClicked;

    internal virtual bool HasRightClickHandler
    {
        get
        {
            return RightClicked is not null;
        }
    }
    public UiSize DesiredSize
    {
        get;
        private set;
    }
    public UiRect ArrangedBounds
    {
        get;
        internal set;
    }
    public UiRect ClipBounds
    {
        get;
        internal set;
    }
    public bool IsHovered
    {
        get;
        internal set;
    }
    public bool IsPressed
    {
        get;
        internal set;
    }
    public bool IsFocused
    {
        get;
        internal set;
    }
    public float RenderOpacityMultiplier
    {
        get;
        set;
    } = 1.0f;
    public float RenderOffsetX
    {
        get;
        set;
    }
    public float RenderOffsetY
    {
        get;
        set;
    }
    public float RenderScale
    {
        get;
        set;
    } = 1.0f;
    public UiColor? AnimatedBackgroundColor
    {
        get;
        set;
    }
    public UiColor? AnimatedTextColor
    {
        get;
        set;
    }
    public UiColor? AnimatedBorderColor
    {
        get;
        set;
    }

    public void ResetAnimationState()
    {
        RenderOpacityMultiplier = 1.0f;
        RenderOffsetX = 0.0f;
        RenderOffsetY = 0.0f;
        RenderScale = 1.0f;
        AnimatedBackgroundColor = null;
        AnimatedTextColor = null;
        AnimatedBorderColor = null;
        InvalidatePaint();
    }
    internal float HoverBlend
    {
        get;
        set;
    }
    internal float PressBlend
    {
        get;
        set;
    }
    internal string AssignedSnapshotId
    {
        get;
        set;
    } = string.Empty;

    public void AddClass(string ClassName)
    {
        if (!string.IsNullOrWhiteSpace(ClassName) && !ClassList.Contains(ClassName, StringComparer.Ordinal))
        {
            ClassList.Add(ClassName);
            InvalidatePaint();
        }
    }

    public void ClearClasses()
    {
        if (ClassList.Count > 0)
        {
            ClassList.Clear();
            InvalidatePaint();
        }
    }

    public void AddChild(UiWidget Child)
    {
        ArgumentNullException.ThrowIfNull(Child);
        Child.DetachFromParent();
        Child.Parent = this;
        ChildList.Add(Child);
        Child.AttachHostRecursive(Host);
        InvalidateLayout();
    }

    public void InsertChild(int Index, UiWidget Child)
    {
        ArgumentNullException.ThrowIfNull(Child);
        Child.DetachFromParent();
        Child.Parent = this;
        var Clamped = Math.Clamp(Index, 0, ChildList.Count);
        ChildList.Insert(Clamped, Child);
        Child.AttachHostRecursive(Host);
        InvalidateLayout();
    }

    public bool RemoveChild(UiWidget Child)
    {
        if (!ChildList.Remove(Child))
        {
            return false;
        }
        Child.Parent = null;
        Child.AttachHostRecursive(null);
        InvalidateLayout();
        return true;
    }

    public void ClearChildren()
    {
        if (ChildList.Count == 0)
        {
            return;
        }
        foreach (var Child in ChildList)
        {
            Child.Parent = null;
            Child.AttachHostRecursive(null);
        }
        ChildList.Clear();
        InvalidateLayout();
    }

    public void AddBehavior(UiBehaviorBase Behavior)
    {
        ArgumentNullException.ThrowIfNull(Behavior);
        if (AttachedBehaviors.Contains(Behavior))
        {
            return;
        }
        AttachedBehaviors.Add(Behavior);
        if (Host is not null)
        {
            Behavior.AttachInternal(this);
        }
        InvalidatePaint();
    }

    public bool RemoveBehavior(UiBehaviorBase Behavior)
    {
        ArgumentNullException.ThrowIfNull(Behavior);
        if (!AttachedBehaviors.Remove(Behavior))
        {
            return false;
        }
        Behavior.DetachInternal();
        InvalidatePaint();
        return true;
    }

    public void ClearBehaviors()
    {
        if (AttachedBehaviors.Count == 0)
        {
            return;
        }
        for (var I = AttachedBehaviors.Count - 1; I >= 0; I--)
        {
            AttachedBehaviors[I].DetachInternal();
        }
        AttachedBehaviors.Clear();
        InvalidatePaint();
    }

    public void InvalidateLayout()
    {
        Host?.MarkLayoutDirty();
    }

    public void InvalidatePaint()
    {
        Host?.MarkPaintDirty();
    }

    protected void CapturePointer()
    {
        Host?.CapturePointer(this);
    }

    protected void ReleasePointerCapture()
    {
        Host?.ReleasePointerCapture(this);
    }

    public UiSize Measure(UiSize Available)
    {
        if (!VisibleValue)
        {
            DesiredSize = new UiSize(0.0f, 0.0f);
            return DesiredSize;
        }

        var InnerAvailW = MathF.Max(0.0f, Available.Width - SlotValue.Margin.Horizontal);
        var InnerAvailH = MathF.Max(0.0f, Available.Height - SlotValue.Margin.Vertical);

        var ForcedW = ResolveAxisForMeasure(SlotValue.Width, InnerAvailW);
        var ForcedH = ResolveAxisForMeasure(SlotValue.Height, InnerAvailH);

        var MeasureBudget = new UiSize(
            ForcedW ?? InnerAvailW,
            ForcedH ?? InnerAvailH);
        var ContentSize = MeasureCore(MeasureBudget);

        var BoxW = ForcedW ?? SlotValue.Width.ClampResult(ContentSize.Width);
        var BoxH = ForcedH ?? SlotValue.Height.ClampResult(ContentSize.Height);

        DesiredSize = new UiSize(BoxW + SlotValue.Margin.Horizontal, BoxH + SlotValue.Margin.Vertical);
        return DesiredSize;
    }

    public void Arrange(UiRect FinalRect, UiRect ParentClip)
    {
        ArrangeSlot(FinalRect, ParentClip, false, false);
    }

    internal void ArrangeSlot(
        UiRect FinalRect,
        UiRect ParentClip,
        bool WidthPreResolved,
        bool HeightPreResolved)
    {
        if (!VisibleValue)
        {
            ArrangedBounds = new UiRect(FinalRect.X, FinalRect.Y, 0.0f, 0.0f);
            ClipBounds = new UiRect(FinalRect.X, FinalRect.Y, 0.0f, 0.0f);
            return;
        }

        var Inner = FinalRect.Deflate(SlotValue.Margin);
        var BorderBox = ApplyAlignment(Inner, SlotValue, DesiredSize, WidthPreResolved, HeightPreResolved);
        ArrangedBounds = BorderBox;
        ClipBounds = BorderBox.Intersect(ParentClip);

        var ChildClip = SlotValue.ClipContent ? ClipBounds : ParentClip;
        ArrangeCore(BorderBox, ChildClip);
    }

    internal void PaintTree(UiCanvasDrawList DrawList, UiRect CurrentClip)
    {
        if (!VisibleValue || ArrangedBounds.Width <= 0.0f || ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        if (RenderOpacityMultiplier <= 0.001f)
        {
            return;
        }

        var ClampedScale = MathF.Max(0.01f, RenderScale);
        var PushedTransform = MathF.Abs(RenderOffsetX) > 0.01f ||
            MathF.Abs(RenderOffsetY) > 0.01f ||
            MathF.Abs(ClampedScale - 1.0f) > 0.001f;
        if (PushedTransform)
        {
            var CenterX = ArrangedBounds.X + ArrangedBounds.Width * 0.5f;
            var CenterY = ArrangedBounds.Y + ArrangedBounds.Height * 0.5f;
            DrawList.PushTransform(
                CenterX * (1.0f - ClampedScale) + RenderOffsetX,
                CenterY * (1.0f - ClampedScale) + RenderOffsetY,
                ClampedScale);
        }

        var PushedClip = SlotValue.ClipContent;
        var NextClip = CurrentClip;
        if (PushedClip)
        {
            NextClip = ArrangedBounds.Intersect(CurrentClip);
            if (NextClip.Width <= 0.0f || NextClip.Height <= 0.0f)
            {
                if (PushedTransform)
                {
                    DrawList.PopTransform();
                }
                return;
            }
            DrawList.PushClip(NextClip);
        }

        var PushedOpacity = RenderOpacityMultiplier < 0.999f;
        if (PushedOpacity)
        {
            DrawList.PushOpacity(RenderOpacityMultiplier);
        }

        Paint(DrawList);
        PaintChildren(DrawList, NextClip);

        if (PushedOpacity)
        {
            DrawList.PopOpacity();
        }
        if (PushedClip)
        {
            DrawList.PopClip();
        }
        if (PushedTransform)
        {
            DrawList.PopTransform();
        }
    }

    protected virtual void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
    {
        if (ChildList.Count == 0)
        {
            return;
        }
        var NeedsSort = false;
        var PrevZ = int.MinValue;
        for (var I = 0; I < ChildList.Count; I++)
        {
            var ChildZ = ChildList[I].Slot.ZOrder;
            if (ChildZ < PrevZ)
            {
                NeedsSort = true;
                break;
            }
            PrevZ = ChildZ;
        }

        if (!NeedsSort)
        {
            for (var I = 0; I < ChildList.Count; I++)
            {
                ChildList[I].PaintTree(DrawList, CurrentClip);
            }
            return;
        }

        var Ordered = ChildList.OrderBy(Child => Child.Slot.ZOrder).ToArray();
        for (var I = 0; I < Ordered.Length; I++)
        {
            Ordered[I].PaintTree(DrawList, CurrentClip);
        }
    }

    public virtual UiWidget? HitTest(float X, float Y)
    {
        if (!VisibleValue || !HitTestVisible || !ClipBounds.Contains(X, Y))
        {
            return null;
        }
        for (var I = ChildList.Count - 1; I >= 0; I--)
        {
            var Hit = ChildList[I].HitTest(X, Y);
            if (Hit is not null)
            {
                return Hit;
            }
        }
        return this;
    }

    protected virtual UiSize MeasureCore(UiSize Available)
    {
        var MaxW = 0.0f;
        var MaxH = 0.0f;
        for (var I = 0; I < ChildList.Count; I++)
        {
            var Size = ChildList[I].Measure(Available);
            if (Size.Width > MaxW)
            {
                MaxW = Size.Width;
            }
            if (Size.Height > MaxH)
            {
                MaxH = Size.Height;
            }
        }
        return new UiSize(MaxW, MaxH);
    }

    protected virtual void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        for (var I = 0; I < ChildList.Count; I++)
        {
            ChildList[I].Arrange(Bounds, ChildClip);
        }
    }

    protected virtual void Paint(UiCanvasDrawList DrawList)
    {
    }

    internal protected virtual bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnPointerCancel()
    {
        return false;
    }

    internal protected virtual bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnKeyUp(uint KeyCode, uint Modifiers)
    {
        return false;
    }

    internal protected virtual bool OnTextInput(string Text)
    {
        return false;
    }

    internal protected virtual void OnFocusGained()
    {
    }

    internal protected virtual void OnFocusLost()
    {
    }

    internal protected virtual void OnHoverChanged(bool IsHovered)
    {
    }

    internal protected virtual IReadOnlyList<UiPopupMenuItem>? OnContextMenu(float X, float Y)
    {
        return ContextMenuRequested?.Invoke(X, Y);
    }

    internal protected virtual bool OnRightClick(float X, float Y)
    {
        var Handler = RightClicked;
        if (Handler is null)
        {
            return false;
        }
        Handler.Invoke(X, Y);
        return true;
    }

    internal virtual string? DescribeText()
    {
        return null;
    }

    internal virtual string? DescribeValue()
    {
        return null;
    }

    internal virtual bool DescribeChecked()
    {
        return false;
    }

    internal virtual bool DescribeExpanded()
    {
        return false;
    }

    internal virtual bool DescribeSelected()
    {
        return IsFocused;
    }

    internal virtual string? DescribeAction()
    {
        return ActionName;
    }

    internal virtual void AppendSemanticChildren(StringBuilder Builder, string HostId, float Scale, ref bool NeedComma)
    {
    }

    internal virtual string? ResolveSemanticTargetId(string HostId, float LogicalX, float LogicalY)
    {
        return null;
    }

    internal protected virtual string? DescribeInteractionJson()
    {
        return null;
    }

    internal protected virtual string? ResolveCustomSnapshotId(string HostId)
    {
        return null;
    }

    internal virtual bool CanAcceptDropAt(UiDragPayload Payload, float LogicalX, float LogicalY)
    {
        var DropTarget = this as IUiDropTarget;
        return DropTarget is not null && DropTarget.CanAcceptDrop(Payload);
    }

    internal virtual void OnDragHoverMove(UiDragPayload? Payload, float LogicalX, float LogicalY, bool CanAccept)
    {
    }

    internal virtual void AdvanceAnimation(float DeltaSeconds, ref bool KeepAnimating)
    {
        var StyleRef = ResolveInteractiveStyle();
        var Duration = MathF.Max(0.01f, StyleRef.TransitionSeconds);
        var Step = DeltaSeconds / Duration;

        var TargetHover = IsHovered && EnabledValue ? 1.0f : 0.0f;
        var TargetPress = IsPressed && EnabledValue ? 1.0f : 0.0f;

        if (MathF.Abs(HoverBlend - TargetHover) > 0.001f)
        {
            HoverBlend = MoveToward(HoverBlend, TargetHover, Step);
            KeepAnimating = true;
            InvalidatePaint();
        }
        if (MathF.Abs(PressBlend - TargetPress) > 0.001f)
        {
            PressBlend = MoveToward(PressBlend, TargetPress, Step);
            KeepAnimating = true;
            InvalidatePaint();
        }
        for (var I = 0; I < AttachedBehaviors.Count; I++)
        {
            var BehaviorKeep = false;
            AttachedBehaviors[I].TickInternal(DeltaSeconds, ref BehaviorKeep);
            if (BehaviorKeep)
            {
                KeepAnimating = true;
            }
        }
        for (var I = 0; I < ChildList.Count; I++)
        {
            ChildList[I].AdvanceAnimation(DeltaSeconds, ref KeepAnimating);
        }
    }

    internal void NotifyBehaviorHoverChanged(bool Hovered)
    {
        for (var I = 0; I < AttachedBehaviors.Count; I++)
        {
            AttachedBehaviors[I].HoverChangedInternal(Hovered);
        }
    }

    internal void NotifyBehaviorPointerDown(float X, float Y, uint Button)
    {
        for (var I = 0; I < AttachedBehaviors.Count; I++)
        {
            AttachedBehaviors[I].PointerDownInternal(X, Y, Button);
        }
    }

    internal void NotifyBehaviorPointerUp(float X, float Y, uint Button)
    {
        for (var I = 0; I < AttachedBehaviors.Count; I++)
        {
            AttachedBehaviors[I].PointerUpInternal(X, Y, Button);
        }
    }

    internal virtual bool IsVisualChecked()
    {
        return false;
    }

    internal virtual bool IsVisualSelected()
    {
        return false;
    }

    internal UiPartStyle? ResolvePartStyle(string PartName)
    {
        return ResolveInteractiveStyle().GetPart(PartName);
    }

    internal UiInteractiveStyle ResolveInteractiveStyle()
    {
        return StyleValue ?? UiBuiltInStyles.ResolveForKind(Tag, Host?.Theme ?? AppliedThemeValue);
    }

    internal UiResolvedAppearance ResolveAppearance()
    {
        var BaseStyle = ResolveInteractiveStyle();
        var Theme = Host?.Theme ?? AppliedThemeValue ?? UiThemeTokens.DefaultDark;
        var FallbackColors = UiThemeTokens.DefaultDark.Colors;

        var NormalBg = BaseStyle.Normal.Background ?? UiBrush.None;
        var NormalBorder = BaseStyle.Normal.BorderColor ?? UiColor.Transparent;
        var NormalText = BaseStyle.Normal.TextColor ?? Theme.ResolveColor("text.primary", FallbackColors["text.primary"]);
        var Opacity = BaseStyle.Normal.Opacity ?? 1.0f;

        if (IsVisualChecked() && BaseStyle.Checked is not null)
        {
            if (BaseStyle.Checked.Background.HasValue)
            {
                NormalBg = BaseStyle.Checked.Background.Value;
            }
            if (BaseStyle.Checked.BorderColor.HasValue)
            {
                NormalBorder = BaseStyle.Checked.BorderColor.Value;
            }
            if (BaseStyle.Checked.TextColor.HasValue)
            {
                NormalText = BaseStyle.Checked.TextColor.Value;
            }
            if (BaseStyle.Checked.Opacity.HasValue)
            {
                Opacity *= BaseStyle.Checked.Opacity.Value;
            }
        }

        if (IsVisualSelected() && BaseStyle.Selected is not null)
        {
            if (BaseStyle.Selected.Background.HasValue)
            {
                NormalBg = BaseStyle.Selected.Background.Value;
            }
            if (BaseStyle.Selected.BorderColor.HasValue)
            {
                NormalBorder = BaseStyle.Selected.BorderColor.Value;
            }
            if (BaseStyle.Selected.TextColor.HasValue)
            {
                NormalText = BaseStyle.Selected.TextColor.Value;
            }
            if (BaseStyle.Selected.Opacity.HasValue)
            {
                Opacity *= BaseStyle.Selected.Opacity.Value;
            }
        }

        if (HoverBlend > 0.0f && BaseStyle.Hovered is not null)
        {
            NormalBg = BlendBrush(NormalBg, BaseStyle.Hovered.Background, HoverBlend);
            if (BaseStyle.Hovered.BorderColor.HasValue)
            {
                NormalBorder = UiColorUtilities.Lerp(NormalBorder, BaseStyle.Hovered.BorderColor.Value, HoverBlend);
            }
            if (BaseStyle.Hovered.TextColor.HasValue)
            {
                NormalText = UiColorUtilities.Lerp(NormalText, BaseStyle.Hovered.TextColor.Value, HoverBlend);
            }
        }

        if (PressBlend > 0.0f && BaseStyle.Pressed is not null)
        {
            NormalBg = BlendBrush(NormalBg, BaseStyle.Pressed.Background, PressBlend);
            if (BaseStyle.Pressed.BorderColor.HasValue)
            {
                NormalBorder = UiColorUtilities.Lerp(NormalBorder, BaseStyle.Pressed.BorderColor.Value, PressBlend);
            }
            if (BaseStyle.Pressed.TextColor.HasValue)
            {
                NormalText = UiColorUtilities.Lerp(NormalText, BaseStyle.Pressed.TextColor.Value, PressBlend);
            }
        }

        if (IsFocused && BaseStyle.Focused is not null)
        {
            if (BaseStyle.Focused.Background.HasValue)
            {
                NormalBg = BaseStyle.Focused.Background.Value;
            }
            if (BaseStyle.Focused.BorderColor.HasValue)
            {
                NormalBorder = BaseStyle.Focused.BorderColor.Value;
            }
            if (BaseStyle.Focused.TextColor.HasValue)
            {
                NormalText = BaseStyle.Focused.TextColor.Value;
            }
        }

        if (!EnabledValue && BaseStyle.Disabled is not null)
        {
            if (BaseStyle.Disabled.Background.HasValue)
            {
                NormalBg = BaseStyle.Disabled.Background.Value;
            }
            if (BaseStyle.Disabled.BorderColor.HasValue)
            {
                NormalBorder = BaseStyle.Disabled.BorderColor.Value;
            }
            if (BaseStyle.Disabled.TextColor.HasValue)
            {
                NormalText = BaseStyle.Disabled.TextColor.Value;
            }
            if (BaseStyle.Disabled.Opacity.HasValue)
            {
                Opacity *= BaseStyle.Disabled.Opacity.Value;
            }
        }

        if (LocalStyleValue.BackgroundColor.HasValue)
        {
            NormalBg = UiBrush.Solid(LocalStyleValue.BackgroundColor.Value);
        }
        if (LocalStyleValue.BorderColor.HasValue)
        {
            NormalBorder = LocalStyleValue.BorderColor.Value;
        }
        if (LocalStyleValue.TextColor.HasValue)
        {
            NormalText = LocalStyleValue.TextColor.Value;
        }
        if (LocalStyleValue.Opacity.HasValue)
        {
            Opacity *= Math.Clamp(LocalStyleValue.Opacity.Value, 0.0f, 1.0f);
        }
        if (AnimatedBackgroundColor.HasValue)
        {
            NormalBg = UiBrush.Solid(AnimatedBackgroundColor.Value);
        }
        if (AnimatedBorderColor.HasValue)
        {
            NormalBorder = AnimatedBorderColor.Value;
        }
        if (AnimatedTextColor.HasValue)
        {
            NormalText = AnimatedTextColor.Value;
        }

        if (Opacity < 0.999f)
        {
            NormalBg = NormalBg with
            {
                Color = NormalBg.Color.MultiplyAlpha(Opacity),
                EndColor = NormalBg.EndColor.MultiplyAlpha(Opacity),
            };
            NormalBorder = NormalBorder.MultiplyAlpha(Opacity);
            NormalText = NormalText.MultiplyAlpha(Opacity);
        }

        return new UiResolvedAppearance(
            Background: NormalBg,
            BorderColor: NormalBorder,
            BorderThickness: LocalStyleValue.BorderThickness ?? BaseStyle.BorderThickness ?? 0.0f,
            TextColor: NormalText,
            CornerRadius: LocalStyleValue.CornerRadius ?? BaseStyle.CornerRadius ?? 0.0f,
            Padding: LocalStyleValue.Padding ?? BaseStyle.Padding ?? UiThickness.Zero,
            FontRole: LocalStyleValue.FontRole ?? BaseStyle.FontRole ?? UiFontRole.Regular,
            FontSize: LocalStyleValue.FontSize ?? BaseStyle.FontSize ?? 14.0f,
            Opacity: Opacity,
            Shadow: LocalStyleValue.Shadow ?? BaseStyle.Shadow ?? UiShadowSpec.None,
            TextAlignment: LocalStyleValue.TextAlignment ?? UiTextAlignment.Left,
            VerticalAlignment: LocalStyleValue.VerticalAlignment ?? UiVerticalAlignment.Center,
            TextOverflow: LocalStyleValue.TextOverflow ?? UiTextOverflow.Ellipsis,
            AccentColor: LocalStyleValue.AccentColor ?? Theme.ResolveColor("accent.primary", FallbackColors["accent.primary"]));
    }

    internal static UiBrush MultiplyBrushAlpha(UiBrush Brush, float Alpha)
    {
        if (Alpha >= 0.999f || Brush.Kind == UiBrushKind.None)
        {
            return Brush;
        }
        return Brush with
        {
            Color = Brush.Color.MultiplyAlpha(Alpha),
            EndColor = Brush.EndColor.MultiplyAlpha(Alpha),
        };
    }

    internal static void PaintPartBox(
        UiCanvasDrawList DrawList,
        UiRect Bounds,
        UiPartStyle? Part,
        UiBrush FallbackFill,
        UiColor FallbackBorderColor,
        float FallbackBorderThickness,
        float FallbackCornerRadius,
        float OpacityMultiplier,
        Func<string, (int TextureId, int Width, int Height)>? ResolveTexture = null)
    {
        if (Bounds.Width <= 0.0f || Bounds.Height <= 0.0f)
        {
            return;
        }
        var EffectiveOpacity = Math.Clamp(OpacityMultiplier * (Part?.Opacity ?? 1.0f), 0.0f, 1.0f);
        if (EffectiveOpacity <= 0.001f)
        {
            return;
        }
        var Radius = UiCornerRadius.All(MathF.Max(0.0f, Part?.CornerRadius ?? FallbackCornerRadius));
        var Fill = Part?.Background ?? FallbackFill;
        if (Fill.Kind != UiBrushKind.None)
        {
            DrawList.AddBrushFilled(Bounds, MultiplyBrushAlpha(Fill, EffectiveOpacity), Radius, ResolveTexture);
        }
        var BorderColor = Part?.BorderColor ?? FallbackBorderColor;
        var BorderThickness = Part?.BorderThickness ?? (Part?.BorderColor.HasValue == true && FallbackBorderThickness <= 0.0f ? 1.0f : FallbackBorderThickness);
        if (BorderThickness > 0.0f && BorderColor.A > 0)
        {
            DrawList.AddRoundedRectBorder(
                Bounds,
                new UiBorderSpec(BorderThickness, BorderColor.MultiplyAlpha(EffectiveOpacity)),
                Radius);
        }
    }

    internal static void PaintStyledBox(
        UiCanvasDrawList DrawList,
        UiRect Bounds,
        UiResolvedAppearance Appearance,
        Func<string, (int TextureId, int Width, int Height)>? ResolveTexture = null)
    {
        var Radius = UiCornerRadius.All(Appearance.CornerRadius);
        if (Appearance.Shadow.Color.A > 0)
        {
            DrawList.AddShadow(Bounds, Radius, Appearance.Shadow);
        }
        DrawList.AddBrushFilled(Bounds, Appearance.Background, Radius, ResolveTexture);
        if (Appearance.BorderThickness > 0.0f && Appearance.BorderColor.A > 0)
        {
            DrawList.AddRoundedRectBorder(
                Bounds,
                new UiBorderSpec(Appearance.BorderThickness, Appearance.BorderColor),
                Radius);
        }
    }

    private void DetachFromParent()
    {
        if (Parent is not null)
        {
            Parent.ChildList.Remove(this);
            Parent.InvalidateLayout();
            Parent = null;
        }
    }

    internal void AttachHostRecursive(UiHost? NewHost)
    {
        var PreviousHost = Host;
        Host = NewHost;
        if (NewHost is null && PreviousHost is not null)
        {
            PreviousHost.NotifyWidgetDetached(this);
            for (var I = AttachedBehaviors.Count - 1; I >= 0; I--)
            {
                AttachedBehaviors[I].DetachInternal();
            }
        }
        else if (NewHost is not null)
        {
            for (var I = 0; I < AttachedBehaviors.Count; I++)
            {
                if (!AttachedBehaviors[I].IsAttached)
                {
                    AttachedBehaviors[I].AttachInternal(this);
                }
            }
        }
        for (var I = 0; I < ChildList.Count; I++)
        {
            ChildList[I].AttachHostRecursive(NewHost);
        }
        if (NewHost is not null && !ReferenceEquals(AppliedThemeValue, NewHost.Theme))
        {
            ReapplyThemeSelf(NewHost.Theme);
        }
    }

    private static float? ResolveAxisForMeasure(UiAxisSize Axis, float Available)
    {
        if (Axis.Mode == UiSizeMode.Fixed)
        {
            return Axis.ClampResult(Axis.Value);
        }
        if (Axis.Mode == UiSizeMode.Percent)
        {
            return Axis.ClampResult(Available * MathF.Max(0.0f, Axis.Value));
        }
        return null;
    }

    private static UiRect ApplyAlignment(
        UiRect SlotRect,
        UiLayoutSlot Slot,
        UiSize DesiredWithMargin,
        bool WidthPreResolved,
        bool HeightPreResolved)
    {
        var DesiredW = MathF.Max(0.0f, DesiredWithMargin.Width - Slot.Margin.Horizontal);
        var DesiredH = MathF.Max(0.0f, DesiredWithMargin.Height - Slot.Margin.Vertical);

        float FinalW;
        if (Slot.Width.Mode == UiSizeMode.Fixed)
        {
            FinalW = Slot.Width.ClampResult(Slot.Width.Value);
        }
        else if (Slot.Width.Mode == UiSizeMode.Percent)
        {
            var TargetW = WidthPreResolved
                ? SlotRect.Width
                : SlotRect.Width * MathF.Max(0.0f, Slot.Width.Value);
            FinalW = Slot.Width.ClampResult(TargetW);
        }
        else if (Slot.Width.Mode == UiSizeMode.Fill || Slot.HorizontalAlignment == UiAlignment.Stretch)
        {
            FinalW = Slot.Width.ClampResult(SlotRect.Width);
        }
        else
        {
            FinalW = Slot.Width.ClampResult(MathF.Min(SlotRect.Width, DesiredW));
        }

        float FinalH;
        if (Slot.Height.Mode == UiSizeMode.Fixed)
        {
            FinalH = Slot.Height.ClampResult(Slot.Height.Value);
        }
        else if (Slot.Height.Mode == UiSizeMode.Percent)
        {
            var TargetH = HeightPreResolved
                ? SlotRect.Height
                : SlotRect.Height * MathF.Max(0.0f, Slot.Height.Value);
            FinalH = Slot.Height.ClampResult(TargetH);
        }
        else if (Slot.Height.Mode == UiSizeMode.Fill || Slot.VerticalAlignment == UiAlignment.Stretch)
        {
            FinalH = Slot.Height.ClampResult(SlotRect.Height);
        }
        else
        {
            FinalH = Slot.Height.ClampResult(MathF.Min(SlotRect.Height, DesiredH));
        }

        var X = Slot.HorizontalAlignment switch
        {
            UiAlignment.Center => SlotRect.X + (SlotRect.Width - FinalW) * 0.5f,
            UiAlignment.End => SlotRect.Right - FinalW,
            _ => SlotRect.X,
        };
        var Y = Slot.VerticalAlignment switch
        {
            UiAlignment.Center => SlotRect.Y + (SlotRect.Height - FinalH) * 0.5f,
            UiAlignment.End => SlotRect.Bottom - FinalH,
            _ => SlotRect.Y,
        };
        return new UiRect(X, Y, FinalW, FinalH);
    }

    private static UiBrush BlendBrush(UiBrush BaseBrush, UiBrush? TargetBrush, float T)
    {
        if (!TargetBrush.HasValue || TargetBrush.Value.Kind == UiBrushKind.None)
        {
            return BaseBrush;
        }
        var Target = TargetBrush.Value;
        if (BaseBrush.Kind == UiBrushKind.None)
        {
            return Target with
            {
                Color = Target.Color.MultiplyAlpha(T),
                EndColor = Target.EndColor.MultiplyAlpha(T),
            };
        }
        return BaseBrush with
        {
            Color = UiColorUtilities.Lerp(BaseBrush.Color, Target.Color, T),
            EndColor = UiColorUtilities.Lerp(BaseBrush.EndColor, Target.EndColor, T),
        };
    }

    private static float MoveToward(float Current, float Target, float MaxDelta)
    {
        if (MathF.Abs(Target - Current) <= MaxDelta)
        {
            return Target;
        }
        return Current + MathF.Sign(Target - Current) * MaxDelta;
    }
}
