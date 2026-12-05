using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class UiAssetEditorInstance
{
    private sealed record SchemaBindingOption(
        string Path,
        string TypeName,
        bool Writable);

    private string BuildDesignPaneMarkup()
    {
        var Doc = CurrentDocument;
        var RefW = Doc is null ? 1280 : (int)MathF.Round(Doc.ReferenceSize.Width);
        var RefH = Doc is null ? 720 : (int)MathF.Round(Doc.ReferenceSize.Height);
        var PrevW = (int)MathF.Round(PreviewWidth);
        var PrevH = (int)MathF.Round(PreviewHeight);
        var DpiScale = Math.Clamp(MathF.Min(PrevW / (float)Math.Max(1, RefW), PrevH / (float)Math.Max(1, RefH)), 0.05f, 16.0f);

        var Markup = new StringBuilder();
        Markup.Append("<div class=\"viewport3d\">");
        Markup.Append("<div class=\"ui-editor-toolbar\">");
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiEditorModeDesign",
            "Design",
            "editor.ui-mode:Design",
            true,
            Mode == "Design" ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiEditorModePreview",
            "Preview",
            "editor.ui-mode:Preview",
            true,
            Mode == "Preview" ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomOut", "-", "editor.ui-zoom:out"));
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomReset", $"{MathF.Round(Zoom * 100.0f):0}%", "editor.ui-zoom:reset"));
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomIn", "+", "editor.ui-zoom:in"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiEditorFit",
            "Fit",
            "editor.ui-fit",
            true,
            AutoFit ? "asset-button selected" : "asset-button"));
        Markup.Append(UiEditorHostBridge.BuildButton(
            "uiEditorActualSize",
            "1:1",
            "editor.ui-actual-size",
            true,
            !AutoFit ? "asset-button selected" : "asset-button"));
        if (Doc is not null && Doc.DesignSamples.Count > 0)
        {
            var SampleOptions = Doc.DesignSamples.Keys
                .OrderBy(K => K, StringComparer.Ordinal)
                .Select(K => (Uri.EscapeDataString(K), K));
            Markup.Append(UiValueEditors.ChoiceInput(
                "uiEditorSampleSelect",
                Uri.EscapeDataString(ActiveSampleName),
                SampleOptions,
                "editor.ui-sample:",
                false));
        }
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-preview-controls\"><span>Preview</span>")
            .Append(UiValueEditors.Input(new UiValueInput("uiPreviewWidth", PrevW.ToString(CultureInfo.InvariantCulture), "editor.ui-preview:width:", Kind: "integer")))
            .Append("<span>x</span>")
            .Append(UiValueEditors.Input(new UiValueInput("uiPreviewHeight", PrevH.ToString(CultureInfo.InvariantCulture), "editor.ui-preview:height:", Kind: "integer")))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize720p", "720p", "editor.ui-preview-size:1280:720", true, PrevW == 1280 && PrevH == 720 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize1080p", "1080p", "editor.ui-preview-size:1920:1080", true, PrevW == 1920 && PrevH == 1080 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize1440p", "1440p", "editor.ui-preview-size:2560:1440", true, PrevW == 2560 && PrevH == 1440 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSizeWide", "Wide", "editor.ui-preview-size:2560:1080", true, PrevW == 2560 && PrevH == 1080 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSizePortrait", "Portrait", "editor.ui-preview-size:720:1280", true, PrevW == 720 && PrevH == 1280 ? "asset-button selected" : "asset-button"))
            .Append("</div>");
        Markup.Append("<viewport id=\"uiEditorDesignCanvas\" data-native-ui-canvas=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(SlotId))
            .Append("\" tabindex=\"0\" />");
        var ZoomTag = AutoFit ? $"Fit {MathF.Round(Zoom * 100.0f):0}%" : $"{MathF.Round(Zoom * 100.0f):0}%";
        Markup.Append("<div class=\"viewport3d-footer\"><span>")
            .Append(AssetEditorInstanceUtilities.Escape($"{Mode} | Ref {RefW}x{RefH} | Preview {PrevW}x{PrevH} | DPI {DpiScale:0.##}x | {ZoomTag}"))
            .Append("</span></div></div>");
        return Markup.ToString();
    }

    private string BuildHierarchyPaneMarkup()
    {
        if (CurrentDocument is null)
        {
            return "<div class=\"ui-editor-empty\">Parse error in .sui document.</div>";
        }

        var BoundNodeIds = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(CurrentDocument.Controller))
        {
            UiControllerMetadata? CtrlMeta = null;
            if (UiControllerRegistry.TryGetMetadata(CurrentDocument.Controller, out CtrlMeta) && CtrlMeta is not null)
            {
                for (var Index = 0; Index < CtrlMeta.WidgetSlots.Count; Index++)
                {
                    BoundNodeIds.Add(CtrlMeta.WidgetSlots[Index].WidgetId);
                }
                for (var Index = 0; Index < CtrlMeta.ControllerSlots.Count; Index++)
                {
                    BoundNodeIds.Add(CtrlMeta.ControllerSlots[Index].NodeId);
                }
            }
        }

        var TreeNodes = new List<UiTreeNode>();
        var ByKey = new Dictionary<string, UiWidgetNode>(StringComparer.Ordinal);
        CollectTreeNodes(CurrentDocument.Root, null, TreeNodes, ByKey);

        var Included = string.IsNullOrEmpty(TreeSearch) ? null : ComputeIncludedTreeKeys(CurrentDocument.Root);
        var Visible = UiTreeProjection.Visible(TreeNodes, CollapsedTreeNodes, Included);
        var Rows = Visible.Select(Entry =>
        {
            var Node = ByKey[Entry.Key];
            var IsRef = string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal);
            var Display = string.IsNullOrWhiteSpace(Node.Name) ? Node.Id : Node.Name;
            var Detail = IsRef
                ? $"REF / {Node.Props.ComponentAsset} / #{Node.Id}"
                : $"{Node.Type} / #{Node.Id}";
            if (BoundNodeIds.Contains(Node.Id))
            {
                Detail += " · [C# Bound]";
            }
            if (Node.Behaviors.Count == 1)
            {
                Detail += " · [1 Behavior]";
            }
            else if (Node.Behaviors.Count > 1)
            {
                Detail += $" · [{Node.Behaviors.Count} Behaviors]";
            }
            return new UiTreeRow(
                Node.Id,
                Display,
                Detail,
                EditorResourceUris.IconSource(ResolveWidgetIcon(Node.Type)),
                Entry.Depth,
                string.Equals(Node.Id, SelectedNodeId, StringComparison.Ordinal),
                Entry.HasChildren,
                Entry.Expanded,
                "editor.ui-select:" + Uri.EscapeDataString(Node.Id),
                "editor.ui-tree-toggle:" + Uri.EscapeDataString(Node.Id),
                "uiTreeNode-" + Node.Id,
                "uiTreeToggle-" + Node.Id,
                ToggleEnabled: string.IsNullOrEmpty(TreeSearch),
                RowClass: IsRef ? "reference" : string.Empty);
        }).ToArray();

        WidgetTreeView.SetRows(Rows);

        var Selected = FindSelectedNode();
        var IsSelectedRef = Selected is not null &&
            string.Equals(Selected.Type, "WidgetUse", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(Selected.Props.ComponentAsset);

        var Markup = new StringBuilder("<div class=\"ui-tree-panel\">");
        Markup.Append("<div class=\"ui-tree-search-bar\"><input id=\"uiTreeSearch\" type=\"text\" class=\"ui-tree-search\" value=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(TreeSearch))
            .Append("\" placeholder=\"Search name, type or id\" data-change-action=\"editor.ui-tree-search:\" />")
            .Append(UiEditorHostBridge.BuildButton("uiTreeClear", "Clear", "editor.ui-tree-search:", true, "ui-tool-button"))
            .Append("</div>");
        Markup.Append("<div class=\"ui-element-tools ui-tree-tools\">")
            .Append(UiEditorHostBridge.BuildButton("uiTreeExpand", "Expand", "editor.ui-tree-expand", true, "ui-tool-button"))
            .Append(UiEditorHostBridge.BuildButton("uiTreeCollapse", "Collapse", "editor.ui-tree-collapse", true, "ui-tool-button"))
            .Append(UiEditorHostBridge.BuildButton("uiTreeMoveUp", "Up", "editor.asset-command:move-up", CanExecuteCommand("move-up"), "ui-tool-button"))
            .Append(UiEditorHostBridge.BuildButton("uiTreeMoveDown", "Down", "editor.asset-command:move-down", CanExecuteCommand("move-down"), "ui-tool-button"))
            .Append(UiEditorHostBridge.BuildButton("uiTreeDuplicate", "Dup", "editor.asset-command:duplicate", CanExecuteCommand("duplicate"), "ui-tool-button"))
            .Append(UiEditorHostBridge.BuildButton("uiTreeDelete", "Del", "editor.asset-command:delete", CanExecuteCommand("delete"), "ui-tool-button"));
        if (IsSelectedRef)
        {
            Markup.Append(UiEditorHostBridge.BuildButton(
                "uiTreeOpenRef-" + Selected!.Id,
                "Open Ref",
                "editor.ui-open-ref:" + Uri.EscapeDataString(Selected.Props.ComponentAsset!),
                true,
                "ui-tool-button"));
        }
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-tree-scroll-slot\"><div id=\"uiWidgetTree\" class=\"ui-element-hierarchy\">")
            .Append(WidgetTreeView.BuildLayout(default))
            .Append("</div></div></div>");
        return Markup.ToString();
    }

    private static void CollectTreeNodes(
        UiWidgetNode Node,
        string? ParentId,
        List<UiTreeNode> Output,
        Dictionary<string, UiWidgetNode> ByKey)
    {
        Output.Add(new UiTreeNode(Node.Id, ParentId));
        ByKey[Node.Id] = Node;
        if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
        {
            return;
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            CollectTreeNodes(Node.Children[Index], Node.Id, Output, ByKey);
        }
    }

    private HashSet<string> ComputeIncludedTreeKeys(UiWidgetNode Root)
    {
        var Included = new HashSet<string>(StringComparer.Ordinal);
        Visit(Root, []);
        return Included;

        void Visit(UiWidgetNode Node, List<string> Ancestors)
        {
            var MatchText = $"{Node.Name} {Node.Type} {Node.Id} {Node.StyleId} {Node.Props.ComponentAsset}";
            var Matches = MatchText.Contains(TreeSearch, StringComparison.OrdinalIgnoreCase);
            if (Matches)
            {
                Included.Add(Node.Id);
                for (var I = 0; I < Ancestors.Count; I++)
                {
                    Included.Add(Ancestors[I]);
                }
            }
            if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
            {
                return;
            }
            Ancestors.Add(Node.Id);
            for (var I = 0; I < Node.Children.Count; I++)
            {
                Visit(Node.Children[I], Ancestors);
            }
            Ancestors.RemoveAt(Ancestors.Count - 1);
        }
    }

    private static string ResolveWidgetIcon(string TypeName)
    {
        return TypeName switch
        {
            "Canvas" or "Overlay" or "ScrollView" or "Panel" => "control-container",
            "HorizontalStack" => "control-horizontal",
            "VerticalStack" => "control-vertical",
            "Slot" => "control-slot",
            "WidgetUse" => "control-reference",
            "If" => "filter",
            "Repeat" => "reset",
            "Text" => "control-text",
            "Image" => "texture",
            "Button" => "control-button",
            "TextInput" or "NumberInput" => "control-input",
            "CheckBox" => "control-checkbox",
            "Select" => "list",
            "Slider" => "control-slider",
            "ProgressBar" => "control-progress",
            "ColorPicker" => "style",
            "TreeView" => "list",
            _ => "ui",
        };
    }

    private sealed record PaletteEntry(
        string Id,
        string Label,
        string Badge,
        string Action,
        string IconUri,
        string SearchKey,
        bool Enabled);

    private static readonly (string Key, string Label, string Badge, string[] Types)[] BuiltinPaletteCategories =
    [
        ("Panel", "Panel", "Panel", ["Canvas", "Overlay", "HorizontalStack", "VerticalStack", "ScrollView"]),
        ("Common", "Common", "Common", ["Panel", "Text", "Image", "Button", "CheckBox", "ProgressBar", "Slider"]),
        ("Input", "Input", "Input", ["TextInput", "NumberInput", "Select", "ColorPicker", "TreeView"]),
        ("Primitives", "Primitives", "Template", ["Slot", "WidgetUse", "If", "Repeat"]),
    ];

    private string BuildPalettePaneMarkup()
    {
        var HasQuery = !string.IsNullOrWhiteSpace(PaletteSearch);
        var Query = PaletteSearch.Trim();
        var Markup = new StringBuilder("<div id=\"uiEditorPalette\" class=\"ui-control-palette\">");
        Markup.Append("<div class=\"ui-palette-search-bar\"><img class=\"ui-palette-search-icon\" src=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(EditorResourceUris.IconSource("search")))
            .Append("\" /><input id=\"uiPaletteSearch\" type=\"text\" class=\"ui-palette-search\" value=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(PaletteSearch))
            .Append("\" placeholder=\"Search Palette\" data-change-action=\"editor.ui-palette-search:\" />");
        if (HasQuery)
        {
            Markup.Append(UiEditorHostBridge.BuildButton("uiPaletteClear", "Clear", "editor.ui-palette-search:", true, "ui-tool-button"));
        }
        Markup.Append("</div><div class=\"ui-palette-scroll\">");

        foreach (var Category in BuiltinPaletteCategories)
        {
            var Entries = new List<PaletteEntry>(Category.Types.Length);
            for (var Index = 0; Index < Category.Types.Length; Index++)
            {
                var TypeName = Category.Types[Index];
                Entries.Add(new PaletteEntry(
                    "uiPalette-" + TypeName,
                    TypeName,
                    Category.Badge,
                    "editor.ui-add:" + TypeName,
                    EditorResourceUris.IconSource(ResolveWidgetIcon(TypeName)),
                    $"{TypeName} {Category.Label}",
                    !IsReadOnly));
            }
            AppendPaletteCategory(Markup, Category.Key, Category.Label, Entries, HasQuery, Query, ShowEmptyNote: false);
        }

        var Customs = UiCustomWidgetRegistry.AllMetadata();
        var CustomGroups = new Dictionary<string, List<PaletteEntry>>(StringComparer.OrdinalIgnoreCase);
        var UserCreatedEntries = new List<PaletteEntry>();

        var Assets = Context.Runtime.Assets?.Assets;
        if (Assets is not null)
        {
            var ReusableDocs = Assets
                .Where(Item => Item.Exists &&
                    string.Equals(Item.Type, "UiDocument", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Item.Id, Asset.Id, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Item.Id, "engine://ui/main", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Item => Item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(Item => Item.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var DocDesc in ReusableDocs)
            {
                var Cyclic = WouldReferenceCreateCycle(DocDesc.Id);
                UserCreatedEntries.Add(new PaletteEntry(
                    "uiPaletteAsset-" + SanitizeDomId(DocDesc.Id),
                    DocDesc.Name,
                    Cyclic ? "Cycle" : "Sub-UI",
                    "editor.ui-add-ref:" + Uri.EscapeDataString(DocDesc.Id),
                    EditorResourceUris.IconSource("control-reference"),
                    $"{DocDesc.Name} {DocDesc.Id} User Created Sub-UI",
                    !IsReadOnly && !Cyclic));
            }
        }

        for (var Index = 0; Index < Customs.Count; Index++)
        {
            var Meta = Customs[Index];
            var Payload = "CustomWidget:" + Uri.EscapeDataString(Meta.TypeId);
            var Entry = new PaletteEntry(
                "uiPaletteCustom-" + SanitizeDomId(Meta.TypeId),
                Meta.DisplayName,
                "C#",
                "editor.ui-add:" + Payload,
                EditorResourceUris.IconSource("ui"),
                $"{Meta.DisplayName} {Meta.TypeId} {Meta.Category}",
                !IsReadOnly);
            if (string.IsNullOrWhiteSpace(Meta.Category) ||
                string.Equals(Meta.Category, "Custom", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Meta.Category, "User Created", StringComparison.OrdinalIgnoreCase))
            {
                UserCreatedEntries.Add(Entry);
            }
            else
            {
                List<PaletteEntry>? Bucket;
                if (!CustomGroups.TryGetValue(Meta.Category, out Bucket))
                {
                    Bucket = new List<PaletteEntry>();
                    CustomGroups[Meta.Category] = Bucket;
                }
                Bucket.Add(Entry);
            }
        }

        foreach (var Group in CustomGroups.OrderBy(Pair => Pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            AppendPaletteCategory(Markup, "Custom-" + Group.Key, Group.Key, Group.Value, HasQuery, Query, ShowEmptyNote: false);
        }

        AppendPaletteCategory(Markup, "UserCreated", "User Created", UserCreatedEntries, HasQuery, Query, ShowEmptyNote: true);

        Markup.Append("</div></div>");
        return Markup.ToString();
    }

    private void AppendPaletteCategory(
        StringBuilder Markup,
        string CategoryKey,
        string CategoryLabel,
        IReadOnlyList<PaletteEntry> Entries,
        bool HasQuery,
        string Query,
        bool ShowEmptyNote)
    {
        var Filtered = new List<PaletteEntry>(Entries.Count);
        for (var Index = 0; Index < Entries.Count; Index++)
        {
            var Entry = Entries[Index];
            if (!HasQuery ||
                Entry.Label.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                Entry.SearchKey.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                CategoryLabel.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                Filtered.Add(Entry);
            }
        }

        if (HasQuery && Filtered.Count == 0)
        {
            return;
        }

        var Expanded = HasQuery || !CollapsedPaletteCategories.Contains(CategoryKey);
        var ChevronUri = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right");
        var HeaderId = "uiPaletteCat-" + SanitizeDomId(CategoryKey);
        Markup.Append("<button id=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(HeaderId))
            .Append("\" class=\"ui-palette-header")
            .Append(Expanded ? " expanded" : string.Empty)
            .Append("\" data-action=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute("editor.ui-palette-toggle:" + Uri.EscapeDataString(CategoryKey)))
            .Append("\"><img class=\"ui-palette-chevron\" src=\"")
            .Append(AssetEditorInstanceUtilities.EscapeAttribute(ChevronUri))
            .Append("\" /><span class=\"ui-palette-title\">")
            .Append(AssetEditorInstanceUtilities.Escape(CategoryLabel))
            .Append("</span><span class=\"ui-palette-count\">")
            .Append(Filtered.Count.ToString(CultureInfo.InvariantCulture))
            .Append("</span></button>");

        if (!Expanded)
        {
            return;
        }

        Markup.Append("<div class=\"ui-palette-group\">");
        if (Filtered.Count == 0 && ShowEmptyNote)
        {
            Markup.Append("<div class=\"ui-palette-empty\">Create a sub .sui asset or [UiWidget] class to quick-add here.</div>");
        }
        else
        {
            for (var Index = 0; Index < Filtered.Count; Index++)
            {
                var Entry = Filtered[Index];
                AppendPaletteButton(
                    Markup,
                    Entry.Id,
                    Entry.Label,
                    Entry.Badge,
                    Entry.Action,
                    Entry.IconUri,
                    Entry.Enabled);
            }
        }
        Markup.Append("</div>");
    }

    private static string SanitizeDomId(string Raw)
    {
        if (string.IsNullOrEmpty(Raw))
        {
            return "item";
        }
        var Builder = new StringBuilder(Raw.Length);
        for (var Index = 0; Index < Raw.Length; Index++)
        {
            var Ch = Raw[Index];
            if ((Ch >= 'a' && Ch <= 'z') || (Ch >= 'A' && Ch <= 'Z') || (Ch >= '0' && Ch <= '9') || Ch == '-' || Ch == '_')
            {
                Builder.Append(Ch);
            }
            else
            {
                Builder.Append('-');
            }
        }
        return Builder.ToString();
    }

    private bool WouldReferenceCreateCycle(string CandidateAssetId)
    {
        if (string.Equals(CandidateAssetId, Asset.Id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var Assets = Context.Runtime.Assets;
        if (Assets is null)
        {
            return false;
        }
        var Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var Pending = new Queue<string>();
        Pending.Enqueue(CandidateAssetId);
        while (Pending.Count > 0)
        {
            var NextId = Pending.Dequeue();
            if (!Visited.Add(NextId))
            {
                continue;
            }
            var Desc = Assets.Find(NextId);
            var FilePath = Desc is null ? null : Assets.ResolvePath(Desc);
            if (FilePath is null || !File.Exists(FilePath))
            {
                continue;
            }
            try
            {
                var SubDoc = UiDocumentAsset.Load(FilePath);
                foreach (var Child in SubDoc.DescendantsAndSelf())
                {
                    if (!string.Equals(Child.Type, "WidgetUse", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var RefId = Child.Props.ComponentAsset;
                    if (string.IsNullOrWhiteSpace(RefId))
                    {
                        continue;
                    }
                    if (string.Equals(RefId, Asset.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    Pending.Enqueue(RefId);
                }
            }
            catch
            {
            }
        }
        return false;
    }

    private static void AppendPaletteButton(
        StringBuilder Markup,
        string Id,
        string Label,
        string Badge,
        string Action,
        string IconUri,
        bool Enabled)
    {
        Markup.Append("<button id=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(Id))
            .Append("\" class=\"ui-palette-item");
        if (!Enabled)
        {
            Markup.Append(" disabled\" disabled=\"disabled\" aria-disabled=\"true\" tabindex=\"-1\"");
        }
        else
        {
            Markup.Append("\" data-action=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(Action)).Append('"');
        }
        Markup.Append("><img class=\"ui-palette-icon\" src=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(IconUri))
            .Append("\" /><span class=\"ui-palette-name\">").Append(AssetEditorInstanceUtilities.Escape(Label))
            .Append("</span><span class=\"ui-palette-badge\">").Append(AssetEditorInstanceUtilities.Escape(Badge))
            .Append("</span></button>");
    }

    private string BuildDiagnosticsPaneMarkup()
    {
        var Items = GetCombinedDiagnostics();
        return AssetEditorInstanceUtilities.Diagnostics(Items);
    }

    private string BuildInspectorPaneMarkup()
    {
        if (CurrentDocument is null)
        {
            return "<div class=\"ui-editor-empty\">Document could not be parsed.</div>";
        }

        var Markup = new StringBuilder("<div id=\"uiEditorInspector\" class=\"asset-inspector data-asset-properties\">");
        AppendDocumentInspectorSection(Markup, CurrentDocument);

        var Node = FindSelectedNode();
        if (Node is not null)
        {
            var Parent = FindParentNode(CurrentDocument.Root, Node.Id);
            AppendSelectedNodeSection(Markup, CurrentDocument, Node, Parent);
        }

        Markup.Append("</div>");
        return Markup.ToString();
    }

    private void AppendDocumentInspectorSection(StringBuilder Markup, UiDocumentAsset Doc)
    {
        Markup.Append("<div class=\"ui-section-title\">Screen Document</div>");
        Markup.Append(AssetEditorInstanceUtilities.Field("Name", Doc.Name, "editor.ui-doc:name:", IsReadOnly, Id: "uiDocName"));
        Markup.Append(UiValueEditors.Vector("Reference Size",
        [
            new UiValueInput("uiDocRefW", Doc.ReferenceSize.Width.ToString("0", CultureInfo.InvariantCulture), "editor.ui-doc:refWidth:", IsReadOnly, "number"),
            new UiValueInput("uiDocRefH", Doc.ReferenceSize.Height.ToString("0", CultureInfo.InvariantCulture), "editor.ui-doc:refHeight:", IsReadOnly, "number"),
        ], "WH"));

        Markup.Append(UiValueEditors.Reference(
            "Theme",
            "uiDocTheme",
            Doc.Theme ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiTheme", "Default Dark"),
            "editor.ui-doc:theme:",
            IsReadOnly));

        var ContractOptions = new List<(string Id, string Label)>
        {
            (string.Empty, "(None)"),
        };
        foreach (var Contract in Context.Runtime.UiRuntime.ViewModelContracts)
        {
            ContractOptions.Add((Contract.Key, Contract.Key));
        }
        Markup.Append(UiValueEditors.Choice(
            "ViewModel Contract",
            "uiDocContract",
            Doc.ViewModelContract ?? string.Empty,
            ContractOptions,
            "editor.ui-doc:contract:",
            IsReadOnly));

        var ControllerOptions = new List<(string Id, string Label)>
        {
            (string.Empty, "(None)"),
        };
        var RegisteredControllers = UiControllerRegistry.AllMetadata();
        for (var Index = 0; Index < RegisteredControllers.Count; Index++)
        {
            var Item = RegisteredControllers[Index];
            ControllerOptions.Add((Item.TypeId, $"{Item.DisplayName} ({Item.TypeId})"));
        }
        UiControllerMetadata? ActiveCtrlMeta = null;
        if (!string.IsNullOrWhiteSpace(Doc.Controller) &&
            !UiControllerRegistry.TryGetMetadata(Doc.Controller, out ActiveCtrlMeta))
        {
            ControllerOptions.Add((Doc.Controller, $"{Doc.Controller} (Unregistered)"));
        }
        Markup.Append(UiValueEditors.Choice(
            "UI Controller",
            "uiDocController",
            Doc.Controller ?? string.Empty,
            ControllerOptions,
            "editor.ui-doc:controller:",
            IsReadOnly));

        if (ActiveCtrlMeta is not null && ActiveCtrlMeta.WidgetSlots.Count > 0)
        {
            var BoundCount = 0;
            var MissingCount = 0;
            for (var Index = 0; Index < ActiveCtrlMeta.WidgetSlots.Count; Index++)
            {
                if (FindNodeById(Doc.Root, ActiveCtrlMeta.WidgetSlots[Index].WidgetId) is not null)
                {
                    BoundCount++;
                }
                else
                {
                    MissingCount++;
                }
            }
            Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField(
                "Bound Widget Slots",
                $"{BoundCount} / {ActiveCtrlMeta.WidgetSlots.Count} bound"));
            if (MissingCount > 0)
            {
                Markup.Append("<div class=\"ui-element-tools\">")
                    .Append(UiEditorHostBridge.BuildButton(
                        "uiDocSyncControllerSlots",
                        $"Create Missing Bound Widgets ({MissingCount})",
                        "editor.ui-doc:syncControllerSlots",
                        !IsReadOnly,
                        "asset-button"))
                    .Append("</div>");
            }
        }

        Markup.Append("<div class=\"ui-section-subtitle\">Style Sheets</div>");
        var AvailableStyles = UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiStyle", string.Empty)
            .Where(Option => !string.IsNullOrEmpty(Option.Id));
        foreach (var Option in AvailableStyles)
        {
            var Attached = Doc.Styles.Contains(Option.Id, StringComparer.OrdinalIgnoreCase);
            Markup.Append(UiValueEditors.Boolean(
                Option.Label,
                "uiDocStyle-" + Uri.EscapeDataString(Option.Id),
                Attached,
                "editor.ui-doc:toggleStyle:" + Option.Id,
                IsReadOnly));
        }
    }

    private void AppendSelectedNodeSection(
        StringBuilder Markup,
        UiDocumentAsset Doc,
        UiWidgetNode Node,
        UiWidgetNode? Parent)
    {
        Markup.Append("<div class=\"ui-section-title\">Widget: ")
            .Append(AssetEditorInstanceUtilities.Escape($"{Node.Id} ({Node.Type})"))
            .Append("</div>");

        Markup.Append(AssetEditorInstanceUtilities.Field("Id", Node.Id, "editor.ui-node:id:", IsReadOnly, Id: "uiNodeId"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Name", Node.Name, "editor.ui-node:name:", IsReadOnly, Id: "uiNodeName"));
        Markup.Append(UiValueEditors.Boolean("Visible", "uiNodeVisible", Node.Visible, "editor.ui-node:toggleVisible", IsReadOnly));
        Markup.Append(UiValueEditors.Boolean("Enabled", "uiNodeEnabled", Node.Enabled, "editor.ui-node:toggleEnabled", IsReadOnly));
        Markup.Append(AssetEditorInstanceUtilities.Field("Tooltip", Node.Tooltip ?? string.Empty, "editor.ui-node:tooltip:", IsReadOnly, Id: "uiNodeTooltip"));

        var StyleOptions = CollectCompatibleStyleOptions(Doc, Node.Type);
        Markup.Append(UiValueEditors.Choice(
            "Style Preset",
            "uiNodeStyleId",
            Node.StyleId ?? string.Empty,
            StyleOptions,
            "editor.ui-node:styleId:",
            IsReadOnly));

        AppendSlotSection(Markup, Node.Slot, Parent?.Type);
        AppendPropsSection(Markup, Doc, Node);
        AppendBehaviorsSection(Markup, Node);
        AppendLocalStyleSection(Markup, Node);
        AppendBindingsAndCommandSection(Markup, Doc, Node);
    }

    private void AppendSlotSection(StringBuilder Markup, UiWidgetSlotData Slot, string? ParentType)
    {
        Markup.Append("<div class=\"ui-section-title\">Layout Slot</div>");
        var SizeModes = new[] { ("Auto", "Auto"), ("Fixed", "Fixed"), ("Fill", "Fill"), ("Percent", "Percent") };
        Markup.Append(UiValueEditors.Choice("Width Mode", "uiSlotWMode", Slot.WidthMode, SizeModes, "editor.ui-slot:widthMode:", IsReadOnly));
        Markup.Append(UiValueEditors.Number("Width", new UiValueInput("uiSlotW", Slot.Width.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:width:", IsReadOnly, "number")));
        Markup.Append(UiValueEditors.Choice("Height Mode", "uiSlotHMode", Slot.HeightMode, SizeModes, "editor.ui-slot:heightMode:", IsReadOnly));
        Markup.Append(UiValueEditors.Number("Height", new UiValueInput("uiSlotH", Slot.Height.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:height:", IsReadOnly, "number")));

        var Alignments = new[] { ("Start", "Start"), ("Center", "Center"), ("End", "End"), ("Stretch", "Stretch") };
        Markup.Append(UiValueEditors.Choice("Horizontal Align", "uiSlotHAlign", Slot.HorizontalAlignment.ToString(), Alignments, "editor.ui-slot:hAlign:", IsReadOnly));
        Markup.Append(UiValueEditors.Choice("Vertical Align", "uiSlotVAlign", Slot.VerticalAlignment.ToString(), Alignments, "editor.ui-slot:vAlign:", IsReadOnly));
        Markup.Append(UiValueEditors.Number("ZOrder", new UiValueInput("uiSlotZ", Slot.ZOrder.ToString(CultureInfo.InvariantCulture), "editor.ui-slot:zOrder:", IsReadOnly, "integer")));
        Markup.Append(UiValueEditors.Boolean("Clip Content", "uiSlotClip", Slot.ClipContent, "editor.ui-slot:toggleClip", IsReadOnly));

        if (string.Equals(ParentType, "Canvas", StringComparison.Ordinal))
        {
            Markup.Append(UiValueEditors.Vector("Canvas Anchor",
            [
                new UiValueInput("uiSlotAx", Slot.AnchorX.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:anchorX:", IsReadOnly, "number"),
                new UiValueInput("uiSlotAy", Slot.AnchorY.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:anchorY:", IsReadOnly, "number"),
            ], "XY"));
            Markup.Append(UiValueEditors.Vector("Canvas Offset",
            [
                new UiValueInput("uiSlotOx", Slot.OffsetX.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:offsetX:", IsReadOnly, "number"),
                new UiValueInput("uiSlotOy", Slot.OffsetY.ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-slot:offsetY:", IsReadOnly, "number"),
            ], "XY"));
        }
    }

    private void AppendPropsSection(StringBuilder Markup, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        var Props = Node.Props;
        Markup.Append("<div class=\"ui-section-title\">Widget Properties</div>");
        switch (Node.Type)
        {
            case "HorizontalStack":
            case "VerticalStack":
            case "Repeat":
                Markup.Append(UiValueEditors.Number("Gap", new UiValueInput("uiPropGap", (Props.Gap ?? 4.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:gap:", IsReadOnly, "number")));
                if (Node.Type == "Repeat")
                {
                    Markup.Append(AssetEditorInstanceUtilities.Field("Items Path", Props.ItemsPath ?? string.Empty, "editor.ui-prop:itemsPath:", IsReadOnly, Id: "uiPropItemsPath"));
                }
                break;
            case "If":
                Markup.Append(AssetEditorInstanceUtilities.Field("Condition Path", Props.ConditionPath ?? string.Empty, "editor.ui-prop:conditionPath:", IsReadOnly, Id: "uiPropConditionPath"));
                break;
            case "Text":
            case "Button":
                Markup.Append(AssetEditorInstanceUtilities.Field("Text", Props.Text ?? string.Empty, "editor.ui-prop:text:", IsReadOnly, Id: "uiPropText"));
                break;
            case "TextInput":
                Markup.Append(AssetEditorInstanceUtilities.Field("Text", Props.Text ?? string.Empty, "editor.ui-prop:text:", IsReadOnly, Id: "uiPropText"));
                Markup.Append(AssetEditorInstanceUtilities.Field("Placeholder", Props.Placeholder ?? string.Empty, "editor.ui-prop:placeholder:", IsReadOnly, Id: "uiPropPlaceholder"));
                break;
            case "CheckBox":
                Markup.Append(AssetEditorInstanceUtilities.Field("Label", Props.Text ?? string.Empty, "editor.ui-prop:text:", IsReadOnly, Id: "uiPropText"));
                Markup.Append(UiValueEditors.Boolean("Checked", "uiPropChecked", Props.Checked ?? false, "editor.ui-prop:toggleChecked", IsReadOnly));
                break;
            case "NumberInput":
            case "Slider":
            case "ProgressBar":
                Markup.Append(UiValueEditors.Number("Min", new UiValueInput("uiPropMin", (Props.Min ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture), "editor.ui-prop:min:", IsReadOnly, "number")));
                Markup.Append(UiValueEditors.Number("Max", new UiValueInput("uiPropMax", (Props.Max ?? 100.0).ToString("0.###", CultureInfo.InvariantCulture), "editor.ui-prop:max:", IsReadOnly, "number")));
                Markup.Append(UiValueEditors.Number("Value", new UiValueInput("uiPropVal", (Props.Value ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture), "editor.ui-prop:value:", IsReadOnly, "number")));
                if (Node.Type == "ProgressBar")
                {
                    Markup.Append(UiValueEditors.Boolean("Show %", "uiPropShowPct", Props.ShowPercentage ?? false, "editor.ui-prop:toggleShowPct", IsReadOnly));
                }
                break;
            case "Image":
                Markup.Append(UiValueEditors.Reference(
                    "Image Asset",
                    "uiPropImgAsset",
                    Props.ImageAsset ?? string.Empty,
                    UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)"),
                    "editor.ui-prop:imageAsset:",
                    IsReadOnly));
                Markup.Append(UiValueEditors.Boolean("Preserve Aspect", "uiPropAspect", Props.PreserveAspect ?? true, "editor.ui-prop:toggleAspect", IsReadOnly));
                break;
            case "Slot":
                Markup.Append(AssetEditorInstanceUtilities.Field("Slot Name", Props.SlotName ?? string.Empty, "editor.ui-prop:slotName:", IsReadOnly, Id: "uiPropSlotName"));
                break;
            case "WidgetUse":
                Markup.Append(UiValueEditors.Reference(
                    "Component Asset",
                    "uiPropComponentAsset",
                    Props.ComponentAsset ?? string.Empty,
                    UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiDocument", "(Select Component)"),
                    "editor.ui-prop:componentAsset:",
                    IsReadOnly));
                AppendWidgetUseParameters(Markup, Node);
                break;
            case "CustomWidget":
                Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField("Custom Type", Props.CustomWidgetType ?? string.Empty));
                AppendCustomWidgetProperties(Markup, Node);
                break;
        }
    }

    private void AppendCustomWidgetProperties(StringBuilder Markup, UiWidgetNode Node)
    {
        var TypeId = Node.Props.CustomWidgetType ?? string.Empty;
        UiCustomWidgetMetadata? Meta = null;
        if (!UiCustomWidgetRegistry.TryGetMetadata(TypeId, out Meta) || Meta is null)
        {
            return;
        }
        AppendTypedPropertyEditors(
            Markup,
            Meta.Properties,
            Node.Props.ParameterOverrides,
            "uiPropCustom-",
            "editor.ui-prop:paramOverride:");
    }

    private void AppendTypedPropertyEditors(
        StringBuilder Markup,
        IReadOnlyList<UiCustomWidgetProperty> Properties,
        IReadOnlyDictionary<string, string>? Values,
        string IdPrefix,
        string ActionPrefix,
        HashSet<string>? SkipNames = null)
    {
        for (var Index = 0; Index < Properties.Count; Index++)
        {
            var PropDesc = Properties[Index];
            if (!PropDesc.CanWrite)
            {
                continue;
            }
            if (SkipNames is not null && SkipNames.Contains(PropDesc.Name))
            {
                continue;
            }
            string? Current = null;
            if (Values is not null)
            {
                Values.TryGetValue(PropDesc.Name, out Current);
            }
            var Underlying = Nullable.GetUnderlyingType(PropDesc.Property.PropertyType) ?? PropDesc.Property.PropertyType;
            var Enc = Uri.EscapeDataString(PropDesc.Name);
            var ItemAction = ActionPrefix + Enc + ":";
            var ControlId = IdPrefix + SanitizeDomId(PropDesc.Name);
            if (Underlying == typeof(bool))
            {
                var SelectedBool = string.Equals(Current, "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
                Markup.Append(UiValueEditors.Choice(
                    PropDesc.Name,
                    ControlId,
                    SelectedBool,
                    new[] { ("true", "True"), ("false", "False") },
                    ItemAction,
                    IsReadOnly));
            }
            else if (Underlying.IsEnum)
            {
                var EnumNames = Enum.GetNames(Underlying);
                var EnumOptions = new (string Id, string Label)[EnumNames.Length];
                for (var EnumIdx = 0; EnumIdx < EnumNames.Length; EnumIdx++)
                {
                    EnumOptions[EnumIdx] = (EnumNames[EnumIdx], EnumNames[EnumIdx]);
                }
                Markup.Append(UiValueEditors.Choice(
                    PropDesc.Name,
                    ControlId,
                    Current ?? EnumNames.FirstOrDefault() ?? string.Empty,
                    EnumOptions,
                    ItemAction,
                    IsReadOnly));
            }
            else
            {
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    PropDesc.Name,
                    Current ?? string.Empty,
                    ItemAction,
                    IsReadOnly,
                    Id: ControlId));
            }
        }
    }

    private void AppendBehaviorsSection(StringBuilder Markup, UiWidgetNode Node)
    {
        Markup.Append("<div class=\"ui-section-title\">Behaviors</div>");
        var AttachedIds = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < Node.Behaviors.Count; Index++)
        {
            var Attachment = Node.Behaviors[Index];
            AttachedIds.Add(Attachment.TypeId);
            UiBehaviorMetadata? Meta = null;
            var Registered = UiBehaviorRegistry.TryGetMetadata(Attachment.TypeId, out Meta) && Meta is not null;
            var Header = Registered
                ? $"{Meta!.DisplayName} ({Attachment.TypeId})"
                : $"{Attachment.TypeId} (Unregistered)";
            var EscType = Uri.EscapeDataString(Attachment.TypeId);
            var SafeType = SanitizeDomId(Attachment.TypeId);
            Markup.Append("<div class=\"ui-section-subtitle\">")
                .Append(AssetEditorInstanceUtilities.Escape(Header))
                .Append("</div>");
            Markup.Append("<div class=\"ui-element-tools\">")
                .Append(UiEditorHostBridge.BuildButton(
                    "uiBehaviorRemove-" + SafeType,
                    "Remove",
                    "editor.ui-behavior:remove:" + EscType,
                    !IsReadOnly,
                    "ui-tool-button"))
                .Append("</div>");
            if (Registered && Meta is not null && Meta.Properties.Count > 0)
            {
                AppendTypedPropertyEditors(
                    Markup,
                    Meta.Properties,
                    Attachment.Properties,
                    "uiBehaviorProp-" + SafeType + "-",
                    "editor.ui-behavior:prop:" + EscType + ":");
            }
        }

        var AddOptions = new List<(string Id, string Label)>
        {
            (string.Empty, "(Add Behavior)"),
        };
        var AllBehaviors = UiBehaviorRegistry.AllMetadata();
        for (var Index = 0; Index < AllBehaviors.Count; Index++)
        {
            var Item = AllBehaviors[Index];
            if (!AttachedIds.Contains(Item.TypeId))
            {
                AddOptions.Add((Item.TypeId, $"{Item.Category}: {Item.DisplayName} ({Item.TypeId})"));
            }
        }
        Markup.Append(UiValueEditors.Choice(
            "Add Behavior",
            "uiBehaviorAdd",
            string.Empty,
            AddOptions,
            "editor.ui-behavior:add:",
            IsReadOnly || AddOptions.Count <= 1));
    }

    private void AppendWidgetUseParameters(StringBuilder Markup, UiWidgetNode Node)
    {
        if (string.IsNullOrWhiteSpace(Node.Props.ComponentAsset) || Context.Runtime.Assets is null)
        {
            return;
        }
        var CompDesc = Context.Runtime.Assets.Find(Node.Props.ComponentAsset);
        var CompPath = CompDesc is null ? null : Context.Runtime.Assets.ResolvePath(CompDesc);
        if (CompPath is null || !File.Exists(CompPath))
        {
            return;
        }
        try
        {
            var CompDoc = UiDocumentAsset.Load(CompPath);
            var RenderedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var Param in CompDoc.Parameters)
            {
                RenderedNames.Add(Param.Name);
                string? Current = null;
                if (Node.Props.ParameterOverrides is not null)
                {
                    Node.Props.ParameterOverrides.TryGetValue(Param.Name, out Current);
                }
                Current ??= Param.DefaultValue?.ToJsonString().Trim('"') ?? string.Empty;
                var Enc = Uri.EscapeDataString(Param.Name);
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "Param: " + Param.Name,
                    Current,
                    "editor.ui-prop:paramOverride:" + Enc + ":",
                    IsReadOnly,
                    Id: "uiPropParam-" + Enc));
            }
            if (!string.IsNullOrWhiteSpace(CompDoc.Controller))
            {
                UiControllerMetadata? CompCtrlMeta = null;
                if (UiControllerRegistry.TryGetMetadata(CompDoc.Controller, out CompCtrlMeta) && CompCtrlMeta is not null)
                {
                    AppendTypedPropertyEditors(
                        Markup,
                        CompCtrlMeta.Properties,
                        Node.Props.ParameterOverrides,
                        "uiPropCtrl-",
                        "editor.ui-prop:paramOverride:",
                        RenderedNames);
                }
            }
        }
        catch
        {
        }
    }

    private void AppendLocalStyleSection(StringBuilder Markup, UiWidgetNode Node)
    {
        var Ls = Node.LocalStyle ?? new UiWidgetLocalStyleData();
        Markup.Append("<div class=\"ui-section-title\">Local Style Overrides</div>");
        Markup.Append(AssetEditorInstanceUtilities.Field("Background", Ls.BackgroundColor ?? string.Empty, "editor.ui-local:backgroundColor:", IsReadOnly, Id: "uiLocalBg"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Text Color", Ls.TextColor ?? string.Empty, "editor.ui-local:textColor:", IsReadOnly, Id: "uiLocalText"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Border Color", Ls.BorderColor ?? string.Empty, "editor.ui-local:borderColor:", IsReadOnly, Id: "uiLocalBorder"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Border Thickness", Ls.BorderThickness.HasValue ? Ls.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty, "editor.ui-local:borderThickness:", IsReadOnly, Id: "uiLocalBorderW"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Corner Radius", Ls.CornerRadius ?? string.Empty, "editor.ui-local:cornerRadius:", IsReadOnly, Id: "uiLocalRadius"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Font Size", Ls.FontSize ?? string.Empty, "editor.ui-local:fontSize:", IsReadOnly, Id: "uiLocalFontSize"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Opacity", Ls.Opacity.HasValue ? Ls.Opacity.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty, "editor.ui-local:opacity:", IsReadOnly, Id: "uiLocalOpacity"));
    }

    private void AppendBindingsAndCommandSection(StringBuilder Markup, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        Markup.Append("<div class=\"ui-section-title\">MVVM Bindings &amp; Commands</div>");
        var PathOptions = ResolveContractPathsForNode(Doc, Node);
        var PathDropdown = new List<(string Id, string Label)>
        {
            (string.Empty, "(Unbound)"),
        };
        for (var Index = 0; Index < PathOptions.Count; Index++)
        {
            var Item = PathOptions[Index];
            PathDropdown.Add((Item.Path, $"{Item.Path} ({Item.TypeName})"));
        }

        var BindableProps = new List<string>();
        if (string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal))
        {
            UiCustomWidgetMetadata? CustomMeta;
            if (UiCustomWidgetRegistry.TryGetMetadata(Node.Props.CustomWidgetType ?? string.Empty, out CustomMeta) &&
                CustomMeta is not null)
            {
                for (var Index = 0; Index < CustomMeta.Properties.Count; Index++)
                {
                    var PropDesc = CustomMeta.Properties[Index];
                    if (PropDesc.CanWrite && !BindableProps.Contains(PropDesc.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        BindableProps.Add(PropDesc.Name);
                    }
                }
            }
            BindableProps.Add("visible");
            BindableProps.Add("enabled");
        }
        else if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(Node.Props.ComponentAsset) && Context.Runtime.Assets is not null)
            {
                var CompDesc = Context.Runtime.Assets.Find(Node.Props.ComponentAsset);
                var CompPath = CompDesc is null ? null : Context.Runtime.Assets.ResolvePath(CompDesc);
                if (CompPath is not null && File.Exists(CompPath))
                {
                    try
                    {
                        var CompDoc = UiDocumentAsset.Load(CompPath);
                        for (var Index = 0; Index < CompDoc.Parameters.Count; Index++)
                        {
                            var ParamName = CompDoc.Parameters[Index].Name;
                            if (!string.IsNullOrWhiteSpace(ParamName) &&
                                !BindableProps.Contains(ParamName, StringComparer.OrdinalIgnoreCase))
                            {
                                BindableProps.Add(ParamName);
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(CompDoc.Controller))
                        {
                            UiControllerMetadata? CompCtrlMeta = null;
                            if (UiControllerRegistry.TryGetMetadata(CompDoc.Controller, out CompCtrlMeta) && CompCtrlMeta is not null)
                            {
                                for (var Index = 0; Index < CompCtrlMeta.Properties.Count; Index++)
                                {
                                    var CtrlProp = CompCtrlMeta.Properties[Index];
                                    if (CtrlProp.CanWrite &&
                                        !BindableProps.Contains(CtrlProp.Name, StringComparer.OrdinalIgnoreCase))
                                    {
                                        BindableProps.Add(CtrlProp.Name);
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            if (!BindableProps.Contains("visible", StringComparer.OrdinalIgnoreCase))
            {
                BindableProps.Add("visible");
            }
            if (!BindableProps.Contains("enabled", StringComparer.OrdinalIgnoreCase))
            {
                BindableProps.Add("enabled");
            }
        }
        else
        {
            BindableProps.AddRange(["text", "value", "checked", "visible", "enabled"]);
        }

        foreach (var Prop in BindableProps)
        {
            UiPropertyBindingData? Current = null;
            if (Node.Bindings is not null)
            {
                Node.Bindings.TryGetValue(Prop, out Current);
            }
            Markup.Append(UiValueEditors.Choice(
                "Bind " + Prop,
                "uiBind-" + Prop,
                Current?.Path ?? string.Empty,
                PathDropdown,
                "editor.ui-bind:" + Prop + ":",
                IsReadOnly));
            if (Current is not null)
            {
                var CanWrite = PathOptions.FirstOrDefault(P => string.Equals(P.Path, Current.Path, StringComparison.OrdinalIgnoreCase))?.Writable ?? false;
                var ModeOptions = CanWrite
                    ? new[] { ("OneWay", "OneWay"), ("TwoWay", "TwoWay") }
                    : new[] { ("OneWay", "OneWay (Read-Only)") };
                Markup.Append(UiValueEditors.Choice(
                    "  Mode (" + Prop + ")",
                    "uiBindMode-" + Prop,
                    Current.Mode.ToString(),
                    ModeOptions,
                    "editor.ui-bind-mode:" + Prop + ":",
                    IsReadOnly || !CanWrite));
            }
        }

        var SupportsNodeCommand = Node.Type is "Button" or "CheckBox";
        if (!SupportsNodeCommand && string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal))
        {
            UiCustomWidgetMetadata? CmdMeta;
            if (UiCustomWidgetRegistry.TryGetMetadata(Node.Props.CustomWidgetType ?? string.Empty, out CmdMeta) &&
                CmdMeta is not null)
            {
                SupportsNodeCommand = CmdMeta.SupportsCommand;
            }
        }
        if (SupportsNodeCommand)
        {
            var CommandsList = ResolveContractCommands(Doc);
            var CmdOptions = new List<(string Id, string Label)>
            {
                (string.Empty, "(None)"),
            };
            for (var Index = 0; Index < CommandsList.Count; Index++)
            {
                CmdOptions.Add((CommandsList[Index], CommandsList[Index]));
            }
            Markup.Append(UiValueEditors.Choice(
                "Command",
                "uiNodeCommand",
                Node.Command?.Name ?? string.Empty,
                CmdOptions,
                "editor.ui-node:commandName:",
                IsReadOnly));
            if (Node.Command is not null)
            {
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "Command Parameter",
                    Node.Command.Parameter ?? string.Empty,
                    "editor.ui-node:commandParam:",
                    IsReadOnly,
                    Id: "uiNodeCommandParam"));
            }
        }
    }

    private IReadOnlyList<(string Id, string Label)> CollectCompatibleStyleOptions(UiDocumentAsset Doc, string NodeType)
    {
        var Options = new List<(string Id, string Label)>
        {
            (string.Empty, "(Default Style)"),
        };
        var Assets = Context.Runtime.Assets;
        if (Assets is null)
        {
            return Options;
        }
        foreach (var StyleUri in Doc.Styles)
        {
            var Desc = Assets.Find(StyleUri);
            var PathValue = Desc is null ? null : Assets.ResolvePath(Desc);
            if (PathValue is null || !File.Exists(PathValue))
            {
                continue;
            }
            try
            {
                var StyleAsset = UiStyleAsset.Load(PathValue);
                foreach (var Pair in StyleAsset.Styles.OrderBy(P => P.Key, StringComparer.Ordinal))
                {
                    if (string.Equals(Pair.Value.TargetKind, NodeType, StringComparison.OrdinalIgnoreCase))
                    {
                        Options.Add((Pair.Key, Pair.Key));
                    }
                }
            }
            catch
            {
            }
        }
        return Options;
    }

    private IReadOnlyList<SchemaBindingOption> ResolveContractPathsForNode(UiDocumentAsset Doc, UiWidgetNode Node)
    {
        var Result = new List<SchemaBindingOption>();
        var RepeatPath = FindEnclosingRepeatItemsPath(Doc.Root, Node.Id);
        if (!string.IsNullOrEmpty(RepeatPath))
        {
            Result.Add(new SchemaBindingOption("$index", "integer", false));
            Result.Add(new SchemaBindingOption("$item", "item", false));
        }

        if (!string.IsNullOrWhiteSpace(Doc.ViewModelContract))
        {
            UiViewModelContract? Contract = Context.Runtime.UiRuntime.ViewModelContracts
                .FirstOrDefault(C => string.Equals(C.Key, Doc.ViewModelContract, StringComparison.Ordinal) ||
                    string.Equals(C.Id, Doc.ViewModelContract, StringComparison.Ordinal));
            if (Contract is not null)
            {
                var ClrType = ResolveContractClrType(Contract.RuntimeType);
                if (ClrType is not null)
                {
                    CollectClrSchemaPaths(ClrType, string.Empty, RepeatPath, Result);
                }
                else
                {
                    CollectJsonSchemaPaths(Contract.JsonSchema, Result);
                }
            }
        }

        foreach (var Param in Doc.Parameters)
        {
            Result.Add(new SchemaBindingOption(Param.Name, Param.Type, false));
        }
        if (!string.IsNullOrWhiteSpace(Doc.Controller))
        {
            UiControllerMetadata? CtrlMeta = null;
            if (UiControllerRegistry.TryGetMetadata(Doc.Controller, out CtrlMeta) && CtrlMeta is not null)
            {
                for (var Index = 0; Index < CtrlMeta.Properties.Count; Index++)
                {
                    var PropDesc = CtrlMeta.Properties[Index];
                    if (!Result.Any(Item => string.Equals(Item.Path, PropDesc.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        Result.Add(new SchemaBindingOption(PropDesc.Name, PropDesc.Property.PropertyType.Name, PropDesc.CanWrite));
                    }
                }
            }
        }
        return Result;
    }

    private IReadOnlyList<string> ResolveContractCommands(UiDocumentAsset Doc)
    {
        var CommandsList = new List<string>();
        if (!string.IsNullOrWhiteSpace(Doc.ViewModelContract))
        {
            var Contract = Context.Runtime.UiRuntime.ViewModelContracts
                .FirstOrDefault(C => string.Equals(C.Key, Doc.ViewModelContract, StringComparison.Ordinal) ||
                    string.Equals(C.Id, Doc.ViewModelContract, StringComparison.Ordinal));
            if (Contract is not null)
            {
                var ClrType = ResolveContractClrType(Contract.RuntimeType);
                if (ClrType is not null)
                {
                    CollectUiCommands(ClrType, CommandsList);
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(Doc.Controller))
        {
            UiControllerMetadata? CtrlMeta = null;
            if (UiControllerRegistry.TryGetMetadata(Doc.Controller, out CtrlMeta) && CtrlMeta is not null)
            {
                CollectUiCommands(CtrlMeta.ControllerType, CommandsList);
            }
        }
        return CommandsList.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(C => C, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void CollectUiCommands(Type TargetType, List<string> Output)
    {
        foreach (var Method in TargetType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var Attr = Method.GetCustomAttributes(inherit: false).OfType<UiCommandAttribute>().FirstOrDefault();
            if (Attr is null)
            {
                continue;
            }
            var Name = string.IsNullOrWhiteSpace(Attr.Name)
                ? char.ToLowerInvariant(Method.Name[0]) + Method.Name[1..]
                : Attr.Name.Trim();
            Output.Add(Name);
        }
    }

    private static Type? ResolveContractClrType(string FullName)
    {
        if (string.IsNullOrWhiteSpace(FullName))
        {
            return null;
        }
        var Assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (var Index = 0; Index < Assemblies.Length; Index++)
        {
            var Candidate = Assemblies[Index].GetType(FullName, throwOnError: false, ignoreCase: false);
            if (Candidate is not null)
            {
                return Candidate;
            }
        }
        return null;
    }

    private static void CollectClrSchemaPaths(
        Type RootType,
        string Prefix,
        string? RepeatItemsPath,
        List<SchemaBindingOption> Output,
        int Depth = 0)
    {
        if (Depth > 4)
        {
            return;
        }
        var Props = RootType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        for (var Index = 0; Index < Props.Length; Index++)
        {
            var Prop = Props[Index];
            if (Prop.GetIndexParameters().Length > 0 ||
                Prop.GetCustomAttributes(inherit: false).OfType<UiIgnoreAttribute>().Any())
            {
                continue;
            }
            var Attr = Prop.GetCustomAttributes(inherit: false).OfType<UiPropertyAttribute>().FirstOrDefault();
            var Seg = Attr is not null && !string.IsNullOrWhiteSpace(Attr.Name)
                ? Attr.Name.Trim()
                : (char.ToLowerInvariant(Prop.Name[0]) + Prop.Name[1..]);
            var FullPath = string.IsNullOrEmpty(Prefix) ? Seg : Prefix + "." + Seg;
            var Writable = Prop.SetMethod is not null && Prop.SetMethod.IsPublic;
            Output.Add(new SchemaBindingOption(FullPath, Prop.PropertyType.Name, Writable));

            if (!string.IsNullOrEmpty(RepeatItemsPath) &&
                string.Equals(FullPath, RepeatItemsPath, StringComparison.OrdinalIgnoreCase))
            {
                var Elem = TryGetEnumerableElem(Prop.PropertyType);
                if (Elem is not null)
                {
                    CollectClrSchemaPaths(Elem, "$item", null, Output, Depth + 1);
                }
            }
            var PropNamespace = Prop.PropertyType.Namespace;
            if (Prop.PropertyType.IsClass && Prop.PropertyType != typeof(string) &&
                (PropNamespace is null || !PropNamespace.StartsWith("System", StringComparison.Ordinal)))
            {
                CollectClrSchemaPaths(Prop.PropertyType, FullPath, RepeatItemsPath, Output, Depth + 1);
            }
        }
    }

    private static Type? TryGetEnumerableElem(Type Source)
    {
        if (Source.IsArray)
        {
            return Source.GetElementType();
        }
        if (Source.IsGenericType)
        {
            return Source.GetGenericArguments().FirstOrDefault();
        }
        return null;
    }

    private static void CollectJsonSchemaPaths(string SchemaJson, List<SchemaBindingOption> Output)
    {
        var Node = JsonNode.Parse(SchemaJson) as JsonObject;
        if (Node is null)
        {
            return;
        }
        WalkObj(Node, string.Empty);

        void WalkObj(JsonObject Obj, string Prefix)
        {
            var Props = Obj["properties"] as JsonObject;
            if (Props is null)
            {
                return;
            }
            foreach (var Pair in Props)
            {
                var ChildObj = Pair.Value as JsonObject;
                var TypeName = (ChildObj?["type"] as JsonValue)?.GetValue<string?>() ?? "any";
                var Full = string.IsNullOrEmpty(Prefix) ? Pair.Key : Prefix + "." + Pair.Key;
                Output.Add(new SchemaBindingOption(Full, TypeName, true));
                if (ChildObj is not null && TypeName == "object")
                {
                    WalkObj(ChildObj, Full);
                }
            }
        }
    }

    private static string? FindEnclosingRepeatItemsPath(UiWidgetNode Root, string TargetId)
    {
        var Stack = new Stack<UiWidgetNode>();
        return Walk(Root);

        string? Walk(UiWidgetNode Current)
        {
            Stack.Push(Current);
            if (string.Equals(Current.Id, TargetId, StringComparison.Ordinal))
            {
                foreach (var Ancestor in Stack)
                {
                    if (string.Equals(Ancestor.Type, "Repeat", StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(Ancestor.Props.ItemsPath))
                    {
                        return Ancestor.Props.ItemsPath;
                    }
                }
                Stack.Pop();
                return null;
            }
            for (var Index = 0; Index < Current.Children.Count; Index++)
            {
                var Found = Walk(Current.Children[Index]);
                if (Found is not null)
                {
                    return Found;
                }
            }
            Stack.Pop();
            return null;
        }
    }

    private void ValidateDocumentAgainstSchema(UiDocumentAsset Doc, List<AssetDocumentDiagnostic> Diags)
    {
        var ContractName = Doc.Controller ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(Doc.ViewModelContract))
        {
            var Contract = Context.Runtime.UiRuntime.ViewModelContracts
                .FirstOrDefault(C => string.Equals(C.Key, Doc.ViewModelContract, StringComparison.Ordinal) ||
                    string.Equals(C.Id, Doc.ViewModelContract, StringComparison.Ordinal));
            if (Contract is null)
            {
                Diags.Add(new AssetDocumentDiagnostic("warning", "SEUI_CONTRACT_MISSING",
                    $"ViewModel contract '{Doc.ViewModelContract}' is not currently loaded"));
                return;
            }
            ContractName = Contract.Key;
        }
        else if (string.IsNullOrWhiteSpace(Doc.Controller) ||
            !UiControllerRegistry.TryGetMetadata(Doc.Controller, out _))
        {
            return;
        }
        var Cmds = ResolveContractCommands(Doc).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var Node in Doc.DescendantsAndSelf())
        {
            if (Node.Bindings is not null)
            {
                var Paths = ResolveContractPathsForNode(Doc, Node);
                foreach (var Pair in Node.Bindings)
                {
                    var Match = Paths.FirstOrDefault(P => string.Equals(P.Path, Pair.Value.Path, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals("$item." + P.Path, Pair.Value.Path, StringComparison.OrdinalIgnoreCase));
                    if (Match is null)
                    {
                        Diags.Add(new AssetDocumentDiagnostic("warning", "SEUI_BINDING_INVALID",
                            $"Node '{Node.Id}' binding '{Pair.Value.Path}' not found in '{ContractName}'"));
                    }
                    else if (Pair.Value.Mode == UiBindingMode.TwoWay && !Match.Writable)
                    {
                        Diags.Add(new AssetDocumentDiagnostic("warning", "SEUI_BINDING_READONLY",
                            $"Node '{Node.Id}' TwoWay binding '{Pair.Value.Path}' target is read-only"));
                    }
                }
            }
            if (Node.Command is not null && !string.IsNullOrWhiteSpace(Node.Command.Name) && !Cmds.Contains(Node.Command.Name))
            {
                Diags.Add(new AssetDocumentDiagnostic("warning", "SEUI_COMMAND_INVALID",
                    $"Node '{Node.Id}' references unknown command '{Node.Command.Name}'"));
            }
        }
    }

    private bool HandleInspectorAction(string Action)
    {
        if (CurrentDocument is null)
        {
            return false;
        }

        if (Action.StartsWith("editor.ui-doc:", StringComparison.Ordinal))
        {
            return HandleDocAction(Action["editor.ui-doc:".Length..]);
        }
        if (Action.StartsWith("editor.ui-node:", StringComparison.Ordinal))
        {
            return HandleNodeAction(Action["editor.ui-node:".Length..]);
        }
        if (Action.StartsWith("editor.ui-slot:", StringComparison.Ordinal))
        {
            return HandleSlotAction(Action["editor.ui-slot:".Length..]);
        }
        if (Action.StartsWith("editor.ui-prop:", StringComparison.Ordinal))
        {
            return HandlePropAction(Action["editor.ui-prop:".Length..]);
        }
        if (Action.StartsWith("editor.ui-behavior:", StringComparison.Ordinal))
        {
            return HandleBehaviorAction(Action["editor.ui-behavior:".Length..]);
        }
        if (Action.StartsWith("editor.ui-local:", StringComparison.Ordinal))
        {
            return HandleLocalStyleAction(Action["editor.ui-local:".Length..]);
        }
        if (Action.StartsWith("editor.ui-bind:", StringComparison.Ordinal))
        {
            var Payload = Action["editor.ui-bind:".Length..];
            var Sep = Payload.IndexOf(':');
            if (Sep > 0)
            {
                var Prop = Payload[..Sep];
                var PathVal = Payload[(Sep + 1)..].Trim();
                EditSelectedNode(Node =>
                {
                    var Map = Node.Bindings is null
                        ? new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        : new Dictionary<string, UiPropertyBindingData>(Node.Bindings, StringComparer.Ordinal);
                    if (string.IsNullOrEmpty(PathVal))
                    {
                        Map.Remove(Prop);
                    }
                    else
                    {
                        var ModeExisting = Map.TryGetValue(Prop, out var Prev) ? Prev.Mode : UiBindingMode.OneWay;
                        Map[Prop] = new UiPropertyBindingData(PathVal, ModeExisting);
                    }
                    return Node with
                    {
                        Bindings = Map.Count == 0 ? null : Map,
                    };
                });
            }
            return true;
        }
        if (Action.StartsWith("editor.ui-bind-mode:", StringComparison.Ordinal))
        {
            var Payload = Action["editor.ui-bind-mode:".Length..];
            var Sep = Payload.IndexOf(':');
            if (Sep > 0)
            {
                var Prop = Payload[..Sep];
                var ModeText = Payload[(Sep + 1)..].Trim();
                var NextMode = string.Equals(ModeText, "TwoWay", StringComparison.OrdinalIgnoreCase)
                    ? UiBindingMode.TwoWay
                    : UiBindingMode.OneWay;
                EditSelectedNode(Node =>
                {
                    if (Node.Bindings is null || !Node.Bindings.TryGetValue(Prop, out var Existing))
                    {
                        return Node;
                    }
                    var Map = new Dictionary<string, UiPropertyBindingData>(Node.Bindings, StringComparer.Ordinal);
                    Map[Prop] = new UiPropertyBindingData(Existing.Path, NextMode);
                    return Node with
                    {
                        Bindings = Map,
                    };
                });
            }
            return true;
        }
        return false;
    }

    private bool HandleDocAction(string Payload)
    {
        var Doc = CurrentDocument!;
        if (string.Equals(Payload, "syncControllerSlots", StringComparison.Ordinal))
        {
            return SyncMissingControllerWidgetSlots(Doc);
        }
        if (Payload.StartsWith("toggleStyle:", StringComparison.Ordinal))
        {
            var UriVal = Payload["toggleStyle:".Length..].Trim();
            var Styles = new List<string>(Doc.Styles);
            var ExistingIdx = Styles.FindIndex(S => string.Equals(S, UriVal, StringComparison.OrdinalIgnoreCase));
            if (ExistingIdx >= 0)
            {
                Styles.RemoveAt(ExistingIdx);
            }
            else
            {
                Styles.Add(UriVal);
            }
            CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
            return true;
        }

        var Sep = Payload.IndexOf(':');
        if (Sep <= 0)
        {
            return false;
        }
        var Field = Payload[..Sep];
        var Val = Payload[(Sep + 1)..].Trim();
        switch (Field)
        {
            case "name":
                if (!string.IsNullOrWhiteSpace(Val))
                {
                    CommitDocument(UiDocumentAsset.Create(Val, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
                }
                return true;
            case "refWidth":
            {
                float W;
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out W) && W > 64.0f)
                {
                    CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, new UiSize(W, Doc.ReferenceSize.Height), Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
                }
                return true;
            }
            case "refHeight":
            {
                float H;
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out H) && H > 64.0f)
                {
                    CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, new UiSize(Doc.ReferenceSize.Width, H), Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
                }
                return true;
            }
            case "theme":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, string.IsNullOrEmpty(Val) ? null : Val, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
                return true;
            case "contract":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, string.IsNullOrEmpty(Val) ? null : Val, Doc.Parameters, Doc.DesignSamples, Doc.Controller));
                return true;
            case "controller":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, string.IsNullOrEmpty(Val) ? null : Val));
                return true;
        }
        return false;
    }

    private bool SyncMissingControllerWidgetSlots(UiDocumentAsset Doc)
    {
        if (string.IsNullOrWhiteSpace(Doc.Controller))
        {
            return false;
        }
        UiControllerMetadata? Meta = null;
        if (!UiControllerRegistry.TryGetMetadata(Doc.Controller, out Meta) || Meta is null)
        {
            return false;
        }
        var Selected = FindSelectedNode() ?? Doc.Root;
        var TargetContainer = CanAcceptChildren(Selected.Type)
            ? Selected
            : (CanAcceptChildren(Doc.Root.Type) ? Doc.Root : FindFirstContainerNode(Doc.Root));
        if (TargetContainer is null)
        {
            return false;
        }
        var GeneratedNodes = new List<UiWidgetNode>();
        for (var Index = 0; Index < Meta.WidgetSlots.Count; Index++)
        {
            var Slot = Meta.WidgetSlots[Index];
            if (FindNodeById(Doc.Root, Slot.WidgetId) is not null)
            {
                continue;
            }
            string NodeType;
            string? CustomWidgetType;
            UiControllerRegistry.ResolveDefaultNodeSpec(Slot.ExpectedWidgetType, out NodeType, out CustomWidgetType);
            var DefaultProps = new UiWidgetPropsData();
            if (NodeType is "Text" or "Button" or "CheckBox")
            {
                DefaultProps = DefaultProps with
                {
                    Text = Slot.MemberName,
                };
            }
            else if (NodeType is "ProgressBar" or "Slider")
            {
                DefaultProps = DefaultProps with
                {
                    Min = 0.0,
                    Max = 100.0,
                    Value = 100.0,
                };
            }
            else if (NodeType == "CustomWidget")
            {
                DefaultProps = DefaultProps with
                {
                    CustomWidgetType = CustomWidgetType ?? string.Empty,
                };
            }
            GeneratedNodes.Add(new UiWidgetNode
            {
                Id = Slot.WidgetId,
                Type = NodeType,
                Name = Slot.MemberName,
                Props = DefaultProps,
            });
        }
        if (GeneratedNodes.Count == 0)
        {
            return false;
        }
        var NextRoot = ReplaceNodeRecursive(Doc.Root, TargetContainer.Id, Container =>
        {
            var NextChildren = new List<UiWidgetNode>(Container.Children);
            NextChildren.AddRange(GeneratedNodes);
            return Container with
            {
                Children = NextChildren,
            };
        });
        CommitDocument(Doc.WithRoot(NextRoot), GeneratedNodes[0].Id);
        return true;
    }

    private static UiWidgetNode? FindFirstContainerNode(UiWidgetNode Node)
    {
        if (CanAcceptChildren(Node.Type))
        {
            return Node;
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            var Found = FindFirstContainerNode(Node.Children[Index]);
            if (Found is not null)
            {
                return Found;
            }
        }
        return null;
    }

    private bool HandleBehaviorAction(string Payload)
    {
        if (Payload.StartsWith("add:", StringComparison.Ordinal))
        {
            var TypeId = Payload["add:".Length..].Trim();
            if (string.IsNullOrEmpty(TypeId))
            {
                return false;
            }
            EditSelectedNode(Node =>
            {
                for (var Index = 0; Index < Node.Behaviors.Count; Index++)
                {
                    if (string.Equals(Node.Behaviors[Index].TypeId, TypeId, StringComparison.Ordinal))
                    {
                        return Node;
                    }
                }
                var NextBehaviors = new List<UiBehaviorAttachmentData>(Node.Behaviors)
                {
                    new UiBehaviorAttachmentData(TypeId),
                };
                return Node with
                {
                    Behaviors = NextBehaviors,
                };
            });
            return true;
        }
        if (Payload.StartsWith("remove:", StringComparison.Ordinal))
        {
            var TypeId = Uri.UnescapeDataString(Payload["remove:".Length..]).Trim();
            if (string.IsNullOrEmpty(TypeId))
            {
                return false;
            }
            EditSelectedNode(Node =>
            {
                var NextBehaviors = Node.Behaviors
                    .Where(Item => !string.Equals(Item.TypeId, TypeId, StringComparison.Ordinal))
                    .ToList();
                return Node with
                {
                    Behaviors = NextBehaviors,
                };
            });
            return true;
        }
        if (Payload.StartsWith("prop:", StringComparison.Ordinal))
        {
            var Rest = Payload["prop:".Length..];
            var FirstSep = Rest.IndexOf(':');
            if (FirstSep <= 0)
            {
                return false;
            }
            var EscType = Rest[..FirstSep];
            var Remainder = Rest[(FirstSep + 1)..];
            var SecondSep = Remainder.IndexOf(':');
            if (SecondSep <= 0)
            {
                return false;
            }
            var TypeId = Uri.UnescapeDataString(EscType);
            var PropName = Uri.UnescapeDataString(Remainder[..SecondSep]);
            var PropVal = Remainder[(SecondSep + 1)..];
            EditSelectedNode(Node =>
            {
                var NextBehaviors = new List<UiBehaviorAttachmentData>(Node.Behaviors.Count);
                for (var Index = 0; Index < Node.Behaviors.Count; Index++)
                {
                    var Item = Node.Behaviors[Index];
                    if (!string.Equals(Item.TypeId, TypeId, StringComparison.Ordinal))
                    {
                        NextBehaviors.Add(Item);
                        continue;
                    }
                    var NextProps = Item.Properties is null
                        ? new Dictionary<string, string>(StringComparer.Ordinal)
                        : new Dictionary<string, string>(Item.Properties, StringComparer.Ordinal);
                    NextProps[PropName] = PropVal;
                    NextBehaviors.Add(Item with
                    {
                        Properties = NextProps,
                    });
                }
                return Node with
                {
                    Behaviors = NextBehaviors,
                };
            });
            return true;
        }
        return false;
    }

    private bool HandleNodeAction(string Payload)
    {
        if (Payload == "toggleVisible")
        {
            EditSelectedNode(N => N with
            {
                Visible = !N.Visible,
            });
            return true;
        }
        if (Payload == "toggleEnabled")
        {
            EditSelectedNode(N => N with
            {
                Enabled = !N.Enabled,
            });
            return true;
        }

        var Sep = Payload.IndexOf(':');
        if (Sep <= 0)
        {
            return false;
        }
        var Field = Payload[..Sep];
        var Val = Payload[(Sep + 1)..].Trim();
        switch (Field)
        {
            case "id":
                if (!string.IsNullOrWhiteSpace(Val) && CurrentDocument is not null &&
                    FindNodeById(CurrentDocument.Root, Val) is null)
                {
                    var OldId = SelectedNodeId;
                    var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, OldId, N => N with
                    {
                        Id = Val,
                    });
                    CommitDocument(CurrentDocument.WithRoot(NextRoot), Val);
                }
                return true;
            case "name":
                EditSelectedNode(N => N with
                {
                    Name = Val,
                });
                return true;
            case "tooltip":
                EditSelectedNode(N => N with
                {
                    Tooltip = string.IsNullOrEmpty(Val) ? null : Val,
                });
                return true;
            case "styleId":
                EditSelectedNode(N => N with
                {
                    StyleId = string.IsNullOrEmpty(Val) ? null : Val,
                });
                return true;
            case "commandName":
                EditSelectedNode(N => N with
                {
                    Command = string.IsNullOrEmpty(Val) ? null : new UiCommandBindingData(Val, N.Command?.Parameter),
                });
                return true;
            case "commandParam":
                EditSelectedNode(N => N with
                {
                    Command = N.Command is null ? null : new UiCommandBindingData(N.Command.Name, string.IsNullOrEmpty(Val) ? null : Val),
                });
                return true;
        }
        return false;
    }

    private bool HandleSlotAction(string Payload)
    {
        if (Payload == "toggleClip")
        {
            EditSelectedNode(N => N with
            {
                Slot = N.Slot with
                {
                    ClipContent = !N.Slot.ClipContent,
                },
            });
            return true;
        }
        var Sep = Payload.IndexOf(':');
        if (Sep <= 0)
        {
            return false;
        }
        var Field = Payload[..Sep];
        var Val = Payload[(Sep + 1)..].Trim();
        float ParsedF;
        int ParsedI;
        UiAlignment ParsedAlign;
        switch (Field)
        {
            case "widthMode":
                EditSelectedNode(N => N with
                {
                    Slot = N.Slot with
                    {
                        WidthMode = Val,
                    },
                });
                return true;
            case "heightMode":
                EditSelectedNode(N => N with
                {
                    Slot = N.Slot with
                    {
                        HeightMode = Val,
                    },
                });
                return true;
            case "width":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            Width = MathF.Max(0.0f, ParsedF),
                        },
                    });
                }
                return true;
            case "height":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            Height = MathF.Max(0.0f, ParsedF),
                        },
                    });
                }
                return true;
            case "hAlign":
                if (Enum.TryParse<UiAlignment>(Val, true, out ParsedAlign))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            HorizontalAlignment = ParsedAlign,
                        },
                    });
                }
                return true;
            case "vAlign":
                if (Enum.TryParse<UiAlignment>(Val, true, out ParsedAlign))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            VerticalAlignment = ParsedAlign,
                        },
                    });
                }
                return true;
            case "anchorX":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            AnchorX = Math.Clamp(ParsedF, 0.0f, 1.0f),
                        },
                    });
                }
                return true;
            case "anchorY":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            AnchorY = Math.Clamp(ParsedF, 0.0f, 1.0f),
                        },
                    });
                }
                return true;
            case "offsetX":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            OffsetX = ParsedF,
                        },
                    });
                }
                return true;
            case "offsetY":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            OffsetY = ParsedF,
                        },
                    });
                }
                return true;
            case "zOrder":
                if (int.TryParse(Val, NumberStyles.Integer, CultureInfo.InvariantCulture, out ParsedI))
                {
                    EditSelectedNode(N => N with
                    {
                        Slot = N.Slot with
                        {
                            ZOrder = ParsedI,
                        },
                    });
                }
                return true;
        }
        return false;
    }

    private bool HandlePropAction(string Payload)
    {
        if (Payload == "toggleChecked")
        {
            EditSelectedNode(N => N with
            {
                Props = N.Props with
                {
                    Checked = !(N.Props.Checked ?? false),
                },
            });
            return true;
        }
        if (Payload == "toggleShowPct")
        {
            EditSelectedNode(N => N with
            {
                Props = N.Props with
                {
                    ShowPercentage = !(N.Props.ShowPercentage ?? false),
                },
            });
            return true;
        }
        if (Payload == "toggleAspect")
        {
            EditSelectedNode(N => N with
            {
                Props = N.Props with
                {
                    PreserveAspect = !(N.Props.PreserveAspect ?? true),
                },
            });
            return true;
        }
        if (Payload.StartsWith("paramOverride:", StringComparison.Ordinal))
        {
            var Rest = Payload["paramOverride:".Length..];
            var SepIdx = Rest.IndexOf(':');
            if (SepIdx > 0)
            {
                var ParamName = Uri.UnescapeDataString(Rest[..SepIdx]);
                var ParamValue = Rest[(SepIdx + 1)..];
                EditSelectedNode(N =>
                {
                    var Map = N.Props.ParameterOverrides is null
                        ? new Dictionary<string, string>(StringComparer.Ordinal)
                        : new Dictionary<string, string>(N.Props.ParameterOverrides, StringComparer.Ordinal);
                    Map[ParamName] = ParamValue;
                    return N with
                    {
                        Props = N.Props with
                        {
                            ParameterOverrides = Map,
                        },
                    };
                });
            }
            return true;
        }

        var Sep = Payload.IndexOf(':');
        if (Sep <= 0)
        {
            return false;
        }
        var Field = Payload[..Sep];
        var Val = Payload[(Sep + 1)..];
        float ParsedF;
        double ParsedD;
        switch (Field)
        {
            case "text":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        Text = Val,
                    },
                });
                return true;
            case "placeholder":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        Placeholder = Val,
                    },
                });
                return true;
            case "imageAsset":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        ImageAsset = string.IsNullOrWhiteSpace(Val) ? null : Val.Trim(),
                    },
                });
                return true;
            case "componentAsset":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        ComponentAsset = string.IsNullOrWhiteSpace(Val) ? null : Val.Trim(),
                    },
                });
                return true;
            case "slotName":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        SlotName = Val.Trim(),
                    },
                });
                return true;
            case "conditionPath":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        ConditionPath = Val.Trim(),
                    },
                });
                return true;
            case "itemsPath":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        ItemsPath = Val.Trim(),
                    },
                });
                return true;
            case "gap":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            Gap = MathF.Max(0.0f, ParsedF),
                        },
                    });
                }
                return true;
            case "min":
                if (double.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedD))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            Min = ParsedD,
                        },
                    });
                }
                return true;
            case "max":
                if (double.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedD))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            Max = ParsedD,
                        },
                    });
                }
                return true;
            case "value":
                if (double.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedD))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            Value = ParsedD,
                        },
                    });
                }
                return true;
        }
        return false;
    }

    private bool HandleLocalStyleAction(string Payload)
    {
        var Sep = Payload.IndexOf(':');
        if (Sep <= 0)
        {
            return false;
        }
        var Field = Payload[..Sep];
        var Raw = Payload[(Sep + 1)..].Trim();
        var Val = string.IsNullOrEmpty(Raw) ? null : Raw;
        float ParsedF;

        EditSelectedNode(N =>
        {
            var Ls = N.LocalStyle ?? new UiWidgetLocalStyleData();
            var Next = Ls;
            switch (Field)
            {
                case "backgroundColor":
                    Next = Ls with
                    {
                        BackgroundColor = Val,
                    };
                    break;
                case "textColor":
                    Next = Ls with
                    {
                        TextColor = Val,
                    };
                    break;
                case "borderColor":
                    Next = Ls with
                    {
                        BorderColor = Val,
                    };
                    break;
                case "borderThickness":
                    Next = Ls with
                    {
                        BorderThickness = Val is not null && float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF)
                            ? MathF.Max(0.0f, ParsedF)
                            : null,
                    };
                    break;
                case "cornerRadius":
                    Next = Ls with
                    {
                        CornerRadius = Val,
                    };
                    break;
                case "fontSize":
                    Next = Ls with
                    {
                        FontSize = Val,
                    };
                    break;
                case "opacity":
                    Next = Ls with
                    {
                        Opacity = Val is not null && float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF)
                            ? Math.Clamp(ParsedF, 0.0f, 1.0f)
                            : null,
                    };
                    break;
            }
            return N with
            {
                LocalStyle = Next,
            };
        });
        return true;
    }

    private void EditSelectedNode(Func<UiWidgetNode, UiWidgetNode> Transform)
    {
        if (CurrentDocument is null)
        {
            return;
        }
        var Target = FindSelectedNode();
        if (Target is null)
        {
            return;
        }
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, Target.Id, Transform);
        CommitDocument(CurrentDocument.WithRoot(NextRoot));
    }

    private void AddWidgetNode(string TypeName, string? CustomWidgetType)
    {
        if (CurrentDocument is null)
        {
            return;
        }
        var Selected = FindSelectedNode() ?? CurrentDocument.Root;
        var ParentTarget = CanAcceptChildren(Selected.Type)
            ? Selected
            : (FindParentNode(CurrentDocument.Root, Selected.Id) ?? CurrentDocument.Root);

        var UsedIds = CurrentDocument.DescendantsAndSelf().Select(N => N.Id).ToHashSet(StringComparer.Ordinal);
        var NewId = NextUniqueId(UsedIds, TypeName.ToLowerInvariant());
        var NewProps = new UiWidgetPropsData();
        if (TypeName == "Text")
        {
            NewProps = NewProps with
            {
                Text = "Text",
            };
        }
        else if (TypeName == "Button")
        {
            NewProps = NewProps with
            {
                Text = "Button",
            };
        }
        else if (TypeName == "CheckBox")
        {
            NewProps = NewProps with
            {
                Text = "CheckBox",
            };
        }
        else if (TypeName == "CustomWidget")
        {
            NewProps = NewProps with
            {
                CustomWidgetType = CustomWidgetType ?? string.Empty,
            };
        }

        var NewNode = new UiWidgetNode
        {
            Id = NewId,
            Type = TypeName,
            Name = TypeName,
            Props = NewProps,
        };
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, ParentTarget.Id, P =>
        {
            var NextChildren = new List<UiWidgetNode>(P.Children)
            {
                NewNode,
            };
            return P with
            {
                Children = NextChildren,
            };
        });
        CommitDocument(CurrentDocument.WithRoot(NextRoot), NewId);
    }

    private void AddWidgetUseNode(string TargetAssetId)
    {
        if (CurrentDocument is null ||
            string.IsNullOrWhiteSpace(TargetAssetId) ||
            WouldReferenceCreateCycle(TargetAssetId))
        {
            return;
        }
        var TargetDesc = Context.Runtime.Assets?.Find(TargetAssetId);
        var DisplayName = string.IsNullOrWhiteSpace(TargetDesc?.Name) ? "SubWidget" : TargetDesc.Name.Trim();
        var RawPrefix = SanitizeDomId(DisplayName.ToLowerInvariant()).Trim('-');
        var IdPrefix = string.IsNullOrEmpty(RawPrefix) ? "widget-use" : RawPrefix;
        var Selected = FindSelectedNode() ?? CurrentDocument.Root;
        var ParentTarget = CanAcceptChildren(Selected.Type)
            ? Selected
            : (FindParentNode(CurrentDocument.Root, Selected.Id) ?? CurrentDocument.Root);

        var UsedIds = CurrentDocument.DescendantsAndSelf().Select(N => N.Id).ToHashSet(StringComparer.Ordinal);
        var NewId = NextUniqueId(UsedIds, IdPrefix);
        var NewNode = new UiWidgetNode
        {
            Id = NewId,
            Type = "WidgetUse",
            Name = DisplayName,
            Props = new UiWidgetPropsData
            {
                ComponentAsset = TargetAssetId,
            },
        };
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, ParentTarget.Id, P =>
        {
            var NextChildren = new List<UiWidgetNode>(P.Children)
            {
                NewNode,
            };
            return P with
            {
                Children = NextChildren,
            };
        });
        CommitDocument(CurrentDocument.WithRoot(NextRoot), NewId);
    }

    private void DeleteSelectedNode()
    {
        if (CurrentDocument is null || string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            return;
        }
        var Parent = FindParentNode(CurrentDocument.Root, SelectedNodeId);
        if (Parent is null)
        {
            return;
        }
        var TargetId = SelectedNodeId;
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, Parent.Id, P => P with
        {
            Children = P.Children.Where(C => !string.Equals(C.Id, TargetId, StringComparison.Ordinal)).ToList(),
        });
        CommitDocument(CurrentDocument.WithRoot(NextRoot), Parent.Id);
    }

    private void DuplicateSelectedNode()
    {
        if (CurrentDocument is null || string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            return;
        }
        var Parent = FindParentNode(CurrentDocument.Root, SelectedNodeId);
        var Source = FindSelectedNode();
        if (Parent is null || Source is null)
        {
            return;
        }
        var UsedIds = CurrentDocument.DescendantsAndSelf().Select(N => N.Id).ToHashSet(StringComparer.Ordinal);
        var Cloned = CloneWithUniqueIds(Source, UsedIds);
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, Parent.Id, P =>
        {
            var Next = new List<UiWidgetNode>(P.Children);
            var Index = Next.FindIndex(C => string.Equals(C.Id, Source.Id, StringComparison.Ordinal));
            Next.Insert(Index >= 0 ? Index + 1 : Next.Count, Cloned);
            return P with
            {
                Children = Next,
            };
        });
        CommitDocument(CurrentDocument.WithRoot(NextRoot), Cloned.Id);
    }

    private void MoveSelectedNode(int Delta)
    {
        if (CurrentDocument is null || string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            return;
        }
        var Parent = FindParentNode(CurrentDocument.Root, SelectedNodeId);
        if (Parent is null)
        {
            return;
        }
        var TargetId = SelectedNodeId;
        var NextRoot = ReplaceNodeRecursive(CurrentDocument.Root, Parent.Id, P =>
        {
            var Next = new List<UiWidgetNode>(P.Children);
            var Index = Next.FindIndex(C => string.Equals(C.Id, TargetId, StringComparison.Ordinal));
            var TargetIndex = Index + Delta;
            if (Index < 0 || TargetIndex < 0 || TargetIndex >= P.Children.Count)
            {
                return P;
            }
            var Item = Next[Index];
            Next.RemoveAt(Index);
            Next.Insert(TargetIndex, Item);
            return P with
            {
                Children = Next,
            };
        });
        CommitDocument(CurrentDocument.WithRoot(NextRoot));
    }

    private static bool CanAcceptChildren(string TypeName)
    {
        return TypeName is "Canvas" or "HorizontalStack" or "VerticalStack" or "Overlay" or "ScrollView" or
            "Panel" or "Button" or "If" or "Repeat" or "Slot";
    }

    private static string NextUniqueId(HashSet<string> Used, string Prefix)
    {
        var Index = 1;
        while (true)
        {
            var Candidate = $"{Prefix}-{Index}";
            if (Used.Add(Candidate))
            {
                return Candidate;
            }
            Index++;
        }
    }

    private static UiWidgetNode CloneWithUniqueIds(UiWidgetNode Source, HashSet<string> Used)
    {
        var ClonedId = NextUniqueId(Used, Source.Id + "-copy");
        var Children = new List<UiWidgetNode>(Source.Children.Count);
        for (var Index = 0; Index < Source.Children.Count; Index++)
        {
            Children.Add(CloneWithUniqueIds(Source.Children[Index], Used));
        }
        return Source with
        {
            Id = ClonedId,
            Children = Children,
        };
    }

    private static UiWidgetNode ReplaceNodeRecursive(
        UiWidgetNode Cursor,
        string TargetId,
        Func<UiWidgetNode, UiWidgetNode> Transform)
    {
        if (string.Equals(Cursor.Id, TargetId, StringComparison.Ordinal))
        {
            return Transform(Cursor);
        }
        var Changed = false;
        var NextChildren = new List<UiWidgetNode>(Cursor.Children.Count);
        for (var Index = 0; Index < Cursor.Children.Count; Index++)
        {
            var Child = Cursor.Children[Index];
            var Updated = ReplaceNodeRecursive(Child, TargetId, Transform);
            if (!ReferenceEquals(Updated, Child))
            {
                Changed = true;
            }
            NextChildren.Add(Updated);
        }
        return Changed
            ? Cursor with
            {
                Children = NextChildren,
            }
            : Cursor;
    }
}
