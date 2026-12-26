using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Animation;

internal sealed partial class AnimationStateMachineEditorExtension : IEditorExtension
{
    private IDisposable? Registration;

    public void Startup(EditorContext Context)
    {
        Registration = Context.AssetOpeners.Register(new EditorAssetOpener(
            "engine.animation-state-machine-editor", "AnimationStateMachine", OpenAsset,
            Priority: -100, EditorId: "timeline-editor"));
    }

    public void Shutdown()
    {
        Registration?.Dispose();
        Registration = null;
    }

    private static IAssetEditorInstance OpenAsset(EditorAssetOpenContext Context)
    {
        return new EditorInstance(Context);
    }

    private sealed partial class EditorInstance : IAssetEditorInstance
    {
        private sealed record StateCardBinding(
            string StateId,
            PanelWidget Card,
            PanelWidget ActiveBadge,
            ButtonWidget SwitchButton);

        private sealed record TransitionCardBinding(
            AnimationTransitionDefinition Transition,
            ButtonWidget TriggerButton);

        private sealed record PreviewParameterBinding(
            string Key,
            TextInputWidget Input);

        private static readonly AssetEditorLayoutDefinition Layout = AssetEditorLayoutDefinition.LoadEmbedded(
            typeof(AnimationStateMachineEditorExtension).Assembly, "SharpEngine.Animation.AnimationStateMachineEditor.rml");

        private static readonly UiColor InitialGoldColor = new(228, 176, 109, 255);
        private static readonly UiColor InitialBadgeBgColor = new(66, 52, 30, 255);
        private static readonly UiColor ActiveTealColor = new(108, 199, 175, 255);
        private static readonly UiColor ActiveStateCardBgColor = new(30, 54, 52, 255);
        private static readonly UiColor ActiveBadgeBgColor = new(28, 70, 62, 255);
        private static readonly UiColor SubCardBgColor = new(38, 44, 54, 255);
        private static readonly UiColor DiagnosticBgColor = new(56, 30, 35, 255);
        private static readonly UiColor DiagnosticTextColor = new(255, 214, 219, 255);

        private static readonly UiInteractiveStyle PreviewParameterInputStyle = new()
        {
            StyleId = "state-machine.preview-param-input",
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

        private readonly EditorAssetOpenContext Context;
        private readonly AnimationStateMachineAuthoringDocument Document;
        private readonly AssetEditorRetainedPaneSet RetainedPanes;
        private readonly AnimationStateMachineGraphCanvas GraphCanvas = new();
        private readonly List<StateCardBinding> StateCardBindings = [];
        private readonly List<TransitionCardBinding> TransitionCardBindings = [];
        private readonly List<PreviewParameterBinding> PreviewParameterBindings = [];
        private string Diagnostic = string.Empty;

        private AnimationStateMachineAsset StateMachine
        {
            get
            {
                return Document.StateMachine;
            }
        }

        internal EditorInstance(EditorAssetOpenContext Context)
        {
            this.Context = Context;
            var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException("Asset registry is unavailable");
            Document = new AnimationStateMachineAuthoringDocument(Assets, Context.Asset, Context.Path);
            InitializePreview(Assets);

            RetainedPanes = new AssetEditorRetainedPaneSet(Context, "animation-state-machine", HandleAfterRetainedInput);
            RetainedPanes.RegisterPane("previewBar", BuildPreviewBarSignature, RebuildPreviewBarPane, 820.0f, 50.0f);
            RetainedPanes.RegisterPane("timeline", BuildTimelineSignature, RebuildTimelinePane, 820.0f, 280.0f);
            RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 620.0f);
            RetainedPanes.SyncAll(Force: true);
            SyncLivePreviewUi();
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
                // Preserve the existing window identity and saved Dock-layout key.
                return "timeline-editor";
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
            new("play", "Play", "Preview", 10, null, true),
            new("pause", "Pause", "Preview", 20, null, true),
            new("stop", "Reset", "Preview", 30, null, true),
            new("step", "Step 1/60s", "Preview", 40, null, true),
            new("add-state", "Add State", "Edit", 100, "add", true),
            new("add-parameter", "Add Parameter", "Edit", 110, "add", true),
            new("add-transition", "Add Transition", "Edit", 120, "add", true),
            new("undo", "Undo", "Edit", 200, "reset", true),
            new("redo", "Redo", "Edit", 210, "reset", true),
        ];

        internal UiHost? GetPaneUiHost(string PaneId)
        {
            if (string.Equals(PaneId, "preview", StringComparison.Ordinal))
            {
                return RetainedPanes.GetHost("previewBar");
            }
            return RetainedPanes.GetHost(PaneId);
        }

        public EditorLayoutDocument CreateDefaultLayout()
        {
            return Layout.CreateDockLayout();
        }

        public bool CanExecuteCommand(string CommandId)
        {
            if (CommandId is "play" or "pause" or "stop" or "step")
            {
                return PreviewPlayer is not null && (CommandId switch
                {
                    "play" => !PreviewPlaying,
                    "pause" => PreviewPlaying,
                    "step" => !PreviewPlaying,
                    _ => true,
                });
            }
            return !IsReadOnly && (CommandId switch
            {
                "undo" => Document.CanUndo,
                "redo" => Document.CanRedo,
                "add-transition" => StateMachine.States.Count >= 2,
                "add-state" or "add-parameter" => true,
                _ => false,
            });
        }

        public void ExecuteCommand(string CommandId)
        {
            if (!CanExecuteCommand(CommandId))
            {
                return;
            }
            if (ExecutePreviewCommand(CommandId))
            {
                return;
            }
            if (CommandId == "undo")
            {
                Document.Undo();
                Diagnostic = string.Empty;
                RebuildPreview();
                RetainedPanes.SyncAll();
                SyncLivePreviewUi();
            }
            else if (CommandId == "redo")
            {
                Document.Redo();
                Diagnostic = string.Empty;
                RebuildPreview();
                RetainedPanes.SyncAll();
                SyncLivePreviewUi();
            }
            else
            {
                Apply(CommandId);
            }
        }

        public bool TryHandleAction(string Action)
        {
            if (TryHandlePreviewAction(Action))
            {
                return true;
            }
            const string Prefix = "editor.state-machine:";
            if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }
            Apply(Action[Prefix.Length..]);
            return true;
        }

        public void Update(float DeltaSeconds)
        {
            UpdatePreview(DeltaSeconds);
            RetainedPanes.UpdateAll(DeltaSeconds);
        }

        public void Save()
        {
            Document.Save();
            SharpEngine.World.SceneRenderer.InvalidateAssets(PreviewAssets);
            Diagnostic = string.Empty;
            RetainedPanes.SyncAll();
        }

        public void Dispose()
        {
            RetainedPanes.Dispose();
        }

        public string BuildPaneMarkup(string PaneId)
        {
            return PaneId switch
            {
                "preview" => BuildPreviewPaneMarkup(),
                "timeline" => RetainedPanes.BuildViewportMarkup("timeline"),
                "details" => RetainedPanes.BuildViewportMarkup("details"),
                _ => string.Empty,
            };
        }

        public JsonObject Describe()
        {
            var State = DescribeDocument();
            State["schemaVersion"] = 4;
            State["stateRevision"] = Document.Revision + PreviewRevision;
            State["editorRootId"] = Context.EditorRootId;
            State["panes"] = new JsonArray(Panes.Select(Pane => (JsonNode)Pane.PaneId).ToArray());
            State["playing"] = PreviewPlaying;
            State["preview"] = DescribePreview();
            State["notifyPreview"] = "ignored";
            State["runtimeUi"] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["renderer"] = "retained",
                ["panes"] = new JsonObject
                {
                    ["previewBar"] = new JsonObject
                    {
                        ["retained"] = true,
                        ["hostId"] = RetainedPanes.GetHost("previewBar")?.HostId,
                    },
                    ["timeline"] = new JsonObject
                    {
                        ["retained"] = true,
                        ["hostId"] = RetainedPanes.GetHost("timeline")?.HostId,
                    },
                    ["details"] = new JsonObject
                    {
                        ["retained"] = true,
                        ["hostId"] = RetainedPanes.GetHost("details")?.HostId,
                    },
                },
            };
            return State;
        }

        private JsonObject DescribeDocument()
        {
            return new JsonObject
            {
                ["assetId"] = Asset.Id,
                ["type"] = Asset.Type,
                ["source"] = Asset.Source.ToString(),
                ["readOnly"] = IsReadOnly,
                ["documentRevision"] = Document.Revision,
                ["savepointRevision"] = Document.SavepointRevision,
                ["dirty"] = IsDirty,
                ["diagnostic"] = Diagnostic,
                ["stateCount"] = StateMachine.States.Count,
                ["parameterCount"] = StateMachine.Parameters.Count,
                ["transitionCount"] = StateMachine.Transitions.Count,
                ["clipIds"] = new JsonArray(StateMachine.ClipIds.Select(ClipId => (JsonNode)ClipId).ToArray()),
                ["document"] = StateMachine.ToJson(),
            };
        }

        private void Apply(string Operation)
        {
            var Changed = Document.Edit(Operation, out var Message);
            Diagnostic = Changed ? string.Empty : Message;
            if (Diagnostic.Length != 0)
            {
                Context.SetStatus(Diagnostic);
            }
            if (Changed)
            {
                RebuildPreview();
                RetainedPanes.SyncAll();
                SyncLivePreviewUi();
            }
            else
            {
                RetainedPanes.SyncPane("details", Force: true);
            }
        }

        private void HandleAfterRetainedInput()
        {
            SyncLivePreviewUi();
        }

        private void SyncLivePreviewUi()
        {
            SyncPreviewBarLiveState();
            SyncTimelineLiveState();
        }

        private string BuildTimelineSignature()
        {
            return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
                (IsReadOnly ? "1" : "0") + "|" +
                (PreviewPlayer is null ? "0" : "1") + "|" +
                PreviewParameters.Count.ToString(CultureInfo.InvariantCulture);
        }

        private string BuildDetailsSignature()
        {
            return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
                (IsReadOnly ? "1" : "0") + "|" +
                (PreviewMeshId ?? string.Empty) + "|" +
                PreviewMeshes.Count.ToString(CultureInfo.InvariantCulture) + "|" +
                Diagnostic;
        }

        private void RebuildTimelinePane(UiHost Host)
        {
            StateCardBindings.Clear();
            TransitionCardBindings.Clear();
            PreviewParameterBindings.Clear();

            var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("animationStateMachineGraph");
            Scroll.SemanticId = "animationStateMachineGraph";
            Scroll.WheelStep = 48.0f;
            Content.Padding = UiThickness.All(8.0f);
            Content.Gap = 6.0f;

            var HeaderRow = new HorizontalStackWidget
            {
                Id = "stateMachineGraphHeader",
                SemanticId = "stateMachineGraphHeader",
                Gap = 8.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(20.0f),
                },
            };
            HeaderRow.AddChild(new TextWidget
            {
                Text = "States",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fill(),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 12.0f,
                    TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            HeaderRow.AddChild(new TextWidget
            {
                Text = $"{StateMachine.States.Count} states \u00B7 {StateMachine.Transitions.Count} transitions",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextAlignment = UiTextAlignment.Right,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Content.AddChild(HeaderRow);

            var (ParamsCard, ParamsBody) = AssetEditorRetainedUi.CreateSectionCard("Preview Parameters", "Session only");
            ParamsCard.Id = "stateMachinePreviewParameters";
            ParamsCard.SemanticId = "stateMachinePreviewParameters";
            ParamsCard.LocalStyle = ParamsCard.LocalStyle with
            {
                Padding = new UiThickness(8.0f, 6.0f, 8.0f, 6.0f),
            };
            if (PreviewParameters.Count == 0)
            {
                ParamsBody.AddChild(new TextWidget
                {
                    Text = "No parameters declared.",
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
                    },
                });
            }
            else
            {
                var ParamsWrap = new WrapStackWidget
                {
                    Gap = 10.0f,
                    RowGap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                foreach (var Parameter in PreviewParameters)
                {
                    var Key = Parameter.Key;
                    var EscapedKey = Uri.EscapeDataString(Key);
                    var ParamRow = new HorizontalStackWidget
                    {
                        Gap = 6.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Auto,
                            Height = UiAxisSize.Fixed(24.0f),
                        },
                    };
                    ParamRow.AddChild(new TextWidget
                    {
                        Text = Key,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Auto,
                            Height = UiAxisSize.Fixed(24.0f),
                            VerticalAlignment = UiAlignment.Center,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            FontSize = 11.0f,
                            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                            VerticalAlignment = UiVerticalAlignment.Center,
                        },
                    });
                    var Input = new TextInputWidget
                    {
                        Id = "stateMachinePreviewParameter-" + EscapedKey,
                        SemanticId = "stateMachinePreviewParameter-" + EscapedKey,
                        Value = Parameter.Value.ToString("R", CultureInfo.InvariantCulture),
                        ReadOnly = false,
                        Enabled = true,
                        Focusable = true,
                        KeepFocusOnSubmit = true,
                        ActionName = "editor.state-machine-preview:parameter:" + EscapedKey + ":",
                        Style = PreviewParameterInputStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fixed(86.0f),
                            Height = UiAxisSize.Fixed(24.0f),
                        },
                    };
                    Input.TextCommitted += Committed =>
                    {
                        TryHandlePreviewAction("editor.state-machine-preview:parameter:" + EscapedKey + ":" + Committed);
                    };
                    PreviewParameterBindings.Add(new PreviewParameterBinding(Key, Input));
                    ParamRow.AddChild(Input);
                    ParamsWrap.AddChild(ParamRow);
                }
                ParamsBody.AddChild(ParamsWrap);
            }
            Content.AddChild(ParamsCard);

            Content.AddChild(GraphCanvas.BuildWidget());

            var (StatesCard, StatesBody) = AssetEditorRetainedUi.CreateSectionCard(
                "States",
                StateMachine.States.Count.ToString(CultureInfo.InvariantCulture));
            StatesBody.Gap = 4.0f;
            for (var Index = 0; Index < StateMachine.States.Count; Index++)
            {
                var State = StateMachine.States[Index];
                var StateId = State.StateId;
                var EscapedId = Uri.EscapeDataString(StateId);
                var IsInitial = string.Equals(StateId, StateMachine.InitialStateId, StringComparison.Ordinal);

                var RowCard = new PanelWidget
                {
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = SubCardBgColor,
                        BorderColor = IsInitial ? InitialGoldColor : AssetEditorRetainedUi.BorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 4.0f,
                        Padding = new UiThickness(8.0f, 5.0f, 8.0f, 5.0f),
                    },
                };

                var RowStack = new HorizontalStackWidget
                {
                    Gap = 8.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };

                var InfoColumn = new VerticalStackWidget
                {
                    Gap = 2.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };

                var NameLine = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                };
                NameLine.AddChild(new TextWidget
                {
                    Text = StateId,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Auto,
                        Height = UiAxisSize.Fill(),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 11.5f,
                        TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });
                if (IsInitial)
                {
                    NameLine.AddChild(CreatePillBadge("Initial", InitialBadgeBgColor, InitialGoldColor, InitialGoldColor));
                }
                var ActiveBadge = CreatePillBadge("Active", ActiveBadgeBgColor, ActiveTealColor, ActiveTealColor);
                ActiveBadge.Visible = false;
                NameLine.AddChild(ActiveBadge);
                InfoColumn.AddChild(NameLine);

                InfoColumn.AddChild(new TextWidget
                {
                    Text = "Clip: " + State.ClipId,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(15.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.TextMutedColor,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                RowStack.AddChild(InfoColumn);

                var SwitchButton = AssetEditorRetainedUi.CreateButton(
                    "stateMachinePreviewState-" + EscapedId,
                    "Switch Preview State",
                    () =>
                    {
                        if (CanSwitchPreviewState(StateId))
                        {
                            TryHandlePreviewAction("editor.state-machine-preview:state:" + EscapedId);
                        }
                    },
                    Enabled: true,
                    ActionName: "editor.state-machine-preview:state:" + EscapedId,
                    Height: 24.0f);
                RowStack.AddChild(SwitchButton);
                RowCard.AddChild(RowStack);
                StatesBody.AddChild(RowCard);

                StateCardBindings.Add(new StateCardBinding(StateId, RowCard, ActiveBadge, SwitchButton));
            }
            Content.AddChild(StatesCard);

            var (TransitionsCard, TransitionsBody) = AssetEditorRetainedUi.CreateSectionCard(
                "Transitions",
                StateMachine.Transitions.Count.ToString(CultureInfo.InvariantCulture));
            TransitionsBody.Gap = 4.0f;
            if (StateMachine.Transitions.Count == 0)
            {
                TransitionsBody.AddChild(new TextWidget
                {
                    Text = "No transitions declared.",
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
                    },
                });
            }
            else
            {
                for (var Index = 0; Index < StateMachine.Transitions.Count; Index++)
                {
                    var Transition = StateMachine.Transitions[Index];
                    var EscapedId = Uri.EscapeDataString(Transition.TransitionId);

                    var RowCard = new PanelWidget
                    {
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = SubCardBgColor,
                            BorderColor = AssetEditorRetainedUi.BorderColor,
                            BorderThickness = 1.0f,
                            CornerRadius = 4.0f,
                            Padding = new UiThickness(8.0f, 5.0f, 8.0f, 5.0f),
                        },
                    };

                    var RowStack = new HorizontalStackWidget
                    {
                        Gap = 8.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };

                    var InfoColumn = new VerticalStackWidget
                    {
                        Gap = 2.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    InfoColumn.AddChild(new TextWidget
                    {
                        Text = Transition.TransitionId,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(16.0f),
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            FontRole = UiFontRole.Bold,
                            FontSize = 11.5f,
                            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                            TextOverflow = UiTextOverflow.Ellipsis,
                        },
                    });
                    InfoColumn.AddChild(new TextWidget
                    {
                        Text = $"{Transition.FromStateId} \u2192 {Transition.ToStateId} \u00B7 {Transition.Conditions.Count} conditions \u00B7 {Transition.BlendDuration.ToString("0.###", CultureInfo.InvariantCulture)}s {Transition.BlendCurve}",
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(15.0f),
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            FontSize = 10.5f,
                            TextColor = AssetEditorRetainedUi.TextMutedColor,
                            TextOverflow = UiTextOverflow.Ellipsis,
                        },
                    });
                    RowStack.AddChild(InfoColumn);

                    var TriggerButton = AssetEditorRetainedUi.CreateButton(
                        "stateMachinePreviewTransition-" + EscapedId,
                        "Test Transition",
                        () =>
                        {
                            if (CanTriggerPreviewTransition(Transition))
                            {
                                TryHandlePreviewAction("editor.state-machine-preview:transition:" + EscapedId);
                            }
                        },
                        Enabled: true,
                        ActionName: "editor.state-machine-preview:transition:" + EscapedId,
                        Height: 24.0f);
                    RowStack.AddChild(TriggerButton);
                    RowCard.AddChild(RowStack);
                    TransitionsBody.AddChild(RowCard);

                    TransitionCardBindings.Add(new TransitionCardBinding(Transition, TriggerButton));
                }
            }
            Content.AddChild(TransitionsCard);

            Host.Root = Scroll;
            SyncTimelineLiveState();
        }

        private void SyncTimelineLiveState()
        {
            var Playback = PreviewPlayer?.Describe();
            var ActiveState = PreviewPlayer?.StateId;
            var SourceState = Playback?["sourceStateId"]?.GetValue<string>();
            var TransitionId = PreviewPlayer?.TransitionId;
            var IsBlending = PreviewPlayer?.IsBlending == true;
            var Weight = Playback?["blendWeight"]?.GetValue<double>() ?? 0.0;

            GraphCanvas.UpdateState(StateMachine, ActiveState, SourceState, TransitionId, IsBlending, Weight);

            for (var Index = 0; Index < PreviewParameterBindings.Count; Index++)
            {
                var Binding = PreviewParameterBindings[Index];
                if (Binding.Input.IsFocused)
                {
                    continue;
                }
                var Found = PreviewParameters.TryGetValue(Binding.Key, out var ParamValue);
                if (Found)
                {
                    var Formatted = ParamValue.ToString("R", CultureInfo.InvariantCulture);
                    if (!string.Equals(Binding.Input.Value, Formatted, StringComparison.Ordinal))
                    {
                        Binding.Input.SetText(Formatted);
                    }
                }
            }

            for (var Index = 0; Index < StateCardBindings.Count; Index++)
            {
                var Binding = StateCardBindings[Index];
                var IsInitial = string.Equals(Binding.StateId, StateMachine.InitialStateId, StringComparison.Ordinal);
                var IsActive = string.Equals(Binding.StateId, ActiveState, StringComparison.Ordinal);
                var SwitchEnabled = CanSwitchPreviewState(Binding.StateId);

                Binding.ActiveBadge.Visible = IsActive;
                var DesiredBg = IsActive ? ActiveStateCardBgColor : SubCardBgColor;
                var DesiredBorder = IsActive
                    ? ActiveTealColor
                    : (IsInitial ? InitialGoldColor : AssetEditorRetainedUi.BorderColor);
                if (Binding.Card.LocalStyle.BackgroundColor != DesiredBg ||
                    Binding.Card.LocalStyle.BorderColor != DesiredBorder)
                {
                    Binding.Card.LocalStyle = Binding.Card.LocalStyle with
                    {
                        BackgroundColor = DesiredBg,
                        BorderColor = DesiredBorder,
                    };
                }

                Binding.SwitchButton.Enabled = SwitchEnabled;
                Binding.SwitchButton.Focusable = SwitchEnabled;
                Binding.SwitchButton.ActionName = SwitchEnabled
                    ? "editor.state-machine-preview:state:" + Uri.EscapeDataString(Binding.StateId)
                    : string.Empty;
            }

            for (var Index = 0; Index < TransitionCardBindings.Count; Index++)
            {
                var Binding = TransitionCardBindings[Index];
                var TriggerEnabled = CanTriggerPreviewTransition(Binding.Transition);
                Binding.TriggerButton.Enabled = TriggerEnabled;
                Binding.TriggerButton.Focusable = TriggerEnabled;
                Binding.TriggerButton.ActionName = TriggerEnabled
                    ? "editor.state-machine-preview:transition:" + Uri.EscapeDataString(Binding.Transition.TransitionId)
                    : string.Empty;
            }
        }

        private bool CanSwitchPreviewState(string StateId)
        {
            return PreviewPlayer is not null &&
                !PreviewPlayer.IsBlending &&
                !string.Equals(StateId, PreviewPlayer.StateId, StringComparison.Ordinal);
        }

        private bool CanTriggerPreviewTransition(AnimationTransitionDefinition Transition)
        {
            if (PreviewPlayer is null)
            {
                return false;
            }
            var IsAnyState = string.Equals(Transition.FromStateId, AnimationStateMachineAsset.AnyStateId, StringComparison.Ordinal);
            var SourceMatches = IsAnyState || string.Equals(Transition.FromStateId, PreviewPlayer.StateId, StringComparison.Ordinal);
            var SelfAllowed = !string.Equals(Transition.ToStateId, PreviewPlayer.StateId, StringComparison.Ordinal) ||
                Transition.CanTransitionToSelf;
            var BlendAllowed = !PreviewPlayer.IsBlending || Transition.CanInterrupt;
            return SourceMatches && SelfAllowed && BlendAllowed;
        }

        private void RebuildDetailsPane(UiHost Host)
        {
            var Root = Document.Snapshot;
            var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("stateMachineAuthoring");
            Scroll.SemanticId = "stateMachineAuthoring";
            Scroll.WheelStep = 48.0f;
            Content.Padding = UiThickness.All(8.0f);
            Content.Gap = 6.0f;

            Content.AddChild(BuildPreviewMeshCard());

            if (Diagnostic.Length != 0)
            {
                var DiagnosticCard = new PanelWidget
                {
                    Id = "stateMachineAuthoringDiagnosticCard",
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = DiagnosticBgColor,
                        BorderColor = AssetEditorRetainedUi.DangerColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 4.0f,
                        Padding = UiThickness.Symmetric(8.0f, 6.0f),
                    },
                };
                DiagnosticCard.AddChild(new TextWidget
                {
                    Id = "stateMachineAuthoringDiagnostic",
                    Text = Diagnostic,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.0f,
                        TextColor = DiagnosticTextColor,
                        TextOverflow = UiTextOverflow.Wrap,
                    },
                });
                Content.AddChild(DiagnosticCard);
            }

            var (GeneralCard, GeneralBody) = AssetEditorRetainedUi.CreateSectionCard(
                "State Machine",
                IsReadOnly ? "Read-Only" : "Writable");
            GeneralBody.Gap = 4.0f;
            GeneralBody.AddChild(CreateAuthoringField("Name", Root["name"]!, "name"));
            GeneralBody.AddChild(CreateAuthoringField("Initial State", Root["initialStateId"]!, "initial"));
            Content.AddChild(GeneralCard);

            var States = Root["states"]!.AsArray();
            var (StatesCard, StatesBody) = AssetEditorRetainedUi.CreateSectionCard(
                "States",
                States.Count.ToString(CultureInfo.InvariantCulture));
            StatesBody.Gap = 5.0f;
            for (var Index = 0; Index < States.Count; Index++)
            {
                var StateIndex = Index;
                var (StatePanel, StateStack) = CreateSubCard();
                foreach (var Key in new[]
                {
                    "stateId", "clipId", "loop", "speed",
                })
                {
                    StateStack.AddChild(CreateAuthoringField(Key, States[StateIndex]![Key]!, $"state:{StateIndex}:{Key}"));
                }
                StateStack.AddChild(CreateAuthoringButton(
                    "Remove State + Transitions",
                    $"remove-state:{StateIndex}",
                    Enabled: States.Count > 1,
                    Danger: true));
                StatesBody.AddChild(StatePanel);
            }
            Content.AddChild(StatesCard);

            var Parameters = Root["parameters"]!.AsArray();
            var (ParametersCard, ParametersBody) = AssetEditorRetainedUi.CreateSectionCard(
                "Parameters",
                Parameters.Count.ToString(CultureInfo.InvariantCulture));
            ParametersBody.Gap = 5.0f;
            for (var Index = 0; Index < Parameters.Count; Index++)
            {
                var ParamIndex = Index;
                var (ParamPanel, ParamStack) = CreateSubCard();
                ParamStack.AddChild(CreateAuthoringField("Parameter", Parameters[ParamIndex]!["parameterId"]!, $"parameter:{ParamIndex}:parameterId"));
                ParamStack.AddChild(CreateAuthoringField("Default", Parameters[ParamIndex]!["defaultValue"]!, $"parameter:{ParamIndex}:defaultValue"));
                ParamStack.AddChild(CreateAuthoringButton(
                    "Remove Parameter",
                    $"remove-parameter:{ParamIndex}",
                    Enabled: true,
                    Danger: true));
                ParametersBody.AddChild(ParamPanel);
            }
            Content.AddChild(ParametersCard);

            var Transitions = Root["transitions"]!.AsArray();
            var (TransitionsCard, TransitionsBody) = AssetEditorRetainedUi.CreateSectionCard(
                "Transitions (first match wins)",
                Transitions.Count.ToString(CultureInfo.InvariantCulture));
            TransitionsBody.Gap = 5.0f;
            for (var Index = 0; Index < Transitions.Count; Index++)
            {
                var TransitionIndex = Index;
                var (TransitionPanel, TransitionStack) = CreateSubCard();
                foreach (var Key in new[]
                {
                    "transitionId", "fromStateId", "toStateId", "exitTime", "blendDuration", "blendCurve",
                })
                {
                    if (Key == "blendCurve")
                    {
                        var Curve = Transitions[TransitionIndex]![Key]!.GetValue<string>();
                        var NextCurve = Curve == "Linear" ? "SmoothStep" : "Linear";
                        var CurveOp = $"transition:{TransitionIndex}:blendCurve:{NextCurve}";
                        var CurveAction = "editor.state-machine:" + CurveOp;
                        var CurveButton = AssetEditorRetainedUi.CreateButton(
                            $"stateMachineCurve-{TransitionIndex}",
                            $"{Curve} (switch to {NextCurve})",
                            () =>
                            {
                                Apply(CurveOp);
                            },
                            Enabled: !IsReadOnly,
                            ActionName: IsReadOnly ? string.Empty : CurveAction,
                            Height: 24.0f);
                        CurveButton.SemanticId = $"stateMachineCurve-{TransitionIndex}";
                        CurveButton.Slot = CurveButton.Slot with
                        {
                            Width = UiAxisSize.Fill(),
                        };
                        TransitionStack.AddChild(CreateCompactLabeledRow("blendCurve", CurveButton));
                    }
                    else
                    {
                        TransitionStack.AddChild(CreateAuthoringField(
                            Key,
                            Transitions[TransitionIndex]![Key],
                            $"transition:{TransitionIndex}:{Key}"));
                    }
                }

                var TransitionActions = new WrapStackWidget
                {
                    Gap = 4.0f,
                    RowGap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                TransitionActions.AddChild(CreateAuthoringButton("Move Up", $"move-up:{TransitionIndex}", Enabled: TransitionIndex > 0));
                TransitionActions.AddChild(CreateAuthoringButton("Move Down", $"move-down:{TransitionIndex}", Enabled: TransitionIndex + 1 < Transitions.Count));
                TransitionActions.AddChild(CreateAuthoringButton("Remove Transition", $"remove-transition:{TransitionIndex}", Enabled: true, Danger: true));
                TransitionStack.AddChild(TransitionActions);

                var Conditions = Transitions[TransitionIndex]!["conditions"]!.AsArray();
                for (var ConditionIndex = 0; ConditionIndex < Conditions.Count; ConditionIndex++)
                {
                    var CapturedConditionIndex = ConditionIndex;
                    foreach (var Key in new[]
                    {
                        "parameterId", "comparison", "value",
                    })
                    {
                        TransitionStack.AddChild(CreateAuthoringField(
                            Key,
                            Conditions[CapturedConditionIndex]![Key]!,
                            $"condition:{TransitionIndex}:{CapturedConditionIndex}:{Key}"));
                    }
                    TransitionStack.AddChild(CreateAuthoringButton(
                        "Remove Condition",
                        $"remove-condition:{TransitionIndex}:{CapturedConditionIndex}",
                        Enabled: true,
                        Danger: true));
                }
                TransitionStack.AddChild(CreateAuthoringButton(
                    "Add Condition",
                    $"add-condition:{TransitionIndex}",
                    Enabled: Parameters.Count > 0));
                TransitionsBody.AddChild(TransitionPanel);
            }
            Content.AddChild(TransitionsCard);

            Content.AddChild(BuildSourcePreviewCard(Document.Source));

            Host.Root = Scroll;
        }

        private UiWidget CreateAuthoringField(string Label, JsonNode? Value, string Operation)
        {
            var Text = Value is JsonValue Scalar && Scalar.TryGetValue<string>(out var StringValue)
                ? StringValue
                : (Value?.ToJsonString() ?? string.Empty);
            var Id = "stateMachineField-" + Operation.Replace(':', '-');
            var Action = "editor.state-machine:" + Operation + ":";
            var Kind = Value?.GetValueKind();

            if (Kind is JsonValueKind.True or JsonValueKind.False)
            {
                var Checked = Value!.GetValue<bool>();
                var ToggleAction = Action + (Checked ? "false" : "true");
                return AssetEditorRetainedUi.CreateCheckBoxRow(
                    Label,
                    Id,
                    Checked,
                    IsReadOnly,
                    NextChecked =>
                    {
                        Apply(Operation + ":" + (NextChecked ? "true" : "false"));
                    },
                    ActionName: ToggleAction);
            }

            return AssetEditorRetainedUi.CreateTextFieldRow(
                Label,
                Text,
                IsReadOnly,
                Committed =>
                {
                    Apply(Operation + ":" + Committed);
                },
                InputId: Id,
                ActionName: Action);
        }

        private ButtonWidget CreateAuthoringButton(string Label, string Operation, bool Enabled = true, bool Danger = false)
        {
            var EffectiveEnabled = !IsReadOnly && Enabled;
            var Action = EffectiveEnabled ? "editor.state-machine:" + Operation : string.Empty;
            return AssetEditorRetainedUi.CreateButton(
                Id: null,
                Label: Label,
                OnClick: () =>
                {
                    Apply(Operation);
                },
                Enabled: EffectiveEnabled,
                Danger: Danger,
                ActionName: Action,
                Height: 22.0f);
        }

        private static (PanelWidget Card, VerticalStackWidget Body) CreateSubCard()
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
                    BackgroundColor = SubCardBgColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = new UiThickness(7.0f, 6.0f, 7.0f, 6.0f),
                },
            };
            var Body = new VerticalStackWidget
            {
                Gap = 4.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            Card.AddChild(Body);
            return (Card, Body);
        }

        private static HorizontalStackWidget CreateCompactLabeledRow(string Label, UiWidget Editor)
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
                Text = Label,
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
            Row.AddChild(Editor);
            return Row;
        }

        private static PanelWidget CreatePillBadge(string Label, UiColor Background, UiColor Border, UiColor Foreground)
        {
            var Badge = new PanelWidget
            {
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(16.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Background,
                    BorderColor = Border,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(5.0f, 0.0f),
                },
            };
            Badge.AddChild(new TextWidget
            {
                Text = Label,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fill(),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 9.5f,
                    TextColor = Foreground,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            return Badge;
        }

        private static PanelWidget BuildSourcePreviewCard(string SourceText)
        {
            var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Source", "Read-Only");
            Body.Gap = 1.0f;

            var Normalized = (SourceText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
            var Lines = Normalized.Split('\n');
            const int MaxLines = 120;
            var RenderedCount = Math.Min(Lines.Length, MaxLines);
            for (var Index = 0; Index < RenderedCount; Index++)
            {
                var RawLine = Lines[Index];
                var Display = RawLine.Length <= 180 ? RawLine : RawLine[..180] + " ...";
                var RowBg = (Index & 1) == 0
                    ? AssetEditorRetainedUi.RecessedWellColor
                    : AssetEditorRetainedUi.ZebraRowColor;

                var Row = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Padding = UiThickness.Symmetric(4.0f, 0.0f),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(16.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = RowBg,
                    },
                };
                Row.AddChild(new TextWidget
                {
                    Text = (Index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(3),
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(26.0f),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Mono,
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.TextMutedColor,
                        TextAlignment = UiTextAlignment.Right,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });
                Row.AddChild(new TextWidget
                {
                    Text = Display,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Mono,
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                Body.AddChild(Row);
            }

            if (Lines.Length > RenderedCount)
            {
                var Omitted = Lines.Length - RenderedCount;
                Body.AddChild(new TextWidget
                {
                    Text = $"{Omitted} additional lines omitted",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(20.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 10.5f,
                        TextColor = AssetEditorRetainedUi.WarningColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });
            }

            return Card;
        }
    }
}
