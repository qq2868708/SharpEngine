using System.Buffers.Binary;

namespace SharpEngine.Assets;

/// <summary>Decoded interleaved float32 PCM audio buffer normalized to [-1, 1].</summary>
public sealed class DecodedAudioData
{
    public DecodedAudioData(int SampleRate, int Channels, int BitsPerSample, float[] Samples)
    {
        if (SampleRate < AudioWavDecoder.MinimumSampleRate || SampleRate > AudioWavDecoder.MaximumSampleRate)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleRate),
                $"Audio sample rate {SampleRate} must be within [{AudioWavDecoder.MinimumSampleRate}, {AudioWavDecoder.MaximumSampleRate}]");
        }
        if (Channels != 1 && Channels != 2)
        {
            throw new ArgumentOutOfRangeException(nameof(Channels),
                $"Audio channel count {Channels} must be 1 (mono) or 2 (stereo)");
        }
        if (BitsPerSample <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BitsPerSample),
                "BitsPerSample must be positive");
        }
        ArgumentNullException.ThrowIfNull(Samples);
        if (Samples.Length % Channels != 0)
        {
            throw new ArgumentException("Sample buffer length must be divisible by channel count", nameof(Samples));
        }

        this.SampleRate = SampleRate;
        this.Channels = Channels;
        this.BitsPerSample = BitsPerSample;
        this.Samples = Samples;
    }

    public int SampleRate
    {
        get;
    }

    public int Channels
    {
        get;
    }

    public int BitsPerSample
    {
        get;
    }

    public float[] Samples
    {
        get;
    }

    public int FrameCount
    {
        get
        {
            return Samples.Length / Channels;
        }
    }

    public double DurationSeconds
    {
        get
        {
            return (double)FrameCount / SampleRate;
        }
    }

    public double[] ComputeWaveformPeaks(int BinCount = 128)
    {
        if (BinCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BinCount), "BinCount must be positive");
        }

        var Peaks = new double[BinCount];
        var TotalFrames = FrameCount;
        if (TotalFrames == 0)
        {
            return Peaks;
        }

        for (var FrameIndex = 0; FrameIndex < TotalFrames; FrameIndex++)
        {
            var Bin = (int)((long)FrameIndex * BinCount / TotalFrames);
            if (Bin >= BinCount)
            {
                Bin = BinCount - 1;
            }
            var Peak = Peaks[Bin];
            var BaseOffset = FrameIndex * Channels;
            for (var Channel = 0; Channel < Channels; Channel++)
            {
                var Sample = Samples[BaseOffset + Channel];
                if (float.IsFinite(Sample))
                {
                    var Magnitude = Math.Abs(Sample);
                    if (Magnitude > Peak)
                    {
                        Peak = Magnitude;
                    }
                }
            }
            Peaks[Bin] = Math.Min(1.0, Peak);
        }

        return Peaks;
    }
}

/// <summary>Pure C# deterministic RIFF/WAVE decoder supporting PCM (8/16/24/32-bit), IEEE float (32-bit), and WAVE_FORMAT_EXTENSIBLE.</summary>
public static class AudioWavDecoder
{
    public const int MinimumSampleRate = 8000;
    public const int MaximumSampleRate = 192000;
    public const long MaximumFileBytes = 128L * 1024L * 1024L;
    public const int MaximumSampleCount = 67_108_864;

    private const uint RiffChunkId = 0x46464952u;
    private const uint WaveFormatId = 0x45564157u;
    private const uint FmtChunkId = 0x20746D66u;
    private const uint DataChunkId = 0x61746164u;

    private const ushort FormatTagPcm = 1;
    private const ushort FormatTagIeeeFloat = 3;
    private const ushort FormatTagExtensible = 0xFFFE;

    private static readonly byte[] SubFormatPcm =
    [
        0x01, 0x00, 0x00, 0x00,
        0x00, 0x00,
        0x10, 0x00,
        0x80, 0x00,
        0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    private static readonly byte[] SubFormatIeeeFloat =
    [
        0x03, 0x00, 0x00, 0x00,
        0x00, 0x00,
        0x10, 0x00,
        0x80, 0x00,
        0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    public static DecodedAudioData DecodeFile(string FilePath)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            throw new ArgumentException("Audio file path is required", nameof(FilePath));
        }
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException("Audio WAV file was not found", FilePath);
        }
        var Info = new FileInfo(FilePath);
        if (Info.Length <= 0 || Info.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("Audio WAV file size must be between 1 byte and 128 MiB");
        }
        return DecodeBytes(File.ReadAllBytes(FilePath));
    }

    public static DecodedAudioData DecodeBytes(ReadOnlySpan<byte> Bytes)
    {
        if (Bytes.Length < 12 || Bytes.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("WAV data is truncated or exceeds maximum allowed size");
        }

        var RiffId = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Slice(0, 4));
        var RiffSize = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Slice(4, 4));
        var WaveId = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Slice(8, 4));
        var RiffEnd = 8L + RiffSize;

        if (RiffId != RiffChunkId || WaveId != WaveFormatId || RiffSize < 4 || RiffEnd > Bytes.Length)
        {
            throw new InvalidDataException("Invalid or truncated RIFF WAVE header");
        }

        var HasFmt = false;
        var HasData = false;
        ushort EffectiveFormat = 0;
        ushort Channels = 0;
        uint SampleRate = 0;
        ushort BlockAlign = 0;
        ushort BitsPerSample = 0;
        var DataOffset = 0;
        var DataSize = 0;

        var Offset = 12L;
        while (Offset + 8L <= RiffEnd)
        {
            var HeaderOffset = (int)Offset;
            var ChunkId = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Slice(HeaderOffset, 4));
            var ChunkSize = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Slice(HeaderOffset + 4, 4));
            var ChunkStart = Offset + 8L;
            var ChunkEnd = ChunkStart + ChunkSize;
            if (ChunkEnd > RiffEnd)
            {
                throw new InvalidDataException("WAV chunk exceeds RIFF container bounds");
            }

            if (ChunkId == FmtChunkId)
            {
                if (ChunkSize < 16)
                {
                    throw new InvalidDataException("WAV fmt chunk is truncated");
                }
                var Fmt = Bytes.Slice((int)ChunkStart, (int)ChunkSize);
                var FormatTag = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(0, 2));
                Channels = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(2, 2));
                SampleRate = BinaryPrimitives.ReadUInt32LittleEndian(Fmt.Slice(4, 4));
                BlockAlign = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(12, 2));
                BitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(14, 2));

                if (FormatTag == FormatTagExtensible)
                {
                    if (ChunkSize < 40)
                    {
                        throw new InvalidDataException("WAVE_FORMAT_EXTENSIBLE fmt chunk must be at least 40 bytes");
                    }
                    var ExtensionSize = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(16, 2));
                    if (ExtensionSize < 22)
                    {
                        throw new InvalidDataException("WAVE_FORMAT_EXTENSIBLE extension size must be at least 22 bytes");
                    }
                    var ValidBitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(18, 2));
                    if (ValidBitsPerSample > BitsPerSample)
                    {
                        throw new InvalidDataException("WAVE_FORMAT_EXTENSIBLE validBitsPerSample exceeds bitsPerSample");
                    }
                    var SubFormat = Fmt.Slice(24, 16);
                    if (SubFormat.SequenceEqual(SubFormatPcm))
                    {
                        EffectiveFormat = FormatTagPcm;
                    }
                    else if (SubFormat.SequenceEqual(SubFormatIeeeFloat))
                    {
                        EffectiveFormat = FormatTagIeeeFloat;
                    }
                    else
                    {
                        throw new InvalidDataException("Unsupported WAVE_FORMAT_EXTENSIBLE subformat GUID");
                    }
                }
                else if (FormatTag == FormatTagPcm || FormatTag == FormatTagIeeeFloat)
                {
                    EffectiveFormat = FormatTag;
                }
                else
                {
                    throw new InvalidDataException($"Unsupported WAV audio format tag {FormatTag}");
                }

                HasFmt = true;
            }
            else if (ChunkId == DataChunkId && !HasData)
            {
                DataOffset = (int)ChunkStart;
                DataSize = checked((int)ChunkSize);
                HasData = true;
            }

            Offset = ChunkEnd + (ChunkSize & 1L);
        }

        if (!HasFmt || !HasData)
        {
            throw new InvalidDataException("WAV file requires both fmt and data chunks");
        }
        if (Channels != 1 && Channels != 2)
        {
            throw new InvalidDataException($"Unsupported WAV channel count {Channels} (only mono and stereo are supported)");
        }
        if (SampleRate < MinimumSampleRate || SampleRate > MaximumSampleRate)
        {
            throw new InvalidDataException(
                $"Unsupported WAV sample rate {SampleRate} Hz (must be within [{MinimumSampleRate}, {MaximumSampleRate}])");
        }

        if (EffectiveFormat == FormatTagPcm)
        {
            if (BitsPerSample != 8 && BitsPerSample != 16 && BitsPerSample != 24 && BitsPerSample != 32)
            {
                throw new InvalidDataException($"Unsupported PCM bits per sample {BitsPerSample}");
            }
        }
        else if (EffectiveFormat == FormatTagIeeeFloat)
        {
            if (BitsPerSample != 32)
            {
                throw new InvalidDataException($"Unsupported IEEE Float bits per sample {BitsPerSample}");
            }
        }
        else
        {
            throw new InvalidDataException("Unsupported WAV format");
        }

        var BytesPerSample = BitsPerSample / 8;
        var ExpectedBlockAlign = Channels * BytesPerSample;
        if (BlockAlign != ExpectedBlockAlign || BlockAlign == 0)
        {
            throw new InvalidDataException($"Invalid WAV block align {BlockAlign} (expected {ExpectedBlockAlign})");
        }
        if (DataSize % BlockAlign != 0)
        {
            throw new InvalidDataException("WAV data chunk length is not aligned to whole audio frames");
        }

        var FrameCount = DataSize / BlockAlign;
        var TotalSamplesLong = (long)FrameCount * Channels;
        if (TotalSamplesLong > MaximumSampleCount)
        {
            throw new InvalidDataException(
                $"WAV sample count {TotalSamplesLong} exceeds maximum supported {MaximumSampleCount}");
        }

        var TotalSamples = (int)TotalSamplesLong;
        var Samples = new float[TotalSamples];
        var DataSpan = Bytes.Slice(DataOffset, DataSize);

        if (EffectiveFormat == FormatTagIeeeFloat)
        {
            for (var Index = 0; Index < TotalSamples; Index++)
            {
                var RawValue = BinaryPrimitives.ReadSingleLittleEndian(DataSpan.Slice(Index * 4, 4));
                if (!float.IsFinite(RawValue))
                {
                    Samples[Index] = 0.0f;
                }
                else
                {
                    Samples[Index] = Math.Clamp(RawValue, -1.0f, 1.0f);
                }
            }
        }
        else if (BitsPerSample == 8)
        {
            for (var Index = 0; Index < TotalSamples; Index++)
            {
                var Normalized = (DataSpan[Index] - 128) / 128.0f;
                Samples[Index] = Math.Clamp(Normalized, -1.0f, 1.0f);
            }
        }
        else if (BitsPerSample == 16)
        {
            for (var Index = 0; Index < TotalSamples; Index++)
            {
                var RawValue = BinaryPrimitives.ReadInt16LittleEndian(DataSpan.Slice(Index * 2, 2));
                Samples[Index] = Math.Clamp(RawValue / 32768.0f, -1.0f, 1.0f);
            }
        }
        else if (BitsPerSample == 24)
        {
            for (var Index = 0; Index < TotalSamples; Index++)
            {
                var ByteOffset = Index * 3;
                var RawValue = DataSpan[ByteOffset] | (DataSpan[ByteOffset + 1] << 8) | (DataSpan[ByteOffset + 2] << 16);
                if ((RawValue & 0x800000) != 0)
                {
                    RawValue |= unchecked((int)0xFF000000);
                }
                Samples[Index] = Math.Clamp(RawValue / 8388608.0f, -1.0f, 1.0f);
            }
        }
        else
        {
            for (var Index = 0; Index < TotalSamples; Index++)
            {
                var RawValue = BinaryPrimitives.ReadInt32LittleEndian(DataSpan.Slice(Index * 4, 4));
                Samples[Index] = (float)Math.Clamp(RawValue / 2147483648.0, -1.0, 1.0);
            }
        }

        return new DecodedAudioData((int)SampleRate, Channels, BitsPerSample, Samples);
    }
}
