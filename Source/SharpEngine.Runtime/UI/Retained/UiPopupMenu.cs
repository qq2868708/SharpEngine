namespace SharpEngine.UI;

public sealed record UiPopupMenuItem(
    string Label,
    Action? OnInvoke = null,
    bool Enabled = true,
    bool IsSeparator = false,
    string? Shortcut = null);

public sealed class UiPopupMenuWidget : UiWidget
{
    private const float HorizontalPadding = 12.0f;
    private const float RowHeight = 26.0f;
    private const float SeparatorHeight = 9.0f;
    private const float OuterPadding = 4.0f;
    private const float MinMenuWidth = 176.0f;
    private const float MaxMenuWidth = 360.0f;
    private const float ShortcutGap = 20.0f;

    private readonly List<UiPopupMenuItem> ItemList = new();
    private int HoveredIndex = -1;
    private int HighlightedIndex = -1;

    public UiPopupMenuWidget(IReadOnlyList<UiPopupMenuItem> Items) : base("PopupMenu", "menu")
    {
        ArgumentNullException.ThrowIfNull(Items);
        Id = "__context-menu";
        Interactive = true;
        Focusable = true;
        Slot = new UiLayoutSlot
        {
            ClipContent = true,
        };
        for (var Index = 0; Index < Items.Count; Index++)
        {
            ItemList.Add(Items[Index]);
        }
    }

    public IReadOnlyList<UiPopupMenuItem> Items
    {
        get
        {
            return ItemList;
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var FontSize = Theme.FontSizes.TryGetValue("sm", out var SmSize) ? SmSize : 12.0f;
        var Widest = MinMenuWidth;
        var TotalH = OuterPadding * 2.0f;

        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            if (Item.IsSeparator)
            {
                TotalH += SeparatorHeight;
                continue;
            }
            TotalH += RowHeight;
            var LabelSize = UiFontEngine.Shared.MeasureText(Item.Label, UiFontRole.Regular, FontSize);
            var Width = HorizontalPadding * 2.0f + LabelSize.Width;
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

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Bg = Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var Border = Theme.ResolveColor("border.subtle", Fallback["border.subtle"]);
        var HoverBg = Theme.ResolveColor("bg.hover", Fallback["bg.hover"]);
        var TextPrimary = Theme.ResolveColor("text.primary", Fallback["text.primary"]);
        var TextMuted = Theme.ResolveColor("text.muted", Fallback["text.muted"]);
        var ShadowColor = Theme.ResolveColor("shadow.card", new UiColor(0, 0, 0, 150));
        float SmSize;
        var FontSize = Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 12.0f;
        var Radius = UiCornerRadius.All(6.0f);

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
                    new System.Numerics.Vector2(InnerLeft + 6.0f, LineY),
                    new System.Numerics.Vector2(InnerLeft + InnerW - 6.0f, LineY),
                    Border.MultiplyAlpha(0.75f),
                    1.0f);
                Y += SeparatorHeight;
                continue;
            }

            var RowRect = new UiRect(InnerLeft, Y, InnerW, RowHeight);
            var ActiveIndex = HoveredIndex >= 0 ? HoveredIndex : HighlightedIndex;
            if (Index == ActiveIndex && Item.Enabled)
            {
                DrawList.AddRoundedRectFilled(RowRect, HoverBg, UiCornerRadius.All(4.0f));
            }

            var TextRect = new UiRect(
                RowRect.X + HorizontalPadding,
                RowRect.Y,
                MathF.Max(1.0f, RowRect.Width - HorizontalPadding * 2.0f),
                RowRect.Height);
            var Ink = Item.Enabled ? TextPrimary : TextMuted;
            DrawList.AddText(
                TextRect,
                Item.Label,
                UiFontRole.Regular,
                FontSize,
                Ink,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);

            if (!string.IsNullOrEmpty(Item.Shortcut))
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
        if (Next != HoveredIndex)
        {
            HoveredIndex = Next;
            if (Next >= 0)
            {
                HighlightedIndex = Next;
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
        HoveredIndex = Index;
        if (Index >= 0)
        {
            HighlightedIndex = Index;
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
            Host?.ClosePopup();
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
        if (KeyCode == 0x0D)
        {
            var TargetIndex = HighlightedIndex >= 0 ? HighlightedIndex : HoveredIndex;
            if (TargetIndex >= 0 && TargetIndex < ItemList.Count)
            {
                InvokeAtIndex(TargetIndex);
            }
            else
            {
                Host?.ClosePopup();
            }
            return true;
        }
        return false;
    }

    private int HitTestItemIndex(float LogicalY)
    {
        var Y = ArrangedBounds.Y + OuterPadding;
        for (var Index = 0; Index < ItemList.Count; Index++)
        {
            var Item = ItemList[Index];
            var H = Item.IsSeparator ? SeparatorHeight : RowHeight;
            if (!Item.IsSeparator && LogicalY >= Y && LogicalY < Y + H)
            {
                return Index;
            }
            Y += H;
        }
        return -1;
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
            if (!Candidate.IsSeparator && Candidate.Enabled)
            {
                HighlightedIndex = Start;
                HoveredIndex = -1;
                InvalidatePaint();
                return;
            }
        }
    }

    private void InvokeAtIndex(int Index)
    {
        var Item = ItemList[Index];
        if (Item.IsSeparator || !Item.Enabled)
        {
            return;
        }
        var TargetHost = Host;
        TargetHost?.ClosePopup();
        Item.OnInvoke?.Invoke();
    }
}
