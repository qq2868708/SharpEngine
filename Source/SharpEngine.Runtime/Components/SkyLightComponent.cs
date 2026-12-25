using System.Text.Json.Nodes;

namespace SharpEngine.Components;

[ComponentTypeId("engine.sky-light"), ComponentSchemaVersion(2),
    AddComponentMenu("Rendering/Sky Light")]
public sealed partial class SkyLightComponent : SharpComponent
{
    public Color Color = Color.White;
    public float Intensity = 1;
    public bool RenderSkyDome = false;
    public Color ZenithColor = new(0.16f, 0.34f, 0.68f, 1.0f);
    public Color HorizonColor = new(0.62f, 0.76f, 0.90f, 1.0f);
    public Color GroundColor = new(0.18f, 0.17f, 0.16f, 1.0f);
    public bool FogEnabled = false;
    public Color FogColor = new(0.62f, 0.76f, 0.90f, 1.0f);
    [Range(0.0, 10000.0)]
    public float FogStart = 20.0f;
    [Range(0.0, 1.0)]
    public float FogDensity = 0.015f;

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Intensity) || State.Intensity < 0)
        {
            Diagnostics.Error("SKY_LIGHT_INTENSITY_NEGATIVE", nameof(Intensity),
                "Sky Light intensity must be finite and nonnegative");
        }
        if (!float.IsFinite(State.FogStart) || State.FogStart < 0.0f || State.FogStart > 10000.0f)
        {
            Diagnostics.Error("SKY_LIGHT_FOG_START_INVALID", nameof(FogStart),
                "Sky Light fog start must be finite and in [0, 10000]");
        }
        if (!float.IsFinite(State.FogDensity) || State.FogDensity < 0.0f || State.FogDensity > 1.0f)
        {
            Diagnostics.Error("SKY_LIGHT_FOG_DENSITY_INVALID", nameof(FogDensity),
                "Sky Light fog density must be finite and in [0, 1]");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State,
        IReadOnlyList<ComponentRecord> Components)
    {
        if (FromVersion != 1 || State.Count != 2 ||
            !State.ContainsKey("Color") || !State.ContainsKey("Intensity"))
        {
            throw new ComponentValidationException("SKY_LIGHT_MIGRATION", "state",
                "Only complete Sky Light v1 state can migrate to v2.");
        }
        State["RenderSkyDome"] = false;
        State["ZenithColor"] = new JsonArray(0.16f, 0.34f, 0.68f, 1.0f);
        State["HorizonColor"] = new JsonArray(0.62f, 0.76f, 0.90f, 1.0f);
        State["GroundColor"] = new JsonArray(0.18f, 0.17f, 0.16f, 1.0f);
        State["FogEnabled"] = false;
        State["FogColor"] = new JsonArray(0.62f, 0.76f, 0.90f, 1.0f);
        State["FogStart"] = 20.0f;
        State["FogDensity"] = 0.015f;
        return State;
    }
}
