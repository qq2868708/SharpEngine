using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiCompositionAuthoringValidation
{
    private sealed class TestSlotContentViewModel
    {
        public string Title
        {
            get;
            set;
        } = "Initial Caption";

        public bool ShowNotice
        {
            get;
            set;
        } = true;

        public IReadOnlyList<string> Items
        {
            get;
        } = ["Alpha", "Beta", "Gamma"];
    }

    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Folder = Directory.CreateDirectory(Path.Combine(Root, "UiCompositionAuthoring"));
        var EngineDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Engine"));
        var EngineAssetsDir = Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "Assets"));
        Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "UI"));
        File.WriteAllText(Path.Combine(EngineDir.FullName, "engine.json"),
            "{\"schemaVersion\":2,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(EngineDir.FullName, "Content", "UI", "Default.suitheme"),
            UiThemeAsset.CreateDefault().Serialize());
        File.WriteAllText(Path.Combine(EngineDir.FullName, "Content", "UI", "Default.suistyle"),
            UiStyleAsset.Create("Default", "engine://ui/default-theme",
                new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)).Serialize());
        File.WriteAllText(Path.Combine(EngineAssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/default-theme","type":"UiTheme","path":"UI/Default.suitheme","importer":"SharpEngine.UiThemeJson"},
              {"id":"ui/default-styles","type":"UiStyle","path":"UI/Default.suistyle","importer":"SharpEngine.UiStyleJson"}
            ]}
            """);

        var ProjectDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Project"));
        var UiDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "UI"));
        var AssetsDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "Assets"));

        var CardDoc = UiDocumentAsset.Create(
            "Card Component",
            new UiWidgetNode
            {
                Id = "card-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "card-title",
                        Type = "Text",
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["Text"] = new UiPropertyBindingData("Title", UiBindingMode.OneWay),
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "card-body",
                        Type = "Slot",
                        Props = new UiWidgetPropsData
                        {
                            SlotName = "Extra",
                        },
                    },
                ],
            },
            Parameters: [new UiParameterDefinition("Title", "string", JsonValue.Create("Default Title"))]);
        var CardPath = Path.Combine(UiDir.FullName, "Card.sui");
        File.WriteAllText(CardPath, CardDoc.Serialize());
        var CardBytes = File.ReadAllBytes(CardPath);

        var CycleDoc = UiDocumentAsset.Create(
            "Cycle",
            new UiWidgetNode
            {
                Id = "cycle-root",
                Type = "WidgetUse",
                Props = new UiWidgetPropsData
                {
                    ComponentAsset = "project://ui/cycle",
                },
            });
        File.WriteAllText(Path.Combine(UiDir.FullName, "Cycle.sui"), CycleDoc.Serialize());

        var ScreenDoc = UiDocumentAsset.Create(
            "Main Screen",
            new UiWidgetNode
            {
                Id = "screen-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "use-a",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/card",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["Title"] = "Card A",
                            },
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "use-b",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/card",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["Title"] = "Card B",
                            },
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "if-notice",
                        Type = "If",
                        Props = new UiWidgetPropsData
                        {
                            ConditionPath = "ShowNotice",
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "notice-label",
                                Type = "Text",
                                Props = new UiWidgetPropsData
                                {
                                    Text = "Notice Active",
                                },
                            },
                        ],
                    },
                    new UiWidgetNode
                    {
                        Id = "repeat-items",
                        Type = "Repeat",
                        Props = new UiWidgetPropsData
                        {
                            ItemsPath = "Items",
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "item-label",
                                Type = "Text",
                                Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                                {
                                    ["Text"] = new UiPropertyBindingData("$item", UiBindingMode.OneWay),
                                },
                            },
                        ],
                    },
                ],
            });
        var ScreenPath = Path.Combine(UiDir.FullName, "Screen.sui");
        File.WriteAllText(ScreenPath, ScreenDoc.Serialize());
        File.WriteAllText(Path.Combine(ProjectDir.FullName, "Comp.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/card","type":"UiDocument","path":"UI/Card.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/cycle","type":"UiDocument","path":"UI/Cycle.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/screen","type":"UiDocument","path":"UI/Screen.sui","importer":"SharpEngine.UiDocumentJson"}
            ]}
            """);

        var Assets = AssetRegistry.Load(EngineDir.FullName, ProjectDir.FullName);
        var Instantiator = new UiScreenInstantiator(Assets);
        var Vm = new TestSlotContentViewModel();
        var Parts = new Dictionary<string, UiWidget>(StringComparer.Ordinal)
        {
            ["Extra"] = new TextWidget
            {
                Id = "extra-slot-child",
                Text = "Slotted!",
            },
        };

        using var Instance = Instantiator.Instantiate(ScreenDoc, Vm, WidgetSlots: Parts);
        Instance.Session.RefreshAll();

        var Texts = CollectTexts(Instance.Root);
        Check(Texts.Contains("Card A") && Texts.Contains("Card B"),
            "Encapsulated WidgetUse nodes instantiate independent component trees with isolated parameter overrides");
        Check(Texts.Contains("Notice Active") && Texts.Contains("Alpha") && Texts.Contains("Beta") && Texts.Contains("Gamma"),
            "If and Repeat composition nodes conditionally show children and instantiate one item tree per item");
        Check(File.ReadAllBytes(CardPath).SequenceEqual(CardBytes),
            "Instantiating reusable WidgetUse components never mutates the shared component asset file");

        using var CycleInstance = Instantiator.Instantiate(CycleDoc);
        Check(CycleInstance.Diagnostics.Any(D => D.Code == "SEUI_WIDGET_CYCLE"),
            "Cyclic WidgetUse references are detected and reported without infinite recursion");
    }

    private static List<string> CollectTexts(UiWidget Root)
    {
        var Result = new List<string>();
        Collect(Root, Result);
        return Result;
    }

    private static void Collect(UiWidget Node, List<string> Output)
    {
        if (Node is TextWidget Text && Node.Visible)
        {
            Output.Add(Text.Text);
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            Collect(Node.Children[Index], Output);
        }
    }
}
