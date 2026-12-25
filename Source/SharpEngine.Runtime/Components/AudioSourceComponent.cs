using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Audio;

namespace SharpEngine.Components;

[ComponentTypeId("engine.audio-source"), ComponentSchemaVersion(1),
    AddComponentMenu("Audio/Audio Source"), RequireComponent(typeof(TransformComponent))]
public sealed partial class AudioSourceComponent : SharpComponent
{
    public AssetRef<AudioClipAsset> Clip;
    public AudioBus Bus = AudioBus.Sfx;
    [Range(0.0, 1.0)]
    public float Volume = 1.0f;
    [Range(0.25, 4.0)]
    public float Pitch = 1.0f;
    public bool Loop = false;
    public bool PlayOnStart = false;
    public bool Spatial = false;
    [Range(0.0, 1.0)]
    public float SpatialBlend = 1.0f;
    [Range(0.01, 1000.0)]
    public float MinDistance = 1.0f;
    [Range(0.05, 5000.0)]
    public float MaxDistance = 50.0f;
    public AudioRolloffMode Rolloff = AudioRolloffMode.InverseDistance;

    private AudioVoiceHandle ActiveVoice;

    public bool IsPlaying
    {
        get
        {
            if (!IsAlive || !ActiveVoice.IsValid)
            {
                return false;
            }
            return World.Audio.IsVoicePlaying(ActiveVoice);
        }
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Volume) || State.Volume < 0.0f || State.Volume > 1.0f)
        {
            Diagnostics.Error("AUDIO_SOURCE_VOLUME_INVALID", nameof(Volume),
                "Audio source volume must be finite and within [0, 1]");
        }
        if (!float.IsFinite(State.Pitch) || State.Pitch < 0.25f || State.Pitch > 4.0f)
        {
            Diagnostics.Error("AUDIO_SOURCE_PITCH_INVALID", nameof(Pitch),
                "Audio source pitch must be finite and within [0.25, 4.0]");
        }
        if (!float.IsFinite(State.SpatialBlend) || State.SpatialBlend < 0.0f || State.SpatialBlend > 1.0f)
        {
            Diagnostics.Error("AUDIO_SOURCE_SPATIAL_BLEND_INVALID", nameof(SpatialBlend),
                "Audio source spatial blend must be finite and within [0, 1]");
        }
        if (!float.IsFinite(State.MinDistance) || !float.IsFinite(State.MaxDistance) ||
            State.MinDistance <= 0.0f || State.MaxDistance <= State.MinDistance)
        {
            Diagnostics.Error("AUDIO_SOURCE_DISTANCE_INVALID", nameof(MinDistance),
                "Audio source requires 0 < MinDistance < MaxDistance");
        }
        if (!Enum.IsDefined(State.Bus))
        {
            Diagnostics.Error("AUDIO_SOURCE_BUS_INVALID", nameof(Bus),
                "Audio source bus must be a valid AudioBus value");
        }
        if (!Enum.IsDefined(State.Rolloff))
        {
            Diagnostics.Error("AUDIO_SOURCE_ROLLOFF_INVALID", nameof(Rolloff),
                "Audio source rolloff must be a valid AudioRolloffMode value");
        }
    }

    public void Play()
    {
        if (!IsAlive)
        {
            throw new InvalidOperationException("Component is not alive");
        }
        World.CheckThread();
        Stop();
        if (string.IsNullOrWhiteSpace(Clip.Id))
        {
            return;
        }
        var Position = EntityTransformMath.WorldMatrix(Entity).Translation;
        ActiveVoice = World.Audio.PlayClip(
            Clip.Id,
            Bus: Bus,
            Volume: Volume,
            Pitch: Pitch,
            Loop: Loop,
            Spatial: Spatial,
            SpatialBlend: SpatialBlend,
            Position: Position,
            MinDistance: MinDistance,
            MaxDistance: MaxDistance,
            Rolloff: Rolloff);
        if (ActiveVoice.IsValid)
        {
            World.TrackAudioVoice(ActiveVoice);
        }
    }

    public void Pause()
    {
        if (!IsAlive)
        {
            return;
        }
        World.CheckThread();
        if (ActiveVoice.IsValid)
        {
            World.Audio.PauseVoice(ActiveVoice);
        }
    }

    public void Resume()
    {
        if (!IsAlive)
        {
            return;
        }
        World.CheckThread();
        if (ActiveVoice.IsValid)
        {
            World.Audio.ResumeVoice(ActiveVoice);
        }
    }

    public void Stop()
    {
        if (!IsAlive)
        {
            return;
        }
        World.CheckThread();
        if (ActiveVoice.IsValid)
        {
            World.Audio.StopVoice(ActiveVoice);
            World.UntrackAudioVoice(ActiveVoice);
            ActiveVoice = AudioVoiceHandle.Invalid;
        }
    }

    public void PlayOneShot(AssetRef<AudioClipAsset> ClipRef, float VolumeScale = 1.0f)
    {
        if (!IsAlive)
        {
            throw new InvalidOperationException("Component is not alive");
        }
        World.CheckThread();
        if (string.IsNullOrWhiteSpace(ClipRef.Id))
        {
            return;
        }
        var SafeScale = float.IsFinite(VolumeScale) ? Math.Clamp(VolumeScale, 0.0f, 1.0f) : 1.0f;
        var SafeVolume = float.IsFinite(Volume) ? Math.Clamp(Volume, 0.0f, 1.0f) : 1.0f;
        var EffectiveVolume = Math.Clamp(SafeVolume * SafeScale, 0.0f, 1.0f);
        Vector3? WorldPosition = Spatial ? EntityTransformMath.WorldMatrix(Entity).Translation : null;
        var Handle = World.Audio.PlayOneShot(
            ClipRef.Id,
            Volume: EffectiveVolume,
            Bus: Bus,
            Pitch: Pitch,
            WorldPosition: WorldPosition,
            MinDistance: MinDistance,
            MaxDistance: MaxDistance,
            Rolloff: Rolloff);
        if (Handle.IsValid)
        {
            World.TrackAudioVoice(Handle);
        }
    }

    internal void SyncVoice()
    {
        if (!IsAlive || !ActiveVoice.IsValid)
        {
            return;
        }
        var Position = EntityTransformMath.WorldMatrix(Entity).Translation;
        World.Audio.UpdateVoice(
            ActiveVoice,
            Position,
            Volume,
            Pitch,
            Loop,
            Spatial,
            SpatialBlend,
            MinDistance,
            MaxDistance,
            Rolloff,
            Bus);
    }

    protected override void OnStart()
    {
        if (PlayOnStart && !string.IsNullOrWhiteSpace(Clip.Id))
        {
            Play();
        }
    }

    protected override void OnLateUpdate(float DeltaSeconds)
    {
        SyncVoice();
    }

    protected override void OnDisable()
    {
        Stop();
    }

    protected override void OnUninitialize()
    {
        Stop();
    }
}
