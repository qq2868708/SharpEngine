using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiCompositionAuthoringValidation
{
    [UiController("val.slot-ctrl", "Validation Slot")]
    public sealed class ValidationSlotController : UiControllerBase
    {
        [UiBindWidget("slot-btn")]
        private ButtonWidget? ActionBtn = null;

        [UiBindWidget("slot-label")]
        private TextWidget? LabelText
        {
            get;
            set;
        }

        [UiBindWidget("slot-opt", Optional = true)]
        private TextWidget? OptionalText = null;

        [UiProperty(Name = "title")]
        public string Title
        {
            get;
            set;
        } = "Slot";

        public int TickCount
        {
            get;
            private set;
        }

        public float AccumulatedTime
        {
            get;
            private set;
        }

        public int ClickCount
        {
            get;
            private set;
        }

        protected override void OnMount()
        {
            if (ActionBtn is not null)
            {
                ActionBtn.Text = Title;
                ActionBtn.Clicked += OnActionClicked;
            }
            if (LabelText is not null)
            {
                LabelText.Text = Title;
            }
        }

        protected override void OnUnmount()
        {
            if (ActionBtn is not null)
            {
                ActionBtn.Clicked -= OnActionClicked;
            }
        }

        protected override void OnTick(float DeltaSeconds)
        {
            TickCount++;
            AccumulatedTime += DeltaSeconds;
        }

        public ButtonWidget? BoundButton
        {
            get
            {
                return ActionBtn;
            }
        }

        public TextWidget? OptionalLabel
        {
            get
            {
                return OptionalText;
            }
        }

        private void OnActionClicked()
        {
            ClickCount++;
        }
    }

    [UiController("val.parent-ctrl", "Validation Parent")]
    public sealed class ValidationParentController : UiControllerBase
    {
        [UiBindWidget("parent-title")]
        public TextWidget? ParentTitle
        {
            get;
            set;
        }

        [UiBindController("slot-a")]
        public ValidationSlotController? SlotA
        {
            get;
            set;
        }

        [UiBindController("slot-b")]
        public ValidationSlotController? SlotB
        {
            get;
            set;
        }

        public bool UnmountedCalled
        {
            get;
            private set;
        }

        protected override void OnUnmount()
        {
            UnmountedCalled = true;
        }
    }

    [UiController("val.leak-ctrl", "Validation Leak Attempt")]
    public sealed class ValidationLeakController : UiControllerBase
    {
        [UiBindWidget("slot-btn")]
        private ButtonWidget? LeakedChildButton = null;

        public ButtonWidget? GetLeaked()
        {
            return LeakedChildButton;
        }
    }

    [UiBehavior("val.pulse-behavior", "Validation Pulse", "Visual")]
    public sealed class ValidationPulseBehavior : UiBehaviorBase
    {
        [UiProperty(Name = "rate")]
        public float Rate
        {
            get;
            set;
        } = 1.0f;

        public bool HoverState
        {
            get;
            private set;
        }

        public int HoverTransitions
        {
            get;
            private set;
        }

        public int TickCalls
        {
            get;
            private set;
        }

        protected override void OnHoverChanged(bool IsHovered)
        {
            HoverState = IsHovered;
            HoverTransitions++;
        }

        protected override void OnTick(float DeltaSeconds, ref bool KeepAnimating)
        {
            TickCalls++;
            if (HoverState)
            {
                KeepAnimating = true;
            }
        }
    }

    [UiBehavior("val.hold-click", "Validation Hold Click", "Interaction")]
    public sealed class ValidationHoldClickBehavior : UiBehaviorBase
    {
        private bool Down;

        protected override void OnPointerDown(float X, float Y, uint Button)
        {
            Down = true;
        }

        protected override void OnPointerUp(float X, float Y, uint Button)
        {
            Down = false;
        }

        protected override void OnTick(float DeltaSeconds, ref bool KeepAnimating)
        {
            if (Down && Owner is ButtonWidget Btn)
            {
                Btn.PerformClick();
                KeepAnimating = true;
            }
        }
    }

    private sealed class TestSlotContentViewModel : UiViewModelBase
    {
        private string DynamicTitleValue = "Initial Dynamic";

        public string Title
        {
            get;
            set;
        } = "Initial Caption";

        public string DynamicTitle
        {
            get
            {
                return DynamicTitleValue;
            }
            set
            {
                SetField(ref DynamicTitleValue, value);
            }
        }

        public bool ShowNotice
        {
            get;
            set;
        } = true;

        public IReadOnlyList<string> Items
        {
            get;
        } = ["Alpha", "Beta", "Gamma"];
    }

    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Folder = Directory.CreateDirectory(Path.Combine(Root, "UiCompositionAuthoring"));
        var EngineDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Engine"));
        var EngineAssetsDir = Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "Assets"));
        Directory.CreateDirectory(Path.Combine(EngineDir.FullName, "Content", "UI"));
        File.WriteAllText(Path.Combine(EngineDir.FullName, "engine.json"),
            "{\"schemaVersion\":2,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(EngineDir.FullName, "Content", "UI", "Default.suitheme"),
            UiThemeAsset.CreateDefault().Serialize());
        File.WriteAllText(Path.Combine(EngineDir.FullName, "Content", "UI", "Default.suistyle"),
            UiStyleAsset.Create("Default", "engine://ui/default-theme",
                new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)).Serialize());
        File.WriteAllText(Path.Combine(EngineAssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/default-theme","type":"UiTheme","path":"UI/Default.suitheme","importer":"SharpEngine.UiThemeJson"},
              {"id":"ui/default-styles","type":"UiStyle","path":"UI/Default.suistyle","importer":"SharpEngine.UiStyleJson"}
            ]}
            """);

        var ProjectDir = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Project"));
        var UiDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "UI"));
        var AssetsDir = Directory.CreateDirectory(Path.Combine(ProjectDir.FullName, "Content", "Assets"));

        var CardDoc = UiDocumentAsset.Create(
            "Card Component",
            new UiWidgetNode
            {
                Id = "card-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "card-title",
                        Type = "Text",
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["Text"] = new UiPropertyBindingData("Title", UiBindingMode.OneWay),
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "card-body",
                        Type = "Slot",
                        Props = new UiWidgetPropsData
                        {
                            SlotName = "Extra",
                        },
                    },
                ],
            },
            Parameters: [new UiParameterDefinition("Title", "string", JsonValue.Create("Default Title"))]);
        var CardPath = Path.Combine(UiDir.FullName, "Card.sui");
        File.WriteAllText(CardPath, CardDoc.Serialize());
        var CardBytes = File.ReadAllBytes(CardPath);

        var CycleDoc = UiDocumentAsset.Create(
            "Cycle",
            new UiWidgetNode
            {
                Id = "cycle-root",
                Type = "WidgetUse",
                Props = new UiWidgetPropsData
                {
                    ComponentAsset = "project://ui/cycle",
                },
            });
        File.WriteAllText(Path.Combine(UiDir.FullName, "Cycle.sui"), CycleDoc.Serialize());

        var ScreenDoc = UiDocumentAsset.Create(
            "Main Screen",
            new UiWidgetNode
            {
                Id = "screen-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "use-a",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/card",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["Title"] = "Card A",
                            },
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "use-b",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/card",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["Title"] = "Card B",
                            },
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "use-c",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/card",
                        },
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["Title"] = new UiPropertyBindingData("DynamicTitle", UiBindingMode.OneWay),
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "if-notice",
                        Type = "If",
                        Props = new UiWidgetPropsData
                        {
                            ConditionPath = "ShowNotice",
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "notice-label",
                                Type = "Text",
                                Props = new UiWidgetPropsData
                                {
                                    Text = "Notice Active",
                                },
                            },
                        ],
                    },
                    new UiWidgetNode
                    {
                        Id = "repeat-items",
                        Type = "Repeat",
                        Props = new UiWidgetPropsData
                        {
                            ItemsPath = "Items",
                        },
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "item-label",
                                Type = "Text",
                                Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                                {
                                    ["Text"] = new UiPropertyBindingData("$item", UiBindingMode.OneWay),
                                },
                            },
                        ],
                    },
                ],
            });
        var ScreenPath = Path.Combine(UiDir.FullName, "Screen.sui");
        File.WriteAllText(ScreenPath, ScreenDoc.Serialize());
        File.WriteAllText(Path.Combine(ProjectDir.FullName, "Comp.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/card","type":"UiDocument","path":"UI/Card.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/cycle","type":"UiDocument","path":"UI/Cycle.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/screen","type":"UiDocument","path":"UI/Screen.sui","importer":"SharpEngine.UiDocumentJson"}
            ]}
            """);

        var Assets = AssetRegistry.Load(EngineDir.FullName, ProjectDir.FullName);
        var Instantiator = new UiScreenInstantiator(Assets);
        var Vm = new TestSlotContentViewModel();
        var Parts = new Dictionary<string, UiWidget>(StringComparer.Ordinal)
        {
            ["Extra"] = new TextWidget
            {
                Id = "extra-slot-child",
                Text = "Slotted!",
            },
        };

        using var Instance = Instantiator.Instantiate(ScreenDoc, Vm, WidgetSlots: Parts);
        Instance.Session.RefreshAll();

        var Texts = CollectTexts(Instance.Root);
        Check(Texts.Contains("Card A") && Texts.Contains("Card B") && Texts.Contains("Initial Dynamic"),
            "Encapsulated WidgetUse nodes instantiate independent component trees with isolated parameter overrides and initial dynamic parameter bindings");
        Vm.DynamicTitle = "Updated Card C";
        Instance.Session.FlushDirty();
        var UpdatedTexts = CollectTexts(Instance.Root);
        Check(UpdatedTexts.Contains("Card A") && UpdatedTexts.Contains("Card B") && UpdatedTexts.Contains("Updated Card C"),
            "Dynamic parameter bindings on WidgetUse update inner sub-UI widgets when ViewModel raises PropertyChanged");
        Check(Texts.Contains("Notice Active") && Texts.Contains("Alpha") && Texts.Contains("Beta") && Texts.Contains("Gamma"),
            "If and Repeat composition nodes conditionally show children and instantiate one item tree per item");
        Check(File.ReadAllBytes(CardPath).SequenceEqual(CardBytes),
            "Instantiating reusable WidgetUse components never mutates the shared component asset file");

        using var CycleInstance = Instantiator.Instantiate(CycleDoc);
        Check(CycleInstance.Diagnostics.Any(D => D.Code == "SEUI_WIDGET_CYCLE"),
            "Cyclic WidgetUse references are detected and reported without infinite recursion");

        RunControllerAndBehaviorValidation(EngineDir.FullName, Folder.FullName, Check);
    }

    private static void RunControllerAndBehaviorValidation(string EngineDir, string RootDir, Action<bool, string> Check)
    {
        UiControllerRegistry.RegisterAssembly(typeof(UiCompositionAuthoringValidation).Assembly);
        UiBehaviorRegistry.RegisterAssembly(typeof(UiCompositionAuthoringValidation).Assembly);

        var SubDir = Directory.CreateDirectory(Path.Combine(RootDir, "RouteA"));
        var UiDir = Directory.CreateDirectory(Path.Combine(SubDir.FullName, "Content", "UI"));
        var AssetsDir = Directory.CreateDirectory(Path.Combine(SubDir.FullName, "Content", "Assets"));

        var SlotDoc = UiDocumentAsset.Create(
            "Slot",
            new UiWidgetNode
            {
                Id = "slot-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "slot-label",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Initial",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "slot-btn",
                        Type = "Button",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Cast",
                        },
                        Behaviors =
                        [
                            new UiBehaviorAttachmentData("val.hold-click"),
                        ],
                    },
                ],
            },
            Controller: "val.slot-ctrl");
        var SlotJson = SlotDoc.Serialize();
        var ReparsedSlot = UiDocumentAsset.Parse(SlotJson);
        Check(string.Equals(ReparsedSlot.Controller, "val.slot-ctrl", StringComparison.Ordinal) &&
            string.Equals(ReparsedSlot.WithoutDesignSamples().Controller, "val.slot-ctrl", StringComparison.Ordinal) &&
            ReparsedSlot.Root.Children[1].Behaviors.Count == 1 &&
            ReparsedSlot.Root.Children[1].Behaviors[0].TypeId == "val.hold-click",
            "UiDocumentAsset v2 round-trips root controller and node behaviors and preserves controller on WithoutDesignSamples");
        File.WriteAllText(Path.Combine(UiDir.FullName, "Slot.sui"), SlotJson);

        var HudDoc = UiDocumentAsset.Create(
            "Hud",
            new UiWidgetNode
            {
                Id = "hud-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "parent-title",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Parent",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "hover-panel",
                        Type = "Panel",
                        Slot = new UiWidgetSlotData
                        {
                            WidthMode = "Fixed",
                            Width = 240.0f,
                            HeightMode = "Fixed",
                            Height = 140.0f,
                        },
                        Behaviors =
                        [
                            new UiBehaviorAttachmentData(
                                "val.pulse-behavior",
                                new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    ["rate"] = "2.5",
                                }),
                        ],
                        Children =
                        [
                            new UiWidgetNode
                            {
                                Id = "hover-stack",
                                Type = "VerticalStack",
                                Children =
                                [
                                    new UiWidgetNode
                                    {
                                        Id = "slot-a",
                                        Type = "WidgetUse",
                                        Props = new UiWidgetPropsData
                                        {
                                            ComponentAsset = "project://ui/slot",
                                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                                            {
                                                ["title"] = "Fireball",
                                            },
                                        },
                                    },
                                    new UiWidgetNode
                                    {
                                        Id = "slot-b",
                                        Type = "WidgetUse",
                                        Props = new UiWidgetPropsData
                                        {
                                            ComponentAsset = "project://ui/slot",
                                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                                            {
                                                ["title"] = "Dash",
                                            },
                                        },
                                    },
                                ],
                            },
                        ],
                    },
                ],
            },
            Controller: "val.parent-ctrl");
        File.WriteAllText(Path.Combine(UiDir.FullName, "Hud.sui"), HudDoc.Serialize());
        File.WriteAllText(Path.Combine(SubDir.FullName, "CompCtrl.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/slot","type":"UiDocument","path":"UI/Slot.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"ui/hud","type":"UiDocument","path":"UI/Hud.sui","importer":"SharpEngine.UiDocumentJson"}
            ]}
            """);

        var Assets = AssetRegistry.Load(EngineDir, SubDir.FullName);
        var Instantiator = new UiScreenInstantiator(Assets);
        var Instance = Instantiator.Instantiate(HudDoc);
        Check(Instance.Diagnostics.Count == 0, "Controller and Behavior instantiation produces zero diagnostics when valid");

        var ParentCtrl = Instance.GetController<ValidationParentController>();
        Check(ParentCtrl is not null &&
            ParentCtrl.IsMounted &&
            ParentCtrl.ParentTitle is not null &&
            ParentCtrl.SlotA is not null &&
            ParentCtrl.SlotB is not null &&
            !ReferenceEquals(ParentCtrl.SlotA, ParentCtrl.SlotB),
            "Parent UiController binds local widgets via [UiBindWidget] and two isolated child controllers via [UiBindController]");
        Check(ParentCtrl!.SlotA!.BoundButton?.Text == "Fireball" &&
            ParentCtrl.SlotB!.BoundButton?.Text == "Dash" &&
            ParentCtrl.SlotA.OptionalLabel is null,
            "WidgetUse ParameterOverrides populate child controller [UiProperty] before OnMount and tolerate Optional slots");

        var Host = new UiHost("validation", "route-a");
        Host.Root = Instance.Root;
        Host.Update(0.016f, 600.0f, 400.0f);

        Instance.Tick(0.25f);
        Check(ParentCtrl.SlotA.TickCount == 1 && ParentCtrl.SlotB!.TickCount == 1 &&
            MathF.Abs(ParentCtrl.SlotA.AccumulatedTime - 0.25f) < 0.001f,
            "UiScreenInstance.Tick drives OnTick per mounted child UiController instance");

        var HoverPanel = Host.FindById("hover-panel");
        var PulseBehavior = HoverPanel?.Behaviors.OfType<ValidationPulseBehavior>().FirstOrDefault();
        Check(PulseBehavior is not null && PulseBehavior.IsAttached && MathF.Abs(PulseBehavior.Rate - 2.5f) < 0.001f,
            "UiBehavior attaches to its owning UiWidget with [UiProperty] parameters applied");

        var SlotButtonA = ParentCtrl.SlotA.BoundButton!;
        var CenterX = (int)MathF.Round(SlotButtonA.ArrangedBounds.X + SlotButtonA.ArrangedBounds.Width * 0.5f);
        var CenterY = (int)MathF.Round(SlotButtonA.ArrangedBounds.Y + SlotButtonA.ArrangedBounds.Height * 0.5f);
        Host.DispatchPointer(0, CenterX, CenterY, 0, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(PulseBehavior!.HoverState && PulseBehavior.HoverTransitions == 1,
            "UiHost notifies ancestor panel UiBehavior hover transitions even when hovering a child widget");

        Host.DispatchPointer(1, CenterX, CenterY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.Update(0.05f, 600.0f, 400.0f);
        Host.DispatchPointer(2, CenterX, CenterY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        var CountAfterUp = ParentCtrl.SlotA.ClickCount;
        Host.Update(0.05f, 600.0f, 400.0f);
        Check(CountAfterUp >= 2 && ParentCtrl.SlotA.ClickCount == CountAfterUp,
            "HoldClick UiBehavior calls ButtonWidget.PerformClick during tick and stops cleanly on pointer up");

        Instance.Dispose();
        Check(!ParentCtrl.IsMounted && ParentCtrl.UnmountedCalled && !ParentCtrl.SlotA.IsMounted,
            "Disposing UiScreenInstance unmounts all controllers bottom-up");

        var LeakDoc = UiDocumentAsset.Create(
            "LeakAttempt",
            new UiWidgetNode
            {
                Id = "leak-root",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "slot-child",
                        Type = "WidgetUse",
                        Props = new UiWidgetPropsData
                        {
                            ComponentAsset = "project://ui/slot",
                        },
                    },
                ],
            },
            Controller: "val.leak-ctrl");
        using var LeakInstance = Instantiator.Instantiate(LeakDoc);
        Check(LeakInstance.Diagnostics.Any(D => D.Code == "SEUI_BIND_WIDGET_MISSING") &&
            LeakInstance.GetController<ValidationLeakController>()?.GetLeaked() is null,
            "Parent UiController [UiBindWidget] cannot penetrate a child WidgetUse's private internal widget tree");
    }

    internal static void RunEditorIntegration(EditorRuntime Runtime, string RootDir, Action<bool, string> Check)
    {
        UiControllerRegistry.RegisterAssembly(typeof(UiCompositionAuthoringValidation).Assembly);
        UiBehaviorRegistry.RegisterAssembly(typeof(UiCompositionAuthoringValidation).Assembly);

        var DocPath = Path.Combine(RootDir, "Content", "UI", "ControllerEditorProbe.sui");
        Directory.CreateDirectory(Path.GetDirectoryName(DocPath)!);
        var InitialDoc = UiDocumentAsset.Create(
            "Probe",
            new UiWidgetNode
            {
                Id = "probe-root",
                Type = "VerticalStack",
            });
        File.WriteAllText(DocPath, InitialDoc.Serialize());

        var Descriptor = new AssetDescriptor
        {
            Id = "project://ui/controller-probe",
            Type = UiDocumentAsset.AssetType,
            Name = "Controller Probe",
            RelativePath = "UI/ControllerEditorProbe.sui",
            Source = AssetSource.Project,
        };
        var OpenContext = new EditorAssetOpenContext(Runtime, Descriptor, DocPath, "ui-editor", "ui-route-a-probe");
        using var Editor = new UiAssetEditorInstance(OpenContext);

        Check(Editor.TryHandleAction("editor.ui-doc:controller:val.slot-ctrl"),
            "UI Editor assigns a UI Controller to the open .sui document");
        var InspectorHost = Editor.GetPaneUiHost("inspector");
        Check(InspectorHost?.FindById("uiDocSyncControllerSlots") is not null,
            "UI Editor Inspector exposes Create Missing Bound Widgets action when required slots are absent");
        Check(Editor.TryHandleAction("editor.ui-doc:syncControllerSlots"),
            "Create Missing Bound Widgets action creates missing [UiBindWidget] nodes automatically");

        var SourceHost = Editor.GetPaneUiHost("source");
        var SourceHasSlotBtn = SourceHost?.Root is not null &&
            CollectTexts(SourceHost.Root).Any(Text => Text.Contains("slot-btn", StringComparison.Ordinal));
        var ElementsHost = Editor.GetPaneUiHost("elements");
        var WidgetTree = ElementsHost?.FindById("uiWidgetTree") as TreeViewWidget;
        Check(SourceHasSlotBtn &&
            WidgetTree is not null &&
            WidgetTree.Rows.Any(Row =>
                Row.Detail.Contains("[C# Bound]", StringComparison.Ordinal) &&
                Row.Detail.Contains("#slot-btn", StringComparison.Ordinal)) &&
            WidgetTree.Rows.Any(Row =>
                Row.Detail.Contains("[C# Bound]", StringComparison.Ordinal) &&
                Row.Detail.Contains("#slot-label", StringComparison.Ordinal)),
            "Widget Tree annotates nodes referenced by UiController [UiBindWidget] with [C# Bound]");

        Check(Editor.TryHandleAction("editor.ui-behavior:add:val.pulse-behavior") &&
            Editor.TryHandleAction("editor.ui-behavior:prop:val.pulse-behavior:rate:3.25"),
            "UI Editor Inspector adds UiBehavior components and edits their [UiProperty] parameters");
        var AfterElementsHost = Editor.GetPaneUiHost("elements");
        var AfterWidgetTree = AfterElementsHost?.FindById("uiWidgetTree") as TreeViewWidget;
        Check(AfterWidgetTree is not null &&
            AfterWidgetTree.Rows.Any(Row => Row.Detail.Contains("[1 Behavior]", StringComparison.Ordinal)),
            "Widget Tree reflects attached behavior count after adding a UiBehavior");
        Check(Editor.TryHandleAction("editor.ui-behavior:remove:val.pulse-behavior"),
            "UI Editor Inspector removes attached UiBehavior cleanly");
    }

    private static List<string> CollectTexts(UiWidget Root)
    {
        var Result = new List<string>();
        Collect(Root, Result);
        return Result;
    }

    private static void Collect(UiWidget Node, List<string> Output)
    {
        if (Node is TextWidget Text && Node.Visible)
        {
            Output.Add(Text.Text);
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            Collect(Node.Children[Index], Output);
        }
    }
}
