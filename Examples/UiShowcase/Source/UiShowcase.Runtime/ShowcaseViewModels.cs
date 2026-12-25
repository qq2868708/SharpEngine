using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiViewModel("showcase.dashboard", 1)]
public sealed partial class ShowcaseDashboardViewModel : UiViewModelBase
{
    private readonly List<InventoryItemEntry> AllInventoryItems = new(500);
    private IReadOnlyList<InventoryItemEntry> FilteredInventoryValue = Array.Empty<InventoryItemEntry>();
    private string SearchQueryValue = string.Empty;
    private string SelectedCategoryValue = "All";
    private string FilteredCountTextValue = "500 / 500 items";
    private string SelectedItemSummaryValue = "Select or drag any item from the 500-item Arsenal to inspect or equip.";
    private double ReactorOutputValue = 74.0;
    private double AnimSpeedValue = 1.0;
    private double OverclockCapValue = 100.0;
    private double CombatRatingValue = 1420.0;
    private bool ShowTelemetryGridValue = true;
    private bool LiveTelemetryEnabledValue = true;
    private string AccentColorHexValue = "#22D3EE";
    private bool IsLightThemeValue;
    private string ActiveThemeLabelValue = "THEME: CYBER DARK";
    private string ThemeButtonTextValue = "Switch to Light";
    private string EquippedWeaponTextValue = "Arc Rifle Mk.II (+320 PWR)";
    private string EquippedArmorTextValue = "Carbon Carapace (+280 PWR)";
    private string EquippedCoreTextValue = "Helios Cell v4 (+240 PWR)";
    private string CombatPowerMetricValue = "1,420";
    private string ShieldIntegrityMetricValue = "94.5%";
    private string ArsenalCountMetricValue = "500 ITEMS";
    private string StatusBannerTextValue = "System Online — All retained UI pillars active.";
    private string SelectedSkillTextValue = "Skill: Precision Optics (+12% crit calibration)";
    private int DeployCountValue;
    private int WeaponPower = 320;
    private int ArmorPower = 280;
    private int CorePower = 240;

    public ShowcaseDashboardViewModel()
    {
        PopulateInventoryCatalog();
        RebuildFilteredInventory();
    }

    public event Action? ThemeToggleRequested;

    public event Action? OpenDeployModalRequested;

    public event Action? EquipRecommendedRequested;

    public event Action? EquipmentResetRequested;

    public IReadOnlyList<InventoryItemEntry> FilteredInventory
    {
        get
        {
            return FilteredInventoryValue;
        }
        private set
        {
            SetField(ref FilteredInventoryValue, value);
        }
    }

    public string SearchQuery
    {
        get
        {
            return SearchQueryValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (SetField(ref SearchQueryValue, Next))
            {
                RebuildFilteredInventory();
            }
        }
    }

    public string SelectedCategory
    {
        get
        {
            return SelectedCategoryValue;
        }
        set
        {
            var Next = string.IsNullOrWhiteSpace(value) ? "All" : value;
            if (SetField(ref SelectedCategoryValue, Next))
            {
                RebuildFilteredInventory();
            }
        }
    }

    public string FilteredCountText
    {
        get
        {
            return FilteredCountTextValue;
        }
        private set
        {
            SetField(ref FilteredCountTextValue, value);
        }
    }

    public string SelectedItemSummary
    {
        get
        {
            return SelectedItemSummaryValue;
        }
        set
        {
            SetField(ref SelectedItemSummaryValue, value);
        }
    }

    public double ReactorOutput
    {
        get
        {
            return ReactorOutputValue;
        }
        set
        {
            var Clamped = Math.Clamp(value, 0.0, OverclockCapValue);
            if (SetField(ref ReactorOutputValue, Clamped))
            {
                RecalculateCombatMetrics();
            }
        }
    }

    public double AnimSpeed
    {
        get
        {
            return AnimSpeedValue;
        }
        set
        {
            SetField(ref AnimSpeedValue, Math.Clamp(value, 0.25, 3.0));
        }
    }

    public double OverclockCap
    {
        get
        {
            return OverclockCapValue;
        }
        set
        {
            var Clamped = Math.Clamp(value, 50.0, 200.0);
            if (SetField(ref OverclockCapValue, Clamped))
            {
                if (ReactorOutputValue > Clamped)
                {
                    ReactorOutput = Clamped;
                }
            }
        }
    }

    public double CombatRating
    {
        get
        {
            return CombatRatingValue;
        }
        private set
        {
            SetField(ref CombatRatingValue, value);
        }
    }

    public bool ShowTelemetryGrid
    {
        get
        {
            return ShowTelemetryGridValue;
        }
        set
        {
            SetField(ref ShowTelemetryGridValue, value);
        }
    }

    public bool LiveTelemetryEnabled
    {
        get
        {
            return LiveTelemetryEnabledValue;
        }
        set
        {
            SetField(ref LiveTelemetryEnabledValue, value);
        }
    }

    public string AccentColorHex
    {
        get
        {
            return AccentColorHexValue;
        }
        set
        {
            SetField(ref AccentColorHexValue, value ?? "#22D3EE");
        }
    }

    public bool IsLightTheme
    {
        get
        {
            return IsLightThemeValue;
        }
        set
        {
            if (SetField(ref IsLightThemeValue, value))
            {
                ActiveThemeLabel = value ? "THEME: DAYLIGHT PAPER" : "THEME: CYBER DARK";
                ThemeButtonText = value ? "Switch to Dark" : "Switch to Light";
            }
        }
    }

    public string ActiveThemeLabel
    {
        get
        {
            return ActiveThemeLabelValue;
        }
        private set
        {
            SetField(ref ActiveThemeLabelValue, value);
        }
    }

    public string ThemeButtonText
    {
        get
        {
            return ThemeButtonTextValue;
        }
        private set
        {
            SetField(ref ThemeButtonTextValue, value);
        }
    }

    public string EquippedWeaponText
    {
        get
        {
            return EquippedWeaponTextValue;
        }
        private set
        {
            SetField(ref EquippedWeaponTextValue, value);
        }
    }

    public string EquippedArmorText
    {
        get
        {
            return EquippedArmorTextValue;
        }
        private set
        {
            SetField(ref EquippedArmorTextValue, value);
        }
    }

    public string EquippedCoreText
    {
        get
        {
            return EquippedCoreTextValue;
        }
        private set
        {
            SetField(ref EquippedCoreTextValue, value);
        }
    }

    public string CombatPowerMetric
    {
        get
        {
            return CombatPowerMetricValue;
        }
        private set
        {
            SetField(ref CombatPowerMetricValue, value);
        }
    }

    public string ShieldIntegrityMetric
    {
        get
        {
            return ShieldIntegrityMetricValue;
        }
        private set
        {
            SetField(ref ShieldIntegrityMetricValue, value);
        }
    }

    public string ArsenalCountMetric
    {
        get
        {
            return ArsenalCountMetricValue;
        }
        private set
        {
            SetField(ref ArsenalCountMetricValue, value);
        }
    }

    public string StatusBannerText
    {
        get
        {
            return StatusBannerTextValue;
        }
        set
        {
            SetField(ref StatusBannerTextValue, value);
        }
    }

    public string SelectedSkillText
    {
        get
        {
            return SelectedSkillTextValue;
        }
        set
        {
            SetField(ref SelectedSkillTextValue, value);
        }
    }

    public int DeployCount
    {
        get
        {
            return DeployCountValue;
        }
        private set
        {
            SetField(ref DeployCountValue, value);
        }
    }

    public int TotalCatalogCount
    {
        get
        {
            return AllInventoryItems.Count;
        }
    }

    public void EquipItem(string SlotKind, InventoryItemEntry Entry)
    {
        if (string.Equals(SlotKind, "Weapon", StringComparison.OrdinalIgnoreCase))
        {
            WeaponPower = Entry.Power;
            EquippedWeaponText = $"{Entry.Name} (+{Entry.Power} PWR)";
        }
        else if (string.Equals(SlotKind, "Armor", StringComparison.OrdinalIgnoreCase))
        {
            ArmorPower = Entry.Power;
            EquippedArmorText = $"{Entry.Name} (+{Entry.Power} PWR)";
        }
        else if (string.Equals(SlotKind, "Core", StringComparison.OrdinalIgnoreCase))
        {
            CorePower = Entry.Power;
            EquippedCoreText = $"{Entry.Name} (+{Entry.Power} PWR)";
        }
        RecalculateCombatMetrics();
        StatusBannerText = $"Equipped {Entry.Name} into {SlotKind} slot — Combat Power now {CombatRatingValue:0}.";
    }

    public void RecordDeploymentConfirmed()
    {
        DeployCount = DeployCountValue + 1;
        StatusBannerText = $"Deployment #{DeployCountValue} confirmed — Combat Power {CombatRatingValue:0} locked in.";
    }

    [UiCommand("toggleTheme")]
    public void ToggleTheme()
    {
        ThemeToggleRequested?.Invoke();
    }

    [UiCommand("openDeployModal")]
    public void OpenDeployModal()
    {
        OpenDeployModalRequested?.Invoke();
    }

    [UiCommand("equipRecommended")]
    public void EquipRecommended()
    {
        EquipItem("Weapon", new InventoryItemEntry(
            "rec-weapon", "Valkyrie Railblade", "Weapon", "Legendary", 540, "Weapon", "#F59E0BFF", "Legendary Weapon"));
        EquipItem("Armor", new InventoryItemEntry(
            "rec-armor", "Vanguard Exoplate", "Armor", "Epic", 460, "Armor", "#A855F7FF", "Epic Armor"));
        EquipItem("Core", new InventoryItemEntry(
            "rec-core", "Singularity Drive", "Core", "Legendary", 510, "Core", "#F59E0BFF", "Legendary Core"));
        EquipRecommendedRequested?.Invoke();
    }

    [UiCommand("resetEquipment")]
    public void ResetEquipment()
    {
        WeaponPower = 320;
        ArmorPower = 280;
        CorePower = 240;
        EquippedWeaponText = "Arc Rifle Mk.II (+320 PWR)";
        EquippedArmorText = "Carbon Carapace (+280 PWR)";
        EquippedCoreText = "Helios Cell v4 (+240 PWR)";
        RecalculateCombatMetrics();
        StatusBannerText = "Loadout reset to standard issue baseline.";
        EquipmentResetRequested?.Invoke();
    }

    private void RecalculateCombatMetrics()
    {
        var Total = 580.0 + WeaponPower + ArmorPower + CorePower + Math.Round(ReactorOutputValue * 2.5);
        CombatRating = Total;
        CombatPowerMetric = Total.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        var ShieldPct = Math.Clamp(68.0 + ArmorPower * 0.065 + ReactorOutputValue * 0.08, 10.0, 100.0);
        ShieldIntegrityMetric = $"{ShieldPct:0.0}%";
    }

    private void RebuildFilteredInventory()
    {
        var Query = SearchQueryValue.Trim();
        var Category = SelectedCategoryValue;
        var FilterCategory = !string.IsNullOrWhiteSpace(Category) &&
            !string.Equals(Category, "All", StringComparison.OrdinalIgnoreCase);

        if (Query.Length == 0 && !FilterCategory)
        {
            FilteredInventory = AllInventoryItems;
        }
        else
        {
            var Matches = new List<InventoryItemEntry>(128);
            for (var Index = 0; Index < AllInventoryItems.Count; Index++)
            {
                var Item = AllInventoryItems[Index];
                if (FilterCategory && !string.Equals(Item.Category, Category, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (Query.Length > 0 &&
                    !Item.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) &&
                    !Item.Rarity.Contains(Query, StringComparison.OrdinalIgnoreCase) &&
                    !Item.Id.Contains(Query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                Matches.Add(Item);
            }
            FilteredInventory = Matches;
        }
        FilteredCountText = $"{FilteredInventoryValue.Count} / {AllInventoryItems.Count} items";
        ArsenalCountMetric = $"{FilteredInventoryValue.Count} ITEMS";
    }

    private void PopulateInventoryCatalog()
    {
        string[] Prefixes =
        [
            "Aether", "Valkyrie", "Helios", "Quantum", "Ion", "Solaris", "Pulse", "Vanguard",
            "Obsidian", "Cryo", "Nova", "Chrono", "Titan", "Apex", "Rift", "Stratos",
        ];
        string[] WeaponNouns = ["Railblade", "Plasma Lance", "Arc Rifle", "Gauss Carbine", "Beam Cutter"];
        string[] ArmorNouns = ["Aegis Plate", "Carbon Carapace", "Phase Mantle", "Exo Chassis", "Ward Harness"];
        string[] CoreNouns = ["Flux Core", "Singularity Cell", "Fusion Matrix", "Prism Capacitor", "Zero-Point Drive"];
        string[] ConsumableNouns = ["Nanite Vial", "Coolant Pod", "Overcharge Stim", "EMP Charge", "Shield Cell"];
        string[] Categories = ["Weapon", "Armor", "Core", "Consumable"];
        string[] Rarities = ["Common", "Rare", "Epic", "Legendary"];
        string[] RarityColors = ["#94A3B8FF", "#38BDF8FF", "#A855F7FF", "#F59E0BFF"];

        for (var Index = 0; Index < 500; Index++)
        {
            var Category = Categories[Index % Categories.Length];
            var RarityTier = (Index % 17 == 0) ? 3 : (Index % 7 == 0) ? 2 : (Index % 3 == 0) ? 1 : 0;
            var Rarity = Rarities[RarityTier];
            var ColorHex = RarityColors[RarityTier];
            var Prefix = Prefixes[(Index * 3 + RarityTier) % Prefixes.Length];
            string Noun;
            if (Category == "Weapon")
            {
                Noun = WeaponNouns[Index % WeaponNouns.Length];
            }
            else if (Category == "Armor")
            {
                Noun = ArmorNouns[Index % ArmorNouns.Length];
            }
            else if (Category == "Core")
            {
                Noun = CoreNouns[Index % CoreNouns.Length];
            }
            else
            {
                Noun = ConsumableNouns[Index % ConsumableNouns.Length];
            }

            var Mark = (Index % 5) + 1;
            var Power = 110 + RarityTier * 115 + (Index * 13) % 95;
            var Id = $"ARS-{Index + 1:000}";
            var Name = $"{Prefix} {Noun} Mk.{Mark}";
            var Summary = $"{Id} • {Rarity} {Category} • +{Power} PWR";
            AllInventoryItems.Add(new InventoryItemEntry(
                Id,
                Name,
                Category,
                Rarity,
                Power,
                Category,
                ColorHex,
                Summary));
        }
    }
}

[UiViewModel("showcase.confirm-modal", 1)]
public sealed partial class ConfirmModalViewModel : UiViewModelBase
{
    private string TitleValue = "CONFIRM LOADOUT DEPLOYMENT";
    private string SummaryValue = "Lock current weapon, armor, and reactor calibration for orbital drop?";
    private string LoadoutDetailValue = "Combat Power: 1,420 • Reactor: 74%";

    public event Action? Confirmed;

    public event Action? Cancelled;

    public string Title
    {
        get
        {
            return TitleValue;
        }
        set
        {
            SetField(ref TitleValue, value);
        }
    }

    public string Summary
    {
        get
        {
            return SummaryValue;
        }
        set
        {
            SetField(ref SummaryValue, value);
        }
    }

    public string LoadoutDetail
    {
        get
        {
            return LoadoutDetailValue;
        }
        set
        {
            SetField(ref LoadoutDetailValue, value);
        }
    }

    [UiCommand("confirmDeploy")]
    public void ConfirmDeploy()
    {
        Confirmed?.Invoke();
    }

    [UiCommand("cancelDeploy")]
    public void CancelDeploy()
    {
        Cancelled?.Invoke();
    }
}
