using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Timeline;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.Playables;
using SharpEngine.UI;

namespace SharpEngine.Animation;

/// <summary>Dedicated skeletal-animation editor backed by pure C# Retained UI and 3D preview.</summary>
internal sealed class SkeletalAnimationEditorExtension : IEditorExtension
{
    private IDisposable? Registration;

    public void Startup(EditorContext Context)
    {
        Registration = Context.AssetOpeners.Register(new EditorAssetOpener(
            "engine.skeletal-animation-editor", "SkeletalAnimation", OpenAsset,
            Priority: -100, EditorId: "skeletal-animation-editor"));
    }

    public void Shutdown()
    {
        Registration?.Dispose();
        Registration = null;
    }

    private static IAssetEditorInstance OpenAsset(EditorAssetOpenContext Context) { return new EditorInstance(Context); }

    private sealed class EditorInstance : IAssetEditorInstance
    {
        private static readonly AssetEditorLayoutDefinition Layout = AssetEditorLayoutDefinition.LoadEmbedded(
            typeof(SkeletalAnimationEditorExtension).Assembly, "SharpEngine.Animation.SkeletalAnimationEditor.rml");
        private readonly EditorAssetOpenContext Context;
        private readonly SkeletalAnimationDocument Tool;
        private readonly AssetRegistry Assets;
        private readonly AssetPreviewWorld PreviewWorld;
        private readonly Viewport3D Viewport;
        private readonly TimelineRetainedPanel TimelinePanel;
        private readonly AssetEditorRetainedPaneSet RetainedPanes;
        private readonly List<SkeletalMeshAsset> CompatibleMeshes = [];
        private TimelineView? SubscribedView;
        private SkeletalMeshAsset? PreviewMesh;
        private string? DefaultPreviewMeshId;
        private bool PreviewMeshOverridden;
        private float TimelineWidth = 1200;
        private float TimelineHeight = 320;

        internal EditorInstance(EditorAssetOpenContext Context)
        {
            this.Context = Context;
            Assets = Context.Runtime.Assets ?? throw new InvalidOperationException("Asset registry is unavailable");
            Tool = new SkeletalAnimationDocument(Assets, Context.Asset, Context.Path);
            PreviewWorld = new AssetPreviewWorld(Context.Runtime.Components ??
                throw new InvalidOperationException("Component registry is unavailable"), "animation-preview:" + Context.Asset.Id);
            Viewport = new Viewport3D("timelinePreviewViewport", "asset-preview");
            Viewport.AddContent(new WorldViewportContent(PreviewWorld.World, Assets));
            TimelinePanel = new TimelineRetainedPanel(() => View, Context.SetStatus, HandleTimelineInteractiveMutation);
            RetainedPanes = new AssetEditorRetainedPaneSet(Context, "skeletal-animation-editor", HandleAfterRetainedInput);
            RetainedPanes.RegisterPane("timeline", BuildTimelineSignature, RebuildTimelinePane, 900.0f, 320.0f);
            RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 540.0f);
            ResolveCompatibleMeshes();
            SubscribeTimeline();
            UpdatePreviewPose();
            RetainedPanes.SyncAll(Force: true);
        }

        internal UiHost? GetPaneUiHost(string PaneId)
        {
            RetainedPanes.SyncPane(PaneId);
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
                return "skeletal-animation-editor";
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
                return Layout.PrimaryPaneId;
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
            get
            {
                return Layout.Panes;
            }
        }
        public IReadOnlyList<AssetEditorCommandDefinition> Commands
        {
            get;
        } =
        [
            new("root-motion", "Enable Root Motion", "Edit", 90, null, true),
            new("add-notify", "Add Notify", "Edit", 100, "add", true),
            new("undo", "Undo", "Edit", 200, "reset", true),
            new("redo", "Redo", "Edit", 210, "reset", true),
        ];
        private SkeletalAnimationAsset Animation
        {
            get
            {
                return Tool.Animation;
            }
        }
        private TimelineView View
        {
            get
            {
                return Tool.View;
            }
        }
        private TimelineDocument Document
        {
            get
            {
                return Tool.Document;
            }
        }
        private bool IsPlaying
        {
            get
            {
                return View.IsPlaying;
            }
        }

        public EditorLayoutDocument CreateDefaultLayout() { return Layout.CreateDockLayout(); }

        public bool CanExecuteCommand(string CommandId)
        {
            return CommandId switch
            {
                "play" => !IsPlaying,
                "pause" => IsPlaying,
                "stop" => IsPlaying || View.State.CurrentTime > 0,
                "seek-start" => View.State.CurrentTime > 0,
                "root-motion" or "add-notify" => !IsReadOnly && !IsPlaying,
                "undo" => !IsPlaying && Tool.CanUndo,
                "redo" => !IsPlaying && Tool.CanRedo,
                _ => false,
            };
        }

        public void ExecuteCommand(string CommandId)
        {
            switch (CommandId)
            {
                case "play":
                    View.Play();
                    Context.SetStatus("Timeline preview playing");
                    TimelinePanel.InvalidateCanvas();
                    RetainedPanes.SyncAll();
                    break;
                case "pause":
                    View.Pause();
                    Context.SetStatus("Timeline preview paused");
                    TimelinePanel.InvalidateCanvas();
                    RetainedPanes.SyncAll();
                    break;
                case "stop":
                    View.Stop();
                    Context.SetStatus("Timeline preview stopped");
                    UpdatePreviewPose();
                    TimelinePanel.InvalidateCanvas();
                    RetainedPanes.SyncAll();
                    break;
                case "seek-start":
                    View.Seek(0);
                    Context.SetStatus("Timeline cursor · 00:00.000");
                    UpdatePreviewPose();
                    TimelinePanel.InvalidateCanvas();
                    RetainedPanes.SyncAll();
                    break;
                case "root-motion":
                    if (!CanExecuteCommand("root-motion"))
                    {
                        break;
                    }
                    Tool.SetRootMotion(!Animation.RootMotion.Enabled);
                    RefreshTimeline();
                    break;
                case "add-notify":
                    if (!CanExecuteCommand("add-notify"))
                    {
                        break;
                    }
                    AddNotify();
                    break;
                case "undo":
                    if (CanExecuteCommand("undo") && Tool.Undo())
                    {
                        RefreshTimeline();
                    }
                    break;
                case "redo":
                    if (CanExecuteCommand("redo") && Tool.Redo())
                    {
                        RefreshTimeline();
                    }
                    break;
            }
        }

        public bool TryHandleAction(string Action)
        {
            const string SelectPrefix = "editor.timeline-select:";
            if (Action.StartsWith(SelectPrefix, StringComparison.Ordinal))
            {
                View.SelectClip(Action[SelectPrefix.Length..]);
                TimelinePanel.InvalidateCanvas();
                RetainedPanes.SyncPane("timeline");
                return true;
            }
            if (Viewport.TryHandleAction(Action))
            {
                return true;
            }
            if (View.TryHandleAction(Action))
            {
                UpdatePreviewPose();
                TimelinePanel.InvalidateCanvas();
                RetainedPanes.SyncAll();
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
                SetPreviewMesh(DefaultPreviewMeshId);
                return true;
            }
            if (Action == "editor.timeline-root-motion" && CanExecuteCommand("root-motion"))
            {
                ExecuteCommand("root-motion");
                return true;
            }
            return false;
        }

        public string BuildPaneMarkup(string PaneId)
        {
            return PaneId switch
            {
                "preview" => Viewport.BuildMarkup(Animation.Name),
                "timeline" => RetainedPanes.BuildViewportMarkup("timeline"),
                "details" => RetainedPanes.BuildViewportMarkup("details"),
                _ => string.Empty,
            };
        }

        public void Update(float DeltaSeconds)
        {
            SubscribeTimeline();
            var WasPlaying = IsPlaying;
            if (float.IsFinite(DeltaSeconds) && DeltaSeconds >= 0)
            {
                View.Update(DeltaSeconds);
            }
            if (WasPlaying || IsPlaying)
            {
                TimelinePanel.InvalidateCanvas();
            }
            RetainedPanes.UpdateAll(DeltaSeconds);
            SyncTimelineMetrics();
            Viewport.Render(Context);
        }

        public void Save()
        {
            Tool.Save();
            SharpEngine.World.SceneRenderer.InvalidateAssets(Assets);
            RefreshTimeline();
        }

        public JsonObject Describe()
        {
            SyncTimelineMetrics();
            var State = Tool.Describe();
            State["schemaVersion"] = 2;
            State["editorRootId"] = Context.EditorRootId;
            State["previewMeshId"] = PreviewMesh?.AssetId;
            State["defaultPreviewMeshId"] = DefaultPreviewMeshId;
            State["previewMeshOverridden"] = PreviewMeshOverridden;
            State["panes"] = new JsonArray(Panes.Select(Pane => (JsonNode)Pane.PaneId).ToArray());
            State["playing"] = IsPlaying;
            State["previewWorld"] = PreviewWorld.Describe();
            State["viewport"] = Viewport.Describe();
            State["notifyPreview"] = "ignored";
            State["runtimeUi"] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["renderer"] = "retained",
                ["panes"] = new JsonObject
                {
                    ["preview"] = "viewport3d",
                    ["timeline"] = "retained",
                    ["details"] = "retained",
                },
            };
            State["timelineState"] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["stateRevision"] = View.StateRevision,
                ["playing"] = View.IsPlaying,
                ["pixelsPerSecond"] = View.State.PixelsPerSecond,
                ["horizontalScroll"] = View.State.HorizontalScroll,
                ["verticalScroll"] = View.State.VerticalScroll,
                ["selectedTrackId"] = View.State.SelectedTrackId,
                ["selectedClipId"] = View.State.SelectedClipId,
                ["view"] = JsonNode.Parse(View.BuildSnapshot(TimelineWidth, TimelineHeight).ToJson()),
            };
            return State;
        }

        public void Dispose()
        {
            RetainedPanes.Dispose();
            if (SubscribedView is not null)
            {
                SubscribedView.Pause();
                SubscribedView.TimeChanged -= OnTimelineTimeChanged;
                SubscribedView = null;
            }
        }

        private void HandleTimelineInteractiveMutation()
        {
            UpdatePreviewPose();
            TimelinePanel.InvalidateCanvas();
        }

        private void HandleAfterRetainedInput()
        {
            UpdatePreviewPose();
            SyncTimelineMetrics();
        }

        private void SyncTimelineMetrics()
        {
            TimelinePanel.SyncMetrics(out var Width, out var Height);
            if (float.IsFinite(Width) && Width > TimelineView.DefaultHeaderWidth &&
                float.IsFinite(Height) && Height > 0.0f)
            {
                TimelineWidth = Width;
                TimelineHeight = Height;
            }
        }

        private string BuildTimelineSignature()
        {
            return Tool.DocumentRevision.ToString(CultureInfo.InvariantCulture) + "|" +
                TimelinePanel.BuildSignature();
        }

        private void RebuildTimelinePane(UiHost Host)
        {
            Host.Root = TimelinePanel.BuildRoot();
        }

        private string BuildDetailsSignature()
        {
            return Tool.DocumentRevision.ToString(CultureInfo.InvariantCulture) + "|" +
                (IsDirty ? "1" : "0") + "|" +
                (IsReadOnly ? "1" : "0") + "|" +
                (IsPlaying ? "1" : "0") + "|" +
                (PreviewMeshOverridden ? "1" : "0") + "|" +
                (PreviewMesh?.AssetId ?? string.Empty) + "|" +
                CompatibleMeshes.Count.ToString(CultureInfo.InvariantCulture);
        }

        private void RebuildDetailsPane(UiHost Host)
        {
            var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("skeletalAnimationDetailsScroll");

            Content.AddChild(BuildPreviewMeshCard());
            Content.AddChild(BuildRootMotionCard());
            Content.AddChild(BuildSummaryCard());
            Content.AddChild(BuildSourceCard());

            Host.Root = Scroll;
        }

        private UiWidget BuildPreviewMeshCard()
        {
            var Badge = CompatibleMeshes.Count == 0
                ? "None"
                : CompatibleMeshes.Count.ToString(CultureInfo.InvariantCulture);
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Preview Mesh", Badge);
            if (CompatibleMeshes.Count == 0)
            {
                Body.AddChild(new TextWidget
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
                return Card;
            }

            var DefaultButton = AssetEditorRetainedUi.CreateButton(
                "animationPreviewMeshDefault",
                "Skeleton Default",
                () => SetPreviewMesh(DefaultPreviewMeshId),
                Enabled: true,
                Selected: !PreviewMeshOverridden,
                ActionName: "editor.timeline-preview-default",
                Height: 24.0f);
            DefaultButton.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            };
            Body.AddChild(DefaultButton);

            for (var Index = 0; Index < CompatibleMeshes.Count; Index++)
            {
                var Mesh = CompatibleMeshes[Index];
                var MeshAssetId = Mesh.AssetId;
                var EscapedId = Uri.EscapeDataString(MeshAssetId);
                var IsActiveMesh = PreviewMesh is not null &&
                    PreviewMesh.AssetId.Equals(MeshAssetId, StringComparison.OrdinalIgnoreCase);
                var MeshButton = AssetEditorRetainedUi.CreateButton(
                    "animationPreviewMesh-" + Index.ToString(CultureInfo.InvariantCulture),
                    Mesh.Name,
                    () => SetPreviewMesh(MeshAssetId),
                    Enabled: true,
                    Selected: IsActiveMesh,
                    ActionName: "editor.timeline-preview-mesh:" + EscapedId,
                    Height: 24.0f);
                MeshButton.Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                    VerticalAlignment = UiAlignment.Center,
                };
                Body.AddChild(MeshButton);
            }

            return Card;
        }

        private UiWidget BuildRootMotionCard()
        {
            var Enabled = Animation.RootMotion.Enabled;
            var Editable = !IsReadOnly && !IsPlaying;
            var StateLabel = Enabled ? "Enabled" : "Disabled";
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Root Motion", StateLabel);

            var ToggleButton = AssetEditorRetainedUi.CreateButton(
                "animationRootMotion",
                $"Root Motion: {StateLabel}",
                () => ExecuteCommand("root-motion"),
                Enabled: Editable,
                Accent: Enabled,
                Selected: Enabled,
                ActionName: Editable ? "editor.timeline-root-motion" : string.Empty,
                Height: 26.0f);
            ToggleButton.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
                VerticalAlignment = UiAlignment.Center,
            };
            Body.AddChild(ToggleButton);

            if (!string.IsNullOrWhiteSpace(Animation.RootMotion.BoneId))
            {
                Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                    "Root Bone",
                    Animation.RootMotion.BoneId,
                    "animation-root-motion-bone"));
            }

            Body.AddChild(new TextWidget
            {
                Text = "Enabled drives the entity; disabled removes root translation and rotation.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });

            return Card;
        }

        private UiWidget BuildSummaryCard()
        {
            var StatusBadge = IsReadOnly ? "Read-Only" : (IsDirty ? "Modified" : "Saved");
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Animation Summary", StatusBadge);

            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Asset ID",
                Asset.Id,
                "animation-asset-id"));
            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Skeleton",
                Animation.SkeletonId ?? "(None)",
                "animation-skeleton-id"));
            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Bones",
                Animation.Bones.Count.ToString(CultureInfo.InvariantCulture),
                "animation-bone-count"));
            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Duration",
                Animation.Duration.ToString("0.###", CultureInfo.InvariantCulture) + " s",
                "animation-duration"));
            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Sample Rate",
                Animation.SampleRate.ToString("0.##", CultureInfo.InvariantCulture) + " fps",
                "animation-sample-rate"));
            Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Notifies",
                Animation.Notifies.Count.ToString(CultureInfo.InvariantCulture),
                "animation-notify-count"));

            return Card;
        }

        private UiWidget BuildSourceCard()
        {
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Source", "JSON");

            var Well = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(4.0f, 4.0f),
                },
            };

            var LinesStack = new VerticalStackWidget
            {
                Gap = 1.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };

            var Normalized = (Tool.Source ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
            var Lines = Normalized.Split('\n');
            const int MaximumRenderedLines = 120;
            var RenderedLineCount = Math.Min(Lines.Length, MaximumRenderedLines);

            for (var Index = 0; Index < RenderedLineCount; Index++)
            {
                var RawLine = Lines[Index];
                var DisplayLine = RawLine.Length <= 200 ? RawLine : RawLine[..200] + " ...";
                var RowBackground = (Index & 1) == 0
                    ? AssetEditorRetainedUi.RecessedWellColor
                    : AssetEditorRetainedUi.ZebraRowColor;
                var LineColor = ResolveSourceLineColor(DisplayLine);

                var Row = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Padding = UiThickness.Symmetric(3.0f, 0.0f),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(17.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = RowBackground,
                    },
                };

                Row.AddChild(new TextWidget
                {
                    Text = (Index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(4),
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(30.0f),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Mono,
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.TextMutedColor,
                        TextAlignment = UiTextAlignment.Right,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Clip,
                    },
                });

                Row.AddChild(new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(1.0f),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = AssetEditorRetainedUi.BorderColor,
                    },
                });

                Row.AddChild(new TextWidget
                {
                    Text = DisplayLine,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Mono,
                        FontSize = 11.0f,
                        TextColor = LineColor,
                        TextAlignment = UiTextAlignment.Left,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });

                LinesStack.AddChild(Row);
            }

            if (Lines.Length > RenderedLineCount)
            {
                var Omitted = Lines.Length - RenderedLineCount;
                LinesStack.AddChild(new TextWidget
                {
                    Text = $"{Omitted} additional lines are omitted from the UI preview",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(22.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                        BorderColor = AssetEditorRetainedUi.BorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Symmetric(6.0f, 2.0f),
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.WarningColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });
            }

            Well.AddChild(LinesStack);
            Body.AddChild(Well);
            return Card;
        }

        private static UiColor ResolveSourceLineColor(string Line)
        {
            var Trimmed = Line.TrimStart();
            if (Trimmed.Length == 0)
            {
                return AssetEditorRetainedUi.TextMutedColor;
            }
            if (Trimmed.StartsWith("\"", StringComparison.Ordinal) &&
                Trimmed.Contains("\":", StringComparison.Ordinal))
            {
                return new UiColor(168, 208, 250, 255);
            }
            if (Trimmed == "{" || Trimmed == "}" || Trimmed == "}," ||
                Trimmed == "[" || Trimmed == "]" || Trimmed == "],")
            {
                return AssetEditorRetainedUi.TextSecondaryColor;
            }
            return AssetEditorRetainedUi.TextPrimaryColor;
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
            }
            SubscribedView = View;
            SubscribedView.TimeChanged += OnTimelineTimeChanged;
        }

        private void RefreshTimeline()
        {
            SubscribeTimeline();
            UpdatePreviewPose();
            TimelinePanel.InvalidateCanvas();
            RetainedPanes.SyncAll();
        }

        private void OnTimelineTimeChanged(TimelineTimeChangedEvent Event)
        {
            UpdatePreviewPose();
            TimelinePanel.InvalidateCanvas();
        }

        private void UpdatePreviewPose()
        {
            if (PreviewMesh is null)
            {
                return;
            }
            var Clip = Document.Tracks.First(Track => Track.Type == "skeletal-animation").Clips[0];
            var Time = Math.Clamp(View.State.CurrentTime - Clip.Start, 0, Clip.Duration);
            PreviewWorld.SetPose(Animation.SamplePreview(Clip.SourceStart + Time * Clip.Speed,
                Clip.LoopMode == PlayableLoopMode.Loop));
        }

        private void ResolveCompatibleMeshes()
        {
            if (Animation.SkeletonId is null)
            {
                return;
            }
            DefaultPreviewMeshId = SkeletonContent.Load(Assets, Animation.SkeletonId).PreviewMeshId;
            foreach (var Descriptor in Assets.Assets.Where(Asset => Asset.Type.Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var Mesh = SkeletalMeshContent.Load(Assets, Descriptor.Id);
                    SkeletalAnimationCompatibility.Validate(Animation, Mesh);
                    CompatibleMeshes.Add(Mesh);
                }
                catch (Exception Error) when (Error is InvalidDataException or IOException or KeyNotFoundException)
                {
                }
            }
            CompatibleMeshes.Sort((Left, Right) => string.Compare(Left.AssetId, Right.AssetId, StringComparison.Ordinal));
            SetPreviewMesh(DefaultPreviewMeshId, SyncUi: false);
        }

        private void SetPreviewMesh(string? AssetId, bool SyncUi = true)
        {
            if (AssetId is null)
            {
                PreviewMesh = null;
                PreviewMeshOverridden = false;
                PreviewWorld.SetMesh(null, "engine.skeletal-mesh");
                if (SyncUi)
                {
                    RetainedPanes.SyncPane("details");
                }
                return;
            }
            var Mesh = CompatibleMeshes.FirstOrDefault(Candidate => Candidate.AssetId.Equals(AssetId, StringComparison.OrdinalIgnoreCase));
            if (Mesh is null)
            {
                Context.SetStatus("Preview mesh is missing or incompatible: " + AssetId);
                return;
            }
            PreviewMesh = Mesh;
            PreviewWorld.SetMesh(Mesh.AssetId, "engine.skeletal-mesh", Mesh.DefaultMaterial, Mesh,
                SkeletonContent.Load(Assets, Mesh.SkeletonId));
            Viewport.Frame(Mesh.Positions.Select(Position => new Vector3(Position.X, Position.Y, Position.Z)));
            UpdatePreviewPose();
            PreviewMeshOverridden = !AssetId.Equals(DefaultPreviewMeshId, StringComparison.OrdinalIgnoreCase);
            Context.SetStatus("Preview mesh · " + Mesh.Name);
            if (SyncUi)
            {
                RetainedPanes.SyncPane("details");
            }
        }

        private void AddNotify()
        {
            var Changed = Tool.AddNotify(out var Message);
            if (!Changed)
            {
                Context.SetStatus(Message);
                return;
            }
            RefreshTimeline();
        }
    }

    /// <summary>Animation authoring owns history; the Timeline is a derived presentation.</summary>
    private sealed class SkeletalAnimationDocument
    {
        private readonly JsonAssetAuthoringDocument Authoring;
        private readonly string Path;

        public SkeletalAnimationDocument(AssetRegistry Assets, AssetDescriptor Asset, string Path)
        {
            this.Path = Path;
            Authoring = new JsonAssetAuthoringDocument(Asset, Path,
                Value => SkeletalAnimationAsset.Parse(Value.ToJsonString(), Path));
            Animation = SkeletalAnimationContent.Load(Assets, Asset.Id);
            Document = BuildTimeline();
            View = new TimelineView(Document);
        }

        public AssetDescriptor Asset
        {
            get
            {
                return Authoring.Asset;
            }
        }
        public SkeletalAnimationAsset Animation
        {
            get;
            private set;
        }
        public TimelineDocument Document
        {
            get;
            private set;
        }
        public TimelineView View
        {
            get;
            private set;
        }
        public bool Writable
        {
            get
            {
                return !Asset.ReadOnly && Asset.Source == AssetSource.Project;
            }
        }
        public bool IsDirty
        {
            get
            {
                return Authoring.IsDirty;
            }
        }
        public bool CanUndo
        {
            get
            {
                return Authoring.CanUndo;
            }
        }
        public bool CanRedo
        {
            get
            {
                return Authoring.CanRedo;
            }
        }
        public ulong DocumentRevision
        {
            get
            {
                return Authoring.Revision;
            }
        }
        public string Source
        {
            get
            {
                return Authoring.Source;
            }
        }

        public JsonObject Describe()
        {
            return new JsonObject
            {
                ["assetId"] = Asset.Id,
                ["type"] = Asset.Type,
                ["source"] = Asset.Source.ToString(),
                ["readOnly"] = !Writable,
                ["documentRevision"] = Authoring.Revision,
                ["savepointRevision"] = Authoring.SavepointRevision,
                ["dirty"] = IsDirty,
                ["currentTime"] = View.State.CurrentTime,
                ["boneCount"] = Animation.Bones.Count,
                ["document"] = Document.ToJson(),
                ["rootMotion"] = new JsonObject
                {
                    ["enabled"] = Animation.RootMotion.Enabled,
                    ["boneId"] = Animation.RootMotion.BoneId,
                },
            };
        }

        public void Save()
        {
            if (!Writable)
            {
                throw new InvalidOperationException("This asset is read-only");
            }
            Authoring.Save();
            RefreshAnimation();
        }

        public bool SetRootMotion(bool Enabled)
        {
            if (!Writable)
            {
                return false;
            }
            var Changed = Authoring.Edit("root-motion", Value =>
            {
                var Candidate = SkeletalAnimationAsset.Parse(Value.ToJsonString());
                ReplaceJson(Value, Candidate.WithRootMotion(new(Enabled, Candidate.RootMotion.BoneId)).ToJson());
            }, out var Message);
            if (!Changed && Message.Length != 0)
            {
                throw new InvalidOperationException(Message);
            }
            if (Changed)
            {
                RefreshAnimation();
            }
            return Changed;
        }

        public bool AddNotify(out string Message)
        {
            Message = string.Empty;
            if (!Writable)
            {
                return false;
            }
            var Prepared = TimelineNotifyEditing.TryAdd(Document, out var Replacement, out var ClipId, out Message);
            if (!Prepared)
            {
                return false;
            }
            var Notifies = Replacement.Tracks.Where(Track => Track.Type == "notify")
                .SelectMany(Track => Track.Clips).Select(Clip => new AnimationNotify(
                    Clip.ClipId, Clip.PlayableId, Clip.Start, Clip.Duration)).ToArray();
            var Changed = Authoring.Edit("add-notify", Value =>
            {
                var Candidate = SkeletalAnimationAsset.Parse(Value.ToJsonString());
                ReplaceJson(Value, Candidate.WithNotifies(Notifies).ToJson());
            }, out Message);
            if (Changed)
            {
                RefreshAnimation();
                View.SelectClip(ClipId);
            }
            return Changed;
        }

        public bool Undo()
        {
            var Changed = Writable && Authoring.Undo();
            if (Changed)
            {
                RefreshAnimation();
            }
            return Changed;
        }

        public bool Redo()
        {
            var Changed = Writable && Authoring.Redo();
            if (Changed)
            {
                RefreshAnimation();
            }
            return Changed;
        }

        private void RefreshAnimation()
        {
            Animation = SkeletalAnimationAsset.Parse(Authoring.Source, Path);
            Document = BuildTimeline();
            View = new TimelineView(Document, View.State);
        }

        private TimelineDocument BuildTimeline()
        {
            return new TimelineDocument(Asset.Id, Animation.Name, Animation.Duration, Animation.SampleRate,
            [
                new TimelineTrack("animation", "Skeletal Animation", "preview", "skeletal-animation",
                [
                    new TimelineClip("animation-clip", Asset.Id, 0, Animation.Duration,
                        loopMode: PlayableLoopMode.Once),
                ]),
                new TimelineTrack("notify", "Animation Notify", "preview", "notify",
                    Animation.Notifies.Select(Notify => new TimelineClip(Notify.NotifyId,
                        Notify.Name, Notify.Time, Notify.Duration)).ToArray()),
            ]);
        }

        private static void ReplaceJson(JsonObject Target, JsonObject Source)
        {
            Target.Clear();
            foreach (var Pair in Source)
            {
                Target[Pair.Key] = Pair.Value?.DeepClone();
            }
        }
    }
}
