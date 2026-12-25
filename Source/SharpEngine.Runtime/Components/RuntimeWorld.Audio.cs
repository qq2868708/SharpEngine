using SharpEngine.Audio;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    public IAudioRuntime Audio
    {
        get
        {
            return Instance.Audio;
        }
    }

    internal void TrackAudioVoice(AudioVoiceHandle Handle)
    {
        AudioDomain.TrackVoice(Handle);
    }

    internal void UntrackAudioVoice(AudioVoiceHandle Handle)
    {
        AudioDomain.UntrackVoice(Handle);
    }

    internal void SyncAudio()
    {
        AudioDomain.SyncAudio();
    }
}
