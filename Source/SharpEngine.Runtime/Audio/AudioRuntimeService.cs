using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;

namespace SharpEngine.Audio;

/// <summary>Deterministic thread-safe float32 stereo software audio mixer with optional native push output.</summary>
public sealed class AudioRuntimeService : IAudioRuntime
{
    public const int DefaultSampleRate = 48000;

    private const int BusCount = 5;
    private const int TargetBufferedFrames = 2048;
    private const int MaxPumpFrames = 4096;

    private readonly object MixerLock = new();
    private readonly NativeAudioBridge? NativeBridge;
    private readonly Dictionary<string, DecodedAudioData> RegisteredClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DecodedAudioData> AssetClipCache = new(StringComparer.OrdinalIgnoreCase);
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

        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            RegisteredClips[ClipId.Trim()] = Data;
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

        var Clip = ResolveClip(ClipAssetId.Trim());
        if (Clip is null || Clip.FrameCount == 0)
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

        lock (MixerLock)
        {
            if (Disposed)
            {
                return AudioVoiceHandle.Invalid;
            }
            var Id = ++NextVoiceId;
            var Voice = new VoiceState(Id, Clip)
            {
                Bus = SafeBus,
                Volume = SafeVolume,
                Pitch = SafePitch,
                Loop = Loop,
                Spatial = Spatial,
                SpatialBlend = SafeBlend,
                Position = SafePosition,
                MinDistance = SafeMinDistance,
                MaxDistance = SafeMaxDistance,
                Rolloff = SafeRolloff,
            };
            Voices.Add(Id, Voice);
            return new AudioVoiceHandle(Id);
        }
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
        lock (MixerLock)
        {
            _ = Voices.Remove(Handle.Id);
        }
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
        lock (MixerLock)
        {
            Voices.Clear();
        }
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

                var Clip = Voice.Clip;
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

                    float OutL;
                    float OutR;

                    if (Channels == 1)
                    {
                        var Sample0 = Samples[Index0];
                        var Sample1 = Samples[Index1];
                        var Sample = Sample0 + (Sample1 - Sample0) * Fraction;
                        if (Voice.Spatial)
                        {
                            var Gain = BaseGain * EffAtten;
                            OutL = Sample * Gain * LeftPanGain;
                            OutR = Sample * Gain * RightPanGain;
                        }
                        else
                        {
                            OutL = Sample * BaseGain;
                            OutR = Sample * BaseGain;
                        }
                    }
                    else
                    {
                        var Offset0 = Index0 * 2;
                        var Offset1 = Index1 * 2;
                        var SampleL = Samples[Offset0] + (Samples[Offset1] - Samples[Offset0]) * Fraction;
                        var SampleR = Samples[Offset0 + 1] + (Samples[Offset1 + 1] - Samples[Offset0 + 1]) * Fraction;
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
                _ = Voices.Remove(FinishedVoiceIds[Index]);
            }
            FinishedVoiceIds.Clear();
        }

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
            return new AudioRuntimeSnapshot(
                Voices.Count,
                CurrentSampleRate,
                NativeActive,
                Paused,
                ListenerPose,
                Array.AsReadOnly(Buses));
        }
    }

    public void Dispose()
    {
        var ShouldClear = false;
        lock (MixerLock)
        {
            if (Disposed)
            {
                return;
            }
            Disposed = true;
            Voices.Clear();
            AssetClipCache.Clear();
            RegisteredClips.Clear();
            ShouldClear = true;
        }

        if (ShouldClear)
        {
            ClearNativeBuffer();
        }
    }

    private DecodedAudioData? ResolveClip(string ClipAssetId)
    {
        AssetRegistry? CurrentAssets;
        lock (MixerLock)
        {
            if (Disposed)
            {
                return null;
            }
            var InRegistered = RegisteredClips.TryGetValue(ClipAssetId, out var Registered);
            if (InRegistered && Registered is not null)
            {
                return Registered;
            }
            var InCache = AssetClipCache.TryGetValue(ClipAssetId, out var Cached);
            if (InCache && Cached is not null)
            {
                return Cached;
            }
            CurrentAssets = AssetRegistry;
        }

        if (CurrentAssets is null)
        {
            SharpLog.Warning("Audio", $"Audio clip '{ClipAssetId}' could not be loaded because no AssetRegistry is bound");
            return null;
        }

        try
        {
            var Loaded = AssetContent.LoadDecodedAudioClip(CurrentAssets, ClipAssetId);
            lock (MixerLock)
            {
                if (!Disposed && ReferenceEquals(AssetRegistry, CurrentAssets))
                {
                    AssetClipCache[ClipAssetId] = Loaded.Data;
                }
            }
            return Loaded.Data;
        }
        catch (Exception Error) when (Error is KeyNotFoundException or FileNotFoundException or
            InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SharpLog.Warning("Audio", $"Audio clip '{ClipAssetId}' could not be loaded: {Error.Message}");
            return null;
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

    private sealed class VoiceState
    {
        public VoiceState(ulong Id, DecodedAudioData Clip)
        {
            this.Id = Id;
            this.Clip = Clip;
        }

        public ulong Id
        {
            get;
        }

        public DecodedAudioData Clip
        {
            get;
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
    }
}
