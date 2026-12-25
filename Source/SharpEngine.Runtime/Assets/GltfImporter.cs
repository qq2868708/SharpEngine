using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Animation;

namespace SharpEngine.Assets;

public sealed record GltfImportAssetEntry(
    string AssetId,
    string Type,
    string Name,
    string RelativePath,
    string FullPath,
    string Importer);

public sealed record GltfImportResult(
    bool Success,
    string Code,
    string Message,
    IReadOnlyList<GltfImportAssetEntry> Assets,
    IReadOnlyList<string> Diagnostics,
    string? PrimaryStaticMeshId = null,
    string? PrimarySkeletalMeshId = null,
    string? PrimarySkeletonId = null,
    IReadOnlyList<string>? AnimationIds = null,
    IReadOnlyList<string>? MaterialIds = null,
    IReadOnlyList<string>? TextureIds = null);

/// <summary>Zero-dependency glTF 2.0 (.glb / .gltf) importer that emits canonical SharpEngine
/// static meshes, skeletal meshes, skeletons, animations, PBR textures, and materials.</summary>
public static class GltfImporter
{
    private const uint GlbMagic = 0x46546C67u;
    private const uint GlbVersion = 2u;
    private const uint GlbChunkJson = 0x4E4F534Au;
    private const uint GlbChunkBin = 0x004E4942u;

    private const int ComponentByte = 5120;
    private const int ComponentUnsignedByte = 5121;
    private const int ComponentShort = 5122;
    private const int ComponentUnsignedShort = 5123;
    private const int ComponentUnsignedInt = 5125;
    private const int ComponentFloat = 5126;

    private const int WrapClampToEdge = 33071;
    private const int WrapMirroredRepeat = 33648;
    private const int WrapRepeat = 10497;

    private const int FilterNearest = 9728;
    private const int FilterNearestMipmapNearest = 9984;
    private const int FilterNearestMipmapLinear = 9986;

    private const int ModeTriangles = 4;
    private const int ModeTriangleStrip = 5;
    private const int ModeTriangleFan = 6;

    private const double MinimumAnimationDuration = 1.0 / 30.0;
    private const float DefaultAnimationSampleRate = 30.0f;
    private const double StepHoldEpsilon = 1e-4;

    public static GltfImportResult ImportToProject(
        string GltfPath,
        string ProjectRoot,
        string TargetFolder,
        string? AssetNamePrefix = null,
        string? ManifestPath = null)
    {
        var Diagnostics = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(GltfPath))
            {
                return Failure("GLTF_SOURCE_INVALID", "A glTF or GLB source path is required.", Diagnostics);
            }
            var ResolvedGltfPath = Path.GetFullPath(GltfPath);
            if (!File.Exists(ResolvedGltfPath))
            {
                return Failure("GLTF_SOURCE_NOT_FOUND", $"glTF source file was not found: '{GltfPath}'.", Diagnostics);
            }
            var Extension = Path.GetExtension(ResolvedGltfPath);
            if (!string.Equals(Extension, ".glb", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Extension, ".gltf", StringComparison.OrdinalIgnoreCase))
            {
                return Failure("GLTF_EXTENSION_UNSUPPORTED", "Only .glb and .gltf files are supported.", Diagnostics);
            }
            if (string.IsNullOrWhiteSpace(ProjectRoot) || !Directory.Exists(ProjectRoot))
            {
                return Failure("GLTF_PROJECT_INVALID", "A valid project root directory is required.", Diagnostics);
            }

            var FullProjectRoot = Path.GetFullPath(ProjectRoot);
            var ContentRoot = Path.GetFullPath(Path.Combine(FullProjectRoot, "Content"));
            var NormalizedFolder = NormalizeTargetFolder(TargetFolder);
            var TargetDirectory = NormalizedFolder.Length == 0
                ? ContentRoot
                : Path.GetFullPath(Path.Combine(ContentRoot, NormalizedFolder.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsPathInsideRoot(TargetDirectory, ContentRoot, AllowEqual: true))
            {
                return Failure("GLTF_TARGET_INVALID", "Target folder must remain inside project Content.", Diagnostics);
            }

            var ResolvedManifestPath = string.IsNullOrWhiteSpace(ManifestPath)
                ? Path.Combine(ContentRoot, "Assets", "assets.json")
                : Path.GetFullPath(ManifestPath);
            if (!File.Exists(ResolvedManifestPath))
            {
                return Failure("GLTF_MANIFEST_NOT_FOUND", $"Project asset manifest was not found: '{ResolvedManifestPath}'.", Diagnostics);
            }

            var RawPrefix = string.IsNullOrWhiteSpace(AssetNamePrefix)
                ? Path.GetFileNameWithoutExtension(ResolvedGltfPath)
                : AssetNamePrefix.Trim();
            var SafePrefix = SanitizeIdentifier(RawPrefix, "GltfAsset");

            var Document = LoadDocument(ResolvedGltfPath);
            var PendingWrites = new List<PendingFileWrite>();
            var ManifestAdditions = new List<PendingAssetRecord>();
            var CreatedAssets = new List<GltfImportAssetEntry>();
            var TextureIds = new List<string>();
            var MaterialIds = new List<string>();
            var AnimationIds = new List<string>();
            var StaticMeshIds = new List<string>();
            var SkeletalMeshIds = new List<string>();
            var SkeletonIds = new List<string>();

            var UsedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var UsedBareIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var MaterialIdByIndex = ImportMaterialsAndTextures(
                Document,
                ContentRoot,
                NormalizedFolder,
                SafePrefix,
                PendingWrites,
                ManifestAdditions,
                CreatedAssets,
                TextureIds,
                MaterialIds,
                UsedRelativePaths,
                UsedBareIds,
                Diagnostics);

            ImportSceneGeometryAndAnimations(
                Document,
                ContentRoot,
                NormalizedFolder,
                SafePrefix,
                MaterialIdByIndex,
                PendingWrites,
                ManifestAdditions,
                CreatedAssets,
                StaticMeshIds,
                SkeletalMeshIds,
                SkeletonIds,
                AnimationIds,
                UsedRelativePaths,
                UsedBareIds,
                Diagnostics);

            if (CreatedAssets.Count == 0)
            {
                return Failure("GLTF_EMPTY_SCENE", "No importable meshes, skeletons, animations, materials, or textures were found in the glTF file.", Diagnostics);
            }

            CommitAtomically(ResolvedManifestPath, PendingWrites, ManifestAdditions);

            var Summary = $"Imported {CreatedAssets.Count} asset(s) from '{Path.GetFileName(ResolvedGltfPath)}'.";
            return new GltfImportResult(
                true,
                "GLTF_IMPORTED",
                Summary,
                Array.AsReadOnly(CreatedAssets.ToArray()),
                Array.AsReadOnly(Diagnostics.ToArray()),
                StaticMeshIds.FirstOrDefault(),
                SkeletalMeshIds.FirstOrDefault(),
                SkeletonIds.FirstOrDefault(),
                Array.AsReadOnly(AnimationIds.ToArray()),
                Array.AsReadOnly(MaterialIds.ToArray()),
                Array.AsReadOnly(TextureIds.ToArray()));
        }
        catch (Exception Error) when (Error is InvalidDataException or JsonException or IOException or
            UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
        {
            return Failure("GLTF_IMPORT_FAILED", Error.Message, Diagnostics);
        }
    }

    private static GltfImportResult Failure(string Code, string Message, List<string> Diagnostics)
    {
        return new GltfImportResult(
            false,
            Code,
            Message,
            Array.Empty<GltfImportAssetEntry>(),
            Array.AsReadOnly(Diagnostics.ToArray()),
            null,
            null,
            null,
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>());
    }

    private static ParsedGltf LoadDocument(string GltfPath)
    {
        var BaseDirectory = Path.GetDirectoryName(GltfPath)!;
        var Extension = Path.GetExtension(GltfPath);
        string JsonText;
        byte[]? GlbBinChunk = null;

        if (string.Equals(Extension, ".glb", StringComparison.OrdinalIgnoreCase))
        {
            var Bytes = File.ReadAllBytes(GltfPath);
            if (Bytes.Length < 12)
            {
                throw new InvalidDataException("GLB file is truncated before the 12-byte header.");
            }
            var Magic = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(0, 4));
            var Version = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(4, 4));
            var DeclaredLength = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(8, 4));
            if (Magic != GlbMagic)
            {
                throw new InvalidDataException("GLB header magic does not match 'glTF'.");
            }
            if (Version != GlbVersion)
            {
                throw new InvalidDataException($"Unsupported GLB version {Version}; only glTF 2.0 is supported.");
            }
            if (DeclaredLength < 12 || DeclaredLength > (uint)Bytes.Length)
            {
                throw new InvalidDataException("GLB declared byte length is invalid or truncated.");
            }

            string? ParsedJson = null;
            var Offset = 12;
            var Limit = (int)DeclaredLength;
            while (Offset + 8 <= Limit)
            {
                var ChunkLength = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(Offset, 4));
                var ChunkType = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(Offset + 4, 4));
                Offset += 8;
                if (ChunkLength > (uint)(Limit - Offset))
                {
                    throw new InvalidDataException("GLB chunk length exceeds file bounds.");
                }
                var ChunkIntLength = (int)ChunkLength;
                if (ChunkType == GlbChunkJson)
                {
                    if (ParsedJson is not null)
                    {
                        throw new InvalidDataException("GLB file contains multiple JSON chunks.");
                    }
                    ParsedJson = Encoding.UTF8.GetString(Bytes, Offset, ChunkIntLength).TrimEnd('\0', ' ', '\r', '\n', '\t');
                }
                else if (ChunkType == GlbChunkBin)
                {
                    if (GlbBinChunk is null)
                    {
                        GlbBinChunk = new byte[ChunkIntLength];
                        Buffer.BlockCopy(Bytes, Offset, GlbBinChunk, 0, ChunkIntLength);
                    }
                }
                Offset += ChunkIntLength;
            }
            if (string.IsNullOrWhiteSpace(ParsedJson))
            {
                throw new InvalidDataException("GLB file is missing its required JSON chunk.");
            }
            JsonText = ParsedJson;
        }
        else
        {
            JsonText = File.ReadAllText(GltfPath, Encoding.UTF8);
        }

        using var JsonDoc = JsonDocument.Parse(JsonText);
        var Root = JsonDoc.RootElement;
        if (Root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("glTF root must be a JSON object.");
        }
        var HasAsset = Root.TryGetProperty("asset", out var AssetElement);
        if (HasAsset && AssetElement.ValueKind == JsonValueKind.Object)
        {
            var HasVersion = AssetElement.TryGetProperty("version", out var VersionElement);
            if (HasVersion && VersionElement.ValueKind == JsonValueKind.String)
            {
                var VersionText = VersionElement.GetString() ?? string.Empty;
                if (!VersionText.StartsWith("2.", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"Unsupported glTF asset version '{VersionText}'; expected 2.x.");
                }
            }
        }

        var Buffers = ParseBuffers(Root, BaseDirectory, GlbBinChunk);
        var BufferViews = ParseBufferViews(Root, Buffers);
        var Accessors = ParseAccessors(Root, BufferViews);
        var Samplers = ParseSamplers(Root);
        var Images = ParseImages(Root, BaseDirectory, BufferViews, Buffers);
        var Textures = ParseTextures(Root);
        var Materials = ParseMaterials(Root);
        var Meshes = ParseMeshes(Root);
        var Nodes = ParseNodes(Root);
        var Skins = ParseSkins(Root);
        var Animations = ParseAnimations(Root);
        var SceneRootNodes = ParseSceneRootNodes(Root, Nodes);

        return new ParsedGltf(
            Buffers,
            BufferViews,
            Accessors,
            Samplers,
            Images,
            Textures,
            Materials,
            Meshes,
            Nodes,
            Skins,
            Animations,
            SceneRootNodes);
    }

    private static List<byte[]> ParseBuffers(JsonElement Root, string BaseDirectory, byte[]? GlbBinChunk)
    {
        var Result = new List<byte[]>();
        var HasBuffers = Root.TryGetProperty("buffers", out var BuffersElement);
        if (!HasBuffers)
        {
            return Result;
        }
        if (BuffersElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("glTF 'buffers' must be an array.");
        }

        var Index = 0;
        foreach (var Item in BuffersElement.EnumerateArray())
        {
            if (Item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"glTF buffer[{Index}] must be an object.");
            }
            var ByteLength = RequireNonNegativeInt(Item, "byteLength", $"buffers[{Index}]");
            byte[] Data;
            var HasUri = Item.TryGetProperty("uri", out var UriElement);
            if (!HasUri || UriElement.ValueKind == JsonValueKind.Null)
            {
                if (Index != 0 || GlbBinChunk is null)
                {
                    throw new InvalidDataException($"glTF buffer[{Index}] has no uri and no GLB BIN chunk.");
                }
                Data = GlbBinChunk;
            }
            else if (UriElement.ValueKind == JsonValueKind.String)
            {
                var UriText = UriElement.GetString() ?? string.Empty;
                Data = ResolveUriBytes(UriText, BaseDirectory, out _);
            }
            else
            {
                throw new InvalidDataException($"glTF buffer[{Index}].uri must be a string.");
            }

            if (Data.Length < ByteLength)
            {
                throw new InvalidDataException($"glTF buffer[{Index}] is smaller than its declared byteLength ({Data.Length} < {ByteLength}).");
            }
            Result.Add(Data);
            Index++;
        }
        return Result;
    }

    private static List<GltfBufferView> ParseBufferViews(JsonElement Root, List<byte[]> Buffers)
    {
        var Result = new List<GltfBufferView>();
        var HasViews = Root.TryGetProperty("bufferViews", out var ViewsElement);
        if (!HasViews)
        {
            return Result;
        }
        if (ViewsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("glTF 'bufferViews' must be an array.");
        }

        var Index = 0;
        foreach (var Item in ViewsElement.EnumerateArray())
        {
            var BufferIndex = RequireNonNegativeInt(Item, "buffer", $"bufferViews[{Index}]");
            var ByteOffset = OptionalNonNegativeInt(Item, "byteOffset", 0);
            var ByteLength = RequireNonNegativeInt(Item, "byteLength", $"bufferViews[{Index}]");
            var ByteStride = OptionalNonNegativeInt(Item, "byteStride", 0);
            if (BufferIndex >= Buffers.Count)
            {
                throw new InvalidDataException($"glTF bufferView[{Index}] references out-of-range buffer {BufferIndex}.");
            }
            if ((long)ByteOffset + ByteLength > Buffers[BufferIndex].Length)
            {
                throw new InvalidDataException($"glTF bufferView[{Index}] exceeds buffer {BufferIndex} bounds.");
            }
            Result.Add(new GltfBufferView(BufferIndex, ByteOffset, ByteLength, ByteStride));
            Index++;
        }
        return Result;
    }

    private static List<GltfAccessor> ParseAccessors(JsonElement Root, List<GltfBufferView> BufferViews)
    {
        var Result = new List<GltfAccessor>();
        var HasAccessors = Root.TryGetProperty("accessors", out var AccessorsElement);
        if (!HasAccessors)
        {
            return Result;
        }
        if (AccessorsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("glTF 'accessors' must be an array.");
        }

        var Index = 0;
        foreach (var Item in AccessorsElement.EnumerateArray())
        {
            var BufferViewIndex = OptionalNullableNonNegativeInt(Item, "bufferView");
            if (BufferViewIndex.HasValue && BufferViewIndex.Value >= BufferViews.Count)
            {
                throw new InvalidDataException($"glTF accessor[{Index}] references out-of-range bufferView {BufferViewIndex.Value}.");
            }
            var ByteOffset = OptionalNonNegativeInt(Item, "byteOffset", 0);
            var ComponentType = RequireNonNegativeInt(Item, "componentType", $"accessors[{Index}]");
            var Normalized = OptionalBool(Item, "normalized", false);
            var Count = RequireNonNegativeInt(Item, "count", $"accessors[{Index}]");
            var TypeName = RequireString(Item, "type", $"accessors[{Index}]");

            GltfSparseAccessor? Sparse = null;
            var HasSparse = Item.TryGetProperty("sparse", out var SparseElement);
            if (HasSparse && SparseElement.ValueKind == JsonValueKind.Object)
            {
                var SparseCount = RequireNonNegativeInt(SparseElement, "count", $"accessors[{Index}].sparse");
                var IndicesObj = RequireObject(SparseElement, "indices", $"accessors[{Index}].sparse");
                var ValuesObj = RequireObject(SparseElement, "values", $"accessors[{Index}].sparse");
                var IndicesView = RequireNonNegativeInt(IndicesObj, "bufferView", $"accessors[{Index}].sparse.indices");
                var IndicesOffset = OptionalNonNegativeInt(IndicesObj, "byteOffset", 0);
                var IndicesComponentType = RequireNonNegativeInt(IndicesObj, "componentType", $"accessors[{Index}].sparse.indices");
                var ValuesView = RequireNonNegativeInt(ValuesObj, "bufferView", $"accessors[{Index}].sparse.values");
                var ValuesOffset = OptionalNonNegativeInt(ValuesObj, "byteOffset", 0);
                if (IndicesView >= BufferViews.Count || ValuesView >= BufferViews.Count)
                {
                    throw new InvalidDataException($"glTF accessor[{Index}].sparse references out-of-range bufferView.");
                }
                Sparse = new GltfSparseAccessor(SparseCount, IndicesView, IndicesOffset, IndicesComponentType, ValuesView, ValuesOffset);
            }

            Result.Add(new GltfAccessor(BufferViewIndex, ByteOffset, ComponentType, Normalized, Count, TypeName, Sparse));
            Index++;
        }
        return Result;
    }

    private static List<GltfSampler> ParseSamplers(JsonElement Root)
    {
        var Result = new List<GltfSampler>();
        var HasSamplers = Root.TryGetProperty("samplers", out var SamplersElement);
        if (!HasSamplers || SamplersElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }
        foreach (var Item in SamplersElement.EnumerateArray())
        {
            var WrapS = OptionalNonNegativeInt(Item, "wrapS", WrapRepeat);
            var WrapT = OptionalNonNegativeInt(Item, "wrapT", WrapRepeat);
            var MagFilter = OptionalNullableNonNegativeInt(Item, "magFilter");
            var MinFilter = OptionalNullableNonNegativeInt(Item, "minFilter");
            Result.Add(new GltfSampler(WrapS, WrapT, MagFilter, MinFilter));
        }
        return Result;
    }

    private static List<GltfImage> ParseImages(
        JsonElement Root,
        string BaseDirectory,
        List<GltfBufferView> BufferViews,
        List<byte[]> Buffers)
    {
        var Result = new List<GltfImage>();
        var HasImages = Root.TryGetProperty("images", out var ImagesElement);
        if (!HasImages || ImagesElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in ImagesElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name");
            var MimeType = OptionalString(Item, "mimeType");
            byte[] Bytes;
            string Extension;

            var HasBufferView = Item.TryGetProperty("bufferView", out var ViewElement);
            if (HasBufferView && ViewElement.ValueKind == JsonValueKind.Number)
            {
                var ViewIndex = ViewElement.GetInt32();
                if (ViewIndex < 0 || ViewIndex >= BufferViews.Count)
                {
                    throw new InvalidDataException($"glTF image[{Index}] references out-of-range bufferView {ViewIndex}.");
                }
                var View = BufferViews[ViewIndex];
                Bytes = new byte[View.ByteLength];
                Buffer.BlockCopy(Buffers[View.BufferIndex], View.ByteOffset, Bytes, 0, View.ByteLength);
                Extension = ResolveImageExtension(MimeType, null, Bytes);
            }
            else
            {
                var HasUri = Item.TryGetProperty("uri", out var UriElement);
                if (HasUri && UriElement.ValueKind == JsonValueKind.String)
                {
                    var UriText = UriElement.GetString() ?? string.Empty;
                    Bytes = ResolveUriBytes(UriText, BaseDirectory, out var DataUriMime);
                    var HintPath = UriText.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? null : UriText;
                    Extension = ResolveImageExtension(MimeType ?? DataUriMime, HintPath, Bytes);
                }
                else
                {
                    throw new InvalidDataException($"glTF image[{Index}] must specify either bufferView or uri.");
                }
            }

            Result.Add(new GltfImage(Name, Extension, Bytes));
            Index++;
        }
        return Result;
    }

    private static List<GltfTexture> ParseTextures(JsonElement Root)
    {
        var Result = new List<GltfTexture>();
        var HasTextures = Root.TryGetProperty("textures", out var TexturesElement);
        if (!HasTextures || TexturesElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }
        foreach (var Item in TexturesElement.EnumerateArray())
        {
            var Source = OptionalNullableNonNegativeInt(Item, "source");
            var Sampler = OptionalNullableNonNegativeInt(Item, "sampler");
            var Name = OptionalString(Item, "name");
            Result.Add(new GltfTexture(Name, Source, Sampler));
        }
        return Result;
    }

    private static List<GltfMaterial> ParseMaterials(JsonElement Root)
    {
        var Result = new List<GltfMaterial>();
        var HasMaterials = Root.TryGetProperty("materials", out var MaterialsElement);
        if (!HasMaterials || MaterialsElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in MaterialsElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name") ?? $"Material_{Index}";
            var BaseColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            var Metallic = 1.0f;
            var Roughness = 1.0f;
            int? BaseColorTexture = null;
            int? MetallicRoughnessTexture = null;
            int? NormalTexture = null;
            var NormalScale = 1.0f;

            var HasPbr = Item.TryGetProperty("pbrMetallicRoughness", out var PbrElement);
            if (HasPbr && PbrElement.ValueKind == JsonValueKind.Object)
            {
                var HasBaseFactor = PbrElement.TryGetProperty("baseColorFactor", out var BaseFactorElement);
                if (HasBaseFactor && BaseFactorElement.ValueKind == JsonValueKind.Array)
                {
                    var Values = ReadFloatArray(BaseFactorElement, 4, $"materials[{Index}].baseColorFactor");
                    BaseColor = new Vector4(
                        Math.Clamp(Values[0], 0.0f, 1.0f),
                        Math.Clamp(Values[1], 0.0f, 1.0f),
                        Math.Clamp(Values[2], 0.0f, 1.0f),
                        Math.Clamp(Values[3], 0.0f, 1.0f));
                }
                Metallic = Math.Clamp(OptionalFloat(PbrElement, "metallicFactor", 1.0f), 0.0f, 1.0f);
                Roughness = Math.Clamp(OptionalFloat(PbrElement, "roughnessFactor", 1.0f), 0.0f, 1.0f);
                BaseColorTexture = ReadTextureInfoIndex(PbrElement, "baseColorTexture");
                MetallicRoughnessTexture = ReadTextureInfoIndex(PbrElement, "metallicRoughnessTexture");
            }

            var HasNormal = Item.TryGetProperty("normalTexture", out var NormalElement);
            if (HasNormal && NormalElement.ValueKind == JsonValueKind.Object)
            {
                NormalTexture = OptionalNullableNonNegativeInt(NormalElement, "index");
                NormalScale = Math.Clamp(OptionalFloat(NormalElement, "scale", 1.0f), 0.0f, 4.0f);
            }

            var AlphaMode = OptionalString(Item, "alphaMode") ?? "OPAQUE";
            Result.Add(new GltfMaterial(
                Name,
                BaseColor,
                Metallic,
                Roughness,
                BaseColorTexture,
                NormalTexture,
                MetallicRoughnessTexture,
                NormalScale,
                AlphaMode));
            Index++;
        }
        return Result;
    }

    private static List<GltfMesh> ParseMeshes(JsonElement Root)
    {
        var Result = new List<GltfMesh>();
        var HasMeshes = Root.TryGetProperty("meshes", out var MeshesElement);
        if (!HasMeshes || MeshesElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in MeshesElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name") ?? $"Mesh_{Index}";
            var Primitives = new List<GltfPrimitive>();
            var HasPrimitives = Item.TryGetProperty("primitives", out var PrimitivesElement);
            if (HasPrimitives && PrimitivesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var PrimitiveItem in PrimitivesElement.EnumerateArray())
                {
                    var Attributes = new Dictionary<string, int>(StringComparer.Ordinal);
                    var HasAttrs = PrimitiveItem.TryGetProperty("attributes", out var AttrsElement);
                    if (HasAttrs && AttrsElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var Property in AttrsElement.EnumerateObject())
                        {
                            var AccessorIndex = -1;
                            var ParsedAccessor = Property.Value.ValueKind == JsonValueKind.Number &&
                                Property.Value.TryGetInt32(out AccessorIndex);
                            if (ParsedAccessor && AccessorIndex >= 0)
                            {
                                Attributes[Property.Name] = AccessorIndex;
                            }
                        }
                    }
                    var Indices = OptionalNullableNonNegativeInt(PrimitiveItem, "indices");
                    var Material = OptionalNullableNonNegativeInt(PrimitiveItem, "material");
                    var Mode = OptionalNonNegativeInt(PrimitiveItem, "mode", ModeTriangles);
                    Primitives.Add(new GltfPrimitive(Attributes, Indices, Material, Mode));
                }
            }
            Result.Add(new GltfMesh(Name, Primitives));
            Index++;
        }
        return Result;
    }

    private static List<GltfNode> ParseNodes(JsonElement Root)
    {
        var Result = new List<GltfNode>();
        var HasNodes = Root.TryGetProperty("nodes", out var NodesElement);
        if (!HasNodes || NodesElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in NodesElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name") ?? $"Node_{Index}";
            var MeshIndex = OptionalNullableNonNegativeInt(Item, "mesh");
            var SkinIndex = OptionalNullableNonNegativeInt(Item, "skin");
            var Children = new List<int>();
            var HasChildren = Item.TryGetProperty("children", out var ChildrenElement);
            if (HasChildren && ChildrenElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var Child in ChildrenElement.EnumerateArray())
                {
                    var ChildIndex = -1;
                    var ParsedChild = Child.ValueKind == JsonValueKind.Number &&
                        Child.TryGetInt32(out ChildIndex);
                    if (ParsedChild && ChildIndex >= 0)
                    {
                        Children.Add(ChildIndex);
                    }
                }
            }

            Vector3 Translation;
            Quaternion Rotation;
            Vector3 Scale;
            Matrix4x4 LocalMatrix;

            var HasMatrix = Item.TryGetProperty("matrix", out var MatrixElement);
            if (HasMatrix && MatrixElement.ValueKind == JsonValueKind.Array)
            {
                var Values = ReadFloatArray(MatrixElement, 16, $"nodes[{Index}].matrix");
                LocalMatrix = new Matrix4x4(
                    Values[0], Values[1], Values[2], Values[3],
                    Values[4], Values[5], Values[6], Values[7],
                    Values[8], Values[9], Values[10], Values[11],
                    Values[12], Values[13], Values[14], Values[15]);
                DecomposeTrs(LocalMatrix, out Translation, out Rotation, out Scale);
            }
            else
            {
                Translation = Vector3.Zero;
                var HasTranslation = Item.TryGetProperty("translation", out var TranslationElement);
                if (HasTranslation && TranslationElement.ValueKind == JsonValueKind.Array)
                {
                    var Values = ReadFloatArray(TranslationElement, 3, $"nodes[{Index}].translation");
                    Translation = new Vector3(Values[0], Values[1], Values[2]);
                }

                Rotation = Quaternion.Identity;
                var HasRotation = Item.TryGetProperty("rotation", out var RotationElement);
                if (HasRotation && RotationElement.ValueKind == JsonValueKind.Array)
                {
                    var Values = ReadFloatArray(RotationElement, 4, $"nodes[{Index}].rotation");
                    Rotation = NormalizeQuaternionSafe(new Quaternion(Values[0], Values[1], Values[2], Values[3]));
                }

                Scale = Vector3.One;
                var HasScale = Item.TryGetProperty("scale", out var ScaleElement);
                if (HasScale && ScaleElement.ValueKind == JsonValueKind.Array)
                {
                    var Values = ReadFloatArray(ScaleElement, 3, $"nodes[{Index}].scale");
                    Scale = new Vector3(Values[0], Values[1], Values[2]);
                }

                LocalMatrix = Matrix4x4.CreateScale(Scale) *
                    Matrix4x4.CreateFromQuaternion(Rotation) *
                    Matrix4x4.CreateTranslation(Translation);
            }

            Result.Add(new GltfNode(Name, MeshIndex, SkinIndex, Children, Translation, Rotation, Scale, LocalMatrix));
            Index++;
        }
        return Result;
    }

    private static List<GltfSkin> ParseSkins(JsonElement Root)
    {
        var Result = new List<GltfSkin>();
        var HasSkins = Root.TryGetProperty("skins", out var SkinsElement);
        if (!HasSkins || SkinsElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in SkinsElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name") ?? $"Skeleton_{Index}";
            var InverseBindMatrices = OptionalNullableNonNegativeInt(Item, "inverseBindMatrices");
            var Joints = new List<int>();
            var HasJoints = Item.TryGetProperty("joints", out var JointsElement);
            if (!HasJoints || JointsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"glTF skin[{Index}] requires a joints array.");
            }
            foreach (var Joint in JointsElement.EnumerateArray())
            {
                var JointIndex = -1;
                var ParsedJoint = Joint.ValueKind == JsonValueKind.Number &&
                    Joint.TryGetInt32(out JointIndex);
                if (!ParsedJoint || JointIndex < 0)
                {
                    throw new InvalidDataException($"glTF skin[{Index}] contains an invalid joint index.");
                }
                Joints.Add(JointIndex);
            }
            if (Joints.Count == 0)
            {
                throw new InvalidDataException($"glTF skin[{Index}] requires at least one joint.");
            }
            Result.Add(new GltfSkin(Name, InverseBindMatrices, Joints));
            Index++;
        }
        return Result;
    }

    private static List<GltfAnimation> ParseAnimations(JsonElement Root)
    {
        var Result = new List<GltfAnimation>();
        var HasAnimations = Root.TryGetProperty("animations", out var AnimationsElement);
        if (!HasAnimations || AnimationsElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        var Index = 0;
        foreach (var Item in AnimationsElement.EnumerateArray())
        {
            var Name = OptionalString(Item, "name") ?? $"Animation_{Index}";
            var Samplers = new List<GltfAnimationSampler>();
            var HasSamplers = Item.TryGetProperty("samplers", out var SamplersElement);
            if (HasSamplers && SamplersElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var SamplerItem in SamplersElement.EnumerateArray())
                {
                    var Input = RequireNonNegativeInt(SamplerItem, "input", $"animations[{Index}].samplers");
                    var Output = RequireNonNegativeInt(SamplerItem, "output", $"animations[{Index}].samplers");
                    var Interpolation = OptionalString(SamplerItem, "interpolation") ?? "LINEAR";
                    Samplers.Add(new GltfAnimationSampler(Input, Output, Interpolation));
                }
            }

            var Channels = new List<GltfAnimationChannel>();
            var HasChannels = Item.TryGetProperty("channels", out var ChannelsElement);
            if (HasChannels && ChannelsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var ChannelItem in ChannelsElement.EnumerateArray())
                {
                    var SamplerIndex = RequireNonNegativeInt(ChannelItem, "sampler", $"animations[{Index}].channels");
                    var TargetObj = RequireObject(ChannelItem, "target", $"animations[{Index}].channels");
                    var NodeIndex = OptionalNullableNonNegativeInt(TargetObj, "node");
                    var PathName = RequireString(TargetObj, "path", $"animations[{Index}].channels.target");
                    if (NodeIndex.HasValue)
                    {
                        Channels.Add(new GltfAnimationChannel(SamplerIndex, NodeIndex.Value, PathName));
                    }
                }
            }

            Result.Add(new GltfAnimation(Name, Samplers, Channels));
            Index++;
        }
        return Result;
    }

    private static List<int> ParseSceneRootNodes(JsonElement Root, List<GltfNode> Nodes)
    {
        var Result = new List<int>();
        var HasScenes = Root.TryGetProperty("scenes", out var ScenesElement);
        if (HasScenes && ScenesElement.ValueKind == JsonValueKind.Array && ScenesElement.GetArrayLength() > 0)
        {
            var SceneIndex = OptionalNonNegativeInt(Root, "scene", 0);
            if (SceneIndex >= ScenesElement.GetArrayLength())
            {
                SceneIndex = 0;
            }
            var SelectedScene = ScenesElement[SceneIndex];
            var HasNodes = SelectedScene.TryGetProperty("nodes", out var SceneNodesElement);
            if (HasNodes && SceneNodesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var NodeItem in SceneNodesElement.EnumerateArray())
                {
                    var NodeIndex = -1;
                    var ParsedNode = NodeItem.ValueKind == JsonValueKind.Number &&
                        NodeItem.TryGetInt32(out NodeIndex);
                    if (ParsedNode && NodeIndex >= 0 && NodeIndex < Nodes.Count)
                    {
                        Result.Add(NodeIndex);
                    }
                }
                return Result;
            }
        }

        var ChildSet = new HashSet<int>();
        foreach (var Node in Nodes)
        {
            foreach (var Child in Node.Children)
            {
                ChildSet.Add(Child);
            }
        }
        for (var Index = 0; Index < Nodes.Count; Index++)
        {
            if (!ChildSet.Contains(Index))
            {
                Result.Add(Index);
            }
        }
        return Result;
    }

    private static Dictionary<int, string> ImportMaterialsAndTextures(
        ParsedGltf Document,
        string ContentRoot,
        string NormalizedFolder,
        string SafePrefix,
        List<PendingFileWrite> PendingWrites,
        List<PendingAssetRecord> ManifestAdditions,
        List<GltfImportAssetEntry> CreatedAssets,
        List<string> TextureIds,
        List<string> MaterialIds,
        HashSet<string> UsedRelativePaths,
        HashSet<string> UsedBareIds,
        List<string> Diagnostics)
    {
        var ExtractedImages = new Dictionary<int, (string RelativePath, string Sha256)>();
        var TextureAssetIds = new Dictionary<(int TextureIndex, TextureColorSpace ColorSpace), string>();

        string? EnsureTexture(int? TextureIndex, TextureColorSpace ColorSpace, string UsageSuffix)
        {
            if (!TextureIndex.HasValue)
            {
                return null;
            }
            var Index = TextureIndex.Value;
            if (Index < 0 || Index >= Document.Textures.Count)
            {
                Diagnostics.Add($"Skipped out-of-range glTF texture index {Index}.");
                return null;
            }
            var Key = (Index, ColorSpace);
            var HasExistingTexture = TextureAssetIds.TryGetValue(Key, out var ExistingId);
            if (HasExistingTexture)
            {
                return ExistingId;
            }

            var Texture = Document.Textures[Index];
            if (!Texture.Source.HasValue || Texture.Source.Value < 0 || Texture.Source.Value >= Document.Images.Count)
            {
                Diagnostics.Add($"Skipped glTF texture[{Index}] without a valid image source.");
                return null;
            }

            var ImageIndex = Texture.Source.Value;
            var Image = Document.Images[ImageIndex];
            var HasExtractedImage = ExtractedImages.TryGetValue(ImageIndex, out var ImageRecord);
            if (!HasExtractedImage)
            {
                var ImageStem = SanitizeIdentifier(
                    string.IsNullOrWhiteSpace(Image.Name) ? $"{SafePrefix}_img_{ImageIndex}" : $"{SafePrefix}_{Image.Name}",
                    $"{SafePrefix}_img_{ImageIndex}");
                var ImageRelativePath = AllocateUniqueRelativePath(NormalizedFolder, ImageStem, Image.Extension, UsedRelativePaths);
                var ImageFullPath = Path.Combine(ContentRoot, ImageRelativePath.Replace('/', Path.DirectorySeparatorChar));
                var ImageSha256 = Convert.ToHexString(SHA256.HashData(Image.Bytes));
                PendingWrites.Add(new PendingFileWrite(ImageFullPath, Image.Bytes, null));
                ImageRecord = (ImageRelativePath, ImageSha256);
                ExtractedImages[ImageIndex] = ImageRecord;
            }

            var WrapU = TextureWrapMode.Repeat;
            var WrapV = TextureWrapMode.Repeat;
            var Filter = TextureFilterMode.Linear;
            if (Texture.Sampler.HasValue && Texture.Sampler.Value >= 0 && Texture.Sampler.Value < Document.Samplers.Count)
            {
                var Sampler = Document.Samplers[Texture.Sampler.Value];
                WrapU = MapWrapMode(Sampler.WrapS);
                WrapV = MapWrapMode(Sampler.WrapT);
                Filter = MapFilterMode(Sampler.MagFilter, Sampler.MinFilter);
            }

            var TextureStem = SanitizeIdentifier(
                string.IsNullOrWhiteSpace(Texture.Name) ? $"{SafePrefix}_{UsageSuffix}_{Index}" : $"{SafePrefix}_{Texture.Name}_{UsageSuffix}",
                $"{SafePrefix}_{UsageSuffix}_{Index}");
            var DescriptorRelativePath = AllocateUniqueRelativePath(NormalizedFolder, TextureStem, ".stexture", UsedRelativePaths);
            var DescriptorFullPath = Path.Combine(ContentRoot, DescriptorRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var BareId = AllocateUniqueBareId(NormalizedFolder, TextureStem, UsedBareIds);
            var AssetId = "project://" + BareId;

            var TextureAssetInstance = new TextureAsset(
                AssetId,
                TextureStem,
                ImageRecord.RelativePath,
                ColorSpace,
                WrapU,
                WrapV,
                Filter,
                GenerateMipmaps: true,
                SourceSha256: ImageRecord.Sha256);
            var Serialized = TextureAssetInstance.Serialize(Indented: true) + "\n";

            PendingWrites.Add(new PendingFileWrite(DescriptorFullPath, null, Serialized));
            ManifestAdditions.Add(new PendingAssetRecord(BareId, "Texture", TextureStem, DescriptorRelativePath, "SharpEngine.TextureJson"));
            CreatedAssets.Add(new GltfImportAssetEntry(AssetId, "Texture", TextureStem, DescriptorRelativePath, DescriptorFullPath, "SharpEngine.TextureJson"));
            TextureIds.Add(AssetId);
            TextureAssetIds[Key] = AssetId;
            return AssetId;
        }

        var MaterialIdByIndex = new Dictionary<int, string>();
        for (var Index = 0; Index < Document.Materials.Count; Index++)
        {
            var Material = Document.Materials[Index];
            var AlbedoMap = EnsureTexture(Material.BaseColorTexture, TextureColorSpace.Srgb, "albedo");
            var NormalMap = EnsureTexture(Material.NormalTexture, TextureColorSpace.Linear, "normal");
            var MetallicRoughnessMap = EnsureTexture(Material.MetallicRoughnessTexture, TextureColorSpace.Linear, "mr");

            var MaterialStem = SanitizeIdentifier($"{SafePrefix}_{Material.Name}", $"{SafePrefix}_mat_{Index}");
            var MaterialRelativePath = AllocateUniqueRelativePath(NormalizedFolder, MaterialStem, ".smaterial", UsedRelativePaths);
            var MaterialFullPath = Path.Combine(ContentRoot, MaterialRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var BareId = AllocateUniqueBareId(NormalizedFolder, MaterialStem, UsedBareIds);
            var AssetId = "project://" + BareId;

            var MaterialJson = new JsonObject
            {
                ["schemaVersion"] = 2,
                ["name"] = Material.Name,
                ["shader"] = "Standard",
                ["baseColor"] = new JsonArray(
                    Material.BaseColor.X,
                    Material.BaseColor.Y,
                    Material.BaseColor.Z,
                    Material.BaseColor.W),
                ["metallic"] = Material.Metallic,
                ["roughness"] = Material.Roughness,
            };
            if (AlbedoMap is not null)
            {
                MaterialJson["albedoMap"] = AlbedoMap;
            }
            if (NormalMap is not null)
            {
                MaterialJson["normalMap"] = NormalMap;
            }
            if (MetallicRoughnessMap is not null)
            {
                MaterialJson["metallicRoughnessMap"] = MetallicRoughnessMap;
            }
            MaterialJson["normalScale"] = Material.NormalScale;
            if (string.Equals(Material.AlphaMode, "BLEND", StringComparison.OrdinalIgnoreCase))
            {
                MaterialJson["blendMode"] = "AlphaBlend";
            }

            var Serialized = MaterialJson.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
            }) + "\n";

            PendingWrites.Add(new PendingFileWrite(MaterialFullPath, null, Serialized));
            ManifestAdditions.Add(new PendingAssetRecord(BareId, "Material", Material.Name, MaterialRelativePath, "SharpEngine.MaterialJson"));
            CreatedAssets.Add(new GltfImportAssetEntry(AssetId, "Material", Material.Name, MaterialRelativePath, MaterialFullPath, "SharpEngine.MaterialJson"));
            MaterialIds.Add(AssetId);
            MaterialIdByIndex[Index] = AssetId;
        }

        return MaterialIdByIndex;
    }

    private static void ImportSceneGeometryAndAnimations(
        ParsedGltf Document,
        string ContentRoot,
        string NormalizedFolder,
        string SafePrefix,
        Dictionary<int, string> MaterialIdByIndex,
        List<PendingFileWrite> PendingWrites,
        List<PendingAssetRecord> ManifestAdditions,
        List<GltfImportAssetEntry> CreatedAssets,
        List<string> StaticMeshIds,
        List<string> SkeletalMeshIds,
        List<string> SkeletonIds,
        List<string> AnimationIds,
        HashSet<string> UsedRelativePaths,
        HashSet<string> UsedBareIds,
        List<string> Diagnostics)
    {
        var NodeParents = new int[Document.Nodes.Count];
        Array.Fill(NodeParents, -1);
        for (var ParentIndex = 0; ParentIndex < Document.Nodes.Count; ParentIndex++)
        {
            foreach (var ChildIndex in Document.Nodes[ParentIndex].Children)
            {
                if (ChildIndex >= 0 && ChildIndex < Document.Nodes.Count)
                {
                    NodeParents[ChildIndex] = ParentIndex;
                }
            }
        }

        var WorldMatrices = new Matrix4x4[Document.Nodes.Count];
        var Computed = new bool[Document.Nodes.Count];
        void ComputeWorldMatrix(int NodeIndex)
        {
            if (Computed[NodeIndex])
            {
                return;
            }
            Computed[NodeIndex] = true;
            var ParentIndex = NodeParents[NodeIndex];
            if (ParentIndex >= 0)
            {
                ComputeWorldMatrix(ParentIndex);
                WorldMatrices[NodeIndex] = Document.Nodes[NodeIndex].LocalMatrix * WorldMatrices[ParentIndex];
            }
            else
            {
                WorldMatrices[NodeIndex] = Document.Nodes[NodeIndex].LocalMatrix;
            }
        }
        for (var Index = 0; Index < Document.Nodes.Count; Index++)
        {
            ComputeWorldMatrix(Index);
        }

        var OrderedSceneNodes = new List<int>();
        var VisitedNodes = new HashSet<int>();
        void Traverse(int NodeIndex)
        {
            if (NodeIndex < 0 || NodeIndex >= Document.Nodes.Count || !VisitedNodes.Add(NodeIndex))
            {
                return;
            }
            OrderedSceneNodes.Add(NodeIndex);
            foreach (var ChildIndex in Document.Nodes[NodeIndex].Children)
            {
                Traverse(ChildIndex);
            }
        }
        foreach (var RootIndex in Document.SceneRootNodes)
        {
            Traverse(RootIndex);
        }
        for (var Index = 0; Index < Document.Nodes.Count; Index++)
        {
            Traverse(Index);
        }

        // 1. Build skeletons for every skin present in the document.
        var ImportedSkins = new Dictionary<int, ImportedSkinData>();
        for (var SkinIndex = 0; SkinIndex < Document.Skins.Count; SkinIndex++)
        {
            var Skin = Document.Skins[SkinIndex];
            var JointToBoneIndex = new Dictionary<int, int>();
            var BoneIds = new string[Skin.Joints.Count];
            var UsedBoneIds = new HashSet<string>(StringComparer.Ordinal);
            for (var JointSlot = 0; JointSlot < Skin.Joints.Count; JointSlot++)
            {
                var NodeIndex = Skin.Joints[JointSlot];
                if (NodeIndex < 0 || NodeIndex >= Document.Nodes.Count)
                {
                    throw new InvalidDataException($"glTF skin[{SkinIndex}] joint[{JointSlot}] references invalid node {NodeIndex}.");
                }
                JointToBoneIndex[NodeIndex] = JointSlot;
                var RawBoneName = Document.Nodes[NodeIndex].Name;
                var BaseBoneId = SanitizeBoneId(RawBoneName, $"bone_{JointSlot}");
                var UniqueBoneId = BaseBoneId;
                var Suffix = 1;
                while (!UsedBoneIds.Add(UniqueBoneId))
                {
                    UniqueBoneId = $"{BaseBoneId}_{Suffix}";
                    Suffix++;
                }
                BoneIds[JointSlot] = UniqueBoneId;
            }

            var Bones = new List<SkeletonBone>(Skin.Joints.Count);
            for (var JointSlot = 0; JointSlot < Skin.Joints.Count; JointSlot++)
            {
                var NodeIndex = Skin.Joints[JointSlot];
                var Node = Document.Nodes[NodeIndex];
                var ParentNode = NodeParents[NodeIndex];
                string? ParentBoneId = null;
                BoneTransform BindTransform;
                var ParentSlot = -1;
                var HasParentJoint = ParentNode >= 0 && JointToBoneIndex.TryGetValue(ParentNode, out ParentSlot);
                if (HasParentJoint)
                {
                    ParentBoneId = BoneIds[ParentSlot];
                    BindTransform = SanitizeBoneTransform(Node.Translation, Node.Rotation, Node.Scale);
                }
                else
                {
                    DecomposeTrs(WorldMatrices[NodeIndex], out var WorldPos, out var WorldRot, out var WorldScale);
                    BindTransform = SanitizeBoneTransform(WorldPos, WorldRot, WorldScale);
                }
                Bones.Add(new SkeletonBone(BoneIds[JointSlot], Node.Name, ParentBoneId, BindTransform));
            }

            var BindModelMatrices = ComputeSkeletonBindMatrices(Bones);
            Matrix4x4[]? InverseBindMatrices = null;
            if (Skin.InverseBindMatrices.HasValue)
            {
                InverseBindMatrices = ReadMatrix4x4Accessor(Document, Skin.InverseBindMatrices.Value);
                if (InverseBindMatrices.Length < Skin.Joints.Count)
                {
                    throw new InvalidDataException($"glTF skin[{SkinIndex}] inverseBindMatrices count is smaller than joint count.");
                }
            }

            var SkeletonStem = SanitizeIdentifier(
                Document.Skins.Count == 1 ? $"{SafePrefix}_skeleton" : $"{SafePrefix}_{Skin.Name}",
                $"{SafePrefix}_skeleton_{SkinIndex}");
            var SkeletonRelativePath = AllocateUniqueRelativePath(NormalizedFolder, SkeletonStem, ".sskeleton", UsedRelativePaths);
            var SkeletonFullPath = Path.Combine(ContentRoot, SkeletonRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var SkeletonBareId = AllocateUniqueBareId(NormalizedFolder, SkeletonStem, UsedBareIds);
            var SkeletonAssetId = "project://" + SkeletonBareId;

            ImportedSkins[SkinIndex] = new ImportedSkinData(
                SkinIndex,
                Skin.Name,
                SkeletonAssetId,
                SkeletonBareId,
                SkeletonStem,
                SkeletonRelativePath,
                SkeletonFullPath,
                Bones,
                JointToBoneIndex,
                BindModelMatrices,
                InverseBindMatrices);
        }

        // 2. Emit static meshes and skinned meshes from scene nodes.
        var StaticMeshCount = 0;
        var SkeletalMeshCount = 0;
        foreach (var NodeIndex in OrderedSceneNodes)
        {
            var Node = Document.Nodes[NodeIndex];
            if (!Node.MeshIndex.HasValue)
            {
                continue;
            }
            var MeshIndex = Node.MeshIndex.Value;
            if (MeshIndex < 0 || MeshIndex >= Document.Meshes.Count)
            {
                Diagnostics.Add($"Skipped node '{Node.Name}' referencing out-of-range mesh {MeshIndex}.");
                continue;
            }
            var Mesh = Document.Meshes[MeshIndex];
            var IsSkinned = Node.SkinIndex.HasValue && ImportedSkins.ContainsKey(Node.SkinIndex.Value);

            for (var PrimitiveIndex = 0; PrimitiveIndex < Mesh.Primitives.Count; PrimitiveIndex++)
            {
                var Primitive = Mesh.Primitives[PrimitiveIndex];
                var HasPosition = Primitive.Attributes.TryGetValue("POSITION", out var PositionAccessorIndex);
                if (!HasPosition)
                {
                    Diagnostics.Add($"Skipped primitive {PrimitiveIndex} on mesh '{Mesh.Name}' without POSITION attribute.");
                    continue;
                }

                var RawPositions = ReadVector3Accessor(Document, PositionAccessorIndex);
                if (RawPositions.Length < 3)
                {
                    Diagnostics.Add($"Skipped primitive {PrimitiveIndex} on mesh '{Mesh.Name}' with fewer than 3 vertices.");
                    continue;
                }

                var RawIndices = BuildTriangleIndices(Document, Primitive, RawPositions.Length, Diagnostics);
                if (RawIndices.Length == 0)
                {
                    continue;
                }

                AssetVector2[]? Uvs = null;
                var HasTexCoord = Primitive.Attributes.TryGetValue("TEXCOORD_0", out var UvAccessorIndex);
                if (HasTexCoord)
                {
                    var RawUvs = ReadVector2Accessor(Document, UvAccessorIndex);
                    if (RawUvs.Length == RawPositions.Length)
                    {
                        Uvs = new AssetVector2[RawUvs.Length];
                        for (var Vertex = 0; Vertex < RawUvs.Length; Vertex++)
                        {
                            var U = float.IsFinite(RawUvs[Vertex].X) ? RawUvs[Vertex].X : 0.0f;
                            var V = float.IsFinite(RawUvs[Vertex].Y) ? RawUvs[Vertex].Y : 0.0f;
                            Uvs[Vertex] = new AssetVector2(U, V);
                        }
                    }
                }

                Vector3[]? RawNormals = null;
                var HasNormal = Primitive.Attributes.TryGetValue("NORMAL", out var NormalAccessorIndex);
                if (HasNormal)
                {
                    var CandidateNormals = ReadVector3Accessor(Document, NormalAccessorIndex);
                    if (CandidateNormals.Length == RawPositions.Length)
                    {
                        RawNormals = CandidateNormals;
                    }
                    else
                    {
                        Diagnostics.Add($"Ignored NORMAL attribute on mesh '{Mesh.Name}' primitive {PrimitiveIndex} because normal count ({CandidateNormals.Length}) does not match vertex count ({RawPositions.Length}).");
                    }
                }

                string? DefaultMaterial = null;
                string? ResolvedMaterialId = null;
                var HasResolvedMaterial = Primitive.MaterialIndex.HasValue &&
                    MaterialIdByIndex.TryGetValue(Primitive.MaterialIndex.Value, out ResolvedMaterialId);
                if (HasResolvedMaterial)
                {
                    DefaultMaterial = ResolvedMaterialId;
                }

                var NameSuffix = Mesh.Primitives.Count > 1 ? $"_{PrimitiveIndex}" : string.Empty;
                var DisplayName = string.IsNullOrWhiteSpace(Mesh.Name) ? Node.Name : Mesh.Name;

                if (IsSkinned)
                {
                    var SkinData = ImportedSkins[Node.SkinIndex!.Value];
                    var Influences = ReadSkinInfluences(Document, Primitive, RawPositions.Length, SkinData.Bones.Count);
                    Matrix4x4[]? BindAdjustMatrices = null;
                    if (SkinData.InverseBindMatrices is not null)
                    {
                        BindAdjustMatrices = new Matrix4x4[SkinData.Bones.Count];
                        for (var BoneIndex = 0; BoneIndex < SkinData.Bones.Count; BoneIndex++)
                        {
                            BindAdjustMatrices[BoneIndex] = SkinData.InverseBindMatrices[BoneIndex] * SkinData.BindModelMatrices[BoneIndex];
                        }
                    }
                    var SkinnedPositions = new AssetVector3[RawPositions.Length];
                    AssetVector3[]? SkinnedNormals = RawNormals is not null ? new AssetVector3[RawPositions.Length] : null;
                    for (var Vertex = 0; Vertex < RawPositions.Length; Vertex++)
                    {
                        var Position = RawPositions[Vertex];
                        if (BindAdjustMatrices is not null)
                        {
                            var Influence = Influences[Vertex];
                            var BindPosition = Vector3.Zero;
                            var BlendedLinear = new Matrix4x4();
                            for (var Slot = 0; Slot < Influence.BoneIndices.Count; Slot++)
                            {
                                var BoneIndex = Influence.BoneIndices[Slot];
                                var Weight = Influence.Weights[Slot];
                                var BindAdjust = BindAdjustMatrices[BoneIndex];
                                BindPosition += Vector3.Transform(Position, BindAdjust) * Weight;
                                if (SkinnedNormals is not null)
                                {
                                    BlendedLinear += BindAdjust * Weight;
                                }
                            }
                            Position = BindPosition;
                            if (SkinnedNormals is not null)
                            {
                                var NormalMatrix = ComputeNormalMatrix(BlendedLinear);
                                var TransformedNormal = Vector3.TransformNormal(RawNormals![Vertex], NormalMatrix);
                                SkinnedNormals[Vertex] = NormalizeNormalSafe(TransformedNormal);
                            }
                        }
                        else if (SkinnedNormals is not null)
                        {
                            SkinnedNormals[Vertex] = NormalizeNormalSafe(RawNormals![Vertex]);
                        }
                        SkinnedPositions[Vertex] = new AssetVector3(Position.X, Position.Y, Position.Z);
                    }

                    var MeshStem = SanitizeIdentifier(
                        SkeletalMeshCount == 0 && Mesh.Primitives.Count == 1
                            ? $"{SafePrefix}_{DisplayName}"
                            : $"{SafePrefix}_{DisplayName}{NameSuffix}",
                        $"{SafePrefix}_skeletal_{SkeletalMeshCount}");
                    var RelativePath = AllocateUniqueRelativePath(NormalizedFolder, MeshStem, ".sskeletalmesh", UsedRelativePaths);
                    var FullPath = Path.Combine(ContentRoot, RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    var BareId = AllocateUniqueBareId(NormalizedFolder, MeshStem, UsedBareIds);
                    var AssetId = "project://" + BareId;

                    var SkeletalMesh = new SkeletalMeshAsset(
                        AssetId,
                        DisplayName,
                        SkinData.SkeletonAssetId,
                        SkinData.Bones,
                        SkinnedPositions,
                        RawIndices,
                        Influences,
                        DefaultMaterial,
                        sourcePath: null,
                        sourceSha256: null,
                        Uvs: Uvs,
                        Normals: SkinnedNormals);
                    var Serialized = SkeletalMesh.Serialize(indented: true) + "\n";

                    PendingWrites.Add(new PendingFileWrite(FullPath, null, Serialized));
                    ManifestAdditions.Add(new PendingAssetRecord(BareId, "SkeletalMesh", DisplayName, RelativePath, "SharpEngine.SkeletalMeshJson"));
                    CreatedAssets.Add(new GltfImportAssetEntry(AssetId, "SkeletalMesh", DisplayName, RelativePath, FullPath, "SharpEngine.SkeletalMeshJson"));
                    SkeletalMeshIds.Add(AssetId);
                    if (SkinData.PreviewMeshId is null)
                    {
                        SkinData.PreviewMeshId = AssetId;
                    }
                    SkeletalMeshCount++;
                }
                else
                {
                    var WorldMatrix = WorldMatrices[NodeIndex];
                    var BakedPositions = new AssetVector3[RawPositions.Length];
                    for (var Vertex = 0; Vertex < RawPositions.Length; Vertex++)
                    {
                        var Transformed = Vector3.Transform(RawPositions[Vertex], WorldMatrix);
                        BakedPositions[Vertex] = new AssetVector3(Transformed.X, Transformed.Y, Transformed.Z);
                    }
                    AssetVector3[]? BakedNormals = null;
                    if (RawNormals is not null)
                    {
                        var NormalMatrix = ComputeNormalMatrix(WorldMatrix);
                        BakedNormals = new AssetVector3[RawNormals.Length];
                        for (var Vertex = 0; Vertex < RawNormals.Length; Vertex++)
                        {
                            var TransformedNormal = Vector3.TransformNormal(RawNormals[Vertex], NormalMatrix);
                            BakedNormals[Vertex] = NormalizeNormalSafe(TransformedNormal);
                        }
                    }
                    var Indices = RawIndices;
                    if (WorldMatrix.GetDeterminant() < 0.0f)
                    {
                        Indices = (int[])RawIndices.Clone();
                        for (var Triangle = 0; Triangle < Indices.Length; Triangle += 3)
                        {
                            var Temp = Indices[Triangle + 1];
                            Indices[Triangle + 1] = Indices[Triangle + 2];
                            Indices[Triangle + 2] = Temp;
                        }
                    }

                    var MeshStem = SanitizeIdentifier(
                        StaticMeshCount == 0 && Mesh.Primitives.Count == 1
                            ? $"{SafePrefix}_{DisplayName}"
                            : $"{SafePrefix}_{DisplayName}{NameSuffix}",
                        $"{SafePrefix}_mesh_{StaticMeshCount}");
                    var RelativePath = AllocateUniqueRelativePath(NormalizedFolder, MeshStem, ".sstaticmesh", UsedRelativePaths);
                    var FullPath = Path.Combine(ContentRoot, RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    var BareId = AllocateUniqueBareId(NormalizedFolder, MeshStem, UsedBareIds);
                    var AssetId = "project://" + BareId;

                    var StaticMesh = new StaticMeshAsset(
                        AssetId,
                        DisplayName,
                        "Imported glTF",
                        "Y-up",
                        BakedPositions,
                        Indices,
                        DefaultMaterial,
                        sourcePath: null,
                        sourceSha256: null,
                        Sockets: null,
                        Uvs: Uvs,
                        Normals: BakedNormals);
                    var Serialized = StaticMesh.Serialize(indented: true) + "\n";

                    PendingWrites.Add(new PendingFileWrite(FullPath, null, Serialized));
                    ManifestAdditions.Add(new PendingAssetRecord(BareId, "StaticMesh", DisplayName, RelativePath, "SharpEngine.StaticMeshJson"));
                    CreatedAssets.Add(new GltfImportAssetEntry(AssetId, "StaticMesh", DisplayName, RelativePath, FullPath, "SharpEngine.StaticMeshJson"));
                    StaticMeshIds.Add(AssetId);
                    StaticMeshCount++;
                }
            }
        }

        // 3. Serialize Skeleton assets (now that previewMeshId is known).
        foreach (var SkinData in ImportedSkins.Values)
        {
            var Skeleton = new SkeletonAsset(
                SkinData.SkeletonAssetId,
                SkinData.Name,
                SkinData.Bones,
                sourcePath: null,
                sourceSha256: null,
                previewMeshId: SkinData.PreviewMeshId);
            var Serialized = Skeleton.Serialize(indented: true) + "\n";

            PendingWrites.Add(new PendingFileWrite(SkinData.SkeletonFullPath, null, Serialized));
            ManifestAdditions.Add(new PendingAssetRecord(
                SkinData.SkeletonBareId,
                "Skeleton",
                SkinData.Name,
                SkinData.SkeletonRelativePath,
                "SharpEngine.SkeletonJson"));
            CreatedAssets.Add(new GltfImportAssetEntry(
                SkinData.SkeletonAssetId,
                "Skeleton",
                SkinData.Name,
                SkinData.SkeletonRelativePath,
                SkinData.SkeletonFullPath,
                "SharpEngine.SkeletonJson"));
            SkeletonIds.Add(SkinData.SkeletonAssetId);
        }

        // 4. Emit SkeletalAnimation assets for animations targeting skeleton joints.
        if (ImportedSkins.Count > 0 && Document.Animations.Count > 0)
        {
            for (var AnimationIndex = 0; AnimationIndex < Document.Animations.Count; AnimationIndex++)
            {
                var Animation = Document.Animations[AnimationIndex];
                var TargetSkin = ResolveAnimationSkin(Animation, ImportedSkins.Values);
                if (TargetSkin is null)
                {
                    Diagnostics.Add($"Skipped glTF animation '{Animation.Name}' because none of its channels target a skin joint.");
                    continue;
                }

                var Built = BuildSkeletalAnimation(
                    Document,
                    Animation,
                    TargetSkin,
                    NormalizedFolder,
                    SafePrefix,
                    AnimationIndex,
                    ContentRoot,
                    UsedRelativePaths,
                    UsedBareIds);
                if (Built is null)
                {
                    Diagnostics.Add($"Skipped glTF animation '{Animation.Name}' with no valid bone keyframes.");
                    continue;
                }

                var Serialized = Built.Asset.Serialize(indented: true) + "\n";
                PendingWrites.Add(new PendingFileWrite(Built.FullPath, null, Serialized));
                ManifestAdditions.Add(new PendingAssetRecord(
                    Built.BareId,
                    "SkeletalAnimation",
                    Built.Asset.Name,
                    Built.RelativePath,
                    "SharpEngine.SkeletalAnimationJson"));
                CreatedAssets.Add(new GltfImportAssetEntry(
                    Built.Asset.AssetId,
                    "SkeletalAnimation",
                    Built.Asset.Name,
                    Built.RelativePath,
                    Built.FullPath,
                    "SharpEngine.SkeletalAnimationJson"));
                AnimationIds.Add(Built.Asset.AssetId);
            }
        }
    }

    private static ImportedSkinData? ResolveAnimationSkin(
        GltfAnimation Animation,
        IEnumerable<ImportedSkinData> Skins)
    {
        ImportedSkinData? BestSkin = null;
        var BestMatches = 0;
        foreach (var Skin in Skins)
        {
            var Matches = 0;
            foreach (var Channel in Animation.Channels)
            {
                if (Skin.JointToBoneIndex.ContainsKey(Channel.NodeIndex) &&
                    Channel.Path is "translation" or "rotation" or "scale")
                {
                    Matches++;
                }
            }
            if (Matches > BestMatches)
            {
                BestMatches = Matches;
                BestSkin = Skin;
            }
        }
        return BestSkin;
    }

    private static BuiltAnimationRecord? BuildSkeletalAnimation(
        ParsedGltf Document,
        GltfAnimation Animation,
        ImportedSkinData Skin,
        string NormalizedFolder,
        string SafePrefix,
        int AnimationIndex,
        string ContentRoot,
        HashSet<string> UsedRelativePaths,
        HashSet<string> UsedBareIds)
    {
        var ChannelsByBone = new Dictionary<int, BoneChannelGroup>();
        foreach (var Channel in Animation.Channels)
        {
            if (Channel.SamplerIndex < 0 || Channel.SamplerIndex >= Animation.Samplers.Count)
            {
                continue;
            }
            var HasBone = Skin.JointToBoneIndex.TryGetValue(Channel.NodeIndex, out var BoneIndex);
            if (!HasBone)
            {
                continue;
            }
            if (Channel.Path is not ("translation" or "rotation" or "scale"))
            {
                continue;
            }
            var HasGroup = ChannelsByBone.TryGetValue(BoneIndex, out var Group);
            if (!HasGroup || Group is null)
            {
                Group = new BoneChannelGroup();
                ChannelsByBone[BoneIndex] = Group;
            }

            var Sampler = Animation.Samplers[Channel.SamplerIndex];
            var Times = ReadScalarFloatAccessor(Document, Sampler.InputAccessor);
            if (Times.Length == 0)
            {
                continue;
            }

            if (Channel.Path == "translation")
            {
                var Values = ReadVector3Accessor(Document, Sampler.OutputAccessor);
                Group.Translation = new SampledChannel<Vector3>(Times, Values, Sampler.Interpolation);
            }
            else if (Channel.Path == "rotation")
            {
                var Values = ReadVector4Accessor(Document, Sampler.OutputAccessor);
                Group.Rotation = new SampledChannel<Vector4>(Times, Values, Sampler.Interpolation);
            }
            else if (Channel.Path == "scale")
            {
                var Values = ReadVector3Accessor(Document, Sampler.OutputAccessor);
                Group.Scale = new SampledChannel<Vector3>(Times, Values, Sampler.Interpolation);
            }
        }

        var Tracks = new List<BoneTrack>();
        var MaxTime = 0.0;

        foreach (var Pair in ChannelsByBone.OrderBy(Entry => Entry.Key))
        {
            var BoneIndex = Pair.Key;
            var Group = Pair.Value;
            var Bone = Skin.Bones[BoneIndex];

            var HasStepChannel = IsStepChannel(Group.Translation) ||
                IsStepChannel(Group.Rotation) ||
                IsStepChannel(Group.Scale);
            var HasNonStepChannel = IsNonStepChannel(Group.Translation) ||
                IsNonStepChannel(Group.Rotation) ||
                IsNonStepChannel(Group.Scale);
            var TrackInterpolation = HasStepChannel && !HasNonStepChannel
                ? AnimationInterpolation.Step
                : AnimationInterpolation.Linear;
            var NeedsStepHoldKeys = HasStepChannel && HasNonStepChannel;

            var RawTimes = new List<double>();
            CollectVector3ChannelTimes(Group.Translation, RawTimes, NeedsStepHoldKeys);
            CollectQuaternionChannelTimes(Group.Rotation, RawTimes, NeedsStepHoldKeys);
            CollectVector3ChannelTimes(Group.Scale, RawTimes, NeedsStepHoldKeys);
            if (RawTimes.Count == 0)
            {
                continue;
            }

            RawTimes.Sort();
            var UniqueTimes = new List<double>(RawTimes.Count);
            foreach (var RawTime in RawTimes)
            {
                var Clamped = RawTime < 0.0 ? 0.0 : RawTime;
                if (UniqueTimes.Count == 0 || Clamped - UniqueTimes[^1] > 1e-6)
                {
                    UniqueTimes.Add(Clamped);
                }
            }
            if (UniqueTimes.Count == 0)
            {
                continue;
            }

            var Keyframes = new List<BoneKeyframe>(UniqueTimes.Count);
            foreach (var Time in UniqueTimes)
            {
                var Position = Group.Translation is not null
                    ? SampleVector3Channel(Group.Translation, Time)
                    : Bone.BindTransform.Position;
                var Rotation = Group.Rotation is not null
                    ? SampleQuaternionChannel(Group.Rotation, Time)
                    : Bone.BindTransform.Rotation;
                var Scale = Group.Scale is not null
                    ? SampleVector3Channel(Group.Scale, Time)
                    : Bone.BindTransform.Scale;
                var Transform = SanitizeBoneTransform(Position, Rotation, Scale);
                Keyframes.Add(new BoneKeyframe(Time, Transform));
                if (Time > MaxTime)
                {
                    MaxTime = Time;
                }
            }

            Tracks.Add(new BoneTrack($"track_{Bone.BoneId}", Bone.BoneId, Keyframes, TrackInterpolation));
        }

        if (Tracks.Count == 0)
        {
            return null;
        }

        var Duration = Math.Max(MaxTime, MinimumAnimationDuration);
        var AnimStem = SanitizeIdentifier($"{SafePrefix}_{Animation.Name}", $"{SafePrefix}_anim_{AnimationIndex}");
        var RelativePath = AllocateUniqueRelativePath(NormalizedFolder, AnimStem, ".sskeletalanimation", UsedRelativePaths);
        var FullPath = Path.Combine(ContentRoot, RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var BareId = AllocateUniqueBareId(NormalizedFolder, AnimStem, UsedBareIds);
        var AssetId = "project://" + BareId;

        var Asset = new SkeletalAnimationAsset(
            AssetId,
            Animation.Name,
            Duration,
            DefaultAnimationSampleRate,
            Skin.Bones,
            Tracks,
            Skin.SkeletonAssetId,
            SourcePath: null,
            SourceSha256: null);

        return new BuiltAnimationRecord(Asset, BareId, RelativePath, FullPath);
    }

    private static bool IsStepChannel<TValue>(SampledChannel<TValue>? Channel)
    {
        return Channel is not null && string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonStepChannel<TValue>(SampledChannel<TValue>? Channel)
    {
        return Channel is not null && !string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectVector3ChannelTimes(SampledChannel<Vector3>? Channel, List<double> Target, bool EmitStepHoldKeys)
    {
        if (Channel is null)
        {
            return;
        }
        var IsCubic = string.Equals(Channel.Interpolation, "CUBICSPLINE", StringComparison.OrdinalIgnoreCase);
        var IsStep = string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
        var Stride = IsCubic ? 3 : 1;
        var Count = Math.Min(Channel.Times.Length, Channel.Values.Length / Stride);
        for (var Index = 0; Index < Count; Index++)
        {
            var Time = Channel.Times[Index];
            if (float.IsFinite(Time) && Time >= 0.0f)
            {
                Target.Add(Time);
            }
        }
        if (EmitStepHoldKeys && IsStep)
        {
            for (var Index = 1; Index < Count; Index++)
            {
                var LeftTime = Channel.Times[Index - 1];
                var RightTime = Channel.Times[Index];
                if (!float.IsFinite(LeftTime) || !float.IsFinite(RightTime) || LeftTime < 0.0f || RightTime <= LeftTime)
                {
                    continue;
                }
                var HoldTime = (double)RightTime - StepHoldEpsilon;
                if (HoldTime > LeftTime + 1e-5 && RightTime - HoldTime > 1e-5)
                {
                    Target.Add(HoldTime);
                }
            }
        }
        if (IsCubic)
        {
            for (var Index = 1; Index < Count; Index++)
            {
                var LeftTime = Channel.Times[Index - 1];
                var RightTime = Channel.Times[Index];
                if (!float.IsFinite(LeftTime) || !float.IsFinite(RightTime) || LeftTime < 0.0f || RightTime <= LeftTime)
                {
                    continue;
                }
                if (!IsCubicVector3IntervalCurved(Channel, Index - 1, Index))
                {
                    continue;
                }
                var Delta = (double)RightTime - LeftTime;
                var Subdivisions = Math.Max(2, (int)Math.Ceiling(Delta * DefaultAnimationSampleRate));
                for (var Step = 1; Step < Subdivisions; Step++)
                {
                    Target.Add(LeftTime + Delta * Step / Subdivisions);
                }
            }
        }
    }

    private static void CollectQuaternionChannelTimes(SampledChannel<Vector4>? Channel, List<double> Target, bool EmitStepHoldKeys)
    {
        if (Channel is null)
        {
            return;
        }
        var IsCubic = string.Equals(Channel.Interpolation, "CUBICSPLINE", StringComparison.OrdinalIgnoreCase);
        var IsStep = string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
        var Stride = IsCubic ? 3 : 1;
        var Count = Math.Min(Channel.Times.Length, Channel.Values.Length / Stride);
        for (var Index = 0; Index < Count; Index++)
        {
            var Time = Channel.Times[Index];
            if (float.IsFinite(Time) && Time >= 0.0f)
            {
                Target.Add(Time);
            }
        }
        if (EmitStepHoldKeys && IsStep)
        {
            for (var Index = 1; Index < Count; Index++)
            {
                var LeftTime = Channel.Times[Index - 1];
                var RightTime = Channel.Times[Index];
                if (!float.IsFinite(LeftTime) || !float.IsFinite(RightTime) || LeftTime < 0.0f || RightTime <= LeftTime)
                {
                    continue;
                }
                var HoldTime = (double)RightTime - StepHoldEpsilon;
                if (HoldTime > LeftTime + 1e-5 && RightTime - HoldTime > 1e-5)
                {
                    Target.Add(HoldTime);
                }
            }
        }
        if (IsCubic)
        {
            for (var Index = 1; Index < Count; Index++)
            {
                var LeftTime = Channel.Times[Index - 1];
                var RightTime = Channel.Times[Index];
                if (!float.IsFinite(LeftTime) || !float.IsFinite(RightTime) || LeftTime < 0.0f || RightTime <= LeftTime)
                {
                    continue;
                }
                if (!IsCubicQuaternionIntervalCurved(Channel, Index - 1, Index))
                {
                    continue;
                }
                var Delta = (double)RightTime - LeftTime;
                var Subdivisions = Math.Max(2, (int)Math.Ceiling(Delta * DefaultAnimationSampleRate));
                for (var Step = 1; Step < Subdivisions; Step++)
                {
                    Target.Add(LeftTime + Delta * Step / Subdivisions);
                }
            }
        }
    }

    private static bool IsCubicVector3IntervalCurved(SampledChannel<Vector3> Channel, int LeftIndex, int RightIndex)
    {
        var DeltaTime = Channel.Times[RightIndex] - Channel.Times[LeftIndex];
        var LeftValue = Channel.Values[LeftIndex * 3 + 1];
        var OutTangent = Channel.Values[LeftIndex * 3 + 2];
        var InTangent = Channel.Values[RightIndex * 3 + 0];
        var RightValue = Channel.Values[RightIndex * 3 + 1];
        float[] TestFactors = [0.25f, 0.5f, 0.75f];
        for (var Index = 0; Index < TestFactors.Length; Index++)
        {
            var Factor = TestFactors[Index];
            var Cubic = EvaluateCubicHermiteVector3(LeftValue, OutTangent, RightValue, InTangent, DeltaTime, Factor);
            var Linear = Vector3.Lerp(LeftValue, RightValue, Factor);
            if ((Cubic - Linear).LengthSquared() > 1e-8f)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsCubicQuaternionIntervalCurved(SampledChannel<Vector4> Channel, int LeftIndex, int RightIndex)
    {
        var DeltaTime = Channel.Times[RightIndex] - Channel.Times[LeftIndex];
        var LeftRaw = Channel.Values[LeftIndex * 3 + 1];
        var OutTangent = Channel.Values[LeftIndex * 3 + 2];
        var InTangent = Channel.Values[RightIndex * 3 + 0];
        var RightRaw = Channel.Values[RightIndex * 3 + 1];
        var LeftQuat = NormalizeQuaternionSafe(ToQuaternion(LeftRaw));
        var RightQuat = NormalizeQuaternionSafe(ToQuaternion(RightRaw));
        float[] TestFactors = [0.25f, 0.5f, 0.75f];
        for (var Index = 0; Index < TestFactors.Length; Index++)
        {
            var Factor = TestFactors[Index];
            var Cubic = EvaluateCubicHermiteQuaternion(LeftRaw, OutTangent, RightRaw, InTangent, DeltaTime, Factor);
            var Linear = NormalizeQuaternionSafe(Quaternion.Slerp(LeftQuat, RightQuat, Factor));
            if (1.0f - MathF.Abs(Quaternion.Dot(Cubic, Linear)) > 1e-6f)
            {
                return true;
            }
        }
        return false;
    }

    private static Vector3 EvaluateCubicHermiteVector3(
        Vector3 LeftValue,
        Vector3 OutTangent,
        Vector3 RightValue,
        Vector3 InTangent,
        float DeltaTime,
        float Factor)
    {
        var Factor2 = Factor * Factor;
        var Factor3 = Factor2 * Factor;
        var H00 = 2.0f * Factor3 - 3.0f * Factor2 + 1.0f;
        var H10 = Factor3 - 2.0f * Factor2 + Factor;
        var H01 = -2.0f * Factor3 + 3.0f * Factor2;
        var H11 = Factor3 - Factor2;
        return LeftValue * H00 +
            OutTangent * (H10 * DeltaTime) +
            RightValue * H01 +
            InTangent * (H11 * DeltaTime);
    }

    private static Quaternion EvaluateCubicHermiteQuaternion(
        Vector4 LeftValue,
        Vector4 OutTangent,
        Vector4 RightValue,
        Vector4 InTangent,
        float DeltaTime,
        float Factor)
    {
        var Factor2 = Factor * Factor;
        var Factor3 = Factor2 * Factor;
        var H00 = 2.0f * Factor3 - 3.0f * Factor2 + 1.0f;
        var H10 = Factor3 - 2.0f * Factor2 + Factor;
        var H01 = -2.0f * Factor3 + 3.0f * Factor2;
        var H11 = Factor3 - Factor2;
        var Blended = LeftValue * H00 +
            OutTangent * (H10 * DeltaTime) +
            RightValue * H01 +
            InTangent * (H11 * DeltaTime);
        return NormalizeQuaternionSafe(ToQuaternion(Blended));
    }

    private static Quaternion ToQuaternion(Vector4 Value)
    {
        return new Quaternion(Value.X, Value.Y, Value.Z, Value.W);
    }

    private static Vector3 SampleVector3Channel(SampledChannel<Vector3> Channel, double Time)
    {
        var IsCubic = string.Equals(Channel.Interpolation, "CUBICSPLINE", StringComparison.OrdinalIgnoreCase);
        var IsStep = string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
        var Stride = IsCubic ? 3 : 1;
        var Offset = IsCubic ? 1 : 0;
        var Count = Math.Min(Channel.Times.Length, Channel.Values.Length / Stride);
        if (Count <= 0)
        {
            return Vector3.Zero;
        }
        if (Count == 1 || Time <= Channel.Times[0])
        {
            return Channel.Values[Offset];
        }
        if (Time >= Channel.Times[Count - 1])
        {
            return Channel.Values[(Count - 1) * Stride + Offset];
        }

        for (var Index = 1; Index < Count; Index++)
        {
            var RightTime = (double)Channel.Times[Index];
            if (Time > RightTime)
            {
                continue;
            }
            if (Time == RightTime)
            {
                if (Index + 1 < Count && Channel.Times[Index + 1] == Channel.Times[Index])
                {
                    continue;
                }
                return Channel.Values[Index * Stride + Offset];
            }
            var LeftTime = (double)Channel.Times[Index - 1];
            var LeftValue = Channel.Values[(Index - 1) * Stride + Offset];
            if (IsStep || RightTime <= LeftTime)
            {
                return LeftValue;
            }
            var DeltaTime = (float)(RightTime - LeftTime);
            var Factor = Math.Clamp((float)((Time - LeftTime) / (RightTime - LeftTime)), 0.0f, 1.0f);
            var RightValue = Channel.Values[Index * Stride + Offset];
            if (IsCubic)
            {
                var OutTangent = Channel.Values[(Index - 1) * 3 + 2];
                var InTangent = Channel.Values[Index * 3 + 0];
                return EvaluateCubicHermiteVector3(LeftValue, OutTangent, RightValue, InTangent, DeltaTime, Factor);
            }
            return Vector3.Lerp(LeftValue, RightValue, Factor);
        }

        return Channel.Values[(Count - 1) * Stride + Offset];
    }

    private static Quaternion SampleQuaternionChannel(SampledChannel<Vector4> Channel, double Time)
    {
        var IsCubic = string.Equals(Channel.Interpolation, "CUBICSPLINE", StringComparison.OrdinalIgnoreCase);
        var IsStep = string.Equals(Channel.Interpolation, "STEP", StringComparison.OrdinalIgnoreCase);
        var Stride = IsCubic ? 3 : 1;
        var Offset = IsCubic ? 1 : 0;
        var Count = Math.Min(Channel.Times.Length, Channel.Values.Length / Stride);
        if (Count <= 0)
        {
            return Quaternion.Identity;
        }
        if (Count == 1 || Time <= Channel.Times[0])
        {
            return NormalizeQuaternionSafe(ToQuaternion(Channel.Values[Offset]));
        }
        if (Time >= Channel.Times[Count - 1])
        {
            return NormalizeQuaternionSafe(ToQuaternion(Channel.Values[(Count - 1) * Stride + Offset]));
        }

        for (var Index = 1; Index < Count; Index++)
        {
            var RightTime = (double)Channel.Times[Index];
            if (Time > RightTime)
            {
                continue;
            }
            if (Time == RightTime)
            {
                if (Index + 1 < Count && Channel.Times[Index + 1] == Channel.Times[Index])
                {
                    continue;
                }
                return NormalizeQuaternionSafe(ToQuaternion(Channel.Values[Index * Stride + Offset]));
            }
            var LeftTime = (double)Channel.Times[Index - 1];
            var LeftRaw = Channel.Values[(Index - 1) * Stride + Offset];
            if (IsStep || RightTime <= LeftTime)
            {
                return NormalizeQuaternionSafe(ToQuaternion(LeftRaw));
            }
            var DeltaTime = (float)(RightTime - LeftTime);
            var Factor = Math.Clamp((float)((Time - LeftTime) / (RightTime - LeftTime)), 0.0f, 1.0f);
            var RightRaw = Channel.Values[Index * Stride + Offset];
            if (IsCubic)
            {
                var OutTangent = Channel.Values[(Index - 1) * 3 + 2];
                var InTangent = Channel.Values[Index * 3 + 0];
                return EvaluateCubicHermiteQuaternion(LeftRaw, OutTangent, RightRaw, InTangent, DeltaTime, Factor);
            }
            var LeftValue = NormalizeQuaternionSafe(ToQuaternion(LeftRaw));
            var RightValue = NormalizeQuaternionSafe(ToQuaternion(RightRaw));
            return NormalizeQuaternionSafe(Quaternion.Slerp(LeftValue, RightValue, Factor));
        }

        return NormalizeQuaternionSafe(ToQuaternion(Channel.Values[(Count - 1) * Stride + Offset]));
    }

    private static BoneInfluences[] ReadSkinInfluences(
        ParsedGltf Document,
        GltfPrimitive Primitive,
        int VertexCount,
        int BoneCount)
    {
        var JointSets = new List<int[]>();
        var WeightSets = new List<float[]>();

        for (var SetIndex = 0; SetIndex < 3; SetIndex++)
        {
            var JointsKey = $"JOINTS_{SetIndex}";
            var WeightsKey = $"WEIGHTS_{SetIndex}";
            var HasJoints = Primitive.Attributes.TryGetValue(JointsKey, out var JointsAccessor);
            var HasWeights = Primitive.Attributes.TryGetValue(WeightsKey, out var WeightsAccessor);
            if (!HasJoints || !HasWeights)
            {
                break;
            }
            var Joints = ReadInt4Accessor(Document, JointsAccessor);
            var Weights = ReadFloat4Accessor(Document, WeightsAccessor);
            if (Joints.Length == VertexCount * 4 && Weights.Length == VertexCount * 4)
            {
                JointSets.Add(Joints);
                WeightSets.Add(Weights);
            }
        }

        var Result = new BoneInfluences[VertexCount];
        var Combined = new Dictionary<int, float>();
        for (var Vertex = 0; Vertex < VertexCount; Vertex++)
        {
            Combined.Clear();
            for (var Set = 0; Set < JointSets.Count; Set++)
            {
                var BaseOffset = Vertex * 4;
                for (var Lane = 0; Lane < 4; Lane++)
                {
                    var BoneIndex = JointSets[Set][BaseOffset + Lane];
                    var Weight = WeightSets[Set][BaseOffset + Lane];
                    if (BoneIndex < 0 || BoneIndex >= BoneCount || !float.IsFinite(Weight) || Weight <= 0.0f)
                    {
                        continue;
                    }
                    var HasCombined = Combined.TryGetValue(BoneIndex, out var Existing);
                    if (HasCombined)
                    {
                        Combined[BoneIndex] = Existing + Weight;
                    }
                    else
                    {
                        Combined[BoneIndex] = Weight;
                    }
                }
            }

            if (Combined.Count == 0)
            {
                Result[Vertex] = new BoneInfluences([0], [1.0f]);
                continue;
            }

            var Ordered = Combined
                .OrderByDescending(Entry => Entry.Value)
                .ThenBy(Entry => Entry.Key)
                .Take(SkeletalMeshAsset.MaximumInfluences)
                .ToArray();
            var WeightSum = 0.0f;
            foreach (var Entry in Ordered)
            {
                WeightSum += Entry.Value;
            }
            if (!float.IsFinite(WeightSum) || WeightSum <= 1e-6f)
            {
                Result[Vertex] = new BoneInfluences([0], [1.0f]);
                continue;
            }

            var BoneIndices = new int[Ordered.Length];
            var NormalizedWeights = new float[Ordered.Length];
            for (var Index = 0; Index < Ordered.Length; Index++)
            {
                BoneIndices[Index] = Ordered[Index].Key;
                NormalizedWeights[Index] = Ordered[Index].Value / WeightSum;
            }
            Result[Vertex] = new BoneInfluences(BoneIndices, NormalizedWeights);
        }

        return Result;
    }

    private static int[] BuildTriangleIndices(
        ParsedGltf Document,
        GltfPrimitive Primitive,
        int VertexCount,
        List<string> Diagnostics)
    {
        int[] Raw;
        if (Primitive.IndicesAccessor.HasValue)
        {
            Raw = ReadScalarIntAccessor(Document, Primitive.IndicesAccessor.Value);
        }
        else
        {
            Raw = new int[VertexCount];
            for (var Index = 0; Index < VertexCount; Index++)
            {
                Raw[Index] = Index;
            }
        }

        foreach (var IndexValue in Raw)
        {
            if (IndexValue < 0 || IndexValue >= VertexCount)
            {
                throw new InvalidDataException($"glTF mesh index {IndexValue} is out of range for {VertexCount} vertices.");
            }
        }

        if (Primitive.Mode == ModeTriangles)
        {
            var TriangleCount = Raw.Length / 3;
            if (TriangleCount == 0)
            {
                return Array.Empty<int>();
            }
            if (Raw.Length == TriangleCount * 3)
            {
                return Raw;
            }
            var Trimmed = new int[TriangleCount * 3];
            Array.Copy(Raw, Trimmed, Trimmed.Length);
            return Trimmed;
        }
        if (Primitive.Mode == ModeTriangleStrip)
        {
            if (Raw.Length < 3)
            {
                return Array.Empty<int>();
            }
            var List = new List<int>((Raw.Length - 2) * 3);
            for (var Index = 0; Index + 2 < Raw.Length; Index++)
            {
                if ((Index & 1) == 0)
                {
                    List.Add(Raw[Index]);
                    List.Add(Raw[Index + 1]);
                    List.Add(Raw[Index + 2]);
                }
                else
                {
                    List.Add(Raw[Index]);
                    List.Add(Raw[Index + 2]);
                    List.Add(Raw[Index + 1]);
                }
            }
            return List.ToArray();
        }
        if (Primitive.Mode == ModeTriangleFan)
        {
            if (Raw.Length < 3)
            {
                return Array.Empty<int>();
            }
            var List = new List<int>((Raw.Length - 2) * 3);
            for (var Index = 1; Index + 1 < Raw.Length; Index++)
            {
                List.Add(Raw[0]);
                List.Add(Raw[Index]);
                List.Add(Raw[Index + 1]);
            }
            return List.ToArray();
        }

        Diagnostics.Add($"Skipped non-triangle glTF primitive mode {Primitive.Mode}.");
        return Array.Empty<int>();
    }

    private static Matrix4x4[] ComputeSkeletonBindMatrices(IReadOnlyList<SkeletonBone> Bones)
    {
        var Parents = new int[Bones.Count];
        var IndexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var Index = 0; Index < Bones.Count; Index++)
        {
            IndexById[Bones[Index].BoneId] = Index;
        }
        for (var Index = 0; Index < Bones.Count; Index++)
        {
            var ParentId = Bones[Index].ParentBoneId;
            Parents[Index] = ParentId is not null && IndexById.TryGetValue(ParentId, out var ParentIndex)
                ? ParentIndex
                : -1;
        }

        var Matrices = new Matrix4x4[Bones.Count];
        var Ready = new bool[Bones.Count];
        void Build(int Index)
        {
            if (Ready[Index])
            {
                return;
            }
            var Parent = Parents[Index];
            if (Parent >= 0)
            {
                Build(Parent);
            }
            var Transform = Bones[Index].BindTransform;
            var Local = Matrix4x4.CreateScale(Transform.Scale) *
                Matrix4x4.CreateFromQuaternion(Transform.Rotation) *
                Matrix4x4.CreateTranslation(Transform.Position);
            Matrices[Index] = Parent < 0 ? Local : Local * Matrices[Parent];
            Ready[Index] = true;
        }
        for (var Index = 0; Index < Bones.Count; Index++)
        {
            Build(Index);
        }
        return Matrices;
    }

    private static void CommitAtomically(
        string ManifestPath,
        List<PendingFileWrite> PendingWrites,
        List<PendingAssetRecord> ManifestAdditions)
    {
        var OriginalText = File.ReadAllText(ManifestPath, Encoding.UTF8);
        var ManifestNode = JsonNode.Parse(OriginalText, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
        }) as JsonObject;
        var Entries = ManifestNode?["assets"] as JsonArray;
        if (ManifestNode is null ||
            ManifestNode["schemaVersion"]?.GetValue<int>() != AssetRegistry.ManifestSchemaVersion ||
            Entries is null)
        {
            throw new InvalidDataException("Project asset manifest must be schemaVersion 2 with an 'assets' array.");
        }

        var ExistingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ExistingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var Entry in Entries)
        {
            var IdValue = Entry?["id"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(IdValue))
            {
                ExistingIds.Add(IdValue);
            }
            var PathValue = Entry?["path"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(PathValue))
            {
                ExistingPaths.Add(PathValue.Replace('\\', '/'));
            }
        }

        foreach (var Addition in ManifestAdditions)
        {
            if (ExistingIds.Contains(Addition.BareId))
            {
                throw new InvalidDataException($"Asset id '{Addition.BareId}' is already registered in the project manifest.");
            }
            if (ExistingPaths.Contains(Addition.RelativePath))
            {
                throw new InvalidDataException($"Asset path '{Addition.RelativePath}' is already registered in the project manifest.");
            }
        }

        foreach (var Addition in ManifestAdditions)
        {
            Entries.Add(new JsonObject
            {
                ["id"] = Addition.BareId,
                ["type"] = Addition.Type,
                ["name"] = Addition.Name,
                ["path"] = Addition.RelativePath,
                ["importer"] = Addition.Importer,
                ["tags"] = new JsonArray("gltf"),
            });
        }

        var UpdatedManifestText = ManifestNode.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
        }) + "\n";

        var StagedManifest = ManifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var CreatedFiles = new List<string>(PendingWrites.Count);
        var Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            File.WriteAllText(StagedManifest, UpdatedManifestText, Utf8NoBom);
            foreach (var Pending in PendingWrites)
            {
                var DirectoryPath = Path.GetDirectoryName(Pending.FullPath);
                if (!string.IsNullOrWhiteSpace(DirectoryPath))
                {
                    Directory.CreateDirectory(DirectoryPath);
                }
                if (Pending.BinaryBytes is not null)
                {
                    File.WriteAllBytes(Pending.FullPath, Pending.BinaryBytes);
                }
                else
                {
                    File.WriteAllText(Pending.FullPath, Pending.TextContent ?? string.Empty, Utf8NoBom);
                }
                CreatedFiles.Add(Pending.FullPath);
            }
            File.Move(StagedManifest, ManifestPath, overwrite: true);
        }
        catch
        {
            foreach (var CreatedFile in CreatedFiles)
            {
                try
                {
                    if (File.Exists(CreatedFile))
                    {
                        File.Delete(CreatedFile);
                    }
                }
                catch
                {
                    // Best-effort rollback of newly created files.
                }
            }
            throw;
        }
        finally
        {
            if (File.Exists(StagedManifest))
            {
                File.Delete(StagedManifest);
            }
        }
    }

    private static float[] ReadAccessorFloats(ParsedGltf Document, int AccessorIndex, int ExpectedComponents)
    {
        if (AccessorIndex < 0 || AccessorIndex >= Document.Accessors.Count)
        {
            throw new InvalidDataException($"glTF accessor index {AccessorIndex} is out of range.");
        }
        var Accessor = Document.Accessors[AccessorIndex];
        var ActualComponents = ComponentCountForType(Accessor.Type);
        if (ActualComponents != ExpectedComponents)
        {
            throw new InvalidDataException($"glTF accessor[{AccessorIndex}] has type '{Accessor.Type}' ({ActualComponents} components), expected {ExpectedComponents}.");
        }

        var Result = new float[Accessor.Count * ExpectedComponents];
        var ComponentSize = ComponentByteSize(Accessor.ComponentType);
        var ElementSize = ComponentSize * ExpectedComponents;

        if (Accessor.BufferViewIndex.HasValue)
        {
            var View = Document.BufferViews[Accessor.BufferViewIndex.Value];
            var Buffer = Document.Buffers[View.BufferIndex];
            var Stride = View.ByteStride > 0 ? View.ByteStride : ElementSize;
            if (Stride < ElementSize)
            {
                throw new InvalidDataException($"glTF accessor[{AccessorIndex}] byteStride {Stride} is smaller than element size {ElementSize}.");
            }
            var BaseOffset = View.ByteOffset + Accessor.ByteOffset;
            if (Accessor.Count > 0)
            {
                var LastEnd = (long)BaseOffset + (long)(Accessor.Count - 1) * Stride + ElementSize;
                if (LastEnd > (long)View.ByteOffset + View.ByteLength)
                {
                    throw new InvalidDataException($"glTF accessor[{AccessorIndex}] extends beyond its bufferView bounds.");
                }
            }

            for (var Item = 0; Item < Accessor.Count; Item++)
            {
                var ItemOffset = BaseOffset + Item * Stride;
                for (var Component = 0; Component < ExpectedComponents; Component++)
                {
                    Result[Item * ExpectedComponents + Component] = ReadFloatComponent(
                        Buffer,
                        ItemOffset + Component * ComponentSize,
                        Accessor.ComponentType,
                        Accessor.Normalized);
                }
            }
        }

        if (Accessor.Sparse is not null)
        {
            var Sparse = Accessor.Sparse;
            var IndicesView = Document.BufferViews[Sparse.IndicesBufferView];
            var IndicesBuffer = Document.Buffers[IndicesView.BufferIndex];
            var IndexCompSize = ComponentByteSize(Sparse.IndicesComponentType);
            var IndicesBase = IndicesView.ByteOffset + Sparse.IndicesByteOffset;

            var ValuesView = Document.BufferViews[Sparse.ValuesBufferView];
            var ValuesBuffer = Document.Buffers[ValuesView.BufferIndex];
            var ValuesBase = ValuesView.ByteOffset + Sparse.ValuesByteOffset;

            for (var SparseItem = 0; SparseItem < Sparse.Count; SparseItem++)
            {
                var TargetIndex = ReadIntComponent(
                    IndicesBuffer,
                    IndicesBase + SparseItem * IndexCompSize,
                    Sparse.IndicesComponentType);
                if (TargetIndex < 0 || TargetIndex >= Accessor.Count)
                {
                    throw new InvalidDataException($"glTF sparse accessor[{AccessorIndex}] target index {TargetIndex} is out of range.");
                }
                var ValueOffset = ValuesBase + SparseItem * ElementSize;
                for (var Component = 0; Component < ExpectedComponents; Component++)
                {
                    Result[TargetIndex * ExpectedComponents + Component] = ReadFloatComponent(
                        ValuesBuffer,
                        ValueOffset + Component * ComponentSize,
                        Accessor.ComponentType,
                        Accessor.Normalized);
                }
            }
        }

        return Result;
    }

    private static int[] ReadAccessorInts(ParsedGltf Document, int AccessorIndex, int ExpectedComponents)
    {
        if (AccessorIndex < 0 || AccessorIndex >= Document.Accessors.Count)
        {
            throw new InvalidDataException($"glTF accessor index {AccessorIndex} is out of range.");
        }
        var Accessor = Document.Accessors[AccessorIndex];
        var ActualComponents = ComponentCountForType(Accessor.Type);
        if (ActualComponents != ExpectedComponents)
        {
            throw new InvalidDataException($"glTF accessor[{AccessorIndex}] has type '{Accessor.Type}', expected {ExpectedComponents} component(s).");
        }

        var Result = new int[Accessor.Count * ExpectedComponents];
        if (!Accessor.BufferViewIndex.HasValue)
        {
            return Result;
        }

        var ComponentSize = ComponentByteSize(Accessor.ComponentType);
        var ElementSize = ComponentSize * ExpectedComponents;
        var View = Document.BufferViews[Accessor.BufferViewIndex.Value];
        var Buffer = Document.Buffers[View.BufferIndex];
        var Stride = View.ByteStride > 0 ? View.ByteStride : ElementSize;
        if (Stride < ElementSize)
        {
            throw new InvalidDataException($"glTF accessor[{AccessorIndex}] byteStride is smaller than element size.");
        }
        var BaseOffset = View.ByteOffset + Accessor.ByteOffset;
        if (Accessor.Count > 0)
        {
            var LastEnd = (long)BaseOffset + (long)(Accessor.Count - 1) * Stride + ElementSize;
            if (LastEnd > (long)View.ByteOffset + View.ByteLength)
            {
                throw new InvalidDataException($"glTF accessor[{AccessorIndex}] extends beyond its bufferView bounds.");
            }
        }

        for (var Item = 0; Item < Accessor.Count; Item++)
        {
            var ItemOffset = BaseOffset + Item * Stride;
            for (var Component = 0; Component < ExpectedComponents; Component++)
            {
                Result[Item * ExpectedComponents + Component] = ReadIntComponent(
                    Buffer,
                    ItemOffset + Component * ComponentSize,
                    Accessor.ComponentType);
            }
        }
        return Result;
    }

    private static float[] ReadScalarFloatAccessor(ParsedGltf Document, int AccessorIndex) { return ReadAccessorFloats(Document, AccessorIndex, 1); }

    private static int[] ReadScalarIntAccessor(ParsedGltf Document, int AccessorIndex) { return ReadAccessorInts(Document, AccessorIndex, 1); }

    private static int[] ReadInt4Accessor(ParsedGltf Document, int AccessorIndex) { return ReadAccessorInts(Document, AccessorIndex, 4); }

    private static float[] ReadFloat4Accessor(ParsedGltf Document, int AccessorIndex) { return ReadAccessorFloats(Document, AccessorIndex, 4); }

    private static Vector2[] ReadVector2Accessor(ParsedGltf Document, int AccessorIndex)
    {
        var Data = ReadAccessorFloats(Document, AccessorIndex, 2);
        var Result = new Vector2[Data.Length / 2];
        for (var Index = 0; Index < Result.Length; Index++)
        {
            Result[Index] = new Vector2(Data[Index * 2], Data[Index * 2 + 1]);
        }
        return Result;
    }

    private static Vector3[] ReadVector3Accessor(ParsedGltf Document, int AccessorIndex)
    {
        var Data = ReadAccessorFloats(Document, AccessorIndex, 3);
        var Result = new Vector3[Data.Length / 3];
        for (var Index = 0; Index < Result.Length; Index++)
        {
            Result[Index] = new Vector3(Data[Index * 3], Data[Index * 3 + 1], Data[Index * 3 + 2]);
        }
        return Result;
    }

    private static Vector4[] ReadVector4Accessor(ParsedGltf Document, int AccessorIndex)
    {
        var Data = ReadAccessorFloats(Document, AccessorIndex, 4);
        var Result = new Vector4[Data.Length / 4];
        for (var Index = 0; Index < Result.Length; Index++)
        {
            Result[Index] = new Vector4(
                Data[Index * 4],
                Data[Index * 4 + 1],
                Data[Index * 4 + 2],
                Data[Index * 4 + 3]);
        }
        return Result;
    }

    private static Matrix4x4[] ReadMatrix4x4Accessor(ParsedGltf Document, int AccessorIndex)
    {
        var Data = ReadAccessorFloats(Document, AccessorIndex, 16);
        var Result = new Matrix4x4[Data.Length / 16];
        for (var Index = 0; Index < Result.Length; Index++)
        {
            var Base = Index * 16;
            Result[Index] = new Matrix4x4(
                Data[Base + 0], Data[Base + 1], Data[Base + 2], Data[Base + 3],
                Data[Base + 4], Data[Base + 5], Data[Base + 6], Data[Base + 7],
                Data[Base + 8], Data[Base + 9], Data[Base + 10], Data[Base + 11],
                Data[Base + 12], Data[Base + 13], Data[Base + 14], Data[Base + 15]);
        }
        return Result;
    }

    private static int ComponentCountForType(string TypeName)
    {
        return TypeName switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            "MAT2" => 4,
            "MAT3" => 9,
            "MAT4" => 16,
            _ => throw new InvalidDataException($"Unsupported glTF accessor type '{TypeName}'."),
        };
    }

    private static int ComponentByteSize(int ComponentType)
    {
        return ComponentType switch
        {
            ComponentByte => 1,
            ComponentUnsignedByte => 1,
            ComponentShort => 2,
            ComponentUnsignedShort => 2,
            ComponentUnsignedInt => 4,
            ComponentFloat => 4,
            _ => throw new InvalidDataException($"Unsupported glTF componentType {ComponentType}."),
        };
    }

    private static float ReadFloatComponent(byte[] Buffer, int Offset, int ComponentType, bool Normalized)
    {
        var Span = Buffer.AsSpan(Offset);
        switch (ComponentType)
        {
            case ComponentFloat:
                return BinaryPrimitives.ReadSingleLittleEndian(Span);
            case ComponentByte:
            {
                var Value = unchecked((sbyte)Span[0]);
                return Normalized ? Math.Max(Value / 127.0f, -1.0f) : Value;
            }
            case ComponentUnsignedByte:
            {
                var Value = Span[0];
                return Normalized ? Value / 255.0f : Value;
            }
            case ComponentShort:
            {
                var Value = BinaryPrimitives.ReadInt16LittleEndian(Span);
                return Normalized ? Math.Max(Value / 32767.0f, -1.0f) : Value;
            }
            case ComponentUnsignedShort:
            {
                var Value = BinaryPrimitives.ReadUInt16LittleEndian(Span);
                return Normalized ? Value / 65535.0f : Value;
            }
            case ComponentUnsignedInt:
                return BinaryPrimitives.ReadUInt32LittleEndian(Span);
            default:
                throw new InvalidDataException($"Unsupported glTF componentType {ComponentType}.");
        }
    }

    private static int ReadIntComponent(byte[] Buffer, int Offset, int ComponentType)
    {
        var Span = Buffer.AsSpan(Offset);
        return ComponentType switch
        {
            ComponentByte => unchecked((sbyte)Span[0]),
            ComponentUnsignedByte => Span[0],
            ComponentShort => BinaryPrimitives.ReadInt16LittleEndian(Span),
            ComponentUnsignedShort => BinaryPrimitives.ReadUInt16LittleEndian(Span),
            ComponentUnsignedInt => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(Span)),
            _ => throw new InvalidDataException($"Unsupported glTF integer componentType {ComponentType}."),
        };
    }

    private static byte[] ResolveUriBytes(string UriText, string BaseDirectory, out string? MimeType)
    {
        MimeType = null;
        if (string.IsNullOrWhiteSpace(UriText))
        {
            throw new InvalidDataException("glTF URI cannot be empty.");
        }

        if (UriText.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var CommaIndex = UriText.IndexOf(',');
            if (CommaIndex < 0)
            {
                throw new InvalidDataException("glTF data URI is missing its ',' payload separator.");
            }
            var Header = UriText[5..CommaIndex];
            if (!Header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Only base64-encoded glTF data URIs are supported.");
            }
            var Media = Header[..^7].Trim();
            if (Media.Length > 0)
            {
                MimeType = Media;
            }
            var Payload = UriText[(CommaIndex + 1)..];
            return Convert.FromBase64String(Payload);
        }

        var Decoded = Uri.UnescapeDataString(UriText).Trim();
        if (Path.IsPathRooted(Decoded) || Decoded.Contains(':') || Decoded.Contains('\\') ||
            Decoded.Any(Character => char.IsControl(Character)))
        {
            throw new InvalidDataException($"glTF external URI '{UriText}' must be a safe relative path.");
        }
        var Segments = Decoded.Split('/');
        if (Segments.Any(Segment => Segment.Length == 0 || Segment is "." or ".."))
        {
            throw new InvalidDataException($"glTF external URI '{UriText}' must not contain path traversal segments.");
        }

        var FullBase = Path.GetFullPath(BaseDirectory);
        var Candidate = Path.GetFullPath(Path.Combine(FullBase, Decoded.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsPathInsideRoot(Candidate, FullBase, AllowEqual: false))
        {
            throw new InvalidDataException($"glTF external URI '{UriText}' escapes the source directory.");
        }
        if (!File.Exists(Candidate))
        {
            throw new FileNotFoundException($"glTF external resource was not found: '{UriText}'.", Candidate);
        }
        return File.ReadAllBytes(Candidate);
    }

    private static string ResolveImageExtension(string? MimeType, string? UriHint, byte[] Bytes)
    {
        if (string.Equals(MimeType, "image/png", StringComparison.OrdinalIgnoreCase))
        {
            return ".png";
        }
        if (string.Equals(MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(MimeType, "image/jpg", StringComparison.OrdinalIgnoreCase))
        {
            return ".jpg";
        }
        if (string.Equals(MimeType, "image/bmp", StringComparison.OrdinalIgnoreCase))
        {
            return ".bmp";
        }
        if (Bytes.Length >= 8 &&
            Bytes[0] == 0x89 && Bytes[1] == 0x50 && Bytes[2] == 0x4E && Bytes[3] == 0x47)
        {
            return ".png";
        }
        if (Bytes.Length >= 3 &&
            Bytes[0] == 0xFF && Bytes[1] == 0xD8 && Bytes[2] == 0xFF)
        {
            return ".jpg";
        }
        if (!string.IsNullOrWhiteSpace(UriHint))
        {
            var HintExt = Path.GetExtension(UriHint);
            if (TextureAsset.IsSupportedImageExtension(HintExt))
            {
                return HintExt.ToLowerInvariant();
            }
        }
        throw new InvalidDataException("glTF image format is unsupported; expected PNG or JPEG.");
    }

    private static TextureWrapMode MapWrapMode(int Wrap)
    {
        return Wrap switch
        {
            WrapClampToEdge => TextureWrapMode.ClampToEdge,
            WrapMirroredRepeat => TextureWrapMode.MirroredRepeat,
            _ => TextureWrapMode.Repeat,
        };
    }

    private static TextureFilterMode MapFilterMode(int? MagFilter, int? MinFilter)
    {
        if (MagFilter == FilterNearest ||
            MinFilter is FilterNearest or FilterNearestMipmapNearest or FilterNearestMipmapLinear)
        {
            return TextureFilterMode.Nearest;
        }
        return TextureFilterMode.Linear;
    }

    private static void DecomposeTrs(Matrix4x4 Matrix, out Vector3 Translation, out Quaternion Rotation, out Vector3 Scale)
    {
        var Decomposed = Matrix4x4.Decompose(Matrix, out var RawScale, out var RawRotation, out var RawTranslation);
        if (Decomposed &&
            IsFinite(RawTranslation) &&
            IsFinite(RawRotation) &&
            IsFinite(RawScale))
        {
            Translation = RawTranslation;
            Rotation = NormalizeQuaternionSafe(RawRotation);
            Scale = RawScale;
            return;
        }
        Translation = new Vector3(Matrix.M41, Matrix.M42, Matrix.M43);
        if (!IsFinite(Translation))
        {
            Translation = Vector3.Zero;
        }
        var ScaleX = new Vector3(Matrix.M11, Matrix.M12, Matrix.M13).Length();
        var ScaleY = new Vector3(Matrix.M21, Matrix.M22, Matrix.M23).Length();
        var ScaleZ = new Vector3(Matrix.M31, Matrix.M32, Matrix.M33).Length();
        Scale = new Vector3(
            ScaleX > 1e-5f ? ScaleX : 1.0f,
            ScaleY > 1e-5f ? ScaleY : 1.0f,
            ScaleZ > 1e-5f ? ScaleZ : 1.0f);
        Rotation = Quaternion.Identity;
    }

    private static BoneTransform SanitizeBoneTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
    {
        var SafePosition = IsFinite(Position) ? Position : Vector3.Zero;
        var SafeRotation = NormalizeQuaternionSafe(Rotation);
        var SafeScale = new Vector3(
            float.IsFinite(Scale.X) && MathF.Abs(Scale.X) > 1e-5f ? MathF.Abs(Scale.X) : 1.0f,
            float.IsFinite(Scale.Y) && MathF.Abs(Scale.Y) > 1e-5f ? MathF.Abs(Scale.Y) : 1.0f,
            float.IsFinite(Scale.Z) && MathF.Abs(Scale.Z) > 1e-5f ? MathF.Abs(Scale.Z) : 1.0f);
        return new BoneTransform(SafePosition, SafeRotation, SafeScale);
    }

    private static Matrix4x4 ComputeNormalMatrix(Matrix4x4 Transform)
    {
        var Linear = new Matrix4x4(
            Transform.M11, Transform.M12, Transform.M13, 0.0f,
            Transform.M21, Transform.M22, Transform.M23, 0.0f,
            Transform.M31, Transform.M32, Transform.M33, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f);
        var Inverted = Matrix4x4.Invert(Linear, out var Inverse);
        if (Inverted &&
            float.IsFinite(Inverse.M11) && float.IsFinite(Inverse.M12) && float.IsFinite(Inverse.M13) &&
            float.IsFinite(Inverse.M21) && float.IsFinite(Inverse.M22) && float.IsFinite(Inverse.M23) &&
            float.IsFinite(Inverse.M31) && float.IsFinite(Inverse.M32) && float.IsFinite(Inverse.M33))
        {
            return Matrix4x4.Transpose(Inverse);
        }
        return Linear;
    }

    private static AssetVector3 NormalizeNormalSafe(Vector3 Value)
    {
        if (!IsFinite(Value))
        {
            return new AssetVector3(0.0f, 1.0f, 0.0f);
        }
        var LengthSquared = Value.LengthSquared();
        if (!float.IsFinite(LengthSquared) || LengthSquared < 1e-12f)
        {
            return new AssetVector3(0.0f, 1.0f, 0.0f);
        }
        var Normalized = Vector3.Normalize(Value);
        return new AssetVector3(Normalized.X, Normalized.Y, Normalized.Z);
    }

    private static Quaternion NormalizeQuaternionSafe(Quaternion Value)
    {
        if (!IsFinite(Value))
        {
            return Quaternion.Identity;
        }
        var LengthSquared = Value.LengthSquared();
        if (LengthSquared < 1e-8f)
        {
            return Quaternion.Identity;
        }
        return Quaternion.Normalize(Value);
    }

    private static bool IsFinite(Vector3 Value)
    {
        return float.IsFinite(Value.X) && float.IsFinite(Value.Y) && float.IsFinite(Value.Z);
    }

    private static bool IsFinite(Quaternion Value)
    {
        return float.IsFinite(Value.X) && float.IsFinite(Value.Y) &&
            float.IsFinite(Value.Z) && float.IsFinite(Value.W);
    }

    private static string NormalizeTargetFolder(string TargetFolder)
    {
        if (string.IsNullOrWhiteSpace(TargetFolder))
        {
            return string.Empty;
        }
        var Normalized = TargetFolder.Trim().Replace('\\', '/').Trim('/');
        if (Normalized.Length == 0)
        {
            return string.Empty;
        }
        if (Path.IsPathRooted(Normalized) || Normalized.Contains(':') ||
            Normalized.Any(Character => char.IsControl(Character) || "<>\"|?*".Contains(Character)))
        {
            throw new InvalidDataException($"Invalid target folder '{TargetFolder}'.");
        }
        var Segments = Normalized.Split('/');
        if (Segments.Any(Segment => Segment.Length == 0 || Segment is "." or ".."))
        {
            throw new InvalidDataException($"Target folder '{TargetFolder}' must not contain path traversal segments.");
        }
        if (Segments[0].Equals("Plugins", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Target folder cannot point into Plugins; choose a project Content folder.");
        }
        return string.Join('/', Segments);
    }

    private static bool IsPathInsideRoot(string CandidatePath, string RootPath, bool AllowEqual)
    {
        var FullRoot = Path.GetFullPath(RootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var FullCandidate = Path.GetFullPath(CandidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (AllowEqual && string.Equals(FullCandidate, FullRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var Prefix = FullRoot + Path.DirectorySeparatorChar;
        return FullCandidate.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeIdentifier(string Value, string Fallback)
    {
        var Builder = new StringBuilder();
        foreach (var Character in Value.Trim())
        {
            if (char.IsLetterOrDigit(Character) || Character is '_' or '-')
            {
                Builder.Append(Character);
            }
            else if (Character is ' ' or '.' or '/')
            {
                Builder.Append('_');
            }
        }
        var Result = Builder.ToString().Trim('_');
        return Result.Length == 0 ? Fallback : Result;
    }

    private static string SanitizeBoneId(string Value, string Fallback)
    {
        var Builder = new StringBuilder();
        foreach (var Character in Value.Trim())
        {
            if (char.IsLetterOrDigit(Character) || Character is '_' or '-' or '.')
            {
                Builder.Append(Character);
            }
            else if (char.IsWhiteSpace(Character))
            {
                Builder.Append('_');
            }
        }
        var Result = Builder.ToString().Trim('_');
        return Result.Length == 0 ? Fallback : Result;
    }

    private static string AllocateUniqueRelativePath(
        string NormalizedFolder,
        string Stem,
        string Extension,
        HashSet<string> UsedRelativePaths)
    {
        var Prefix = NormalizedFolder.Length == 0 ? string.Empty : NormalizedFolder + "/";
        var Candidate = Prefix + Stem + Extension;
        var Counter = 1;
        while (!UsedRelativePaths.Add(Candidate))
        {
            Candidate = $"{Prefix}{Stem}_{Counter}{Extension}";
            Counter++;
        }
        return Candidate;
    }

    private static string AllocateUniqueBareId(
        string NormalizedFolder,
        string Stem,
        HashSet<string> UsedBareIds)
    {
        var FolderId = NormalizedFolder.Length == 0
            ? "imported"
            : string.Join('/', NormalizedFolder.Split('/').Select(Segment => SanitizeIdentifier(Segment, "folder").ToLowerInvariant()));
        var BaseSlug = SanitizeIdentifier(Stem, "asset").ToLowerInvariant();
        var Candidate = $"{FolderId}/{BaseSlug}";
        var Counter = 1;
        while (!UsedBareIds.Add(Candidate))
        {
            Candidate = $"{FolderId}/{BaseSlug}_{Counter}";
            Counter++;
        }
        return Candidate;
    }

    private static int RequireNonNegativeInt(JsonElement Element, string PropertyName, string Context)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        var Value = -1;
        var Parsed = HasProperty && Property.ValueKind == JsonValueKind.Number && Property.TryGetInt32(out Value);
        if (!Parsed || Value < 0)
        {
            throw new InvalidDataException($"glTF {Context}.{PropertyName} must be a non-negative integer.");
        }
        return Value;
    }

    private static int OptionalNonNegativeInt(JsonElement Element, string PropertyName, int DefaultValue)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind == JsonValueKind.Null)
        {
            return DefaultValue;
        }
        var Value = -1;
        var Parsed = Property.ValueKind == JsonValueKind.Number && Property.TryGetInt32(out Value);
        if (!Parsed || Value < 0)
        {
            throw new InvalidDataException($"glTF property '{PropertyName}' must be a non-negative integer.");
        }
        return Value;
    }

    private static int? OptionalNullableNonNegativeInt(JsonElement Element, string PropertyName)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        var Value = -1;
        var Parsed = Property.ValueKind == JsonValueKind.Number && Property.TryGetInt32(out Value);
        if (!Parsed || Value < 0)
        {
            throw new InvalidDataException($"glTF property '{PropertyName}' must be a non-negative integer.");
        }
        return Value;
    }

    private static int? ReadTextureInfoIndex(JsonElement Parent, string PropertyName)
    {
        var HasProperty = Parent.TryGetProperty(PropertyName, out var TextureInfo);
        if (!HasProperty || TextureInfo.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return OptionalNullableNonNegativeInt(TextureInfo, "index");
    }

    private static bool OptionalBool(JsonElement Element, string PropertyName, bool DefaultValue)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind == JsonValueKind.Null)
        {
            return DefaultValue;
        }
        if (Property.ValueKind == JsonValueKind.True)
        {
            return true;
        }
        if (Property.ValueKind == JsonValueKind.False)
        {
            return false;
        }
        throw new InvalidDataException($"glTF property '{PropertyName}' must be a boolean.");
    }

    private static float OptionalFloat(JsonElement Element, string PropertyName, float DefaultValue)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind == JsonValueKind.Null)
        {
            return DefaultValue;
        }
        var Value = 0.0f;
        var Parsed = Property.ValueKind == JsonValueKind.Number && Property.TryGetSingle(out Value);
        if (!Parsed || !float.IsFinite(Value))
        {
            throw new InvalidDataException($"glTF property '{PropertyName}' must be a finite number.");
        }
        return Value;
    }

    private static string RequireString(JsonElement Element, string PropertyName, string Context)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(Property.GetString()))
        {
            throw new InvalidDataException($"glTF {Context}.{PropertyName} must be a non-empty string.");
        }
        return Property.GetString()!;
    }

    private static string? OptionalString(JsonElement Element, string PropertyName)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        return Property.ValueKind == JsonValueKind.String ? Property.GetString() : null;
    }

    private static JsonElement RequireObject(JsonElement Element, string PropertyName, string Context)
    {
        var HasProperty = Element.TryGetProperty(PropertyName, out var Property);
        if (!HasProperty || Property.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"glTF {Context}.{PropertyName} must be an object.");
        }
        return Property;
    }

    private static float[] ReadFloatArray(JsonElement ArrayElement, int ExpectedLength, string Context)
    {
        var Result = new float[ExpectedLength];
        var Index = 0;
        foreach (var Item in ArrayElement.EnumerateArray())
        {
            if (Index >= ExpectedLength)
            {
                throw new InvalidDataException($"glTF {Context} has more than {ExpectedLength} values.");
            }
            var Value = 0.0f;
            var Parsed = Item.ValueKind == JsonValueKind.Number && Item.TryGetSingle(out Value);
            if (!Parsed || !float.IsFinite(Value))
            {
                throw new InvalidDataException($"glTF {Context}[{Index}] must be a finite number.");
            }
            Result[Index] = Value;
            Index++;
        }
        if (Index != ExpectedLength)
        {
            throw new InvalidDataException($"glTF {Context} requires exactly {ExpectedLength} values.");
        }
        return Result;
    }

    private sealed record GltfBufferView(int BufferIndex, int ByteOffset, int ByteLength, int ByteStride);

    private sealed record GltfSparseAccessor(
        int Count,
        int IndicesBufferView,
        int IndicesByteOffset,
        int IndicesComponentType,
        int ValuesBufferView,
        int ValuesByteOffset);

    private sealed record GltfAccessor(
        int? BufferViewIndex,
        int ByteOffset,
        int ComponentType,
        bool Normalized,
        int Count,
        string Type,
        GltfSparseAccessor? Sparse);

    private sealed record GltfSampler(int WrapS, int WrapT, int? MagFilter, int? MinFilter);

    private sealed record GltfImage(string? Name, string Extension, byte[] Bytes);

    private sealed record GltfTexture(string? Name, int? Source, int? Sampler);

    private sealed record GltfMaterial(
        string Name,
        Vector4 BaseColor,
        float Metallic,
        float Roughness,
        int? BaseColorTexture,
        int? NormalTexture,
        int? MetallicRoughnessTexture,
        float NormalScale,
        string AlphaMode);

    private sealed record GltfPrimitive(
        Dictionary<string, int> Attributes,
        int? IndicesAccessor,
        int? MaterialIndex,
        int Mode);

    private sealed record GltfMesh(string Name, List<GltfPrimitive> Primitives);

    private sealed record GltfNode(
        string Name,
        int? MeshIndex,
        int? SkinIndex,
        List<int> Children,
        Vector3 Translation,
        Quaternion Rotation,
        Vector3 Scale,
        Matrix4x4 LocalMatrix);

    private sealed record GltfSkin(string Name, int? InverseBindMatrices, List<int> Joints);

    private sealed record GltfAnimationSampler(int InputAccessor, int OutputAccessor, string Interpolation);

    private sealed record GltfAnimationChannel(int SamplerIndex, int NodeIndex, string Path);

    private sealed record GltfAnimation(string Name, List<GltfAnimationSampler> Samplers, List<GltfAnimationChannel> Channels);

    private sealed record ParsedGltf(
        List<byte[]> Buffers,
        List<GltfBufferView> BufferViews,
        List<GltfAccessor> Accessors,
        List<GltfSampler> Samplers,
        List<GltfImage> Images,
        List<GltfTexture> Textures,
        List<GltfMaterial> Materials,
        List<GltfMesh> Meshes,
        List<GltfNode> Nodes,
        List<GltfSkin> Skins,
        List<GltfAnimation> Animations,
        List<int> SceneRootNodes);

    private sealed class ImportedSkinData
    {
        public ImportedSkinData(
            int SkinIndex,
            string Name,
            string SkeletonAssetId,
            string SkeletonBareId,
            string SkeletonStem,
            string SkeletonRelativePath,
            string SkeletonFullPath,
            List<SkeletonBone> Bones,
            Dictionary<int, int> JointToBoneIndex,
            Matrix4x4[] BindModelMatrices,
            Matrix4x4[]? InverseBindMatrices)
        {
            this.SkinIndex = SkinIndex;
            this.Name = Name;
            this.SkeletonAssetId = SkeletonAssetId;
            this.SkeletonBareId = SkeletonBareId;
            this.SkeletonStem = SkeletonStem;
            this.SkeletonRelativePath = SkeletonRelativePath;
            this.SkeletonFullPath = SkeletonFullPath;
            this.Bones = Bones;
            this.JointToBoneIndex = JointToBoneIndex;
            this.BindModelMatrices = BindModelMatrices;
            this.InverseBindMatrices = InverseBindMatrices;
        }

        public int SkinIndex
        {
            get;
        }

        public string Name
        {
            get;
        }

        public string SkeletonAssetId
        {
            get;
        }

        public string SkeletonBareId
        {
            get;
        }

        public string SkeletonStem
        {
            get;
        }

        public string SkeletonRelativePath
        {
            get;
        }

        public string SkeletonFullPath
        {
            get;
        }

        public List<SkeletonBone> Bones
        {
            get;
        }

        public Dictionary<int, int> JointToBoneIndex
        {
            get;
        }

        public Matrix4x4[] BindModelMatrices
        {
            get;
        }

        public Matrix4x4[]? InverseBindMatrices
        {
            get;
        }

        public string? PreviewMeshId
        {
            get;
            set;
        }
    }

    private sealed record SampledChannel<TValue>(float[] Times, TValue[] Values, string Interpolation);

    private sealed class BoneChannelGroup
    {
        public SampledChannel<Vector3>? Translation
        {
            get;
            set;
        }

        public SampledChannel<Vector4>? Rotation
        {
            get;
            set;
        }

        public SampledChannel<Vector3>? Scale
        {
            get;
            set;
        }
    }

    private sealed record BuiltAnimationRecord(
        SkeletalAnimationAsset Asset,
        string BareId,
        string RelativePath,
        string FullPath);

    private sealed record PendingFileWrite(string FullPath, byte[]? BinaryBytes, string? TextContent);

    private sealed record PendingAssetRecord(
        string BareId,
        string Type,
        string Name,
        string RelativePath,
        string Importer);
}
