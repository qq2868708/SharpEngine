using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Animation;

internal sealed partial class AnimationStateMachineEditorExtension
{
    private sealed partial class EditorInstance
    {
        private static readonly UiColor BlendTrackBackgroundColor = new(41, 52, 66, 255);
        private static readonly UiColor BlendFillTealColor = new(108, 199, 175, 255);
        private static readonly UiColor PreviewErrorBgColor = new(72, 32, 38, 255);
        private static readonly UiColor PreviewErrorBorderColor = new(186, 74, 86, 255);
        private static readonly UiColor PreviewErrorTextColor = new(255, 214, 219, 255);

        private AssetRegistry PreviewAssets = null!;
        private AssetPreviewWorld PreviewWorld = null!;
        private Viewport3D PreviewViewport = null!;
        private AnimationStateMachinePlayer? PreviewPlayer;
        private readonly Dictionary<string, double> PreviewParameters = new(StringComparer.Ordinal);
        private readonly List<SkeletalMeshAsset> PreviewMeshes = [];
        private string? PreviewMeshId;
        private bool PreviewPlaying;
        private ulong PreviewRevision = 1;
        private string PreviewDiagnostic = string.Empty;

        private ButtonWidget? PreviewPlayButton;
        private ButtonWidget? PreviewPauseButton;
        private ButtonWidget? PreviewResetButton;
        private ButtonWidget? PreviewStepButton;
        private TextWidget? PreviewStatusLabel;
        private PanelWidget? PreviewDiagnosticBadge;
        private TextWidget? PreviewDiagnosticLabel;
        private PanelWidget? BlendFillWidget;

        private void InitializePreview(AssetRegistry Assets)
        {
            PreviewAssets = Assets;
            PreviewWorld = new AssetPreviewWorld(Context.Runtime.Components ??
                throw new InvalidOperationException("Component registry is unavailable"), "state-machine-preview:" + Asset.Id);
            PreviewViewport = new Viewport3D("stateMachinePreviewViewport", "asset-preview");
            PreviewViewport.AddContent(new WorldViewportContent(PreviewWorld.World, Assets));
            RebuildPreview();
        }

        private string BuildPreviewPaneMarkup()
        {
            var BarMarkup = RetainedPanes.BuildViewportMarkup("previewBar");
            var ViewportMarkup = PreviewViewport.BuildMarkup(Title);
            return "<div id=\"animationStateMachinePreview\" class=\"state-machine-preview\">" +
                "<div style=\"display: block; flex-shrink: 0; width: 100%; height: 50px; overflow: hidden;\">" +
                BarMarkup +
                "</div>" +
                "<div class=\"state-machine-preview-viewport\">" +
                ViewportMarkup +
                "</div></div>";
        }

        private static string BuildPreviewBarSignature()
        {
            return "preview-bar-v1";
        }

        private void RebuildPreviewBarPane(UiHost Host)
        {
            var Root = new VerticalStackWidget
            {
                Id = "stateMachinePreviewBarRoot",
                Padding = new UiThickness(8.0f, 5.0f, 8.0f, 5.0f),
                Gap = 5.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                },
            };

            var ToolbarRow = new HorizontalStackWidget
            {
                Id = "stateMachinePreviewToolbar",
                Gap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
            };

            PreviewPlayButton = CreateDynamicPreviewButton("stateMachinePreviewPlay", "Play", "play", Accent: true);
            PreviewPauseButton = CreateDynamicPreviewButton("stateMachinePreviewPause", "Pause", "pause");
            PreviewResetButton = CreateDynamicPreviewButton("stateMachinePreviewStop", "Reset", "stop");
            PreviewStepButton = CreateDynamicPreviewButton("stateMachinePreviewStep", "Step 1/60s", "step");

            PreviewStatusLabel = new TextWidget
            {
                Id = "stateMachinePreviewStatus",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                    Padding = UiThickness.Symmetric(4.0f, 0.0f),
                },
            };

            PreviewDiagnosticLabel = new TextWidget
            {
                Id = "stateMachinePreviewDiagnosticText",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 10.5f,
                    TextColor = PreviewErrorTextColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            };

            PreviewDiagnosticBadge = new PanelWidget
            {
                Id = "stateMachinePreviewDiagnostic",
                HitTestVisible = false,
                Visible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(0.6f, Max: 260.0f),
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = PreviewErrorBgColor,
                    BorderColor = PreviewErrorBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(6.0f, 0.0f),
                },
            };
            PreviewDiagnosticBadge.AddChild(PreviewDiagnosticLabel);

            ToolbarRow.AddChild(PreviewPlayButton);
            ToolbarRow.AddChild(PreviewPauseButton);
            ToolbarRow.AddChild(PreviewResetButton);
            ToolbarRow.AddChild(PreviewStepButton);
            ToolbarRow.AddChild(PreviewStatusLabel);
            ToolbarRow.AddChild(PreviewDiagnosticBadge);
            Root.AddChild(ToolbarRow);

            var BlendTrack = new PanelWidget
            {
                Id = "stateMachineBlendBar",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(6.0f),
                    ClipContent = true,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = BlendTrackBackgroundColor,
                    BorderThickness = 0.0f,
                    CornerRadius = 2.0f,
                    Padding = UiThickness.Zero,
                },
            };

            BlendFillWidget = new PanelWidget
            {
                Id = "stateMachineBlendFill",
                SemanticId = "stateMachineBlendFill",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(0.0f),
                    Height = UiAxisSize.Fill(),
                    HorizontalAlignment = UiAlignment.Start,
                    VerticalAlignment = UiAlignment.Stretch,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = BlendFillTealColor,
                    BorderThickness = 0.0f,
                    CornerRadius = 2.0f,
                    Padding = UiThickness.Zero,
                },
            };
            BlendTrack.AddChild(BlendFillWidget);
            Root.AddChild(BlendTrack);

            Host.Root = Root;
            SyncPreviewBarLiveState();
        }

        private ButtonWidget CreateDynamicPreviewButton(string Id, string Label, string CommandId, bool Accent = false)
        {
            var Button = AssetEditorRetainedUi.CreateButton(
                Id,
                Label,
                () =>
                {
                    ExecuteCommand(CommandId);
                },
                Enabled: true,
                Accent: Accent,
                ActionName: "editor.asset-command:" + CommandId,
                Height: 24.0f);
            return Button;
        }

        private void SyncPreviewBarLiveState()
        {
            UpdatePreviewButtonState(PreviewPlayButton, "play");
            UpdatePreviewButtonState(PreviewPauseButton, "pause");
            UpdatePreviewButtonState(PreviewResetButton, "stop");
            UpdatePreviewButtonState(PreviewStepButton, "step");

            var Playback = PreviewPlayer?.Describe();
            var PreviewState = PreviewPlayer?.StateId ?? "Unavailable";
            var IsBlendingNow = Playback?["blending"]?.GetValue<bool>() == true;
            var SourceName = Playback?["sourceStateId"]?.GetValue<string>() ?? "Pose";
            var PreviewTransition = IsBlendingNow
                ? SourceName + " \u2192 " + PreviewState
                : "No active blend";

            if (PreviewStatusLabel is not null)
            {
                PreviewStatusLabel.Text = $"State: {PreviewState} \u00B7 {PreviewTransition}";
            }
            if (PreviewDiagnosticLabel is not null && PreviewDiagnosticBadge is not null)
            {
                var HasError = PreviewDiagnostic.Length != 0;
                PreviewDiagnosticLabel.Text = PreviewDiagnostic;
                PreviewDiagnosticBadge.Visible = HasError;
            }
            if (BlendFillWidget is not null)
            {
                var RawWeight = Playback?["blendWeight"]?.GetValue<double>() ?? 0.0;
                var ClampedWeight = Math.Clamp(RawWeight, 0.0, 1.0);
                var NextWidth = ClampedWeight <= 0.0
                    ? UiAxisSize.Fixed(0.0f)
                    : UiAxisSize.Percent((float)ClampedWeight, Min: 8.0f);
                if (BlendFillWidget.Slot.Width != NextWidth)
                {
                    BlendFillWidget.Slot = BlendFillWidget.Slot with
                    {
                        Width = NextWidth,
                    };
                }
            }
        }

        private void UpdatePreviewButtonState(ButtonWidget? Button, string CommandId)
        {
            if (Button is null)
            {
                return;
            }
            var Allowed = CanExecuteCommand(CommandId);
            Button.Enabled = Allowed;
            Button.Focusable = Allowed;
            Button.ActionName = Allowed ? "editor.asset-command:" + CommandId : string.Empty;
        }

        private PanelWidget BuildPreviewMeshCard()
        {
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Preview Mesh", "Session only");
            if (PreviewMeshes.Count == 0)
            {
                Body.AddChild(new TextWidget
                {
                    Id = "stateMachinePreviewMeshEmpty",
                    Text = "No compatible skeletal meshes available.",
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

            var MeshWrap = new WrapStackWidget
            {
                Id = "stateMachinePreviewMeshPicker",
                Gap = 4.0f,
                RowGap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            for (var Index = 0; Index < PreviewMeshes.Count; Index++)
            {
                var Mesh = PreviewMeshes[Index];
                var EscapedId = Uri.EscapeDataString(Mesh.AssetId);
                var Action = "editor.state-machine-preview:mesh:" + EscapedId;
                var IsSelected = string.Equals(Mesh.AssetId, PreviewMeshId, StringComparison.Ordinal);
                MeshWrap.AddChild(AssetEditorRetainedUi.CreateButton(
                    "stateMachinePreviewMesh-" + EscapedId,
                    Mesh.Name,
                    () =>
                    {
                        TryHandlePreviewAction(Action);
                    },
                    Enabled: true,
                    Selected: IsSelected,
                    ActionName: Action,
                    Height: 22.0f));
            }
            Body.AddChild(MeshWrap);
            return Card;
        }

        private void RebuildPreview()
        {
            PreviewRevision++;
            PreviewPlaying = false;
            PreviewPlayer = null;
            PreviewDiagnostic = string.Empty;
            PreviewParameters.Clear();
            PreviewMeshes.Clear();
            try
            {
                var Graph = StateMachine;
                var Clips = Graph.ClipIds.ToDictionary(Id => Id,
                    Id => SkeletalAnimationContent.Load(PreviewAssets, Id), StringComparer.OrdinalIgnoreCase);
                foreach (var Definition in Graph.Parameters)
                {
                    PreviewParameters.Add(Definition.ParameterId, Definition.DefaultValue);
                }
                foreach (var Descriptor in PreviewAssets.Assets.Where(Asset =>
                    Asset.Type.Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        var Mesh = SkeletalMeshContent.Load(PreviewAssets, Descriptor.Id);
                        foreach (var Clip in Clips.Values)
                        {
                            SkeletalAnimationCompatibility.Validate(Clip, Mesh);
                        }
                        PreviewMeshes.Add(Mesh);
                    }
                    catch (Exception Error) when (Error is InvalidDataException or IOException or KeyNotFoundException)
                    {
                    }
                }
                PreviewMeshes.Sort((Left, Right) => string.Compare(Left.AssetId, Right.AssetId, StringComparison.Ordinal));
                var Previous = PreviewMeshId;
                var FirstClip = Clips[Graph.State(Graph.InitialStateId).ClipId];
                var Default = FirstClip.SkeletonId is null ? null :
                    SkeletonContent.Load(PreviewAssets, FirstClip.SkeletonId).PreviewMeshId;
                var MeshId = PreviewMeshes.FirstOrDefault(Mesh => Mesh.AssetId == Previous)?.AssetId ??
                    PreviewMeshes.FirstOrDefault(Mesh => Mesh.AssetId == Default)?.AssetId ??
                    PreviewMeshes.FirstOrDefault()?.AssetId;
                SetPreviewMesh(MeshId, Clips);
            }
            catch (Exception Error) when (Error is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
            {
                PreviewDiagnostic = Error.Message;
                PreviewMeshId = null;
                PreviewWorld.SetMesh(null, "engine.skeletal-mesh");
            }
        }

        private void SetPreviewMesh(string? MeshId, IReadOnlyDictionary<string, SkeletalAnimationAsset>? Clips = null)
        {
            if (MeshId is null)
            {
                PreviewMeshId = null;
                PreviewPlayer = null;
                PreviewWorld.SetMesh(null, "engine.skeletal-mesh");
                PreviewDiagnostic = "No mesh is compatible with every state. Assign compatible Clips before previewing.";
                return;
            }
            var Mesh = PreviewMeshes.Single(Mesh => Mesh.AssetId == MeshId);
            var Graph = StateMachine;
            Clips ??= Graph.ClipIds.ToDictionary(Id => Id, Id => SkeletalAnimationContent.Load(PreviewAssets, Id),
                StringComparer.OrdinalIgnoreCase);
            var Candidate = new AnimationStateMachinePlayer(Graph, Clips, Mesh.Bones);
            var Skeleton = SkeletonContent.Load(PreviewAssets, Mesh.SkeletonId);
            PreviewWorld.SetMesh(MeshId, "engine.skeletal-mesh", Mesh.DefaultMaterial, Mesh, Skeleton);
            PreviewPlayer = Candidate;
            PreviewMeshId = MeshId;
            PreviewPlaying = false;
            PreviewDiagnostic = string.Empty;
            PreviewViewport.Frame(Mesh.Positions.Select(Position => new System.Numerics.Vector3(Position.X, Position.Y, Position.Z)));
            PreviewWorld.SetPose(PreviewPlayer.Sample(true));
        }

        private bool ExecutePreviewCommand(string CommandId)
        {
            if (CommandId is "play" or "pause" or "stop" or "step")
            {
                PreviewRevision++;
            }
            switch (CommandId)
            {
                case "play":
                    PreviewPlaying = true;
                    SyncLivePreviewUi();
                    return true;
                case "pause":
                    PreviewPlaying = false;
                    SyncLivePreviewUi();
                    return true;
                case "stop":
                    PreviewPlaying = false;
                    PreviewPlayer?.Seek(StateMachine.InitialStateId, 0);
                    PreviewWorld.SetPose(PreviewPlayer?.Sample(true));
                    SyncLivePreviewUi();
                    return true;
                case "step":
                    AdvancePreview(1d / 60);
                    SyncLivePreviewUi();
                    return true;
                default:
                    return false;
            }
        }

        private bool TryHandlePreviewAction(string Action)
        {
            if (PreviewViewport.TryHandleAction(Action))
            {
                PreviewRevision++;
                return true;
            }
            const string Prefix = "editor.state-machine-preview:";
            if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }
            var Parts = Action[Prefix.Length..].Split(':', 3);
            var MeshChanged = false;
            try
            {
                if (Parts.Length < 2)
                {
                    throw new InvalidDataException("Incomplete state machine preview action.");
                }
                var Id = Uri.UnescapeDataString(Parts[1]);
                switch (Parts[0])
                {
                    case "parameter":
                        var Value = Parts.Length == 3 ? double.Parse(Parts[2], NumberStyles.Float, CultureInfo.InvariantCulture) : double.NaN;
                        if (!PreviewParameters.ContainsKey(Id) || !double.IsFinite(Value))
                        {
                            throw new InvalidDataException("Preview parameters require a declared ID and a finite numeric value.");
                        }
                        PreviewParameters[Id] = Value;
                        break;
                    case "state":
                        var StatePlayer = PreviewPlayer ??
                            throw new InvalidOperationException("A compatible preview mesh is required.");
                        StatePlayer.RequestState(Id);
                        break;
                    case "transition":
                        var TransitionPlayer = PreviewPlayer ??
                            throw new InvalidOperationException("A compatible preview mesh is required.");
                        TransitionPlayer.TriggerTransition(Id);
                        break;
                    case "mesh":
                        SetPreviewMesh(Id);
                        MeshChanged = true;
                        break;
                    default:
                        throw new InvalidDataException("Unknown state machine preview action.");
                }
                PreviewWorld.SetPose(PreviewPlayer?.Sample(true));
                PreviewDiagnostic = string.Empty;
                PreviewRevision++;
            }
            catch (Exception Error) when (Error is InvalidDataException or InvalidOperationException or ArgumentException or FormatException or OverflowException or IOException)
            {
                PreviewDiagnostic = Error.Message;
                PreviewRevision++;
                Context.SetStatus(PreviewDiagnostic);
            }
            if (MeshChanged)
            {
                RetainedPanes.SyncAll();
            }
            SyncLivePreviewUi();
            return true;
        }

        private void UpdatePreview(float DeltaSeconds)
        {
            if (PreviewPlaying && float.IsFinite(DeltaSeconds) && DeltaSeconds > 0)
            {
                AdvancePreview(DeltaSeconds);
                SyncLivePreviewUi();
            }
            PreviewViewport.Render(Context);
        }

        private void AdvancePreview(double DeltaSeconds)
        {
            if (PreviewPlayer is null)
            {
                return;
            }
            try
            {
                PreviewPlayer.Advance(DeltaSeconds, PreviewParameters);
                PreviewWorld.SetPose(PreviewPlayer.Sample(true));
            }
            catch (Exception Error) when (Error is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                PreviewPlaying = false;
                PreviewDiagnostic = Error.Message;
                Context.SetStatus(PreviewDiagnostic);
            }
            PreviewRevision++;
        }

        private JsonObject DescribePreview()
        {
            return new JsonObject
            {
                ["schemaVersion"] = 1,
                ["stateRevision"] = PreviewRevision,
                ["context"] = "preview",
                ["transient"] = true,
                ["playing"] = PreviewPlaying,
                ["meshId"] = PreviewMeshId,
                ["compatibleMeshIds"] = new JsonArray(PreviewMeshes.Select(Mesh => (JsonNode)JsonValue.Create(Mesh.AssetId)!).ToArray()),
                ["diagnostic"] = PreviewDiagnostic,
                ["diagnostics"] = PreviewDiagnostic.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject
                {
                    ["code"] = PreviewPlayer is null ? "ANIMATION_PREVIEW_UNAVAILABLE" : "ANIMATION_PREVIEW_INVALID",
                    ["severity"] = "Error",
                    ["objectId"] = Asset.Id,
                    ["fieldPath"] = "preview",
                    ["expected"] = "Compatible clips and mesh, finite declared parameters, and a valid transition source.",
                    ["actual"] = PreviewDiagnostic,
                    ["message"] = PreviewDiagnostic,
                    ["stateRevision"] = PreviewRevision,
                    ["retryable"] = true,
                }),
                ["parameters"] = new JsonObject(PreviewParameters.Select(Parameter =>
                    new KeyValuePair<string, JsonNode?>(Parameter.Key, JsonValue.Create(Parameter.Value)))),
                ["playback"] = PreviewPlayer?.Describe(),
                ["pose"] = PreviewPlayer?.Sample(true).ToJson(),
                ["world"] = PreviewWorld.Describe(),
                ["viewport"] = PreviewViewport.Describe(),
            };
        }
    }
}
