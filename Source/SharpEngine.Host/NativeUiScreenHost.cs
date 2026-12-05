using System.Text;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Host;

/// <summary>Presents runtime UI screens through the pure-C# retained <see cref="UiHost"/>
/// and submits 2D canvas draw lists and snapshots through <see cref="NativeUiBridge"/>.</summary>
internal sealed unsafe class NativeUiScreenHost : IUiScreenHost
{
    private readonly NativeEngineApiTable* Api;
    private readonly Func<string, bool>? ActionHandler;
    private readonly UiHost Host;
    private AssetRegistry? ActiveAssets;
    private UiScreenInstance? ActiveInstance;
    private float LastWidth = 1280.0f;
    private float LastHeight = 720.0f;

    internal NativeUiScreenHost(nint Api, Func<string, bool>? ActionHandler = null)
    {
        this.Api = (NativeEngineApiTable*)Api;
        this.ActionHandler = ActionHandler;
        Host = new UiHost("game", "main");
        Host.TexturePathResolver = ResolveTexturePath;
        Host.ActionTriggered += OnHostActionTriggered;
        NativeUiBridge.SetInputHandlers(HandleNativePointer, HandleNativeKey);
    }

    public bool PresentScreen(
        UiDocumentAsset Document,
        AssetRegistry Assets,
        UiScreenRequest Request,
        out string Message)
    {
        Message = string.Empty;
        ArgumentNullException.ThrowIfNull(Document);
        ArgumentNullException.ThrowIfNull(Assets);
        ArgumentNullException.ThrowIfNull(Request);

        ActiveAssets = Assets;
        ActiveInstance?.Dispose();
        ActiveInstance = null;

        var TargetViewModel = Request.ViewModel;
        if (TargetViewModel is null && !string.IsNullOrWhiteSpace(Document.ViewModelContract))
        {
            TargetViewModel = UiViewModelRegistry.TryCreateDefault(Document.ViewModelContract);
        }

        var Instantiator = new UiScreenInstantiator(Assets);
        var Instance = Instantiator.Instantiate(
            Document,
            TargetViewModel,
            Request.Values,
            Request.Parts,
            Request.WidgetSlots,
            Request.AssetId);

        for (var Index = 0; Index < Instance.Diagnostics.Count; Index++)
        {
            var Diagnostic = Instance.Diagnostics[Index];
            if (string.Equals(Diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))
            {
                SharpLog.Warning("UiRuntime", $"{Diagnostic.Code} ({Diagnostic.NodeId}): {Diagnostic.Message}");
            }
        }

        ActiveInstance = Instance;
        Host.Theme = Instance.Theme;
        Host.ReferenceSize = Document.ReferenceSize;
        Host.Root = Instance.Root;
        Instance.Session.RefreshAll();

        ResolveViewportSize(Request.Width, Request.Height, out LastWidth, out LastHeight);
        Host.Update(0.0f, LastWidth, LastHeight);
        return true;
    }

    public bool ClearDocument()
    {
        ActiveInstance?.Dispose();
        ActiveInstance = null;
        Host.ReferenceSize = null;
        Host.Root = null;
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
        if (ActiveInstance is not null)
        {
            ActiveInstance.Session.FlushDirty();
        }
        Host.Update(DeltaSeconds, LastWidth, LastHeight);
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
                return ActiveAssets.ResolvePath(Descriptor);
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
        if (Ok && Handled && ActiveInstance is not null)
        {
            ActiveInstance.Session.FlushDirty();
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
        if (Ok && Handled && ActiveInstance is not null)
        {
            ActiveInstance.Session.FlushDirty();
            Host.Update(0.0f, LastWidth, LastHeight);
        }
        return Ok;
    }
}
