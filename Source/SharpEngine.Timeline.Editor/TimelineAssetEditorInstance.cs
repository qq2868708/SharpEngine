using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.Playables;
using SharpEngine.UI;

namespace SharpEngine.Timeline;

internal sealed class TimelineAssetEditorInstance : IAssetEditorInstance
{
    private float TimelineWidth = 1200.0f;
    private float TimelineHeight = 320.0f;
    private readonly EditorAssetOpenContext Context;
    private readonly TimelineAssetToolDocument Tool;
    private readonly AssetRegistry Assets;
    private readonly List<SkeletalMeshAsset> CompatibleMeshes = [];
    private readonly AssetPreviewWorld PreviewWorld;
    private readonly WorldPreview Preview;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private readonly TimelineRetainedPanel TimelinePanel;
    private SkeletalAnimationAsset? PreviewAnimation;
    private SkeletalMeshAsset? PreviewMesh;
    private string? DefaultPreviewMeshId;
    private bool PreviewMeshOverridden;
    private TimelineClip? PreviewClip;
    private TimelineView? SubscribedView;
    private ulong LastSyncedViewRevision;

    private bool IsPlaying
    {
        get
        {
            return Tool.View?.IsPlaying == true;
        }
    }

    public TimelineAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        PreviewWorld = new AssetPreviewWorld(Context.Runtime.Components ??
            throw new InvalidOperationException("Component registry is unavailable"), "animation-preview:" + Context.Asset.Id);
        Preview = new WorldPreview(PreviewWorld.World, Context.Runtime.Assets, "timelinePreviewViewport", "asset-preview");

        Assets = Context.Runtime.Assets ?? throw new InvalidOperationException(
            "Asset registry is unavailable");
        Tool = new TimelineAssetToolDocument(Assets, Context.Asset, Context.Path);
        PreviewAnimation = Tool.Animation;
        PreviewClip = Tool.Authoring?.Document.Tracks.FirstOrDefault(Track =>
            Track.Type.Equals("skeletal-animation", StringComparison.OrdinalIgnoreCase))?
            .Clips.FirstOrDefault();

        TimelinePanel = new TimelineRetainedPanel(
            () => Tool.View,
            Context.SetStatus,
            HandleTimelineInteractiveMutation);

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "timeline-editor", HandleAfterRetainedInput);
        RetainedPanes.RegisterPane("preview", BuildPreviewFallbackSignature, RebuildPreviewFallbackPane, 640.0f, 360.0f);
        RetainedPanes.RegisterPane("timeline", TimelinePanel.BuildSignature, RebuildTimelinePane, 920.0f, 260.0f);
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 540.0f);

        ResolveCompatibleMeshes();
        SubscribeTimeline();
        UpdatePreviewPose();
        RetainedPanes.SyncAll(Force: true);
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public AssetDescriptor Asset
    {
        get
        {
            return Tool.Asset;
        }
    }

    public string EditorId
    {
        get
        {
            return "timeline-editor";
        }
    }

    public string Title
    {
        get
        {
            return Tool.Asset.Name;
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
            return Tool.IsDirty;
        }
    }

    public bool IsReadOnly
    {
        get
        {
            return !Tool.Writable;
        }
    }

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("preview", "Preview", false),
        new("timeline", "Timeline"),
        new("details", "Details"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("add-notify", "Add Notify", "Edit", 100, "add", true),
        new("undo", "Undo", "Edit", 200, "reset", true),
        new("redo", "Redo", "Edit", 210, "reset", true),
    ];

    private TimelineAuthoringSession Authoring
    {
        get
        {
            return Tool.Authoring ??
                throw new InvalidOperationException("This asset does not have a Timeline document");
        }
    }

    private TimelineView View
    {
        get
        {
            return Tool.View ?? throw new InvalidOperationException("This asset does not have a Timeline view");
        }
        set
        {
            Tool.View = value;
            SubscribeTimeline();
        }
    }

    private TimelineDocument Document
    {
        get
        {
            return Authoring.Document;
        }
    }

    private bool HasTimeline
    {
        get
        {
            return Tool.Authoring is not null;
        }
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
                    NodeId = "asset.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.74f,
                    First = new DockNodeState
                    {
                        NodeId = "asset.left",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Vertical,
                        Ratio = 0.58f,
                        First = Tabs("asset.preview", "asset.preview.tabs", "preview"),
                        Second = Tabs("asset.timeline", "asset.timeline.tabs", "timeline"),
                    },
                    Second = Tabs("asset.details", "asset.details.tabs", "details"),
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
            "play" => HasTimeline && !IsPlaying,
            "pause" => HasTimeline && IsPlaying,
            "stop" => HasTimeline && (IsPlaying || View.State.CurrentTime > 0),
            "seek-start" => HasTimeline && View.State.CurrentTime > 0,
            "add-notify" => HasTimeline && !IsReadOnly && !IsPlaying,
            "undo" => HasTimeline && !IsPlaying && Tool.CanUndo,
            "redo" => HasTimeline && !IsPlaying && Tool.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        switch (CommandId)
        {
            case "play":
                StartPlayback();
                break;
            case "pause":
                View.Pause();
                TimelinePanel.InvalidateCanvas();
                Context.SetStatus("Timeline preview paused");
                break;
            case "stop":
                StopPlayback();
                break;
            case "seek-start":
                Seek(0);
                break;
            case "add-notify":
                AddNotify();
                break;
            case "undo":
                Undo();
                break;
            case "redo":
                Redo();
                break;
        }
    }

    public bool TryHandleAction(string Action)
    {
        const string SelectPrefix = "editor.timeline-select:";
        if (Action.StartsWith(SelectPrefix, StringComparison.Ordinal) && HasTimeline)
        {
            View.SelectClip(Action[SelectPrefix.Length..]);
            TimelinePanel.InvalidateCanvas();
            return true;
        }

        if (Preview.Viewport.TryHandleAction(Action))
        {
            return true;
        }
        if (HasTimeline && View.TryHandleAction(Action))
        {
            TimelinePanel.InvalidateCanvas();
            return true;
        }

        const string MeshPrefix = "editor.timeline-preview-mesh:";
        if (Action.StartsWith(MeshPrefix, StringComparison.Ordinal))
        {
            SetPreviewMesh(Uri.UnescapeDataString(Action[MeshPrefix.Length..]));
            return true;
        }
        if (Action == "editor.timeline-preview-default")
        {
            PreviewMeshOverridden = false;
            SetPreviewMesh(DefaultPreviewMeshId);
            return true;
        }

        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => BuildPreviewMarkup(),
            "timeline" => RetainedPanes.BuildViewportMarkup("timeline"),
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Tool.Save();
        SharpEngine.World.SceneRenderer.InvalidateAssets(Assets);
        SubscribeTimeline();
        UpdatePreviewPose();
        RetainedPanes.SyncAll();
        TimelinePanel.InvalidateCanvas();
    }

    public void Update(float DeltaSeconds)
    {
        SubscribeTimeline();
        if (HasTimeline && float.IsFinite(DeltaSeconds) && DeltaSeconds >= 0)
        {
            View.Update(DeltaSeconds);
            if (View.StateRevision != LastSyncedViewRevision)
            {
                LastSyncedViewRevision = View.StateRevision;
                TimelinePanel.InvalidateCanvas();
            }
        }
        RetainedPanes.UpdateAll(DeltaSeconds);
        TimelinePanel.SyncMetrics(out TimelineWidth, out TimelineHeight);
        SubmitPreviewFrame();
    }

    public JsonObject Describe()
    {
        TimelinePanel.SyncMetrics(out TimelineWidth, out TimelineHeight);
        var State = Tool.Describe();
        State["schemaVersion"] = 2;
        State["editorRootId"] = Context.EditorRootId;
        State["previewMeshId"] = PreviewMesh?.AssetId;
        State["defaultPreviewMeshId"] = DefaultPreviewMeshId;
        State["previewMeshOverridden"] = PreviewMeshOverridden;
        State["panes"] = new JsonArray(Panes.Select(Pane => (JsonNode)Pane.PaneId).ToArray());
        State["playing"] = IsPlaying;
        State["previewWorld"] = PreviewWorld.Describe();
        State["viewport"] = Preview.Viewport.Describe();
        State["notifyPreview"] = "ignored";
        if (HasTimeline)
        {
            State["timelineState"] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["stateRevision"] = View.StateRevision,
                ["playing"] = View.IsPlaying,
                ["pixelsPerSecond"] = View.State.PixelsPerSecond,
                ["horizontalScroll"] = View.State.HorizontalScroll,
                ["view"] = JsonNode.Parse(View.BuildSnapshot(TimelineWidth, TimelineHeight).ToJson()),
            };
        }
        return State;
    }

    public void Dispose()
    {
        if (SubscribedView is not null)
        {
            SubscribedView.Pause();
            SubscribedView.TimeChanged -= OnTimelineTimeChanged;
            SubscribedView.PlaybackChanged -= OnTimelinePlaybackChanged;
            SubscribedView = null;
        }
        RetainedPanes.Dispose();
    }

    private string BuildPreviewMarkup()
    {
        if (PreviewAnimation is null || PreviewClip is null)
        {
            return RetainedPanes.BuildViewportMarkup("preview");
        }

        return Preview.Viewport.BuildMarkup(PreviewAnimation.Name);
    }

    private void HandleAfterRetainedInput()
    {
        RetainedPanes.SyncAll();
    }

    private void HandleTimelineInteractiveMutation()
    {
        UpdatePreviewPose();
        RetainedPanes.SyncPane("details");
    }

    private string BuildPreviewFallbackSignature()
    {
        return (PreviewAnimation is null || PreviewClip is null) ? "empty" : "active";
    }

    private void RebuildPreviewFallbackPane(UiHost Host)
    {
        var Container = new PanelWidget
        {
            Id = "timelinePreviewEmpty",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                Padding = UiThickness.All(16.0f),
            },
        };
        Container.AddChild(new TextWidget
        {
            Text = "No skeletal animation clip is available for preview",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 12.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        Host.Root = Container;
    }

    private void RebuildTimelinePane(UiHost Host)
    {
        Host.Root = TimelinePanel.BuildRoot();
    }

    private string BuildDetailsSignature()
    {
        var Revision = HasTimeline ? Authoring.DocumentRevision : 0UL;
        var Builder = new StringBuilder(128);
        Builder.Append(Revision.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(IsReadOnly ? '1' : '0')
            .Append('|')
            .Append(IsDirty ? '1' : '0')
            .Append('|')
            .Append(PreviewMesh?.AssetId ?? string.Empty)
            .Append('|')
            .Append(DefaultPreviewMeshId ?? string.Empty)
            .Append('|')
            .Append(PreviewMeshOverridden ? '1' : '0')
            .Append('|')
            .Append(CompatibleMeshes.Count.ToString(CultureInfo.InvariantCulture));
        return Builder.ToString();
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("timelineDetailsScroll");

        // Preview Mesh Picker card
        var MeshBadge = CompatibleMeshes.Count > 0
            ? $"{CompatibleMeshes.Count} compatible"
            : null;
        var (MeshCard, MeshBody) = AssetEditorRetainedUi.CreateSectionCard("Preview Mesh", MeshBadge);
        if (CompatibleMeshes.Count == 0)
        {
            MeshBody.AddChild(new TextWidget
            {
                Text = "No compatible meshes",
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
        }
        else
        {
            var DefaultSelected = !PreviewMeshOverridden &&
                string.Equals(PreviewMesh?.AssetId, DefaultPreviewMeshId, StringComparison.OrdinalIgnoreCase);
            var DefaultButton = AssetEditorRetainedUi.CreateButton(
                "timelinePreviewDefault",
                "Skeleton Default",
                HandleSelectDefaultPreviewMesh,
                Enabled: true,
                Selected: DefaultSelected,
                ActionName: "editor.timeline-preview-default",
                Height: 24.0f);
            DefaultButton.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            };
            MeshBody.AddChild(DefaultButton);

            for (var Index = 0; Index < CompatibleMeshes.Count; Index++)
            {
                var Mesh = CompatibleMeshes[Index];
                var MeshId = Mesh.AssetId;
                var IsSelected = string.Equals(PreviewMesh?.AssetId, MeshId, StringComparison.OrdinalIgnoreCase);
                var MeshButton = AssetEditorRetainedUi.CreateButton(
                    null,
                    Mesh.Name,
                    () =>
                    {
                        SetPreviewMesh(MeshId);
                    },
                    Enabled: true,
                    Selected: IsSelected,
                    ActionName: "editor.timeline-preview-mesh:" + Uri.EscapeDataString(MeshId),
                    Height: 24.0f);
                MeshButton.Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                };
                MeshBody.AddChild(MeshButton);
            }
        }
        Content.AddChild(MeshCard);

        // Structured Timeline Metadata card
        var StatusBadge = IsReadOnly ? "Read-Only" : (IsDirty ? "Modified" : "Saved");
        var (SummaryCard, SummaryBody) = AssetEditorRetainedUi.CreateSectionCard("Timeline", StatusBadge);
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Asset ID", Asset.Id));
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Timeline ID",
            HasTimeline ? Document.TimelineId : "(none)"));
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Duration",
            HasTimeline ? FormatTime(Document.Duration) : "00:00.000"));
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Frame Rate",
            HasTimeline ? $"{Number(Document.FrameRate)} fps" : "-"));
        var TrackCount = HasTimeline ? Document.Tracks.Count : 0;
        var ClipCount = HasTimeline ? Document.Tracks.Sum(Track => Track.Clips.Count) : 0;
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Tracks",
            TrackCount.ToString(CultureInfo.InvariantCulture)));
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Clips",
            ClipCount.ToString(CultureInfo.InvariantCulture)));
        SummaryBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Bones",
            (PreviewAnimation?.Bones.Count ?? 0).ToString(CultureInfo.InvariantCulture)));
        Content.AddChild(SummaryCard);

        // Source JSON card
        var Json = Tool.Describe().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        var (SourceCard, SourceBody) = AssetEditorRetainedUi.CreateSectionCard("Source", "JSON");
        var SourceFrame = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(260.0f),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
            },
        };
        var SourceView = AssetEditorRetainedUi.BuildSourceViewRoot(Json);
        SourceView.Id = "timelineDetailsSource";
        SourceFrame.AddChild(SourceView);
        SourceBody.AddChild(SourceFrame);
        Content.AddChild(SourceCard);

        Host.Root = Scroll;
    }

    private void HandleSelectDefaultPreviewMesh()
    {
        PreviewMeshOverridden = false;
        SetPreviewMesh(DefaultPreviewMeshId);
    }

    private void ResolveCompatibleMeshes()
    {
        CompatibleMeshes.Clear();
        DefaultPreviewMeshId = null;
        if (PreviewAnimation?.SkeletonId is null)
        {
            PreviewMesh = null;
            return;
        }

        var Skeleton = SkeletonContent.Load(Assets, PreviewAnimation.SkeletonId);
        DefaultPreviewMeshId = Skeleton.PreviewMeshId;
        foreach (var Descriptor in Assets.Assets.Where(Candidate =>
            Candidate.Type.Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var Mesh = SkeletalMeshContent.Load(Assets, Descriptor.Id);
                SkeletalAnimationCompatibility.Validate(PreviewAnimation, Mesh);
                CompatibleMeshes.Add(Mesh);
            }
            catch (Exception Exception) when (Exception is InvalidDataException or
                IOException or KeyNotFoundException)
            {
            }
        }
        CompatibleMeshes.Sort((Left, Right) => string.Compare(Left.AssetId,
            Right.AssetId, StringComparison.Ordinal));
        SetPreviewMesh(DefaultPreviewMeshId);
    }

    private void SetPreviewMesh(string? AssetId)
    {
        if (AssetId is null)
        {
            PreviewMesh = null;
            PreviewWorld.SetMesh(null, "engine.skeletal-mesh");
            RetainedPanes.SyncPane("details");
            return;
        }

        var Mesh = CompatibleMeshes.FirstOrDefault(Candidate =>
            Candidate.AssetId.Equals(AssetId, StringComparison.OrdinalIgnoreCase));
        if (Mesh is null)
        {
            Context.SetStatus($"Preview mesh is missing or incompatible: {AssetId}");
            return;
        }

        PreviewMesh = Mesh;
        PreviewWorld.SetMesh(Mesh.AssetId, "engine.skeletal-mesh", Mesh.DefaultMaterial, Mesh);
        Preview.Viewport.Frame(Mesh.Positions.Select(Position =>
            new System.Numerics.Vector3(Position.X, Position.Y, Position.Z)));
        UpdatePreviewPose();
        PreviewMeshOverridden = !AssetId.Equals(DefaultPreviewMeshId,
            StringComparison.OrdinalIgnoreCase);
        Context.SetStatus($"Preview mesh · {Mesh.Name}");
        RetainedPanes.SyncPane("details");
    }

    private void SubmitPreviewFrame()
    {
        Preview.Viewport.Render(Context);
    }

    private void SubscribeTimeline()
    {
        if (ReferenceEquals(SubscribedView, Tool.View))
        {
            return;
        }
        if (SubscribedView is not null)
        {
            SubscribedView.TimeChanged -= OnTimelineTimeChanged;
            SubscribedView.PlaybackChanged -= OnTimelinePlaybackChanged;
        }
        SubscribedView = Tool.View;
        LastSyncedViewRevision = SubscribedView?.StateRevision ?? 0UL;
        if (SubscribedView is not null)
        {
            SubscribedView.TimeChanged += OnTimelineTimeChanged;
            SubscribedView.PlaybackChanged += OnTimelinePlaybackChanged;
        }
    }

    private void OnTimelineTimeChanged(TimelineTimeChangedEvent Event)
    {
        // Animation preview only samples the pose. Notify execution belongs to subscribing plugin editors.
        UpdatePreviewPose();
        TimelinePanel.InvalidateCanvas();
    }

    private void OnTimelinePlaybackChanged(TimelinePlaybackChangedEvent Event)
    {
        TimelinePanel.InvalidateCanvas();
    }

    private void UpdatePreviewPose()
    {
        if (PreviewAnimation is null || PreviewClip is null || PreviewMesh is null || !HasTimeline)
        {
            return;
        }
        var Time = Math.Clamp(View.State.CurrentTime - PreviewClip.Start, 0, PreviewClip.Duration);
        var AnimationTime = PreviewClip.SourceStart + Time * PreviewClip.Speed;
        PreviewWorld.SetPose(PreviewAnimation.SamplePreview(AnimationTime,
            PreviewClip.LoopMode == PlayableLoopMode.Loop));
    }

    private void StartPlayback()
    {
        View.Play();
        TimelinePanel.InvalidateCanvas();
        Context.SetStatus("Timeline preview playing");
    }

    private void StopPlayback()
    {
        View.Stop();
        TimelinePanel.InvalidateCanvas();
        Context.SetStatus("Timeline preview stopped");
    }

    private void Seek(double Time)
    {
        View.Seek(Time);
        TimelinePanel.InvalidateCanvas();
        Context.SetStatus($"Timeline cursor · {FormatTime(View.State.CurrentTime)}");
    }

    private void AddNotify()
    {
        var Changed = Tool.AddNotify(out var Message);
        if (!Changed)
        {
            Context.SetStatus(Message);
            return;
        }
        PreviewAnimation = Tool.Animation;
        SubscribeTimeline();
        UpdatePreviewPose();
        RetainedPanes.SyncAll();
        TimelinePanel.InvalidateCanvas();
    }

    private void Undo()
    {
        if (Tool.Undo())
        {
            PreviewAnimation = Tool.Animation;
            View = new TimelineView(Document, View.State);
            UpdatePreviewPose();
            RetainedPanes.SyncAll();
            TimelinePanel.InvalidateCanvas();
        }
    }

    private void Redo()
    {
        if (Tool.Redo())
        {
            PreviewAnimation = Tool.Animation;
            View = new TimelineView(Document, View.State);
            UpdatePreviewPose();
            RetainedPanes.SyncAll();
            TimelinePanel.InvalidateCanvas();
        }
    }

    private static DockNodeState Tabs(string NodeId, string GroupId, string PaneId)
    {
        return new DockNodeState
        {
            NodeId = NodeId,
            Kind = DockNodeKind.Tabs,
            TabGroup = new DockTabGroupState
            {
                GroupId = GroupId,
                ActivePaneId = PaneId,
                Panes =
                [
                    new DockPaneState
                    {
                        PaneId = PaneId,
                    },
                ],
            },
        };
    }

    private static string Number(double Value)
    {
        return Value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatTime(double Seconds)
    {
        var Safe = Math.Max(0, Seconds);
        var Minutes = (int)(Safe / 60);
        var Remaining = Safe - Minutes * 60;
        return $"{Minutes:00}:{Remaining:00.000}";
    }
}
