using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiPackagedStylesValidation
{
    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Folder = Directory.CreateDirectory(Path.Combine(Root, "UiPackagedStyles"));
        var EngineDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Engine"));
        var EngineAssetsDir = Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "Assets"));
        Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "UI"));
        File.WriteAllText(Path.Combine(EngineDir.FullName, "engine.json"),
            "{\"schemaVersion\":2,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(EngineAssetsDir.FullName, "assets.json"),
            "{\"schemaVersion\":2,\"assets\":[]}");

        var ProjectDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Project"));
        var UiDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "UI"));
        var AssetsDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "Assets"));

        var ThemeAsset = UiThemeAsset.Create(
            "Custom Brand Theme",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["brand.badge"] = "#112233ff",
                ["text.primary"] = "#eeeeeeff",
            },
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["headline"] = 28.0f,
            },
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["card"] = 10.0f,
            },
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["gap"] = 12.0f,
            });
        File.WriteAllText(Path.Combine(UiDir.FullName, "Brand.suitheme"), ThemeAsset.Serialize());

        var BaseStyles = UiStyleAsset.Create(
            "Base Styles",
            "project://ui/brand-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["badge"] = new UiStylePresetData
                {
                    TargetKind = "Text",
                    Normal = new UiStyleStateData
                    {
                        Background = "brand.badge",
                        TextColor = "#aa1111ff",
                    },
                    FontSize = "headline",
                },
            });
        File.WriteAllText(Path.Combine(UiDir.FullName, "Base.suistyle"), BaseStyles.Serialize());

        var OverrideStyles = UiStyleAsset.Create(
            "Override Styles",
            "project://ui/brand-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["badge"] = new UiStylePresetData
                {
                    TargetKind = "Text",
                    Normal = new UiStyleStateData
                    {
                        Background = "brand.badge",
                        TextColor = "#22cc44ff",
                    },
                    FontSize = "headline",
                },
            });
        File.WriteAllText(Path.Combine(UiDir.FullName, "Override.suistyle"), OverrideStyles.Serialize());

        var Doc = UiDocumentAsset.Create(
            "Styled Screen",
            new UiWidgetNode
            {
                Id = "root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "preset-badge",
                        Type = "Text",
                        StyleId = "badge",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Preset",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "local-badge",
                        Type = "Text",
                        StyleId = "badge",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Local Override",
                        },
                        LocalStyle = new UiWidgetLocalStyleData
                        {
                            TextColor = "#abcdef",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "plain",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Unstyled",
                        },
                    },
                ],
            },
            Theme: "project://ui/brand-theme",
            Styles: ["project://ui/base-style", "project://ui/override-style"]);
        File.WriteAllText(Path.Combine(UiDir.FullName, "Styled.sui"), Doc.Serialize());
        File.WriteAllText(Path.Combine(ProjectDir.FullName, "Styles.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/brand-theme","type":"UiTheme","path":"UI/Brand.suitheme","importer":"SharpEngine.UiThemeJson"},
              {"id":"ui/base-style","type":"UiStyle","path":"UI/Base.suistyle","importer":"SharpEngine.UiStyleJson"},
              {"id":"ui/override-style","type":"UiStyle","path":"UI/Override.suistyle","importer":"SharpEngine.UiStyleJson"},
              {"id":"ui/styled","type":"UiDocument","path":"UI/Styled.sui","importer":"SharpEngine.UiDocumentJson"}
            ]}
            """);

        var Assets = AssetRegistry.Load(EngineDir.FullName, ProjectDir.FullName);
        var Instantiator = new UiScreenInstantiator(Assets);
        using var Instance = Instantiator.Instantiate(Doc);
        var Host = new UiHost("styles", "main")
        {
            Theme = Instance.Theme,
            Root = Instance.Root,
        };

        var PresetText = Host.FindById("preset-badge") as TextWidget;
        var LocalText = Host.FindById("local-badge") as TextWidget;
        var PlainText = Host.FindById("plain") as TextWidget;

        Check(PresetText is not null && PresetText.Style?.Normal.TextColor == UiColor.Parse("#22cc44ff", UiColor.Transparent),
            "Later referenced .suistyle preset wins cleanly over earlier presets with the same StyleId");
        Check(MathF.Abs((PresetText?.Style?.FontSize ?? 0.0f) - 28.0f) < 0.01f,
            "Style presets resolve fontSize token references against the document .suitheme");
        Check(LocalText?.LocalStyle.TextColor == UiColor.Parse("#abcdefff", UiColor.Transparent),
            "Whitelisted LocalStyle overrides apply directly on top of the resolved StyleId preset");
        Check(PlainText is not null && PlainText.Style is null,
            "Nodes without a matching StyleId remain isolated from other widget presets");

        var RejectedInvalidHex = false;
        try
        {
            UiThemeAsset.Parse("{\"schemaVersion\":1,\"name\":\"Bad\",\"colors\":{\"bad\":\"not-a-color\"},\"fontSizes\":{},\"radii\":{},\"spacing\":{}}");
        }
        catch (InvalidDataException)
        {
            RejectedInvalidHex = true;
        }
        Check(RejectedInvalidHex, "Theme assets reject malformed color literals at parse time");

        var RejectedSelectorStyle = false;
        try
        {
            UiDocumentAsset.Parse("{\"schemaVersion\":2,\"name\":\"Legacy\",\"root\":{\"id\":\"r\",\"type\":\"Panel\",\"styleSheet\":\".bad {}\"}}");
        }
        catch (InvalidDataException)
        {
            RejectedSelectorStyle = true;
        }
        Check(RejectedSelectorStyle, "Schema v2 rejects arbitrary/unknown styling fields and selectors");
    }
}
