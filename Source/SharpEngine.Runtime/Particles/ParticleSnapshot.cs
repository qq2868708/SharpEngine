using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Components;

namespace SharpEngine.Particles;

/// <summary>Immutable world-space billboard render item for a single live particle.</summary>
public readonly record struct ParticleRenderItem(
    Vector3 Position,
    float Size,
    Vector4 Color,
    float NormalizedAge);

/// <summary>Frozen particle render state published for one committed runtime revision.</summary>
public sealed class ParticleFrameState : ComponentFrameState
{
    public string EntityId
    {
        get;
    }

    public string ComponentId
    {
        get;
    }

    public ParticleBlendMode BlendMode
    {
        get;
    }

    public IReadOnlyList<ParticleRenderItem> Particles
    {
        get;
    }

    public ParticleFrameState(
        string EntityId,
        string ComponentId,
        ParticleBlendMode BlendMode,
        IReadOnlyList<ParticleRenderItem> Particles)
    {
        this.EntityId = EntityId;
        this.ComponentId = ComponentId;
        this.BlendMode = BlendMode;
        this.Particles = Array.AsReadOnly(Particles.ToArray());
    }

    public override JsonObject ToJson()
    {
        var ParticleNodes = new JsonArray();
        for (var Index = 0; Index < Particles.Count; Index++)
        {
            var Item = Particles[Index];
            ParticleNodes.Add(new JsonObject
            {
                ["position"] = new JsonArray(Item.Position.X, Item.Position.Y, Item.Position.Z),
                ["size"] = Item.Size,
                ["color"] = new JsonArray(Item.Color.X, Item.Color.Y, Item.Color.Z, Item.Color.W),
                ["normalizedAge"] = Item.NormalizedAge,
            });
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["entityId"] = EntityId,
            ["componentId"] = ComponentId,
            ["blendMode"] = BlendMode.ToString(),
            ["particleCount"] = Particles.Count,
            ["particles"] = ParticleNodes,
        };
    }
}

/// <summary>Immutable per-emitter observation in a runtime particle snapshot.</summary>
public sealed record ParticleEmitterObservation(
    string EntityId,
    string ComponentId,
    bool IsPlaying,
    int AliveCount,
    int MaxParticles,
    ParticleBlendMode BlendMode,
    float ElapsedTime,
    ulong EmittedTotal);

/// <summary>Immutable, derived runtime particle view for one committed runtime revision.</summary>
public sealed class ParticleSnapshot
{
    public ulong Revision
    {
        get;
    }

    public int TotalAliveParticles
    {
        get;
    }

    public IReadOnlyList<ParticleEmitterObservation> Emitters
    {
        get;
    }

    internal ParticleSnapshot(
        ulong Revision,
        int TotalAliveParticles,
        IReadOnlyList<ParticleEmitterObservation> Emitters)
    {
        this.Revision = Revision;
        this.TotalAliveParticles = TotalAliveParticles;
        this.Emitters = Emitters;
    }

    internal static ParticleSnapshot Empty(ulong Revision)
    {
        return new ParticleSnapshot(
            Revision,
            0,
            Array.Empty<ParticleEmitterObservation>());
    }

    public JsonObject ToJson()
    {
        var EmitterNodes = new JsonArray();
        for (var Index = 0; Index < Emitters.Count; Index++)
        {
            var Emitter = Emitters[Index];
            EmitterNodes.Add(new JsonObject
            {
                ["entityId"] = Emitter.EntityId,
                ["componentId"] = Emitter.ComponentId,
                ["isPlaying"] = Emitter.IsPlaying,
                ["aliveCount"] = Emitter.AliveCount,
                ["maxParticles"] = Emitter.MaxParticles,
                ["blendMode"] = Emitter.BlendMode.ToString(),
                ["elapsedTime"] = Emitter.ElapsedTime,
                ["emittedTotal"] = Emitter.EmittedTotal,
            });
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["context"] = "runtime",
            ["revision"] = Revision,
            ["totalAliveParticles"] = TotalAliveParticles,
            ["emitters"] = EmitterNodes,
        };
    }
}
