using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Structured retained UI screen/component editor (.sui schemaVersion 2).
/// Supports Design canvas manipulation, live Sample Preview, schema-driven Bindings/Commands,
/// style presets from .suistyle, encapsulated WidgetUse references, Undo/Redo and atomic Save.</summary>
internal sealed partial class UiAssetEditorInstance : IAssetEditorInstance
{
    private static readonly string[] BuiltinContainerTypes =
    [
        "Canvas",
        "HorizontalStack",
        "VerticalStack",
        "WrapStack",
        "UniformGrid",
        "Overlay",
        "ScrollView",
        "SplitPanel",
    ];

    private static readonly string[] BuiltinControlTypes =
    [
        "Panel",
        "Text",
        "Image",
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
    ];

    private static readonly string[] BuiltinCompositionTypes =
    [
        "Slot",
        "WidgetUse",
        "If",
        "Repeat",
    ];

    private readonly EditorAssetOpenContext Context;
    private readonly TextAssetAuthoringDocument Document;
    private readonly string SlotId;
    private readonly UiHost CanvasHost;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private UiDocumentAsset? CurrentDocument;
    private UiScreenInstance? ActiveScreenInstance;
    private string SelectedNodeId = string.Empty;
    private string Mode = "Design";
    private string ActiveSampleName = string.Empty;
    private float PreviewWidth = 1280.0f;
    private float PreviewHeight = 720.0f;
    private bool PreviewSizeInitialized;
    private bool AutoFit = true;
    private float Zoom = 1.0f;
    private float PanX = 24.0f;
    private float PanY = 24.0f;
    private float PanOffsetX;
    private float PanOffsetY;
    private string TreeSearch = string.Empty;
    private readonly HashSet<string> CollapsedTreeNodes = new(StringComparer.Ordinal);
    private int TreeStateRevision = 1;
    private string PaletteSearch = string.Empty;
    private readonly HashSet<string> CollapsedPaletteCategories = new(StringComparer.Ordinal);
    private int PaletteStateRevision = 1;
    private string LastCanvasSignature = string.Empty;
    private readonly List<AssetDocumentDiagnostic> LiveDiagnostics = new();

    public UiAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new TextAssetAuthoringDocument(Context.Asset, Context.Path, ValidateDocumentSource);
        SlotId = "ui-editor:" + Context.EditorRootId;
        CanvasHost = new UiHost(Context.EditorRootId, SlotId);
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Context.Runtime.Assets, UriOrPath);
        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "ui-editor", HandleAfterRetainedInput);
        RetainedPanes.RegisterPane("elements", GetElementsSignature, RebuildElementsPane, 300.0f, 420.0f);
        RetainedPanes.RegisterPane("controls", GetControlsSignature, RebuildControlsPane, 300.0f, 360.0f);
        RetainedPanes.RegisterPane("inspector", GetInspectorSignature, RebuildInspectorPane, 360.0f, 640.0f);
        RetainedPanes.RegisterPane("diagnostics", GetDiagnosticsSignature, RebuildDiagnosticsPane, 600.0f, 220.0f);
        RetainedPanes.RegisterPane("source", GetSourceSignature, RebuildSourcePane, 600.0f, 260.0f);
        Context.Runtime.NativeCanvases.Register(
            SlotId,
            CanvasHost,
            HandleCanvasPointer,
            HandleCanvasKey,
            AfterInputFlush: () =>
            {
                if (ActiveScreenInstance is not null)
                {
                    ActiveScreenInstance.Session.FlushDirty();
                }
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                UpdateCanvas(0.0f);
            });
        SyncFromDocument();
        Commands = BuildCommandDefinitions();
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        if (string.Equals(PaneId, "design", StringComparison.Ordinal))
        {
            SyncDesignChromeIfNeeded(false);
            return CanvasHost;
        }
        return RetainedPanes.GetHost(PaneId);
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
            return "ui-editor";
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
            return "design";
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
        new("design", "Design", false),
        new("elements", "Widget Tree"),
        new("controls", "Palette"),
        new("inspector", "Inspector"),
        new("diagnostics", "Diagnostics"),
        new("source", "Source"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "ui.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.23f,
                    First = new DockNodeState
                    {
                        NodeId = "ui.left",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Vertical,
                        Ratio = 0.45f,
                        First = AssetEditorInstanceUtilities.Tabs("ui.palette", "ui.palette.tabs", "controls"),
                        Second = AssetEditorInstanceUtilities.Tabs("ui.tree", "ui.tree.tabs", "elements"),
                    },
                    Second = new DockNodeState
                    {
                        NodeId = "ui.right",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Horizontal,
                        Ratio = 0.66f,
                        First = new DockNodeState
                        {
                            NodeId = "ui.center",
                            Kind = DockNodeKind.Split,
                            Orientation = DockSplitOrientation.Vertical,
                            Ratio = 0.76f,
                            First = AssetEditorInstanceUtilities.Tabs("ui.design", "ui.design.tabs", "design"),
                            Second = AssetEditorInstanceUtilities.Tabs("ui.bottom", "ui.bottom.tabs", "diagnostics", "source"),
                        },
                        Second = AssetEditorInstanceUtilities.Tabs("ui.inspector", "ui.inspector.tabs", "inspector"),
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
        if (CommandId == "undo")
        {
            return !IsReadOnly && Document.CanUndo;
        }
        if (CommandId == "redo")
        {
            return !IsReadOnly && Document.CanRedo;
        }
        if (CommandId == "toggle-mode" || CommandId == "zoom-reset")
        {
            return true;
        }
        if (IsReadOnly || CurrentDocument is null)
        {
            return false;
        }
        if (CommandId == "duplicate" || CommandId == "delete" || CommandId == "move-up" || CommandId == "move-down")
        {
            return !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal);
        }
        if (CommandId.StartsWith("add-", StringComparison.Ordinal))
        {
            return true;
        }
        return false;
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
        if (CommandId == "toggle-mode")
        {
            Mode = string.Equals(Mode, "Design", StringComparison.Ordinal) ? "Preview" : "Design";
            RebuildCanvas(Force: true);
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return;
        }
        if (CommandId == "zoom-reset")
        {
            Zoom = 1.0f;
            PanX = 24.0f;
            PanY = 24.0f;
            PanOffsetX = 0.0f;
            PanOffsetY = 0.0f;
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return;
        }
        if (IsReadOnly || CurrentDocument is null)
        {
            return;
        }

        if (CommandId == "delete")
        {
            DeleteSelectedNode();
            return;
        }
        if (CommandId == "duplicate")
        {
            DuplicateSelectedNode();
            return;
        }
        if (CommandId == "move-up" || CommandId == "move-down")
        {
            MoveSelectedNode(CommandId == "move-up" ? -1 : 1);
            return;
        }
        if (CommandId.StartsWith("add-", StringComparison.Ordinal))
        {
            var RawType = CommandId["add-".Length..];
            AddWidgetNode(RawType, null);
        }
    }

    public bool TryHandleAction(string Action)
    {
        if (Action.StartsWith("editor.ui-mode:", StringComparison.Ordinal))
        {
            var NextMode = Action["editor.ui-mode:".Length..];
            if (NextMode is "Design" or "Preview")
            {
                Mode = NextMode;
                RebuildCanvas(Force: true);
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
            }
            return true;
        }
        if (Action.StartsWith("editor.ui-sample:", StringComparison.Ordinal))
        {
            ActiveSampleName = Uri.UnescapeDataString(Action["editor.ui-sample:".Length..]);
            RebuildCanvas(Force: true);
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-zoom:", StringComparison.Ordinal))
        {
            var Arg = Action["editor.ui-zoom:".Length..];
            if (Arg == "in")
            {
                Zoom = Math.Clamp(Zoom * 1.15f, 0.25f, 4.0f);
            }
            else if (Arg == "out")
            {
                Zoom = Math.Clamp(Zoom / 1.15f, 0.25f, 4.0f);
            }
            else if (Arg == "reset")
            {
                Zoom = 1.0f;
                PanX = 24.0f;
                PanY = 24.0f;
                PanOffsetX = 0.0f;
                PanOffsetY = 0.0f;
            }
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action == "editor.ui-fit")
        {
            AutoFit = true;
            Zoom = 1.0f;
            PanOffsetX = 0.0f;
            PanOffsetY = 0.0f;
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action == "editor.ui-actual-size")
        {
            AutoFit = false;
            Zoom = 1.0f;
            PanX = 24.0f;
            PanY = 24.0f;
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-preview-size:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.ui-preview-size:".Length..].Split(':', 2);
            float NextW;
            float NextH;
            if (Parts.Length == 2 &&
                float.TryParse(Parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out NextW) &&
                float.TryParse(Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out NextH) &&
                float.IsFinite(NextW) && float.IsFinite(NextH))
            {
                PreviewWidth = Math.Clamp(MathF.Round(NextW), 100.0f, 8192.0f);
                PreviewHeight = Math.Clamp(MathF.Round(NextH), 100.0f, 8192.0f);
                PreviewSizeInitialized = true;
                SyncArtboardParameters();
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
            }
            return true;
        }
        if (Action.StartsWith("editor.ui-preview:", StringComparison.Ordinal))
        {
            var Parts = Action["editor.ui-preview:".Length..].Split(':', 2);
            float ParsedSize;
            if (Parts.Length == 2 &&
                float.TryParse(Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedSize) &&
                float.IsFinite(ParsedSize))
            {
                var Clamped = Math.Clamp(MathF.Round(ParsedSize), 100.0f, 8192.0f);
                if (Parts[0] == "width")
                {
                    PreviewWidth = Clamped;
                    PreviewSizeInitialized = true;
                }
                else if (Parts[0] == "height")
                {
                    PreviewHeight = Clamped;
                    PreviewSizeInitialized = true;
                }
                SyncArtboardParameters();
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
            }
            return true;
        }
        if (Action.StartsWith("editor.ui-tree-search:", StringComparison.Ordinal))
        {
            TreeSearch = Action["editor.ui-tree-search:".Length..].Trim();
            TreeStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-tree-toggle:", StringComparison.Ordinal))
        {
            var TargetId = Uri.UnescapeDataString(Action["editor.ui-tree-toggle:".Length..]);
            if (!CollapsedTreeNodes.Remove(TargetId))
            {
                CollapsedTreeNodes.Add(TargetId);
            }
            TreeStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action == "editor.ui-tree-expand")
        {
            CollapsedTreeNodes.Clear();
            TreeStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action == "editor.ui-tree-collapse")
        {
            CollapsedTreeNodes.Clear();
            if (CurrentDocument is not null)
            {
                foreach (var Descendant in CurrentDocument.DescendantsAndSelf())
                {
                    if (!string.Equals(Descendant.Type, "WidgetUse", StringComparison.Ordinal) && Descendant.Children.Count > 0)
                    {
                        CollapsedTreeNodes.Add(Descendant.Id);
                    }
                }
            }
            TreeStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-select:", StringComparison.Ordinal))
        {
            SelectedNodeId = Uri.UnescapeDataString(Action["editor.ui-select:".Length..]);
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-palette-search:", StringComparison.Ordinal))
        {
            PaletteSearch = Action["editor.ui-palette-search:".Length..].Trim();
            PaletteStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-palette-toggle:", StringComparison.Ordinal) ||
            Action.StartsWith("editor.ui-palette-cat:", StringComparison.Ordinal))
        {
            var PrefixLen = Action.StartsWith("editor.ui-palette-toggle:", StringComparison.Ordinal)
                ? "editor.ui-palette-toggle:".Length
                : "editor.ui-palette-cat:".Length;
            var CategoryKey = Uri.UnescapeDataString(Action[PrefixLen..]);
            if (!CollapsedPaletteCategories.Remove(CategoryKey))
            {
                CollapsedPaletteCategories.Add(CategoryKey);
            }
            PaletteStateRevision++;
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }
        if (Action.StartsWith("editor.ui-open-ref:", StringComparison.Ordinal))
        {
            var TargetAssetId = Uri.UnescapeDataString(Action["editor.ui-open-ref:".Length..]);
            if (!string.IsNullOrWhiteSpace(TargetAssetId))
            {
                Context.Runtime.OpenAsset(TargetAssetId);
            }
            return true;
        }

        if (CurrentDocument is not null &&
            (string.Equals(Action, "editor.ui-anim:stopAll", StringComparison.Ordinal) ||
             Action.StartsWith("editor.ui-anim:play:", StringComparison.Ordinal)))
        {
            var HandledAnim = HandleInspectorAction(Action);
            if (HandledAnim)
            {
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
            }
            return HandledAnim;
        }

        if (IsReadOnly || CurrentDocument is null)
        {
            return false;
        }

        if (Action.StartsWith("editor.ui-add-ref:", StringComparison.Ordinal))
        {
            var TargetAssetId = Uri.UnescapeDataString(Action["editor.ui-add-ref:".Length..]);
            AddWidgetUseNode(TargetAssetId);
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }

        if (Action.StartsWith("editor.ui-add:", StringComparison.Ordinal))
        {
            var Payload = Action["editor.ui-add:".Length..];
            var Sep = Payload.IndexOf(':');
            if (Sep > 0)
            {
                AddWidgetNode(Payload[..Sep], Uri.UnescapeDataString(Payload[(Sep + 1)..]));
            }
            else
            {
                AddWidgetNode(Payload, null);
            }
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }

        if (HandleInspectorAction(Action))
        {
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            return true;
        }

        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        if (string.Equals(PaneId, "design", StringComparison.Ordinal))
        {
            return BuildDesignViewportMarkup();
        }
        return RetainedPanes.BuildViewportMarkup(PaneId);
    }

    private void HandleAfterRetainedInput()
    {
        SyncDesignChromeIfNeeded(false);
        SyncArtboardParameters();
        RebuildCanvas();
    }

    private string GetDiagnosticsSignature()
    {
        var AllDiags = GetCombinedDiagnostics();
        var Builder = new StringBuilder();
        Builder.Append(Document.Revision).Append('|').Append(AllDiags.Count);
        for (var Index = 0; Index < AllDiags.Count; Index++)
        {
            var Item = AllDiags[Index];
            Builder.Append('|').Append(Item.Severity).Append(':').Append(Item.Code).Append(':').Append(Item.Message);
        }
        return Builder.ToString();
    }

    private void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(GetCombinedDiagnostics());
    }

    private string GetSourceSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture);
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    public void Save()
    {
        Document.Save();
        SyncFromDocument();
    }

    public void Update(float DeltaSeconds)
    {
        UpdateCanvas(DeltaSeconds);
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        var AllDiags = GetCombinedDiagnostics();
        var NodeCount = CurrentDocument is null ? 0 : CurrentDocument.DescendantsAndSelf().Count();
        var Selected = FindSelectedNode();
        return new JsonObject
        {
            ["schemaVersion"] = 2,
            ["editorId"] = EditorId,
            ["assetId"] = Asset.Id,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["mode"] = Mode,
            ["selectedNodeId"] = Selected?.Id,
            ["selectedNodeType"] = Selected?.Type,
            ["viewModelContract"] = CurrentDocument?.ViewModelContract,
            ["controller"] = CurrentDocument?.Controller,
            ["activeSample"] = ActiveSampleName,
            ["nodeCount"] = NodeCount,
            ["diagnosticCount"] = AllDiags.Count,
            ["zoom"] = Zoom,
            ["panX"] = PanX,
            ["panY"] = PanY,
            ["previewWidth"] = PreviewWidth,
            ["previewHeight"] = PreviewHeight,
            ["autoFit"] = AutoFit,
            ["canvasSlotId"] = SlotId,
        };
    }

    public void Dispose()
    {
        RetainedPanes.Dispose();
        ActiveScreenInstance?.Dispose();
        ActiveScreenInstance = null;
        CanvasHost.ClearNativeSubmission();
        Context.Runtime.NativeCanvases.Unregister(SlotId);
    }

    private AssetEditorCommandDefinition[] BuildCommandDefinitions()
    {
        var List = new List<AssetEditorCommandDefinition>
        {
            new("undo", "Undo", "Edit", 100, "reset", true),
            new("redo", "Redo", "Edit", 110, "reset", true),
            new("duplicate", "Duplicate Widget", "Widgets", 200, null, true),
            new("delete", "Delete Widget", "Widgets", 210, null, true),
            new("move-up", "Move Earlier", "Widgets", 220),
            new("move-down", "Move Later", "Widgets", 230),
            new("toggle-mode", "Toggle Design / Preview", "View", 300, null, true),
            new("zoom-reset", "Reset Canvas Zoom", "View", 310),
        };
        var Order = 400;
        foreach (var TypeName in BuiltinContainerTypes.Concat(BuiltinControlTypes).Concat(BuiltinCompositionTypes))
        {
            List.Add(new AssetEditorCommandDefinition("add-" + TypeName, "Add " + TypeName, "Widgets", Order));
            Order += 5;
        }
        return List.ToArray();
    }

    private void SyncFromDocument()
    {
        try
        {
            CurrentDocument = UiDocumentAsset.Parse(Document.Source, Context.Path);
            if (!PreviewSizeInitialized)
            {
                PreviewWidth = MathF.Max(100.0f, CurrentDocument.ReferenceSize.Width);
                PreviewHeight = MathF.Max(100.0f, CurrentDocument.ReferenceSize.Height);
                PreviewSizeInitialized = true;
            }
            if (FindNodeById(CurrentDocument.Root, SelectedNodeId) is null)
            {
                SelectedNodeId = CurrentDocument.Root.Id;
            }
            if (!string.IsNullOrEmpty(ActiveSampleName) && !CurrentDocument.DesignSamples.ContainsKey(ActiveSampleName))
            {
                ActiveSampleName = CurrentDocument.DesignSamples.Keys.FirstOrDefault() ?? string.Empty;
            }
            else if (string.IsNullOrEmpty(ActiveSampleName) && CurrentDocument.DesignSamples.Count > 0)
            {
                ActiveSampleName = CurrentDocument.DesignSamples.Keys.First();
            }
        }
        catch
        {
            CurrentDocument = null;
        }
        RebuildCanvas(Force: true);
        SyncDesignChromeIfNeeded(Force: true);
        RetainedPanes.SyncAll();
    }

    private void CommitDocument(UiDocumentAsset NextDoc, string? NextSelectionId = null)
    {
        var Parsed = UiDocumentAsset.Parse(NextDoc.Serialize(), Context.Path);
        if (NextSelectionId is not null)
        {
            SelectedNodeId = NextSelectionId;
        }
        if (Document.Replace(Parsed.Serialize() + Environment.NewLine))
        {
            SyncFromDocument();
        }
    }

    private UiWidgetNode? FindSelectedNode()
    {
        if (CurrentDocument is null)
        {
            return null;
        }
        return FindNodeById(CurrentDocument.Root, SelectedNodeId) ?? CurrentDocument.Root;
    }

    private static UiWidgetNode? FindNodeById(UiWidgetNode Node, string? NodeId)
    {
        if (string.IsNullOrEmpty(NodeId))
        {
            return null;
        }
        if (string.Equals(Node.Id, NodeId, StringComparison.Ordinal))
        {
            return Node;
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            var Hit = FindNodeById(Node.Children[Index], NodeId);
            if (Hit is not null)
            {
                return Hit;
            }
        }
        return null;
    }

    private static UiWidgetNode? FindParentNode(UiWidgetNode Root, string TargetId)
    {
        for (var Index = 0; Index < Root.Children.Count; Index++)
        {
            var Child = Root.Children[Index];
            if (string.Equals(Child.Id, TargetId, StringComparison.Ordinal))
            {
                return Root;
            }
            var Deeper = FindParentNode(Child, TargetId);
            if (Deeper is not null)
            {
                return Deeper;
            }
        }
        return null;
    }

    private IReadOnlyList<AssetDocumentDiagnostic> GetCombinedDiagnostics()
    {
        var Merged = new List<AssetDocumentDiagnostic>(Document.Diagnostics);
        var ExistingCodes = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < Document.Diagnostics.Count; Index++)
        {
            ExistingCodes.Add(Document.Diagnostics[Index].Code);
        }
        for (var Index = 0; Index < LiveDiagnostics.Count; Index++)
        {
            var Item = LiveDiagnostics[Index];
            if (IsStaticOverlappingDiagnosticCode(Item.Code) && ExistingCodes.Contains(Item.Code))
            {
                continue;
            }
            Merged.Add(Item);
        }
        return Merged;
    }

    private static bool IsStaticOverlappingDiagnosticCode(string Code)
    {
        return Code is "SEUI_CONTROLLER_MISSING" or
            "SEUI_BIND_WIDGET_MISSING" or
            "SEUI_BIND_WIDGET_TYPE" or
            "SEUI_BIND_CONTROLLER_MISSING" or
            "SEUI_BIND_CONTROLLER_TYPE" or
            "SEUI_BIND_ANIMATION_MISSING" or
            "SEUI_ANIMATION_TARGET_MISSING" or
            "SEUI_BEHAVIOR_MISSING";
    }

    private IReadOnlyList<AssetDocumentDiagnostic> ValidateDocumentSource(string Source)
    {
        var List = new List<AssetDocumentDiagnostic>();
        try
        {
            var Doc = UiDocumentAsset.Parse(Source, Context.Path);
            var Assets = Context.Runtime.Assets;
            if (Assets is not null)
            {
                if (!string.IsNullOrWhiteSpace(Doc.Theme))
                {
                    var ThemeDesc = Assets.Find(Doc.Theme);
                    if (ThemeDesc is null || !ThemeDesc.Exists ||
                        !string.Equals(ThemeDesc.Type, "UiTheme", StringComparison.OrdinalIgnoreCase))
                    {
                        List.Add(new AssetDocumentDiagnostic("warning", "SEUI_THEME_MISSING", $"Theme '{Doc.Theme}' not found"));
                    }
                }
                foreach (var StyleUri in Doc.Styles)
                {
                    var StyleDesc = Assets.Find(StyleUri);
                    if (StyleDesc is null || !StyleDesc.Exists ||
                        !string.Equals(StyleDesc.Type, "UiStyle", StringComparison.OrdinalIgnoreCase))
                    {
                        List.Add(new AssetDocumentDiagnostic("warning", "SEUI_STYLE_ASSET_MISSING", $"Style asset '{StyleUri}' not found"));
                    }
                }
                foreach (var Node in Doc.DescendantsAndSelf())
                {
                    if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
                    {
                        var CompUri = Node.Props.ComponentAsset;
                        var CompDesc = string.IsNullOrWhiteSpace(CompUri) ? null : Assets.Find(CompUri);
                        if (CompDesc is null || !CompDesc.Exists ||
                            !string.Equals(CompDesc.Type, "UiDocument", StringComparison.OrdinalIgnoreCase))
                        {
                            List.Add(new AssetDocumentDiagnostic("error", "SEUI_COMPONENT_MISSING", $"WidgetUse '{Node.Id}' missing valid UiDocument '{CompUri}'"));
                        }
                    }
                    if (string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal))
                    {
                        var CustomType = Node.Props.CustomWidgetType ?? string.Empty;
                        UiWidget? Probe;
                        if (string.IsNullOrWhiteSpace(CustomType) || !UiCustomWidgetRegistry.TryCreate(CustomType, out Probe))
                        {
                            List.Add(new AssetDocumentDiagnostic("warning", "SEUI_CUSTOM_WIDGET_MISSING", $"CustomWidget '{Node.Id}' type '{CustomType}' is not currently loaded"));
                        }
                    }
                    for (var BIndex = 0; BIndex < Node.Behaviors.Count; BIndex++)
                    {
                        var BehaviorType = Node.Behaviors[BIndex].TypeId;
                        UiBehaviorMetadata? BehaviorMeta = null;
                        if (!UiBehaviorRegistry.TryGetMetadata(BehaviorType, out BehaviorMeta) || BehaviorMeta is null)
                        {
                            List.Add(new AssetDocumentDiagnostic("warning", "SEUI_BEHAVIOR_MISSING", $"Widget '{Node.Id}' behavior '{BehaviorType}' is not currently loaded"));
                        }
                    }
                }
            }
            else
            {
                foreach (var Node in Doc.DescendantsAndSelf())
                {
                    for (var BIndex = 0; BIndex < Node.Behaviors.Count; BIndex++)
                    {
                        var BehaviorType = Node.Behaviors[BIndex].TypeId;
                        UiBehaviorMetadata? BehaviorMeta = null;
                        if (!UiBehaviorRegistry.TryGetMetadata(BehaviorType, out BehaviorMeta) || BehaviorMeta is null)
                        {
                            List.Add(new AssetDocumentDiagnostic("warning", "SEUI_BEHAVIOR_MISSING", $"Widget '{Node.Id}' behavior '{BehaviorType}' is not currently loaded"));
                        }
                    }
                }
            }
            ValidateDocumentAnimations(Doc, List);
            ValidateDocumentController(Doc, Assets, List);
            if (!string.IsNullOrWhiteSpace(Doc.ViewModelContract) || !string.IsNullOrWhiteSpace(Doc.Controller))
            {
                ValidateDocumentAgainstSchema(Doc, List);
            }
        }
        catch (Exception Error)
        {
            List.Add(new AssetDocumentDiagnostic("error", "SEUI_SCHEMA_INVALID", Error.Message));
        }
        return List;
    }

    private static void ValidateDocumentController(
        UiDocumentAsset Doc,
        AssetRegistry? Assets,
        List<AssetDocumentDiagnostic> Diags)
    {
        if (string.IsNullOrWhiteSpace(Doc.Controller))
        {
            return;
        }
        UiControllerMetadata? Meta = null;
        if (!UiControllerRegistry.TryGetMetadata(Doc.Controller, out Meta) || Meta is null)
        {
            Diags.Add(new AssetDocumentDiagnostic(
                "warning",
                "SEUI_CONTROLLER_MISSING",
                $"UiController '{Doc.Controller}' is not currently loaded"));
            return;
        }

        var LocalNodes = Doc.DescendantsAndSelf().ToDictionary(Node => Node.Id, StringComparer.Ordinal);
        for (var Index = 0; Index < Meta.WidgetSlots.Count; Index++)
        {
            var Slot = Meta.WidgetSlots[Index];
            UiWidgetNode? TargetNode = null;
            if (!LocalNodes.TryGetValue(Slot.WidgetId, out TargetNode) || TargetNode is null)
            {
                if (!Slot.Optional)
                {
                    Diags.Add(new AssetDocumentDiagnostic(
                        "error",
                        "SEUI_BIND_WIDGET_MISSING",
                        $"Controller '{Meta.TypeId}' slot '{Slot.MemberName}' requires widget '#{Slot.WidgetId}'"));
                }
                continue;
            }
            if (!UiControllerRegistry.IsNodeCompatibleWithSlot(TargetNode, Slot))
            {
                Diags.Add(new AssetDocumentDiagnostic(
                    "error",
                    "SEUI_BIND_WIDGET_TYPE",
                    $"Controller '{Meta.TypeId}' slot '{Slot.MemberName}' expects {Slot.ExpectedWidgetType.Name}, got {TargetNode.Type} '#{Slot.WidgetId}'"));
            }
        }

        for (var Index = 0; Index < Meta.ControllerSlots.Count; Index++)
        {
            var CtrlSlot = Meta.ControllerSlots[Index];
            UiWidgetNode? TargetNode = null;
            if (!LocalNodes.TryGetValue(CtrlSlot.NodeId, out TargetNode) || TargetNode is null)
            {
                if (!CtrlSlot.Optional)
                {
                    Diags.Add(new AssetDocumentDiagnostic(
                        "error",
                        "SEUI_BIND_CONTROLLER_MISSING",
                        $"Controller '{Meta.TypeId}' slot '{CtrlSlot.MemberName}' requires child WidgetUse '#{CtrlSlot.NodeId}'"));
                }
                continue;
            }
            if (!string.Equals(TargetNode.Type, "WidgetUse", StringComparison.Ordinal))
            {
                Diags.Add(new AssetDocumentDiagnostic(
                    "error",
                    "SEUI_BIND_CONTROLLER_TYPE",
                    $"Controller '{Meta.TypeId}' slot '{CtrlSlot.MemberName}' target '#{CtrlSlot.NodeId}' must be WidgetUse, got {TargetNode.Type}"));
                continue;
            }
            if (Assets is null || string.IsNullOrWhiteSpace(TargetNode.Props.ComponentAsset))
            {
                continue;
            }
            var ChildDesc = Assets.Find(TargetNode.Props.ComponentAsset);
            var ChildPath = ChildDesc is null ? null : Assets.ResolvePath(ChildDesc);
            if (ChildPath is null || !File.Exists(ChildPath))
            {
                continue;
            }
            try
            {
                var ChildDoc = UiDocumentAsset.Load(ChildPath);
                UiControllerMetadata? ChildCtrlMeta = null;
                if (string.IsNullOrWhiteSpace(ChildDoc.Controller) ||
                    !UiControllerRegistry.TryGetMetadata(ChildDoc.Controller, out ChildCtrlMeta) ||
                    ChildCtrlMeta is null ||
                    !CtrlSlot.ExpectedControllerType.IsAssignableFrom(ChildCtrlMeta.ControllerType))
                {
                    Diags.Add(new AssetDocumentDiagnostic(
                        "error",
                        "SEUI_BIND_CONTROLLER_TYPE",
                        $"WidgetUse '#{CtrlSlot.NodeId}' controller '{ChildDoc.Controller ?? "(none)"}' does not match {CtrlSlot.ExpectedControllerType.Name}"));
                }
            }
            catch
            {
            }
        }

        var DefinedClips = new HashSet<string>(
            Doc.Animations.Select(Clip => Clip.Name),
            StringComparer.OrdinalIgnoreCase);
        for (var Index = 0; Index < Meta.AnimationSlots.Count; Index++)
        {
            var AnimSlot = Meta.AnimationSlots[Index];
            if (!DefinedClips.Contains(AnimSlot.ClipName) && !AnimSlot.Optional)
            {
                Diags.Add(new AssetDocumentDiagnostic(
                    "error",
                    "SEUI_BIND_ANIMATION_MISSING",
                    $"Controller '{Meta.TypeId}' slot '{AnimSlot.MemberName}' requires animation clip '{AnimSlot.ClipName}'"));
            }
        }
    }

    private static void ValidateDocumentAnimations(
        UiDocumentAsset Doc,
        List<AssetDocumentDiagnostic> Diags)
    {
        if (Doc.Animations.Count == 0)
        {
            return;
        }
        var LocalNodes = Doc.DescendantsAndSelf().ToDictionary(Node => Node.Id, StringComparer.Ordinal);
        for (var ClipIndex = 0; ClipIndex < Doc.Animations.Count; ClipIndex++)
        {
            var Clip = Doc.Animations[ClipIndex];
            var Tracks = Clip.Tracks ?? Array.Empty<UiAnimationTrackData>();
            for (var TrackIndex = 0; TrackIndex < Tracks.Count; TrackIndex++)
            {
                var Track = Tracks[TrackIndex];
                if (!LocalNodes.ContainsKey(Track.TargetId))
                {
                    Diags.Add(new AssetDocumentDiagnostic(
                        "warning",
                        "SEUI_ANIMATION_TARGET_MISSING",
                        $"Animation '{Clip.Name}' track '{Track.Property}' references missing widget '#{Track.TargetId}'"));
                }
            }
        }
    }
}
