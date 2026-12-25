namespace SharpEngine.Interop;

/// <summary>Managed wrapper over ManagedHostApi v25 push-based native audio output callbacks.</summary>
public sealed unsafe class NativeAudioBridge
{
    public const uint MinimumApiVersion = 25;

    private readonly delegate* unmanaged[Cdecl]<uint*, uint*, byte> AudioGetStatusFunction;
    private readonly delegate* unmanaged[Cdecl]<float*, uint, byte> AudioSubmitSamplesFunction;
    private readonly delegate* unmanaged[Cdecl]<void> AudioClearFunction;

    public NativeAudioBridge(nint NativeApi)
    {
        if (NativeApi == nint.Zero)
        {
            return;
        }
        var Table = (NativeEngineApiTable*)NativeApi;
        if (Table != null && Table->Version >= MinimumApiVersion)
        {
            AudioGetStatusFunction = Table->AudioGetStatus;
            AudioSubmitSamplesFunction = Table->AudioSubmitSamples;
            AudioClearFunction = Table->AudioClear;
        }
    }

    public bool IsApiAvailable
    {
        get
        {
            return AudioGetStatusFunction != null &&
                AudioSubmitSamplesFunction != null &&
                AudioClearFunction != null;
        }
    }

    public bool IsDeviceAvailable
    {
        get
        {
            var HasStatus = TryGetStatus(out var SampleRate, out _);
            return HasStatus && SampleRate > 0;
        }
    }

    public bool TryGetStatus(out uint SampleRate, out uint QueuedFrames)
    {
        SampleRate = 0;
        QueuedFrames = 0;
        if (!IsApiAvailable)
        {
            return false;
        }

        uint LocalRate = 0;
        uint LocalQueued = 0;
        var Active = AudioGetStatusFunction(&LocalRate, &LocalQueued) != 0;
        if (!Active)
        {
            return false;
        }

        SampleRate = LocalRate;
        QueuedFrames = LocalQueued;
        return true;
    }

    public bool SubmitSamples(ReadOnlySpan<float> InterleavedStereo, uint FrameCount)
    {
        if (!IsApiAvailable || FrameCount == 0)
        {
            return false;
        }
        var RequiredFloats = checked((int)FrameCount * 2);
        if (InterleavedStereo.Length < RequiredFloats)
        {
            return false;
        }
        fixed (float* Pointer = InterleavedStereo)
        {
            return AudioSubmitSamplesFunction(Pointer, FrameCount) != 0;
        }
    }

    public void Clear()
    {
        if (AudioClearFunction != null)
        {
            AudioClearFunction();
        }
    }
}
