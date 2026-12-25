using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpEngine.Assets;

/// <summary>
/// Canonical runtime representation of a static mesh asset.  The existing
/// <see cref="MeshAssetDescription"/> remains the renderer-facing legacy
/// description; this type adds a stable asset id, coordinate-system metadata,
/// and an optional source-file provenance contract. FBX export is defined by
/// semantic equivalence; source bytes are used only to validate provenance.
/// </summary>
public sealed partial class StaticMeshAsset
{
    public const int CurrentSchemaVersion = 3;

    public StaticMeshAsset(string assetId, string name, string primitive,
        string coordinateSystem, IReadOnlyList<AssetVector3> positions,
        IReadOnlyList<int> indices, string? defaultMaterial = null,
        string? sourcePath = null, string? sourceSha256 = null,
        IReadOnlyList<StaticMeshSocket>? Sockets = null,
        IReadOnlyList<AssetVector2>? Uvs = null,
        IReadOnlyList<AssetVector3>? Normals = null)
    {
        AssetId = RequireText(assetId, nameof(assetId));
        Name = RequireText(name, nameof(name));
        Primitive = RequireText(primitive, nameof(primitive));
        CoordinateSystem = RequireText(coordinateSystem, nameof(coordinateSystem));
        Positions = positions?.ToArray() ?? throw new ArgumentNullException(nameof(positions));
        Indices = indices?.ToArray() ?? throw new ArgumentNullException(nameof(indices));
        DefaultMaterial = string.IsNullOrWhiteSpace(defaultMaterial) ? null : defaultMaterial.Trim();
        SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath.Trim();
        SourceSha256 = string.IsNullOrWhiteSpace(sourceSha256) ? null : sourceSha256.Trim();
        this.Sockets = Array.AsReadOnly(Sockets?.ToArray() ?? []);
        this.Uvs = Uvs is null ? null : Array.AsReadOnly(Uvs.ToArray());
        this.Normals = Normals is null ? null : Array.AsReadOnly(Normals.ToArray());
        Validate();
        SocketHierarchy = new StaticMeshSocketHierarchy(this.Sockets);
    }

    public string AssetId { get; }
    public string Name { get; }
    public string Primitive { get; }
    public string CoordinateSystem { get; }
    public IReadOnlyList<AssetVector3> Positions { get; }
    public IReadOnlyList<int> Indices { get; }
    public IReadOnlyList<AssetVector2>? Uvs
    {
        get;
    }
    public IReadOnlyList<AssetVector3>? Normals
    {
        get;
    }
    public string? DefaultMaterial { get; }
    /// <summary>Source path relative to the owning engine/project root.</summary>
    public string? SourcePath { get; }
    /// <summary>Lower- or upper-case SHA-256 of the source file bytes.</summary>
    public string? SourceSha256 { get; }

    /// <summary>Export an FBX that is semantically equivalent to this mesh.</summary>
    public string ExportFbx(AssetRegistry Registry, string Destination) =>
        FbxSourceContract.ExportFbx(Registry, AssetId, Destination);

    /// <summary>Compatibility source copy; does not include current authored asset changes.</summary>
    [Obsolete("Source copy only; use ExportFbx for semantic export. Canonical asset reconstruction requires an FBX writer.")]
    public string ExportOriginalFbx(AssetRegistry Registry, string Destination) =>
        FbxSourceContract.ExportOriginalFbx(Registry, AssetId, Destination);

    public MeshAssetDescription ToMeshDescription()
    {
        return new MeshAssetDescription(Name, Primitive, Positions, Indices, DefaultMaterial, Uvs, Normals);
    }

    public string Serialize(bool indented = true) => ToJson().ToJsonString(
        new JsonSerializerOptions { WriteIndented = indented });

    public JsonObject ToJson()
    {
        var Result = new JsonObject
        {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["kind"] = "static-mesh",
            ["assetId"] = AssetId,
            ["name"] = Name,
            ["primitive"] = Primitive,
            ["coordinateSystem"] = CoordinateSystem,
            ["defaultMaterial"] = DefaultMaterial,
            ["positions"] = new JsonArray(Positions.Select(Position =>
                new JsonArray(Position.X, Position.Y, Position.Z)).ToArray()),
            ["indices"] = new JsonArray(Indices.Select(Index =>
                JsonValue.Create(Index)).ToArray()),
            ["sockets"] = new JsonArray(Sockets.Select(SocketJson).ToArray()),
        };
        if (Uvs is not null)
        {
            Result["uvs"] = new JsonArray(Uvs.Select(Uv =>
                new JsonArray(Uv.U, Uv.V)).ToArray());
        }
        if (Normals is not null)
        {
            Result["normals"] = new JsonArray(Normals.Select(Normal =>
                new JsonArray(Normal.X, Normal.Y, Normal.Z)).ToArray());
        }
        if (SourcePath is not null)
        {
            Result["sourcePath"] = SourcePath;
        }
        if (SourceSha256 is not null)
        {
            Result["sourceSha256"] = SourceSha256;
        }
        return Result;
    }

    /// <summary>
    /// Parse canonical static-mesh JSON.  The original Mesh JSON schema is
    /// accepted as a compatibility format; its asset id is supplied by the
    /// manifest loader or derived from <paramref name="source"/>.
    /// </summary>
    public static StaticMeshAsset Parse(string json, string source = "<memory>",
        string? fallbackAssetId = null)
    {
        try
        {
            using var Document = JsonDocument.Parse(json);
            EnsureNoDuplicateProperties(Document.RootElement);
            var Root = JsonNode.Parse(json) as JsonObject ??
                throw new InvalidDataException("Static mesh root must be an object");
            var Canonical = Root.ContainsKey("kind") || Root.ContainsKey("assetId");
            if (Canonical)
            {
                var Version = Root["schemaVersion"]?.GetValue<int>();
                var Required = new List<string>
                {
                    "schemaVersion", "kind", "assetId", "name", "primitive",
                    "coordinateSystem", "positions", "indices",
                };
                if (Version is 2 or CurrentSchemaVersion)
                {
                    Required.Add("sockets");
                }
                ExactWithOptional(Root, Required, ["defaultMaterial", "sourcePath", "sourceSha256", "uvs", "normals"]);
                if (Version is not (1 or 2 or CurrentSchemaVersion) ||
                    Root["kind"]!.GetValue<string>() != "static-mesh")
                {
                    throw new InvalidDataException("Unsupported static mesh schema");
                }
                return Create(Root["assetId"]!.GetValue<string>(), Root);
            }

            ExactWithOptional(Root, ["schemaVersion", "name", "primitive", "coordinateSystem",
                "defaultMaterial", "positions", "indices"], ["uvs", "normals"]);
            if (Root["schemaVersion"]!.GetValue<int>() != 1)
            {
                throw new InvalidDataException("Unsupported mesh schema");
            }
            var Id = string.IsNullOrWhiteSpace(fallbackAssetId)
                ? "memory://" + Path.GetFileNameWithoutExtension(source)
                : fallbackAssetId;
            return Create(Id!, Root);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or
            InvalidOperationException or FormatException or ArgumentException or
            OverflowException)
        {
            throw new InvalidDataException($"Invalid static mesh '{source}': {Error.Message}", Error);
        }
    }

    private static StaticMeshAsset Create(string AssetId, JsonObject Root)
    {
        var PositionsNode = Root["positions"]?.AsArray() ??
            throw new InvalidDataException("positions must be an array");
        var Positions = PositionsNode.Select((Node, Index) => ParseVector3(Node,
            $"positions[{Index}]")).ToArray();
        var IndicesNode = Root["indices"]?.AsArray() ??
            throw new InvalidDataException("indices must be an array");
        var Indices = IndicesNode.Select((Node, Index) => ParseInt(Node,
            $"indices[{Index}]")).ToArray();
        AssetVector2[]? Uvs = null;
        var UvsNode = Root["uvs"];
        if (UvsNode is not null && UvsNode.GetValueKind() != JsonValueKind.Null)
        {
            var UvsArray = UvsNode as JsonArray;
            if (UvsArray is null)
            {
                throw new InvalidDataException("uvs must be an array");
            }
            Uvs = UvsArray.Select((Node, Index) => ParseVector2(Node, $"uvs[{Index}]")).ToArray();
        }
        AssetVector3[]? Normals = null;
        var NormalsNode = Root["normals"];
        if (NormalsNode is not null && NormalsNode.GetValueKind() != JsonValueKind.Null)
        {
            var NormalsArray = NormalsNode as JsonArray;
            if (NormalsArray is null)
            {
                throw new InvalidDataException("normals must be an array");
            }
            Normals = NormalsArray.Select((Node, Index) => ParseVector3(Node, $"normals[{Index}]")).ToArray();
        }
        return new StaticMeshAsset(AssetId,
            RequiredString(Root, "name"), RequiredString(Root, "primitive"),
            RequiredString(Root, "coordinateSystem"), Positions, Indices,
            OptionalString(Root, "defaultMaterial"), OptionalString(Root, "sourcePath"),
            OptionalString(Root, "sourceSha256"),
            Root["schemaVersion"]!.GetValue<int>() == 1 ? [] :
                (Root["sockets"] as JsonArray ?? throw new InvalidDataException("STATIC_MESH_SOCKET_SCHEMA: sockets must be an array"))
                .Select(Node => ParseSocket(Node, Root["schemaVersion"]!.GetValue<int>())).ToArray(),
            Uvs,
            Normals);
    }

    private void Validate()
    {
        if (Positions.Count < 3) throw new InvalidDataException(
            $"Static mesh '{AssetId}' requires at least three positions");
        if (Indices.Count == 0 || Indices.Count % 3 != 0 ||
            Indices.Any(index => index < 0 || index >= Positions.Count))
            throw new InvalidDataException($"Static mesh '{AssetId}' has invalid triangle indices");
        if (Positions.Any(position => !IsFinite(position)))
            throw new InvalidDataException($"Static mesh '{AssetId}' has a non-finite position");
        if (Uvs is not null)
        {
            if (Uvs.Count != Positions.Count)
            {
                throw new InvalidDataException($"Static mesh '{AssetId}' uvs length must match positions count");
            }
            if (Uvs.Any(Uv => !float.IsFinite(Uv.U) || !float.IsFinite(Uv.V)))
            {
                throw new InvalidDataException($"Static mesh '{AssetId}' has a non-finite UV");
            }
        }
        if (Normals is not null)
        {
            if (Normals.Count != Positions.Count)
            {
                throw new InvalidDataException($"Static mesh '{AssetId}' normals length must match positions count");
            }
            if (Normals.Any(Normal => !IsFinite(Normal)))
            {
                throw new InvalidDataException($"Static mesh '{AssetId}' has a non-finite normal");
            }
        }
        SourceAssetContract.ValidateMetadata(SourcePath, SourceSha256, AssetId);
    }

    private static AssetVector2 ParseVector2(JsonNode? Node, string PathValue)
    {
        var Values = Node?.AsArray() ?? throw new InvalidDataException($"{PathValue} must be a vector");
        if (Values.Count != 2)
        {
            throw new InvalidDataException($"{PathValue} must have two values");
        }
        return new AssetVector2(Number(Values[0], PathValue), Number(Values[1], PathValue));
    }

    private static AssetVector3 ParseVector3(JsonNode? node, string path)
    {
        var values = node?.AsArray() ?? throw new InvalidDataException($"{path} must be a vector");
        if (values.Count != 3) throw new InvalidDataException($"{path} must have three values");
        var result = new AssetVector3(Number(values[0], path), Number(values[1], path), Number(values[2], path));
        if (!IsFinite(result)) throw new InvalidDataException($"{path} must be finite");
        return result;
    }

    private static int ParseInt(JsonNode? node, string path) =>
        node?.GetValue<int>() ?? throw new InvalidDataException($"{path} is required");

    private static float Number(JsonNode? node, string path)
    {
        var value = node?.GetValue<float>() ?? throw new InvalidDataException($"{path} is required");
        if (!float.IsFinite(value)) throw new InvalidDataException($"{path} must be finite");
        return value;
    }

    private static string RequiredString(JsonObject root, string name) =>
        root[name]?.GetValue<string>() is { Length: > 0 } value ? value.Trim() :
        throw new InvalidDataException($"{name} is required");

    private static string? OptionalString(JsonObject root, string name) =>
        root[name] is null || root[name]!.GetValueKind() == JsonValueKind.Null
            ? null : root[name]!.GetValue<string>();

    private static bool IsFinite(AssetVector3 value) => float.IsFinite(value.X) &&
        float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static string RequireText(string value, string parameterName) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException(
            "A non-empty value is required", parameterName) : value.Trim();

    private static void Exact(JsonObject value, params string[] fields)
    {
        if (value.Count != fields.Length || fields.Any(field => !value.ContainsKey(field)))
            throw new InvalidDataException("Unexpected or missing fields in static mesh asset");
    }

    private static void ExactWithOptional(JsonObject value, IReadOnlyList<string> required,
        IReadOnlyList<string> optional)
    {
        if (required.Any(field => !value.ContainsKey(field)) ||
            value.Select(property => property.Key).Any(field => !required.Contains(field, StringComparer.Ordinal) &&
                !optional.Contains(field, StringComparer.Ordinal)))
            throw new InvalidDataException("Unexpected or missing fields in static mesh asset");
    }

    private static void EnsureNoDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException(
                    $"Duplicate JSON field '{property.Name}'");
                EnsureNoDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) EnsureNoDuplicateProperties(item);
    }
}

/// <summary>
/// Validates optional imported-file provenance. This contract never requires
/// an exported FBX to retain the source file's byte layout or metadata.
/// </summary>
internal static class SourceAssetContract
{
    public static void ValidateMetadata(string? path, string? sha256, string assetId)
    {
        if ((path is null) != (sha256 is null))
            throw new InvalidDataException($"Asset '{assetId}' must provide both sourcePath and sourceSha256");
        if (path is null) return;
        if (Path.IsPathRooted(path) || path.Contains('\\') || path.Contains("..", StringComparison.Ordinal) ||
            path.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)))
            throw new InvalidDataException($"Asset '{assetId}' has an invalid sourcePath");
        if (!path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Asset '{assetId}' sourcePath must point to an FBX file");
        if (sha256!.Length != 64 || sha256.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException($"Asset '{assetId}' has an invalid sourceSha256");
    }

    public static string ResolveAndValidate(AssetRegistry registry, AssetDescriptor descriptor,
        string sourcePath, string sourceSha256)
    {
        var root = descriptor.Source == AssetSource.Engine ? registry.EngineRoot : registry.ProjectRoot;
        if (root is null) throw new InvalidDataException(
            $"Asset '{descriptor.Id}' has no source root");
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot,
            sourcePath.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Source path escapes its source root: '{sourcePath}'");
        if (!File.Exists(fullPath)) throw new FileNotFoundException(
            $"FBX source file was not found for asset '{descriptor.Id}'", fullPath);
        using var stream = File.OpenRead(fullPath);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actual, sourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"FBX source hash mismatch for asset '{descriptor.Id}'");
        return fullPath;
    }
}
