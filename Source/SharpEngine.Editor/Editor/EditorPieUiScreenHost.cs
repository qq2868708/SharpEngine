using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Presents runtime UI screens inline inside the main Editor viewport during Play-In-Editor (PIE)
/// while remaining visually dormant during authoring (<c>Stopped</c>).</summary>
internal sealed class EditorPieUiScreenHost : IUiLayeredScreenHost, IDisposable
{
    public const string CanvasSlotId = "pie.ui";

    private readonly EditorNativeCanvasRegistry CanvasRegistry;
    private readonly UiHost Host;
    private readonly UiScreenStackPresenter Presenter;
    private readonly Action? MarkupDirtyCallback;
    private readonly Action? UnhandledBackgroundPointerDown;
    private AssetRegistry? ActiveAssets;
    private IReadOnlyList<UiResolvedScreenEntry> PendingEntries = Array.Empty<UiResolvedScreenEntry>();
    private bool Playing;
    private float LastWidth = 1280.0f;
    private float LastHeight = 720.0f;

    internal EditorPieUiScreenHost(
        EditorNativeCanvasRegistry CanvasRegistry,
        Action<string>? ActionHandler,
        Action? MarkupDirtyCallback,
        Action? UnhandledBackgroundPointerDown)
    {
        ArgumentNullException.ThrowIfNull(CanvasRegistry);
        this.CanvasRegistry = CanvasRegistry;
        this.MarkupDirtyCallback = MarkupDirtyCallback;
        this.UnhandledBackgroundPointerDown = UnhandledBackgroundPointerDown;

        Host = new UiHost("main", CanvasSlotId);
        Host.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        Host.TexturePathResolver = ResolveTexturePath;
        Host.ActionTriggered += Action =>
        {
            if (!string.IsNullOrWhiteSpace(Action))
            {
                ActionHandler?.Invoke(Action);
            }
        };
        Presenter = new UiScreenStackPresenter(Host);
        CanvasRegistry.Register(
            CanvasSlotId,
            Host,
            CustomPointerHandler: HandlePointer,
            CustomKeyHandler: HandleKey);
    }

    internal UiHost CanvasHost
    {
        get
        {
            return Host;
        }
    }

    internal bool HasVisibleScreens
    {
        get
        {
            return Playing && PendingEntries.Count > 0;
        }
    }

    internal void UpdateAssets(AssetRegistry? Assets)
    {
        ActiveAssets = Assets;
    }

    internal string BuildMarkup()
    {
        if (!Playing || PendingEntries.Count == 0)
        {
            return string.Empty;
        }
        return "<viewport id=\"playUiCanvas\" data-native-ui-canvas=\"pie.ui\" tabindex=\"0\" />";
    }

    internal void EnterPlay(AssetRegistry? Assets, float ViewportWidth = 0.0f, float ViewportHeight = 0.0f)
    {
        if (Assets is not null)
        {
            ActiveAssets = Assets;
        }
        if (ViewportWidth > 1.0f && ViewportHeight > 1.0f)
        {
            LastWidth = ViewportWidth;
            LastHeight = ViewportHeight;
        }
        Playing = true;
        if (PendingEntries.Count > 0 && ActiveAssets is not null)
        {
            _ = Presenter.SyncStack(PendingEntries, ActiveAssets, out _);
            Host.Update(0.0f, LastWidth, LastHeight);
        }
        MarkupDirtyCallback?.Invoke();
    }

    internal void ExitPlay()
    {
        Playing = false;
        Presenter.Clear();
        Host.ClearNativeSubmission();
        MarkupDirtyCallback?.Invoke();
    }

    public bool PresentScreen(
        UiDocumentAsset Document,
        AssetRegistry Assets,
        UiScreenRequest Request,
        out string Message)
    {
        ArgumentNullException.ThrowIfNull(Document);
        ArgumentNullException.ThrowIfNull(Assets);
        ArgumentNullException.ThrowIfNull(Request);
        var Key = string.IsNullOrWhiteSpace(Request.ScreenKey)
            ? $"layer:{Request.Layer}"
            : Request.ScreenKey.Trim();
        var Single = new[]
        {
            new UiResolvedScreenEntry(Key, Document, Request, 0),
        };
        return SyncScreenStack(Single, Assets, out Message);
    }

    public bool SyncScreenStack(
        IReadOnlyList<UiResolvedScreenEntry> Entries,
        AssetRegistry Assets,
        out string Message)
    {
        ArgumentNullException.ThrowIfNull(Entries);
        ArgumentNullException.ThrowIfNull(Assets);
        Message = string.Empty;

        var WasVisible = HasVisibleScreens;
        ActiveAssets = Assets;
        PendingEntries = Entries.ToArray();

        if (!Playing)
        {
            return true;
        }

        if (PendingEntries.Count == 0)
        {
            Presenter.Clear();
            Host.ClearNativeSubmission();
        }
        else
        {
            if (!Presenter.SyncStack(PendingEntries, Assets, out Message))
            {
                return false;
            }
            Host.Update(0.0f, LastWidth, LastHeight);
        }

        if (WasVisible != HasVisibleScreens)
        {
            MarkupDirtyCallback?.Invoke();
        }
        return true;
    }

    public bool ClearDocument()
    {
        var WasVisible = HasVisibleScreens;
        PendingEntries = Array.Empty<UiResolvedScreenEntry>();
        Presenter.Clear();
        if (Playing)
        {
            Host.ClearNativeSubmission();
        }
        if (WasVisible != HasVisibleScreens)
        {
            MarkupDirtyCallback?.Invoke();
        }
        return true;
    }

    public void Tick(float DeltaSeconds, float Width, float Height)
    {
        if (Width > 1.0f && Height > 1.0f)
        {
            LastWidth = Width;
            LastHeight = Height;
        }
        if (!Playing || PendingEntries.Count == 0)
        {
            return;
        }
        Presenter.Tick(DeltaSeconds, LastWidth, LastHeight);
    }

    public void Dispose()
    {
        Playing = false;
        Presenter.Dispose();
        CanvasRegistry.Unregister(CanvasSlotId);
    }

    private string? ResolveTexturePath(string AssetUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(AssetUriOrPath))
        {
            return null;
        }
        var Trimmed = AssetUriOrPath.Trim();
        if (ActiveAssets is not null &&
            (Trimmed.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
             Trimmed.StartsWith("project://", StringComparison.OrdinalIgnoreCase)))
        {
            var Descriptor = ActiveAssets.Find(Trimmed);
            if (Descriptor is not null)
            {
                var Resolved = ActiveAssets.ResolvePath(Descriptor);
                if (Resolved is not null && TextureAsset.IsDescriptorPath(Resolved) && File.Exists(Resolved))
                {
                    try
                    {
                        var Texture = AssetContent.LoadTexture(ActiveAssets, Descriptor.Id);
                        return Texture.ResolveImagePath(ActiveAssets, Descriptor);
                    }
                    catch
                    {
                    }
                }
                return Resolved;
            }
        }
        return Trimmed;
    }

    private bool HandlePointer(
        string HostId,
        string SlotId,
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
        if (!Playing)
        {
            Handled = false;
            ResultFragment = string.Empty;
            return false;
        }

        var Ok = Host.DispatchPointer(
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
        if (Ok && Handled)
        {
            Presenter.FlushDirtySessions();
            Host.Update(0.0f, LastWidth, LastHeight);
        }
        else if (EventKind == 1 && !Handled)
        {
            UnhandledBackgroundPointerDown?.Invoke();
        }
        return Ok;
    }

    private bool HandleKey(
        string HostId,
        string SlotId,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        if (!Playing)
        {
            Handled = false;
            ResultFragment = string.Empty;
            return false;
        }

        var Ok = Host.DispatchKey(
            EventKind,
            KeyCode,
            Modifiers,
            TextUtf8,
            out Handled,
            out ResultFragment);
        if (Ok && Handled)
        {
            Presenter.FlushDirtySessions();
            Host.Update(0.0f, LastWidth, LastHeight);
        }
        return Ok;
    }
}
