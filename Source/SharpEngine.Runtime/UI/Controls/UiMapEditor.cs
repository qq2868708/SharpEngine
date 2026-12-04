using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace SharpEngine.UI;

/// <summary>Presentation and action bindings only; map values and view order belong to each consumer.</summary>
public sealed record UiMapEntry(string Id, string KeyMarkup, string ValueMarkup,
    string RemoveAction, string MoveUpAction = "", string MoveDownAction = "");

public static class UiMapEditor
{
    internal sealed class PresentationCache
    {
        internal readonly Dictionary<string, CachedEntry> Entries = new(StringComparer.Ordinal);
    }

    internal sealed record CachedEntry(UiMapEntry Entry, int Index, int Count, bool ReadOnly, XElement Markup);

    private static readonly UiLayoutTemplate Layout = UiLayoutTemplate.LoadEmbedded(
        typeof(UiMapEditor).Assembly, "SharpEngine.UI.MapEditor.rml");
    private static readonly UiLayoutTemplate EntryLayout = UiLayoutTemplate.LoadEmbedded(
        typeof(UiMapEditor).Assembly, "SharpEngine.UI.MapEntry.rml");

    public static string Render(string Id, string Label, IReadOnlyList<UiMapEntry> Entries,
        string ToggleAction, string AddAction, bool Expanded = true, bool ReadOnly = false,
        bool IsNull = false)
    {
        return Render(Id, Label, Entries, ToggleAction, AddAction, Expanded, ReadOnly, IsNull, null);
    }

    internal static string Render(string Id, string Label, IReadOnlyList<UiMapEntry> Entries,
        string ToggleAction, string AddAction, bool Expanded, bool ReadOnly,
        bool IsNull, PresentationCache? Cache)
    {
        if (string.IsNullOrWhiteSpace(Id) || Entries.Any(Entry => string.IsNullOrWhiteSpace(Entry.Id)) ||
            Entries.Select(Entry => Entry.Id).Distinct(StringComparer.Ordinal).Count() != Entries.Count)
        {
            throw new ArgumentException("UI_MAP_ID: unique stable entry IDs are required");
        }
        var Rows = new List<XElement>();
        if (Expanded)
        {
            for (var Index = 0; Index < Entries.Count; Index++)
            {
                var Entry = Entries[Index];
                CachedEntry? Cached = null;
                var Found = Cache?.Entries.TryGetValue(Entry.Id, out Cached) == true;
                if (Found && Cached is not null && Cached.Entry == Entry && Cached.Index == Index &&
                    Cached.Count == Entries.Count && Cached.ReadOnly == ReadOnly)
                {
                    Rows.Add(Cached.Markup);
                    continue;
                }
                var RemoveDisabled = ReadOnly || Entry.RemoveAction.Length == 0;
                var UpDisabled = Index == 0 || Entry.MoveUpAction.Length == 0;
                var DownDisabled = Index + 1 == Entries.Count || Entry.MoveDownAction.Length == 0;
                var Row = XElement.Parse(UiPropertyRows.Indent(EntryLayout.Render(default, new JsonObject
                {
                    ["Id"] = Entry.Id,
                    ["RemoveAction"] = RemoveDisabled ? string.Empty : Entry.RemoveAction,
                    ["UpAction"] = UpDisabled ? string.Empty : Entry.MoveUpAction,
                    ["DownAction"] = DownDisabled ? string.Empty : Entry.MoveDownAction,
                    ["RemoveDisabled"] = RemoveDisabled,
                    ["UpDisabled"] = UpDisabled,
                    ["DownDisabled"] = DownDisabled,
                }, new Dictionary<string, IUiLayoutPart>
                {
                    ["Key"] = new MarkupPart(UiPropertyRows.DisableMarkup(Entry.KeyMarkup, ReadOnly)),
                    ["Value"] = new MarkupPart(UiPropertyRows.Indent(UiPropertyRows.DisableMarkup(Entry.ValueMarkup, ReadOnly))),
                })));
                Rows.Add(Row);
                if (Cache is not null)
                {
                    Cache.Entries[Entry.Id] = new CachedEntry(Entry, Index, Entries.Count, ReadOnly, Row);
                }
            }
            if (Cache is not null && Cache.Entries.Count > Entries.Count)
            {
                var ActiveIds = Entries.Select(Entry => Entry.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var StaleId in Cache.Entries.Keys.Where(Key => !ActiveIds.Contains(Key)).ToArray())
                {
                    Cache.Entries.Remove(StaleId);
                }
            }
        }
        var AddDisabled = ReadOnly || AddAction.Length == 0;
        return Layout.Render(default, new JsonObject
        {
            ["Id"] = Id,
            ["Label"] = Label,
            ["CountText"] = IsNull ? "null" : Entries.Count.ToString(CultureInfo.InvariantCulture),
            ["StateClass"] = ReadOnly ? "se-map-disabled" : string.Empty,
            ["ToggleAction"] = ToggleAction,
            ["Expanded"] = Expanded,
            ["ExpandedState"] = Expanded ? "true" : "false",
            ["ToggleIcon"] = "sharpengine-resource://engine/Resources/Editor/Icons/" +
                (Expanded ? "chevron-down" : "chevron-right") + ".tga",
            ["AddAction"] = AddDisabled ? string.Empty : AddAction,
            ["AddDisabled"] = AddDisabled,
            ["Empty"] = Entries.Count == 0,
            ["EmptyText"] = IsNull ? "Null map" : "Empty map",
        }, new Dictionary<string, IUiLayoutPart>
        {
            ["Entries"] = new RowsPart(Rows),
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
