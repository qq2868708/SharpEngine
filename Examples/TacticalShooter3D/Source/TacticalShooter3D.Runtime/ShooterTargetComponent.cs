using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Components;

namespace TacticalShooter3D.Runtime;

[ComponentTypeId("c710f5a1-3b2c-4e8a-9d11-7e5a0c4b1102")]
[ComponentSchemaVersion(1)]
[AddComponentMenu("Shooter/Patrol Target Drone")]
public sealed partial class ShooterTargetComponent : SharpComponent
{
    public Vector3 HomePosition = new(0.0f, 1.85f, -4.0f);
    public float PatrolAmplitudeX = 2.4f;
    public float PatrolAmplitudeY = 0.25f;
    public float PatrolSpeed = 1.2f;
    public float PatrolPhase = 0.0f;
    [Range(0.15, 3.0)]
    public float HitRadius = 0.64f;
    [Range(0.08, 1.5)]
    public float CritRadius = 0.28f;
    [Range(10, 500)]
    public int MaxHealth = 75;
    [Range(10, 1000)]
    public int ScoreValue = 100;
    [Range(0.5, 15.0)]
    public float RespawnSeconds = 2.4f;
    public AssetRef<MaterialAsset> HealthyMaterial = new("project://materials/drone-healthy");
    public AssetRef<MaterialAsset> HitFlashMaterial = new("project://materials/drone-hit-flash");

    private int CurrentHealthValue;
    private float ElapsedTime;
    private float HitFlashTimer;
    private float RespawnTimer;
    private float RecoilScaleTimer;
    private Vector3 CurrentWorldPositionValue;
    private bool DestroyedValue;

    public bool IsDestroyed
    {
        get
        {
            return DestroyedValue;
        }
    }

    public int CurrentHealth
    {
        get
        {
            return CurrentHealthValue;
        }
    }

    public Vector3 CurrentWorldPosition
    {
        get
        {
            return CurrentWorldPositionValue;
        }
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.MaxHealth < 10)
        {
            Diagnostics.Error("TARGET_HEALTH_INVALID", nameof(MaxHealth), "MaxHealth must be at least 10");
        }
        if (State.HitRadius <= 0.1f)
        {
            Diagnostics.Error("TARGET_RADIUS_INVALID", nameof(HitRadius), "HitRadius must be greater than 0.1");
        }
    }

    protected override void OnStart()
    {
        CurrentHealthValue = Math.Max(10, MaxHealth);
        CurrentWorldPositionValue = HomePosition;
        DestroyedValue = false;
        HitFlashTimer = 0.0f;
        RespawnTimer = 0.0f;
        RecoilScaleTimer = 0.0f;
        ApplyMaterial(HealthyMaterial);
    }

    protected override void OnUpdate(float DeltaSeconds)
    {
        var Transform = Entity.GetComponent<TransformComponent>();
        if (Transform is null)
        {
            return;
        }

        if (DestroyedValue)
        {
            RespawnTimer -= DeltaSeconds;
            if (RespawnTimer <= 0.0f)
            {
                DestroyedValue = false;
                CurrentHealthValue = Math.Max(10, MaxHealth);
                HitFlashTimer = 0.0f;
                RecoilScaleTimer = 0.16f;
                ApplyMaterial(HealthyMaterial);
            }
            else
            {
                Transform.Scale = new Vector3(0.001f, 0.001f, 0.001f);
                return;
            }
        }

        ElapsedTime += DeltaSeconds * MathF.Max(0.1f, PatrolSpeed);
        var OffsetX = MathF.Sin(ElapsedTime + PatrolPhase) * PatrolAmplitudeX;
        var OffsetY = MathF.Sin((ElapsedTime * 1.7f) + PatrolPhase) * PatrolAmplitudeY;
        var OffsetZ = MathF.Cos((ElapsedTime * 0.65f) + PatrolPhase) * 0.35f;
        CurrentWorldPositionValue = HomePosition + new Vector3(OffsetX, OffsetY, OffsetZ);
        Transform.Position = CurrentWorldPositionValue;

        var Yaw = MathF.Sin(ElapsedTime + PatrolPhase) * 24.0f;
        var Pitch = MathF.Cos((ElapsedTime * 1.4f) + PatrolPhase) * 8.0f;
        Transform.Rotation = new Vector3(Pitch, Yaw, 0.0f);

        if (HitFlashTimer > 0.0f)
        {
            HitFlashTimer -= DeltaSeconds;
            if (HitFlashTimer <= 0.0f)
            {
                ApplyMaterial(HealthyMaterial);
            }
        }

        if (RecoilScaleTimer > 0.0f)
        {
            RecoilScaleTimer = MathF.Max(0.0f, RecoilScaleTimer - DeltaSeconds);
            var Pulse = 1.0f + (RecoilScaleTimer * 1.15f);
            Transform.Scale = new Vector3(Pulse, Pulse, Pulse);
        }
        else
        {
            Transform.Scale = Vector3.One;
        }
    }

    public bool TryRaycast(
        Vector3 RayOrigin,
        Vector3 RayDirection,
        out float Distance,
        out bool IsCrit)
    {
        Distance = float.PositiveInfinity;
        IsCrit = false;
        if (DestroyedValue || !IsAlive)
        {
            return false;
        }

        var Center = CurrentWorldPositionValue;
        var ToCenter = Center - RayOrigin;
        var Projection = Vector3.Dot(ToCenter, RayDirection);
        if (Projection <= 0.0f)
        {
            return false;
        }

        var ClosestPoint = RayOrigin + (RayDirection * Projection);
        var DistSq = Vector3.DistanceSquared(ClosestPoint, Center);
        var Radius = MathF.Max(0.15f, HitRadius);
        if (DistSq > Radius * Radius)
        {
            return false;
        }

        var Offset = MathF.Sqrt(MathF.Max(0.0f, (Radius * Radius) - DistSq));
        Distance = MathF.Max(0.05f, Projection - Offset);
        IsCrit = DistSq <= (CritRadius * CritRadius);
        return true;
    }

    public bool ApplyDamage(int Damage, out int AwardedScore)
    {
        AwardedScore = 0;
        if (DestroyedValue || !IsAlive)
        {
            return false;
        }

        CurrentHealthValue = Math.Max(0, CurrentHealthValue - Math.Max(1, Damage));
        HitFlashTimer = 0.14f;
        RecoilScaleTimer = 0.14f;
        ApplyMaterial(HitFlashMaterial);

        if (CurrentHealthValue <= 0)
        {
            DestroyedValue = true;
            RespawnTimer = MathF.Max(0.6f, RespawnSeconds);
            AwardedScore = Math.Max(10, ScoreValue);
            var Transform = Entity.GetComponent<TransformComponent>();
            if (Transform is not null)
            {
                Transform.Scale = new Vector3(0.001f, 0.001f, 0.001f);
            }
            return true;
        }

        return false;
    }

    private void ApplyMaterial(AssetRef<MaterialAsset> MaterialRef)
    {
        if (string.IsNullOrWhiteSpace(MaterialRef.Id))
        {
            return;
        }
        var Mesh = Entity.GetComponent<StaticMeshComponent>();
        if (Mesh is not null && Mesh.IsAlive)
        {
            Mesh.Material = MaterialRef;
        }
    }
}
