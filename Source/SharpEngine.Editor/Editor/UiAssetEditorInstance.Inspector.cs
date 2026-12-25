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
        Markup.Append("<div class=\"ui-toolbar-group\">");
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
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-toolbar-divider\"></div>");
        Markup.Append("<div class=\"ui-toolbar-group\">");
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomOut", "-", "editor.ui-zoom:out"));
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomReset", $"{MathF.Round(Zoom * 100.0f):0}%", "editor.ui-zoom:reset"));
        Markup.Append(UiEditorHostBridge.BuildButton("uiEditorZoomIn", "+", "editor.ui-zoom:in"));
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-toolbar-divider\"></div>");
        Markup.Append("<div class=\"ui-toolbar-group\">");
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
        Markup.Append("</div>");
        if (Doc is not null && Doc.DesignSamples.Count > 0)
        {
            var SampleOptions = Doc.DesignSamples.Keys
                .OrderBy(K => K, StringComparer.Ordinal)
                .Select(K => (Uri.EscapeDataString(K), K));
            Markup.Append("<div class=\"ui-toolbar-divider\"></div>");
            Markup.Append("<div class=\"ui-toolbar-group\">");
            Markup.Append("<span class=\"ui-toolbar-label\">Sample</span>");
            Markup.Append(UiValueEditors.ChoiceInput(
                "uiEditorSampleSelect",
                Uri.EscapeDataString(ActiveSampleName),
                SampleOptions,
                "editor.ui-sample:",
                false));
            Markup.Append("</div>");
        }
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-preview-controls\">")
            .Append("<div class=\"ui-toolbar-group\">")
            .Append("<span class=\"ui-toolbar-label\">Preview</span>")
            .Append(UiValueEditors.Input(new UiValueInput("uiPreviewWidth", PrevW.ToString(CultureInfo.InvariantCulture), "editor.ui-preview:width:", Kind: "integer")))
            .Append("<span class=\"ui-toolbar-label\">x</span>")
            .Append(UiValueEditors.Input(new UiValueInput("uiPreviewHeight", PrevH.ToString(CultureInfo.InvariantCulture), "editor.ui-preview:height:", Kind: "integer")))
            .Append("</div>")
            .Append("<div class=\"ui-toolbar-divider\"></div>")
            .Append("<div class=\"ui-toolbar-group\">")
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize720p", "720p", "editor.ui-preview-size:1280:720", true, PrevW == 1280 && PrevH == 720 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize1080p", "1080p", "editor.ui-preview-size:1920:1080", true, PrevW == 1920 && PrevH == 1080 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSize1440p", "1440p", "editor.ui-preview-size:2560:1440", true, PrevW == 2560 && PrevH == 1440 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSizeWide", "Wide", "editor.ui-preview-size:2560:1080", true, PrevW == 2560 && PrevH == 1080 ? "asset-button selected" : "asset-button"))
            .Append(UiEditorHostBridge.BuildButton("uiPreviewSizePortrait", "Portrait", "editor.ui-preview-size:720:1280", true, PrevW == 720 && PrevH == 1280 ? "asset-button selected" : "asset-button"))
            .Append("</div>")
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
            "Canvas" or "Overlay" or "ScrollView" or "SplitPanel" or "Panel" or "WrapStack" or "UniformGrid" => "control-container",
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
            "TreeView" or "ListView" => "list",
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
        ("Panel", "Panel", "Panel", ["Canvas", "Overlay", "HorizontalStack", "VerticalStack", "WrapStack", "UniformGrid", "ScrollView", "SplitPanel"]),
        ("Common", "Common", "Common", ["Panel", "Text", "Image", "Button", "CheckBox", "ProgressBar", "Slider"]),
        ("Input", "Input", "Input", ["TextInput", "NumberInput", "Select", "ColorPicker", "TreeView", "ListView"]),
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

    private static void AppendSectionCardHeader(
        StringBuilder Markup,
        string Title,
        string? Badge = null,
        string? HeaderActionsMarkup = null)
    {
        Markup.Append("<div class=\"ui-section-card\">");
        Markup.Append("<div class=\"ui-section-header\">");
        Markup.Append("<span class=\"ui-section-header-title\">")
            .Append(AssetEditorInstanceUtilities.Escape(Title))
            .Append("</span>");
        if (!string.IsNullOrEmpty(Badge))
        {
            Markup.Append("<span class=\"ui-section-badge\">")
                .Append(AssetEditorInstanceUtilities.Escape(Badge))
                .Append("</span>");
        }
        if (!string.IsNullOrEmpty(HeaderActionsMarkup))
        {
            Markup.Append("<div class=\"ui-section-header-actions\">")
                .Append(HeaderActionsMarkup)
                .Append("</div>");
        }
        Markup.Append("</div>");
    }

    private void AppendDocumentInspectorSection(StringBuilder Markup, UiDocumentAsset Doc)
    {
        AppendSectionCardHeader(Markup, "Screen Document");
        Markup.Append("<div class=\"ui-section-body\">");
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
        Markup.Append("</div></div>");

        AppendSectionCardHeader(Markup, "Controller & Bindings");
        Markup.Append("<div class=\"ui-section-body\">");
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

        var MissingCount = 0;
        if (ActiveCtrlMeta is not null && ActiveCtrlMeta.WidgetSlots.Count > 0)
        {
            var BoundCount = 0;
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
        }
        Markup.Append("</div>");
        Markup.Append("<div class=\"ui-card-footer-actions\">")
            .Append(UiEditorHostBridge.BuildButton(
                "uiDocCreateController",
                "Create C# Controller",
                "editor.ui-doc:createController",
                !IsReadOnly && !string.IsNullOrWhiteSpace(Context.Runtime.ProjectRoot),
                "asset-button ui-btn-compact"));
        if (MissingCount > 0)
        {
            Markup.Append(UiEditorHostBridge.BuildButton(
                "uiDocSyncControllerSlots",
                $"Create Missing Bound Widgets ({MissingCount})",
                "editor.ui-doc:syncControllerSlots",
                !IsReadOnly,
                "asset-button ui-btn-compact"));
        }
        Markup.Append("</div></div>");

        AppendSectionCardHeader(Markup, "Style Sheets");
        Markup.Append("<div class=\"ui-section-body ui-checklist-body\">");
        var AvailableStyles = UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiStyle", string.Empty)
            .Where(Option => !string.IsNullOrEmpty(Option.Id))
            .ToArray();
        if (AvailableStyles.Length == 0)
        {
            Markup.Append("<div class=\"ui-section-empty\">No style sheets available.</div>");
        }
        else
        {
            for (var Index = 0; Index < AvailableStyles.Length; Index++)
            {
                var Option = AvailableStyles[Index];
                var Attached = Doc.Styles.Contains(Option.Id, StringComparer.OrdinalIgnoreCase);
                Markup.Append(UiValueEditors.Boolean(
                    Option.Label,
                    "uiDocStyle-" + Uri.EscapeDataString(Option.Id),
                    Attached,
                    "editor.ui-doc:toggleStyle:" + Option.Id,
                    IsReadOnly));
            }
        }
        Markup.Append("</div></div>");

        AppendAnimationsSection(Markup, Doc);
    }

    private void AppendAnimationsSection(StringBuilder Markup, UiDocumentAsset Doc)
    {
        var StopButtonMarkup = UiEditorHostBridge.BuildButton(
            "uiAnimStopAll",
            "Stop",
            "editor.ui-anim:stopAll",
            true,
            "asset-button ui-btn-compact");
        AppendSectionCardHeader(Markup, "Animations", HeaderActionsMarkup: StopButtonMarkup);
        Markup.Append("<div class=\"ui-card-subbar\">")
            .Append(UiEditorHostBridge.BuildButton("uiAnimPresetFadeIn", "+ FadeIn", "editor.ui-anim:preset:FadeIn", !IsReadOnly, "asset-button ui-btn-compact"))
            .Append(UiEditorHostBridge.BuildButton("uiAnimPresetPopIn", "+ PopIn", "editor.ui-anim:preset:PopIn", !IsReadOnly, "asset-button ui-btn-compact"))
            .Append(UiEditorHostBridge.BuildButton("uiAnimPresetPulse", "+ Pulse", "editor.ui-anim:preset:Pulse", !IsReadOnly, "asset-button ui-btn-compact"))
            .Append("</div>");
        Markup.Append("<div class=\"ui-section-body\">");

        if (Doc.Animations.Count == 0)
        {
            Markup.Append("<div class=\"ui-section-empty\">No animations authored. Add a preset or define \"animations\" in .sui.</div>");
            Markup.Append("</div></div>");
            return;
        }

        var TargetOptions = Doc.DescendantsAndSelf()
            .Where(Node => !string.IsNullOrWhiteSpace(Node.Id))
            .Select(Node => (Node.Id, $"{(string.IsNullOrWhiteSpace(Node.Name) ? Node.Id : Node.Name)} (#{Node.Id})"))
            .ToArray();
        var PropertyOptions = new (string Id, string Label)[]
        {
            ("Opacity", "Opacity"),
            ("OffsetX", "OffsetX"),
            ("OffsetY", "OffsetY"),
            ("Scale", "Scale"),
            ("BackgroundColor", "BackgroundColor"),
            ("TextColor", "TextColor"),
            ("BorderColor", "BorderColor"),
        };
        var EasingOptions = new (string Id, string Label)[]
        {
            ("SmoothStep", "SmoothStep"),
            ("Linear", "Linear"),
            ("EaseIn", "EaseIn"),
            ("EaseOut", "EaseOut"),
            ("EaseInOut", "EaseInOut"),
            ("BackOut", "BackOut"),
        };

        for (var ClipIndex = 0; ClipIndex < Doc.Animations.Count; ClipIndex++)
        {
            var Clip = Doc.Animations[ClipIndex];
            var Tracks = Clip.Tracks ?? Array.Empty<UiAnimationTrackData>();
            Markup.Append("<div class=\"ui-subcard ui-behavior-card\">");
            Markup.Append("<div class=\"ui-subcard-header ui-behavior-card-header\">")
                .Append("<span class=\"ui-subcard-title\">")
                .Append(AssetEditorInstanceUtilities.Escape($"{Clip.Name} ({Clip.Duration:0.##}s)"))
                .Append("</span>")
                .Append("<div class=\"ui-subcard-actions\">")
                .Append(UiEditorHostBridge.BuildButton(
                    $"uiAnimPlay-{ClipIndex}",
                    "Preview",
                    $"editor.ui-anim:play:{ClipIndex}",
                    true,
                    "asset-button ui-btn-compact"))
                .Append(UiEditorHostBridge.BuildButton(
                    $"uiAnimRemove-{ClipIndex}",
                    "Remove",
                    $"editor.ui-anim:remove:{ClipIndex}",
                    !IsReadOnly,
                    "asset-button ui-btn-compact ui-btn-danger"))
                .Append("</div>")
                .Append("</div>");

            Markup.Append("<div class=\"ui-subcard-body\">");
            Markup.Append(AssetEditorInstanceUtilities.Field(
                "Clip Name",
                Clip.Name,
                $"editor.ui-anim:name:{ClipIndex}:",
                IsReadOnly,
                Id: $"uiAnimName-{ClipIndex}"));
            Markup.Append(UiValueEditors.Number(
                "Duration (s)",
                new UiValueInput(
                    $"uiAnimDur-{ClipIndex}",
                    Clip.Duration.ToString("0.###", CultureInfo.InvariantCulture),
                    $"editor.ui-anim:duration:{ClipIndex}:",
                    IsReadOnly,
                    "number")));
            Markup.Append(UiValueEditors.Boolean(
                "AutoPlay",
                $"uiAnimAutoPlay-{ClipIndex}",
                Clip.AutoPlay,
                $"editor.ui-anim:toggleAutoPlay:{ClipIndex}",
                IsReadOnly));
            Markup.Append(UiValueEditors.Boolean(
                "Loop",
                $"uiAnimLoop-{ClipIndex}",
                Clip.Loop,
                $"editor.ui-anim:toggleLoop:{ClipIndex}",
                IsReadOnly));
            Markup.Append("</div>");

            for (var TrackIndex = 0; TrackIndex < Tracks.Count; TrackIndex++)
            {
                var Track = Tracks[TrackIndex];
                var IsColorProp = Track.Property.EndsWith("Color", StringComparison.Ordinal);
                var StartText = Track.Keyframes.Count > 0
                    ? (IsColorProp
                        ? (Track.Keyframes[0].Color ?? "#ffffff")
                        : (Track.Keyframes[0].Value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "0"))
                    : (IsColorProp ? "#ffffff" : "0");
                var EndText = Track.Keyframes.Count > 1
                    ? (IsColorProp
                        ? (Track.Keyframes[Track.Keyframes.Count - 1].Color ?? "#ffffff")
                        : (Track.Keyframes[Track.Keyframes.Count - 1].Value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "1"))
                    : StartText;
                var EndEasing = Track.Keyframes.Count > 0
                    ? Track.Keyframes[Track.Keyframes.Count - 1].Easing
                    : "SmoothStep";

                Markup.Append("<div class=\"ui-track-block\">");
                Markup.Append("<div class=\"ui-track-header\"><span>")
                    .Append(AssetEditorInstanceUtilities.Escape($"Track {TrackIndex + 1}"))
                    .Append("</span>")
                    .Append(UiEditorHostBridge.BuildButton(
                        $"uiAnimDelTrack-{ClipIndex}-{TrackIndex}",
                        "Remove",
                        $"editor.ui-anim:removeTrack:{ClipIndex}:{TrackIndex}",
                        !IsReadOnly,
                        "asset-button ui-btn-compact ui-btn-danger"))
                    .Append("</div>");
                Markup.Append("<div class=\"ui-subcard-body\">");
                Markup.Append(UiValueEditors.Choice(
                    "Target",
                    $"uiAnimTarget-{ClipIndex}-{TrackIndex}",
                    Track.TargetId,
                    TargetOptions,
                    $"editor.ui-anim:trackTarget:{ClipIndex}:{TrackIndex}:",
                    IsReadOnly));
                Markup.Append(UiValueEditors.Choice(
                    "Property",
                    $"uiAnimProp-{ClipIndex}-{TrackIndex}",
                    Track.Property,
                    PropertyOptions,
                    $"editor.ui-anim:trackProp:{ClipIndex}:{TrackIndex}:",
                    IsReadOnly));
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "Start Value",
                    StartText,
                    $"editor.ui-anim:trackStart:{ClipIndex}:{TrackIndex}:",
                    IsReadOnly,
                    Id: $"uiAnimStart-{ClipIndex}-{TrackIndex}"));
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "End Value",
                    EndText,
                    $"editor.ui-anim:trackEnd:{ClipIndex}:{TrackIndex}:",
                    IsReadOnly,
                    Id: $"uiAnimEnd-{ClipIndex}-{TrackIndex}"));
                Markup.Append(UiValueEditors.Choice(
                    "Easing",
                    $"uiAnimEase-{ClipIndex}-{TrackIndex}",
                    EndEasing,
                    EasingOptions,
                    $"editor.ui-anim:trackEase:{ClipIndex}:{TrackIndex}:",
                    IsReadOnly));
                Markup.Append("</div></div>");
            }

            Markup.Append("<div class=\"ui-subcard-footer\">")
                .Append(UiEditorHostBridge.BuildButton(
                    $"uiAnimAddTrack-{ClipIndex}",
                    "+ Add Track",
                    $"editor.ui-anim:addTrack:{ClipIndex}",
                    !IsReadOnly,
                    "asset-button ui-btn-compact"))
                .Append("</div>");
            Markup.Append("</div>");
        }
        Markup.Append("</div></div>");
    }

    private void AppendSelectedNodeSection(
        StringBuilder Markup,
        UiDocumentAsset Doc,
        UiWidgetNode Node,
        UiWidgetNode? Parent)
    {
        AppendSectionCardHeader(Markup, $"Widget: {Node.Id}", Badge: Node.Type);
        Markup.Append("<div class=\"ui-section-body\">");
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
        Markup.Append("</div></div>");

        AppendSlotSection(Markup, Node.Slot, Parent?.Type);
        AppendPropsSection(Markup, Doc, Node);
        AppendBehaviorsSection(Markup, Node);
        AppendLocalStyleSection(Markup, Node);
        AppendBindingsAndCommandSection(Markup, Doc, Node);
    }

    private void AppendSlotSection(StringBuilder Markup, UiWidgetSlotData Slot, string? ParentType)
    {
        AppendSectionCardHeader(Markup, "Layout Slot");
        Markup.Append("<div class=\"ui-section-body\">");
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
        Markup.Append("</div></div>");
    }

    private void AppendPropsSection(StringBuilder Markup, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        var Props = Node.Props;
        AppendSectionCardHeader(Markup, "Widget Properties");
        Markup.Append("<div class=\"ui-section-body\">");
        var BodyStartLength = Markup.Length;
        switch (Node.Type)
        {
            case "HorizontalStack":
            case "VerticalStack":
            case "WrapStack":
            case "UniformGrid":
            case "Repeat":
                Markup.Append(UiValueEditors.Number("Gap", new UiValueInput("uiPropGap", (Props.Gap ?? 4.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:gap:", IsReadOnly, "number")));
                if (Node.Type == "UniformGrid")
                {
                    Markup.Append(UiValueEditors.Number("Columns", new UiValueInput("uiPropColumns", (Props.Columns ?? 4).ToString(CultureInfo.InvariantCulture), "editor.ui-prop:columns:", IsReadOnly, "integer")));
                }
                if (Node.Type == "Repeat")
                {
                    Markup.Append(AssetEditorInstanceUtilities.Field("Items Path", Props.ItemsPath ?? string.Empty, "editor.ui-prop:itemsPath:", IsReadOnly, Id: "uiPropItemsPath"));
                }
                break;
            case "SplitPanel":
            {
                var OrientationValue = string.Equals(Props.Orientation, "vertical", StringComparison.OrdinalIgnoreCase)
                    ? "vertical"
                    : "horizontal";
                var OrientationOptions = new[]
                {
                    ("horizontal", "Horizontal (Left / Right)"),
                    ("vertical", "Vertical (Top / Bottom)"),
                };
                Markup.Append(UiValueEditors.Choice("Orientation", "uiPropOrientation", OrientationValue, OrientationOptions, "editor.ui-prop:orientation:", IsReadOnly));
                Markup.Append(UiValueEditors.Number("Split Ratio", new UiValueInput("uiPropSplitRatio", (Props.SplitRatio ?? 0.5f).ToString("0.###", CultureInfo.InvariantCulture), "editor.ui-prop:splitRatio:", IsReadOnly, "number")));
                Markup.Append(UiValueEditors.Number("Min First", new UiValueInput("uiPropMinFirstSize", (Props.MinFirstSize ?? 80.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:minFirstSize:", IsReadOnly, "number")));
                Markup.Append(UiValueEditors.Number("Min Second", new UiValueInput("uiPropMinSecondSize", (Props.MinSecondSize ?? 80.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:minSecondSize:", IsReadOnly, "number")));
                break;
            }
            case "ListView":
                Markup.Append(AssetEditorInstanceUtilities.Field("Items Path", Props.ItemsPath ?? string.Empty, "editor.ui-prop:itemsPath:", IsReadOnly, Id: "uiPropItemsPath"));
                Markup.Append(UiValueEditors.Number("Item Height", new UiValueInput("uiPropItemHeight", (Props.ItemHeight ?? 32.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:itemHeight:", IsReadOnly, "number")));
                Markup.Append(UiValueEditors.Number("Gap", new UiValueInput("uiPropGap", (Props.Gap ?? 2.0f).ToString("0.##", CultureInfo.InvariantCulture), "editor.ui-prop:gap:", IsReadOnly, "number")));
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
                Markup.Append(AssetEditorInstanceUtilities.Field(
                    "9-Slice Margins",
                    Props.NineSliceMargins.HasValue
                        ? $"{Props.NineSliceMargins.Value.Left:0.##}, {Props.NineSliceMargins.Value.Top:0.##}, {Props.NineSliceMargins.Value.Right:0.##}, {Props.NineSliceMargins.Value.Bottom:0.##}"
                        : string.Empty,
                    "editor.ui-prop:nineSliceMargins:",
                    IsReadOnly,
                    Hint: "L, T, R, B",
                    Id: "uiPropNineSlice"));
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
        if (Markup.Length == BodyStartLength)
        {
            Markup.Append("<div class=\"ui-section-empty\">No widget-specific properties</div>");
        }
        Markup.Append("</div></div>");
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
        AppendSectionCardHeader(Markup, "Behaviors");
        Markup.Append("<div class=\"ui-section-body\">");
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
            Markup.Append("<div class=\"ui-subcard ui-behavior-card\">");
            Markup.Append("<div class=\"ui-subcard-header ui-behavior-card-header\">")
                .Append("<span class=\"ui-subcard-title\">")
                .Append(AssetEditorInstanceUtilities.Escape(Header))
                .Append("</span>")
                .Append("<div class=\"ui-subcard-actions\">")
                .Append(UiEditorHostBridge.BuildButton(
                    "uiBehaviorRemove-" + SafeType,
                    "Remove",
                    "editor.ui-behavior:remove:" + EscType,
                    !IsReadOnly,
                    "asset-button ui-btn-compact ui-btn-danger"))
                .Append("</div>")
                .Append("</div>");
            if (Registered && Meta is not null && Meta.Properties.Count > 0)
            {
                Markup.Append("<div class=\"ui-subcard-body\">");
                AppendTypedPropertyEditors(
                    Markup,
                    Meta.Properties,
                    Attachment.Properties,
                    "uiBehaviorProp-" + SafeType + "-",
                    "editor.ui-behavior:prop:" + EscType + ":");
                Markup.Append("</div>");
            }
            Markup.Append("</div>");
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
        Markup.Append("</div></div>");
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
        AppendSectionCardHeader(Markup, "Local Style Overrides");
        Markup.Append("<div class=\"ui-section-body\">");
        Markup.Append(AssetEditorInstanceUtilities.Field("Background", Ls.BackgroundColor ?? string.Empty, "editor.ui-local:backgroundColor:", IsReadOnly, Id: "uiLocalBg"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Text Color", Ls.TextColor ?? string.Empty, "editor.ui-local:textColor:", IsReadOnly, Id: "uiLocalText"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Border Color", Ls.BorderColor ?? string.Empty, "editor.ui-local:borderColor:", IsReadOnly, Id: "uiLocalBorder"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Border Thickness", Ls.BorderThickness.HasValue ? Ls.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty, "editor.ui-local:borderThickness:", IsReadOnly, Id: "uiLocalBorderW"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Corner Radius", Ls.CornerRadius ?? string.Empty, "editor.ui-local:cornerRadius:", IsReadOnly, Id: "uiLocalRadius"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Font Size", Ls.FontSize ?? string.Empty, "editor.ui-local:fontSize:", IsReadOnly, Id: "uiLocalFontSize"));
        Markup.Append(AssetEditorInstanceUtilities.Field("Opacity", Ls.Opacity.HasValue ? Ls.Opacity.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty, "editor.ui-local:opacity:", IsReadOnly, Id: "uiLocalOpacity"));
        Markup.Append("</div></div>");
    }

    private void AppendBindingsAndCommandSection(StringBuilder Markup, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        AppendSectionCardHeader(Markup, "MVVM Bindings & Commands");
        Markup.Append("<div class=\"ui-section-body\">");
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
        Markup.Append("</div></div>");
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
        if (Action.StartsWith("editor.ui-anim:", StringComparison.Ordinal))
        {
            return HandleAnimationAction(Action["editor.ui-anim:".Length..]);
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
        if (string.Equals(Payload, "createController", StringComparison.Ordinal))
        {
            return ScaffoldCSharpControllerForDocument(Doc);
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
            CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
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
                    CommitDocument(UiDocumentAsset.Create(Val, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
                }
                return true;
            case "refWidth":
            {
                float W;
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out W) && W > 64.0f)
                {
                    CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, new UiSize(W, Doc.ReferenceSize.Height), Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
                }
                return true;
            }
            case "refHeight":
            {
                float H;
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out H) && H > 64.0f)
                {
                    CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, new UiSize(Doc.ReferenceSize.Width, H), Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
                }
                return true;
            }
            case "theme":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, string.IsNullOrEmpty(Val) ? null : Val, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
                return true;
            case "contract":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, string.IsNullOrEmpty(Val) ? null : Val, Doc.Parameters, Doc.DesignSamples, Doc.Controller, Doc.Animations));
                return true;
            case "controller":
                CommitDocument(UiDocumentAsset.Create(Doc.Name, Doc.Root, Doc.ReferenceSize, Doc.Theme, Doc.Styles, Doc.ViewModelContract, Doc.Parameters, Doc.DesignSamples, string.IsNullOrEmpty(Val) ? null : Val, Doc.Animations));
                return true;
        }
        return false;
    }

    private bool HandleAnimationAction(string Payload)
    {
        var Doc = CurrentDocument;
        if (Doc is null)
        {
            return false;
        }
        if (string.Equals(Payload, "stopAll", StringComparison.Ordinal))
        {
            ActiveScreenInstance?.StopAllDocumentAnimations(ResetTargets: true);
            UpdateCanvas(0.0f);
            return true;
        }
        if (Payload.StartsWith("play:", StringComparison.Ordinal))
        {
            int Index;
            if (int.TryParse(Payload["play:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Index) &&
                Index >= 0 && Index < Doc.Animations.Count && ActiveScreenInstance is not null)
            {
                ActiveScreenInstance.StopAllDocumentAnimations(ResetTargets: true);
                ActiveScreenInstance.PlayDocumentAnimation(Doc.Animations[Index].Name, Restart: true, Reverse: false);
                UpdateCanvas(0.016f);
            }
            return true;
        }
        if (IsReadOnly)
        {
            return false;
        }

        if (Payload.StartsWith("preset:", StringComparison.Ordinal))
        {
            var PresetName = Payload["preset:".Length..].Trim();
            var Selected = FindSelectedNode();
            var TargetNode = Selected is not null && !string.Equals(Selected.Id, Doc.Root.Id, StringComparison.Ordinal)
                ? Selected
                : (Doc.Root.Children.Count > 0 ? Doc.Root.Children[0] : Doc.Root);
            var TargetId = TargetNode.Id;
            var BaseName = PresetName;
            var ClipName = BaseName;
            var Suffix = 2;
            while (Doc.Animations.Any(Existing => string.Equals(Existing.Name, ClipName, StringComparison.OrdinalIgnoreCase)))
            {
                ClipName = BaseName + Suffix.ToString(CultureInfo.InvariantCulture);
                Suffix++;
            }

            UiAnimationClipData NewClip = PresetName switch
            {
                "PopIn" => new UiAnimationClipData(
                    ClipName,
                    0.28f,
                    false,
                    true,
                    [
                        new UiAnimationTrackData(TargetId, "Opacity", [new UiAnimationKeyframeData(0.0f, 0.0f), new UiAnimationKeyframeData(0.28f, 1.0f, Easing: "EaseOut")]),
                        new UiAnimationTrackData(TargetId, "Scale", [new UiAnimationKeyframeData(0.0f, 0.88f), new UiAnimationKeyframeData(0.28f, 1.0f, Easing: "BackOut")]),
                    ]),
                "Pulse" => new UiAnimationClipData(
                    ClipName,
                    0.8f,
                    true,
                    false,
                    [
                        new UiAnimationTrackData(TargetId, "Scale", [new UiAnimationKeyframeData(0.0f, 1.0f), new UiAnimationKeyframeData(0.4f, 1.05f, Easing: "EaseInOut"), new UiAnimationKeyframeData(0.8f, 1.0f, Easing: "EaseInOut")]),
                    ]),
                _ => new UiAnimationClipData(
                    ClipName,
                    0.25f,
                    false,
                    true,
                    [
                        new UiAnimationTrackData(TargetId, "Opacity", [new UiAnimationKeyframeData(0.0f, 0.0f), new UiAnimationKeyframeData(0.25f, 1.0f, Easing: "EaseOut")]),
                    ]),
            };

            var NextClips = new List<UiAnimationClipData>(Doc.Animations)
            {
                NewClip,
            };
            CommitAnimations(Doc, NextClips);
            return true;
        }

        if (Payload.StartsWith("remove:", StringComparison.Ordinal))
        {
            int Index;
            if (int.TryParse(Payload["remove:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Index) &&
                Index >= 0 && Index < Doc.Animations.Count)
            {
                var NextClips = new List<UiAnimationClipData>(Doc.Animations);
                NextClips.RemoveAt(Index);
                CommitAnimations(Doc, NextClips);
            }
            return true;
        }
        if (Payload.StartsWith("toggleAutoPlay:", StringComparison.Ordinal))
        {
            int Index;
            if (int.TryParse(Payload["toggleAutoPlay:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Index) &&
                Index >= 0 && Index < Doc.Animations.Count)
            {
                var NextClips = new List<UiAnimationClipData>(Doc.Animations);
                NextClips[Index] = NextClips[Index] with
                {
                    AutoPlay = !NextClips[Index].AutoPlay,
                };
                CommitAnimations(Doc, NextClips);
            }
            return true;
        }
        if (Payload.StartsWith("toggleLoop:", StringComparison.Ordinal))
        {
            int Index;
            if (int.TryParse(Payload["toggleLoop:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Index) &&
                Index >= 0 && Index < Doc.Animations.Count)
            {
                var NextClips = new List<UiAnimationClipData>(Doc.Animations);
                NextClips[Index] = NextClips[Index] with
                {
                    Loop = !NextClips[Index].Loop,
                };
                CommitAnimations(Doc, NextClips);
            }
            return true;
        }
        if (Payload.StartsWith("addTrack:", StringComparison.Ordinal))
        {
            int Index;
            if (int.TryParse(Payload["addTrack:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Index) &&
                Index >= 0 && Index < Doc.Animations.Count)
            {
                var Selected = FindSelectedNode() ?? Doc.Root;
                var Clip = Doc.Animations[Index];
                var Tracks = new List<UiAnimationTrackData>(Clip.Tracks ?? Array.Empty<UiAnimationTrackData>())
                {
                    new UiAnimationTrackData(
                        Selected.Id,
                        "OffsetY",
                        [new UiAnimationKeyframeData(0.0f, 12.0f), new UiAnimationKeyframeData(Clip.Duration, 0.0f, Easing: "EaseOut")]),
                };
                var NextClips = new List<UiAnimationClipData>(Doc.Animations);
                NextClips[Index] = Clip with
                {
                    Tracks = Tracks,
                };
                CommitAnimations(Doc, NextClips);
            }
            return true;
        }

        if (Payload.StartsWith("removeTrack:", StringComparison.Ordinal))
        {
            var Parts = Payload["removeTrack:".Length..].Split(':', 2);
            int ClipIdx;
            int TrackIdx;
            if (Parts.Length == 2 &&
                int.TryParse(Parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out ClipIdx) &&
                int.TryParse(Parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out TrackIdx) &&
                ClipIdx >= 0 && ClipIdx < Doc.Animations.Count)
            {
                var Clip = Doc.Animations[ClipIdx];
                var Tracks = new List<UiAnimationTrackData>(Clip.Tracks ?? Array.Empty<UiAnimationTrackData>());
                if (TrackIdx >= 0 && TrackIdx < Tracks.Count)
                {
                    Tracks.RemoveAt(TrackIdx);
                    var NextClips = new List<UiAnimationClipData>(Doc.Animations);
                    NextClips[ClipIdx] = Clip with
                    {
                        Tracks = Tracks,
                    };
                    CommitAnimations(Doc, NextClips);
                }
            }
            return true;
        }

        var FirstColon = Payload.IndexOf(':');
        if (FirstColon <= 0)
        {
            return false;
        }
        var Cmd = Payload[..FirstColon];
        var Rest = Payload[(FirstColon + 1)..];
        if (Cmd is "name" or "duration")
        {
            var SecondColon = Rest.IndexOf(':');
            if (SecondColon <= 0)
            {
                return true;
            }
            int ClipIdx;
            if (!int.TryParse(Rest[..SecondColon], NumberStyles.Integer, CultureInfo.InvariantCulture, out ClipIdx) ||
                ClipIdx < 0 || ClipIdx >= Doc.Animations.Count)
            {
                return true;
            }
            var Value = Rest[(SecondColon + 1)..].Trim();
            var NextClips = new List<UiAnimationClipData>(Doc.Animations);
            if (Cmd == "name" && !string.IsNullOrWhiteSpace(Value))
            {
                NextClips[ClipIdx] = NextClips[ClipIdx] with
                {
                    Name = Value,
                };
                CommitAnimations(Doc, NextClips);
            }
            else if (Cmd == "duration")
            {
                float Dur;
                if (float.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out Dur) &&
                    float.IsFinite(Dur) && Dur > 0.01f)
                {
                    NextClips[ClipIdx] = NextClips[ClipIdx] with
                    {
                        Duration = Math.Clamp(Dur, 0.05f, 60.0f),
                    };
                    CommitAnimations(Doc, NextClips);
                }
            }
            return true;
        }

        if (Cmd is "trackTarget" or "trackProp" or "trackStart" or "trackEnd" or "trackEase")
        {
            var Parts = Rest.Split(':', 3);
            int ClipIdx;
            int TrackIdx;
            if (Parts.Length < 3 ||
                !int.TryParse(Parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out ClipIdx) ||
                !int.TryParse(Parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out TrackIdx) ||
                ClipIdx < 0 || ClipIdx >= Doc.Animations.Count)
            {
                return true;
            }
            var Clip = Doc.Animations[ClipIdx];
            var Tracks = new List<UiAnimationTrackData>(Clip.Tracks ?? Array.Empty<UiAnimationTrackData>());
            if (TrackIdx < 0 || TrackIdx >= Tracks.Count)
            {
                return true;
            }
            var Track = Tracks[TrackIdx];
            var Value = Parts[2].Trim();
            var Keys = new List<UiAnimationKeyframeData>(Track.Keyframes);
            if (Keys.Count == 0)
            {
                Keys.Add(new UiAnimationKeyframeData(0.0f, 0.0f));
            }
            if (Keys.Count == 1)
            {
                Keys.Add(new UiAnimationKeyframeData(Clip.Duration, 1.0f));
            }

            if (Cmd == "trackTarget" && !string.IsNullOrWhiteSpace(Value))
            {
                Track = Track with
                {
                    TargetId = Value,
                };
            }
            else if (Cmd == "trackProp" && !string.IsNullOrWhiteSpace(Value))
            {
                var IsColor = Value.EndsWith("Color", StringComparison.Ordinal);
                Track = Track with
                {
                    Property = Value,
                    Keyframes = IsColor
                        ? [new UiAnimationKeyframeData(0.0f, Color: "#1e293b"), new UiAnimationKeyframeData(Clip.Duration, Color: "#3b82f6")]
                        : [new UiAnimationKeyframeData(0.0f, 0.0f), new UiAnimationKeyframeData(Clip.Duration, 1.0f)],
                };
            }
            else if (Cmd == "trackStart")
            {
                var IsColor = Track.Property.EndsWith("Color", StringComparison.Ordinal);
                if (IsColor)
                {
                    Keys[0] = Keys[0] with
                    {
                        Color = Value,
                        Value = null,
                    };
                }
                else
                {
                    float Parsed;
                    if (float.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed))
                    {
                        Keys[0] = Keys[0] with
                        {
                            Value = Parsed,
                            Color = null,
                        };
                    }
                }
                Track = Track with
                {
                    Keyframes = Keys,
                };
            }
            else if (Cmd == "trackEnd")
            {
                var LastIdx = Keys.Count - 1;
                var IsColor = Track.Property.EndsWith("Color", StringComparison.Ordinal);
                if (IsColor)
                {
                    Keys[LastIdx] = Keys[LastIdx] with
                    {
                        Time = Clip.Duration,
                        Color = Value,
                        Value = null,
                    };
                }
                else
                {
                    float Parsed;
                    if (float.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed))
                    {
                        Keys[LastIdx] = Keys[LastIdx] with
                        {
                            Time = Clip.Duration,
                            Value = Parsed,
                            Color = null,
                        };
                    }
                }
                Track = Track with
                {
                    Keyframes = Keys,
                };
            }
            else if (Cmd == "trackEase" && !string.IsNullOrWhiteSpace(Value))
            {
                var LastIdx = Keys.Count - 1;
                Keys[LastIdx] = Keys[LastIdx] with
                {
                    Easing = Value,
                };
                Track = Track with
                {
                    Keyframes = Keys,
                };
            }

            Tracks[TrackIdx] = Track;
            var NextClips = new List<UiAnimationClipData>(Doc.Animations);
            NextClips[ClipIdx] = Clip with
            {
                Tracks = Tracks,
            };
            CommitAnimations(Doc, NextClips);
            return true;
        }

        return false;
    }

    private void CommitAnimations(UiDocumentAsset Doc, IReadOnlyList<UiAnimationClipData> Clips)
    {
        CommitDocument(UiDocumentAsset.Create(
            Doc.Name,
            Doc.Root,
            Doc.ReferenceSize,
            Doc.Theme,
            Doc.Styles,
            Doc.ViewModelContract,
            Doc.Parameters,
            Doc.DesignSamples,
            Doc.Controller,
            Clips));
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

    private bool ScaffoldCSharpControllerForDocument(UiDocumentAsset Doc)
    {
        if (Document.IsReadOnly)
        {
            return false;
        }
        var Modules = Context.Runtime.GetSourceModules();
        SourceModule? RuntimeModule = null;
        for (var Index = 0; Index < Modules.Count; Index++)
        {
            if (string.Equals(Modules[Index].Type, "Runtime", StringComparison.OrdinalIgnoreCase))
            {
                RuntimeModule = Modules[Index];
                break;
            }
        }
        if (RuntimeModule is null)
        {
            Context.Runtime.SetEditorStatus("Open a project with a Runtime Module before creating a C# UI Controller");
            return false;
        }

        var RawTitle = Path.GetFileNameWithoutExtension(Context.Asset.RelativePath);
        if (string.IsNullOrWhiteSpace(RawTitle))
        {
            RawTitle = Doc.Name;
        }
        var BaseName = ToPascalIdentifier(RawTitle, "Screen");
        if (!BaseName.EndsWith("Controller", StringComparison.Ordinal))
        {
            BaseName += "Controller";
        }

        var BoundWidgets = CollectScaffoldBoundWidgets(Doc.Root);
        var CandidateName = BaseName;
        var CandidateTypeId = CSharpSourceCreation.BuildLowerContractId(RuntimeModule.RootNamespace, CandidateName);
        if (UiControllerRegistry.TryGetMetadata(CandidateTypeId, out _))
        {
            CommitDocument(UiDocumentAsset.Create(
                Doc.Name,
                Doc.Root,
                Doc.ReferenceSize,
                Doc.Theme,
                Doc.Styles,
                Doc.ViewModelContract,
                Doc.Parameters,
                Doc.DesignSamples,
                CandidateTypeId,
                Doc.Animations));
            Context.Runtime.SetEditorStatus($"Bound existing UI Controller '{CandidateTypeId}'");
            return true;
        }

        CreateSourceResult Result = new(1, false, "SOURCE_CREATE_REJECTED", "Could not create C# Controller");
        for (var Attempt = 1; Attempt <= 16; Attempt++)
        {
            CandidateName = Attempt == 1 ? BaseName : BaseName + Attempt.ToString(CultureInfo.InvariantCulture);
            CandidateTypeId = CSharpSourceCreation.BuildLowerContractId(RuntimeModule.RootNamespace, CandidateName);
            Result = Context.Runtime.CreateCSharpSource(new CreateSourceRequest(
                RuntimeModule.ProjectPath,
                "UI",
                CandidateName,
                "ui-controller",
                CustomTypeId: CandidateTypeId,
                BoundWidgets: BoundWidgets));
            if (Result.Success ||
                Result.Message.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) < 0)
            {
                break;
            }
        }

        if (!Result.Success)
        {
            Context.Runtime.SetEditorStatus($"Create C# Controller failed: {Result.Message}");
            return false;
        }

        var BoundTypeId = !string.IsNullOrWhiteSpace(Result.ComponentTypeId) ? Result.ComponentTypeId! : CandidateTypeId;
        CommitDocument(UiDocumentAsset.Create(
            Doc.Name,
            Doc.Root,
            Doc.ReferenceSize,
            Doc.Theme,
            Doc.Styles,
            Doc.ViewModelContract,
            Doc.Parameters,
            Doc.DesignSamples,
            BoundTypeId,
            Doc.Animations));
        Context.Runtime.SetEditorStatus($"Created {CandidateName}.cs ({BoundTypeId}); project build queued");
        return true;
    }

    private static IReadOnlyList<ScaffoldBoundWidgetSpec> CollectScaffoldBoundWidgets(UiWidgetNode Root)
    {
        var Specs = new List<ScaffoldBoundWidgetSpec>();
        var SeenMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(UiWidgetNode Node, bool IsRoot)
        {
            if (!IsRoot && !string.IsNullOrWhiteSpace(Node.Id) &&
                Node.Type is not ("If" or "Repeat" or "WidgetUse" or "Slot"))
            {
                var ShouldBind = Node.Type is "Button" or "TextInput" or "NumberInput" or "CheckBox" or "Select" or
                    "Slider" or "ProgressBar" or "ColorPicker" or "TreeView" or "ListView" or "Text" or "Image" or
                    "ScrollView" or "CustomWidget";
                if (ShouldBind)
                {
                    var RawName = !string.IsNullOrWhiteSpace(Node.Name) ? Node.Name : Node.Id;
                    var BaseMember = ToPascalIdentifier(RawName, "Widget");
                    var Member = BaseMember;
                    var Suffix = 2;
                    while (!SeenMembers.Add(Member))
                    {
                        Member = BaseMember + Suffix.ToString(CultureInfo.InvariantCulture);
                        Suffix++;
                    }
                    Specs.Add(new ScaffoldBoundWidgetSpec(Member, Node.Id, MapNodeTypeToCSharpClass(Node)));
                }
            }
            for (var Index = 0; Index < Node.Children.Count && Specs.Count < 24; Index++)
            {
                Visit(Node.Children[Index], false);
            }
        }

        Visit(Root, true);
        return Specs;
    }

    private static string MapNodeTypeToCSharpClass(UiWidgetNode Node)
    {
        if (Node.Type == "CustomWidget" && !string.IsNullOrWhiteSpace(Node.Props.CustomWidgetType))
        {
            UiCustomWidgetMetadata? Meta;
            if (UiCustomWidgetRegistry.TryGetMetadata(Node.Props.CustomWidgetType, out Meta) && Meta is not null)
            {
                return Meta.WidgetType.FullName ?? Meta.WidgetType.Name;
            }
        }
        return Node.Type switch
        {
            "Canvas" => "CanvasWidget",
            "HorizontalStack" => "HorizontalStackWidget",
            "VerticalStack" => "VerticalStackWidget",
            "WrapStack" => "WrapStackWidget",
            "UniformGrid" => "UniformGridWidget",
            "Overlay" => "OverlayWidget",
            "ScrollView" => "ScrollViewWidget",
            "SplitPanel" => "SplitPanelWidget",
            "Panel" => "PanelWidget",
            "Text" => "TextWidget",
            "Image" => "ImageWidget",
            "Button" => "ButtonWidget",
            "TextInput" => "TextInputWidget",
            "NumberInput" => "NumberInputWidget",
            "CheckBox" => "CheckBoxWidget",
            "Select" => "SelectWidget",
            "Slider" => "SliderWidget",
            "ProgressBar" => "ProgressBarWidget",
            "ColorPicker" => "ColorPickerWidget",
            "TreeView" => "TreeViewWidget",
            "ListView" => "ListViewWidget",
            "Slot" => "SlotWidget",
            _ => "UiWidget",
        };
    }

    private static string ToPascalIdentifier(string Raw, string Fallback)
    {
        var Builder = new System.Text.StringBuilder();
        var NextUpper = true;
        for (var Index = 0; Index < Raw.Length; Index++)
        {
            var Ch = Raw[Index];
            if (char.IsLetterOrDigit(Ch))
            {
                if (Builder.Length == 0 && char.IsDigit(Ch))
                {
                    Builder.Append(Fallback);
                }
                Builder.Append(NextUpper ? char.ToUpperInvariant(Ch) : Ch);
                NextUpper = false;
            }
            else
            {
                NextUpper = true;
            }
        }
        var Result = Builder.ToString();
        if (string.IsNullOrWhiteSpace(Result) || !CSharpSourceCreation.Identifier(Result))
        {
            return Fallback;
        }
        return Result;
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
            case "nineSliceMargins":
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        NineSliceMargins = ParseNineSliceInput(Val),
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
            case "columns":
            {
                int Cols;
                if (int.TryParse(Val, NumberStyles.Integer, CultureInfo.InvariantCulture, out Cols))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            Columns = Math.Clamp(Cols, 1, 32),
                        },
                    });
                }
                return true;
            }
            case "itemHeight":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            ItemHeight = Math.Clamp(ParsedF, 14.0f, 512.0f),
                        },
                    });
                }
                return true;
            case "orientation":
            {
                var NextOrientation = string.Equals(Val, "vertical", StringComparison.OrdinalIgnoreCase)
                    ? "vertical"
                    : "horizontal";
                EditSelectedNode(N => N with
                {
                    Props = N.Props with
                    {
                        Orientation = NextOrientation,
                    },
                });
                return true;
            }
            case "splitRatio":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            SplitRatio = Math.Clamp(ParsedF, 0.05f, 0.95f),
                        },
                    });
                }
                return true;
            case "minFirstSize":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            MinFirstSize = MathF.Max(0.0f, ParsedF),
                        },
                    });
                }
                return true;
            case "minSecondSize":
                if (float.TryParse(Val, NumberStyles.Float, CultureInfo.InvariantCulture, out ParsedF))
                {
                    EditSelectedNode(N => N with
                    {
                        Props = N.Props with
                        {
                            MinSecondSize = MathF.Max(0.0f, ParsedF),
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

    private static UiThickness? ParseNineSliceInput(string Raw)
    {
        if (string.IsNullOrWhiteSpace(Raw))
        {
            return null;
        }
        var Parts = Raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        float Single;
        if (Parts.Length == 1 && float.TryParse(Parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out Single))
        {
            return UiThickness.All(MathF.Max(0.0f, Single));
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
            return new UiThickness(MathF.Max(0.0f, L), MathF.Max(0.0f, T), MathF.Max(0.0f, R), MathF.Max(0.0f, B));
        }
        return null;
    }

    private static bool CanAcceptChildren(string TypeName)
    {
        return TypeName is "Canvas" or "HorizontalStack" or "VerticalStack" or "WrapStack" or "UniformGrid" or
            "Overlay" or "ScrollView" or "SplitPanel" or "Panel" or "Button" or "If" or "Repeat" or "ListView" or "Slot";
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
