namespace SharpEngine.Components;

public enum ToneMappingMode : uint
{
    None = 0,
    AcesFilmic = 1,
    Reinhard = 2,
}

[ComponentTypeId("engine.post-process"), ComponentSchemaVersion(1),
    AddComponentMenu("Rendering/Post Process"), DisallowMultipleComponent]
public sealed partial class PostProcessComponent : SharpComponent
{
    public ToneMappingMode ToneMappingMode = SharpEngine.Components.ToneMappingMode.AcesFilmic;

    [Range(0.05, 16.0)]
    public float Exposure = 1.0f;

    public bool BloomEnabled = true;

    [Range(0.0, 16.0)]
    public float BloomThreshold = 1.0f;

    [Range(0.0, 4.0)]
    public float BloomIntensity = 0.25f;

    [Range(0.1, 4.0)]
    public float BloomRadius = 1.0f;

    public bool SsaoEnabled = true;

    [Range(0.05, 5.0)]
    public float SsaoRadius = 0.5f;

    [Range(0.0, 4.0)]
    public float SsaoIntensity = 0.8f;

    [Range(0.001, 0.5)]
    public float SsaoBias = 0.025f;

    [Range(0.0, 1.0)]
    public float VignetteIntensity = 0.0f;

    [Range(0.0, 4.0)]
    public float IblIntensity = 1.0f;

    public static void Validate(in GeneratedState State,
        ComponentDiagnosticSink Diagnostics)
    {
        if (!Enum.IsDefined(State.ToneMappingMode))
        {
            Diagnostics.Error("POST_PROCESS_TONE_MAPPING_INVALID", nameof(ToneMappingMode),
                "ToneMappingMode must be a valid ToneMappingMode");
        }
        if (!float.IsFinite(State.Exposure) || State.Exposure < 0.05f || State.Exposure > 16.0f)
        {
            Diagnostics.Error("POST_PROCESS_EXPOSURE_INVALID", nameof(Exposure),
                "Exposure must be finite and in [0.05, 16]");
        }
        if (!float.IsFinite(State.BloomThreshold) || State.BloomThreshold < 0.0f || State.BloomThreshold > 16.0f)
        {
            Diagnostics.Error("POST_PROCESS_BLOOM_THRESHOLD_INVALID", nameof(BloomThreshold),
                "BloomThreshold must be finite and in [0, 16]");
        }
        if (!float.IsFinite(State.BloomIntensity) || State.BloomIntensity < 0.0f || State.BloomIntensity > 4.0f)
        {
            Diagnostics.Error("POST_PROCESS_BLOOM_INTENSITY_INVALID", nameof(BloomIntensity),
                "BloomIntensity must be finite and in [0, 4]");
        }
        if (!float.IsFinite(State.BloomRadius) || State.BloomRadius < 0.1f || State.BloomRadius > 4.0f)
        {
            Diagnostics.Error("POST_PROCESS_BLOOM_RADIUS_INVALID", nameof(BloomRadius),
                "BloomRadius must be finite and in [0.1, 4]");
        }
        if (!float.IsFinite(State.SsaoRadius) || State.SsaoRadius < 0.05f || State.SsaoRadius > 5.0f)
        {
            Diagnostics.Error("POST_PROCESS_SSAO_RADIUS_INVALID", nameof(SsaoRadius),
                "SsaoRadius must be finite and in [0.05, 5]");
        }
        if (!float.IsFinite(State.SsaoIntensity) || State.SsaoIntensity < 0.0f || State.SsaoIntensity > 4.0f)
        {
            Diagnostics.Error("POST_PROCESS_SSAO_INTENSITY_INVALID", nameof(SsaoIntensity),
                "SsaoIntensity must be finite and in [0, 4]");
        }
        if (!float.IsFinite(State.SsaoBias) || State.SsaoBias < 0.001f || State.SsaoBias > 0.5f)
        {
            Diagnostics.Error("POST_PROCESS_SSAO_BIAS_INVALID", nameof(SsaoBias),
                "SsaoBias must be finite and in [0.001, 0.5]");
        }
        if (!float.IsFinite(State.VignetteIntensity) || State.VignetteIntensity < 0.0f || State.VignetteIntensity > 1.0f)
        {
            Diagnostics.Error("POST_PROCESS_VIGNETTE_INTENSITY_INVALID", nameof(VignetteIntensity),
                "VignetteIntensity must be finite and in [0, 1]");
        }
        if (!float.IsFinite(State.IblIntensity) || State.IblIntensity < 0.0f || State.IblIntensity > 4.0f)
        {
            Diagnostics.Error("POST_PROCESS_IBL_INTENSITY_INVALID", nameof(IblIntensity),
                "IblIntensity must be finite and in [0, 4]");
        }
    }
}
