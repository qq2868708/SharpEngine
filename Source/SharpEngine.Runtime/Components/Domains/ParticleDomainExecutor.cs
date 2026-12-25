using System.Numerics;
using System.Text;
using SharpEngine.Mathematics;
using SharpEngine.Particles;
using SharpEngine.Physics;

namespace SharpEngine.Components.Domains;

/// <summary>Owns deterministic fixed-step particle simulation and read-only particle snapshot generation.</summary>
internal sealed class ParticleDomainExecutor : RuntimeWorldDomainExecutorBase
{
    private struct SimulatedParticle
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public float Age;
        public float Lifetime;
        public float StartSize;
        public float EndSize;
        public Vector4 StartColor;
        public Vector4 EndColor;
    }

    private sealed class EmitterRuntimeState
    {
        public uint PrngState;
        public readonly List<SimulatedParticle> Particles = new();
        public float EmissionAccumulator;
        public float ElapsedTime;
        public bool InitialBurstTriggered;
        public ulong EmittedTotal;

        public EmitterRuntimeState(uint Seed)
        {
            PrngState = Seed;
        }
    }

    private readonly Dictionary<string, EmitterRuntimeState> EmitterStates = new(StringComparer.Ordinal);

    public override string DomainId
    {
        get
        {
            return "particles";
        }
    }

    public ParticleDomainExecutor(IRuntimeWorldDomainHost Host)
        : base(Host)
    {
    }

    public override void OnFixedPostUpdate(in RuntimeWorldDomainContext Context)
    {
        StepParticles(Context.DeltaSeconds, Context.ActiveComponents);
    }

    public override void OnDispose()
    {
        EmitterStates.Clear();
    }

    public ParticleSnapshot BuildSnapshot()
    {
        var AllSystems = Host.LiveEntities
            .SelectMany(Entity => Entity.MutableComponents)
            .OfType<ParticleSystemComponent>()
            .Where(System => System.IsAlive)
            .OrderBy(System => System.ComponentId, StringComparer.Ordinal)
            .ToArray();

        if (AllSystems.Length == 0)
        {
            return ParticleSnapshot.Empty(Host.Revision);
        }

        var Observations = new List<ParticleEmitterObservation>(AllSystems.Length);
        var TotalAlive = 0;
        for (var Index = 0; Index < AllSystems.Length; Index++)
        {
            var System = AllSystems[Index];
            var HasState = EmitterStates.TryGetValue(System.ComponentId, out var State);
            var AliveCount = 0;
            var ElapsedTime = 0.0f;
            var EmittedTotal = 0UL;
            if (HasState && State is not null && System.EffectiveEnabled && System.Entity.ActiveInHierarchy)
            {
                AliveCount = State.Particles.Count;
                ElapsedTime = State.ElapsedTime;
                EmittedTotal = State.EmittedTotal;
            }
            TotalAlive += AliveCount;
            Observations.Add(new ParticleEmitterObservation(
                System.Entity.EntityId,
                System.ComponentId,
                System.IsPlaying && System.EffectiveEnabled && System.Entity.ActiveInHierarchy,
                AliveCount,
                System.MaxParticles,
                System.BlendMode,
                ElapsedTime,
                EmittedTotal));
        }

        return new ParticleSnapshot(
            Host.Revision,
            TotalAlive,
            Array.AsReadOnly(Observations.ToArray()));
    }

    private void StepParticles(float DeltaSeconds, SharpComponent[] ActiveComponents)
    {
        var ActiveSystems = ActiveComponents
            .OfType<ParticleSystemComponent>()
            .Where(System => System.IsAlive && System.EffectiveEnabled && System.Entity.ActiveInHierarchy)
            .OrderBy(System => System.ComponentId, StringComparer.Ordinal)
            .ToArray();

        var ActiveIds = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < ActiveSystems.Length; Index++)
        {
            ActiveIds.Add(ActiveSystems[Index].ComponentId);
        }

        var StaleKeys = EmitterStates.Keys.Where(Key => !ActiveIds.Contains(Key)).ToArray();
        for (var Index = 0; Index < StaleKeys.Length; Index++)
        {
            EmitterStates.Remove(StaleKeys[Index]);
        }

        for (var Index = 0; Index < ActiveSystems.Length; Index++)
        {
            StepEmitter(ActiveSystems[Index], DeltaSeconds);
        }
    }

    private void StepEmitter(ParticleSystemComponent Component, float DeltaSeconds)
    {
        var Found = EmitterStates.TryGetValue(Component.ComponentId, out var State);
        if (!Found || State is null)
        {
            State = new EmitterRuntimeState(ComputeFnv1aSeed(Component.ComponentId));
            EmitterStates[Component.ComponentId] = State;
        }

        if (Component.ConsumeClearRequested())
        {
            State.Particles.Clear();
            State.EmissionAccumulator = 0.0f;
        }

        if (Component.ConsumeRestartRequested())
        {
            State.ElapsedTime = 0.0f;
            State.EmissionAccumulator = 0.0f;
            State.InitialBurstTriggered = false;
        }

        var GravityAcceleration = PhysicsSettings.DefaultGravity * Component.GravityScale;
        var WriteIndex = 0;
        for (var Index = 0; Index < State.Particles.Count; Index++)
        {
            var Particle = State.Particles[Index];
            Particle.Age += DeltaSeconds;
            if (Particle.Age >= Particle.Lifetime)
            {
                continue;
            }
            Particle.Velocity += GravityAcceleration * DeltaSeconds;
            Particle.Position += Particle.Velocity * DeltaSeconds;
            State.Particles[WriteIndex] = Particle;
            WriteIndex++;
        }
        if (WriteIndex < State.Particles.Count)
        {
            State.Particles.RemoveRange(WriteIndex, State.Particles.Count - WriteIndex);
        }

        var MaxAllowed = Math.Clamp(Component.MaxParticles, 1, 2000);
        if (State.Particles.Count > MaxAllowed)
        {
            State.Particles.RemoveRange(0, State.Particles.Count - MaxAllowed);
        }

        var SpawnCount = Component.ConsumePendingManualBurst();
        if (Component.IsPlaying)
        {
            var PreviousElapsed = State.ElapsedTime;
            State.ElapsedTime += DeltaSeconds;
            if (!State.InitialBurstTriggered)
            {
                State.InitialBurstTriggered = true;
                if (Component.BurstCount > 0)
                {
                    SpawnCount += Component.BurstCount;
                }
            }

            if (Component.Loop || PreviousElapsed < Component.Lifetime)
            {
                var ActiveEmissionDt = DeltaSeconds;
                if (!Component.Loop && State.ElapsedTime > Component.Lifetime)
                {
                    ActiveEmissionDt = MathF.Max(0.0f, Component.Lifetime - PreviousElapsed);
                }
                if (Component.EmissionRate > 0.0f && ActiveEmissionDt > 0.0f)
                {
                    State.EmissionAccumulator += Component.EmissionRate * ActiveEmissionDt;
                    var RateSpawn = (int)MathF.Floor(State.EmissionAccumulator);
                    if (RateSpawn > 0)
                    {
                        State.EmissionAccumulator -= RateSpawn;
                        SpawnCount += RateSpawn;
                    }
                }
            }

            if (!Component.Loop && State.ElapsedTime >= Component.Lifetime)
            {
                Component.SetPlayingFromExecutor(false);
            }
        }

        var AvailableSlots = MaxAllowed - State.Particles.Count;
        if (SpawnCount > AvailableSlots)
        {
            SpawnCount = AvailableSlots;
        }

        if (SpawnCount > 0)
        {
            var WorldMatrix = EntityTransformMath.WorldMatrix(Component.Entity);
            var Decomposed = TransformMath.TryDecompose(WorldMatrix, out _, out var WorldRotation, out _);
            var EmitterRotation = Decomposed ? QuaternionMath.Normalize(WorldRotation) : Quaternion.Identity;
            var StartColorVector = new Vector4(
                Component.StartColor.R,
                Component.StartColor.G,
                Component.StartColor.B,
                Component.StartColor.A);
            var EndColorVector = new Vector4(
                Component.EndColor.R,
                Component.EndColor.G,
                Component.EndColor.B,
                Component.EndColor.A);

            for (var SpawnIndex = 0; SpawnIndex < SpawnCount; SpawnIndex++)
            {
                SampleEmissionShape(Component, ref State.PrngState, out var LocalOffset, out var LocalDirection);
                var SpawnPosition = Vector3.Transform(LocalOffset, WorldMatrix);
                var WorldDirection = Vector3.Transform(LocalDirection, EmitterRotation);
                if (WorldDirection.LengthSquared() > 1e-8f)
                {
                    WorldDirection = Vector3.Normalize(WorldDirection);
                }
                else
                {
                    WorldDirection = Vector3.UnitY;
                }
                State.Particles.Add(new SimulatedParticle
                {
                    Position = SpawnPosition,
                    Velocity = WorldDirection * Component.StartSpeed,
                    Age = 0.0f,
                    Lifetime = Component.Lifetime,
                    StartSize = Component.StartSize,
                    EndSize = Component.EndSize,
                    StartColor = StartColorVector,
                    EndColor = EndColorVector,
                });
                State.EmittedTotal++;
            }
        }

        var Frozen = new ParticleRenderItem[State.Particles.Count];
        for (var Index = 0; Index < State.Particles.Count; Index++)
        {
            var Particle = State.Particles[Index];
            var NormalizedAge = Particle.Lifetime > 0.0f
                ? Math.Clamp(Particle.Age / Particle.Lifetime, 0.0f, 1.0f)
                : 1.0f;
            var Size = Particle.StartSize + (Particle.EndSize - Particle.StartSize) * NormalizedAge;
            var Color = Vector4.Lerp(Particle.StartColor, Particle.EndColor, NormalizedAge);
            Frozen[Index] = new ParticleRenderItem(Particle.Position, Size, Color, NormalizedAge);
        }
        Component.UpdateLiveParticles(Frozen);
    }

    private static void SampleEmissionShape(
        ParticleSystemComponent Component,
        ref uint PrngState,
        out Vector3 LocalOffset,
        out Vector3 LocalDirection)
    {
        if (Component.Shape == ParticleEmissionShape.Point)
        {
            LocalOffset = Vector3.Zero;
            LocalDirection = SampleUnitSphere(ref PrngState);
            return;
        }

        if (Component.Shape == ParticleEmissionShape.Sphere)
        {
            var Direction = SampleUnitSphere(ref PrngState);
            var RadiusFraction = MathF.Cbrt(NextFloat(ref PrngState));
            LocalOffset = Direction * (Component.ShapeRadius * RadiusFraction);
            LocalDirection = Direction;
            return;
        }

        var DiskRadius = Component.ShapeRadius * MathF.Sqrt(NextFloat(ref PrngState));
        var DiskPhi = NextFloat(ref PrngState) * MathF.Tau;
        LocalOffset = new Vector3(
            MathF.Cos(DiskPhi) * DiskRadius,
            0.0f,
            MathF.Sin(DiskPhi) * DiskRadius);

        var HalfAngleRadians = Math.Clamp(Component.ConeAngle, 0.0f, 89.0f) * (MathF.PI / 180.0f);
        var CosMax = MathF.Cos(HalfAngleRadians);
        var CosTheta = CosMax + (1.0f - CosMax) * NextFloat(ref PrngState);
        var SinTheta = MathF.Sqrt(MathF.Max(0.0f, 1.0f - CosTheta * CosTheta));
        var DirectionPhi = NextFloat(ref PrngState) * MathF.Tau;
        LocalDirection = new Vector3(
            SinTheta * MathF.Cos(DirectionPhi),
            CosTheta,
            SinTheta * MathF.Sin(DirectionPhi));
    }

    private static Vector3 SampleUnitSphere(ref uint PrngState)
    {
        var Z = NextFloat(ref PrngState) * 2.0f - 1.0f;
        var Phi = NextFloat(ref PrngState) * MathF.Tau;
        var Radial = MathF.Sqrt(MathF.Max(0.0f, 1.0f - Z * Z));
        return new Vector3(
            Radial * MathF.Cos(Phi),
            Z,
            Radial * MathF.Sin(Phi));
    }

    private static uint ComputeFnv1aSeed(string ComponentId)
    {
        const uint OffsetBasis = 2166136261u;
        const uint Prime = 16777619u;
        var Hash = OffsetBasis;
        var Bytes = Encoding.UTF8.GetBytes(ComponentId);
        for (var Index = 0; Index < Bytes.Length; Index++)
        {
            Hash ^= Bytes[Index];
            Hash *= Prime;
        }
        if (Hash == 0u)
        {
            return 0x9E3779B9u;
        }
        return Hash;
    }

    private static uint NextUInt(ref uint State)
    {
        State ^= State << 13;
        State ^= State >> 17;
        State ^= State << 5;
        return State;
    }

    private static float NextFloat(ref uint State)
    {
        return (NextUInt(ref State) & 0x00FFFFFFu) / 16777216.0f;
    }
}
