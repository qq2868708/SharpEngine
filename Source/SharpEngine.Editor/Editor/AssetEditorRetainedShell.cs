using System.Globalization;
using System.Net;
using System.Text;
using SharpEngine.Editor.Layout;
using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Retained native-window shell for an Asset Editor top-level window and its
/// owned floating dock windows. Replaces AssetEditorWindow.rml and DockWindow.rml with
/// zero edits to individual IAssetEditorInstance implementations.</summary>
internal sealed class AssetEditorRetainedShell : IDisposable
{
    private const float DefaultMainWidth = 1280.0f;
    private const float DefaultMainHeight = 760.0f;
    private const float DefaultFloatingWidth = 520.0f;
    private const float DefaultFloatingHeight = 620.0f;
    private const float ToolbarHeight = 36.0f;
    private const float StatusBarHeight = 24.0f;
    private const float ViewportFooterHeight = 28.0f;
    private const float DefaultCompositeBarHeight = 50.0f;

    private static readonly UiColor WindowBgColor = new(23, 26, 32, 255);
    private static readonly UiColor ToolbarBgColor = new(37, 42, 50, 255);
    private static readonly UiColor ToolbarBorderColor = new(17, 20, 25, 255);
    private static readonly UiColor StatusBarBgColor = new(27, 32, 39, 255);
    private static readonly UiColor StatusBarBorderColor = new(16, 19, 24, 255);
    private static readonly UiColor StatusTextColor = new(142, 160, 181, 255);
    private static readonly UiColor ViewportFooterBgColor = new(21, 27, 35, 255);
    private static readonly UiColor ViewportFooterBorderColor = new(37, 46, 59, 255);
    private static readonly UiColor ViewportFooterTitleColor = new(156, 172, 192, 255);
    private static readonly UiColor ViewportFooterHelpColor = new(100, 117, 139, 255);
    private static readonly UiColor EmptyPaneBgColor = new(18, 22, 29, 255);

    private static readonly UiInteractiveStyle ToolbarButtonStyle = new()
    {
        StyleId = "asset-editor.shell.toolbar-button",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(46, 52, 62, 255)),
            BorderColor = new UiColor(64, 73, 86, 255),
            TextColor = new UiColor(230, 237, 243, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(58, 66, 80, 255)),
            BorderColor = new UiColor(92, 110, 134, 255),
            TextColor = new UiColor(242, 246, 252, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 46, 56, 255)),
            BorderColor = new UiColor(56, 139, 253, 255),
            TextColor = new UiColor(242, 246, 252, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(33, 38, 46, 255)),
            BorderColor = new UiColor(45, 52, 64, 255),
            TextColor = new UiColor(112, 122, 136, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(8.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle FooterFocusButtonStyle = new()
    {
        StyleId = "asset-editor.shell.viewport-focus",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(34, 42, 54, 255)),
            BorderColor = new UiColor(54, 66, 82, 255),
            TextColor = new UiColor(214, 224, 236, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(46, 58, 74, 255)),
            BorderColor = new UiColor(84, 130, 178, 255),
            TextColor = new UiColor(240, 246, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 36, 46, 255)),
            BorderColor = new UiColor(56, 139, 253, 255),
            TextColor = new UiColor(240, 246, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 42, 255)),
            BorderColor = new UiColor(42, 49, 60, 255),
            TextColor = new UiColor(104, 114, 128, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 10.5f,
        Padding = UiThickness.Symmetric(8.0f, 1.0f),
        TransitionSeconds = 0.05f,
    };

    private sealed class ToolbarButtonBinding
    {
        public ToolbarButtonBinding(ButtonWidget Button, string Action)
        {
            this.Button = Button;
            this.Action = Action;
        }

        public ButtonWidget Button
        {
            get;
        }

        public string Action
        {
            get;
        }
    }

    private sealed class MountedPaneState
    {
        public MountedPaneState(string PaneId, PanelWidget Wrapper)
        {
            this.PaneId = PaneId;
            this.Wrapper = Wrapper;
        }

        public string PaneId
        {
            get;
        }

        public PanelWidget Wrapper
        {
            get;
        }

        public string OwningHostId = string.Empty;
        public string StructuralKey = string.Empty;
        public TextWidget? FooterTitleWidget;
        public UiEmbeddedHostWidget? EmbeddedWidget;
        public RetainedViewport3DWidget? Viewport3DWidget;
    }

    private sealed class FloatingWindowShell
    {
        public FloatingWindowShell(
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

        public long BoundLayoutRevision = -1;
        public bool HasSeenClientSize;
        public bool LastIsMaximized;
    }

    private readonly record struct NativeCanvasSpec(string ElementId, string SlotId);
    private readonly record struct Viewport3DSpec(string ElementId, string Kind, bool PointerInput, string FooterTitle);

    private readonly record struct ParsedPaneDescriptor(
        NativeCanvasSpec? NativeCanvas,
        Viewport3DSpec? Viewport3D,
        float CompositeBarHeight,
        string StructuralKey);

    private readonly EditorRuntime Runtime;
    private readonly AssetEditorHost Owner;
    private readonly IAssetEditorInstance Instance;
    private readonly IReadOnlyDictionary<string, AssetEditorPaneDefinition> Panes;
    private readonly string RootId;
    private readonly string MainSlotId;
    private readonly UiHost MainHost;
    private readonly UiWindowTitleBarWidget MainTitleBar;
    private readonly UiMenuBarWidget MainMenuBar;
    private readonly HorizontalStackWidget ToolbarRow;
    private readonly RetainedDockHostWidget MainDockHost;
    private readonly PanelWidget StatusDot;
    private readonly TextWidget StatusText;
    private readonly Dictionary<string, MountedPaneState> MountedPanes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FloatingWindowShell> FloatingWindows = new(StringComparer.Ordinal);
    private readonly List<ToolbarButtonBinding> ToolbarBindings = new();

    private string LastMenuStructureSignature = string.Empty;
    private string LastToolbarStructureSignature = string.Empty;
    private string LastToolbarStateSignature = string.Empty;
    private long BoundMainLayoutRevision = -1;
    private bool HasSeenMainClientSize;
    private bool LastMainIsMaximized;
    private bool FlushingShellInput;
    private bool Disposed;

    public AssetEditorRetainedShell(
        EditorRuntime Runtime,
        AssetEditorHost Owner,
        IAssetEditorInstance Instance,
        IReadOnlyDictionary<string, AssetEditorPaneDefinition> Panes,
        string RootId)
    {
        ArgumentNullException.ThrowIfNull(Runtime);
        ArgumentNullException.ThrowIfNull(Owner);
        ArgumentNullException.ThrowIfNull(Instance);
        ArgumentNullException.ThrowIfNull(Panes);
        ArgumentException.ThrowIfNullOrWhiteSpace(RootId);

        this.Runtime = Runtime;
        this.Owner = Owner;
        this.Instance = Instance;
        this.Panes = Panes;
        this.RootId = RootId;

        MainSlotId = "shell." + RootId;
        MainHost = new UiHost(RootId, MainSlotId);
        MainHost.TexturePathResolver = Uri => UiEditorHostBridge.ResolveTexturePath(Runtime.Assets, Uri);
        Runtime.NativeCanvases.Register(
            MainSlotId,
            MainHost,
            AfterInputFlush: HandleAfterShellInputFlush);

        MainMenuBar = new UiMenuBarWidget
        {
            Id = "assetEditorMenus",
            SemanticId = "assetEditorMenus",
        };

        MainTitleBar = new UiWindowTitleBarWidget
        {
            Title = "SharpEngine",
            Subtitle = Instance.Title,
            MenuBarSlot = MainMenuBar,
            ShowMinimizeButton = true,
            ShowMaximizeButton = true,
            ShowCloseButton = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        MainTitleBar.CloseButton.ActionName = "window.close";
        MainTitleBar.MinimizeRequested += HandleMainMinimize;
        MainTitleBar.MaximizeRequested += HandleMainMaximize;
        MainTitleBar.CloseRequested += HandleMainClose;

        ToolbarRow = new HorizontalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var ToolbarPanel = new PanelWidget
        {
            Id = "assetEditorToolbar",
            SemanticId = "assetEditorToolbar",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(ToolbarHeight),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ToolbarBgColor,
                BorderColor = ToolbarBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Symmetric(10.0f, 4.0f),
            },
        };
        ToolbarPanel.AddChild(ToolbarRow);

        MainDockHost = CreateDockHost(RootId);

        StatusDot = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(7.0f),
                Height = UiAxisSize.Fixed(7.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SuccessColor,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 3.5f,
                Padding = UiThickness.Zero,
            },
        };

        StatusText = new TextWidget
        {
            Id = "assetEditorStatus",
            SemanticId = "assetEditorStatus",
            Text = "Saved",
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
                TextColor = StatusTextColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };

        var StatusRow = new HorizontalStackWidget
        {
            Gap = 7.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        StatusRow.AddChild(StatusDot);
        StatusRow.AddChild(StatusText);

        var StatusBarPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(StatusBarHeight),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = StatusBarBgColor,
                BorderColor = StatusBarBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Symmetric(10.0f, 0.0f),
            },
        };
        StatusBarPanel.AddChild(StatusRow);

        var ChromeStack = new VerticalStackWidget
        {
            Id = "assetEditorChrome",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ChromeStack.AddChild(MainTitleBar);
        ChromeStack.AddChild(ToolbarPanel);
        ChromeStack.AddChild(MainDockHost);
        ChromeStack.AddChild(StatusBarPanel);

        var TooltipOverlay = new UiTooltipOverlayWidget();

        var RootOverlay = new OverlayWidget
        {
            Id = "assetEditor",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = WindowBgColor,
            },
        };
        RootOverlay.AddChild(ChromeStack);
        RootOverlay.AddChild(TooltipOverlay);

        MainHost.Root = RootOverlay;
    }

    public bool TryGetShellHost(string HostId, out UiHost? Host)
    {
        if (Disposed || string.IsNullOrWhiteSpace(HostId))
        {
            Host = null;
            return false;
        }
        if (string.Equals(HostId, RootId, StringComparison.Ordinal))
        {
            Host = MainHost;
            return true;
        }
        FloatingWindowShell? Floating;
        if (FloatingWindows.TryGetValue(HostId, out Floating) && Floating is not null)
        {
            Host = Floating.Host;
            return true;
        }
        Host = null;
        return false;
    }

    public bool TryGetElementRectInHost(string HostId, string ElementId, out UiRect Bounds)
    {
        UiHost? Host;
        if (TryGetShellHost(HostId, out Host) && Host is not null)
        {
            return TryFindElementRectInUiHost(Host, ElementId, out Bounds);
        }
        Bounds = default;
        return false;
    }

    public bool TryGetElementHostAndRect(string ElementId, out string? HostId, out UiRect Bounds)
    {
        if (Disposed || string.IsNullOrWhiteSpace(ElementId))
        {
            HostId = null;
            Bounds = default;
            return false;
        }
        if (TryFindElementRectInUiHost(MainHost, ElementId, out Bounds))
        {
            HostId = RootId;
            return true;
        }
        return TryGetFloatingElementHostAndRect(ElementId, out HostId, out Bounds);
    }

    public bool TryGetFloatingElementHostAndRect(string ElementId, out string? HostId, out UiRect Bounds)
    {
        if (!Disposed && !string.IsNullOrWhiteSpace(ElementId))
        {
            foreach (var Pair in FloatingWindows)
            {
                if (TryFindElementRectInUiHost(Pair.Value.Host, ElementId, out Bounds))
                {
                    HostId = Pair.Key;
                    return true;
                }
            }
        }
        HostId = null;
        Bounds = default;
        return false;
    }

    public void SyncChrome(string WindowTitle, bool IsDirty, bool IsReadOnly)
    {
        if (Disposed)
        {
            return;
        }

        if (!string.Equals(MainTitleBar.Subtitle, WindowTitle, StringComparison.Ordinal))
        {
            MainTitleBar.Subtitle = WindowTitle;
        }

        var NextStatus = IsDirty ? "Unsaved changes" : "Saved";
        if (!string.Equals(StatusText.Text, NextStatus, StringComparison.Ordinal))
        {
            StatusText.Text = NextStatus;
        }

        var NextDotColor = IsDirty ? AssetEditorRetainedUi.WarningColor : AssetEditorRetainedUi.SuccessColor;
        if (StatusDot.LocalStyle.BackgroundColor != NextDotColor)
        {
            StatusDot.LocalStyle = StatusDot.LocalStyle with
            {
                BackgroundColor = NextDotColor,
            };
        }

        SyncMenuBar();
        SyncToolbar(IsDirty, IsReadOnly);
    }

    public void SyncMainDockHost(DockNodeState Root, long LayoutRevision, bool Force)
    {
        if (Disposed)
        {
            return;
        }

        SyncPanesInSubtree(Root, RootId);
        if (Force || BoundMainLayoutRevision != LayoutRevision)
        {
            MainDockHost.Bind(Root, RootId);
            BoundMainLayoutRevision = LayoutRevision;
        }
    }

    public void SyncFloatingDockHost(
        string NativeHostId,
        DockNodeState Root,
        string Title,
        long LayoutRevision,
        bool Force)
    {
        if (Disposed || string.IsNullOrWhiteSpace(NativeHostId))
        {
            return;
        }

        FloatingWindowShell? Floating;
        var Exists = FloatingWindows.TryGetValue(NativeHostId, out Floating);
        if (!Exists || Floating is null)
        {
            Floating = CreateFloatingWindowShell(NativeHostId, Title);
            FloatingWindows.Add(NativeHostId, Floating);
        }

        if (!string.Equals(Floating.TitleBar.Title, Title, StringComparison.Ordinal))
        {
            Floating.TitleBar.Title = Title;
        }

        SyncPanesInSubtree(Root, NativeHostId);
        if (Force || Floating.BoundLayoutRevision != LayoutRevision)
        {
            Floating.DockHost.Bind(Root, NativeHostId);
            Floating.BoundLayoutRevision = LayoutRevision;
        }
    }

    public void DestroyFloatingDockHost(string NativeHostId)
    {
        FloatingWindowShell? Floating;
        if (!FloatingWindows.TryGetValue(NativeHostId, out Floating) || Floating is null)
        {
            return;
        }

        FloatingWindows.Remove(NativeHostId);
        Floating.Host.Root = null;
        Runtime.NativeCanvases.Unregister(Floating.SlotId);
    }

    public void Update(float DeltaSeconds)
    {
        if (Disposed)
        {
            return;
        }

        UpdateWindowHost(
            RootId,
            MainHost,
            MainTitleBar,
            DefaultMainWidth,
            DefaultMainHeight,
            DeltaSeconds,
            ref HasSeenMainClientSize,
            ref LastMainIsMaximized);

        foreach (var Pair in FloatingWindows)
        {
            var Floating = Pair.Value;
            UpdateWindowHost(
                Floating.HostId,
                Floating.Host,
                Floating.TitleBar,
                DefaultFloatingWidth,
                DefaultFloatingHeight,
                DeltaSeconds,
                ref Floating.HasSeenClientSize,
                ref Floating.LastIsMaximized);
        }
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Disposed = true;

        foreach (var Pair in FloatingWindows)
        {
            var Floating = Pair.Value;
            Floating.Host.Root = null;
            Runtime.NativeCanvases.Unregister(Floating.SlotId);
        }
        FloatingWindows.Clear();

        foreach (var Pair in MountedPanes)
        {
            var State = Pair.Value;
            if (State.EmbeddedWidget is not null)
            {
                State.EmbeddedWidget.Dispose();
                State.EmbeddedWidget = null;
            }
            State.Wrapper.ClearChildren();
        }
        MountedPanes.Clear();
        ToolbarBindings.Clear();

        MainHost.Root = null;
        Runtime.NativeCanvases.Unregister(MainSlotId);
    }

    private void UpdateWindowHost(
        string HostId,
        UiHost Host,
        UiWindowTitleBarWidget TitleBar,
        float FallbackWidth,
        float FallbackHeight,
        float DeltaSeconds,
        ref bool HasSeenClientSize,
        ref bool LastIsMaximized)
    {
        float ClientWidth;
        float ClientHeight;
        bool IsMaximized;
        var HasClientSize = NativeUiBridge.TryGetWindowClientSize(
            HostId,
            out ClientWidth,
            out ClientHeight,
            out IsMaximized);

        if (HasClientSize && ClientWidth > 1.0f && ClientHeight > 1.0f)
        {
            HasSeenClientSize = true;
            LastIsMaximized = IsMaximized;
            TitleBar.IsMaximized = IsMaximized;
            Host.Update(DeltaSeconds, ClientWidth, ClientHeight);
            NativeUiBridge.PublishTitleBarCaptionRegions(HostId, TitleBar, Host.EffectiveScale);
            return;
        }

        if (!HasSeenClientSize || !Runtime.HasLiveUi)
        {
            TitleBar.IsMaximized = LastIsMaximized;
            Host.Update(DeltaSeconds, FallbackWidth, FallbackHeight);
            NativeUiBridge.PublishTitleBarCaptionRegions(HostId, TitleBar, Host.EffectiveScale);
        }
    }

    private FloatingWindowShell CreateFloatingWindowShell(string NativeHostId, string Title)
    {
        var SlotId = "shell." + NativeHostId;
        var FloatingHost = new UiHost(NativeHostId, SlotId);
        FloatingHost.TexturePathResolver = Uri => UiEditorHostBridge.ResolveTexturePath(Runtime.Assets, Uri);
        Runtime.NativeCanvases.Register(
            SlotId,
            FloatingHost,
            AfterInputFlush: HandleAfterShellInputFlush);

        var TitleBar = new UiWindowTitleBarWidget
        {
            Title = Title ?? string.Empty,
            ShowMinimizeButton = true,
            ShowMaximizeButton = true,
            ShowCloseButton = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        TitleBar.CloseButton.ActionName = "window.close";
        TitleBar.MinimizeRequested += () => NativeUiBridge.InvokeWindowCommand(NativeHostId, NativeWindowCommand.Minimize);
        TitleBar.MaximizeRequested += () => NativeUiBridge.InvokeWindowCommand(NativeHostId, NativeWindowCommand.MaximizeOrRestore);
        TitleBar.CloseRequested += () => NativeUiBridge.InvokeWindowCommand(NativeHostId, NativeWindowCommand.Close);

        var DockHost = CreateDockHost(NativeHostId);

        var ChromeStack = new VerticalStackWidget
        {
            Id = "dockWindowChrome",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        ChromeStack.AddChild(TitleBar);
        ChromeStack.AddChild(DockHost);

        var TooltipOverlay = new UiTooltipOverlayWidget();

        var RootOverlay = new OverlayWidget
        {
            Id = "dockWindow",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = WindowBgColor,
            },
        };
        RootOverlay.AddChild(ChromeStack);
        RootOverlay.AddChild(TooltipOverlay);

        FloatingHost.Root = RootOverlay;

        return new FloatingWindowShell(NativeHostId, SlotId, FloatingHost, TitleBar, DockHost);
    }

    private RetainedDockHostWidget CreateDockHost(string NativeHostId)
    {
        var DockHost = new RetainedDockHostWidget
        {
            Id = "workspace",
            PaneContentFactory = PaneId => ResolvePaneWrapper(PaneId, NativeHostId),
            PaneTitleResolver = ResolvePaneTitle,
            PaneCanClose = ResolvePaneCanClose,
            PaneCanFloat = ResolvePaneCanFloat,
        };
        DockHost.TabActivated += Owner.HandleRetainedTabActivated;
        DockHost.PaneCloseRequested += Owner.HandleRetainedPaneCloseRequested;
        DockHost.SplitResizeCommitted += Owner.HandleRetainedSplitResizeCommitted;
        DockHost.DockDropRequested += Owner.HandleRetainedDockDropRequested;
        DockHost.FloatingTearOffRequested += Owner.HandleRetainedFloatingTearOffRequested;
        return DockHost;
    }

    private string ResolvePaneTitle(string PaneId)
    {
        AssetEditorPaneDefinition? Definition;
        if (Panes.TryGetValue(PaneId, out Definition) && Definition is not null)
        {
            return Definition.Label;
        }
        return PaneId;
    }

    private bool ResolvePaneCanClose(string PaneId)
    {
        AssetEditorPaneDefinition? Definition;
        if (!Panes.TryGetValue(PaneId, out Definition) || Definition is null)
        {
            return false;
        }
        return Definition.Closable && !string.Equals(PaneId, Instance.PrimaryPaneId, StringComparison.Ordinal);
    }

    private bool ResolvePaneCanFloat(string PaneId)
    {
        return !string.Equals(PaneId, Instance.PrimaryPaneId, StringComparison.Ordinal);
    }

    private void SyncMenuBar()
    {
        var Groups = Instance.Commands
            .GroupBy(Command => Command.Menu, StringComparer.Ordinal)
            .OrderBy(Group => Group.Key, StringComparer.Ordinal)
            .ToArray();

        var SignatureBuilder = new StringBuilder("File|");
        for (var Index = 0; Index < Groups.Length; Index++)
        {
            SignatureBuilder.Append(Groups[Index].Key).Append('|');
        }
        SignatureBuilder.Append("Window");
        var Signature = SignatureBuilder.ToString();
        if (string.Equals(Signature, LastMenuStructureSignature, StringComparison.Ordinal))
        {
            return;
        }

        LastMenuStructureSignature = Signature;
        var Entries = new List<UiMenuBarEntry>(Groups.Length + 2);

        Entries.Add(CreateMenuEntry("File", BuildFileMenuItems));
        for (var Index = 0; Index < Groups.Length; Index++)
        {
            var MenuName = Groups[Index].Key;
            Entries.Add(CreateMenuEntry(MenuName, () => BuildCommandMenuItems(MenuName)));
        }
        Entries.Add(CreateMenuEntry("Window", BuildWindowMenuItems));

        MainMenuBar.SetEntries(Entries);
    }

    private UiMenuBarEntry CreateMenuEntry(string Label, Func<IReadOnlyList<UiPopupMenuItem>> ItemsProvider)
    {
        var Slug = SanitizeMenuSlug(Label);
        var PopupId = "asset-menu-" + Slug;
        var ItemId = PopupId + "-button";
        return new UiMenuBarEntry(
            Id: Slug,
            Label: Label,
            ItemsProvider: ItemsProvider,
            Enabled: true,
            ItemId: ItemId,
            PopupId: PopupId);
    }

    private IReadOnlyList<UiPopupMenuItem> BuildFileMenuItems()
    {
        var SaveEnabled = !Instance.IsReadOnly && Instance.IsDirty;
        return
        [
            CreateMenuItem("asset-menu-file-save", "Save", "editor.asset-save", SaveEnabled, false),
            CreateMenuItem("asset-menu-file-close", "Close", "editor.asset-close", true, false),
        ];
    }

    private IReadOnlyList<UiPopupMenuItem> BuildCommandMenuItems(string MenuName)
    {
        var PopupId = "asset-menu-" + SanitizeMenuSlug(MenuName);
        var Commands = Instance.Commands
            .Where(Command => string.Equals(Command.Menu, MenuName, StringComparison.Ordinal))
            .OrderBy(Command => Command.Order)
            .ToArray();
        var Items = new List<UiPopupMenuItem>(Commands.Length);
        for (var Index = 0; Index < Commands.Length; Index++)
        {
            var Command = Commands[Index];
            var Enabled = Instance.CanExecuteCommand(Command.CommandId);
            var Action = "editor.asset-command:" + Command.CommandId;
            Items.Add(CreateMenuItem(
                PopupId + "-item-" + SanitizeIdToken(Command.CommandId),
                Command.Label,
                Action,
                Enabled,
                false));
        }
        return Items;
    }

    private IReadOnlyList<UiPopupMenuItem> BuildWindowMenuItems()
    {
        var Items = new List<UiPopupMenuItem>(Instance.Panes.Count);
        for (var Index = 0; Index < Instance.Panes.Count; Index++)
        {
            var Pane = Instance.Panes[Index];
            var Action = "editor.asset-pane:" + Pane.PaneId;
            var Visible = Owner.IsPaneVisible(Pane.PaneId);
            Items.Add(CreateMenuItem(
                "asset-menu-window-pane-" + SanitizeIdToken(Pane.PaneId),
                Pane.Label,
                Action,
                true,
                Visible));
        }
        return Items;
    }

    private UiPopupMenuItem CreateMenuItem(
        string ItemId,
        string Label,
        string Action,
        bool Enabled,
        bool Checked)
    {
        return new UiPopupMenuItem(
            Label: Label,
            OnInvoke: Enabled ? () => Owner.TryHandleAction(RootId, Action) : null,
            Enabled: Enabled,
            IsSeparator: false,
            Shortcut: ResolveActionShortcutLabel(Action),
            Children: null,
            Checked: Checked,
            IsSectionHeader: false,
            Id: ItemId,
            Action: Enabled ? Action : null);
    }

    private string? ResolveActionShortcutLabel(string Action)
    {
        if (string.Equals(Action, "editor.asset-save", StringComparison.Ordinal))
        {
            return Runtime.Shortcuts.Save.IsBound ? Runtime.Shortcuts.Save.Describe() : null;
        }
        if (string.Equals(Action, "editor.asset-command:undo", StringComparison.Ordinal))
        {
            return Runtime.Shortcuts.Undo.IsBound ? Runtime.Shortcuts.Undo.Describe() : null;
        }
        if (string.Equals(Action, "editor.asset-command:redo", StringComparison.Ordinal))
        {
            if (Runtime.Shortcuts.Redo.IsBound)
            {
                return Runtime.Shortcuts.Redo.Describe();
            }
            if (Runtime.Shortcuts.RedoAlternate.IsBound)
            {
                return Runtime.Shortcuts.RedoAlternate.Describe();
            }
        }
        if (string.Equals(Action, "editor.asset-command:duplicate", StringComparison.Ordinal))
        {
            return Runtime.Shortcuts.Duplicate.IsBound ? Runtime.Shortcuts.Duplicate.Describe() : null;
        }
        if (string.Equals(Action, "editor.asset-command:delete", StringComparison.Ordinal))
        {
            return Runtime.Shortcuts.Delete.IsBound ? Runtime.Shortcuts.Delete.Describe() : null;
        }
        return null;
    }

    private void SyncToolbar(bool IsDirty, bool IsReadOnly)
    {
        var Commands = Instance.Commands
            .Where(Command => Command.ShowInToolbar)
            .OrderBy(Command => Command.Order)
            .ToArray();

        var StructureBuilder = new StringBuilder("save|");
        var StateBuilder = new StringBuilder((!IsReadOnly && IsDirty) ? "1" : "0");
        for (var Index = 0; Index < Commands.Length; Index++)
        {
            var Command = Commands[Index];
            StructureBuilder.Append(Command.CommandId).Append(':')
                .Append(Command.Label).Append(':')
                .Append(Command.Icon ?? string.Empty).Append(':')
                .Append(Command.Tooltip ?? string.Empty).Append('|');
            StateBuilder.Append(Instance.CanExecuteCommand(Command.CommandId) ? '1' : '0');
        }

        var StructureSignature = StructureBuilder.ToString();
        var StateSignature = StateBuilder.ToString();

        if (!string.Equals(StructureSignature, LastToolbarStructureSignature, StringComparison.Ordinal))
        {
            LastToolbarStructureSignature = StructureSignature;
            LastToolbarStateSignature = StateSignature;
            ToolbarRow.ClearChildren();
            ToolbarBindings.Clear();

            var SaveEnabled = !IsReadOnly && IsDirty;
            AddToolbarButton(
                "asset-toolbar-save",
                "editor.asset-save",
                "Save",
                "save",
                SaveEnabled,
                "Save asset");

            for (var Index = 0; Index < Commands.Length; Index++)
            {
                var Command = Commands[Index];
                var Enabled = Instance.CanExecuteCommand(Command.CommandId);
                AddToolbarButton(
                    "asset-toolbar-" + SanitizeIdToken(Command.CommandId),
                    "editor.asset-command:" + Command.CommandId,
                    Command.Label,
                    Command.Icon,
                    Enabled,
                    Command.Tooltip ?? Command.Label);
            }
            return;
        }

        if (string.Equals(StateSignature, LastToolbarStateSignature, StringComparison.Ordinal))
        {
            return;
        }

        LastToolbarStateSignature = StateSignature;
        if (ToolbarBindings.Count == Commands.Length + 1)
        {
            ApplyToolbarButtonState(ToolbarBindings[0], !IsReadOnly && IsDirty);
            for (var Index = 0; Index < Commands.Length; Index++)
            {
                ApplyToolbarButtonState(ToolbarBindings[Index + 1], Instance.CanExecuteCommand(Commands[Index].CommandId));
            }
        }
    }

    private void AddToolbarButton(
        string ButtonId,
        string Action,
        string Label,
        string? Icon,
        bool Enabled,
        string Tooltip)
    {
        var Button = new ButtonWidget
        {
            Id = ButtonId,
            SemanticId = ButtonId,
            Text = Label,
            ImageAsset = Icon is not null ? EditorResourceUris.IconSource(Icon) : string.Empty,
            Tooltip = Tooltip,
            Enabled = Enabled,
            ActionName = Enabled ? Action : string.Empty,
            Style = ToolbarButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(26.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        Button.Clicked += () => Owner.TryHandleAction(RootId, Action);
        ToolbarRow.AddChild(Button);
        ToolbarBindings.Add(new ToolbarButtonBinding(Button, Action));
    }

    private static void ApplyToolbarButtonState(ToolbarButtonBinding Binding, bool Enabled)
    {
        Binding.Button.Enabled = Enabled;
        Binding.Button.ActionName = Enabled ? Binding.Action : string.Empty;
    }

    private void SyncPanesInSubtree(DockNodeState Root, string OwningHostId)
    {
        foreach (var PaneId in EditorLayoutValidator.EnumeratePanes(Root))
        {
            EnsurePaneContent(PaneId, OwningHostId);
        }
    }

    private UiWidget ResolvePaneWrapper(string PaneId, string OwningHostId)
    {
        var State = EnsurePaneContent(PaneId, OwningHostId);
        if (State.Wrapper.Parent is not null)
        {
            State.Wrapper.Parent.RemoveChild(State.Wrapper);
        }
        return State.Wrapper;
    }

    private MountedPaneState EnsurePaneContent(string PaneId, string OwningHostId)
    {
        MountedPaneState? State;
        var Exists = MountedPanes.TryGetValue(PaneId, out State);
        if (!Exists || State is null)
        {
            var Wrapper = new PanelWidget
            {
                Id = "assetPaneContent-" + SanitizeIdToken(PaneId),
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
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
            State = new MountedPaneState(PaneId, Wrapper);
            MountedPanes.Add(PaneId, State);
        }

        State.OwningHostId = OwningHostId;

        var Markup = Instance.BuildPaneMarkup(PaneId);
        var Descriptor = ParsePaneMarkup(Markup);
        if (string.Equals(State.StructuralKey, Descriptor.StructuralKey, StringComparison.Ordinal))
        {
            if (State.FooterTitleWidget is not null && Descriptor.Viewport3D.HasValue)
            {
                var NextTitle = Descriptor.Viewport3D.Value.FooterTitle;
                if (!string.Equals(State.FooterTitleWidget.Text, NextTitle, StringComparison.Ordinal))
                {
                    State.FooterTitleWidget.Text = NextTitle;
                }
            }
            return State;
        }

        if (State.EmbeddedWidget is not null)
        {
            State.EmbeddedWidget.Dispose();
            State.EmbeddedWidget = null;
        }
        State.FooterTitleWidget = null;
        State.Viewport3DWidget = null;
        State.Wrapper.ClearChildren();

        UiEmbeddedHostWidget? EmbeddedWidget;
        RetainedViewport3DWidget? Viewport3DWidget;
        TextWidget? FooterTitleWidget;
        var Content = BuildPaneWidget(
            PaneId,
            Descriptor,
            out EmbeddedWidget,
            out Viewport3DWidget,
            out FooterTitleWidget);

        State.EmbeddedWidget = EmbeddedWidget;
        State.Viewport3DWidget = Viewport3DWidget;
        State.FooterTitleWidget = FooterTitleWidget;
        var MissingExpectedCanvas = Descriptor.NativeCanvas.HasValue && EmbeddedWidget is null;
        State.StructuralKey = MissingExpectedCanvas
            ? "pending|" + Descriptor.StructuralKey
            : Descriptor.StructuralKey;
        State.Wrapper.AddChild(Content);
        return State;
    }

    private UiWidget BuildPaneWidget(
        string PaneId,
        ParsedPaneDescriptor Descriptor,
        out UiEmbeddedHostWidget? EmbeddedWidget,
        out RetainedViewport3DWidget? Viewport3DWidget,
        out TextWidget? FooterTitleWidget)
    {
        EmbeddedWidget = null;
        Viewport3DWidget = null;
        FooterTitleWidget = null;

        if (Descriptor.NativeCanvas.HasValue && Descriptor.Viewport3D.HasValue)
        {
            var BarSpec = Descriptor.NativeCanvas.Value;
            var ViewportSpec = Descriptor.Viewport3D.Value;
            var Stack = new VerticalStackWidget
            {
                Id = "animationStateMachinePreview",
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
            };

            var BarEmbedded = TryCreateEmbeddedWidget(BarSpec, Descriptor.CompositeBarHeight);
            if (BarEmbedded is not null)
            {
                EmbeddedWidget = BarEmbedded;
                Stack.AddChild(BarEmbedded);
            }

            var ViewportWidget = CreateViewport3DWidget(PaneId, ViewportSpec);
            Viewport3DWidget = ViewportWidget;
            Stack.AddChild(ViewportWidget);

            TextWidget TitleWidget;
            var FooterBar = CreateViewportFooterBar(PaneId, ViewportSpec, out TitleWidget);
            FooterTitleWidget = TitleWidget;
            Stack.AddChild(FooterBar);
            return Stack;
        }

        if (Descriptor.NativeCanvas.HasValue)
        {
            var CanvasEmbedded = TryCreateEmbeddedWidget(Descriptor.NativeCanvas.Value, null);
            if (CanvasEmbedded is not null)
            {
                EmbeddedWidget = CanvasEmbedded;
                return CanvasEmbedded;
            }
        }

        if (Descriptor.Viewport3D.HasValue)
        {
            var ViewportSpec = Descriptor.Viewport3D.Value;
            var Stack = new VerticalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
            };

            var ViewportWidget = CreateViewport3DWidget(PaneId, ViewportSpec);
            Viewport3DWidget = ViewportWidget;
            Stack.AddChild(ViewportWidget);

            TextWidget TitleWidget;
            var FooterBar = CreateViewportFooterBar(PaneId, ViewportSpec, out TitleWidget);
            FooterTitleWidget = TitleWidget;
            Stack.AddChild(FooterBar);
            return Stack;
        }

        return new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = EmptyPaneBgColor,
            },
        };
    }

    private UiEmbeddedHostWidget? TryCreateEmbeddedWidget(NativeCanvasSpec Spec, float? FixedHeight)
    {
        EditorNativeCanvasSlotRegistration? Registration;
        if (!Runtime.NativeCanvases.TryGetSlot(Spec.SlotId, out Registration) || Registration is null)
        {
            return null;
        }

        var Embedded = new UiEmbeddedHostWidget(
            Spec.SlotId,
            Registration.Host,
            Spec.ElementId,
            Runtime.NativeCanvases.HandlePointer,
            Runtime.NativeCanvases.HandleKey);

        if (FixedHeight.HasValue)
        {
            Embedded.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(FixedHeight.Value),
                ClipContent = true,
            };
        }
        return Embedded;
    }

    private RetainedViewport3DWidget CreateViewport3DWidget(string PaneId, Viewport3DSpec Spec)
    {
        var Widget = new RetainedViewport3DWidget
        {
            Id = Spec.ElementId,
            SemanticId = Spec.ElementId,
            SlotKind = Spec.Kind,
            EnableLeftPointerInput = Spec.PointerInput,
            BoundViewport = null,
            CameraController = null,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        Widget.SemanticActionEmitted += Action => HandleViewportAction(PaneId, Action);
        return Widget;
    }

    private PanelWidget CreateViewportFooterBar(string PaneId, Viewport3DSpec Spec, out TextWidget TitleWidget)
    {
        var FocusAction = "ui.viewport3d:" + Spec.ElementId + ":focus";

        TitleWidget = new TextWidget
        {
            Text = Spec.FooterTitle,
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
                TextColor = ViewportFooterTitleColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };

        var FocusButton = new ButtonWidget
        {
            Id = Spec.ElementId + "-focus",
            SemanticId = Spec.ElementId + "-focus",
            Text = "Focus",
            ActionName = FocusAction,
            Style = FooterFocusButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(20.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        FocusButton.Clicked += () => HandleViewportAction(PaneId, FocusAction);

        var HelpText = new TextWidget
        {
            Text = "RMB Orbit · MMB Pan · Wheel Zoom",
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
                TextColor = ViewportFooterHelpColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };

        var FooterRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        FooterRow.AddChild(TitleWidget);
        FooterRow.AddChild(FocusButton);
        FooterRow.AddChild(HelpText);

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(ViewportFooterHeight),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ViewportFooterBgColor,
                BorderColor = ViewportFooterBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Symmetric(12.0f, 2.0f),
            },
        };
        FooterPanel.AddChild(FooterRow);
        return FooterPanel;
    }

    private void HandleViewportAction(string PaneId, string Action)
    {
        if (Disposed || string.IsNullOrEmpty(Action))
        {
            return;
        }
        var TargetHostId = RootId;
        MountedPaneState? State;
        if (MountedPanes.TryGetValue(PaneId, out State) &&
            State is not null &&
            !string.IsNullOrWhiteSpace(State.OwningHostId))
        {
            TargetHostId = State.OwningHostId;
        }
        Owner.TryHandleAction(TargetHostId, Action);
    }

    private void HandleAfterShellInputFlush()
    {
        if (Disposed || FlushingShellInput)
        {
            return;
        }
        FlushingShellInput = true;
        try
        {
            Owner.RefreshChromeAfterRetainedInput();
        }
        finally
        {
            FlushingShellInput = false;
        }
    }

    private void HandleMainMinimize()
    {
        NativeUiBridge.InvokeWindowCommand(RootId, NativeWindowCommand.Minimize);
    }

    private void HandleMainMaximize()
    {
        NativeUiBridge.InvokeWindowCommand(RootId, NativeWindowCommand.MaximizeOrRestore);
    }

    private void HandleMainClose()
    {
        NativeUiBridge.InvokeWindowCommand(RootId, NativeWindowCommand.Close);
    }

    private static bool TryFindElementRectInUiHost(UiHost ShellHost, string ElementId, out UiRect Bounds)
    {
        var Scale = ShellHost.EffectiveScale > 0.0f && float.IsFinite(ShellHost.EffectiveScale)
            ? ShellHost.EffectiveScale
            : 1.0f;

        var Direct = ShellHost.FindById(ElementId);
        if (Direct is not null &&
            Direct.Visible &&
            Direct.ArrangedBounds.Width > 0.0f &&
            Direct.ArrangedBounds.Height > 0.0f)
        {
            Bounds = ScaleRect(Direct.ArrangedBounds, Scale);
            return true;
        }

        if (TryFindInEmbeddedDescendants(ShellHost.Root, ElementId, Scale, out Bounds))
        {
            return true;
        }

        Bounds = default;
        return false;
    }

    private static bool TryFindInEmbeddedDescendants(
        UiWidget? Node,
        string ElementId,
        float Scale,
        out UiRect Bounds)
    {
        if (Node is null || !Node.Visible)
        {
            Bounds = default;
            return false;
        }

        var Embedded = Node as UiEmbeddedHostWidget;
        if (Embedded is not null &&
            Embedded.ArrangedBounds.Width > 0.0f &&
            Embedded.ArrangedBounds.Height > 0.0f)
        {
            var Inner = Embedded.ChildHost.FindById(ElementId);
            if (Inner is not null &&
                Inner.Visible &&
                Inner.ArrangedBounds.Width > 0.0f &&
                Inner.ArrangedBounds.Height > 0.0f)
            {
                var Combined = new UiRect(
                    Embedded.ArrangedBounds.X + Inner.ArrangedBounds.X,
                    Embedded.ArrangedBounds.Y + Inner.ArrangedBounds.Y,
                    Inner.ArrangedBounds.Width,
                    Inner.ArrangedBounds.Height);
                Bounds = ScaleRect(Combined, Scale);
                return true;
            }
        }

        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            if (TryFindInEmbeddedDescendants(Node.Children[Index], ElementId, Scale, out Bounds))
            {
                return true;
            }
        }

        Bounds = default;
        return false;
    }

    private static UiRect ScaleRect(UiRect Rect, float Scale)
    {
        return new UiRect(
            Rect.X * Scale,
            Rect.Y * Scale,
            Rect.Width * Scale,
            Rect.Height * Scale);
    }

    private static ParsedPaneDescriptor ParsePaneMarkup(string Markup)
    {
        if (string.IsNullOrWhiteSpace(Markup))
        {
            return new ParsedPaneDescriptor(null, null, DefaultCompositeBarHeight, "empty");
        }

        NativeCanvasSpec? CanvasSpec = null;
        Viewport3DSpec? ViewportSpec = null;
        var FooterTitle = ExtractViewportFooterTitle(Markup);
        var BarHeight = ExtractCompositeBarHeight(Markup);

        var SearchIndex = 0;
        while (SearchIndex < Markup.Length)
        {
            var TagStart = Markup.IndexOf("<viewport", SearchIndex, StringComparison.OrdinalIgnoreCase);
            if (TagStart < 0)
            {
                break;
            }
            var TagEnd = Markup.IndexOf('>', TagStart);
            if (TagEnd < 0)
            {
                break;
            }

            var TagText = Markup.Substring(TagStart, TagEnd - TagStart + 1);
            var IdValue = ExtractAttribute(TagText, "id");
            var NativeCanvasSlot = ExtractAttribute(TagText, "data-native-ui-canvas");
            var Viewport3DId = ExtractAttribute(TagText, "data-viewport3d");
            var ViewportKind = ExtractAttribute(TagText, "data-viewport-kind");
            var PointerAttr = ExtractAttribute(TagText, "data-viewport3d-pointer");

            if (!string.IsNullOrWhiteSpace(NativeCanvasSlot) && !CanvasSpec.HasValue)
            {
                var ResolvedId = string.IsNullOrWhiteSpace(IdValue) ? NativeCanvasSlot : IdValue;
                CanvasSpec = new NativeCanvasSpec(ResolvedId, NativeCanvasSlot);
            }
            else if ((!string.IsNullOrWhiteSpace(Viewport3DId) || !string.IsNullOrWhiteSpace(ViewportKind)) &&
                !ViewportSpec.HasValue)
            {
                var ResolvedId = !string.IsNullOrWhiteSpace(IdValue)
                    ? IdValue
                    : (!string.IsNullOrWhiteSpace(Viewport3DId) ? Viewport3DId : "viewportCanvas");
                var ResolvedKind = !string.IsNullOrWhiteSpace(ViewportKind) ? ViewportKind : "scene";
                var PointerEnabled = string.Equals(PointerAttr, "true", StringComparison.OrdinalIgnoreCase);
                ViewportSpec = new Viewport3DSpec(ResolvedId, ResolvedKind, PointerEnabled, FooterTitle);
            }

            SearchIndex = TagEnd + 1;
        }

        string StructuralKey;
        if (CanvasSpec.HasValue && ViewportSpec.HasValue)
        {
            StructuralKey = "composite|" +
                CanvasSpec.Value.ElementId + "|" +
                CanvasSpec.Value.SlotId + "|" +
                BarHeight.ToString("0.##", CultureInfo.InvariantCulture) + "|" +
                ViewportSpec.Value.ElementId + "|" +
                ViewportSpec.Value.Kind + "|" +
                (ViewportSpec.Value.PointerInput ? "1" : "0");
        }
        else if (CanvasSpec.HasValue)
        {
            StructuralKey = "canvas|" + CanvasSpec.Value.ElementId + "|" + CanvasSpec.Value.SlotId;
        }
        else if (ViewportSpec.HasValue)
        {
            StructuralKey = "vp3d|" +
                ViewportSpec.Value.ElementId + "|" +
                ViewportSpec.Value.Kind + "|" +
                (ViewportSpec.Value.PointerInput ? "1" : "0");
        }
        else
        {
            StructuralKey = "empty";
        }

        return new ParsedPaneDescriptor(CanvasSpec, ViewportSpec, BarHeight, StructuralKey);
    }

    private static string ExtractAttribute(string TagText, string AttributeName)
    {
        var Pattern = AttributeName + "=\"";
        var Start = TagText.IndexOf(Pattern, StringComparison.OrdinalIgnoreCase);
        if (Start < 0)
        {
            return string.Empty;
        }
        var ValueStart = Start + Pattern.Length;
        var ValueEnd = TagText.IndexOf('"', ValueStart);
        if (ValueEnd < 0)
        {
            return string.Empty;
        }
        return WebUtility.HtmlDecode(TagText.Substring(ValueStart, ValueEnd - ValueStart));
    }

    private static string ExtractViewportFooterTitle(string Markup)
    {
        var FooterStart = Markup.IndexOf("viewport3d-footer", StringComparison.OrdinalIgnoreCase);
        if (FooterStart < 0)
        {
            return string.Empty;
        }
        var SpanOpen = Markup.IndexOf("<span>", FooterStart, StringComparison.OrdinalIgnoreCase);
        if (SpanOpen < 0)
        {
            return string.Empty;
        }
        var TextStart = SpanOpen + "<span>".Length;
        var SpanClose = Markup.IndexOf("</span>", TextStart, StringComparison.OrdinalIgnoreCase);
        if (SpanClose < 0)
        {
            return string.Empty;
        }
        return WebUtility.HtmlDecode(Markup.Substring(TextStart, SpanClose - TextStart));
    }

    private static float ExtractCompositeBarHeight(string Markup)
    {
        var HeightToken = "height:";
        var Index = Markup.IndexOf(HeightToken, StringComparison.OrdinalIgnoreCase);
        if (Index < 0)
        {
            return DefaultCompositeBarHeight;
        }
        var ValueStart = Index + HeightToken.Length;
        var PxIndex = Markup.IndexOf("px", ValueStart, StringComparison.OrdinalIgnoreCase);
        if (PxIndex < 0 || PxIndex - ValueStart > 16)
        {
            return DefaultCompositeBarHeight;
        }
        var Slice = Markup.Substring(ValueStart, PxIndex - ValueStart).Trim();
        float Parsed;
        if (float.TryParse(Slice, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) &&
            float.IsFinite(Parsed) &&
            Parsed >= 20.0f &&
            Parsed <= 240.0f)
        {
            return Parsed;
        }
        return DefaultCompositeBarHeight;
    }

    private static string SanitizeMenuSlug(string Label)
    {
        var Builder = new StringBuilder(Label.Length);
        var Lower = Label.ToLowerInvariant();
        for (var Index = 0; Index < Lower.Length; Index++)
        {
            var Character = Lower[Index];
            if (char.IsLetterOrDigit(Character))
            {
                Builder.Append(Character);
            }
        }
        return Builder.ToString();
    }

    private static string SanitizeIdToken(string Raw)
    {
        if (string.IsNullOrEmpty(Raw))
        {
            return "item";
        }
        var Builder = new StringBuilder(Raw.Length);
        for (var Index = 0; Index < Raw.Length; Index++)
        {
            var Character = Raw[Index];
            if (char.IsLetterOrDigit(Character) || Character is '-' or '_' or '.')
            {
                Builder.Append(Character);
            }
            else
            {
                Builder.Append('-');
            }
        }
        return Builder.ToString();
    }
}
