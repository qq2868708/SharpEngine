namespace SharpEngine.Components;

[ComponentTypeId("engine.spot-light"), ComponentSchemaVersion(1),
    AddComponentMenu("Rendering/Spot Light")]
public sealed partial class SpotLightComponent : SharpComponent
{
    public Color Color = Color.White;
    public float Intensity = 1;
    [Range(0.01, 1000.0)]
    public float Range = 15;
    [Range(0.0, 89.0)]
    public float InnerConeAngle = 20;
    [Range(1.0, 89.5)]
    public float OuterConeAngle = 35;

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Intensity) || State.Intensity < 0)
        {
            Diagnostics.Error("SPOT_LIGHT_INTENSITY_INVALID", nameof(Intensity),
                "Spot Light intensity must be finite and nonnegative");
        }
        if (!float.IsFinite(State.Range) || State.Range <= 0)
        {
            Diagnostics.Error("SPOT_LIGHT_RANGE_INVALID", nameof(Range),
                "Spot Light range must be finite and positive");
        }
        if (!float.IsFinite(State.InnerConeAngle) || !float.IsFinite(State.OuterConeAngle) ||
            State.InnerConeAngle < 0 || State.OuterConeAngle <= 0 ||
            State.OuterConeAngle > 89.5f || State.InnerConeAngle > State.OuterConeAngle)
        {
            Diagnostics.Error("SPOT_LIGHT_CONE_INVALID", nameof(InnerConeAngle),
                "Spot Light requires 0 <= InnerConeAngle <= OuterConeAngle <= 89.5 and OuterConeAngle > 0");
        }
    }
}
