using SharpEngine.Assets;
using SharpEngine.UI;

namespace UiShowcase.Runtime;

public sealed class InventoryItemEntry
{
    public InventoryItemEntry(
        string Id,
        string Name,
        string Category,
        string Rarity,
        int Power,
        string SlotKind,
        string RarityColorHex,
        string Summary)
    {
        this.Id = Id;
        this.Name = Name;
        this.Category = Category;
        this.Rarity = Rarity;
        this.Power = Power;
        this.SlotKind = SlotKind;
        this.RarityColorHex = RarityColorHex;
        this.Summary = Summary;
    }

    public string Id
    {
        get;
    }

    public string Name
    {
        get;
    }

    public string Category
    {
        get;
    }

    public string Rarity
    {
        get;
    }

    public int Power
    {
        get;
    }

    public string SlotKind
    {
        get;
    }

    public string RarityColorHex
    {
        get;
    }

    public string Summary
    {
        get;
    }
}

public sealed class SkillTreeNode
{
    public SkillTreeNode(
        string Key,
        string Name,
        string BonusText,
        bool Expanded,
        List<SkillTreeNode>? Children = null)
    {
        this.Key = Key;
        this.Name = Name;
        this.BonusText = BonusText;
        this.Expanded = Expanded;
        this.Children = Children ?? new List<SkillTreeNode>();
    }

    public string Key
    {
        get;
    }

    public string Name
    {
        get;
    }

    public string BonusText
    {
        get;
    }

    public bool Expanded
    {
        get;
        set;
    }

    public List<SkillTreeNode> Children
    {
        get;
    }
}

public static class ShowcaseAssetUris
{
    public const string DarkTheme = "project://ui/showcase-dark-theme";
    public const string LightTheme = "project://ui/showcase-light-theme";
    public const string Styles = "project://ui/showcase-styles";
    public const string StatCard = "project://ui/stat-card";
    public const string Dashboard = "project://ui/showcase-dashboard";
    public const string ConfirmModal = "project://ui/confirm-modal";
}

public static class ShowcaseThemeCatalog
{
    public static UiThemeTokens? TryLoadThemeTokens(string? ProjectRoot, AssetRegistry? Assets, bool UseLightTheme)
    {
        var AssetUri = UseLightTheme ? ShowcaseAssetUris.LightTheme : ShowcaseAssetUris.DarkTheme;
        if (Assets is not null)
        {
            var Descriptor = Assets.Find(AssetUri);
            var ResolvedPath = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
            if (!string.IsNullOrWhiteSpace(ResolvedPath) && File.Exists(ResolvedPath))
            {
                return UiThemeAsset.Load(ResolvedPath).ToThemeTokens();
            }
        }
        if (!string.IsNullOrWhiteSpace(ProjectRoot))
        {
            var FileName = UseLightTheme ? "ShowcaseLight.suitheme" : "ShowcaseDark.suitheme";
            var DirectPath = Path.Combine(ProjectRoot, "Content", "UI", FileName);
            if (File.Exists(DirectPath))
            {
                return UiThemeAsset.Load(DirectPath).ToThemeTokens();
            }
        }
        return null;
    }
}
