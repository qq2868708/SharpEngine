using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiControlsValidation
{
    internal static void Run(string Root, Action<bool, string> Check, string EngineRoot)
    {
        var Theme = UiThemeAsset.CreateDefault("Controls Theme").ToThemeTokens();
        var StylePresetMap = new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
        {
            ["btn.primary"] = new UiStylePresetData
            {
                TargetKind = "Button",
                Normal = new UiStyleStateData
                {
                    Background = "accent.primary",
                    TextColor = "#ffffff",
                },
                Hovered = new UiStyleStateData
                {
                    Background = "accent.hover",
                    TextColor = "#ffffff",
                },
                Pressed = new UiStyleStateData
                {
                    Background = "accent.pressed",
                    TextColor = "#ffffff",
                },
                Disabled = new UiStyleStateData
                {
                    Background = "bg.disabled",
                    TextColor = "text.muted",
                },
                CornerRadius = "md",
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };
        var CompiledStyle = UiStyleAsset.Create("Controls Style", "engine://ui/default-theme", StylePresetMap);

        var RootNode = new UiWidgetNode
        {
            Id = "controls-root",
            Type = "VerticalStack",
            Slot = new UiWidgetSlotData
            {
                WidthMode = "Fill",
                HeightMode = "Fill",
            },
            Props = new UiWidgetPropsData
            {
                Gap = 8.0f,
                Padding = UiThickness.All(12.0f),
            },
            Children =
            [
                new UiWidgetNode
                {
                    Id = "panel-box",
                    Type = "Panel",
                    Children =
                    [
                        new UiWidgetNode
                        {
                            Id = "title-text",
                            Type = "Text",
                            Props = new UiWidgetPropsData
                            {
                                Text = "Controls Suite",
                            },
                        },
                    ],
                },
                new UiWidgetNode
                {
                    Id = "action-btn",
                    Type = "Button",
                    StyleId = "btn.primary",
                    Props = new UiWidgetPropsData
                    {
                        Text = "Confirm",
                    },
                },
                new UiWidgetNode
                {
                    Id = "name-input",
                    Type = "TextInput",
                    Props = new UiWidgetPropsData
                    {
                        Placeholder = "Enter name",
                    },
                },
                new UiWidgetNode
                {
                    Id = "amount-input",
                    Type = "NumberInput",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 100.0,
                        Step = 5.0,
                        Value = 25.0,
                    },
                },
                new UiWidgetNode
                {
                    Id = "toggle-check",
                    Type = "CheckBox",
                    Props = new UiWidgetPropsData
                    {
                        Text = "Enabled",
                        Checked = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "quality-select",
                    Type = "Select",
                    Props = new UiWidgetPropsData
                    {
                        Options =
                        [
                            new UiSelectOption("low", "Low"),
                            new UiSelectOption("high", "High"),
                        ],
                    },
                },
                new UiWidgetNode
                {
                    Id = "volume-slider",
                    Type = "Slider",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 1.0,
                        Value = 0.5,
                    },
                },
                new UiWidgetNode
                {
                    Id = "load-progress",
                    Type = "ProgressBar",
                    Props = new UiWidgetPropsData
                    {
                        Min = 0.0,
                        Max = 100.0,
                        Value = 40.0,
                        ShowPercentage = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "tint-picker",
                    Type = "ColorPicker",
                    Props = new UiWidgetPropsData
                    {
                        AllowAlpha = true,
                    },
                },
                new UiWidgetNode
                {
                    Id = "tree-view",
                    Type = "TreeView",
                },
            ],
        };

        var Doc = UiDocumentAsset.Create("All Controls", RootNode, new UiSize(800.0f, 600.0f));
        var RoundTripped = UiDocumentAsset.Parse(Doc.Serialize());
        Check(RoundTripped.Root.Children.Count == 10,
            "All semantic retained UI controls serialize and parse in UiDocumentAsset v2");

        var Host = new UiHost("controls-validation", "main");
        Host.Theme = Theme;

        var ProjectFolder = Directory.CreateDirectory(Path.Combine(Root, "UiControlsValidation", "Content", "Assets"));
        File.WriteAllText(Path.Combine(Root, "UiControlsValidation", "Controls.sharpproject"),
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(ProjectFolder.FullName, "assets.json"),
            "{\"schemaVersion\":2,\"assets\":[]}");

        var Assets = AssetRegistry.LoadFromManifests(
            Path.Combine(EngineRoot, "engine.json"),
            Path.Combine(Root, "UiControlsValidation", "Controls.sharpproject"));

        var Instantiator = new UiScreenInstantiator(Assets);
        using var Instance = Instantiator.Instantiate(RoundTripped);
        Host.Theme = Instance.Theme;
        Host.Root = Instance.Root;
        Host.Update(0.016f, 800.0f, 600.0f);

        var HostJson = Host.DescribeHostJson();
        var ActionButton = Host.FindById("action-btn") as ButtonWidget;
        Check(HostJson.Contains("\"controls-root\"", StringComparison.Ordinal) &&
            HostJson.Contains("\"Confirm\"", StringComparison.Ordinal) &&
            ActionButton is not null &&
            ActionButton.ArrangedBounds.Width > 0.0f,
            "Retained UI controls measure, arrange, and publish retained host state");

        var Clicked = 0;
        Check(ActionButton is not null, "Instantiated tree exposes controls by stable node ID");
        ActionButton!.Clicked += () => Clicked++;

        var BtnX = (int)(ActionButton.ArrangedBounds.X + ActionButton.ArrangedBounds.Width * 0.5f);
        var BtnY = (int)(ActionButton.ArrangedBounds.Y + ActionButton.ArrangedBounds.Height * 0.5f);
        Host.DispatchPointer(0, BtnX, BtnY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(1, BtnX, BtnY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(2, BtnX, BtnY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(Clicked == 1, "Pointer down/up inside button hit-test bounds dispatches Click");

        var UncheckedToggled = false;
        var CheckBox = Host.FindById("toggle-check") as CheckBoxWidget;
        Check(CheckBox is not null && CheckBox.Checked, "CheckBox preserves initial checked state");
        CheckBox!.CheckedChanged += _ => UncheckedToggled = true;
        var CbX = (int)(CheckBox.ArrangedBounds.X + 8.0f);
        var CbY = (int)(CheckBox.ArrangedBounds.Y + CheckBox.ArrangedBounds.Height * 0.5f);
        Host.DispatchPointer(1, CbX, CbY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Host.DispatchPointer(2, CbX, CbY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
        Check(UncheckedToggled && !CheckBox.Checked, "CheckBox pointer click toggles checked state");

        var RejectedInvalidRange = false;
        try
        {
            UiDocumentAsset.Create("BadSlider", new UiWidgetNode
            {
                Id = "bad",
                Type = "Slider",
                Props = new UiWidgetPropsData
                {
                    Min = 10.0,
                    Max = 1.0,
                },
            });
        }
        catch (InvalidDataException)
        {
            RejectedInvalidRange = true;
        }
        Check(RejectedInvalidRange, "Invalid numeric bounds (Min > Max) are rejected at UiDocumentAsset validation");
        Check(CompiledStyle.Styles["btn.primary"].TargetKind == "Button",
            "UiStyleAsset preserves strongly-typed preset target kinds without CSS selectors");

        UiCustomWidgetRegistry.RegisterAssembly(typeof(UiControlsValidation).Assembly);
        var CustomDoc = UiDocumentAsset.Create(
            "Custom Control Doc",
            new UiWidgetNode
            {
                Id = "custom-root",
                Type = "VerticalStack",
                Slot = new UiWidgetSlotData
                {
                    WidthMode = "Fixed",
                    Width = 300.0f,
                    HeightMode = "Auto",
                },
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "master-knob",
                        Type = "CustomWidget",
                        Props = new UiWidgetPropsData
                        {
                            CustomWidgetType = "validation.knob",
                            ParameterOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["caption"] = "Master",
                            },
                        },
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["gain"] = new UiPropertyBindingData("gain", UiBindingMode.TwoWay),
                        },
                        Command = new UiCommandBindingData("adjustKnob", "step"),
                    },
                ],
            },
            new UiSize(640.0f, 360.0f));

        var KnobVm = new KnobValidationViewModel
        {
            Gain = 0.75,
        };
        using var CustomInstance = Instantiator.Instantiate(
            CustomDoc,
            ViewModel: KnobVm);
        Host.Root = CustomInstance.Root;
        Host.Update(0.016f, 640.0f, 360.0f);

        var Knob = Host.FindById("master-knob") as ValidationKnobWidget;
        Check(Knob is not null &&
            string.Equals(Knob.Caption, "Master", StringComparison.Ordinal) &&
            MathF.Abs((float)Knob.Gain - 0.75f) < 0.001f &&
            Knob.ArrangedBounds.Width > 0.0f &&
            Knob.ArrangedBounds.Height > 0.0f,
            "CustomWidget [UiWidget] applies ParameterOverrides, OneWay [UiProperty] binding, and custom measurement");

        Knob?.SetGainFromUser(0.4);
        Check(MathF.Abs((float)KnobVm.Gain - 0.4f) < 0.001f,
            "CustomWidget implementing INotifyUiChanged pushes TwoWay [UiProperty] changes back to the ViewModel");

        Knob?.FireCommand("knob-step");
        Check(KnobVm.CommandCount == 1 &&
            string.Equals(KnobVm.LastCommandParam, "knob-step", StringComparison.Ordinal),
            "CustomWidget implementing IUiCommandWidget invokes [UiCommand] bindings on the ViewModel");

        var KnobCaptureWorked = false;
        if (Knob is not null)
        {
            var KnobX = (int)(Knob.ArrangedBounds.X + Knob.ArrangedBounds.Width * 0.5f);
            var KnobY = (int)(Knob.ArrangedBounds.Y + Knob.ArrangedBounds.Height * 0.5f);
            Host.DispatchPointer(1, KnobX, KnobY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            Host.DispatchPointer(0, KnobX + 200, KnobY + 200, 0, 1, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            Host.DispatchPointer(2, KnobX + 200, KnobY + 200, 1, 0, 0, 0.0f, 0.0f, string.Empty, out _, out _);
            KnobCaptureWorked = Knob.WasCaptureExercised && !Knob.IsCapturing;
        }
        Check(KnobCaptureWorked,
            "CustomWidget subclasses can use protected CapturePointer and ReleasePointerCapture across pointer drags");
    }

    [UiWidget("validation.knob", "Validation Knob", "Audio")]
    private sealed class ValidationKnobWidget : UiWidget, INotifyUiChanged, IUiCommandWidget
    {
        private double GainValue;

        public ValidationKnobWidget() : base("CustomWidget", "slider")
        {
            Interactive = true;
        }

        public event Action<string>? PropertyChanged;
        public event Action<object?>? CommandTriggered;

        public bool IsCapturing
        {
            get;
            private set;
        }

        public bool WasCaptureExercised
        {
            get;
            private set;
        }

        [UiProperty]
        public double Gain
        {
            get
            {
                return GainValue;
            }
            set
            {
                if (Math.Abs(GainValue - value) > 0.0001)
                {
                    GainValue = value;
                    InvalidatePaint();
                }
            }
        }

        [UiProperty]
        public string Caption
        {
            get;
            set;
        } = string.Empty;

        public void SetGainFromUser(double NextGain)
        {
            GainValue = NextGain;
            PropertyChanged?.Invoke(nameof(Gain));
        }

        public void FireCommand(object? Parameter)
        {
            CommandTriggered?.Invoke(Parameter);
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            return new UiSize(120.0f, 44.0f);
        }

        protected internal override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            IsCapturing = true;
            WasCaptureExercised = false;
            CapturePointer();
            return true;
        }

        protected internal override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
        {
            if (!IsCapturing)
            {
                return false;
            }
            WasCaptureExercised = true;
            return true;
        }

        protected internal override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            if (!IsCapturing)
            {
                return false;
            }
            IsCapturing = false;
            ReleasePointerCapture();
            return true;
        }
    }

    private sealed class KnobValidationViewModel : UiViewModelBase
    {
        private double GainValue;

        [UiProperty]
        public double Gain
        {
            get
            {
                return GainValue;
            }
            set
            {
                SetField(ref GainValue, value);
            }
        }

        public int CommandCount
        {
            get;
            private set;
        }

        public string? LastCommandParam
        {
            get;
            private set;
        }

        [UiCommand("adjustKnob")]
        public void AdjustKnob(string? Parameter)
        {
            CommandCount++;
            LastCommandParam = Parameter;
        }
    }
}
