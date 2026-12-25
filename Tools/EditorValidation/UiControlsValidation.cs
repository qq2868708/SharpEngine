using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiControlsValidation
{
    internal static void Run(string Root, Action<bool, string> Check, string EngineRoot)
    {
        var Theme = UiThemeAsset.CreateDefault("Controls Theme").ToThemeTokens();
        var StylePresetMap = new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
        {
            ["btn.primary"] = new UiStylePresetData
            {
                TargetKind = "Button",
                Normal = new UiStyleStateData
                {
                    Background = "accent.primary",
                    TextColor = "#ffffff",
                },
                Hovered = new UiStyleStateData
                {
                    Background = "accent.hover",
                    TextColor = "#ffffff",
                },
                Pressed = new UiStyleStateData
                {
                    Background = "accent.pressed",
                    TextColor = "#ffffff",
                },
                Disabled = new UiStyleStateData
                {
                    Background = "bg.disabled",
                    TextColor = "text.muted",
                },
                CornerRadius = "md",
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };
        var CompiledStyle = UiStyleAsset.Create("Controls Style", "engine://ui/default-theme", StylePresetMap);

        var RootNode = new UiWidgetNode
        {
            Id = "controls-root",
            Type = "VerticalStack",
            Slot = new UiWidgetSlotData
            {
                WidthMode = "Fill",
                HeightMode = "Fill",
            },
            Props = new UiWidgetPropsData
            {
                Gap = 8.0f,
                Padding = UiThickness.All(12.0f),
            },
            Children =
            [
                new UiWidgetNode
                {
                    Id = "panel-box",
                    Type = "Panel",
                    Children =
                    [
                        new UiWidgetNode
                        {
                            Id = "title-text",
                            Type = "Text",
                            Props = new UiWidgetPropsData
                            {
                                Text = "Controls Suite",
                            },
                        },
                    ],
                },
                new UiWidgetNode
                {
                    Id = "action-btn",
                    Type = "Button",
                    StyleId = "btn.primary",
                    Props = new UiWidgetPropsData
                    {
                        Text = "Confirm",
                    },
                },
                new UiWidgetNode
                {
                    Id = "name-input",
                    Type = "TextInput",
                    Props = new UiWidgetPropsData
                    {
                        Placeholder = "Enter name",
                    },
                },
                new UiWidgetNode
                {
                    Id = "amount-input",
                    Type = "NumberInput",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 100.0,
                        Step = 5.0,
                        Value = 25.0,
                    },
                },
                new UiWidgetNode
                {
                    Id = "toggle-check",
                    Type = "CheckBox",
                    Props = new UiWidgetPropsData
                    {
                        Text = "Enabled",
                        Checked = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "quality-select",
                    Type = "Select",
                    Props = new UiWidgetPropsData
                    {
                        Options =
                        [
                            new UiSelectOption("low", "Low"),
                            new UiSelectOption("high", "High"),
                        ],
                    },
                },
                new UiWidgetNode
                {
                    Id = "volume-slider",
                    Type = "Slider",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 1.0,
                        Value = 0.5,
                    },
                },
                new UiWidgetNode
                {
                    Id = "load-progress",
                    Type = "ProgressBar",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 100.0,
                        Value = 40.0,
                        ShowPercentage = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "tint-picker",
                    Type = "ColorPicker",
                    Props = new UiWidgetPropsData
                    {
                        AllowAlpha = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "tree-view",
                    Type = "TreeView",
                },
            ],
        };

        var Doc = UiDocumentAsset.Create("All Controls", RootNode, new UiSize(800.0f, 600.0f));
        var RoundTripped = UiDocumentAsset.Parse(Doc.Serialize());
        Check(RoundTripped.Root.Children.Count == 10,
            "All semantic retained UI controls serialize and parse in UiDocumentAsset v2");

        var Host = new UiHost("controls-validation", "main");
        Host.Theme = Theme;

        var ProjectFolder = Directory.CreateDirectory(Path.Combine(Root, "UiControlsValidation", "Content", "Assets"));
        File.WriteAllText(Path.Combine(Root, "UiControlsValidation", "Controls.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(ProjectFolder.FullName, "assets.json"),
            "{\"schemaVersion\":2,\"assets\":[]}");

        var Assets = AssetRegistry.LoadFromManifests(
            Path.Combine(EngineRoot, "engine.json"),
            Path.Combine(Root, "UiControlsValidation", "Controls.sharpproject"));

        var Instantiator = new UiScreenInstantiator(Assets);
        using var Instance = Instantiator.Instantiate(RoundTripped);
        Host.Theme = Instance.Theme;
        Host.Root = Instance.Root;
        Host.Update(0.016f, 800.0f, 600.0f);

        var HostJson = Host.DescribeHostJson();
        var ActionButton = Host.FindById("action-btn") as ButtonWidget;
        Check(HostJson.Contains("\"controls-root\"", StringComparison.Ordinal) &&
            HostJson.Contains("\"Confirm\"", StringComparison.Ordinal) &&
            ActionButton is not null &&
            ActionButton.ArrangedBounds.Width > 0.0f,
            "Retained UI controls measure, arrange, and publish retained host state");

        var Clicked = 0;
        Check(ActionButton is not null, "Instantiated tree exposes controls by stable node ID");
        ActionButton!.Clicked += () => Clicked++;

        var BtnX = (int)(ActionButton.ArrangedBounds.X + ActionButton.ArrangedBounds.Width * 0.5f);
        var BtnY = (int)(ActionButton.ArrangedBounds.Y + ActionButton.ArrangedBounds.Height * 0.5f);
        Host.DispatchPointer(0, BtnX, BtnY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(1, BtnX, BtnY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(2, BtnX, BtnY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(Clicked == 1, "Pointer down/up inside button hit-test bounds dispatches Click");

        var UncheckedToggled = false;
        var CheckBox = Host.FindById("toggle-check") as CheckBoxWidget;
        Check(CheckBox is not null && CheckBox.Checked, "CheckBox preserves initial checked state");
        CheckBox!.CheckedChanged += _ => UncheckedToggled = true;
        var CbX = (int)(CheckBox.ArrangedBounds.X + 8.0f);
        var CbY = (int)(CheckBox.ArrangedBounds.Y + CheckBox.ArrangedBounds.Height * 0.5f);
        Host.DispatchPointer(1, CbX, CbY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(2, CbX, CbY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(UncheckedToggled && !CheckBox.Checked, "CheckBox pointer click toggles checked state");

        var RejectedInvalidRange = false;
        try
        {
            UiDocumentAsset.Create("BadSlider", new UiWidgetNode
            {
                Id = "bad",
                Type = "Slider",
                Props = new UiWidgetPropsData
                {
                    Min = 10.0,
                    Max = 1.0,
                },
            });
        }
        catch (InvalidDataException)
        {
            RejectedInvalidRange = true;
        }
        Check(RejectedInvalidRange, "Invalid numeric bounds (Min > Max) are rejected at UiDocumentAsset validation");
        Check(CompiledStyle.Styles["btn.primary"].TargetKind == "Button",
            "UiStyleAsset preserves strongly-typed preset target kinds without CSS selectors");

        UiCustomWidgetRegistry.RegisterAssembly(typeof(UiControlsValidation).Assembly);
        var CustomDoc = UiDocumentAsset.Create(
            "Custom Control Doc",
            new UiWidgetNode
            {
                Id = "custom-root",
                Type = "VerticalStack",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fixed",
                    Width = 300.0f,
                    HeightMode = "Auto",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "master-knob",
                        Type = "CustomWidget",
                        Props = new UiWidgetPropsData
                        {
                            CustomWidgetType = "validation.knob",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["caption"] = "Master",
                            },
                        },
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["gain"] = new UiPropertyBindingData("gain", UiBindingMode.TwoWay),
                        },
                        Command = new UiCommandBindingData("adjustKnob", "step"),
                    },
                ],
            },
            new UiSize(640.0f, 360.0f));

        var KnobVm = new KnobValidationViewModel
        {
            Gain = 0.75,
        };
        using var CustomInstance = Instantiator.Instantiate(
            CustomDoc,
            ViewModel: KnobVm);
        Host.Root = CustomInstance.Root;
        Host.Update(0.016f, 640.0f, 360.0f);

        var Knob = Host.FindById("master-knob") as ValidationKnobWidget;
        Check(Knob is not null &&
            string.Equals(Knob.Caption, "Master", StringComparison.Ordinal) &&
            MathF.Abs((float)Knob.Gain - 0.75f) < 0.001f &&
            Knob.ArrangedBounds.Width > 0.0f &&
            Knob.ArrangedBounds.Height > 0.0f,
            "CustomWidget [UiWidget] applies ParameterOverrides, OneWay [UiProperty] binding, and custom measurement");

        Knob?.SetGainFromUser(0.4);
        Check(MathF.Abs((float)KnobVm.Gain - 0.4f) < 0.001f,
            "CustomWidget implementing INotifyUiChanged pushes TwoWay [UiProperty] changes back to the ViewModel");

        Knob?.FireCommand("knob-step");
        Check(KnobVm.CommandCount == 1 &&
            string.Equals(KnobVm.LastCommandParam, "knob-step", StringComparison.Ordinal),
            "CustomWidget implementing IUiCommandWidget invokes [UiCommand] bindings on the ViewModel");

        var KnobCaptureWorked = false;
        if (Knob is not null)
        {
            var KnobX = (int)(Knob.ArrangedBounds.X + Knob.ArrangedBounds.Width * 0.5f);
            var KnobY = (int)(Knob.ArrangedBounds.Y + Knob.ArrangedBounds.Height * 0.5f);
            Host.DispatchPointer(1, KnobX, KnobY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            Host.DispatchPointer(0, KnobX + 200, KnobY + 200, 0, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            Host.DispatchPointer(2, KnobX + 200, KnobY + 200, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            KnobCaptureWorked = Knob.WasCaptureExercised && !Knob.IsCapturing;
        }
        Check(KnobCaptureWorked,
            "CustomWidget subclasses can use protected CapturePointer and ReleasePointerCapture across pointer drags");

        ValidateStyleCapabilities(Check);
        ValidateLiveThemeCascade(Root, EngineRoot, Check);
        ValidateVectorPrimitives(Check);
    }

    private static void ValidateStyleCapabilities(Action<bool, string> Check)
    {
        var ExpectedKinds = new[]
        {
            "Panel",
            "Text",
            "Image",
            "WrapStack",
            "UniformGrid",
            "Button",
            "TextInput",
            "NumberInput",
            "CheckBox",
            "Select",
            "Slider",
            "ProgressBar",
            "ColorPicker",
            "TreeView",
            "ListView",
            "ScrollView",
            "SplitPanel",
        };
        Check(UiControlStyleCapabilities.AllTargetKinds.Count == 17 &&
            ExpectedKinds.All(Kind => UiControlStyleCapabilities.AllTargetKinds.Contains(Kind, StringComparer.Ordinal)),
            "UiControlStyleCapabilities exposes all 17 authoritative target kinds including ScrollView");

        string[] StaticKinds =
        [
            "Panel",
            "Text",
            "Image",
            "WrapStack",
            "UniformGrid",
        ];
        foreach (var StaticKind in StaticKinds)
        {
            var Cap = UiControlStyleCapabilities.GetForKind(StaticKind);
            Check(Cap.SupportedStates.SequenceEqual(["Normal"]) && Cap.Parts.Count == 0,
                $"UiControlStyleCapabilities marks {StaticKind} as Normal-only with no sub-parts");
        }

        var ButtonCap = UiControlStyleCapabilities.GetForKind("Button");
        Check(ButtonCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed", "Disabled", "Focused"]) &&
            ButtonCap.Parts.Count == 0,
            "UiControlStyleCapabilities configures Button states cleanly");

        string[] InputKinds =
        [
            "TextInput",
            "NumberInput",
        ];
        foreach (var InputKind in InputKinds)
        {
            var Cap = UiControlStyleCapabilities.GetForKind(InputKind);
            Check(Cap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Focused", "Disabled"]) &&
                Cap.Parts.Select(Part => Part.Name).SequenceEqual(["selection", "caret", "placeholder"]) &&
                Cap.Parts.Single(Part => Part.Name == "caret").SupportsSize &&
                Cap.Parts.Single(Part => Part.Name == "placeholder").SupportsTextColor,
                $"UiControlStyleCapabilities configures {InputKind} states and selection/caret/placeholder parts");
        }

        var CheckBoxCap = UiControlStyleCapabilities.GetForKind("CheckBox");
        Check(CheckBoxCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed", "Disabled", "Focused", "Checked"]) &&
            CheckBoxCap.Parts.Select(Part => Part.Name).SequenceEqual(["box", "checkmark"]) &&
            CheckBoxCap.Parts.Single(Part => Part.Name == "box").SupportsSize &&
            CheckBoxCap.Parts.Single(Part => Part.Name == "checkmark").SupportsSize &&
            CheckBoxCap.Parts.Single(Part => Part.Name == "checkmark").SupportsTextColor,
            "UiControlStyleCapabilities configures CheckBox Checked state and box/checkmark parts");

        var SelectCap = UiControlStyleCapabilities.GetForKind("Select");
        Check(SelectCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed", "Disabled", "Focused"]) &&
            SelectCap.Parts.Select(Part => Part.Name).SequenceEqual(["dropdown", "arrow"]) &&
            SelectCap.Parts.Single(Part => Part.Name == "arrow").SupportsSize &&
            SelectCap.Parts.Single(Part => Part.Name == "arrow").SupportsTextColor,
            "UiControlStyleCapabilities configures Select dropdown/arrow parts");

        var SliderCap = UiControlStyleCapabilities.GetForKind("Slider");
        Check(SliderCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed", "Disabled", "Focused"]) &&
            SliderCap.Parts.Select(Part => Part.Name).SequenceEqual(["track", "fill", "thumb"]) &&
            SliderCap.Parts.Single(Part => Part.Name == "track").SupportsSize &&
            !SliderCap.Parts.Single(Part => Part.Name == "fill").SupportsSize &&
            SliderCap.Parts.Single(Part => Part.Name == "thumb").SupportsSize,
            "UiControlStyleCapabilities configures Slider track/fill/thumb parts");

        var ProgressCap = UiControlStyleCapabilities.GetForKind("ProgressBar");
        Check(ProgressCap.SupportedStates.SequenceEqual(["Normal", "Disabled"]) &&
            ProgressCap.Parts.Select(Part => Part.Name).SequenceEqual(["track", "fill"]) &&
            ProgressCap.Parts.Single(Part => Part.Name == "fill").SupportsTextColor,
            "UiControlStyleCapabilities configures ProgressBar Normal/Disabled states and track/fill parts");

        var ColorPickerCap = UiControlStyleCapabilities.GetForKind("ColorPicker");
        Check(ColorPickerCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed", "Disabled", "Focused"]) &&
            ColorPickerCap.Parts.Select(Part => Part.Name).SequenceEqual(["swatch", "dropdown"]),
            "UiControlStyleCapabilities configures ColorPicker swatch/dropdown parts");

        var TreeCap = UiControlStyleCapabilities.GetForKind("TreeView");
        Check(TreeCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Selected", "Disabled", "Focused"]) &&
            TreeCap.Parts.Select(Part => Part.Name).SequenceEqual(["row", "selectedRow", "chevron"]) &&
            TreeCap.Parts.All(Part => Part.SupportsTextColor),
            "UiControlStyleCapabilities configures TreeView Selected state and row/selectedRow/chevron parts");

        var ListCap = UiControlStyleCapabilities.GetForKind("ListView");
        Check(ListCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Selected", "Disabled", "Focused"]) &&
            ListCap.Parts.Select(Part => Part.Name).SequenceEqual(["row", "selectedRow", "scrollbarTrack", "scrollbarThumb"]) &&
            ListCap.Parts.Single(Part => Part.Name == "scrollbarTrack").SupportsSize &&
            ListCap.Parts.Single(Part => Part.Name == "scrollbarThumb").SupportsSize,
            "UiControlStyleCapabilities configures ListView Selected state and row/scrollbar parts");

        var ScrollCap = UiControlStyleCapabilities.GetForKind("ScrollView");
        Check(ScrollCap.SupportedStates.SequenceEqual(["Normal"]) &&
            ScrollCap.Parts.Select(Part => Part.Name).SequenceEqual(["scrollbarTrack", "scrollbarThumb"]) &&
            ScrollCap.Parts.All(Part => Part.SupportsSize),
            "UiControlStyleCapabilities configures ScrollView Normal state and scrollbar parts");

        var SplitCap = UiControlStyleCapabilities.GetForKind("SplitPanel");
        Check(SplitCap.SupportedStates.SequenceEqual(["Normal", "Hovered", "Pressed"]) &&
            SplitCap.Parts.Select(Part => Part.Name).SequenceEqual(["splitter", "grip"]) &&
            SplitCap.Parts.All(Part => Part.SupportsSize),
            "UiControlStyleCapabilities configures SplitPanel states and splitter/grip parts");

        string?[] FallbackKinds =
        [
            "Overlay",
            "Canvas",
            "HorizontalStack",
            "VerticalStack",
            "UnknownCustom",
            null,
        ];
        foreach (var FallbackKind in FallbackKinds)
        {
            var FallbackCap = UiControlStyleCapabilities.GetForKind(FallbackKind);
            Check(FallbackCap.SupportedStates.SequenceEqual(["Normal"]) && FallbackCap.Parts.Count == 0,
                $"UiControlStyleCapabilities falls back to Normal-only for '{FallbackKind ?? "<null>"}'");
        }

        Check(UiControlStyleCapabilities.SupportsState("CheckBox", "Checked") &&
            !UiControlStyleCapabilities.SupportsState("Panel", "Hovered") &&
            UiControlStyleCapabilities.SupportsState("ListView", "Selected") &&
            UiControlStyleCapabilities.SupportsPart("Slider", "thumb") &&
            !UiControlStyleCapabilities.SupportsPart("Button", "thumb"),
            "UiControlStyleCapabilities SupportsState and SupportsPart query helpers return accurate results");
    }

    private static void ValidateLiveThemeCascade(string Root, string EngineRoot, Action<bool, string> Check)
    {
        var CascadeDir = Directory.CreateDirectory(Path.Combine(Root, "UiThemeCascadeValidation", "Content", "UI"));
        var AssetsDir = Directory.CreateDirectory(Path.Combine(Root, "UiThemeCascadeValidation", "Content", "Assets"));

        var DarkAccent = new UiColor(58, 167, 143, 255);
        var LightAccent = new UiColor(24, 108, 224, 255);
        var LightSurface = new UiColor(244, 246, 250, 255);
        var LightText = new UiColor(22, 28, 36, 255);
        var LightInput = new UiColor(232, 236, 242, 255);
        var LightBorder = new UiColor(186, 196, 210, 255);

        var DarkColors = new Dictionary<string, UiColor>(UiThemeTokens.DefaultDark.Colors, StringComparer.Ordinal);
        var LightColors = new Dictionary<string, UiColor>(UiThemeTokens.DefaultDark.Colors, StringComparer.Ordinal)
        {
            ["bg.canvas"] = new UiColor(250, 251, 253, 255),
            ["bg.panel"] = LightSurface,
            ["bg.elevated"] = new UiColor(255, 255, 255, 255),
            ["bg.input"] = LightInput,
            ["border.subtle"] = LightBorder,
            ["text.primary"] = LightText,
            ["accent.primary"] = LightAccent,
        };
        var LightTokens = new UiThemeTokens
        {
            Colors = LightColors,
            FontSizes = UiThemeTokens.DefaultDark.FontSizes,
            Radii = UiThemeTokens.DefaultDark.Radii,
            Spacing = UiThemeTokens.DefaultDark.Spacing,
        };

        var BuiltInDarkButton = UiBuiltInStyles.ResolveForKind("Button", UiThemeTokens.DefaultDark);
        var BuiltInLightButton = UiBuiltInStyles.ResolveForKind("Button", LightTokens);
        Check(BuiltInDarkButton.Normal.TextColor != BuiltInLightButton.Normal.TextColor &&
            BuiltInLightButton.Normal.TextColor == LightText,
            "UiBuiltInStyles resolves theme-reactive built-in control tokens per theme instance");

        var StyleAsset = UiStyleAsset.Create(
            "Cascade Style",
            null,
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["btn.themed"] = new UiStylePresetData
                {
                    TargetKind = "Button",
                    Normal = new UiStyleStateData
                    {
                        Background = "accent.primary",
                        TextColor = "text.primary",
                    },
                },
                ["slider.themed"] = new UiStylePresetData
                {
                    TargetKind = "Slider",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.panel",
                    },
                    Parts = new Dictionary<string, UiStylePartData>(StringComparer.Ordinal)
                    {
                        ["fill"] = new UiStylePartData
                        {
                            Background = "accent.primary",
                        },
                    },
                },
            });
        File.WriteAllText(Path.Combine(CascadeDir.FullName, "Cascade.suistyle"), StyleAsset.Serialize());
        File.WriteAllText(Path.Combine(Root, "UiThemeCascadeValidation", "Cascade.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/cascade-style","type":"UiStyle","path":"UI/Cascade.suistyle","importer":"SharpEngine.UiStyleJson"}
            ]}
            """);

        var Registry = AssetRegistry.LoadFromManifests(
            Path.Combine(EngineRoot, "engine.json"),
            Path.Combine(Root, "UiThemeCascadeValidation", "Cascade.sharpproject"));

        var ScreenDoc = UiDocumentAsset.Create(
            "Cascade Screen",
            new UiWidgetNode
            {
                Id = "cascade-root",
                Type = "VerticalStack",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fill",
                    HeightMode = "Fill",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "themed-panel",
                        Type = "Panel",
                        LocalStyle = new UiWidgetLocalStyleData
                        {
                            BackgroundColor = "bg.panel",
                            TextColor = "text.primary",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "themed-btn",
                        Type = "Button",
                        StyleId = "btn.themed",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Themed",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "manual-btn",
                        Type = "Button",
                        StyleId = "btn.themed",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Manual Override",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "themed-slider",
                        Type = "Slider",
                        StyleId = "slider.themed",
                        Props = new UiWidgetPropsData
                        {
                            Min = 0.0,
                            Max = 100.0,
                            Value = 50.0,
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "themed-list",
                        Type = "ListView",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 240.0f,
                            HeightMode = "Fixed",
                            Height = 96.0f,
                        },
                        Props = new UiWidgetPropsData
                        {
                            ItemHeight = 24.0f,
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "list-row-template",
                                Type = "Text",
                                LocalStyle = new UiWidgetLocalStyleData
                                {
                                    TextColor = "text.primary",
                                },
                                Props = new UiWidgetPropsData
                                {
                                    Text = "Row",
                                },
                            },
                        ],
                    },
                ],
            },
            Styles: ["project://ui/cascade-style"]);

        var Instantiator = new UiScreenInstantiator(Registry);
        using var Instance = Instantiator.Instantiate(ScreenDoc);

        var Host = new UiHost("theme-cascade", "cascade");
        Host.SetTheme(UiThemeTokens.DefaultDark);
        Host.Root = Instance.Root;

        var ThemedBtn = Host.FindById("themed-btn") as ButtonWidget;
        var ManualBtn = Host.FindById("manual-btn") as ButtonWidget;
        var ThemedPanel = Host.FindById("themed-panel") as PanelWidget;
        var ThemedSlider = Host.FindById("themed-slider") as SliderWidget;
        var ThemedList = Host.FindById("themed-list") as ListViewWidget;
        if (ThemedList is not null)
        {
            ThemedList.Items =
            [
                "Alpha",
                "Beta",
                "Gamma",
            ];
        }
        Host.ForceLayoutAndPaint(800.0f, 600.0f, out _, out _);

        var ManualColor = new UiColor(200, 40, 120, 255);
        ManualBtn!.Style = new UiInteractiveStyle
        {
            StyleId = "manual.custom",
            TargetKind = "Button",
            Normal = new UiVisualStateStyle(Background: UiBrush.Solid(ManualColor), TextColor: UiColor.White),
        };

        Check(ThemedBtn is not null &&
            ThemedBtn.Style?.Normal.Background?.Color == DarkAccent &&
            ThemedPanel is not null &&
            ThemedPanel.LocalStyle.BackgroundColor == DarkColors["bg.panel"] &&
            ThemedSlider?.Style?.GetPart("fill")?.Background?.Color == DarkAccent,
            "Instantiated widgets resolve initial dark theme tokens across presets, parts, and LocalStyle");

        var ThemeChangedCount = 0;
        UiThemeTokens? NotifiedTheme = null;
        Host.ThemeChanged += NextTheme =>
        {
            ThemeChangedCount++;
            NotifiedTheme = NextTheme;
        };

        Host.SetTheme(LightTokens);
        Host.ForceLayoutAndPaint(800.0f, 600.0f, out var LayoutMs, out var PaintMs);

        Check(ThemeChangedCount == 1 && ReferenceEquals(NotifiedTheme, LightTokens),
            "UiHost.SetTheme fires ThemeChanged with the new UiThemeTokens instance");
        Check(ThemedBtn!.Style?.Normal.Background?.Color == LightAccent &&
            ThemedBtn.Style?.Normal.TextColor == LightText &&
            ThemedPanel!.LocalStyle.BackgroundColor == LightSurface &&
            ThemedPanel.LocalStyle.TextColor == LightText &&
            ThemedSlider!.Style?.GetPart("fill")?.Background?.Color == LightAccent &&
            ThemedList is not null &&
            ThemedList.Children.Count > 0 &&
            ThemedList.Children[0].LocalStyle.TextColor == LightText,
            "UiHost.SetTheme automatically cascades theme tokens across bound style presets, sub-parts, LocalStyle, and ListView rows");
        Check(ManualBtn.Style?.Normal.Background?.Color == ManualColor,
            "Direct imperative Widget.Style overrides are preserved across UiHost.SetTheme swaps");
        Check(LayoutMs >= 0.0 && PaintMs >= 0.0 && Host.LastDrawCommandCount > 0 && Host.LastVertexCount > 0 && Host.LastIndexCount > 0,
            "UiHost.ForceLayoutAndPaint publishes non-negative timing and draw telemetry");

        using var ModalInstance = Instantiator.Instantiate(ScreenDoc);
        var ModalBtnBefore = FindWidgetById(ModalInstance.Root, "themed-btn") as ButtonWidget;
        var ModalInitialAccent = ModalInstance.Theme.ResolveColor("accent.primary", DarkAccent);
        Check(ModalBtnBefore is not null &&
            ModalBtnBefore.Style?.Normal.Background?.Color == ModalInitialAccent &&
            ModalBtnBefore.Style?.Normal.Background?.Color != LightAccent,
            "Freshly instantiated subtree starts on document default theme before attachment");
        Host.OpenPopup(ModalInstance.Root, new UiRect(10.0f, 10.0f, 200.0f, 40.0f));
        Check(ReferenceEquals(Host.ActivePopup, ModalInstance.Root) &&
            ModalBtnBefore!.Style?.Normal.Background?.Color == LightAccent,
            "Attaching a subtree to a Light-themed UiHost automatically cascades the live switched theme");
        Host.ClosePopup();
    }

    private static UiWidget? FindWidgetById(UiWidget Node, string TargetId)
    {
        if (string.Equals(Node.Id, TargetId, StringComparison.Ordinal))
        {
            return Node;
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            var Found = FindWidgetById(Node.Children[Index], TargetId);
            if (Found is not null)
            {
                return Found;
            }
        }
        return null;
    }

    private static void ValidateVectorPrimitives(Action<bool, string> Check)
    {
        var Host = new UiHost("vector-primitives", "vectors");
        var Paint = new CustomPaintWidget
        {
            Id = "vector-canvas",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var Mode = 0;
        Paint.PaintCustom += (DrawList, Bounds) =>
        {
            if (Mode == 0)
            {
                DrawList.AddCircleFilled(new Vector2(60.0f, 60.0f), 24.0f, new UiColor(240, 80, 80, 255));
            }
            else if (Mode == 1)
            {
                DrawList.AddArcStroke(new Vector2(120.0f, 60.0f), 28.0f, -135.0f, 220.0f, 5.0f, new UiColor(60, 200, 140, 255), RoundCaps: true);
            }
            else if (Mode == 2)
            {
                DrawList.AddSectorFilled(new Vector2(180.0f, 60.0f), 24.0f, 0.0f, 90.0f, new UiColor(70, 140, 240, 255));
                DrawList.AddSectorFilled(new Vector2(240.0f, 60.0f), 24.0f, 45.0f, -120.0f, new UiColor(230, 180, 60, 255));
                DrawList.AddSectorFilled(new Vector2(300.0f, 60.0f), 20.0f, 0.0f, 360.0f, new UiColor(180, 90, 220, 255));
            }
            else if (Mode == 3)
            {
                ReadOnlySpan<Vector2> Quad =
                [
                    new Vector2(20.0f, 20.0f),
                    new Vector2(80.0f, 20.0f),
                    new Vector2(90.0f, 70.0f),
                    new Vector2(10.0f, 70.0f),
                ];
                DrawList.AddConvexPolyFilled(Quad, new UiColor(255, 210, 80, 255));
            }
            else if (Mode == 4)
            {
                DrawList.AddCircleFilled(new Vector2(50.0f, 50.0f), 0.0f, UiColor.White);
                DrawList.AddCircleFilled(new Vector2(50.0f, 50.0f), float.NaN, UiColor.White);
                DrawList.AddArcStroke(new Vector2(50.0f, 50.0f), 20.0f, 0.0f, 0.0f, 3.0f, UiColor.White);
                DrawList.AddArcStroke(new Vector2(50.0f, 50.0f), 20.0f, 0.0f, 90.0f, 0.0f, UiColor.White);
                DrawList.AddSectorFilled(new Vector2(50.0f, 50.0f), 20.0f, 0.0f, 0.0f, UiColor.White);
                ReadOnlySpan<Vector2> Collinear =
                [
                    new Vector2(0.0f, 0.0f),
                    new Vector2(10.0f, 0.0f),
                    new Vector2(20.0f, 0.0f),
                ];
                DrawList.AddConvexPolyFilled(Collinear, UiColor.White);
                ReadOnlySpan<Vector2> TooFew =
                [
                    new Vector2(0.0f, 0.0f),
                    new Vector2(10.0f, 10.0f),
                ];
                DrawList.AddConvexPolyFilled(TooFew, UiColor.White);
            }
            else if (Mode == 5)
            {
                DrawList.AddRectFilled(new UiRect(8.0f, 8.0f, 100.0f, 40.0f), new UiColor(40, 50, 65, 255));
                DrawList.AddCircleFilled(new Vector2(60.0f, 120.0f), 24.0f, new UiColor(240, 80, 80, 255));
                DrawList.AddArcStroke(new Vector2(130.0f, 120.0f), 24.0f, -90.0f, 180.0f, 4.0f, new UiColor(60, 200, 140, 255), RoundCaps: true);
                DrawList.AddSectorFilled(new Vector2(200.0f, 120.0f), 24.0f, 0.0f, 110.0f, new UiColor(70, 140, 240, 255));
                ReadOnlySpan<Vector2> Tri =
                [
                    new Vector2(250.0f, 100.0f),
                    new Vector2(290.0f, 100.0f),
                    new Vector2(270.0f, 140.0f),
                ];
                DrawList.AddConvexPolyFilled(Tri, new UiColor(255, 210, 80, 255));
                DrawList.AddText(new UiRect(12.0f, 12.0f, 92.0f, 32.0f), "Batch", UiFontRole.Regular, 14.0f, UiColor.White, UiTextAlignment.Left, UiVerticalAlignment.Center, UiTextOverflow.Clip);
            }
        };
        Host.Root = Paint;

        Mode = 0;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 1 && Host.LastVertexCount >= 13 && Host.LastIndexCount >= 36 && Host.LastIndexCount % 3 == 0,
            "UiCanvasDrawList.AddCircleFilled emits clean triangulated geometry in a single draw command");

        Mode = 1;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 1 && Host.LastVertexCount > 0 && Host.LastIndexCount > 0 && Host.LastIndexCount % 3 == 0,
            "UiCanvasDrawList.AddArcStroke with RoundCaps emits continuous annular geometry in a single draw command");

        Mode = 2;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 1 && Host.LastVertexCount > 0 && Host.LastIndexCount > 0 && Host.LastIndexCount % 3 == 0,
            "UiCanvasDrawList.AddSectorFilled handles positive, negative, and full-circle sweeps in a single draw command");

        Mode = 3;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 1 && Host.LastVertexCount == 4 && Host.LastIndexCount == 6,
            "UiCanvasDrawList.AddConvexPolyFilled triangulates a convex quad into 2 triangles (4 vertices, 6 indices)");

        Mode = 4;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 0 && Host.LastIndexCount == 0,
            "UiCanvasDrawList vector primitives safely skip zero, NaN, and degenerate collinear inputs");

        Mode = 5;
        Host.ForceLayoutAndPaint(400.0f, 300.0f, out _, out _);
        Check(Host.LastDrawCommandCount == 1 && Host.LastIndexCount > 0,
            "Unified 3x3 white-block font atlas batches rects, all 4 vector primitives, and text into 1 single draw command");
    }

    [UiWidget("validation.knob", "Validation Knob", "Audio")]
    private sealed class ValidationKnobWidget : UiWidget, INotifyUiChanged, IUiCommandWidget
    {
        private double GainValue;

        public ValidationKnobWidget() : base("CustomWidget", "slider")
        {
            Interactive = true;
        }

        public event Action<string>? PropertyChanged;
        public event Action<object?>? CommandTriggered;

        public bool IsCapturing
        {
            get;
            private set;
        }

        public bool WasCaptureExercised
        {
            get;
            private set;
        }

        [UiProperty]
        public double Gain
        {
            get
            {
                return GainValue;
            }
            set
            {
                if (Math.Abs(GainValue - value) > 0.0001)
                {
                    GainValue = value;
                    InvalidatePaint();
                }
            }
        }

        [UiProperty]
        public string Caption
        {
            get;
            set;
        } = string.Empty;

        public void SetGainFromUser(double NextGain)
        {
            GainValue = NextGain;
            PropertyChanged?.Invoke(nameof(Gain));
        }

        public void FireCommand(object? Parameter)
        {
            CommandTriggered?.Invoke(Parameter);
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            return new UiSize(120.0f, 44.0f);
        }

        protected internal override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            IsCapturing = true;
            WasCaptureExercised = false;
            CapturePointer();
            return true;
        }

        protected internal override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
        {
            if (!IsCapturing)
            {
                return false;
            }
            WasCaptureExercised = true;
            return true;
        }

        protected internal override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            if (!IsCapturing)
            {
                return false;
            }
            IsCapturing = false;
            ReleasePointerCapture();
            return true;
        }
    }

    private sealed class KnobValidationViewModel : UiViewModelBase
    {
        private double GainValue;

        [UiProperty]
        public double Gain
        {
            get
            {
                return GainValue;
            }
            set
            {
                SetField(ref GainValue, value);
            }
        }

        public int CommandCount
        {
            get;
            private set;
        }

        public string? LastCommandParam
        {
            get;
            private set;
        }

        [UiCommand("adjustKnob")]
        public void AdjustKnob(string? Parameter)
        {
            CommandCount++;
            LastCommandParam = Parameter;
        }
    }
}
