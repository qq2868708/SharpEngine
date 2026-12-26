using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class StandaloneRetainedWindowHost : IDisposable
{
    private readonly EditorRuntime Runtime;
    private readonly Func<string> SignatureProvider;
    private readonly Action<UiHost> RebuildRoot;
    private readonly Action? OnAfterInput;
    private readonly float FallbackWidth;
    private readonly float FallbackHeight;
    private string CurrentTitle = string.Empty;
    private UiWindowTitleBarWidget? TitleBar;
    private bool LastIsMaximized;
    private string LastSignature = string.Empty;
    private bool HasSyncedOnce;
    private bool WasVisible;
    private bool HasSeenLiveRect;
    private bool NativeWindowCreated;
    private bool HasPendingScroll;
    private float PendingScrollX;
    private float PendingScrollY;
    private bool HasPendingTreeScroll;
    private float PendingTreeScrollOffset;
    private bool FlushingInput;
    private bool Disposed;

    public StandaloneRetainedWindowHost(
        EditorRuntime Runtime,
        string HostId,
        string SlotId,
        string ElementId,
        Func<string> SignatureProvider,
        Action<UiHost> RebuildRoot,
        Action? OnAfterInput = null,
        float FallbackWidth = 720.0f,
        float FallbackHeight = 492.0f)
    {
        ArgumentNullException.ThrowIfNull(Runtime);
        ArgumentException.ThrowIfNullOrWhiteSpace(HostId);
        ArgumentException.ThrowIfNullOrWhiteSpace(SlotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ElementId);
        ArgumentNullException.ThrowIfNull(SignatureProvider);
        ArgumentNullException.ThrowIfNull(RebuildRoot);

        this.Runtime = Runtime;
        this.HostId = HostId;
        this.SlotId = SlotId;
        this.ElementId = ElementId;
        this.SignatureProvider = SignatureProvider;
        this.RebuildRoot = RebuildRoot;
        this.OnAfterInput = OnAfterInput;
        this.FallbackWidth = FallbackWidth;
        this.FallbackHeight = FallbackHeight;

        ViewportMarkup = "<div class=\"viewport3d\"><viewport id=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(ElementId) +
            "\" data-native-ui-canvas=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
            "\" tabindex=\"0\" /></div>";

        Host = new UiHost(HostId, SlotId);
        Host.TexturePathResolver = Uri => UiEditorHostBridge.ResolveTexturePath(Runtime.Assets, Uri);
    }

    public string HostId
    {
        get;
    }

    public string SlotId
    {
        get;
    }

    public string ElementId
    {
        get;
    }

    public string ViewportMarkup
    {
        get;
    }

    public UiHost Host
    {
        get;
    }

    public bool IsOpen
    {
        get;
        private set;
    }

    public bool HasUncommittedTextEdit
    {
        get
        {
            if (!IsOpen)
            {
                return false;
            }
            var Input = Host.Focused as TextInputWidget;
            return Input is not null && Input.HasUncommittedDraft;
        }
    }

    public bool Open(string Title)
    {
        if (Disposed)
        {
            return false;
        }

        var EffectiveTitle = Title ?? string.Empty;
        CurrentTitle = EffectiveTitle;
        var WasOpen = IsOpen;
        if (Runtime.CreateStandaloneDockWindow(HostId, EffectiveTitle) == 0)
        {
            return false;
        }

        NativeWindowCreated = true;
        var UseNativeWindowShell = NativeUiBridge.HasWindowShellApi;
        if (!UseNativeWindowShell)
        {
            Runtime.SetStandaloneHostMarkup(
                HostId,
                "dockWindowTitle",
                AssetEditorInstanceUtilities.Escape(EffectiveTitle));
        }

        EditorNativeCanvasSlotRegistration? ExistingSlot;
        var AlreadyRegistered = Runtime.NativeCanvases.TryGetSlot(SlotId, out ExistingSlot) &&
            ExistingSlot is not null &&
            ReferenceEquals(ExistingSlot.Host, Host);
        if (!AlreadyRegistered)
        {
            Runtime.NativeCanvases.Register(
                SlotId,
                Host,
                AfterInputFlush: HandleAfterInputFlush);
        }

        if (!WasOpen)
        {
            if (!UseNativeWindowShell)
            {
                Runtime.SetStandaloneHostMarkup(HostId, "workspace", ViewportMarkup);
            }
            HasSeenLiveRect = false;
        }

        IsOpen = true;
        Sync(Force: true);
        Update(0.0f);
        return true;
    }

    public void Sync(bool Force = false)
    {
        if (Disposed)
        {
            return;
        }

        var Signature = SignatureProvider();
        if (!Force &&
            HasSyncedOnce &&
            Host.Root is not null &&
            string.Equals(Signature, LastSignature, StringComparison.Ordinal))
        {
            return;
        }

        var PreviousFocusedId = Host.Focused?.Id;

        var PreviousScroll = FindFirstDescendant<ScrollViewWidget>(Host.Root);
        var PreviousScrollId = PreviousScroll?.Id ?? string.Empty;
        var SavedScrollX = PreviousScroll?.ScrollX ?? 0.0f;
        var SavedScrollY = PreviousScroll?.ScrollY ?? 0.0f;

        var PreviousTree = FindFirstDescendant<TreeViewWidget>(Host.Root);
        var PreviousTreeId = PreviousTree?.Id ?? string.Empty;
        var SavedTreeScroll = PreviousTree?.ScrollOffset ?? 0.0f;

        RebuildRoot(Host);
        WrapCurrentRootWithWindowChrome();
        LastSignature = Signature;
        HasSyncedOnce = true;

        if (!string.IsNullOrEmpty(PreviousFocusedId))
        {
            var NextFocused = Host.FindById(PreviousFocusedId);
            if (NextFocused is not null && NextFocused.Focusable && NextFocused.Enabled && NextFocused.Visible)
            {
                Host.Focus(NextFocused);
            }
        }

        var NextScroll = FindFirstDescendant<ScrollViewWidget>(Host.Root);
        if (PreviousScroll is not null &&
            NextScroll is not null &&
            !string.IsNullOrEmpty(PreviousScrollId) &&
            string.Equals(NextScroll.Id, PreviousScrollId, StringComparison.Ordinal) &&
            (SavedScrollX > 0.0f || SavedScrollY > 0.0f))
        {
            PendingScrollX = SavedScrollX;
            PendingScrollY = SavedScrollY;
            HasPendingScroll = true;
        }
        else
        {
            HasPendingScroll = false;
        }

        var NextTree = FindFirstDescendant<TreeViewWidget>(Host.Root);
        if (PreviousTree is not null &&
            NextTree is not null &&
            !string.IsNullOrEmpty(PreviousTreeId) &&
            string.Equals(NextTree.Id, PreviousTreeId, StringComparison.Ordinal) &&
            SavedTreeScroll > 0.0f)
        {
            PendingTreeScrollOffset = SavedTreeScroll;
            HasPendingTreeScroll = true;
        }
        else
        {
            HasPendingTreeScroll = false;
        }
    }

    public void EnsureHeadlessLayout()
    {
        if (Disposed)
        {
            return;
        }

        Sync(Force: false);
        if (!Runtime.HasLiveUi)
        {
            var TotalHeight = FallbackHeight + UiWindowTitleBarWidget.DefaultHeight;
            Host.Update(0.0f, FallbackWidth, TotalHeight);
            ApplyPendingScrollIfNeeded(FallbackWidth, TotalHeight);
        }
    }

    public void Update(float DeltaSeconds)
    {
        if (Disposed || !IsOpen)
        {
            return;
        }

        Sync(Force: false);

        if (NativeUiBridge.HasWindowShellApi)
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
                WasVisible = true;
                HasSeenLiveRect = true;
                LastIsMaximized = IsMaximized;
                if (TitleBar is not null)
                {
                    TitleBar.IsMaximized = IsMaximized;
                }
                Host.Update(DeltaSeconds, ClientWidth, ClientHeight);
                ApplyPendingScrollIfNeeded(ClientWidth, ClientHeight);
                NativeUiBridge.PublishTitleBarCaptionRegions(HostId, TitleBar, Host.EffectiveScale);
                return;
            }
        }
        else
        {
            UiRect Bounds;
            var HasRect = Runtime.TryGetNativeElementRect(HostId, ElementId, out Bounds);
            if (HasRect && Bounds.Width > 1.0f && Bounds.Height > 1.0f)
            {
                WasVisible = true;
                HasSeenLiveRect = true;
                Host.Update(DeltaSeconds, Bounds.Width, Bounds.Height);
                ApplyPendingScrollIfNeeded(Bounds.Width, Bounds.Height);
                return;
            }
        }

        if (!Runtime.HasLiveUi || !HasSeenLiveRect)
        {
            var TotalHeight = FallbackHeight + UiWindowTitleBarWidget.DefaultHeight;
            WasVisible = true;
            Host.Update(DeltaSeconds, FallbackWidth, TotalHeight);
            ApplyPendingScrollIfNeeded(FallbackWidth, TotalHeight);
            if (NativeUiBridge.HasWindowShellApi)
            {
                NativeUiBridge.PublishTitleBarCaptionRegions(HostId, TitleBar, Host.EffectiveScale);
            }
            return;
        }

        if (WasVisible)
        {
            Host.ClearNativeSubmission();
            WasVisible = false;
        }
    }

    public void Close(bool DestroyNativeWindow = true)
    {
        IsOpen = false;
        WasVisible = false;
        HasSeenLiveRect = false;
        HasPendingScroll = false;
        HasPendingTreeScroll = false;
        LastIsMaximized = false;
        TitleBar = null;

        Host.ClearNativeSubmission();
        Runtime.NativeCanvases.Unregister(SlotId);

        if (DestroyNativeWindow && NativeWindowCreated)
        {
            Runtime.DestroyStandaloneDockWindow(HostId);
            NativeWindowCreated = false;
        }
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Disposed = true;
        Close(DestroyNativeWindow: true);
    }

    private void WrapCurrentRootWithWindowChrome()
    {
        var Content = Host.Root;
        if (Content is null)
        {
            TitleBar = null;
            return;
        }

        Host.Root = null;

        var NextTitleBar = new UiWindowTitleBarWidget
        {
            Title = CurrentTitle,
            ShowMinimizeButton = true,
            ShowMaximizeButton = true,
            ShowCloseButton = true,
            IsMaximized = LastIsMaximized,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        NextTitleBar.CloseButton.ActionName = "window.close";
        NextTitleBar.MinimizeRequested += HandleWindowMinimize;
        NextTitleBar.MaximizeRequested += HandleWindowMaximize;
        NextTitleBar.CloseRequested += HandleWindowClose;

        Content.Slot = Content.Slot with
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
        };

        var WorkspacePanel = new PanelWidget
        {
            Id = "workspace",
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
                Padding = UiThickness.Zero,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
            },
        };
        WorkspacePanel.AddChild(Content);

        var WindowRoot = new VerticalStackWidget
        {
            Id = "window-root",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        WindowRoot.AddChild(NextTitleBar);
        WindowRoot.AddChild(WorkspacePanel);

        TitleBar = NextTitleBar;
        Host.Root = WindowRoot;
    }

    private void HandleWindowMinimize()
    {
        NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.Minimize);
    }

    private void HandleWindowMaximize()
    {
        NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.MaximizeOrRestore);
    }

    private void HandleWindowClose()
    {
        NativeUiBridge.InvokeWindowCommand(HostId, NativeWindowCommand.Close);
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
            OnAfterInput?.Invoke();
            Sync(Force: false);
            Update(0.0f);
            Runtime.FlushRetainedInputUi();
        }
        finally
        {
            FlushingInput = false;
        }
    }

    private void ApplyPendingScrollIfNeeded(float Width, float Height)
    {
        var Applied = false;
        if (HasPendingScroll)
        {
            HasPendingScroll = false;
            var Scroll = FindFirstDescendant<ScrollViewWidget>(Host.Root);
            if (Scroll is not null)
            {
                Scroll.ScrollX = PendingScrollX;
                Scroll.ScrollY = PendingScrollY;
                Applied = true;
            }
        }
        if (HasPendingTreeScroll)
        {
            HasPendingTreeScroll = false;
            var Tree = FindFirstDescendant<TreeViewWidget>(Host.Root);
            if (Tree is not null)
            {
                Tree.ScrollOffset = PendingTreeScrollOffset;
                Applied = true;
            }
        }
        if (Applied)
        {
            Host.Update(0.0f, Width, Height);
        }
    }

    private static TWidget? FindFirstDescendant<TWidget>(UiWidget? Root) where TWidget : UiWidget
    {
        if (Root is null)
        {
            return null;
        }
        var DirectMatch = Root as TWidget;
        if (DirectMatch is not null)
        {
            return DirectMatch;
        }
        for (var Index = 0; Index < Root.Children.Count; Index++)
        {
            var ChildMatch = FindFirstDescendant<TWidget>(Root.Children[Index]);
            if (ChildMatch is not null)
            {
                return ChildMatch;
            }
        }
        return null;
    }
}
