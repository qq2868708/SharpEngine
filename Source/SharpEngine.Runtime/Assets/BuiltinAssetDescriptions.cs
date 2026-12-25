using System.Text.Json;
using SharpEngine.Animation;
using SharpEngine.Audio;

namespace SharpEngine.Assets;

/// <summary>Mesh texture coordinates using top-left origin (0,0) to bottom-right (1,1).</summary>
public readonly record struct AssetVector2(float U, float V);

/// <summary>Mesh positions are local-space units, using Y as the up axis.</summary>
public readonly record struct AssetVector3(float X, float Y, float Z);

public readonly record struct AssetColor(float R, float G, float B, float A = 1);

public sealed record MeshAssetDescription(
    string Name,
    string Primitive,
    IReadOnlyList<AssetVector3> Positions,
    IReadOnlyList<int> Indices,
    string? DefaultMaterial,
    IReadOnlyList<AssetVector2>? Uvs = null,
    IReadOnlyList<AssetVector3>? Normals = null);

public enum MaterialBlendMode : uint
{
    Opaque = 0,
    AlphaBlend = 1,
    Additive = 2,
}

public sealed record MaterialAssetDescription(
    string Name,
    string Shader,
    AssetColor BaseColor,
    float Metallic,
    float Roughness,
    string? AlbedoMap = null,
    string? NormalMap = null,
    string? MetallicRoughnessMap = null,
    float NormalScale = 1.0f,
    MaterialBlendMode BlendMode = MaterialBlendMode.Opaque,
    AssetColor EmissiveColor = default,
    float EmissiveIntensity = 0.0f);

/// <summary>Loads the data-only engine mesh/material formats through the registry.</summary>
public static class AssetContent
{
    /// <summary>Loads a manifest-backed skeletal animation source asset.</summary>
    public static SkeletalAnimationAsset LoadSkeletalAnimation(AssetRegistry registry, string id) =>
        SkeletalAnimationContent.Load(registry, id);

    public static StaticMeshAsset LoadStaticMesh(AssetRegistry registry, string id)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var descriptor = registry.Find(id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{id}'");
        if (!string.Equals(descriptor.Type, "Mesh", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(descriptor.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Asset '{id}' is {descriptor.Type}, expected Mesh or StaticMesh");
        var path = registry.ResolvePath(descriptor) ?? throw new InvalidDataException(
            $"Asset '{id}' has no resolved path");
        if (path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(descriptor.Importer, "SharpEngine.Obj", StringComparison.OrdinalIgnoreCase))
        {
            var mesh = WavefrontObjImporter.Load(path, descriptor.Name);
            return new StaticMeshAsset(id, mesh.Name, mesh.Primitive, "Y-up",
                mesh.Positions, mesh.Indices, mesh.DefaultMaterial,
                Uvs: mesh.Uvs, Normals: mesh.Normals);
        }
        var parsed = StaticMeshAsset.Parse(File.ReadAllText(path), path, id);
        if (!string.Equals(parsed.AssetId, id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Static mesh '{id}' does not match its serialized assetId '{parsed.AssetId}'");
        if (parsed.SourcePath is not null)
            SourceAssetContract.ResolveAndValidate(registry, descriptor, parsed.SourcePath,
                parsed.SourceSha256!);
        return parsed;
    }

    public static SkeletonAsset LoadSkeleton(AssetRegistry registry, string id) =>
        SkeletonContent.Load(registry, id);

    public static SkeletalMeshAsset LoadSkeletalMesh(AssetRegistry registry, string id) =>
        SkeletalMeshContent.Load(registry, id);

    /// <summary>Export an FBX semantically equivalent to a registered asset.</summary>
    public static string ExportFbx(AssetRegistry Registry, string Id,
        string Destination) => FbxSourceContract.ExportFbx(Registry, Id, Destination);

    /// <summary>Compatibility source copy; does not include current authored asset changes.</summary>
    [Obsolete("Source copy only; use ExportFbx for semantic export. Canonical asset reconstruction requires an FBX writer.")]
    public static string ExportOriginalFbx(AssetRegistry Registry, string Id,
        string Destination) => FbxSourceContract.ExportOriginalFbx(Registry, Id, Destination);

    public static MeshAssetDescription LoadMesh(AssetRegistry registry, string id)
    {
        var asset = registry.Find(id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{id}'");
        if (!string.Equals(asset.Type, "Mesh", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Asset '{id}' is {asset.Type}, expected Mesh");
        var assetPath = registry.ResolvePath(asset) ?? throw new InvalidDataException(
            $"Asset '{id}' has no resolved path");
        if (string.Equals(asset.Importer, "SharpEngine.Obj", StringComparison.OrdinalIgnoreCase) ||
            assetPath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            return WavefrontObjImporter.Load(assetPath, asset.Name);
        using var document = LoadDocument(registry, id, "Mesh");
        var root = document.RootElement;
        if (root.TryGetProperty("kind", out _))
        {
            // Canonical imported meshes must also verify FBX provenance when
            // consumed by legacy MeshRenderer components.
            return LoadStaticMesh(registry, id).ToMeshDescription();
        }
        var positions = new List<AssetVector3>();
        foreach (var value in root.GetProperty("positions").EnumerateArray())
        {
            var xyz = value.EnumerateArray().Select(component => component.GetSingle()).ToArray();
            if (xyz.Length != 3 || xyz.Any(component => !float.IsFinite(component)))
                throw new InvalidDataException($"Mesh '{id}' has an invalid position");
            positions.Add(new AssetVector3(xyz[0], xyz[1], xyz[2]));
        }

        var indices = root.GetProperty("indices").EnumerateArray()
            .Select(value => value.GetInt32()).ToArray();
        if (positions.Count < 3 || indices.Length == 0 || indices.Length % 3 != 0 ||
            indices.Any(index => index < 0 || index >= positions.Count))
            throw new InvalidDataException($"Mesh '{id}' has invalid triangle indices");

        IReadOnlyList<AssetVector2>? Uvs = null;
        var HasUvs = root.TryGetProperty("uvs", out var UvsElement);
        if (HasUvs && UvsElement.ValueKind != JsonValueKind.Null)
        {
            if (UvsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Mesh '{id}' uvs must be an array");
            }
            var ParsedUvs = new List<AssetVector2>();
            foreach (var Value in UvsElement.EnumerateArray())
            {
                var Uv = Value.EnumerateArray().Select(Component => Component.GetSingle()).ToArray();
                if (Uv.Length != 2 || Uv.Any(Component => !float.IsFinite(Component)))
                {
                    throw new InvalidDataException($"Mesh '{id}' has an invalid UV");
                }
                ParsedUvs.Add(new AssetVector2(Uv[0], Uv[1]));
            }
            if (ParsedUvs.Count != positions.Count)
            {
                throw new InvalidDataException($"Mesh '{id}' uvs length must match positions count");
            }
            Uvs = ParsedUvs.AsReadOnly();
        }

        IReadOnlyList<AssetVector3>? Normals = null;
        var HasNormals = root.TryGetProperty("normals", out var NormalsElement);
        if (HasNormals && NormalsElement.ValueKind != JsonValueKind.Null)
        {
            if (NormalsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Mesh '{id}' normals must be an array");
            }
            var ParsedNormals = new List<AssetVector3>();
            foreach (var Value in NormalsElement.EnumerateArray())
            {
                var Xyz = Value.EnumerateArray().Select(Component => Component.GetSingle()).ToArray();
                if (Xyz.Length != 3 || Xyz.Any(Component => !float.IsFinite(Component)))
                {
                    throw new InvalidDataException($"Mesh '{id}' has an invalid normal");
                }
                ParsedNormals.Add(new AssetVector3(Xyz[0], Xyz[1], Xyz[2]));
            }
            if (ParsedNormals.Count != positions.Count)
            {
                throw new InvalidDataException($"Mesh '{id}' normals length must match positions count");
            }
            Normals = ParsedNormals.AsReadOnly();
        }

        return new MeshAssetDescription(GetText(root, "name", id),
            GetText(root, "primitive", "Custom"), positions.AsReadOnly(),
            Array.AsReadOnly(indices), GetText(root, "defaultMaterial", string.Empty),
            Uvs, Normals);
    }

    public static MaterialAssetDescription LoadMaterial(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Asset = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        if (!string.Equals(Asset.Type, "Material", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Asset '{Id}' is {Asset.Type}, expected Material");
        }
        var FilePath = Registry.ResolvePath(Asset) ?? throw new InvalidDataException(
            $"Asset '{Id}' has no resolved path");
        return ParseMaterial(File.ReadAllText(FilePath), Id);
    }

    public static MaterialAssetDescription ParseMaterial(string Json, string Id = "<memory>")
    {
        using var Document = JsonDocument.Parse(Json);
        var Root = Document.RootElement;
        if (Root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Material '{Id}' root must be an object");
        }
        var Seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var Property in Root.EnumerateObject())
        {
            if (!Seen.Add(Property.Name))
            {
                throw new InvalidDataException($"Material '{Id}' has duplicate JSON field '{Property.Name}'");
            }
            if (!AllowedMaterialFields.Contains(Property.Name))
            {
                throw new InvalidDataException($"Material '{Id}' contains unexpected field '{Property.Name}'");
            }
        }

        var HasVersion = Root.TryGetProperty("schemaVersion", out var VersionElement);
        if (!HasVersion || VersionElement.ValueKind != JsonValueKind.Number ||
            !VersionElement.TryGetInt32(out var SchemaVersion) || (SchemaVersion != 1 && SchemaVersion != 2))
        {
            throw new InvalidDataException($"Material '{Id}' has an unsupported schema");
        }

        var Name = GetRequiredMaterialString(Root, "name", Id);
        var Shader = GetRequiredMaterialString(Root, "shader", Id);
        var HasBaseColor = Root.TryGetProperty("baseColor", out var BaseColorElement);
        if (!HasBaseColor || BaseColorElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Material '{Id}' requires baseColor");
        }
        var Rgba = BaseColorElement.EnumerateArray().Select(Value => Value.GetSingle()).ToArray();
        var HasMetallic = Root.TryGetProperty("metallic", out var MetallicElement);
        var HasRoughness = Root.TryGetProperty("roughness", out var RoughnessElement);
        if (!HasMetallic || !HasRoughness || MetallicElement.ValueKind != JsonValueKind.Number ||
            RoughnessElement.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException($"Material '{Id}' requires metallic and roughness");
        }
        var Metallic = MetallicElement.GetSingle();
        var Roughness = RoughnessElement.GetSingle();
        if (Rgba.Length != 4 || Rgba.Any(Value => !float.IsFinite(Value) || Value < 0 || Value > 1) ||
            !float.IsFinite(Metallic) || Metallic < 0 || Metallic > 1 ||
            !float.IsFinite(Roughness) || Roughness < 0 || Roughness > 1)
        {
            throw new InvalidDataException($"Material '{Id}' has invalid parameters");
        }

        var AlbedoMap = GetOptionalAssetUri(Root, "albedoMap", Id);
        var NormalMap = GetOptionalAssetUri(Root, "normalMap", Id);
        var MetallicRoughnessMap = GetOptionalAssetUri(Root, "metallicRoughnessMap", Id);
        var NormalScale = 1.0f;
        var HasNormalScale = Root.TryGetProperty("normalScale", out var NormalScaleElement);
        if (HasNormalScale && NormalScaleElement.ValueKind != JsonValueKind.Null)
        {
            if (NormalScaleElement.ValueKind != JsonValueKind.Number)
            {
                throw new InvalidDataException($"Material '{Id}' normalScale must be a number");
            }
            NormalScale = NormalScaleElement.GetSingle();
            if (!float.IsFinite(NormalScale) || NormalScale < 0.0f || NormalScale > 4.0f)
            {
                throw new InvalidDataException($"Material '{Id}' normalScale must be in [0, 4]");
            }
        }

        var BlendMode = GetOptionalBlendMode(Root, Id);
        var EmissiveColor = GetOptionalEmissiveColor(Root, Id);
        var EmissiveIntensity = GetOptionalEmissiveIntensity(Root, Id);

        return new MaterialAssetDescription(
            Name,
            Shader,
            new AssetColor(Rgba[0], Rgba[1], Rgba[2], Rgba[3]),
            Metallic,
            Roughness,
            AlbedoMap,
            NormalMap,
            MetallicRoughnessMap,
            NormalScale,
            BlendMode,
            EmissiveColor,
            EmissiveIntensity);
    }

    public static TextureAsset LoadTexture(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Descriptor = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        if (!string.Equals(Descriptor.Type, "Texture", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Asset '{Id}' is {Descriptor.Type}, expected Texture");
        }
        var FilePath = Registry.ResolvePath(Descriptor) ?? throw new InvalidDataException(
            $"Asset '{Id}' has no resolved path");
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException($"Texture asset file was not found: '{Id}'", FilePath);
        }

        if (TextureAsset.IsDescriptorPath(FilePath))
        {
            var Parsed = TextureAsset.Parse(File.ReadAllText(FilePath), FilePath);
            if (!string.Equals(Parsed.AssetId, Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Texture '{Id}' does not match its serialized assetId '{Parsed.AssetId}'");
            }
            return Parsed;
        }

        if (!TextureAsset.IsSupportedImageExtension(FilePath))
        {
            throw new InvalidDataException(
                $"Texture '{Id}' has unsupported file extension '{Path.GetExtension(FilePath)}'");
        }

        return new TextureAsset(
            Descriptor.Id,
            Descriptor.Name,
            Descriptor.RelativePath.Replace('\\', '/'),
            TextureColorSpace.Srgb,
            TextureWrapMode.Repeat,
            TextureWrapMode.Repeat,
            TextureFilterMode.Linear,
            GenerateMipmaps: true,
            SourceSha256: null,
            IsLegacyRawImage: true);
    }

    public static DecodedTextureAsset LoadDecodedTexture(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Descriptor = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        var Asset = LoadTexture(Registry, Id);
        var ResolvedImagePath = Asset.ResolveImagePath(Registry, Descriptor);
        var Image = TextureImageDecoder.DecodeFile(ResolvedImagePath);
        return new DecodedTextureAsset(Asset, Image, ResolvedImagePath);
    }

    public static AudioClipAsset LoadAudioClip(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Descriptor = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        if (!string.Equals(Descriptor.Type, "Audio", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Asset '{Id}' is {Descriptor.Type}, expected Audio");
        }
        var FilePath = Registry.ResolvePath(Descriptor) ?? throw new InvalidDataException(
            $"Asset '{Id}' has no resolved path");
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException($"Audio asset file was not found: '{Id}'", FilePath);
        }

        if (AudioClipAsset.IsDescriptorPath(FilePath))
        {
            var Parsed = AudioClipAsset.Parse(File.ReadAllText(FilePath), FilePath);
            if (!string.Equals(Parsed.AssetId, Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Audio '{Id}' does not match its serialized assetId '{Parsed.AssetId}'");
            }
            return Parsed;
        }

        if (!AudioClipAsset.IsSupportedAudioExtension(FilePath))
        {
            throw new InvalidDataException(
                $"Audio '{Id}' has unsupported file extension '{Path.GetExtension(FilePath)}'");
        }

        return new AudioClipAsset(
            Descriptor.Id,
            Descriptor.Name,
            Descriptor.RelativePath.Replace('\\', '/'),
            AudioBus.Sfx,
            1.0f,
            false,
            AudioLoadMode.DecompressOnLoad,
            SourceSha256: null,
            IsLegacyRawAudio: true);
    }

    public static DecodedAudioClipAsset LoadDecodedAudioClip(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Descriptor = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        var Asset = LoadAudioClip(Registry, Id);
        var ResolvedAudioPath = Asset.ResolveAudioPath(Registry, Descriptor);
        var Data = AudioFormatDecoder.DecodeFile(ResolvedAudioPath);
        return new DecodedAudioClipAsset(Asset, Data, ResolvedAudioPath);
    }

    public static IAudioStreamSource OpenAudioStream(AssetRegistry Registry, string Id)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        var Descriptor = Registry.Find(Id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{Id}'");
        var Asset = LoadAudioClip(Registry, Id);
        var ResolvedAudioPath = Asset.ResolveAudioPath(Registry, Descriptor);
        return AudioFormatDecoder.OpenStreamFile(ResolvedAudioPath);
    }

    private static readonly HashSet<string> AllowedMaterialFields = new(StringComparer.Ordinal)
    {
        "$schema",
        "schemaVersion",
        "name",
        "shader",
        "baseColor",
        "metallic",
        "roughness",
        "albedoMap",
        "normalMap",
        "metallicRoughnessMap",
        "normalScale",
        "blendMode",
        "emissiveColor",
        "emissiveIntensity",
    };

    private static AssetColor GetOptionalEmissiveColor(JsonElement Root, string Id)
    {
        var HasEmissiveColor = Root.TryGetProperty("emissiveColor", out var EmissiveElement);
        if (!HasEmissiveColor || EmissiveElement.ValueKind == JsonValueKind.Null)
        {
            return default;
        }
        if (EmissiveElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Material '{Id}' emissiveColor must be an array or null");
        }
        var Channels = new List<float>(4);
        foreach (var Item in EmissiveElement.EnumerateArray())
        {
            if (Item.ValueKind != JsonValueKind.Number)
            {
                throw new InvalidDataException($"Material '{Id}' emissiveColor channels must be numbers");
            }
            var Value = Item.GetSingle();
            if (!float.IsFinite(Value) || Value < 0.0f || Value > 1.0f)
            {
                throw new InvalidDataException($"Material '{Id}' emissiveColor channels must be in [0, 1]");
            }
            Channels.Add(Value);
        }
        if (Channels.Count == 3)
        {
            return new AssetColor(Channels[0], Channels[1], Channels[2], 1.0f);
        }
        if (Channels.Count == 4)
        {
            return new AssetColor(Channels[0], Channels[1], Channels[2], Channels[3]);
        }
        throw new InvalidDataException($"Material '{Id}' emissiveColor must have 3 or 4 channels");
    }

    private static float GetOptionalEmissiveIntensity(JsonElement Root, string Id)
    {
        var HasEmissiveIntensity = Root.TryGetProperty("emissiveIntensity", out var IntensityElement);
        if (!HasEmissiveIntensity || IntensityElement.ValueKind == JsonValueKind.Null)
        {
            return 0.0f;
        }
        if (IntensityElement.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException($"Material '{Id}' emissiveIntensity must be a number");
        }
        var EmissiveIntensity = IntensityElement.GetSingle();
        if (!float.IsFinite(EmissiveIntensity) || EmissiveIntensity < 0.0f || EmissiveIntensity > 100.0f)
        {
            throw new InvalidDataException($"Material '{Id}' emissiveIntensity must be in [0, 100]");
        }
        return EmissiveIntensity;
    }

    private static MaterialBlendMode GetOptionalBlendMode(JsonElement Root, string Id)
    {
        var HasBlendMode = Root.TryGetProperty("blendMode", out var BlendModeElement);
        if (!HasBlendMode || BlendModeElement.ValueKind == JsonValueKind.Null)
        {
            return MaterialBlendMode.Opaque;
        }
        if (BlendModeElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Material '{Id}' blendMode must be a string or null");
        }
        var RawText = BlendModeElement.GetString();
        var Text = RawText is null ? string.Empty : RawText.Trim();
        if (string.Equals(Text, nameof(MaterialBlendMode.Opaque), StringComparison.OrdinalIgnoreCase))
        {
            return MaterialBlendMode.Opaque;
        }
        if (string.Equals(Text, nameof(MaterialBlendMode.AlphaBlend), StringComparison.OrdinalIgnoreCase))
        {
            return MaterialBlendMode.AlphaBlend;
        }
        if (string.Equals(Text, nameof(MaterialBlendMode.Additive), StringComparison.OrdinalIgnoreCase))
        {
            return MaterialBlendMode.Additive;
        }
        throw new InvalidDataException($"Material '{Id}' has unsupported blendMode '{Text}'");
    }

    private static string GetRequiredMaterialString(JsonElement Root, string Name, string Id)
    {
        var HasValue = Root.TryGetProperty(Name, out var Element);
        if (!HasValue || Element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(Element.GetString()))
        {
            throw new InvalidDataException($"Material '{Id}' requires non-empty '{Name}'");
        }
        return Element.GetString()!.Trim();
    }

    private static string? GetOptionalAssetUri(JsonElement Root, string Name, string Id)
    {
        var HasValue = Root.TryGetProperty(Name, out var Element);
        if (!HasValue || Element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (Element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Material '{Id}' field '{Name}' must be a string or null");
        }
        var Text = Element.GetString()!.Trim();
        if (Text.Length == 0)
        {
            return null;
        }
        if (!(Text.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
              Text.StartsWith("project://", StringComparison.OrdinalIgnoreCase)) ||
            Text.Any(Character => char.IsControl(Character) || char.IsWhiteSpace(Character)))
        {
            throw new InvalidDataException($"Material '{Id}' field '{Name}' must be a valid asset URI: '{Text}'");
        }
        return Text;
    }

    private static JsonDocument LoadDocument(AssetRegistry registry, string id,
        string expectedType)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var asset = registry.Find(id) ?? throw new KeyNotFoundException(
            $"Asset was not registered: '{id}'");
        if (!string.Equals(asset.Type, expectedType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Asset '{id}' is {asset.Type}, expected {expectedType}");
        var path = registry.ResolvePath(asset) ?? throw new InvalidDataException(
            $"Asset '{id}' has no resolved path");
        var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("schemaVersion", out var version) ||
            version.GetInt32() != 1)
        {
            document.Dispose();
            throw new InvalidDataException($"Asset '{id}' has an unsupported schema");
        }
        return document;
    }

    private static string GetText(JsonElement root, string name, string fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback : fallback;
}
