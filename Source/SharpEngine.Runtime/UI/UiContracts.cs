namespace SharpEngine.UI;

using System.Text.Json.Nodes;

public enum UiScreenLayer
{
    Hud = 0,
    Menu = 100,
    Modal = 200,
    Overlay = 300,
}

public sealed record UiViewModelContract(
    string Id,
    int Version,
    string RuntimeType,
    string JsonSchema)
{
    public string Key
    {
        get
        {
            return $"{Id}@{Version}";
        }
    }
}

/// <summary>Result of asking the runtime to present a UI screen. The screen asset is
/// authoritative; the presented document is transient runtime state.</summary>
public sealed record UiScreenResult(
    bool Success,
    string Code,
    string? AssetId,
    string Message);

/// <summary>One request to present a screen. <paramref name="Values"/> and
/// <paramref name="Parts"/> are per-use data: a <c>&lt;template&gt;</c> screen renders
/// them each time, while a complete document ignores them.</summary>
public sealed record UiScreenRequest(
    string AssetId,
    JsonObject? Values = null,
    IReadOnlyDictionary<string, IUiLayoutPart>? Parts = null,
    float Width = 1280,
    float Height = 720,
    object? ViewModel = null,
    IReadOnlyDictionary<string, UiWidget>? WidgetSlots = null,
    UiScreenLayer Layer = UiScreenLayer.Hud,
    string? ScreenKey = null,
    bool ModalBlockInput = false,
    string? ModalBackdropColor = null);

public sealed record UiActiveScreenLayerInfo(
    string ScreenKey,
    string AssetId,
    UiScreenLayer Layer,
    bool ModalBlockInput,
    string? ViewModelContract,
    int Order);

public sealed record UiResolvedScreenEntry(
    string ScreenKey,
    Assets.UiDocumentAsset Document,
    UiScreenRequest Request,
    int Order);

/// <summary>Native presentation of one retained runtime screen.</summary>
public interface IUiScreenHost
{
    bool PresentScreen(Assets.UiDocumentAsset Document, Assets.AssetRegistry Assets, UiScreenRequest Request, out string Message);

    bool ClearDocument();

    void Tick(float DeltaSeconds, float Width, float Height);
}

/// <summary>Native presentation supporting multiple live ordered layers and modal input blocking.</summary>
public interface IUiLayeredScreenHost : IUiScreenHost
{
    bool SyncScreenStack(
        IReadOnlyList<UiResolvedScreenEntry> Entries,
        Assets.AssetRegistry Assets,
        out string Message);
}

public interface IUiRuntime
{
    IReadOnlyList<UiViewModelContract> ViewModelContracts
    {
        get;
    }

    IDisposable RegisterViewModel<T>(string Id, int Version) where T : class;

    /// <summary>Asset id of the primary or topmost screen currently presented by game code,
    /// or null when no screen is shown. This is transient state.</summary>
    string? ActiveScreenId
    {
        get;
    }

    IReadOnlyList<UiActiveScreenLayerInfo> ActiveScreens
    {
        get;
    }

    bool HasModalScreen
    {
        get;
    }

    /// <summary>Presents a project <c>UiDocument</c> (<c>.sui</c>) asset and replaces existing screens on its target layer.</summary>
    UiScreenResult ShowScreen(string AssetId);

    /// <summary>Presents a project <c>UiDocument</c> (<c>.sui</c>) asset bound to a live ViewModel.</summary>
    UiScreenResult ShowScreen(string AssetId, object? ViewModel);

    /// <summary>Presents a screen with explicit request parameters and widget slots.</summary>
    UiScreenResult ShowScreen(UiScreenRequest Request);

    /// <summary>Pushes a screen onto the multi-layer stack without destroying lower layers.</summary>
    UiScreenResult PushScreen(
        string AssetId,
        object? ViewModel = null,
        UiScreenLayer Layer = UiScreenLayer.Modal,
        string? ScreenKey = null,
        bool? ModalBlockInput = null,
        string? ModalBackdropColor = null);

    /// <summary>Pushes a screen request onto the multi-layer stack.</summary>
    UiScreenResult PushScreen(UiScreenRequest Request);

    /// <summary>Pops a screen by key, or pops the topmost non-HUD layer (or topmost screen) if omitted.</summary>
    UiScreenResult PopScreen(string? ScreenKey = null);

    /// <summary>Removes all active screens in the given layer.</summary>
    UiScreenResult ClearLayer(UiScreenLayer Layer);

    /// <summary>Routes one native UI action to the parts of the active screen.</summary>
    bool HandleScreenAction(string Action);

    /// <summary>Removes all visible screens without unloading the UI host.</summary>
    void ClearScreen();
}
