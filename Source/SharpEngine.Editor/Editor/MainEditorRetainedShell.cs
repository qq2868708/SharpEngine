using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using SharpEngine.Editor.Layout;
using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Owns the zero-RmlUi Retained UI window shells for the Main Editor (<c>"main"</c>)
/// and all floating dock windows (<c>"dock.*"</c>) when <see cref="NativeUiBridge.HasWindowShellApi"/>
/// is active.</summary>
internal sealed class MainEditorRetainedShell : IDisposable
{
    internal const string MainHostId = "main";
    internal const string MainSlotId = "shell.main";
    private const float ToolbarHeight = 36.0f;
    private const float StatusBarHeight = 24.0f;
    private const float ViewportFooterHeight = 24.0f;
    private const string EngineVersionLabel = "0.2.0-dev";

    private static readonly UiColor WindowBackgroundColor = new(23, 26, 32, 255);
    private static readonly UiColor ToolbarBackgroundColor = new(37, 42, 50, 255);
    private static readonly UiColor ChromeBorderColor = new(17, 20, 25, 255);
    private static readonly UiColor SeparatorColor = new(66, 72, 82, 255);
    private static readonly UiColor StatusBarBackgroundColor = new(27, 37, 50, 255);
    private static readonly UiColor StatusBarBorderColor = new(47, 58, 73, 255);
    private static readonly UiColor StatusDotColor = new(120, 189, 150, 255);
    private static readonly UiColor ViewportFooterBackgroundColor = new(21, 27, 35, 255);
    private static readonly UiColor ViewportFooterBorderColor = new(37, 46, 59, 255);
    private static readonly UiColor CustomBarGroupBackgroundColor = new(32, 39, 49, 232);
    private static readonly UiColor CustomBarGroupBorderColor = new(72, 87, 106, 255);
    private static readonly UiColor TextPrimaryColor = new(226, 233, 243, 255);
    private static readonly UiColor TextMutedColor = new(143, 153, 169, 255);
    private static readonly UiColor TextSubtleColor = new(115, 127, 145, 255);

    private static readonly UiInteractiveStyle ToolbarButtonStyle = CreateButtonStyle(
        "shell.toolbar.button",
        new UiColor(48, 53, 62, 255),
        new UiColor(66, 73, 84, 255),
        new UiColor(212, 218, 228, 255),
        new UiColor(65, 74, 88, 255),
        new UiColor(102, 123, 151, 255),
        new UiColor(35, 93, 145, 255),
        new UiColor(104, 169, 242, 255),
        new UiColor(36, 42, 51, 255),
        new UiColor(53, 61, 73, 255),
        new UiColor(104, 119, 139, 255),
        UiFontRole.Regular,
        12.0f,
        UiThickness.Symmetric(7.0f, 4.0f));

    private static readonly UiInteractiveStyle ToolbarMcpButtonStyle = CreateButtonStyle(
        "shell.toolbar.mcp",
        new UiColor(36, 70, 93, 255),
        new UiColor(74, 140, 182, 255),
        new UiColor(185, 230, 255, 255),
        new UiColor(49, 93, 121, 255),
        new UiColor(122, 196, 242, 255),
        new UiColor(30, 62, 84, 255),
        new UiColor(122, 196, 242, 255),
        new UiColor(36, 42, 51, 255),
        new UiColor(53, 61, 73, 255),
        new UiColor(104, 119, 139, 255),
        UiFontRole.Bold,
        12.0f,
        UiThickness.Symmetric(10.0f, 4.0f));

    private static readonly UiInteractiveStyle ToolbarCheckedButtonStyle = CreateButtonStyle(
        "shell.toolbar.button.checked",
        new UiColor(49, 95, 139, 255),
        new UiColor(106, 158, 209, 255),
        new UiColor(255, 255, 255, 255),
        new UiColor(58, 110, 158, 255),
        new UiColor(128, 179, 232, 255),
        new UiColor(38, 78, 116, 255),
        new UiColor(106, 158, 209, 255),
        new UiColor(36, 42, 51, 255),
        new UiColor(53, 61, 73, 255),
        new UiColor(104, 119, 139, 255),
        UiFontRole.Regular,
        12.0f,
        UiThickness.Symmetric(7.0f, 4.0f));

    private static readonly UiInteractiveStyle CustomBarButtonStyle = CreateButtonStyle(
        "shell.viewport.custombar.button",
        new UiColor(42, 50, 62, 240),
        new UiColor(72, 87, 106, 255),
        new UiColor(212, 218, 228, 255),
        new UiColor(58, 72, 89, 250),
        new UiColor(106, 158, 209, 255),
        new UiColor(35, 93, 145, 255),
        new UiColor(106, 158, 209, 255),
        new UiColor(34, 40, 49, 220),
        new UiColor(53, 61, 73, 255),
        new UiColor(104, 119, 139, 255),
        UiFontRole.Regular,
        11.0f,
        UiThickness.Symmetric(7.0f, 4.0f));

    private static readonly UiInteractiveStyle CustomBarCheckedButtonStyle = CreateButtonStyle(
        "shell.viewport.custombar.button.checked",
        new UiColor(49, 95, 139, 245),
        new UiColor(106, 158, 209, 255),
        new UiColor(255, 255, 255, 255),
        new UiColor(60, 112, 162, 250),
        new UiColor(134, 184, 234, 255),
        new UiColor(39, 78, 116, 255),
        new UiColor(106, 158, 209, 255),
        new UiColor(34, 40, 49, 220),
        new UiColor(53, 61, 73, 255),
        new UiColor(104, 119, 139, 255),
        UiFontRole.Regular,
        11.0f,
        UiThickness.Symmetric(7.0f, 4.0f));

    private static readonly UiInteractiveStyle ProjectionButtonStyle = CreateButtonStyle(
        "shell.viewport.projection",
        new UiColor(32, 39, 49, 232),
        new UiColor(74, 88, 106, 255),
        new UiColor(213, 222, 235, 255),
        new UiColor(46, 56, 70, 245),
        new UiColor(106, 158, 209, 255),
        new UiColor(36, 48, 62, 255),
        new UiColor(106, 158, 209, 255),
        new UiColor(32, 39, 49, 200),
        new UiColor(60, 70, 84, 255),
        new UiColor(115, 127, 145, 255),
        UiFontRole.Regular,
        11.0f,
        UiThickness.Symmetric(9.0f, 3.0f));

    private sealed class FloatingDockWindowShell : IDisposable
    {
        public FloatingDockWindowShell(
            string HostId,
            string SlotId,
            UiHost Host,
            UiWindowTitleBarWidget TitleBar,
            RetainedDockHostWidget DockHost)
        {
            this.HostId = HostId;
            this.SlotId = SlotId;
            this.Host = Host;
            this.TitleBar = TitleBar;
            this.DockHost = DockHost;
        }

        public string HostId
        {
            get;
        }

        public string SlotId
        {
            get;
        }

        public UiHost Host
        {
            get;
        }

        public UiWindowTitleBarWidget TitleBar
        {
            get;
        }

        public RetainedDockHostWidget DockHost
        {
            get;
        }

        public Dictionary<string, UiEmbeddedHostWidget> EmbeddedBySlot
        {
            get;
        } = new(StringComparer.Ordinal);

        public string LastLayoutSignature = string.Empty;

        public void Dispose()
        {
            foreach (var Pair in EmbeddedBySlot)
            {
                Pair.Value.Dispose();
            }
            EmbeddedBySlot.Clear();
            Host.ClearNativeSubmission();
            Host.Root = null;
        }
    }

    private readonly EditorRuntime Runtime;
    private readonly UiHost MainHost;
    private readonly UiWindowTitleBarWidget MainTitleBar;
    private readonly UiMenuBarWidget MenuBar;
    private readonly HorizontalStackWidget ToolbarLeft;
    private readonly HorizontalStackWidget ToolbarCenter;
    private readonly HorizontalStackWidget ToolbarRight;
    private readonly TextWidget WorkspaceNoteText;
    private readonly RetainedDockHostWidget MainDockHost;
    private readonly VerticalStackWidget ViewportPaneRoot;
    private readonly RetainedViewport3DWidget ViewportWidget;
    private readonly HorizontalStackWidget ViewportCustomBarRow;
    private readonly ButtonWidget ViewportProjectionButton;
    private readonly OverlayWidget ViewportPlayUiOverlay;
    private readonly CanvasWidget ViewportExtensionOverlaysCanvas;
    private readonly TextWidget ViewportStatsText;
    private readonly TextWidget ViewportHelpText;
    private readonly TextWidget StatusTextWidget;
    private readonly TextWidget FpsTextWidget;
    private readonly Dictionary<string, UiEmbeddedHostWidget> MainEmbeddedBySlot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UiEmbeddedHostWidget> OverlayEmbeddedBySlot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FloatingDockWindowShell> FloatingWindows = new(StringComparer.Ordinal);
    private UiEmbeddedHostWidget? PieUiEmbeddedWidget;
    private string ProjectTitleText = "Untitled Project";
    private string LastWorldTabTitle = "World";
    private string LastMenuSignature = string.Empty;
    private string LastToolbarSignature = string.Empty;
    private string LastViewportCustomBarMarkup = string.Empty;
    private string LastExtensionOverlaysSignature = string.Empty;
    private string LastMainLayoutSignature = string.Empty;
    private bool LastPlayUiVisible;
    private float MainClientWidthValue;
    private float MainClientHeightValue;
    private bool FlushingInput;
    private bool Disposed;

    internal MainEditorRetainedShell(EditorRuntime Runtime)
    {
        ArgumentNullException.ThrowIfNull(Runtime);
        this.Runtime = Runtime;

        MainHost = new UiHost(MainHostId, MainSlotId);
        MainHost.TexturePathResolver = ResolveTexturePath;

        MenuBar = new UiMenuBarWidget();

        MainTitleBar = new UiWindowTitleBarWidget
        {
            Title = "SharpEngine",
            Subtitle = BuildSubtitleText(),
            MenuBarSlot = MenuBar,
            ShowMinimizeButton = true,
            ShowMaximizeButton = true,
            ShowCloseButton = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        MainTitleBar.MinimizeRequested += () => NativeUiBridge.InvokeWindowCommand(MainHostId, NativeWindowCommand.Minimize);
        MainTitleBar.MaximizeRequested += () => NativeUiBridge.InvokeWindowCommand(MainHostId, NativeWindowCommand.MaximizeOrRestore);
        MainTitleBar.CloseRequested += () => NativeUiBridge.InvokeWindowCommand(MainHostId, NativeWindowCommand.Close);

        ToolbarLeft = new HorizontalStackWidget
        {
            Id = "toolbarLeft",
            SemanticId = "toolbarLeft",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        ToolbarCenter = new HorizontalStackWidget
        {
            Id = "toolbarCenter",
            SemanticId = "toolbarCenter",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        ToolbarRight = new HorizontalStackWidget
        {
            Id = "toolbarRight",
            SemanticId = "toolbarRight",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        WorkspaceNoteText = new TextWidget
        {
            Id = "toolbarWorkspaceNote",
            Text = "Local workspace",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
                Margin = new UiThickness(6.0f, 0.0f, 0.0f, 0.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = TextSubtleColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };

        var ToolbarRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Padding = new UiThickness(10.0f, 3.0f, 10.0f, 3.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ToolbarRow.AddChild(ToolbarLeft);
        ToolbarRow.AddChild(CreateTransparentSpacer());
        ToolbarRow.AddChild(ToolbarCenter);
        ToolbarRow.AddChild(CreateTransparentSpacer());
        ToolbarRow.AddChild(ToolbarRight);
        ToolbarRow.AddChild(WorkspaceNoteText);

        var ToolbarPanel = new PanelWidget
        {
            Id = "toolbar",
            SemanticId = "toolbar",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(ToolbarHeight),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ToolbarBackgroundColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        ToolbarPanel.AddChild(ToolbarRow);

        ViewportCustomBarRow = new HorizontalStackWidget
        {
            Id = "viewportCustomBar",
            SemanticId = "viewportCustomBar",
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Auto,
                AnchorX = 0.0f,
                AnchorY = 0.0f,
                OffsetX = 12.0f,
                OffsetY = 10.0f,
                ZOrder = 20,
            },
        };

        ViewportProjectionButton = new ButtonWidget
        {
            Id = "viewportProjection",
            SemanticId = "viewportProjection",
            Text = "Perspective",
            Tooltip = "Viewport projection",
            Style = ProjectionButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(24.0f),
                AnchorX = 1.0f,
                AnchorY = 0.0f,
                OffsetX = -12.0f,
                OffsetY = 10.0f,
                ZOrder = 20,
            },
        };

        ViewportPlayUiOverlay = new OverlayWidget
        {
            Id = "viewportPlayUi",
            SemanticId = "viewportPlayUi",
            Visible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ZOrder = 18,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };

        ViewportExtensionOverlaysCanvas = new CanvasWidget
        {
            Id = "viewportExtensionOverlays",
            SemanticId = "viewportExtensionOverlays",
            Visible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ZOrder = 19,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };

        ViewportWidget = new RetainedViewport3DWidget
        {
            Id = "viewportCanvas",
            SemanticId = "viewportCanvas",
            SlotKind = "scene",
            PassiveInputMode = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        ViewportWidget.AddChild(ViewportPlayUiOverlay);
        ViewportWidget.AddChild(ViewportExtensionOverlaysCanvas);
        ViewportWidget.AddChild(ViewportCustomBarRow);
        ViewportWidget.AddChild(ViewportProjectionButton);

        ViewportStatsText = new TextWidget
        {
            Id = "viewportStats",
            SemanticId = "viewportStats",
            Text = "Scene ready",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.5f,
                TextColor = TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };

        ViewportHelpText = new TextWidget
        {
            Id = "viewportHelp",
            SemanticId = "viewportHelp",
            Text = "WASD/QE Move · RMB Orbit · MMB Pan · Wheel Zoom",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.5f,
                TextColor = TextSubtleColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };

        var ViewportFooterRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Padding = new UiThickness(10.0f, 0.0f, 10.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ViewportFooterRow.AddChild(ViewportStatsText);
        ViewportFooterRow.AddChild(CreateTransparentSpacer());
        ViewportFooterRow.AddChild(ViewportHelpText);

        var ViewportFooterPanel = new PanelWidget
        {
            Id = "viewportFooter",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(ViewportFooterHeight),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ViewportFooterBackgroundColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        ViewportFooterPanel.AddChild(ViewportFooterRow);

        ViewportPaneRoot = new VerticalStackWidget
        {
            Id = "viewportPane",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ViewportPaneRoot.AddChild(ViewportWidget);
        ViewportPaneRoot.AddChild(CreateDivider(ViewportFooterBorderColor));
        ViewportPaneRoot.AddChild(ViewportFooterPanel);

        MainDockHost = new RetainedDockHostWidget
        {
            Id = "workspace",
            SemanticId = "workspace",
            PaneContentFactory = PaneId => CreatePaneWidgetForHost(MainEmbeddedBySlot, PaneId),
            PaneTitleResolver = ResolvePaneTitle,
            PaneCanClose = PaneId => !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal),
            PaneCanFloat = PaneId => !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal),
        };
        AttachDockHostEvents(MainDockHost);

        StatusTextWidget = new TextWidget
        {
            Id = "statusText",
            SemanticId = "statusText",
            Text = "Ready",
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
                TextColor = new UiColor(166, 184, 206, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };

        FpsTextWidget = new TextWidget
        {
            Id = "fps",
            SemanticId = "fps",
            Text = "0 FPS",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = new UiColor(166, 184, 206, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };

        var StatusDot = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(6.0f),
                Height = UiAxisSize.Fixed(6.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = StatusDotColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 3.0f,
                Padding = UiThickness.Zero,
            },
        };

        var StatusRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Padding = new UiThickness(10.0f, 0.0f, 10.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        StatusRow.AddChild(StatusDot);
        StatusRow.AddChild(StatusTextWidget);
        StatusRow.AddChild(FpsTextWidget);

        var StatusBarPanel = new PanelWidget
        {
            Id = "statusbar",
            SemanticId = "statusbar",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(StatusBarHeight),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = StatusBarBackgroundColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        StatusBarPanel.AddChild(StatusRow);

        var WindowStack = new VerticalStackWidget
        {
            Id = "editor",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = WindowBackgroundColor,
            },
        };
        WindowStack.AddChild(MainTitleBar);
        WindowStack.AddChild(ToolbarPanel);
        WindowStack.AddChild(CreateDivider(ChromeBorderColor));
        WindowStack.AddChild(MainDockHost);
        WindowStack.AddChild(CreateDivider(StatusBarBorderColor));
        WindowStack.AddChild(StatusBarPanel);

        var MainOverlay = new OverlayWidget
        {
            Id = "editor-root",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        MainOverlay.AddChild(WindowStack);
        MainOverlay.AddChild(new UiTooltipOverlayWidget());

        MainHost.Root = MainOverlay;
        Runtime.NativeCanvases.Register(
            MainSlotId,
            MainHost,
            AfterInputFlush: HandleAfterInputFlush);
    }

    internal float MainClientWidth
    {
        get
        {
            return MainClientWidthValue;
        }
    }

    internal float MainClientHeight
    {
        get
        {
            return MainClientHeightValue;
        }
    }

    internal bool TryGetHost(string HostId, out UiHost? Host)
    {
        if (Disposed || string.IsNullOrWhiteSpace(HostId))
        {
            Host = null;
            return false;
        }
        if (string.Equals(HostId, MainHostId, StringComparison.Ordinal))
        {
            Host = MainHost;
            return true;
        }
        FloatingDockWindowShell? Floating;
        if (FloatingWindows.TryGetValue(HostId, out Floating) && Floating is not null)
        {
            Host = Floating.Host;
            return true;
        }
        Host = null;
        return false;
    }

    internal bool TryGetMainViewportRect(out UiRect Bounds)
    {
        if (Disposed || !ViewportWidget.Visible)
        {
            Bounds = default;
            return false;
        }
        var Raw = ViewportWidget.ArrangedBounds;
        if (Raw.Width <= 1.0f || Raw.Height <= 1.0f)
        {
            Bounds = default;
            return false;
        }
        var Scale = MathF.Max(0.01f, MainHost.EffectiveScale);
        Bounds = new UiRect(
            Raw.X * Scale,
            Raw.Y * Scale,
            Raw.Width * Scale,
            Raw.Height * Scale);
        return true;
    }

    internal bool TryGetElementRect(string HostId, string ElementId, out UiRect Bounds)
    {
        Bounds = default;
        if (Disposed || string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(ElementId))
        {
            return false;
        }
        UiHost? TargetHost;
        if (!TryGetHost(HostId, out TargetHost) || TargetHost is null)
        {
            return false;
        }
        var Widget = TargetHost.FindById(ElementId);
        if (Widget is null || !Widget.Visible || Widget.Parent is null)
        {
            return false;
        }
        var Raw = Widget.ArrangedBounds;
        if (Raw.Width <= 1.0f || Raw.Height <= 1.0f)
        {
            return false;
        }
        var Scale = MathF.Max(0.01f, TargetHost.EffectiveScale);
        Bounds = new UiRect(
            Raw.X * Scale,
            Raw.Y * Scale,
            Raw.Width * Scale,
            Raw.Height * Scale);
        return true;
    }

    internal bool TryGetEmbeddedSlotBounds(string HostId, string SlotId, out UiRect Bounds)
    {
        Bounds = default;
        if (Disposed || string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(SlotId))
        {
            return false;
        }
        if (string.Equals(HostId, MainHostId, StringComparison.Ordinal))
        {
            UiEmbeddedHostWidget? Embedded;
            if (MainEmbeddedBySlot.TryGetValue(SlotId, out Embedded) &&
                TryReadLiveEmbeddedBounds(MainHost, Embedded, out Bounds))
            {
                return true;
            }
            if (OverlayEmbeddedBySlot.TryGetValue(SlotId, out Embedded) &&
                TryReadLiveEmbeddedBounds(MainHost, Embedded, out Bounds))
            {
                return true;
            }
            if (string.Equals(SlotId, EditorPieUiScreenHost.CanvasSlotId, StringComparison.Ordinal) &&
                PieUiEmbeddedWidget is not null &&
                TryReadLiveEmbeddedBounds(MainHost, PieUiEmbeddedWidget, out Bounds))
            {
                return true;
            }
            return false;
        }

        FloatingDockWindowShell? Floating;
        if (FloatingWindows.TryGetValue(HostId, out Floating) && Floating is not null)
        {
            UiEmbeddedHostWidget? Embedded;
            if (Floating.EmbeddedBySlot.TryGetValue(SlotId, out Embedded) &&
                TryReadLiveEmbeddedBounds(Floating.Host, Embedded, out Bounds))
            {
                return true;
            }
        }
        return false;
    }

    internal void FocusViewport()
    {
        if (Disposed)
        {
            return;
        }
        MainHost.Focus(ViewportWidget);
        if (MainHost.ViewportWidth > 1.0f && MainHost.ViewportHeight > 1.0f)
        {
            MainHost.Update(0.0f, MainHost.ViewportWidth, MainHost.ViewportHeight);
        }
    }

    internal void SetText(string Id, string Value)
    {
        if (Disposed || string.IsNullOrEmpty(Id))
        {
            return;
        }
        var SafeValue = Value ?? string.Empty;
        switch (Id)
        {
            case "statusText":
                if (!string.Equals(StatusTextWidget.Text, SafeValue, StringComparison.Ordinal))
                {
                    StatusTextWidget.Text = SafeValue;
                }
                break;
            case "fps":
                if (!string.Equals(FpsTextWidget.Text, SafeValue, StringComparison.Ordinal))
                {
                    FpsTextWidget.Text = SafeValue;
                }
                break;
            case "viewportStats":
                if (!string.Equals(ViewportStatsText.Text, SafeValue, StringComparison.Ordinal))
                {
                    ViewportStatsText.Text = SafeValue;
                }
                break;
            case "viewportHelp":
                if (!string.Equals(ViewportHelpText.Text, SafeValue, StringComparison.Ordinal))
                {
                    ViewportHelpText.Text = SafeValue;
                }
                break;
            case "viewportProjection":
                if (!string.Equals(ViewportProjectionButton.Text, SafeValue, StringComparison.Ordinal))
                {
                    ViewportProjectionButton.Text = SafeValue;
                }
                break;
            case "projectTitle":
                if (!string.Equals(ProjectTitleText, SafeValue, StringComparison.Ordinal))
                {
                    ProjectTitleText = SafeValue;
                    MainTitleBar.Subtitle = BuildSubtitleText();
                }
                break;
            case "dock-tab-label-viewport":
                SetWorldTabTitle(SafeValue);
                break;
        }
    }

    internal void SetWorldTabTitle(string TabTitle)
    {
        if (Disposed)
        {
            return;
        }
        var NextTitle = string.IsNullOrWhiteSpace(TabTitle) ? "World" : TabTitle;
        if (string.Equals(LastWorldTabTitle, NextTitle, StringComparison.Ordinal))
        {
            return;
        }
        LastWorldTabTitle = NextTitle;
        if (!MainDockHost.IsSplitterDragging && !MainDockHost.IsDockDragging)
        {
            SyncDockLayout(Force: true);
        }
    }

    internal void SyncChrome(bool Force = false)
    {
        if (Disposed)
        {
            return;
        }
        SyncMenuBar(Force);
        SyncToolbar(Force);
        SyncViewportCustomBar(Force);
        SyncViewportPlayUi(Force);
        SyncViewportExtensionOverlays(Force);
    }

    internal void SyncViewportModeUi()
    {
        if (Disposed)
        {
            return;
        }
        SyncViewportCustomBar(Force: true);
    }

    internal void SyncDockLayout(bool Force = false)
    {
        if (Disposed)
        {
            return;
        }
        var Layout = Runtime.LayoutSession;
        if (Layout is null)
        {
            return;
        }

        LastWorldTabTitle = Runtime.CurrentWorldTabTitle();
        var DynamicTitles = Runtime.SnapshotDynamicPaneTitles();
        var MainSignature = BuildHostLayoutSignature(Layout.Revision, LastWorldTabTitle, Layout.Document.MainHost.Root, DynamicTitles);
        if ((Force || !string.Equals(MainSignature, LastMainLayoutSignature, StringComparison.Ordinal)) &&
            !MainDockHost.IsSplitterDragging &&
            !MainDockHost.IsDockDragging)
        {
            MainDockHost.InvalidatePaneContent();
            ClearEmbeddedSlotMap(MainEmbeddedBySlot);
            MainDockHost.Bind(Layout.Document.MainHost);
            LastMainLayoutSignature = MainSignature;
        }

        var DesiredFloating = new HashSet<string>(StringComparer.Ordinal);
        foreach (var Floating in Layout.FloatingHosts)
        {
            DesiredFloating.Add(Floating.HostId);
            var FirstPaneId = EditorLayoutValidator.EnumeratePanes(Floating.Root).FirstOrDefault() ?? Floating.HostId;
            var WindowTitle = EditorDockMarkup.PaneLabel(FirstPaneId, LastWorldTabTitle, DynamicTitles);

            FloatingDockWindowShell? WindowShell;
            var Exists = FloatingWindows.TryGetValue(Floating.HostId, out WindowShell);
            if (!Exists || WindowShell is null)
            {
                Runtime.CreateStandaloneDockWindow(Floating.HostId, WindowTitle);
                WindowShell = CreateFloatingWindowShell(Floating.HostId, WindowTitle);
                FloatingWindows[Floating.HostId] = WindowShell;
            }
            else if (!string.Equals(WindowShell.TitleBar.Title, WindowTitle, StringComparison.Ordinal))
            {
                WindowShell.TitleBar.Title = WindowTitle;
            }

            var FloatingSignature = BuildHostLayoutSignature(Layout.Revision, LastWorldTabTitle, Floating.Root, DynamicTitles);
            if ((Force || !string.Equals(FloatingSignature, WindowShell.LastLayoutSignature, StringComparison.Ordinal)) &&
                !WindowShell.DockHost.IsSplitterDragging &&
                !WindowShell.DockHost.IsDockDragging)
            {
                WindowShell.DockHost.InvalidatePaneContent();
                ClearEmbeddedSlotMap(WindowShell.EmbeddedBySlot);
                WindowShell.DockHost.Bind(Floating.Root, Floating.HostId);
                WindowShell.LastLayoutSignature = FloatingSignature;
            }
        }

        foreach (var StaleHostId in FloatingWindows.Keys.Where(Id => !DesiredFloating.Contains(Id)).ToArray())
        {
            DestroyFloatingWindowShell(StaleHostId);
        }
    }

    internal void Update(float DeltaSeconds)
    {
        if (Disposed)
        {
            return;
        }

        float ClientWidth;
        float ClientHeight;
        bool IsMaximized;
        var HasClientSize = NativeUiBridge.TryGetWindowClientSize(
            MainHostId,
            out ClientWidth,
            out ClientHeight,
            out IsMaximized);
        if (HasClientSize && ClientWidth > 1.0f && ClientHeight > 1.0f)
        {
            MainClientWidthValue = ClientWidth;
            MainClientHeightValue = ClientHeight;
            MainTitleBar.IsMaximized = IsMaximized;
            MainHost.Update(DeltaSeconds, ClientWidth, ClientHeight);
            NativeUiBridge.PublishTitleBarCaptionRegions(MainHostId, MainTitleBar, MainHost.EffectiveScale);
        }
        else
        {
            var FallbackWidth = MainClientWidthValue > 1.0f ? MainClientWidthValue : MathF.Max(1.0f, Runtime.InitialWindowWidth);
            var FallbackHeight = MainClientHeightValue > 1.0f ? MainClientHeightValue : MathF.Max(1.0f, Runtime.InitialWindowHeight);
            MainHost.Update(DeltaSeconds, FallbackWidth, FallbackHeight);
            NativeUiBridge.PublishTitleBarCaptionRegions(MainHostId, MainTitleBar, MainHost.EffectiveScale);
        }

        if (FloatingWindows.Count > 0)
        {
            foreach (var Floating in FloatingWindows.Values.ToArray())
            {
                float FloatW;
                float FloatH;
                bool FloatMax;
                var HasFloatSize = NativeUiBridge.TryGetWindowClientSize(
                    Floating.HostId,
                    out FloatW,
                    out FloatH,
                    out FloatMax);
                if (HasFloatSize && FloatW > 1.0f && FloatH > 1.0f)
                {
                    Floating.TitleBar.IsMaximized = FloatMax;
                    Floating.Host.Update(DeltaSeconds, FloatW, FloatH);
                    NativeUiBridge.PublishTitleBarCaptionRegions(Floating.HostId, Floating.TitleBar, Floating.Host.EffectiveScale);
                }
                else
                {
                    Floating.Host.Update(DeltaSeconds, 720.0f, 520.0f);
                    NativeUiBridge.PublishTitleBarCaptionRegions(Floating.HostId, Floating.TitleBar, Floating.Host.EffectiveScale);
                }
            }
        }
    }

    internal void FlushAfterInput()
    {
        if (Disposed || FlushingInput)
        {
            return;
        }
        FlushingInput = true;
        try
        {
            Update(0.0f);
        }
        finally
        {
            FlushingInput = false;
        }
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }
        Disposed = true;

        foreach (var HostId in FloatingWindows.Keys.ToArray())
        {
            DestroyFloatingWindowShell(HostId);
        }

        if (PieUiEmbeddedWidget is not null)
        {
            PieUiEmbeddedWidget.Dispose();
            PieUiEmbeddedWidget = null;
        }

        foreach (var Pair in OverlayEmbeddedBySlot)
        {
            Pair.Value.Dispose();
        }
        OverlayEmbeddedBySlot.Clear();

        foreach (var Pair in MainEmbeddedBySlot)
        {
            Pair.Value.Dispose();
        }
        MainEmbeddedBySlot.Clear();

        MainHost.ClearNativeSubmission();
        Runtime.NativeCanvases.Unregister(MainSlotId);
        MainHost.Root = null;
    }

    private FloatingDockWindowShell CreateFloatingWindowShell(string HostId, string Title)
    {
        var SlotId = "shell." + HostId;
        var FloatingHost = new UiHost(HostId, SlotId);
        FloatingHost.TexturePathResolver = ResolveTexturePath;

        var TitleBar = new UiWindowTitleBarWidget
        {
            Title = Title,
            ShowMinimizeButton = true,
            ShowMaximizeButton = true,
            ShowCloseButton = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        TitleBar.MinimizeRequested += () => NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.Minimize);
        TitleBar.MaximizeRequested += () => NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.MaximizeOrRestore);
        TitleBar.CloseRequested += () => NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.Close);

        var DockHost = new RetainedDockHostWidget
        {
            Id = "workspace",
            SemanticId = "workspace",
            PaneTitleResolver = ResolvePaneTitle,
            PaneCanClose = PaneId => !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal),
            PaneCanFloat = PaneId => !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal),
        };
        AttachDockHostEvents(DockHost);

        var Shell = new FloatingDockWindowShell(HostId, SlotId, FloatingHost, TitleBar, DockHost);
        DockHost.PaneContentFactory = PaneId => CreatePaneWidgetForHost(Shell.EmbeddedBySlot, PaneId);

        var WindowStack = new VerticalStackWidget
        {
            Id = "dockWindow",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = WindowBackgroundColor,
            },
        };
        WindowStack.AddChild(TitleBar);
        WindowStack.AddChild(DockHost);

        var RootOverlay = new OverlayWidget
        {
            Id = "dock-window-root",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        RootOverlay.AddChild(WindowStack);
        RootOverlay.AddChild(new UiTooltipOverlayWidget());

        FloatingHost.Root = RootOverlay;
        Runtime.NativeCanvases.Register(
            SlotId,
            FloatingHost,
            AfterInputFlush: HandleAfterInputFlush);
        return Shell;
    }

    private void DestroyFloatingWindowShell(string HostId)
    {
        FloatingDockWindowShell? Shell;
        if (FloatingWindows.TryGetValue(HostId, out Shell))
        {
            FloatingWindows.Remove(HostId);
            if (Shell is not null)
            {
                Shell.Dispose();
                Runtime.NativeCanvases.Unregister(Shell.SlotId);
            }
        }
        Runtime.DestroyStandaloneDockWindow(HostId);
    }

    private void HandleAfterInputFlush()
    {
        if (Disposed || FlushingInput)
        {
            return;
        }
        FlushingInput = true;
        try
        {
            Runtime.FlushRetainedInputUi();
            Update(0.0f);
        }
        finally
        {
            FlushingInput = false;
        }
    }

    private void AttachDockHostEvents(RetainedDockHostWidget DockHost)
    {
        DockHost.SplitResizeCommitted += (HostId, Ratios) =>
        {
            if (Ratios.Count > 0)
            {
                Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                    EditorLayoutCommandKind.ResizeSplit,
                    TargetHostId: HostId,
                    SplitRatios: Ratios));
            }
        };
        DockHost.TabActivated += (HostId, GroupId, PaneId) =>
        {
            if (EditorPaneIds.IsContentManager(PaneId))
            {
                Runtime.ActivateContentManagerFromShell(PaneId);
            }
            Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                EditorLayoutCommandKind.ActivateTab,
                PaneId,
                TargetGroupId: GroupId,
                TargetHostId: HostId));
        };
        DockHost.PaneCloseRequested += PaneId =>
        {
            Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                EditorLayoutCommandKind.HidePane,
                PaneId));
        };
        DockHost.FloatingTearOffRequested += Args =>
        {
            Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                EditorLayoutCommandKind.DetachToFloating,
                Args.PaneId));
        };
        DockHost.DockDropRequested += HandleDockDrop;
    }

    private void HandleDockDrop(RetainedDockDropEventArgs Args)
    {
        if (Args.Zone == RetainedDockDropZone.Detach ||
            string.Equals(Args.TargetHostId, "none", StringComparison.Ordinal))
        {
            return;
        }
        if (Args.Zone == RetainedDockDropZone.Center)
        {
            var Current = Runtime.FindPaneGroupInternal(Args.PaneId);
            var Kind = string.Equals(Current.HostId, Args.TargetHostId, StringComparison.Ordinal) &&
                string.Equals(Current.GroupId, Args.TargetId, StringComparison.Ordinal)
                ? EditorLayoutCommandKind.ReorderTab
                : EditorLayoutCommandKind.MergeIntoCenter;
            Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                Kind,
                Args.PaneId,
                TargetGroupId: Args.TargetId,
                Index: Args.InsertionIndex,
                TargetHostId: Args.TargetHostId));
            return;
        }

        DockEdge? Edge = Args.Zone switch
        {
            RetainedDockDropZone.Left => DockEdge.Left,
            RetainedDockDropZone.Right => DockEdge.Right,
            RetainedDockDropZone.Top => DockEdge.Top,
            RetainedDockDropZone.Bottom => DockEdge.Bottom,
            _ => null,
        };
        if (Edge.HasValue)
        {
            Runtime.ApplyLayoutCommandFromShell(new EditorLayoutCommand(
                EditorLayoutCommandKind.SplitAtEdge,
                Args.PaneId,
                TargetNodeId: Args.TargetId,
                Edge: Edge.Value,
                Ratio: 0.25f,
                TargetHostId: Args.TargetHostId));
        }
    }

    private UiWidget? CreatePaneWidgetForHost(
        Dictionary<string, UiEmbeddedHostWidget> SlotMap,
        string PaneId)
    {
        if (string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal))
        {
            return ViewportPaneRoot;
        }
        if (string.Equals(PaneId, EditorPaneIds.Hierarchy, StringComparison.Ordinal))
        {
            return CreateEmbeddedPane(
                SlotMap,
                EditorBuiltInRetainedTools.HierarchySlotId,
                Runtime.BuiltInRetainedTools.HierarchyUiHost,
                EditorBuiltInRetainedTools.HierarchyElementId);
        }
        if (string.Equals(PaneId, EditorPaneIds.Inspector, StringComparison.Ordinal))
        {
            return CreateEmbeddedPane(
                SlotMap,
                EditorBuiltInRetainedTools.InspectorSlotId,
                Runtime.BuiltInRetainedTools.InspectorUiHost,
                EditorBuiltInRetainedTools.InspectorElementId);
        }
        if (string.Equals(PaneId, EditorPaneIds.Console, StringComparison.Ordinal))
        {
            return CreateEmbeddedPane(
                SlotMap,
                EditorBuiltInRetainedTools.ConsoleSlotId,
                Runtime.BuiltInRetainedTools.ConsoleUiHost,
                EditorBuiltInRetainedTools.ConsoleElementId);
        }
        if (string.Equals(PaneId, EditorPaneIds.Logs, StringComparison.Ordinal))
        {
            return CreateEmbeddedPane(
                SlotMap,
                EditorBuiltInRetainedTools.LogsSlotId,
                Runtime.BuiltInRetainedTools.LogsUiHost,
                EditorBuiltInRetainedTools.LogsElementId);
        }
        if (EditorPaneIds.IsContentManager(PaneId))
        {
            return CreateEmbeddedPane(
                SlotMap,
                EditorBuiltInRetainedTools.ContentSlotId(PaneId),
                Runtime.BuiltInRetainedTools.GetContentManagerUiHost(PaneId),
                EditorBuiltInRetainedTools.ContentElementId(PaneId));
        }

        string DynamicSlotId;
        string DynamicElementId;
        UiHost? DynamicHost;
        if (Runtime.TryGetDynamicPaneHost(PaneId, out DynamicSlotId, out DynamicElementId, out DynamicHost))
        {
            return CreateEmbeddedPane(SlotMap, DynamicSlotId, DynamicHost, DynamicElementId);
        }
        return null;
    }

    private UiWidget? CreateEmbeddedPane(
        Dictionary<string, UiEmbeddedHostWidget> SlotMap,
        string SlotId,
        UiHost? ChildHost,
        string ElementId)
    {
        if (ChildHost is null)
        {
            return null;
        }
        var Embedded = new UiEmbeddedHostWidget(
            SlotId,
            ChildHost,
            ElementId,
            Runtime.NativeCanvases.HandlePointer,
            Runtime.NativeCanvases.HandleKey);
        SlotMap[SlotId] = Embedded;
        return Embedded;
    }

    private string ResolvePaneTitle(string PaneId)
    {
        var DynamicTitles = Runtime.SnapshotDynamicPaneTitles();
        return EditorDockMarkup.PaneLabel(PaneId, LastWorldTabTitle, DynamicTitles);
    }

    private void SyncMenuBar(bool Force)
    {
        var OrderedMenus = Runtime.Menus.OrderedMenus();
        var SignatureBuilder = new StringBuilder();
        for (var Index = 0; Index < OrderedMenus.Count; Index++)
        {
            var Menu = OrderedMenus[Index];
            SignatureBuilder.Append(Menu.Id).Append('=').Append(Menu.Label).Append('|');
        }
        var Signature = SignatureBuilder.ToString();
        if (!Force && string.Equals(Signature, LastMenuSignature, StringComparison.Ordinal))
        {
            return;
        }
        if (MenuBar.IsMenuOpen && string.Equals(Signature, LastMenuSignature, StringComparison.Ordinal))
        {
            return;
        }
        LastMenuSignature = Signature;

        var Entries = new List<UiMenuBarEntry>(OrderedMenus.Count);
        for (var Index = 0; Index < OrderedMenus.Count; Index++)
        {
            var Menu = OrderedMenus[Index];
            var MenuId = Menu.Id;
            Entries.Add(new UiMenuBarEntry(
                MenuId,
                Menu.Label,
                () => BuildMenuPopupItems(MenuId),
                Enabled: true,
                ItemId: "menu-root-" + MenuId,
                PopupId: "menu-popup-" + MenuId));
        }
        MenuBar.SetEntries(Entries);
    }

    private IReadOnlyList<UiPopupMenuItem> BuildMenuPopupItems(string MenuId)
    {
        var Items = new List<UiPopupMenuItem>();
        var Categories = Runtime.Menus.OrderedCategories(MenuId);
        for (var CatIndex = 0; CatIndex < Categories.Count; CatIndex++)
        {
            var Category = Categories[CatIndex];
            var MenuItems = Runtime.Menus.OrderedItems(MenuId, Category.Id);
            var ResolvedCommands = new List<EditorCommand>();
            for (var ItemIndex = 0; ItemIndex < MenuItems.Count; ItemIndex++)
            {
                EditorCommand? Command;
                if (Runtime.Commands.TryGet(MenuItems[ItemIndex].CommandId, out Command!) && Command is not null)
                {
                    ResolvedCommands.Add(Command);
                }
            }
            if (ResolvedCommands.Count == 0)
            {
                continue;
            }
            var SurfaceId = $"menu-{MenuId}-category-{Category.Id}";
            Items.Add(new UiPopupMenuItem(
                Category.Label,
                OnInvoke: null,
                Enabled: false,
                IsSeparator: false,
                Shortcut: null,
                Children: null,
                Checked: false,
                IsSectionHeader: true,
                Id: SurfaceId,
                Action: null));
            for (var CmdIndex = 0; CmdIndex < ResolvedCommands.Count; CmdIndex++)
            {
                var Command = ResolvedCommands[CmdIndex];
                var Enabled = Runtime.Commands.CanExecute(Command, Runtime.CommandContext);
                var Checked = Command.GetChecked is not null &&
                    Runtime.Commands.IsChecked(Command, Runtime.CommandContext);
                var Label = Runtime.ResolveCommandLabel(Command, Command.Label);
                var Action = "editor.command:" + Command.Id;
                var ItemId = SurfaceId + "-command-" + Command.Id;
                Items.Add(new UiPopupMenuItem(
                    Label,
                    OnInvoke: Enabled ? () => Runtime.InvokeUiAction(Action) : null,
                    Enabled: Enabled,
                    IsSeparator: false,
                    Shortcut: ResolveCommandShortcutLabel(Command.Id),
                    Children: null,
                    Checked: Checked,
                    IsSectionHeader: false,
                    Id: ItemId,
                    Action: Enabled ? Action : null));
            }
        }
        if (Items.Count == 0)
        {
            Items.Add(new UiPopupMenuItem("No commands", Enabled: false));
        }
        return Items;
    }

    private string? ResolveCommandShortcutLabel(string CommandId)
    {
        foreach (var Binding in Runtime.Shortcuts.Bindings())
        {
            if (string.Equals(Binding.CommandId, CommandId, StringComparison.Ordinal) && Binding.Shortcut.IsBound)
            {
                return Binding.Shortcut.Describe();
            }
        }
        return null;
    }

    private void SyncToolbar(bool Force)
    {
        var Signature = BuildToolbarSignature();
        if (!Force && string.Equals(Signature, LastToolbarSignature, StringComparison.Ordinal))
        {
            return;
        }
        LastToolbarSignature = Signature;

        RebuildToolbarRegion(ToolbarLeft, EditorToolbarAlignment.Left);
        RebuildToolbarRegion(ToolbarCenter, EditorToolbarAlignment.Center);
        RebuildToolbarRegion(ToolbarRight, EditorToolbarAlignment.Right);
    }

    private string BuildToolbarSignature()
    {
        var Builder = new StringBuilder(256);
        AppendToolbarAlignmentSignature(Builder, EditorToolbarAlignment.Left);
        Builder.Append("||");
        AppendToolbarAlignmentSignature(Builder, EditorToolbarAlignment.Center);
        Builder.Append("||");
        AppendToolbarAlignmentSignature(Builder, EditorToolbarAlignment.Right);
        return Builder.ToString();
    }

    private void AppendToolbarAlignmentSignature(StringBuilder Builder, EditorToolbarAlignment Alignment)
    {
        var Categories = Runtime.Toolbar.OrderedCategories(Alignment);
        for (var CatIndex = 0; CatIndex < Categories.Count; CatIndex++)
        {
            var Category = Categories[CatIndex];
            Builder.Append(Category.Id).Append(':');
            var Tools = Runtime.Toolbar.OrderedTools(Category.Id);
            for (var ToolIndex = 0; ToolIndex < Tools.Count; ToolIndex++)
            {
                var Tool = Tools[ToolIndex];
                var Commands = ResolveToolbarCommands(Tool);
                if (Commands.Length == 0)
                {
                    continue;
                }
                var Enabled = false;
                var Checked = false;
                for (var CmdIndex = 0; CmdIndex < Commands.Length; CmdIndex++)
                {
                    if (Runtime.Commands.CanExecute(Commands[CmdIndex], Runtime.CommandContext))
                    {
                        Enabled = true;
                    }
                    if (Commands.Length == 1 && Commands[CmdIndex].GetChecked is not null &&
                        Runtime.Commands.IsChecked(Commands[CmdIndex], Runtime.CommandContext))
                    {
                        Checked = true;
                    }
                }
                var Label = Runtime.ResolveToolbarToolLabel(Tool);
                var Icon = Runtime.ResolveToolbarToolIcon(Tool) ?? string.Empty;
                var Shortcut = Commands.Length == 1
                    ? (ResolveCommandShortcutLabel(Commands[0].Id) ?? string.Empty)
                    : string.Empty;
                Builder.Append(Tool.Id).Append('=')
                    .Append(Label).Append('/')
                    .Append(Icon).Append('/')
                    .Append(Shortcut).Append('/')
                    .Append(Enabled ? '1' : '0')
                    .Append(Checked ? '1' : '0')
                    .Append(';');
            }
        }
    }

    private void RebuildToolbarRegion(HorizontalStackWidget Container, EditorToolbarAlignment Alignment)
    {
        Container.ClearChildren();
        var Categories = Runtime.Toolbar.OrderedCategories(Alignment);
        var CategoryRendered = 0;
        for (var CatIndex = 0; CatIndex < Categories.Count; CatIndex++)
        {
            var Category = Categories[CatIndex];
            var Tools = Runtime.Toolbar.OrderedTools(Category.Id);
            var BuiltTools = new List<UiWidget>();
            for (var ToolIndex = 0; ToolIndex < Tools.Count; ToolIndex++)
            {
                var Widget = CreateToolbarToolWidget(Tools[ToolIndex]);
                if (Widget is not null)
                {
                    BuiltTools.Add(Widget);
                }
            }
            if (BuiltTools.Count == 0)
            {
                continue;
            }
            if (CategoryRendered > 0)
            {
                Container.AddChild(CreateToolbarSeparator());
            }
            for (var Index = 0; Index < BuiltTools.Count; Index++)
            {
                Container.AddChild(BuiltTools[Index]);
            }
            CategoryRendered++;
        }
    }

    private UiWidget? CreateToolbarToolWidget(EditorToolbarTool Tool)
    {
        var Commands = ResolveToolbarCommands(Tool);
        if (Commands.Length == 0)
        {
            return null;
        }
        var Enabled = false;
        for (var Index = 0; Index < Commands.Length; Index++)
        {
            if (Runtime.Commands.CanExecute(Commands[Index], Runtime.CommandContext))
            {
                Enabled = true;
                break;
            }
        }
        var IsChecked = Commands.Length == 1 &&
            Commands[0].GetChecked is not null &&
            Runtime.Commands.IsChecked(Commands[0], Runtime.CommandContext);
        var Label = Runtime.ResolveToolbarToolLabel(Tool);
        var Icon = Runtime.ResolveToolbarToolIcon(Tool);
        var ButtonId = "toolbar-tool-" + Tool.Id;
        var IsMcp = string.Equals(Tool.Id, "mcp", StringComparison.Ordinal);

        var Style = IsMcp
            ? ToolbarMcpButtonStyle
            : (IsChecked ? ToolbarCheckedButtonStyle : ToolbarButtonStyle);

        var DisplayText = Icon is not null
            ? (Commands.Length > 1 ? "v" : string.Empty)
            : (Commands.Length > 1 ? Label + " v" : Label);

        var Button = new ButtonWidget
        {
            Id = ButtonId,
            SemanticId = ButtonId,
            Text = DisplayText,
            ImageAsset = Icon is not null ? EditorResourceUris.IconSource(Icon) : string.Empty,
            Tooltip = Tool.Tooltip ?? Label,
            Enabled = Enabled,
            IsSelected = IsChecked,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(28.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };

        if (Commands.Length == 1)
        {
            var ShortcutLabel = ResolveCommandShortcutLabel(Commands[0].Id);
            if (!string.IsNullOrEmpty(ShortcutLabel))
            {
                var BaseTooltip = Tool.Tooltip ?? Label;
                if (!BaseTooltip.Contains(ShortcutLabel, StringComparison.Ordinal))
                {
                    Button.Tooltip = $"{BaseTooltip} ({ShortcutLabel})";
                }
            }
            var Action = "editor.command:" + Commands[0].Id;
            if (Enabled)
            {
                Button.ActionName = Action;
                Button.Clicked += () => Runtime.InvokeUiAction(Action);
            }
        }
        else if (Enabled)
        {
            var CapturedTool = Tool;
            var CapturedCommands = Commands;
            Button.Clicked += () => OpenToolbarDropdown(Button, CapturedTool, CapturedCommands);
        }

        return Button;
    }

    private void OpenToolbarDropdown(
        ButtonWidget Anchor,
        EditorToolbarTool Tool,
        EditorCommand[] Commands)
    {
        var Items = new List<UiPopupMenuItem>(Commands.Length);
        var SurfaceId = "toolbar-" + Tool.Id;
        for (var Index = 0; Index < Commands.Length; Index++)
        {
            var Command = Commands[Index];
            var Enabled = Runtime.Commands.CanExecute(Command, Runtime.CommandContext);
            var Checked = Command.GetChecked is not null &&
                Runtime.Commands.IsChecked(Command, Runtime.CommandContext);
            var Label = Runtime.ResolveCommandLabel(Command, Command.Label);
            var Action = "editor.command:" + Command.Id;
            Items.Add(new UiPopupMenuItem(
                Label,
                OnInvoke: Enabled ? () => Runtime.InvokeUiAction(Action) : null,
                Enabled: Enabled,
                IsSeparator: false,
                Shortcut: ResolveCommandShortcutLabel(Command.Id),
                Children: null,
                Checked: Checked,
                IsSectionHeader: false,
                Id: SurfaceId + "-command-" + Command.Id,
                Action: Enabled ? Action : null));
        }
        var Popup = new UiPopupMenuWidget(Items, "toolbar-popup-" + Tool.Id);
        MainHost.OpenPopup(Popup, Anchor.ArrangedBounds);
        MainHost.Focus(Popup);
    }

    private EditorCommand[] ResolveToolbarCommands(EditorToolbarTool Tool)
    {
        var Result = new List<EditorCommand>(Tool.CommandIds.Count);
        for (var Index = 0; Index < Tool.CommandIds.Count; Index++)
        {
            EditorCommand? Command;
            if (Runtime.Commands.TryGet(Tool.CommandIds[Index], out Command!) && Command is not null)
            {
                Result.Add(Command);
            }
        }
        return Result.ToArray();
    }

    private void SyncViewportCustomBar(bool Force)
    {
        var Markup = Runtime.CustomBars.BuildMarkup(EditorCustomBarRegistry.ViewportSurfaceId);
        if (!Force && string.Equals(Markup, LastViewportCustomBarMarkup, StringComparison.Ordinal))
        {
            return;
        }
        LastViewportCustomBarMarkup = Markup;
        ViewportCustomBarRow.ClearChildren();

        XElement Root;
        try
        {
            Root = XElement.Parse(Markup);
        }
        catch
        {
            return;
        }

        var ButtonIndex = 0;
        foreach (var GroupElement in Root.Elements("div"))
        {
            var GroupPanel = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = CustomBarGroupBackgroundColor,
                    BorderColor = CustomBarGroupBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.All(3.0f),
                },
            };
            var GroupRow = new HorizontalStackWidget
            {
                Gap = 3.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                },
            };

            var AddedAny = false;
            foreach (var ButtonElement in GroupElement.Descendants("button"))
            {
                var Classes = ButtonElement.Attribute("class")?.Value ?? string.Empty;
                var IsChecked = HasCssClass(Classes, "checked");
                var IsDisabled = HasCssClass(Classes, "disabled") ||
                    ButtonElement.Attribute("disabled") is not null;
                var Action = ButtonElement.Attribute("data-action")?.Value ??
                    ButtonElement.Attribute("action")?.Value ??
                    string.Empty;
                var Tooltip = ButtonElement.Attribute("title")?.Value ?? string.Empty;
                var ImageSrc = ButtonElement.Element("img")?.Attribute("src")?.Value ?? string.Empty;
                var Text = string.Concat(ButtonElement.Nodes().OfType<XText>().Select(Node => Node.Value)).Trim();
                var ExplicitId = ButtonElement.Attribute("id")?.Value;
                var ButtonId = !string.IsNullOrWhiteSpace(ExplicitId)
                    ? ExplicitId
                    : BuildCustomBarButtonId(Action, ButtonIndex);
                ButtonIndex++;

                var Button = new ButtonWidget
                {
                    Id = ButtonId,
                    SemanticId = ButtonId,
                    Text = Text,
                    ImageAsset = ImageSrc,
                    Tooltip = Tooltip,
                    Enabled = !IsDisabled,
                    IsSelected = IsChecked,
                    Style = IsChecked ? CustomBarCheckedButtonStyle : CustomBarButtonStyle,
                    Slot = new UiLayoutSlot
                    {
                        Width = string.IsNullOrEmpty(Text) && !string.IsNullOrEmpty(ImageSrc)
                            ? UiAxisSize.Fixed(28.0f)
                            : UiAxisSize.Auto,
                        Height = UiAxisSize.Fixed(26.0f),
                    },
                };
                if (!IsDisabled && !string.IsNullOrEmpty(Action))
                {
                    var CapturedAction = Action;
                    Button.ActionName = CapturedAction;
                    Button.Clicked += () => Runtime.InvokeUiAction(CapturedAction);
                }
                GroupRow.AddChild(Button);
                AddedAny = true;
            }

            if (AddedAny)
            {
                GroupPanel.AddChild(GroupRow);
                ViewportCustomBarRow.AddChild(GroupPanel);
            }
        }
    }

    private void SyncViewportPlayUi(bool Force)
    {
        var Visible = Runtime.PieUiHost.HasVisibleScreens;
        if (!Force && Visible == LastPlayUiVisible)
        {
            return;
        }
        LastPlayUiVisible = Visible;

        if (Visible)
        {
            if (PieUiEmbeddedWidget is null)
            {
                PieUiEmbeddedWidget = new UiEmbeddedHostWidget(
                    EditorPieUiScreenHost.CanvasSlotId,
                    Runtime.PieUiHost.CanvasHost,
                    "playUiCanvas",
                    Runtime.NativeCanvases.HandlePointer,
                    Runtime.NativeCanvases.HandleKey);
                ViewportPlayUiOverlay.AddChild(PieUiEmbeddedWidget);
            }
            ViewportPlayUiOverlay.Visible = true;
        }
        else
        {
            ViewportPlayUiOverlay.Visible = false;
            if (PieUiEmbeddedWidget is not null)
            {
                ViewportPlayUiOverlay.RemoveChild(PieUiEmbeddedWidget);
                PieUiEmbeddedWidget.Dispose();
                PieUiEmbeddedWidget = null;
            }
        }
    }

    private void SyncViewportExtensionOverlays(bool Force)
    {
        var Overlays = Runtime.SnapshotVisibleViewportOverlays();
        var Builder = new StringBuilder();
        for (var Index = 0; Index < Overlays.Count; Index++)
        {
            var Item = Overlays[Index];
            Builder.Append(Item.OverlayId).Append(':')
                .Append((int)Item.Anchor).Append(':')
                .Append(Item.Width.ToString(CultureInfo.InvariantCulture)).Append('x')
                .Append(Item.Height.ToString(CultureInfo.InvariantCulture)).Append('@')
                .Append(RuntimeHelpers.GetHashCode(Item.CanvasHost).ToString(CultureInfo.InvariantCulture))
                .Append('|');
        }
        var Signature = Builder.ToString();
        if (!Force && string.Equals(Signature, LastExtensionOverlaysSignature, StringComparison.Ordinal))
        {
            return;
        }
        LastExtensionOverlaysSignature = Signature;

        foreach (var Pair in OverlayEmbeddedBySlot)
        {
            Pair.Value.Dispose();
        }
        OverlayEmbeddedBySlot.Clear();
        ViewportExtensionOverlaysCanvas.ClearChildren();

        if (Overlays.Count == 0)
        {
            ViewportExtensionOverlaysCanvas.Visible = false;
            return;
        }

        ViewportExtensionOverlaysCanvas.Visible = true;
        for (var Index = 0; Index < Overlays.Count; Index++)
        {
            var Item = Overlays[Index];
            var AnchorX = Item.Anchor is EditorViewportOverlayAnchor.TopRight or EditorViewportOverlayAnchor.BottomRight
                ? 1.0f : 0.0f;
            var AnchorY = Item.Anchor is EditorViewportOverlayAnchor.BottomLeft or EditorViewportOverlayAnchor.BottomRight
                ? 1.0f : 0.0f;
            var OffsetX = AnchorX > 0.5f ? -17.0f : 17.0f;
            var OffsetY = AnchorY > 0.5f ? -12.0f : 46.0f;

            var Embedded = new UiEmbeddedHostWidget(
                Item.SlotId,
                Item.CanvasHost,
                Item.ElementId,
                Runtime.NativeCanvases.HandlePointer,
                Runtime.NativeCanvases.HandleKey);
            Embedded.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(Item.Width),
                Height = UiAxisSize.Fixed(Item.Height),
                AnchorX = AnchorX,
                AnchorY = AnchorY,
                OffsetX = OffsetX,
                OffsetY = OffsetY,
                ClipContent = true,
            };
            OverlayEmbeddedBySlot[Item.SlotId] = Embedded;
            ViewportExtensionOverlaysCanvas.AddChild(Embedded);
        }
    }

    private string BuildSubtitleText()
    {
        return $"{ProjectTitleText}   {EngineVersionLabel}";
    }

    private string? ResolveTexturePath(string AssetUriOrPath)
    {
        return UiEditorHostBridge.ResolveTexturePath(Runtime.Assets, AssetUriOrPath);
    }

    private static bool TryReadLiveEmbeddedBounds(
        UiHost ShellHost,
        UiEmbeddedHostWidget? Embedded,
        out UiRect Bounds)
    {
        Bounds = default;
        if (Embedded is null || Embedded.Parent is null || !Embedded.Visible)
        {
            return false;
        }
        var Raw = Embedded.ArrangedBounds;
        if (Raw.Width <= 1.0f || Raw.Height <= 1.0f)
        {
            return false;
        }
        var Scale = MathF.Max(0.01f, ShellHost.EffectiveScale);
        Bounds = new UiRect(
            Raw.X * Scale,
            Raw.Y * Scale,
            Raw.Width * Scale,
            Raw.Height * Scale);
        return true;
    }

    private static void ClearEmbeddedSlotMap(Dictionary<string, UiEmbeddedHostWidget> SlotMap)
    {
        foreach (var Pair in SlotMap)
        {
            Pair.Value.Dispose();
        }
        SlotMap.Clear();
    }

    private string BuildHostLayoutSignature(
        long Revision,
        string WorldTabTitle,
        DockNodeState Root,
        IReadOnlyDictionary<string, string>? DynamicTitles)
    {
        var Builder = new StringBuilder(128);
        Builder.Append(Revision.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(WorldTabTitle)
            .Append('|');
        AppendNodeSignature(Builder, Root, DynamicTitles);
        return Builder.ToString();
    }

    private void AppendNodeSignature(
        StringBuilder Builder,
        DockNodeState Node,
        IReadOnlyDictionary<string, string>? DynamicTitles)
    {
        Builder.Append(Node.NodeId).Append(':').Append((int)Node.Kind).Append(':');
        if (Node.Kind == DockNodeKind.Split)
        {
            Builder.Append(Node.Orientation?.ToString() ?? string.Empty)
                .Append('=')
                .Append((Node.Ratio ?? 0.5f).ToString("0.####", CultureInfo.InvariantCulture))
                .Append('(');
            if (Node.First is not null)
            {
                AppendNodeSignature(Builder, Node.First, DynamicTitles);
            }
            Builder.Append(',');
            if (Node.Second is not null)
            {
                AppendNodeSignature(Builder, Node.Second, DynamicTitles);
            }
            Builder.Append(')');
            return;
        }
        if (Node.TabGroup is not null)
        {
            Builder.Append(Node.TabGroup.GroupId)
                .Append('[')
                .Append(Node.TabGroup.ActivePaneId)
                .Append(':');
            for (var Index = 0; Index < Node.TabGroup.Panes.Count; Index++)
            {
                var PaneId = Node.TabGroup.Panes[Index].PaneId;
                Builder.Append(PaneId);
                string? DynamicTitle;
                if (DynamicTitles is not null && DynamicTitles.TryGetValue(PaneId, out DynamicTitle))
                {
                    Builder.Append('=').Append(DynamicTitle);
                }
                string DynamicSlotId;
                string DynamicElementId;
                UiHost? DynamicHost;
                if (Runtime.TryGetDynamicPaneHost(PaneId, out DynamicSlotId, out DynamicElementId, out DynamicHost) &&
                    DynamicHost is not null)
                {
                    Builder.Append('@').Append(RuntimeHelpers.GetHashCode(DynamicHost).ToString(CultureInfo.InvariantCulture));
                }
                Builder.Append(';');
            }
            Builder.Append(']');
        }
    }

    private static string BuildCustomBarButtonId(string Action, int Index)
    {
        const string CommandPrefix = "editor.command:";
        if (Action.StartsWith(CommandPrefix, StringComparison.Ordinal))
        {
            return "viewport-custom-" + Action[CommandPrefix.Length..];
        }
        return "viewport-custom-" + Index.ToString(CultureInfo.InvariantCulture);
    }

    private static bool HasCssClass(string ClassList, string Token)
    {
        if (string.IsNullOrWhiteSpace(ClassList))
        {
            return false;
        }
        var Parts = ClassList.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var Index = 0; Index < Parts.Length; Index++)
        {
            if (string.Equals(Parts[Index], Token, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static PanelWidget CreateTransparentSpacer()
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
    }

    private static PanelWidget CreateDivider(UiColor Color)
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = Color,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
    }

    private static PanelWidget CreateToolbarSeparator()
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(1.0f),
                Height = UiAxisSize.Fixed(20.0f),
                VerticalAlignment = UiAlignment.Center,
                Margin = new UiThickness(4.0f, 0.0f, 4.0f, 0.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SeparatorColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
    }

    private static UiInteractiveStyle CreateButtonStyle(
        string StyleId,
        UiColor NormalBg,
        UiColor NormalBorder,
        UiColor NormalText,
        UiColor HoverBg,
        UiColor HoverBorder,
        UiColor PressedBg,
        UiColor PressedBorder,
        UiColor DisabledBg,
        UiColor DisabledBorder,
        UiColor DisabledText,
        UiFontRole FontRole,
        float FontSize,
        UiThickness Padding)
    {
        return new UiInteractiveStyle
        {
            StyleId = StyleId,
            TargetKind = "Button",
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(NormalBg),
                BorderColor = NormalBorder,
                TextColor = NormalText,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(HoverBg),
                BorderColor = HoverBorder,
                TextColor = UiColor.White,
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(PressedBg),
                BorderColor = PressedBorder,
                TextColor = UiColor.White,
            },
            Disabled = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(DisabledBg),
                BorderColor = DisabledBorder,
                TextColor = DisabledText,
            },
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            FontRole = FontRole,
            FontSize = FontSize,
            Padding = Padding,
            TransitionSeconds = 0.05f,
        };
    }
}
