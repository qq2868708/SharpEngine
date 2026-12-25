using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class UiStyleAssetEditorInstance : IAssetEditorInstance
{
    private readonly EditorAssetOpenContext Context;
    private readonly TextAssetAuthoringDocument Document;
    private readonly string SlotId;
    private readonly UiHost CanvasHost;
    private UiStyleAsset? CurrentStyle;
    private string SelectedPresetId = string.Empty;
    private string ActiveStateTab = "Normal";
    private string ActivePartName = string.Empty;
    private string LastPreviewSignature = string.Empty;
    private readonly UiTreeView PresetsTreeView = new([]);
    private readonly Dictionary<string, (string Signature, string Markup)> PaneMarkupCache = new(StringComparer.Ordinal);

    public UiStyleAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new TextAssetAuthoringDocument(Context.Asset, Context.Path, ValidateStyleSource);
        SlotId = "ui-style:" + Context.EditorRootId;
        CanvasHost = new UiHost(Context.EditorRootId, SlotId);
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Context.Runtime.Assets, UriOrPath);
        Context.Runtime.NativeCanvases.Register(SlotId, CanvasHost);
        SyncFromDocument();
    }

    public AssetDescriptor Asset
    {
        get
        {
            return Context.Asset;
        }
    }

    public string EditorId
    {
        get
        {
            return "ui-style-editor";
        }
    }

    public string Title
    {
        get
        {
            return Asset.Name;
        }
    }

    public string PrimaryPaneId
    {
        get
        {
            return "preview";
        }
    }

    public bool IsDirty
    {
        get
        {
            return Document.IsDirty;
        }
    }

    public bool IsReadOnly
    {
        get
        {
            return Document.IsReadOnly;
        }
    }

    public IReadOnlyList<AssetEditorPaneDefinition> Panes { get; } =
    [
        new("preview", "Preview", false),
        new("presets", "Presets"),
        new("inspector", "Inspector"),
        new("diagnostics", "Diagnostics"),
        new("source", "Source"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands { get; } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
        new("add-preset", "Add Preset", "Presets", 200, "add", true),
        new("duplicate-preset", "Duplicate Preset", "Presets", 210),
        new("delete-preset", "Delete Preset", "Presets", 220),
    ];

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return AssetEditorInstanceUtilities.CreateDocumentLayout("preview", "inspector", "presets", "diagnostics", "source");
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            "add-preset" => !IsReadOnly && CurrentStyle is not null,
            "duplicate-preset" or "delete-preset" => !IsReadOnly && CurrentStyle is not null &&
                !string.IsNullOrEmpty(SelectedPresetId) && CurrentStyle.Styles.ContainsKey(SelectedPresetId),
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (CommandId == "undo")
        {
            if (Document.Undo())
            {
                SyncFromDocument();
            }
            return;
        }
        if (CommandId == "redo")
        {
            if (Document.Redo())
            {
                SyncFromDocument();
            }
            return;
        }
        if (IsReadOnly || CurrentStyle is null)
        {
            return;
        }

        if (CommandId == "add-preset")
        {
            EditStyle(Style =>
            {
                var Map = new Dictionary<string, UiStylePresetData>(Style.Styles, StringComparer.Ordinal);
                var NewId = NextPresetId(Map.Keys, "preset");
                Map[NewId] = new UiStylePresetData
                {
                    TargetKind = "Panel",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.surface",
                        BorderColor = "border.default",
                        TextColor = "text.primary",
                    },
                    CornerRadius = "md",
                    BorderThickness = 1.0f,
                    Padding = UiThickness.All(10.0f),
                };
                SelectedPresetId = NewId;
                return UiStyleAsset.Create(Style.Name, Style.Theme, Map);
            });
        }
        else if (CommandId == "duplicate-preset" && CurrentStyle.Styles.ContainsKey(SelectedPresetId))
        {
            var CopySource = CurrentStyle.Styles[SelectedPresetId];
            EditStyle(Style =>
            {
                var Map = new Dictionary<string, UiStylePresetData>(Style.Styles, StringComparer.Ordinal);
                var NewId = NextPresetId(Map.Keys, SelectedPresetId + "-copy");
                Map[NewId] = CopySource;
                SelectedPresetId = NewId;
                return UiStyleAsset.Create(Style.Name, Style.Theme, Map);
            });
        }
        else if (CommandId == "delete-preset" && CurrentStyle.Styles.ContainsKey(SelectedPresetId))
        {
            var ToRemove = SelectedPresetId;
            EditStyle(Style =>
            {
                var Map = new Dictionary<string, UiStylePresetData>(Style.Styles, StringComparer.Ordinal);
                Map.Remove(ToRemove);
                SelectedPresetId = Map.Keys.OrderBy(K => K, StringComparer.Ordinal).FirstOrDefault() ?? string.Empty;
                return UiStyleAsset.Create(Style.Name, Style.Theme, Map);
            });
        }
    }

    public bool TryHandleAction(string Action)
    {
        if (Action.StartsWith("editor.uistyle-select-preset:", StringComparison.Ordinal))
        {
            var Id = Uri.UnescapeDataString(Action["editor.uistyle-select-preset:".Length..]);
            if (CurrentStyle is not null && CurrentStyle.Styles.ContainsKey(Id))
            {
                SelectedPresetId = Id;
                ClampActiveSelectionForPreset();
                RebuildPreviewTree(Force: true);
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-state-tab:", StringComparison.Ordinal))
        {
            var NextTab = Action["editor.uistyle-state-tab:".Length..];
            var Capability = GetSelectedPresetCapability();
            if (Capability.SupportedStates.Contains(NextTab, StringComparer.Ordinal))
            {
                ActiveStateTab = NextTab;
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-part-select:", StringComparison.Ordinal))
        {
            var NextPart = Uri.UnescapeDataString(Action["editor.uistyle-part-select:".Length..]).Trim();
            var Capability = GetSelectedPresetCapability();
            if (Capability.Parts.Any(Part => string.Equals(Part.Name, NextPart, StringComparison.Ordinal)))
            {
                ActivePartName = NextPart;
            }
            return true;
        }
        if (IsReadOnly || CurrentStyle is null)
        {
            return false;
        }

        if (Action.StartsWith("editor.uistyle-name:", StringComparison.Ordinal))
        {
            var NextName = Action["editor.uistyle-name:".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(NextName))
            {
                EditStyle(Style => UiStyleAsset.Create(NextName, Style.Theme, Style.Styles));
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-theme:", StringComparison.Ordinal))
        {
            var ThemeUri = Action["editor.uistyle-theme:".Length..].Trim();
            EditStyle(Style => UiStyleAsset.Create(Style.Name, string.IsNullOrEmpty(ThemeUri) ? null : ThemeUri, Style.Styles));
            return true;
        }

        if (!CurrentStyle.Styles.ContainsKey(SelectedPresetId))
        {
            return false;
        }

        if (Action.StartsWith("editor.uistyle-target:", StringComparison.Ordinal))
        {
            var Kind = Action["editor.uistyle-target:".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(Kind))
            {
                UpdateSelectedPreset(Preset => Preset with
                {
                    TargetKind = Kind,
                });
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-preset-num:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.uistyle-preset-num:".Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                float Parsed;
                var HasFloat = float.TryParse(Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed);
                if (Parts[0] == "borderThickness")
                {
                    UpdateSelectedPreset(P => P with
                    {
                        BorderThickness = HasFloat ? MathF.Max(0.0f, Parsed) : null,
                    });
                }
                else if (Parts[0] == "transitionSeconds")
                {
                    UpdateSelectedPreset(P => P with
                    {
                        TransitionSeconds = HasFloat ? MathF.Max(0.0f, Parsed) : null,
                    });
                }
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-preset-str:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.uistyle-preset-str:".Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                var Raw = Parts[1].Trim();
                var Value = string.IsNullOrEmpty(Raw) ? null : Raw;
                if (Parts[0] == "cornerRadius")
                {
                    UpdateSelectedPreset(P => P with
                    {
                        CornerRadius = Value,
                    });
                }
                else if (Parts[0] == "fontSize")
                {
                    UpdateSelectedPreset(P => P with
                    {
                        FontSize = Value,
                    });
                }
                else if (Parts[0] == "fontRole")
                {
                    UiFontRole Role;
                    UiFontRole? ParsedRole = Value is not null && Enum.TryParse<UiFontRole>(Value, true, out Role) ? Role : null;
                    UpdateSelectedPreset(P => P with
                    {
                        FontRole = ParsedRole,
                    });
                }
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-state-prop:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.uistyle-state-prop:".Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                var Prop = Parts[0];
                var Raw = Parts[1].Trim();
                var Val = string.IsNullOrEmpty(Raw) ? null : Raw;
                UpdateSelectedState(State =>
                {
                    return Prop switch
                    {
                        "background" => State with
                        {
                            Background = Val,
                        },
                        "gradientEnd" => State with
                        {
                            GradientEnd = Val,
                        },
                        "borderColor" => State with
                        {
                            BorderColor = Val,
                        },
                        "textColor" => State with
                        {
                            TextColor = Val,
                        },
                        "imageAsset" => State with
                        {
                            ImageAsset = Val,
                        },
                        "nineSliceMargins" => ParseStateNineSlice(Val, State),
                        "opacity" => ParseNullableOpacity(Val, State),
                        _ => State,
                    };
                });
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-part-clear:", StringComparison.Ordinal))
        {
            var PartName = Uri.UnescapeDataString(Action["editor.uistyle-part-clear:".Length..]).Trim();
            if (string.IsNullOrEmpty(PartName))
            {
                PartName = ActivePartName;
            }
            if (!string.IsNullOrEmpty(PartName))
            {
                UpdateSelectedPreset(Preset =>
                {
                    if (Preset.Parts is null || !Preset.Parts.ContainsKey(PartName))
                    {
                        return Preset;
                    }
                    var NextParts = new Dictionary<string, UiStylePartData>(Preset.Parts, StringComparer.Ordinal);
                    NextParts.Remove(PartName);
                    return Preset with
                    {
                        Parts = NextParts.Count > 0 ? NextParts : null,
                    };
                });
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-part-prop:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.uistyle-part-prop:".Length..].Split(':', 2);
            var Capability = GetSelectedPresetCapability();
            if (Parts.Length == 2 &&
                !string.IsNullOrEmpty(ActivePartName) &&
                Capability.Parts.Any(Part => string.Equals(Part.Name, ActivePartName, StringComparison.Ordinal)))
            {
                var Prop = Parts[0];
                var Raw = Parts[1].Trim();
                var Val = string.IsNullOrEmpty(Raw) ? null : Raw;
                UpdateSelectedPart(Part =>
                {
                    return Prop switch
                    {
                        "background" => Part with
                        {
                            Background = Val,
                        },
                        "gradientEnd" => Part with
                        {
                            GradientEnd = Val,
                        },
                        "borderColor" => Part with
                        {
                            BorderColor = Val,
                        },
                        "textColor" => Part with
                        {
                            TextColor = Val,
                        },
                        "cornerRadius" => Part with
                        {
                            CornerRadius = Val,
                        },
                        "borderThickness" => ParsePartNullableNonNegativeFloat(Val, Part, (CurrentPart, NextValue) => CurrentPart with
                        {
                            BorderThickness = NextValue,
                        }),
                        "size" => ParsePartNullableNonNegativeFloat(Val, Part, (CurrentPart, NextValue) => CurrentPart with
                        {
                            Size = NextValue,
                        }),
                        "opacity" => ParsePartNullableOpacity(Val, Part),
                        "imageAsset" => Part with
                        {
                            ImageAsset = Val,
                        },
                        "nineSliceMargins" => ParsePartNineSlice(Val, Part),
                        _ => Part,
                    };
                });
            }
            return true;
        }
        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        var Signature = PaneId switch
        {
            "preview" => SlotId,
            "presets" => $"{Document.Revision}|{SelectedPresetId}|{IsReadOnly}|{Asset.Id}|{Context.Runtime.Assets?.Assets.Count ?? 0}",
            "inspector" => $"{Document.Revision}|{SelectedPresetId}|{ActiveStateTab}|{ActivePartName}|{IsReadOnly}",
            "diagnostics" => $"{Document.Revision}|{Document.Diagnostics.Count}",
            "source" => Document.Revision.ToString(CultureInfo.InvariantCulture),
            _ => string.Empty,
        };
        (string Signature, string Markup) Cached;
        if (PaneMarkupCache.TryGetValue(PaneId, out Cached) && string.Equals(Cached.Signature, Signature, StringComparison.Ordinal))
        {
            return Cached.Markup;
        }
        var Markup = PaneId switch
        {
            "preview" => BuildPreviewPane(),
            "presets" => BuildPresetsPane(),
            "inspector" => BuildInspectorPane(),
            "diagnostics" => AssetEditorInstanceUtilities.Diagnostics(Document.Diagnostics),
            "source" => AssetEditorInstanceUtilities.Source(Document.Source),
            _ => string.Empty,
        };
        PaneMarkupCache[PaneId] = (Signature, Markup);
        return Markup;
    }

    public void Save()
    {
        Document.Save();
        SyncFromDocument();
    }

    public void Update(float DeltaSeconds)
    {
        UiEditorHostBridge.UpdateCanvasHost(Context, CanvasHost, "uiStylePreviewCanvas", DeltaSeconds, 960.0f, 640.0f);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["editorId"] = EditorId,
            ["assetId"] = Asset.Id,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["name"] = CurrentStyle?.Name ?? Asset.Name,
            ["theme"] = CurrentStyle?.Theme,
            ["presetCount"] = CurrentStyle?.Styles.Count ?? 0,
            ["selectedPresetId"] = SelectedPresetId,
            ["activeStateTab"] = ActiveStateTab,
            ["activePartName"] = ActivePartName,
            ["diagnosticCount"] = Document.Diagnostics.Count,
            ["canvasSlotId"] = SlotId,
        };
    }

    public void Dispose()
    {
        Context.Runtime.NativeCanvases.Unregister(SlotId);
    }

    private string BuildPreviewPane()
    {
        return "<div class=\"viewport3d\"><viewport id=\"uiStylePreviewCanvas\" data-native-ui-canvas=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
            "\" tabindex=\"0\" /></div>";
    }

    private string BuildPresetsPane()
    {
        if (CurrentStyle is null)
        {
            return "<div class=\"ui-editor-empty\">Style JSON has errors. See Diagnostics.</div>";
        }
        var Markup = new StringBuilder("<div class=\"asset-inspector\">");
        Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField("Asset ID", Asset.Id));
        Markup.Append(AssetEditorInstanceUtilities.Field("Style Sheet Name", CurrentStyle.Name, "editor.uistyle-name:", IsReadOnly, Id: "uiStyleNameInput"));
        Markup.Append(UiValueEditors.Reference(
            "Theme",
            "uiStyleThemeSelect",
            CurrentStyle.Theme ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiTheme", "Default Dark"),
            "editor.uistyle-theme:",
            IsReadOnly));

        if (!IsReadOnly)
        {
            Markup.Append("<div class=\"ui-action-row\">");
            Markup.Append(UiEditorHostBridge.BuildButton("uiStyleAddPreset", "Add Preset", "editor.asset-command:add-preset"));
            Markup.Append(UiEditorHostBridge.BuildButton("uiStyleDupPreset", "Duplicate", "editor.asset-command:duplicate-preset", CanExecuteCommand("duplicate-preset")));
            Markup.Append(UiEditorHostBridge.BuildButton("uiStyleDelPreset", "Delete", "editor.asset-command:delete-preset", CanExecuteCommand("delete-preset")));
            Markup.Append("</div>");
        }

        Markup.Append("<div class=\"ui-section-title\">Style Presets</div>");
        var PresetRows = CurrentStyle.Styles
            .OrderBy(Entry => Entry.Key, StringComparer.Ordinal)
            .Select(Pair =>
            {
                var Enc = Uri.EscapeDataString(Pair.Key);
                return new UiTreeRow(
                    Pair.Key,
                    Pair.Key,
                    $"{Pair.Value.TargetKind} preset",
                    EditorResourceUris.IconSource("style"),
                    0,
                    string.Equals(Pair.Key, SelectedPresetId, StringComparison.Ordinal),
                    false,
                    false,
                    "editor.uistyle-select-preset:" + Enc,
                    string.Empty,
                    "uiStylePreset-" + Enc,
                    string.Empty);
            }).ToArray();
        PresetsTreeView.SetRows(PresetRows);
        Markup.Append("<div class=\"ui-presets-tree\">")
            .Append(PresetsTreeView.BuildLayout(default))
            .Append("</div></div>");
        return Markup.ToString();
    }

    private string BuildInspectorPane()
    {
        if (CurrentStyle is null || !CurrentStyle.Styles.ContainsKey(SelectedPresetId))
        {
            return "<div class=\"ui-editor-empty\">Select a style preset to edit its states and tokens.</div>";
        }
        var Preset = CurrentStyle.Styles[SelectedPresetId];
        var Capability = UiControlStyleCapabilities.GetForKind(Preset.TargetKind);
        var Tokens = ResolveThemeTokens();
        var Markup = new StringBuilder("<div class=\"asset-inspector\">");
        Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField("Preset Id", SelectedPresetId));
        Markup.Append(UiValueEditors.Choice(
            "Target Kind",
            "uiStyleTargetKind",
            Preset.TargetKind,
            UiControlStyleCapabilities.AllTargetKinds.Select(K => (K, K)),
            "editor.uistyle-target:",
            IsReadOnly));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Corner Radius",
            Preset.CornerRadius ?? string.Empty,
            "editor.uistyle-preset-str:cornerRadius:",
            IsReadOnly,
            Hint: "Token or px",
            Id: "uiStyleCornerRadius"));
        Markup.Append(UiValueEditors.Number(
            "Border Thickness",
            new UiValueInput(
                "uiStyleBorderThickness",
                Preset.BorderThickness.HasValue ? Preset.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                "editor.uistyle-preset-num:borderThickness:",
                IsReadOnly,
                "number"),
            Class: "asset-field"));
        Markup.Append(UiValueEditors.Choice(
            "Font Role",
            "uiStyleFontRole",
            Preset.FontRole?.ToString() ?? string.Empty,
            new[] { (string.Empty, "(Default)"), ("Regular", "Regular"), ("Bold", "Bold"), ("Mono", "Mono") },
            "editor.uistyle-preset-str:fontRole:",
            IsReadOnly));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Font Size",
            Preset.FontSize ?? string.Empty,
            "editor.uistyle-preset-str:fontSize:",
            IsReadOnly,
            Hint: "Token or px",
            Id: "uiStyleFontSize"));
        Markup.Append(UiValueEditors.Number(
            "Transition (s)",
            new UiValueInput(
                "uiStyleTransition",
                Preset.TransitionSeconds.HasValue ? Preset.TransitionSeconds.Value.ToString("0.###", CultureInfo.InvariantCulture) : "0.08",
                "editor.uistyle-preset-num:transitionSeconds:",
                IsReadOnly,
                "number"),
            Class: "asset-field"));

        Markup.Append("<div class=\"ui-section-title\">State Overrides</div><div class=\"ui-action-row\">");
        foreach (var Tab in Capability.SupportedStates)
        {
            var TabClass = string.Equals(Tab, ActiveStateTab, StringComparison.Ordinal) ? "asset-button selected" : "asset-button";
            Markup.Append(UiEditorHostBridge.BuildButton("uiStyleTab-" + Tab, Tab, "editor.uistyle-state-tab:" + Tab, true, TabClass));
        }
        Markup.Append("</div>");

        var StateData = ReadStateForTab(Preset, ActiveStateTab) ?? new UiStyleStateData();
        var ColorTokenNames = string.Join(", ", Tokens.Colors.Keys.OrderBy(K => K, StringComparer.Ordinal).Take(4));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Background",
            StateData.Background ?? string.Empty,
            "editor.uistyle-state-prop:background:",
            IsReadOnly,
            ColorTokenNames,
            "uiStyleStateBg"));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Gradient End",
            StateData.GradientEnd ?? string.Empty,
            "editor.uistyle-state-prop:gradientEnd:",
            IsReadOnly,
            Id: "uiStyleStateGrad"));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Border Color",
            StateData.BorderColor ?? string.Empty,
            "editor.uistyle-state-prop:borderColor:",
            IsReadOnly,
            Id: "uiStyleStateBorder"));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Text Color",
            StateData.TextColor ?? string.Empty,
            "editor.uistyle-state-prop:textColor:",
            IsReadOnly,
            Id: "uiStyleStateText"));
        Markup.Append(UiValueEditors.Reference(
            "Image Asset",
            "uiStyleStateImage",
            StateData.ImageAsset ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)"),
            "editor.uistyle-state-prop:imageAsset:",
            IsReadOnly));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "9-Slice Margins",
            StateData.NineSliceMargins.HasValue
                ? $"{StateData.NineSliceMargins.Value.Left:0.##}, {StateData.NineSliceMargins.Value.Top:0.##}, {StateData.NineSliceMargins.Value.Right:0.##}, {StateData.NineSliceMargins.Value.Bottom:0.##}"
                : string.Empty,
            "editor.uistyle-state-prop:nineSliceMargins:",
            IsReadOnly,
            "L, T, R, B",
            "uiStyleStateNineSlice"));
        Markup.Append(AssetEditorInstanceUtilities.Field(
            "Opacity",
            StateData.Opacity.HasValue ? StateData.Opacity.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty,
            "editor.uistyle-state-prop:opacity:",
            IsReadOnly,
            "0..1",
            "uiStyleStateOpacity"));

        if (Capability.Parts.Count > 0)
        {
            Markup.Append("<div class=\"ui-section-title\">Sub-Parts</div><div class=\"ui-action-row\">");
            foreach (var PartCap in Capability.Parts)
            {
                var PillClass = string.Equals(PartCap.Name, ActivePartName, StringComparison.Ordinal)
                    ? "asset-button selected"
                    : "asset-button";
                Markup.Append(UiEditorHostBridge.BuildButton(
                    "uiStylePart-" + PartCap.Name,
                    PartCap.DisplayName,
                    "editor.uistyle-part-select:" + PartCap.Name,
                    true,
                    PillClass));
            }
            Markup.Append("</div>");

            var ActiveCap = Capability.Parts.FirstOrDefault(
                Part => string.Equals(Part.Name, ActivePartName, StringComparison.Ordinal)) ?? Capability.Parts[0];
            UiStylePartData? ExistingPart = null;
            var HasPartOverride = Preset.Parts is not null &&
                Preset.Parts.TryGetValue(ActiveCap.Name, out ExistingPart) &&
                ExistingPart is not null;
            var PartData = ExistingPart ?? new UiStylePartData();

            if (!IsReadOnly)
            {
                Markup.Append("<div class=\"ui-action-row\">");
                Markup.Append(UiEditorHostBridge.BuildButton(
                    "uiStylePartClear-" + ActiveCap.Name,
                    "Clear " + ActiveCap.DisplayName,
                    "editor.uistyle-part-clear:" + ActiveCap.Name,
                    HasPartOverride));
                Markup.Append("</div>");
            }

            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Background",
                PartData.Background ?? string.Empty,
                "editor.uistyle-part-prop:background:",
                IsReadOnly,
                ColorTokenNames,
                "uiStylePartBg"));
            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Gradient End",
                PartData.GradientEnd ?? string.Empty,
                "editor.uistyle-part-prop:gradientEnd:",
                IsReadOnly,
                Id: "uiStylePartGrad"));
            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Border Color",
                PartData.BorderColor ?? string.Empty,
                "editor.uistyle-part-prop:borderColor:",
                IsReadOnly,
                Id: "uiStylePartBorder"));
            if (ActiveCap.SupportsTextColor)
            {
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "Text Color",
                    PartData.TextColor ?? string.Empty,
                    "editor.uistyle-part-prop:textColor:",
                    IsReadOnly,
                    Id: "uiStylePartText"));
            }
            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Corner Radius",
                PartData.CornerRadius ?? string.Empty,
                "editor.uistyle-part-prop:cornerRadius:",
                IsReadOnly,
                Hint: "Token or px",
                Id: "uiStylePartCornerRadius"));
            Markup.Append(UiValueEditors.Number(
                "Border Thickness",
                new UiValueInput(
                    "uiStylePartBorderThickness",
                    PartData.BorderThickness.HasValue ? PartData.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                    "editor.uistyle-part-prop:borderThickness:",
                    IsReadOnly,
                    "number"),
                Class: "asset-field"));
            if (ActiveCap.SupportsSize)
            {
                Markup.Append(UiValueEditors.Number(
                    "Size / Thickness",
                    new UiValueInput(
                        "uiStylePartSize",
                        PartData.Size.HasValue ? PartData.Size.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                        "editor.uistyle-part-prop:size:",
                        IsReadOnly,
                        "number"),
                    Class: "asset-field"));
            }
            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Opacity",
                PartData.Opacity.HasValue ? PartData.Opacity.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty,
                "editor.uistyle-part-prop:opacity:",
                IsReadOnly,
                "0..1",
                "uiStylePartOpacity"));
        }

        Markup.Append("</div>");
        return Markup.ToString();
    }

    private void EditStyle(Func<UiStyleAsset, UiStyleAsset> Transform)
    {
        if (CurrentStyle is null)
        {
            return;
        }
        try
        {
            var Next = Transform(CurrentStyle);
            if (Document.Replace(Next.Serialize() + Environment.NewLine))
            {
                SyncFromDocument();
            }
        }
        catch (InvalidDataException Error)
        {
            Context.SetStatus(Error.Message);
        }
    }

    private void UpdateSelectedPreset(Func<UiStylePresetData, UiStylePresetData> Transform)
    {
        EditStyle(Style =>
        {
            var Map = new Dictionary<string, UiStylePresetData>(Style.Styles, StringComparer.Ordinal);
            UiStylePresetData? Existing;
            if (Map.TryGetValue(SelectedPresetId, out Existing) && Existing is not null)
            {
                Map[SelectedPresetId] = Transform(Existing);
            }
            return UiStyleAsset.Create(Style.Name, Style.Theme, Map);
        });
    }

    private void UpdateSelectedState(Func<UiStyleStateData, UiStyleStateData> Transform)
    {
        UpdateSelectedPreset(Preset =>
        {
            var CurrentState = ReadStateForTab(Preset, ActiveStateTab) ?? new UiStyleStateData();
            var NextState = Transform(CurrentState);
            return ActiveStateTab switch
            {
                "Normal" => Preset with
                {
                    Normal = NextState,
                },
                "Hovered" => Preset with
                {
                    Hovered = NextState,
                },
                "Pressed" => Preset with
                {
                    Pressed = NextState,
                },
                "Disabled" => Preset with
                {
                    Disabled = NextState,
                },
                "Focused" => Preset with
                {
                    Focused = NextState,
                },
                "Checked" => Preset with
                {
                    Checked = NextState,
                },
                "Selected" => Preset with
                {
                    Selected = NextState,
                },
                _ => Preset,
            };
        });
    }

    private void UpdateSelectedPart(Func<UiStylePartData, UiStylePartData> Transform)
    {
        var PartName = ActivePartName;
        if (string.IsNullOrEmpty(PartName))
        {
            return;
        }
        UpdateSelectedPreset(Preset =>
        {
            UiStylePartData? Existing = null;
            if (Preset.Parts is not null)
            {
                Preset.Parts.TryGetValue(PartName, out Existing);
            }
            var NextPart = Transform(Existing ?? new UiStylePartData());
            var NextParts = Preset.Parts is null
                ? new Dictionary<string, UiStylePartData>(StringComparer.Ordinal)
                : new Dictionary<string, UiStylePartData>(Preset.Parts, StringComparer.Ordinal);
            if (IsPartDataEmpty(NextPart))
            {
                NextParts.Remove(PartName);
            }
            else
            {
                NextParts[PartName] = NextPart;
            }
            return Preset with
            {
                Parts = NextParts.Count > 0 ? NextParts : null,
            };
        });
    }

    private UiControlStyleCapability GetSelectedPresetCapability()
    {
        UiStylePresetData? Preset = null;
        if (CurrentStyle is not null && CurrentStyle.Styles.TryGetValue(SelectedPresetId, out Preset) && Preset is not null)
        {
            return UiControlStyleCapabilities.GetForKind(Preset.TargetKind);
        }
        return UiControlStyleCapabilities.GetForKind(null);
    }

    private void ClampActiveSelectionForPreset()
    {
        var Capability = GetSelectedPresetCapability();
        if (!Capability.SupportedStates.Contains(ActiveStateTab, StringComparer.Ordinal))
        {
            ActiveStateTab = "Normal";
        }
        if (Capability.Parts.Count == 0)
        {
            ActivePartName = string.Empty;
        }
        else if (string.IsNullOrEmpty(ActivePartName) ||
            !Capability.Parts.Any(Part => string.Equals(Part.Name, ActivePartName, StringComparison.Ordinal)))
        {
            ActivePartName = Capability.Parts[0].Name;
        }
    }

    private static bool IsPartDataEmpty(UiStylePartData Part)
    {
        return Part.Background is null &&
            Part.GradientEnd is null &&
            Part.BorderColor is null &&
            Part.TextColor is null &&
            Part.CornerRadius is null &&
            !Part.BorderThickness.HasValue &&
            !Part.Size.HasValue &&
            !Part.Opacity.HasValue &&
            Part.ImageAsset is null &&
            !Part.NineSliceMargins.HasValue;
    }

    private static UiStylePartData ParsePartNullableNonNegativeFloat(
        string? Text,
        UiStylePartData Part,
        Func<UiStylePartData, float?, UiStylePartData> Apply)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return Apply(Part, null);
        }
        float Parsed;
        if (float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && float.IsFinite(Parsed))
        {
            return Apply(Part, MathF.Max(0.0f, Parsed));
        }
        return Part;
    }

    private static UiStylePartData ParsePartNullableOpacity(string? Text, UiStylePartData Part)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return Part with
            {
                Opacity = null,
            };
        }
        float Parsed;
        if (float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && float.IsFinite(Parsed))
        {
            return Part with
            {
                Opacity = Math.Clamp(Parsed, 0.0f, 1.0f),
            };
        }
        return Part;
    }

    private static UiStylePartData ParsePartNineSlice(string? Raw, UiStylePartData Current)
    {
        if (string.IsNullOrWhiteSpace(Raw))
        {
            return Current with
            {
                NineSliceMargins = null,
            };
        }
        var Tokens = Raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        float Single;
        if (Tokens.Length == 1 && float.TryParse(Tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out Single))
        {
            return Current with
            {
                NineSliceMargins = UiThickness.All(MathF.Max(0.0f, Single)),
            };
        }
        float Left;
        float Top;
        float Right;
        float Bottom;
        if (Tokens.Length == 4 &&
            float.TryParse(Tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out Left) &&
            float.TryParse(Tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out Top) &&
            float.TryParse(Tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out Right) &&
            float.TryParse(Tokens[3], NumberStyles.Float, CultureInfo.InvariantCulture, out Bottom))
        {
            return Current with
            {
                NineSliceMargins = new UiThickness(
                    MathF.Max(0.0f, Left),
                    MathF.Max(0.0f, Top),
                    MathF.Max(0.0f, Right),
                    MathF.Max(0.0f, Bottom)),
            };
        }
        return Current;
    }

    private static UiStyleStateData ParseNullableOpacity(string? Text, UiStyleStateData State)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return State with
            {
                Opacity = null,
            };
        }
        float Parsed;
        if (float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed))
        {
            return State with
            {
                Opacity = Math.Clamp(Parsed, 0.0f, 1.0f),
            };
        }
        return State;
    }

    private static UiStyleStateData? ReadStateForTab(UiStylePresetData Preset, string Tab)
    {
        return Tab switch
        {
            "Normal" => Preset.Normal,
            "Hovered" => Preset.Hovered,
            "Pressed" => Preset.Pressed,
            "Disabled" => Preset.Disabled,
            "Focused" => Preset.Focused,
            "Checked" => Preset.Checked,
            "Selected" => Preset.Selected,
            _ => Preset.Normal,
        };
    }

    private void SyncFromDocument()
    {
        try
        {
            CurrentStyle = UiStyleAsset.Parse(Document.Source, Context.Path);
            if (!CurrentStyle.Styles.ContainsKey(SelectedPresetId))
            {
                SelectedPresetId = CurrentStyle.Styles.Keys.OrderBy(K => K, StringComparer.Ordinal).FirstOrDefault() ?? string.Empty;
            }
        }
        catch
        {
            CurrentStyle = null;
        }
        ClampActiveSelectionForPreset();
        RebuildPreviewTree(Force: true);
    }

    private UiThemeTokens ResolveThemeTokens()
    {
        if (CurrentStyle is null || string.IsNullOrWhiteSpace(CurrentStyle.Theme) || Context.Runtime.Assets is null)
        {
            return UiThemeTokens.DefaultDark;
        }
        var Desc = Context.Runtime.Assets.Find(CurrentStyle.Theme);
        var PathValue = Desc is null ? null : Context.Runtime.Assets.ResolvePath(Desc);
        if (PathValue is null || !File.Exists(PathValue))
        {
            return UiThemeTokens.DefaultDark;
        }
        try
        {
            return UiThemeAsset.Load(PathValue).ToThemeTokens();
        }
        catch
        {
            return UiThemeTokens.DefaultDark;
        }
    }

    private void RebuildPreviewTree(bool Force = false)
    {
        var Signature = $"{Document.Revision}|{SelectedPresetId}";
        if (!Force && string.Equals(LastPreviewSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastPreviewSignature = Signature;

        var Tokens = ResolveThemeTokens();
        CanvasHost.Theme = Tokens;

        var Scroll = new ScrollViewWidget
        {
            Id = "style-preview-scroll",
            AllowVertical = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Id = "style-preview-stack",
            Gap = 12.0f,
            Padding = UiThickness.All(20.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (CurrentStyle is not null)
        {
            foreach (var Pair in CurrentStyle.Styles.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                var Interactive = UiStyleAsset.ToInteractiveStyle(Pair.Key, Pair.Value, Tokens);
                var Sample = BuildSampleWidgetForPreset(Pair.Key, Pair.Value.TargetKind, Interactive);
                Stack.AddChild(Sample);
            }
        }

        Scroll.AddChild(Stack);
        CanvasHost.Root = Scroll;
    }

    private static UiWidget BuildSampleWidgetForPreset(string PresetId, string TargetKind, UiInteractiveStyle Style)
    {
        var Row = new HorizontalStackWidget
        {
            Id = "sample-row-" + PresetId,
            Gap = 12.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Row.AddChild(new TextWidget
        {
            Id = "sample-name-" + PresetId,
            Text = $"{PresetId} ({TargetKind})",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(180.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        });

        UiWidget Demo = TargetKind switch
        {
            "Button" => BuildButtonSample(PresetId, Style),
            "Text" => new TextWidget
            {
                Id = "sample-widget-" + PresetId,
                Text = "Sample styled typography",
                Style = Style,
            },
            "Image" => new ImageWidget
            {
                Id = "sample-widget-" + PresetId,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(80.0f),
                    Height = UiAxisSize.Fixed(48.0f),
                },
            },
            "TextInput" => new TextInputWidget
            {
                Id = "sample-widget-" + PresetId,
                Value = "Editable text",
                Placeholder = "Type here...",
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "NumberInput" => new NumberInputWidget
            {
                Id = "sample-widget-" + PresetId,
                Min = 0.0,
                Max = 100.0,
                Step = 1.0,
                NumberValue = 42.0,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "CheckBox" => BuildCheckBoxSample(PresetId, Style),
            "Select" => BuildSelectSample(PresetId, Style),
            "Slider" => new SliderWidget
            {
                Id = "sample-widget-" + PresetId,
                Min = 0.0,
                Max = 100.0,
                Step = 1.0,
                Value = 62.0,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(24.0f),
                },
            },
            "ProgressBar" => new ProgressBarWidget
            {
                Id = "sample-widget-" + PresetId,
                Min = 0.0,
                Max = 100.0,
                Value = 72.0,
                ShowPercentage = true,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(22.0f),
                },
            },
            "ColorPicker" => new ColorPickerWidget
            {
                Id = "sample-widget-" + PresetId,
                Color = new UiColor(58, 167, 143, 255),
                AllowAlpha = true,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "ScrollView" => BuildScrollViewSample(PresetId, Style),
            "ListView" => BuildListViewSample(PresetId, Style),
            "TreeView" => BuildTreeViewSample(PresetId, Style),
            "SplitPanel" => BuildSplitPanelSample(PresetId, Style),
            "WrapStack" => BuildWrapStackSample(PresetId, Style),
            "UniformGrid" => BuildUniformGridSample(PresetId, Style),
            _ => BuildPanelSample(PresetId, Style),
        };
        Row.AddChild(Demo);
        return Row;
    }

    private static UiWidget BuildButtonSample(string PresetId, UiInteractiveStyle Style)
    {
        var Group = new HorizontalStackWidget
        {
            Id = "sample-group-" + PresetId,
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
            },
        };
        Group.AddChild(new ButtonWidget
        {
            Id = "sample-widget-" + PresetId,
            Text = "Interactive Button",
            Style = Style,
        });
        Group.AddChild(new ButtonWidget
        {
            Id = "sample-widget-disabled-" + PresetId,
            Text = "Disabled",
            Enabled = false,
            Style = Style,
        });
        return Group;
    }

    private static UiWidget BuildCheckBoxSample(string PresetId, UiInteractiveStyle Style)
    {
        var Group = new HorizontalStackWidget
        {
            Id = "sample-group-" + PresetId,
            Gap = 12.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
            },
        };
        Group.AddChild(new CheckBoxWidget
        {
            Id = "sample-widget-" + PresetId,
            Label = "Unchecked",
            Checked = false,
            Style = Style,
        });
        Group.AddChild(new CheckBoxWidget
        {
            Id = "sample-widget-checked-" + PresetId,
            Label = "Checked",
            Checked = true,
            Style = Style,
        });
        return Group;
    }

    private static UiWidget BuildSelectSample(string PresetId, UiInteractiveStyle Style)
    {
        var Select = new SelectWidget
        {
            Id = "sample-widget-" + PresetId,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(32.0f),
            },
        };
        Select.SetOptions(
        [
            new UiSelectOption("low", "Low Quality"),
            new UiSelectOption("medium", "Medium Quality"),
            new UiSelectOption("high", "High Quality"),
        ]);
        Select.SelectedValue = "medium";
        return Select;
    }

    private static UiWidget BuildScrollViewSample(string PresetId, UiInteractiveStyle Style)
    {
        var Scroll = new ScrollViewWidget
        {
            Id = "sample-widget-" + PresetId,
            AllowVertical = true,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(88.0f),
            },
        };
        var Content = new VerticalStackWidget
        {
            Id = "sample-scroll-content-" + PresetId,
            Gap = 4.0f,
            Padding = UiThickness.All(6.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        for (var Index = 1; Index <= 6; Index++)
        {
            Content.AddChild(new TextWidget
            {
                Id = $"sample-scroll-item-{PresetId}-{Index}",
                Text = $"Scrollable item {Index}",
            });
        }
        Scroll.AddChild(Content);
        return Scroll;
    }

    private static UiWidget BuildListViewSample(string PresetId, UiInteractiveStyle Style)
    {
        var List = new ListViewWidget
        {
            Id = "sample-widget-" + PresetId,
            ItemHeight = 24.0f,
            Items =
            [
                "Alpha Preset Row",
                "Beta Selected Row",
                "Gamma Row",
                "Delta Row",
                "Epsilon Row",
                "Zeta Row",
            ],
            SelectedIndex = 1,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(104.0f),
            },
        };
        return List;
    }

    private static UiWidget BuildTreeViewSample(string PresetId, UiInteractiveStyle Style)
    {
        var Tree = new TreeViewWidget
        {
            Id = "sample-widget-" + PresetId,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(96.0f),
            },
        };
        Tree.SetRows(
        [
            new UiTreeRow("root", "Scene Root", string.Empty, string.Empty, 0, false, true, true, string.Empty, string.Empty, string.Empty, string.Empty),
            new UiTreeRow("camera", "Main Camera", string.Empty, string.Empty, 1, true, false, false, string.Empty, string.Empty, string.Empty, string.Empty),
            new UiTreeRow("lights", "Lighting", string.Empty, string.Empty, 1, false, true, false, string.Empty, string.Empty, string.Empty, string.Empty),
            new UiTreeRow("env", "Environment", string.Empty, string.Empty, 1, false, false, false, string.Empty, string.Empty, string.Empty, string.Empty),
        ]);
        return Tree;
    }

    private static UiWidget BuildSplitPanelSample(string PresetId, UiInteractiveStyle Style)
    {
        var Split = new SplitPanelWidget
        {
            Id = "sample-widget-" + PresetId,
            SplitRatio = 0.5f,
            MinFirstSize = 48.0f,
            MinSecondSize = 48.0f,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(64.0f),
            },
        };
        var FirstPane = new PanelWidget
        {
            Id = "sample-split-first-" + PresetId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        FirstPane.AddChild(new TextWidget
        {
            Text = "Pane A",
        });
        var SecondPane = new PanelWidget
        {
            Id = "sample-split-second-" + PresetId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        SecondPane.AddChild(new TextWidget
        {
            Text = "Pane B",
        });
        Split.AddChild(FirstPane);
        Split.AddChild(SecondPane);
        return Split;
    }

    private static UiWidget BuildWrapStackSample(string PresetId, UiInteractiveStyle Style)
    {
        var Wrap = new WrapStackWidget
        {
            Id = "sample-widget-" + PresetId,
            Gap = 6.0f,
            RowGap = 6.0f,
            Padding = UiThickness.All(6.0f),
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Auto,
            },
        };
        string[] Tags =
        [
            "Tag A",
            "Tag B",
            "Tag C",
            "Tag D",
        ];
        foreach (var Tag in Tags)
        {
            Wrap.AddChild(new TextWidget
            {
                Text = Tag,
            });
        }
        return Wrap;
    }

    private static UiWidget BuildUniformGridSample(string PresetId, UiInteractiveStyle Style)
    {
        var Grid = new UniformGridWidget
        {
            Id = "sample-widget-" + PresetId,
            Columns = 2,
            Gap = 6.0f,
            Padding = UiThickness.All(6.0f),
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Auto,
            },
        };
        for (var Index = 1; Index <= 4; Index++)
        {
            Grid.AddChild(new TextWidget
            {
                Text = $"Cell {Index}",
            });
        }
        return Grid;
    }

    private static UiWidget BuildPanelSample(string PresetId, UiInteractiveStyle Style)
    {
        var Panel = new PanelWidget
        {
            Id = "sample-widget-" + PresetId,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(48.0f),
            },
        };
        Panel.AddChild(new TextWidget
        {
            Text = "Panel Surface",
        });
        return Panel;
    }

    private static UiStyleStateData ParseStateNineSlice(string? Raw, UiStyleStateData Current)
    {
        if (string.IsNullOrWhiteSpace(Raw))
        {
            return Current with
            {
                NineSliceMargins = null,
            };
        }
        var Parts = Raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        float Single;
        if (Parts.Length == 1 && float.TryParse(Parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out Single))
        {
            return Current with
            {
                NineSliceMargins = UiThickness.All(MathF.Max(0.0f, Single)),
            };
        }
        float L;
        float T;
        float R;
        float B;
        if (Parts.Length == 4 &&
            float.TryParse(Parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out L) &&
            float.TryParse(Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out T) &&
            float.TryParse(Parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out R) &&
            float.TryParse(Parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out B))
        {
            return Current with
            {
                NineSliceMargins = new UiThickness(MathF.Max(0.0f, L), MathF.Max(0.0f, T), MathF.Max(0.0f, R), MathF.Max(0.0f, B)),
            };
        }
        return Current;
    }

    private static string NextPresetId(IEnumerable<string> Existing, string BaseName)
    {
        var Set = Existing.ToHashSet(StringComparer.Ordinal);
        if (!Set.Contains(BaseName))
        {
            return BaseName;
        }
        var Index = 2;
        while (Set.Contains(BaseName + "-" + Index))
        {
            Index++;
        }
        return BaseName + "-" + Index;
    }

    private IReadOnlyList<AssetDocumentDiagnostic> ValidateStyleSource(string Source)
    {
        var Result = new List<AssetDocumentDiagnostic>();
        try
        {
            var Style = UiStyleAsset.Parse(Source, Context.Path);
            if (!string.IsNullOrWhiteSpace(Style.Theme) && Context.Runtime.Assets is not null)
            {
                var ThemeDesc = Context.Runtime.Assets.Find(Style.Theme);
                if (ThemeDesc is null || !ThemeDesc.Exists ||
                    !string.Equals(ThemeDesc.Type, "UiTheme", StringComparison.OrdinalIgnoreCase))
                {
                    Result.Add(new AssetDocumentDiagnostic(
                        "warning",
                        "SEUISTYLE_THEME_MISSING",
                        $"Referenced theme '{Style.Theme}' was not found"));
                }
            }
        }
        catch (Exception Error)
        {
            Result.Add(new AssetDocumentDiagnostic("error", "SEUISTYLE_INVALID", Error.Message));
        }
        return Result;
    }
}
