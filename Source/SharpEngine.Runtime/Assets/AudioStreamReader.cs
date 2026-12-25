using System.Buffers.Binary;
using NVorbis;

namespace SharpEngine.Assets;

/// <summary>Chunked, seekable decoded float32 PCM audio stream normalized to [-1, 1].</summary>
public interface IAudioStreamSource : IDisposable
{
    int SampleRate
    {
        get;
    }

    int Channels
    {
        get;
    }

    long TotalFrames
    {
        get;
    }

    long FramePosition
    {
        get;
    }

    /// <summary>Reads up to InterleavedBuffer.Length / Channels frames into InterleavedBuffer and returns the number of frames read (0 at EOF).</summary>
    int ReadFrames(Span<float> InterleavedBuffer);

    /// <summary>Rewinds the audio stream to frame 0 for gapless looping.</summary>
    void Reset();
}

/// <summary>Bounded-memory chunked Ogg Vorbis stream source backed by NVorbis.</summary>
public sealed class OggAudioStreamSource : IAudioStreamSource
{
    private readonly VorbisReader Reader;
    private readonly int CachedSampleRate;
    private readonly int CachedChannels;
    private readonly long CachedTotalFrames;
    private long CurrentFramePosition;
    private bool Disposed;

    public OggAudioStreamSource(string FilePath)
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
        if (Info.Length <= 0 || Info.Length > AudioOggDecoder.MaximumFileBytes)
        {
            throw new InvalidDataException("Audio OGG file size must be between 1 byte and 128 MiB");
        }

        var FileStream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Reader = AudioOggDecoder.OpenValidatedReader(FileStream, CloseOnDispose: true);
        CachedSampleRate = Reader.SampleRate;
        CachedChannels = Reader.Channels;
        CachedTotalFrames = Reader.TotalSamples;
    }

    public OggAudioStreamSource(Stream SourceStream, bool LeaveOpen = false)
    {
        Reader = AudioOggDecoder.OpenValidatedReader(SourceStream, CloseOnDispose: !LeaveOpen);
        CachedSampleRate = Reader.SampleRate;
        CachedChannels = Reader.Channels;
        CachedTotalFrames = Reader.TotalSamples;
    }

    public OggAudioStreamSource(byte[] OggBytes)
    {
        ArgumentNullException.ThrowIfNull(OggBytes);
        if (OggBytes.Length < 4 || OggBytes.Length > AudioOggDecoder.MaximumFileBytes)
        {
            throw new InvalidDataException("OGG data is truncated or exceeds maximum allowed size");
        }
        var Memory = new MemoryStream(OggBytes, writable: false);
        Reader = AudioOggDecoder.OpenValidatedReader(Memory, CloseOnDispose: true);
        CachedSampleRate = Reader.SampleRate;
        CachedChannels = Reader.Channels;
        CachedTotalFrames = Reader.TotalSamples;
    }

    public int SampleRate
    {
        get
        {
            return CachedSampleRate;
        }
    }

    public int Channels
    {
        get
        {
            return CachedChannels;
        }
    }

    public long TotalFrames
    {
        get
        {
            return CachedTotalFrames;
        }
    }

    public long FramePosition
    {
        get
        {
            return CurrentFramePosition;
        }
    }

    public int ReadFrames(Span<float> InterleavedBuffer)
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(OggAudioStreamSource));
        }

        var MaxFrames = InterleavedBuffer.Length / CachedChannels;
        if (MaxFrames <= 0)
        {
            return 0;
        }

        var TargetSlice = InterleavedBuffer.Slice(0, MaxFrames * CachedChannels);
        int SamplesRead;
        try
        {
            SamplesRead = Reader.ReadSamples(TargetSlice);
        }
        catch (Exception Error) when (Error is InvalidDataException or EndOfStreamException or
            ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"Corrupt OGG Vorbis audio stream: {Error.Message}", Error);
        }

        if (SamplesRead <= 0)
        {
            return 0;
        }

        var FramesRead = SamplesRead / CachedChannels;
        if (FramesRead <= 0)
        {
            return 0;
        }

        AudioOggDecoder.SanitizeSamples(TargetSlice.Slice(0, FramesRead * CachedChannels));
        CurrentFramePosition += FramesRead;
        return FramesRead;
    }

    public void Reset()
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(OggAudioStreamSource));
        }
        try
        {
            Reader.SeekTo(0, SeekOrigin.Begin);
        }
        catch (Exception Error) when (Error is InvalidDataException or EndOfStreamException or
            ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"Failed to rewind OGG Vorbis stream: {Error.Message}", Error);
        }
        CurrentFramePosition = 0;
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }
        Disposed = true;
        Reader.Dispose();
    }
}

/// <summary>Bounded-memory chunked RIFF/WAVE stream source supporting PCM (8/16/24/32-bit), IEEE float (32-bit), and WAVE_FORMAT_EXTENSIBLE.</summary>
public sealed class WavAudioStreamSource : IAudioStreamSource
{
    private const uint RiffChunkId = 0x46464952u;
    private const uint WaveFormatId = 0x45564157u;
    private const uint FmtChunkId = 0x20746D66u;
    private const uint DataChunkId = 0x61746164u;

    private const ushort FormatTagPcm = 1;
    private const ushort FormatTagIeeeFloat = 3;
    private const ushort FormatTagExtensible = 0xFFFE;
    private const int MaxByteChunkFrames = 4096;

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

    private readonly Stream SourceStream;
    private readonly bool LeaveOpen;
    private readonly ushort EffectiveFormat;
    private readonly int CachedSampleRate;
    private readonly int CachedChannels;
    private readonly int CachedBitsPerSample;
    private readonly int BlockAlign;
    private readonly long DataStartOffset;
    private readonly long CachedTotalFrames;
    private byte[] ReadByteBuffer = [];
    private long CurrentFramePosition;
    private bool Disposed;

    public WavAudioStreamSource(string FilePath)
        : this(OpenFileStream(FilePath), LeaveOpen: false)
    {
    }

    public WavAudioStreamSource(byte[] WavBytes)
        : this(OpenMemoryStream(WavBytes), LeaveOpen: false)
    {
    }

    public WavAudioStreamSource(Stream SourceStream, bool LeaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(SourceStream);
        this.SourceStream = SourceStream;
        this.LeaveOpen = LeaveOpen;

        try
        {
            if (!SourceStream.CanRead || !SourceStream.CanSeek)
            {
                throw new InvalidDataException("WAV audio stream must be readable and seekable");
            }
            var StreamLength = SourceStream.Length;
            if (StreamLength < 12 || StreamLength > AudioWavDecoder.MaximumFileBytes)
            {
                throw new InvalidDataException("WAV data is truncated or exceeds maximum allowed size");
            }

            SourceStream.Position = 0;
            var Header = new byte[12];
            ReadExactOrThrow(SourceStream, Header, "Invalid or truncated RIFF WAVE header");
            var RiffId = BinaryPrimitives.ReadUInt32LittleEndian(Header.AsSpan(0, 4));
            var RiffSize = BinaryPrimitives.ReadUInt32LittleEndian(Header.AsSpan(4, 4));
            var WaveId = BinaryPrimitives.ReadUInt32LittleEndian(Header.AsSpan(8, 4));
            var RiffEnd = 8L + RiffSize;

            if (RiffId != RiffChunkId || WaveId != WaveFormatId || RiffSize < 4 || RiffEnd > StreamLength)
            {
                throw new InvalidDataException("Invalid or truncated RIFF WAVE header");
            }

            var HasFmt = false;
            var HasData = false;
            ushort ParsedFormat = 0;
            ushort ParsedChannels = 0;
            uint ParsedSampleRate = 0;
            ushort ParsedBlockAlign = 0;
            ushort ParsedBitsPerSample = 0;
            long ParsedDataOffset = 0;
            long ParsedDataSize = 0;

            var ChunkHeader = new byte[8];
            var Offset = 12L;
            while (Offset + 8L <= RiffEnd)
            {
                SourceStream.Position = Offset;
                ReadExactOrThrow(SourceStream, ChunkHeader, "WAV chunk header is truncated");
                var ChunkId = BinaryPrimitives.ReadUInt32LittleEndian(ChunkHeader.AsSpan(0, 4));
                var ChunkSize = BinaryPrimitives.ReadUInt32LittleEndian(ChunkHeader.AsSpan(4, 4));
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
                    var FmtLength = (int)Math.Min(ChunkSize, 64u);
                    var FmtBytes = new byte[FmtLength];
                    ReadExactOrThrow(SourceStream, FmtBytes, "WAV fmt chunk is truncated");
                    var Fmt = FmtBytes.AsSpan();
                    var FormatTag = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(0, 2));
                    ParsedChannels = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(2, 2));
                    ParsedSampleRate = BinaryPrimitives.ReadUInt32LittleEndian(Fmt.Slice(4, 4));
                    ParsedBlockAlign = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(12, 2));
                    ParsedBitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(Fmt.Slice(14, 2));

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
                        if (ValidBitsPerSample > ParsedBitsPerSample)
                        {
                            throw new InvalidDataException("WAVE_FORMAT_EXTENSIBLE validBitsPerSample exceeds bitsPerSample");
                        }
                        var SubFormat = Fmt.Slice(24, 16);
                        if (SubFormat.SequenceEqual(SubFormatPcm))
                        {
                            ParsedFormat = FormatTagPcm;
                        }
                        else if (SubFormat.SequenceEqual(SubFormatIeeeFloat))
                        {
                            ParsedFormat = FormatTagIeeeFloat;
                        }
                        else
                        {
                            throw new InvalidDataException("Unsupported WAVE_FORMAT_EXTENSIBLE subformat GUID");
                        }
                    }
                    else if (FormatTag == FormatTagPcm || FormatTag == FormatTagIeeeFloat)
                    {
                        ParsedFormat = FormatTag;
                    }
                    else
                    {
                        throw new InvalidDataException($"Unsupported WAV audio format tag {FormatTag}");
                    }

                    HasFmt = true;
                }
                else if (ChunkId == DataChunkId && !HasData)
                {
                    ParsedDataOffset = ChunkStart;
                    ParsedDataSize = ChunkSize;
                    HasData = true;
                }

                Offset = ChunkEnd + (ChunkSize & 1L);
            }

            if (!HasFmt || !HasData)
            {
                throw new InvalidDataException("WAV file requires both fmt and data chunks");
            }
            if (ParsedChannels != 1 && ParsedChannels != 2)
            {
                throw new InvalidDataException($"Unsupported WAV channel count {ParsedChannels} (only mono and stereo are supported)");
            }
            if (ParsedSampleRate < AudioWavDecoder.MinimumSampleRate || ParsedSampleRate > AudioWavDecoder.MaximumSampleRate)
            {
                throw new InvalidDataException(
                    $"Unsupported WAV sample rate {ParsedSampleRate} Hz (must be within [{AudioWavDecoder.MinimumSampleRate}, {AudioWavDecoder.MaximumSampleRate}])");
            }

            if (ParsedFormat == FormatTagPcm)
            {
                if (ParsedBitsPerSample != 8 && ParsedBitsPerSample != 16 && ParsedBitsPerSample != 24 && ParsedBitsPerSample != 32)
                {
                    throw new InvalidDataException($"Unsupported PCM bits per sample {ParsedBitsPerSample}");
                }
            }
            else if (ParsedFormat == FormatTagIeeeFloat)
            {
                if (ParsedBitsPerSample != 32)
                {
                    throw new InvalidDataException($"Unsupported IEEE Float bits per sample {ParsedBitsPerSample}");
                }
            }
            else
            {
                throw new InvalidDataException("Unsupported WAV format");
            }

            var BytesPerSample = ParsedBitsPerSample / 8;
            var ExpectedBlockAlign = ParsedChannels * BytesPerSample;
            if (ParsedBlockAlign != ExpectedBlockAlign || ParsedBlockAlign == 0)
            {
                throw new InvalidDataException($"Invalid WAV block align {ParsedBlockAlign} (expected {ExpectedBlockAlign})");
            }
            if (ParsedDataSize % ParsedBlockAlign != 0)
            {
                throw new InvalidDataException("WAV data chunk length is not aligned to whole audio frames");
            }

            EffectiveFormat = ParsedFormat;
            CachedSampleRate = (int)ParsedSampleRate;
            CachedChannels = ParsedChannels;
            CachedBitsPerSample = ParsedBitsPerSample;
            BlockAlign = ParsedBlockAlign;
            DataStartOffset = ParsedDataOffset;
            CachedTotalFrames = ParsedDataSize / ParsedBlockAlign;
            SourceStream.Position = DataStartOffset;
        }
        catch
        {
            if (!LeaveOpen)
            {
                SourceStream.Dispose();
            }
            throw;
        }
    }

    public int SampleRate
    {
        get
        {
            return CachedSampleRate;
        }
    }

    public int Channels
    {
        get
        {
            return CachedChannels;
        }
    }

    public int BitsPerSample
    {
        get
        {
            return CachedBitsPerSample;
        }
    }

    public long TotalFrames
    {
        get
        {
            return CachedTotalFrames;
        }
    }

    public long FramePosition
    {
        get
        {
            return CurrentFramePosition;
        }
    }

    public int ReadFrames(Span<float> InterleavedBuffer)
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(WavAudioStreamSource));
        }

        var RequestedFrames = InterleavedBuffer.Length / CachedChannels;
        if (RequestedFrames <= 0 || CurrentFramePosition >= CachedTotalFrames)
        {
            return 0;
        }

        var RemainingFrames = CachedTotalFrames - CurrentFramePosition;
        var TotalToRead = (int)Math.Min(RequestedFrames, RemainingFrames);
        var FramesProduced = 0;

        while (FramesProduced < TotalToRead)
        {
            var BatchFrames = Math.Min(TotalToRead - FramesProduced, MaxByteChunkFrames);
            var BatchBytes = BatchFrames * BlockAlign;
            EnsureReadByteBuffer(BatchBytes);

            var BytesRead = 0;
            while (BytesRead < BatchBytes)
            {
                var Read = SourceStream.Read(ReadByteBuffer, BytesRead, BatchBytes - BytesRead);
                if (Read <= 0)
                {
                    break;
                }
                BytesRead += Read;
            }

            var ActualBatchFrames = BytesRead / BlockAlign;
            if (ActualBatchFrames <= 0)
            {
                break;
            }

            var SampleCount = ActualBatchFrames * CachedChannels;
            var SourceSpan = ReadByteBuffer.AsSpan(0, ActualBatchFrames * BlockAlign);
            var DestSpan = InterleavedBuffer.Slice(FramesProduced * CachedChannels, SampleCount);
            DecodeBatch(SourceSpan, DestSpan, SampleCount);

            FramesProduced += ActualBatchFrames;
            CurrentFramePosition += ActualBatchFrames;

            if (ActualBatchFrames < BatchFrames)
            {
                break;
            }
        }

        return FramesProduced;
    }

    public void Reset()
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(WavAudioStreamSource));
        }
        SourceStream.Position = DataStartOffset;
        CurrentFramePosition = 0;
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }
        Disposed = true;
        if (!LeaveOpen)
        {
            SourceStream.Dispose();
        }
    }

    private void DecodeBatch(ReadOnlySpan<byte> DataSpan, Span<float> Destination, int SampleCount)
    {
        if (EffectiveFormat == FormatTagIeeeFloat)
        {
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var RawValue = BinaryPrimitives.ReadSingleLittleEndian(DataSpan.Slice(Index * 4, 4));
                if (!float.IsFinite(RawValue))
                {
                    Destination[Index] = 0.0f;
                }
                else
                {
                    Destination[Index] = Math.Clamp(RawValue, -1.0f, 1.0f);
                }
            }
        }
        else if (CachedBitsPerSample == 8)
        {
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var Normalized = (DataSpan[Index] - 128) / 128.0f;
                Destination[Index] = Math.Clamp(Normalized, -1.0f, 1.0f);
            }
        }
        else if (CachedBitsPerSample == 16)
        {
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var RawValue = BinaryPrimitives.ReadInt16LittleEndian(DataSpan.Slice(Index * 2, 2));
                Destination[Index] = Math.Clamp(RawValue / 32768.0f, -1.0f, 1.0f);
            }
        }
        else if (CachedBitsPerSample == 24)
        {
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var ByteOffset = Index * 3;
                var RawValue = DataSpan[ByteOffset] | (DataSpan[ByteOffset + 1] << 8) | (DataSpan[ByteOffset + 2] << 16);
                if ((RawValue & 0x800000) != 0)
                {
                    RawValue |= unchecked((int)0xFF000000);
                }
                Destination[Index] = Math.Clamp(RawValue / 8388608.0f, -1.0f, 1.0f);
            }
        }
        else
        {
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var RawValue = BinaryPrimitives.ReadInt32LittleEndian(DataSpan.Slice(Index * 4, 4));
                Destination[Index] = (float)Math.Clamp(RawValue / 2147483648.0, -1.0, 1.0);
            }
        }
    }

    private void EnsureReadByteBuffer(int RequiredBytes)
    {
        if (ReadByteBuffer.Length < RequiredBytes)
        {
            ReadByteBuffer = new byte[RequiredBytes];
        }
    }

    private static Stream OpenFileStream(string FilePath)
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
        if (Info.Length <= 0 || Info.Length > AudioWavDecoder.MaximumFileBytes)
        {
            throw new InvalidDataException("Audio WAV file size must be between 1 byte and 128 MiB");
        }
        return new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static Stream OpenMemoryStream(byte[] WavBytes)
    {
        ArgumentNullException.ThrowIfNull(WavBytes);
        if (WavBytes.Length < 12 || WavBytes.Length > AudioWavDecoder.MaximumFileBytes)
        {
            throw new InvalidDataException("WAV data is truncated or exceeds maximum allowed size");
        }
        return new MemoryStream(WavBytes, writable: false);
    }

    private static void ReadExactOrThrow(Stream Source, byte[] Buffer, string ErrorMessage)
    {
        var TotalRead = 0;
        while (TotalRead < Buffer.Length)
        {
            var Read = Source.Read(Buffer, TotalRead, Buffer.Length - TotalRead);
            if (Read <= 0)
            {
                throw new InvalidDataException(ErrorMessage);
            }
            TotalRead += Read;
        }
    }
}

/// <summary>Magic-byte and extension dispatcher across supported SharpEngine audio formats (.wav, .ogg).</summary>
public static class AudioFormatDecoder
{
    public static bool HasWavMagic(ReadOnlySpan<byte> Bytes)
    {
        return Bytes.Length >= 4 &&
            Bytes[0] == (byte)'R' &&
            Bytes[1] == (byte)'I' &&
            Bytes[2] == (byte)'F' &&
            Bytes[3] == (byte)'F';
    }

    public static bool HasOggMagic(ReadOnlySpan<byte> Bytes)
    {
        return AudioOggDecoder.HasOggMagic(Bytes);
    }

    public static DecodedAudioData DecodeFile(string FilePath)
    {
        ValidateAudioFile(FilePath);
        var Format = DetectFileFormat(FilePath);
        if (Format == DetectedFormat.Ogg)
        {
            return AudioOggDecoder.DecodeFile(FilePath);
        }
        if (Format == DetectedFormat.Wav)
        {
            return AudioWavDecoder.DecodeFile(FilePath);
        }
        throw new InvalidDataException($"Unsupported audio format for file '{Path.GetFileName(FilePath)}'");
    }

    public static DecodedAudioData DecodeBytes(ReadOnlySpan<byte> Bytes, string? HintExtension = null)
    {
        var Format = DetectBytesFormat(Bytes, HintExtension);
        if (Format == DetectedFormat.Ogg)
        {
            return AudioOggDecoder.DecodeBytes(Bytes);
        }
        if (Format == DetectedFormat.Wav)
        {
            return AudioWavDecoder.DecodeBytes(Bytes);
        }
        throw new InvalidDataException("Unsupported or unrecognized audio data format");
    }

    public static IAudioStreamSource OpenStreamFile(string FilePath)
    {
        ValidateAudioFile(FilePath);
        var Format = DetectFileFormat(FilePath);
        if (Format == DetectedFormat.Ogg)
        {
            return new OggAudioStreamSource(FilePath);
        }
        if (Format == DetectedFormat.Wav)
        {
            return new WavAudioStreamSource(FilePath);
        }
        throw new InvalidDataException($"Unsupported audio format for file '{Path.GetFileName(FilePath)}'");
    }

    public static IAudioStreamSource OpenStreamBytes(byte[] Bytes, string? HintExtension = null)
    {
        ArgumentNullException.ThrowIfNull(Bytes);
        var Format = DetectBytesFormat(Bytes, HintExtension);
        if (Format == DetectedFormat.Ogg)
        {
            return new OggAudioStreamSource(Bytes);
        }
        if (Format == DetectedFormat.Wav)
        {
            return new WavAudioStreamSource(Bytes);
        }
        throw new InvalidDataException("Unsupported or unrecognized audio data format");
    }

    public static AudioProbeInfo ProbeFile(string FilePath)
    {
        ValidateAudioFile(FilePath);
        var Format = DetectFileFormat(FilePath);
        if (Format == DetectedFormat.Ogg)
        {
            return AudioOggDecoder.ProbeFile(FilePath);
        }
        if (Format == DetectedFormat.Wav)
        {
            using var WavStream = new WavAudioStreamSource(FilePath);
            var Duration = WavStream.TotalFrames > 0
                ? (double)WavStream.TotalFrames / WavStream.SampleRate
                : 0.0;
            return new AudioProbeInfo(
                WavStream.SampleRate,
                WavStream.Channels,
                WavStream.BitsPerSample,
                WavStream.TotalFrames,
                Duration);
        }
        throw new InvalidDataException($"Unsupported audio format for file '{Path.GetFileName(FilePath)}'");
    }

    private enum DetectedFormat
    {
        Unknown = 0,
        Wav = 1,
        Ogg = 2,
    }

    private static void ValidateAudioFile(string FilePath)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            throw new ArgumentException("Audio file path is required", nameof(FilePath));
        }
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException("Audio file was not found", FilePath);
        }
        var Info = new FileInfo(FilePath);
        if (Info.Length <= 0 || Info.Length > AudioWavDecoder.MaximumFileBytes)
        {
            throw new InvalidDataException("Audio file size must be between 1 byte and 128 MiB");
        }
    }

    private static DetectedFormat DetectFileFormat(string FilePath)
    {
        var Magic = new byte[4];
        var BytesRead = 0;
        using (var Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            while (BytesRead < Magic.Length)
            {
                var Read = Stream.Read(Magic, BytesRead, Magic.Length - BytesRead);
                if (Read <= 0)
                {
                    break;
                }
                BytesRead += Read;
            }
        }

        return DetectBytesFormat(Magic.AsSpan(0, BytesRead), Path.GetExtension(FilePath));
    }

    private static DetectedFormat DetectBytesFormat(ReadOnlySpan<byte> Bytes, string? HintExtension)
    {
        if (HasOggMagic(Bytes))
        {
            return DetectedFormat.Ogg;
        }
        if (HasWavMagic(Bytes))
        {
            return DetectedFormat.Wav;
        }
        if (!string.IsNullOrWhiteSpace(HintExtension))
        {
            var Extension = HintExtension.StartsWith('.')
                ? HintExtension
                : Path.GetExtension(HintExtension);
            if (string.Equals(Extension, ".ogg", StringComparison.OrdinalIgnoreCase))
            {
                return DetectedFormat.Ogg;
            }
            if (string.Equals(Extension, ".wav", StringComparison.OrdinalIgnoreCase))
            {
                return DetectedFormat.Wav;
            }
        }
        return DetectedFormat.Unknown;
    }
}
