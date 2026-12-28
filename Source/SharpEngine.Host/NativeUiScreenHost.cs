using System.Text;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Host;

/// <summary>Presents runtime UI screens through the pure-C# retained <see cref="UiHost"/>
/// and submits 2D canvas draw lists and snapshots through <see cref="NativeUiBridge"/>.</summary>
internal sealed unsafe class NativeUiScreenHost : IUiLayeredScreenHost
{
    private readonly NativeEngineApiTable* Api;
    private readonly Func<string, bool>? ActionHandler;
    private readonly UiHost Host;
    private readonly UiScreenStackPresenter Presenter;
    private AssetRegistry? ActiveAssets;
    private float LastWidth = 1280.0f;
    private float LastHeight = 720.0f;

    internal NativeUiScreenHost(nint Api, Func<string, bool>? ActionHandler = null)
    {
        this.Api = (NativeEngineApiTable*)Api;
        this.ActionHandler = ActionHandler;
        Host = new UiHost("game", "main");
        Host.TexturePathResolver = ResolveTexturePath;
        Host.ActionTriggered += OnHostActionTriggered;
        Presenter = new UiScreenStackPresenter(Host);
        NativeUiBridge.SetInputHandlers(HandleNativePointer, HandleNativeKey);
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
        ActiveAssets = Assets;
        if (Entries.Count == 0)
        {
            Message = string.Empty;
            return ClearDocument();
        }
        if (!Presenter.SyncStack(Entries, Assets, out Message))
        {
            return false;
        }
        var PrimaryRequest = Entries[0].Request;
        ResolveViewportSize(PrimaryRequest.Width, PrimaryRequest.Height, out LastWidth, out LastHeight);
        Host.Update(0.0f, LastWidth, LastHeight);
        return true;
    }

    public bool ClearDocument()
    {
        Presenter.Clear();
        Host.Update(0.0f, MathF.Max(1.0f, LastWidth), MathF.Max(1.0f, LastHeight));

        if (Api is not null && Api->Version >= 19 && Api->ClearUiDocument is not null)
        {
            return Api->ClearUiDocument() != 0;
        }
        return true;
    }

    public void Tick(float DeltaSeconds, float Width, float Height)
    {
        if (Width > 0.0f && Height > 0.0f)
        {
            LastWidth = Width;
            LastHeight = Height;
        }
        Presenter.Tick(DeltaSeconds, LastWidth, LastHeight);
    }

    private void ResolveViewportSize(float RequestWidth, float RequestHeight, out float Width, out float Height)
    {
        Width = RequestWidth > 0.0f ? RequestWidth : LastWidth;
        Height = RequestHeight > 0.0f ? RequestHeight : LastHeight;
        if (Api is not null && Api->GetViewportRect is not null)
        {
            float Vx = 0.0f;
            float Vy = 0.0f;
            float Vw = 0.0f;
            float Vh = 0.0f;
            if (Api->GetViewportRect(&Vx, &Vy, &Vw, &Vh) != 0 && Vw > 0.0f && Vh > 0.0f)
            {
                Width = Vw;
                Height = Vh;
            }
        }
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

    private void OnHostActionTriggered(string Action)
    {
        if (string.IsNullOrWhiteSpace(Action))
        {
            return;
        }
        ActionHandler?.Invoke(Action);
    }

    private bool HandleNativePointer(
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
        if (!string.Equals(HostId, "game", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(HostId, string.Empty, StringComparison.Ordinal))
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
        return Ok;
    }

    private bool HandleNativeKey(
        string HostId,
        string SlotId,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        if (!string.Equals(HostId, "game", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(HostId, string.Empty, StringComparison.Ordinal))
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
