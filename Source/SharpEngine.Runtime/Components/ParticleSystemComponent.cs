using SharpEngine.Particles;

namespace SharpEngine.Components;

public enum ParticleEmissionShape
{
    Point = 0,
    Sphere = 1,
    Cone = 2,
}

public enum ParticleBlendMode
{
    AlphaBlend = 0,
    Additive = 1,
}

[ComponentTypeId("engine.particle-system"), ComponentSchemaVersion(1),
    AddComponentMenu("Effects/Particle System"), RequireComponent(typeof(TransformComponent))]
public sealed partial class ParticleSystemComponent : SharpComponent
{
    [Range(1, 2000)]
    public int MaxParticles = 128;

    [Range(0.0, 500.0)]
    public float EmissionRate = 20.0f;

    [Range(0, 500)]
    public int BurstCount = 0;

    [Range(0.01, 60.0)]
    public float Lifetime = 2.0f;

    [Range(0.0, 200.0)]
    public float StartSpeed = 3.0f;

    [Range(0.001, 50.0)]
    public float StartSize = 0.25f;

    [Range(0.0, 50.0)]
    public float EndSize = 0.05f;

    public Color StartColor = Color.White;

    public Color EndColor = new(1.0f, 1.0f, 1.0f, 0.0f);

    [Range(-10.0, 10.0)]
    public float GravityScale = 0.0f;

    public ParticleEmissionShape Shape = ParticleEmissionShape.Cone;

    [Range(0.0, 100.0)]
    public float ShapeRadius = 0.5f;

    [Range(0.0, 89.0)]
    public float ConeAngle = 25.0f;

    public bool Loop = true;

    public bool PlayOnStart = true;

    public ParticleBlendMode BlendMode = ParticleBlendMode.AlphaBlend;

    private bool IsPlayingValue;
    private bool RestartRequestedValue;
    private bool ClearRequestedValue;
    private int PendingManualBurstValue;
    private ParticleRenderItem[] LiveParticlesValue = Array.Empty<ParticleRenderItem>();

    public bool IsPlaying
    {
        get
        {
            return IsPlayingValue;
        }
    }

    public int AliveCount
    {
        get
        {
            return LiveParticlesValue.Length;
        }
    }

    public void Play()
    {
        EnsureAliveOnWorldThread();
        if (!IsPlayingValue)
        {
            RestartRequestedValue = true;
        }
        IsPlayingValue = true;
    }

    public void Stop(bool ClearExisting = false)
    {
        EnsureAliveOnWorldThread();
        IsPlayingValue = false;
        RestartRequestedValue = false;
        if (ClearExisting)
        {
            ClearRequestedValue = true;
            LiveParticlesValue = Array.Empty<ParticleRenderItem>();
        }
    }

    public void EmitBurst(int Count)
    {
        EnsureAliveOnWorldThread();
        if (Count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Count), "Burst count must be nonnegative.");
        }
        if (Count == 0)
        {
            return;
        }
        PendingManualBurstValue = checked(PendingManualBurstValue + Count);
    }

    protected override void OnStart()
    {
        if (PlayOnStart && !IsPlayingValue)
        {
            IsPlayingValue = true;
            RestartRequestedValue = true;
        }
    }

    protected override void OnDisable()
    {
        IsPlayingValue = false;
        RestartRequestedValue = false;
        ClearRequestedValue = true;
        PendingManualBurstValue = 0;
        LiveParticlesValue = Array.Empty<ParticleRenderItem>();
    }

    protected override void OnUninitialize()
    {
        IsPlayingValue = false;
        RestartRequestedValue = false;
        ClearRequestedValue = true;
        PendingManualBurstValue = 0;
        LiveParticlesValue = Array.Empty<ParticleRenderItem>();
    }

    protected internal override ComponentFrameState? CaptureFrameState()
    {
        if (!IsAlive || !EffectiveEnabled || !Entity.ActiveInHierarchy)
        {
            return null;
        }
        return new ParticleFrameState(
            Entity.EntityId,
            ComponentId,
            BlendMode,
            LiveParticlesValue);
    }

    internal bool ConsumeRestartRequested()
    {
        var Value = RestartRequestedValue;
        RestartRequestedValue = false;
        return Value;
    }

    internal bool ConsumeClearRequested()
    {
        var Value = ClearRequestedValue;
        ClearRequestedValue = false;
        return Value;
    }

    internal int ConsumePendingManualBurst()
    {
        var Value = PendingManualBurstValue;
        PendingManualBurstValue = 0;
        return Value;
    }

    internal void SetPlayingFromExecutor(bool Playing)
    {
        IsPlayingValue = Playing;
    }

    internal void UpdateLiveParticles(ParticleRenderItem[] Particles)
    {
        LiveParticlesValue = Particles;
    }

    private void EnsureAliveOnWorldThread()
    {
        if (!IsAlive)
        {
            throw new InvalidOperationException("ParticleSystemComponent is not alive.");
        }
        World.CheckThread();
    }

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (State.MaxParticles < 1 || State.MaxParticles > 2000)
        {
            Diagnostics.Error("PARTICLE_MAX_PARTICLES_INVALID", nameof(MaxParticles),
                "MaxParticles must be in [1, 2000]");
        }
        if (!float.IsFinite(State.EmissionRate) || State.EmissionRate < 0.0f || State.EmissionRate > 500.0f)
        {
            Diagnostics.Error("PARTICLE_EMISSION_RATE_INVALID", nameof(EmissionRate),
                "EmissionRate must be finite and in [0, 500]");
        }
        if (State.BurstCount < 0 || State.BurstCount > 500)
        {
            Diagnostics.Error("PARTICLE_BURST_COUNT_INVALID", nameof(BurstCount),
                "BurstCount must be in [0, 500]");
        }
        if (!float.IsFinite(State.Lifetime) || State.Lifetime < 0.01f || State.Lifetime > 60.0f)
        {
            Diagnostics.Error("PARTICLE_LIFETIME_INVALID", nameof(Lifetime),
                "Lifetime must be finite and in [0.01, 60]");
        }
        if (!float.IsFinite(State.StartSpeed) || State.StartSpeed < 0.0f || State.StartSpeed > 200.0f)
        {
            Diagnostics.Error("PARTICLE_START_SPEED_INVALID", nameof(StartSpeed),
                "StartSpeed must be finite and in [0, 200]");
        }
        if (!float.IsFinite(State.StartSize) || State.StartSize < 0.001f || State.StartSize > 50.0f)
        {
            Diagnostics.Error("PARTICLE_START_SIZE_INVALID", nameof(StartSize),
                "StartSize must be finite and in [0.001, 50]");
        }
        if (!float.IsFinite(State.EndSize) || State.EndSize < 0.0f || State.EndSize > 50.0f)
        {
            Diagnostics.Error("PARTICLE_END_SIZE_INVALID", nameof(EndSize),
                "EndSize must be finite and in [0, 50]");
        }
        if (!IsValidColor(State.StartColor))
        {
            Diagnostics.Error("PARTICLE_START_COLOR_INVALID", nameof(StartColor),
                "StartColor channels must be finite and nonnegative");
        }
        if (!IsValidColor(State.EndColor))
        {
            Diagnostics.Error("PARTICLE_END_COLOR_INVALID", nameof(EndColor),
                "EndColor channels must be finite and nonnegative");
        }
        if (!float.IsFinite(State.GravityScale) || State.GravityScale < -10.0f || State.GravityScale > 10.0f)
        {
            Diagnostics.Error("PARTICLE_GRAVITY_SCALE_INVALID", nameof(GravityScale),
                "GravityScale must be finite and in [-10, 10]");
        }
        if (!Enum.IsDefined(State.Shape))
        {
            Diagnostics.Error("PARTICLE_SHAPE_INVALID", nameof(Shape),
                "Shape must be a valid ParticleEmissionShape");
        }
        if (!float.IsFinite(State.ShapeRadius) || State.ShapeRadius < 0.0f || State.ShapeRadius > 100.0f)
        {
            Diagnostics.Error("PARTICLE_SHAPE_RADIUS_INVALID", nameof(ShapeRadius),
                "ShapeRadius must be finite and in [0, 100]");
        }
        if (!float.IsFinite(State.ConeAngle) || State.ConeAngle < 0.0f || State.ConeAngle > 89.0f)
        {
            Diagnostics.Error("PARTICLE_CONE_ANGLE_INVALID", nameof(ConeAngle),
                "ConeAngle must be finite and in [0, 89]");
        }
        if (!Enum.IsDefined(State.BlendMode))
        {
            Diagnostics.Error("PARTICLE_BLEND_MODE_INVALID", nameof(BlendMode),
                "BlendMode must be a valid ParticleBlendMode");
        }
    }

    private static bool IsValidColor(Color Value)
    {
        return float.IsFinite(Value.R) && Value.R >= 0.0f &&
            float.IsFinite(Value.G) && Value.G >= 0.0f &&
            float.IsFinite(Value.B) && Value.B >= 0.0f &&
            float.IsFinite(Value.A) && Value.A >= 0.0f;
    }
}
