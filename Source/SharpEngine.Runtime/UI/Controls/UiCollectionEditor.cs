using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace SharpEngine.UI;

/// <summary>Presentation and action bindings only. Consumers own values, folding, permissions and transactions.</summary>
public sealed record UiCollectionItem(string Id, string ValueMarkup, string RemoveAction,
    string MoveUpAction = "", string MoveDownAction = "");

public static class UiCollectionEditor
{
    internal sealed class PresentationCache
    {
        internal readonly Dictionary<string, CachedItem> Items = new(StringComparer.Ordinal);
    }

    internal sealed record CachedItem(UiCollectionItem Item, int Index, int Count, bool ReadOnly, XElement Markup);

    private static readonly UiLayoutTemplate Layout = UiLayoutTemplate.LoadEmbedded(
        typeof(UiCollectionEditor).Assembly, "SharpEngine.UI.CollectionEditor.rml");
    private static readonly UiLayoutTemplate ItemLayout = UiLayoutTemplate.LoadEmbedded(
        typeof(UiCollectionEditor).Assembly, "SharpEngine.UI.CollectionItem.rml");

    public static string Render(string Id, string Label, IReadOnlyList<UiCollectionItem> Items,
        string ToggleAction, string AddAction, bool Expanded = true, bool ReadOnly = false,
        bool IsNull = false)
    {
        return Render(Id, Label, Items, ToggleAction, AddAction, Expanded, ReadOnly, IsNull, null);
    }

    internal static string Render(string Id, string Label, IReadOnlyList<UiCollectionItem> Items,
        string ToggleAction, string AddAction, bool Expanded, bool ReadOnly,
        bool IsNull, PresentationCache? Cache)
    {
        if (string.IsNullOrWhiteSpace(Id) || Items.Any(Item => string.IsNullOrWhiteSpace(Item.Id)) ||
            Items.Select(Item => Item.Id).Distinct(StringComparer.Ordinal).Count() != Items.Count)
        {
            throw new ArgumentException("UI_COLLECTION_ID: unique stable control IDs are required");
        }
        var Rows = new List<XElement>();
        if (Expanded)
        {
            for (var Index = 0; Index < Items.Count; Index++)
            {
                var Item = Items[Index];
                CachedItem? Cached = null;
                var Found = Cache?.Items.TryGetValue(Item.Id, out Cached) == true;
                if (Found && Cached is not null && Cached.Item == Item && Cached.Index == Index &&
                    Cached.Count == Items.Count && Cached.ReadOnly == ReadOnly)
                {
                    Rows.Add(Cached.Markup);
                    continue;
                }
                var UpDisabled = ReadOnly || Index == 0 || Item.MoveUpAction.Length == 0;
                var DownDisabled = ReadOnly || Index + 1 == Items.Count || Item.MoveDownAction.Length == 0;
                var RemoveDisabled = ReadOnly || Item.RemoveAction.Length == 0;
                var Row = XElement.Parse(UiPropertyRows.Indent(ItemLayout.Render(default, new JsonObject
                {
                    ["Id"] = Item.Id,
                    ["Index"] = Index,
                    ["UpAction"] = UpDisabled ? string.Empty : Item.MoveUpAction,
                    ["DownAction"] = DownDisabled ? string.Empty : Item.MoveDownAction,
                    ["RemoveAction"] = RemoveDisabled ? string.Empty : Item.RemoveAction,
                    ["UpDisabled"] = UpDisabled,
                    ["DownDisabled"] = DownDisabled,
                    ["RemoveDisabled"] = RemoveDisabled,
                }, new Dictionary<string, IUiLayoutPart>
                {
                    ["Value"] = new MarkupPart(UiPropertyRows.Indent(UiPropertyRows.DisableMarkup(Item.ValueMarkup, ReadOnly))),
                })));
                Rows.Add(Row);
                if (Cache is not null)
                {
                    Cache.Items[Item.Id] = new CachedItem(Item, Index, Items.Count, ReadOnly, Row);
                }
            }
            if (Cache is not null && Cache.Items.Count > Items.Count)
            {
                var ActiveIds = Items.Select(Item => Item.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var StaleId in Cache.Items.Keys.Where(Key => !ActiveIds.Contains(Key)).ToArray())
                {
                    Cache.Items.Remove(StaleId);
                }
            }
        }
        var AddDisabled = ReadOnly || AddAction.Length == 0;
        return Layout.Render(default, new JsonObject
        {
            ["Id"] = Id,
            ["Label"] = Label,
            ["CountText"] = IsNull ? "null" : Items.Count.ToString(CultureInfo.InvariantCulture),
            ["StateClass"] = ReadOnly ? "se-collection-disabled" : string.Empty,
            ["ToggleAction"] = ToggleAction,
            ["Expanded"] = Expanded,
            ["ExpandedState"] = Expanded ? "true" : "false",
            ["ToggleIcon"] = "sharpengine-resource://engine/Resources/Editor/Icons/" +
                (Expanded ? "chevron-down" : "chevron-right") + ".tga",
            ["AddAction"] = AddDisabled ? string.Empty : AddAction,
            ["AddDisabled"] = AddDisabled,
            ["Empty"] = Items.Count == 0,
            ["EmptyText"] = IsNull ? "Null collection" : "Empty collection",
        }, new Dictionary<string, IUiLayoutPart>
        {
            ["Items"] = new RowsPart(Rows),
        });
    }

    private sealed record MarkupPart(string Markup) : IUiLayoutPart
    {
        public string BuildLayout(UiLayoutContext Context) { return Markup; }
    }

    private sealed record RowsPart(IReadOnlyList<XElement> Rows) : IUiLayoutFragment
    {
        public string BuildLayout(UiLayoutContext Context)
        {
            return string.Concat(Rows.Select(Row => Row.ToString(SaveOptions.DisableFormatting)));
        }

        public void WriteTo(XmlWriter Writer, UiLayoutContext Context)
        {
            foreach (var Row in Rows)
            {
                Row.WriteTo(Writer);
            }
        }
    }
}
