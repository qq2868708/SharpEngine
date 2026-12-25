using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.Input;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class InputAssetEditorInstance : IAssetEditorInstance
{
    private static readonly (string Id, string Label)[] RouteOptions =
    [
        ("Editor", "Editor"),
        ("RuntimeUi", "RuntimeUi"),
        ("Gameplay", "Gameplay"),
    ];

    private static readonly (string Id, string Label)[] ValueTypeOptions =
    [
        ("Button", "Button"),
        ("Axis1D", "Axis1D"),
        ("Axis2D", "Axis2D"),
    ];

    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;

    public InputAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate);
        Panes = IsContext ?
        [
            new("details", "Context", false),
            new("bindings", "Bindings"),
            new("summary", "Summary"),
            new("source", "Source"),
            new("diagnostics", "Diagnostics"),
        ] :
        [
            new("details", "Action", false),
            new("summary", "Summary"),
            new("source", "Source"),
            new("diagnostics", "Diagnostics"),
        ];
        Commands = IsContext ?
        [
            new("add-binding", "Add Binding", "Bindings", 50, "add", true),
            new("undo", "Undo", "Edit", 100, "reset", true),
            new("redo", "Redo", "Edit", 110, "reset", true),
        ] :
        [
            new("undo", "Undo", "Edit", 100, "reset", true),
            new("redo", "Redo", "Edit", 110, "reset", true),
        ];

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "input-editor");
        RetainedPanes.RegisterPane("details", BuildDocumentSignature, RebuildDetailsPane, 520.0f, 360.0f);
        if (IsContext)
        {
            RetainedPanes.RegisterPane("bindings", BuildDocumentSignature, RebuildBindingsPane, 640.0f, 280.0f);
        }
        RetainedPanes.RegisterPane("summary", BuildDocumentSignature, RebuildSummaryPane, 300.0f, 480.0f);
        RetainedPanes.RegisterPane("source", BuildSourceSignature, RebuildSourcePane, 640.0f, 260.0f);
        RetainedPanes.RegisterPane("diagnostics", BuildDiagnosticsSignature, RebuildDiagnosticsPane, 640.0f, 220.0f);
        RetainedPanes.SyncAll(Force: true);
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
            return IsContext ? "input-context-editor" : "input-action-editor";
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
    }

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    }

    private bool IsContext
    {
        get
        {
            return Asset.Type.Equals("InputMappingContext",
                StringComparison.OrdinalIgnoreCase);
        }
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        var Bottom = IsContext ? new[]
                {
                    "bindings", "source", "diagnostics"
                } :
            ["source", "diagnostics"];
        return AssetEditorInstanceUtilities.CreateDocumentLayout("details", "summary",
            Bottom);
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "add-binding" => IsContext && !IsReadOnly,
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (CommandId == "undo")
        {
            Document.Undo();
        }
        else if (CommandId == "redo")
        {
            Document.Redo();
        }
        else if (CommandId == "add-binding")
        {
            AddBinding();
        }
        RetainedPanes.SyncAll();
    }

    public bool TryHandleAction(string Action)
    {
        const string FieldPrefix = "editor.input-field:";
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

        const string BindingPrefix = "editor.input-binding:";
        if (Action.StartsWith(BindingPrefix, StringComparison.Ordinal))
        {
            var Parts = Action[BindingPrefix.Length..].Split(':', 3);
            if (Parts.Length == 3)
            {
                int Index;
                if (int.TryParse(Parts[0], out Index))
                {
                    SetBindingField(Index, Parts[1], Parts[2]);
                }
            }
            return true;
        }

        const string RemovePrefix = "editor.input-binding-remove:";
        if (Action.StartsWith(RemovePrefix, StringComparison.Ordinal))
        {
            int RemoveIndex;
            if (int.TryParse(Action[RemovePrefix.Length..], out RemoveIndex))
            {
                RemoveBinding(RemoveIndex);
                return true;
            }
        }
        if (Action == "editor.input-toggle-continuous")
        {
            Toggle("continuous");
            return true;
        }
        if (Action == "editor.input-toggle-active")
        {
            Toggle("activateByDefault");
            return true;
        }

        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            "bindings" => IsContext ? RetainedPanes.BuildViewportMarkup("bindings") : string.Empty,
            "summary" => RetainedPanes.BuildViewportMarkup("summary"),
            "source" => RetainedPanes.BuildViewportMarkup("source"),
            "diagnostics" => RetainedPanes.BuildViewportMarkup("diagnostics"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
        Context.Runtime.ReloadInputAssets(out _);
        RetainedPanes.SyncAll();
    }

    public void Update(float DeltaSeconds)
    {
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        var Root = Document.Snapshot;
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["assetType"] = Asset.Type,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["bindingCount"] = Root["bindings"]?.AsArray().Count ?? 0,
            ["document"] = Root,
        };
    }

    public void Dispose()
    {
        RetainedPanes.Dispose();
    }

    private void SetField(string Field, string Value)
    {
        var Changed = Document.Edit("input-field", Root =>
        {
            Root[Field] = Field switch
            {
                "priority" => int.Parse(Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture),
                _ => Value.Trim(),
            };
        }, out var Message);
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            RetainedPanes.SyncPane("details", Force: true);
        }
    }

    private void Toggle(string Field)
    {
        var Changed = Document.Edit("input-toggle", Root =>
        {
            Root[Field] = !(Root[Field]?.GetValue<bool>() ?? false);
        }, out var Message);
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else if (Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private void AddBinding()
    {
        var Actions = Context.Runtime.Assets?.Assets.Where(Candidate =>
            Candidate.Type.Equals("InputAction", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Candidate => Candidate.Id, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (Actions.Length == 0)
        {
            Context.SetStatus("No InputAction asset is available");
            return;
        }

        var Changed = Document.Edit("input-binding-add", Root =>
        {
            Root["bindings"]!.AsArray().Add(new JsonObject
            {
                ["action"] = Actions[0].Id,
                ["control"] = "Keyboard/Space",
                ["scaleX"] = 1.0f,
                ["scaleY"] = 0.0f,
                ["modifiers"] = new JsonArray(),
                ["exactModifiers"] = false,
            });
        }, out var Message);
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else if (Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private void RemoveBinding(int Index)
    {
        var Changed = Document.Edit("input-binding-remove", Root =>
        {
            var Bindings = Root["bindings"]!.AsArray();
            if (Index < 0 || Index >= Bindings.Count)
            {
                throw new InvalidDataException("Binding index is out of range");
            }
            Bindings.RemoveAt(Index);
        }, out var Message);
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else if (Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private void SetBindingField(int Index, string Field, string Value)
    {
        var Changed = Document.Edit("input-binding-field", Root =>
        {
            var Bindings = Root["bindings"]!.AsArray();
            if (Index < 0 || Index >= Bindings.Count)
            {
                throw new InvalidDataException("Binding index is out of range");
            }
            var Binding = Bindings[Index]!.AsObject();
            Binding[Field] = Field switch
            {
                "scaleX" or "scaleY" => float.Parse(Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture),
                "exactModifiers" => bool.Parse(Value),
                "modifiers" => new JsonArray(Value.Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(Item => (JsonNode)Item).ToArray()),
                _ => Value.Trim(),
            };
        }, out var Message);
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            RetainedPanes.SyncPane("bindings", Force: true);
        }
    }

    private void Validate(JsonObject Root)
    {
        if (IsContext)
        {
            var ActionIds = Context.Runtime.Assets?.Assets.Where(Candidate =>
                Candidate.Type.Equals("InputAction", StringComparison.OrdinalIgnoreCase))
                .Select(Candidate => Candidate.Id).ToArray() ?? [];
            _ = InputRuntimeService.ParseMappingContextAsset(Root.ToJsonString(),
                Asset, ActionIds);
        }
        else
        {
            _ = InputRuntimeService.ParseActionAsset(Root.ToJsonString(), Asset);
        }
    }

    private string BuildDocumentSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
            (IsReadOnly ? "1" : "0");
    }

    private string BuildSourceSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildDiagnosticsSignature()
    {
        return "empty";
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("inputDetailsScroll");
        var Root = Document.Snapshot;
        var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard(
            IsContext ? "Input Mapping Context" : "Input Action",
            IsReadOnly ? "Read-Only" : Asset.Type);
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Asset ID",
            Asset.Id,
            "inputAssetId"));

        if (IsContext)
        {
            var RouteValue = Root["route"]!.GetValue<string>();
            var PriorityValue = Root["priority"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture);
            var ActiveByDefault = Root["activateByDefault"]!.GetValue<bool>();

            Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                "Route",
                "inputRoute",
                RouteValue,
                RouteOptions,
                IsReadOnly,
                Value => SetField("route", Value),
                "editor.input-field:route:"));
            Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Priority",
                PriorityValue,
                IsReadOnly,
                Value => SetField("priority", Value),
                "inputPriority",
                ActionName: "editor.input-field:priority:"));
            Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                "Active Default",
                "inputToggle-editor.input-toggle-active",
                ActiveByDefault,
                IsReadOnly,
                _ => Toggle("activateByDefault"),
                "editor.input-toggle-active"));
        }
        else
        {
            var ValueTypeValue = Root["valueType"]!.GetValue<string>();
            var Continuous = Root["continuous"]!.GetValue<bool>();

            Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                "Value Type",
                "inputValueType",
                ValueTypeValue,
                ValueTypeOptions,
                IsReadOnly,
                Value => SetField("valueType", Value),
                "editor.input-field:valueType:"));
            Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                "Continuous",
                "inputToggle-editor.input-toggle-continuous",
                Continuous,
                IsReadOnly,
                _ => Toggle("continuous"),
                "editor.input-toggle-continuous"));
        }

        Content.AddChild(Card);
        Host.Root = Scroll;
    }

    private void RebuildBindingsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("inputBindingsScroll");
        var Bindings = Document.Snapshot["bindings"]!.AsArray();
        if (Bindings.Count == 0)
        {
            var EmptyCard = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.All(10.0f),
                },
            };
            EmptyCard.AddChild(new TextWidget
            {
                Text = "No bindings configured",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                },
            });
            Content.AddChild(EmptyCard);
            Host.Root = Scroll;
            return;
        }

        for (var Index = 0; Index < Bindings.Count; Index++)
        {
            var BindingIndex = Index;
            var Binding = Bindings[BindingIndex]!.AsObject();
            var Prefix = $"editor.input-binding:{BindingIndex}:";
            var ActionValue = Binding["action"]!.GetValue<string>();
            var ControlValue = Binding["control"]!.GetValue<string>();
            var ScaleX = Binding["scaleX"]!.GetValue<float>();
            var ScaleY = Binding["scaleY"]!.GetValue<float>();
            var ModifiersValue = string.Join(", ", Binding["modifiers"]!.AsArray().Select(Node =>
                Node!.GetValue<string>()));
            var ExactModifiers = Binding["exactModifiers"]!.GetValue<bool>();

            var RemoveButton = AssetEditorRetainedUi.CreateButton(
                $"inputBinding-{BindingIndex}-remove",
                "Remove",
                () => RemoveBinding(BindingIndex),
                Enabled: !IsReadOnly,
                Danger: true,
                ActionName: $"editor.input-binding-remove:{BindingIndex}",
                Height: 22.0f);

            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard(
                $"Binding {BindingIndex + 1}",
                ControlValue,
                RemoveButton);

            Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Action",
                ActionValue,
                IsReadOnly,
                Value => SetBindingField(BindingIndex, "action", Value),
                $"inputBinding-{BindingIndex}-action",
                ActionName: Prefix + "action:"));
            Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Control",
                ControlValue,
                IsReadOnly,
                Value => SetBindingField(BindingIndex, "control", Value),
                $"inputBinding-{BindingIndex}-control",
                ActionName: Prefix + "control:"));
            Body.AddChild(AssetEditorRetainedUi.CreateVectorFieldRow(
                "Scale",
                [
                    ("X", $"inputBinding-{BindingIndex}-scale-X", UiValueEditors.Format(ScaleX), Value => SetBindingField(BindingIndex, "scaleX", Value), Prefix + "scaleX:"),
                    ("Y", $"inputBinding-{BindingIndex}-scale-Y", UiValueEditors.Format(ScaleY), Value => SetBindingField(BindingIndex, "scaleY", Value), Prefix + "scaleY:"),
                ],
                IsReadOnly));
            Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Modifiers",
                ModifiersValue,
                IsReadOnly,
                Value => SetBindingField(BindingIndex, "modifiers", Value),
                $"inputBinding-{BindingIndex}-modifiers",
                "Ctrl, Shift, Alt",
                Prefix + "modifiers:"));
            Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                "Exact Modifiers",
                $"inputBinding-{BindingIndex}-exact",
                ExactModifiers,
                IsReadOnly,
                Checked => SetBindingField(BindingIndex, "exactModifiers", Checked ? "true" : "false"),
                Prefix + "exactModifiers:" + (!ExactModifiers ? "true" : "false")));

            Content.AddChild(Card);
        }

        Host.Root = Scroll;
    }

    private void RebuildSummaryPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("inputSummaryScroll");
        var Root = Document.Snapshot;
        var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Summary");
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Type",
            Asset.Type,
            "inputSummaryType"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Schema",
            "1",
            "inputSummarySchema"));
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Bindings",
            (Root["bindings"]?.AsArray().Count ?? 0).ToString(CultureInfo.InvariantCulture),
            "inputSummaryBindings"));
        Content.AddChild(Card);
        Host.Root = Scroll;
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    private static void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Array.Empty<AssetDocumentDiagnostic>());
    }
}
