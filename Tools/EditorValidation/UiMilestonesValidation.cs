using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiMilestonesValidation
{
    private sealed class LayeredTestHost : IUiLayeredScreenHost
    {
        public LayeredTestHost()
        {
            Host = new UiHost("test", "layered");
            Presenter = new UiScreenStackPresenter(Host);
        }

        public UiHost Host
        {
            get;
        }

        public UiScreenStackPresenter Presenter
        {
            get;
        }

        public bool SyncScreenStack(
            IReadOnlyList<UiResolvedScreenEntry> Entries,
            AssetRegistry Assets,
            out string Message)
        {
            return Presenter.SyncStack(Entries, Assets, out Message);
        }

        public bool PresentScreen(
            UiDocumentAsset Document,
            AssetRegistry Assets,
            UiScreenRequest Request,
            out string Message)
        {
            var Entry = new UiResolvedScreenEntry(Request.AssetId, Document, Request, 0);
            return Presenter.SyncStack([Entry], Assets, out Message);
        }

        public bool ClearDocument()
        {
            Presenter.Clear();
            return true;
        }

        public void Tick(float DeltaSeconds, float Width, float Height)
        {
            Presenter.Tick(DeltaSeconds, Width, Height);
            Presenter.FlushDirtySessions();
        }
    }

    private sealed class MilestoneViewModel : UiViewModelBase
    {
        private string TitleValue = "Loaded Title";
        private IReadOnlyList<object?> EntriesValue = Array.Empty<object?>();

        public string Title
        {
            get
            {
                return TitleValue;
            }
            set
            {
                SetField(ref TitleValue, value);
            }
        }

        public IReadOnlyList<object?> Entries
        {
            get
            {
                return EntriesValue;
            }
            set
            {
                SetField(ref EntriesValue, value);
            }
        }
    }

    [UiController("val.milestone-anim-ctrl", "Milestone Animation Controller")]
    public sealed class MilestoneAnimController : UiControllerBase
    {
        [UiBindWidget("anim-target")]
        public PanelWidget? AnimTarget = null;

        [UiBindAnimation("IntroFade")]
        public UiAnimationHandle? IntroFade = null;

        [UiProperty(Name = "BannerText")]
        public string BannerText
        {
            get;
            set;
        } = "Initial";

        public bool TriggerIntro()
        {
            return PlayAnimation("IntroFade");
        }
    }

    [UiController("val.milestone-missing-anim-ctrl", "Milestone Missing Animation Controller")]
    public sealed class MilestoneMissingAnimController : UiControllerBase
    {
        [UiBindAnimation("DoesNotExist")]
        public UiAnimationHandle? MissingHandle = null;
    }

    private sealed class TestDragSourceBehavior : UiBehaviorBase
    {
        public bool Completed
        {
            get;
            private set;
        }

        public bool CompletedAccepted
        {
            get;
            private set;
        }

        public int DragBeginCount
        {
            get;
            private set;
        }

        protected override UiDragPayload? TryBeginDrag(float X, float Y)
        {
            DragBeginCount++;
            return new UiDragPayload("item", "Sword+1", "Sword", Owner);
        }

        protected override void OnDragCompleted(UiDragPayload Payload, bool Accepted)
        {
            Completed = true;
            CompletedAccepted = Accepted;
        }
    }

    private sealed class TestDropTargetBehavior : UiBehaviorBase
    {
        private readonly string AcceptedKind;

        public TestDropTargetBehavior(string AcceptedKind)
        {
            this.AcceptedKind = AcceptedKind;
        }

        public bool SawHover
        {
            get;
            private set;
        }

        public bool CurrentlyHovered
        {
            get;
            private set;
        }

        public string? DroppedData
        {
            get;
            private set;
        }

        protected override bool CanAcceptDrop(UiDragPayload Payload)
        {
            return string.Equals(Payload.Kind, AcceptedKind, StringComparison.Ordinal);
        }

        protected override void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered)
        {
            CurrentlyHovered = IsHovered;
            if (IsHovered)
            {
                SawHover = true;
            }
        }

        protected override bool OnDrop(UiDragPayload Payload, float X, float Y)
        {
            DroppedData = Payload.Data?.ToString();
            return true;
        }
    }

    internal static void Run(string Root, Action<bool, string> Check)
    {
        UiControllerRegistry.RegisterAssembly(typeof(UiMilestonesValidation).Assembly);
        UiBehaviorRegistry.RegisterAssembly(typeof(UiMilestonesValidation).Assembly);

        var BaseDir = Path.Combine(Root, "UiMilestonesValidation");
        var ProjectDir = Path.Combine(BaseDir, "Project");
        var EngineDir = Path.Combine(BaseDir, "Engine");
        var EngineUiDir = Path.Combine(EngineDir, "Content", "UI");
        var ProjectUiDir = Path.Combine(ProjectDir, "Content", "UI");
        Directory.CreateDirectory(EngineUiDir);
        Directory.CreateDirectory(Path.Combine(EngineDir, "Content", "Assets"));
        Directory.CreateDirectory(ProjectUiDir);
        Directory.CreateDirectory(Path.Combine(ProjectDir, "Content", "Assets"));

        var DefaultTheme = UiThemeAsset.CreateDefault("Milestone Theme");
        File.WriteAllText(Path.Combine(EngineUiDir, "Default.suitheme"), DefaultTheme.Serialize());
        var DefaultStyles = UiStyleAsset.Create(
            "Milestone Styles",
            "engine://ui/default-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["panel.box"] = new UiStylePresetData
                {
                    TargetKind = "Panel",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.panel",
                        BorderColor = "border.default",
                        NineSliceMargins = UiThickness.All(6.0f),
                    },
                },
                ["list.item"] = new UiStylePresetData
                {
                    TargetKind = "ListView",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.panel",
                        BorderColor = "border.default",
                    },
                },
            });
        File.WriteAllText(Path.Combine(EngineUiDir, "Default.suistyle"), DefaultStyles.Serialize());
        File.WriteAllText(
            Path.Combine(EngineDir, "engine.json"),
            "{\"schemaVersion\":2,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(
            Path.Combine(EngineDir, "Content", "Assets", "assets.json"),
            """
            {"schemaVersion":2,"assets":[
              {"id":"ui/default-theme","type":"UiTheme","path":"UI/Default.suitheme","importer":"SharpEngine.UiThemeJson"},
              {"id":"ui/default-styles","type":"UiStyle","path":"UI/Default.suistyle","importer":"SharpEngine.UiStyleJson"}
            ]}
            """);

        ValidateScreenStackAndModalBlocking(EngineDir, ProjectDir, ProjectUiDir, Check);
        ValidateAnimationsAndControllerBinding(EngineDir, ProjectDir, Check);
        ValidateNineSliceWrapUniformAndListView(EngineDir, ProjectDir, Check);
        ValidateDragDropProtocol(DefaultTheme.ToThemeTokens(), Check);
        ValidateRoundedBorderAndTextureResolution(Check);
    }

    private static void ValidateScreenStackAndModalBlocking(
        string EngineDir,
        string ProjectDir,
        string ProjectUiDir,
        Action<bool, string> Check)
    {
        var HudDoc = UiDocumentAsset.Create(
            "Hud",
            new UiWidgetNode
            {
                Id = "hud-root",
                Type = "Canvas",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fill",
                    HeightMode = "Fill",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "hud-btn",
                        Type = "Button",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 140.0f,
                            HeightMode = "Fixed",
                            Height = 44.0f,
                            OffsetX = 4.0f,
                            OffsetY = 4.0f,
                        },
                        Props = new UiWidgetPropsData
                        {
                            Text = "HudAction",
                        },
                    },
                ],
            },
            Theme: "engine://ui/default-theme",
            Styles: ["engine://ui/default-styles"]);
        File.WriteAllText(Path.Combine(ProjectUiDir, "Hud.sui"), HudDoc.Serialize());

        var ModalDoc = UiDocumentAsset.Create(
            "Modal",
            new UiWidgetNode
            {
                Id = "modal-root",
                Type = "Canvas",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fill",
                    HeightMode = "Fill",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "modal-btn",
                        Type = "Button",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 140.0f,
                            HeightMode = "Fixed",
                            Height = 44.0f,
                            OffsetX = 300.0f,
                            OffsetY = 200.0f,
                        },
                        Props = new UiWidgetPropsData
                        {
                            Text = "ModalAction",
                        },
                    },
                ],
            },
            Theme: "engine://ui/default-theme",
            Styles: ["engine://ui/default-styles"]);
        File.WriteAllText(Path.Combine(ProjectUiDir, "Modal.sui"), ModalDoc.Serialize());

        File.WriteAllText(
            Path.Combine(ProjectDir, "Content", "Assets", "assets.json"),
            """
            {"schemaVersion":2,"assets":[
              {"id":"ui/hud","type":"UiDocument","path":"UI/Hud.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/modal","type":"UiDocument","path":"UI/Modal.sui","importer":"SharpEngine.UiDocumentJson"}
            ]}
            """);
        File.WriteAllText(
            Path.Combine(ProjectDir, "StackTest.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");

        var Assets = AssetRegistry.Load(EngineDir, ProjectDir);
        var Service = new UiRuntimeService();
        var LayeredHost = new LayeredTestHost();
        Service.AttachScreenHost(LayeredHost, Assets);

        var ShowResult = Service.ShowScreen("project://ui/hud");
        Check(ShowResult.Success && Service.ActiveScreens.Count == 1 && !Service.HasModalScreen,
            "Phase 1: ShowScreen mounts single HUD layer");

        LayeredHost.Tick(0.016f, 800.0f, 600.0f);
        var HudButton = LayeredHost.Host.FindById("hud-btn") as ButtonWidget;
        var HudClicks = 0;
        if (HudButton is not null)
        {
            HudButton.Clicked += () => HudClicks++;
        }

        var PushResult = Service.PushScreen("project://ui/modal", null, UiScreenLayer.Modal, "inv", true);
        Check(PushResult.Success && Service.ActiveScreens.Count == 2 && Service.HasModalScreen && LayeredHost.Presenter.HasModalBlockingLayer,
            "Phase 1: PushScreen adds Modal layer while retaining HUD layer");

        LayeredHost.Tick(0.016f, 800.0f, 600.0f);
        var RetainedHudButton = LayeredHost.Host.FindById("hud-btn") as ButtonWidget;
        var ModalButton = LayeredHost.Host.FindById("modal-btn") as ButtonWidget;
        var ModalClicks = 0;
        if (ModalButton is not null)
        {
            ModalButton.Clicked += () => ModalClicks++;
        }
        Check(ReferenceEquals(HudButton, RetainedHudButton),
            "Phase 1: Pushing a modal preserves the underlying HUD widget instance without reset");

        bool BackdropHandled;
        string BackdropResult;
        LayeredHost.Host.DispatchPointer(1, 20, 20, 1, 1, 0, 0.0f, 0.0f, string.Empty, out BackdropHandled, out BackdropResult);
        LayeredHost.Host.DispatchPointer(2, 20, 20, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(BackdropHandled && HudClicks == 0,
            "Phase 1: Modal backdrop consumes outside pointer clicks without hitting lower HUD button");

        var Scale = MathF.Max(0.01f, LayeredHost.Host.EffectiveScale);
        var ModalBounds = ModalButton is null ? new UiRect(300.0f, 200.0f, 140.0f, 44.0f) : ModalButton.ArrangedBounds;
        var ModalClickX = (int)MathF.Round((ModalBounds.X + ModalBounds.Width * 0.5f) * Scale);
        var ModalClickY = (int)MathF.Round((ModalBounds.Y + ModalBounds.Height * 0.5f) * Scale);
        bool ModalDownHandled;
        string ModalDownResult;
        LayeredHost.Host.DispatchPointer(1, ModalClickX, ModalClickY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out ModalDownHandled, out ModalDownResult);
        LayeredHost.Host.DispatchPointer(2, ModalClickX, ModalClickY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(ModalDownHandled && ModalClicks == 1,
            "Phase 1: Pointer clicks inside modal widgets reach the topmost modal layer");

        var Snapshot = Service.CaptureStackSnapshot();
        var ClearResult = Service.ClearLayer(UiScreenLayer.Modal);
        Check(ClearResult.Success && Service.ActiveScreens.Count == 1 && !Service.HasModalScreen,
            "Phase 1: ClearLayer removes modal screens while leaving HUD intact");

        Service.RestoreStackSnapshot(Snapshot);
        Check(Service.ActiveScreens.Count == 2 && Service.HasModalScreen,
            "Phase 1: CaptureStackSnapshot and RestoreStackSnapshot restore multi-layer PIE screen state");

        var PopResult = Service.PopScreen("inv");
        Check(PopResult.Success && Service.ActiveScreens.Count == 1 && !Service.HasModalScreen,
            "Phase 1: PopScreen pops keyed modal screen and restores non-modal state");
    }

    private static void ValidateAnimationsAndControllerBinding(
        string EngineDir,
        string ProjectDir,
        Action<bool, string> Check)
    {
        var Assets = AssetRegistry.Load(EngineDir, ProjectDir);
        var Instantiator = new UiScreenInstantiator(Assets);

        var AnimDoc = UiDocumentAsset.Create(
            "AnimatedScreen",
            new UiWidgetNode
            {
                Id = "anim-root",
                Type = "Canvas",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fill",
                    HeightMode = "Fill",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "anim-target",
                        Type = "Panel",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 200.0f,
                            HeightMode = "Fixed",
                            Height = 100.0f,
                        },
                    },
                ],
            },
            Theme: "engine://ui/default-theme",
            Styles: ["engine://ui/default-styles"],
            Controller: "val.milestone-anim-ctrl",
            Animations:
            [
                new UiAnimationClipData(
                    "IntroFade",
                    0.20f,
                    false,
                    false,
                    [
                        new UiAnimationTrackData(
                            "anim-target",
                            "Opacity",
                            [
                                new UiAnimationKeyframeData(0.0f, 0.0f, null, "Linear"),
                                new UiAnimationKeyframeData(0.20f, 1.0f, null, "EaseOut"),
                            ]),
                        new UiAnimationTrackData(
                            "anim-target",
                            "OffsetY",
                            [
                                new UiAnimationKeyframeData(0.0f, 24.0f, null, "Linear"),
                                new UiAnimationKeyframeData(0.20f, 0.0f, null, "BackOut"),
                            ]),
                        new UiAnimationTrackData(
                            "anim-target",
                            "Scale",
                            [
                                new UiAnimationKeyframeData(0.0f, 0.85f, null, "Linear"),
                                new UiAnimationKeyframeData(0.20f, 1.0f, null, "EaseOut"),
                            ]),
                    ]),
                new UiAnimationClipData(
                    "AutoPulse",
                    0.40f,
                    true,
                    true,
                    [
                        new UiAnimationTrackData(
                            "anim-root",
                            "Opacity",
                            [
                                new UiAnimationKeyframeData(0.0f, 1.0f, null, "Linear"),
                                new UiAnimationKeyframeData(0.20f, 0.5f, null, "SmoothStep"),
                                new UiAnimationKeyframeData(0.40f, 1.0f, null, "SmoothStep"),
                            ]),
                    ]),
            ]);

        var Parsed = UiDocumentAsset.Parse(AnimDoc.Serialize());
        Check(Parsed.Animations.Count == 2 && Parsed.Animations[0].Tracks!.Count == 3,
            "Phase 3: UiDocumentAsset round-trips declarative animations, tracks, and keyframes");

        var Screen = Instantiator.Instantiate(Parsed, new MilestoneViewModel());
        var Controller = Screen.GetController<MilestoneAnimController>();
        Check(Controller is not null && Controller.AnimTarget is not null && Controller.IntroFade is not null &&
              Controller.IsAnimationPlaying("AutoPulse"),
            "Phase 3: [UiBindAnimation] binds handle and AutoPlay clips start automatically");

        var Started = Controller!.TriggerIntro();
        Check(Started && Controller.IsAnimationPlaying("IntroFade"),
            "Phase 3: Controller.PlayAnimation starts named declarative clip");

        Screen.Tick(0.10f);
        var MidOpacity = Controller.AnimTarget!.RenderOpacityMultiplier;
        var MidOffsetY = Controller.AnimTarget.RenderOffsetY;
        var MidScale = Controller.AnimTarget.RenderScale;
        Check(MidOpacity > 0.05f && MidOpacity < 0.99f && MidOffsetY < 24.0f && MidScale > 0.85f,
            "Phase 3: Advancing animation interpolates Opacity, OffsetY, and Scale over time");

        Screen.Tick(0.25f);
        Check(!Controller.IsAnimationPlaying("IntroFade") &&
              MathF.Abs(Controller.AnimTarget.RenderOpacityMultiplier - 1.0f) < 0.01f &&
              MathF.Abs(Controller.AnimTarget.RenderOffsetY) < 0.05f &&
              MathF.Abs(Controller.AnimTarget.RenderScale - 1.0f) < 0.01f,
            "Phase 3: Completed non-looping clip settles at final keyframe values");

        Screen.StopAllDocumentAnimations(ResetTargets: true);
        Check(!Controller.IsAnimationPlaying("AutoPulse") &&
              MathF.Abs(Screen.Root.RenderOpacityMultiplier - 1.0f) < 0.01f,
            "Phase 3: StopAllDocumentAnimations stops AutoPlay and resets render state");
        Screen.Dispose();

        var BadAnimDoc = UiDocumentAsset.Create(
            "BadAnimatedScreen",
            new UiWidgetNode
            {
                Id = "bad-root",
                Type = "Canvas",
            },
            Controller: "val.milestone-missing-anim-ctrl",
            Animations:
            [
                new UiAnimationClipData(
                    "Broken",
                    0.2f,
                    false,
                    false,
                    [
                        new UiAnimationTrackData(
                            "nonexistent-widget",
                            "Opacity",
                            [new UiAnimationKeyframeData(0.0f, 1.0f)]),
                    ]),
            ]);

        var BadScreen = Instantiator.Instantiate(BadAnimDoc, null);
        var HasTargetDiag = false;
        var HasBindDiag = false;
        for (var Index = 0; Index < BadScreen.Diagnostics.Count; Index++)
        {
            var Code = BadScreen.Diagnostics[Index].Code;
            if (Code == "SEUI_ANIMATION_TARGET_MISSING")
            {
                HasTargetDiag = true;
            }
            if (Code == "SEUI_BIND_ANIMATION_MISSING")
            {
                HasBindDiag = true;
            }
        }
        Check(HasTargetDiag && HasBindDiag,
            "Phase 3: Instantiator reports missing animation target IDs and missing [UiBindAnimation] clips");
        BadScreen.Dispose();
    }

    private static void ValidateNineSliceWrapUniformAndListView(
        string EngineDir,
        string ProjectDir,
        Action<bool, string> Check)
    {
        var Assets = AssetRegistry.Load(EngineDir, ProjectDir);
        var Instantiator = new UiScreenInstantiator(Assets);

        var StyleText = File.ReadAllText(Path.Combine(EngineDir, "Content", "UI", "Default.suistyle"));
        var ParsedStyle = UiStyleAsset.Parse(StyleText);
        var BoxMargin = ParsedStyle.Styles["panel.box"].Normal.NineSliceMargins;
        Check(BoxMargin.HasValue && MathF.Abs(BoxMargin.Value.Left - 6.0f) < 0.01f,
            "Phase 4: UiStyleAsset round-trips NineSliceMargins state field");

        var ImageDoc = UiDocumentAsset.Create(
            "ImageDoc",
            new UiWidgetNode
            {
                Id = "img-root",
                Type = "Canvas",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "nine-img",
                        Type = "Image",
                        Props = new UiWidgetPropsData
                        {
                            NineSliceMargins = new UiThickness(8.0f, 10.0f, 8.0f, 12.0f),
                        },
                    },
                ],
            });
        var ParsedImageDoc = UiDocumentAsset.Parse(ImageDoc.Serialize());
        var ImageMargin = ParsedImageDoc.Root.Children[0].Props.NineSliceMargins;
        Check(ImageMargin.HasValue &&
              MathF.Abs(ImageMargin.Value.Top - 10.0f) < 0.01f &&
              MathF.Abs(ImageMargin.Value.Bottom - 12.0f) < 0.01f,
            "Phase 4: UiDocumentAsset round-trips Image NineSliceMargins");

        var LayoutHost = new UiHost("test", "containers");
        var Wrap = new WrapStackWidget
        {
            Id = "wrap",
            Gap = 8.0f,
            RowGap = 6.0f,
            Padding = UiThickness.All(4.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(200.0f),
            },
        };
        var ChildA = new PanelWidget { Slot = new UiLayoutSlot { Width = UiAxisSize.Fixed(90.0f), Height = UiAxisSize.Fixed(30.0f) } };
        var ChildB = new PanelWidget { Slot = new UiLayoutSlot { Width = UiAxisSize.Fixed(90.0f), Height = UiAxisSize.Fixed(30.0f) } };
        var ChildC = new PanelWidget { Slot = new UiLayoutSlot { Width = UiAxisSize.Fixed(90.0f), Height = UiAxisSize.Fixed(30.0f) } };
        Wrap.AddChild(ChildA);
        Wrap.AddChild(ChildB);
        Wrap.AddChild(ChildC);

        var Grid = new UniformGridWidget
        {
            Id = "grid",
            Columns = 4,
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(400.0f),
                Height = UiAxisSize.Fixed(200.0f),
            },
        };
        for (var Index = 0; Index < 8; Index++)
        {
            Grid.AddChild(new PanelWidget { Slot = new UiLayoutSlot { Height = UiAxisSize.Fixed(40.0f) } });
        }

        var RootBox = new VerticalStackWidget
        {
            Slot = new UiLayoutSlot { Width = UiAxisSize.Fill(), Height = UiAxisSize.Fill() },
        };
        RootBox.AddChild(Wrap);
        RootBox.AddChild(Grid);
        LayoutHost.Root = RootBox;
        LayoutHost.Update(0.016f, 600.0f, 600.0f);

        Check(MathF.Abs(ChildA.ArrangedBounds.Y - ChildB.ArrangedBounds.Y) < 0.5f &&
              ChildC.ArrangedBounds.Y >= ChildA.ArrangedBounds.Bottom + 5.9f,
            "Phase 4: WrapStack places fitting siblings on row 0 and wraps overflow to row 1");

        var Col0W = Grid.Children[0].ArrangedBounds.Width;
        var Col1W = Grid.Children[1].ArrangedBounds.Width;
        var Row1Y = Grid.Children[4].ArrangedBounds.Y;
        Check(MathF.Abs(Col0W - Col1W) < 0.5f && Col0W > 90.0f &&
              Row1Y > Grid.Children[0].ArrangedBounds.Bottom + 3.0f,
            "Phase 4: UniformGrid lays out equal-width columns across multiple rows");

        var Entries = new List<object?>(1000);
        for (var Index = 0; Index < 1000; Index++)
        {
            Entries.Add($"Item {Index:D4}");
        }
        var ListViewModel = new MilestoneViewModel
        {
            Entries = Entries,
        };
        var ListDoc = UiDocumentAsset.Create(
            "VirtualListDoc",
            new UiWidgetNode
            {
                Id = "list-root",
                Type = "Canvas",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fill",
                    HeightMode = "Fill",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "virtual-list",
                        Type = "ListView",
                        StyleId = "list.item",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 320.0f,
                            HeightMode = "Fixed",
                            Height = 220.0f,
                        },
                        Props = new UiWidgetPropsData
                        {
                            ItemHeight = 28.0f,
                            Gap = 2.0f,
                            ItemsPath = "Entries",
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "row-label",
                                Type = "Text",
                                Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                                {
                                    ["Text"] = new UiPropertyBindingData("$item", UiBindingMode.OneWay),
                                },
                            },
                        ],
                    },
                ],
            },
            Theme: "engine://ui/default-theme",
            Styles: ["engine://ui/default-styles"]);

        var ListInstance = Instantiator.Instantiate(ListDoc, ListViewModel);
        var ListHost = new UiHost("test", "list");
        ListHost.Theme = ListInstance.Theme;
        ListHost.Root = ListInstance.Root;
        ListInstance.Session.RefreshAll();
        ListHost.Update(0.016f, 400.0f, 300.0f);

        var ListWidget = ListHost.FindById("virtual-list") as ListViewWidget;
        var InitialChildCount = ListWidget is null ? 0 : ListWidget.Children.Count;
        var FirstVisibleText = FindFirstTextInTree(ListWidget);
        Check(ListWidget is not null && InitialChildCount > 0 && InitialChildCount < 25 &&
              string.Equals(FirstVisibleText, "Item 0000", StringComparison.Ordinal),
            $"Phase 4: ListView virtualizes 1,000 items to {InitialChildCount} visible rows starting at Item 0000");

        if (ListWidget is not null)
        {
            ListWidget.ScrollOffset = 1500.0f;
            ListHost.Update(0.016f, 400.0f, 300.0f);
            var ScrolledChildCount = ListWidget.Children.Count;
            var ScrolledText = FindFirstTextInTree(ListWidget);
            Check(ScrolledChildCount > 0 && ScrolledChildCount < 25 &&
                  !string.IsNullOrEmpty(ScrolledText) &&
                  !string.Equals(ScrolledText, "Item 0000", StringComparison.Ordinal),
                $"Phase 4: Scrolling ListView advances materialized window to {ScrolledText} ({ScrolledChildCount} rows)");
        }
        ListInstance.Dispose();
    }

    private static string FindFirstTextInTree(UiWidget? Widget)
    {
        if (Widget is null)
        {
            return string.Empty;
        }
        if (Widget is TextWidget TextControl)
        {
            return TextControl.Text;
        }
        for (var Index = 0; Index < Widget.Children.Count; Index++)
        {
            var Nested = FindFirstTextInTree(Widget.Children[Index]);
            if (!string.IsNullOrEmpty(Nested))
            {
                return Nested;
            }
        }
        return string.Empty;
    }

    private static void ValidateDragDropProtocol(UiThemeTokens Theme, Action<bool, string> Check)
    {
        var Host = new UiHost("test", "drag");
        Host.Theme = Theme;

        var DragSourceBehavior = new TestDragSourceBehavior();
        var DropTargetBehavior = new TestDropTargetBehavior("item");

        var SourcePanel = new PanelWidget
        {
            Id = "drag-source",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(120.0f),
                Height = UiAxisSize.Fixed(120.0f),
                OffsetX = 20.0f,
                OffsetY = 20.0f,
            },
        };
        SourcePanel.AddBehavior(DragSourceBehavior);

        var TargetPanel = new PanelWidget
        {
            Id = "drop-target",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(120.0f),
                Height = UiAxisSize.Fixed(120.0f),
                OffsetX = 200.0f,
                OffsetY = 20.0f,
            },
        };
        TargetPanel.AddBehavior(DropTargetBehavior);

        var Root = new CanvasWidget
        {
            Slot = new UiLayoutSlot { Width = UiAxisSize.Fill(), Height = UiAxisSize.Fill() },
        };
        Root.AddChild(SourcePanel);
        Root.AddChild(TargetPanel);
        Host.Root = Root;
        Host.Update(0.016f, 400.0f, 200.0f);

        Host.DispatchPointer(1, 60, 60, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(0, 62, 62, 0, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(DragSourceBehavior.DragBeginCount == 0,
            "Phase 4: Sub-threshold pointer move does not initiate UiHost drag");

        Host.DispatchPointer(0, 240, 60, 0, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(DragSourceBehavior.DragBeginCount == 1 && DropTargetBehavior.SawHover && DropTargetBehavior.CurrentlyHovered,
            "Phase 4: Pointer move past 6px starts drag and activates drop target hover");

        Host.DispatchPointer(2, 240, 60, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(DragSourceBehavior.Completed && DragSourceBehavior.CompletedAccepted &&
              string.Equals(DropTargetBehavior.DroppedData, "Sword+1", StringComparison.Ordinal),
            "Phase 4: Pointer up over compatible drop target delivers UiDragPayload");

        var CancelBehavior = new TestDragSourceBehavior();
        SourcePanel.ClearBehaviors();
        SourcePanel.AddBehavior(CancelBehavior);
        Host.DispatchPointer(1, 60, 60, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(0, 140, 160, 0, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(2, 140, 160, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(CancelBehavior.DragBeginCount == 1 && CancelBehavior.Completed && !CancelBehavior.CompletedAccepted,
            "Phase 4: Pointer up outside valid drop targets completes drag with Accepted == false");
    }

    private static void ValidateRoundedBorderAndTextureResolution(Action<bool, string> Check)
    {
        var DrawListSmallRadius = new UiCanvasDrawList();
        DrawListSmallRadius.AddRoundedRectBorder(
            new UiRect(0.0f, 0.0f, 320.0f, 224.0f),
            new UiBorderSpec(2.0f, UiColor.White),
            UiCornerRadius.All(2.0f));
        var DrawListLargeRadius = new UiCanvasDrawList();
        DrawListLargeRadius.AddRoundedRectBorder(
            new UiRect(0.0f, 0.0f, 320.0f, 224.0f),
            new UiBorderSpec(2.0f, UiColor.White),
            UiCornerRadius.All(8.0f));
        Check(DrawListSmallRadius.VertexCount > 8 &&
              DrawListSmallRadius.VertexCount == DrawListLargeRadius.VertexCount &&
              DrawListSmallRadius.IndexCount == DrawListLargeRadius.IndexCount,
            "AddRoundedRectBorder with CornerRadius <= Border.Thickness must emit matched inner/outer corner vertex rings");

        var Host = new UiHost("test", "resolve-texture");
        var ResolverInvokedWith = string.Empty;
        Host.TexturePathResolver = Uri =>
        {
            ResolverInvokedWith = Uri;
            return null;
        };
        var Resolved = Host.ResolveTexture("project://textures/sample");
        Check(string.Equals(ResolverInvokedWith, "project://textures/sample", StringComparison.Ordinal) &&
              Resolved.TextureId == 0,
            "UiHost.ResolveTexture must be publicly callable and route asset URIs through TexturePathResolver");
    }
}
