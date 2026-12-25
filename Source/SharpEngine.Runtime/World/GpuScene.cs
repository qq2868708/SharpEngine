using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Particles;
using SharpEngine.UI;

namespace SharpEngine.World;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct GpuSceneVertex(
    Vector3 Position,
    Vector3 Normal,
    Vector2 TexCoord,
    Vector4 Tangent,
    uint BoneIndex0,
    uint BoneIndex1,
    uint BoneIndex2,
    uint BoneIndex3,
    uint BoneIndex4,
    uint BoneIndex5,
    uint BoneIndex6,
    uint BoneIndex7,
    uint BoneIndex8,
    uint BoneIndex9,
    uint BoneIndex10,
    uint BoneIndex11,
    Vector4 BoneWeights,
    Vector4 BoneWeights1,
    Vector4 BoneWeights2)
{
    public uint BoneIndex(int Index)
    {
        return Index switch
        {
            0 => BoneIndex0,
            1 => BoneIndex1,
            2 => BoneIndex2,
            3 => BoneIndex3,
            4 => BoneIndex4,
            5 => BoneIndex5,
            6 => BoneIndex6,
            7 => BoneIndex7,
            8 => BoneIndex8,
            9 => BoneIndex9,
            10 => BoneIndex10,
            11 => BoneIndex11,
            _ => throw new ArgumentOutOfRangeException(nameof(Index)),
        };
    }

    public float BoneWeight(int Index)
    {
        return Index switch
        {
            >= 0 and < 4 => BoneWeights[Index],
            >= 4 and < 8 => BoneWeights1[Index - 4],
            >= 8 and < 12 => BoneWeights2[Index - 8],
            _ => throw new ArgumentOutOfRangeException(nameof(Index)),
        };
    }
}

public sealed record GpuMeshSection(
    int FirstIndex,
    int IndexCount,
    IReadOnlyList<int> BoneMap);

public sealed record GpuBvhNode(
    Vector3 Minimum,
    Vector3 Maximum,
    int Left,
    int Right,
    int FirstTriangle,
    int TriangleCount);

internal readonly record struct GpuBoneBounds(
    int BoneIndex,
    Vector3 Minimum,
    Vector3 Maximum);

internal sealed record GpuSkinnedBounds(
    GpuBoneBounds[] Bones,
    bool HasUnweighted,
    Vector3 UnweightedMinimum,
    Vector3 UnweightedMaximum);

public sealed class GpuMeshPayload
{
    private readonly GpuSceneVertex[] VertexData;
    private readonly uint[] IndexData;
    private readonly GpuMeshSection[] SectionData;
    private readonly Lazy<GpuSkinnedBounds> SkinnedBoundsCache;

    internal GpuMeshPayload(string AssetId, string ContentHash, bool Skinned,
        string? DefaultMaterial,
        GpuSceneVertex[] Vertices, uint[] Indices, GpuMeshSection[] Sections,
        GpuBvhNode[] BvhNodes, int[] BvhTriangles, Vector3 Minimum, Vector3 Maximum)
    {
        this.AssetId = AssetId;
        this.ContentHash = ContentHash;
        this.Skinned = Skinned;
        this.DefaultMaterial = DefaultMaterial;
        VertexData = Vertices;
        IndexData = Indices;
        SectionData = Sections;
        var HashBytes = Convert.FromHexString(ContentHash);
        ResourceIdHigh = BitConverter.ToUInt64(HashBytes, 0);
        ResourceIdLow = BitConverter.ToUInt64(HashBytes, sizeof(ulong));
        this.BvhNodes = BvhNodes;
        this.BvhTriangles = BvhTriangles;
        this.Minimum = Minimum;
        this.Maximum = Maximum;
        SkinnedBoundsCache = new Lazy<GpuSkinnedBounds>(ComputeSkinnedBounds);
    }

    public string AssetId
    {
        get;
    }

    public string ContentHash
    {
        get;
    }

    public string ResourceKey
    {
        get
        {
            return AssetId + "@" + ContentHash;
        }
    }

    public bool Skinned
    {
        get;
    }

    public string? DefaultMaterial
    {
        get;
    }

    public IReadOnlyList<GpuSceneVertex> Vertices
    {
        get
        {
            return VertexData;
        }
    }

    public IReadOnlyList<uint> Indices
    {
        get
        {
            return IndexData;
        }
    }

    public IReadOnlyList<GpuMeshSection> Sections
    {
        get
        {
            return SectionData;
        }
    }

    public ulong ResourceIdHigh
    {
        get;
    }

    public ulong ResourceIdLow
    {
        get;
    }

    public IReadOnlyList<GpuBvhNode> BvhNodes
    {
        get;
    }

    public IReadOnlyList<int> BvhTriangles
    {
        get;
    }

    public Vector3 Minimum
    {
        get;
    }

    public Vector3 Maximum
    {
        get;
    }

    internal ReadOnlySpan<GpuSceneVertex> VertexSpan
    {
        get
        {
            return VertexData;
        }
    }

    internal ReadOnlySpan<GpuMeshSection> SectionSpan
    {
        get
        {
            return SectionData;
        }
    }

    internal GpuSkinnedBounds GetSkinnedBounds()
    {
        return SkinnedBoundsCache.Value;
    }

    private GpuSkinnedBounds ComputeSkinnedBounds()
    {
        var BoneExtents = new Dictionary<int, (Vector3 Min, Vector3 Max)>();
        var HasUnweighted = false;
        var UnweightedMin = new Vector3(float.MaxValue);
        var UnweightedMax = new Vector3(float.MinValue);
        for (var SectionIndex = 0; SectionIndex < SectionData.Length; SectionIndex++)
        {
            var Section = SectionData[SectionIndex];
            var Start = Math.Max(0, Section.FirstIndex);
            var End = Math.Min(Start + Section.IndexCount, VertexData.Length);
            for (var VertexIndex = Start; VertexIndex < End; VertexIndex++)
            {
                var Vertex = VertexData[VertexIndex];
                var Position = Vertex.Position;
                var TotalWeight = 0.0f;
                for (var Item = 0; Item < SkeletalMeshAsset.MaximumInfluences; Item++)
                {
                    var Weight = Vertex.BoneWeight(Item);
                    if (Weight <= 0.0f)
                    {
                        continue;
                    }
                    TotalWeight += Weight;
                    var LocalBone = (int)Vertex.BoneIndex(Item);
                    var GlobalBone = LocalBone >= 0 && LocalBone < Section.BoneMap.Count
                        ? Section.BoneMap[LocalBone]
                        : LocalBone;
                    var HasBone = BoneExtents.TryGetValue(GlobalBone, out var Extent);
                    if (HasBone)
                    {
                        BoneExtents[GlobalBone] = (
                            Vector3.Min(Extent.Min, Position),
                            Vector3.Max(Extent.Max, Position));
                    }
                    else
                    {
                        BoneExtents[GlobalBone] = (Position, Position);
                    }
                }
                if (TotalWeight <= 0.0f)
                {
                    UnweightedMin = Vector3.Min(UnweightedMin, Position);
                    UnweightedMax = Vector3.Max(UnweightedMax, Position);
                    HasUnweighted = true;
                }
            }
        }
        var Bones = BoneExtents
            .OrderBy(Pair => Pair.Key)
            .Select(Pair => new GpuBoneBounds(Pair.Key, Pair.Value.Min, Pair.Value.Max))
            .ToArray();
        return new GpuSkinnedBounds(Bones, HasUnweighted, UnweightedMin, UnweightedMax);
    }
}

public sealed class GpuTexturePayload
{
    private readonly byte[] PixelData;

    internal GpuTexturePayload(DecodedTextureAsset Decoded)
    {
        ArgumentNullException.ThrowIfNull(Decoded);
        AssetId = Decoded.Asset.AssetId;
        ContentHash = Decoded.ContentHash;
        ResourceIdHigh = Decoded.ResourceIdHigh;
        ResourceIdLow = Decoded.ResourceIdLow;
        Width = Decoded.Image.Width;
        Height = Decoded.Image.Height;
        ColorSpace = Decoded.Asset.ColorSpace;
        WrapU = Decoded.Asset.WrapU;
        WrapV = Decoded.Asset.WrapV;
        Filter = Decoded.Asset.Filter;
        GenerateMipmaps = Decoded.Asset.GenerateMipmaps;
        PixelData = Decoded.Image.RgbaPixels;
    }

    public string AssetId
    {
        get;
    }

    public string ContentHash
    {
        get;
    }

    public string ResourceKey
    {
        get
        {
            return AssetId + "@" + ContentHash;
        }
    }

    public ulong ResourceIdHigh
    {
        get;
    }

    public ulong ResourceIdLow
    {
        get;
    }

    public int Width
    {
        get;
    }

    public int Height
    {
        get;
    }

    public TextureColorSpace ColorSpace
    {
        get;
    }

    public TextureWrapMode WrapU
    {
        get;
    }

    public TextureWrapMode WrapV
    {
        get;
    }

    public TextureFilterMode Filter
    {
        get;
    }

    public bool GenerateMipmaps
    {
        get;
    }

    internal ReadOnlySpan<byte> PixelSpan
    {
        get
        {
            return PixelData;
        }
    }

    public long ByteCount
    {
        get
        {
            return PixelData.LongLength;
        }
    }
}

public readonly record struct GpuDirectionalLight(
    Vector3 Direction,
    Vector3 Radiance,
    bool CastShadows = true,
    float ShadowBias = 0.0015f,
    float ShadowNormalBias = 0.02f);

public readonly record struct GpuPointLight(
    Vector3 Position,
    float Range,
    Vector3 Radiance);

public readonly record struct GpuSpotLight(
    Vector3 Position,
    float Range,
    Vector3 Direction,
    float InnerConeCos,
    Vector3 Radiance,
    float OuterConeCos);

public readonly record struct GpuEnvironmentSettings(
    bool RenderSkyDome = false,
    Vector3 SkyZenithColor = default,
    Vector3 SkyHorizonColor = default,
    Vector3 SkyGroundColor = default,
    bool FogEnabled = false,
    Vector3 FogColor = default,
    float FogStart = 20.0f,
    float FogDensity = 0.015f)
{
    public static GpuEnvironmentSettings Default
    {
        get
        {
            return new GpuEnvironmentSettings(
                RenderSkyDome: false,
                SkyZenithColor: new Vector3(0.16f, 0.34f, 0.68f),
                SkyHorizonColor: new Vector3(0.62f, 0.76f, 0.90f),
                SkyGroundColor: new Vector3(0.18f, 0.17f, 0.16f),
                FogEnabled: false,
                FogColor: new Vector3(0.62f, 0.76f, 0.90f),
                FogStart: 20.0f,
                FogDensity: 0.015f);
        }
    }
}

public readonly record struct GpuPostProcessSettings(
    ToneMappingMode ToneMappingMode = ToneMappingMode.AcesFilmic,
    float Exposure = 1.0f,
    bool BloomEnabled = false,
    float BloomThreshold = 1.0f,
    float BloomIntensity = 0.25f,
    float BloomRadius = 1.0f,
    bool SsaoEnabled = false,
    float SsaoRadius = 0.5f,
    float SsaoIntensity = 0.8f,
    float SsaoBias = 0.025f,
    float VignetteIntensity = 0.0f,
    float IblIntensity = 1.0f)
{
    public static GpuPostProcessSettings Default
    {
        get
        {
            return new GpuPostProcessSettings(
                ToneMappingMode: ToneMappingMode.AcesFilmic,
                Exposure: 1.0f,
                BloomEnabled: false,
                BloomThreshold: 1.0f,
                BloomIntensity: 0.25f,
                BloomRadius: 1.0f,
                SsaoEnabled: false,
                SsaoRadius: 0.5f,
                SsaoIntensity: 0.8f,
                SsaoBias: 0.025f,
                VignetteIntensity: 0.0f,
                IblIntensity: 1.0f);
        }
    }
}

public sealed record GpuSceneInstance(
    string EntityId,
    string ComponentId,
    GpuMeshPayload Mesh,
    Matrix4x4 Model,
    Vector4 Color,
    IReadOnlyList<Matrix4x4> SkinMatrices,
    bool Selected,
    float Metallic = 0.0f,
    float Roughness = 0.7f,
    float NormalScale = 1.0f,
    GpuTexturePayload? AlbedoTexture = null,
    GpuTexturePayload? NormalTexture = null,
    GpuTexturePayload? MetallicRoughnessTexture = null,
    bool CastShadow = true,
    MaterialBlendMode BlendMode = MaterialBlendMode.Opaque,
    bool Unlit = false,
    Vector3 EmissiveColor = default,
    float EmissiveIntensity = 0.0f);

public sealed record GpuSceneFrame(
    UiRect Bounds,
    Matrix4x4 ViewProjection,
    Vector3 SkyRadiance,
    IReadOnlyList<GpuDirectionalLight> Lights,
    IReadOnlyList<GpuSceneInstance> Instances,
    int EntityCount,
    string CameraId,
    IReadOnlyList<string> Diagnostics,
    Vector3 CameraPosition = default,
    IReadOnlyList<GpuPointLight>? PointLights = null,
    IReadOnlyList<GpuSpotLight>? SpotLights = null,
    Matrix4x4 ShadowViewProjection = default,
    bool ShadowEnabled = false,
    uint ShadowMapSize = 2048u,
    float ShadowNormalBias = 0.02f,
    GpuEnvironmentSettings Environment = default,
    GpuPostProcessSettings? PostProcess = null)
{
    public IReadOnlyList<GpuPointLight> PointLights
    {
        get;
        init;
    } = PointLights ?? Array.Empty<GpuPointLight>();

    public IReadOnlyList<GpuSpotLight> SpotLights
    {
        get;
        init;
    } = SpotLights ?? Array.Empty<GpuSpotLight>();
}

public sealed record GpuPayloadCacheSnapshot(
    ulong Hits,
    ulong Misses,
    ulong Rebuilds,
    int ResidentPayloads,
    long ResidentBytes);

public static class GpuSceneBuilder
{
    public const int PayloadVersion = 4;
    public const int MaximumBonesPerSection = 256;
    public const uint DefaultShadowMapSize = 2048u;

    private sealed class PayloadStore(AssetRegistry Assets)
    {
        private const uint CacheMagic = 0x55475053;
        private readonly Dictionary<string, GpuMeshPayload> Payloads =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SourceEntry> Sources =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TextureSourceEntry> Textures =
            new(StringComparer.OrdinalIgnoreCase);
        private ulong Hits;
        private ulong Misses;
        private ulong Rebuilds;

        public GpuMeshPayload Static(string AssetId)
        {
            var Cached = Source(AssetId);
            if (Cached is not null)
            {
                Hits++;
                return Cached;
            }
            var Mesh = AssetContent.LoadStaticMesh(Assets, AssetId);
            var HashValue = HashStatic(Mesh);
            var Payload = Get(AssetId, HashValue, () => BuildStatic(Mesh));
            Remember(AssetId, Payload);
            return Payload;
        }

        public GpuMeshPayload Skeletal(string AssetId)
        {
            var Cached = Source(AssetId);
            if (Cached is not null)
            {
                Hits++;
                return Cached;
            }
            var Mesh = AssetContent.LoadSkeletalMesh(Assets, AssetId);
            var HashValue = HashSkeletal(Mesh);
            var Payload = Get(AssetId, HashValue, () => BuildSkeletal(Mesh));
            Remember(AssetId, Payload);
            return Payload;
        }

        public GpuTexturePayload Texture(string AssetId)
        {
            var Cached = CachedTexture(AssetId);
            if (Cached is not null)
            {
                return Cached;
            }
            var Descriptor = Assets.Find(AssetId) ?? throw new KeyNotFoundException(
                $"Asset was not registered: '{AssetId}'");
            var DescriptorPath = Assets.ResolvePath(Descriptor) ?? throw new InvalidDataException(
                $"Asset '{AssetId}' has no resolved path");
            var Decoded = AssetContent.LoadDecodedTexture(Assets, AssetId);
            var Payload = new GpuTexturePayload(Decoded);
            var DescriptorInfo = new FileInfo(DescriptorPath);
            var ImageInfo = new FileInfo(Decoded.ResolvedImagePath);
            Textures[AssetId] = new TextureSourceEntry(
                DescriptorPath,
                DescriptorInfo.Length,
                DescriptorInfo.LastWriteTimeUtc,
                Decoded.ResolvedImagePath,
                ImageInfo.Length,
                ImageInfo.LastWriteTimeUtc,
                Payload);
            return Payload;
        }

        public GpuPayloadCacheSnapshot Snapshot()
        {
            var Bytes = Payloads.Values.Sum(PayloadBytes);
            return new GpuPayloadCacheSnapshot(Hits, Misses, Rebuilds, Payloads.Count, Bytes);
        }

        private GpuTexturePayload? CachedTexture(string AssetId)
        {
            var HasEntry = Textures.TryGetValue(AssetId, out var Entry);
            if (!HasEntry || Entry is null)
            {
                return null;
            }
            var Descriptor = Assets.Find(AssetId);
            var DescriptorPath = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
            if (DescriptorPath is null || !File.Exists(DescriptorPath) || !File.Exists(Entry.ImagePath))
            {
                Textures.Remove(AssetId);
                return null;
            }
            var DescriptorInfo = new FileInfo(DescriptorPath);
            var ImageInfo = new FileInfo(Entry.ImagePath);
            if (!string.Equals(Entry.DescriptorPath, DescriptorPath, StringComparison.OrdinalIgnoreCase) ||
                Entry.DescriptorLength != DescriptorInfo.Length ||
                Entry.DescriptorWriteUtc != DescriptorInfo.LastWriteTimeUtc ||
                Entry.ImageLength != ImageInfo.Length ||
                Entry.ImageWriteUtc != ImageInfo.LastWriteTimeUtc)
            {
                Textures.Remove(AssetId);
                return null;
            }
            return Entry.Payload;
        }

        private GpuMeshPayload Get(string AssetId, string HashValue,
            Func<GpuMeshPayload> Build)
        {
            var Key = AssetId + "@" + HashValue;
            var HasExisting = Payloads.TryGetValue(Key, out var Existing);
            if (HasExisting && Existing is not null)
            {
                Hits++;
                return Existing;
            }
            Misses++;
            var FilePath = CachePath(HashValue);
            GpuMeshPayload Payload;
            var WriteRequired = !File.Exists(FilePath);
            try
            {
                Payload = WriteRequired ? Build() : Read(FilePath, AssetId, HashValue);
            }
            catch (Exception Exception) when (Exception is IOException or
                InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
            {
                Payload = Build();
                WriteRequired = true;
            }
            if (WriteRequired)
            {
                Rebuilds++;
                Write(FilePath, Payload);
            }
            Payloads[Key] = Payload;
            return Payload;
        }

        private GpuMeshPayload? Source(string AssetId)
        {
            var HasEntry = Sources.TryGetValue(AssetId, out var Entry);
            if (!HasEntry || Entry is null)
            {
                return null;
            }
            var Descriptor = Assets.Find(AssetId);
            var PathValue = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
            if (PathValue is null || !File.Exists(PathValue))
            {
                Sources.Remove(AssetId);
                return null;
            }
            var Info = new FileInfo(PathValue);
            if (!string.Equals(Entry.Path, PathValue, StringComparison.OrdinalIgnoreCase) ||
                Entry.Length != Info.Length || Entry.LastWriteUtc != Info.LastWriteTimeUtc)
            {
                Sources.Remove(AssetId);
                return null;
            }
            return Entry.Payload;
        }

        private void Remember(string AssetId, GpuMeshPayload Payload)
        {
            var Descriptor = Assets.Find(AssetId);
            var PathValue = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
            if (PathValue is null || !File.Exists(PathValue))
            {
                return;
            }
            var Info = new FileInfo(PathValue);
            Sources[AssetId] = new SourceEntry(PathValue, Info.Length, Info.LastWriteTimeUtc,
                Payload);
        }

        private string CachePath(string HashValue)
        {
            var Root = Assets.ProjectRoot ?? Assets.EngineRoot;
            return Path.Combine(Root, "Intermediate", "RenderCache",
                HashValue.ToLowerInvariant() + ".sgpumesh");
        }

        private static void Write(string PathValue, GpuMeshPayload Payload)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathValue)!);
            var Temporary = PathValue + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var Stream = new FileStream(Temporary, FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                using (var Writer = new BinaryWriter(Stream, Encoding.UTF8, leaveOpen: false))
                {
                    Writer.Write(CacheMagic);
                    Writer.Write(PayloadVersion);
                    Writer.Write(Payload.AssetId);
                    Writer.Write(Payload.ContentHash);
                    Writer.Write(Payload.Skinned);
                    Writer.Write(Payload.DefaultMaterial ?? string.Empty);
                    WriteVector3(Writer, Payload.Minimum);
                    WriteVector3(Writer, Payload.Maximum);
                    Writer.Write(Payload.Vertices.Count);
                    foreach (var Vertex in Payload.Vertices)
                    {
                        WriteVector3(Writer, Vertex.Position);
                        WriteVector3(Writer, Vertex.Normal);
                        WriteVector2(Writer, Vertex.TexCoord);
                        WriteVector4(Writer, Vertex.Tangent);
                        for (var Item = 0; Item < SkeletalMeshAsset.MaximumInfluences; Item++)
                        {
                            Writer.Write(Vertex.BoneIndex(Item));
                        }
                        for (var Item = 0; Item < SkeletalMeshAsset.MaximumInfluences; Item++)
                        {
                            Writer.Write(Vertex.BoneWeight(Item));
                        }
                    }
                    Writer.Write(Payload.Indices.Count);
                    foreach (var Index in Payload.Indices)
                    {
                        Writer.Write(Index);
                    }
                    Writer.Write(Payload.Sections.Count);
                    foreach (var Section in Payload.Sections)
                    {
                        Writer.Write(Section.FirstIndex);
                        Writer.Write(Section.IndexCount);
                        Writer.Write(Section.BoneMap.Count);
                        foreach (var Bone in Section.BoneMap)
                        {
                            Writer.Write(Bone);
                        }
                    }
                    Writer.Write(Payload.BvhNodes.Count);
                    foreach (var Node in Payload.BvhNodes)
                    {
                        WriteVector3(Writer, Node.Minimum);
                        WriteVector3(Writer, Node.Maximum);
                        Writer.Write(Node.Left);
                        Writer.Write(Node.Right);
                        Writer.Write(Node.FirstTriangle);
                        Writer.Write(Node.TriangleCount);
                    }
                    Writer.Write(Payload.BvhTriangles.Count);
                    foreach (var Triangle in Payload.BvhTriangles)
                    {
                        Writer.Write(Triangle);
                    }
                }
                File.Move(Temporary, PathValue, true);
            }
            finally
            {
                if (File.Exists(Temporary))
                {
                    File.Delete(Temporary);
                }
            }
        }

        private static GpuMeshPayload Read(string PathValue, string AssetId,
            string HashValue)
        {
            using var Stream = File.OpenRead(PathValue);
            using var Reader = new BinaryReader(Stream, Encoding.UTF8, leaveOpen: false);
            if (Reader.ReadUInt32() != CacheMagic || Reader.ReadInt32() != PayloadVersion ||
                Reader.ReadString() != AssetId || Reader.ReadString() != HashValue)
            {
                throw new InvalidDataException("GPU payload cache identity mismatch");
            }
            var Skinned = Reader.ReadBoolean();
            var DefaultMaterialValue = Reader.ReadString();
            var DefaultMaterial = DefaultMaterialValue.Length == 0 ? null :
                DefaultMaterialValue;
            var Minimum = ReadVector3(Reader);
            var Maximum = ReadVector3(Reader);
            var Vertices = new GpuSceneVertex[Count(Reader, "vertices")];
            for (var Index = 0; Index < Vertices.Length; Index++)
            {
                var Position = ReadVector3(Reader);
                var Normal = ReadVector3(Reader);
                var TexCoord = ReadVector2(Reader);
                var Tangent = ReadVector4(Reader);
                var Bone0 = Reader.ReadUInt32();
                var Bone1 = Reader.ReadUInt32();
                var Bone2 = Reader.ReadUInt32();
                var Bone3 = Reader.ReadUInt32();
                var Bone4 = Reader.ReadUInt32();
                var Bone5 = Reader.ReadUInt32();
                var Bone6 = Reader.ReadUInt32();
                var Bone7 = Reader.ReadUInt32();
                var Bone8 = Reader.ReadUInt32();
                var Bone9 = Reader.ReadUInt32();
                var Bone10 = Reader.ReadUInt32();
                var Bone11 = Reader.ReadUInt32();
                var Weights = ReadVector4(Reader);
                var Weights1 = ReadVector4(Reader);
                var Weights2 = ReadVector4(Reader);
                Vertices[Index] = new GpuSceneVertex(Position, Normal, TexCoord, Tangent,
                    Bone0, Bone1, Bone2, Bone3,
                    Bone4, Bone5, Bone6, Bone7,
                    Bone8, Bone9, Bone10, Bone11,
                    Weights, Weights1, Weights2);
            }
            var Indices = new uint[Count(Reader, "indices")];
            for (var Index = 0; Index < Indices.Length; Index++)
            {
                Indices[Index] = Reader.ReadUInt32();
            }
            var Sections = new GpuMeshSection[Count(Reader, "sections")];
            for (var Index = 0; Index < Sections.Length; Index++)
            {
                var FirstIndex = Reader.ReadInt32();
                var IndexCount = Reader.ReadInt32();
                var BoneMap = new int[Count(Reader, "bone map")];
                for (var Bone = 0; Bone < BoneMap.Length; Bone++)
                {
                    BoneMap[Bone] = Reader.ReadInt32();
                }
                Sections[Index] = new GpuMeshSection(FirstIndex, IndexCount, BoneMap);
            }
            var Nodes = new GpuBvhNode[Count(Reader, "BVH nodes")];
            for (var Index = 0; Index < Nodes.Length; Index++)
            {
                Nodes[Index] = new GpuBvhNode(ReadVector3(Reader), ReadVector3(Reader),
                    Reader.ReadInt32(), Reader.ReadInt32(), Reader.ReadInt32(),
                    Reader.ReadInt32());
            }
            var Triangles = new int[Count(Reader, "BVH triangles")];
            for (var Index = 0; Index < Triangles.Length; Index++)
            {
                Triangles[Index] = Reader.ReadInt32();
            }
            if (Stream.Position != Stream.Length)
            {
                throw new InvalidDataException("GPU payload cache has trailing data");
            }
            return new GpuMeshPayload(AssetId, HashValue, Skinned, DefaultMaterial, Vertices, Indices, Sections,
                Nodes, Triangles, Minimum, Maximum);
        }

        private static int Count(BinaryReader Reader, string Name)
        {
            var Value = Reader.ReadInt32();
            if (Value < 0 || Value > 100_000_000)
            {
                throw new InvalidDataException($"Invalid GPU payload {Name} count");
            }
            return Value;
        }

        private sealed record SourceEntry(string Path, long Length,
            DateTime LastWriteUtc, GpuMeshPayload Payload);

        private sealed record TextureSourceEntry(
            string DescriptorPath,
            long DescriptorLength,
            DateTime DescriptorWriteUtc,
            string ImagePath,
            long ImageLength,
            DateTime ImageWriteUtc,
            GpuTexturePayload Payload);
    }

    private static readonly ConditionalWeakTable<AssetRegistry, PayloadStore> Stores = new();
    private static readonly GpuMeshPayload UnitQuadPayload = CreateProceduralStaticPayload(
        "engine://procedural/unit-quad",
        [
            new Vector3(-0.5f, -0.5f, 0.0f),
            new Vector3(0.5f, -0.5f, 0.0f),
            new Vector3(0.5f, 0.5f, 0.0f),
            new Vector3(-0.5f, 0.5f, 0.0f),
        ],
        [
            0, 1, 2,
            0, 2, 3,
        ],
        [
            new Vector2(0.0f, 1.0f),
            new Vector2(1.0f, 1.0f),
            new Vector2(1.0f, 0.0f),
            new Vector2(0.0f, 0.0f),
        ]);

    public static GpuSceneFrame BuildFrame(WorldDocument World, UiRect Bounds,
        AssetRegistry Assets, string? SelectedEntityId = null)
    {
        ArgumentNullException.ThrowIfNull(World);
        ArgumentNullException.ThrowIfNull(Assets);
        var Camera = World.ActiveCamera;
        if (Camera is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return new GpuSceneFrame(Bounds, Matrix4x4.Identity, Vector3.Zero, [], [], World.Entities.Count,
                Camera?.Id ?? string.Empty, [], Environment: GpuEnvironmentSettings.Default,
                PostProcess: GpuPostProcessSettings.Default);
        }
        var ViewProjection = SceneRenderer.CameraMatrix(World, Camera, Bounds.Width / Bounds.Height);
        var CameraMatrix = World.WorldMatrix(Camera);
        var CameraPosition = new Vector3(CameraMatrix.M41, CameraMatrix.M42, CameraMatrix.M43);
        var CameraRight = SceneRenderer.WorldDirection(World, Camera, Vector3.UnitX);
        var CameraUp = SceneRenderer.WorldDirection(World, Camera, Vector3.UnitY);
        return BuildSceneFrame(World, Bounds, ViewProjection, CameraPosition, CameraRight, CameraUp,
            Camera.Id, Assets, SelectedEntityId);
    }

    public static GpuSceneFrame BuildPreviewFrame(WorldDocument World, UiRect Bounds,
        SharpEngine.Rendering.Camera3D Camera, AssetRegistry Assets, string? SelectedEntityId = null)
    {
        ArgumentNullException.ThrowIfNull(World);
        ArgumentNullException.ThrowIfNull(Assets);
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return new GpuSceneFrame(Bounds, Matrix4x4.Identity, Vector3.Zero, [], [], World.Entities.Count,
                "viewport-observer", [], Environment: GpuEnvironmentSettings.Default,
                PostProcess: GpuPostProcessSettings.Default);
        }
        var ViewProjection = Camera.ViewProjection(Bounds.Width / Bounds.Height);
        return BuildSceneFrame(World, Bounds, ViewProjection, Camera.Position, Camera.Right, Camera.Up,
            "viewport-observer", Assets, SelectedEntityId);
    }

    public static GpuEnvironmentSettings ResolveEnvironmentSettings(WorldDocument World)
    {
        ArgumentNullException.ThrowIfNull(World);
        var Defaults = GpuEnvironmentSettings.Default;
        foreach (var Entity in World.Entities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            var SkyLights = Entity.Record.Components
                .Where(Component => Component.TypeId == "engine.sky-light" && Component.Enabled)
                .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal);
            foreach (var Component in SkyLights)
            {
                var State = Component.State;
                var RenderSkyDome = ReadOptionalBool(State, "RenderSkyDome", false);
                var FogEnabled = ReadOptionalBool(State, "FogEnabled", false);
                if (!RenderSkyDome && !FogEnabled)
                {
                    continue;
                }
                var ZenithColor = ReadOptionalColor3(State, "ZenithColor", Defaults.SkyZenithColor);
                var HorizonColor = ReadOptionalColor3(State, "HorizonColor", Defaults.SkyHorizonColor);
                var GroundColor = ReadOptionalColor3(State, "GroundColor", Defaults.SkyGroundColor);
                var FogColor = ReadOptionalColor3(State, "FogColor", Defaults.FogColor);
                var FogStart = ReadOptionalFloat(State, "FogStart", Defaults.FogStart);
                var FogDensity = ReadOptionalFloat(State, "FogDensity", Defaults.FogDensity);
                return new GpuEnvironmentSettings(
                    RenderSkyDome,
                    ZenithColor,
                    HorizonColor,
                    GroundColor,
                    FogEnabled,
                    FogColor,
                    FogStart,
                    FogDensity);
            }
        }
        return Defaults;
    }

    public static GpuPostProcessSettings ResolvePostProcessSettings(WorldDocument World)
    {
        ArgumentNullException.ThrowIfNull(World);
        var Defaults = GpuPostProcessSettings.Default;
        foreach (var Entity in World.Entities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            var PostProcessComponents = Entity.Record.Components
                .Where(Component => Component.TypeId == "engine.post-process" && Component.Enabled)
                .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal);
            foreach (var Component in PostProcessComponents)
            {
                var State = Component.State;
                var Mode = ReadOptionalToneMappingMode(State, "ToneMappingMode", ToneMappingMode.AcesFilmic);
                var Exposure = Math.Clamp(ReadOptionalFloat(State, "Exposure", 1.0f), 0.05f, 16.0f);
                var BloomEnabled = ReadOptionalBool(State, "BloomEnabled", true);
                var BloomThreshold = Math.Clamp(ReadOptionalFloat(State, "BloomThreshold", 1.0f), 0.0f, 16.0f);
                var BloomIntensity = Math.Clamp(ReadOptionalFloat(State, "BloomIntensity", 0.25f), 0.0f, 4.0f);
                var BloomRadius = Math.Clamp(ReadOptionalFloat(State, "BloomRadius", 1.0f), 0.1f, 4.0f);
                var SsaoEnabled = ReadOptionalBool(State, "SsaoEnabled", true);
                var SsaoRadius = Math.Clamp(ReadOptionalFloat(State, "SsaoRadius", 0.5f), 0.05f, 5.0f);
                var SsaoIntensity = Math.Clamp(ReadOptionalFloat(State, "SsaoIntensity", 0.8f), 0.0f, 4.0f);
                var SsaoBias = Math.Clamp(ReadOptionalFloat(State, "SsaoBias", 0.025f), 0.001f, 0.5f);
                var VignetteIntensity = Math.Clamp(ReadOptionalFloat(State, "VignetteIntensity", 0.0f), 0.0f, 1.0f);
                var IblIntensity = Math.Clamp(ReadOptionalFloat(State, "IblIntensity", 1.0f), 0.0f, 4.0f);
                return new GpuPostProcessSettings(
                    Mode,
                    Exposure,
                    BloomEnabled,
                    BloomThreshold,
                    BloomIntensity,
                    BloomRadius,
                    SsaoEnabled,
                    SsaoRadius,
                    SsaoIntensity,
                    SsaoBias,
                    VignetteIntensity,
                    IblIntensity);
            }
        }
        return Defaults;
    }

    public static GpuTexturePayload ResolveTexture(AssetRegistry Assets, string AssetId)
    {
        ArgumentNullException.ThrowIfNull(Assets);
        var Store = Stores.GetValue(Assets, Registry => new PayloadStore(Registry));
        return Store.Texture(AssetId);
    }

    public static void InvalidateAssets(AssetRegistry Assets)
    {
        ArgumentNullException.ThrowIfNull(Assets);
        Stores.Remove(Assets);
    }

    public static Matrix4x4 ComputeDirectionalShadowMatrix(
        Vector3 LightDirection,
        IReadOnlyList<GpuSceneInstance> Instances)
    {
        var WorldMin = new Vector3(float.MaxValue);
        var WorldMax = new Vector3(float.MinValue);
        var HasBounds = false;
        foreach (var Instance in Instances)
        {
            if (!Instance.CastShadow)
            {
                continue;
            }
            if (Instance.Mesh.Skinned && Instance.SkinMatrices.Count > 0)
            {
                var SkinnedInfo = Instance.Mesh.GetSkinnedBounds();
                var AddedSkinnedBounds = false;
                for (var BoneIndex = 0; BoneIndex < SkinnedInfo.Bones.Length; BoneIndex++)
                {
                    var BoneBounds = SkinnedInfo.Bones[BoneIndex];
                    var ClampedMatrixIndex = Math.Clamp(
                        BoneBounds.BoneIndex,
                        0,
                        Instance.SkinMatrices.Count - 1);
                    var CombinedTransform = Instance.SkinMatrices[ClampedMatrixIndex] * Instance.Model;
                    var Expanded = ExpandWorldBounds(
                        BoneBounds.Minimum,
                        BoneBounds.Maximum,
                        CombinedTransform,
                        ref WorldMin,
                        ref WorldMax);
                    if (Expanded)
                    {
                        HasBounds = true;
                        AddedSkinnedBounds = true;
                    }
                }
                if (SkinnedInfo.HasUnweighted)
                {
                    var Expanded = ExpandWorldBounds(
                        SkinnedInfo.UnweightedMinimum,
                        SkinnedInfo.UnweightedMaximum,
                        Instance.Model,
                        ref WorldMin,
                        ref WorldMax);
                    if (Expanded)
                    {
                        HasBounds = true;
                        AddedSkinnedBounds = true;
                    }
                }
                if (AddedSkinnedBounds)
                {
                    continue;
                }
            }
            var StaticExpanded = ExpandWorldBounds(
                Instance.Mesh.Minimum,
                Instance.Mesh.Maximum,
                Instance.Model,
                ref WorldMin,
                ref WorldMax);
            if (StaticExpanded)
            {
                HasBounds = true;
            }
        }
        if (!HasBounds)
        {
            return Matrix4x4.Identity;
        }

        var Direction = Vector3.Normalize(LightDirection);
        if (!IsFinite(Direction) || Direction.LengthSquared() < 1e-6f)
        {
            Direction = Vector3.Normalize(new Vector3(0.0f, -1.0f, -0.5f));
        }
        var Up = MathF.Abs(Direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var Center = (WorldMin + WorldMax) * 0.5f;
        var Radius = MathF.Max(1.0f, Vector3.Distance(WorldMin, WorldMax) * 0.5f);
        var EyeDistance = Radius * 2.5f + 5.0f;
        var LightView = Matrix4x4.CreateLookAt(Center - Direction * EyeDistance, Center, Up);

        var MinX = float.MaxValue;
        var MaxX = float.MinValue;
        var MinY = float.MaxValue;
        var MaxY = float.MinValue;
        var MinZ = float.MaxValue;
        var MaxZ = float.MinValue;
        for (var Corner = 0; Corner < 8; Corner++)
        {
            var WorldPoint = new Vector3(
                (Corner & 1) == 0 ? WorldMin.X : WorldMax.X,
                (Corner & 2) == 0 ? WorldMin.Y : WorldMax.Y,
                (Corner & 4) == 0 ? WorldMin.Z : WorldMax.Z);
            var ViewPoint = Vector3.Transform(WorldPoint, LightView);
            MinX = MathF.Min(MinX, ViewPoint.X);
            MaxX = MathF.Max(MaxX, ViewPoint.X);
            MinY = MathF.Min(MinY, ViewPoint.Y);
            MaxY = MathF.Max(MaxY, ViewPoint.Y);
            MinZ = MathF.Min(MinZ, ViewPoint.Z);
            MaxZ = MathF.Max(MaxZ, ViewPoint.Z);
        }

        var ExtentXY = MathF.Max(1.0f, MathF.Max(MaxX - MinX, MaxY - MinY));
        var PadXY = MathF.Max(0.5f, ExtentXY * 0.05f);
        var PadZ = MathF.Max(2.0f, Radius * 0.5f);
        var Near = MathF.Max(0.1f, -MaxZ - PadZ);
        var Far = MathF.Max(Near + 1.0f, -MinZ + PadZ);
        var LightOrtho = Matrix4x4.CreateOrthographicOffCenter(
            MinX - PadXY,
            MaxX + PadXY,
            MinY - PadXY,
            MaxY + PadXY,
            Near,
            Far);
        return LightView * LightOrtho;
    }

    private static bool ExpandWorldBounds(
        Vector3 LocalMin,
        Vector3 LocalMax,
        Matrix4x4 Transform,
        ref Vector3 WorldMin,
        ref Vector3 WorldMax)
    {
        var Expanded = false;
        for (var Corner = 0; Corner < 8; Corner++)
        {
            var Local = new Vector3(
                (Corner & 1) == 0 ? LocalMin.X : LocalMax.X,
                (Corner & 2) == 0 ? LocalMin.Y : LocalMax.Y,
                (Corner & 4) == 0 ? LocalMin.Z : LocalMax.Z);
            var WorldCorner = Vector3.Transform(Local, Transform);
            if (!IsFinite(WorldCorner))
            {
                continue;
            }
            WorldMin = Vector3.Min(WorldMin, WorldCorner);
            WorldMax = Vector3.Max(WorldMax, WorldCorner);
            Expanded = true;
        }
        return Expanded;
    }

    private static GpuSceneFrame BuildSceneFrame(WorldDocument World, UiRect Bounds,
        Matrix4x4 ViewProjection, Vector3 CameraPosition, Vector3 CameraRight, Vector3 CameraUp,
        string CameraId, AssetRegistry Assets, string? SelectedEntityId)
    {
        var Store = Stores.GetValue(Assets, Registry => new PayloadStore(Registry));
        var Diagnostics = new List<string>();
        var Instances = new List<GpuSceneInstance>();
        foreach (var Entity in World.Entities)
        {
            foreach (var Component in Entity.Record.Components.Where(Component =>
                         WorldEntity.IsMeshComponentType(Component.TypeId) &&
                         Component.Enabled && Entity.ActiveInHierarchy)
                     .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal))
            {
                var AssetId = Component.State["Mesh"]?.GetValue<string>() ?? string.Empty;
                if (AssetId.Length == 0)
                {
                    continue;
                }
                try
                {
                    var Skinned = Component.TypeId == "engine.skeletal-mesh";
                    var Payload = Skinned ? Store.Skeletal(AssetId) : Store.Static(AssetId);
                    var MaterialId = Component.State["Material"]?.GetValue<string>();
                    var ResolvedMaterial = ResolveMaterial(Assets, Store, Entity, MaterialId,
                        Payload.DefaultMaterial, Diagnostics);
                    var SkinMatrices = Array.Empty<Matrix4x4>();
                    var RenderState = Skinned ? World.RenderStates.GetValueOrDefault(Component.ComponentId) : null;
                    var Skeleton = RenderState as SkeletonFrameState;
                    if (Skeleton is not null && Skeleton.SkinMatrices.Count > 0)
                    {
                        SkinMatrices = Skeleton.SkinMatrices.ToArray();
                    }
                    var CastShadow = ResolvedMaterial.BlendMode == MaterialBlendMode.Opaque;
                    Instances.Add(new GpuSceneInstance(
                        Entity.Id,
                        Component.ComponentId,
                        Payload,
                        World.WorldMatrix(Entity),
                        ResolvedMaterial.Color,
                        SkinMatrices,
                        string.Equals(Entity.Id, SelectedEntityId, StringComparison.OrdinalIgnoreCase),
                        ResolvedMaterial.Metallic,
                        ResolvedMaterial.Roughness,
                        ResolvedMaterial.NormalScale,
                        ResolvedMaterial.AlbedoTexture,
                        ResolvedMaterial.NormalTexture,
                        ResolvedMaterial.MetallicRoughnessTexture,
                        CastShadow: CastShadow,
                        BlendMode: ResolvedMaterial.BlendMode,
                        Unlit: false,
                        EmissiveColor: ResolvedMaterial.EmissiveColor,
                        EmissiveIntensity: ResolvedMaterial.EmissiveIntensity));
                }
                catch (Exception Exception) when (Exception is IOException or
                    InvalidDataException or KeyNotFoundException or ArgumentException or
                    InvalidOperationException or System.Text.Json.JsonException or
                    UnauthorizedAccessException)
                {
                    Diagnostics.Add($"{Entity.Id}: {Exception.Message}");
                }
            }
        }

        AppendParticleBillboardInstances(World, CameraRight, CameraUp, Instances);

        var DirectionalLights = new List<GpuDirectionalLight>();
        var PointLights = new List<GpuPointLight>();
        var SpotLights = new List<GpuSpotLight>();
        foreach (var Entity in World.Entities)
        {
            foreach (var Light in Entity.RenderViews("engine.directional-light"))
            {
                if (!Light.HasEnabledComponent("engine.directional-light") || Light.Intensity <= 0)
                {
                    continue;
                }
                var State = Light.Components.FirstOrDefault(Component =>
                    Component.TypeId == "engine.directional-light" && Component.Enabled)?.State;
                var CastShadows = ReadOptionalBool(State, "CastShadows", true);
                var ShadowBias = ReadOptionalFloat(State, "ShadowBias", 0.0015f);
                var ShadowNormalBias = ReadOptionalFloat(State, "ShadowNormalBias", 0.02f);
                DirectionalLights.Add(new GpuDirectionalLight(
                    SceneRenderer.WorldDirection(World, Light, -Vector3.UnitZ),
                    Light.LinearColor("engine.directional-light") * Light.Intensity,
                    CastShadows,
                    ShadowBias,
                    ShadowNormalBias));
            }
            foreach (var Light in Entity.RenderViews("engine.point-light"))
            {
                if (!Light.HasEnabledComponent("engine.point-light") || Light.Intensity <= 0)
                {
                    continue;
                }
                var State = Light.Components.FirstOrDefault(Component =>
                    Component.TypeId == "engine.point-light" && Component.Enabled)?.State;
                var Range = ReadOptionalFloat(State, "Range", 10.0f);
                if (Range <= 0.0f)
                {
                    continue;
                }
                var LightWorld = World.WorldMatrix(Light);
                PointLights.Add(new GpuPointLight(
                    new Vector3(LightWorld.M41, LightWorld.M42, LightWorld.M43),
                    Range,
                    Light.LinearColor("engine.point-light") * Light.Intensity));
            }
            foreach (var Light in Entity.RenderViews("engine.spot-light"))
            {
                if (!Light.HasEnabledComponent("engine.spot-light") || Light.Intensity <= 0)
                {
                    continue;
                }
                var State = Light.Components.FirstOrDefault(Component =>
                    Component.TypeId == "engine.spot-light" && Component.Enabled)?.State;
                var Range = ReadOptionalFloat(State, "Range", 15.0f);
                if (Range <= 0.0f)
                {
                    continue;
                }
                var InnerAngle = ReadOptionalFloat(State, "InnerConeAngle", 20.0f);
                var OuterAngle = ReadOptionalFloat(State, "OuterConeAngle", 35.0f);
                var InnerCos = MathF.Cos(InnerAngle * MathF.PI / 180.0f);
                var OuterCos = MathF.Cos(OuterAngle * MathF.PI / 180.0f);
                var LightWorld = World.WorldMatrix(Light);
                SpotLights.Add(new GpuSpotLight(
                    new Vector3(LightWorld.M41, LightWorld.M42, LightWorld.M43),
                    Range,
                    SceneRenderer.WorldDirection(World, Light, -Vector3.UnitZ),
                    InnerCos,
                    Light.LinearColor("engine.spot-light") * Light.Intensity,
                    OuterCos));
            }
        }

        var HasShadowCasters = Instances.Any(Instance => Instance.CastShadow);
        var ShadowEnabled = false;
        var ShadowViewProjection = Matrix4x4.Identity;
        var ActiveShadowNormalBias = 0.02f;
        for (var Index = 0; Index < DirectionalLights.Count; Index++)
        {
            var Light = DirectionalLights[Index];
            if (Light.CastShadows && Light.Radiance.LengthSquared() > 0.0f && HasShadowCasters)
            {
                ShadowEnabled = true;
                ShadowViewProjection = ComputeDirectionalShadowMatrix(Light.Direction, Instances);
                ActiveShadowNormalBias = Light.ShadowNormalBias;
                break;
            }
        }

        var Environment = ResolveEnvironmentSettings(World);
        var PostProcess = ResolvePostProcessSettings(World);

        return new GpuSceneFrame(
            Bounds,
            ViewProjection,
            SceneRenderer.ResolveSkyRadiance(World),
            DirectionalLights.ToArray(),
            Instances,
            World.Entities.Count,
            CameraId,
            Diagnostics,
            CameraPosition,
            PointLights.ToArray(),
            SpotLights.ToArray(),
            ShadowViewProjection,
            ShadowEnabled,
            DefaultShadowMapSize,
            ActiveShadowNormalBias,
            Environment,
            PostProcess);
    }

    private static void AppendParticleBillboardInstances(
        WorldDocument World,
        Vector3 CameraRight,
        Vector3 CameraUp,
        List<GpuSceneInstance> Instances)
    {
        var Right = IsFinite(CameraRight) && CameraRight.LengthSquared() > 1e-8f
            ? Vector3.Normalize(CameraRight)
            : Vector3.UnitX;
        var Up = IsFinite(CameraUp) && CameraUp.LengthSquared() > 1e-8f
            ? Vector3.Normalize(CameraUp)
            : Vector3.UnitY;
        var Forward = Vector3.Cross(Right, Up);
        if (!IsFinite(Forward) || Forward.LengthSquared() < 1e-8f)
        {
            Forward = Vector3.UnitZ;
            Right = Vector3.UnitX;
            Up = Vector3.UnitY;
        }
        else
        {
            Forward = Vector3.Normalize(Forward);
            Up = Vector3.Normalize(Vector3.Cross(Forward, Right));
        }

        foreach (var Entity in World.Entities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            var ParticleComponents = Entity.Record.Components
                .Where(Component => Component.TypeId == "engine.particle-system" && Component.Enabled)
                .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal);
            foreach (var Component in ParticleComponents)
            {
                var RenderState = World.RenderStates.GetValueOrDefault(Component.ComponentId) as ParticleFrameState;
                if (RenderState is null || RenderState.Particles.Count == 0)
                {
                    continue;
                }
                var BlendMode = RenderState.BlendMode == ParticleBlendMode.Additive
                    ? MaterialBlendMode.Additive
                    : MaterialBlendMode.AlphaBlend;
                for (var Index = 0; Index < RenderState.Particles.Count; Index++)
                {
                    var Item = RenderState.Particles[Index];
                    if (!IsFinite(Item.Position) || !float.IsFinite(Item.Size) || Item.Size <= 0.0f ||
                        !float.IsFinite(Item.Color.W) || Item.Color.W <= 0.0f)
                    {
                        continue;
                    }
                    var ScaledRight = Right * Item.Size;
                    var ScaledUp = Up * Item.Size;
                    var ScaledForward = Forward * Item.Size;
                    var Model = new Matrix4x4(
                        ScaledRight.X, ScaledRight.Y, ScaledRight.Z, 0.0f,
                        ScaledUp.X, ScaledUp.Y, ScaledUp.Z, 0.0f,
                        ScaledForward.X, ScaledForward.Y, ScaledForward.Z, 0.0f,
                        Item.Position.X, Item.Position.Y, Item.Position.Z, 1.0f);
                    Instances.Add(new GpuSceneInstance(
                        Entity.Id,
                        Component.ComponentId,
                        UnitQuadPayload,
                        Model,
                        Item.Color,
                        Array.Empty<Matrix4x4>(),
                        Selected: false,
                        Metallic: 0.0f,
                        Roughness: 1.0f,
                        NormalScale: 1.0f,
                        AlbedoTexture: null,
                        NormalTexture: null,
                        MetallicRoughnessTexture: null,
                        CastShadow: false,
                        BlendMode: BlendMode,
                        Unlit: true));
                }
            }
        }
    }

    internal static GpuMeshPayload CreateProceduralStaticPayload(string ResourceKey,
        IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices,
        IReadOnlyList<Vector2>? Uvs = null,
        IReadOnlyList<Vector3>? Normals = null)
    {
        var Builder = new StringBuilder(ResourceKey.Length + Positions.Count * 24 + Indices.Count * 8);
        Builder.Append(ResourceKey);
        foreach (var Position in Positions)
        {
            Builder.Append('|');
            Builder.Append(BitConverter.SingleToInt32Bits(Position.X));
            Builder.Append(',');
            Builder.Append(BitConverter.SingleToInt32Bits(Position.Y));
            Builder.Append(',');
            Builder.Append(BitConverter.SingleToInt32Bits(Position.Z));
        }
        if (Uvs is not null)
        {
            Builder.Append("#uv");
            foreach (var Uv in Uvs)
            {
                Builder.Append('|');
                Builder.Append(BitConverter.SingleToInt32Bits(Uv.X));
                Builder.Append(',');
                Builder.Append(BitConverter.SingleToInt32Bits(Uv.Y));
            }
        }
        if (Normals is not null)
        {
            Builder.Append("#n");
            foreach (var Normal in Normals)
            {
                Builder.Append('|');
                Builder.Append(BitConverter.SingleToInt32Bits(Normal.X));
                Builder.Append(',');
                Builder.Append(BitConverter.SingleToInt32Bits(Normal.Y));
                Builder.Append(',');
                Builder.Append(BitConverter.SingleToInt32Bits(Normal.Z));
            }
        }
        foreach (var Index in Indices)
        {
            Builder.Append(';');
            Builder.Append(Index);
        }
        var HashValue = Hash("procedural-static", Builder.ToString());
        return BuildExpanded(ResourceKey, HashValue, false, null, Positions, Indices, null, Uvs, Normals);
    }

    public static GpuPayloadCacheSnapshot DescribeCache(AssetRegistry Assets) =>
        Stores.GetValue(Assets, Registry => new PayloadStore(Registry)).Snapshot();

    internal static GpuMeshPayload ResolvePayload(AssetRegistry Assets,
        string AssetId, bool Skinned)
    {
        var Store = Stores.GetValue(Assets,
            Registry => new PayloadStore(Registry));
        return Skinned ? Store.Skeletal(AssetId) : Store.Static(AssetId);
    }

    private readonly record struct ResolvedMaterialData(
        Vector4 Color,
        float Metallic,
        float Roughness,
        float NormalScale,
        GpuTexturePayload? AlbedoTexture,
        GpuTexturePayload? NormalTexture,
        GpuTexturePayload? MetallicRoughnessTexture,
        MaterialBlendMode BlendMode,
        Vector3 EmissiveColor,
        float EmissiveIntensity);

    private static ResolvedMaterialData ResolveMaterial(
        AssetRegistry Assets,
        PayloadStore Store,
        WorldEntity Entity,
        string? MaterialId,
        string? DefaultMaterial,
        List<string> Diagnostics)
    {
        var Resolved = string.IsNullOrWhiteSpace(MaterialId) ? DefaultMaterial : MaterialId;
        var Material = string.IsNullOrWhiteSpace(Resolved) ? null :
            AssetContent.LoadMaterial(Assets, Resolved);
        var Base = Material?.BaseColor ?? new AssetColor(1, 1, 1, 1);
        var Color = new Vector4(
            Entity.Color.R / 255f * Base.R,
            Entity.Color.G / 255f * Base.G,
            Entity.Color.B / 255f * Base.B,
            Base.A);
        var Metallic = Material?.Metallic ?? 0.0f;
        var Roughness = Material?.Roughness ?? 0.7f;
        var NormalScale = Material?.NormalScale ?? 1.0f;
        var BlendMode = Material?.BlendMode ?? MaterialBlendMode.Opaque;
        var EmissiveColor = Material is null
            ? Vector3.Zero
            : new Vector3(Material.EmissiveColor.R, Material.EmissiveColor.G, Material.EmissiveColor.B);
        var EmissiveIntensity = Material?.EmissiveIntensity ?? 0.0f;
        var AlbedoTexture = TryLoadTextureSlot(Store, Material?.AlbedoMap, Entity.Id, "albedoMap", Diagnostics);
        var NormalTexture = TryLoadTextureSlot(Store, Material?.NormalMap, Entity.Id, "normalMap", Diagnostics);
        var MetallicRoughnessTexture = TryLoadTextureSlot(Store, Material?.MetallicRoughnessMap, Entity.Id,
            "metallicRoughnessMap", Diagnostics);
        return new ResolvedMaterialData(
            Color,
            Metallic,
            Roughness,
            NormalScale,
            AlbedoTexture,
            NormalTexture,
            MetallicRoughnessTexture,
            BlendMode,
            EmissiveColor,
            EmissiveIntensity);
    }

    private static GpuTexturePayload? TryLoadTextureSlot(
        PayloadStore Store,
        string? TextureId,
        string EntityId,
        string SlotName,
        List<string> Diagnostics)
    {
        if (string.IsNullOrWhiteSpace(TextureId))
        {
            return null;
        }
        try
        {
            return Store.Texture(TextureId);
        }
        catch (Exception Exception) when (Exception is IOException or
            InvalidDataException or KeyNotFoundException or ArgumentException or
            InvalidOperationException or System.Text.Json.JsonException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Diagnostics.Add($"{EntityId} ({SlotName}): {Exception.Message}");
            return null;
        }
    }

    private static GpuMeshPayload BuildStatic(StaticMeshAsset Mesh)
    {
        var Positions = Mesh.Positions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)).ToArray();
        Vector2[]? Uvs = Mesh.Uvs?.Select(Uv => new Vector2(Uv.U, Uv.V)).ToArray();
        Vector3[]? Normals = Mesh.Normals?.Select(Normal =>
            new Vector3(Normal.X, Normal.Y, Normal.Z)).ToArray();
        return BuildExpanded(Mesh.AssetId, HashStatic(Mesh), false,
            Mesh.DefaultMaterial, Positions, Mesh.Indices, null, Uvs, Normals);
    }

    private static GpuMeshPayload BuildSkeletal(SkeletalMeshAsset Mesh)
    {
        var Positions = Mesh.Positions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)).ToArray();
        Vector2[]? Uvs = Mesh.Uvs?.Select(Uv => new Vector2(Uv.U, Uv.V)).ToArray();
        Vector3[]? Normals = Mesh.Normals?.Select(Normal =>
            new Vector3(Normal.X, Normal.Y, Normal.Z)).ToArray();
        return BuildExpanded(Mesh.AssetId, HashSkeletal(Mesh), true,
            Mesh.DefaultMaterial, Positions, Mesh.Indices, Mesh.Influences, Uvs, Normals);
    }

    internal static Vector2 FallbackBoxUv(Vector3 Position, Vector3 Normal)
    {
        var AbsX = MathF.Abs(Normal.X);
        var AbsY = MathF.Abs(Normal.Y);
        var AbsZ = MathF.Abs(Normal.Z);
        if (AbsY >= AbsX && AbsY >= AbsZ)
        {
            return new Vector2(Position.X + 0.5f, Position.Z + 0.5f);
        }
        if (AbsX >= AbsZ)
        {
            return new Vector2(Position.Z + 0.5f, 0.5f - Position.Y);
        }
        return new Vector2(Position.X + 0.5f, 0.5f - Position.Y);
    }

    private static Vector4 ComputeTangent(
        Vector3 Position0, Vector3 Position1, Vector3 Position2,
        Vector2 Uv0, Vector2 Uv1, Vector2 Uv2,
        Vector3 Normal)
    {
        var Edge1 = Position1 - Position0;
        var Edge2 = Position2 - Position0;
        var DeltaUv1 = Uv1 - Uv0;
        var DeltaUv2 = Uv2 - Uv0;
        var Determinant = DeltaUv1.X * DeltaUv2.Y - DeltaUv2.X * DeltaUv1.Y;
        if (MathF.Abs(Determinant) > 1e-8f)
        {
            var Inverse = 1.0f / Determinant;
            var RawTangent = (Edge1 * DeltaUv2.Y - Edge2 * DeltaUv1.Y) * Inverse;
            var RawBitangent = (Edge2 * DeltaUv1.X - Edge1 * DeltaUv2.X) * Inverse;
            var Orthogonal = RawTangent - Normal * Vector3.Dot(Normal, RawTangent);
            if (IsFinite(Orthogonal) && Orthogonal.LengthSquared() > 1e-8f)
            {
                var UnitTangent = Vector3.Normalize(Orthogonal);
                var Handedness = Vector3.Dot(Vector3.Cross(Normal, UnitTangent), RawBitangent) < 0.0f ? -1.0f : 1.0f;
                return new Vector4(UnitTangent, Handedness);
            }
        }

        var ReferenceUp = MathF.Abs(Normal.Y) < 0.999f ? Vector3.UnitY : Vector3.UnitX;
        var FallbackTangent = Vector3.Normalize(Vector3.Cross(ReferenceUp, Normal));
        if (!IsFinite(FallbackTangent) || FallbackTangent.LengthSquared() < 1e-8f)
        {
            FallbackTangent = Vector3.UnitX;
        }
        return new Vector4(FallbackTangent, 1.0f);
    }

    private static GpuMeshPayload BuildExpanded(string AssetId, string HashValue,
        bool Skinned, string? DefaultMaterial, IReadOnlyList<Vector3> Positions,
        IReadOnlyList<int> SourceIndices,
        IReadOnlyList<BoneInfluences>? Influences,
        IReadOnlyList<Vector2>? SourceUvs,
        IReadOnlyList<Vector3>? SourceNormals = null)
    {
        var Vertices = new List<GpuSceneVertex>(SourceIndices.Count);
        var Indices = new List<uint>(SourceIndices.Count);
        var Sections = new List<GpuMeshSection>();
        var CurrentBones = new SortedSet<int>();
        var SectionTriangles = new List<int>();
        var HasAuthoredUvs = SourceUvs is not null && SourceUvs.Count == Positions.Count;
        var HasAuthoredNormals = SourceNormals is not null && SourceNormals.Count == Positions.Count;

        void FlushSection()
        {
            if (SectionTriangles.Count == 0)
            {
                return;
            }
            var BoneMap = CurrentBones.ToArray();
            var LocalBones = BoneMap.Select((Bone, Index) => (Bone, Index))
                .ToDictionary(Pair => Pair.Bone, Pair => Pair.Index);
            var FirstIndex = Indices.Count;
            foreach (var Triangle in SectionTriangles)
            {
                var SourceOffset = Triangle * 3;
                var Index0 = SourceIndices[SourceOffset];
                var Index1 = SourceIndices[SourceOffset + 1];
                var Index2 = SourceIndices[SourceOffset + 2];
                var Position0 = Positions[Index0];
                var Position1 = Positions[Index1];
                var Position2 = Positions[Index2];
                var FaceNormal = Vector3.Normalize(Vector3.Cross(Position1 - Position0,
                    Position2 - Position0));
                if (!IsFinite(FaceNormal) || FaceNormal.LengthSquared() < 1e-8f)
                {
                    FaceNormal = Vector3.UnitY;
                }
                var Uv0 = HasAuthoredUvs ? SourceUvs![Index0] : FallbackBoxUv(Position0, FaceNormal);
                var Uv1 = HasAuthoredUvs ? SourceUvs![Index1] : FallbackBoxUv(Position1, FaceNormal);
                var Uv2 = HasAuthoredUvs ? SourceUvs![Index2] : FallbackBoxUv(Position2, FaceNormal);
                var FaceTangent = HasAuthoredNormals
                    ? default
                    : ComputeTangent(Position0, Position1, Position2, Uv0, Uv1, Uv2, FaceNormal);
                for (var Corner = 0; Corner < 3; Corner++)
                {
                    var SourceIndex = SourceIndices[SourceOffset + Corner];
                    var CornerUv = Corner == 0 ? Uv0 : Corner == 1 ? Uv1 : Uv2;
                    var CornerNormal = FaceNormal;
                    if (HasAuthoredNormals)
                    {
                        var CandidateNormal = SourceNormals![SourceIndex];
                        if (IsFinite(CandidateNormal) && CandidateNormal.LengthSquared() > 1e-10f)
                        {
                            CornerNormal = Vector3.Normalize(CandidateNormal);
                        }
                    }
                    var CornerTangent = HasAuthoredNormals
                        ? ComputeTangent(Position0, Position1, Position2, Uv0, Uv1, Uv2, CornerNormal)
                        : FaceTangent;
                    BoneInfluences? Influence = Influences is null ? null :
                        Influences[SourceIndex];
                    var BoneIndices = new uint[SkeletalMeshAsset.MaximumInfluences];
                    var Weights = new float[SkeletalMeshAsset.MaximumInfluences];
                    if (Influence is not null)
                    {
                        if (Influence.Value.BoneIndices.Count > SkeletalMeshAsset.MaximumInfluences)
                        {
                            throw new InvalidDataException("GPU skin influence limit exceeded");
                        }
                        for (var Item = 0; Item < Influence.Value.BoneIndices.Count;
                             Item++)
                        {
                            var Weight = Influence.Value.Weights[Item];
                            if (Weight == 0)
                            {
                                continue;
                            }
                            var GlobalBone = Influence.Value.BoneIndices[Item];
                            BoneIndices[Item] = (uint)LocalBones[GlobalBone];
                            Weights[Item] = Weight;
                        }
                    }
                    var Vertex = new GpuSceneVertex(Positions[SourceIndex], CornerNormal, CornerUv, CornerTangent,
                        BoneIndices[0], BoneIndices[1], BoneIndices[2], BoneIndices[3],
                        BoneIndices[4], BoneIndices[5], BoneIndices[6], BoneIndices[7],
                        BoneIndices[8], BoneIndices[9], BoneIndices[10], BoneIndices[11],
                        new Vector4(Weights[0], Weights[1], Weights[2], Weights[3]),
                        new Vector4(Weights[4], Weights[5], Weights[6], Weights[7]),
                        new Vector4(Weights[8], Weights[9], Weights[10], Weights[11]));
                    Indices.Add((uint)Vertices.Count);
                    Vertices.Add(Vertex);
                }
            }
            Sections.Add(new GpuMeshSection(FirstIndex, Indices.Count - FirstIndex, BoneMap));
            SectionTriangles.Clear();
            CurrentBones.Clear();
        }

        for (var Triangle = 0; Triangle < SourceIndices.Count / 3; Triangle++)
        {
            var TriangleBones = new SortedSet<int>();
            if (Influences is not null)
            {
                for (var Corner = 0; Corner < 3; Corner++)
                {
                    var Influence = Influences[SourceIndices[Triangle * 3 + Corner]];
                    for (var Item = 0; Item < Influence.BoneIndices.Count; Item++)
                    {
                        if (Influence.Weights[Item] > 0)
                        {
                            TriangleBones.Add(Influence.BoneIndices[Item]);
                        }
                    }
                }
            }
            if (CurrentBones.Union(TriangleBones).Count() > MaximumBonesPerSection)
            {
                FlushSection();
            }
            CurrentBones.UnionWith(TriangleBones);
            SectionTriangles.Add(Triangle);
        }
        FlushSection();
        if (Sections.Count == 0)
        {
            Sections.Add(new GpuMeshSection(0, 0, []));
        }
        var (Minimum, Maximum) = Bounds(Positions);
        var (Nodes, BvhTriangles) = BuildBvh(Positions, SourceIndices);
        return new GpuMeshPayload(AssetId, HashValue, Skinned, DefaultMaterial, Vertices.ToArray(), Indices.ToArray(),
            Sections.ToArray(), Nodes, BvhTriangles, Minimum, Maximum);
    }

    private static (GpuBvhNode[] Nodes, int[] Triangles) BuildBvh(
        IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices)
    {
        var Ordered = Enumerable.Range(0, Indices.Count / 3).ToList();
        var Nodes = new List<GpuBvhNode>();
        int Build(int Start, int Count)
        {
            var Minimum = new Vector3(float.MaxValue);
            var Maximum = new Vector3(float.MinValue);
            var CentroidMinimum = Minimum;
            var CentroidMaximum = Maximum;
            for (var Item = Start; Item < Start + Count; Item++)
            {
                var Triangle = Ordered[Item];
                var First = Positions[Indices[Triangle * 3]];
                var Second = Positions[Indices[Triangle * 3 + 1]];
                var Third = Positions[Indices[Triangle * 3 + 2]];
                Minimum = Vector3.Min(Minimum, Vector3.Min(First,
                    Vector3.Min(Second, Third)));
                Maximum = Vector3.Max(Maximum, Vector3.Max(First,
                    Vector3.Max(Second, Third)));
                var Centroid = (First + Second + Third) / 3;
                CentroidMinimum = Vector3.Min(CentroidMinimum, Centroid);
                CentroidMaximum = Vector3.Max(CentroidMaximum, Centroid);
            }
            var NodeIndex = Nodes.Count;
            Nodes.Add(null!);
            if (Count <= 8)
            {
                Nodes[NodeIndex] = new GpuBvhNode(Minimum, Maximum, -1, -1, Start, Count);
                return NodeIndex;
            }
            var Extent = CentroidMaximum - CentroidMinimum;
            var Axis = Extent.X >= Extent.Y && Extent.X >= Extent.Z ? 0 :
                Extent.Y >= Extent.Z ? 1 : 2;
            Ordered.Sort(Start, Count, Comparer<int>.Create((Left, Right) =>
            {
                var LeftValue = TriangleCentroid(Positions, Indices, Left, Axis);
                var RightValue = TriangleCentroid(Positions, Indices, Right, Axis);
                var Comparison = LeftValue.CompareTo(RightValue);
                return Comparison != 0 ? Comparison : Left.CompareTo(Right);
            }));
            var LeftCount = Count / 2;
            var Left = Build(Start, LeftCount);
            var Right = Build(Start + LeftCount, Count - LeftCount);
            Nodes[NodeIndex] = new GpuBvhNode(Minimum, Maximum, Left, Right, 0, 0);
            return NodeIndex;
        }
        if (Ordered.Count > 0)
        {
            Build(0, Ordered.Count);
        }
        return (Nodes.ToArray(), Ordered.ToArray());
    }

    private static float TriangleCentroid(IReadOnlyList<Vector3> Positions,
        IReadOnlyList<int> Indices, int Triangle, int Axis)
    {
        var Value = (Positions[Indices[Triangle * 3]] +
            Positions[Indices[Triangle * 3 + 1]] +
            Positions[Indices[Triangle * 3 + 2]]) / 3;
        return Axis == 0 ? Value.X : Axis == 1 ? Value.Y : Value.Z;
    }

    private static (Vector3 Minimum, Vector3 Maximum) Bounds(
        IReadOnlyList<Vector3> Positions)
    {
        var Minimum = new Vector3(float.MaxValue);
        var Maximum = new Vector3(float.MinValue);
        foreach (var Position in Positions)
        {
            Minimum = Vector3.Min(Minimum, Position);
            Maximum = Vector3.Max(Maximum, Position);
        }
        return (Minimum, Maximum);
    }

    private static bool ReadOptionalBool(System.Text.Json.Nodes.JsonObject? State, string Key, bool DefaultValue)
    {
        var Node = State?[Key];
        if (Node is null)
        {
            return DefaultValue;
        }
        return Node.GetValue<bool>();
    }

    private static float ReadOptionalFloat(System.Text.Json.Nodes.JsonObject? State, string Key, float DefaultValue)
    {
        var Node = State?[Key];
        if (Node is null)
        {
            return DefaultValue;
        }
        var Value = Node.GetValue<float>();
        if (!float.IsFinite(Value))
        {
            return DefaultValue;
        }
        return Value;
    }

    private static ToneMappingMode ReadOptionalToneMappingMode(
        System.Text.Json.Nodes.JsonObject? State,
        string Key,
        ToneMappingMode DefaultValue)
    {
        var Node = State?[Key];
        if (Node is null)
        {
            return DefaultValue;
        }
        if (Node.GetValueKind() == System.Text.Json.JsonValueKind.String)
        {
            var Text = Node.GetValue<string>();
            var Parsed = Enum.TryParse<ToneMappingMode>(Text, ignoreCase: true, out var Mode);
            if (Parsed && Enum.IsDefined(Mode))
            {
                return Mode;
            }
            return DefaultValue;
        }
        if (Node.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            var Numeric = Node.GetValue<uint>();
            var Mode = (ToneMappingMode)Numeric;
            if (Enum.IsDefined(Mode))
            {
                return Mode;
            }
        }
        return DefaultValue;
    }

    private static Vector3 ReadOptionalColor3(System.Text.Json.Nodes.JsonObject? State, string Key, Vector3 DefaultValue)
    {
        var Array = State?[Key] as System.Text.Json.Nodes.JsonArray;
        if (Array is null || Array.Count < 3 || Array[0] is null || Array[1] is null || Array[2] is null)
        {
            return DefaultValue;
        }
        var R = Array[0]!.GetValue<float>();
        var G = Array[1]!.GetValue<float>();
        var B = Array[2]!.GetValue<float>();
        if (!float.IsFinite(R) || !float.IsFinite(G) || !float.IsFinite(B))
        {
            return DefaultValue;
        }
        return new Vector3(R, G, B);
    }

    private static string HashStatic(StaticMeshAsset Mesh) => Hash(
        "static", Mesh.Serialize(false));

    private static string HashSkeletal(SkeletalMeshAsset Mesh) => Hash(
        "skeletal", Mesh.Serialize(false));

    private static string Hash(string Kind, string Content) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(
            $"SharpEngine.GpuMeshPayload|{PayloadVersion}|{Kind}|{Content}")));

    private static long PayloadBytes(GpuMeshPayload Payload) =>
        (long)Payload.Vertices.Count * Marshal.SizeOf<GpuSceneVertex>() +
        (long)Payload.Indices.Count * sizeof(uint) +
        Payload.Sections.Sum(Section => (long)Section.BoneMap.Count * sizeof(int));

    private static bool IsFinite(Vector3 Value) => float.IsFinite(Value.X) &&
        float.IsFinite(Value.Y) && float.IsFinite(Value.Z);

    private static void WriteVector2(BinaryWriter Writer, Vector2 Value)
    {
        Writer.Write(Value.X);
        Writer.Write(Value.Y);
    }

    private static void WriteVector3(BinaryWriter Writer, Vector3 Value)
    {
        Writer.Write(Value.X);
        Writer.Write(Value.Y);
        Writer.Write(Value.Z);
    }

    private static void WriteVector4(BinaryWriter Writer, Vector4 Value)
    {
        Writer.Write(Value.X);
        Writer.Write(Value.Y);
        Writer.Write(Value.Z);
        Writer.Write(Value.W);
    }

    private static Vector2 ReadVector2(BinaryReader Reader) =>
        new(Reader.ReadSingle(), Reader.ReadSingle());

    private static Vector3 ReadVector3(BinaryReader Reader) =>
        new(Reader.ReadSingle(), Reader.ReadSingle(), Reader.ReadSingle());

    private static Vector4 ReadVector4(BinaryReader Reader) =>
        new(Reader.ReadSingle(), Reader.ReadSingle(), Reader.ReadSingle(), Reader.ReadSingle());
}
