using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;

namespace SharpEngine.Editor;

internal static class AssetEditorInstanceUtilities
{
    private sealed record SourcePreviewMarkup(string Markup);

    private static readonly ConditionalWeakTable<string, SourcePreviewMarkup>
        SourcePreviews = new();

    public static EditorLayoutDocument CreatePreviewLayout(string PreviewPaneId,
        string DetailsPaneId, params string[] BottomPaneIds)
    {
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "asset.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.76f,
                    First = new DockNodeState
                    {
                        NodeId = "asset.center",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Vertical,
                        Ratio = 0.74f,
                        First = Tabs("asset.preview", "asset.preview.tabs",
                            PreviewPaneId),
                        Second = Tabs("asset.bottom", "asset.bottom.tabs",
                            BottomPaneIds),
                    },
                    Second = Tabs("asset.details", "asset.details.tabs",
                        DetailsPaneId),
                },
            },
            HiddenPaneIds = [],
            ActiveContentManagerId = string.Empty,
            ContentManagers = [],
        };
    }

    public static EditorLayoutDocument CreateDocumentLayout(string PrimaryPaneId,
        string DetailsPaneId, params string[] BottomPaneIds)
    {
        var Layout = CreatePreviewLayout(PrimaryPaneId, DetailsPaneId, BottomPaneIds);
        Layout.MainHost.Root.First!.Ratio = 0.62f;
        return Layout;
    }

    public static DockNodeState Tabs(string NodeId, string GroupId,
        params string[] PaneIds)
    {
        if (PaneIds.Length == 0)
        {
            throw new ArgumentException("A Dock tab group requires at least one pane",
                nameof(PaneIds));
        }

        return new DockNodeState
        {
            NodeId = NodeId,
            Kind = DockNodeKind.Tabs,
            TabGroup = new DockTabGroupState
            {
                GroupId = GroupId,
                ActivePaneId = PaneIds[0],
                Panes = PaneIds.Select(PaneId => new DockPaneState
                {
                    PaneId = PaneId,
                }).ToList(),
            },
        };
    }

    public static string Field(string Label, string Value, string Action,
        bool ReadOnly, string? Hint = null, string? Id = null,
        string? FocusAction = null, string? EndEditAction = null)
    {
        return SharpEngine.UI.UiValueEditors.Text(Label, new SharpEngine.UI.UiValueInput(
            Id ?? string.Empty, Value, Action, ReadOnly), Hint, "asset-field");
    }

    public static string ReadOnlyField(string Label, string Value, string? Id = null)
    {
        return SharpEngine.UI.UiValueEditors.Text(Label,
            new SharpEngine.UI.UiValueInput(Id ?? string.Empty, Value, string.Empty, true), Class: "asset-field");
    }

    public static string Source(string Value)
    {
        return SourcePreviews.GetValue(Value, BuildSourcePreview).Markup;
    }

    private static SourcePreviewMarkup BuildSourcePreview(string Value)
    {
        var Markup = new StringBuilder("<div class=\"asset-source-view readonly\">");
        var Lines = Value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        const int MaximumRenderedLines = 120;
        var RenderedLineCount = Math.Min(Lines.Length, MaximumRenderedLines);
        for (var Index = 0; Index < RenderedLineCount; Index++)
        {
            var DisplayLine = Lines[Index].Length <= 180 ? Lines[Index] :
                Lines[Index][..180] + " ...";
            Markup.Append("<div class=\"asset-source-page asset-source-readonly-line\">")
                .Append((Index + 1).ToString().PadLeft(4)).Append("  ")
                .Append(Escape(DisplayLine)).Append("</div>");
        }
        if (Lines.Length > RenderedLineCount)
        {
            Markup.Append("<div class=\"asset-source-truncated\">")
                .Append((Lines.Length - RenderedLineCount).ToString())
                .Append(" additional lines are omitted from the UI preview</div>");
        }
        Markup.Append("</div>");
        return new SourcePreviewMarkup(Markup.ToString());
    }

    public static string Diagnostics(IReadOnlyList<AssetDocumentDiagnostic> Values)
    {
        if (Values.Count == 0)
        {
            return "<div class=\"ui-editor-empty\">No diagnostics</div>";
        }

        var Markup = new StringBuilder("<div class=\"asset-diagnostics\">");
        foreach (var Value in Values)
        {
            Markup.Append("<div class=\"ui-diagnostic ui-diagnostic-")
                .Append(Escape(Value.Severity)).Append("\"><strong>")
                .Append(Escape(Value.Code)).Append("</strong><span>")
                .Append(Escape(Value.Message)).Append("</span></div>");
        }
        Markup.Append("</div>");
        return Markup.ToString();
    }

    public static string Escape(string Value) => WebUtility.HtmlEncode(Value);

    public static string EscapeAttribute(string Value) => WebUtility.HtmlEncode(Value);

    public static void AppendSectionCardStart(
        StringBuilder Markup,
        string Title,
        string? Badge = null,
        string? HeaderActionsMarkup = null)
    {
        Markup.Append("<div class=\"ui-section-card\"><div class=\"ui-section-header\">");
        Markup.Append("<span class=\"ui-section-header-title\">")
            .Append(Escape(Title))
            .Append("</span>");
        if (!string.IsNullOrEmpty(Badge))
        {
            Markup.Append("<span class=\"ui-section-badge\">")
                .Append(Escape(Badge))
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

    public static void AppendSectionCardEnd(StringBuilder Markup)
    {
        Markup.Append("</div>");
    }

    public static string BuildActionButton(
        string Id,
        string Label,
        string Action,
        bool Enabled = true,
        string Class = "asset-button",
        string? Title = null)
    {
        var Markup = new StringBuilder();
        Markup.Append("<button id=\"").Append(EscapeAttribute(Id))
            .Append("\" class=\"").Append(EscapeAttribute(Class));
        if (!Enabled)
        {
            Markup.Append(" disabled\" disabled=\"disabled\" aria-disabled=\"true\" tabindex=\"-1\"");
        }
        else
        {
            Markup.Append("\" data-action=\"").Append(EscapeAttribute(Action)).Append('"');
        }
        if (!string.IsNullOrEmpty(Title))
        {
            Markup.Append(" title=\"").Append(EscapeAttribute(Title)).Append('"');
        }
        Markup.Append('>').Append(Escape(Label)).Append("</button>");
        return Markup.ToString();
    }

    public static IReadOnlyList<(string Id, string Label)> BuildStaticMeshPreviewOptions(AssetRegistry? Assets)
    {
        var Options = new List<(string Id, string Label)>
        {
            (string.Empty, "None"),
        };
        if (Assets is null)
        {
            return Options;
        }
        var Meshes = Assets.Assets
            .Where(Descriptor => Descriptor.Exists &&
                IsStaticMeshPreviewType(Descriptor.Type))
            .OrderBy(Descriptor => Descriptor.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var Descriptor in Meshes)
        {
            Options.Add((Descriptor.Id, Descriptor.Name + " (" + Descriptor.Id + ")"));
        }
        return Options;
    }

    public static bool TryUpdateSocketPreviewMesh(Dictionary<string, string> PreviewMeshes,
        string SocketId, string MeshAssetId, bool SocketExists, AssetRegistry? Assets,
        string ErrorPrefix, out string Diagnostic)
    {
        if (!SocketExists)
        {
            Diagnostic = ErrorPrefix + ": socket does not exist";
            return false;
        }
        var Trimmed = MeshAssetId.Trim();
        if (Trimmed.Length == 0)
        {
            PreviewMeshes.Remove(SocketId);
            Diagnostic = string.Empty;
            return true;
        }
        var Descriptor = Assets?.Find(Trimmed);
        if (Descriptor is null || !Descriptor.Exists ||
            !IsStaticMeshPreviewType(Descriptor.Type))
        {
            Diagnostic = ErrorPrefix + ": preview mesh must be an existing StaticMesh or Mesh asset";
            return false;
        }
        try
        {
            AssetContent.LoadStaticMesh(Assets!, Descriptor.Id);
        }
        catch (Exception Error)
        {
            Diagnostic = ErrorPrefix + ": " + Error.Message;
            return false;
        }
        PreviewMeshes[SocketId] = Descriptor.Id;
        Diagnostic = string.Empty;
        return true;
    }

    private static bool IsStaticMeshPreviewType(string AssetType)
    {
        return AssetType.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase) ||
            AssetType.Equals("Mesh", StringComparison.OrdinalIgnoreCase);
    }

    public static JsonObject DescribeSocketPreviewMeshes(IReadOnlyDictionary<string, string> PreviewMeshes)
    {
        var Result = new JsonObject();
        foreach (var Pair in PreviewMeshes.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
        {
            Result[Pair.Key] = Pair.Value;
        }
        return Result;
    }
}
