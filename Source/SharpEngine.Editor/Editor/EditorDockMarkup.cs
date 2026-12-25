using System.Net;
using System.Text;
using SharpEngine.Editor.Layout;
using SharpEngine.Logging;

namespace SharpEngine.Editor;

internal static class EditorDockMarkup
{
    public static string Build(DockHostState host, string viewportTitle,
        string activeContentManagerId = EditorPaneIds.Content,
        IReadOnlyList<ContentManagerLayoutState>? contentManagers = null,
        IReadOnlyDictionary<string, string>? DynamicPaneTitles = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var markup = new StringBuilder("<div class=\"dock-canvas\">");
        var states = (contentManagers ?? EditorLayoutDocument.CreateDefaultContentManagers())
            .ToDictionary(state => state.PaneId, StringComparer.Ordinal);
        AppendNode(markup, host.Root, host.HostId, viewportTitle, activeContentManagerId,
            states, DynamicPaneTitles);
        markup.Append("</div>");
        return markup.ToString();
    }

    public static string PaneLabel(
        string paneId,
        string viewportTitle,
        IReadOnlyDictionary<string, string>? DynamicPaneTitles = null)
    {
        if (DynamicPaneTitles is not null)
        {
            string? DynamicTitle;
            if (DynamicPaneTitles.TryGetValue(paneId, out DynamicTitle) &&
                !string.IsNullOrWhiteSpace(DynamicTitle))
            {
                return DynamicTitle;
            }
        }
        return EditorPaneIds.IsContentManager(paneId)
            ? $"Content Manager {EditorPaneIds.ContentManagerNumber(paneId)}"
            : paneId switch
            {
                EditorPaneIds.Viewport => viewportTitle,
                EditorPaneIds.Timeline => "Animation Timeline",
                EditorPaneIds.UiEditor => "UI Editor",
                EditorPaneIds.Hierarchy => "Hierarchy",
                EditorPaneIds.Inspector => "Inspector",
                EditorPaneIds.Console => "Console",
                EditorPaneIds.Logs => "Logs",
                _ => paneId,
            };
    }

    internal static string LogEntriesId(string hostId) => $"logs-{hostId}";

    internal static string BuildLogEntriesMarkup(IEnumerable<SharpLogEvent> entries)
    {
        var markup = new StringBuilder();
        foreach (var entry in entries)
        {
            markup.Append("<div class=\"log-entry log-level-")
                .Append(Escape(entry.LevelName)).Append("\">")
                .Append("<span class=\"log-time\">")
                .Append(Escape(entry.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff")))
                .Append("</span><span class=\"log-level\">")
                .Append(Escape(entry.LevelName.ToUpperInvariant()))
                .Append("</span><span class=\"log-source\">")
                .Append(Escape(entry.Source)).Append("</span><span class=\"log-category\">")
                .Append(Escape(entry.Category)).Append("</span><span class=\"log-message\">")
                .Append(Escape(entry.Message));
            if (!string.IsNullOrWhiteSpace(entry.Exception))
                markup.Append("<span class=\"log-exception\">")
                    .Append(Escape(entry.Exception!)).Append("</span>");
            markup.Append("</span></div>");
        }
        return markup.Length == 0
            ? "<div class=\"logs-empty\">No log records yet.</div>"
            : markup.ToString();
    }

    private static void AppendNode(StringBuilder markup, DockNodeState node, string hostId,
        string viewportTitle, string activeContentManagerId,
        IReadOnlyDictionary<string, ContentManagerLayoutState> contentManagers,
        IReadOnlyDictionary<string, string>? DynamicPaneTitles)
    {
        if (node.Kind == DockNodeKind.Tabs)
        {
            AppendTabGroup(markup, node, hostId, viewportTitle, activeContentManagerId,
                contentManagers, DynamicPaneTitles);
            return;
        }

        var horizontal = node.Orientation == DockSplitOrientation.Horizontal;
        var ratio = Math.Clamp(node.Ratio ?? 0.5f, 0.05f, 0.95f);
        markup.Append("<div class=\"dock-split ")
            .Append(horizontal ? "dock-horizontal" : "dock-vertical")
            .Append("\" data-dock-split-node=\"").Append(Escape(node.NodeId))
            .Append("\" data-dock-split-ratio=\"").Append(Number(ratio)).Append("\">")
            .Append("<div class=\"dock-split-first\" data-dock-split-part=\"first\" style=\"flex-grow:")
            .Append(Number(ratio)).Append(";\">");
        AppendNode(markup, node.First!, hostId, viewportTitle, activeContentManagerId,
            contentManagers, DynamicPaneTitles);
        markup.Append("</div><div class=\"dock-split-second\" data-dock-split-part=\"second\" style=\"flex-grow:")
            .Append(Number(1 - ratio)).Append(";\">");
        AppendNode(markup, node.Second!, hostId, viewportTitle, activeContentManagerId,
            contentManagers, DynamicPaneTitles);
        markup.Append("</div><div class=\"dock-splitter ")
            .Append(horizontal ? "dock-splitter-horizontal" : "dock-splitter-vertical")
            .Append("\" data-dock-splitter-host=\"").Append(Escape(hostId))
            .Append("\" data-dock-splitter-node=\"").Append(Escape(node.NodeId))
            .Append("\" data-dock-splitter-orientation=\"")
            .Append(horizontal ? "horizontal" : "vertical")
            .Append("\" style=\"");
        if (horizontal)
            markup.Append("left:").Append(Percent(ratio * 100)).Append(";top:0%;height:100%;");
        else
            markup.Append("left:0%;top:").Append(Percent(ratio * 100)).Append(";width:100%;");
        markup.Append("\" /></div>");
    }

    private static void AppendTabGroup(StringBuilder markup, DockNodeState node, string hostId,
        string viewportTitle, string activeContentManagerId,
        IReadOnlyDictionary<string, ContentManagerLayoutState> contentManagers,
        IReadOnlyDictionary<string, string>? DynamicPaneTitles)
    {
        var group = node.TabGroup!;
        markup.Append("<div class=\"dock-group")
            .Append(group.Panes.Any(pane => pane.PaneId == EditorPaneIds.Viewport)
                ? " viewport-group" : string.Empty)
            .Append("\" data-dock-host=\"")
            .Append(Escape(hostId)).Append("\" data-dock-node=\"")
            .Append(Escape(node.NodeId)).Append("\" data-dock-group=\"")
            .Append(Escape(group.GroupId))
            .Append("\"><div class=\"dock-tabbar\" data-dock-tabbar=\"true\">");
        for (var index = 0; index < group.Panes.Count; index++)
        {
            var pane = group.Panes[index];
            var active = string.Equals(group.ActivePaneId, pane.PaneId, StringComparison.Ordinal);
            markup.Append("<button class=\"dock-tab")
                .Append(active ? " active" : string.Empty)
                .Append(EditorPaneIds.IsContentManager(pane.PaneId) ? " content-manager-tab" : string.Empty)
                .Append(pane.PaneId == activeContentManagerId
                    ? " active-content-manager-tab" : string.Empty)
                .Append("\"")
                .Append(EditorPaneIds.IsContentManager(pane.PaneId)
                    ? $" id=\"dock-tab-{Escape(pane.PaneId)}\"" : string.Empty)
                .Append(" data-action=\"editor.dock-activate:")
                .Append(Escape(hostId)).Append(':').Append(Escape(group.GroupId)).Append(':')
                .Append(Escape(pane.PaneId)).Append("\" data-dock-pane=\"")
                .Append(Escape(pane.PaneId)).Append("\" data-dock-host=\"")
                .Append(Escape(hostId)).Append("\" data-dock-node=\"")
                .Append(Escape(node.NodeId)).Append("\" data-dock-group=\"")
                .Append(Escape(group.GroupId)).Append("\" data-dock-index=\"")
                .Append(index).Append("\"><span class=\"dock-tab-label\"")
                .Append(pane.PaneId == EditorPaneIds.Viewport
                    ? " id=\"dock-tab-label-viewport\"" : string.Empty)
                .Append(">")
                .Append(Escape(PaneLabel(pane.PaneId, viewportTitle, DynamicPaneTitles))).Append("</span>");
            if (pane.PaneId != EditorPaneIds.Viewport)
                markup.Append("<span class=\"dock-tab-close\" data-action=\"editor.dock-close:")
                    .Append(Escape(pane.PaneId)).Append("\" title=\"Close\">x</span>");
            markup.Append("</button>");
        }
        markup.Append("<div class=\"grow\" /></div><div class=\"dock-stack\">");
        foreach (var pane in group.Panes)
        {
            var active = string.Equals(group.ActivePaneId, pane.PaneId, StringComparison.Ordinal);
            markup.Append("<div class=\"dock-pane")
                .Append(active ? " active" : string.Empty).Append("\" data-pane-id=\"")
                .Append(Escape(pane.PaneId)).Append("\" style=\"display:")
                .Append(active ? "flex" : "none").Append(";\">");
            AppendPane(markup, hostId, pane.PaneId, activeContentManagerId, contentManagers);
            markup.Append("</div>");
        }
        markup.Append("</div><div class=\"dock-drop-preview\" data-dock-preview=\"result\" />")
            .Append("<div class=\"dock-tab-insert-preview\" data-dock-preview=\"tab-insert\" />")
            .Append("<div class=\"dock-candidate-guide\" data-dock-preview=\"guide\">")
            .Append("<div class=\"dock-guide-center\" />")
            .Append("<div class=\"dock-guide-line dock-guide-nw\" data-dock-guide-line=\"nw\" />")
            .Append("<div class=\"dock-guide-line dock-guide-ne\" data-dock-guide-line=\"ne\" />")
            .Append("<div class=\"dock-guide-line dock-guide-sw\" data-dock-guide-line=\"sw\" />")
            .Append("<div class=\"dock-guide-line dock-guide-se\" data-dock-guide-line=\"se\" />")
            .Append("</div>")
            .Append("</div>");
    }

    private static void AppendPane(StringBuilder markup, string hostId, string paneId,
        string activeContentManagerId,
        IReadOnlyDictionary<string, ContentManagerLayoutState> contentManagers)
    {
        if (EditorPaneIds.IsContentManager(paneId))
        {
            AppendContentManager(markup, paneId, paneId == activeContentManagerId,
                contentManagers[paneId]);
            return;
        }
        switch (paneId)
        {
            case EditorPaneIds.Hierarchy:
                markup.Append("<div class=\"extension-dock-pane\" style=\"width:100%;height:100%;display:flex;\"><viewport id=\"builtinPaneCanvas-hierarchy\" data-native-ui-canvas=\"builtin.pane.hierarchy\" style=\"flex-grow:1;width:100%;height:100%;min-width:0px;min-height:0px;\" tabindex=\"0\" /></div>");
                break;
            case EditorPaneIds.Inspector:
                markup.Append("<div id=\"inspectorContent\" class=\"pane-content\"><div id=\"selectedObject\">Main Scene</div><div class=\"object-kind\" id=\"selectedKind\">World</div><div id=\"componentInspector\"></div><div class=\"legacy-inspector-details\"><div class=\"component-title\">Details</div><div class=\"field\"><label>Parent</label><span id=\"parent\">None</span></div><div class=\"field\"><label>Position</label><span id=\"position\">0 / 0 / 0</span></div><div class=\"field\"><label>Rotation</label><span id=\"rotation\">0 / 0 / 0</span></div><div class=\"field\"><label>Scale</label><span id=\"scale\">1 / 1 / 1</span></div></div><div class=\"component\"><div class=\"component-title\">Properties</div><div class=\"field\"><label>State</label><span id=\"status\">Ready</span></div><div class=\"field\"><label>Source</label><span id=\"assetSource\">Engine</span></div></div></div>");
                break;
            case EditorPaneIds.Console:
                markup.Append("<div class=\"extension-dock-pane\" style=\"width:100%;height:100%;display:flex;\"><viewport id=\"builtinPaneCanvas-console\" data-native-ui-canvas=\"builtin.pane.console\" style=\"flex-grow:1;width:100%;height:100%;min-width:0px;min-height:0px;\" tabindex=\"0\" /></div>");
                break;
            case EditorPaneIds.Logs:
                markup.Append("<div class=\"extension-dock-pane\" style=\"width:100%;height:100%;display:flex;\"><viewport id=\"builtinPaneCanvas-logs\" data-native-ui-canvas=\"builtin.pane.logs\" style=\"flex-grow:1;width:100%;height:100%;min-width:0px;min-height:0px;\" tabindex=\"0\" /></div>");
                break;
            case EditorPaneIds.Viewport:
                markup.Append("<div class=\"viewport-pane\"><viewport id=\"viewportCanvas\" tabindex=\"0\" /><div id=\"viewportOverlay\"><div id=\"viewportCustomBar\" class=\"viewport-custom-bar\" /><button id=\"viewportProjection\" class=\"viewport-projection\">Perspective</button></div><div id=\"viewportPlayUi\" class=\"viewport-play-ui\" /><div id=\"viewportExtensionOverlays\" class=\"viewport-extension-overlays\" /><div class=\"viewport-footer\"><span id=\"viewportStats\">Scene ready</span><div class=\"grow\" /><span id=\"viewportHelp\">WASD/QE Move - RMB Orbit - MMB Pan - Wheel Zoom</span></div></div>");
                break;
            case EditorPaneIds.Timeline:
                markup.Append("<div class=\"timeline-pane\"><div id=\"timelineTabs\" class=\"timeline-editor-tabs\" /><div id=\"timelinePreview\" class=\"timeline-preview-host\"><div class=\"timeline-empty\">Open an animation, Timeline, or AnimationStateMachine asset to preview it</div></div><div class=\"timeline-toolbar\"><div id=\"timelineCustomBar\" class=\"timeline-custom-bar\" /></div><div id=\"timelineView\" class=\"timeline-view-host\"><div class=\"timeline-empty\">Double-click an animation, Timeline, or AnimationStateMachine asset in Content Manager</div></div><div class=\"timeline-notify-inspector\"><span id=\"timelineInspectorLabel\" class=\"timeline-inspector-label\">NOTIFY</span><span id=\"timelineSelectedNotify\">Select a clip or add a notify</span></div></div>");
                break;
            case EditorPaneIds.UiEditor:
                markup.Append("<div class=\"ui-editor-pane\"><div id=\"uiEditorTabs\" class=\"ui-editor-tabs\"><div class=\"ui-editor-empty-tab\">Open an RML asset from Content Manager</div></div><div class=\"ui-editor-toolbar\"><button class=\"icon-label\" action=\"editor.ui-save\" title=\"Save UI document\"><img class=\"icon\" src=\"sharpengine-resource://engine/Resources/Editor/Icons/save.tga\" />Save</button><button action=\"editor.ui-undo\" title=\"Undo UI edit\">Undo</button><button action=\"editor.ui-redo\" title=\"Redo UI edit\">Redo</button><span class=\"ui-toolbar-separator\" /><button class=\"icon-label\" action=\"editor.ui-add:div\">+ Container</button><button class=\"icon-label\" action=\"editor.ui-add:span\">+ Text</button><button class=\"icon-label\" action=\"editor.ui-add:button\">+ Button</button><div class=\"grow\" /><span id=\"uiEditorResolution\" class=\"ui-resolution\">1280 x 720</span></div><div class=\"ui-editor-workspace\"><div class=\"ui-editor-hierarchy-panel\"><div class=\"ui-panel-title\">ELEMENTS</div><div id=\"uiElementHierarchy\" class=\"ui-element-hierarchy\"><div class=\"ui-editor-empty\">No UI document open</div></div></div><div class=\"ui-editor-canvas-shell\"><div class=\"ui-canvas-rulers\"><span>SCREEN PREVIEW</span><div class=\"grow\" /><span>Flex + Absolute</span></div><div class=\"ui-editor-canvas-scroll\"><div id=\"uiEditorCanvas\" class=\"ui-editor-canvas\"><div class=\"ui-editor-empty-canvas\"><div class=\"ui-empty-icon\">UI</div><div>Open a project RML asset to begin</div></div></div></div><div id=\"uiEditorDiagnostics\" class=\"ui-editor-diagnostics\">No document loaded</div></div><div class=\"ui-editor-inspector-panel\"><div class=\"ui-panel-title\">UI INSPECTOR</div><div id=\"uiElementInspector\" class=\"ui-element-inspector\"><div class=\"ui-editor-empty\">Select an element</div></div></div></div></div>");
                break;
            default:
                markup.Append("<div class=\"extension-dock-pane\" style=\"width:100%;height:100%;display:flex;\"><viewport id=\"extPaneCanvas-")
                    .Append(Escape(paneId))
                    .Append("\" data-native-ui-canvas=\"ext.pane.")
                    .Append(Escape(paneId))
                    .Append("\" style=\"flex-grow:1;width:100%;height:100%;min-width:0px;min-height:0px;\" tabindex=\"0\" /></div>");
                break;
        }
    }

    private static void AppendContentManager(StringBuilder markup, string paneId, bool active,
        ContentManagerLayoutState state)
    {
        var EscapedPaneId = Escape(paneId);
        markup.Append("<div id=\"").Append(EscapedPaneId).Append("-pane\" class=\"extension-dock-pane content-manager-pane")
            .Append(active ? " active-content-manager" : string.Empty)
            .Append("\" data-ui-context-scope=\"").Append(ContentManagerView.ScopeId(paneId))
            .Append("\" style=\"position:relative;width:100%;height:100%;display:flex;flex-direction:column;\"><viewport id=\"builtinPaneCanvas-")
            .Append(EscapedPaneId)
            .Append("\" data-native-ui-canvas=\"builtin.pane.")
            .Append(EscapedPaneId)
            .Append("\" style=\"flex-grow:1;width:100%;height:100%;min-width:0px;min-height:0px;\" tabindex=\"0\" /></div>");
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
    private static string Number(float value) =>
        value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
    private static string Percent(float value) =>
        value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "%";
}
