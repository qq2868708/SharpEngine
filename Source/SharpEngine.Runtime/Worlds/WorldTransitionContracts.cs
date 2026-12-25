using SharpEngine.Components;

namespace SharpEngine.Worlds;

public enum WorldTransitionStatus : byte
{
    None = 0,
    Pending = 1,
    Succeeded = 2,
    Rejected = 3,
    Cancelled = 4,
}

public sealed record WorldTransitionRequest(
    string TransitionId,
    string? WorldIdOrPath,
    SceneData? InlineScene,
    string? SourcePath,
    ComponentRegistry? Registry,
    bool ClearRuntimeUi = true,
    bool StopAllAudio = false);

public sealed record WorldTransitionEvent(
    string? PreviousWorldId,
    string NextWorldId,
    string SourcePath,
    string TransitionId);

/// <summary>Deferred frame-boundary runtime world switching contract.</summary>
public interface IWorldTransitionRuntime
{
    RuntimeWorld? ActiveWorld
    {
        get;
    }

    bool HasPendingWorldTransition
    {
        get;
    }

    WorldTransitionStatus LastTransitionStatus
    {
        get;
    }

    string? LastTransitionError
    {
        get;
    }

    WorldTransitionRequest RequestLoadWorld(
        string WorldIdOrPath,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false);

    WorldTransitionRequest RequestLoadWorld(
        SceneData Scene,
        ComponentRegistry? Registry = null,
        string? SourcePath = null,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false);

    event Action<WorldTransitionEvent>? WorldUnloading;

    event Action<WorldTransitionEvent>? WorldLoaded;
}
