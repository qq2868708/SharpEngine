using NVorbis;

namespace SharpEngine.Assets;

/// <summary>Lightweight header metadata probed from an audio file without decoding full PCM into memory.</summary>
public readonly record struct AudioProbeInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long TotalFrames,
    double DurationSeconds);

/// <summary>Pure C# deterministic Ogg Vorbis decoder backed by NVorbis.</summary>
public static class AudioOggDecoder
{
    public const int MinimumSampleRate = AudioWavDecoder.MinimumSampleRate;
    public const int MaximumSampleRate = AudioWavDecoder.MaximumSampleRate;
    public const long MaximumFileBytes = AudioWavDecoder.MaximumFileBytes;
    public const int MaximumSampleCount = AudioWavDecoder.MaximumSampleCount;
    public const int DecodedBitsPerSample = 32;

    private const int DecodeChunkFrames = 4096;

    public static bool HasOggMagic(ReadOnlySpan<byte> Bytes)
    {
        return Bytes.Length >= 4 &&
            Bytes[0] == (byte)'O' &&
            Bytes[1] == (byte)'g' &&
            Bytes[2] == (byte)'g' &&
            Bytes[3] == (byte)'S';
    }

    public static DecodedAudioData DecodeFile(string FilePath)
    {
        ValidateFilePath(FilePath);
        using var Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return DecodeStream(Stream, CloseOnDispose: false);
    }

    public static DecodedAudioData DecodeBytes(ReadOnlySpan<byte> Bytes)
    {
        if (Bytes.Length < 4 || Bytes.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("OGG data is truncated or exceeds maximum allowed size");
        }
        if (!HasOggMagic(Bytes))
        {
            throw new InvalidDataException("Invalid OGG container header (expected 'OggS' magic)");
        }
        using var Stream = new MemoryStream(Bytes.ToArray(), writable: false);
        return DecodeStream(Stream, CloseOnDispose: false);
    }

    public static AudioProbeInfo ProbeFile(string FilePath)
    {
        ValidateFilePath(FilePath);
        using var Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var Reader = OpenValidatedReader(Stream, CloseOnDispose: false);
        return BuildProbeInfo(Reader);
    }

    public static AudioProbeInfo ProbeBytes(ReadOnlySpan<byte> Bytes)
    {
        if (Bytes.Length < 4 || Bytes.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("OGG data is truncated or exceeds maximum allowed size");
        }
        if (!HasOggMagic(Bytes))
        {
            throw new InvalidDataException("Invalid OGG container header (expected 'OggS' magic)");
        }
        using var Stream = new MemoryStream(Bytes.ToArray(), writable: false);
        using var Reader = OpenValidatedReader(Stream, CloseOnDispose: false);
        return BuildProbeInfo(Reader);
    }

    public static double[] ComputeWaveformPeaks(string FilePath, int BinCount = 128)
    {
        return ProbeWithWaveformPeaks(FilePath, out _, BinCount);
    }

    public static double[] ProbeWithWaveformPeaks(string FilePath, out AudioProbeInfo Info, int BinCount = 128)
    {
        if (BinCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BinCount), "BinCount must be positive");
        }
        ValidateFilePath(FilePath);

        using var Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var Reader = OpenValidatedReader(Stream, CloseOnDispose: false);
        var Channels = Reader.Channels;
        var SampleRate = Reader.SampleRate;
        var TotalFrames = Reader.TotalSamples;

        if (TotalFrames <= 0)
        {
            var Decoded = DecodeFromReader(Reader);
            Info = new AudioProbeInfo(
                Decoded.SampleRate,
                Decoded.Channels,
                DecodedBitsPerSample,
                Decoded.FrameCount,
                Decoded.DurationSeconds);
            return Decoded.ComputeWaveformPeaks(BinCount);
        }

        var Peaks = new double[BinCount];
        var ChunkBuffer = new float[DecodeChunkFrames * Channels];
        long CurrentFrame = 0;

        try
        {
            while (true)
            {
                var SamplesRead = Reader.ReadSamples(ChunkBuffer, 0, ChunkBuffer.Length);
                if (SamplesRead <= 0)
                {
                    break;
                }
                var FramesRead = SamplesRead / Channels;
                for (var FrameIndex = 0; FrameIndex < FramesRead; FrameIndex++)
                {
                    var AbsoluteFrame = CurrentFrame + FrameIndex;
                    var Bin = (int)(AbsoluteFrame * BinCount / TotalFrames);
                    if (Bin >= BinCount)
                    {
                        Bin = BinCount - 1;
                    }
                    var Peak = Peaks[Bin];
                    var BaseOffset = FrameIndex * Channels;
                    for (var Channel = 0; Channel < Channels; Channel++)
                    {
                        var Sample = ChunkBuffer[BaseOffset + Channel];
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
                CurrentFrame += FramesRead;
            }
        }
        catch (Exception Error) when (Error is InvalidDataException or EndOfStreamException or
            ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"Corrupt OGG Vorbis audio stream: {Error.Message}", Error);
        }

        var FinalFrames = CurrentFrame > 0 ? CurrentFrame : TotalFrames;
        Info = new AudioProbeInfo(
            SampleRate,
            Channels,
            DecodedBitsPerSample,
            FinalFrames,
            (double)FinalFrames / SampleRate);
        return Peaks;
    }

    internal static DecodedAudioData DecodeStream(Stream SourceStream, bool CloseOnDispose)
    {
        using var Reader = OpenValidatedReader(SourceStream, CloseOnDispose);
        return DecodeFromReader(Reader);
    }

    internal static VorbisReader OpenValidatedReader(Stream SourceStream, bool CloseOnDispose)
    {
        ArgumentNullException.ThrowIfNull(SourceStream);
        if (!SourceStream.CanRead || !SourceStream.CanSeek)
        {
            if (CloseOnDispose)
            {
                SourceStream.Dispose();
            }
            throw new InvalidDataException("OGG audio stream must be readable and seekable");
        }

        var InitialPosition = SourceStream.Position;
        var HeaderBytes = new byte[4];
        var HeaderRead = ReadExactUpTo(SourceStream, HeaderBytes);
        SourceStream.Position = InitialPosition;

        if (HeaderRead < 4 || !HasOggMagic(HeaderBytes))
        {
            if (CloseOnDispose)
            {
                SourceStream.Dispose();
            }
            throw new InvalidDataException("Invalid OGG container header (expected 'OggS' magic)");
        }

        VorbisReader Reader;
        try
        {
            Reader = new VorbisReader(SourceStream, CloseOnDispose);
        }
        catch (Exception Error) when (Error is InvalidDataException or EndOfStreamException or
            ArgumentException or InvalidOperationException or NotSupportedException or IndexOutOfRangeException)
        {
            if (CloseOnDispose)
            {
                SourceStream.Dispose();
            }
            throw new InvalidDataException($"Invalid or corrupt OGG Vorbis stream: {Error.Message}", Error);
        }

        var Channels = Reader.Channels;
        var SampleRate = Reader.SampleRate;
        if (Channels != 1 && Channels != 2)
        {
            Reader.Dispose();
            throw new InvalidDataException(
                $"Unsupported OGG channel count {Channels} (only mono and stereo are supported)");
        }
        if (SampleRate < MinimumSampleRate || SampleRate > MaximumSampleRate)
        {
            Reader.Dispose();
            throw new InvalidDataException(
                $"Unsupported OGG sample rate {SampleRate} Hz (must be within [{MinimumSampleRate}, {MaximumSampleRate}])");
        }

        Reader.ClipSamples = false;
        return Reader;
    }

    internal static void SanitizeSamples(Span<float> Samples)
    {
        for (var Index = 0; Index < Samples.Length; Index++)
        {
            var RawValue = Samples[Index];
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

    private static DecodedAudioData DecodeFromReader(VorbisReader Reader)
    {
        var Channels = Reader.Channels;
        var SampleRate = Reader.SampleRate;
        var ExpectedFrames = Reader.TotalSamples;

        if (ExpectedFrames > 0)
        {
            var ExpectedSamplesLong = ExpectedFrames * Channels;
            if (ExpectedSamplesLong > MaximumSampleCount)
            {
                throw new InvalidDataException(
                    $"OGG sample count {ExpectedSamplesLong} exceeds maximum supported {MaximumSampleCount}");
            }
        }

        var InitialCapacity = ExpectedFrames > 0
            ? (int)Math.Min(ExpectedFrames * Channels, MaximumSampleCount)
            : DecodeChunkFrames * Channels;
        var Accumulated = new List<float>(InitialCapacity);
        var ChunkBuffer = new float[DecodeChunkFrames * Channels];

        try
        {
            while (true)
            {
                var SamplesRead = Reader.ReadSamples(ChunkBuffer, 0, ChunkBuffer.Length);
                if (SamplesRead <= 0)
                {
                    break;
                }
                var AlignedSamples = (SamplesRead / Channels) * Channels;
                if (AlignedSamples <= 0)
                {
                    continue;
                }
                var NextCount = (long)Accumulated.Count + AlignedSamples;
                if (NextCount > MaximumSampleCount)
                {
                    throw new InvalidDataException(
                        $"OGG decoded sample count {NextCount} exceeds maximum supported {MaximumSampleCount}");
                }
                var Slice = ChunkBuffer.AsSpan(0, AlignedSamples);
                SanitizeSamples(Slice);
                for (var Index = 0; Index < AlignedSamples; Index++)
                {
                    Accumulated.Add(ChunkBuffer[Index]);
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is EndOfStreamException or ArgumentException or
            InvalidOperationException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"Corrupt OGG Vorbis audio stream: {Error.Message}", Error);
        }

        return new DecodedAudioData(SampleRate, Channels, DecodedBitsPerSample, Accumulated.ToArray());
    }

    private static AudioProbeInfo BuildProbeInfo(VorbisReader Reader)
    {
        var SampleRate = Reader.SampleRate;
        var Channels = Reader.Channels;
        var TotalFrames = Reader.TotalSamples;
        var DurationSeconds = TotalFrames > 0
            ? (double)TotalFrames / SampleRate
            : Reader.TotalTime.TotalSeconds;
        if (!double.IsFinite(DurationSeconds) || DurationSeconds < 0.0)
        {
            DurationSeconds = 0.0;
        }
        return new AudioProbeInfo(
            SampleRate,
            Channels,
            DecodedBitsPerSample,
            TotalFrames,
            DurationSeconds);
    }

    private static void ValidateFilePath(string FilePath)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            throw new ArgumentException("Audio file path is required", nameof(FilePath));
        }
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException("Audio OGG file was not found", FilePath);
        }
        var Info = new FileInfo(FilePath);
        if (Info.Length <= 0 || Info.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("Audio OGG file size must be between 1 byte and 128 MiB");
        }
    }

    private static int ReadExactUpTo(Stream Source, byte[] Buffer)
    {
        var TotalRead = 0;
        while (TotalRead < Buffer.Length)
        {
            var Read = Source.Read(Buffer, TotalRead, Buffer.Length - TotalRead);
            if (Read <= 0)
            {
                break;
            }
            TotalRead += Read;
        }
        return TotalRead;
    }
}
