namespace SharpEngine.Components;

[ComponentTypeId("engine.point-light"), ComponentSchemaVersion(1),
    AddComponentMenu("Rendering/Point Light")]
public sealed partial class PointLightComponent : SharpComponent
{
    public Color Color = Color.White;
    public float Intensity = 1;
    [Range(0.01, 1000.0)]
    public float Range = 10;

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Intensity) || State.Intensity < 0)
        {
            Diagnostics.Error("POINT_LIGHT_INTENSITY_INVALID", nameof(Intensity),
                "Point Light intensity must be finite and nonnegative");
        }
        if (!float.IsFinite(State.Range) || State.Range <= 0)
        {
            Diagnostics.Error("POINT_LIGHT_RANGE_INVALID", nameof(Range),
                "Point Light range must be finite and positive");
        }
    }
}
