using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class UiStyleAssetEditorInstance : IAssetEditorInstance
{
    private static readonly UiColor ChromeSurface = AssetEditorRetainedUi.SurfaceColor;
    private static readonly UiColor ChromeWell = AssetEditorRetainedUi.RecessedWellColor;
    private static readonly UiColor ChromeBorder = AssetEditorRetainedUi.BorderColor;
    private static readonly UiColor ChromePrimaryText = AssetEditorRetainedUi.TextPrimaryColor;
    private static readonly UiColor ChromeMutedText = AssetEditorRetainedUi.TextMutedColor;
    private static readonly UiColor ChromeAccent = AssetEditorRetainedUi.AccentColor;
    private static readonly UiColor ChromeSelectedBg = AssetEditorRetainedUi.AccentMutedColor;

    private static readonly (string Id, string Label)[] FontRoleOptions =
    [
        (string.Empty, "(Default)"),
        ("Regular", "Regular"),
        ("Bold", "Bold"),
        ("Mono", "Mono"),
    ];

    private static readonly UiInteractiveStyle FilterInputStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = ChromePrimaryText,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = ChromePrimaryText,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = ChromeAccent,
            TextColor = ChromePrimaryText,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = new UiThickness(6.0f, 3.0f, 6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle GroupRowButtonStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(37, 42, 52, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = ChromePrimaryText,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(47, 54, 68, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = ChromePrimaryText,
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(40, 48, 60, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = ChromePrimaryText,
        },
        BorderThickness = 0.0f,
        CornerRadius = 4.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = new UiThickness(8.0f, 3.0f, 8.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle PresetRowButtonStyle = CreatePresetRowStyle(20.0f);
    private static readonly UiInteractiveStyle FlatPresetRowButtonStyle = CreatePresetRowStyle(10.0f);

    private readonly EditorAssetOpenContext Context;
    private readonly TextAssetAuthoringDocument Document;
    private readonly AssetEditorRetainedPaneSet PaneSet;
    private UiStyleAsset? CurrentStyle;
    private string SelectedPresetId = string.Empty;
    private string ActiveStateTab = "Normal";
    private string ActivePartName = string.Empty;
    private string ActiveKindFilter = "All";
    private string PresetSearch = string.Empty;
    private string PreviewMode = "Selected";
    private string PreviewBackdrop = "Theme";
    private readonly HashSet<string> CollapsedPresetGroups = new(StringComparer.Ordinal);

    public UiStyleAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new TextAssetAuthoringDocument(Context.Asset, Context.Path, ValidateStyleSource);
        PaneSet = new AssetEditorRetainedPaneSet(Context, "ui-style", HandleAfterRetainedInput);
        PaneSet.RegisterPane("preview", GetPreviewSignature, RebuildPreviewPane, 960.0f, 640.0f);
        PaneSet.RegisterPane("presets", GetPresetsSignature, RebuildPresetsPane, 300.0f, 640.0f);
        PaneSet.RegisterPane("inspector", GetInspectorSignature, RebuildInspectorPane, 340.0f, 640.0f);
        PaneSet.RegisterPane("diagnostics", GetDiagnosticsSignature, RebuildDiagnosticsPane, 600.0f, 220.0f);
        PaneSet.RegisterPane("source", GetSourceSignature, RebuildSourcePane, 600.0f, 220.0f);
        SyncFromDocument();
    }

    internal UiHost? GetPaneUiHost(string PaneId) { return PaneSet.GetHost(PaneId); }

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
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "uistyle.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.24f,
                    First = AssetEditorInstanceUtilities.Tabs("uistyle.presets", "uistyle.presets.tabs", "presets"),
                    Second = new DockNodeState
                    {
                        NodeId = "uistyle.right",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Horizontal,
                        Ratio = 0.65f,
                        First = new DockNodeState
                        {
                            NodeId = "uistyle.center",
                            Kind = DockNodeKind.Split,
                            Orientation = DockSplitOrientation.Vertical,
                            Ratio = 0.68f,
                            First = AssetEditorInstanceUtilities.Tabs("uistyle.preview", "uistyle.preview.tabs", "preview"),
                            Second = AssetEditorInstanceUtilities.Tabs("asset.bottom", "asset.bottom.tabs", "diagnostics", "source"),
                        },
                        Second = AssetEditorInstanceUtilities.Tabs("uistyle.inspector", "uistyle.inspector.tabs", "inspector"),
                    },
                },
            },
            HiddenPaneIds = [],
            ActiveContentManagerId = string.Empty,
            ContentManagers = [],
        };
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
                var NewTargetKind = !string.Equals(ActiveKindFilter, "All", StringComparison.Ordinal)
                    ? ActiveKindFilter
                    : "Panel";
                Map[NewId] = new UiStylePresetData
                {
                    TargetKind = NewTargetKind,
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
        if (Action.StartsWith("editor.uistyle-search-presets:", StringComparison.Ordinal))
        {
            PresetSearch = Action["editor.uistyle-search-presets:".Length..].Trim();
            PaneSet.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.uistyle-filter-kind:", StringComparison.Ordinal))
        {
            var NextFilter = Uri.UnescapeDataString(Action["editor.uistyle-filter-kind:".Length..]).Trim();
            if (string.IsNullOrEmpty(NextFilter))
            {
                NextFilter = "All";
            }
            ActiveKindFilter = NextFilter;
            if (!string.Equals(ActiveKindFilter, "All", StringComparison.Ordinal) && CurrentStyle is not null)
            {
                UiStylePresetData? CurrentSelected = null;
                var MatchesSelected = CurrentStyle.Styles.TryGetValue(SelectedPresetId, out CurrentSelected) &&
                    CurrentSelected is not null &&
                    string.Equals(CurrentSelected.TargetKind, ActiveKindFilter, StringComparison.Ordinal);
                if (!MatchesSelected)
                {
                    var FirstMatch = CurrentStyle.Styles
                        .Where(Pair => string.Equals(Pair.Value.TargetKind, ActiveKindFilter, StringComparison.Ordinal))
                        .OrderBy(Pair => Pair.Key, StringComparer.Ordinal)
                        .Select(Pair => Pair.Key)
                        .FirstOrDefault();
                    if (!string.IsNullOrEmpty(FirstMatch))
                    {
                        SelectedPresetId = FirstMatch;
                        ClampActiveSelectionForPreset();
                    }
                }
            }
            PaneSet.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.uistyle-toggle-group:", StringComparison.Ordinal))
        {
            var GroupKind = Uri.UnescapeDataString(Action["editor.uistyle-toggle-group:".Length..]).Trim();
            if (!string.IsNullOrEmpty(GroupKind))
            {
                if (!CollapsedPresetGroups.Remove(GroupKind))
                {
                    CollapsedPresetGroups.Add(GroupKind);
                }
            }
            PaneSet.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.uistyle-select-preset:", StringComparison.Ordinal))
        {
            var Id = Uri.UnescapeDataString(Action["editor.uistyle-select-preset:".Length..]);
            if (CurrentStyle is not null && CurrentStyle.Styles.ContainsKey(Id))
            {
                SelectedPresetId = Id;
                ClampActiveSelectionForPreset();
                PaneSet.SyncAll();
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-preview-mode:", StringComparison.Ordinal))
        {
            var NextMode = Action["editor.uistyle-preview-mode:".Length..].Trim();
            if (string.Equals(NextMode, "Selected", StringComparison.Ordinal) ||
                string.Equals(NextMode, "All", StringComparison.Ordinal))
            {
                PreviewMode = NextMode;
                PaneSet.SyncAll();
            }
            return true;
        }
        if (Action.StartsWith("editor.uistyle-preview-backdrop:", StringComparison.Ordinal))
        {
            var NextBackdrop = Action["editor.uistyle-preview-backdrop:".Length..].Trim();
            if (string.Equals(NextBackdrop, "Theme", StringComparison.Ordinal) ||
                string.Equals(NextBackdrop, "Dark", StringComparison.Ordinal) ||
                string.Equals(NextBackdrop, "Light", StringComparison.Ordinal))
            {
                PreviewBackdrop = NextBackdrop;
                PaneSet.SyncAll();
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
                PaneSet.SyncAll();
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
                PaneSet.SyncAll();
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
        if (PaneId is not ("preview" or "presets" or "inspector" or "diagnostics" or "source"))
        {
            return string.Empty;
        }
        PaneSet.SyncPane(PaneId);
        return PaneSet.BuildViewportMarkup(PaneId);
    }

    public void Save()
    {
        Document.Save();
        SyncFromDocument();
    }

    public void Update(float DeltaSeconds)
    {
        PaneSet.SyncAll();
        PaneSet.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        var PreviewSlotId = PaneSet.GetHost("preview")?.SlotId ?? ("ui-style:" + Context.EditorRootId + ":preview");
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
            ["activeKindFilter"] = ActiveKindFilter,
            ["previewMode"] = PreviewMode,
            ["previewBackdrop"] = PreviewBackdrop,
            ["diagnosticCount"] = Document.Diagnostics.Count,
            ["canvasSlotId"] = PreviewSlotId,
        };
    }

    public void Dispose()
    {
        PaneSet.Dispose();
    }

    private void HandleAfterRetainedInput()
    {
        ClampActiveSelectionForPreset();
        PaneSet.SyncAll();
    }

    private string GetPreviewSignature()
    {
        return $"{Document.Revision}|{SelectedPresetId}|{ActiveKindFilter}|{ActiveStateTab}|{ActivePartName}|{PreviewMode}|{PreviewBackdrop}";
    }

    private string GetPresetsSignature()
    {
        var CollapsedSig = CollapsedPresetGroups.Count == 0
            ? string.Empty
            : string.Join(",", CollapsedPresetGroups.OrderBy(K => K, StringComparer.Ordinal));
        return $"{Document.Revision}|{SelectedPresetId}|{ActiveKindFilter}|{PresetSearch}|{CollapsedSig}|{IsReadOnly}|{Asset.Id}|{Context.Runtime.Assets?.Assets.Count ?? 0}";
    }

    private string GetInspectorSignature()
    {
        return $"{Document.Revision}|{SelectedPresetId}|{ActiveStateTab}|{ActivePartName}|{IsReadOnly}";
    }

    private string GetDiagnosticsSignature()
    {
        return $"{Document.Revision}|{Document.Diagnostics.Count}";
    }

    private string GetSourceSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture);
    }

    private void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Document.Diagnostics);
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    private void RebuildPresetsPane(UiHost Host)
    {
        var ScrollPair = AssetEditorRetainedUi.CreateScrollRoot("uiStylePresetsScroll");
        var Scroll = ScrollPair.Scroll;
        var Content = ScrollPair.Content;

        if (CurrentStyle is null)
        {
            Content.AddChild(new TextWidget
            {
                Id = "uiStylePresetsEmpty",
                Text = "Style JSON has errors. See Diagnostics.",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = ChromeMutedText,
                    FontSize = 12.0f,
                },
            });
            Host.Root = Scroll;
            return;
        }

        var SheetCard = AssetEditorRetainedUi.CreateSectionCard("Style Sheet");
        SheetCard.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Asset ID", Asset.Id));
        SheetCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Style Sheet Name",
            CurrentStyle.Name,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-name:" + Value),
            "uiStyleNameInput",
            null,
            "editor.uistyle-name:"));
        SheetCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Theme",
            "uiStyleThemeSelect",
            CurrentStyle.Theme ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiTheme", "Default Dark"),
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-theme:" + Value),
            "editor.uistyle-theme:"));
        Content.AddChild(SheetCard.Card);

        UiWidget? HeaderActions = null;
        if (!IsReadOnly)
        {
            var ActionsRow = new HorizontalStackWidget
            {
                Id = "uiStylePresetHeaderActions",
                Gap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            ActionsRow.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
                "uiStyleAddPreset",
                "+ Add",
                () => ExecuteCommand("add-preset"),
                true,
                false,
                false,
                false,
                "editor.asset-command:add-preset",
                22.0f), 22.0f));
            ActionsRow.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
                "uiStyleDupPreset",
                "Dup",
                () => ExecuteCommand("duplicate-preset"),
                CanExecuteCommand("duplicate-preset"),
                false,
                false,
                false,
                "editor.asset-command:duplicate-preset",
                22.0f), 22.0f));
            ActionsRow.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
                "uiStyleDelPreset",
                "Del",
                () => ExecuteCommand("delete-preset"),
                CanExecuteCommand("delete-preset"),
                false,
                true,
                false,
                "editor.asset-command:delete-preset",
                22.0f), 22.0f));
            HeaderActions = ActionsRow;
        }

        var PresetsCard = AssetEditorRetainedUi.CreateSectionCard(
            "Style Presets",
            CurrentStyle.Styles.Count.ToString(CultureInfo.InvariantCulture),
            HeaderActions);

        var KindGroups = CurrentStyle.Styles
            .GroupBy(Pair => string.IsNullOrWhiteSpace(Pair.Value.TargetKind) ? "Panel" : Pair.Value.TargetKind, StringComparer.Ordinal)
            .OrderBy(Group => Group.Key, StringComparer.Ordinal)
            .ToArray();

        if (!string.Equals(ActiveKindFilter, "All", StringComparison.Ordinal) &&
            !KindGroups.Any(Group => string.Equals(Group.Key, ActiveKindFilter, StringComparison.Ordinal)))
        {
            ActiveKindFilter = "All";
        }

        if (KindGroups.Length > 0)
        {
            var FilterOptions = new List<UiSelectOption>
            {
                new("All", $"All ({CurrentStyle.Styles.Count})"),
            };
            foreach (var Group in KindGroups)
            {
                FilterOptions.Add(new UiSelectOption(Group.Key, $"{Group.Key} ({Group.Count()})"));
            }
            var FilterBar = new HorizontalStackWidget
            {
                Id = "uiStyleFilterBar",
                Gap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            var SearchInput = new TextInputWidget
            {
                Id = "uiStylePresetSearch",
                Value = PresetSearch,
                Placeholder = "Search...",
                ActionName = "editor.uistyle-search-presets:",
                Enabled = true,
                Focusable = true,
                KeepFocusOnSubmit = false,
                Style = FilterInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            SearchInput.TextCommitted += Value => TryHandleAction("editor.uistyle-search-presets:" + Value);
            FilterBar.AddChild(SearchInput);

            var KindSelect = new SelectWidget
            {
                Id = "uiStyleFilterKindSelect",
                ActionName = "editor.uistyle-filter-kind:",
                Enabled = true,
                Focusable = true,
                Style = FilterInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(116.0f),
                    Height = UiAxisSize.Fixed(24.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            KindSelect.SetOptions(FilterOptions);
            KindSelect.SelectedValue = ActiveKindFilter;
            KindSelect.SelectionChanged += Value => TryHandleAction("editor.uistyle-filter-kind:" + Uri.EscapeDataString(Value));
            FilterBar.AddChild(KindSelect);

            PresetsCard.Body.AddChild(FilterBar);
        }

        var PresetsList = new VerticalStackWidget
        {
            Id = "uiStylePresetsList",
            Gap = 2.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var HasSearch = !string.IsNullOrWhiteSpace(PresetSearch);
        var AddedRowCount = 0;

        if (string.Equals(ActiveKindFilter, "All", StringComparison.Ordinal))
        {
            foreach (var Group in KindGroups)
            {
                var MatchingEntries = Group
                    .Where(Entry => !HasSearch ||
                        Entry.Key.Contains(PresetSearch, StringComparison.OrdinalIgnoreCase) ||
                        Entry.Value.TargetKind.Contains(PresetSearch, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(Entry => Entry.Key, StringComparer.Ordinal)
                    .ToArray();
                if (MatchingEntries.Length == 0)
                {
                    continue;
                }
                var EncKind = Uri.EscapeDataString(Group.Key);
                var GroupCount = MatchingEntries.Length;
                var Expanded = HasSearch || !CollapsedPresetGroups.Contains(Group.Key);
                var GroupAction = "editor.uistyle-toggle-group:" + EncKind;
                var GroupButton = new ButtonWidget
                {
                    Id = "uiStyleGroup-" + EncKind,
                    Text = $"{Group.Key} ({GroupCount})",
                    ImageAsset = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
                    IsExpanded = Expanded,
                    ActionName = GroupAction,
                    Style = GroupRowButtonStyle,
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        TextAlignment = UiTextAlignment.Left,
                    },
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(24.0f),
                    },
                };
                GroupButton.Clicked += () => TryHandleAction(GroupAction);
                PresetsList.AddChild(GroupButton);
                AddedRowCount++;

                if (!Expanded)
                {
                    continue;
                }
                foreach (var Pair in MatchingEntries)
                {
                    PresetsList.AddChild(CreatePresetRowButton(Pair.Key, true));
                    AddedRowCount++;
                }
            }
        }
        else
        {
            foreach (var Pair in CurrentStyle.Styles
                .Where(Entry => string.Equals(Entry.Value.TargetKind, ActiveKindFilter, StringComparison.Ordinal) &&
                    (!HasSearch || Entry.Key.Contains(PresetSearch, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
            {
                PresetsList.AddChild(CreatePresetRowButton(Pair.Key, false));
                AddedRowCount++;
            }
        }

        if (AddedRowCount == 0)
        {
            PresetsList.AddChild(new TextWidget
            {
                Id = "uiStyleNoPresetsText",
                Text = "No presets defined.",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = ChromeMutedText,
                    FontSize = 12.0f,
                },
            });
        }

        PresetsCard.Body.AddChild(PresetsList);
        Content.AddChild(PresetsCard.Card);
        Host.Root = Scroll;
    }

    private ButtonWidget CreatePresetRowButton(string PresetKey, bool Indented)
    {
        var Enc = Uri.EscapeDataString(PresetKey);
        var SelectAction = "editor.uistyle-select-preset:" + Enc;
        var IsSelected = string.Equals(PresetKey, SelectedPresetId, StringComparison.Ordinal);
        var Button = new ButtonWidget
        {
            Id = "uiStylePreset-" + Enc,
            Text = PresetKey,
            ImageAsset = EditorResourceUris.IconSource("style"),
            IsSelected = IsSelected,
            ActionName = SelectAction,
            Style = Indented ? PresetRowButtonStyle : FlatPresetRowButtonStyle,
            LocalStyle = new UiLocalStyleOverrides
            {
                TextAlignment = UiTextAlignment.Left,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        Button.Clicked += () => TryHandleAction(SelectAction);
        return Button;
    }

    private void RebuildInspectorPane(UiHost Host)
    {
        var ScrollPair = AssetEditorRetainedUi.CreateScrollRoot("uiStyleInspectorScroll");
        var Scroll = ScrollPair.Scroll;
        var Content = ScrollPair.Content;

        if (CurrentStyle is null || !CurrentStyle.Styles.ContainsKey(SelectedPresetId))
        {
            Content.AddChild(new TextWidget
            {
                Id = "uiStyleInspectorEmpty",
                Text = "Select a style preset to edit its states and tokens.",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = ChromeMutedText,
                    FontSize = 12.0f,
                },
            });
            Host.Root = Scroll;
            return;
        }

        var Preset = CurrentStyle.Styles[SelectedPresetId];
        var Capability = UiControlStyleCapabilities.GetForKind(Preset.TargetKind);
        var Tokens = ResolveThemeTokens();

        var PresetCard = AssetEditorRetainedUi.CreateSectionCard("Preset Properties", Preset.TargetKind);
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Preset Id", SelectedPresetId));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Target Kind",
            "uiStyleTargetKind",
            Preset.TargetKind,
            UiControlStyleCapabilities.AllTargetKinds.Select(K => (K, K)).ToArray(),
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-target:" + Value),
            "editor.uistyle-target:"));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Corner Radius",
            Preset.CornerRadius ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-preset-str:cornerRadius:" + Value),
            "uiStyleCornerRadius",
            "Token or px",
            "editor.uistyle-preset-str:cornerRadius:"));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Border Thickness",
            Preset.BorderThickness.HasValue ? Preset.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-preset-num:borderThickness:" + Value),
            "uiStyleBorderThickness",
            "px",
            "editor.uistyle-preset-num:borderThickness:"));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Font Role",
            "uiStyleFontRole",
            Preset.FontRole?.ToString() ?? string.Empty,
            FontRoleOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-preset-str:fontRole:" + Value),
            "editor.uistyle-preset-str:fontRole:"));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Font Size",
            Preset.FontSize ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-preset-str:fontSize:" + Value),
            "uiStyleFontSize",
            "Token or px",
            "editor.uistyle-preset-str:fontSize:"));
        PresetCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Transition (s)",
            Preset.TransitionSeconds.HasValue ? Preset.TransitionSeconds.Value.ToString("0.###", CultureInfo.InvariantCulture) : "0.08",
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-preset-num:transitionSeconds:" + Value),
            "uiStyleTransition",
            "seconds",
            "editor.uistyle-preset-num:transitionSeconds:"));
        Content.AddChild(PresetCard.Card);

        var StateCard = AssetEditorRetainedUi.CreateSectionCard("State Overrides", ActiveStateTab);
        StateCard.Body.AddChild(BuildStateTabsStrip(Capability.SupportedStates));

        var StateData = ReadStateForTab(Preset, ActiveStateTab) ?? new UiStyleStateData();
        var ColorTokenNames = string.Join(", ", Tokens.Colors.Keys.OrderBy(K => K, StringComparer.Ordinal).Take(4));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Background",
            StateData.Background ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:background:" + Value),
            "uiStyleStateBg",
            ColorTokenNames,
            "editor.uistyle-state-prop:background:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Gradient End",
            StateData.GradientEnd ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:gradientEnd:" + Value),
            "uiStyleStateGrad",
            null,
            "editor.uistyle-state-prop:gradientEnd:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Border Color",
            StateData.BorderColor ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:borderColor:" + Value),
            "uiStyleStateBorder",
            null,
            "editor.uistyle-state-prop:borderColor:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Text Color",
            StateData.TextColor ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:textColor:" + Value),
            "uiStyleStateText",
            null,
            "editor.uistyle-state-prop:textColor:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Image Asset",
            "uiStyleStateImage",
            StateData.ImageAsset ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)"),
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:imageAsset:" + Value),
            "editor.uistyle-state-prop:imageAsset:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "9-Slice Margins",
            StateData.NineSliceMargins.HasValue
                ? $"{StateData.NineSliceMargins.Value.Left:0.##}, {StateData.NineSliceMargins.Value.Top:0.##}, {StateData.NineSliceMargins.Value.Right:0.##}, {StateData.NineSliceMargins.Value.Bottom:0.##}"
                : string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:nineSliceMargins:" + Value),
            "uiStyleStateNineSlice",
            "L, T, R, B",
            "editor.uistyle-state-prop:nineSliceMargins:"));
        StateCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Opacity",
            StateData.Opacity.HasValue ? StateData.Opacity.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.uistyle-state-prop:opacity:" + Value),
            "uiStyleStateOpacity",
            "0..1",
            "editor.uistyle-state-prop:opacity:"));
        Content.AddChild(StateCard.Card);

        if (Capability.Parts.Count > 0)
        {
            var ActiveCap = Capability.Parts.FirstOrDefault(
                Part => string.Equals(Part.Name, ActivePartName, StringComparison.Ordinal)) ?? Capability.Parts[0];
            UiStylePartData? ExistingPart = null;
            var HasPartOverride = Preset.Parts is not null &&
                Preset.Parts.TryGetValue(ActiveCap.Name, out ExistingPart) &&
                ExistingPart is not null;
            var PartData = ExistingPart ?? new UiStylePartData();

            UiWidget? ClearPartButton = null;
            if (!IsReadOnly)
            {
                var ClearAction = "editor.uistyle-part-clear:" + ActiveCap.Name;
                ClearPartButton = ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
                    "uiStylePartClear-" + ActiveCap.Name,
                    "Clear",
                    () => TryHandleAction(ClearAction),
                    HasPartOverride,
                    false,
                    true,
                    false,
                    ClearAction,
                    22.0f), 22.0f);
            }

            var PartsCard = AssetEditorRetainedUi.CreateSectionCard("Sub-Parts", null, ClearPartButton);
            var PartsBar = new HorizontalStackWidget
            {
                Id = "uiStylePartsBar",
                Gap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            foreach (var PartCap in Capability.Parts)
            {
                var PartAction = "editor.uistyle-part-select:" + PartCap.Name;
                var IsSelected = string.Equals(PartCap.Name, ActivePartName, StringComparison.Ordinal);
                PartsBar.AddChild(ConfigureSegmentedButton(AssetEditorRetainedUi.CreateButton(
                    "uiStylePart-" + PartCap.Name,
                    PartCap.DisplayName,
                    () => TryHandleAction(PartAction),
                    true,
                    false,
                    false,
                    IsSelected,
                    PartAction,
                    24.0f)));
            }
            PartsCard.Body.AddChild(PartsBar);

            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Background",
                PartData.Background ?? string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:background:" + Value),
                "uiStylePartBg",
                ColorTokenNames,
                "editor.uistyle-part-prop:background:"));
            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Gradient End",
                PartData.GradientEnd ?? string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:gradientEnd:" + Value),
                "uiStylePartGrad",
                null,
                "editor.uistyle-part-prop:gradientEnd:"));
            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Border Color",
                PartData.BorderColor ?? string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:borderColor:" + Value),
                "uiStylePartBorder",
                null,
                "editor.uistyle-part-prop:borderColor:"));
            if (ActiveCap.SupportsTextColor)
            {
                PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Text Color",
                    PartData.TextColor ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.uistyle-part-prop:textColor:" + Value),
                    "uiStylePartText",
                    null,
                    "editor.uistyle-part-prop:textColor:"));
            }
            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Corner Radius",
                PartData.CornerRadius ?? string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:cornerRadius:" + Value),
                "uiStylePartCornerRadius",
                "Token or px",
                "editor.uistyle-part-prop:cornerRadius:"));
            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Border Thickness",
                PartData.BorderThickness.HasValue ? PartData.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:borderThickness:" + Value),
                "uiStylePartBorderThickness",
                "px",
                "editor.uistyle-part-prop:borderThickness:"));
            if (ActiveCap.SupportsSize)
            {
                PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Size / Thickness",
                    PartData.Size.HasValue ? PartData.Size.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.uistyle-part-prop:size:" + Value),
                    "uiStylePartSize",
                    "px",
                    "editor.uistyle-part-prop:size:"));
            }
            PartsCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Opacity",
                PartData.Opacity.HasValue ? PartData.Opacity.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty,
                IsReadOnly,
                Value => TryHandleAction("editor.uistyle-part-prop:opacity:" + Value),
                "uiStylePartOpacity",
                "0..1",
                "editor.uistyle-part-prop:opacity:"));
            Content.AddChild(PartsCard.Card);
        }

        Host.Root = Scroll;
    }

    private UiWidget BuildStateTabsStrip(IReadOnlyList<string> SupportedStates)
    {
        if (SupportedStates.Count <= 5)
        {
            var Row = new HorizontalStackWidget
            {
                Id = "uiStyleStateTabsBar",
                Gap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            foreach (var Tab in SupportedStates)
            {
                Row.AddChild(CreateStateTabButton(Tab));
            }
            return Row;
        }

        var Half = (SupportedStates.Count + 1) / 2;
        var Grid = new VerticalStackWidget
        {
            Id = "uiStyleStateTabsGrid",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var FirstRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        for (var Index = 0; Index < Half; Index++)
        {
            FirstRow.AddChild(CreateStateTabButton(SupportedStates[Index]));
        }
        var SecondRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        for (var Index = Half; Index < SupportedStates.Count; Index++)
        {
            SecondRow.AddChild(CreateStateTabButton(SupportedStates[Index]));
        }
        Grid.AddChild(FirstRow);
        Grid.AddChild(SecondRow);
        return Grid;
    }

    private ButtonWidget CreateStateTabButton(string Tab)
    {
        var Action = "editor.uistyle-state-tab:" + Tab;
        var IsSelected = string.Equals(Tab, ActiveStateTab, StringComparison.Ordinal);
        return ConfigureSegmentedButton(AssetEditorRetainedUi.CreateButton(
            "uiStyleTab-" + Tab,
            Tab,
            () => TryHandleAction(Action),
            true,
            false,
            false,
            IsSelected,
            Action,
            24.0f));
    }

    private static ButtonWidget ConfigureAutoButton(ButtonWidget Button, float Height)
    {
        Button.Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Auto,
            Height = UiAxisSize.Fixed(Height),
            VerticalAlignment = UiAlignment.Center,
        };
        return Button;
    }

    private static ButtonWidget ConfigureSegmentedButton(ButtonWidget Button)
    {
        Button.Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fixed(24.0f),
        };
        return Button;
    }

    private static UiInteractiveStyle CreatePresetRowStyle(float LeftPadding)
    {
        return new UiInteractiveStyle
        {
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(UiColor.Transparent),
                BorderColor = UiColor.Transparent,
                TextColor = ChromePrimaryText,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(42, 51, 66, 255)),
                BorderColor = UiColor.Transparent,
                TextColor = ChromePrimaryText,
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(35, 48, 68, 255)),
                BorderColor = UiColor.Transparent,
                TextColor = ChromePrimaryText,
            },
            Selected = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(ChromeSelectedBg),
                BorderColor = ChromeAccent,
                TextColor = ChromePrimaryText,
            },
            BorderThickness = 1.0f,
            CornerRadius = 4.0f,
            FontSize = 12.0f,
            Padding = new UiThickness(LeftPadding, 3.0f, 8.0f, 3.0f),
            TransitionSeconds = 0.05f,
        };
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
        PaneSet.SyncAll(true);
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

    private void RebuildPreviewPane(UiHost Host)
    {
        var Tokens = ResolveThemeTokens();
        Host.Theme = Tokens;

        var CanvasBg = ResolvePreviewBackdropColor(Tokens);
        var SurfaceBg = ResolvePreviewCardColor(Tokens);
        var MutedText = ResolvePreviewMutedTextColor(Tokens);
        var PrimaryText = ResolvePreviewPrimaryTextColor(Tokens);
        var SubtleBorder = ResolvePreviewBorderColor(Tokens);
        var AccentColor = Tokens.ResolveColor("accent.primary", new UiColor(58, 167, 255, 255));

        var Root = new VerticalStackWidget
        {
            Id = "uiStylePreviewRoot",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var Toolbar = new PanelWidget
        {
            Id = "uiStylePreviewToolbar",
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ChromeSurface,
                BorderColor = ChromeBorder,
                BorderThickness = 1.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Symmetric(10.0f, 5.0f),
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(36.0f),
            },
        };
        var ToolbarRow = new HorizontalStackWidget
        {
            Id = "uiStylePreviewToolbarRow",
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var ModeGroup = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        };
        ModeGroup.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
            "uiStylePreviewModeSelected",
            "Selected",
            () => TryHandleAction("editor.uistyle-preview-mode:Selected"),
            true,
            false,
            false,
            string.Equals(PreviewMode, "Selected", StringComparison.Ordinal),
            "editor.uistyle-preview-mode:Selected",
            24.0f), 24.0f));
        ModeGroup.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
            "uiStylePreviewModeAll",
            "All Presets",
            () => TryHandleAction("editor.uistyle-preview-mode:All"),
            true,
            false,
            false,
            string.Equals(PreviewMode, "All", StringComparison.Ordinal),
            "editor.uistyle-preview-mode:All",
            24.0f), 24.0f));
        ToolbarRow.AddChild(ModeGroup);

        ToolbarRow.AddChild(new PanelWidget
        {
            Id = "uiStylePreviewToolbarDivider",
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ChromeBorder,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(1.0f),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        });

        var BackdropGroup = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        };
        BackdropGroup.AddChild(new TextWidget
        {
            Id = "uiStyleBackdropLabel",
            Text = "Backdrop",
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = ChromeMutedText,
                FontSize = 11.5f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        });
        BackdropGroup.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
            "uiStyleBackdropTheme",
            "Theme",
            () => TryHandleAction("editor.uistyle-preview-backdrop:Theme"),
            true,
            false,
            false,
            string.Equals(PreviewBackdrop, "Theme", StringComparison.Ordinal),
            "editor.uistyle-preview-backdrop:Theme",
            24.0f), 24.0f));
        BackdropGroup.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
            "uiStyleBackdropDark",
            "Dark",
            () => TryHandleAction("editor.uistyle-preview-backdrop:Dark"),
            true,
            false,
            false,
            string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal),
            "editor.uistyle-preview-backdrop:Dark",
            24.0f), 24.0f));
        BackdropGroup.AddChild(ConfigureAutoButton(AssetEditorRetainedUi.CreateButton(
            "uiStyleBackdropLight",
            "Light",
            () => TryHandleAction("editor.uistyle-preview-backdrop:Light"),
            true,
            false,
            false,
            string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal),
            "editor.uistyle-preview-backdrop:Light",
            24.0f), 24.0f));
        ToolbarRow.AddChild(BackdropGroup);
        Toolbar.AddChild(ToolbarRow);
        Root.AddChild(Toolbar);

        var OuterBackdrop = new PanelWidget
        {
            Id = "uiStylePreviewCanvas",
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = CanvasBg,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };

        var Scroll = new ScrollViewWidget
        {
            Id = "style-preview-scroll",
            AllowVertical = true,
            WheelStep = 40.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        var Stack = new VerticalStackWidget
        {
            Id = "style-preview-stack",
            Gap = 16.0f,
            Padding = UiThickness.All(20.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (CurrentStyle is null || CurrentStyle.Styles.Count == 0)
        {
            Stack.AddChild(new TextWidget
            {
                Id = "style-preview-empty",
                Text = "No style presets defined. Click Add Preset to create one.",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = MutedText,
                    FontSize = 14.0f,
                },
            });
        }
        else if (string.Equals(PreviewMode, "All", StringComparison.Ordinal))
        {
            BuildAllPresetsPreview(Stack, Tokens, SurfaceBg, SubtleBorder, AccentColor, PrimaryText, MutedText);
        }
        else
        {
            UiStylePresetData? SelectedPreset = null;
            if (!CurrentStyle.Styles.TryGetValue(SelectedPresetId, out SelectedPreset) || SelectedPreset is null)
            {
                var First = CurrentStyle.Styles.OrderBy(P => P.Key, StringComparer.Ordinal).First();
                SelectedPresetId = First.Key;
                SelectedPreset = First.Value;
            }
            BuildSelectedPresetPreview(
                Stack,
                SelectedPresetId,
                SelectedPreset,
                Tokens,
                SurfaceBg,
                SubtleBorder,
                AccentColor,
                PrimaryText,
                MutedText);
        }

        Scroll.AddChild(Stack);
        OuterBackdrop.AddChild(Scroll);
        Root.AddChild(OuterBackdrop);

        UiStylePresetData? FooterPreset = null;
        if (CurrentStyle is not null)
        {
            CurrentStyle.Styles.TryGetValue(SelectedPresetId, out FooterPreset);
        }
        var FooterText = FooterPreset is not null
            ? $"{SelectedPresetId} ({FooterPreset.TargetKind}) | Mode: {PreviewMode} | Backdrop: {PreviewBackdrop}"
            : $"No preset selected | Mode: {PreviewMode}";
        var Footer = new PanelWidget
        {
            Id = "uiStylePreviewFooter",
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ChromeWell,
                BorderColor = ChromeBorder,
                BorderThickness = 1.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Symmetric(10.0f, 4.0f),
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
        };
        Footer.AddChild(new TextWidget
        {
            Id = "uiStylePreviewFooterText",
            Text = FooterText,
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = ChromeMutedText,
                FontSize = 11.5f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        });
        Root.AddChild(Footer);
        Host.Root = Root;
    }

    private UiColor ResolvePreviewBackdropColor(UiThemeTokens Tokens)
    {
        if (string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal))
        {
            return new UiColor(13, 17, 23, 255);
        }
        if (string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal))
        {
            return new UiColor(241, 245, 249, 255);
        }
        return Tokens.ResolveColor("bg.canvas", new UiColor(13, 17, 23, 255));
    }

    private UiColor ResolvePreviewCardColor(UiThemeTokens Tokens)
    {
        if (string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal))
        {
            return new UiColor(22, 27, 34, 255);
        }
        if (string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal))
        {
            return new UiColor(255, 255, 255, 255);
        }
        return Tokens.ResolveColor("bg.surface", new UiColor(22, 27, 34, 255));
    }

    private UiColor ResolvePreviewPrimaryTextColor(UiThemeTokens Tokens)
    {
        if (string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal))
        {
            return new UiColor(235, 240, 247, 255);
        }
        if (string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal))
        {
            return new UiColor(15, 23, 42, 255);
        }
        return Tokens.ResolveColor("text.primary", new UiColor(235, 240, 247, 255));
    }

    private UiColor ResolvePreviewMutedTextColor(UiThemeTokens Tokens)
    {
        if (string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal))
        {
            return new UiColor(148, 163, 184, 255);
        }
        if (string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal))
        {
            return new UiColor(100, 116, 139, 255);
        }
        return Tokens.ResolveColor("text.muted", new UiColor(148, 163, 184, 255));
    }

    private UiColor ResolvePreviewBorderColor(UiThemeTokens Tokens)
    {
        if (string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal))
        {
            return new UiColor(48, 54, 61, 255);
        }
        if (string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal))
        {
            return new UiColor(203, 213, 225, 255);
        }
        return Tokens.ResolveColor("border.subtle", new UiColor(48, 54, 61, 255));
    }

    private void BuildAllPresetsPreview(
        VerticalStackWidget Stack,
        UiThemeTokens Tokens,
        UiColor SurfaceBg,
        UiColor SubtleBorder,
        UiColor AccentColor,
        UiColor PrimaryText,
        UiColor MutedText)
    {
        if (CurrentStyle is null)
        {
            return;
        }
        var Filtered = CurrentStyle.Styles
            .Where(Pair => string.Equals(ActiveKindFilter, "All", StringComparison.Ordinal) ||
                string.Equals(Pair.Value.TargetKind, ActiveKindFilter, StringComparison.Ordinal))
            .GroupBy(Pair => string.IsNullOrWhiteSpace(Pair.Value.TargetKind) ? "Panel" : Pair.Value.TargetKind, StringComparer.Ordinal)
            .OrderBy(Group => Group.Key, StringComparer.Ordinal);
        foreach (var Group in Filtered)
        {
            Stack.AddChild(new TextWidget
            {
                Id = "sample-group-header-" + Group.Key,
                Text = $"{Group.Key.ToUpperInvariant()} ({Group.Count()})",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = MutedText,
                    FontSize = 11.0f,
                },
            });
            foreach (var Pair in Group.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                var Interactive = UiStyleAsset.ToInteractiveStyle(Pair.Key, Pair.Value, Tokens);
                var IsSelected = string.Equals(Pair.Key, SelectedPresetId, StringComparison.Ordinal);
                var Card = new PanelWidget
                {
                    Id = "sample-card-" + Pair.Key,
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = SurfaceBg,
                        BorderColor = IsSelected ? AccentColor : SubtleBorder,
                        BorderThickness = IsSelected ? 2.0f : 1.0f,
                        CornerRadius = 8.0f,
                        Padding = UiThickness.Symmetric(12.0f, 10.0f),
                    },
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                Card.AddChild(BuildSampleWidgetForPreset(Pair.Key, Pair.Value.TargetKind, Interactive, PrimaryText));
                Stack.AddChild(Card);
            }
        }
    }

    private void BuildSelectedPresetPreview(
        VerticalStackWidget Stack,
        string PresetId,
        UiStylePresetData Preset,
        UiThemeTokens Tokens,
        UiColor SurfaceBg,
        UiColor SubtleBorder,
        UiColor AccentColor,
        UiColor PrimaryText,
        UiColor MutedText)
    {
        var Capability = UiControlStyleCapabilities.GetForKind(Preset.TargetKind);
        var Interactive = UiStyleAsset.ToInteractiveStyle(PresetId, Preset, Tokens);

        // 1. Focused Header: Preset ID + TargetKind Pill + Capabilities Summary
        var HeaderRow = new HorizontalStackWidget
        {
            Id = "style-preview-header",
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        HeaderRow.AddChild(new TextWidget
        {
            Id = "style-preview-title",
            Text = PresetId,
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = PrimaryText,
                FontSize = 20.0f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        });
        HeaderRow.AddChild(new TextWidget
        {
            Id = "style-preview-kind-badge",
            Text = Preset.TargetKind,
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(AccentColor.R, AccentColor.G, AccentColor.B, 36),
                BorderColor = AccentColor,
                BorderThickness = 1.0f,
                CornerRadius = 10.0f,
                TextColor = AccentColor,
                FontSize = 12.0f,
                Padding = UiThickness.Symmetric(10.0f, 3.0f),
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        });
        var SummaryText = Capability.Parts.Count > 0
            ? $"{Capability.SupportedStates.Count} states · {Capability.Parts.Count} sub-parts"
            : $"{Capability.SupportedStates.Count} state{(Capability.SupportedStates.Count == 1 ? string.Empty : "s")}";
        HeaderRow.AddChild(new TextWidget
        {
            Id = "style-preview-summary",
            Text = SummaryText,
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = MutedText,
                FontSize = 12.0f,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        });
        Stack.AddChild(HeaderRow);

        // 2. Live Interactive Stage (single focused control you can hover/click/drag/toggle live)
        var StageCard = new PanelWidget
        {
            Id = "style-preview-live-stage",
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SurfaceBg,
                BorderColor = SubtleBorder,
                BorderThickness = 1.0f,
                CornerRadius = 10.0f,
                Padding = UiThickness.All(16.0f),
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var StageStack = new VerticalStackWidget
        {
            Id = "style-preview-live-stack",
            Gap = 12.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        StageStack.AddChild(new TextWidget
        {
            Id = "style-preview-live-label",
            Text = "LIVE INTERACTIVE PREVIEW  (hover, click, drag, or toggle directly)",
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = MutedText,
                FontSize = 11.0f,
            },
        });
        var LiveControl = BuildSingleControlSample(PresetId, Preset.TargetKind, Interactive, "live");
        StageStack.AddChild(LiveControl);
        StageCard.AddChild(StageStack);
        Stack.AddChild(StageCard);

        // 3. States Matrix (ONLY states genuinely supported by this TargetKind)
        var StatesHeader = new TextWidget
        {
            Id = "style-preview-states-label",
            Text = $"SUPPORTED STATES ({string.Join(" / ", Capability.SupportedStates)})",
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = MutedText,
                FontSize = 11.0f,
            },
        };
        Stack.AddChild(StatesHeader);

        var StatesWrap = new WrapStackWidget
        {
            Id = "style-preview-states-wrap",
            Gap = 12.0f,
            RowGap = 12.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        foreach (var StateName in Capability.SupportedStates)
        {
            var IsActiveState = string.Equals(StateName, ActiveStateTab, StringComparison.Ordinal);
            var PinnedStyle = BuildStatePinnedStyle(Interactive, StateName);
            var StateCard = new PanelWidget
            {
                Id = $"style-state-card-{StateName}",
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = SurfaceBg,
                    BorderColor = IsActiveState ? AccentColor : SubtleBorder,
                    BorderThickness = IsActiveState ? 2.0f : 1.0f,
                    CornerRadius = 8.0f,
                    Padding = UiThickness.All(12.0f),
                },
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                },
            };
            var StateStack = new VerticalStackWidget
            {
                Id = $"style-state-stack-{StateName}",
                Gap = 8.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                },
            };
            StateStack.AddChild(new TextWidget
            {
                Id = $"style-state-title-{StateName}",
                Text = IsActiveState ? $"{StateName}  (Editing)" : StateName,
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = IsActiveState ? AccentColor : MutedText,
                    FontSize = 11.0f,
                },
            });
            var StateControl = BuildSingleControlSample(
                $"{PresetId}-state-{StateName}",
                Preset.TargetKind,
                PinnedStyle,
                StateName);
            StateStack.AddChild(StateControl);
            StateCard.AddChild(StateStack);
            StatesWrap.AddChild(StateCard);
        }
        Stack.AddChild(StatesWrap);

        // 4. Sub-Parts Breakdown (ONLY when this TargetKind has sub-parts)
        if (Capability.Parts.Count > 0)
        {
            Stack.AddChild(new TextWidget
            {
                Id = "style-preview-parts-label",
                Text = $"SUB-PARTS ({string.Join(" / ", Capability.Parts.Select(P => P.DisplayName))})",
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextColor = MutedText,
                    FontSize = 11.0f,
                },
            });
            var PartsWrap = new WrapStackWidget
            {
                Id = "style-preview-parts-wrap",
                Gap = 12.0f,
                RowGap = 12.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            foreach (var PartCap in Capability.Parts)
            {
                var IsActivePart = string.Equals(PartCap.Name, ActivePartName, StringComparison.Ordinal);
                var ResolvedPart = Interactive.GetPart(PartCap.Name);
                var PartCard = new PanelWidget
                {
                    Id = $"style-part-card-{PartCap.Name}",
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = SurfaceBg,
                        BorderColor = IsActivePart ? AccentColor : SubtleBorder,
                        BorderThickness = IsActivePart ? 2.0f : 1.0f,
                        CornerRadius = 8.0f,
                        Padding = UiThickness.All(12.0f),
                    },
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(168.0f),
                        Height = UiAxisSize.Auto,
                    },
                };
                var PartStack = new VerticalStackWidget
                {
                    Id = $"style-part-stack-{PartCap.Name}",
                    Gap = 6.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                PartStack.AddChild(new TextWidget
                {
                    Id = $"style-part-title-{PartCap.Name}",
                    Text = IsActivePart ? $"{PartCap.DisplayName}  (Editing)" : PartCap.DisplayName,
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        TextColor = IsActivePart ? AccentColor : PrimaryText,
                        FontSize = 12.0f,
                    },
                });
                var SwatchHeight = ResolvedPart?.Size is float Sz && Sz > 2.0f
                    ? Math.Clamp(Sz, 6.0f, 28.0f)
                    : 18.0f;
                var SwatchStyle = new UiInteractiveStyle
                {
                    StyleId = "swatch-" + PartCap.Name,
                    TargetKind = "Panel",
                    CornerRadius = ResolvedPart?.CornerRadius ?? 4.0f,
                    BorderThickness = ResolvedPart?.BorderThickness ?? 1.0f,
                    Normal = new UiVisualStateStyle
                    {
                        Background = ResolvedPart?.Background ?? UiBrush.Solid(new UiColor(AccentColor.R, AccentColor.G, AccentColor.B, 28)),
                        BorderColor = ResolvedPart?.BorderColor ?? SubtleBorder,
                        Opacity = ResolvedPart?.Opacity ?? 1.0f,
                    },
                };
                var Swatch = new PanelWidget
                {
                    Id = $"style-part-swatch-{PartCap.Name}",
                    Style = SwatchStyle,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(SwatchHeight),
                    },
                };
                PartStack.AddChild(Swatch);
                var MetaParts = new List<string>();
                if (ResolvedPart is null)
                {
                    MetaParts.Add("Theme default");
                }
                else
                {
                    if (ResolvedPart.Size.HasValue)
                    {
                        MetaParts.Add($"size {ResolvedPart.Size.Value:0.#}px");
                    }
                    if (ResolvedPart.CornerRadius.HasValue)
                    {
                        MetaParts.Add($"r {ResolvedPart.CornerRadius.Value:0.#}");
                    }
                    if (ResolvedPart.BorderThickness.HasValue)
                    {
                        MetaParts.Add($"border {ResolvedPart.BorderThickness.Value:0.#}");
                    }
                    if (MetaParts.Count == 0)
                    {
                        MetaParts.Add("Custom styled");
                    }
                }
                PartStack.AddChild(new TextWidget
                {
                    Id = $"style-part-meta-{PartCap.Name}",
                    Text = string.Join(" · ", MetaParts),
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        TextColor = MutedText,
                        FontSize = 11.0f,
                    },
                });
                PartCard.AddChild(PartStack);
                PartsWrap.AddChild(PartCard);
            }
            Stack.AddChild(PartsWrap);
        }
    }

    private static UiInteractiveStyle BuildStatePinnedStyle(UiInteractiveStyle Style, string StateName)
    {
        var TargetState = StateName switch
        {
            "Hovered" => Style.Hovered ?? Style.Normal,
            "Pressed" => Style.Pressed ?? Style.Hovered ?? Style.Normal,
            "Disabled" => Style.Disabled ?? Style.Normal,
            "Focused" => Style.Focused ?? Style.Normal,
            "Checked" => Style.Checked ?? Style.Normal,
            "Selected" => Style.Selected ?? Style.Normal,
            _ => Style.Normal,
        };
        return Style with
        {
            Normal = TargetState,
            Hovered = TargetState,
            Pressed = TargetState,
            Disabled = TargetState,
            Focused = TargetState,
            Checked = TargetState,
            Selected = TargetState,
            TransitionSeconds = 0.0f,
        };
    }

    private static UiWidget BuildSampleWidgetForPreset(string PresetId, string TargetKind, UiInteractiveStyle Style, UiColor LabelColor)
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
            LocalStyle = new UiLocalStyleOverrides
            {
                TextColor = LabelColor,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(190.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        });
        Row.AddChild(BuildSingleControlSample(PresetId, TargetKind, Style, "live"));
        return Row;
    }

    private static UiWidget BuildSingleControlSample(string SampleId, string TargetKind, UiInteractiveStyle Style, string ModeOrState)
    {
        var IsDisabled = string.Equals(ModeOrState, "Disabled", StringComparison.Ordinal);
        var IsChecked = string.Equals(ModeOrState, "Checked", StringComparison.Ordinal);
        var IsSelected = string.Equals(ModeOrState, "Selected", StringComparison.Ordinal);
        var IsLive = string.Equals(ModeOrState, "live", StringComparison.Ordinal);

        return TargetKind switch
        {
            "Button" => new ButtonWidget
            {
                Id = "sample-widget-" + SampleId,
                Text = IsLive ? "Interactive Button" : $"{ModeOrState} Button",
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                    HorizontalAlignment = UiAlignment.Start,
                },
            },
            "Text" => new TextWidget
            {
                Id = "sample-widget-" + SampleId,
                Text = "Sample styled typography",
                Style = Style,
            },
            "Image" => new ImageWidget
            {
                Id = "sample-widget-" + SampleId,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(96.0f),
                    Height = UiAxisSize.Fixed(56.0f),
                },
            },
            "TextInput" => new TextInputWidget
            {
                Id = "sample-widget-" + SampleId,
                Value = IsLive ? "Editable text" : $"{ModeOrState} text",
                Placeholder = "Type here...",
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "NumberInput" => new NumberInputWidget
            {
                Id = "sample-widget-" + SampleId,
                Min = 0.0,
                Max = 100.0,
                Step = 1.0,
                NumberValue = 42.0,
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(200.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "CheckBox" => IsLive
                ? BuildCheckBoxSample(SampleId, Style)
                : new CheckBoxWidget
                {
                    Id = "sample-widget-" + SampleId,
                    Label = IsChecked ? "Checked" : ModeOrState,
                    Checked = IsChecked,
                    Enabled = !IsDisabled,
                    Style = Style,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Auto,
                        Height = UiAxisSize.Auto,
                        HorizontalAlignment = UiAlignment.Start,
                    },
                },
            "Select" => BuildSelectSample(SampleId, Style, !IsDisabled),
            "Slider" => new SliderWidget
            {
                Id = "sample-widget-" + SampleId,
                Min = 0.0,
                Max = 100.0,
                Step = 1.0,
                Value = 62.0,
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(IsLive ? 260.0f : 180.0f),
                    Height = UiAxisSize.Fixed(26.0f),
                },
            },
            "ProgressBar" => new ProgressBarWidget
            {
                Id = "sample-widget-" + SampleId,
                Min = 0.0,
                Max = 100.0,
                Value = 72.0,
                ShowPercentage = true,
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(IsLive ? 260.0f : 180.0f),
                    Height = UiAxisSize.Fixed(22.0f),
                },
            },
            "ColorPicker" => new ColorPickerWidget
            {
                Id = "sample-widget-" + SampleId,
                Color = new UiColor(58, 167, 143, 255),
                AllowAlpha = true,
                Enabled = !IsDisabled,
                Style = Style,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(200.0f),
                    Height = UiAxisSize.Fixed(32.0f),
                },
            },
            "ScrollView" => BuildScrollViewSample(SampleId, Style),
            "ListView" => BuildListViewSample(SampleId, Style, IsSelected || IsLive ? 1 : -1, !IsDisabled),
            "TreeView" => BuildTreeViewSample(SampleId, Style, IsSelected || IsLive),
            "SplitPanel" => BuildSplitPanelSample(SampleId, Style),
            "WrapStack" => BuildWrapStackSample(SampleId, Style),
            "UniformGrid" => BuildUniformGridSample(SampleId, Style),
            _ => BuildPanelSample(SampleId, Style),
        };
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
                HorizontalAlignment = UiAlignment.Start,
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

    private static UiWidget BuildSelectSample(string PresetId, UiInteractiveStyle Style, bool Enabled = true)
    {
        var Select = new SelectWidget
        {
            Id = "sample-widget-" + PresetId,
            Enabled = Enabled,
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

    private static UiWidget BuildListViewSample(string PresetId, UiInteractiveStyle Style, int SelectedIndex = 1, bool Enabled = true)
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
            SelectedIndex = SelectedIndex,
            Enabled = Enabled,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(104.0f),
            },
        };
        return List;
    }

    private static UiWidget BuildTreeViewSample(string PresetId, UiInteractiveStyle Style, bool ShowSelected = true)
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
            new UiTreeRow("camera", "Main Camera", string.Empty, string.Empty, 1, ShowSelected, false, false, string.Empty, string.Empty, string.Empty, string.Empty),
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
