using System.Numerics;

namespace SharpEngine.Audio;

public enum AudioBus : byte
{
    Master = 0,
    Music = 1,
    Sfx = 2,
    Ui = 3,
    Voice = 4,
}

public enum AudioRolloffMode : byte
{
    Linear = 0,
    InverseDistance = 1,
}

public readonly record struct AudioVoiceHandle(ulong Id)
{
    public static AudioVoiceHandle Invalid
    {
        get
        {
            return new AudioVoiceHandle(0);
        }
    }

    public bool IsValid
    {
        get
        {
            return Id != 0;
        }
    }
}

public readonly record struct AudioListenerPose(
    Vector3 Position,
    Vector3 Forward,
    Vector3 Up,
    Vector3 Right)
{
    public static AudioListenerPose Default
    {
        get
        {
            return new AudioListenerPose(
                Vector3.Zero,
                -Vector3.UnitZ,
                Vector3.UnitY,
                Vector3.UnitX);
        }
    }
}

public readonly record struct AudioBusState(
    AudioBus Bus,
    float Volume,
    bool Muted);

/// <summary>Read-only transient audio runtime telemetry; never exposes native handles.</summary>
public readonly record struct AudioRuntimeSnapshot(
    int ActiveVoiceCount,
    int SampleRate,
    bool NativeOutputActive,
    bool Paused,
    AudioListenerPose Listener,
    IReadOnlyList<AudioBusState> Buses,
    int StreamingVoiceCount = 0);

/// <summary>Deterministic runtime audio mixing and playback contract.</summary>
public interface IAudioRuntime : IDisposable
{
    int SampleRate
    {
        get;
    }

    bool IsNativeOutputActive
    {
        get;
    }

    bool IsPaused
    {
        get;
    }

    void SetBusVolume(AudioBus Bus, float Volume);

    float GetBusVolume(AudioBus Bus);

    void SetBusMuted(AudioBus Bus, bool Muted);

    bool IsBusMuted(AudioBus Bus);

    AudioVoiceHandle PlayClip(
        string ClipAssetId,
        AudioBus Bus = AudioBus.Sfx,
        float Volume = 1.0f,
        float Pitch = 1.0f,
        bool Loop = false,
        bool Spatial = false,
        float SpatialBlend = 1.0f,
        Vector3 Position = default,
        float MinDistance = 1.0f,
        float MaxDistance = 50.0f,
        AudioRolloffMode Rolloff = AudioRolloffMode.InverseDistance);

    AudioVoiceHandle PlayOneShot(
        string ClipAssetId,
        float Volume = 1.0f,
        AudioBus Bus = AudioBus.Sfx,
        float Pitch = 1.0f,
        Vector3? WorldPosition = null,
        float MinDistance = 1.0f,
        float MaxDistance = 50.0f,
        AudioRolloffMode Rolloff = AudioRolloffMode.InverseDistance);

    void UpdateVoice(
        AudioVoiceHandle Handle,
        Vector3 Position,
        float Volume,
        float Pitch,
        bool Loop,
        bool Spatial,
        float SpatialBlend,
        float MinDistance,
        float MaxDistance,
        AudioRolloffMode Rolloff,
        AudioBus Bus);

    void PauseVoice(AudioVoiceHandle Handle);

    void ResumeVoice(AudioVoiceHandle Handle);

    void StopVoice(AudioVoiceHandle Handle);

    bool IsVoicePlaying(AudioVoiceHandle Handle);

    void StopAll();

    void SetPaused(bool Paused);

    void SetListener(AudioListenerPose Pose, float Gain = 1.0f);

    void RenderAudioBlock(Span<float> InterleavedStereo, int SampleRate);

    AudioRuntimeSnapshot Describe();
}
