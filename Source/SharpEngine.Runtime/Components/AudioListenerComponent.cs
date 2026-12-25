namespace SharpEngine.Components;

[ComponentTypeId("engine.audio-listener"), ComponentSchemaVersion(1),
    AddComponentMenu("Audio/Audio Listener"), RequireComponent(typeof(TransformComponent)),
    DisallowMultipleComponent]
public sealed partial class AudioListenerComponent : SharpComponent
{
    [Range(0.0, 1.0)]
    public float Volume = 1.0f;
    public int Priority = 0;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Volume) || State.Volume < 0.0f || State.Volume > 1.0f)
        {
            Diagnostics.Error("AUDIO_LISTENER_VOLUME_INVALID", nameof(Volume),
                "Audio listener volume must be finite and within [0, 1]");
        }
    }
}
