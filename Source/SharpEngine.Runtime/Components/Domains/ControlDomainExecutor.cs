namespace SharpEngine.Components.Domains;

/// <summary>Resolves active player control ownership, input clearing, and controller view camera selection.</summary>
internal sealed class ControlDomainExecutor : RuntimeWorldDomainExecutorBase
{
    public override string DomainId
    {
        get
        {
            return "control";
        }
    }

    public ControlDomainExecutor(IRuntimeWorldDomainHost Host)
        : base(Host)
    {
    }

    public PlayerControllerComponent? ResolveLocalPlayerController()
    {
        PlayerControllerComponent? Best = null;
        foreach (var Entity in Host.LiveEntities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            foreach (var Component in Entity.MutableComponents)
            {
                var Controller = Component as PlayerControllerComponent;
                if (Controller is null || !Controller.IsAlive || !Controller.EffectiveEnabled)
                {
                    continue;
                }
                var Controlled = Controller.ControlledEntity;
                if (Controlled is null || !Controlled.IsAlive || !Controlled.ActiveInHierarchy)
                {
                    continue;
                }
                var Controllable = Controlled.GetComponent<ControllableComponent>();
                if (Controllable is null || !Controllable.ControlEnabled || !Controllable.EffectiveEnabled)
                {
                    continue;
                }
                if (Best is null ||
                    Controller.Priority > Best.Priority ||
                    (Controller.Priority == Best.Priority &&
                     string.CompareOrdinal(Controller.ComponentId, Best.ComponentId) < 0))
                {
                    Best = Controller;
                }
            }
        }
        return Best;
    }

    public void ClearPlayerInput()
    {
        foreach (var Entity in Host.LiveEntities)
        {
            foreach (var Component in Entity.MutableComponents)
            {
                var Controller = Component as PlayerControllerComponent;
                if (Controller is not null)
                {
                    Controller.ClearPlayerInput();
                }
            }
        }
    }

    public string? ResolveActiveCameraId(string? FallbackCameraId)
    {
        var PlayerCamera = ResolveLocalPlayerController()?.ViewCamera;
        if (PlayerCamera is not null &&
            PlayerCamera.IsAlive &&
            PlayerCamera.Enabled &&
            PlayerCamera.Entity.ActiveInHierarchy)
        {
            return PlayerCamera.Entity.EntityId;
        }
        return FallbackCameraId;
    }
}
