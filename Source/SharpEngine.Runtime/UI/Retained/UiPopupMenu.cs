using System.Numerics;
using System.Text;
using System.Text.Json;

namespace SharpEngine.UI;

public sealed record UiPopupMenuItem(
    string Label,
    Action? OnInvoke = null,
    bool Enabled = true,
    bool IsSeparator = false,
    string? Shortcut = null,
    IReadOnlyList<UiPopupMenuItem>? Children = null,
    bool Checked = false,
    bool IsSectionHeader = false,
    string? Id = null,
    string? Action = null)
{
    public UiPopupMenuItem(
        string Label,
        Action? OnInvoke,
        bool Enabled,
        bool IsSeparator,
        string? Shortcut)
        : this(Label, OnInvoke, Enabled, IsSeparator, Shortcut, null, false, false, null, null)
    {
    }

    public UiPopupMenuItem(
        string Label,
        Action? OnInvoke,
        bool Enabled,
        bool IsSeparator,
        string? Shortcut,
        IReadOnlyList<UiPopupMenuItem>? Children,
        bool Checked,
        bool IsSectionHeader,
        string? Id)
        : this(Label, OnInvoke, Enabled, IsSeparator, Shortcut, Children, Checked, IsSectionHeader, Id, null)
    {
    }
}

public sealed class UiPopupMenuWidget : UiWidget
{
    private const float HorizontalPadding = 12.0f;
    private const float CheckGutterWidth = 16.0f;
    private const float SubmenuChevronWidth = 16.0f;
    private const float RowHeight = 26.0f;
    private const float SectionHeaderHeight = 22.0f;
    private const float SeparatorHeight = 9.0f;
    private const float OuterPadding = 4.0f;
    private const float MinMenuWidth = 236.0f;
    private const float MaxMenuWidth = 360.0f;
    private const float ShortcutGap = 20.0f;

    private readonly List<UiPopupMenuItem> ItemList = new();
    private readonly UiPopupMenuWidget? ParentMenu;
    private UiPopupMenuWidget? OpenSubmenuWidget;
    private int OpenSubmenuIndexValue = -1;
    private int HoveredIndex = -1;
    private int HighlightedIndex = -1;
    private bool DismissedNotified;

    public UiPopupMenuWidget(IReadOnlyList<UiPopupMenuItem> Items)
        : this(Items, null, "contextMenu")
    {
    }

    public UiPopupMenuWidget(IReadOnlyList<UiPopupMenuItem> Items, string? MenuId)
        : this(Items, null, string.IsNullOrEmpty(MenuId) ? "contextMenu" : MenuId)
    {
    }

    private UiPopupMenuWidget(
        IReadOnlyList<UiPopupMenuItem> Items,
        UiPopupMenuWidget? ParentMenu,
        string MenuId) : base("PopupMenu", "menu")
    {
        ArgumentNullException.ThrowIfNull(Items);
        this.ParentMenu = ParentMenu;
        var ResolvedId = string.IsNullOrEmpty(MenuId) ? "contextMenu" : MenuId;
        Id = ResolvedId;
        SemanticId = ResolvedId;
        Interactive = true;
        Focusable = true;
        Slot = new UiLayoutSlot
        {
            ClipContent = false,
        };
        for (var Index = 0; Index < Items.Count; Index++)
        {
            ItemList.Add(Items[Index]);
        }
    }

    public event Action? Dismissed;

    internal Action<int>? HorizontalNavigateRequested
    {
        get;
        set;
    }

    public IReadOnlyList<UiPopupMenuItem> Items
    {
        get
        {
            return ItemList;
        }
    }

    public UiPopupMenuWidget? OpenSubmenu
    {
        get
        {
            return OpenSubmenuWidget;
        }
    }

    public int OpenSubmenuIndex
    {
        get
        {
            return OpenSubmenuIndexValue;
        }
    }

    public static UiRect ClampPopupBounds(UiRect DesiredRect, UiRect ViewportBounds, float EdgeMargin = 2.0f)
    {
        if (ViewportBounds.Width <= 0.0f || ViewportBounds.Height <= 0.0f)
        {
            return DesiredRect;
        }
        var Margin = MathF.Max(0.0f, EdgeMargin);
        var MaxWidth = MathF.Max(1.0f, ViewportBounds.Width - Margin * 2.0f);
        var MaxHeight = MathF.Max(1.0f, ViewportBounds.Height - Margin * 2.0f);
        var ClampedW = MathF.Min(DesiredRect.Width, MaxWidth);
        var ClampedH = MathF.Min(DesiredRect.Height, MaxHeight);
        var MinX = ViewportBounds.X + Margin;
        var MinY = ViewportBounds.Y + Margin;
        var MaxX = MathF.Max(MinX, ViewportBounds.Right - Margin - ClampedW);
        var MaxY = MathF.Max(MinY, ViewportBounds.Bottom - Margin - ClampedH);
        var ClampedX = Math.Clamp(DesiredRect.X, MinX, MaxX);
        var ClampedY = Math.Clamp(DesiredRect.Y, MinY, MaxY);
        return new UiRect(ClampedX, ClampedY, ClampedW, ClampedH);
    }

    public void OpenSubmenuAt(int Index)
    {
        if (Index < 0 || Index >= ItemList.Count)
        {
            CloseSubmenu();
            return;
        }
        var Item = ItemList[Index];
        if (!HasSubmenu(Item) || !Item.Enabled)
        {
            CloseSubmenu();
            return;
        }
        if (OpenSubmenuIndexValue == Index && OpenSubmenuWidget is not null)
        {
            return;
        }

        CloseSubmenu();
        var SubId = !string.IsNullOrEmpty(Item.Id) ? Item.Id + "-submenu" : Id + "-submenu-" + Index;
        var ChildMenu = new UiPopupMenuWidget(Item.Children!, this, SubId);
        OpenSubmenuIndexValue = Index;
        OpenSubmenuWidget = ChildMenu;
        AddChild(ChildMenu);
        InvalidateLayout();
    }

    public void CloseSubmenu()
    {
        if (OpenSubmenuWidget is null)
        {
            OpenSubmenuIndexValue = -1;
            return;
        }
        var Closing = OpenSubmenuWidget;
        OpenSubmenuWidget = null;
        OpenSubmenuIndexValue = -1;
        Closing.CloseSubmenu();
        RemoveChild(Closing);
        InvalidateLayout();
    }

    public override UiWidget? HitTest(float X, float Y)
    {
        if (!Visible || !HitTestVisible)
        {
            return null;
        }
        if (OpenSubmenuWidget is not null)
        {
            var SubHit = OpenSubmenuWidget.HitTest(X, Y);
            if (SubHit is not null)
            {
                return SubHit;
            }
        }
        if (ArrangedBounds.Contains(X, Y))
        {
            return this;
        }
        return null;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        float SmSize;
        var FontSize = Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 12.0f;
        var HeaderFontSize = MathF.Max(10.0f, FontSize - 1.5f);
        var Widest = MinMenuWidth;
        var TotalH = OuterPadding * 2.0f;
        var ReserveCheck = HasAnyCheckedItem();
        var ReserveChevron = HasAnySubmenuItem();

        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            if (Item.IsSeparator)
            {
                TotalH += SeparatorHeight;
                continue;
            }
            if (Item.IsSectionHeader)
            {
                TotalH += SectionHeaderHeight;
                var HeaderSize = UiFontEngine.Shared.MeasureText(Item.Label, UiFontRole.Bold, HeaderFontSize);
                var HeaderWidth = HorizontalPadding * 2.0f + HeaderSize.Width;
                if (HeaderWidth > Widest)
                {
                    Widest = HeaderWidth;
                }
                continue;
            }

            TotalH += RowHeight;
            var LabelSize = UiFontEngine.Shared.MeasureText(Item.Label, UiFontRole.Regular, FontSize);
            var Width = HorizontalPadding * 2.0f + LabelSize.Width;
            if (ReserveCheck)
            {
                Width += CheckGutterWidth;
            }
            if (ReserveChevron)
            {
                Width += SubmenuChevronWidth;
            }
            if (!string.IsNullOrEmpty(Item.Shortcut))
            {
                var KeySize = UiFontEngine.Shared.MeasureText(Item.Shortcut, UiFontRole.Regular, FontSize);
                Width += ShortcutGap + KeySize.Width;
            }
            if (Width > Widest)
            {
                Widest = Width;
            }
        }

        var FinalW = Math.Clamp(Widest, MinMenuWidth, MaxMenuWidth);
        return new UiSize(FinalW, MathF.Max(RowHeight + OuterPadding * 2.0f, TotalH));
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var ViewportRect = ResolveViewportBounds(Bounds, ChildClip);
        var ClampedSelf = ClampPopupBounds(Bounds, ViewportRect, 0.0f);
        ArrangedBounds = ClampedSelf;
        var UnionClip = ClampedSelf.Intersect(ViewportRect);

        if (OpenSubmenuWidget is not null &&
            OpenSubmenuIndexValue >= 0 &&
            OpenSubmenuIndexValue < ItemList.Count)
        {
            var SubDesired = OpenSubmenuWidget.Measure(new UiSize(ViewportRect.Width, ViewportRect.Height));
            var RowRect = ComputeItemRowRect(OpenSubmenuIndexValue);
            var SubX = ClampedSelf.Right - 2.0f;
            if (SubX + SubDesired.Width > ViewportRect.Right)
            {
                SubX = ClampedSelf.X - SubDesired.Width + 2.0f;
            }
            var SubY = RowRect.Y - OuterPadding;
            var SubRect = ClampPopupBounds(
                new UiRect(SubX, SubY, SubDesired.Width, SubDesired.Height),
                ViewportRect,
                2.0f);
            OpenSubmenuWidget.Arrange(SubRect, ViewportRect);
            UnionClip = UnionRects(UnionClip, OpenSubmenuWidget.ClipBounds);
        }

        ClipBounds = UnionClip;
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Bg = Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var Border = Theme.ResolveColor("border.subtle", Fallback["border.subtle"]);
        var HoverBg = Theme.ResolveColor("bg.hover", Fallback["bg.hover"]);
        var Accent = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]);
        var TextPrimary = Theme.ResolveColor("text.primary", Fallback["text.primary"]);
        var TextMuted = Theme.ResolveColor("text.muted", Fallback["text.muted"]);
        var ShadowColor = Theme.ResolveColor("shadow.card", new UiColor(0, 0, 0, 150));
        float SmSize;
        var FontSize = Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 12.0f;
        var HeaderFontSize = MathF.Max(10.0f, FontSize - 1.5f);
        var Radius = UiCornerRadius.All(6.0f);
        var ReserveCheck = HasAnyCheckedItem();
        var ReserveChevron = HasAnySubmenuItem();

        DrawList.AddShadow(ArrangedBounds, Radius, new UiShadowSpec(0.0f, 6.0f, 16.0f, ShadowColor));
        DrawList.AddRoundedRectFilled(ArrangedBounds, Bg, Radius);
        DrawList.AddRoundedRectBorder(ArrangedBounds, new UiBorderSpec(1.0f, Border), Radius);

        var InnerLeft = ArrangedBounds.X + OuterPadding;
        var InnerW = MathF.Max(1.0f, ArrangedBounds.Width - OuterPadding * 2.0f);
        var Y = ArrangedBounds.Y + OuterPadding;

        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            if (Item.IsSeparator)
            {
                var LineY = Y + SeparatorHeight * 0.5f;
                DrawList.AddLine(
                    new Vector2(InnerLeft + 6.0f, LineY),
                    new Vector2(InnerLeft + InnerW - 6.0f, LineY),
                    Border.MultiplyAlpha(0.75f),
                    1.0f);
                Y += SeparatorHeight;
                continue;
            }

            if (Item.IsSectionHeader)
            {
                if (Index > 0 && !ItemList[Index - 1].IsSeparator)
                {
                    DrawList.AddLine(
                        new Vector2(InnerLeft + 6.0f, Y + 1.0f),
                        new Vector2(InnerLeft + InnerW - 6.0f, Y + 1.0f),
                        Border.MultiplyAlpha(0.55f),
                        1.0f);
                }
                var HeaderRect = new UiRect(
                    InnerLeft + HorizontalPadding,
                    Y,
                    MathF.Max(1.0f, InnerW - HorizontalPadding * 2.0f),
                    SectionHeaderHeight);
                DrawList.AddText(
                    HeaderRect,
                    Item.Label,
                    UiFontRole.Bold,
                    HeaderFontSize,
                    TextMuted,
                    UiTextAlignment.Left,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Ellipsis);
                Y += SectionHeaderHeight;
                continue;
            }

            var RowRect = new UiRect(InnerLeft, Y, InnerW, RowHeight);
            var ActiveIndex = HoveredIndex >= 0
                ? HoveredIndex
                : (OpenSubmenuIndexValue >= 0 ? OpenSubmenuIndexValue : HighlightedIndex);
            if (Index == ActiveIndex && Item.Enabled)
            {
                DrawList.AddRoundedRectFilled(RowRect, HoverBg, UiCornerRadius.All(4.0f));
            }

            var LeftInset = HorizontalPadding + (ReserveCheck ? CheckGutterWidth : 0.0f);
            var RightInset = HorizontalPadding + (ReserveChevron ? SubmenuChevronWidth : 0.0f);
            var TextRect = new UiRect(
                RowRect.X + LeftInset,
                RowRect.Y,
                MathF.Max(1.0f, RowRect.Width - LeftInset - RightInset),
                RowRect.Height);
            var Ink = Item.Enabled ? TextPrimary : TextMuted;

            if (Item.Checked)
            {
                var CheckColor = Item.Enabled ? Accent : TextMuted;
                var CheckX = RowRect.X + HorizontalPadding + 1.0f;
                var CheckCy = RowRect.Y + RowRect.Height * 0.5f;
                DrawList.AddLine(
                    new Vector2(CheckX, CheckCy),
                    new Vector2(CheckX + 3.5f, CheckCy + 3.5f),
                    CheckColor,
                    1.6f);
                DrawList.AddLine(
                    new Vector2(CheckX + 3.5f, CheckCy + 3.5f),
                    new Vector2(CheckX + 9.5f, CheckCy - 3.5f),
                    CheckColor,
                    1.6f);
            }

            DrawList.AddText(
                TextRect,
                Item.Label,
                UiFontRole.Regular,
                FontSize,
                Ink,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);

            if (!string.IsNullOrEmpty(Item.Shortcut) && !HasSubmenu(Item))
            {
                DrawList.AddText(
                    TextRect,
                    Item.Shortcut,
                    UiFontRole.Regular,
                    FontSize,
                    TextMuted,
                    UiTextAlignment.Right,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
            }

            if (HasSubmenu(Item))
            {
                var ChevronX = RowRect.Right - HorizontalPadding - 5.0f;
                var ChevronCy = RowRect.Y + RowRect.Height * 0.5f;
                var ChevronColor = Item.Enabled ? TextMuted : TextMuted.MultiplyAlpha(0.55f);
                DrawList.AddLine(
                    new Vector2(ChevronX - 2.5f, ChevronCy - 3.5f),
                    new Vector2(ChevronX + 2.0f, ChevronCy),
                    ChevronColor,
                    1.4f);
                DrawList.AddLine(
                    new Vector2(ChevronX + 2.0f, ChevronCy),
                    new Vector2(ChevronX - 2.5f, ChevronCy + 3.5f),
                    ChevronColor,
                    1.4f);
            }

            Y += RowHeight;
        }
    }

    internal protected override void OnHoverChanged(bool IsHoveredState)
    {
        if (!IsHoveredState && HoveredIndex >= 0)
        {
            HoveredIndex = -1;
            InvalidatePaint();
        }
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        var Next = HitTestItemIndex(Y);
        var EffectiveHover = Next >= 0 && Next < ItemList.Count && ItemList[Next].Enabled ? Next : -1;
        if (EffectiveHover != HoveredIndex)
        {
            HoveredIndex = EffectiveHover;
            if (EffectiveHover >= 0)
            {
                HighlightedIndex = EffectiveHover;
                var Item = ItemList[EffectiveHover];
                if (HasSubmenu(Item) && Item.Enabled)
                {
                    OpenSubmenuAt(EffectiveHover);
                }
                else
                {
                    CloseSubmenu();
                }
            }
            InvalidatePaint();
        }
        return true;
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1)
        {
            return false;
        }
        var Index = HitTestItemIndex(Y);
        var EffectiveIndex = Index >= 0 && Index < ItemList.Count && ItemList[Index].Enabled ? Index : -1;
        HoveredIndex = EffectiveIndex;
        if (EffectiveIndex >= 0)
        {
            HighlightedIndex = EffectiveIndex;
            var Item = ItemList[EffectiveIndex];
            if (HasSubmenu(Item) && Item.Enabled)
            {
                OpenSubmenuAt(EffectiveIndex);
            }
            else
            {
                CloseSubmenu();
            }
        }
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1)
        {
            return false;
        }
        var Index = HitTestItemIndex(Y);
        if (Index >= 0 && Index < ItemList.Count)
        {
            InvokeAtIndex(Index);
            return true;
        }
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (KeyCode == 0x1B)
        {
            if (ParentMenu is not null)
            {
                var ParentRef = ParentMenu;
                var HostRef = Host;
                ParentRef.CloseSubmenu();
                HostRef?.Focus(ParentRef);
            }
            else
            {
                DismissPopupTree();
            }
            return true;
        }
        if (KeyCode == 0x26)
        {
            MoveSelection(-1);
            return true;
        }
        if (KeyCode == 0x28)
        {
            MoveSelection(1);
            return true;
        }
        if (KeyCode == 0x27)
        {
            var TargetIndex = HighlightedIndex >= 0 ? HighlightedIndex : HoveredIndex;
            if (TargetIndex >= 0 && TargetIndex < ItemList.Count)
            {
                var Item = ItemList[TargetIndex];
                if (HasSubmenu(Item) && Item.Enabled)
                {
                    OpenSubmenuAt(TargetIndex);
                    if (OpenSubmenuWidget is not null)
                    {
                        OpenSubmenuWidget.SelectFirstEnabled();
                        Host?.Focus(OpenSubmenuWidget);
                    }
                    return true;
                }
            }
            var Root = GetRootMenu();
            if (Root.HorizontalNavigateRequested is not null)
            {
                Root.HorizontalNavigateRequested.Invoke(1);
                return true;
            }
            return false;
        }
        if (KeyCode == 0x25)
        {
            if (ParentMenu is not null)
            {
                var ParentRef = ParentMenu;
                var HostRef = Host;
                ParentRef.CloseSubmenu();
                HostRef?.Focus(ParentRef);
                return true;
            }
            var Root = GetRootMenu();
            if (Root.HorizontalNavigateRequested is not null)
            {
                Root.HorizontalNavigateRequested.Invoke(-1);
                return true;
            }
            return false;
        }
        if (KeyCode == 0x0D)
        {
            var TargetIndex = HighlightedIndex >= 0 ? HighlightedIndex : HoveredIndex;
            if (TargetIndex >= 0 && TargetIndex < ItemList.Count)
            {
                var Item = ItemList[TargetIndex];
                if (HasSubmenu(Item) && Item.Enabled)
                {
                    OpenSubmenuAt(TargetIndex);
                    if (OpenSubmenuWidget is not null)
                    {
                        OpenSubmenuWidget.SelectFirstEnabled();
                        Host?.Focus(OpenSubmenuWidget);
                    }
                }
                else
                {
                    InvokeAtIndex(TargetIndex);
                }
            }
            else
            {
                DismissPopupTree();
            }
            return true;
        }
        return false;
    }

    internal override void AppendSemanticChildren(StringBuilder Builder, string HostId, float Scale, ref bool NeedComma)
    {
        if (!Visible || ArrangedBounds.Width <= 0.0f || ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        var ParentSnapshotId = string.IsNullOrEmpty(AssignedSnapshotId) ? null : AssignedSnapshotId;
        var InnerLeft = ArrangedBounds.X + OuterPadding;
        var InnerW = MathF.Max(1.0f, ArrangedBounds.Width - OuterPadding * 2.0f);
        var Y = ArrangedBounds.Y + OuterPadding;

        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            var Height = GetItemHeight(Item);
            if (Item.IsSeparator)
            {
                Y += Height;
                continue;
            }
            var ItemId = ResolveItemElementId(Index, Item);
            if (!string.IsNullOrEmpty(ItemId))
            {
                var RowRect = new UiRect(InnerLeft, Y, InnerW, Height);
                var RowClip = RowRect.Intersect(ArrangedBounds);
                if (RowClip.Width > 0.0f && RowClip.Height > 0.0f)
                {
                    if (NeedComma)
                    {
                        Builder.Append(',');
                    }
                    var ElementIdValue = $"host/{HostId}/id/{ItemId}";
                    var ScaledBounds = new UiRect(
                        RowRect.X * Scale,
                        RowRect.Y * Scale,
                        RowRect.Width * Scale,
                        RowRect.Height * Scale);
                    var ScaledClip = new UiRect(
                        RowClip.X * Scale,
                        RowClip.Y * Scale,
                        RowClip.Width * Scale,
                        RowClip.Height * Scale);
                    var InteractiveItem = !Item.IsSectionHeader;
                    var ItemEnabled = Enabled && Item.Enabled && InteractiveItem;
                    var ItemExpanded = HasSubmenu(Item) && OpenSubmenuIndexValue == Index;
                    var ItemHovered = ItemEnabled && HoveredIndex == Index;
                    var ItemSelected = ItemEnabled && HighlightedIndex == Index;
                    var RoleName = Item.IsSectionHeader ? "text" : "menuitem";

                    Builder.Append("{\"elementId\":").Append(JsonSerializer.Serialize(ElementIdValue));
                    Builder.Append(",\"parentId\":").Append(ParentSnapshotId is null ? "null" : JsonSerializer.Serialize(ParentSnapshotId));
                    Builder.Append(",\"role\":").Append(JsonSerializer.Serialize(RoleName));
                    Builder.Append(",\"semanticId\":").Append(JsonSerializer.Serialize(ItemId));
                    Builder.Append(",\"bounds\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.X))
                           .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Y))
                           .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Width))
                           .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Height)).Append('}');
                    Builder.Append(",\"clip\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledClip.X))
                           .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Y))
                           .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Width))
                           .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Height)).Append('}');
                    Builder.Append(",\"visible\":true");
                    Builder.Append(",\"enabled\":").Append(ItemEnabled ? "true" : "false");
                    Builder.Append(",\"focusable\":").Append(ItemEnabled ? "true" : "false");
                    Builder.Append(",\"focused\":false");
                    Builder.Append(",\"hovered\":").Append(ItemHovered ? "true" : "false");
                    Builder.Append(",\"selected\":").Append(ItemSelected ? "true" : "false");
                    Builder.Append(",\"checked\":").Append(Item.Checked ? "true" : "false");
                    Builder.Append(",\"expanded\":").Append(ItemExpanded ? "true" : "false");
                    Builder.Append(",\"zOrder\":").Append(Slot.ZOrder);
                    Builder.Append(",\"hitTarget\":").Append(ItemEnabled ? "true" : "false");
                    Builder.Append(",\"text\":").Append(string.IsNullOrEmpty(Item.Label) ? "null" : JsonSerializer.Serialize(Item.Label));
                    Builder.Append(",\"value\":null");
                    Builder.Append(",\"actions\":[");
                    if (ItemEnabled && !string.IsNullOrEmpty(Item.Action))
                    {
                        Builder.Append(JsonSerializer.Serialize(Item.Action));
                    }
                    Builder.Append("],\"children\":[]}");
                    NeedComma = true;
                }
            }
            Y += Height;
        }
    }

    internal override string? ResolveSemanticTargetId(string HostId, float LogicalX, float LogicalY)
    {
        if (!Visible)
        {
            return null;
        }
        if (OpenSubmenuWidget is not null)
        {
            var SubTarget = OpenSubmenuWidget.ResolveSemanticTargetId(HostId, LogicalX, LogicalY);
            if (!string.IsNullOrEmpty(SubTarget))
            {
                return SubTarget;
            }
        }
        if (!ArrangedBounds.Contains(LogicalX, LogicalY))
        {
            return null;
        }
        var Index = HitTestItemIndex(LogicalY);
        if (Index >= 0 && Index < ItemList.Count)
        {
            var Item = ItemList[Index];
            var ItemId = ResolveItemElementId(Index, Item);
            if (!string.IsNullOrEmpty(ItemId))
            {
                return $"host/{HostId}/id/{ItemId}";
            }
        }
        return null;
    }

    internal void NotifyDismissedFromHost()
    {
        var Root = GetRootMenu();
        if (Root.DismissedNotified)
        {
            return;
        }
        Root.DismissedNotified = true;
        Root.CloseSubmenu();
        Root.Dismissed?.Invoke();
    }

    private string? ResolveItemElementId(int Index, UiPopupMenuItem Item)
    {
        if (!string.IsNullOrEmpty(Item.Id))
        {
            return Item.Id;
        }
        if (!string.IsNullOrEmpty(Item.Action))
        {
            return Id + "-item-" + Index;
        }
        return null;
    }

    private void SelectFirstEnabled()
    {
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Candidate = ItemList[Index];
            if (IsInteractiveItem(Candidate))
            {
                HighlightedIndex = Index;
                HoveredIndex = -1;
                InvalidatePaint();
                return;
            }
        }
    }

    private int HitTestItemIndex(float LogicalY)
    {
        var Y = ArrangedBounds.Y + OuterPadding;
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            var Height = GetItemHeight(Item);
            if (!Item.IsSeparator && !Item.IsSectionHeader && LogicalY >= Y && LogicalY < Y + Height)
            {
                return Index;
            }
            Y += Height;
        }
        return -1;
    }

    private UiRect ComputeItemRowRect(int TargetIndex)
    {
        var InnerLeft = ArrangedBounds.X + OuterPadding;
        var InnerW = MathF.Max(1.0f, ArrangedBounds.Width - OuterPadding * 2.0f);
        var Y = ArrangedBounds.Y + OuterPadding;
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Height = GetItemHeight(ItemList[Index]);
            if (Index == TargetIndex)
            {
                return new UiRect(InnerLeft, Y, InnerW, Height);
            }
            Y += Height;
        }
        return new UiRect(InnerLeft, ArrangedBounds.Y + OuterPadding, InnerW, RowHeight);
    }

    private void MoveSelection(int Delta)
    {
        if (ItemList.Count == 0)
        {
            return;
        }
        var Start = HighlightedIndex >= 0 ? HighlightedIndex : (Delta > 0 ? -1 : 0);
        for (var Step = 0; Step < ItemList.Count; Step++)
        {
            Start = (Start + Delta + ItemList.Count) % ItemList.Count;
            var Candidate = ItemList[Start];
            if (IsInteractiveItem(Candidate))
            {
                HighlightedIndex = Start;
                HoveredIndex = -1;
                CloseSubmenu();
                InvalidatePaint();
                return;
            }
        }
    }

    private void InvokeAtIndex(int Index)
    {
        var Item = ItemList[Index];
        if (!IsInteractiveItem(Item))
        {
            return;
        }
        if (HasSubmenu(Item))
        {
            OpenSubmenuAt(Index);
            return;
        }
        DismissPopupTree();
        Item.OnInvoke?.Invoke();
    }

    private void DismissPopupTree()
    {
        var Root = GetRootMenu();
        var TargetHost = Root.Host;
        Root.CloseSubmenu();
        if (TargetHost is not null && ReferenceEquals(TargetHost.ActivePopup, Root))
        {
            TargetHost.ClosePopup();
        }
        Root.NotifyDismissedFromHost();
    }

    private UiPopupMenuWidget GetRootMenu()
    {
        var Current = this;
        while (Current.ParentMenu is not null)
        {
            Current = Current.ParentMenu;
        }
        return Current;
    }

    private UiRect ResolveViewportBounds(UiRect Bounds, UiRect ChildClip)
    {
        if (ChildClip.Width > 0.0f && ChildClip.Height > 0.0f)
        {
            return ChildClip;
        }
        if (Host is not null && Host.ViewportWidth > 0.0f && Host.ViewportHeight > 0.0f)
        {
            var Scale = MathF.Max(0.01f, Host.EffectiveScale);
            return new UiRect(0.0f, 0.0f, Host.ViewportWidth / Scale, Host.ViewportHeight / Scale);
        }
        return Bounds;
    }

    private bool HasAnyCheckedItem()
    {
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            if (!Item.IsSeparator && !Item.IsSectionHeader && Item.Checked)
            {
                return true;
            }
        }
        return false;
    }

    private bool HasAnySubmenuItem()
    {
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            if (HasSubmenu(ItemList[Index]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasSubmenu(UiPopupMenuItem Item)
    {
        return !Item.IsSeparator && !Item.IsSectionHeader && Item.Children is not null && Item.Children.Count > 0;
    }

    private static bool IsInteractiveItem(UiPopupMenuItem Item)
    {
        return !Item.IsSeparator && !Item.IsSectionHeader && Item.Enabled;
    }

    private static float GetItemHeight(UiPopupMenuItem Item)
    {
        if (Item.IsSeparator)
        {
            return SeparatorHeight;
        }
        if (Item.IsSectionHeader)
        {
            return SectionHeaderHeight;
        }
        return RowHeight;
    }

    private static UiRect UnionRects(UiRect A, UiRect B)
    {
        if (A.Width <= 0.0f || A.Height <= 0.0f)
        {
            return B;
        }
        if (B.Width <= 0.0f || B.Height <= 0.0f)
        {
            return A;
        }
        var Left = MathF.Min(A.X, B.X);
        var Top = MathF.Min(A.Y, B.Y);
        var Right = MathF.Max(A.Right, B.Right);
        var Bottom = MathF.Max(A.Bottom, B.Bottom);
        return new UiRect(Left, Top, MathF.Max(0.0f, Right - Left), MathF.Max(0.0f, Bottom - Top));
    }
}
