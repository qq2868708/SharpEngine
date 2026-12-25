using SharpEngine.World;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private bool ShowCollidersState;
    private bool ShowLightsState;
    private bool ShowNavigationState;
    private bool ShowAudioState;

    /// <summary>Transient viewport overlay toggle for collider wireframes. Never serialized into .sworld or Undo.</summary>
    public bool ShowColliders
    {
        get
        {
            return ShowCollidersState;
        }
        set
        {
            if (ShowCollidersState != value)
            {
                ShowCollidersState = value;
                MarkExtensionUiDirty();
            }
        }
    }

    /// <summary>Transient viewport overlay toggle for light gizmos and range bounds. Never serialized into .sworld or Undo.</summary>
    public bool ShowLights
    {
        get
        {
            return ShowLightsState;
        }
        set
        {
            if (ShowLightsState != value)
            {
                ShowLightsState = value;
                MarkExtensionUiDirty();
            }
        }
    }

    /// <summary>Transient viewport overlay toggle for navigation surface grids and agent paths. Never serialized into .sworld or Undo.</summary>
    public bool ShowNavigation
    {
        get
        {
            return ShowNavigationState;
        }
        set
        {
            if (ShowNavigationState != value)
            {
                ShowNavigationState = value;
                MarkExtensionUiDirty();
            }
        }
    }

    /// <summary>Transient viewport overlay toggle for spatial audio Min/Max distance spheres. Never serialized into .sworld or Undo.</summary>
    public bool ShowAudio
    {
        get
        {
            return ShowAudioState;
        }
        set
        {
            if (ShowAudioState != value)
            {
                ShowAudioState = value;
                MarkExtensionUiDirty();
            }
        }
    }

    /// <summary>Combined transient scene viewport debug draw options.</summary>
    public SceneDebugDrawOptions DebugDrawOptions
    {
        get
        {
            return new SceneDebugDrawOptions(
                ShowCollidersState,
                ShowLightsState,
                ShowNavigationState,
                ShowAudioState);
        }
    }

    internal object DescribeDebugDraw()
    {
        return new
        {
            showColliders = ShowCollidersState,
            showLights = ShowLightsState,
            showNavigation = ShowNavigationState,
            showAudio = ShowAudioState,
        };
    }

    private bool HandleDebugDrawAction(string Action)
    {
        const string Prefix = "editor.debug-draw:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var Parts = Action[Prefix.Length..].Split(':', 2);
        if (Parts.Length != 2)
        {
            return true;
        }

        var Flag = Parts[0].Trim().ToLowerInvariant();
        var Mode = Parts[1].Trim().ToLowerInvariant();

        bool ResolveNext(bool Current)
        {
            if (Mode == "true")
            {
                return true;
            }
            if (Mode == "false")
            {
                return false;
            }
            if (Mode == "toggle")
            {
                return !Current;
            }
            return Current;
        }

        if (Flag == "colliders")
        {
            ShowColliders = ResolveNext(ShowCollidersState);
            SetStatus($"Debug Draw: Colliders {(ShowCollidersState ? "ON" : "OFF")}");
            return true;
        }
        if (Flag == "lights")
        {
            ShowLights = ResolveNext(ShowLightsState);
            SetStatus($"Debug Draw: Lights {(ShowLightsState ? "ON" : "OFF")}");
            return true;
        }
        if (Flag == "navigation")
        {
            ShowNavigation = ResolveNext(ShowNavigationState);
            SetStatus($"Debug Draw: Navigation {(ShowNavigationState ? "ON" : "OFF")}");
            return true;
        }
        if (Flag == "audio")
        {
            ShowAudio = ResolveNext(ShowAudioState);
            SetStatus($"Debug Draw: Audio {(ShowAudioState ? "ON" : "OFF")}");
            return true;
        }

        return true;
    }
}
