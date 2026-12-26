using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class DataAssetEditorInstance : IAssetEditorInstance
{
    private const float ValueColumnX = 180.0f;
    private const float LabelGap = 6.0f;
    private const float GroupCardPaddingLeft = 8.0f;
    private const float GroupChildrenIndent = 4.0f;
    private const float ItemCardPaddingLeft = 6.0f;
    private const float RowHeight = 24.0f;

    private static long NextInstanceId;

    private static readonly JsonSerializerOptions PrettyJsonOptions = new(JsonSerializerOptions.Default)
    {
        WriteIndented = true,
    };

    private static readonly UiColor AxisRedColor = new(224, 90, 90, 255);
    private static readonly UiColor AxisGreenColor = new(90, 196, 110, 255);
    private static readonly UiColor AxisBlueColor = new(90, 155, 224, 255);
    private static readonly UiColor AxisAlphaColor = new(212, 164, 85, 255);

    private static readonly UiColor GroupBackgroundColor = new(32, 37, 46, 255);
    private static readonly UiColor GroupBorderColor = new(49, 57, 71, 255);
    private static readonly UiColor ItemBackgroundColor = new(27, 32, 40, 255);
    private static readonly UiColor ItemBorderColor = new(44, 51, 64, 255);

    private static readonly UiInteractiveStyle FieldInputStyle = new()
    {
        StyleId = "data-asset.input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle CompactAxisInputStyle = new()
    {
        StyleId = "data-asset.vector-input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(4.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle CheckBoxStyle = new()
    {
        StyleId = "data-asset.checkbox",
        TargetKind = "CheckBox",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 37, 46, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Checked = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.AccentMutedColor),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.All(2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SliderStyle = new()
    {
        StyleId = "data-asset.slider",
        TargetKind = "Slider",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
            Opacity = 0.55f,
        },
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle ColorPickerStyle = new()
    {
        StyleId = "data-asset.color-picker",
        TargetKind = "ColorPicker",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(29, 34, 42, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(24, 29, 36, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle ToggleHeaderButtonStyle = new()
    {
        StyleId = "data-asset.section-toggle",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 45, 56, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(49, 57, 71, 255)),
            BorderColor = new UiColor(76, 90, 112, 255),
            TextColor = new UiColor(244, 248, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(35, 41, 51, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(244, 248, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SmallNeutralButtonStyle = CreateCompactButtonStyle(
        new UiColor(46, 52, 62, 255),
        new UiColor(64, 73, 86, 255),
        AssetEditorRetainedUi.TextPrimaryColor,
        new UiColor(58, 66, 80, 255),
        new UiColor(92, 110, 134, 255),
        new UiColor(39, 46, 56, 255));

    private static readonly UiInteractiveStyle SmallAccentButtonStyle = CreateCompactButtonStyle(
        AssetEditorRetainedUi.AccentMutedColor,
        AssetEditorRetainedUi.AccentColor,
        new UiColor(240, 246, 255, 255),
        new UiColor(55, 108, 162, 255),
        new UiColor(96, 165, 255, 255),
        new UiColor(36, 74, 112, 255));

    private static readonly UiInteractiveStyle SmallDangerButtonStyle = CreateCompactButtonStyle(
        new UiColor(88, 38, 42, 255),
        AssetEditorRetainedUi.DangerColor,
        new UiColor(255, 224, 226, 255),
        new UiColor(112, 46, 52, 255),
        new UiColor(235, 104, 100, 255),
        new UiColor(72, 30, 34, 255));

    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly DataAssetPropertyTreeSource PropertySource;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;

    private ulong ViewRevision;
    private JsonObject? CachedDetailsSnapshot;
    private ulong CachedDetailsSnapshotRevision = ulong.MaxValue;
    private ulong LastFingerprintRevision = ulong.MaxValue;
    private AssetRegistry? LastFingerprintAssets;
    private DataAssetTypeDescriptor? LastFingerprintDescriptor;

    private ulong LastDetailsSyncedRevision = ulong.MaxValue;
    private ulong LastDetailsSyncedViewRevision = ulong.MaxValue;
    private AssetRegistry? LastDetailsSyncedAssets;
    private DataAssetTypeDescriptor? LastDetailsSyncedDescriptor;
    private bool LastDetailsSyncedReadOnly;

    private ulong DetailsSignatureCounter;
    private string CachedDetailsSignature = string.Empty;
    private ulong LastSigDetailsRevision = ulong.MaxValue;
    private ulong LastSigDetailsViewRevision = ulong.MaxValue;
    private AssetRegistry? LastSigDetailsAssets;
    private DataAssetTypeDescriptor? LastSigDetailsDescriptor;
    private bool LastSigDetailsReadOnly;

    private ulong SummarySignatureCounter;
    private string CachedSummarySignature = string.Empty;
    private DataAssetTypeDescriptor? LastSigSummaryDescriptor;
    private bool LastSigSummaryReadOnly;

    private ulong LastSigSourceRevision = ulong.MaxValue;
    private string CachedSourceSignature = string.Empty;

    private ulong SchemaSignatureCounter;
    private string CachedSchemaSignature = string.Empty;
    private DataAssetTypeDescriptor? LastSigSchemaDescriptor;

    public DataAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        var HasDescriptor = Context.Runtime.RegisteredDataAssetTypes.TryGet(Context.Asset.Type,
            out var DescriptorValue);
        if (!HasDescriptor || DescriptorValue is null)
        {
            throw new InvalidOperationException(
                $"Data asset type is not registered: {Context.Asset.Type}");
        }
        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate, Root => MapEditing.CanonicalizeDataAssetMaps(Root, Descriptor.Properties));
        var InstanceId = Interlocked.Increment(ref NextInstanceId);
        PropertySource = new DataAssetPropertyTreeSource(this, Context.Asset.Id, InstanceId);

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "data-asset-editor", HandleAfterRetainedInput);
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 640.0f, 540.0f);
        RetainedPanes.RegisterPane("summary", BuildSummarySignature, RebuildSummaryPane, 320.0f, 520.0f);
        RetainedPanes.RegisterPane("source", BuildSourceSignature, RebuildSourcePane, 640.0f, 240.0f);
        RetainedPanes.RegisterPane("schema", BuildSchemaSignature, RebuildSchemaPane, 640.0f, 240.0f);
        RetainedPanes.RegisterPane("diagnostics", BuildDiagnosticsSignature, RebuildDiagnosticsPane, 640.0f, 220.0f);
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
            return "data-asset-editor";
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
            return "details";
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

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("details", "Properties", false),
        new("summary", "Details"),
        new("source", "Source"),
        new("schema", "Schema"),
        new("diagnostics", "Diagnostics"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
    ];

    private DataAssetTypeDescriptor Descriptor
    {
        get
        {
            var Found = Context.Runtime.RegisteredDataAssetTypes.TryGet(Asset.Type, out var Value);
            if (!Found || Value is null)
            {
                throw new InvalidOperationException(
                    $"Data asset type is no longer registered: {Asset.Type}");
            }
            return Value;
        }
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        if (PaneId == "details")
        {
            if (!IsDetailsFresh())
            {
                RetainedPanes.SyncPane("details");
            }
            return RetainedPanes.GetHost("details");
        }
        RetainedPanes.SyncPane(PaneId);
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return AssetEditorInstanceUtilities.CreateDocumentLayout("details", "summary",
            "source", "schema", "diagnostics");
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        var Changed = false;
        if (CommandId == "undo")
        {
            Changed = Document.Undo();
        }
        else if (CommandId == "redo")
        {
            Changed = Document.Redo();
        }
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
    }

    public bool TryHandleAction(string Action)
    {
        var RevisionBefore = Document.Revision;
        var Handled = Context.Runtime.PropertyInspector.TryHandleAction(PropertySource, Action);
        if (Handled)
        {
            if (Document.Revision != RevisionBefore)
            {
                RetainedPanes.SyncAll();
            }
            else if (!IsDetailsFresh())
            {
                RetainedPanes.SyncPane("details");
            }
        }
        return Handled;
    }

    private bool TryHandleBuiltInAction(string Action)
    {
        if (TryHandleStructureAction(Action))
        {
            return true;
        }
        if (TryHandleMapAction(Action))
        {
            return true;
        }
        if (TryHandleCollectionAction(Action))
        {
            return true;
        }
        const string ColorPrefix = "editor.data-asset-color:";
        if (Action.StartsWith(ColorPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[ColorPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator > 0)
            {
                var Name = Payload[..Separator];
                var Changed = Document.Edit("data-asset-color", Root =>
                {
                    var Values = JsonNode.Parse(Payload[(Separator + 1)..]) as JsonArray;
                    if (Values is null || Values.Count != 4 ||
                        Values.Any(Value => Value is null || !float.IsFinite(Value.GetValue<float>())))
                    {
                        throw new InvalidDataException("Color requires four finite RGBA components");
                    }
                    var Type = Descriptor.Properties.Single(Property => Property.JsonName == Name).PropertyType;
                    if (Type != typeof(Color))
                    {
                        throw new InvalidDataException("The selected property is not a Color");
                    }
                    var TargetObject = Root[Name] as JsonObject;
                    if (TargetObject is not null)
                    {
                        for (var Index = 0; Index < 4; Index++)
                        {
                            TargetObject["rgba"[Index].ToString()] = Values[Index]!.DeepClone();
                        }
                    }
                    else
                    {
                        Root[Name] = Values.DeepClone();
                    }
                }, out var Message);
                if (!Changed)
                {
                    if (Message.Length != 0)
                    {
                        Context.SetStatus(Message);
                    }
                    BumpViewRevision();
                }
            }
            return true;
        }
        const string FieldPrefix = "editor.data-asset-field:";
        if (Action.StartsWith(FieldPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[FieldPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator > 0)
            {
                SetField(Payload[..Separator], Payload[(Separator + 1)..]);
            }
            return true;
        }

        const string AxisPrefix = "editor.data-asset-axis:";
        if (Action.StartsWith(AxisPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[AxisPrefix.Length..];
            var NameSeparator = Payload.IndexOf(':');
            var AxisSeparator = NameSeparator < 0 ? -1 : Payload.IndexOf(':', NameSeparator + 1);
            if (NameSeparator > 0 && AxisSeparator > NameSeparator)
            {
                SetAxis(Payload[..NameSeparator],
                    int.Parse(Payload[(NameSeparator + 1)..AxisSeparator], CultureInfo.InvariantCulture),
                    Payload[(AxisSeparator + 1)..]);
            }
            return true;
        }

        const string TogglePrefix = "editor.data-asset-toggle:";
        if (Action.StartsWith(TogglePrefix, StringComparison.Ordinal))
        {
            Toggle(Action[TogglePrefix.Length..]);
            return true;
        }
        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        if (PaneId == "details")
        {
            if (!IsDetailsFresh())
            {
                RetainedPanes.SyncPane("details");
            }
            return RetainedPanes.BuildViewportMarkup("details");
        }
        return PaneId switch
        {
            "summary" => RetainedPanes.BuildViewportMarkup("summary"),
            "source" => RetainedPanes.BuildViewportMarkup("source"),
            "schema" => RetainedPanes.BuildViewportMarkup("schema"),
            "diagnostics" => RetainedPanes.BuildViewportMarkup("diagnostics"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
        RetainedPanes.SyncAll();
    }

    public void Update(float DeltaSeconds)
    {
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["typeId"] = Descriptor.TypeId,
            ["assetSchemaVersion"] = Descriptor.SchemaVersion,
            ["runtimeType"] = Descriptor.RuntimeType.FullName,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["propertyCount"] = Descriptor.Properties.Count,
            ["document"] = Document.Snapshot,
        };
    }

    public void Dispose()
    {
        InvalidatePropertiesCache();
        RetainedPanes.Dispose();
    }

    internal void InvalidatePropertiesCache()
    {
        Context.Runtime.PropertyInspector.InvalidateSource(PropertySource.SourceId);
        BumpViewRevision();
    }

    private void BumpViewRevision()
    {
        ViewRevision++;
    }

    private static bool IsWidgetDescendantOrSelf(UiWidget Candidate, UiWidget Ancestor)
    {
        UiWidget? Current = Candidate;
        while (Current is not null)
        {
            if (ReferenceEquals(Current, Ancestor))
            {
                return true;
            }
            Current = Current.Parent;
        }
        return false;
    }

    private static void DetachBodySafely(UiWidget Stack, UiWidget Body, UiWidget FallbackFocus)
    {
        var ActiveHost = Stack.Host;
        if (ActiveHost is not null && ActiveHost.Focused is not null &&
            IsWidgetDescendantOrSelf(ActiveHost.Focused, Body))
        {
            ActiveHost.Focus(FallbackFocus);
        }
        Stack.RemoveChild(Body);
    }

    private void HandleAfterRetainedInput()
    {
    }

    private bool IsDetailsFresh()
    {
        var CurrentAssets = Context.Runtime.Assets;
        var CurrentDescriptor = Descriptor;
        return LastDetailsSyncedRevision == Document.Revision &&
            LastDetailsSyncedViewRevision == ViewRevision &&
            ReferenceEquals(LastDetailsSyncedAssets, CurrentAssets) &&
            ReferenceEquals(LastDetailsSyncedDescriptor, CurrentDescriptor) &&
            LastDetailsSyncedReadOnly == IsReadOnly;
    }

    private string BuildDetailsSignature()
    {
        var CurrentRevision = Document.Revision;
        var CurrentViewRevision = ViewRevision;
        var CurrentAssets = Context.Runtime.Assets;
        var CurrentDescriptor = Descriptor;
        var CurrentReadOnly = IsReadOnly;
        if (LastSigDetailsRevision == CurrentRevision &&
            LastSigDetailsViewRevision == CurrentViewRevision &&
            ReferenceEquals(LastSigDetailsAssets, CurrentAssets) &&
            ReferenceEquals(LastSigDetailsDescriptor, CurrentDescriptor) &&
            LastSigDetailsReadOnly == CurrentReadOnly)
        {
            return CachedDetailsSignature;
        }
        LastSigDetailsRevision = CurrentRevision;
        LastSigDetailsViewRevision = CurrentViewRevision;
        LastSigDetailsAssets = CurrentAssets;
        LastSigDetailsDescriptor = CurrentDescriptor;
        LastSigDetailsReadOnly = CurrentReadOnly;
        DetailsSignatureCounter++;
        CachedDetailsSignature = DetailsSignatureCounter.ToString(CultureInfo.InvariantCulture);
        return CachedDetailsSignature;
    }

    private string BuildSummarySignature()
    {
        var CurrentDescriptor = Descriptor;
        var CurrentReadOnly = IsReadOnly;
        if (ReferenceEquals(LastSigSummaryDescriptor, CurrentDescriptor) &&
            LastSigSummaryReadOnly == CurrentReadOnly)
        {
            return CachedSummarySignature;
        }
        LastSigSummaryDescriptor = CurrentDescriptor;
        LastSigSummaryReadOnly = CurrentReadOnly;
        SummarySignatureCounter++;
        CachedSummarySignature = SummarySignatureCounter.ToString(CultureInfo.InvariantCulture);
        return CachedSummarySignature;
    }

    private string BuildSourceSignature()
    {
        var CurrentRevision = Document.Revision;
        if (LastSigSourceRevision == CurrentRevision)
        {
            return CachedSourceSignature;
        }
        LastSigSourceRevision = CurrentRevision;
        CachedSourceSignature = CurrentRevision.ToString(CultureInfo.InvariantCulture);
        return CachedSourceSignature;
    }

    private string BuildSchemaSignature()
    {
        var CurrentDescriptor = Descriptor;
        if (ReferenceEquals(LastSigSchemaDescriptor, CurrentDescriptor))
        {
            return CachedSchemaSignature;
        }
        LastSigSchemaDescriptor = CurrentDescriptor;
        SchemaSignatureCounter++;
        CachedSchemaSignature = SchemaSignatureCounter.ToString(CultureInfo.InvariantCulture);
        return CachedSchemaSignature;
    }

    private static string BuildDiagnosticsSignature()
    {
        return "empty";
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var CurrentRevision = Document.Revision;
        var CurrentViewRevision = ViewRevision;
        var CurrentAssets = Context.Runtime.Assets;
        var CurrentDescriptor = Descriptor;
        var CurrentReadOnly = IsReadOnly;

        if (LastFingerprintRevision != CurrentRevision ||
            !ReferenceEquals(LastFingerprintAssets, CurrentAssets) ||
            !ReferenceEquals(LastFingerprintDescriptor, CurrentDescriptor))
        {
            CollectionFingerprints.Clear();
            StructureFingerprints.Clear();
            LastFingerprintRevision = CurrentRevision;
            LastFingerprintAssets = CurrentAssets;
            LastFingerprintDescriptor = CurrentDescriptor;
        }

        MountedStructures.Clear();
        MountedCollections.Clear();
        MountedMaps.Clear();

        if (CachedDetailsSnapshot is null || CachedDetailsSnapshotRevision != CurrentRevision)
        {
            CachedDetailsSnapshot = Document.Snapshot;
            CachedDetailsSnapshotRevision = CurrentRevision;
        }
        var Root = CachedDetailsSnapshot;
        var Scroll = new ScrollViewWidget
        {
            Id = "dataAsset-properties",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 40.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var Content = new VerticalStackWidget
        {
            Padding = UiThickness.All(10.0f),
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var Properties = CurrentDescriptor.Properties;
        for (var Index = 0; Index < Properties.Count; Index++)
        {
            var Property = Properties[Index];
            var Value = Root[Property.JsonName];
            Content.AddChild(BuildRootPropertyWidget(Property, Value, Root, 0.0f));
        }

        Scroll.AddChild(Content);
        Host.Root = Scroll;

        LastDetailsSyncedRevision = CurrentRevision;
        LastDetailsSyncedViewRevision = CurrentViewRevision;
        LastDetailsSyncedAssets = CurrentAssets;
        LastDetailsSyncedDescriptor = CurrentDescriptor;
        LastDetailsSyncedReadOnly = CurrentReadOnly;
    }

    private void RebuildSummaryPane(UiHost Host)
    {
        var CurrentDescriptor = Descriptor;
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("dataAssetSummaryScroll");
        var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard(
            "Data Asset",
            IsReadOnly ? "Read-Only" : CurrentDescriptor.TypeId);
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Asset ID",
            Asset.Id,
            "dataAssetSummary-assetId"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Type ID",
            CurrentDescriptor.TypeId,
            "dataAssetSummary-typeId"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Schema",
            CurrentDescriptor.SchemaVersion.ToString(CultureInfo.InvariantCulture),
            "dataAssetSummary-schema"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Runtime Type",
            CurrentDescriptor.RuntimeType.FullName ?? CurrentDescriptor.RuntimeType.Name,
            "dataAssetSummary-runtimeType"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Properties",
            CurrentDescriptor.Properties.Count.ToString(CultureInfo.InvariantCulture),
            "dataAssetSummary-properties"));
        Content.AddChild(Card);
        Host.Root = Scroll;
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    private void RebuildSchemaPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(
            Descriptor.Schema().ToJsonString(PrettyJsonOptions));
    }

    private static void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Array.Empty<AssetDocumentDiagnostic>());
    }

    private UiWidget BuildRootPropertyWidget(
        DataAssetPropertyDescriptor Property,
        JsonNode? Value,
        JsonObject Root,
        float CumulativeLeftInset)
    {
        var RootPath = new[]
        {
            Property.JsonName,
        };
        var HasStructure = TryBuildDataStructureWidget(
            Property.Name,
            Property.PropertyType,
            Value,
            RootPath,
            Root,
            CumulativeLeftInset,
            out var StructureWidget,
            IsReadOnly);
        if (HasStructure && StructureWidget is not null)
        {
            return StructureWidget;
        }
        if (CollectionEditing.ElementType(Property.PropertyType) is not null)
        {
            return BuildCollectionWidget(
                Property.Name,
                Property.PropertyType,
                Value,
                RootPath,
                Root,
                CumulativeLeftInset,
                null,
                IsReadOnly);
        }
        if (MapEditing.ValueType(Property.PropertyType) is not null)
        {
            return BuildMapWidget(
                Property.Name,
                Property.PropertyType,
                Value,
                RootPath,
                Root,
                CumulativeLeftInset,
                IsReadOnly);
        }

        var FieldId = "dataAsset-" + Property.JsonName;
        var ValueAction = Property.PropertyType == typeof(bool)
            ? "editor.data-asset-toggle:" + Property.JsonName
            : "editor.data-asset-field:" + Property.JsonName + ":";
        var ColorAction = "editor.data-asset-color:" + Property.JsonName + ":";
        return BuildValueEditorRow(
            Property.Name,
            FieldId,
            Property.PropertyType,
            Value,
            IsReadOnly,
            CumulativeLeftInset,
            ValueAction,
            Axis => "editor.data-asset-axis:" + Property.JsonName + ":" + Axis.ToString(CultureInfo.InvariantCulture) + ":",
            ColorAction,
            Property.Constraints,
            BuildHint(Property),
            IsTopLevelBoolToggle: Property.PropertyType == typeof(bool),
            NullAsEmptyText: true);
    }

    private UiWidget BuildValueEditorRow(
        string Label,
        string FieldId,
        Type ValueType,
        JsonNode? Value,
        bool ReadOnly,
        float CumulativeLeftInset,
        string ValueAction,
        Func<int, string> AxisAction,
        string ColorAction,
        DataPropertyAttribute? Constraints = null,
        string? Hint = null,
        bool IsTopLevelBoolToggle = false,
        bool NullAsEmptyText = false)
    {
        var EffectiveType = Nullable.GetUnderlyingType(ValueType) ?? ValueType;
        if (EffectiveType == typeof(bool))
        {
            var Checked = Value?.GetValue<bool>() == true;
            var EffectiveAction = ReadOnly || ValueAction.Length == 0
                ? string.Empty
                : (IsTopLevelBoolToggle ? ValueAction : ValueAction + (!Checked ? "true" : "false"));
            var CheckBox = new CheckBoxWidget
            {
                Id = FieldId,
                Checked = Checked,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = EffectiveAction,
                Style = CheckBoxStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            if (!ReadOnly && ValueAction.Length != 0)
            {
                if (IsTopLevelBoolToggle)
                {
                    CheckBox.CheckedChanged += _ =>
                    {
                        TryHandleAction(ValueAction);
                    };
                }
                else
                {
                    CheckBox.CheckedChanged += NextChecked =>
                    {
                        TryHandleAction(ValueAction + (NextChecked ? "true" : "false"));
                    };
                }
            }
            var CheckWrapper = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            CheckWrapper.AddChild(CheckBox);
            return CreateAlignedFieldRow(Label, CheckWrapper, CumulativeLeftInset, Hint);
        }

        if (EffectiveType.IsEnum)
        {
            var EnumNames = Enum.GetNames(EffectiveType);
            var Options = new UiSelectOption[EnumNames.Length];
            for (var Index = 0; Index < EnumNames.Length; Index++)
            {
                Options[Index] = new UiSelectOption(EnumNames[Index], EnumNames[Index]);
            }
            var Select = new SelectWidget
            {
                Id = FieldId,
                SelectedValue = Value?.GetValue<string>() ?? string.Empty,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = ReadOnly ? string.Empty : ValueAction,
                Style = AssetEditorRetainedUi.SelectControlStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            Select.SetOptions(Options);
            if (!ReadOnly && ValueAction.Length != 0)
            {
                Select.SelectionChanged += NextValue =>
                {
                    TryHandleAction(ValueAction + NextValue);
                };
            }
            return CreateAlignedFieldRow(Label, Select, CumulativeLeftInset, Hint);
        }

        if (IsAssetReference(EffectiveType))
        {
            var Options = BuildReferenceSelectOptions(EffectiveType);
            var Select = new SelectWidget
            {
                Id = FieldId,
                SelectedValue = Value?.GetValue<string>() ?? string.Empty,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = ReadOnly ? string.Empty : ValueAction,
                Style = AssetEditorRetainedUi.SelectControlStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            Select.SetOptions(Options);
            if (!ReadOnly && ValueAction.Length != 0)
            {
                Select.SelectionChanged += NextValue =>
                {
                    TryHandleAction(ValueAction + NextValue);
                };
            }
            return CreateAlignedFieldRow(Label, Select, CumulativeLeftInset, Hint);
        }

        var VectorCount = VectorSize(EffectiveType);
        if (VectorCount > 0)
        {
            var Axes = MapEditing.ReadAxes(EffectiveType, Value) ?? ReadAxes(EffectiveType, Value);
            if (Axes is not null)
            {
                var AxisLabels = EffectiveType == typeof(Color)
                    ? "RGBA"
                    : EffectiveType == typeof(Vector2)
                        ? "XY"
                        : EffectiveType == typeof(Vector3)
                            ? "XYZ"
                            : "XYZW";
                var AxisRow = new HorizontalStackWidget
                {
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(RowHeight),
                    },
                };
                for (var Index = 0; Index < Axes.Length; Index++)
                {
                    var AxisLabel = AxisLabels[Index].ToString();
                    var AxisCommitAction = AxisAction(Index);
                    var Cell = new HorizontalStackWidget
                    {
                        Gap = 0.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(1.0f),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    Cell.AddChild(new TextWidget
                    {
                        Text = AxisLabel,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fixed(14.0f),
                            Height = UiAxisSize.Fill(),
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                            BorderColor = AssetEditorRetainedUi.InputBorderColor,
                            BorderThickness = 1.0f,
                            CornerRadius = 2.0f,
                            FontSize = 10.5f,
                            TextColor = ResolveAxisColor(AxisLabel, Index),
                            TextAlignment = UiTextAlignment.Center,
                            VerticalAlignment = UiVerticalAlignment.Center,
                        },
                    });
                    var AxisInput = new TextInputWidget
                    {
                        Id = FieldId + "-" + Index.ToString(CultureInfo.InvariantCulture),
                        Value = UiValueEditors.Format(Axes[Index]),
                        ReadOnly = ReadOnly,
                        Enabled = !ReadOnly,
                        Focusable = !ReadOnly,
                        KeepFocusOnSubmit = true,
                        ActionName = ReadOnly ? string.Empty : AxisCommitAction,
                        Style = CompactAxisInputStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(1.0f),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    if (!ReadOnly && AxisCommitAction.Length != 0)
                    {
                        var BoundAxisAction = AxisCommitAction;
                        AxisInput.TextCommitted += Committed =>
                        {
                            TryHandleAction(BoundAxisAction + Committed);
                        };
                    }
                    Cell.AddChild(AxisInput);
                    AxisRow.AddChild(Cell);
                }

                if (EffectiveType == typeof(Color))
                {
                    var ColorStack = new VerticalStackWidget
                    {
                        Gap = 4.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    ColorStack.AddChild(AxisRow);
                    var Picker = new ColorPickerWidget
                    {
                        Id = FieldId + "-0-picker",
                        Color = ToUiColor(Axes[0], Axes[1], Axes[2], Axes[3]),
                        AllowAlpha = true,
                        Enabled = !ReadOnly,
                        Focusable = !ReadOnly,
                        ActionName = ReadOnly ? string.Empty : ColorAction,
                        Style = ColorPickerStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(RowHeight),
                        },
                    };
                    if (!ReadOnly && ColorAction.Length != 0)
                    {
                        Picker.ColorCommitted += NextColor =>
                        {
                            TryHandleAction(ColorAction + FormatColorArray(NextColor));
                        };
                    }
                    ColorStack.AddChild(Picker);
                    return CreateAlignedFieldRow(Label, ColorStack, CumulativeLeftInset, Hint);
                }

                return CreateAlignedFieldRow(Label, AxisRow, CumulativeLeftInset, Hint);
            }

            var FallbackText = NullAsEmptyText
                ? FormatValue(EffectiveType, Value)
                : (Value?.ToJsonString() ?? "null");
            var MalformedInput = new TextInputWidget
            {
                Id = FieldId,
                Value = FallbackText,
                ReadOnly = true,
                Enabled = false,
                Focusable = false,
                ActionName = string.Empty,
                Style = FieldInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            return CreateAlignedFieldRow(Label, MalformedInput, CumulativeLeftInset,
                "The current serialized value does not expose numeric components");
        }

        if (IsNumber(EffectiveType))
        {
            var NumberText = Value is null
                ? (NullAsEmptyText ? string.Empty : "null")
                : Value.ToJsonString();
            var HasRange = Constraints is not null &&
                !double.IsNaN(Constraints.Minimum) &&
                !double.IsNaN(Constraints.Maximum) &&
                double.IsFinite(Constraints.Minimum) &&
                double.IsFinite(Constraints.Maximum) &&
                Constraints.Minimum < Constraints.Maximum;
            if (HasRange)
            {
                var IsInt = IsInteger(EffectiveType);
                var MinValue = Constraints!.Minimum;
                var MaxValue = Constraints.Maximum;
                var NumericCurrent = ParseSliderValue(NumberText, MinValue, MaxValue);
                var RangeRow = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(RowHeight),
                    },
                };
                var Input = new TextInputWidget
                {
                    Id = FieldId,
                    Value = NumberText,
                    ReadOnly = ReadOnly,
                    Enabled = !ReadOnly,
                    Focusable = !ReadOnly,
                    KeepFocusOnSubmit = true,
                    ActionName = ReadOnly ? string.Empty : ValueAction,
                    Style = FieldInputStyle,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(64.0f),
                        Height = UiAxisSize.Fill(),
                    },
                };
                var Slider = new SliderWidget
                {
                    Id = FieldId + "-range",
                    Min = MinValue,
                    Max = MaxValue,
                    Step = IsInt ? 1.0 : 0.01,
                    Value = NumericCurrent,
                    ShowValueText = false,
                    Enabled = !ReadOnly,
                    Focusable = !ReadOnly,
                    ActionName = ReadOnly ? string.Empty : ValueAction,
                    Style = SliderStyle,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                };
                if (!ReadOnly && ValueAction.Length != 0)
                {
                    Input.TextCommitted += Committed =>
                    {
                        TryHandleAction(ValueAction + Committed);
                    };
                    Slider.ValueChanged += NextValue =>
                    {
                        Input.SetText(FormatSliderValue(NextValue, IsInt));
                    };
                    Slider.ValueCommitted += NextValue =>
                    {
                        TryHandleAction(ValueAction + FormatSliderValue(NextValue, IsInt));
                    };
                }
                RangeRow.AddChild(Input);
                RangeRow.AddChild(Slider);
                return CreateAlignedFieldRow(Label, RangeRow, CumulativeLeftInset, Hint);
            }

            var NumberInput = new TextInputWidget
            {
                Id = FieldId,
                Value = NumberText,
                ReadOnly = ReadOnly,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                KeepFocusOnSubmit = true,
                ActionName = ReadOnly ? string.Empty : ValueAction,
                Style = FieldInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            if (!ReadOnly && ValueAction.Length != 0)
            {
                NumberInput.TextCommitted += Committed =>
                {
                    TryHandleAction(ValueAction + Committed);
                };
            }
            return CreateAlignedFieldRow(Label, NumberInput, CumulativeLeftInset, Hint);
        }

        string TextValue;
        if (EffectiveType == typeof(string) || EffectiveType == typeof(Guid) || EffectiveType == typeof(Uri))
        {
            TextValue = Value?.GetValue<string>() ?? string.Empty;
        }
        else if (Value is null)
        {
            TextValue = NullAsEmptyText ? string.Empty : "null";
        }
        else
        {
            TextValue = FormatValue(EffectiveType, Value);
        }

        var TextInput = new TextInputWidget
        {
            Id = FieldId,
            Value = TextValue,
            ReadOnly = ReadOnly,
            Enabled = !ReadOnly,
            Focusable = !ReadOnly,
            KeepFocusOnSubmit = true,
            ActionName = ReadOnly ? string.Empty : ValueAction,
            Style = FieldInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(RowHeight),
            },
        };
        if (!ReadOnly && ValueAction.Length != 0)
        {
            TextInput.TextCommitted += Committed =>
            {
                TryHandleAction(ValueAction + Committed);
            };
        }
        return CreateAlignedFieldRow(Label, TextInput, CumulativeLeftInset, Hint);
    }

    private HorizontalStackWidget CreateAlignedFieldRow(
        string Label,
        UiWidget Editor,
        float CumulativeLeftInset,
        string? Hint = null)
    {
        var LabelWidth = MathF.Max(60.0f, ValueColumnX - CumulativeLeftInset - LabelGap);
        var Row = new HorizontalStackWidget
        {
            Gap = LabelGap,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Row.AddChild(new TextWidget
        {
            Text = Label ?? string.Empty,
            Tooltip = Hint ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(LabelWidth),
                Height = UiAxisSize.Fixed(RowHeight),
                VerticalAlignment = UiAlignment.Start,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        Row.AddChild(Editor);
        return Row;
    }

    private ButtonWidget CreateSectionToggleButton(
        string Id,
        string Label,
        bool Expanded,
        string FoldAction,
        float InnerLeftInset)
    {
        var ToggleWidth = MathF.Max(80.0f, ValueColumnX - InnerLeftInset - LabelGap);
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label ?? string.Empty,
            ImageAsset = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
            IsExpanded = Expanded,
            Enabled = true,
            Focusable = true,
            ActionName = FoldAction,
            Style = ToggleHeaderButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(ToggleWidth),
                Height = UiAxisSize.Fixed(RowHeight),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                TextAlignment = UiTextAlignment.Left,
            },
        };
        Button.Clicked += () =>
        {
            TryHandleAction(FoldAction);
        };
        return Button;
    }

    private static ButtonWidget CreateCompactButton(
        string Id,
        string Label,
        Action OnClick,
        bool Enabled,
        string ActionName,
        UiInteractiveStyle Style)
    {
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label,
            Enabled = Enabled,
            Focusable = Enabled,
            ActionName = Enabled ? ActionName : string.Empty,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        if (Enabled)
        {
            Button.Clicked += () =>
            {
                OnClick();
            };
        }
        return Button;
    }

    private static TextWidget CreateBadgeText(string Text)
    {
        return new TextWidget
        {
            Text = Text,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = UiThickness.Symmetric(6.0f, 1.0f),
                FontSize = 10.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private static TextWidget CreateMutedNoteText(string Text)
    {
        return new TextWidget
        {
            Text = Text,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private UiSelectOption[] BuildReferenceSelectOptions(Type AssetRefType)
    {
        var ReferenceType = AssetRefType.GetGenericArguments()[0];
        var Options = new List<UiSelectOption>
        {
            new(string.Empty, "None"),
        };
        var Registry = Context.Runtime.Assets;
        if (Registry is not null)
        {
            var Assets = Registry.Assets;
            for (var Index = 0; Index < Assets.Count; Index++)
            {
                var Entry = Assets[Index];
                if (Entry.Exists && EditorAssetReferenceTypes.Matches(Entry.Type, ReferenceType))
                {
                    Options.Add(new UiSelectOption(Entry.Id, Entry.Name));
                }
            }
        }
        return Options.ToArray();
    }

    private static string[] AppendPath(string[] Path, string Segment)
    {
        var Next = new string[Path.Length + 1];
        Array.Copy(Path, Next, Path.Length);
        Next[Path.Length] = Segment;
        return Next;
    }

    private static double ParseSliderValue(string Text, double MinValue, double MaxValue)
    {
        var Parsed = double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var Numeric);
        if (Parsed && double.IsFinite(Numeric))
        {
            return Math.Clamp(Numeric, MinValue, MaxValue);
        }
        return MinValue;
    }

    private static string FormatSliderValue(double Value, bool IsInt)
    {
        if (IsInt)
        {
            return Math.Round(Value).ToString(CultureInfo.InvariantCulture);
        }
        return Value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static UiColor ToUiColor(float Red, float Green, float Blue, float Alpha)
    {
        return new UiColor(
            (byte)Math.Clamp((int)MathF.Round(Red * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Green * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Blue * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Alpha * 255.0f), 0, 255));
    }

    private static string FormatColorArray(UiColor ColorValue)
    {
        return "[" +
            (ColorValue.R / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.G / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.B / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.A / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "]";
    }

    private static UiColor ResolveAxisColor(string AxisLabel, int Index)
    {
        if (AxisLabel == "X" || AxisLabel == "R")
        {
            return AxisRedColor;
        }
        if (AxisLabel == "Y" || AxisLabel == "G")
        {
            return AxisGreenColor;
        }
        if (AxisLabel == "Z" || AxisLabel == "B")
        {
            return AxisBlueColor;
        }
        if (AxisLabel == "W" || AxisLabel == "A")
        {
            return AxisAlphaColor;
        }
        return Index switch
        {
            0 => AxisRedColor,
            1 => AxisGreenColor,
            2 => AxisBlueColor,
            3 => AxisAlphaColor,
            _ => AssetEditorRetainedUi.TextMutedColor,
        };
    }

    private static UiInteractiveStyle CreateCompactButtonStyle(
        UiColor NormalBg,
        UiColor NormalBorder,
        UiColor NormalText,
        UiColor HoverBg,
        UiColor HoverBorder,
        UiColor PressedBg)
    {
        return new UiInteractiveStyle
        {
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(NormalBg),
                BorderColor = NormalBorder,
                TextColor = NormalText,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(HoverBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(PressedBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Disabled = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
                BorderColor = AssetEditorRetainedUi.BorderColor,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
            },
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            FontSize = 10.5f,
            Padding = UiThickness.Symmetric(7.0f, 2.0f),
            TransitionSeconds = 0.05f,
        };
    }

    private void Validate(JsonObject Root)
    {
        var Registry = Context.Runtime.Assets ?? throw new InvalidOperationException(
            "Asset registry is unavailable");
        _ = DataAssetSerializer.Parse(Root.ToJsonString(), Asset.Id, Descriptor, Registry);
    }

    private void SetField(string JsonName, string Value)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName);
        if (Property is null)
        {
            Context.SetStatus($"Unknown data asset property: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-field", Root =>
        {
            Root[JsonName] = ParseValue(Property.PropertyType, Value);
        }, out var Message);
        if (!Changed)
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            BumpViewRevision();
        }
    }

    private void SetAxis(string JsonName, int Axis, string Value)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName && VectorSize(Property.PropertyType) > 0);
        if (Property is null)
        {
            Context.SetStatus($"Data asset property is not a vector: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-axis", Root =>
        {
            var Current = Root[JsonName];
            var Count = VectorSize(Property.PropertyType);
            var Values = ReadAxes(Property.PropertyType, Current);
            if (Axis < 0 || Axis >= Count || Values is null)
            {
                throw new InvalidDataException($"Invalid vector axis {Axis} for {JsonName}");
            }
            var Number = float.Parse(Value, NumberStyles.Float,
                CultureInfo.InvariantCulture);
            if (!float.IsFinite(Number))
            {
                throw new InvalidDataException("Vector value must be finite");
            }
            var ArrayValue = Current as JsonArray;
            if (ArrayValue is not null)
            {
                ArrayValue[Axis] = Number;
            }
            else
            {
                var Axes = Property.PropertyType == typeof(Color) ? "rgba" : "xyzw";
                Current!.AsObject()[Axes[Axis].ToString()] = Number;
            }
        }, out var Message);
        if (!Changed)
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            BumpViewRevision();
        }
    }

    private void Toggle(string JsonName)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName && Property.PropertyType == typeof(bool));
        if (Property is null)
        {
            Context.SetStatus($"Data asset property is not boolean: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-toggle", Root =>
        {
            Root[JsonName] = !(Root[JsonName]?.GetValue<bool>() ?? false);
        }, out var Message);
        if (!Changed)
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            BumpViewRevision();
        }
    }

    private static JsonNode? ParseValue(Type Type, string Value)
    {
        if (Type == typeof(string) || Type.IsEnum || IsAssetReference(Type))
        {
            return Value.Length == 0 && IsAssetReference(Type) ? null : Value;
        }
        if (Type == typeof(bool))
        {
            return bool.Parse(Value);
        }
        if (Type == typeof(byte) || Type == typeof(short) || Type == typeof(int) ||
            Type == typeof(long) || Type == typeof(ushort) || Type == typeof(uint) ||
            Type == typeof(ulong))
        {
            return JsonNode.Parse(Value) ?? throw new InvalidDataException(
                "Integer value is required");
        }
        if (Type == typeof(float) || Type == typeof(double) || Type == typeof(decimal))
        {
            _ = double.Parse(Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return JsonNode.Parse(Value) ?? throw new InvalidDataException(
                "Numeric value is required");
        }

        return JsonNode.Parse(Value) ?? throw new InvalidDataException(
            "A JSON value is required");
    }

    private sealed class DataAssetPropertyTreeSource : IPropertyTreeDataSource
    {
        private readonly DataAssetEditorInstance Owner;
        private readonly string CachedSourceId;
        private JsonObject? ActiveRoot;

        public DataAssetPropertyTreeSource(DataAssetEditorInstance Owner, string AssetId, long InstanceId)
        {
            this.Owner = Owner;
            CachedSourceId = "dataAsset:" + AssetId + ":" + InstanceId.ToString(CultureInfo.InvariantCulture);
        }

        public string SourceId
        {
            get
            {
                return CachedSourceId;
            }
        }

        public ulong Revision
        {
            get
            {
                return Owner.Document.Revision;
            }
        }

        public bool IsReadOnly
        {
            get
            {
                return Owner.IsReadOnly;
            }
        }

        public object? SchemaStamp
        {
            get
            {
                return Owner.Descriptor;
            }
        }

        public object? AssetStamp
        {
            get
            {
                return Owner.Context.Runtime.Assets;
            }
        }

        public string ViewStamp
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerPrefix
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerSuffix
        {
            get
            {
                return string.Empty;
            }
        }

        public void OnRebuildStarting()
        {
            ActiveRoot = Owner.Document.Snapshot;
        }

        public IReadOnlyList<PropertyNodeDescriptor> GetRootProperties()
        {
            var Root = ActiveRoot ?? Owner.Document.Snapshot;
            var Properties = Owner.Descriptor.Properties;
            var Nodes = new List<PropertyNodeDescriptor>(Properties.Count);
            for (var Index = 0; Index < Properties.Count; Index++)
            {
                var Property = Properties[Index];
                var Value = Root[Property.JsonName];
                var Kind = ClassifyKind(Property.PropertyType, Value);
                var PropertyPath = new[]
                {
                    Property.JsonName,
                };
                var ElementId = Kind switch
                {
                    PropertyNodeKind.Struct => StructureId(PropertyPath),
                    PropertyNodeKind.Collection => "dataAsset-collection-" + Uri.EscapeDataString(PathJson(PropertyPath).ToJsonString()),
                    PropertyNodeKind.Map => "dataAsset-map-" + Uri.EscapeDataString(
                        MapEditing.ViewKey(Owner.Asset.Id, PropertyPath)),
                    _ => "dataAsset-" + Property.JsonName,
                };
                var Constraints = Property.Constraints;
                double? Minimum = Constraints is not null && !double.IsNaN(Constraints.Minimum)
                    ? Constraints.Minimum
                    : null;
                double? Maximum = Constraints is not null && !double.IsNaN(Constraints.Maximum)
                    ? Constraints.Maximum
                    : null;
                var Attributes = Property.Property.GetCustomAttributes(true).OfType<Attribute>().ToArray();
                Nodes.Add(new PropertyNodeDescriptor(
                    CachedSourceId,
                    Property.JsonName,
                    Property.JsonName,
                    Property.Name,
                    Property.PropertyType,
                    Kind,
                    ElementId,
                    Value,
                    Owner.IsReadOnly,
                    Description: BuildHint(Property),
                    Minimum: Minimum,
                    Maximum: Maximum,
                    Attributes: Attributes,
                    Tag: Property));
            }
            return Nodes;
        }

        public string RenderDefaultNode(PropertyNodeDescriptor Node)
        {
            return string.Empty;
        }

        public bool TryHandleDefaultAction(string Action)
        {
            return Owner.TryHandleBuiltInAction(Action);
        }

        private static PropertyNodeKind ClassifyKind(Type PropertyType, JsonNode? Value)
        {
            if (DataAssetStructs.Members(PropertyType).Count > 0 && Value is JsonObject)
            {
                return PropertyNodeKind.Struct;
            }
            if (CollectionEditing.ElementType(PropertyType) is not null)
            {
                return PropertyNodeKind.Collection;
            }
            if (MapEditing.ValueType(PropertyType) is not null)
            {
                return PropertyNodeKind.Map;
            }
            if (PropertyType == typeof(bool))
            {
                return PropertyNodeKind.Boolean;
            }
            if (PropertyType.IsEnum)
            {
                return PropertyNodeKind.Enum;
            }
            if (IsAssetReference(PropertyType))
            {
                return PropertyNodeKind.AssetReference;
            }
            if (PropertyType == typeof(Color))
            {
                return PropertyNodeKind.Color;
            }
            if (VectorSize(PropertyType) > 0)
            {
                return PropertyNodeKind.Vector;
            }
            if (IsNumber(PropertyType))
            {
                return PropertyNodeKind.Number;
            }
            if (PropertyType == typeof(string))
            {
                return PropertyNodeKind.String;
            }
            return PropertyNodeKind.Custom;
        }
    }

    private static string FormatValue(Type Type, JsonNode? Value)
    {
        if (Value is null)
        {
            return string.Empty;
        }
        if (Type == typeof(string) || Type.IsEnum || IsAssetReference(Type))
        {
            return Value.GetValue<string>();
        }
        if (Type.IsArray || Value is JsonObject || DataAssetSchema.TryMapValue(Type, out _))
        {
            return Value.ToJsonString(PrettyJsonOptions);
        }
        return Value.ToJsonString();
    }

    private static string BuildHint(DataAssetPropertyDescriptor Property)
    {
        var Parts = new List<string>
        {
            Property.PropertyType.Name,
        };
        if (Property.PropertyType.IsEnum)
        {
            Parts.Add(string.Join(", ", Enum.GetNames(Property.PropertyType)));
        }
        var Constraints = Property.Constraints;
        if (Constraints is not null)
        {
            if (Constraints.Required)
            {
                Parts.Add("required");
            }
            if (!double.IsNaN(Constraints.Minimum))
            {
                Parts.Add("min " + Constraints.Minimum.ToString(CultureInfo.InvariantCulture));
            }
            if (!double.IsNaN(Constraints.Maximum))
            {
                Parts.Add("max " + Constraints.Maximum.ToString(CultureInfo.InvariantCulture));
            }
        }
        if (IsAssetReference(Property.PropertyType))
        {
            Parts.Add("asset reference");
        }
        return string.Join(" · ", Parts);
    }

    private static bool IsNumber(Type Type)
    {
        return Type == typeof(byte) ||
            Type == typeof(short) || Type == typeof(int) || Type == typeof(long) ||
            Type == typeof(ushort) || Type == typeof(uint) || Type == typeof(ulong) ||
            Type == typeof(float) || Type == typeof(double) || Type == typeof(decimal);
    }

    private static bool IsInteger(Type Type)
    {
        return Type == typeof(byte) ||
            Type == typeof(short) || Type == typeof(int) || Type == typeof(long) ||
            Type == typeof(ushort) || Type == typeof(uint) || Type == typeof(ulong);
    }

    private static int VectorSize(Type Type)
    {
        return Type == typeof(Vector2) ? 2 :
            Type == typeof(Vector3) ? 3 : Type == typeof(Vector4) ||
            Type == typeof(Quaternion) || Type == typeof(Color) ? 4 : 0;
    }

    private static float[]? ReadAxes(Type Type, JsonNode? Value)
    {
        var Count = VectorSize(Type);
        if (Count == 0)
        {
            return null;
        }
        var ArrayValue = Value as JsonArray;
        if (ArrayValue is not null && ArrayValue.Count == Count)
        {
            return ArrayValue.Select(Node => Node!.Deserialize<float>()).ToArray();
        }
        var Axes = Type == typeof(Color) ? "rgba" : "xyzw";
        var ObjectValue = Value as JsonObject;
        if (ObjectValue is not null && Enumerable.Range(0, Count).All(Index => ObjectValue[Axes[Index].ToString()] is JsonValue))
        {
            return Enumerable.Range(0, Count).Select(Index => ObjectValue[Axes[Index].ToString()]!.Deserialize<float>()).ToArray();
        }
        return null;
    }

    private static bool IsAssetReference(Type Type)
    {
        return Type.IsGenericType &&
            Type.GetGenericTypeDefinition() == typeof(AssetRef<>);
    }
}
