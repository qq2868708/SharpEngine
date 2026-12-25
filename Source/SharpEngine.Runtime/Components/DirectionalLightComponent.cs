using System.Text.Json.Nodes;

namespace SharpEngine.Components;

[ComponentTypeId("engine.directional-light"), ComponentSchemaVersion(2),
    AddComponentMenu("Rendering/Directional Light")]
public sealed partial class DirectionalLightComponent : SharpComponent
{
    public Color Color = Color.White;
    public float Intensity = 1;
    public bool CastShadows = true;
    [Range(0.0, 0.05)]
    public float ShadowBias = 0.0015f;
    [Range(0.0, 0.2)]
    public float ShadowNormalBias = 0.02f;

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Intensity) || State.Intensity < 0)
        {
            Diagnostics.Error("DIRECTIONAL_LIGHT_INTENSITY_INVALID", nameof(Intensity),
                "Directional Light intensity must be finite and nonnegative");
        }
        if (!float.IsFinite(State.ShadowBias) || State.ShadowBias < 0.0f || State.ShadowBias > 0.05f)
        {
            Diagnostics.Error("DIRECTIONAL_LIGHT_SHADOW_BIAS_INVALID", nameof(ShadowBias),
                "Directional Light shadow bias must be in [0, 0.05]");
        }
        if (!float.IsFinite(State.ShadowNormalBias) || State.ShadowNormalBias < 0.0f || State.ShadowNormalBias > 0.2f)
        {
            Diagnostics.Error("DIRECTIONAL_LIGHT_SHADOW_NORMAL_BIAS_INVALID", nameof(ShadowNormalBias),
                "Directional Light shadow normal bias must be in [0, 0.2]");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State,
        IReadOnlyList<ComponentRecord> Components)
    {
        if (FromVersion != 1 || State.Count != 2 ||
            !State.ContainsKey("Color") || !State.ContainsKey("Intensity"))
        {
            throw new ComponentValidationException("DIRECTIONAL_LIGHT_MIGRATION", "state",
                "Only complete Directional Light v1 state can migrate to v2.");
        }
        State["CastShadows"] = true;
        State["ShadowBias"] = 0.0015f;
        State["ShadowNormalBias"] = 0.02f;
        return State;
    }
}
