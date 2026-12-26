using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.UI;

internal static class MapEditorsValidation
{
    internal static void Run(EditorRuntime Runtime, string Folder,
        Action<bool, string> Check)
    {
        Runtime.RegisteredDataAssetTypes.Register<MapFixture>();
        var Asset = new AssetDescriptor
        {
            Id = "project://validation/maps",
            Type = "Validation.Maps",
            Name = "Maps",
            Source = AssetSource.Project,
        };
        var PathValue = Path.Combine(Folder, "Maps.sdataasset");
        var Fixture = new MapFixture();
        var Original = DataAssetSerializer.Serialize(Fixture, Asset.Id, Asset.Name);
        var SerializedRoot = JsonNode.Parse(Original)!.AsObject();
        var SerializedKeys = SerializedRoot["vectors"]!.AsObject()
            .Select(Property => Property.Key).ToArray();
        Check(SerializedKeys.SequenceEqual(new[] { "a", "z" }) &&
            SerializedRoot["vectors"]!["a"]!.AsArray()[1]!.GetValue<float>() == 2,
            "DataAsset Map serialization sorts keys and writes vector components");
        var RoundTrip = DataAssetSerializer.Parse<MapFixture>(Original, Asset.Id);
        Check(RoundTrip.Vectors["a"] == new Vector3(1, 2, 3),
            "DataAsset Map vector values survive a typed round trip");
        File.WriteAllText(PathValue, Original);
        var Context = new EditorAssetOpenContext(Runtime, Asset, PathValue,
            "data-asset-editor", "map-validation");
        using var Editor = new DataAssetEditorInstance(Context);
        UiWidget Root()
        {
            return Editor.GetPaneUiHost("details")!.Root!;
        }
        JsonObject State()
        {
            return Editor.Describe()["document"]!.AsObject();
        }
        var VectorMap = FindMap(Root(), "Vectors");
        Check(MapKeys(VectorMap).SequenceEqual(new[] { "a", "z" }),
            "A newly opened Map view starts in ordinal key order");
        var Revision = Editor.Describe()["documentRevision"]!.GetValue<ulong>();
        var ViewSource = File.ReadAllText(PathValue);
        Editor.TryHandleAction(RowButtonAction(VectorMap, "z", "up"));
        Check(MapKeys(FindMap(Root(), "Vectors")).SequenceEqual(new[] { "z", "a" }) &&
            Editor.Describe()["documentRevision"]!.GetValue<ulong>() == Revision &&
            !Editor.IsDirty && !Editor.CanExecuteCommand("undo") &&
            File.ReadAllText(PathValue) == ViewSource,
            "DataAsset Map view reordering is transient and never enters document history");

        var AddAction = ButtonAction(FindMap(Root(), "Vectors"), "add");
        Editor.TryHandleAction(AddAction);
        Check(Editor.IsDirty && State()["vectors"]!["New Key"]!.AsArray()
                .All(Value => Value!.Deserialize<float>() == 0),
            "DataAsset Map Add creates a typed vector default in one authoring edit");
        var AddedRevision = Editor.Describe()["documentRevision"]!.GetValue<ulong>();
        Editor.TryHandleAction(AddAction);
        Check(Editor.Describe()["documentRevision"]!.GetValue<ulong>() == AddedRevision,
            "A stale Map Add action cannot modify a changed dictionary");

        var ARow = FindRow(FindMap(Root(), "Vectors"), "a");
        var Axis = DescendantsAndSelf(ARow).OfType<TextInputWidget>().Single(Input =>
            Input.Id.EndsWith("-0", StringComparison.Ordinal));
        Editor.TryHandleAction((Axis.ActionName ?? string.Empty) + "17");
        Check(State()["vectors"]!["a"]!.AsArray()[0]!.GetValue<float>() == 17 &&
            State()["vectors"]!["a"]!.AsArray()[1]!.GetValue<float>() == 2 &&
            State()["vectors"]!["a"]!.AsArray()[2]!.GetValue<float>() == 3,
            "Map vector axis editing preserves the other components");

        var Rename = DescendantsAndSelf(FindRow(FindMap(Root(), "Vectors"), "a"))
            .OfType<TextInputWidget>().Single(Input =>
                Input.Id.EndsWith("-key", StringComparison.Ordinal))
            .ActionName ?? string.Empty;
        Editor.TryHandleAction(Rename + "front/back");
        Check(State()["vectors"]!["front/back"] is not null &&
            MapKeys(FindMap(Root(), "Vectors")).Contains("front/back"),
            "Map keys remain arbitrary JSON object keys and support slash characters");

        var ColorMap = FindMap(Root(), "Colors");
        var Picker = DescendantsAndSelf(ColorMap).OfType<ColorPickerWidget>().Single();
        Editor.TryHandleAction((Picker.ActionName ?? string.Empty) + "[0.2,0.4,0.6,0.8]");
        Check(State()["colors"]!["accent"] is JsonObject &&
            State()["colors"]!["accent"]!["a"]!.GetValue<float>() == 0.8f,
            "DataAsset Map colors commit one RGBA update without changing their serialized object shape");

        var NestedMap = FindMap(Root(), "Value");
        Check(MapKeys(NestedMap).SequenceEqual(new[] { "inner" }),
            "Nested dictionary values render as a child Map editor");
        Editor.TryHandleAction(ButtonAction(NestedMap, "add"));
        Check(State()["nested"]!["outer"]!["New Key"]!.GetValue<float>() == 0,
            "Nested Map Add updates only the nested dictionary");
        var OptionalMap = FindMap(Root(), "Optional");
        Check(DescendantsAndSelf(OptionalMap).OfType<TextWidget>().Any(Text => Text.Text == "Null map"),
            "A null DataAsset Map is distinguished from an empty Map");
        Editor.TryHandleAction(ButtonAction(OptionalMap, "add"));
        Check(State()["optional"]!["New Key"]!.GetValue<int>() == 0,
            "Adding to a null Map initializes it with one typed entry");
        Editor.ExecuteCommand("undo");
        Check(State()["optional"] is null,
            "Undo restores null distinctly from an empty Map");

        Editor.Save();
        var SavedRoot = JsonNode.Parse(File.ReadAllText(PathValue))!.AsObject();
        Check(SavedRoot["vectors"]!.AsObject().Select(Property => Property.Key)
                .SequenceEqual(new[] { "New Key", "front/back", "z" }),
            "Saving normalizes Map storage by key without adopting editor view order");
        using var Reopened = new DataAssetEditorInstance(Context);
        Check(Reopened.Describe()["document"]!["vectors"]!["front/back"] is not null &&
            MapKeys(FindMap(Reopened.GetPaneUiHost("details")!.Root!, "Vectors"))
                .SequenceEqual(new[] { "New Key", "front/back", "z" }),
            "Save and reopen preserve authoritative Map content and deterministic initial view order");

        var ReadOnlyAsset = new AssetDescriptor
        {
            Id = Asset.Id,
            Type = Asset.Type,
            Name = Asset.Name,
            ReadOnly = true,
        };
        using var ReadOnly = new DataAssetEditorInstance(new EditorAssetOpenContext(Runtime,
            ReadOnlyAsset, PathValue, "data-asset-editor", "map-readonly-validation"));
        var ReadOnlyRoot = ReadOnly.GetPaneUiHost("details")!.Root!;
        var ReadOnlyMap = FindMap(ReadOnlyRoot, "Vectors");
        var ReadOnlyFirstRow = FindRow(ReadOnlyMap, "New Key");
        var ReadOnlyDownButton = DescendantsAndSelf(ReadOnlyFirstRow).OfType<ButtonWidget>()
            .Single(Button => Button.Id == ReadOnlyFirstRow.Id + "-down");
        Check(DescendantsAndSelf(ReadOnlyFirstRow).OfType<TextInputWidget>().All(Input => !Input.Enabled) &&
            ReadOnlyDownButton.Enabled &&
            !string.IsNullOrEmpty(ReadOnlyDownButton.ActionName),
            "Read-only Maps disable data entry but retain visual ordering controls");
        ReadOnly.TryHandleAction(RowButtonAction(ReadOnlyMap, "New Key", "down"));
        Check(MapKeys(FindMap(ReadOnly.GetPaneUiHost("details")!.Root!, "Vectors"))
                .SequenceEqual(new[] { "front/back", "New Key", "z" }) &&
            !ReadOnly.IsDirty,
            "Read-only Map visual ordering remains transient and usable");

        var HasDescriptor = Runtime.RegisteredDataAssetTypes.TryGet(Asset.Type, out var Descriptor);
        Check(HasDescriptor &&
            Descriptor!.Schema()["properties"]!["vectors"]!["type"]!.GetValue<string>() == "object" &&
            Descriptor.Schema()["properties"]!["vectors"]!["additionalProperties"]!["type"]!
                .GetValue<string>() == "array",
            "DataAsset Map schema publishes additionalProperties with typed vector values");
    }

    private static IEnumerable<UiWidget> DescendantsAndSelf(UiWidget? Root)
    {
        if (Root is null)
        {
            yield break;
        }
        var Stack = new Stack<UiWidget>();
        Stack.Push(Root);
        while (Stack.Count > 0)
        {
            var Current = Stack.Pop();
            yield return Current;
            for (var Index = Current.Children.Count - 1; Index >= 0; Index--)
            {
                Stack.Push(Current.Children[Index]);
            }
        }
    }

    private static PanelWidget FindMap(UiWidget Root, string Label)
    {
        return DescendantsAndSelf(Root).OfType<PanelWidget>().Single(Panel =>
            Panel.Id.StartsWith("dataAsset-map-", StringComparison.Ordinal) &&
            DescendantsAndSelf(Panel).OfType<ButtonWidget>().Any(Button =>
                Button.Id == Panel.Id + "-toggle" && Button.Text == Label));
    }

    private static string[] MapKeys(UiWidget Map)
    {
        var EntryPrefix = Map.Id + "-entry-";
        return DescendantsAndSelf(Map).OfType<TextInputWidget>()
            .Where(Input => Input.Id.StartsWith(EntryPrefix, StringComparison.Ordinal) &&
                Input.Id.EndsWith("-key", StringComparison.Ordinal))
            .Select(Input => Input.Value)
            .ToArray();
    }

    private static PanelWidget FindRow(UiWidget Map, string Key)
    {
        var EntryPrefix = Map.Id + "-entry-";
        return DescendantsAndSelf(Map).OfType<PanelWidget>().Single(Panel =>
            Panel.Id.StartsWith(EntryPrefix, StringComparison.Ordinal) &&
            DescendantsAndSelf(Panel).OfType<TextInputWidget>().Any(Input =>
                Input.Id == Panel.Id + "-key" && Input.Value == Key));
    }

    private static string ButtonAction(UiWidget Map, string Operation)
    {
        return DescendantsAndSelf(Map).OfType<ButtonWidget>().Single(Button =>
            Button.Id == Map.Id + "-" + Operation).ActionName ?? string.Empty;
    }

    private static string RowButtonAction(UiWidget Map, string Key, string Operation)
    {
        var Row = FindRow(Map, Key);
        return DescendantsAndSelf(Row).OfType<ButtonWidget>().Single(Button =>
            Button.Id == Row.Id + "-" + Operation).ActionName ?? string.Empty;
    }
}

[DataAssetType("Validation.Maps")]
public sealed class MapFixture : DataAsset
{
    public Dictionary<string, Vector3> Vectors
    {
        get;
        set;
    } = new()
    {
        ["z"] = new Vector3(9, 8, 7),
        ["a"] = new Vector3(1, 2, 3),
    };

    public Dictionary<string, Dictionary<string, float>> Nested
    {
        get;
        set;
    } = new()
    {
        ["outer"] = new Dictionary<string, float>
        {
            ["inner"] = 2,
        },
    };

    public Dictionary<string, Color> Colors
    {
        get;
        set;
    } = new()
    {
        ["accent"] = new Color(0.1f, 0.2f, 0.3f, 1),
    };

    public Dictionary<string, int>? Optional
    {
        get;
        set;
    }
}
