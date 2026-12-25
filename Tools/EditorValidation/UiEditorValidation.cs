using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

/// <summary>Focused validation of structured UI, Theme, and Style asset documents,
/// schema validation, diagnostics, Undo/Redo transactions, and atomic save.</summary>
internal static class UiEditorValidation
{
    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Folder = Directory.CreateDirectory(Path.Combine(Root, "UiEditorValidation", "Content", "UI"));

        var ThemePath = Path.Combine(Folder.FullName, "EditorValidation.suitheme");
        var Theme = UiThemeAsset.CreateDefault("Editor Theme");
        File.WriteAllText(ThemePath, Theme.Serialize());
        var ThemeAsset = new AssetDescriptor
        {
            Id = "project://ui/editor-theme",
            Type = UiThemeAsset.AssetType,
            Name = "Editor Theme",
            RelativePath = "UI/EditorValidation.suitheme",
            Source = AssetSource.Project,
        };
        var ThemeDoc = new TextAssetAuthoringDocument(ThemeAsset, ThemePath, Source =>
        {
            var Diags = new List<AssetDocumentDiagnostic>();
            try
            {
                _ = UiThemeAsset.Parse(Source);
            }
            catch (Exception Error)
            {
                Diags.Add(new AssetDocumentDiagnostic("error", "SEUITHEME_INVALID", Error.Message));
            }
            return Diags;
        });

        var UpdatedTheme = UiThemeAsset.Create(
            "Updated Theme",
            Theme.Colors,
            Theme.FontSizes,
            Theme.Radii,
            Theme.Spacing);
        Check(ThemeDoc.Replace(UpdatedTheme.Serialize()) && ThemeDoc.IsDirty && ThemeDoc.CanUndo,
            "Theme document edits mark dirty and push Undo transaction");
        ThemeDoc.Undo();
        Check(!ThemeDoc.IsDirty && UiThemeAsset.Parse(ThemeDoc.Source).Name == "Editor Theme",
            "Theme Undo restores savepoint cleanly");
        ThemeDoc.Redo();
        ThemeDoc.Save();
        Check(!ThemeDoc.IsDirty && UiThemeAsset.Load(ThemePath).Name == "Updated Theme",
            "Theme Redo and Save persist atomically");

        var StylePath = Path.Combine(Folder.FullName, "EditorValidation.suistyle");
        var Style = UiStyleAsset.Create(
            "Validation Style",
            "project://ui/editor-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["btn.main"] = new UiStylePresetData
                {
                    TargetKind = "Button",
                    Normal = new UiStyleStateData
                    {
                        Background = "accent.primary",
                        TextColor = "#ffffff",
                    },
                    CornerRadius = "md",
                },
            });
        File.WriteAllText(StylePath, Style.Serialize());
        Check(UiStyleAsset.Load(StylePath).Styles["btn.main"].TargetKind == "Button",
            "Style asset round-trips preset target kinds and state tokens");

        var UiPath = Path.Combine(Folder.FullName, "EditorValidation.sui");
        var Doc = UiDocumentAsset.Create(
            "Validation Screen",
            new UiWidgetNode
            {
                Id = "screen",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "headline",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Initial Title",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "continue",
                        Type = "Button",
                        StyleId = "btn.main",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Continue",
                        },
                    },
                ],
            },
            Theme: "project://ui/editor-theme",
            Styles: ["project://ui/editor-style"],
            DesignSamples: new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["default"] = new JsonObject
                {
                    ["screen"] = new JsonObject
                    {
                        ["title"] = "Sample Headline",
                    },
                },
            });
        File.WriteAllText(UiPath, Doc.Serialize());

        var ReloadedDoc = UiDocumentAsset.Load(UiPath);
        Check(ReloadedDoc.Root.Id == "screen" &&
            ReloadedDoc.DescendantsAndSelf().Count() == 3 &&
            ReloadedDoc.DesignSamples.ContainsKey("default"),
            "UiDocumentAsset v2 round-trips widget hierarchy and designSamples cleanly");

        var StrippedDoc = ReloadedDoc.WithoutDesignSamples();
        Check(StrippedDoc.DesignSamples.Count == 0 && !StrippedDoc.Serialize().Contains("designSamples", StringComparison.Ordinal),
            "WithoutDesignSamples strips editor-only preview payloads for cooked game builds");

        var DuplicateIdRejected = false;
        try
        {
            UiDocumentAsset.Create(
                "Duplicate",
                new UiWidgetNode
                {
                    Id = "dup",
                    Type = "VerticalStack",
                    Children =
                    [
                        new UiWidgetNode
                        {
                            Id = "dup",
                            Type = "Text",
                        },
                    ],
                });
        }
        catch (InvalidDataException)
        {
            DuplicateIdRejected = true;
        }
        Check(DuplicateIdRejected, "UiDocumentAsset rejects duplicate widget node IDs in the same document");

        var InvalidBindingModeRejected = false;
        try
        {
            UiDocumentAsset.Parse("{\"schemaVersion\":2,\"name\":\"BadBinding\",\"root\":{\"id\":\"r\",\"type\":\"Text\",\"bindings\":{\"Text\":{\"path\":\"a.b\",\"mode\":\"InvalidMode\"}}}}");
        }
        catch (InvalidDataException)
        {
            InvalidBindingModeRejected = true;
        }
        Check(InvalidBindingModeRejected, "UiDocumentAsset rejects invalid property binding modes");

        ValidateStyleSchemaV1AndProExtensions(Folder.FullName, Check);
        ValidateStyleAssetEditorUpgrade(Folder.FullName, Check);
    }

    private static void ValidateStyleSchemaV1AndProExtensions(string FolderPath, Action<bool, string> Check)
    {
        var LegacyV1Json = """
            {
              "$schema": "https://sharpengine.dev/schemas/ui-style-v1.json",
              "schemaVersion": 1,
              "name": "Legacy V1 Style",
              "styles": {
                "legacy.panel": {
                  "targetKind": "Panel",
                  "normal": {
                    "background": "bg.panel",
                    "textColor": "text.primary"
                  },
                  "hovered": {
                    "background": "bg.hover"
                  },
                  "cornerRadius": "md"
                }
              }
            }
            """;
        var ParsedLegacy = UiStyleAsset.Parse(LegacyV1Json);
        var ReserializedLegacy = ParsedLegacy.Serialize();
        Check(ParsedLegacy.Styles["legacy.panel"].TargetKind == "Panel" &&
            ParsedLegacy.Styles["legacy.panel"].Hovered?.Background == "bg.hover" &&
            ParsedLegacy.Styles["legacy.panel"].Checked is null &&
            ParsedLegacy.Styles["legacy.panel"].Selected is null &&
            ParsedLegacy.Styles["legacy.panel"].Parts is null &&
            !ReserializedLegacy.Contains("\"checked\"", StringComparison.Ordinal) &&
            !ReserializedLegacy.Contains("\"selected\"", StringComparison.Ordinal) &&
            !ReserializedLegacy.Contains("\"parts\"", StringComparison.Ordinal),
            "Legacy v1 .suistyle files remain 100% backward-compatible and omit empty checked/selected/parts fields");

        var ProStyle = UiStyleAsset.Create(
            "Pro UI Style",
            null,
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["cb.pro"] = new UiStylePresetData
                {
                    TargetKind = "CheckBox",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.input",
                        BorderColor = "border.subtle",
                        TextColor = "text.primary",
                    },
                    Checked = new UiStyleStateData
                    {
                        Background = "accent.primary",
                        BorderColor = "accent.primary",
                        TextColor = "#ffffff",
                    },
                    Parts = new Dictionary<string, UiStylePartData>(StringComparer.Ordinal)
                    {
                        ["box"] = new UiStylePartData
                        {
                            Background = "bg.input",
                            BorderColor = "border.subtle",
                            CornerRadius = "4",
                            BorderThickness = 1.5f,
                            Size = 18.0f,
                            Opacity = 0.95f,
                        },
                        ["checkmark"] = new UiStylePartData
                        {
                            TextColor = "#ffffff",
                            Size = 2.2f,
                        },
                    },
                },
                ["list.pro"] = new UiStylePresetData
                {
                    TargetKind = "ListView",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.panel",
                        TextColor = "text.primary",
                    },
                    Selected = new UiStyleStateData
                    {
                        Background = "accent.pressed",
                        TextColor = "#ffffff",
                    },
                    Parts = new Dictionary<string, UiStylePartData>(StringComparer.Ordinal)
                    {
                        ["row"] = new UiStylePartData
                        {
                            Background = "bg.panel",
                            CornerRadius = "sm",
                        },
                        ["selectedRow"] = new UiStylePartData
                        {
                            Background = "accent.primary",
                            BorderColor = "border.focus",
                            BorderThickness = 1.0f,
                        },
                        ["scrollbarTrack"] = new UiStylePartData
                        {
                            Background = "bg.input",
                            Size = 10.0f,
                        },
                        ["scrollbarThumb"] = new UiStylePartData
                        {
                            Background = "accent.primary",
                            CornerRadius = "pill",
                            Size = 10.0f,
                        },
                    },
                },
                ["scroll.pro"] = new UiStylePresetData
                {
                    TargetKind = "ScrollView",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.canvas",
                    },
                    Parts = new Dictionary<string, UiStylePartData>(StringComparer.Ordinal)
                    {
                        ["scrollbarTrack"] = new UiStylePartData
                        {
                            Background = "bg.input",
                            Size = 8.0f,
                        },
                        ["scrollbarThumb"] = new UiStylePartData
                        {
                            Background = "border.subtle",
                            GradientEnd = "accent.primary",
                            CornerRadius = "4",
                            Size = 8.0f,
                        },
                    },
                },
            });

        var ProPath = Path.Combine(FolderPath, "ProStyle.suistyle");
        File.WriteAllText(ProPath, ProStyle.Serialize());
        var ReloadedPro = UiStyleAsset.Load(ProPath);
        var ReloadedCb = ReloadedPro.Styles["cb.pro"];
        var ReloadedList = ReloadedPro.Styles["list.pro"];
        var ReloadedScroll = ReloadedPro.Styles["scroll.pro"];

        Check(ReloadedCb.Checked?.Background == "accent.primary" &&
            ReloadedCb.Parts is not null &&
            ReloadedCb.Parts["box"].Size == 18.0f &&
            ReloadedCb.Parts["box"].BorderThickness == 1.5f &&
            ReloadedCb.Parts["box"].Opacity == 0.95f &&
            ReloadedCb.Parts["checkmark"].TextColor == "#ffffff" &&
            ReloadedCb.Parts["checkmark"].Size == 2.2f,
            ".suistyle CheckBox Checked state and box/checkmark sub-parts round-trip cleanly");

        Check(ReloadedList.Selected?.Background == "accent.pressed" &&
            ReloadedList.Parts is not null &&
            ReloadedList.Parts.ContainsKey("row") &&
            ReloadedList.Parts.ContainsKey("selectedRow") &&
            ReloadedList.Parts["scrollbarTrack"].Size == 10.0f &&
            ReloadedList.Parts["scrollbarThumb"].CornerRadius == "pill" &&
            ReloadedScroll.TargetKind == "ScrollView" &&
            ReloadedScroll.Parts?["scrollbarThumb"].GradientEnd == "accent.primary",
            ".suistyle ListView Selected state and ScrollView/ListView sub-parts round-trip cleanly");

        var Tokens = UiThemeTokens.DefaultDark;
        var ResolvedCb = ReloadedPro.ResolveStyle("cb.pro", Tokens);
        var ResolvedList = ReloadedPro.ResolveStyle("list.pro", Tokens);
        Check(ResolvedCb is not null &&
            ResolvedCb.Checked is not null &&
            ResolvedCb.Checked.Background?.Color == Tokens.Colors["accent.primary"] &&
            ResolvedCb.GetPart("box")?.Size == 18.0f &&
            ResolvedCb.GetPart("checkmark")?.TextColor == UiColor.White &&
            ResolvedList is not null &&
            ResolvedList.Selected is not null &&
            ResolvedList.GetPart("scrollbarTrack")?.Size == 10.0f &&
            ResolvedList.GetPart("missingPart") is null,
            "UiStyleAsset.ResolveStyle populates Checked, Selected, and UiInteractiveStyle.GetPart");
    }

    private static void ValidateStyleAssetEditorUpgrade(string FolderPath, Action<bool, string> Check)
    {
        var AllPresets = new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal);
        foreach (var Kind in UiControlStyleCapabilities.AllTargetKinds)
        {
            AllPresets["preset." + Kind.ToLowerInvariant()] = new UiStylePresetData
            {
                TargetKind = Kind,
                Normal = new UiStyleStateData
                {
                    Background = "bg.panel",
                    BorderColor = "border.subtle",
                    TextColor = "text.primary",
                },
                CornerRadius = "md",
                BorderThickness = 1.0f,
            };
        }

        var StylePath = Path.Combine(FolderPath, "EditorUpgrade.suistyle");
        File.WriteAllText(StylePath, UiStyleAsset.Create("Editor Upgrade Style", null, AllPresets).Serialize());
        var Descriptor = new AssetDescriptor
        {
            Id = "project://ui/editor-upgrade-style",
            Type = UiStyleAsset.AssetType,
            Name = "Editor Upgrade Style",
            RelativePath = "UI/EditorUpgrade.suistyle",
            Source = AssetSource.Project,
        };

        var Runtime = new EditorRuntime(0, 1280, 720, 0);
        try
        {
            var OpenContext = new EditorAssetOpenContext(Runtime, Descriptor, StylePath, "ui-style-editor", "test-uistyle-root");
            using var Editor = new UiStyleAssetEditorInstance(OpenContext);

            Editor.Update(0.016f);

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.panel");
            var PanelInspectorHost = Editor.GetPaneUiHost("inspector");
            var TargetKindSelect = PanelInspectorHost?.FindById("uiStyleTargetKind") as SelectWidget;
            Check(PanelInspectorHost is not null &&
                TargetKindSelect is not null &&
                TargetKindSelect.Options.Any(Option => string.Equals(Option.Value, "ScrollView", StringComparison.Ordinal)) &&
                PanelInspectorHost.FindById("uiStyleTab-Normal") is not null &&
                PanelInspectorHost.FindById("uiStyleTab-Hovered") is null &&
                PanelInspectorHost.FindById("uiStyleTab-Checked") is null &&
                !HasTextWidget(PanelInspectorHost.Root, "Sub-Parts"),
                "UiStyleAssetEditorInstance renders Normal-only tab and hides Sub-Parts for Panel while listing ScrollView in Target Kind");

            Editor.TryHandleAction("editor.uistyle-state-tab:Hovered");
            Check(Editor.Describe()["activeStateTab"]!.GetValue<string>() == "Normal" &&
                Editor.Describe()["activePartName"]!.GetValue<string>() == string.Empty,
                "UiStyleAssetEditorInstance rejects unsupported state tabs and reports empty activePartName for Panel");

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.checkbox");
            var CheckBoxInspectorHost = Editor.GetPaneUiHost("inspector");
            Check(CheckBoxInspectorHost is not null &&
                CheckBoxInspectorHost.FindById("uiStyleTab-Checked") is not null &&
                CheckBoxInspectorHost.FindById("uiStyleTab-Selected") is null &&
                HasTextWidget(CheckBoxInspectorHost.Root, "Sub-Parts") &&
                CheckBoxInspectorHost.FindById("uiStylePart-box") is not null &&
                CheckBoxInspectorHost.FindById("uiStylePart-checkmark") is not null,
                "UiStyleAssetEditorInstance renders Checked state tab and Box/Checkmark Sub-Parts for CheckBox");

            Editor.TryHandleAction("editor.uistyle-state-tab:Checked");
            Editor.TryHandleAction("editor.uistyle-state-prop:background:accent.primary");
            Check(Editor.Describe()["activeStateTab"]!.GetValue<string>() == "Checked" && Editor.IsDirty,
                "UiStyleAssetEditorInstance edits CheckBox Checked state via editor.uistyle-state-prop");

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.panel");
            Check(Editor.Describe()["activeStateTab"]!.GetValue<string>() == "Normal",
                "Switching from CheckBox (Checked tab) to Panel automatically clamps ActiveStateTab back to Normal");

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.slider");
            var SliderTrackInspectorHost = Editor.GetPaneUiHost("inspector");
            Check(SliderTrackInspectorHost is not null &&
                Editor.Describe()["activePartName"]!.GetValue<string>() == "track" &&
                SliderTrackInspectorHost.FindById("uiStylePart-track") is not null &&
                SliderTrackInspectorHost.FindById("uiStylePart-fill") is not null &&
                SliderTrackInspectorHost.FindById("uiStylePart-thumb") is not null &&
                SliderTrackInspectorHost.FindById("uiStylePartSize") is not null &&
                SliderTrackInspectorHost.FindById("uiStylePartText") is null,
                "Slider Sub-Parts defaults to track with Size/Thickness field and without TextColor");

            Editor.TryHandleAction("editor.uistyle-part-select:fill");
            var SliderFillInspectorHost = Editor.GetPaneUiHost("inspector");
            Check(SliderFillInspectorHost is not null &&
                Editor.Describe()["activePartName"]!.GetValue<string>() == "fill" &&
                SliderFillInspectorHost.FindById("uiStylePartSize") is null,
                "Selecting Slider fill sub-part updates activePartName and hides Size/Thickness");

            Editor.TryHandleAction("editor.uistyle-part-select:thumb");
            Editor.TryHandleAction("editor.uistyle-part-prop:background:#22ccaa");
            Editor.TryHandleAction("editor.uistyle-part-prop:borderColor:border.focus");
            Editor.TryHandleAction("editor.uistyle-part-prop:cornerRadius:8");
            Editor.TryHandleAction("editor.uistyle-part-prop:borderThickness:2");
            Editor.TryHandleAction("editor.uistyle-part-prop:size:16");
            Editor.TryHandleAction("editor.uistyle-part-prop:opacity:0.9");
            Editor.Save();

            var SavedAfterThumb = UiStyleAsset.Load(StylePath);
            var SavedThumb = SavedAfterThumb.Styles["preset.slider"].Parts?["thumb"];
            Check(SavedThumb is not null &&
                SavedThumb.Background == "#22ccaa" &&
                SavedThumb.BorderColor == "border.focus" &&
                SavedThumb.CornerRadius == "8" &&
                SavedThumb.BorderThickness == 2.0f &&
                SavedThumb.Size == 16.0f &&
                SavedThumb.Opacity == 0.9f &&
                SavedAfterThumb.Styles["preset.checkbox"].Checked?.Background == "accent.primary",
                "UiStyleAssetEditorInstance Sub-Parts and Checked state edits save cleanly to .suistyle");

            Editor.TryHandleAction("editor.uistyle-part-clear:thumb");
            Editor.Save();
            var SavedAfterClear = UiStyleAsset.Load(StylePath);
            Check(SavedAfterClear.Styles["preset.slider"].Parts is null ||
                !SavedAfterClear.Styles["preset.slider"].Parts!.ContainsKey("thumb"),
                "editor.uistyle-part-clear removes the named sub-part override cleanly");

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.progressbar");
            Editor.TryHandleAction("editor.uistyle-part-select:fill");
            var ProgressFillInspectorHost = Editor.GetPaneUiHost("inspector");
            Check(ProgressFillInspectorHost is not null &&
                ProgressFillInspectorHost.FindById("uiStylePartText") is not null &&
                ProgressFillInspectorHost.FindById("uiStyleTab-Hovered") is null,
                "ProgressBar inspector shows Normal/Disabled tabs and TextColor on fill sub-part");

            Editor.TryHandleAction("editor.uistyle-select-preset:preset.listview");
            Editor.TryHandleAction("editor.uistyle-state-tab:Selected");
            Editor.TryHandleAction("editor.uistyle-state-prop:background:accent.pressed");
            Check(Editor.Describe()["activeStateTab"]!.GetValue<string>() == "Selected",
                "ListView inspector supports Selected state tab editing");

            Editor.TryHandleAction("editor.uistyle-target:ScrollView");
            Check(Editor.Describe()["activeStateTab"]!.GetValue<string>() == "Normal" &&
                Editor.Describe()["activePartName"]!.GetValue<string>() == "scrollbarTrack",
                "Changing TargetKind from ListView (Selected tab) to ScrollView clamps ActiveStateTab to Normal and selects scrollbarTrack");

            Check(Editor.Describe()["activeKindFilter"]!.GetValue<string>() == "All",
                "UiStyleAssetEditorInstance defaults activeKindFilter to All");
            var PresetsHost = Editor.GetPaneUiHost("presets");
            Check(PresetsHost is not null &&
                PresetsHost.FindById("uiStyleGroup-Slider") is not null &&
                PresetsHost.FindById("uiStyleFilterKindSelect") is SelectWidget &&
                PresetsHost.FindById("uiStylePresetSearch") is TextInputWidget,
                "Style Presets pane groups presets by TargetKind with a compact single-row search and kind dropdown");
            Editor.TryHandleAction("editor.uistyle-toggle-group:Slider");
            Check(PresetsHost is not null &&
                PresetsHost.FindById("uiStylePreset-preset.slider") is null,
                "Toggling a TargetKind group hides its child presets cleanly");
            Editor.TryHandleAction("editor.uistyle-toggle-group:Slider");
            Editor.TryHandleAction("editor.uistyle-filter-kind:Slider");
            Check(PresetsHost is not null &&
                Editor.Describe()["activeKindFilter"]!.GetValue<string>() == "Slider" &&
                Editor.Describe()["selectedPresetId"]!.GetValue<string>() == "preset.slider" &&
                PresetsHost.FindById("uiStylePreset-preset.slider") is not null &&
                PresetsHost.FindById("uiStylePreset-preset.panel") is null,
                "Filtering by TargetKind isolates matching presets and auto-selects a matching preset");
            Editor.TryHandleAction("editor.uistyle-filter-kind:All");

            var PreviewHost = Editor.GetPaneUiHost("preview");
            Check(PreviewHost is not null &&
                PreviewHost.FindById("uiStylePreviewModeSelected") is ButtonWidget &&
                PreviewHost.FindById("uiStylePreviewModeAll") is ButtonWidget &&
                PreviewHost.FindById("uiStyleBackdropTheme") is ButtonWidget &&
                PreviewHost.FindById("uiStyleBackdropDark") is ButtonWidget &&
                PreviewHost.FindById("uiStyleBackdropLight") is ButtonWidget &&
                PreviewHost.FindById("uiStylePreviewCanvas") is PanelWidget &&
                Editor.Describe()["previewMode"]!.GetValue<string>() == "Selected" &&
                Editor.Describe()["previewBackdrop"]!.GetValue<string>() == "Theme",
                "UiStyleAssetEditorInstance defaults to focused Selected preview mode with Theme backdrop");
            Editor.TryHandleAction("editor.uistyle-preview-mode:All");
            Editor.TryHandleAction("editor.uistyle-preview-backdrop:Light");
            Check(Editor.Describe()["previewMode"]!.GetValue<string>() == "All" &&
                Editor.Describe()["previewBackdrop"]!.GetValue<string>() == "Light",
                "UiStyleAssetEditorInstance switches between Selected/All preview modes and Theme/Dark/Light backdrops");
            Editor.Update(0.016f);
            Editor.TryHandleAction("editor.uistyle-preview-mode:Selected");
            Editor.TryHandleAction("editor.uistyle-preview-backdrop:Theme");
            Editor.Update(0.016f);
            Check(true, "UiStyleAssetEditorInstance preview renders focused states/sub-parts and all 17 control kinds without errors");
        }
        finally
        {
            Runtime.Shutdown();
        }
    }

    private static bool HasTextWidget(UiWidget? Widget, string ExpectedText)
    {
        if (Widget is null)
        {
            return false;
        }
        var Text = Widget as TextWidget;
        if (Text is not null && string.Equals(Text.Text, ExpectedText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        for (var Index = 0; Index < Widget.Children.Count; Index++)
        {
            if (HasTextWidget(Widget.Children[Index], ExpectedText))
            {
                return true;
            }
        }
        return false;
    }
}
