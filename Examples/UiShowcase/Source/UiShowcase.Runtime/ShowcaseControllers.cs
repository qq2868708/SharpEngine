using SharpEngine.Assets;
using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiController("showcase.stat-card-ctrl", "Stat Card Controller")]
public sealed partial class StatCardController : UiControllerBase
{
    private string LabelValue = "METRIC";
    private string MetricValue = "0";
    private string DeltaValue = "STABLE";
    private string AccentHexValue = "#22D3EEFF";

    [UiBindWidget("stat-label")]
    private TextWidget? LabelWidget;

    [UiBindWidget("stat-metric")]
    private TextWidget? MetricWidget;

    [UiBindWidget("stat-delta")]
    private TextWidget? DeltaWidget;

    [UiBindWidget("stat-accent-bar")]
    private PanelWidget? AccentBarWidget;

    [UiProperty(Name = "label")]
    public string Label
    {
        get
        {
            return LabelValue;
        }
        set
        {
            if (SetProperty(ref LabelValue, value ?? string.Empty))
            {
                SyncVisuals();
            }
        }
    }

    [UiProperty(Name = "metric")]
    public string Metric
    {
        get
        {
            return MetricValue;
        }
        set
        {
            if (SetProperty(ref MetricValue, value ?? string.Empty))
            {
                SyncVisuals();
            }
        }
    }

    [UiProperty(Name = "delta")]
    public string Delta
    {
        get
        {
            return DeltaValue;
        }
        set
        {
            if (SetProperty(ref DeltaValue, value ?? string.Empty))
            {
                SyncVisuals();
            }
        }
    }

    [UiProperty(Name = "accentHex")]
    public string AccentHex
    {
        get
        {
            return AccentHexValue;
        }
        set
        {
            if (SetProperty(ref AccentHexValue, string.IsNullOrWhiteSpace(value) ? "#22D3EEFF" : value))
            {
                SyncVisuals();
            }
        }
    }

    protected override void OnMount()
    {
        SyncVisuals();
    }

    private void SyncVisuals()
    {
        if (LabelWidget is not null)
        {
            LabelWidget.Text = LabelValue;
        }
        if (MetricWidget is not null)
        {
            MetricWidget.Text = MetricValue;
        }
        if (DeltaWidget is not null)
        {
            DeltaWidget.Text = DeltaValue;
        }
        if (AccentBarWidget is not null)
        {
            var Color = UiColor.Parse(AccentHexValue, new UiColor(34, 211, 238, 255));
            AccentBarWidget.LocalStyle = AccentBarWidget.LocalStyle with
            {
                BackgroundColor = Color,
            };
        }
    }
}

[UiController("showcase.confirm-modal-ctrl", "Confirm Modal Controller")]
public sealed partial class ConfirmModalController : UiControllerBase
{
    [UiBindWidget("modal-card")]
    public PanelWidget? ModalCard
    {
        get;
        set;
    }

    [UiBindAnimation("modal-enter")]
    public UiAnimationHandle? ModalEnterAnimation
    {
        get;
        set;
    }

    public bool Mounted
    {
        get;
        private set;
    }

    protected override void OnMount()
    {
        Mounted = true;
    }

    protected override void OnUnmount()
    {
        Mounted = false;
    }
}

[UiController("showcase.dashboard-ctrl", "Showcase Dashboard Controller")]
public sealed partial class ShowcaseDashboardController : UiControllerBase
{
    private readonly List<SkillTreeNode> SkillBranches = new();
    private string SelectedSkillKey = "combat.optics";
    private float TelemetryPhase;
    private float TelemetryAccumulator;

    [UiBindWidget("gauge-reactor")]
    public RadialGaugeWidget? ReactorGauge
    {
        get;
        set;
    }

    [UiBindWidget("gauge-combat-power")]
    public RadialGaugeWidget? CombatPowerGauge
    {
        get;
        set;
    }

    [UiBindWidget("sparkline-telemetry")]
    public SparklineChartWidget? TelemetrySparkline
    {
        get;
        set;
    }

    [UiBindWidget("inventory-search-input")]
    public TextInputWidget? SearchInput
    {
        get;
        set;
    }

    [UiBindWidget("inventory-category-select")]
    public SelectWidget? CategorySelect
    {
        get;
        set;
    }

    [UiBindWidget("inventory-list-view")]
    public ListViewWidget? InventoryList
    {
        get;
        set;
    }

    [UiBindWidget("slider-reactor-output")]
    public SliderWidget? ReactorSlider
    {
        get;
        set;
    }

    [UiBindWidget("slider-anim-speed")]
    public SliderWidget? AnimSpeedSlider
    {
        get;
        set;
    }

    [UiBindWidget("number-overclock-cap")]
    public NumberInputWidget? OverclockCapInput
    {
        get;
        set;
    }

    [UiBindWidget("checkbox-telemetry-grid")]
    public CheckBoxWidget? ShowGridCheckBox
    {
        get;
        set;
    }

    [UiBindWidget("checkbox-live-stream")]
    public CheckBoxWidget? LiveStreamCheckBox
    {
        get;
        set;
    }

    [UiBindWidget("color-accent-picker")]
    public ColorPickerWidget? AccentColorPicker
    {
        get;
        set;
    }

    [UiBindWidget("skill-tree-view")]
    public TreeViewWidget? SkillTreeView
    {
        get;
        set;
    }

    [UiBindWidget("btn-quick-menu")]
    public ButtonWidget? QuickMenuButton
    {
        get;
        set;
    }

    [UiBindWidget("equip-slot-weapon")]
    public PanelWidget? WeaponSlotPanel
    {
        get;
        set;
    }

    [UiBindWidget("equip-slot-armor")]
    public PanelWidget? ArmorSlotPanel
    {
        get;
        set;
    }

    [UiBindWidget("equip-slot-core")]
    public PanelWidget? CoreSlotPanel
    {
        get;
        set;
    }

    [UiBindWidget("status-banner")]
    public PanelWidget? StatusBannerPanel
    {
        get;
        set;
    }

    [UiBindController("stat-card-power")]
    public StatCardController? PowerStatCard
    {
        get;
        set;
    }

    [UiBindController("stat-card-shield")]
    public StatCardController? ShieldStatCard
    {
        get;
        set;
    }

    [UiBindController("stat-card-sync")]
    public StatCardController? SyncStatCard
    {
        get;
        set;
    }

    [UiBindAnimation("dashboard-entrance")]
    public UiAnimationHandle? EntranceAnimation
    {
        get;
        set;
    }

    [UiBindAnimation("status-pulse")]
    public UiAnimationHandle? StatusPulseAnimation
    {
        get;
        set;
    }

    public AssetRegistry? ThemeAssetRegistry
    {
        get;
        set;
    }

    public string? ThemeProjectRoot
    {
        get;
        set;
    }

    public int ContextMenuActionCount
    {
        get;
        private set;
    }

    public int ThemeSwitchCount
    {
        get;
        private set;
    }

    protected override void OnMount()
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is not null)
        {
            Vm.ThemeToggleRequested += OnThemeToggleRequested;
            Vm.OpenDeployModalRequested += OnOpenDeployModalRequested;
            Vm.EquipRecommendedRequested += OnEquipRecommendedRequested;
            Vm.EquipmentResetRequested += OnEquipmentResetRequested;
            Vm.PropertyChanged += OnViewModelPropertyChanged;
        }

        if (SearchInput is not null)
        {
            SearchInput.TextChanged += OnSearchTextChanged;
        }
        if (CategorySelect is not null)
        {
            CategorySelect.SelectionChanged += OnCategoryChanged;
        }
        if (InventoryList is not null)
        {
            InventoryList.ItemFactory = BuildInventoryRowWidget;
            InventoryList.SelectionChanged += OnInventorySelectionChanged;
            InventoryList.RefreshItems();
        }
        if (ReactorSlider is not null)
        {
            ReactorSlider.ValueChanged += OnReactorSliderChanged;
        }
        if (OverclockCapInput is not null)
        {
            OverclockCapInput.NumberCommitted += OnOverclockCapCommitted;
        }
        if (ShowGridCheckBox is not null)
        {
            ShowGridCheckBox.CheckedChanged += OnShowGridChanged;
        }
        if (AccentColorPicker is not null)
        {
            AccentColorPicker.ColorChanged += OnAccentColorPicked;
            AccentColorPicker.ColorCommitted += OnAccentColorPicked;
        }
        if (QuickMenuButton is not null)
        {
            QuickMenuButton.Clicked += OnQuickMenuClicked;
        }
        if (Root is not null)
        {
            Root.ContextMenuRequested = BuildContextMenuItems;
        }

        WireEquipmentDropSlot(WeaponSlotPanel);
        WireEquipmentDropSlot(ArmorSlotPanel);
        WireEquipmentDropSlot(CoreSlotPanel);

        InitializeSkillTree();
        if (SkillTreeView is not null)
        {
            SkillTreeView.RowSelected += OnSkillRowSelected;
            SkillTreeView.RowToggled += OnSkillRowToggled;
            RefreshSkillTreeRows();
        }

        SyncStatCardsFromViewModel();
    }

    protected override void OnUnmount()
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is not null)
        {
            Vm.ThemeToggleRequested -= OnThemeToggleRequested;
            Vm.OpenDeployModalRequested -= OnOpenDeployModalRequested;
            Vm.EquipRecommendedRequested -= OnEquipRecommendedRequested;
            Vm.EquipmentResetRequested -= OnEquipmentResetRequested;
            Vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        if (SearchInput is not null)
        {
            SearchInput.TextChanged -= OnSearchTextChanged;
        }
        if (CategorySelect is not null)
        {
            CategorySelect.SelectionChanged -= OnCategoryChanged;
        }
        if (InventoryList is not null)
        {
            InventoryList.SelectionChanged -= OnInventorySelectionChanged;
        }
        if (ReactorSlider is not null)
        {
            ReactorSlider.ValueChanged -= OnReactorSliderChanged;
        }
        if (OverclockCapInput is not null)
        {
            OverclockCapInput.NumberCommitted -= OnOverclockCapCommitted;
        }
        if (ShowGridCheckBox is not null)
        {
            ShowGridCheckBox.CheckedChanged -= OnShowGridChanged;
        }
        if (AccentColorPicker is not null)
        {
            AccentColorPicker.ColorChanged -= OnAccentColorPicked;
            AccentColorPicker.ColorCommitted -= OnAccentColorPicked;
        }
        if (QuickMenuButton is not null)
        {
            QuickMenuButton.Clicked -= OnQuickMenuClicked;
        }
        if (SkillTreeView is not null)
        {
            SkillTreeView.RowSelected -= OnSkillRowSelected;
            SkillTreeView.RowToggled -= OnSkillRowToggled;
        }
        UnwireEquipmentDropSlot(WeaponSlotPanel);
        UnwireEquipmentDropSlot(ArmorSlotPanel);
        UnwireEquipmentDropSlot(CoreSlotPanel);
    }

    protected override void OnTick(float DeltaSeconds)
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is null || !Vm.LiveTelemetryEnabled || TelemetrySparkline is null)
        {
            return;
        }

        var Speed = (float)Math.Clamp(Vm.AnimSpeed, 0.25, 3.0);
        TelemetryPhase += DeltaSeconds * 3.4f * Speed;
        TelemetryAccumulator += DeltaSeconds * Speed;
        if (TelemetryAccumulator >= 0.05f)
        {
            TelemetryAccumulator = 0.0f;
            var LoadBias = (float)(Vm.ReactorOutput / Math.Max(1.0, Vm.OverclockCap)) * 0.42f;
            var Signal = 0.24f + LoadBias +
                0.18f * MathF.Sin(TelemetryPhase) +
                0.09f * MathF.Cos(TelemetryPhase * 2.35f);
            TelemetrySparkline.PushSample(Math.Clamp(Signal, 0.06f, 0.96f));
        }
    }

    public bool ToggleLiveTheme()
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        var Host = Root?.Host;
        if (Vm is null || Host is null)
        {
            return false;
        }
        var NextLight = !Vm.IsLightTheme;
        var ResolvedRoot = ThemeProjectRoot ?? UiShowcaseRuntimeModule.ProjectRootPath;
        var Tokens = ShowcaseThemeCatalog.TryLoadThemeTokens(ResolvedRoot, ThemeAssetRegistry, NextLight);
        if (Tokens is null)
        {
            return false;
        }
        Vm.IsLightTheme = NextLight;
        Host.SetTheme(Tokens);
        ThemeSwitchCount++;
        Vm.StatusBannerText = NextLight
            ? "Switched LIVE to Daylight Paper theme via automatic Host.SetTheme cascade."
            : "Switched LIVE to Cyber Dark theme via automatic Host.SetTheme cascade.";
        StatusPulseAnimation?.Play(Restart: true);
        return true;
    }

    public void ApplyAccentColor(UiColor Color)
    {
        if (ReactorGauge is not null)
        {
            ReactorGauge.AccentColor = Color;
        }
        if (TelemetrySparkline is not null)
        {
            TelemetrySparkline.AccentColor = Color;
        }
        if (AccentColorPicker is not null)
        {
            AccentColorPicker.Color = Color;
        }
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is not null)
        {
            Vm.AccentColorHex = UiColorUtilities.ToHex(Color);
            Vm.StatusBannerText = $"Live accent tint updated to {Vm.AccentColorHex}.";
        }
        if (PowerStatCard is not null)
        {
            PowerStatCard.AccentHex = UiColorUtilities.ToHex(Color);
        }
    }

    private void OnThemeToggleRequested()
    {
        ToggleLiveTheme();
    }

    private void OnOpenDeployModalRequested()
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        var RuntimeUi = UiShowcaseRuntimeModule.ActiveUiRuntime;
        if (Vm is null || RuntimeUi is null)
        {
            return;
        }
        var ModalVm = new ConfirmModalViewModel
        {
            LoadoutDetail = $"Power: {Vm.CombatPowerMetric} • Reactor: {Vm.ReactorOutput:0}% • {Vm.EquippedWeaponText}",
        };
        ModalVm.Confirmed += () =>
        {
            Vm.RecordDeploymentConfirmed();
            RuntimeUi.PopScreen("showcase-confirm-modal");
            StatusPulseAnimation?.Play(Restart: true);
        };
        ModalVm.Cancelled += () =>
        {
            Vm.StatusBannerText = "Deployment modal cancelled — active loadout unchanged.";
            RuntimeUi.PopScreen("showcase-confirm-modal");
        };
        RuntimeUi.PushScreen(
            ShowcaseAssetUris.ConfirmModal,
            ViewModel: ModalVm,
            Layer: UiScreenLayer.Modal,
            ScreenKey: "showcase-confirm-modal",
            ModalBlockInput: true,
            ModalBackdropColor: "#060A12C8");
    }

    private void OnEquipRecommendedRequested()
    {
        SyncStatCardsFromViewModel();
        StatusPulseAnimation?.Play(Restart: true);
    }

    private void OnEquipmentResetRequested()
    {
        SyncStatCardsFromViewModel();
        StatusPulseAnimation?.Play(Restart: true);
    }

    private void OnViewModelPropertyChanged(string PropertyName)
    {
        if (string.Equals(PropertyName, nameof(ShowcaseDashboardViewModel.CombatPowerMetric), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(PropertyName, nameof(ShowcaseDashboardViewModel.ShieldIntegrityMetric), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(PropertyName, nameof(ShowcaseDashboardViewModel.ArsenalCountMetric), StringComparison.OrdinalIgnoreCase))
        {
            SyncStatCardsFromViewModel();
        }
    }

    private void SyncStatCardsFromViewModel()
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is null)
        {
            return;
        }
        if (PowerStatCard is not null)
        {
            PowerStatCard.Metric = Vm.CombatPowerMetric;
        }
        if (ShieldStatCard is not null)
        {
            ShieldStatCard.Metric = Vm.ShieldIntegrityMetric;
        }
        if (SyncStatCard is not null)
        {
            SyncStatCard.Metric = Vm.ArsenalCountMetric;
        }
    }

    private void OnSearchTextChanged(string NextQuery)
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is not null)
        {
            Vm.SearchQuery = NextQuery;
        }
    }

    private void OnCategoryChanged(string NextCategory)
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is not null)
        {
            Vm.SelectedCategory = NextCategory;
        }
    }

    private void OnInventorySelectionChanged(int Index, object? RawItem)
    {
        var Entry = RawItem as InventoryItemEntry;
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Entry is not null && Vm is not null)
        {
            Vm.SelectedItemSummary = $"{Entry.Name} [{Entry.Category}] — {Entry.Rarity} • +{Entry.Power} PWR (Drag onto {Entry.SlotKind} slot)";
        }
    }

    private void OnReactorSliderChanged(double NextValue)
    {
        if (ReactorGauge is not null)
        {
            ReactorGauge.Value = NextValue;
        }
    }

    private void OnOverclockCapCommitted(double NextCap)
    {
        if (ReactorGauge is not null)
        {
            ReactorGauge.MaxValue = NextCap;
        }
        if (ReactorSlider is not null)
        {
            ReactorSlider.Max = NextCap;
        }
    }

    private void OnShowGridChanged(bool Checked)
    {
        if (TelemetrySparkline is not null)
        {
            TelemetrySparkline.ShowGrid = Checked;
        }
    }

    private void OnAccentColorPicked(UiColor Color)
    {
        ApplyAccentColor(Color);
    }

    private void OnQuickMenuClicked()
    {
        var Host = Root?.Host;
        if (Host is null || QuickMenuButton is null)
        {
            return;
        }
        var Items = BuildContextMenuItems(QuickMenuButton.ArrangedBounds.X, QuickMenuButton.ArrangedBounds.Bottom);
        if (Items is not null && Items.Count > 0)
        {
            Host.ShowContextMenu(QuickMenuButton.ArrangedBounds.X, QuickMenuButton.ArrangedBounds.Bottom + 4.0f, Items);
        }
    }

    private IReadOnlyList<UiPopupMenuItem>? BuildContextMenuItems(float X, float Y)
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        return
        [
            new UiPopupMenuItem(
                "Equip Recommended Loadout",
                () =>
                {
                    ContextMenuActionCount++;
                    Vm?.EquipRecommended();
                },
                Shortcut: "Ctrl+E"),
            new UiPopupMenuItem(
                "Reset Equipment Slots",
                () =>
                {
                    ContextMenuActionCount++;
                    Vm?.ResetEquipment();
                },
                Shortcut: "Ctrl+R"),
            new UiPopupMenuItem(string.Empty, IsSeparator: true),
            new UiPopupMenuItem(
                "Toggle Dark / Light Theme",
                () =>
                {
                    ContextMenuActionCount++;
                    ToggleLiveTheme();
                },
                Shortcut: "Ctrl+T"),
            new UiPopupMenuItem(
                "Open Deploy Modal...",
                () =>
                {
                    ContextMenuActionCount++;
                    Vm?.OpenDeployModal();
                },
                Shortcut: "Ctrl+D"),
            new UiPopupMenuItem(string.Empty, IsSeparator: true),
            new UiPopupMenuItem("Kernel Diagnostics (Locked)", Enabled: false),
        ];
    }

    private UiWidget BuildInventoryRowWidget(int Index, object? RawItem)
    {
        var Entry = RawItem as InventoryItemEntry;
        var Name = Entry?.Name ?? Convert.ToString(RawItem) ?? $"Item #{Index}";
        var Category = Entry?.Category ?? "Misc";
        var Power = Entry?.Power ?? 0;
        var ActiveTheme = Root?.Host?.Theme ?? UiThemeTokens.DefaultDark;
        var CanvasBg = ActiveTheme.ResolveColor("bg.canvas", new UiColor(7, 12, 21, 255));
        var IsLight = CanvasBg.R > 160 && CanvasBg.G > 160 && CanvasBg.B > 160;
        var PrimaryInk = ActiveTheme.ResolveColor("text.primary", IsLight ? new UiColor(15, 23, 42, 255) : new UiColor(241, 245, 249, 255));
        var RarityColor = ResolveRarityColorForTheme(Entry?.Rarity, Entry?.RarityColorHex, IsLight);

        var Row = new HorizontalStackWidget
        {
            Id = $"inv-row-{Index}",
            Gap = 8.0f,
            Padding = UiThickness.Symmetric(8.0f, 4.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(36.0f),
            },
        };

        var Stripe = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(4.0f),
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = RarityColor,
                CornerRadius = 2.0f,
            },
        };
        Row.AddChild(Stripe);

        var NameLabel = new TextWidget
        {
            Text = Name,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(1.0f),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 12.5f,
                TextColor = PrimaryInk,
                TextAlignment = UiTextAlignment.Left,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
        Row.AddChild(NameLabel);

        var MetaLabel = new TextWidget
        {
            Text = $"{Category.ToUpperInvariant()}  +{Power}",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(126.0f),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Mono,
                FontSize = 11.5f,
                TextColor = RarityColor,
                TextAlignment = UiTextAlignment.Right,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
        Row.AddChild(MetaLabel);

        if (Entry is not null && !string.Equals(Entry.Category, "Consumable", StringComparison.OrdinalIgnoreCase))
        {
            Row.AddBehavior(new InventoryItemDragBehavior
            {
                ItemId = Entry.Id,
                ItemName = Entry.Name,
                SlotKind = Entry.SlotKind,
                Power = Entry.Power,
                RarityHex = Entry.RarityColorHex,
                BoundItem = Entry,
            });
        }

        return Row;
    }

    private static UiColor ResolveRarityColorForTheme(string? Rarity, string? FallbackHex, bool IsLightTheme)
    {
        if (IsLightTheme)
        {
            if (string.Equals(Rarity, "Legendary", StringComparison.OrdinalIgnoreCase))
            {
                return new UiColor(180, 83, 9, 255);
            }
            if (string.Equals(Rarity, "Epic", StringComparison.OrdinalIgnoreCase))
            {
                return new UiColor(126, 34, 206, 255);
            }
            if (string.Equals(Rarity, "Rare", StringComparison.OrdinalIgnoreCase))
            {
                return new UiColor(2, 132, 199, 255);
            }
            return new UiColor(71, 85, 105, 255);
        }
        return UiColor.Parse(FallbackHex, new UiColor(56, 189, 248, 255));
    }

    private void WireEquipmentDropSlot(PanelWidget? SlotPanel)
    {
        if (SlotPanel is null)
        {
            return;
        }
        for (var Index = 0; Index < SlotPanel.Behaviors.Count; Index++)
        {
            var DropBehavior = SlotPanel.Behaviors[Index] as EquipmentSlotDropBehavior;
            if (DropBehavior is not null)
            {
                DropBehavior.ItemEquipped += OnItemEquippedFromDrop;
            }
        }
    }

    private void UnwireEquipmentDropSlot(PanelWidget? SlotPanel)
    {
        if (SlotPanel is null)
        {
            return;
        }
        for (var Index = 0; Index < SlotPanel.Behaviors.Count; Index++)
        {
            var DropBehavior = SlotPanel.Behaviors[Index] as EquipmentSlotDropBehavior;
            if (DropBehavior is not null)
            {
                DropBehavior.ItemEquipped -= OnItemEquippedFromDrop;
            }
        }
    }

    private void OnItemEquippedFromDrop(string SlotKind, InventoryItemEntry Entry)
    {
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        if (Vm is null)
        {
            return;
        }
        Vm.EquipItem(SlotKind, Entry);
        SyncStatCardsFromViewModel();
        StatusPulseAnimation?.Play(Restart: true);
    }

    private void InitializeSkillTree()
    {
        SkillBranches.Clear();
        SkillBranches.Add(new SkillTreeNode(
            "combat",
            "Combat Systems",
            "Branch: Offensive weapon calibration",
            Expanded: true,
            Children:
            [
                new SkillTreeNode("combat.optics", "Precision Optics", "+12% critical calibration", false),
                new SkillTreeNode("combat.rail", "Railgun Overdrive", "+18% armor penetration", false),
            ]));
        SkillBranches.Add(new SkillTreeNode(
            "defense",
            "Defense Matrix",
            "Branch: Adaptive shield & hull plating",
            Expanded: true,
            Children:
            [
                new SkillTreeNode("defense.aegis", "Aegis Harmonic", "+15% shield recharge rate", false),
                new SkillTreeNode("defense.reactive", "Reactive Plating", "-10% kinetic impact", false),
            ]));
        SkillBranches.Add(new SkillTreeNode(
            "telemetry",
            "Telemetry & AI",
            "Branch: Sensor & reactor optimization",
            Expanded: false,
            Children:
            [
                new SkillTreeNode("telemetry.bus", "Zero-Copy Bus", "+25% diagnostic throughput", false),
                new SkillTreeNode("telemetry.coolant", "Cryo Loop", "+15 max reactor overclock", false),
            ]));
    }

    private void OnSkillRowSelected(UiTreeRow Row)
    {
        SelectedSkillKey = Row.Key;
        var Vm = GetViewModel<ShowcaseDashboardViewModel>();
        var Found = FindSkillNode(SkillBranches, Row.Key);
        if (Vm is not null && Found is not null)
        {
            Vm.SelectedSkillText = $"Skill: {Found.Name} ({Found.BonusText})";
        }
        RefreshSkillTreeRows();
    }

    private void OnSkillRowToggled(UiTreeRow Row)
    {
        var Found = FindSkillNode(SkillBranches, Row.Key);
        if (Found is not null && Found.Children.Count > 0)
        {
            Found.Expanded = !Found.Expanded;
            RefreshSkillTreeRows();
        }
    }

    private void RefreshSkillTreeRows()
    {
        if (SkillTreeView is null)
        {
            return;
        }
        var Rows = new List<UiTreeRow>();
        AppendSkillRows(SkillBranches, 0, Rows);
        SkillTreeView.SetRows(Rows);
    }

    private void AppendSkillRows(List<SkillTreeNode> Nodes, int Depth, List<UiTreeRow> Output)
    {
        for (var Index = 0; Index < Nodes.Count; Index++)
        {
            var Node = Nodes[Index];
            var HasChildren = Node.Children.Count > 0;
            Output.Add(new UiTreeRow(
                Key: Node.Key,
                Name: Node.Name,
                Detail: Node.BonusText,
                Icon: string.Empty,
                Depth: Depth,
                Selected: string.Equals(Node.Key, SelectedSkillKey, StringComparison.Ordinal),
                HasChildren: HasChildren,
                Expanded: Node.Expanded,
                SelectAction: "skill.select:" + Node.Key,
                ToggleAction: "skill.toggle:" + Node.Key,
                ElementId: "skill-" + Node.Key,
                ToggleId: "skill-toggle-" + Node.Key));
            if (HasChildren && Node.Expanded)
            {
                AppendSkillRows(Node.Children, Depth + 1, Output);
            }
        }
    }

    private static SkillTreeNode? FindSkillNode(List<SkillTreeNode> Nodes, string Key)
    {
        for (var Index = 0; Index < Nodes.Count; Index++)
        {
            var Node = Nodes[Index];
            if (string.Equals(Node.Key, Key, StringComparison.Ordinal))
            {
                return Node;
            }
            var ChildFound = FindSkillNode(Node.Children, Key);
            if (ChildFound is not null)
            {
                return ChildFound;
            }
        }
        return null;
    }
}
