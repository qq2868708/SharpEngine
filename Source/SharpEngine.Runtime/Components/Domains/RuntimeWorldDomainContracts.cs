using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Physics;

namespace SharpEngine.Components.Domains;

/// <summary>Engine-owned execution context passed to internal RuntimeWorld domain executors.</summary>
internal readonly struct RuntimeWorldDomainContext
{
    public float DeltaSeconds
    {
        get;
    }

    public SharpComponent[] ActiveComponents
    {
        get;
    }

    public RuntimeWorldDomainContext(float DeltaSeconds, SharpComponent[] ActiveComponents)
    {
        this.DeltaSeconds = DeltaSeconds;
        this.ActiveComponents = ActiveComponents;
    }
}

/// <summary>Narrow world capability surface exposed to internal engine domain executors.</summary>
internal interface IRuntimeWorldDomainHost
{
    ComponentRegistry Registry
    {
        get;
    }

    ulong Revision
    {
        get;
    }

    string? IdentityActiveCameraId
    {
        get;
    }

    IAudioRuntime AudioRuntime
    {
        get;
    }

    AssetRegistry? Assets
    {
        get;
    }

    PhysicsLayerMatrix PhysicsLayerMatrix
    {
        get;
    }

    IReadOnlyCollection<SharpEntity> LiveEntities
    {
        get;
    }

    PlayerControllerComponent? LocalPlayerController
    {
        get;
    }

    SharpEntity? FindEntity(string EntityId);

    SharpComponent? FindComponent(string ComponentId);

    SceneData CaptureScene();

    SceneData SnapshotScene();

    void ReportDiagnostic(string Code, string ComponentId, string Stage, Exception Error);

    void ReportConflictOnce(string Code, string ComponentId, string Message);

    void ReportNoteOnce(string Code, string ComponentId, string Message);

    void RunInPhase(Action Action);
}

/// <summary>Internal engine contract for domain executors orchestrated by RuntimeWorld's fixed phases.</summary>
internal interface IRuntimeWorldDomainExecutor
{
    string DomainId
    {
        get;
    }

    void OnWorldInitialized(in RuntimeWorldDomainContext Context);

    void OnFixedPostUpdate(in RuntimeWorldDomainContext Context);

    void OnPostEvaluate(in RuntimeWorldDomainContext Context);

    void OnPostFinalize(in RuntimeWorldDomainContext Context);

    void OnPostLateUpdate(in RuntimeWorldDomainContext Context);

    void OnDispose();
}

internal abstract class RuntimeWorldDomainExecutorBase : IRuntimeWorldDomainExecutor
{
    protected IRuntimeWorldDomainHost Host
    {
        get;
    }

    public abstract string DomainId
    {
        get;
    }

    protected RuntimeWorldDomainExecutorBase(IRuntimeWorldDomainHost Host)
    {
        this.Host = Host;
    }

    public virtual void OnWorldInitialized(in RuntimeWorldDomainContext Context)
    {
    }

    public virtual void OnFixedPostUpdate(in RuntimeWorldDomainContext Context)
    {
    }

    public virtual void OnPostEvaluate(in RuntimeWorldDomainContext Context)
    {
    }

    public virtual void OnPostFinalize(in RuntimeWorldDomainContext Context)
    {
    }

    public virtual void OnPostLateUpdate(in RuntimeWorldDomainContext Context)
    {
    }

    public virtual void OnDispose()
    {
    }
}

internal static class RuntimeWorldDomainHierarchy
{
    internal static int GetEntityDepth(SharpEntity Entity)
    {
        var Depth = 0;
        var Current = Entity.Parent;
        while (Current is not null)
        {
            Depth++;
            Current = Current.Parent;
        }
        return Depth;
    }
}
