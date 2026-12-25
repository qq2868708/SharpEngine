using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;

namespace SharpEngine.Audio;

/// <summary>Deterministic thread-safe float32 stereo software audio mixer with optional native push output.</summary>
public sealed class AudioRuntimeService : IAudioRuntime
{
    public const int DefaultSampleRate = 48000;
    public const int RingCapacityFrames = 16384;
    public const int DecodeChunkFrames = 4096;

    private const int BusCount = 5;
    private const int TargetBufferedFrames = 2048;
    private const int MaxPumpFrames = 4096;

    private readonly object MixerLock = new();
    private readonly NativeAudioBridge? NativeBridge;
    private readonly Dictionary<string, DecodedAudioData> RegisteredClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<IAudioStreamSource>> RegisteredStreamFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DecodedAudioData> AssetClipCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CompressedAudioEntry> CompressedAssetCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<ulong, VoiceState> Voices = new();
    private readonly List<ulong> FinishedVoiceIds = [];
    private readonly float[] BusVolumes = new float[BusCount];
    private readonly bool[] BusMuted = new bool[BusCount];

    private AssetRegistry? AssetRegistry;
    private int CurrentSampleRate;
    private bool Paused;
    private bool Disposed;
    private ulong NextVoiceId;
    private AudioListenerPose ListenerPose = AudioListenerPose.Default;
    private float ListenerGain = 1.0f;
    private float[] PumpBuffer = [];

    public AudioRuntimeService(
        AssetRegistry? Assets = null,
        NativeAudioBridge? NativeBridge = null,
        int SampleRate = DefaultSampleRate)
    {
        if (SampleRate < AudioWavDecoder.MinimumSampleRate || SampleRate > AudioWavDecoder.MaximumSampleRate)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleRate),
                $"SampleRate {SampleRate} must be within [{AudioWavDecoder.MinimumSampleRate}, {AudioWavDecoder.MaximumSampleRate}]");
        }

        AssetRegistry = Assets;
        this.NativeBridge = NativeBridge;
        CurrentSampleRate = SampleRate;

        for (var Index = 0; Index < BusCount; Index++)
        {
            BusVolumes[Index] = 1.0f;
            BusMuted[Index] = false;
        }

        if (this.NativeBridge is not null)
        {
            var HasStatus = this.NativeBridge.TryGetStatus(out var NativeRate, out _);
            if (HasStatus && NativeRate >= AudioWavDecoder.MinimumSampleRate && NativeRate <= AudioWavDecoder.MaximumSampleRate)
            {
                CurrentSampleRate = (int)NativeRate;
            }
        }
    }

    public int SampleRate
    {
        get
        {
            lock (MixerLock)
            {
                return CurrentSampleRate;
            }
        }
    }

    public bool IsNativeOutputActive
    {
        get
        {
            return !Disposed && NativeBridge is not null && NativeBridge.IsDeviceAvailable;
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (MixerLock)
            {
                return Paused;
            }
        }
    }

    public void RegisterClip(string ClipId, DecodedAudioData Data)
    {
        if (string.IsNullOrWhiteSpace(ClipId))
        {
            throw new ArgumentException("ClipId is required", nameof(ClipId));
        }
        ArgumentNullException.ThrowIfNull(Data);

        var NormalizedId = ClipId.Trim();
        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            _ = RegisteredStreamFactories.Remove(NormalizedId);
            RegisteredClips[NormalizedId] = Data;
        }
    }

    public void RegisterStreamFactory(string ClipId, Func<IAudioStreamSource> Factory)
    {
        if (string.IsNullOrWhiteSpace(ClipId))
        {
            throw new ArgumentException("ClipId is required", nameof(ClipId));
        }
        ArgumentNullException.ThrowIfNull(Factory);

        var NormalizedId = ClipId.Trim();
        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            _ = RegisteredClips.Remove(NormalizedId);
            RegisteredStreamFactories[NormalizedId] = Factory;
        }
    }

    public void BindAssets(AssetRegistry? Assets)
    {
        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            if (!ReferenceEquals(AssetRegistry, Assets))
            {
                AssetRegistry = Assets;
                AssetClipCache.Clear();
                CompressedAssetCache.Clear();
            }
        }
    }

    public void SetBusVolume(AudioBus Bus, float Volume)
    {
        ValidateBus(Bus);
        if (!float.IsFinite(Volume) || Volume < 0.0f || Volume > 1.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(Volume), "Bus volume must be finite and within [0, 1]");
        }

        lock (MixerLock)
        {
            BusVolumes[(int)Bus] = Volume;
        }
    }

    public float GetBusVolume(AudioBus Bus)
    {
        ValidateBus(Bus);
        lock (MixerLock)
        {
            return BusVolumes[(int)Bus];
        }
    }

    public void SetBusMuted(AudioBus Bus, bool Muted)
    {
        ValidateBus(Bus);
        lock (MixerLock)
        {
            BusMuted[(int)Bus] = Muted;
        }
    }

    public bool IsBusMuted(AudioBus Bus)
    {
        ValidateBus(Bus);
        lock (MixerLock)
        {
            return BusMuted[(int)Bus];
        }
    }

    public AudioVoiceHandle PlayClip(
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
        AudioRolloffMode Rolloff = AudioRolloffMode.InverseDistance)
    {
        if (string.IsNullOrWhiteSpace(ClipAssetId))
        {
            return AudioVoiceHandle.Invalid;
        }

        var Resolved = ResolvePlaybackSource(ClipAssetId.Trim());
        if (Resolved.Clip is null && Resolved.Stream is null)
        {
            return AudioVoiceHandle.Invalid;
        }

        StreamingVoiceBuffer? StreamBuffer = null;
        if (Resolved.Stream is not null)
        {
            try
            {
                StreamBuffer = new StreamingVoiceBuffer(Resolved.Stream);
                StreamBuffer.Refill(Loop);
                if (!StreamBuffer.HasFrames)
                {
                    StreamBuffer.Dispose();
                    return AudioVoiceHandle.Invalid;
                }
            }
            catch (Exception Error) when (Error is InvalidDataException or IOException or
                ArgumentException or ObjectDisposedException)
            {
                if (StreamBuffer is not null)
                {
                    StreamBuffer.Dispose();
                }
                else
                {
                    Resolved.Stream.Dispose();
                }
                SharpLog.Warning("Audio", $"Audio stream '{ClipAssetId}' failed to initialize: {Error.Message}");
                return AudioVoiceHandle.Invalid;
            }
        }
        else if (Resolved.Clip!.FrameCount == 0)
        {
            return AudioVoiceHandle.Invalid;
        }

        var SafeBus = Enum.IsDefined(Bus) ? Bus : AudioBus.Sfx;
        var SafeRolloff = Enum.IsDefined(Rolloff) ? Rolloff : AudioRolloffMode.InverseDistance;
        var SafeVolume = SanitizeUnit(Volume, 1.0f);
        var SafePitch = SanitizePitch(Pitch);
        var SafeBlend = SanitizeUnit(SpatialBlend, 1.0f);
        var SafePosition = SanitizeVector(Position, Vector3.Zero);
        var SafeMinDistance = SanitizeMinDistance(MinDistance);
        var SafeMaxDistance = SanitizeMaxDistance(MaxDistance, SafeMinDistance);

        var RejectedDisposed = false;
        AudioVoiceHandle AllocatedHandle = AudioVoiceHandle.Invalid;
        lock (MixerLock)
        {
            if (Disposed)
            {
                RejectedDisposed = true;
            }
            else
            {
                var Id = ++NextVoiceId;
                var Voice = StreamBuffer is not null
                    ? new VoiceState(Id, StreamBuffer)
                    : new VoiceState(Id, Resolved.Clip!);
                Voice.Bus = SafeBus;
                Voice.Volume = SafeVolume;
                Voice.Pitch = SafePitch;
                Voice.Loop = Loop;
                Voice.Spatial = Spatial;
                Voice.SpatialBlend = SafeBlend;
                Voice.Position = SafePosition;
                Voice.MinDistance = SafeMinDistance;
                Voice.MaxDistance = SafeMaxDistance;
                Voice.Rolloff = SafeRolloff;
                Voices.Add(Id, Voice);
                AllocatedHandle = new AudioVoiceHandle(Id);
            }
        }

        if (RejectedDisposed && StreamBuffer is not null)
        {
            StreamBuffer.Dispose();
            return AudioVoiceHandle.Invalid;
        }

        return AllocatedHandle;
    }

    public AudioVoiceHandle PlayOneShot(
        string ClipAssetId,
        float Volume = 1.0f,
        AudioBus Bus = AudioBus.Sfx,
        float Pitch = 1.0f,
        Vector3? WorldPosition = null,
        float MinDistance = 1.0f,
        float MaxDistance = 50.0f,
        AudioRolloffMode Rolloff = AudioRolloffMode.InverseDistance)
    {
        var IsSpatial = WorldPosition.HasValue;
        var Position = WorldPosition ?? Vector3.Zero;
        return PlayClip(
            ClipAssetId,
            Bus: Bus,
            Volume: Volume,
            Pitch: Pitch,
            Loop: false,
            Spatial: IsSpatial,
            SpatialBlend: IsSpatial ? 1.0f : 0.0f,
            Position: Position,
            MinDistance: MinDistance,
            MaxDistance: MaxDistance,
            Rolloff: Rolloff);
    }

    public void UpdateVoice(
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
        AudioBus Bus)
    {
        if (!Handle.IsValid)
        {
            return;
        }

        var SafeBus = Enum.IsDefined(Bus) ? Bus : AudioBus.Sfx;
        var SafeRolloff = Enum.IsDefined(Rolloff) ? Rolloff : AudioRolloffMode.InverseDistance;
        var SafeVolume = SanitizeUnit(Volume, 1.0f);
        var SafePitch = SanitizePitch(Pitch);
        var SafeBlend = SanitizeUnit(SpatialBlend, 1.0f);
        var SafePosition = SanitizeVector(Position, Vector3.Zero);
        var SafeMinDistance = SanitizeMinDistance(MinDistance);
        var SafeMaxDistance = SanitizeMaxDistance(MaxDistance, SafeMinDistance);

        lock (MixerLock)
        {
            var Found = Voices.TryGetValue(Handle.Id, out var Voice);
            if (!Found || Voice is null)
            {
                return;
            }
            Voice.Position = SafePosition;
            Voice.Volume = SafeVolume;
            Voice.Pitch = SafePitch;
            Voice.Loop = Loop;
            Voice.Spatial = Spatial;
            Voice.SpatialBlend = SafeBlend;
            Voice.MinDistance = SafeMinDistance;
            Voice.MaxDistance = SafeMaxDistance;
            Voice.Rolloff = SafeRolloff;
            Voice.Bus = SafeBus;
        }
    }

    public void PauseVoice(AudioVoiceHandle Handle)
    {
        if (!Handle.IsValid)
        {
            return;
        }
        lock (MixerLock)
        {
            var Found = Voices.TryGetValue(Handle.Id, out var Voice);
            if (Found && Voice is not null)
            {
                Voice.Paused = true;
            }
        }
    }

    public void ResumeVoice(AudioVoiceHandle Handle)
    {
        if (!Handle.IsValid)
        {
            return;
        }
        lock (MixerLock)
        {
            var Found = Voices.TryGetValue(Handle.Id, out var Voice);
            if (Found && Voice is not null)
            {
                Voice.Paused = false;
            }
        }
    }

    public void StopVoice(AudioVoiceHandle Handle)
    {
        if (!Handle.IsValid)
        {
            return;
        }
        VoiceState? RemovedVoice = null;
        lock (MixerLock)
        {
            var Found = Voices.TryGetValue(Handle.Id, out var Existing);
            if (Found)
            {
                RemovedVoice = Existing;
                _ = Voices.Remove(Handle.Id);
            }
        }
        RemovedVoice?.Dispose();
    }

    public bool IsVoicePlaying(AudioVoiceHandle Handle)
    {
        if (!Handle.IsValid)
        {
            return false;
        }
        lock (MixerLock)
        {
            var Found = Voices.TryGetValue(Handle.Id, out var Voice);
            return Found && Voice is not null && !Voice.Paused;
        }
    }

    public void StopAll()
    {
        List<VoiceState>? VoicesToDispose = null;
        lock (MixerLock)
        {
            if (Voices.Count > 0)
            {
                VoicesToDispose = new List<VoiceState>(Voices.Values);
                Voices.Clear();
            }
        }
        DisposeVoices(VoicesToDispose);
    }

    public void SetPaused(bool Paused)
    {
        lock (MixerLock)
        {
            this.Paused = Paused;
        }
    }

    public void SetListener(AudioListenerPose Pose, float Gain = 1.0f)
    {
        var SafePosition = SanitizeVector(Pose.Position, Vector3.Zero);
        var SafeForward = SanitizeDirection(Pose.Forward, -Vector3.UnitZ);
        var SafeUp = SanitizeDirection(Pose.Up, Vector3.UnitY);
        var SafeRight = SanitizeDirection(Pose.Right, Vector3.UnitX);
        var SafeGain = SanitizeUnit(Gain, 1.0f);

        lock (MixerLock)
        {
            ListenerPose = new AudioListenerPose(SafePosition, SafeForward, SafeUp, SafeRight);
            ListenerGain = SafeGain;
        }
    }

    public void RenderAudioBlock(Span<float> InterleavedStereo, int SampleRate)
    {
        if (SampleRate < AudioWavDecoder.MinimumSampleRate || SampleRate > AudioWavDecoder.MaximumSampleRate)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleRate),
                $"Output sample rate {SampleRate} must be within [{AudioWavDecoder.MinimumSampleRate}, {AudioWavDecoder.MaximumSampleRate}]");
        }
        if (InterleavedStereo.Length % 2 != 0)
        {
            throw new ArgumentException("Interleaved stereo output buffer length must be even", nameof(InterleavedStereo));
        }

        InterleavedStereo.Clear();
        var OutputFrameCount = InterleavedStereo.Length / 2;
        if (OutputFrameCount == 0)
        {
            return;
        }

        List<VoiceState>? VoicesToDispose = null;
        lock (MixerLock)
        {
            if (Disposed || Paused || Voices.Count == 0)
            {
                return;
            }

            var MasterGain = BusMuted[(int)AudioBus.Master] ? 0.0f : BusVolumes[(int)AudioBus.Master];
            var GlobalListenerGain = ListenerGain;
            var CurrentListener = ListenerPose;

            FinishedVoiceIds.Clear();

            foreach (var Pair in Voices)
            {
                var Voice = Pair.Value;
                if (Voice.Paused)
                {
                    continue;
                }

                float BusGain;
                if (Voice.Bus == AudioBus.Master)
                {
                    BusGain = MasterGain;
                }
                else
                {
                    BusGain = BusMuted[(int)Voice.Bus] ? 0.0f : BusVolumes[(int)Voice.Bus] * MasterGain;
                }

                var BaseGain = Voice.Volume * BusGain * GlobalListenerGain;
                var EffAtten = 1.0f;
                var LeftPanGain = 1.0f;
                var RightPanGain = 1.0f;

                if (Voice.Spatial)
                {
                    var Delta = Voice.Position - CurrentListener.Position;
                    var DistanceSquared = Delta.LengthSquared();
                    var Distance = MathF.Sqrt(DistanceSquared);

                    float Attenuation;
                    if (Distance <= Voice.MinDistance)
                    {
                        Attenuation = 1.0f;
                    }
                    else if (Distance >= Voice.MaxDistance)
                    {
                        Attenuation = 0.0f;
                    }
                    else
                    {
                        var Range = Voice.MaxDistance - Voice.MinDistance;
                        var T = (Distance - Voice.MinDistance) / Range;
                        if (Voice.Rolloff == AudioRolloffMode.Linear)
                        {
                            Attenuation = 1.0f - T;
                        }
                        else
                        {
                            Attenuation = (Voice.MinDistance / Distance) * (1.0f - T);
                        }
                    }

                    EffAtten = 1.0f + (Attenuation - 1.0f) * Voice.SpatialBlend;

                    var Pan = 0.0f;
                    if (DistanceSquared > 1e-8f)
                    {
                        var Direction = Delta / Distance;
                        Pan = Math.Clamp(Vector3.Dot(Direction, CurrentListener.Right), -1.0f, 1.0f);
                    }

                    var EffPan = Pan * Voice.SpatialBlend;
                    var Angle = (EffPan + 1.0f) * (MathF.PI * 0.25f);
                    LeftPanGain = MathF.Cos(Angle);
                    RightPanGain = MathF.Sin(Angle);
                }

                if (Voice.StreamBuffer is not null)
                {
                    var StreamFinished = RenderStreamingVoice(
                        Voice,
                        Voice.StreamBuffer,
                        InterleavedStereo,
                        OutputFrameCount,
                        SampleRate,
                        BaseGain,
                        EffAtten,
                        LeftPanGain,
                        RightPanGain);
                    if (StreamFinished)
                    {
                        FinishedVoiceIds.Add(Voice.Id);
                    }
                    continue;
                }

                var Clip = Voice.Clip!;
                var Samples = Clip.Samples;
                var ClipFrames = Clip.FrameCount;
                var Channels = Clip.Channels;
                var CursorStep = (double)Clip.SampleRate / SampleRate * Voice.Pitch;

                if (ClipFrames <= 0)
                {
                    FinishedVoiceIds.Add(Voice.Id);
                    continue;
                }

                var VoiceFinished = false;
                for (var FrameIndex = 0; FrameIndex < OutputFrameCount; FrameIndex++)
                {
                    if (Voice.Cursor >= ClipFrames)
                    {
                        if (Voice.Loop)
                        {
                            Voice.Cursor %= ClipFrames;
                        }
                        else
                        {
                            VoiceFinished = true;
                            break;
                        }
                    }

                    var Index0 = (int)Voice.Cursor;
                    if (Index0 >= ClipFrames)
                    {
                        Index0 = ClipFrames - 1;
                    }
                    var Fraction = (float)(Voice.Cursor - Index0);
                    var Index1 = Index0 + 1;
                    if (Index1 >= ClipFrames)
                    {
                        Index1 = Voice.Loop ? 0 : ClipFrames - 1;
                    }

                    float SampleL;
                    float SampleR;
                    if (Channels == 1)
                    {
                        var Sample0 = Samples[Index0];
                        var Sample1 = Samples[Index1];
                        var Sample = Sample0 + (Sample1 - Sample0) * Fraction;
                        SampleL = Sample;
                        SampleR = Sample;
                    }
                    else
                    {
                        var Offset0 = Index0 * 2;
                        var Offset1 = Index1 * 2;
                        SampleL = Samples[Offset0] + (Samples[Offset1] - Samples[Offset0]) * Fraction;
                        SampleR = Samples[Offset0 + 1] + (Samples[Offset1 + 1] - Samples[Offset0 + 1]) * Fraction;
                    }

                    ApplySpatialization(
                        Voice,
                        Channels,
                        SampleL,
                        SampleR,
                        BaseGain,
                        EffAtten,
                        LeftPanGain,
                        RightPanGain,
                        out var OutL,
                        out var OutR);

                    var OutputOffset = FrameIndex * 2;
                    InterleavedStereo[OutputOffset] += OutL;
                    InterleavedStereo[OutputOffset + 1] += OutR;

                    Voice.Cursor += CursorStep;
                }

                if (VoiceFinished || (!Voice.Loop && Voice.Cursor >= ClipFrames))
                {
                    FinishedVoiceIds.Add(Voice.Id);
                }
            }

            for (var Index = 0; Index < FinishedVoiceIds.Count; Index++)
            {
                var FinishedId = FinishedVoiceIds[Index];
                var Found = Voices.TryGetValue(FinishedId, out var FinishedVoice);
                if (Found)
                {
                    if (FinishedVoice is not null && FinishedVoice.IsStreaming)
                    {
                        VoicesToDispose ??= new List<VoiceState>();
                        VoicesToDispose.Add(FinishedVoice);
                    }
                    _ = Voices.Remove(FinishedId);
                }
            }
            FinishedVoiceIds.Clear();
        }

        DisposeVoices(VoicesToDispose);

        for (var Index = 0; Index < InterleavedStereo.Length; Index++)
        {
            InterleavedStereo[Index] = Math.Clamp(InterleavedStereo[Index], -1.0f, 1.0f);
        }
    }

    public void PumpOutput(float DeltaSeconds)
    {
        if (Disposed)
        {
            return;
        }

        if (NativeBridge is not null)
        {
            var HasStatus = NativeBridge.TryGetStatus(out var NativeRate, out var QueuedFrames);
            if (HasStatus && NativeRate >= AudioWavDecoder.MinimumSampleRate && NativeRate <= AudioWavDecoder.MaximumSampleRate)
            {
                int ActiveSampleRate;
                bool CurrentlyPaused;
                lock (MixerLock)
                {
                    if (Disposed)
                    {
                        return;
                    }
                    CurrentSampleRate = (int)NativeRate;
                    ActiveSampleRate = CurrentSampleRate;
                    CurrentlyPaused = Paused;
                }

                if (CurrentlyPaused)
                {
                    return;
                }

                var FramesToRender = Math.Clamp(TargetBufferedFrames - (int)QueuedFrames, 0, MaxPumpFrames);
                if (FramesToRender > 0)
                {
                    var Slice = EnsurePumpBuffer(FramesToRender * 2);
                    RenderAudioBlock(Slice, ActiveSampleRate);
                    _ = NativeBridge.SubmitSamples(Slice, (uint)FramesToRender);
                }
                return;
            }
        }

        if (!float.IsFinite(DeltaSeconds) || DeltaSeconds <= 0.0f)
        {
            return;
        }

        int SilentSampleRate;
        lock (MixerLock)
        {
            if (Disposed || Paused || Voices.Count == 0)
            {
                return;
            }
            SilentSampleRate = CurrentSampleRate;
        }

        var FramesToAdvance = Math.Clamp((int)MathF.Round(DeltaSeconds * SilentSampleRate), 0, MaxPumpFrames);
        if (FramesToAdvance > 0)
        {
            var Slice = EnsurePumpBuffer(FramesToAdvance * 2);
            RenderAudioBlock(Slice, SilentSampleRate);
        }
    }

    public void ClearNativeBuffer()
    {
        NativeBridge?.Clear();
    }

    public AudioRuntimeSnapshot Describe()
    {
        var NativeActive = IsNativeOutputActive;
        lock (MixerLock)
        {
            var Buses = new AudioBusState[BusCount];
            for (var Index = 0; Index < BusCount; Index++)
            {
                Buses[Index] = new AudioBusState((AudioBus)Index, BusVolumes[Index], BusMuted[Index]);
            }
            var StreamingCount = 0;
            foreach (var Voice in Voices.Values)
            {
                if (Voice.IsStreaming)
                {
                    StreamingCount++;
                }
            }
            return new AudioRuntimeSnapshot(
                Voices.Count,
                CurrentSampleRate,
                NativeActive,
                Paused,
                ListenerPose,
                Array.AsReadOnly(Buses),
                StreamingCount);
        }
    }

    public void Dispose()
    {
        var ShouldClear = false;
        List<VoiceState>? VoicesToDispose = null;
        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            Disposed = true;
            if (Voices.Count > 0)
            {
                VoicesToDispose = new List<VoiceState>(Voices.Values);
                Voices.Clear();
            }
            AssetClipCache.Clear();
            CompressedAssetCache.Clear();
            RegisteredClips.Clear();
            RegisteredStreamFactories.Clear();
            ShouldClear = true;
        }

        DisposeVoices(VoicesToDispose);

        if (ShouldClear)
        {
            ClearNativeBuffer();
        }
    }

    private (DecodedAudioData? Clip, IAudioStreamSource? Stream) ResolvePlaybackSource(string ClipAssetId)
    {
        AssetRegistry? CurrentAssets;
        Func<IAudioStreamSource>? StreamFactory = null;
        CompressedAudioEntry? CompressedEntry = null;

        lock (MixerLock)
        {
            if (Disposed)
            {
                return (null, null);
            }
            var InStreamFactory = RegisteredStreamFactories.TryGetValue(ClipAssetId, out StreamFactory);
            if (InStreamFactory && StreamFactory is not null)
            {
                CurrentAssets = null;
            }
            else
            {
                var InRegistered = RegisteredClips.TryGetValue(ClipAssetId, out var Registered);
                if (InRegistered && Registered is not null)
                {
                    return (Registered, null);
                }
                var InCache = AssetClipCache.TryGetValue(ClipAssetId, out var Cached);
                if (InCache && Cached is not null)
                {
                    return (Cached, null);
                }
                var InCompressed = CompressedAssetCache.TryGetValue(ClipAssetId, out CompressedEntry);
                if (InCompressed && CompressedEntry is not null)
                {
                    CurrentAssets = null;
                }
                else
                {
                    CurrentAssets = AssetRegistry;
                }
            }
        }

        if (StreamFactory is not null)
        {
            try
            {
                return (null, StreamFactory());
            }
            catch (Exception Error) when (Error is InvalidDataException or IOException or
                ArgumentException or InvalidOperationException or ObjectDisposedException)
            {
                SharpLog.Warning("Audio", $"Registered audio stream factory '{ClipAssetId}' failed: {Error.Message}");
                return (null, null);
            }
        }

        if (CompressedEntry is not null)
        {
            try
            {
                return (null, AudioFormatDecoder.OpenStreamBytes(CompressedEntry.Bytes, CompressedEntry.Extension));
            }
            catch (Exception Error) when (Error is InvalidDataException or IOException or ArgumentException)
            {
                SharpLog.Warning("Audio", $"Compressed audio clip '{ClipAssetId}' could not be opened: {Error.Message}");
                return (null, null);
            }
        }

        if (CurrentAssets is null)
        {
            SharpLog.Warning("Audio", $"Audio clip '{ClipAssetId}' could not be loaded because no AssetRegistry is bound");
            return (null, null);
        }

        try
        {
            var Descriptor = CurrentAssets.Find(ClipAssetId);
            if (Descriptor is null)
            {
                throw new KeyNotFoundException($"Asset was not registered: '{ClipAssetId}'");
            }
            var Asset = AssetContent.LoadAudioClip(CurrentAssets, ClipAssetId);
            var ResolvedAudioPath = Asset.ResolveAudioPath(CurrentAssets, Descriptor);

            if (Asset.LoadMode == AudioLoadMode.Stream)
            {
                var FileStreamSource = AudioFormatDecoder.OpenStreamFile(ResolvedAudioPath);
                return (null, FileStreamSource);
            }

            if (Asset.LoadMode == AudioLoadMode.CompressedInMemory)
            {
                var RawBytes = File.ReadAllBytes(ResolvedAudioPath);
                var Extension = Path.GetExtension(ResolvedAudioPath);
                var MemoryStreamSource = AudioFormatDecoder.OpenStreamBytes(RawBytes, Extension);
                lock (MixerLock)
                {
                    if (!Disposed && ReferenceEquals(AssetRegistry, CurrentAssets))
                    {
                        CompressedAssetCache[ClipAssetId] = new CompressedAudioEntry(RawBytes, Extension);
                    }
                }
                return (null, MemoryStreamSource);
            }

            var Decoded = AudioFormatDecoder.DecodeFile(ResolvedAudioPath);
            lock (MixerLock)
            {
                if (!Disposed && ReferenceEquals(AssetRegistry, CurrentAssets))
                {
                    AssetClipCache[ClipAssetId] = Decoded;
                }
            }
            return (Decoded, null);
        }
        catch (Exception Error) when (Error is KeyNotFoundException or FileNotFoundException or
            InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SharpLog.Warning("Audio", $"Audio clip '{ClipAssetId}' could not be loaded: {Error.Message}");
            return (null, null);
        }
    }

    private static bool RenderStreamingVoice(
        VoiceState Voice,
        StreamingVoiceBuffer StreamBuffer,
        Span<float> InterleavedStereo,
        int OutputFrameCount,
        int OutputSampleRate,
        float BaseGain,
        float EffAtten,
        float LeftPanGain,
        float RightPanGain)
    {
        StreamBuffer.Refill(Voice.Loop);
        if (StreamBuffer.IsFinished)
        {
            return true;
        }

        var Channels = StreamBuffer.Channels;
        var CursorStep = (double)StreamBuffer.SampleRate / OutputSampleRate * Voice.Pitch;
        var VoiceFinished = false;

        for (var FrameIndex = 0; FrameIndex < OutputFrameCount; FrameIndex++)
        {
            var HasSample = StreamBuffer.TryReadInterpolatedFrame(Voice.Loop, out var SampleL, out var SampleR);
            if (!HasSample)
            {
                VoiceFinished = true;
                break;
            }

            ApplySpatialization(
                Voice,
                Channels,
                SampleL,
                SampleR,
                BaseGain,
                EffAtten,
                LeftPanGain,
                RightPanGain,
                out var OutL,
                out var OutR);

            var OutputOffset = FrameIndex * 2;
            InterleavedStereo[OutputOffset] += OutL;
            InterleavedStereo[OutputOffset + 1] += OutR;

            StreamBuffer.Advance(CursorStep, Voice.Loop);
        }

        return VoiceFinished || (!Voice.Loop && StreamBuffer.IsFinished);
    }

    private static void ApplySpatialization(
        VoiceState Voice,
        int Channels,
        float SampleL,
        float SampleR,
        float BaseGain,
        float EffAtten,
        float LeftPanGain,
        float RightPanGain,
        out float OutL,
        out float OutR)
    {
        if (Channels == 1)
        {
            if (Voice.Spatial)
            {
                var Gain = BaseGain * EffAtten;
                OutL = SampleL * Gain * LeftPanGain;
                OutR = SampleL * Gain * RightPanGain;
            }
            else
            {
                OutL = SampleL * BaseGain;
                OutR = SampleL * BaseGain;
            }
            return;
        }

        if (Voice.Spatial)
        {
            if (Voice.SpatialBlend <= 0.0f)
            {
                OutL = SampleL * BaseGain;
                OutR = SampleR * BaseGain;
            }
            else
            {
                var Mono = 0.5f * (SampleL + SampleR);
                var StereoWeight = 1.0f - Voice.SpatialBlend;
                var SpatialWeight = Voice.SpatialBlend;
                var MixedL = SampleL * StereoWeight + Mono * LeftPanGain * SpatialWeight;
                var MixedR = SampleR * StereoWeight + Mono * RightPanGain * SpatialWeight;
                var Gain = BaseGain * EffAtten;
                OutL = MixedL * Gain;
                OutR = MixedR * Gain;
            }
        }
        else
        {
            OutL = SampleL * BaseGain;
            OutR = SampleR * BaseGain;
        }
    }

    private static void DisposeVoices(List<VoiceState>? VoicesToDispose)
    {
        if (VoicesToDispose is null)
        {
            return;
        }
        for (var Index = 0; Index < VoicesToDispose.Count; Index++)
        {
            VoicesToDispose[Index].Dispose();
        }
    }

    private Span<float> EnsurePumpBuffer(int RequiredFloats)
    {
        if (PumpBuffer.Length < RequiredFloats)
        {
            PumpBuffer = new float[RequiredFloats];
        }
        return PumpBuffer.AsSpan(0, RequiredFloats);
    }

    private static void ValidateBus(AudioBus Bus)
    {
        if (!Enum.IsDefined(Bus))
        {
            throw new ArgumentOutOfRangeException(nameof(Bus), $"Unsupported AudioBus '{Bus}'");
        }
    }

    private static float SanitizeUnit(float Value, float Fallback)
    {
        if (!float.IsFinite(Value))
        {
            return Fallback;
        }
        return Math.Clamp(Value, 0.0f, 1.0f);
    }

    private static float SanitizePitch(float Pitch)
    {
        if (!float.IsFinite(Pitch))
        {
            return 1.0f;
        }
        return Math.Clamp(Pitch, 0.25f, 4.0f);
    }

    private static float SanitizeMinDistance(float MinDistance)
    {
        if (!float.IsFinite(MinDistance) || MinDistance <= 0.0f)
        {
            return 1.0f;
        }
        return MinDistance;
    }

    private static float SanitizeMaxDistance(float MaxDistance, float MinDistance)
    {
        if (!float.IsFinite(MaxDistance) || MaxDistance <= MinDistance)
        {
            return MinDistance + 0.01f;
        }
        return MaxDistance;
    }

    private static Vector3 SanitizeVector(Vector3 Value, Vector3 Fallback)
    {
        if (!float.IsFinite(Value.X) || !float.IsFinite(Value.Y) || !float.IsFinite(Value.Z))
        {
            return Fallback;
        }
        return Value;
    }

    private static Vector3 SanitizeDirection(Vector3 Value, Vector3 Fallback)
    {
        if (!float.IsFinite(Value.X) || !float.IsFinite(Value.Y) || !float.IsFinite(Value.Z))
        {
            return Fallback;
        }
        var LengthSquared = Value.LengthSquared();
        if (!float.IsFinite(LengthSquared) || LengthSquared <= 1e-8f)
        {
            return Fallback;
        }
        return Value / MathF.Sqrt(LengthSquared);
    }

    private sealed record CompressedAudioEntry(byte[] Bytes, string Extension);

    private sealed class StreamingVoiceBuffer : IDisposable
    {
        private readonly IAudioStreamSource Source;
        private readonly int ChannelsValue;
        private readonly int SampleRateValue;
        private readonly float[] RingSamples;
        private readonly float[] DecodeScratch;
        private int ReadFrame;
        private int BufferedFrames;
        private double FractionalFrame;
        private bool EndOfStream;
        private bool Disposed;

        public StreamingVoiceBuffer(IAudioStreamSource Source)
        {
            ArgumentNullException.ThrowIfNull(Source);
            var Channels = Source.Channels;
            var SampleRate = Source.SampleRate;
            if (Channels != 1 && Channels != 2)
            {
                Source.Dispose();
                throw new InvalidDataException($"Unsupported stream channel count {Channels}");
            }
            if (SampleRate < AudioWavDecoder.MinimumSampleRate || SampleRate > AudioWavDecoder.MaximumSampleRate)
            {
                Source.Dispose();
                throw new InvalidDataException($"Unsupported stream sample rate {SampleRate}");
            }

            this.Source = Source;
            ChannelsValue = Channels;
            SampleRateValue = SampleRate;
            RingSamples = new float[RingCapacityFrames * Channels];
            DecodeScratch = new float[DecodeChunkFrames * Channels];
        }

        public int Channels
        {
            get
            {
                return ChannelsValue;
            }
        }

        public int SampleRate
        {
            get
            {
                return SampleRateValue;
            }
        }

        public bool HasFrames
        {
            get
            {
                return BufferedFrames > 0;
            }
        }

        public bool IsFinished
        {
            get
            {
                return EndOfStream && BufferedFrames == 0;
            }
        }

        public void Refill(bool Loop)
        {
            if (Disposed)
            {
                return;
            }
            if (Loop)
            {
                EndOfStream = false;
            }
            if (EndOfStream)
            {
                return;
            }

            var ConsecutiveEmptyResets = 0;
            while (RingCapacityFrames - BufferedFrames >= DecodeChunkFrames || BufferedFrames < 2)
            {
                var FreeFrames = RingCapacityFrames - BufferedFrames;
                if (FreeFrames <= 0)
                {
                    break;
                }

                var FramesToRequest = Math.Min(DecodeChunkFrames, FreeFrames);
                var ScratchSpan = DecodeScratch.AsSpan(0, FramesToRequest * ChannelsValue);
                int FramesRead;
                try
                {
                    FramesRead = Source.ReadFrames(ScratchSpan);
                }
                catch (Exception Error) when (Error is InvalidDataException or IOException or ObjectDisposedException)
                {
                    SharpLog.Warning("Audio", $"Streaming audio read failed: {Error.Message}");
                    EndOfStream = true;
                    break;
                }

                if (FramesRead > 0)
                {
                    ConsecutiveEmptyResets = 0;
                    WriteToRing(ScratchSpan.Slice(0, FramesRead * ChannelsValue), FramesRead);
                    continue;
                }

                if (!Loop)
                {
                    EndOfStream = true;
                    break;
                }

                ConsecutiveEmptyResets++;
                if (ConsecutiveEmptyResets > 2)
                {
                    EndOfStream = true;
                    break;
                }

                try
                {
                    Source.Reset();
                }
                catch (Exception Error) when (Error is InvalidDataException or IOException or ObjectDisposedException)
                {
                    SharpLog.Warning("Audio", $"Streaming audio loop reset failed: {Error.Message}");
                    EndOfStream = true;
                    break;
                }
            }
        }

        public bool TryReadInterpolatedFrame(bool Loop, out float SampleL, out float SampleR)
        {
            if (BufferedFrames < 2 && (Loop || !EndOfStream))
            {
                Refill(Loop);
            }
            if (BufferedFrames <= 0)
            {
                SampleL = 0.0f;
                SampleR = 0.0f;
                return false;
            }

            var Index0 = ReadFrame;
            var Index1 = BufferedFrames >= 2
                ? (ReadFrame + 1) % RingCapacityFrames
                : ReadFrame;
            var Fraction = (float)FractionalFrame;

            if (ChannelsValue == 1)
            {
                var Sample0 = RingSamples[Index0];
                var Sample1 = RingSamples[Index1];
                var Value = Sample0 + (Sample1 - Sample0) * Fraction;
                SampleL = Value;
                SampleR = Value;
            }
            else
            {
                var Offset0 = Index0 * 2;
                var Offset1 = Index1 * 2;
                SampleL = RingSamples[Offset0] + (RingSamples[Offset1] - RingSamples[Offset0]) * Fraction;
                SampleR = RingSamples[Offset0 + 1] + (RingSamples[Offset1 + 1] - RingSamples[Offset0 + 1]) * Fraction;
            }

            return true;
        }

        public void Advance(double CursorStep, bool Loop)
        {
            FractionalFrame += CursorStep;
            var WholeFrames = (int)FractionalFrame;
            FractionalFrame -= WholeFrames;
            if (WholeFrames <= 0)
            {
                return;
            }

            var Remaining = WholeFrames;
            while (Remaining > 0)
            {
                if (BufferedFrames <= 0)
                {
                    Refill(Loop);
                    if (BufferedFrames <= 0)
                    {
                        break;
                    }
                }
                var Step = Math.Min(Remaining, BufferedFrames);
                ReadFrame = (ReadFrame + Step) % RingCapacityFrames;
                BufferedFrames -= Step;
                Remaining -= Step;

                if (RingCapacityFrames - BufferedFrames >= DecodeChunkFrames && (Loop || !EndOfStream))
                {
                    Refill(Loop);
                }
            }
        }

        public void Dispose()
        {
            if (Disposed)
            {
                return;
            }
            Disposed = true;
            BufferedFrames = 0;
            EndOfStream = true;
            Source.Dispose();
        }

        private void WriteToRing(ReadOnlySpan<float> InterleavedFrames, int FrameCount)
        {
            var WriteFrame = (ReadFrame + BufferedFrames) % RingCapacityFrames;
            var FirstChunkFrames = Math.Min(FrameCount, RingCapacityFrames - WriteFrame);
            InterleavedFrames.Slice(0, FirstChunkFrames * ChannelsValue)
                .CopyTo(RingSamples.AsSpan(WriteFrame * ChannelsValue, FirstChunkFrames * ChannelsValue));

            var RemainingFrames = FrameCount - FirstChunkFrames;
            if (RemainingFrames > 0)
            {
                InterleavedFrames.Slice(FirstChunkFrames * ChannelsValue, RemainingFrames * ChannelsValue)
                    .CopyTo(RingSamples.AsSpan(0, RemainingFrames * ChannelsValue));
            }

            BufferedFrames += FrameCount;
        }
    }

    private sealed class VoiceState : IDisposable
    {
        public VoiceState(ulong Id, DecodedAudioData Clip)
        {
            this.Id = Id;
            this.Clip = Clip;
        }

        public VoiceState(ulong Id, StreamingVoiceBuffer StreamBuffer)
        {
            this.Id = Id;
            this.StreamBuffer = StreamBuffer;
        }

        public ulong Id
        {
            get;
        }

        public DecodedAudioData? Clip
        {
            get;
        }

        public StreamingVoiceBuffer? StreamBuffer
        {
            get;
        }

        public bool IsStreaming
        {
            get
            {
                return StreamBuffer is not null;
            }
        }

        public AudioBus Bus;
        public float Volume;
        public float Pitch;
        public bool Loop;
        public bool Spatial;
        public float SpatialBlend;
        public Vector3 Position;
        public float MinDistance;
        public float MaxDistance;
        public AudioRolloffMode Rolloff;
        public double Cursor;
        public bool Paused;

        public void Dispose()
        {
            StreamBuffer?.Dispose();
        }
    }
}
