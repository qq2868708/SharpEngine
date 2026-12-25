using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class UiAssetEditorInstance
{
    private const string DesignViewportElementId = "ui-editorCanvas-design";

    private static readonly UiInteractiveStyle DesignToolbarButtonStyle = new()
    {
        StyleId = "ui-editor.toolbar-button",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(46, 52, 62, 255)),
            BorderColor = new UiColor(64, 73, 86, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(58, 66, 80, 255)),
            BorderColor = new UiColor(92, 110, 134, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 46, 56, 255)),
            BorderColor = new UiColor(92, 110, 134, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(7.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle DesignToolbarSelectedButtonStyle = new()
    {
        StyleId = "ui-editor.toolbar-button-selected",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(48, 86, 126, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(58, 104, 152, 255)),
            BorderColor = new UiColor(102, 168, 255, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(38, 70, 104, 255)),
            BorderColor = new UiColor(102, 168, 255, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(7.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle DesignCompactInputStyle = new()
    {
        StyleId = "ui-editor.toolbar-input",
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
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(5.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private enum DragOperationKind
    {
        None,
        Pan,
        Move,
        ResizeSE,
    }

    private sealed class UiDesignPaneRootWidget : UiWidget
    {
        private readonly VerticalStackWidget LayoutStack;

        public UiDesignPaneRootWidget() : base("VerticalStack", "group")
        {
            LayoutStack = new VerticalStackWidget
            {
                Gap = 0.0f,
                Padding = UiThickness.Zero,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                },
            };
            AddChild(LayoutStack);
        }

        public VerticalStackWidget ContentStack
        {
            get
            {
                return LayoutStack;
            }
        }

        public UiArtboardViewportWidget? Artboard
        {
            get;
            set;
        }

        public bool RouteHitTestToArtboardOnly
        {
            get;
            set;
        }

        public override UiWidget? HitTest(float X, float Y)
        {
            if (RouteHitTestToArtboardOnly)
            {
                return Artboard?.HitTestScreenLogical(X, Y);
            }
            return base.HitTest(X, Y);
        }
    }

    private sealed class UiArtboardViewportWidget : UiWidget
    {
        private UiWidget? ScreenRootValue;

        public UiArtboardViewportWidget() : base("ArtboardViewport", "group")
        {
            Interactive = true;
        }

        internal UiWidget? ScreenRoot
        {
            get
            {
                return ScreenRootValue;
            }
        }

        internal float PreviewWidth
        {
            get;
            set;
        } = 1280.0f;

        internal float PreviewHeight
        {
            get;
            set;
        } = 720.0f;

        internal float ReferenceWidth
        {
            get;
            set;
        } = 1280.0f;

        internal float ReferenceHeight
        {
            get;
            set;
        } = 720.0f;

        internal bool AutoFit
        {
            get;
            set;
        } = true;

        internal float Zoom
        {
            get;
            set;
        } = 1.0f;

        internal float PanX
        {
            get;
            set;
        } = 24.0f;

        internal float PanY
        {
            get;
            set;
        } = 24.0f;

        internal float PanOffsetX
        {
            get;
            set;
        }

        internal float PanOffsetY
        {
            get;
            set;
        }

        internal UiRect ArtboardRect
        {
            get;
            private set;
        }

        internal float DpiScale
        {
            get;
            private set;
        } = 1.0f;

        internal float FitScale
        {
            get;
            private set;
        } = 1.0f;

        internal float EffectiveZoom
        {
            get;
            private set;
        } = 1.0f;

        internal float VisualScale
        {
            get;
            private set;
        } = 1.0f;

        internal float LogicalWidth
        {
            get;
            private set;
        } = 1280.0f;

        internal float LogicalHeight
        {
            get;
            private set;
        } = 720.0f;

        internal Action<UiCanvasDrawList>? PaintOverlay
        {
            get;
            set;
        }

        internal void SetScreenRoot(UiWidget? NextRoot)
        {
            ClearChildren();
            ScreenRootValue = NextRoot;
            if (NextRoot is not null)
            {
                AddChild(NextRoot);
            }
        }

        internal UiRect LogicalToScreen(UiRect Logical)
        {
            return new UiRect(
                ArtboardRect.X + Logical.X * VisualScale,
                ArtboardRect.Y + Logical.Y * VisualScale,
                Logical.Width * VisualScale,
                Logical.Height * VisualScale);
        }

        internal (float X, float Y) ScreenToLogical(float ScreenX, float ScreenY)
        {
            var Scale = MathF.Max(0.01f, VisualScale);
            return ((ScreenX - ArtboardRect.X) / Scale, (ScreenY - ArtboardRect.Y) / Scale);
        }

        internal UiWidget? HitTestScreenLogical(float LogicalX, float LogicalY)
        {
            if (!Visible)
            {
                return null;
            }
            if (ScreenRootValue is not null)
            {
                var Hit = ScreenRootValue.HitTest(LogicalX, LogicalY);
                if (Hit is not null)
                {
                    return Hit;
                }
            }
            return this;
        }

        private void ComputeLogicalMetrics()
        {
            var SafePrevW = MathF.Max(100.0f, PreviewWidth);
            var SafePrevH = MathF.Max(100.0f, PreviewHeight);
            var SafeRefW = MathF.Max(1.0f, ReferenceWidth);
            var SafeRefH = MathF.Max(1.0f, ReferenceHeight);

            DpiScale = Math.Clamp(MathF.Min(SafePrevW / SafeRefW, SafePrevH / SafeRefH), 0.05f, 16.0f);
            LogicalWidth = SafePrevW / DpiScale;
            LogicalHeight = SafePrevH / DpiScale;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            ComputeLogicalMetrics();
            if (ScreenRootValue is not null)
            {
                ScreenRootValue.Measure(new UiSize(LogicalWidth, LogicalHeight));
            }
            return Available;
        }

        protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
        {
            ComputeLogicalMetrics();

            var SafePrevW = MathF.Max(100.0f, PreviewWidth);
            var SafePrevH = MathF.Max(100.0f, PreviewHeight);

            if (AutoFit)
            {
                var AvailW = MathF.Max(40.0f, Bounds.Width - 36.0f);
                var AvailH = MathF.Max(40.0f, Bounds.Height - 36.0f);
                FitScale = Math.Clamp(MathF.Min(AvailW / SafePrevW, AvailH / SafePrevH), 0.05f, 8.0f);
            }
            else
            {
                FitScale = 1.0f;
            }

            EffectiveZoom = Math.Clamp(FitScale * Zoom, 0.05f, 8.0f);
            VisualScale = MathF.Max(0.01f, EffectiveZoom * DpiScale);

            var ArtW = SafePrevW * EffectiveZoom;
            var ArtH = SafePrevH * EffectiveZoom;
            var ArtX = AutoFit
                ? MathF.Round((Bounds.Width - ArtW) * 0.5f + PanOffsetX)
                : MathF.Round(PanX);
            var ArtY = AutoFit
                ? MathF.Round((Bounds.Height - ArtH) * 0.5f + PanOffsetY)
                : MathF.Round(PanY);
            ArtboardRect = new UiRect(Bounds.X + ArtX, Bounds.Y + ArtY, ArtW, ArtH);

            if (ScreenRootValue is not null)
            {
                ScreenRootValue.Measure(new UiSize(LogicalWidth, LogicalHeight));
                var LogicalRect = new UiRect(0.0f, 0.0f, LogicalWidth, LogicalHeight);
                ScreenRootValue.Arrange(LogicalRect, LogicalRect);
            }
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            DrawList.AddRectFilled(ArrangedBounds, new UiColor(13, 17, 23, 255));
            DrawList.AddRectFilled(ArtboardRect, new UiColor(16, 20, 27, 255));
        }

        protected override void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
        {
            var ClippedArtboard = ArtboardRect.Intersect(CurrentClip);
            if (ScreenRootValue is not null && ClippedArtboard.Width > 0.0f && ClippedArtboard.Height > 0.0f)
            {
                DrawList.PushClip(ClippedArtboard);
                DrawList.PushTransform(ArtboardRect.X, ArtboardRect.Y, VisualScale);
                var LogicalRect = new UiRect(0.0f, 0.0f, LogicalWidth, LogicalHeight);
                ScreenRootValue.PaintTree(DrawList, LogicalRect);
                DrawList.PopTransform();
                DrawList.PopClip();
            }

            DrawList.AddRoundedRectBorder(
                ArtboardRect,
                new UiBorderSpec(1.0f, new UiColor(58, 75, 99, 255)),
                UiCornerRadius.Zero);

            PaintOverlay?.Invoke(DrawList);
        }

        public override UiWidget? HitTest(float X, float Y)
        {
            if (!Visible || !HitTestVisible || !ClipBounds.Contains(X, Y))
            {
                return null;
            }
            return this;
        }
    }

    private DragOperationKind ActiveDrag = DragOperationKind.None;
    private float DragStartX;
    private float DragStartY;
    private float DragStartPanX;
    private float DragStartPanY;
    private UiWidgetSlotData DragStartSlot = UiWidgetSlotData.Default;
    private string DragParentType = string.Empty;
    private float DragInitialWidth;
    private float DragInitialHeight;
    private string DragBaselineSource = string.Empty;
    private UiDesignPaneRootWidget? DesignPaneRoot;
    private HorizontalStackWidget? TopToolbarRow;
    private HorizontalStackWidget? PreviewBarRow;
    private UiArtboardViewportWidget? ArtboardViewport;
    private TextWidget? FooterTextWidget;
    private string LastDesignChromeSignature = string.Empty;
    private bool PointerCapturedByChrome;

    private string BuildDesignViewportMarkup()
    {
        SyncDesignChromeIfNeeded(false);
        return "<div class=\"viewport3d\"><viewport id=\"" +
            DesignViewportElementId +
            "\" data-native-ui-canvas=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
            "\" tabindex=\"0\" /></div>";
    }

    private void EnsureDesignChromeInitialized()
    {
        if (DesignPaneRoot is not null && ArtboardViewport is not null)
        {
            if (!ReferenceEquals(CanvasHost.Root, DesignPaneRoot))
            {
                CanvasHost.Root = DesignPaneRoot;
            }
            return;
        }

        var Root = new UiDesignPaneRootWidget
        {
            Id = "uiDesignPaneRoot",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var ToolbarPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(34.0f),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                Padding = UiThickness.Symmetric(6.0f, 4.0f),
            },
        };
        var ToolbarRow = new HorizontalStackWidget
        {
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ToolbarPanel.AddChild(ToolbarRow);

        var PreviewPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(32.0f),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                Padding = UiThickness.Symmetric(6.0f, 3.0f),
            },
        };
        var PreviewRow = new HorizontalStackWidget
        {
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        PreviewPanel.AddChild(PreviewRow);

        var Viewport = new UiArtboardViewportWidget
        {
            Id = "uiEditorDesignCanvas",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                Padding = UiThickness.Symmetric(8.0f, 2.0f),
            },
        };
        var FooterText = new TextWidget
        {
            Id = "uiDesignFooterText",
            Text = string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
        FooterPanel.AddChild(FooterText);

        Root.ContentStack.AddChild(ToolbarPanel);
        Root.ContentStack.AddChild(PreviewPanel);
        Root.ContentStack.AddChild(Viewport);
        Root.ContentStack.AddChild(FooterPanel);
        Root.Artboard = Viewport;

        DesignPaneRoot = Root;
        TopToolbarRow = ToolbarRow;
        PreviewBarRow = PreviewRow;
        ArtboardViewport = Viewport;
        FooterTextWidget = FooterText;
        CanvasHost.Root = Root;
        LastDesignChromeSignature = string.Empty;
    }

    private void SyncDesignChromeIfNeeded(bool Force)
    {
        EnsureDesignChromeInitialized();
        var Signature = BuildDesignChromeSignature();
        if (!Force && string.Equals(LastDesignChromeSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastDesignChromeSignature = Signature;

        var PreviousChromeFocusedId = string.Empty;
        if (CanvasHost.Focused is not null && !IsWidgetInsideScreenRoot(CanvasHost.Focused))
        {
            PreviousChromeFocusedId = CanvasHost.Focused.Id;
            CanvasHost.Focus(null);
        }

        RebuildTopToolbarControls();
        RebuildPreviewBarControls();
        UpdateFooterText();

        if (!string.IsNullOrEmpty(PreviousChromeFocusedId))
        {
            var NextFocused = FindWidgetRecursive(TopToolbarRow, PreviousChromeFocusedId)
                ?? FindWidgetRecursive(PreviewBarRow, PreviousChromeFocusedId);
            if (NextFocused is not null && NextFocused.Focusable && NextFocused.Enabled && NextFocused.Visible)
            {
                CanvasHost.Focus(NextFocused);
            }
        }
    }

    private string BuildDesignChromeSignature()
    {
        var Doc = CurrentDocument;
        var RefW = Doc is null ? 1280 : (int)MathF.Round(Doc.ReferenceSize.Width);
        var RefH = Doc is null ? 720 : (int)MathF.Round(Doc.ReferenceSize.Height);
        var PrevW = (int)MathF.Round(PreviewWidth);
        var PrevH = (int)MathF.Round(PreviewHeight);
        var ZoomPct = (int)MathF.Round(Zoom * 100.0f);

        var Builder = new StringBuilder();
        Builder.Append(Mode)
            .Append('|').Append(ActiveSampleName)
            .Append('|').Append(RefW).Append('x').Append(RefH)
            .Append('|').Append(PrevW).Append('x').Append(PrevH)
            .Append('|').Append(ZoomPct)
            .Append('|').Append(AutoFit ? '1' : '0');
        if (Doc is not null && Doc.DesignSamples.Count > 0)
        {
            var SortedKeys = Doc.DesignSamples.Keys.OrderBy(K => K, StringComparer.Ordinal).ToArray();
            for (var Index = 0; Index < SortedKeys.Length; Index++)
            {
                Builder.Append('|').Append(SortedKeys[Index]);
            }
        }
        return Builder.ToString();
    }

    private void RebuildTopToolbarControls()
    {
        var Row = TopToolbarRow;
        if (Row is null)
        {
            return;
        }
        Row.ClearChildren();

        var IsDesign = string.Equals(Mode, "Design", StringComparison.Ordinal);
        var IsPreview = string.Equals(Mode, "Preview", StringComparison.Ordinal);
        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorModeDesign",
            "Design",
            "editor.ui-mode:Design",
            IsDesign));
        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorModePreview",
            "Preview",
            "editor.ui-mode:Preview",
            IsPreview));
        Row.AddChild(CreateDesignToolbarDivider());

        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorZoomOut",
            "-",
            "editor.ui-zoom:out",
            false));
        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorZoomReset",
            $"{MathF.Round(Zoom * 100.0f):0}%",
            "editor.ui-zoom:reset",
            false));
        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorZoomIn",
            "+",
            "editor.ui-zoom:in",
            false));
        Row.AddChild(CreateDesignToolbarDivider());

        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorFit",
            "Fit",
            "editor.ui-fit",
            AutoFit));
        Row.AddChild(CreateDesignToolbarButton(
            "uiEditorActualSize",
            "1:1",
            "editor.ui-actual-size",
            !AutoFit));

        var Doc = CurrentDocument;
        if (Doc is not null && Doc.DesignSamples.Count > 0)
        {
            Row.AddChild(CreateDesignToolbarDivider());
            Row.AddChild(CreateDesignToolbarLabel("Sample", AssetEditorRetainedUi.TextSecondaryColor));

            var SortedSamples = Doc.DesignSamples.Keys
                .OrderBy(Key => Key, StringComparer.Ordinal)
                .ToArray();
            var SampleSelect = new SelectWidget
            {
                Id = "uiEditorSampleSelect",
                SelectedValue = ActiveSampleName,
                Enabled = true,
                Focusable = true,
                ActionName = "editor.ui-sample:",
                Style = AssetEditorRetainedUi.SelectControlStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(116.0f),
                    Height = UiAxisSize.Fixed(24.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            var Options = new UiSelectOption[SortedSamples.Length];
            for (var Index = 0; Index < SortedSamples.Length; Index++)
            {
                Options[Index] = new UiSelectOption(SortedSamples[Index], SortedSamples[Index]);
            }
            SampleSelect.SetOptions(Options);
            SampleSelect.SelectionChanged += NextSample =>
            {
                TryHandleAction("editor.ui-sample:" + Uri.EscapeDataString(NextSample));
            };
            Row.AddChild(SampleSelect);
        }
    }

    private void RebuildPreviewBarControls()
    {
        var Row = PreviewBarRow;
        if (Row is null)
        {
            return;
        }
        Row.ClearChildren();

        var PrevW = (int)MathF.Round(PreviewWidth);
        var PrevH = (int)MathF.Round(PreviewHeight);

        Row.AddChild(CreateDesignToolbarLabel("Preview", AssetEditorRetainedUi.TextSecondaryColor));
        Row.AddChild(CreateDesignDimensionInput(
            "uiPreviewWidth",
            PrevW.ToString(CultureInfo.InvariantCulture),
            "editor.ui-preview:width:"));
        Row.AddChild(CreateDesignToolbarLabel("x", AssetEditorRetainedUi.TextMutedColor));
        Row.AddChild(CreateDesignDimensionInput(
            "uiPreviewHeight",
            PrevH.ToString(CultureInfo.InvariantCulture),
            "editor.ui-preview:height:"));
        Row.AddChild(CreateDesignToolbarDivider());

        Row.AddChild(CreateDesignToolbarButton(
            "uiPreviewSize720p",
            "720p",
            "editor.ui-preview-size:1280:720",
            PrevW == 1280 && PrevH == 720));
        Row.AddChild(CreateDesignToolbarButton(
            "uiPreviewSize1080p",
            "1080p",
            "editor.ui-preview-size:1920:1080",
            PrevW == 1920 && PrevH == 1080));
        Row.AddChild(CreateDesignToolbarButton(
            "uiPreviewSize1440p",
            "1440p",
            "editor.ui-preview-size:2560:1440",
            PrevW == 2560 && PrevH == 1440));
        Row.AddChild(CreateDesignToolbarButton(
            "uiPreviewSizeWide",
            "Wide",
            "editor.ui-preview-size:2560:1080",
            PrevW == 2560 && PrevH == 1080));
        Row.AddChild(CreateDesignToolbarButton(
            "uiPreviewSizePortrait",
            "Portrait",
            "editor.ui-preview-size:720:1280",
            PrevW == 720 && PrevH == 1280));
    }

    private void UpdateFooterText()
    {
        var Footer = FooterTextWidget;
        if (Footer is null)
        {
            return;
        }
        var Doc = CurrentDocument;
        var RefW = Doc is null ? 1280 : (int)MathF.Round(Doc.ReferenceSize.Width);
        var RefH = Doc is null ? 720 : (int)MathF.Round(Doc.ReferenceSize.Height);
        var PrevW = (int)MathF.Round(PreviewWidth);
        var PrevH = (int)MathF.Round(PreviewHeight);
        var DpiScale = Math.Clamp(MathF.Min(PrevW / (float)Math.Max(1, RefW), PrevH / (float)Math.Max(1, RefH)), 0.05f, 16.0f);
        var ZoomTag = AutoFit ? $"Fit {MathF.Round(Zoom * 100.0f):0}%" : $"{MathF.Round(Zoom * 100.0f):0}%";
        Footer.Text = $"{Mode} | Ref {RefW}x{RefH} | Preview {PrevW}x{PrevH} | DPI {DpiScale:0.##}x | {ZoomTag}";
    }

    private ButtonWidget CreateDesignToolbarButton(
        string Id,
        string Label,
        string Action,
        bool Selected)
    {
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label,
            Enabled = true,
            Focusable = true,
            IsSelected = Selected,
            ActionName = Action,
            Style = Selected ? DesignToolbarSelectedButtonStyle : DesignToolbarButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        Button.Clicked += () =>
        {
            TryHandleAction(Action);
        };
        return Button;
    }

    private TextInputWidget CreateDesignDimensionInput(
        string Id,
        string Value,
        string ActionPrefix)
    {
        var Input = new TextInputWidget
        {
            Id = Id,
            Value = Value,
            ReadOnly = false,
            Enabled = true,
            Focusable = true,
            ActionName = ActionPrefix,
            KeepFocusOnSubmit = true,
            Style = DesignCompactInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(54.0f),
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        Input.TextCommitted += Committed =>
        {
            TryHandleAction(ActionPrefix + Committed.Trim());
        };
        return Input;
    }

    private static TextWidget CreateDesignToolbarLabel(string Text, UiColor Color)
    {
        return new TextWidget
        {
            Text = Text,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = Color,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private static PanelWidget CreateDesignToolbarDivider()
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(1.0f),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
                Margin = UiThickness.Symmetric(2.0f, 0.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        };
    }

    private UiWidget? FindScreenWidgetById(string NodeId)
    {
        if (string.IsNullOrEmpty(NodeId))
        {
            return null;
        }
        return FindWidgetRecursive(ArtboardViewport?.ScreenRoot, NodeId);
    }

    private static UiWidget? FindWidgetRecursive(UiWidget? Current, string Id)
    {
        if (Current is null)
        {
            return null;
        }
        if (string.Equals(Current.Id, Id, StringComparison.Ordinal))
        {
            return Current;
        }
        for (var Index = 0; Index < Current.Children.Count; Index++)
        {
            var Found = FindWidgetRecursive(Current.Children[Index], Id);
            if (Found is not null)
            {
                return Found;
            }
        }
        return null;
    }

    private bool IsWidgetInsideScreenRoot(UiWidget? Candidate)
    {
        var ScreenRoot = ArtboardViewport?.ScreenRoot;
        if (Candidate is null || ScreenRoot is null)
        {
            return false;
        }
        for (var Cursor = Candidate; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (ReferenceEquals(Cursor, ScreenRoot))
            {
                return true;
            }
        }
        return false;
    }

    private void UpdateCanvas(float DeltaSeconds)
    {
        EnsureDesignChromeInitialized();
        if (DeltaSeconds > 0.0f && ActiveScreenInstance is not null)
        {
            if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
            {
                ActiveScreenInstance.Tick(DeltaSeconds);
            }
            else if (ActiveScreenInstance.HasPlayingAnimations)
            {
                ActiveScreenInstance.TickAnimationsOnly(DeltaSeconds);
            }
        }
        UiEditorHostBridge.UpdateCanvasHost(
            Context,
            CanvasHost,
            DesignViewportElementId,
            DeltaSeconds,
            MathF.Max(800.0f, CurrentDocument?.ReferenceSize.Width ?? 1280.0f),
            MathF.Max(520.0f, CurrentDocument?.ReferenceSize.Height ?? 720.0f));
    }

    private void SyncArtboardParameters()
    {
        EnsureDesignChromeInitialized();
        var Viewport = ArtboardViewport;
        if (Viewport is null || CurrentDocument is null)
        {
            RebuildCanvas(Force: true);
            return;
        }

        Viewport.PreviewWidth = PreviewWidth;
        Viewport.PreviewHeight = PreviewHeight;
        Viewport.ReferenceWidth = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Width);
        Viewport.ReferenceHeight = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Height);
        Viewport.AutoFit = AutoFit;
        Viewport.Zoom = Zoom;
        Viewport.PanX = PanX;
        Viewport.PanY = PanY;
        Viewport.PanOffsetX = PanOffsetX;
        Viewport.PanOffsetY = PanOffsetY;
        Viewport.InvalidateLayout();
        SyncDesignChromeIfNeeded(false);
        UpdateCanvas(0.0f);
    }

    private void RebuildCanvas(bool Force = false)
    {
        EnsureDesignChromeInitialized();
        var Sig = $"{Document.Revision}|{Mode}|{ActiveSampleName}";
        if (!Force && string.Equals(LastCanvasSignature, Sig, StringComparison.Ordinal))
        {
            SyncArtboardParameters();
            return;
        }
        LastCanvasSignature = Sig;

        ActiveScreenInstance?.Dispose();
        ActiveScreenInstance = null;
        LiveDiagnostics.Clear();

        var Viewport = ArtboardViewport!;
        if (CurrentDocument is null)
        {
            Viewport.PaintOverlay = null;
            Viewport.SetScreenRoot(null);
            SyncDesignChromeIfNeeded(false);
            UpdateCanvas(0.0f);
            return;
        }

        var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException("Asset registry unavailable");
        var RawSampleJson = ResolveActiveSampleJson(CurrentDocument);
        var IsPreviewMode = string.Equals(Mode, "Preview", StringComparison.Ordinal);
        var EffectiveSampleJson = IsPreviewMode
            ? (RawSampleJson?.DeepClone() as JsonObject ?? new JsonObject())
            : (RawSampleJson ?? new JsonObject());
        object? PreviewVm = null;
        if (IsPreviewMode && !string.IsNullOrWhiteSpace(CurrentDocument.ViewModelContract))
        {
            PreviewVm = UiViewModelRegistry.TryCreateDefault(CurrentDocument.ViewModelContract);
            if (PreviewVm is not null && RawSampleJson is not null)
            {
                var SeedTarget = new UiBindingDataSource(PreviewVm);
                foreach (var SamplePair in RawSampleJson)
                {
                    object? SampleValue;
                    if (SamplePair.Value is not null &&
                        UiBindingDataSource.TryResolveJsonPath(RawSampleJson, SamplePair.Key, out SampleValue))
                    {
                        SeedTarget.TrySetValue(SamplePair.Key, SampleValue);
                    }
                }
            }
        }

        var Instantiator = new UiScreenInstantiator(Assets);
        ActiveScreenInstance = Instantiator.Instantiate(
            CurrentDocument,
            PreviewVm,
            EffectiveSampleJson,
            DocumentAssetId: Context.Asset.Id);
        ActiveScreenInstance.Session.RefreshAll();
        if (!IsPreviewMode)
        {
            ActiveScreenInstance.StopAllDocumentAnimations(ResetTargets: true);
        }

        for (var Index = 0; Index < ActiveScreenInstance.Diagnostics.Count; Index++)
        {
            var Item = ActiveScreenInstance.Diagnostics[Index];
            LiveDiagnostics.Add(new AssetDocumentDiagnostic(Item.Severity, Item.Code, $"{Item.NodeId}: {Item.Message}"));
        }

        CanvasHost.Theme = ActiveScreenInstance.Theme;

        Viewport.PreviewWidth = PreviewWidth;
        Viewport.PreviewHeight = PreviewHeight;
        Viewport.ReferenceWidth = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Width);
        Viewport.ReferenceHeight = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Height);
        Viewport.AutoFit = AutoFit;
        Viewport.Zoom = Zoom;
        Viewport.PanX = PanX;
        Viewport.PanY = PanY;
        Viewport.PanOffsetX = PanOffsetX;
        Viewport.PanOffsetY = PanOffsetY;
        Viewport.PaintOverlay = IsPreviewMode ? null : PaintDesignSelection;
        Viewport.SetScreenRoot(ActiveScreenInstance.Root);
        SyncDesignChromeIfNeeded(false);
        UpdateCanvas(0.0f);
    }

    private JsonObject? ResolveActiveSampleJson(UiDocumentAsset Doc)
    {
        if (!string.IsNullOrEmpty(ActiveSampleName))
        {
            JsonObject? Found;
            if (Doc.DesignSamples.TryGetValue(ActiveSampleName, out Found))
            {
                return Found;
            }
        }
        return Doc.DesignSamples.Values.FirstOrDefault();
    }

    private bool HandleCanvasPointer(
        string HostId,
        string SlotIdArg,
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        string ExpectedElementId,
        out bool Handled,
        out string ResultFragment)
    {
        EnsureDesignChromeInitialized();
        var Viewport = ArtboardViewport;
        var Fx = (float)X;
        var Fy = (float)Y;

        if (ActiveDrag != DragOperationKind.None)
        {
            Handled = true;
            if (EventKind == 0)
            {
                ApplyActiveDrag(Fx - DragStartX, Fy - DragStartY);
                ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                return true;
            }
            if (EventKind == 2 || EventKind == 3 || EventKind == 5)
            {
                FinishActiveDrag(EventKind == 3 || EventKind == 5);
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                Context.FlushRetainedPaneInput();
                ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                return true;
            }
            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        var InsideArtboard = Viewport is not null && Viewport.ArrangedBounds.Contains(Fx, Fy);
        if (CanvasHost.ActivePopup is not null || PointerCapturedByChrome || EventKind == 5 || !InsideArtboard)
        {
            var ChromeOk = CanvasHost.DispatchPointer(
                EventKind,
                X,
                Y,
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedElementId,
                out Handled,
                out ResultFragment);
            if (ChromeOk)
            {
                if (EventKind == 1 && Handled)
                {
                    PointerCapturedByChrome = true;
                }
                else if (EventKind == 2 || EventKind == 3 || EventKind == 5)
                {
                    PointerCapturedByChrome = false;
                }
                if (ActiveScreenInstance is not null)
                {
                    ActiveScreenInstance.Session.FlushDirty();
                }
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                UpdateCanvas(0.0f);
                Context.FlushRetainedPaneInput();
            }
            else if (EventKind == 2 || EventKind == 3 || EventKind == 5)
            {
                PointerCapturedByChrome = false;
            }
            return ChromeOk;
        }

        if (EventKind == 1 && CanvasHost.Focused is not null && !IsWidgetInsideScreenRoot(CanvasHost.Focused))
        {
            CanvasHost.Focus(null);
        }

        if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
        {
            var (MappedX, MappedY) = Viewport!.ScreenToLogical(Fx, Fy);
            var DispatchX = (int)MathF.Round(MappedX);
            var DispatchY = (int)MathF.Round(MappedY);
            var PreviewOk = false;
            var Root = DesignPaneRoot;
            if (Root is not null)
            {
                Root.RouteHitTestToArtboardOnly = true;
            }
            try
            {
                PreviewOk = CanvasHost.DispatchPointer(
                    EventKind,
                    DispatchX,
                    DispatchY,
                    Button,
                    Buttons,
                    Modifiers,
                    WheelX,
                    WheelY,
                    ExpectedElementId,
                    out Handled,
                    out ResultFragment);
            }
            finally
            {
                if (Root is not null)
                {
                    Root.RouteHitTestToArtboardOnly = false;
                }
            }
            if (PreviewOk && Handled && ActiveScreenInstance is not null)
            {
                ActiveScreenInstance.Session.FlushDirty();
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                UpdateCanvas(0.0f);
                Context.FlushRetainedPaneInput();
            }
            return PreviewOk;
        }

        Handled = true;
        if (EventKind == 4)
        {
            var Factor = WheelY > 0.0f ? 1.1f : 0.9f;
            Zoom = Math.Clamp(Zoom * Factor, 0.25f, 4.0f);
            SyncArtboardParameters();
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            Context.FlushRetainedPaneInput();
            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        if (EventKind == 1)
        {
            if (Button == 2 || Button == 3)
            {
                ActiveDrag = DragOperationKind.Pan;
                DragStartX = Fx;
                DragStartY = Fy;
                DragStartPanX = AutoFit ? PanOffsetX : PanX;
                DragStartPanY = AutoFit ? PanOffsetY : PanY;
                ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                return true;
            }

            if (Button == 1 && CurrentDocument is not null && Viewport is not null)
            {
                var SelectedWidget = FindScreenWidgetById(SelectedNodeId);
                if (SelectedWidget is not null && !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
                {
                    var SelectedScreenBox = Viewport.LogicalToScreen(SelectedWidget.ArrangedBounds);
                    var HandleRect = ComputeResizeHandleRect(SelectedScreenBox);
                    if (!IsReadOnly && HandleRect.Contains(Fx, Fy))
                    {
                        StartGeometryDrag(DragOperationKind.ResizeSE, Fx, Fy, SelectedWidget);
                        ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                        return true;
                    }
                }

                var (Lx, Ly) = Viewport.ScreenToLogical(Fx, Fy);
                var Hit = FindDocumentNodeAtPoint(Lx, Ly);
                if (Hit is not null)
                {
                    SelectedNodeId = Hit.Id;
                    SyncArtboardParameters();
                    SyncDesignChromeIfNeeded(false);
                    RetainedPanes.SyncAll();
                    Context.FlushRetainedPaneInput();
                    var TargetWidget = FindScreenWidgetById(Hit.Id);
                    if (!IsReadOnly && TargetWidget is not null && !string.Equals(Hit.Id, CurrentDocument.Root.Id, StringComparison.Ordinal))
                    {
                        StartGeometryDrag(DragOperationKind.Move, Fx, Fy, TargetWidget);
                    }
                }
            }

            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
        return true;
    }

    private bool HandleCanvasKey(
        string HostId,
        string SlotIdArg,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        EnsureDesignChromeInitialized();
        var Focused = CanvasHost.Focused;
        var ChromeHasFocus = Focused is not null && !IsWidgetInsideScreenRoot(Focused);
        var ChromeHasPopup = CanvasHost.ActivePopup is not null && !IsWidgetInsideScreenRoot(CanvasHost.ActivePopup);
        if (ChromeHasFocus || ChromeHasPopup)
        {
            var ChromeKeyOk = CanvasHost.DispatchKey(
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                out Handled,
                out ResultFragment);
            if (ChromeKeyOk)
            {
                if (ActiveScreenInstance is not null)
                {
                    ActiveScreenInstance.Session.FlushDirty();
                }
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                UpdateCanvas(0.0f);
                Context.FlushRetainedPaneInput();
            }
            return ChromeKeyOk;
        }

        if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
        {
            var PreviewOk = CanvasHost.DispatchKey(
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                out Handled,
                out ResultFragment);
            if (PreviewOk && Handled && ActiveScreenInstance is not null)
            {
                ActiveScreenInstance.Session.FlushDirty();
                SyncDesignChromeIfNeeded(false);
                RetainedPanes.SyncAll();
                UpdateCanvas(0.0f);
                Context.FlushRetainedPaneInput();
            }
            return PreviewOk;
        }

        Handled = false;
        if (EventKind == 0 && !IsReadOnly && CurrentDocument is not null &&
            !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            if (KeyCode == 0x2E)
            {
                DeleteSelectedNode();
                Handled = true;
            }
            else if (KeyCode >= 0x25 && KeyCode <= 0x28)
            {
                var Step = (Modifiers & 2) != 0 ? 10.0f : 1.0f;
                var Dx = KeyCode == 0x25 ? -Step : (KeyCode == 0x27 ? Step : 0.0f);
                var Dy = KeyCode == 0x26 ? -Step : (KeyCode == 0x28 ? Step : 0.0f);
                EditSelectedNode(Node => Node with
                {
                    Slot = Node.Slot with
                    {
                        OffsetX = Node.Slot.OffsetX + Dx,
                        OffsetY = Node.Slot.OffsetY + Dy,
                    },
                });
                Handled = true;
            }
        }

        if (Handled)
        {
            SyncDesignChromeIfNeeded(false);
            RetainedPanes.SyncAll();
            Context.FlushRetainedPaneInput();
        }

        ResultFragment = "\"focusBefore\":null,\"focusAfter\":null,\"eventPath\":[]";
        return true;
    }

    private UiWidgetNode? FindDocumentNodeAtPoint(float LogicalX, float LogicalY)
    {
        if (CurrentDocument is null)
        {
            return null;
        }
        UiWidgetNode? Best = null;
        Visit(CurrentDocument.Root);
        return Best;

        void Visit(UiWidgetNode Node)
        {
            var Widget = FindScreenWidgetById(Node.Id);
            if (Widget is not null && Widget.Visible && Widget.ArrangedBounds.Contains(LogicalX, LogicalY))
            {
                Best = Node;
            }
            if (!string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
            {
                for (var Index = 0; Index < Node.Children.Count; Index++)
                {
                    Visit(Node.Children[Index]);
                }
            }
        }
    }

    private void StartGeometryDrag(DragOperationKind Kind, float X, float Y, UiWidget Target)
    {
        var Doc = CurrentDocument;
        var Node = FindSelectedNode();
        if (Doc is null || Node is null)
        {
            return;
        }
        ActiveDrag = Kind;
        DragStartX = X;
        DragStartY = Y;
        DragStartSlot = Node.Slot;
        var Parent = FindParentNode(Doc.Root, Node.Id);
        DragParentType = Parent?.Type ?? string.Empty;
        DragInitialWidth = Target.ArrangedBounds.Width;
        DragInitialHeight = Target.ArrangedBounds.Height;
        DragBaselineSource = Document.Source;
    }

    private void ApplyActiveDrag(float DeltaScreenX, float DeltaScreenY)
    {
        if (ActiveDrag == DragOperationKind.Pan)
        {
            if (AutoFit)
            {
                PanOffsetX = DragStartPanX + DeltaScreenX;
                PanOffsetY = DragStartPanY + DeltaScreenY;
            }
            else
            {
                PanX = DragStartPanX + DeltaScreenX;
                PanY = DragStartPanY + DeltaScreenY;
            }
            SyncArtboardParameters();
            return;
        }
        if (CurrentDocument is null)
        {
            return;
        }

        var Scale = MathF.Max(0.01f, ArtboardViewport?.VisualScale ?? 1.0f);
        var DeltaLx = DeltaScreenX / Scale;
        var DeltaLy = DeltaScreenY / Scale;

        var NextSlot = DragStartSlot;
        if (ActiveDrag == DragOperationKind.Move)
        {
            if (string.Equals(DragParentType, "Canvas", StringComparison.Ordinal))
            {
                NextSlot = DragStartSlot with
                {
                    OffsetX = MathF.Round(DragStartSlot.OffsetX + DeltaLx),
                    OffsetY = MathF.Round(DragStartSlot.OffsetY + DeltaLy),
                };
            }
            else
            {
                var NextLeft = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Left + DeltaLx));
                var NextTop = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Top + DeltaLy));
                NextSlot = DragStartSlot with
                {
                    Margin = new UiThickness(NextLeft, NextTop, DragStartSlot.Margin.Right, DragStartSlot.Margin.Bottom),
                };
            }
        }
        else if (ActiveDrag == DragOperationKind.ResizeSE)
        {
            NextSlot = DragStartSlot with
            {
                WidthMode = "Fixed",
                Width = MathF.Max(20.0f, MathF.Round(DragInitialWidth + DeltaLx)),
                HeightMode = "Fixed",
                Height = MathF.Max(20.0f, MathF.Round(DragInitialHeight + DeltaLy)),
            };
        }

        var Replaced = ReplaceNodeRecursive(CurrentDocument.Root, SelectedNodeId, N => N with
        {
            Slot = NextSlot,
        });
        CurrentDocument = CurrentDocument.WithRoot(Replaced);

        var LiveWidget = FindScreenWidgetById(SelectedNodeId);
        if (LiveWidget is not null)
        {
            LiveWidget.Slot = NextSlot.ToRuntimeSlot();
            UpdateCanvas(0.0f);
        }
        else
        {
            SyncArtboardParameters();
        }
    }

    private void FinishActiveDrag(bool Cancelled)
    {
        var Kind = ActiveDrag;
        ActiveDrag = DragOperationKind.None;
        if (Kind == DragOperationKind.Pan || CurrentDocument is null)
        {
            return;
        }
        if (Cancelled)
        {
            SyncFromDocument();
            return;
        }
        var Serialized = CurrentDocument.Serialize() + Environment.NewLine;
        if (!string.Equals(Serialized, DragBaselineSource, StringComparison.Ordinal))
        {
            Document.Replace(Serialized);
            SyncFromDocument();
        }
    }

    private static UiRect ComputeResizeHandleRect(UiRect Bounds)
    {
        return new UiRect(Bounds.Right - 8.0f, Bounds.Bottom - 8.0f, 8.0f, 8.0f);
    }

    private static string BuildDesignPointerFragment(string SelectedId)
    {
        return "\"targetElementId\":" + JsonValue.Create(SelectedId)!.ToJsonString() + ",\"eventPath\":[]";
    }

    private void PaintDesignSelection(UiCanvasDrawList DrawList)
    {
        if (!string.Equals(Mode, "Design", StringComparison.Ordinal))
        {
            return;
        }
        var Viewport = ArtboardViewport;
        var Target = FindScreenWidgetById(SelectedNodeId);
        if (Viewport is null || Target is null || !Target.Visible)
        {
            return;
        }
        if (Target.ArrangedBounds.Width <= 0.0f || Target.ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        var Box = Viewport.LogicalToScreen(Target.ArrangedBounds);
        var Accent = new UiColor(88, 166, 255, 255);
        DrawList.AddRoundedRectBorder(Box, new UiBorderSpec(1.5f, Accent), UiCornerRadius.Zero);
        if (CurrentDocument is not null &&
            !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            var Handle = ComputeResizeHandleRect(Box);
            DrawList.AddRectFilled(Handle, UiColor.White);
            DrawList.AddRoundedRectBorder(Handle, new UiBorderSpec(1.0f, Accent), UiCornerRadius.Zero);
        }
    }
}
