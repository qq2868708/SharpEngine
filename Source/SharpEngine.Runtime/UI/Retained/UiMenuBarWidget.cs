using System.Text;
using System.Text.Json;

namespace SharpEngine.UI;

public sealed record UiMenuBarEntry(
    string Id,
    string Label,
    Func<IReadOnlyList<UiPopupMenuItem>> ItemsProvider,
    bool Enabled = true,
    string? ItemId = null,
    string? PopupId = null)
{
    public UiMenuBarEntry(
        string Id,
        string Label,
        Func<IReadOnlyList<UiPopupMenuItem>> ItemsProvider,
        bool Enabled)
        : this(Id, Label, ItemsProvider, Enabled, null, null)
    {
    }

    public UiMenuBarEntry(
        string Id,
        string Label,
        IReadOnlyList<UiPopupMenuItem> Items,
        bool Enabled)
        : this(Id, Label, () => Items, Enabled, null, null)
    {
    }

    public UiMenuBarEntry(
        string Id,
        string Label,
        IReadOnlyList<UiPopupMenuItem> Items,
        bool Enabled = true,
        string? ItemId = null,
        string? PopupId = null)
        : this(Id, Label, () => Items, Enabled, ItemId, PopupId)
    {
    }
}

public sealed class UiMenuBarWidget : UiWidget
{
    private const float ItemHorizontalPadding = 10.0f;
    private const float ItemHeight = 26.0f;

    private readonly List<UiMenuBarEntry> EntryList = new();
    private readonly List<MenuBarItemWidget> ItemWidgets = new();
    private readonly HorizontalStackWidget ItemsRow;
    private UiPopupMenuWidget? ActiveDropdown;
    private Action? ActiveDropdownDismissHandler;
    private int OpenMenuIndexValue = -1;
    private int SuppressNextOpenIndex = -1;

    public UiMenuBarWidget() : base("MenuBar", "menubar")
    {
        Id = "topMenus";
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Auto,
            Height = UiAxisSize.Fixed(ItemHeight),
            VerticalAlignment = UiAlignment.Center,
        };

        ItemsRow = new HorizontalStackWidget
        {
            Gap = 2.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            },
        };
        AddChild(ItemsRow);
    }

    public event Action<string?>? ActiveMenuChanged;

    public IReadOnlyList<UiMenuBarEntry> Entries
    {
        get
        {
            return EntryList;
        }
    }

    public int OpenMenuIndex
    {
        get
        {
            SyncClosedPopupState();
            return OpenMenuIndexValue;
        }
    }

    public bool IsMenuOpen
    {
        get
        {
            return OpenMenuIndex >= 0;
        }
    }

    public void SetEntries(IReadOnlyList<UiMenuBarEntry> NewEntries)
    {
        ArgumentNullException.ThrowIfNull(NewEntries);
        CloseMenu();
        EntryList.Clear();
        ItemWidgets.Clear();
        ItemsRow.ClearChildren();

        for (var Index = 0; Index < NewEntries.Count; Index++)
        {
            var Entry = NewEntries[Index];
            EntryList.Add(Entry);
            var ItemWidget = new MenuBarItemWidget(this, Index, Entry);
            ItemWidgets.Add(ItemWidget);
            ItemsRow.AddChild(ItemWidget);
        }
        InvalidateLayout();
    }

    public void OpenMenu(string EntryId)
    {
        if (string.IsNullOrEmpty(EntryId))
        {
            CloseMenu();
            return;
        }
        for (var Index = 0; Index < EntryList.Count; Index++)
        {
            if (string.Equals(EntryList[Index].Id, EntryId, StringComparison.Ordinal))
            {
                OpenMenu(Index);
                return;
            }
        }
    }

    public void OpenMenu(int Index)
    {
        if (Index < 0 || Index >= EntryList.Count)
        {
            CloseMenu();
            return;
        }
        var Entry = EntryList[Index];
        if (!Entry.Enabled)
        {
            return;
        }
        var TargetHost = Host;
        if (TargetHost is null)
        {
            return;
        }

        var Items = Entry.ItemsProvider();
        if (Items is null || Items.Count == 0)
        {
            CloseMenu();
            return;
        }

        var PreviousDropdown = ActiveDropdown;
        var PreviousHandler = ActiveDropdownDismissHandler;
        if (PreviousDropdown is not null && PreviousHandler is not null)
        {
            PreviousDropdown.Dismissed -= PreviousHandler;
        }
        ActiveDropdownDismissHandler = null;
        SuppressNextOpenIndex = -1;

        var PopupId = !string.IsNullOrEmpty(Entry.PopupId) ? Entry.PopupId : "menu-popup-" + Entry.Id;
        var Dropdown = new UiPopupMenuWidget(Items, PopupId)
        {
            HorizontalNavigateRequested = SwitchRelative,
        };
        Action DismissHandler = () => HandleDropdownDismissed(Dropdown);
        Dropdown.Dismissed += DismissHandler;

        var AnchorWidget = ItemWidgets[Index];
        ActiveDropdown = Dropdown;
        ActiveDropdownDismissHandler = DismissHandler;
        OpenMenuIndexValue = Index;
        UpdateItemExpandedStates();

        TargetHost.OpenPopup(Dropdown, AnchorWidget.ArrangedBounds);
        TargetHost.Focus(Dropdown);
        ActiveMenuChanged?.Invoke(Entry.Id);
        InvalidatePaint();
    }

    public void CloseMenu()
    {
        var WasOpen = OpenMenuIndexValue >= 0 || ActiveDropdown is not null;
        var ClosingDropdown = ActiveDropdown;
        var ClosingHandler = ActiveDropdownDismissHandler;
        ActiveDropdown = null;
        ActiveDropdownDismissHandler = null;
        OpenMenuIndexValue = -1;
        SuppressNextOpenIndex = -1;
        UpdateItemExpandedStates();

        if (ClosingDropdown is not null)
        {
            if (ClosingHandler is not null)
            {
                ClosingDropdown.Dismissed -= ClosingHandler;
            }
            if (ReferenceEquals(Host?.ActivePopup, ClosingDropdown))
            {
                Host?.ClosePopup();
            }
        }
        if (WasOpen)
        {
            ActiveMenuChanged?.Invoke(null);
            InvalidatePaint();
        }
    }

    internal void HandleItemPointerDown(int Index)
    {
        if (Index < 0 || Index >= EntryList.Count || !EntryList[Index].Enabled)
        {
            return;
        }
        // UiHost closes any open popup on PointerDown outside the popup before calling OnPointerDown.
        // If this item was the currently open menu, toggle it closed instead of immediately reopening.
        if (SuppressNextOpenIndex == Index)
        {
            SuppressNextOpenIndex = -1;
            return;
        }
        SuppressNextOpenIndex = -1;
        if (OpenMenuIndexValue == Index)
        {
            CloseMenu();
            return;
        }
        OpenMenu(Index);
    }

    internal void HandleItemHoverEntered(int Index)
    {
        SyncClosedPopupState();
        if (OpenMenuIndexValue >= 0 && OpenMenuIndexValue != Index &&
            Index >= 0 && Index < EntryList.Count && EntryList[Index].Enabled)
        {
            OpenMenu(Index);
        }
    }

    internal bool HandleItemKeyDown(int Index, uint KeyCode)
    {
        if (KeyCode == 0x1B)
        {
            if (IsMenuOpen)
            {
                CloseMenu();
                return true;
            }
            return false;
        }
        if (KeyCode == 0x25)
        {
            FocusRelative(Index, -1);
            return true;
        }
        if (KeyCode == 0x27)
        {
            FocusRelative(Index, 1);
            return true;
        }
        if (KeyCode is 0x0D or 0x20 or 0x28)
        {
            OpenMenu(Index);
            return true;
        }
        return false;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return ItemsRow.Measure(Available);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        ItemsRow.Arrange(Bounds, ChildClip);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        SyncClosedPopupState();
    }

    internal override void AdvanceAnimation(float DeltaSeconds, ref bool KeepAnimating)
    {
        SyncClosedPopupState();
        base.AdvanceAnimation(DeltaSeconds, ref KeepAnimating);
    }

    internal override void AppendSemanticChildren(StringBuilder Builder, string HostId, float Scale, ref bool NeedComma)
    {
        SyncClosedPopupState();
        if (!Visible)
        {
            return;
        }
        var ParentSnapshotId = string.IsNullOrEmpty(AssignedSnapshotId) ? null : AssignedSnapshotId;
        for (var Index = 0; Index < EntryList.Count; Index++)
        {
            var Entry = EntryList[Index];
            if (string.IsNullOrEmpty(Entry.PopupId) || OpenMenuIndexValue == Index)
            {
                continue;
            }
            if (NeedComma)
            {
                Builder.Append(',');
            }
            var ElementIdValue = $"host/{HostId}/id/{Entry.PopupId}";
            Builder.Append("{\"elementId\":").Append(JsonSerializer.Serialize(ElementIdValue));
            Builder.Append(",\"parentId\":").Append(ParentSnapshotId is null ? "null" : JsonSerializer.Serialize(ParentSnapshotId));
            Builder.Append(",\"role\":\"menu\"");
            Builder.Append(",\"semanticId\":").Append(JsonSerializer.Serialize(Entry.PopupId));
            Builder.Append(",\"bounds\":{\"x\":0,\"y\":0,\"width\":0,\"height\":0}");
            Builder.Append(",\"clip\":{\"x\":0,\"y\":0,\"width\":0,\"height\":0}");
            Builder.Append(",\"visible\":false,\"enabled\":false,\"focusable\":false,\"focused\":false,\"hovered\":false,\"selected\":false,\"checked\":false,\"expanded\":false");
            Builder.Append(",\"zOrder\":").Append(Slot.ZOrder);
            Builder.Append(",\"hitTarget\":false,\"text\":null,\"value\":null,\"actions\":[],\"children\":[]}");
            NeedComma = true;
        }
    }

    private void SwitchRelative(int Delta)
    {
        if (EntryList.Count == 0)
        {
            return;
        }
        var Start = OpenMenuIndexValue >= 0 ? OpenMenuIndexValue : 0;
        for (var Step = 1; Step <= EntryList.Count; Step++)
        {
            var Candidate = (Start + Delta * Step + EntryList.Count * 2) % EntryList.Count;
            if (EntryList[Candidate].Enabled)
            {
                OpenMenu(Candidate);
                return;
            }
        }
    }

    private void FocusRelative(int CurrentIndex, int Delta)
    {
        if (EntryList.Count == 0)
        {
            return;
        }
        for (var Step = 1; Step <= EntryList.Count; Step++)
        {
            var Candidate = (CurrentIndex + Delta * Step + EntryList.Count * 2) % EntryList.Count;
            if (EntryList[Candidate].Enabled)
            {
                Host?.Focus(ItemWidgets[Candidate]);
                if (IsMenuOpen)
                {
                    OpenMenu(Candidate);
                }
                return;
            }
        }
    }

    private void HandleDropdownDismissed(UiPopupMenuWidget Source)
    {
        if (!ReferenceEquals(ActiveDropdown, Source))
        {
            return;
        }
        var PreviousIndex = OpenMenuIndexValue;
        var WasOpen = PreviousIndex >= 0 || ActiveDropdown is not null;
        if (ActiveDropdown is not null && ActiveDropdownDismissHandler is not null)
        {
            ActiveDropdown.Dismissed -= ActiveDropdownDismissHandler;
        }
        ActiveDropdown = null;
        ActiveDropdownDismissHandler = null;
        OpenMenuIndexValue = -1;
        var TargetHost = Host;
        if (TargetHost is not null &&
            TargetHost.IsClosingPopupOnPointerDown &&
            PreviousIndex >= 0 &&
            PreviousIndex < ItemWidgets.Count &&
            ItemWidgets[PreviousIndex].ArrangedBounds.Contains(
                TargetHost.LastPopupDismissPointerX,
                TargetHost.LastPopupDismissPointerY))
        {
            SuppressNextOpenIndex = PreviousIndex;
        }
        else
        {
            SuppressNextOpenIndex = -1;
        }
        UpdateItemExpandedStates();
        if (WasOpen)
        {
            ActiveMenuChanged?.Invoke(null);
            InvalidatePaint();
        }
    }

    private void SyncClosedPopupState()
    {
        if (ActiveDropdown is not null && !ReferenceEquals(Host?.ActivePopup, ActiveDropdown))
        {
            HandleDropdownDismissed(ActiveDropdown);
        }
    }

    private void UpdateItemExpandedStates()
    {
        for (var Index = 0; Index < ItemWidgets.Count; Index++)
        {
            ItemWidgets[Index].SetExpandedState(Index == OpenMenuIndexValue);
        }
    }

    private sealed class MenuBarItemWidget : UiWidget
    {
        private readonly UiMenuBarWidget Owner;
        private readonly int Index;
        private readonly string LabelText;
        private bool ExpandedState;

        public MenuBarItemWidget(UiMenuBarWidget Owner, int Index, UiMenuBarEntry Entry) : base("MenuBarItem", "menuitem")
        {
            this.Owner = Owner;
            this.Index = Index;
            LabelText = Entry.Label;
            var RootId = !string.IsNullOrEmpty(Entry.ItemId) ? Entry.ItemId : "menu-root-" + Entry.Id;
            Id = RootId;
            SemanticId = RootId;
            ActionName = "menu.open:" + Entry.Id;
            Enabled = Entry.Enabled;
            Interactive = true;
            Focusable = true;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(ItemHeight),
                VerticalAlignment = UiAlignment.Center,
            };
        }

        internal void SetExpandedState(bool Expanded)
        {
            if (ExpandedState != Expanded)
            {
                ExpandedState = Expanded;
                InvalidatePaint();
            }
        }

        internal override string? DescribeText()
        {
            return LabelText;
        }

        internal override bool DescribeExpanded()
        {
            return ExpandedState;
        }

        internal override bool DescribeSelected()
        {
            return ExpandedState || IsFocused;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
            float SmSize;
            var FontSize = Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 12.0f;
            var Measured = UiFontEngine.Shared.MeasureText(LabelText, UiFontRole.Regular, FontSize);
            return new UiSize(
                MathF.Ceiling(Measured.Width) + ItemHorizontalPadding * 2.0f,
                ItemHeight);
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
            var Fallback = UiThemeTokens.DefaultDark.Colors;
            var HoverBg = Theme.ResolveColor("bg.hover", Fallback["bg.hover"]);
            var ActiveBg = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.28f);
            var ActiveBorder = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]);
            var TextPrimary = Theme.ResolveColor("text.primary", Fallback["text.primary"]);
            var TextMuted = Theme.ResolveColor("text.muted", Fallback["text.muted"]);
            float SmSize;
            var FontSize = Theme.FontSizes.TryGetValue("sm", out SmSize) ? SmSize : 12.0f;
            var Radius = UiCornerRadius.All(4.0f);

            if (ExpandedState && Enabled)
            {
                DrawList.AddRoundedRectFilled(ArrangedBounds, ActiveBg, Radius);
                DrawList.AddRoundedRectBorder(ArrangedBounds, new UiBorderSpec(1.0f, ActiveBorder.MultiplyAlpha(0.75f)), Radius);
            }
            else if ((IsHovered || IsFocused) && Enabled)
            {
                DrawList.AddRoundedRectFilled(ArrangedBounds, HoverBg, Radius);
            }

            DrawList.AddText(
                ArrangedBounds,
                LabelText,
                UiFontRole.Regular,
                FontSize,
                Enabled ? TextPrimary : TextMuted,
                UiTextAlignment.Center,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }

        internal protected override void OnHoverChanged(bool Hovered)
        {
            if (Hovered)
            {
                Owner.HandleItemHoverEntered(Index);
            }
            InvalidatePaint();
        }

        internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            if (!Enabled || Button != 1)
            {
                return false;
            }
            Owner.HandleItemPointerDown(Index);
            return true;
        }

        internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            return Enabled && Button == 1;
        }

        internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
        {
            if (!Enabled)
            {
                return false;
            }
            return Owner.HandleItemKeyDown(Index, KeyCode);
        }
    }
}
