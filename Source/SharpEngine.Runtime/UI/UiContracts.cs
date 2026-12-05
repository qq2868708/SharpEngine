namespace SharpEngine.UI;

using System.Text.Json.Nodes;

public sealed record UiViewModelContract(string Id, int Version,
    string RuntimeType, string JsonSchema)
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
public sealed record UiScreenResult(bool Success, string Code, string? AssetId,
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
    IReadOnlyDictionary<string, UiWidget>? WidgetSlots = null);

/// <summary>Native presentation of one retained runtime screen.</summary>
public interface IUiScreenHost
{
    bool PresentScreen(Assets.UiDocumentAsset Document, Assets.AssetRegistry Assets, UiScreenRequest Request, out string Message);

    bool ClearDocument();

    void Tick(float DeltaSeconds, float Width, float Height);
}

public interface IUiRuntime
{
    IReadOnlyList<UiViewModelContract> ViewModelContracts
    {
        get;
    }

    IDisposable RegisterViewModel<T>(string Id, int Version) where T : class;

    /// <summary>Asset id currently presented by game code, or null when no screen is
    /// shown. This is transient state; it is never persisted into project assets.</summary>
    string? ActiveScreenId
    {
        get;
    }

    /// <summary>Presents a project <c>UiDocument</c> (<c>.sui</c>) asset and replaces any visible screen.</summary>
    UiScreenResult ShowScreen(string AssetId);

    /// <summary>Presents a project <c>UiDocument</c> (<c>.sui</c>) asset bound to a live ViewModel.</summary>
    UiScreenResult ShowScreen(string AssetId, object? ViewModel);

    /// <summary>Presents a screen with explicit request parameters and widget slots.</summary>
    UiScreenResult ShowScreen(UiScreenRequest Request);

    /// <summary>Routes one native UI action to the parts of the active screen.</summary>
    bool HandleScreenAction(string Action);

    /// <summary>Removes the visible screen without unloading the UI host.</summary>
    void ClearScreen();
}
