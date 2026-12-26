using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// End-to-end validation of pure-C# retained runtime UI on the real Game target.
/// Launches Engine.exe with a fixture project whose Runtime Module presents retained
/// .sui v2 + .suitheme + .suistyle screens bound to a source-generated [UiViewModel],
/// then verifies live UI state, input interactions, and GPU pixels over the Game MCP pipe.
/// </summary>
internal static class GameUiValidation
{
    private const string ScreenAssetId = "project://ui/screen";
    private const string FillerAssetId = "project://ui/filler";
    private const string ComposedAssetId = "project://ui/composed";

    internal static string CreateProject(string Root, string Configuration)
    {
        var Folder = Path.Combine(Root, "Saved/Validation/GameUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/UI"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/Worlds"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/Assets"));
        Directory.CreateDirectory(Path.Combine(Folder, "Source/GameUi"));
        File.Copy(Path.Combine(Root, "Templates/BasicProject/Directory.Build.props"),
            Path.Combine(Folder, "Directory.Build.props"), true);
        File.Copy(Path.Combine(Root, "Content/Worlds/Main.sworld"),
            Path.Combine(Folder, "Content/Worlds/Main.sworld"), true);
        File.Copy(Path.Combine(Root, "Resources/Editor/Icons/play.tga"),
            Path.Combine(Folder, "Content/UI/Play.tga"), true);
        File.Copy(Path.Combine(Root, "Resources/Editor/Icons/style.tga"),
            Path.Combine(Folder, "Content/UI/Style.tga"), true);

        var JsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };

        File.WriteAllText(Path.Combine(Folder, "Content/UI/GameUi.suitheme"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-theme-v1.json",
            ["schemaVersion"] = 1,
            ["name"] = "Game UI Theme",
            ["colors"] = new JsonObject
            {
                ["bg.screen"] = "#123456ff",
                ["bg.card"] = "#1d2733ff",
                ["bg.cardHover"] = "#2b3a4aff",
                ["bg.input"] = "#0e151dff",
                ["border.card"] = "#3aa78fff",
                ["accent.primary"] = "#3aa78fff",
                ["accent.hover"] = "#4ec3a9ff",
                ["accent.pressed"] = "#2f8c78ff",
                ["text.caption"] = "#ffeeaaff",
                ["text.primary"] = "#e6eef8ff",
                ["text.accent"] = "#8fd3c1ff",
                ["text.muted"] = "#7b8d9eff",
            },
            ["fontSizes"] = new JsonObject
            {
                ["body"] = 16,
                ["label"] = 20,
                ["caption"] = 26,
            },
            ["radii"] = new JsonObject
            {
                ["sm"] = 4,
                ["md"] = 8,
            },
            ["spacing"] = new JsonObject
            {
                ["sm"] = 6,
                ["md"] = 12,
                ["lg"] = 20,
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/GameUi.suistyle"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-style-v1.json",
            ["schemaVersion"] = 1,
            ["name"] = "Game UI Styles",
            ["theme"] = "project://ui/theme",
            ["styles"] = new JsonObject
            {
                ["screen.bg"] = new JsonObject
                {
                    ["targetKind"] = "VerticalStack",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "bg.screen",
                    },
                    ["padding"] = new JsonArray(20, 20, 20, 20),
                },
                ["txt.caption"] = new JsonObject
                {
                    ["targetKind"] = "Text",
                    ["normal"] = new JsonObject
                    {
                        ["textColor"] = "text.caption",
                    },
                    ["fontSize"] = "caption",
                },
                ["txt.label"] = new JsonObject
                {
                    ["targetKind"] = "Text",
                    ["normal"] = new JsonObject
                    {
                        ["textColor"] = "text.primary",
                    },
                    ["fontSize"] = "label",
                },
                ["txt.count"] = new JsonObject
                {
                    ["targetKind"] = "Text",
                    ["normal"] = new JsonObject
                    {
                        ["textColor"] = "text.accent",
                    },
                    ["fontSize"] = "body",
                },
                ["card.row"] = new JsonObject
                {
                    ["targetKind"] = "HorizontalStack",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "bg.card",
                        ["borderColor"] = "border.card",
                    },
                    ["padding"] = new JsonArray(12, 10, 12, 10),
                    ["borderThickness"] = 2,
                    ["cornerRadius"] = "md",
                },
                ["btn.activate"] = new JsonObject
                {
                    ["targetKind"] = "Button",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "accent.primary",
                        ["textColor"] = "#101418ff",
                    },
                    ["hovered"] = new JsonObject
                    {
                        ["background"] = "accent.hover",
                        ["textColor"] = "#101418ff",
                    },
                    ["pressed"] = new JsonObject
                    {
                        ["background"] = "accent.pressed",
                        ["textColor"] = "#101418ff",
                    },
                    ["cornerRadius"] = "sm",
                    ["padding"] = new JsonArray(12, 6, 12, 6),
                },
                ["input.box"] = new JsonObject
                {
                    ["targetKind"] = "NumberInput",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "bg.input",
                        ["borderColor"] = "border.card",
                        ["textColor"] = "text.primary",
                    },
                    ["borderThickness"] = 1,
                    ["cornerRadius"] = "sm",
                    ["padding"] = new JsonArray(8, 4, 8, 4),
                    ["fontSize"] = "body",
                },
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Filler.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Filler Screen",
            ["theme"] = "project://ui/theme",
            ["styles"] = new JsonArray("project://ui/style"),
            ["root"] = new JsonObject
            {
                ["id"] = "filler",
                ["type"] = "VerticalStack",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "fillerLabel",
                        ["type"] = "Text",
                        ["props"] = new JsonObject { ["text"] = "filler" },
                    },
                },
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Screen.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Runtime Screen",
            ["theme"] = "project://ui/theme",
            ["styles"] = new JsonArray("project://ui/style"),
            ["root"] = new JsonObject
            {
                ["id"] = "screen",
                ["type"] = "VerticalStack",
                ["styleId"] = "screen.bg",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "caption",
                        ["type"] = "Text",
                        ["styleId"] = "txt.caption",
                        ["props"] = new JsonObject { ["text"] = "Project screen" },
                    },
                },
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/ButtonCard.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Reusable Action Card",
            ["theme"] = "project://ui/theme",
            ["styles"] = new JsonArray("project://ui/style"),
            ["parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "Title", ["type"] = "string", ["defaultValue"] = "Action" },
                new JsonObject { ["name"] = "Icon", ["type"] = "string", ["defaultValue"] = "UI/Play.tga" },
            },
            ["root"] = new JsonObject
            {
                ["id"] = "card-row",
                ["type"] = "HorizontalStack",
                ["styleId"] = "card.row",
                ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 640, ["heightMode"] = "Auto" },
                ["props"] = new JsonObject { ["gap"] = 12 },
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "card-icon",
                        ["type"] = "Image",
                        ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 28, ["heightMode"] = "Fixed", ["height"] = 28 },
                        ["props"] = new JsonObject { ["imageAsset"] = "UI/Play.tga" },
                        ["bindings"] = new JsonObject
                        {
                            ["ImageAsset"] = new JsonObject { ["path"] = "Icon", ["mode"] = "OneWay" },
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "card-title",
                        ["type"] = "Text",
                        ["styleId"] = "txt.label",
                        ["slot"] = new JsonObject { ["widthMode"] = "Fill", ["heightMode"] = "Auto", ["verticalAlignment"] = "Center" },
                        ["bindings"] = new JsonObject
                        {
                            ["Text"] = new JsonObject { ["path"] = "Title", ["mode"] = "OneWay" },
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "card-actions",
                        ["type"] = "Slot",
                        ["props"] = new JsonObject { ["slotName"] = "Actions" },
                    },
                },
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Composed.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Composed Screen",
            ["referenceSize"] = new JsonObject { ["width"] = 1280, ["height"] = 720 },
            ["theme"] = "project://ui/theme",
            ["styles"] = new JsonArray("project://ui/style"),
            ["viewModelContract"] = "game.composed@1",
            ["root"] = new JsonObject
            {
                ["id"] = "root-canvas",
                ["type"] = "Canvas",
                ["slot"] = new JsonObject { ["widthMode"] = "Fill", ["heightMode"] = "Fill" },
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "screen",
                        ["type"] = "VerticalStack",
                        ["styleId"] = "screen.bg",
                        ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 740, ["heightMode"] = "Auto" },
                        ["props"] = new JsonObject { ["gap"] = 10 },
                        ["children"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["id"] = "caption",
                                ["type"] = "Text",
                                ["styleId"] = "txt.caption",
                                ["bindings"] = new JsonObject
                                {
                                    ["Text"] = new JsonObject { ["path"] = "title", ["mode"] = "OneWay" },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "primary-card",
                                ["type"] = "WidgetUse",
                                ["props"] = new JsonObject
                                {
                                    ["componentAsset"] = "project://ui/button-card",
                                    ["parameterOverrides"] = new JsonObject
                                    {
                                        ["Title"] = "Primary Action",
                                        ["Icon"] = "UI/Play.tga",
                                    },
                                },
                                ["children"] = new JsonArray
                                {
                                    new JsonObject
                                    {
                                        ["id"] = "primary-actions",
                                        ["type"] = "HorizontalStack",
                                        ["props"] = new JsonObject { ["slotName"] = "Actions", ["gap"] = 10 },
                                        ["children"] = new JsonArray
                                        {
                                            new JsonObject
                                            {
                                                ["id"] = "primary-count",
                                                ["type"] = "Text",
                                                ["styleId"] = "txt.count",
                                                ["bindings"] = new JsonObject
                                                {
                                                    ["Text"] = new JsonObject { ["path"] = "primaryCountText", ["mode"] = "OneWay" },
                                                },
                                            },
                                            new JsonObject
                                            {
                                                ["id"] = "primary-hit",
                                                ["type"] = "Button",
                                                ["styleId"] = "btn.activate",
                                                ["props"] = new JsonObject { ["text"] = "Activate" },
                                                ["command"] = new JsonObject { ["name"] = "clickPrimary" },
                                            },
                                        },
                                    },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "secondary-card",
                                ["type"] = "WidgetUse",
                                ["props"] = new JsonObject
                                {
                                    ["componentAsset"] = "project://ui/button-card",
                                    ["parameterOverrides"] = new JsonObject
                                    {
                                        ["Title"] = "Secondary Action",
                                        ["Icon"] = "UI/Style.tga",
                                    },
                                },
                                ["children"] = new JsonArray
                                {
                                    new JsonObject
                                    {
                                        ["id"] = "secondary-actions",
                                        ["type"] = "HorizontalStack",
                                        ["props"] = new JsonObject { ["slotName"] = "Actions", ["gap"] = 10 },
                                        ["children"] = new JsonArray
                                        {
                                            new JsonObject
                                            {
                                                ["id"] = "secondary-count",
                                                ["type"] = "Text",
                                                ["styleId"] = "txt.count",
                                                ["bindings"] = new JsonObject
                                                {
                                                    ["Text"] = new JsonObject { ["path"] = "secondaryCountText", ["mode"] = "OneWay" },
                                                },
                                            },
                                            new JsonObject
                                            {
                                                ["id"] = "secondary-hit",
                                                ["type"] = "Button",
                                                ["styleId"] = "btn.activate",
                                                ["props"] = new JsonObject { ["text"] = "Activate" },
                                                ["command"] = new JsonObject { ["name"] = "clickSecondary" },
                                            },
                                        },
                                    },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "number-row",
                                ["type"] = "HorizontalStack",
                                ["props"] = new JsonObject { ["gap"] = 12 },
                                ["children"] = new JsonArray
                                {
                                    new JsonObject
                                    {
                                        ["id"] = "common-game-number",
                                        ["type"] = "NumberInput",
                                        ["styleId"] = "input.box",
                                        ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 140, ["heightMode"] = "Fixed", ["height"] = 30 },
                                        ["props"] = new JsonObject { ["min"] = -100, ["max"] = 100, ["step"] = 1, ["value"] = 1 },
                                        ["bindings"] = new JsonObject
                                        {
                                            ["Value"] = new JsonObject { ["path"] = "editedValue", ["mode"] = "TwoWay" },
                                        },
                                    },
                                    new JsonObject
                                    {
                                        ["id"] = "common-game-value",
                                        ["type"] = "Text",
                                        ["styleId"] = "txt.label",
                                        ["bindings"] = new JsonObject
                                        {
                                            ["Text"] = new JsonObject { ["path"] = "editedValueText", ["mode"] = "OneWay" },
                                        },
                                    },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "shared-checkbox",
                                ["type"] = "CheckBox",
                                ["props"] = new JsonObject { ["text"] = "Feature Enabled", ["checked"] = true },
                                ["bindings"] = new JsonObject
                                {
                                    ["Checked"] = new JsonObject { ["path"] = "featureEnabled", ["mode"] = "TwoWay" },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "shared-range",
                                ["type"] = "Slider",
                                ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 240, ["heightMode"] = "Fixed", ["height"] = 28 },
                                ["props"] = new JsonObject { ["min"] = 0, ["max"] = 1, ["step"] = 0.05, ["value"] = 0.25 },
                                ["bindings"] = new JsonObject
                                {
                                    ["Value"] = new JsonObject { ["path"] = "rangeValue", ["mode"] = "TwoWay" },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "readonly-range",
                                ["type"] = "Slider",
                                ["enabled"] = false,
                                ["slot"] = new JsonObject { ["widthMode"] = "Fixed", ["width"] = 240, ["heightMode"] = "Fixed", ["height"] = 28 },
                                ["props"] = new JsonObject { ["min"] = 0, ["max"] = 1, ["step"] = 0.05, ["value"] = 0.75 },
                            },
                            new JsonObject
                            {
                                ["id"] = "if-notice",
                                ["type"] = "If",
                                ["props"] = new JsonObject { ["conditionPath"] = "showNotice" },
                                ["children"] = new JsonArray
                                {
                                    new JsonObject
                                    {
                                        ["id"] = "notice-text",
                                        ["type"] = "Text",
                                        ["styleId"] = "txt.count",
                                        ["props"] = new JsonObject { ["text"] = "Conditional Notice Active" },
                                    },
                                },
                            },
                            new JsonObject
                            {
                                ["id"] = "repeat-items",
                                ["type"] = "Repeat",
                                ["props"] = new JsonObject { ["itemsPath"] = "items", ["gap"] = 4 },
                                ["children"] = new JsonArray
                                {
                                    new JsonObject
                                    {
                                        ["id"] = "repeat-row",
                                        ["type"] = "Text",
                                        ["styleId"] = "txt.count",
                                        ["bindings"] = new JsonObject
                                        {
                                            ["Text"] = new JsonObject { ["path"] = "$item", ["mode"] = "OneWay" },
                                        },
                                    },
                                },
                            },
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "clip-test",
                        ["type"] = "Canvas",
                        ["slot"] = new JsonObject
                        {
                            ["offsetX"] = 1050,
                            ["offsetY"] = 580,
                            ["widthMode"] = "Fixed",
                            ["width"] = 100,
                            ["heightMode"] = "Fixed",
                            ["height"] = 80,
                            ["clipContent"] = true,
                        },
                        ["children"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["id"] = "clip-child",
                                ["type"] = "Panel",
                                ["slot"] = new JsonObject
                                {
                                    ["offsetX"] = 40,
                                    ["offsetY"] = 15,
                                    ["widthMode"] = "Fixed",
                                    ["width"] = 180,
                                    ["heightMode"] = "Fixed",
                                    ["height"] = 50,
                                },
                                ["localStyle"] = new JsonObject
                                {
                                    ["backgroundColor"] = "#ee2277ff",
                                },
                            },
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "alpha-test",
                        ["type"] = "Canvas",
                        ["slot"] = new JsonObject
                        {
                            ["offsetX"] = 800,
                            ["offsetY"] = 600,
                            ["widthMode"] = "Fixed",
                            ["width"] = 100,
                            ["heightMode"] = "Fixed",
                            ["height"] = 60,
                        },
                        ["localStyle"] = new JsonObject
                        {
                            ["backgroundColor"] = "#000000ff",
                        },
                        ["children"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["id"] = "alpha-child",
                                ["type"] = "Panel",
                                ["slot"] = new JsonObject
                                {
                                    ["widthMode"] = "Fill",
                                    ["heightMode"] = "Fill",
                                },
                                ["localStyle"] = new JsonObject
                                {
                                    ["backgroundColor"] = "#ff000080",
                                },
                            },
                        },
                    },
                },
            },
        }.ToJsonString(JsonOpts));

        File.WriteAllText(Path.Combine(Folder, "Content/Assets/assets.json"), new JsonObject
        {
            ["schemaVersion"] = 2,
            ["assets"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "ui/theme",
                    ["type"] = "UiTheme",
                    ["name"] = "Game UI Theme",
                    ["path"] = "UI/GameUi.suitheme",
                    ["importer"] = "SharpEngine.UiThemeJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/style",
                    ["type"] = "UiStyle",
                    ["name"] = "Game UI Styles",
                    ["path"] = "UI/GameUi.suistyle",
                    ["importer"] = "SharpEngine.UiStyleJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/screen",
                    ["type"] = "UiDocument",
                    ["name"] = "Runtime Screen",
                    ["path"] = "UI/Screen.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/filler",
                    ["type"] = "UiDocument",
                    ["name"] = "Filler Screen",
                    ["path"] = "UI/Filler.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/button-card",
                    ["type"] = "UiDocument",
                    ["name"] = "Reusable Action Card",
                    ["path"] = "UI/ButtonCard.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/composed",
                    ["type"] = "UiDocument",
                    ["name"] = "Composed Screen",
                    ["path"] = "UI/Composed.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
            },
        }.ToJsonString());

        File.WriteAllText(Path.Combine(Folder, "Content/Worlds/Main.sworld"),
            File.ReadAllText(Path.Combine(Root, "Content/Worlds/Main.sworld")));

        var Module = File.ReadAllText(
                Path.Combine(Root, "Templates/BasicProject/Source/Runtime/Runtime.csproj.template"))
            .Replace("__PROJECT_NAMESPACE__", "GameUi", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(Folder, "Source/GameUi/GameUi.csproj"), Module);

        File.WriteAllText(Path.Combine(Folder, "Source/GameUi/Module.cs"), $$"""
            using System.Collections.Generic;
            using System.Globalization;
            using SharpEngine.Modules;
            using SharpEngine.UI;

            [UiViewModel("game.composed", 1)]
            public sealed partial class ComposedViewModel : UiViewModelBase
            {
                private int PrimaryClicksValue;
                private int SecondaryClicksValue;
                private double EditedNumberValue = 1.0;

                [UiProperty]
                public string Title
                {
                    get;
                    set;
                } = "Composed Screen";

                [UiProperty]
                public string PrimaryCountText
                {
                    get
                    {
                        return PrimaryClicksValue.ToString(CultureInfo.InvariantCulture);
                    }
                }

                [UiProperty]
                public string SecondaryCountText
                {
                    get
                    {
                        return SecondaryClicksValue.ToString(CultureInfo.InvariantCulture);
                    }
                }

                [UiProperty]
                public double EditedValue
                {
                    get
                    {
                        return EditedNumberValue;
                    }
                    set
                    {
                        if (SetField(ref EditedNumberValue, value, nameof(EditedValue)))
                        {
                            NotifyChanged(nameof(EditedValueText));
                        }
                    }
                }

                [UiProperty]
                public string EditedValueText
                {
                    get
                    {
                        return EditedNumberValue.ToString("0.####", CultureInfo.InvariantCulture);
                    }
                }

                [UiProperty]
                public bool FeatureEnabled
                {
                    get;
                    set;
                } = true;

                [UiProperty]
                public double RangeValue
                {
                    get;
                    set;
                } = 0.25;

                [UiProperty]
                public bool ShowNotice
                {
                    get;
                    set;
                } = true;

                [UiProperty]
                public IReadOnlyList<string> Items
                {
                    get;
                } = ["Alpha", "Beta"];

                [UiCommand("clickPrimary")]
                public void ClickPrimary()
                {
                    PrimaryClicksValue++;
                    NotifyChanged(nameof(PrimaryCountText));
                }

                [UiCommand("clickSecondary")]
                public void ClickSecondary()
                {
                    SecondaryClicksValue++;
                    NotifyChanged(nameof(SecondaryCountText));
                }
            }

            public sealed class GameUiModule : ISharpEngineModule
            {
                public void Startup(ModuleContext Context)
                {
                    var Ui = Context.Ui!;
                    var Wrong = Ui.ShowScreen("project://ui/filler");
                    if (!Wrong.Success || Wrong.AssetId != "{{FillerAssetId}}")
                    {
                        Context.Logger.Error($"Filler screen failed: {Wrong.Code} {Wrong.Message}");
                    }
                    var Shown = Ui.ShowScreen("{{ScreenAssetId}}");
                    if (!Shown.Success)
                    {
                        Context.Logger.Error($"Screen failed: {Shown.Code} {Shown.Message}");
                        return;
                    }
                    var Missing = Ui.ShowScreen("project://ui/absent");
                    if (Missing.Success || Missing.Code != "UI_SCREEN_ASSET_MISSING")
                    {
                        Context.Logger.Error($"Missing asset was accepted: {Missing.Code}");
                    }

                    var Vm = new ComposedViewModel();
                    var Composed = Ui.ShowScreen("{{ComposedAssetId}}", Vm);
                    if (!Composed.Success)
                    {
                        Context.Logger.Error($"Composed screen failed: {Composed.Code} {Composed.Message}");
                    }
                    Context.Logger.Info($"ACTIVE_SCREEN={Ui.ActiveScreenId}");
                }

                public void Shutdown()
                {
                }
            }
            """);

        var Manifest = Path.Combine(Folder, "GameUi.sharpproject");
        File.WriteAllText(Manifest, new JsonObject
        {
            ["schemaVersion"] = 3,
            ["projectId"] = "game-ui-validation",
            ["displayName"] = "Game UI validation",
            ["engine"] = new JsonObject
            {
                ["id"] = "SharpEngine",
                ["version"] = "0.2.0-dev",
                ["association"] = "game-ui-validation",
                ["manifest"] = "engine.json",
            },
            ["modules"] = new JsonArray("Source/GameUi/GameUi.csproj"),
            ["assets"] = new JsonObject
            {
                ["manifest"] = "Content/Assets/assets.json",
            },
            ["world"] = new JsonObject
            {
                ["startup"] = "Content/Worlds/Main.sworld",
            },
        }.ToJsonString());

        var Start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var Argument in new[]
                 {
                     "run", "--project",
                     Path.Combine(Root, "Tools/ProjectBuild/SharpEngine.ProjectBuild.csproj"),
                     "--", "build", Manifest, "--engine-root", Root, "--target", "Game",
                     "--configuration", Configuration,
                 })
        {
            Start.ArgumentList.Add(Argument);
        }
        Start.Environment["SHARPENGINE_ROOT"] = Root;
        using var Build = Process.Start(Start)!;
        var Output = Build.StandardOutput.ReadToEndAsync();
        var Errors = Build.StandardError.ReadToEndAsync();
        Build.WaitForExit();
        File.WriteAllText(Path.Combine(Folder, "build.log"), Output.Result + Errors.Result);
        if (Build.ExitCode != 0)
        {
            throw new InvalidOperationException("Game UI fixture build failed: " + Output.Result + Errors.Result);
        }
        return Manifest;
    }

    internal static void Run(
        string Root,
        string Configuration,
        Action<bool, string> Check,
        string? RenderBackend,
        string? RenderValidation,
        Func<byte[], DecodedPng> DecodeFrame)
    {
        var Manifest = Environment.GetEnvironmentVariable("SHARPENGINE_VALIDATION_PROJECT");
        if (string.IsNullOrWhiteSpace(Manifest))
        {
            Manifest = CreateProject(Root, Configuration);
        }
        var Executable = Path.Combine(Root, "Binaries/Win64", Configuration, "Game", "Engine.exe");
        if (!File.Exists(Executable))
        {
            throw new FileNotFoundException("Build the Game target before Game UI validation", Executable);
        }

        var Output = Path.Combine(Root, "Saved", "Validation", "GameUi");
        Directory.CreateDirectory(Output);
        var SessionId = Guid.NewGuid().ToString("N");
        var Start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        Start.ArgumentList.Add("--project");
        Start.ArgumentList.Add(Manifest);
        Start.ArgumentList.Add("--mcp-session-id");
        Start.ArgumentList.Add(SessionId);
        if (RenderBackend is not null)
        {
            Start.ArgumentList.Add(RenderBackend);
            if (RenderBackend == "--render-offscreen")
            {
                Start.ArgumentList.Add("--frames");
                Start.ArgumentList.Add("1000000");
            }
        }
        if (RenderValidation is not null)
        {
            Start.ArgumentList.Add(RenderValidation);
        }
        Start.ArgumentList.Add("--hidden");
        using var Game = Process.Start(Start) ?? throw new IOException("Could not start the Game executable");
        var GameOutput = Game.StandardOutput.ReadToEndAsync();
        var GameErrors = Game.StandardError.ReadToEndAsync();
        var Registry = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpEngine", "GameMcpSessions", SessionId + ".json");
        try
        {
            var Deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            while (!File.Exists(Registry) && DateTime.UtcNow < Deadline)
            {
                if (Game.HasExited)
                {
                    throw new InvalidOperationException(
                        $"The Game exited {Game.ExitCode}: " + GameErrors.GetAwaiter().GetResult());
                }
                Thread.Sleep(100);
            }
            Check(File.Exists(Registry), "The running Game publishes a UI observation session");

            var Descriptor = JsonNode.Parse(File.ReadAllText(Registry))!.AsObject();
            using var Pipe = new NamedPipeClientStream(".", Descriptor["pipeName"]!.GetValue<string>(), PipeDirection.InOut);
            Pipe.Connect(10000);
            using var Reader = new StreamReader(Pipe, new UTF8Encoding(false), false, 4096, true);
            using var Writer = new StreamWriter(Pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            var Sequence = 1;

            JsonObject Call(string Method, JsonObject Arguments)
            {
                var Request = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = Sequence++,
                    ["method"] = Method,
                    ["params"] = Arguments,
                };
                Writer.WriteLine(Request.ToJsonString());
                var Line = Reader.ReadLine() ?? throw new IOException($"Game closed while handling {Method}");
                return JsonNode.Parse(Line)!.AsObject();
            }

            JsonObject Tool(string Name, JsonObject Arguments)
            {
                return Call("tools/call", new JsonObject
                {
                    ["name"] = Name,
                    ["arguments"] = Arguments,
                });
            }

            var Render = Tool("render.describe", new JsonObject())["result"]!["structuredContent"]!;
            var ExpectedBackend = RenderBackend == "--render-offscreen"
                ? "offscreen"
                : RenderBackend?.Split('=').Last() ?? "opengl";
            Check(Render["backend"]!.GetValue<string>() == ExpectedBackend,
                "Game UI validation uses the requested native graphics backend");

            JsonObject? Snapshot = null;
            var SnapshotDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < SnapshotDeadline)
            {
                var Candidate = Tool("ui.describe", new JsonObject())["result"]?["structuredContent"]?.AsObject();
                if (Candidate?["frameId"]?.GetValue<ulong>() > 0 && Candidate["hosts"] is JsonArray)
                {
                    Snapshot = Candidate;
                    break;
                }
                Thread.Sleep(150);
            }
            Check(Snapshot is not null, "The running Game publishes a coherent retained UI snapshot");
            Snapshot ??= new JsonObject { ["hosts"] = new JsonArray(), ["frameId"] = 0UL };
            File.WriteAllText(Path.Combine(Output, "game-ui.json"),
                Snapshot.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

            var Elements = Array.Empty<JsonObject>();
            void RefreshElements(JsonObject Snap)
            {
                var HostNode = Snap["hosts"]!.AsArray().Select(Node => Node!.AsObject())
                    .SingleOrDefault(Node => Node["hostId"]?.GetValue<string>() == "game");
                Elements = HostNode?["elements"]?.AsArray().Select(Node => Node!.AsObject()).ToArray() ?? [];
            }

            JsonObject ObserveGame()
            {
                var Current = Tool("ui.describe", new JsonObject())["result"]!["structuredContent"]!.AsObject();
                RefreshElements(Current);
                return Current;
            }

            RefreshElements(Snapshot);
            JsonObject? Find(string Id)
            {
                return Elements.FirstOrDefault(E => E["semanticId"]?.GetValue<string>() == Id);
            }

            string TextOf(string Id)
            {
                return Find(Id)?["text"]?.GetValue<string>() ?? "<missing>";
            }

            Check(Find("screen") is not null && Find("caption") is not null,
                "Game RuntimeModule presents the retained .sui v2 screen");
            Check(Find("fillerLabel") is null,
                "Showing a replacement screen disposes the previous screen");
            Check(TextOf("caption") == "Composed Screen",
                "ViewModel [UiProperty] binds screen caption cleanly");

            var CardTitles = Elements
                .Where(E => E["semanticId"]?.GetValue<string>() == "card-title")
                .Select(E => E["text"]?.GetValue<string>())
                .ToArray();
            var CardIcons = Elements
                .Where(E => E["semanticId"]?.GetValue<string>() == "card-icon")
                .ToArray();
            Check(CardTitles.Contains("Primary Action") && CardTitles.Contains("Secondary Action") && CardIcons.Length == 2,
                "Encapsulated WidgetUse instances render independent parameters and image icons");
            Check(Find("notice-text") is not null && Elements.Count(E => E["semanticId"]?.GetValue<string>() == "repeat-row") == 2,
                "If and Repeat composition nodes bind ViewModel condition and list items");
            Check(TextOf("primary-count") == "0" && TextOf("secondary-count") == "0",
                "Both interactive counters initialize cleanly");

            void SendPointer(string Event, int X, int Y, string Button = "left")
            {
                for (var Attempt = 0; Attempt < 12; Attempt++)
                {
                    var Current = ObserveGame();
                    var Frame = Current["frameId"]?.GetValue<ulong>() ?? 0;
                    if (Frame == 0)
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    var Result = Tool("ui.pointer", new JsonObject
                    {
                        ["hostId"] = "game",
                        ["event"] = Event,
                        ["button"] = Button,
                        ["x"] = X,
                        ["y"] = Y,
                        ["modifiers"] = 0,
                        ["pointerId"] = 0,
                        ["expectedFrameId"] = Frame,
                    })["result"]?["structuredContent"]?.AsObject();
                    if (Result?["accepted"]?.GetValue<bool>() == true)
                    {
                        return;
                    }
                    var Code = Result?["diagnostics"]?[0]?["code"]?.GetValue<string>();
                    if (Code != "UI_FRAME_STALE")
                    {
                        throw new InvalidOperationException(Result?.ToJsonString() ?? "pointer rejected");
                    }
                    Thread.Sleep(100);
                }
                throw new InvalidOperationException($"Pointer '{Event}' never reached a retained frame");
            }

            void ClickHit(string Id)
            {
                ObserveGame();
                var Target = Find(Id) ?? throw new InvalidOperationException($"Missing widget '{Id}'");
                var Bounds = Target["bounds"]!.AsObject();
                var X = (int)(Bounds["x"]!.GetValue<double>() + Bounds["width"]!.GetValue<double>() / 2);
                var Y = (int)(Bounds["y"]!.GetValue<double>() + Bounds["height"]!.GetValue<double>() / 2);
                SendPointer("move", X, Y, "none");
                SendPointer("down", X, Y);
                SendPointer("up", X, Y);
            }

            void ValueKey(string Event, int Code = 0, string Text = "", int Modifiers = 0)
            {
                for (var Attempt = 0; Attempt < 10; Attempt++)
                {
                    var Current = ObserveGame();
                    var Result = Tool("ui.key", new JsonObject
                    {
                        ["hostId"] = "game",
                        ["event"] = Event,
                        ["key"] = Code,
                        ["text"] = Text,
                        ["modifiers"] = Modifiers,
                        ["expectedFrameId"] = Current["frameId"]!.DeepClone(),
                    })["result"]!["structuredContent"]!;
                    if (Result["accepted"]?.GetValue<bool>() == true)
                    {
                        return;
                    }
                    if (Result["diagnostics"]?[0]?["code"]?.GetValue<string>() != "UI_FRAME_STALE")
                    {
                        throw new InvalidOperationException(Result.ToJsonString());
                    }
                }
                throw new InvalidOperationException("Game key input frame remained stale");
            }

            ClickHit("primary-hit");
            ObserveGame();
            Check(TextOf("primary-count") == "1" && TextOf("secondary-count") == "0",
                $"Button [UiCommand] increments only the clicked ViewModel counter (primary={TextOf("primary-count")})");
            ClickHit("primary-hit");
            ObserveGame();
            Check(TextOf("primary-count") == "2",
                $"Repeated command clicks update ViewModel binding cleanly (primary={TextOf("primary-count")})");

            ClickHit("common-game-number");
            ValueKey("down", 0x41, Modifiers: 1);
            ValueKey("up", 0x41, Modifiers: 1);
            ValueKey("text", Text: "12");
            ObserveGame();
            Check(TextOf("common-game-value") == "1",
                "NumberInput holds uncommitted draft without mutating ViewModel state");
            ValueKey("down", 0x0D);
            ValueKey("up", 0x0D);
            ObserveGame();
            Check(TextOf("common-game-value") == "12",
                $"Enter commits NumberInput TwoWay binding to ViewModel (got {TextOf("common-game-value")})");

            ClickHit("common-game-number");
            ValueKey("down", 0x41, Modifiers: 1);
            ValueKey("up", 0x41, Modifiers: 1);
            ValueKey("text", Text: "-");
            ValueKey("down", 0x1B);
            ValueKey("up", 0x1B);
            ObserveGame();
            Check(TextOf("common-game-value") == "12" && Find("common-game-number")?["value"]?.GetValue<string>() == "12",
                "Escape cancels NumberInput draft and restores committed ViewModel value");

            Check(Find("shared-checkbox")?["checked"]?.GetValue<bool>() == true,
                "CheckBox reflects initial TwoWay bound boolean ViewModel property");
            ClickHit("shared-checkbox");
            ObserveGame();
            Check(Find("shared-checkbox")?["checked"]?.GetValue<bool>() == false,
                "Clicking CheckBox toggles state through retained native pointer dispatch");

            Check(Find("readonly-range")?["enabled"]?.GetValue<bool>() == false,
                "Disabled Slider preserves non-interactive state");

            JsonObject? Final = null;
            for (var Attempt = 0; Attempt < 20; Attempt++)
            {
                var Candidate = ObserveGame();
                if (Candidate["frameId"]?.GetValue<ulong>() > 0)
                {
                    Final = Candidate;
                }
                if (Final is not null)
                {
                    var Probe = Call("resources/read", new JsonObject
                    {
                        ["uri"] = $"sharpengine://ui/frames/{Final["frameId"]!.GetValue<ulong>()}/game.png",
                    })["result"]?["contents"]?[0]?["blob"]?.GetValue<string>();
                    if (Probe is not null)
                    {
                        var Bytes = Convert.FromBase64String(Probe);
                        File.WriteAllBytes(Path.Combine(Output, "game-ui.png"), Bytes);
                        var Image = DecodeFrame(Bytes);

                        var ClipBounds = Find("clip-test")!["bounds"]!.AsObject();
                        var ClipLeft = ClipBounds["x"]!.GetValue<double>();
                        var ClipTop = ClipBounds["y"]!.GetValue<double>();
                        var ClipW = ClipBounds["width"]!.GetValue<double>();
                        var ClipH = ClipBounds["height"]!.GetValue<double>();
                        var Clipped = Image.Pixel((int)(ClipLeft + ClipW * 0.65), (int)(ClipTop + ClipH * 0.45));
                        var Outside = Image.Pixel((int)(ClipLeft + ClipW * 1.25), (int)(ClipTop + ClipH * 0.45));
                        Check(Clipped.R > 200 && Clipped.G < 60 && Clipped.B > 80 &&
                            !(Outside.R > 200 && Outside.G < 60 && Outside.B > 80),
                            $"Native 2D canvas clipping respects scissor bounds: inside={Clipped}, outside={Outside}");

                        var AlphaBounds = Find("alpha-test")!["bounds"]!.AsObject();
                        var Alpha = Image.Pixel(
                            (int)(AlphaBounds["x"]!.GetValue<double>() + AlphaBounds["width"]!.GetValue<double>() * 0.4),
                            (int)(AlphaBounds["y"]!.GetValue<double>() + AlphaBounds["height"]!.GetValue<double>() * 0.5));
                        Check(Alpha.R is >= 120 and <= 135 && Alpha.G < 5 && Alpha.B < 5,
                            $"Retained UI premultiplied alpha blends cleanly without seams: {Alpha}");

                        var CaptionBounds = Find("caption")!["bounds"]!.AsObject();
                        var CapX = (int)CaptionBounds["x"]!.GetValue<double>();
                        var CapY = (int)CaptionBounds["y"]!.GetValue<double>();
                        var CapW = (int)CaptionBounds["width"]!.GetValue<double>();
                        var CapH = (int)CaptionBounds["height"]!.GetValue<double>();
                        var GlyphPixels = 0;
                        for (var Y = CapY; Y < CapY + Math.Min(32, CapH); Y++)
                        {
                            for (var X = CapX; X < CapX + Math.Min(160, CapW); X++)
                            {
                                var Pixel = Image.Pixel(X, Y);
                                if (Pixel.R > 200 && Pixel.G > 180)
                                {
                                    GlyphPixels++;
                                }
                            }
                        }
                        Check(GlyphPixels > 20,
                            $"FreeType font atlas renders readable caption glyphs (pixels={GlyphPixels})");
                        break;
                    }
                }
                Thread.Sleep(200);
            }
            Check(Final is not null, "The Game publishes a rendered PNG frame for the retained screen");
            Console.WriteLine("PASS: Game UI presents the composed retained screen");
        }
        finally
        {
            if (!Game.HasExited)
            {
                Game.Kill(true);
                Game.WaitForExit(10000);
            }
            File.WriteAllText(Path.Combine(Output, "game.log"),
                GameOutput.GetAwaiter().GetResult() + GameErrors.GetAwaiter().GetResult());
            if (File.Exists(Registry))
            {
                File.Delete(Registry);
            }
        }
    }
}
