using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.AudioValidation;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.Subsystems;
using SharpEngine.World;

var EngineRoot = FindEngineRoot(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var Assertions = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException(Message);
    }
    Assertions++;
}

void CheckNear(float Actual, float Expected, float Tolerance, string Message)
{
    if (!float.IsFinite(Actual) || MathF.Abs(Actual - Expected) > Tolerance)
    {
        throw new InvalidOperationException($"{Message} (expected {Expected}, got {Actual}, tolerance {Tolerance})");
    }
    Assertions++;
}

void CheckThrows<TException>(Action ActionToRun, string Message) where TException : Exception
{
    try
    {
        ActionToRun();
    }
    catch (TException)
    {
        Assertions++;
        return;
    }
    throw new InvalidOperationException($"{Message} (expected {typeof(TException).Name})");
}

var ValidationRoot = Path.Combine(EngineRoot, "Saved", "Validation", "AudioValidation", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(ValidationRoot);

try
{
    RunWavDecoderTests();
    RunOggDecoderAndStreamTests(ValidationRoot);
    RunAudioClipAssetTests(EngineRoot, ValidationRoot);
    RunSoftwareMixerTests();
    RunBusAndVoiceLifecycleTests();
    RunStreamingAudioRuntimeTests(EngineRoot, ValidationRoot);
    RunComponentAndWorldTests(EngineRoot, ValidationRoot);
    RunEditorPieAndPreviewTests(EngineRoot, ValidationRoot);
    RunCookOggTests(EngineRoot, ValidationRoot);

    Console.WriteLine($"PASS: {Assertions} audio runtime, OGG streaming, asset, mixer, component, PIE, and Cook assertions");
}
finally
{
    TryDeleteDirectory(ValidationRoot);
}

void RunWavDecoderTests()
{
    // 1. PCM 8-bit unsigned (mono & stereo)
    var Pcm8Mono = BuildWavBytes(1, 1, 48000, 8, [128, 255, 0, 192]);
    var Decoded8Mono = AudioWavDecoder.DecodeBytes(Pcm8Mono);
    Check(Decoded8Mono.SampleRate == 48000 && Decoded8Mono.Channels == 1 && Decoded8Mono.BitsPerSample == 8,
        "PCM 8-bit mono metadata must match");
    Check(Decoded8Mono.FrameCount == 4 && Decoded8Mono.Samples.Length == 4, "PCM 8-bit mono frame count must match");
    CheckNear(Decoded8Mono.Samples[0], 0.0f, 0.01f, "PCM 8-bit silence (128) must decode near 0");
    CheckNear(Decoded8Mono.Samples[1], 127.0f / 128.0f, 0.01f, "PCM 8-bit max (255) must decode near +1");
    CheckNear(Decoded8Mono.Samples[2], -1.0f, 0.01f, "PCM 8-bit min (0) must decode to -1");

    var Pcm8Stereo = BuildWavBytes(1, 2, 44100, 8, [255, 0, 128, 192]);
    var Decoded8Stereo = AudioWavDecoder.DecodeBytes(Pcm8Stereo);
    Check(Decoded8Stereo.Channels == 2 && Decoded8Stereo.FrameCount == 2, "PCM 8-bit stereo must decode 2 frames");
    Check(Decoded8Stereo.Samples[0] > 0.9f && Decoded8Stereo.Samples[1] < -0.9f, "PCM 8-bit stereo L/R polarity must match");

    // 2. PCM 16-bit signed LE (mono & stereo) + unknown odd-size chunk skipping
    var Pcm16Data = new byte[4 * 2];
    BinaryPrimitives.WriteInt16LittleEndian(Pcm16Data.AsSpan(0, 2), 0);
    BinaryPrimitives.WriteInt16LittleEndian(Pcm16Data.AsSpan(2, 2), 16384);
    BinaryPrimitives.WriteInt16LittleEndian(Pcm16Data.AsSpan(4, 2), -16384);
    BinaryPrimitives.WriteInt16LittleEndian(Pcm16Data.AsSpan(6, 2), 32767);
    var Pcm16Wav = BuildWavBytes(1, 2, 48000, 16, Pcm16Data, IncludeOddUnknownChunk: true);
    var Decoded16 = AudioWavDecoder.DecodeBytes(Pcm16Wav);
    Check(Decoded16.Channels == 2 && Decoded16.BitsPerSample == 16 && Decoded16.FrameCount == 2,
        "PCM 16-bit stereo with odd-size unknown chunk must decode cleanly");
    CheckNear(Decoded16.Samples[0], 0.0f, 1e-4f, "PCM 16-bit sample 0");
    CheckNear(Decoded16.Samples[1], 0.5f, 1e-3f, "PCM 16-bit sample 1");
    CheckNear(Decoded16.Samples[2], -0.5f, 1e-3f, "PCM 16-bit sample 2");
    CheckNear(Decoded16.Samples[3], 32767.0f / 32768.0f, 1e-3f, "PCM 16-bit sample 3");

    // 3. PCM 24-bit signed LE
    var Pcm24Data = new byte[3 * 3];
    WriteInt24Le(Pcm24Data.AsSpan(0, 3), 0);
    WriteInt24Le(Pcm24Data.AsSpan(3, 3), 4194304);  // +0.5
    WriteInt24Le(Pcm24Data.AsSpan(6, 3), -4194304); // -0.5
    var Decoded24 = AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 1, 48000, 24, Pcm24Data));
    Check(Decoded24.BitsPerSample == 24 && Decoded24.FrameCount == 3, "PCM 24-bit mono must decode");
    CheckNear(Decoded24.Samples[0], 0.0f, 1e-5f, "PCM 24-bit sample 0");
    CheckNear(Decoded24.Samples[1], 0.5f, 1e-4f, "PCM 24-bit sample 1");
    CheckNear(Decoded24.Samples[2], -0.5f, 1e-4f, "PCM 24-bit sample 2");

    // 4. PCM 32-bit signed LE
    var Pcm32Data = new byte[2 * 4];
    BinaryPrimitives.WriteInt32LittleEndian(Pcm32Data.AsSpan(0, 4), 1073741824);  // +0.5
    BinaryPrimitives.WriteInt32LittleEndian(Pcm32Data.AsSpan(4, 4), -1073741824); // -0.5
    var Decoded32 = AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 1, 48000, 32, Pcm32Data));
    Check(Decoded32.BitsPerSample == 32 && Decoded32.FrameCount == 2, "PCM 32-bit mono must decode");
    CheckNear(Decoded32.Samples[0], 0.5f, 1e-4f, "PCM 32-bit sample 0");
    CheckNear(Decoded32.Samples[1], -0.5f, 1e-4f, "PCM 32-bit sample 1");

    // 5. IEEE Float 32-bit LE (including NaN, Infinity, out-of-range clamp)
    var FloatData = new byte[5 * 4];
    BinaryPrimitives.WriteSingleLittleEndian(FloatData.AsSpan(0, 4), 0.25f);
    BinaryPrimitives.WriteSingleLittleEndian(FloatData.AsSpan(4, 4), -0.75f);
    BinaryPrimitives.WriteSingleLittleEndian(FloatData.AsSpan(8, 4), float.NaN);
    BinaryPrimitives.WriteSingleLittleEndian(FloatData.AsSpan(12, 4), float.PositiveInfinity);
    BinaryPrimitives.WriteSingleLittleEndian(FloatData.AsSpan(16, 4), 2.5f);
    var DecodedFloat = AudioWavDecoder.DecodeBytes(BuildWavBytes(3, 1, 48000, 32, FloatData));
    Check(DecodedFloat.FrameCount == 5, "IEEE Float 32-bit mono must decode");
    CheckNear(DecodedFloat.Samples[0], 0.25f, 1e-5f, "Float sample 0");
    CheckNear(DecodedFloat.Samples[1], -0.75f, 1e-5f, "Float sample 1");
    CheckNear(DecodedFloat.Samples[2], 0.0f, 1e-5f, "NaN float sample must sanitize to 0");
    CheckNear(DecodedFloat.Samples[3], 0.0f, 1e-5f, "Infinity float sample must sanitize to 0");
    CheckNear(DecodedFloat.Samples[4], 1.0f, 1e-5f, "Out-of-range float sample must clamp to +1");

    // 6. WAVE_FORMAT_EXTENSIBLE (PCM & IEEE Float subformat GUIDs)
    var PcmSubformat = new Guid(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    var FloatSubformat = new Guid(0x00000003, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    var ExtPcmWav = BuildWavBytes(0xFFFE, 2, 48000, 16, Pcm16Data, ExtensibleSubformat: PcmSubformat);
    var DecodedExtPcm = AudioWavDecoder.DecodeBytes(ExtPcmWav);
    Check(DecodedExtPcm.Channels == 2 && DecodedExtPcm.FrameCount == 2, "WAVE_FORMAT_EXTENSIBLE PCM must decode");
    CheckNear(DecodedExtPcm.Samples[1], 0.5f, 1e-3f, "WAVE_FORMAT_EXTENSIBLE PCM sample must match");

    var ExtFloatWav = BuildWavBytes(0xFFFE, 1, 48000, 32, FloatData, ExtensibleSubformat: FloatSubformat);
    var DecodedExtFloat = AudioWavDecoder.DecodeBytes(ExtFloatWav);
    Check(DecodedExtFloat.FrameCount == 5, "WAVE_FORMAT_EXTENSIBLE IEEE Float must decode");
    CheckNear(DecodedExtFloat.Samples[0], 0.25f, 1e-5f, "WAVE_FORMAT_EXTENSIBLE Float sample must match");

    // 7. Waveform peaks
    var Peaks = DecodedFloat.ComputeWaveformPeaks(8);
    Check(Peaks.Length == 8 && Peaks.Max() >= 0.99, "ComputeWaveformPeaks must return requested bin count with valid peak");

    // 8. Corrupt / truncated / invalid-channel / invalid sample rate rejection
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes([]), "Empty WAV must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes("NOT_RIFF_WAV"u8), "Non-RIFF data must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(Pcm16Wav.AsSpan(0, 20)), "Truncated WAV must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 0, 48000, 16, new byte[4])), "0-channel WAV must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 6, 48000, 16, new byte[24])), "6-channel WAV must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 1, 1000, 16, new byte[4])), "SampleRate < 8000 must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(BuildWavBytes(1, 1, 384000, 16, new byte[4])), "SampleRate > 192000 must fail");
    CheckThrows<InvalidDataException>(() => AudioWavDecoder.DecodeBytes(BuildWavBytes(99, 1, 48000, 16, new byte[4])), "Unsupported format tag must fail");
}

void RunAudioClipAssetTests(string Root, string TempRoot)
{
    var AssetProject = Path.Combine(TempRoot, "AssetProject");
    Directory.CreateDirectory(Path.Combine(AssetProject, "Content", "Audio"));
    Directory.CreateDirectory(Path.Combine(AssetProject, "Content", "Assets"));

    var WavBytes = CreateToneWavBytes(48000, 256, 440.0);
    var WavPath = Path.Combine(AssetProject, "Content", "Audio", "Beep.wav");
    File.WriteAllBytes(WavPath, WavBytes);
    var WavSha256 = Convert.ToHexString(SHA256.HashData(WavBytes));

    var LegacyWavPath = Path.Combine(AssetProject, "Content", "Audio", "Legacy.wav");
    File.WriteAllBytes(LegacyWavPath, WavBytes);

    var OggBytes = OggFixture.CreateBgm48kStereoBytes();
    var OggPath = Path.Combine(AssetProject, "Content", "Audio", "Bgm.ogg");
    File.WriteAllBytes(OggPath, OggBytes);
    var OggSha256 = Convert.ToHexString(SHA256.HashData(OggBytes));
    var LegacyOggPath = Path.Combine(AssetProject, "Content", "Audio", "LegacyBgm.ogg");
    File.WriteAllBytes(LegacyOggPath, OggBytes);

    Check(AudioClipAsset.IsSupportedAudioExtension(".wav") &&
        AudioClipAsset.IsSupportedAudioExtension(".ogg") &&
        AudioClipAsset.IsSupportedAudioExtension("Audio/Bgm.OGG") &&
        !AudioClipAsset.IsSupportedAudioExtension(".mp3"),
        "IsSupportedAudioExtension must accept .wav and .ogg and reject unsupported formats");

    // 1. Round-trip parse/serialize (.saudio v1) for WAV and OGG
    var Original = new AudioClipAsset(
        "project://audio/beep",
        "Beep",
        "Audio/Beep.wav",
        AudioBus.Ui,
        0.65f,
        true,
        AudioLoadMode.Stream,
        WavSha256.ToLowerInvariant());
    Check(string.Equals(Original.SourceSha256, WavSha256, StringComparison.Ordinal),
        "SourceSha256 must normalize to uppercase");
    var Serialized = Original.Serialize();
    var Parsed = AudioClipAsset.Parse(Serialized, "Beep.saudio");
    Check(Parsed.AssetId == Original.AssetId &&
        Parsed.Name == Original.Name &&
        Parsed.SourcePath == Original.SourcePath &&
        Parsed.DefaultBus == AudioBus.Ui &&
        MathF.Abs(Parsed.DefaultVolume - 0.65f) < 1e-5f &&
        Parsed.DefaultLoop &&
        Parsed.LoadMode == AudioLoadMode.Stream &&
        Parsed.SourceSha256 == WavSha256 &&
        !Parsed.IsLegacyRawAudio,
        ".saudio schema v1 must round-trip all fields cleanly");

    var OggAsset = new AudioClipAsset(
        "project://audio/bgm-ogg",
        "Bgm Ogg",
        "Audio/Bgm.ogg",
        AudioBus.Music,
        0.8f,
        true,
        AudioLoadMode.Stream,
        OggSha256);
    var ParsedOgg = AudioClipAsset.Parse(OggAsset.Serialize(), "Bgm.saudio");
    Check(ParsedOgg.SourcePath == "Audio/Bgm.ogg" &&
        ParsedOgg.LoadMode == AudioLoadMode.Stream &&
        ParsedOgg.SourceSha256 == OggSha256,
        ".saudio schema v1 must accept .ogg sourcePath with Stream loadMode");

    // 2. Strict unknown/duplicate/bad schema rejection
    CheckThrows<InvalidDataException>(() => AudioClipAsset.Parse(
        """{"schemaVersion":2,"kind":"audio","assetId":"project://audio/a","name":"A","sourcePath":"Audio/Beep.wav"}"""),
        "Unsupported schemaVersion must be rejected");
    CheckThrows<InvalidDataException>(() => AudioClipAsset.Parse(
        """{"schemaVersion":1,"kind":"audio","assetId":"project://audio/a","name":"A","sourcePath":"Audio/Beep.wav","extra":1}"""),
        "Unknown JSON field must be rejected");
    CheckThrows<InvalidDataException>(() => AudioClipAsset.Parse(
        """{"schemaVersion":1,"kind":"audio","assetId":"project://audio/a","name":"A","name":"B","sourcePath":"Audio/Beep.wav"}"""),
        "Duplicate JSON key must be rejected");
    CheckThrows<InvalidDataException>(() => AudioClipAsset.Parse(
        """{"schemaVersion":1,"kind":"audio","assetId":"project://audio/a","name":"A","sourcePath":"Audio/Beep.mp3"}"""),
        "Unsupported .mp3 sourcePath must be rejected");

    // 3. Registry load: .saudio (WAV & OGG) + SHA256 verify + SHA256 mismatch + legacy raw .wav/.ogg
    var BadShaAudio = new AudioClipAsset(
        "project://audio/bad-sha",
        "BadSha",
        "Audio/Beep.wav",
        SourceSha256: new string('A', 64));
    File.WriteAllText(Path.Combine(AssetProject, "Content", "Audio", "Beep.saudio"), Serialized);
    File.WriteAllText(Path.Combine(AssetProject, "Content", "Audio", "BadSha.saudio"), BadShaAudio.Serialize());
    File.WriteAllText(Path.Combine(AssetProject, "Content", "Audio", "Bgm.saudio"), OggAsset.Serialize());
    File.WriteAllText(Path.Combine(AssetProject, "Content", "Assets", "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            { "id": "audio/beep", "type": "Audio", "name": "Beep", "path": "Audio/Beep.saudio" },
            { "id": "audio/bad-sha", "type": "Audio", "name": "BadSha", "path": "Audio/BadSha.saudio" },
            { "id": "audio/legacy", "type": "Audio", "name": "Legacy", "path": "Audio/Legacy.wav" },
            { "id": "audio/bgm-ogg", "type": "Audio", "name": "Bgm Ogg", "path": "Audio/Bgm.saudio" },
            { "id": "audio/legacy-ogg", "type": "Audio", "name": "Legacy Ogg", "path": "Audio/LegacyBgm.ogg" }
          ]
        }
        """);
    var ProjectManifest = Path.Combine(AssetProject, "AudioAssetTest.sharpproject");
    File.WriteAllText(ProjectManifest, """
        {
          "schemaVersion": 3,
          "projectId": "audio-asset-test",
          "engine": { "id": "SharpEngine", "version": "0.2.0-dev", "association": "audio-asset-test", "manifest": "engine.json" },
          "modules": [],
          "plugins": [],
          "disabledPlugins": [],
          "assets": { "manifest": "Content/Assets/assets.json" }
        }
        """);

    var Registry = AssetRegistry.Load(Root, AssetProject, ProjectManifest);
    var LoadedCanonical = AssetContent.LoadDecodedAudioClip(Registry, "project://audio/beep");
    Check(!LoadedCanonical.Asset.IsLegacyRawAudio && LoadedCanonical.Data.FrameCount == 256,
        "LoadDecodedAudioClip must load canonical .saudio and verify SHA256");

    var LoadedLegacy = AssetContent.LoadAudioClip(Registry, "project://audio/legacy");
    Check(LoadedLegacy.IsLegacyRawAudio && LoadedLegacy.AssetId == "project://audio/legacy",
        "LoadAudioClip must synthesize legacy AudioClipAsset for raw .wav");
    var DecodedLegacy = AssetContent.LoadDecodedAudioClip(Registry, "project://audio/legacy");
    Check(DecodedLegacy.Data.FrameCount == 256, "LoadDecodedAudioClip must decode legacy raw .wav");

    var LoadedOggClip = AssetContent.LoadDecodedAudioClip(Registry, "project://audio/bgm-ogg");
    Check(!LoadedOggClip.Asset.IsLegacyRawAudio &&
        LoadedOggClip.Data.SampleRate == OggFixture.BgmSampleRate &&
        LoadedOggClip.Data.Channels == OggFixture.BgmChannels &&
        LoadedOggClip.Data.FrameCount == OggFixture.BgmExpectedFrames,
        "LoadDecodedAudioClip must decode canonical .saudio OGG and verify SHA256");

    using (var OggStream = AssetContent.OpenAudioStream(Registry, "project://audio/bgm-ogg"))
    {
        Check(OggStream.SampleRate == OggFixture.BgmSampleRate &&
            OggStream.Channels == OggFixture.BgmChannels &&
            OggStream.TotalFrames == OggFixture.BgmExpectedFrames,
            "AssetContent.OpenAudioStream must open canonical .ogg stream");
        var ProbeChunk = new float[512 * OggStream.Channels];
        var ReadCount = OggStream.ReadFrames(ProbeChunk);
        Check(ReadCount == 512 && ProbeChunk.Any(Sample => MathF.Abs(Sample) > 0.05f),
            "AssetContent.OpenAudioStream must decode non-zero OGG frames");
    }

    var LegacyOggClip = AssetContent.LoadDecodedAudioClip(Registry, "project://audio/legacy-ogg");
    Check(LegacyOggClip.Asset.IsLegacyRawAudio &&
        LegacyOggClip.Data.FrameCount == OggFixture.BgmExpectedFrames,
        "LoadDecodedAudioClip must support legacy raw .ogg files");

    CheckThrows<InvalidDataException>(() => AssetContent.LoadDecodedAudioClip(Registry, "project://audio/bad-sha"),
        "SHA256 mismatch must fail on ResolveAudioPath");
}

void RunSoftwareMixerTests()
{
    using var Mixer = new AudioRuntimeService();
    var StereoSamples = new float[2048 * 2];
    for (var Frame = 0; Frame < 2048; Frame++)
    {
        StereoSamples[Frame * 2] = 0.8f;
        StereoSamples[Frame * 2 + 1] = -0.4f;
    }
    Mixer.RegisterClip("clip://stereo", new DecodedAudioData(48000, 2, 32, StereoSamples));

    var MonoSamples = new float[2048];
    Array.Fill(MonoSamples, 1.0f);
    Mixer.RegisterClip("clip://mono", new DecodedAudioData(48000, 1, 32, MonoSamples));

    // 1. 2D stereo fidelity
    var Voice2D = Mixer.PlayClip("clip://stereo", AudioBus.Sfx, Volume: 0.5f, Spatial: false);
    Check(Voice2D.IsValid && Mixer.IsVoicePlaying(Voice2D), "2D voice must start playing");
    var Buffer = new float[64 * 2];
    Mixer.RenderAudioBlock(Buffer, 48000);
    CheckNear(Buffer[0], 0.4f, 1e-4f, "2D stereo L channel must preserve exact amplitude");
    CheckNear(Buffer[1], -0.2f, 1e-4f, "2D stereo R channel must preserve exact amplitude");
    Mixer.StopAll();

    // 2. 3D Linear distance attenuation (<= MinDistance, midpoint, >= MaxDistance)
    Mixer.SetListener(new AudioListenerPose(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX), 1.0f);
    void CheckDistanceAttenuation(AudioRolloffMode Mode, float Distance, float ExpectedAtten, string Label)
    {
        Mixer.StopAll();
        // Place directly ahead along -Z so Pan == 0 and L == R == cos(pi/4) * Atten
        _ = Mixer.PlayClip("clip://mono", AudioBus.Sfx, Volume: 1.0f, Spatial: true, SpatialBlend: 1.0f,
            Position: new Vector3(0.0f, 0.0f, -Distance), MinDistance: 2.0f, MaxDistance: 10.0f, Rolloff: Mode);
        Mixer.RenderAudioBlock(Buffer, 48000);
        var ExpectedChannel = ExpectedAtten * MathF.Cos(MathF.PI * 0.25f);
        CheckNear(Buffer[0], ExpectedChannel, 1e-3f, $"{Label} L");
        CheckNear(Buffer[1], ExpectedChannel, 1e-3f, $"{Label} R");
    }

    CheckDistanceAttenuation(AudioRolloffMode.Linear, 1.0f, 1.0f, "Linear <= MinDistance");
    CheckDistanceAttenuation(AudioRolloffMode.Linear, 6.0f, 0.5f, "Linear midpoint");
    CheckDistanceAttenuation(AudioRolloffMode.Linear, 10.0f, 0.0f, "Linear >= MaxDistance");

    // InverseDistance: (Min/d) * (1 - (d - Min)/(Max - Min)) -> at d=6, Min=2, Max=10: (2/6) * 0.5 = 1/6
    CheckDistanceAttenuation(AudioRolloffMode.InverseDistance, 2.0f, 1.0f, "InverseDistance <= MinDistance");
    CheckDistanceAttenuation(AudioRolloffMode.InverseDistance, 6.0f, (2.0f / 6.0f) * 0.5f, "InverseDistance midpoint");
    CheckDistanceAttenuation(AudioRolloffMode.InverseDistance, 12.0f, 0.0f, "InverseDistance >= MaxDistance");

    // 3. Stereo panning (equal-power): left (-X) -> L > R, center -> L == R, right (+X) -> R > L
    Mixer.StopAll();
    _ = Mixer.PlayClip("clip://mono", AudioBus.Sfx, Volume: 1.0f, Spatial: true, SpatialBlend: 1.0f,
        Position: new Vector3(-2.0f, 0.0f, 0.0f), MinDistance: 2.0f, MaxDistance: 20.0f, Rolloff: AudioRolloffMode.Linear);
    Mixer.RenderAudioBlock(Buffer, 48000);
    Check(Buffer[0] > 0.99f && Buffer[1] < 0.01f && Buffer[0] > Buffer[1],
        $"Left (-X) source must pan hard left: L={Buffer[0]}, R={Buffer[1]}");

    Mixer.StopAll();
    _ = Mixer.PlayClip("clip://mono", AudioBus.Sfx, Volume: 1.0f, Spatial: true, SpatialBlend: 1.0f,
        Position: new Vector3(0.0f, 0.0f, -2.0f), MinDistance: 2.0f, MaxDistance: 20.0f, Rolloff: AudioRolloffMode.Linear);
    Mixer.RenderAudioBlock(Buffer, 48000);
    CheckNear(Buffer[0], Buffer[1], 1e-4f, "Center source must pan equally to L and R");
    CheckNear(Buffer[0], MathF.Sqrt(0.5f), 1e-3f, "Equal-power center gain must equal sqrt(0.5)");

    Mixer.StopAll();
    _ = Mixer.PlayClip("clip://mono", AudioBus.Sfx, Volume: 1.0f, Spatial: true, SpatialBlend: 1.0f,
        Position: new Vector3(2.0f, 0.0f, 0.0f), MinDistance: 2.0f, MaxDistance: 20.0f, Rolloff: AudioRolloffMode.Linear);
    Mixer.RenderAudioBlock(Buffer, 48000);
    Check(Buffer[1] > 0.99f && Buffer[0] < 0.01f && Buffer[1] > Buffer[0],
        $"Right (+X) source must pan hard right: L={Buffer[0]}, R={Buffer[1]}");

    // 4. Listener rotation (turn 90 degrees left so Forward = -X, Right = -Z)
    Mixer.StopAll();
    Mixer.SetListener(new AudioListenerPose(Vector3.Zero, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ), 1.0f);
    _ = Mixer.PlayClip("clip://mono", AudioBus.Sfx, Volume: 1.0f, Spatial: true, SpatialBlend: 1.0f,
        Position: new Vector3(0.0f, 0.0f, -2.0f), MinDistance: 2.0f, MaxDistance: 20.0f, Rolloff: AudioRolloffMode.Linear);
    Mixer.RenderAudioBlock(Buffer, 48000);
    Check(Buffer[1] > 0.99f && Buffer[0] < 0.01f,
        $"Rotated listener (Right = -Z) must hear -Z source in right ear: L={Buffer[0]}, R={Buffer[1]}");
}

void RunBusAndVoiceLifecycleTests()
{
    using var Mixer = new AudioRuntimeService();
    var Ramp = new float[128];
    for (var Index = 0; Index < Ramp.Length; Index++)
    {
        Ramp[Index] = (Index + 1) / 256.0f;
    }
    Mixer.RegisterClip("clip://ramp", new DecodedAudioData(48000, 1, 32, Ramp));

    var ConstHalf = new float[1024];
    Array.Fill(ConstHalf, 0.5f);
    Mixer.RegisterClip("clip://const", new DecodedAudioData(48000, 1, 32, ConstHalf));

    var Buffer = new float[16 * 2];

    // 1. Bus scaling & mute isolation
    Mixer.SetBusVolume(AudioBus.Master, 0.5f);
    Mixer.SetBusVolume(AudioBus.Music, 0.8f);
    Mixer.SetBusVolume(AudioBus.Sfx, 0.4f);
    Mixer.SetBusMuted(AudioBus.Music, true);
    _ = Mixer.PlayClip("clip://const", AudioBus.Music, Volume: 1.0f);
    _ = Mixer.PlayClip("clip://const", AudioBus.Sfx, Volume: 1.0f);
    Mixer.RenderAudioBlock(Buffer, 48000);
    // Music is muted (0); Sfx = 0.5 * (0.4 * 0.5) = 0.1
    CheckNear(Buffer[0], 0.1f, 1e-4f, "Muted Music must not leak and Master must scale Sfx");

    Mixer.SetBusMuted(AudioBus.Music, false);
    Mixer.SetBusMuted(AudioBus.Sfx, true);
    Mixer.RenderAudioBlock(Buffer, 48000);
    // Music = 0.5 * (0.8 * 0.5) = 0.2; Sfx is muted
    CheckNear(Buffer[0], 0.2f, 1e-4f, "Unmuted Music must play while Sfx is muted");

    Mixer.SetBusMuted(AudioBus.Master, true);
    Mixer.RenderAudioBlock(Buffer, 48000);
    CheckNear(Buffer[0], 0.0f, 1e-5f, "Master mute must silence all buses");

    Mixer.SetBusMuted(AudioBus.Master, false);
    Mixer.SetBusMuted(AudioBus.Sfx, false);
    Mixer.SetBusVolume(AudioBus.Master, 1.0f);
    Mixer.SetBusVolume(AudioBus.Music, 1.0f);
    Mixer.SetBusVolume(AudioBus.Sfx, 1.0f);
    Mixer.SetBusVolume(AudioBus.Ui, 0.6f);
    Mixer.SetBusVolume(AudioBus.Voice, 0.3f);
    Mixer.StopAll();

    // Ui vs Voice isolation
    _ = Mixer.PlayClip("clip://const", AudioBus.Ui, Volume: 1.0f);
    _ = Mixer.PlayClip("clip://const", AudioBus.Voice, Volume: 1.0f);
    Mixer.SetBusMuted(AudioBus.Voice, true);
    Mixer.RenderAudioBlock(Buffer, 48000);
    CheckNear(Buffer[0], 0.5f * 0.6f, 1e-4f, "Ui bus volume must be isolated from muted Voice bus");
    Mixer.SetBusMuted(AudioBus.Voice, false);
    Mixer.SetBusVolume(AudioBus.Ui, 1.0f);
    Mixer.SetBusVolume(AudioBus.Voice, 1.0f);
    Mixer.StopAll();

    // 2. PlayOneShot concurrent mixing & automatic completion
    var OneShotA = Mixer.PlayOneShot("clip://ramp", Volume: 0.5f, Bus: AudioBus.Sfx);
    var OneShotB = Mixer.PlayOneShot("clip://ramp", Volume: 0.5f, Bus: AudioBus.Sfx);
    Check(OneShotA.IsValid && OneShotB.IsValid && OneShotA != OneShotB, "PlayOneShot must allocate distinct handles");
    Check(Mixer.Describe().ActiveVoiceCount == 2, "Two concurrent one-shots must be active");
    Mixer.RenderAudioBlock(Buffer, 48000);
    // At frame 0, ramp[0] = 1/256; two voices * 0.5 = 1/256
    CheckNear(Buffer[0], 1.0f / 256.0f, 1e-4f, "Two concurrent one-shots must sum additively");

    // Advance past remaining 112 frames via headless PumpOutput (10ms = 480 frames)
    Mixer.PumpOutput(0.01f);
    Check(!Mixer.IsVoicePlaying(OneShotA) && !Mixer.IsVoicePlaying(OneShotB) && Mixer.Describe().ActiveVoiceCount == 0,
        "Non-looping one-shots must auto-complete deterministically in headless PumpOutput");

    // 3. PauseVoice / ResumeVoice / StopVoice & global SetPaused(true) freezing cursors
    var RampVoice = Mixer.PlayClip("clip://ramp", AudioBus.Sfx, Volume: 1.0f);
    var SmallBuf = new float[4 * 2];
    Mixer.RenderAudioBlock(SmallBuf, 48000);
    CheckNear(SmallBuf[0], 1.0f / 256.0f, 1e-5f, "Ramp frame 0 before pause");
    CheckNear(SmallBuf[6], 4.0f / 256.0f, 1e-5f, "Ramp frame 3 before pause");

    Mixer.PauseVoice(RampVoice);
    Mixer.RenderAudioBlock(SmallBuf, 48000);
    CheckNear(SmallBuf[0], 0.0f, 1e-5f, "Paused voice must output silence");
    Mixer.ResumeVoice(RampVoice);
    Mixer.RenderAudioBlock(SmallBuf, 48000);
    CheckNear(SmallBuf[0], 5.0f / 256.0f, 1e-5f, "Resumed voice must continue from exact paused frame (frame 4)");

    Mixer.SetPaused(true);
    Mixer.RenderAudioBlock(SmallBuf, 48000);
    CheckNear(SmallBuf[0], 0.0f, 1e-5f, "Global SetPaused(true) must output silence");
    Mixer.SetPaused(false);
    Mixer.RenderAudioBlock(SmallBuf, 48000);
    CheckNear(SmallBuf[0], 9.0f / 256.0f, 1e-5f, "Global SetPaused(false) must resume from exact frozen frame (frame 8)");

    Mixer.StopVoice(RampVoice);
    Check(!Mixer.IsVoicePlaying(RampVoice) && Mixer.Describe().ActiveVoiceCount == 0,
        "StopVoice must immediately remove active voice");
}

void RunComponentAndWorldTests(string Root, string TempRoot)
{
    var Registry = ComponentRegistry.CreateBuiltin();
    var SourceType = Registry.Find("engine.audio-source");
    var ListenerType = Registry.Find("engine.audio-listener");
    Check(SourceType is not null && SourceType.SchemaVersion == 1, "engine.audio-source v1 must be registered");
    Check(ListenerType is not null && ListenerType.SchemaVersion == 1, "engine.audio-listener v1 must be registered");

    // 1. AssetRef<AudioClipAsset> schema type "Audio"
    var SourceSchema = SourceType!.Schema(Registry);
    var ClipSchema = SourceSchema["properties"]?["Clip"] as JsonObject;
    Check(ClipSchema?["x-sharpengine-asset-type"]?.GetValue<string>() == "Audio",
        "AudioSourceComponent.Clip must publish x-sharpengine-asset-type = Audio");

    // 2. Default & non-default serialization round-trip
    var Scene = new SceneData
    {
        WorldId = "audio_comp_world",
        Name = "Audio Component World",
    };
    var Cam = Scene.CreateEntity(Registry, "Camera");
    Scene.AddComponent(Registry, Cam.EntityId, "engine.camera");
    Scene.ActiveCameraId = Cam.EntityId;

    var DefaultEntity = Scene.CreateEntity(Registry, "DefaultAudio");
    Scene.AddComponent(Registry, DefaultEntity.EntityId, "engine.audio-source");
    Scene.AddComponent(Registry, DefaultEntity.EntityId, "engine.audio-listener");

    var CustomEntity = Scene.CreateEntity(Registry, "CustomAudio");
    var CustomSrc = Scene.AddComponent(Registry, CustomEntity.EntityId, "engine.audio-source")
        .Single(Item => Item.TypeId == "engine.audio-source");
    CustomSrc.State["Clip"] = "project://audio/beep";
    CustomSrc.State["Bus"] = "Music";
    CustomSrc.State["Volume"] = 0.42f;
    CustomSrc.State["Pitch"] = 1.5f;
    CustomSrc.State["Loop"] = true;
    CustomSrc.State["PlayOnStart"] = true;
    CustomSrc.State["Spatial"] = true;
    CustomSrc.State["SpatialBlend"] = 0.75f;
    CustomSrc.State["MinDistance"] = 2.5f;
    CustomSrc.State["MaxDistance"] = 40.0f;
    CustomSrc.State["Rolloff"] = "Linear";

    var CustomListener = Scene.AddComponent(Registry, CustomEntity.EntityId, "engine.audio-listener")
        .Single(Item => Item.TypeId == "engine.audio-listener");
    CustomListener.State["Volume"] = 0.8f;
    CustomListener.State["Priority"] = 5;

    var WorldJson = Scene.Serialize();
    var RoundTripped = SceneData.Parse(WorldJson, Registry);
    var RtSrc = RoundTripped.Entities.Single(Entity => Entity.Name == "CustomAudio")
        .Components.Single(Comp => Comp.TypeId == "engine.audio-source");
    Check(RtSrc.State["Clip"]?.GetValue<string>() == "project://audio/beep" &&
        RtSrc.State["Bus"]?.GetValue<string>() == "Music" &&
        RtSrc.State["Loop"]?.GetValue<bool>() == true &&
        RtSrc.State["PlayOnStart"]?.GetValue<bool>() == true &&
        RtSrc.State["Spatial"]?.GetValue<bool>() == true &&
        RtSrc.State["Rolloff"]?.GetValue<string>() == "Linear",
        "AudioSourceComponent non-default state must round-trip cleanly");
    var RtListener = RoundTripped.Entities.Single(Entity => Entity.Name == "CustomAudio")
        .Components.Single(Comp => Comp.TypeId == "engine.audio-listener");
    Check(RtListener.State["Priority"]?.GetValue<int>() == 5,
        "AudioListenerComponent non-default state must round-trip cleanly");

    // 3. Validate diagnostics on invalid values (both SceneData.Validate and direct Validate())
    void CheckInvalidSceneState(string TypeId, Action<JsonObject> Mutate, string ExpectedCode)
    {
        var BadScene = new SceneData
        {
            WorldId = "bad_audio",
            Name = "Bad Audio",
        };
        var Ent = BadScene.CreateEntity(Registry, "Bad");
        var Comp = BadScene.AddComponent(Registry, Ent.EntityId, TypeId).Single(Item => Item.TypeId == TypeId);
        Mutate(Comp.State);
        try
        {
            BadScene.Validate(Registry);
        }
        catch (ComponentValidationException Error) when (Error.Code == ExpectedCode)
        {
            Assertions++;
            return;
        }
        catch (ComponentValidationException Error)
        {
            throw new InvalidOperationException(
                $"Validation of {TypeId} expected {ExpectedCode}, got {Error.Code}: {Error.Message}");
        }
        throw new InvalidOperationException($"Validation of {TypeId} must fail with {ExpectedCode}");
    }

    CheckInvalidSceneState("engine.audio-source", State => State["Volume"] = 1.5f, "FIELD_RANGE");
    CheckInvalidSceneState("engine.audio-source", State => State["Pitch"] = 0.1f, "FIELD_RANGE");
    CheckInvalidSceneState("engine.audio-source", State => State["SpatialBlend"] = 1.2f, "FIELD_RANGE");
    CheckInvalidSceneState("engine.audio-source", State =>
    {
        State["MinDistance"] = 10.0f;
        State["MaxDistance"] = 10.0f;
    }, "AUDIO_SOURCE_DISTANCE_INVALID");
    CheckInvalidSceneState("engine.audio-listener", State => State["Volume"] = 2.0f, "FIELD_RANGE");

    // NaN rejection on SceneData.Validate
    var NanScene = new SceneData
    {
        WorldId = "nan_audio",
        Name = "NaN Audio",
    };
    var NanEnt = NanScene.CreateEntity(Registry, "NanEnt");
    var NanSrcComp = NanScene.AddComponent(Registry, NanEnt.EntityId, "engine.audio-source")
        .Single(Item => Item.TypeId == "engine.audio-source");
    NanSrcComp.State["Volume"] = float.NaN;
    CheckThrows<Exception>(() => NanScene.Validate(Registry),
        "SceneData.Validate must reject NaN on AudioSourceComponent.Volume");

    var NanListenerScene = new SceneData
    {
        WorldId = "nan_listener",
        Name = "NaN Listener",
    };
    var NanListenerEnt = NanListenerScene.CreateEntity(Registry, "NanListener");
    var NanListenerComp = NanListenerScene.AddComponent(Registry, NanListenerEnt.EntityId, "engine.audio-listener")
        .Single(Item => Item.TypeId == "engine.audio-listener");
    NanListenerComp.State["Volume"] = float.NaN;
    CheckThrows<Exception>(() => NanListenerScene.Validate(Registry),
        "SceneData.Validate must reject NaN on AudioListenerComponent.Volume");

    // Direct Validate() checks: out-of-range and MinDistance >= MaxDistance
    var OutOfRangeSourceJson = SourceType.CreateDefaultState(Registry);
    OutOfRangeSourceJson["Volume"] = 1.5f;
    OutOfRangeSourceJson["Pitch"] = 5.0f;
    OutOfRangeSourceJson["SpatialBlend"] = -0.1f;
    OutOfRangeSourceJson["MinDistance"] = 10.0f;
    OutOfRangeSourceJson["MaxDistance"] = 5.0f;
    var OutOfRangeSourceState = new AudioSourceComponent.GeneratedState(OutOfRangeSourceJson, Registry);
    var RangeSink = new ComponentDiagnosticSink();
    AudioSourceComponent.Validate(in OutOfRangeSourceState, RangeSink);
    Check(RangeSink.Items.Any(Diag => Diag.Code == "AUDIO_SOURCE_VOLUME_INVALID") &&
        RangeSink.Items.Any(Diag => Diag.Code == "AUDIO_SOURCE_PITCH_INVALID") &&
        RangeSink.Items.Any(Diag => Diag.Code == "AUDIO_SOURCE_SPATIAL_BLEND_INVALID") &&
        RangeSink.Items.Any(Diag => Diag.Code == "AUDIO_SOURCE_DISTANCE_INVALID"),
        "AudioSourceComponent.Validate must reject out-of-range values and MinDistance >= MaxDistance");

    var OutOfRangeListenerJson = ListenerType!.CreateDefaultState(Registry);
    OutOfRangeListenerJson["Volume"] = 1.5f;
    var OutOfRangeListenerState = new AudioListenerComponent.GeneratedState(OutOfRangeListenerJson, Registry);
    var ListenerRangeSink = new ComponentDiagnosticSink();
    AudioListenerComponent.Validate(in OutOfRangeListenerState, ListenerRangeSink);
    Check(ListenerRangeSink.Items.Any(Diag => Diag.Code == "AUDIO_LISTENER_VOLUME_INVALID"),
        "AudioListenerComponent.Validate must reject out-of-range volume");

    // 4. Authoring-to-Runtime reconstruction, PlayOnStart, listener priority, camera fallback, and dispose cleanup
    using var AudioService = new AudioRuntimeService();
    var Tone = new float[4096];
    Array.Fill(Tone, 0.5f);
    AudioService.RegisterClip("project://audio/beep", new DecodedAudioData(48000, 1, 32, Tone));

    var RuntimeScene = new SceneData
    {
        WorldId = "runtime_audio_world",
        Name = "Runtime Audio World",
    };
    var CamEnt = RuntimeScene.CreateEntity(Registry, "MainCam");
    CamEnt.Components.Single(C => C.TypeId == "engine.transform").State["Position"] = new JsonArray(10.0f, 0.0f, 0.0f);
    RuntimeScene.AddComponent(Registry, CamEnt.EntityId, "engine.camera");
    RuntimeScene.ActiveCameraId = CamEnt.EntityId;

    var LowListenerEnt = RuntimeScene.CreateEntity(Registry, "LowPriorityListener");
    LowListenerEnt.Components.Single(C => C.TypeId == "engine.transform").State["Position"] = new JsonArray(1.0f, 2.0f, 3.0f);
    var LowListenerComp = RuntimeScene.AddComponent(Registry, LowListenerEnt.EntityId, "engine.audio-listener")
        .Single(C => C.TypeId == "engine.audio-listener");
    LowListenerComp.State["Priority"] = 1;

    var HighListenerEnt = RuntimeScene.CreateEntity(Registry, "HighPriorityListener");
    HighListenerEnt.Components.Single(C => C.TypeId == "engine.transform").State["Position"] = new JsonArray(4.0f, 5.0f, 6.0f);
    var HighListenerComp = RuntimeScene.AddComponent(Registry, HighListenerEnt.EntityId, "engine.audio-listener")
        .Single(C => C.TypeId == "engine.audio-listener");
    HighListenerComp.State["Priority"] = 10;

    var EmitterEnt = RuntimeScene.CreateEntity(Registry, "Emitter");
    var EmitterComp = RuntimeScene.AddComponent(Registry, EmitterEnt.EntityId, "engine.audio-source")
        .Single(C => C.TypeId == "engine.audio-source");
    EmitterComp.State["Clip"] = "project://audio/beep";
    EmitterComp.State["Loop"] = true;
    EmitterComp.State["PlayOnStart"] = true;

    using var Instance = new RuntimeInstance(null, null, null, null, AudioService);
    using (var World = Instance.CreateWorld(RuntimeScene, Registry))
    {
        var LiveSource = World.FindEntity(EmitterEnt.EntityId)!.GetComponent<AudioSourceComponent>()!;
        Check(LiveSource.IsPlaying && AudioService.Describe().ActiveVoiceCount == 1,
            "PlayOnStart must auto-start voice on RuntimeWorld creation");
        CheckNear(AudioService.Describe().Listener.Position.X, 4.0f, 1e-3f,
            "Highest-priority AudioListenerComponent must be selected as active listener");

        // Disable high-priority listener -> falls back to low-priority listener
        World.FindEntity(HighListenerEnt.EntityId)!.GetComponent<AudioListenerComponent>()!.Enabled = false;
        World.Tick(1.0f / 60.0f);
        CheckNear(AudioService.Describe().Listener.Position.X, 1.0f, 1e-3f,
            "Disabling highest-priority listener must fall back to next enabled listener");

        // Disable low-priority listener too -> falls back to active CameraComponent
        World.FindEntity(LowListenerEnt.EntityId)!.GetComponent<AudioListenerComponent>()!.Enabled = false;
        World.Tick(1.0f / 60.0f);
        CheckNear(AudioService.Describe().Listener.Position.X, 10.0f, 1e-3f,
            "With no enabled listeners, active CameraComponent entity must act as fallback listener");

        // Disabling AudioSourceComponent stops its active voice
        LiveSource.Enabled = false;
        World.Tick(1.0f / 60.0f);
        Check(!LiveSource.IsPlaying && AudioService.Describe().ActiveVoiceCount == 0,
            "Disabling AudioSourceComponent must stop its active voice");

        // Re-enable and start again so we verify Dispose cleans up active voices
        LiveSource.Enabled = true;
        World.Tick(1.0f / 60.0f);
        LiveSource.Play();
        Check(LiveSource.IsPlaying && AudioService.Describe().ActiveVoiceCount == 1,
            "Play() on enabled AudioSourceComponent must start voice");
    }

    Check(AudioService.Describe().ActiveVoiceCount == 0,
        "Disposing RuntimeWorld must stop all voices owned by that world");
}

void RunEditorPieAndPreviewTests(string Root, string TempRoot)
{
    var PieProject = Path.Combine(TempRoot, "PieProject");
    Directory.CreateDirectory(Path.Combine(PieProject, "Content", "Audio"));
    Directory.CreateDirectory(Path.Combine(PieProject, "Content", "Assets"));
    Directory.CreateDirectory(Path.Combine(PieProject, "Content", "Worlds"));

    var WavBytes = CreateToneWavBytes(48000, 4800, 440.0);
    File.WriteAllBytes(Path.Combine(PieProject, "Content", "Audio", "LoopTone.wav"), WavBytes);
    var ClipAsset = new AudioClipAsset(
        "project://audio/loop-tone",
        "Loop Tone",
        "Audio/LoopTone.wav",
        AudioBus.Music,
        0.75f,
        true,
        AudioLoadMode.DecompressOnLoad);
    File.WriteAllText(Path.Combine(PieProject, "Content", "Audio", "LoopTone.saudio"), ClipAsset.Serialize());
    File.WriteAllText(Path.Combine(PieProject, "Content", "Audio", "Unregistered.saudio"), ClipAsset.Serialize());

    var OggBytes = OggFixture.CreateBgm48kStereoBytes();
    File.WriteAllBytes(Path.Combine(PieProject, "Content", "Audio", "BgmStream.ogg"), OggBytes);
    var BgmOggAsset = new AudioClipAsset(
        "project://audio/bgm-stream",
        "Bgm Stream",
        "Audio/BgmStream.ogg",
        AudioBus.Music,
        0.85f,
        true,
        AudioLoadMode.Stream);
    File.WriteAllText(Path.Combine(PieProject, "Content", "Audio", "BgmStream.saudio"), BgmOggAsset.Serialize());

    Directory.CreateDirectory(Path.Combine(PieProject, "Content", "Textures"));
    File.WriteAllText(Path.Combine(PieProject, "Content", "Textures", "Unregistered.stexture"), "{}");

    var Components = ComponentRegistry.CreateBuiltin();
    var WorldData = new SceneData
    {
        WorldId = "pie_audio_world",
        Name = "PIE Audio World",
    };
    var Cam = WorldData.CreateEntity(Components, "MainCamera");
    WorldData.AddComponent(Components, Cam.EntityId, "engine.camera");
    WorldData.AddComponent(Components, Cam.EntityId, "engine.audio-listener");
    WorldData.ActiveCameraId = Cam.EntityId;

    var Speaker = WorldData.CreateEntity(Components, "Speaker");
    var SourceComp = WorldData.AddComponent(Components, Speaker.EntityId, "engine.audio-source")
        .Single(Item => Item.TypeId == "engine.audio-source");
    SourceComp.State["Clip"] = "project://audio/loop-tone";
    SourceComp.State["Loop"] = true;
    SourceComp.State["PlayOnStart"] = true;

    var WorldPath = Path.Combine(PieProject, "Content", "Worlds", "Main.sworld");
    var InitialWorldJson = WorldData.Serialize();
    File.WriteAllText(WorldPath, InitialWorldJson);

    File.WriteAllText(Path.Combine(PieProject, "Content", "Assets", "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            { "id": "worlds/main", "type": "World", "name": "Main", "path": "Worlds/Main.sworld" },
            { "id": "audio/loop-tone", "type": "Audio", "name": "Loop Tone", "path": "Audio/LoopTone.saudio" },
            { "id": "audio/bgm-stream", "type": "Audio", "name": "Bgm Stream", "path": "Audio/BgmStream.saudio" }
          ]
        }
        """);

    var ManifestPath = Path.Combine(PieProject, "PieAudio.sharpproject");
    File.WriteAllText(ManifestPath, """
        {
          "schemaVersion": 3,
          "projectId": "pie-audio",
          "engine": { "id": "SharpEngine", "version": "0.2.0-dev", "association": "pie-audio", "manifest": "engine.json" },
          "modules": [],
          "plugins": [],
          "disabledPlugins": [],
          "assets": { "manifest": "Content/Assets/assets.json" },
          "world": { "startup": "Content/Worlds/Main.sworld" }
        }
        """);

    var PreviousRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT");
    var PreviousManifest = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
    Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", Root);
    Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", ManifestPath);
    try
    {
        var Editor = new EditorRuntime(0, 1280, 720, 0);
        try
        {
            Editor.Initialize();
            var AuthoringBefore = Editor.World!.Data.Serialize();
            var RevisionBefore = Editor.DocumentRevision;

            // ContentManager type inference for unregistered .saudio and .stexture
            var Browser = new ContentManager("audio-val", Editor.Assets!);
            Check(Browser.OpenFolder("Audio"), "ContentManager must open Audio folder");
            var UnregisteredAudio = Browser.VisibleEntries.Single(Entry => Entry.Name == "Unregistered.saudio");
            Check(UnregisteredAudio.Type == "Audio", "ContentManager.InferType must map .saudio to Audio");
            Check(Browser.OpenFolder("Textures"), "ContentManager must open Textures folder");
            var UnregisteredTexture = Browser.VisibleEntries.Single(Entry => Entry.Name == "Unregistered.stexture");
            Check(UnregisteredTexture.Type == "Texture", "ContentManager.InferType must map .stexture to Texture");

            // Open .saudio in MediaAssetEditorInstance via EditorRuntime.OpenAsset
            var Opened = Editor.OpenAsset("project://audio/loop-tone");
            Check(Opened.Success, $"Editor must open .saudio asset via MediaAssetEditorInstance: {Opened.Code} {Opened.Message}");
            var EditorSnapshot = JsonNode.Parse(Editor.DescribeEditorJson())!.AsObject();
            var OpenAudioEditor = EditorSnapshot["assetTools"]!["editors"]!.AsArray()
                .Select(Item => Item!.AsObject())
                .Single(Item => Item["assetId"]?.GetValue<string>() == "project://audio/loop-tone");
            var AudioEditorState = OpenAudioEditor["document"]?.AsObject() ?? OpenAudioEditor["state"]?.AsObject() ?? OpenAudioEditor;
            var AudioMeta = AudioEditorState["audioAsset"]?.AsObject();
            Check(AudioMeta is not null &&
                AudioMeta["sourcePath"]?.GetValue<string>() == "Audio/LoopTone.wav" &&
                AudioMeta["defaultBus"]?.GetValue<string>() == "Music" &&
                AudioMeta["defaultLoop"]?.GetValue<bool>() == true &&
                AudioMeta["loadMode"]?.GetValue<string>() == "DecompressOnLoad",
                $"MediaAssetEditorInstance.Describe() must expose audioAsset metadata; got {OpenAudioEditor.ToJsonString()}");
            Check(AudioEditorState["sampleRate"]?.GetValue<int>() == 48000 &&
                AudioEditorState["channels"]?.GetValue<int>() == 1 &&
                AudioEditorState["bitsPerSample"]?.GetValue<int>() == 16 &&
                AudioEditorState["waveform"]!.AsArray().Count == 128,
                "MediaAssetEditorInstance must decode WAV metadata and 128-bin waveform via AudioWavDecoder");

            // Open OGG-backed .saudio in MediaAssetEditorInstance via SourceAudioPreview
            var OpenedOgg = Editor.OpenAsset("project://audio/bgm-stream");
            Check(OpenedOgg.Success, $"Editor must open OGG .saudio asset: {OpenedOgg.Code} {OpenedOgg.Message}");
            var EditorSnapshotOgg = JsonNode.Parse(Editor.DescribeEditorJson())!.AsObject();
            var OpenOggEditor = EditorSnapshotOgg["assetTools"]!["editors"]!.AsArray()
                .Select(Item => Item!.AsObject())
                .Single(Item => Item["assetId"]?.GetValue<string>() == "project://audio/bgm-stream");
            var OggEditorState = OpenOggEditor["document"]?.AsObject() ?? OpenOggEditor["state"]?.AsObject() ?? OpenOggEditor;
            var OggWaveform = OggEditorState["waveform"]!.AsArray();
            var OggPeakMax = OggWaveform.Select(Node => Node!.GetValue<double>()).Max();
            Check(OggEditorState["sampleRate"]?.GetValue<int>() == OggFixture.BgmSampleRate &&
                OggEditorState["channels"]?.GetValue<int>() == OggFixture.BgmChannels &&
                OggEditorState["bitsPerSample"]?.GetValue<int>() == AudioOggDecoder.DecodedBitsPerSample &&
                OggEditorState["duration"]?.GetValue<double>() > 0.4 &&
                OggEditorState["canPlay"]?.GetValue<bool>() == false &&
                OggWaveform.Count == 128 &&
                OggPeakMax > 0.25,
                $"MediaAssetEditorInstance must probe OGG metadata and 128-bin waveform peaks via SourceAudioPreview; got {OpenOggEditor.ToJsonString()}");

            // PIE Play -> voice starts
            Editor.InvokeUiAction("editor.play");
            Editor.Update(1.0f / 60.0f);
            Check(Editor.PlayState == EditorPlayState.Playing, "PIE must enter Playing state");
            Check(!Editor.AudioRuntime.IsPaused && Editor.AudioRuntime.Describe().ActiveVoiceCount == 1,
                "PIE Play must start PlayOnStart audio voice");

            // Runtime mutation during Play must not mutate Authoring
            var RuntimeSource = Editor.RuntimeWorld!.FindEntity(Speaker.EntityId)!.GetComponent<AudioSourceComponent>()!;
            RuntimeSource.Volume = 0.25f;

            // PIE Pause -> audio paused
            Editor.InvokeUiAction("editor.pause");
            Editor.Update(1.0f / 60.0f);
            Check(Editor.PlayState == EditorPlayState.Paused && Editor.AudioRuntime.IsPaused,
                "PIE Pause must pause AudioRuntime");

            // PIE Resume -> audio unpaused
            Editor.InvokeUiAction("editor.play");
            Editor.Update(1.0f / 60.0f);
            Check(Editor.PlayState == EditorPlayState.Playing && !Editor.AudioRuntime.IsPaused,
                "PIE Play from Paused must resume AudioRuntime");

            // PIE Stop -> stops all voices, clears paused, restores Authoring with zero mutation
            Editor.InvokeUiAction("editor.stop");
            Check(Editor.PlayState == EditorPlayState.Stopped, "PIE Stop must return to Stopped");
            Check(!Editor.AudioRuntime.IsPaused && Editor.AudioRuntime.Describe().ActiveVoiceCount == 0,
                "PIE Stop must stop all audio voices and clear paused state");
            Check(Editor.World!.Data.Serialize() == AuthoringBefore && Editor.DocumentRevision == RevisionBefore && !Editor.IsDirty,
                "PIE audio playback and runtime edits must leave Authoring world completely unmutated");
        }
        finally
        {
            Editor.Shutdown();
        }
    }
    finally
    {
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", PreviousRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousManifest);
    }
}

static void WriteInt24Le(Span<byte> Destination, int Value)
{
    Destination[0] = (byte)(Value & 0xFF);
    Destination[1] = (byte)((Value >> 8) & 0xFF);
    Destination[2] = (byte)((Value >> 16) & 0xFF);
}

static byte[] BuildWavBytes(
    ushort FormatTag,
    ushort Channels,
    int SampleRate,
    ushort BitsPerSample,
    byte[] SampleData,
    bool IncludeOddUnknownChunk = false,
    Guid? ExtensibleSubformat = null)
{
    using var Stream = new MemoryStream();
    using var Writer = new BinaryWriter(Stream);

    var FmtSize = FormatTag == 0xFFFE ? 40 : 16;
    var UnknownChunkTotal = IncludeOddUnknownChunk ? (8 + 5 + 1) : 0; // "JUNK" + size(5) + 5 bytes + 1 pad byte
    var DataPad = (SampleData.Length & 1);
    var RiffSize = 4 + (8 + FmtSize) + UnknownChunkTotal + (8 + SampleData.Length + DataPad);

    Writer.Write("RIFF"u8);
    Writer.Write(RiffSize);
    Writer.Write("WAVE"u8);

    Writer.Write("fmt "u8);
    Writer.Write(FmtSize);
    Writer.Write(FormatTag);
    Writer.Write(Channels);
    Writer.Write(SampleRate);
    var BlockAlign = (ushort)(Channels * (BitsPerSample / 8));
    Writer.Write(SampleRate * BlockAlign);
    Writer.Write(BlockAlign);
    Writer.Write(BitsPerSample);

    if (FormatTag == 0xFFFE)
    {
        Writer.Write((ushort)22); // cbSize
        Writer.Write(BitsPerSample); // wValidBitsPerSample
        Writer.Write(Channels == 1 ? 0x4u : 0x3u); // dwChannelMask
        Writer.Write((ExtensibleSubformat ?? Guid.Empty).ToByteArray());
    }

    if (IncludeOddUnknownChunk)
    {
        Writer.Write("JUNK"u8);
        Writer.Write(5);
        Writer.Write(new byte[] { 1, 2, 3, 4, 5 });
        Writer.Write((byte)0); // word alignment pad byte
    }

    Writer.Write("data"u8);
    Writer.Write(SampleData.Length);
    Writer.Write(SampleData);
    if (DataPad != 0)
    {
        Writer.Write((byte)0);
    }

    Writer.Flush();
    return Stream.ToArray();
}

static byte[] CreateToneWavBytes(int SampleRate, int FrameCount, double FrequencyHz)
{
    var PcmBytes = new byte[FrameCount * 2];
    for (var Frame = 0; Frame < FrameCount; Frame++)
    {
        var Sample = (short)(Math.Sin(2.0 * Math.PI * FrequencyHz * Frame / SampleRate) * 16000.0);
        BinaryPrimitives.WriteInt16LittleEndian(PcmBytes.AsSpan(Frame * 2, 2), Sample);
    }
    return BuildWavBytes(1, 1, SampleRate, 16, PcmBytes);
}

static string FindEngineRoot(string Start)
{
    var Current = Path.GetFullPath(Start);
    while (!string.IsNullOrEmpty(Current))
    {
        if (File.Exists(Path.Combine(Current, "engine.json")))
        {
            return Current;
        }
        var Parent = Path.GetDirectoryName(Current);
        if (Parent is null || Parent == Current)
        {
            break;
        }
        Current = Parent;
    }
    throw new DirectoryNotFoundException($"Could not find engine.json from '{Start}'.");
}

static void TryDeleteDirectory(string PathValue)
{
    try
    {
        if (Directory.Exists(PathValue))
        {
            Directory.Delete(PathValue, true);
        }
    }
    catch
    {
    }
}

void RunOggDecoderAndStreamTests(string TempRoot)
{
    var OggDir = Path.Combine(TempRoot, "OggTests");
    Directory.CreateDirectory(OggDir);

    var BgmBytes = OggFixture.CreateBgm48kStereoBytes();
    var BgmPath = Path.Combine(OggDir, "Bgm48k.ogg");
    File.WriteAllBytes(BgmPath, BgmBytes);

    var Clip44Bytes = OggFixture.CreateClip44kStereoBytes();
    var Clip44Path = Path.Combine(OggDir, "Clip44k.ogg");
    File.WriteAllBytes(Clip44Path, Clip44Bytes);

    // 1. Magic detection & header probing
    Check(AudioOggDecoder.HasOggMagic(BgmBytes) && AudioFormatDecoder.HasOggMagic(BgmBytes),
        "Valid OGG bytes must satisfy HasOggMagic");
    Check(!AudioOggDecoder.HasOggMagic("RIFF"u8), "RIFF bytes must not satisfy HasOggMagic");

    var ProbeMem = AudioOggDecoder.ProbeBytes(BgmBytes);
    var ProbeDisk = AudioOggDecoder.ProbeFile(BgmPath);
    var ProbeDispatch = AudioFormatDecoder.ProbeFile(BgmPath);
    Check(ProbeMem.SampleRate == OggFixture.BgmSampleRate &&
        ProbeMem.Channels == OggFixture.BgmChannels &&
        ProbeMem.BitsPerSample == AudioOggDecoder.DecodedBitsPerSample &&
        ProbeMem.TotalFrames == OggFixture.BgmExpectedFrames &&
        ProbeMem.DurationSeconds > 0.4,
        "AudioOggDecoder.ProbeBytes must report exact OGG metadata");
    Check(ProbeDisk == ProbeMem && ProbeDispatch == ProbeMem,
        "ProbeFile via AudioOggDecoder and AudioFormatDecoder must agree");

    // 2. Full decode (file, bytes, dispatcher) + sample validity
    var DecodedBytes = AudioOggDecoder.DecodeBytes(BgmBytes);
    var DecodedFile = AudioOggDecoder.DecodeFile(BgmPath);
    var DecodedDispatch = AudioFormatDecoder.DecodeFile(BgmPath);
    var DecodedMagicOnly = AudioFormatDecoder.DecodeBytes(BgmBytes, HintExtension: null);
    Check(DecodedBytes.SampleRate == OggFixture.BgmSampleRate &&
        DecodedBytes.Channels == OggFixture.BgmChannels &&
        DecodedBytes.FrameCount == OggFixture.BgmExpectedFrames &&
        DecodedFile.FrameCount == DecodedBytes.FrameCount &&
        DecodedDispatch.FrameCount == DecodedBytes.FrameCount &&
        DecodedMagicOnly.FrameCount == DecodedBytes.FrameCount,
        "OGG full decode must match expected frame count across all entry points");

    var MaxAbsL = 0.0f;
    var MaxAbsR = 0.0f;
    for (var Frame = 0; Frame < DecodedBytes.FrameCount; Frame++)
    {
        var SampleL = DecodedBytes.Samples[Frame * 2];
        var SampleR = DecodedBytes.Samples[Frame * 2 + 1];
        if (!float.IsFinite(SampleL) || !float.IsFinite(SampleR) ||
            SampleL < -1.0f || SampleL > 1.0f || SampleR < -1.0f || SampleR > 1.0f)
        {
            throw new InvalidOperationException($"OGG sample out of finite [-1, 1] range at frame {Frame}");
        }
        MaxAbsL = MathF.Max(MaxAbsL, MathF.Abs(SampleL));
        MaxAbsR = MathF.Max(MaxAbsR, MathF.Abs(SampleR));
    }
    Assertions++;
    Check(MaxAbsL > 0.4f && MaxAbsR > 0.25f,
        $"OGG fixture must decode to strong non-zero stereo signal (Lmax={MaxAbsL}, Rmax={MaxAbsR})");

    var StreamPeaks = AudioOggDecoder.ComputeWaveformPeaks(BgmPath, 128);
    Check(StreamPeaks.Length == 128 && StreamPeaks.Max() > 0.4,
        "Streaming OGG waveform peak computation must return 128 valid bins");

    // 3. OggAudioStreamSource chunked reading, FramePosition, Reset(), and Dispose()
    using (var OggStream = new OggAudioStreamSource(BgmPath))
    {
        var Chunk = new float[1024 * OggStream.Channels];
        var StreamedSamples = new List<float>(DecodedBytes.Samples.Length);
        while (true)
        {
            var FramesRead = OggStream.ReadFrames(Chunk);
            if (FramesRead <= 0)
            {
                break;
            }
            for (var Index = 0; Index < FramesRead * OggStream.Channels; Index++)
            {
                StreamedSamples.Add(Chunk[Index]);
            }
        }
        Check(StreamedSamples.Count == DecodedBytes.Samples.Length &&
            OggStream.FramePosition == OggFixture.BgmExpectedFrames,
            "OggAudioStreamSource must stream exact sample count and track FramePosition");
        for (var Index = 0; Index < StreamedSamples.Count; Index++)
        {
            if (MathF.Abs(StreamedSamples[Index] - DecodedBytes.Samples[Index]) > 1e-6f)
            {
                throw new InvalidOperationException($"Streamed OGG sample mismatch at {Index}");
            }
        }
        Assertions++;

        OggStream.Reset();
        Check(OggStream.FramePosition == 0, "OggAudioStreamSource.Reset must reset FramePosition to 0");
        var FirstLoopFrames = OggStream.ReadFrames(Chunk);
        Check(FirstLoopFrames == 1024 &&
            MathF.Abs(Chunk[0] - DecodedBytes.Samples[0]) < 1e-6f &&
            MathF.Abs(Chunk[1] - DecodedBytes.Samples[1]) < 1e-6f,
            "OggAudioStreamSource.Reset must replay bit-identical audio from frame 0");
    }

    var DisposedOggStream = new OggAudioStreamSource(BgmBytes);
    DisposedOggStream.Dispose();
    DisposedOggStream.Dispose();
    CheckThrows<ObjectDisposedException>(() => DisposedOggStream.ReadFrames(new float[16]),
        "Disposed OggAudioStreamSource must reject ReadFrames");

    // 4. WavAudioStreamSource chunked parity with AudioWavDecoder + Reset()
    var WavBytes = CreateToneWavBytes(48000, 6000, 440.0);
    var WavPath = Path.Combine(OggDir, "Tone.wav");
    File.WriteAllBytes(WavPath, WavBytes);
    var ExpectedWav = AudioWavDecoder.DecodeBytes(WavBytes);
    var WavProbe = AudioFormatDecoder.ProbeFile(WavPath);
    Check(WavProbe.SampleRate == 48000 && WavProbe.Channels == 1 &&
        WavProbe.BitsPerSample == 16 && WavProbe.TotalFrames == 6000,
        "AudioFormatDecoder.ProbeFile must probe WAV header accurately");

    using (var WavStream = AudioFormatDecoder.OpenStreamFile(WavPath))
    {
        var Chunk = new float[777];
        var Collected = new List<float>(ExpectedWav.Samples.Length);
        while (true)
        {
            var FramesRead = WavStream.ReadFrames(Chunk);
            if (FramesRead <= 0)
            {
                break;
            }
            for (var Index = 0; Index < FramesRead; Index++)
            {
                Collected.Add(Chunk[Index]);
            }
        }
        Check(Collected.Count == ExpectedWav.Samples.Length && WavStream.FramePosition == 6000,
            "WavAudioStreamSource must stream exact frame count");
        for (var Index = 0; Index < Collected.Count; Index++)
        {
            if (MathF.Abs(Collected[Index] - ExpectedWav.Samples[Index]) > 1e-6f)
            {
                throw new InvalidOperationException($"WavAudioStreamSource sample mismatch at {Index}");
            }
        }
        Assertions++;

        WavStream.Reset();
        var Replayed = WavStream.ReadFrames(Chunk);
        Check(Replayed == 777 && MathF.Abs(Chunk[0] - ExpectedWav.Samples[0]) < 1e-6f,
            "WavAudioStreamSource.Reset must replay cleanly from frame 0");
    }

    // 5. Corrupt / truncated / invalid OGG rejection
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes([]), "Empty OGG must fail");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes("NOT_OGG_STREAM"u8), "Non-OGG bytes must fail");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes(OggFixture.CreateCorruptOggBytes()),
        "Corrupt OGG page must fail");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes(BgmBytes.AsSpan(0, 48)),
        "Truncated OGG header must fail");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes(OggFixture.CreatePatchedHeaderOggBytes(6, 48000)),
        "6-channel OGG must be rejected");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes(OggFixture.CreatePatchedHeaderOggBytes(2, 4000)),
        "SampleRate < 8000 OGG must be rejected");
    CheckThrows<InvalidDataException>(() => AudioOggDecoder.DecodeBytes(OggFixture.CreatePatchedHeaderOggBytes(2, 384000)),
        "SampleRate > 192000 OGG must be rejected");
}

void RunStreamingAudioRuntimeTests(string Root, string TempRoot)
{
    var BgmBytes = OggFixture.CreateBgm48kStereoBytes();
    var BgmDecoded = AudioOggDecoder.DecodeBytes(BgmBytes);
    var Clip44Bytes = OggFixture.CreateClip44kStereoBytes();

    // 1. RegisterStreamFactory: bounded chunk reads, gapless looping > RingCapacityFrames, StreamingVoiceCount
    var CreatedTrackers = new List<TrackingAudioStreamSource>();
    using (var Mixer = new AudioRuntimeService())
    {
        Mixer.RegisterStreamFactory("stream://bgm", () =>
        {
            var Tracker = new TrackingAudioStreamSource(new OggAudioStreamSource(BgmBytes));
            CreatedTrackers.Add(Tracker);
            return Tracker;
        });
        Mixer.RegisterStreamFactory("stream://clip44", () =>
        {
            var Tracker = new TrackingAudioStreamSource(new OggAudioStreamSource(Clip44Bytes));
            CreatedTrackers.Add(Tracker);
            return Tracker;
        });

        var BgmVoice = Mixer.PlayClip("stream://bgm", AudioBus.Music, Volume: 1.0f, Loop: true, Spatial: false);
        Check(BgmVoice.IsValid && Mixer.IsVoicePlaying(BgmVoice), "Streaming BGM voice must start playing");
        var SnapStart = Mixer.Describe();
        Check(SnapStart.ActiveVoiceCount == 1 && SnapStart.StreamingVoiceCount == 1,
            "AudioRuntimeSnapshot must report StreamingVoiceCount == 1 for streaming voice");

        var BgmTracker = CreatedTrackers[0];
        Check(BgmTracker.MaxSingleReadFrames <= AudioRuntimeService.DecodeChunkFrames,
            $"Streaming reads must stay bounded <= {AudioRuntimeService.DecodeChunkFrames} frames");

        // Render 2.5 full loops (58,000 frames > 2.5 * 22,976) in 1024-frame blocks and compare sample-for-sample!
        const int TotalLoopTestFrames = 58000;
        const int BlockFrames = 1024;
        var RenderBlock = new float[BlockFrames * 2];
        var RenderedFrames = 0;
        var MaxSeamError = 0.0f;
        var LoopBoundaryEnergy = 0.0f;

        while (RenderedFrames < TotalLoopTestFrames)
        {
            var CurrentBlockFrames = Math.Min(BlockFrames, TotalLoopTestFrames - RenderedFrames);
            var BlockSpan = RenderBlock.AsSpan(0, CurrentBlockFrames * 2);
            Mixer.RenderAudioBlock(BlockSpan, 48000);

            for (var Frame = 0; Frame < CurrentBlockFrames; Frame++)
            {
                var GlobalFrame = RenderedFrames + Frame;
                var RefFrame = GlobalFrame % BgmDecoded.FrameCount;
                var ExpectedL = BgmDecoded.Samples[RefFrame * 2];
                var ExpectedR = BgmDecoded.Samples[RefFrame * 2 + 1];
                var ActualL = BlockSpan[Frame * 2];
                var ActualR = BlockSpan[Frame * 2 + 1];

                var Error = MathF.Max(MathF.Abs(ActualL - ExpectedL), MathF.Abs(ActualR - ExpectedR));
                if (Error > MaxSeamError)
                {
                    MaxSeamError = Error;
                }
                if (GlobalFrame >= BgmDecoded.FrameCount - 16 && GlobalFrame <= BgmDecoded.FrameCount + 16)
                {
                    LoopBoundaryEnergy += MathF.Abs(ActualL) + MathF.Abs(ActualR);
                }
            }

            RenderedFrames += CurrentBlockFrames;
        }

        Check(Mixer.IsVoicePlaying(BgmVoice) && Mixer.Describe().StreamingVoiceCount == 1,
            "Looping streaming BGM must stay active across multiple full loops");
        Check(BgmTracker.ResetCount >= 2,
            $"Looping 58000 frames of 22976-frame BGM must trigger Reset() at least twice (got {BgmTracker.ResetCount})");
        Check(BgmTracker.MaxSingleReadFrames <= AudioRuntimeService.DecodeChunkFrames,
            "All streaming chunk reads must remain bounded by DecodeChunkFrames");
        Check(MaxSeamError < 1e-4f && LoopBoundaryEnergy > 1.0f,
            $"Gapless streaming loop must match reference looped PCM with zero gap (maxErr={MaxSeamError}, seamEnergy={LoopBoundaryEnergy})");

        // StopVoice must dispose the stream immediately
        Mixer.StopVoice(BgmVoice);
        Check(BgmTracker.DisposeCount == 1 && Mixer.Describe().StreamingVoiceCount == 0,
            "StopVoice must immediately dispose streaming voice source and decrement StreamingVoiceCount");

        // 2. Linear resampling in streaming mode (44100 Hz -> 48000 Hz) + auto-dispose on EOF
        var ResampleVoice = Mixer.PlayClip("stream://clip44", AudioBus.Sfx, Volume: 1.0f, Loop: false, Spatial: false);
        Check(ResampleVoice.IsValid && Mixer.Describe().StreamingVoiceCount == 1,
            "44.1 kHz streaming voice must start cleanly");
        var Clip44Tracker = CreatedTrackers[1];
        var ResampledEnergy = 0.0f;
        var ResampledFramesConsumed = 0;
        var ResampleBuf = new float[512 * 2];
        while (Mixer.IsVoicePlaying(ResampleVoice) && ResampledFramesConsumed < 12000)
        {
            Mixer.RenderAudioBlock(ResampleBuf, 48000);
            for (var Index = 0; Index < ResampleBuf.Length; Index++)
            {
                if (!float.IsFinite(ResampleBuf[Index]))
                {
                    throw new InvalidOperationException("Resampled streaming output must remain finite");
                }
                ResampledEnergy += MathF.Abs(ResampleBuf[Index]);
            }
            ResampledFramesConsumed += 512;
        }
        Assertions++;
        // Expected resampled frames ~= 4976 * (48000 / 44100) = ~5416 frames
        Check(!Mixer.IsVoicePlaying(ResampleVoice) &&
            ResampledFramesConsumed >= 5120 && ResampledFramesConsumed <= 6144 &&
            ResampledEnergy > 100.0f,
            $"44.1 kHz -> 48 kHz streaming voice must resample accurately and finish at EOF (consumed={ResampledFramesConsumed}, energy={ResampledEnergy})");
        Check(Clip44Tracker.DisposeCount == 1 && Mixer.Describe().StreamingVoiceCount == 0,
            "Non-looping streaming voice must immediately dispose IAudioStreamSource on EOF");

        // 3. StopAll() disposes all active streaming voices
        _ = Mixer.PlayClip("stream://bgm", AudioBus.Music, Loop: true);
        _ = Mixer.PlayClip("stream://clip44", AudioBus.Sfx, Loop: true);
        Check(Mixer.Describe().StreamingVoiceCount == 2, "Two concurrent streaming voices must be reported");
        Mixer.StopAll();
        Check(CreatedTrackers[2].DisposeCount == 1 && CreatedTrackers[3].DisposeCount == 1 &&
            Mixer.Describe().StreamingVoiceCount == 0,
            "StopAll must immediately dispose all active streaming sources");

        // 4. AudioRuntimeService.Dispose() disposes remaining streaming voices
        _ = Mixer.PlayClip("stream://bgm", AudioBus.Music, Loop: true);
        Check(CreatedTrackers[4].DisposeCount == 0, "Active stream must stay open while playing");
    }
    Check(CreatedTrackers[4].DisposeCount == 1,
        "AudioRuntimeService.Dispose must immediately dispose all remaining streaming voices");

    // 5. AssetRegistry LoadMode contract: DecompressOnLoad vs CompressedInMemory vs Stream (with OS file-lock release verification)
    var ModeProject = Path.Combine(TempRoot, "LoadModeProject");
    Directory.CreateDirectory(Path.Combine(ModeProject, "Content", "Audio"));
    Directory.CreateDirectory(Path.Combine(ModeProject, "Content", "Assets"));

    var DecompressOggPath = Path.Combine(ModeProject, "Content", "Audio", "Decompress.ogg");
    var CompressedOggPath = Path.Combine(ModeProject, "Content", "Audio", "Compressed.ogg");
    var StreamOggPath = Path.Combine(ModeProject, "Content", "Audio", "StreamBgm.ogg");
    File.WriteAllBytes(DecompressOggPath, BgmBytes);
    File.WriteAllBytes(CompressedOggPath, BgmBytes);
    File.WriteAllBytes(StreamOggPath, BgmBytes);

    File.WriteAllText(Path.Combine(ModeProject, "Content", "Audio", "Decompress.saudio"),
        new AudioClipAsset("project://audio/decompress", "Decompress", "Audio/Decompress.ogg",
            AudioBus.Sfx, 1.0f, false, AudioLoadMode.DecompressOnLoad).Serialize());
    File.WriteAllText(Path.Combine(ModeProject, "Content", "Audio", "Compressed.saudio"),
        new AudioClipAsset("project://audio/compressed", "Compressed", "Audio/Compressed.ogg",
            AudioBus.Sfx, 1.0f, false, AudioLoadMode.CompressedInMemory).Serialize());
    File.WriteAllText(Path.Combine(ModeProject, "Content", "Audio", "StreamBgm.saudio"),
        new AudioClipAsset("project://audio/stream-bgm", "StreamBgm", "Audio/StreamBgm.ogg",
            AudioBus.Music, 1.0f, true, AudioLoadMode.Stream).Serialize());

    File.WriteAllText(Path.Combine(ModeProject, "Content", "Assets", "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            { "id": "audio/decompress", "type": "Audio", "name": "Decompress", "path": "Audio/Decompress.saudio" },
            { "id": "audio/compressed", "type": "Audio", "name": "Compressed", "path": "Audio/Compressed.saudio" },
            { "id": "audio/stream-bgm", "type": "Audio", "name": "StreamBgm", "path": "Audio/StreamBgm.saudio" }
          ]
        }
        """);
    var ModeManifest = Path.Combine(ModeProject, "LoadMode.sharpproject");
    File.WriteAllText(ModeManifest, """
        {
          "schemaVersion": 3,
          "projectId": "audio-load-mode-test",
          "engine": { "id": "SharpEngine", "version": "0.2.0-dev", "association": "audio-load-mode-test", "manifest": "engine.json" },
          "modules": [],
          "plugins": [],
          "disabledPlugins": [],
          "assets": { "manifest": "Content/Assets/assets.json" }
        }
        """);

    var ModeRegistry = AssetRegistry.Load(Root, ModeProject, ModeManifest);
    using var ModeMixer = new AudioRuntimeService(ModeRegistry);
    var ProbeBlock = new float[256 * 2];

    // 5a. DecompressOnLoad: cached PCM, StreamingVoiceCount == 0
    var DecompressVoice = ModeMixer.PlayClip("project://audio/decompress", AudioBus.Sfx, Volume: 1.0f);
    Check(DecompressVoice.IsValid && ModeMixer.Describe().ActiveVoiceCount == 1 && ModeMixer.Describe().StreamingVoiceCount == 0,
        "DecompressOnLoad .ogg must play as cached PCM voice with StreamingVoiceCount == 0");
    ModeMixer.RenderAudioBlock(ProbeBlock, 48000);
    Check(ProbeBlock.Any(Sample => MathF.Abs(Sample) > 0.05f),
        "DecompressOnLoad .ogg voice must render non-zero audio");
    ModeMixer.StopVoice(DecompressVoice);

    // 5b. CompressedInMemory: cached compressed bytes, MemoryStream-backed streaming voice (works even after file deletion!)
    var CompressedVoice1 = ModeMixer.PlayClip("project://audio/compressed", AudioBus.Sfx, Volume: 1.0f);
    Check(CompressedVoice1.IsValid && ModeMixer.Describe().StreamingVoiceCount == 1,
        "CompressedInMemory .ogg must play via MemoryStream-backed streaming voice");
    ModeMixer.RenderAudioBlock(ProbeBlock, 48000);
    Check(ProbeBlock.Any(Sample => MathF.Abs(Sample) > 0.05f),
        "CompressedInMemory .ogg voice must render non-zero audio");
    ModeMixer.StopVoice(CompressedVoice1);

    File.Delete(CompressedOggPath);
    var CompressedVoice2 = ModeMixer.PlayClip("project://audio/compressed", AudioBus.Sfx, Volume: 1.0f);
    Check(CompressedVoice2.IsValid && ModeMixer.Describe().StreamingVoiceCount == 1,
        "CompressedInMemory .ogg must replay from cached compressed bytes without re-reading disk");
    ModeMixer.RenderAudioBlock(ProbeBlock, 48000);
    Check(ProbeBlock.Any(Sample => MathF.Abs(Sample) > 0.05f),
        "Second CompressedInMemory playback must render non-zero audio");
    ModeMixer.StopVoice(CompressedVoice2);

    // 5c. Stream: file-backed streaming voice, zero full-file cache, OS file handle released immediately on StopVoice
    var StreamVoice = ModeMixer.PlayClip("project://audio/stream-bgm", AudioBus.Music, Volume: 1.0f, Loop: true);
    Check(StreamVoice.IsValid && ModeMixer.Describe().StreamingVoiceCount == 1,
        "Stream .ogg must play via file-backed streaming voice");
    ModeMixer.RenderAudioBlock(ProbeBlock, 48000);
    Check(ProbeBlock.Any(Sample => MathF.Abs(Sample) > 0.05f),
        "Stream .ogg voice must render non-zero audio");
    ModeMixer.StopVoice(StreamVoice);
    Check(ModeMixer.Describe().StreamingVoiceCount == 0,
        "Stopping Stream .ogg voice must decrement StreamingVoiceCount to 0");

    // Deleting the file immediately proves zero leaked OS FileStream handles on Windows!
    File.Delete(StreamOggPath);
    Check(!File.Exists(StreamOggPath),
        "Stopping Stream .ogg voice must immediately release OS file handle so file can be deleted");
    var StreamAfterDelete = ModeMixer.PlayClip("project://audio/stream-bgm", AudioBus.Music, Volume: 1.0f, Loop: true);
    Check(!StreamAfterDelete.IsValid,
        "Stream loadMode must not cache full audio in memory after source file is removed");
}

void RunCookOggTests(string Root, string TempRoot)
{
    var CookDll = Path.Combine(Root, "Tools", "ProjectCook", "bin", "Debug", "net8.0", "SharpEngine.ProjectCook.dll");
    if (!File.Exists(CookDll))
    {
        var CookCsproj = Path.Combine(Root, "Tools", "ProjectCook", "SharpEngine.ProjectCook.csproj");
        var BuildResult = RunProcess("dotnet", ["build", CookCsproj, "-c", "Debug"], Root);
        Check(BuildResult.ExitCode == 0 && File.Exists(CookDll),
            $"ProjectCook must build for OGG cook validation: {BuildResult.Output}{BuildResult.Errors}");
    }

    var CookProject = Path.Combine(TempRoot, "CookOggProject");
    Directory.CreateDirectory(Path.Combine(CookProject, "Content", "Audio"));
    Directory.CreateDirectory(Path.Combine(CookProject, "Content", "Assets"));
    Directory.CreateDirectory(Path.Combine(CookProject, "Content", "Worlds"));

    var BgmBytes = OggFixture.CreateBgm48kStereoBytes();
    var BgmSha = Convert.ToHexString(SHA256.HashData(BgmBytes));
    File.WriteAllBytes(Path.Combine(CookProject, "Content", "Audio", "Bgm.ogg"), BgmBytes);
    var BgmDescriptor = new AudioClipAsset(
        "project://audio/bgm-ogg",
        "Bgm Ogg",
        "Audio/Bgm.ogg",
        AudioBus.Music,
        0.9f,
        true,
        AudioLoadMode.Stream,
        BgmSha);
    File.WriteAllText(Path.Combine(CookProject, "Content", "Audio", "Bgm.saudio"), BgmDescriptor.Serialize());

    var RawClipBytes = OggFixture.CreateClip44kStereoBytes();
    File.WriteAllBytes(Path.Combine(CookProject, "Content", "Audio", "RawClip.ogg"), RawClipBytes);

    var Components = ComponentRegistry.CreateBuiltin();
    var World = new SceneData
    {
        WorldId = "cook_ogg_world",
        Name = "Cook Ogg World",
    };
    var Cam = World.CreateEntity(Components, "MainCamera");
    World.AddComponent(Components, Cam.EntityId, "engine.camera");
    World.ActiveCameraId = Cam.EntityId;

    var MusicEntity = World.CreateEntity(Components, "BgmEmitter");
    var SourceComp = World.AddComponent(Components, MusicEntity.EntityId, "engine.audio-source")
        .Single(Item => Item.TypeId == "engine.audio-source");
    SourceComp.State["Clip"] = "project://audio/bgm-ogg";
    SourceComp.State["Bus"] = "Music";
    SourceComp.State["Loop"] = true;
    SourceComp.State["PlayOnStart"] = true;
    File.WriteAllText(Path.Combine(CookProject, "Content", "Worlds", "Main.sworld"), World.Serialize());

    File.WriteAllText(Path.Combine(CookProject, "Content", "Assets", "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            { "id": "worlds/main", "type": "World", "name": "Main", "path": "Worlds/Main.sworld" },
            { "id": "audio/bgm-ogg", "type": "Audio", "name": "Bgm Ogg", "path": "Audio/Bgm.saudio" },
            { "id": "audio/raw-ogg", "type": "Audio", "name": "Raw Ogg", "path": "Audio/RawClip.ogg" }
          ]
        }
        """);

    var ManifestPath = Path.Combine(CookProject, "CookOgg.sharpproject");
    File.WriteAllText(ManifestPath, """
        {
          "schemaVersion": 3,
          "projectId": "cook-ogg-test",
          "engine": { "id": "SharpEngine", "version": "0.2.0-dev", "association": "cook-ogg-test", "manifest": "engine.json" },
          "modules": [],
          "plugins": [],
          "disabledPlugins": [],
          "assets": { "manifest": "Content/Assets/assets.json" },
          "world": { "startup": "Content/Worlds/Main.sworld" }
        }
        """);

    var ManifestHash = CookBundleRuntime.ComputeFileSha256Hex(ManifestPath);
    var ModulesDir = Path.Combine(CookProject, "Binaries", "Win64", "Debug", "Game");
    Directory.CreateDirectory(ModulesDir);
    var RuntimeModulesJson = new JsonObject
    {
        ["schemaVersion"] = 2,
        ["platform"] = "Win64",
        ["configuration"] = "Debug",
        ["target"] = "Game",
        ["engineId"] = "SharpEngine",
        ["engineVersion"] = "0.2.0-dev",
        ["projectManifestHash"] = ManifestHash,
        ["files"] = new JsonArray(),
        ["modules"] = new JsonArray(),
    };
    File.WriteAllText(Path.Combine(ModulesDir, "modules.runtime.json"),
        RuntimeModulesJson.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
        }));

    // 1. Positive cook: .saudio + .ogg sidecar AND legacy raw .ogg
    var CookOutDir = Path.Combine(TempRoot, "CookOggOut");
    var CookOk = RunProcess("dotnet",
    [
        CookDll,
        "cook",
        ManifestPath,
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", Root,
        "--additional-root", "project://audio/raw-ogg",
        "--output", CookOutDir,
    ], Root);
    Check(CookOk.ExitCode == 0,
        $"ProjectCook must cook .saudio OGG and legacy raw .ogg cleanly: {CookOk.Output}{CookOk.Errors}");

    var CookedBgmDescriptorPath = Path.Combine(CookOutDir, "Project", "Content", "Audio", "Bgm.saudio");
    var CookedBgmOggPath = Path.Combine(CookOutDir, "Project", "Content", "Audio", "Bgm.ogg");
    var CookedRawOggPath = Path.Combine(CookOutDir, "Project", "Content", "Audio", "RawClip.ogg");
    var CookedManifestPath = Path.Combine(CookOutDir, "cook-manifest.json");
    Check(File.Exists(CookedManifestPath) &&
        File.Exists(CookedBgmDescriptorPath) &&
        File.Exists(CookedBgmOggPath) &&
        File.Exists(CookedRawOggPath),
        "Cook output must contain cook-manifest.json, cooked Bgm.saudio, sidecar Bgm.ogg, and legacy RawClip.ogg");
    Check(File.ReadAllBytes(CookedBgmOggPath).SequenceEqual(BgmBytes) &&
        File.ReadAllBytes(CookedRawOggPath).SequenceEqual(RawClipBytes),
        "Cooked .ogg sidecar and legacy .ogg bytes must match source verbatim");

    // 2. Negative cook: corrupt .ogg must be rejected with SECOOK_ASSET_INVALID
    File.WriteAllBytes(Path.Combine(CookProject, "Content", "Audio", "RawClip.ogg"), OggFixture.CreateCorruptOggBytes());
    var CookFailOutDir = Path.Combine(TempRoot, "CookOggFailOut");
    var CookFail = RunProcess("dotnet",
    [
        CookDll,
        "cook",
        ManifestPath,
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", Root,
        "--additional-root", "project://audio/raw-ogg",
        "--output", CookFailOutDir,
    ], Root);
    Check(CookFail.ExitCode != 0 &&
        CookFail.Errors.Contains("SECOOK_ASSET_INVALID", StringComparison.Ordinal),
        $"ProjectCook must reject corrupt .ogg with SECOOK_ASSET_INVALID; got exit={CookFail.ExitCode} err={CookFail.Errors}");
}

static (int ExitCode, string Output, string Errors) RunProcess(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    var StartInfo = new ProcessStartInfo
    {
        FileName = FileName,
        WorkingDirectory = WorkingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
    };
    for (var Index = 0; Index < Arguments.Count; Index++)
    {
        StartInfo.ArgumentList.Add(Arguments[Index]);
    }
    using var Process = System.Diagnostics.Process.Start(StartInfo)
        ?? throw new InvalidOperationException($"Failed to start process '{FileName}'");
    var Output = Process.StandardOutput.ReadToEnd();
    var Errors = Process.StandardError.ReadToEnd();
    Process.WaitForExit();
    return (Process.ExitCode, Output, Errors);
}

sealed class TrackingAudioStreamSource : IAudioStreamSource
{
    private readonly IAudioStreamSource Inner;

    public TrackingAudioStreamSource(IAudioStreamSource Inner)
    {
        this.Inner = Inner;
    }

    public int ReadCalls
    {
        get;
        private set;
    }

    public int ResetCount
    {
        get;
        private set;
    }

    public int DisposeCount
    {
        get;
        private set;
    }

    public int MaxSingleReadFrames
    {
        get;
        private set;
    }

    public int SampleRate
    {
        get
        {
            return Inner.SampleRate;
        }
    }

    public int Channels
    {
        get
        {
            return Inner.Channels;
        }
    }

    public long TotalFrames
    {
        get
        {
            return Inner.TotalFrames;
        }
    }

    public long FramePosition
    {
        get
        {
            return Inner.FramePosition;
        }
    }

    public int ReadFrames(Span<float> InterleavedBuffer)
    {
        ReadCalls++;
        var RequestedFrames = InterleavedBuffer.Length / Channels;
        if (RequestedFrames > MaxSingleReadFrames)
        {
            MaxSingleReadFrames = RequestedFrames;
        }
        return Inner.ReadFrames(InterleavedBuffer);
    }

    public void Reset()
    {
        ResetCount++;
        Inner.Reset();
    }

    public void Dispose()
    {
        DisposeCount++;
        Inner.Dispose();
    }
}
