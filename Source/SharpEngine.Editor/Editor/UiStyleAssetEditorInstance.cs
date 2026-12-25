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
    private string ActiveKindFilter = "All";
    private string PresetSearch = string.Empty;
    private string PreviewMode = "Selected";
    private string PreviewBackdrop = "Theme";
    private string LastPreviewSignature = string.Empty;
    private readonly HashSet<string> CollapsedPresetGroups = new(StringComparer.Ordinal);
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
            RebuildPreviewTree(Force: true);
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
            return true;
        }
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
        if (Action.StartsWith("editor.uistyle-preview-mode:", StringComparison.Ordinal))
        {
            var NextMode = Action["editor.uistyle-preview-mode:".Length..].Trim();
            if (string.Equals(NextMode, "Selected", StringComparison.Ordinal) ||
                string.Equals(NextMode, "All", StringComparison.Ordinal))
            {
                PreviewMode = NextMode;
                RebuildPreviewTree(Force: true);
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
                RebuildPreviewTree(Force: true);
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
                RebuildPreviewTree(Force: true);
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
        var CollapsedSig = CollapsedPresetGroups.Count == 0
            ? string.Empty
            : string.Join(",", CollapsedPresetGroups.OrderBy(K => K, StringComparer.Ordinal));
        var Signature = PaneId switch
        {
            "preview" => $"{SlotId}|{Document.Revision}|{SelectedPresetId}|{ActiveKindFilter}|{PreviewMode}|{PreviewBackdrop}",
            "presets" => $"{Document.Revision}|{SelectedPresetId}|{ActiveKindFilter}|{PresetSearch}|{CollapsedSig}|{IsReadOnly}|{Asset.Id}|{Context.Runtime.Assets?.Assets.Count ?? 0}",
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
            ["activeKindFilter"] = ActiveKindFilter,
            ["previewMode"] = PreviewMode,
            ["previewBackdrop"] = PreviewBackdrop,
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
        var Markup = new StringBuilder();
        Markup.Append("<div class=\"viewport3d\">");
        Markup.Append("<div class=\"ui-editor-toolbar\">");
        Markup.Append("<div class=\"ui-toolbar-group\">");
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiStylePreviewModeSelected",
            "Selected",
            "editor.uistyle-preview-mode:Selected",
            true,
            string.Equals(PreviewMode, "Selected", StringComparison.Ordinal) ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiStylePreviewModeAll",
            "All Presets",
            "editor.uistyle-preview-mode:All",
            true,
            string.Equals(PreviewMode, "All", StringComparison.Ordinal) ? "asset-button selected" : "asset-button"));
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-toolbar-divider\"></div>");
        Markup.Append("<div class=\"ui-toolbar-group\">");
        Markup.Append("<span class=\"ui-toolbar-label\">Backdrop</span>");
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiStyleBackdropTheme",
            "Theme",
            "editor.uistyle-preview-backdrop:Theme",
            true,
            string.Equals(PreviewBackdrop, "Theme", StringComparison.Ordinal) ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiStyleBackdropDark",
            "Dark",
            "editor.uistyle-preview-backdrop:Dark",
            true,
            string.Equals(PreviewBackdrop, "Dark", StringComparison.Ordinal) ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiStyleBackdropLight",
            "Light",
            "editor.uistyle-preview-backdrop:Light",
            true,
            string.Equals(PreviewBackdrop, "Light", StringComparison.Ordinal) ? "asset-button selected" : "asset-button"));
        Markup.Append("</div>");
        Markup.Append("</div>");
        Markup.Append("<viewport id=\"uiStylePreviewCanvas\" data-native-ui-canvas=\"");
        Markup.Append(AssetEditorInstanceUtilities.EscapeAttribute(SlotId));
        Markup.Append("\" tabindex=\"0\" />");
        UiStylePresetData? SelectedPreset = null;
        if (CurrentStyle is not null)
        {
            CurrentStyle.Styles.TryGetValue(SelectedPresetId, out SelectedPreset);
        }
        var FooterText = SelectedPreset is not null
            ? $"{SelectedPresetId} ({SelectedPreset.TargetKind}) | Mode: {PreviewMode} | Backdrop: {PreviewBackdrop}"
            : $"No preset selected | Mode: {PreviewMode}";
        Markup.Append("<div class=\"viewport3d-footer\"><span>");
        Markup.Append(AssetEditorInstanceUtilities.Escape(FooterText));
        Markup.Append("</span></div></div>");
        return Markup.ToString();
    }

    private string BuildPresetsPane()
    {
        if (CurrentStyle is null)
        {
            return "<div class=\"ui-editor-empty\">Style JSON has errors. See Diagnostics.</div>";
        }
        var Markup = new StringBuilder("<div class=\"asset-inspector\">");

        AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "Style Sheet");
        Markup.Append("<div class=\"ui-section-body\">");
        Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField("Asset ID", Asset.Id));
        Markup.Append(AssetEditorInstanceUtilities.Field("Style Sheet Name", CurrentStyle.Name, "editor.uistyle-name:", IsReadOnly, Id: "uiStyleNameInput"));
        Markup.Append(UiValueEditors.Reference(
            "Theme",
            "uiStyleThemeSelect",
            CurrentStyle.Theme ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiTheme", "Default Dark"),
            "editor.uistyle-theme:",
            IsReadOnly));
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        string? PresetHeaderActions = null;
        if (!IsReadOnly)
        {
            var Actions = new StringBuilder();
            Actions.Append(UiEditorHostBridge.BuildButton(
                "uiStyleAddPreset",
                "+ Add",
                "editor.asset-command:add-preset",
                true,
                "asset-button ui-btn-compact"));
            Actions.Append(UiEditorHostBridge.BuildButton(
                "uiStyleDupPreset",
                "Dup",
                "editor.asset-command:duplicate-preset",
                CanExecuteCommand("duplicate-preset"),
                "asset-button ui-btn-compact"));
            Actions.Append(UiEditorHostBridge.BuildButton(
                "uiStyleDelPreset",
                "Del",
                "editor.asset-command:delete-preset",
                CanExecuteCommand("delete-preset"),
                "asset-button ui-btn-compact ui-btn-danger"));
            PresetHeaderActions = Actions.ToString();
        }

        AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "Style Presets", CurrentStyle.Styles.Count.ToString(CultureInfo.InvariantCulture), PresetHeaderActions);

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
            var FilterOptions = new List<(string Value, string Label)>
            {
                ("All", $"All ({CurrentStyle.Styles.Count})"),
            };
            foreach (var Group in KindGroups)
            {
                FilterOptions.Add((Group.Key, $"{Group.Key} ({Group.Count()})"));
            }
            Markup.Append("<div class=\"ui-card-subbar\"><div class=\"ui-filter-bar\">");
            Markup.Append(UiValueEditors.Input(new UiValueInput(
                "uiStylePresetSearch",
                PresetSearch,
                "editor.uistyle-search-presets:",
                false,
                "text",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["placeholder"] = "Search...",
                })));
            Markup.Append(UiValueEditors.ChoiceInput(
                "uiStyleFilterKindSelect",
                ActiveKindFilter,
                FilterOptions,
                "editor.uistyle-filter-kind:",
                false));
            Markup.Append("</div></div>");
        }

        Markup.Append("<div class=\"ui-section-body\">");
        var HasSearch = !string.IsNullOrWhiteSpace(PresetSearch);
        var PresetRows = new List<UiTreeRow>();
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
                PresetRows.Add(new UiTreeRow(
                    "group:" + Group.Key,
                    Group.Key,
                    $"{GroupCount} {(GroupCount == 1 ? "preset" : "presets")}",
                    EditorResourceUris.IconSource("folder"),
                    0,
                    false,
                    true,
                    Expanded,
                    "editor.uistyle-toggle-group:" + EncKind,
                    "editor.uistyle-toggle-group:" + EncKind,
                    "uiStyleGroup-" + EncKind,
                    "uiStyleGroupToggle-" + EncKind));
                if (!Expanded)
                {
                    continue;
                }
                foreach (var Pair in MatchingEntries)
                {
                    var Enc = Uri.EscapeDataString(Pair.Key);
                    PresetRows.Add(new UiTreeRow(
                        Pair.Key,
                        Pair.Key,
                        Pair.Value.TargetKind,
                        EditorResourceUris.IconSource("style"),
                        1,
                        string.Equals(Pair.Key, SelectedPresetId, StringComparison.Ordinal),
                        false,
                        false,
                        "editor.uistyle-select-preset:" + Enc,
                        string.Empty,
                        "uiStylePreset-" + Enc,
                        string.Empty));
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
                var Enc = Uri.EscapeDataString(Pair.Key);
                PresetRows.Add(new UiTreeRow(
                    Pair.Key,
                    Pair.Key,
                    Pair.Value.TargetKind,
                    EditorResourceUris.IconSource("style"),
                    0,
                    string.Equals(Pair.Key, SelectedPresetId, StringComparison.Ordinal),
                    false,
                    false,
                    "editor.uistyle-select-preset:" + Enc,
                    string.Empty,
                    "uiStylePreset-" + Enc,
                    string.Empty));
            }
        }
        PresetsTreeView.SetRows(PresetRows);
        Markup.Append("<div class=\"ui-presets-tree\">");
        if (PresetRows.Count == 0)
        {
            Markup.Append("<div class=\"ui-section-empty\">No presets defined.</div>");
        }
        else
        {
            Markup.Append(PresetsTreeView.BuildLayout(default));
        }
        Markup.Append("</div></div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        Markup.Append("</div>");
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

        AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "Preset Properties", Preset.TargetKind);
        Markup.Append("<div class=\"ui-section-body\">");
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
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "State Overrides", ActiveStateTab);
        Markup.Append("<div class=\"ui-card-subbar\">");
        if (Capability.SupportedStates.Count <= 5)
        {
            Markup.Append("<div class=\"ui-segmented-bar\">");
            foreach (var Tab in Capability.SupportedStates)
            {
                var TabClass = string.Equals(Tab, ActiveStateTab, StringComparison.Ordinal) ? "asset-button selected" : "asset-button";
                Markup.Append(UiEditorHostBridge.BuildButton("uiStyleTab-" + Tab, Tab, "editor.uistyle-state-tab:" + Tab, true, TabClass));
            }
            Markup.Append("</div>");
        }
        else
        {
            var Half = (Capability.SupportedStates.Count + 1) / 2;
            Markup.Append("<div class=\"ui-segmented-grid\"><div class=\"ui-segmented-bar\">");
            for (var Index = 0; Index < Half; Index++)
            {
                var Tab = Capability.SupportedStates[Index];
                var TabClass = string.Equals(Tab, ActiveStateTab, StringComparison.Ordinal) ? "asset-button selected" : "asset-button";
                Markup.Append(UiEditorHostBridge.BuildButton("uiStyleTab-" + Tab, Tab, "editor.uistyle-state-tab:" + Tab, true, TabClass));
            }
            Markup.Append("</div><div class=\"ui-segmented-bar\">");
            for (var Index = Half; Index < Capability.SupportedStates.Count; Index++)
            {
                var Tab = Capability.SupportedStates[Index];
                var TabClass = string.Equals(Tab, ActiveStateTab, StringComparison.Ordinal) ? "asset-button selected" : "asset-button";
                Markup.Append(UiEditorHostBridge.BuildButton("uiStyleTab-" + Tab, Tab, "editor.uistyle-state-tab:" + Tab, true, TabClass));
            }
            Markup.Append("</div></div>");
        }
        Markup.Append("</div><div class=\"ui-section-body\">");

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
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        if (Capability.Parts.Count > 0)
        {
            var ActiveCap = Capability.Parts.FirstOrDefault(
                Part => string.Equals(Part.Name, ActivePartName, StringComparison.Ordinal)) ?? Capability.Parts[0];
            UiStylePartData? ExistingPart = null;
            var HasPartOverride = Preset.Parts is not null &&
                Preset.Parts.TryGetValue(ActiveCap.Name, out ExistingPart) &&
                ExistingPart is not null;
            var PartData = ExistingPart ?? new UiStylePartData();

            var ClearPartButton = IsReadOnly
                ? null
                : AssetEditorInstanceUtilities.BuildActionButton(
                    "uiStylePartClear-" + ActiveCap.Name,
                    "Clear",
                    "editor.uistyle-part-clear:" + ActiveCap.Name,
                    HasPartOverride,
                    "asset-button ui-btn-compact ui-btn-danger",
                    "Clear " + ActiveCap.DisplayName);

            AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "Sub-Parts", null, ClearPartButton);
            Markup.Append("<div class=\"ui-card-subbar\"><div class=\"ui-segmented-bar\">");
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
            Markup.Append("</div></div><div class=\"ui-section-body\">");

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
            Markup.Append("</div>");
            AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);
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
        var Signature = $"{Document.Revision}|{SelectedPresetId}|{ActiveKindFilter}|{ActiveStateTab}|{ActivePartName}|{PreviewMode}|{PreviewBackdrop}";
        if (!Force && string.Equals(LastPreviewSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastPreviewSignature = Signature;

        var Tokens = ResolveThemeTokens();
        CanvasHost.Theme = Tokens;

        var CanvasBg = ResolvePreviewBackdropColor(Tokens);
        var SurfaceBg = ResolvePreviewCardColor(Tokens);
        var MutedText = ResolvePreviewMutedTextColor(Tokens);
        var PrimaryText = ResolvePreviewPrimaryTextColor(Tokens);
        var SubtleBorder = ResolvePreviewBorderColor(Tokens);
        var AccentColor = Tokens.ResolveColor("accent.primary", new UiColor(58, 167, 255, 255));

        var OuterBackdrop = new PanelWidget
        {
            Id = "style-preview-backdrop",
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
            },
        };

        var Scroll = new ScrollViewWidget
        {
            Id = "style-preview-scroll",
            AllowVertical = true,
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
        CanvasHost.Root = OuterBackdrop;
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
