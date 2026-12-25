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

    private static readonly (string Id, string Label)[] SizeModeOptions =
    [
        ("Auto", "Auto"),
        ("Fixed", "Fixed"),
        ("Fill", "Fill"),
        ("Percent", "Percent"),
    ];

    private static readonly (string Id, string Label)[] AlignmentOptions =
    [
        ("Start", "Start"),
        ("Center", "Center"),
        ("End", "End"),
        ("Stretch", "Stretch"),
    ];

    private static readonly (string Id, string Label)[] OrientationOptions =
    [
        ("horizontal", "Horizontal (Left / Right)"),
        ("vertical", "Vertical (Top / Bottom)"),
    ];

    private static readonly (string Id, string Label)[] BooleanChoiceOptions =
    [
        ("true", "True"),
        ("false", "False"),
    ];

    private static readonly (string Id, string Label)[] AnimationPropertyOptions =
    [
        ("Opacity", "Opacity"),
        ("OffsetX", "OffsetX"),
        ("OffsetY", "OffsetY"),
        ("Scale", "Scale"),
        ("BackgroundColor", "BackgroundColor"),
        ("TextColor", "TextColor"),
        ("BorderColor", "BorderColor"),
    ];

    private static readonly (string Id, string Label)[] AnimationEasingOptions =
    [
        ("SmoothStep", "SmoothStep"),
        ("Linear", "Linear"),
        ("EaseIn", "EaseIn"),
        ("EaseOut", "EaseOut"),
        ("EaseInOut", "EaseInOut"),
        ("BackOut", "BackOut"),
    ];

    private static readonly (string Id, string Label)[] TwoWayBindingModeOptions =
    [
        ("OneWay", "OneWay"),
        ("TwoWay", "TwoWay"),
    ];

    private static readonly (string Id, string Label)[] ReadOnlyBindingModeOptions =
    [
        ("OneWay", "OneWay (Read-Only)"),
    ];

    private static readonly UiInteractiveStyle InspectorColorInputStyle = new()
    {
        StyleId = "ui-editor.inspector-color-input",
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

    private string GetInspectorSignature()
    {
        return $"{Document.Revision}|{SelectedNodeId}|{IsReadOnly}|{Context.Runtime.Assets?.Assets.Count ?? 0}|{Context.Runtime.UiRuntime.ViewModelContracts.Count}|{UiControllerRegistry.AllMetadata().Count}|{UiBehaviorRegistry.AllMetadata().Count}|{UiCustomWidgetRegistry.AllMetadata().Count}";
    }

    private void RebuildInspectorPane(UiHost Host)
    {
        var ScrollRoot = AssetEditorRetainedUi.CreateScrollRoot("uiEditorInspector");
        var Scroll = ScrollRoot.Scroll;
        var Content = ScrollRoot.Content;

        if (CurrentDocument is null)
        {
            Content.AddChild(CreateInspectorEmptyText("Document could not be parsed."));
            Host.Root = Scroll;
            return;
        }

        AppendDocumentInspectorSections(Content, CurrentDocument);

        var Node = FindSelectedNode();
        if (Node is not null)
        {
            var Parent = FindParentNode(CurrentDocument.Root, Node.Id);
            AppendSelectedNodeSections(Content, CurrentDocument, Node, Parent);
        }

        Host.Root = Scroll;
    }

    private void AppendDocumentInspectorSections(VerticalStackWidget Content, UiDocumentAsset Doc)
    {
        AppendScreenDocumentSection(Content, Doc);
        AppendControllerAndBindingsSection(Content, Doc);
        AppendStyleSheetsSection(Content, Doc);
        AppendAnimationsSection(Content, Doc);
    }

    private void AppendScreenDocumentSection(VerticalStackWidget Content, UiDocumentAsset Doc)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard("Screen Document");
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Name",
            Doc.Name,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-doc:name:" + Value),
            "uiDocName",
            null,
            "editor.ui-doc:name:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateVectorFieldRow(
            "Reference Size",
            [
                (
                    "W",
                    "uiDocRefW",
                    Doc.ReferenceSize.Width.ToString("0", CultureInfo.InvariantCulture),
                    Value => TryHandleAction("editor.ui-doc:refWidth:" + Value),
                    "editor.ui-doc:refWidth:"
                ),
                (
                    "H",
                    "uiDocRefH",
                    Doc.ReferenceSize.Height.ToString("0", CultureInfo.InvariantCulture),
                    Value => TryHandleAction("editor.ui-doc:refHeight:" + Value),
                    "editor.ui-doc:refHeight:"
                ),
            ],
            IsReadOnly));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Theme",
            "uiDocTheme",
            Doc.Theme ?? string.Empty,
            UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiTheme", "Default Dark"),
            IsReadOnly,
            Value => TryHandleAction("editor.ui-doc:theme:" + Value),
            "editor.ui-doc:theme:"));
        Content.AddChild(Section.Card);
    }

    private void AppendControllerAndBindingsSection(VerticalStackWidget Content, UiDocumentAsset Doc)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard("Controller & Bindings");

        var ContractOptions = new List<(string Id, string Label)>
        {
            (string.Empty, "(None)"),
        };
        foreach (var Contract in Context.Runtime.UiRuntime.ViewModelContracts)
        {
            ContractOptions.Add((Contract.Key, Contract.Key));
        }
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "ViewModel Contract",
            "uiDocContract",
            Doc.ViewModelContract ?? string.Empty,
            ContractOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-doc:contract:" + Value),
            "editor.ui-doc:contract:"));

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
        if (!string.IsNullOrWhiteSpace(Doc.Controller))
        {
            var FoundController = UiControllerRegistry.TryGetMetadata(Doc.Controller, out ActiveCtrlMeta);
            if (!FoundController)
            {
                ControllerOptions.Add((Doc.Controller, $"{Doc.Controller} (Unregistered)"));
            }
        }
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "UI Controller",
            "uiDocController",
            Doc.Controller ?? string.Empty,
            ControllerOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-doc:controller:" + Value),
            "editor.ui-doc:controller:"));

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
            Section.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Bound Widget Slots",
                $"{BoundCount} / {ActiveCtrlMeta.WidgetSlots.Count} bound"));
        }

        var FooterActions = new WrapStackWidget
        {
            Gap = 6.0f,
            RowGap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        FooterActions.AddChild(AssetEditorRetainedUi.CreateButton(
            "uiDocCreateController",
            "Create C# Controller",
            () => TryHandleAction("editor.ui-doc:createController"),
            !IsReadOnly && !string.IsNullOrWhiteSpace(Context.Runtime.ProjectRoot),
            false,
            false,
            false,
            "editor.ui-doc:createController",
            24.0f));
        if (MissingCount > 0)
        {
            FooterActions.AddChild(AssetEditorRetainedUi.CreateButton(
                "uiDocSyncControllerSlots",
                $"Create Missing Bound Widgets ({MissingCount})",
                () => TryHandleAction("editor.ui-doc:syncControllerSlots"),
                !IsReadOnly,
                true,
                false,
                false,
                "editor.ui-doc:syncControllerSlots",
                24.0f));
        }
        Section.Body.AddChild(FooterActions);
        Content.AddChild(Section.Card);
    }

    private void AppendStyleSheetsSection(VerticalStackWidget Content, UiDocumentAsset Doc)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard("Style Sheets");
        var AvailableStyles = UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiStyle", string.Empty)
            .Where(Option => !string.IsNullOrEmpty(Option.Id))
            .ToArray();
        if (AvailableStyles.Length == 0)
        {
            Section.Body.AddChild(CreateInspectorEmptyText("No style sheets available."));
        }
        else
        {
            for (var Index = 0; Index < AvailableStyles.Length; Index++)
            {
                var Option = AvailableStyles[Index];
                var Attached = Doc.Styles.Contains(Option.Id, StringComparer.OrdinalIgnoreCase);
                var ToggleAction = "editor.ui-doc:toggleStyle:" + Option.Id;
                Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                    Option.Label,
                    "uiDocStyle-" + Uri.EscapeDataString(Option.Id),
                    Attached,
                    IsReadOnly,
                    _ => TryHandleAction(ToggleAction),
                    ToggleAction));
            }
        }
        Content.AddChild(Section.Card);
    }

    private void AppendAnimationsSection(VerticalStackWidget Content, UiDocumentAsset Doc)
    {
        var StopButton = AssetEditorRetainedUi.CreateButton(
            "uiAnimStopAll",
            "Stop",
            () => TryHandleAction("editor.ui-anim:stopAll"),
            true,
            false,
            false,
            false,
            "editor.ui-anim:stopAll",
            22.0f);
        var BadgeText = Doc.Animations.Count > 0
            ? Doc.Animations.Count.ToString(CultureInfo.InvariantCulture)
            : null;
        var Section = AssetEditorRetainedUi.CreateSectionCard("Animations", BadgeText, StopButton);

        var PresetBar = new WrapStackWidget
        {
            Gap = 4.0f,
            RowGap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        PresetBar.AddChild(AssetEditorRetainedUi.CreateButton(
            "uiAnimPresetFadeIn",
            "+ FadeIn",
            () => TryHandleAction("editor.ui-anim:preset:FadeIn"),
            !IsReadOnly,
            false,
            false,
            false,
            "editor.ui-anim:preset:FadeIn",
            22.0f));
        PresetBar.AddChild(AssetEditorRetainedUi.CreateButton(
            "uiAnimPresetPopIn",
            "+ PopIn",
            () => TryHandleAction("editor.ui-anim:preset:PopIn"),
            !IsReadOnly,
            false,
            false,
            false,
            "editor.ui-anim:preset:PopIn",
            22.0f));
        PresetBar.AddChild(AssetEditorRetainedUi.CreateButton(
            "uiAnimPresetPulse",
            "+ Pulse",
            () => TryHandleAction("editor.ui-anim:preset:Pulse"),
            !IsReadOnly,
            false,
            false,
            false,
            "editor.ui-anim:preset:Pulse",
            22.0f));
        Section.Body.AddChild(PresetBar);

        if (Doc.Animations.Count == 0)
        {
            Section.Body.AddChild(CreateInspectorEmptyText(
                "No animations authored. Add a preset or define \"animations\" in .sui."));
            Content.AddChild(Section.Card);
            return;
        }

        var TargetOptions = Doc.DescendantsAndSelf()
            .Where(Node => !string.IsNullOrWhiteSpace(Node.Id))
            .Select(Node => (Node.Id, $"{(string.IsNullOrWhiteSpace(Node.Name) ? Node.Id : Node.Name)} (#{Node.Id})"))
            .ToArray();
        var ThemeTokens = ActiveScreenInstance?.Theme ?? UiThemeTokens.DefaultDark;

        for (var ClipIndex = 0; ClipIndex < Doc.Animations.Count; ClipIndex++)
        {
            var ClipIdx = ClipIndex;
            var Clip = Doc.Animations[ClipIdx];
            var Tracks = Clip.Tracks ?? Array.Empty<UiAnimationTrackData>();

            var ClipActions = new HorizontalStackWidget
            {
                Gap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            ClipActions.AddChild(AssetEditorRetainedUi.CreateButton(
                $"uiAnimPlay-{ClipIdx}",
                "Preview",
                () => TryHandleAction($"editor.ui-anim:play:{ClipIdx}"),
                true,
                false,
                false,
                false,
                $"editor.ui-anim:play:{ClipIdx}",
                20.0f));
            ClipActions.AddChild(AssetEditorRetainedUi.CreateButton(
                $"uiAnimRemove-{ClipIdx}",
                "Remove",
                () => TryHandleAction($"editor.ui-anim:remove:{ClipIdx}"),
                !IsReadOnly,
                false,
                true,
                false,
                $"editor.ui-anim:remove:{ClipIdx}",
                20.0f));

            var SubCard = CreateInspectorSubCard($"{Clip.Name} ({Clip.Duration:0.##}s)", ClipActions);
            SubCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Clip Name",
                Clip.Name,
                IsReadOnly,
                Value => TryHandleAction($"editor.ui-anim:name:{ClipIdx}:{Value}"),
                $"uiAnimName-{ClipIdx}",
                null,
                $"editor.ui-anim:name:{ClipIdx}:"));
            SubCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                "Duration (s)",
                Clip.Duration.ToString("0.###", CultureInfo.InvariantCulture),
                IsReadOnly,
                Value => TryHandleAction($"editor.ui-anim:duration:{ClipIdx}:{Value}"),
                $"uiAnimDur-{ClipIdx}",
                null,
                $"editor.ui-anim:duration:{ClipIdx}:"));
            SubCard.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                "AutoPlay",
                $"uiAnimAutoPlay-{ClipIdx}",
                Clip.AutoPlay,
                IsReadOnly,
                _ => TryHandleAction($"editor.ui-anim:toggleAutoPlay:{ClipIdx}"),
                $"editor.ui-anim:toggleAutoPlay:{ClipIdx}"));
            SubCard.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                "Loop",
                $"uiAnimLoop-{ClipIdx}",
                Clip.Loop,
                IsReadOnly,
                _ => TryHandleAction($"editor.ui-anim:toggleLoop:{ClipIdx}"),
                $"editor.ui-anim:toggleLoop:{ClipIdx}"));

            for (var TrackIndex = 0; TrackIndex < Tracks.Count; TrackIndex++)
            {
                var TrkIdx = TrackIndex;
                var Track = Tracks[TrkIdx];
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

                var DeleteTrackButton = AssetEditorRetainedUi.CreateButton(
                    $"uiAnimDelTrack-{ClipIdx}-{TrkIdx}",
                    "Remove",
                    () => TryHandleAction($"editor.ui-anim:removeTrack:{ClipIdx}:{TrkIdx}"),
                    !IsReadOnly,
                    false,
                    true,
                    false,
                    $"editor.ui-anim:removeTrack:{ClipIdx}:{TrkIdx}",
                    20.0f);
                var TrackCard = CreateInspectorNestedCard($"Track {TrkIdx + 1}", DeleteTrackButton);
                TrackCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Target",
                    $"uiAnimTarget-{ClipIdx}-{TrkIdx}",
                    Track.TargetId,
                    TargetOptions,
                    IsReadOnly,
                    Value => TryHandleAction($"editor.ui-anim:trackTarget:{ClipIdx}:{TrkIdx}:{Value}"),
                    $"editor.ui-anim:trackTarget:{ClipIdx}:{TrkIdx}:"));
                TrackCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Property",
                    $"uiAnimProp-{ClipIdx}-{TrkIdx}",
                    Track.Property,
                    AnimationPropertyOptions,
                    IsReadOnly,
                    Value => TryHandleAction($"editor.ui-anim:trackProp:{ClipIdx}:{TrkIdx}:{Value}"),
                    $"editor.ui-anim:trackProp:{ClipIdx}:{TrkIdx}:"));
                if (IsColorProp)
                {
                    TrackCard.Body.AddChild(CreateColorFieldRow(
                        "Start Value",
                        StartText,
                        ThemeTokens,
                        Value => TryHandleAction($"editor.ui-anim:trackStart:{ClipIdx}:{TrkIdx}:{Value}"),
                        $"uiAnimStart-{ClipIdx}-{TrkIdx}",
                        $"editor.ui-anim:trackStart:{ClipIdx}:{TrkIdx}:"));
                    TrackCard.Body.AddChild(CreateColorFieldRow(
                        "End Value",
                        EndText,
                        ThemeTokens,
                        Value => TryHandleAction($"editor.ui-anim:trackEnd:{ClipIdx}:{TrkIdx}:{Value}"),
                        $"uiAnimEnd-{ClipIdx}-{TrkIdx}",
                        $"editor.ui-anim:trackEnd:{ClipIdx}:{TrkIdx}:"));
                }
                else
                {
                    TrackCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                        "Start Value",
                        StartText,
                        IsReadOnly,
                        Value => TryHandleAction($"editor.ui-anim:trackStart:{ClipIdx}:{TrkIdx}:{Value}"),
                        $"uiAnimStart-{ClipIdx}-{TrkIdx}",
                        null,
                        $"editor.ui-anim:trackStart:{ClipIdx}:{TrkIdx}:"));
                    TrackCard.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                        "End Value",
                        EndText,
                        IsReadOnly,
                        Value => TryHandleAction($"editor.ui-anim:trackEnd:{ClipIdx}:{TrkIdx}:{Value}"),
                        $"uiAnimEnd-{ClipIdx}-{TrkIdx}",
                        null,
                        $"editor.ui-anim:trackEnd:{ClipIdx}:{TrkIdx}:"));
                }
                TrackCard.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Easing",
                    $"uiAnimEase-{ClipIdx}-{TrkIdx}",
                    EndEasing,
                    AnimationEasingOptions,
                    IsReadOnly,
                    Value => TryHandleAction($"editor.ui-anim:trackEase:{ClipIdx}:{TrkIdx}:{Value}"),
                    $"editor.ui-anim:trackEase:{ClipIdx}:{TrkIdx}:"));
                SubCard.Body.AddChild(TrackCard.Card);
            }

            SubCard.Body.AddChild(AssetEditorRetainedUi.CreateButton(
                $"uiAnimAddTrack-{ClipIdx}",
                "+ Add Track",
                () => TryHandleAction($"editor.ui-anim:addTrack:{ClipIdx}"),
                !IsReadOnly,
                false,
                false,
                false,
                $"editor.ui-anim:addTrack:{ClipIdx}",
                22.0f));
            Section.Body.AddChild(SubCard.Card);
        }

        Content.AddChild(Section.Card);
    }

    private void AppendSelectedNodeSections(
        VerticalStackWidget Content,
        UiDocumentAsset Doc,
        UiWidgetNode Node,
        UiWidgetNode? Parent)
    {
        AppendWidgetSection(Content, Doc, Node);
        AppendSlotSection(Content, Node.Slot, Parent?.Type);
        AppendPropsSection(Content, Node);
        AppendBehaviorsSection(Content, Node);
        AppendLocalStyleSection(Content, Node);
        AppendBindingsAndCommandSection(Content, Doc, Node);
    }

    private void AppendWidgetSection(VerticalStackWidget Content, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard($"Widget: {Node.Id}", Node.Type);
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Id",
            Node.Id,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-node:id:" + Value),
            "uiNodeId",
            null,
            "editor.ui-node:id:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Name",
            Node.Name,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-node:name:" + Value),
            "uiNodeName",
            null,
            "editor.ui-node:name:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
            "Visible",
            "uiNodeVisible",
            Node.Visible,
            IsReadOnly,
            _ => TryHandleAction("editor.ui-node:toggleVisible"),
            "editor.ui-node:toggleVisible"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
            "Enabled",
            "uiNodeEnabled",
            Node.Enabled,
            IsReadOnly,
            _ => TryHandleAction("editor.ui-node:toggleEnabled"),
            "editor.ui-node:toggleEnabled"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Tooltip",
            Node.Tooltip ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-node:tooltip:" + Value),
            "uiNodeTooltip",
            null,
            "editor.ui-node:tooltip:"));

        var StyleOptions = CollectCompatibleStyleOptions(Doc, Node.Type);
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Style Preset",
            "uiNodeStyleId",
            Node.StyleId ?? string.Empty,
            StyleOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-node:styleId:" + Value),
            "editor.ui-node:styleId:"));
        Content.AddChild(Section.Card);
    }

    private void AppendSlotSection(VerticalStackWidget Content, UiWidgetSlotData Slot, string? ParentType)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard("Layout Slot");
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Width Mode",
            "uiSlotWMode",
            Slot.WidthMode,
            SizeModeOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:widthMode:" + Value),
            "editor.ui-slot:widthMode:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Width",
            Slot.Width.ToString("0.##", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:width:" + Value),
            "uiSlotW",
            null,
            "editor.ui-slot:width:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Height Mode",
            "uiSlotHMode",
            Slot.HeightMode,
            SizeModeOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:heightMode:" + Value),
            "editor.ui-slot:heightMode:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Height",
            Slot.Height.ToString("0.##", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:height:" + Value),
            "uiSlotH",
            null,
            "editor.ui-slot:height:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Horizontal Align",
            "uiSlotHAlign",
            Slot.HorizontalAlignment.ToString(),
            AlignmentOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:hAlign:" + Value),
            "editor.ui-slot:hAlign:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Vertical Align",
            "uiSlotVAlign",
            Slot.VerticalAlignment.ToString(),
            AlignmentOptions,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:vAlign:" + Value),
            "editor.ui-slot:vAlign:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "ZOrder",
            Slot.ZOrder.ToString(CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => TryHandleAction("editor.ui-slot:zOrder:" + Value),
            "uiSlotZ",
            null,
            "editor.ui-slot:zOrder:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
            "Clip Content",
            "uiSlotClip",
            Slot.ClipContent,
            IsReadOnly,
            _ => TryHandleAction("editor.ui-slot:toggleClip"),
            "editor.ui-slot:toggleClip"));

        if (string.Equals(ParentType, "Canvas", StringComparison.Ordinal))
        {
            Section.Body.AddChild(AssetEditorRetainedUi.CreateVectorFieldRow(
                "Canvas Anchor",
                [
                    (
                        "X",
                        "uiSlotAx",
                        Slot.AnchorX.ToString("0.##", CultureInfo.InvariantCulture),
                        Value => TryHandleAction("editor.ui-slot:anchorX:" + Value),
                        "editor.ui-slot:anchorX:"
                    ),
                    (
                        "Y",
                        "uiSlotAy",
                        Slot.AnchorY.ToString("0.##", CultureInfo.InvariantCulture),
                        Value => TryHandleAction("editor.ui-slot:anchorY:" + Value),
                        "editor.ui-slot:anchorY:"
                    ),
                ],
                IsReadOnly));
            Section.Body.AddChild(AssetEditorRetainedUi.CreateVectorFieldRow(
                "Canvas Offset",
                [
                    (
                        "X",
                        "uiSlotOx",
                        Slot.OffsetX.ToString("0.##", CultureInfo.InvariantCulture),
                        Value => TryHandleAction("editor.ui-slot:offsetX:" + Value),
                        "editor.ui-slot:offsetX:"
                    ),
                    (
                        "Y",
                        "uiSlotOy",
                        Slot.OffsetY.ToString("0.##", CultureInfo.InvariantCulture),
                        Value => TryHandleAction("editor.ui-slot:offsetY:" + Value),
                        "editor.ui-slot:offsetY:"
                    ),
                ],
                IsReadOnly));
        }

        Content.AddChild(Section.Card);
    }

    private void AppendPropsSection(VerticalStackWidget Content, UiWidgetNode Node)
    {
        var Props = Node.Props;
        var Section = AssetEditorRetainedUi.CreateSectionCard("Widget Properties");
        var InitialCount = Section.Body.Children.Count;

        switch (Node.Type)
        {
            case "HorizontalStack":
            case "VerticalStack":
            case "WrapStack":
            case "UniformGrid":
            case "Repeat":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Gap",
                    (Props.Gap ?? 4.0f).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:gap:" + Value),
                    "uiPropGap",
                    null,
                    "editor.ui-prop:gap:"));
                if (Node.Type == "UniformGrid")
                {
                    Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                        "Columns",
                        (Props.Columns ?? 4).ToString(CultureInfo.InvariantCulture),
                        IsReadOnly,
                        Value => TryHandleAction("editor.ui-prop:columns:" + Value),
                        "uiPropColumns",
                        null,
                        "editor.ui-prop:columns:"));
                }
                if (Node.Type == "Repeat")
                {
                    Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                        "Items Path",
                        Props.ItemsPath ?? string.Empty,
                        IsReadOnly,
                        Value => TryHandleAction("editor.ui-prop:itemsPath:" + Value),
                        "uiPropItemsPath",
                        null,
                        "editor.ui-prop:itemsPath:"));
                }
                break;
            case "SplitPanel":
            {
                var OrientationValue = string.Equals(Props.Orientation, "vertical", StringComparison.OrdinalIgnoreCase)
                    ? "vertical"
                    : "horizontal";
                Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Orientation",
                    "uiPropOrientation",
                    OrientationValue,
                    OrientationOptions,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:orientation:" + Value),
                    "editor.ui-prop:orientation:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Split Ratio",
                    (Props.SplitRatio ?? 0.5f).ToString("0.###", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:splitRatio:" + Value),
                    "uiPropSplitRatio",
                    null,
                    "editor.ui-prop:splitRatio:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Min First",
                    (Props.MinFirstSize ?? 80.0f).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:minFirstSize:" + Value),
                    "uiPropMinFirstSize",
                    null,
                    "editor.ui-prop:minFirstSize:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Min Second",
                    (Props.MinSecondSize ?? 80.0f).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:minSecondSize:" + Value),
                    "uiPropMinSecondSize",
                    null,
                    "editor.ui-prop:minSecondSize:"));
                break;
            }
            case "ListView":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Items Path",
                    Props.ItemsPath ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:itemsPath:" + Value),
                    "uiPropItemsPath",
                    null,
                    "editor.ui-prop:itemsPath:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Item Height",
                    (Props.ItemHeight ?? 32.0f).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:itemHeight:" + Value),
                    "uiPropItemHeight",
                    null,
                    "editor.ui-prop:itemHeight:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Gap",
                    (Props.Gap ?? 2.0f).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:gap:" + Value),
                    "uiPropGap",
                    null,
                    "editor.ui-prop:gap:"));
                break;
            case "If":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Condition Path",
                    Props.ConditionPath ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:conditionPath:" + Value),
                    "uiPropConditionPath",
                    null,
                    "editor.ui-prop:conditionPath:"));
                break;
            case "Text":
            case "Button":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Text",
                    Props.Text ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:text:" + Value),
                    "uiPropText",
                    null,
                    "editor.ui-prop:text:"));
                break;
            case "TextInput":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Text",
                    Props.Text ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:text:" + Value),
                    "uiPropText",
                    null,
                    "editor.ui-prop:text:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Placeholder",
                    Props.Placeholder ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:placeholder:" + Value),
                    "uiPropPlaceholder",
                    null,
                    "editor.ui-prop:placeholder:"));
                break;
            case "CheckBox":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Label",
                    Props.Text ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:text:" + Value),
                    "uiPropText",
                    null,
                    "editor.ui-prop:text:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                    "Checked",
                    "uiPropChecked",
                    Props.Checked ?? false,
                    IsReadOnly,
                    _ => TryHandleAction("editor.ui-prop:toggleChecked"),
                    "editor.ui-prop:toggleChecked"));
                break;
            case "NumberInput":
            case "Slider":
            case "ProgressBar":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Min",
                    (Props.Min ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:min:" + Value),
                    "uiPropMin",
                    null,
                    "editor.ui-prop:min:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Max",
                    (Props.Max ?? 100.0).ToString("0.###", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:max:" + Value),
                    "uiPropMax",
                    null,
                    "editor.ui-prop:max:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Value",
                    (Props.Value ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:value:" + Value),
                    "uiPropVal",
                    null,
                    "editor.ui-prop:value:"));
                if (Node.Type == "ProgressBar")
                {
                    Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                        "Show %",
                        "uiPropShowPct",
                        Props.ShowPercentage ?? false,
                        IsReadOnly,
                        _ => TryHandleAction("editor.ui-prop:toggleShowPct"),
                        "editor.ui-prop:toggleShowPct"));
                }
                break;
            case "Image":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Image Asset",
                    "uiPropImgAsset",
                    Props.ImageAsset ?? string.Empty,
                    UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)"),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:imageAsset:" + Value),
                    "editor.ui-prop:imageAsset:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "9-Slice Margins",
                    Props.NineSliceMargins.HasValue
                        ? $"{Props.NineSliceMargins.Value.Left:0.##}, {Props.NineSliceMargins.Value.Top:0.##}, {Props.NineSliceMargins.Value.Right:0.##}, {Props.NineSliceMargins.Value.Bottom:0.##}"
                        : string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:nineSliceMargins:" + Value),
                    "uiPropNineSlice",
                    "L, T, R, B",
                    "editor.ui-prop:nineSliceMargins:"));
                Section.Body.AddChild(AssetEditorRetainedUi.CreateCheckBoxRow(
                    "Preserve Aspect",
                    "uiPropAspect",
                    Props.PreserveAspect ?? true,
                    IsReadOnly,
                    _ => TryHandleAction("editor.ui-prop:toggleAspect"),
                    "editor.ui-prop:toggleAspect"));
                break;
            case "Slot":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Slot Name",
                    Props.SlotName ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:slotName:" + Value),
                    "uiPropSlotName",
                    null,
                    "editor.ui-prop:slotName:"));
                break;
            case "WidgetUse":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "Component Asset",
                    "uiPropComponentAsset",
                    Props.ComponentAsset ?? string.Empty,
                    UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "UiDocument", "(Select Component)"),
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-prop:componentAsset:" + Value),
                    "editor.ui-prop:componentAsset:"));
                AppendWidgetUseParameters(Section.Body, Node);
                break;
            case "CustomWidget":
                Section.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                    "Custom Type",
                    Props.CustomWidgetType ?? string.Empty));
                AppendCustomWidgetProperties(Section.Body, Node);
                break;
        }

        if (Section.Body.Children.Count == InitialCount)
        {
            Section.Body.AddChild(CreateInspectorEmptyText("No widget-specific properties"));
        }
        Content.AddChild(Section.Card);
    }

    private void AppendCustomWidgetProperties(VerticalStackWidget Body, UiWidgetNode Node)
    {
        var TypeId = Node.Props.CustomWidgetType ?? string.Empty;
        UiCustomWidgetMetadata? Meta = null;
        var FoundMeta = UiCustomWidgetRegistry.TryGetMetadata(TypeId, out Meta);
        if (!FoundMeta || Meta is null)
        {
            return;
        }
        AppendTypedPropertyEditors(
            Body,
            Meta.Properties,
            Node.Props.ParameterOverrides,
            "uiPropCustom-",
            "editor.ui-prop:paramOverride:");
    }

    private void AppendTypedPropertyEditors(
        VerticalStackWidget Body,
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
                var SelectedBool = string.Equals(Current, "true", StringComparison.OrdinalIgnoreCase)
                    ? "true"
                    : "false";
                Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    PropDesc.Name,
                    ControlId,
                    SelectedBool,
                    BooleanChoiceOptions,
                    IsReadOnly,
                    Value => TryHandleAction(ItemAction + Value),
                    ItemAction));
            }
            else if (Underlying.IsEnum)
            {
                var EnumNames = Enum.GetNames(Underlying);
                var EnumOptions = new (string Id, string Label)[EnumNames.Length];
                for (var EnumIdx = 0; EnumIdx < EnumNames.Length; EnumIdx++)
                {
                    EnumOptions[EnumIdx] = (EnumNames[EnumIdx], EnumNames[EnumIdx]);
                }
                Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    PropDesc.Name,
                    ControlId,
                    Current ?? EnumNames.FirstOrDefault() ?? string.Empty,
                    EnumOptions,
                    IsReadOnly,
                    Value => TryHandleAction(ItemAction + Value),
                    ItemAction));
            }
            else
            {
                Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    PropDesc.Name,
                    Current ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction(ItemAction + Value),
                    ControlId,
                    null,
                    ItemAction));
            }
        }
    }

    private void AppendBehaviorsSection(VerticalStackWidget Content, UiWidgetNode Node)
    {
        var BadgeText = Node.Behaviors.Count > 0
            ? Node.Behaviors.Count.ToString(CultureInfo.InvariantCulture)
            : null;
        var Section = AssetEditorRetainedUi.CreateSectionCard("Behaviors", BadgeText);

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
            var RemoveAction = "editor.ui-behavior:remove:" + EscType;

            var RemoveButton = AssetEditorRetainedUi.CreateButton(
                "uiBehaviorRemove-" + SafeType,
                "Remove",
                () => TryHandleAction(RemoveAction),
                !IsReadOnly,
                false,
                true,
                false,
                RemoveAction,
                20.0f);
            var BehaviorCard = CreateInspectorSubCard(Header, RemoveButton);
            if (Registered && Meta is not null && Meta.Properties.Count > 0)
            {
                AppendTypedPropertyEditors(
                    BehaviorCard.Body,
                    Meta.Properties,
                    Attachment.Properties,
                    "uiBehaviorProp-" + SafeType + "-",
                    "editor.ui-behavior:prop:" + EscType + ":");
            }
            Section.Body.AddChild(BehaviorCard.Card);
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
        Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Add Behavior",
            "uiBehaviorAdd",
            string.Empty,
            AddOptions,
            IsReadOnly || AddOptions.Count <= 1,
            Value => TryHandleAction("editor.ui-behavior:add:" + Value),
            "editor.ui-behavior:add:"));
        Content.AddChild(Section.Card);
    }

    private void AppendWidgetUseParameters(VerticalStackWidget Body, UiWidgetNode Node)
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
                var ParamAction = "editor.ui-prop:paramOverride:" + Enc + ":";
                Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Param: " + Param.Name,
                    Current,
                    IsReadOnly,
                    Value => TryHandleAction(ParamAction + Value),
                    "uiPropParam-" + Enc,
                    null,
                    ParamAction));
            }
            if (!string.IsNullOrWhiteSpace(CompDoc.Controller))
            {
                UiControllerMetadata? CompCtrlMeta = null;
                var HasControllerMeta = UiControllerRegistry.TryGetMetadata(CompDoc.Controller, out CompCtrlMeta);
                if (HasControllerMeta && CompCtrlMeta is not null)
                {
                    AppendTypedPropertyEditors(
                        Body,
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

    private void AppendLocalStyleSection(VerticalStackWidget Content, UiWidgetNode Node)
    {
        var Ls = Node.LocalStyle ?? new UiWidgetLocalStyleData();
        var ThemeTokens = ActiveScreenInstance?.Theme ?? UiThemeTokens.DefaultDark;
        var Section = AssetEditorRetainedUi.CreateSectionCard("Local Style Overrides");
        Section.Body.AddChild(CreateColorFieldRow(
            "Background",
            Ls.BackgroundColor ?? string.Empty,
            ThemeTokens,
            Value => TryHandleAction("editor.ui-local:backgroundColor:" + Value),
            "uiLocalBg",
            "editor.ui-local:backgroundColor:"));
        Section.Body.AddChild(CreateColorFieldRow(
            "Text Color",
            Ls.TextColor ?? string.Empty,
            ThemeTokens,
            Value => TryHandleAction("editor.ui-local:textColor:" + Value),
            "uiLocalText",
            "editor.ui-local:textColor:"));
        Section.Body.AddChild(CreateColorFieldRow(
            "Border Color",
            Ls.BorderColor ?? string.Empty,
            ThemeTokens,
            Value => TryHandleAction("editor.ui-local:borderColor:" + Value),
            "uiLocalBorder",
            "editor.ui-local:borderColor:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Border Thickness",
            Ls.BorderThickness.HasValue ? Ls.BorderThickness.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-local:borderThickness:" + Value),
            "uiLocalBorderW",
            null,
            "editor.ui-local:borderThickness:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Corner Radius",
            Ls.CornerRadius ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-local:cornerRadius:" + Value),
            "uiLocalRadius",
            null,
            "editor.ui-local:cornerRadius:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Font Size",
            Ls.FontSize ?? string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-local:fontSize:" + Value),
            "uiLocalFontSize",
            null,
            "editor.ui-local:fontSize:"));
        Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Opacity",
            Ls.Opacity.HasValue ? Ls.Opacity.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
            IsReadOnly,
            Value => TryHandleAction("editor.ui-local:opacity:" + Value),
            "uiLocalOpacity",
            null,
            "editor.ui-local:opacity:"));
        Content.AddChild(Section.Card);
    }

    private void AppendBindingsAndCommandSection(VerticalStackWidget Content, UiDocumentAsset Doc, UiWidgetNode Node)
    {
        var Section = AssetEditorRetainedUi.CreateSectionCard("MVVM Bindings & Commands");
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
            UiCustomWidgetMetadata? CustomMeta = null;
            var HasCustomMeta = UiCustomWidgetRegistry.TryGetMetadata(Node.Props.CustomWidgetType ?? string.Empty, out CustomMeta);
            if (HasCustomMeta && CustomMeta is not null)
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
                            var HasCompCtrl = UiControllerRegistry.TryGetMetadata(CompDoc.Controller, out CompCtrlMeta);
                            if (HasCompCtrl && CompCtrlMeta is not null)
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
            BindableProps.AddRange(
            [
                "text",
                "value",
                "checked",
                "visible",
                "enabled",
            ]);
        }

        foreach (var Prop in BindableProps)
        {
            var PropName = Prop;
            UiPropertyBindingData? Current = null;
            if (Node.Bindings is not null)
            {
                Node.Bindings.TryGetValue(PropName, out Current);
            }
            var BindAction = "editor.ui-bind:" + PropName + ":";
            Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                "Bind " + PropName,
                "uiBind-" + PropName,
                Current?.Path ?? string.Empty,
                PathDropdown,
                IsReadOnly,
                Value => TryHandleAction(BindAction + Value),
                BindAction));
            if (Current is not null)
            {
                var CanWrite = PathOptions.FirstOrDefault(
                    P => string.Equals(P.Path, Current.Path, StringComparison.OrdinalIgnoreCase))?.Writable ?? false;
                var ModeOptions = CanWrite ? TwoWayBindingModeOptions : ReadOnlyBindingModeOptions;
                var ModeAction = "editor.ui-bind-mode:" + PropName + ":";
                Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                    "  Mode (" + PropName + ")",
                    "uiBindMode-" + PropName,
                    Current.Mode.ToString(),
                    ModeOptions,
                    IsReadOnly || !CanWrite,
                    Value => TryHandleAction(ModeAction + Value),
                    ModeAction));
            }
        }

        var SupportsNodeCommand = Node.Type is "Button" or "CheckBox";
        if (!SupportsNodeCommand && string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal))
        {
            UiCustomWidgetMetadata? CmdMeta = null;
            var HasCmdMeta = UiCustomWidgetRegistry.TryGetMetadata(Node.Props.CustomWidgetType ?? string.Empty, out CmdMeta);
            if (HasCmdMeta && CmdMeta is not null)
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
            Section.Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                "Command",
                "uiNodeCommand",
                Node.Command?.Name ?? string.Empty,
                CmdOptions,
                IsReadOnly,
                Value => TryHandleAction("editor.ui-node:commandName:" + Value),
                "editor.ui-node:commandName:"));
            if (Node.Command is not null)
            {
                Section.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
                    "Command Parameter",
                    Node.Command.Parameter ?? string.Empty,
                    IsReadOnly,
                    Value => TryHandleAction("editor.ui-node:commandParam:" + Value),
                    "uiNodeCommandParam",
                    null,
                    "editor.ui-node:commandParam:"));
            }
        }

        Content.AddChild(Section.Card);
    }

    private UiWidget CreateColorFieldRow(
        string Label,
        string Value,
        UiThemeTokens ThemeTokens,
        Action<string> OnCommit,
        string InputId,
        string ActionName)
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Row.AddChild(new TextWidget
        {
            Text = Label ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(84.0f),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        var EditorGroup = new HorizontalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        var SwatchColor = string.IsNullOrWhiteSpace(Value)
            ? UiColor.Transparent
            : ThemeTokens.ResolveColor(Value, AssetEditorRetainedUi.RecessedWellColor);
        EditorGroup.AddChild(AssetEditorRetainedUi.CreateColorSwatch(SwatchColor, 18.0f, 18.0f));

        var Input = new TextInputWidget
        {
            Id = InputId ?? string.Empty,
            Value = Value ?? string.Empty,
            ReadOnly = IsReadOnly,
            Enabled = !IsReadOnly,
            Focusable = !IsReadOnly,
            ActionName = IsReadOnly ? string.Empty : (ActionName ?? string.Empty),
            KeepFocusOnSubmit = true,
            Style = InspectorColorInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        if (!IsReadOnly)
        {
            Input.TextCommitted += Committed =>
            {
                OnCommit(Committed);
            };
        }
        EditorGroup.AddChild(Input);
        Row.AddChild(EditorGroup);
        return Row;
    }

    private static (PanelWidget Card, VerticalStackWidget Body) CreateInspectorSubCard(
        string Title,
        UiWidget? HeaderRight = null)
    {
        return CreateInspectorCardShell(Title, AssetEditorRetainedUi.RecessedWellColor, 7.0f, HeaderRight);
    }

    private static (PanelWidget Card, VerticalStackWidget Body) CreateInspectorNestedCard(
        string Title,
        UiWidget? HeaderRight = null)
    {
        return CreateInspectorCardShell(Title, AssetEditorRetainedUi.SurfaceColor, 6.0f, HeaderRight);
    }

    private static (PanelWidget Card, VerticalStackWidget Body) CreateInspectorCardShell(
        string Title,
        UiColor Background,
        float Padding,
        UiWidget? HeaderRight)
    {
        var Card = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = Background,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.All(Padding),
            },
        };

        var Body = new VerticalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var Header = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Header.AddChild(new TextWidget
        {
            Text = Title ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        if (HeaderRight is not null)
        {
            Header.AddChild(HeaderRight);
        }
        Body.AddChild(Header);
        Card.AddChild(Body);
        return (Card, Body);
    }

    private static TextWidget CreateInspectorEmptyText(string Message)
    {
        return new TextWidget
        {
            Text = Message ?? string.Empty,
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
                TextOverflow = UiTextOverflow.Wrap,
            },
        };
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
