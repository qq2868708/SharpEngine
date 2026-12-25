using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SharpEngine.Components;

namespace SharpEngine.SaveGame;

public delegate SaveGameDocument SaveGameMigrator(SaveGameDocument Document);

public sealed record SaveSlotInfo(
    string SlotId,
    int SchemaVersion,
    string WorldId,
    string SavedUtc,
    long SizeBytes,
    JsonObject Metadata);

/// <summary>Versioned, deterministic save-game document with strict slot and value validation.</summary>
public sealed class SaveGameDocument
{
    public const int CurrentSchemaVersion = 1;

    private static readonly Regex SlotIdPattern = new(
        "^[A-Za-z0-9_-]{1,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
    };

    private static readonly HashSet<string> AllowedRootFields = new(StringComparer.Ordinal)
    {
        "schemaVersion",
        "slotId",
        "worldId",
        "savedUtc",
        "metadata",
        "payload",
        "sceneSnapshot",
    };

    private static readonly string[] RequiredRootFields =
    [
        "schemaVersion",
        "slotId",
        "worldId",
        "savedUtc",
        "metadata",
        "payload",
    ];

    public int SchemaVersion
    {
        get;
        set;
    } = CurrentSchemaVersion;

    public string SlotId
    {
        get;
        set;
    } = string.Empty;

    public string WorldId
    {
        get;
        set;
    } = string.Empty;

    public string SavedUtc
    {
        get;
        set;
    } = string.Empty;

    public JsonObject Metadata
    {
        get;
        set;
    } = new();

    public JsonObject Payload
    {
        get;
        set;
    } = new();

    public JsonObject? SceneSnapshot
    {
        get;
        set;
    }

    public static bool IsValidSlotId(string? SlotId)
    {
        if (string.IsNullOrEmpty(SlotId))
        {
            return false;
        }
        return SlotIdPattern.IsMatch(SlotId);
    }

    public static string ValidateSlotId(string? SlotId)
    {
        if (!IsValidSlotId(SlotId))
        {
            throw new InvalidDataException(
                $"SAVEGAME_INVALID_SLOT_ID: SlotId '{SlotId ?? "<null>"}' must match ^[A-Za-z0-9_-]{{1,64}}$.");
        }
        return SlotId!;
    }

    public void CaptureSceneSnapshot(SceneData Scene)
    {
        ArgumentNullException.ThrowIfNull(Scene);
        SceneSnapshot = Scene.ToJson();
    }

    public SceneData? ReadSceneSnapshot(ComponentRegistry Registry)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        if (SceneSnapshot is null)
        {
            return null;
        }
        return SceneData.Parse(SceneSnapshot.ToJsonString(), Registry);
    }

    public SaveGameDocument Clone()
    {
        var ClonedMetadata = Metadata is null ? new JsonObject() : (JsonObject)Metadata.DeepClone();
        var ClonedPayload = Payload is null ? new JsonObject() : (JsonObject)Payload.DeepClone();
        var ClonedScene = SceneSnapshot is null ? null : (JsonObject)SceneSnapshot.DeepClone();
        return new SaveGameDocument
        {
            SchemaVersion = SchemaVersion,
            SlotId = SlotId,
            WorldId = WorldId,
            SavedUtc = SavedUtc,
            Metadata = ClonedMetadata,
            Payload = ClonedPayload,
            SceneSnapshot = ClonedScene,
        };
    }

    public void Validate()
    {
        if (SchemaVersion < 1)
        {
            throw new InvalidDataException(
                $"SAVEGAME_INVALID_SCHEMA_VERSION: schemaVersion must be >= 1 (actual={SchemaVersion}).");
        }
        _ = ValidateSlotId(SlotId);
        if (WorldId is null)
        {
            throw new InvalidDataException("SAVEGAME_INVALID_WORLD_ID: worldId cannot be null.");
        }
        if (string.IsNullOrWhiteSpace(SavedUtc))
        {
            throw new InvalidDataException("SAVEGAME_INVALID_TIMESTAMP: savedUtc is required.");
        }
        var ParsedTimestamp = DateTimeOffset.TryParse(
            SavedUtc,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out _);
        if (!ParsedTimestamp)
        {
            throw new InvalidDataException(
                $"SAVEGAME_INVALID_TIMESTAMP: savedUtc '{SavedUtc}' is not a valid ISO-8601 timestamp.");
        }
        if (Metadata is null)
        {
            throw new InvalidDataException("SAVEGAME_INVALID_METADATA: metadata must be a JSON object.");
        }
        if (Payload is null)
        {
            throw new InvalidDataException("SAVEGAME_INVALID_PAYLOAD: payload must be a JSON object.");
        }
        ValidateJsonNode(Metadata, "metadata");
        ValidateJsonNode(Payload, "payload");
        if (SceneSnapshot is not null)
        {
            ValidateJsonNode(SceneSnapshot, "sceneSnapshot");
        }
    }

    public JsonObject ToJson()
    {
        Validate();
        var Root = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["slotId"] = SlotId,
            ["worldId"] = WorldId,
            ["savedUtc"] = SavedUtc,
            ["metadata"] = CanonicalizeNode(Metadata),
            ["payload"] = CanonicalizeNode(Payload),
            ["sceneSnapshot"] = SceneSnapshot is null ? null : CanonicalizeNode(SceneSnapshot),
        };
        return Root;
    }

    public string Serialize(bool Indented = true)
    {
        var Options = Indented ? IndentedJsonOptions : CompactJsonOptions;
        var Raw = ToJson().ToJsonString(Options);
        return Raw.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    public static SaveGameDocument Parse(string Json)
    {
        if (string.IsNullOrWhiteSpace(Json))
        {
            throw new InvalidDataException("SAVEGAME_INVALID_JSON: SaveGame JSON cannot be empty.");
        }
        try
        {
            using var Syntax = JsonDocument.Parse(Json);
            ValidateElementTree(Syntax.RootElement, "$");
            var RootNode = JsonNode.Parse(Json);
            var Root = RootNode as JsonObject;
            if (Root is null)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_JSON: Expected top-level JSON object.");
            }
            foreach (var Property in Root)
            {
                if (!AllowedRootFields.Contains(Property.Key))
                {
                    throw new InvalidDataException(
                        $"SAVEGAME_UNEXPECTED_FIELD: Unexpected top-level field '{Property.Key}'.");
                }
            }
            foreach (var RequiredField in RequiredRootFields)
            {
                if (!Root.ContainsKey(RequiredField))
                {
                    throw new InvalidDataException(
                        $"SAVEGAME_MISSING_FIELD: Missing required field '{RequiredField}'.");
                }
            }
            var SchemaVersionNode = Root["schemaVersion"];
            var HasValidSchemaVersion = TryReadExactInt(Syntax.RootElement.GetProperty("schemaVersion"), out var SchemaVersionValue);
            if (SchemaVersionNode is null || !HasValidSchemaVersion)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_SCHEMA_VERSION: schemaVersion must be an integer.");
            }
            var SlotIdElement = Syntax.RootElement.GetProperty("slotId");
            if (SlotIdElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_SLOT_ID: slotId must be a string.");
            }
            var WorldIdElement = Syntax.RootElement.GetProperty("worldId");
            if (WorldIdElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_WORLD_ID: worldId must be a string.");
            }
            var SavedUtcElement = Syntax.RootElement.GetProperty("savedUtc");
            if (SavedUtcElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_TIMESTAMP: savedUtc must be a string.");
            }
            var MetadataObject = Root["metadata"] as JsonObject;
            if (MetadataObject is null)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_METADATA: metadata must be a JSON object.");
            }
            var PayloadObject = Root["payload"] as JsonObject;
            if (PayloadObject is null)
            {
                throw new InvalidDataException("SAVEGAME_INVALID_PAYLOAD: payload must be a JSON object.");
            }
            JsonObject? SceneSnapshotObject = null;
            if (Root.ContainsKey("sceneSnapshot"))
            {
                var SnapshotNode = Root["sceneSnapshot"];
                if (SnapshotNode is not null)
                {
                    SceneSnapshotObject = SnapshotNode as JsonObject;
                    if (SceneSnapshotObject is null)
                    {
                        throw new InvalidDataException("SAVEGAME_INVALID_SCENE_SNAPSHOT: sceneSnapshot must be null or a JSON object.");
                    }
                    SceneSnapshotObject = (JsonObject)SceneSnapshotObject.DeepClone();
                }
            }
            var Document = new SaveGameDocument
            {
                SchemaVersion = SchemaVersionValue,
                SlotId = SlotIdElement.GetString()!,
                WorldId = WorldIdElement.GetString()!,
                SavedUtc = SavedUtcElement.GetString()!,
                Metadata = (JsonObject)MetadataObject.DeepClone(),
                Payload = (JsonObject)PayloadObject.DeepClone(),
                SceneSnapshot = SceneSnapshotObject,
            };
            Document.Validate();
            return Document;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("SAVEGAME_INVALID_JSON: " + Error.Message, Error);
        }
    }

    private static bool TryReadExactInt(JsonElement Element, out int Value)
    {
        if (Element.ValueKind != JsonValueKind.Number)
        {
            Value = 0;
            return false;
        }
        return Element.TryGetInt32(out Value);
    }

    private static void ValidateElementTree(JsonElement Element, string Path)
    {
        if (Element.ValueKind == JsonValueKind.Object)
        {
            var SeenNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var Property in Element.EnumerateObject())
            {
                if (!SeenNames.Add(Property.Name))
                {
                    throw new InvalidDataException(
                        $"SAVEGAME_DUPLICATE_KEY: Duplicate JSON field '{Property.Name}' at '{Path}'.");
                }
                ValidateElementTree(Property.Value, Path + "." + Property.Name);
            }
        }
        else if (Element.ValueKind == JsonValueKind.Array)
        {
            var Index = 0;
            foreach (var Item in Element.EnumerateArray())
            {
                ValidateElementTree(Item, Path + "[" + Index + "]");
                Index++;
            }
        }
        else if (Element.ValueKind == JsonValueKind.Number)
        {
            var Parsed = Element.TryGetDouble(out var NumberValue);
            if (!Parsed || !double.IsFinite(NumberValue))
            {
                throw new InvalidDataException(
                    $"SAVEGAME_NON_FINITE_NUMBER: Non-finite numeric value at '{Path}'.");
            }
        }
    }

    private static void ValidateJsonNode(JsonNode? Node, string Path)
    {
        if (Node is null)
        {
            return;
        }
        var ObjectNode = Node as JsonObject;
        if (ObjectNode is not null)
        {
            foreach (var Entry in ObjectNode)
            {
                ValidateJsonNode(Entry.Value, Path + "." + Entry.Key);
            }
            return;
        }
        var ArrayNode = Node as JsonArray;
        if (ArrayNode is not null)
        {
            for (var Index = 0; Index < ArrayNode.Count; Index++)
            {
                ValidateJsonNode(ArrayNode[Index], Path + "[" + Index + "]");
            }
            return;
        }
        var ValueNode = Node as JsonValue;
        if (ValueNode is not null)
        {
            var IsRawElement = ValueNode.TryGetValue<JsonElement>(out var RawElement);
            if (IsRawElement)
            {
                if (RawElement.ValueKind == JsonValueKind.Number)
                {
                    var ParsedDouble = RawElement.TryGetDouble(out var ElementDouble);
                    if (!ParsedDouble || !double.IsFinite(ElementDouble))
                    {
                        throw new InvalidDataException(
                            $"SAVEGAME_NON_FINITE_NUMBER: Non-finite numeric value at '{Path}'.");
                    }
                }
                return;
            }
            var IsFloat = ValueNode.TryGetValue<float>(out var FloatValue);
            if (IsFloat && !float.IsFinite(FloatValue))
            {
                throw new InvalidDataException(
                    $"SAVEGAME_NON_FINITE_NUMBER: Non-finite float value at '{Path}'.");
            }
            var IsDouble = ValueNode.TryGetValue<double>(out var DoubleValue);
            if (IsDouble && !double.IsFinite(DoubleValue))
            {
                throw new InvalidDataException(
                    $"SAVEGAME_NON_FINITE_NUMBER: Non-finite double value at '{Path}'.");
            }
        }
    }

    private static JsonNode? CanonicalizeNode(JsonNode? Node)
    {
        if (Node is null)
        {
            return null;
        }
        var ObjectNode = Node as JsonObject;
        if (ObjectNode is not null)
        {
            var Sorted = new JsonObject();
            var Keys = ObjectNode.Select(Entry => Entry.Key).OrderBy(Key => Key, StringComparer.Ordinal).ToArray();
            foreach (var Key in Keys)
            {
                Sorted[Key] = CanonicalizeNode(ObjectNode[Key]);
            }
            return Sorted;
        }
        var ArrayNode = Node as JsonArray;
        if (ArrayNode is not null)
        {
            var Copy = new JsonArray();
            for (var Index = 0; Index < ArrayNode.Count; Index++)
            {
                Copy.Add(CanonicalizeNode(ArrayNode[Index]));
            }
            return Copy;
        }
        return Node.DeepClone();
    }
}

public interface ISaveGameStorage
{
    void Write(string SlotId, string CanonicalJson);

    bool TryRead(string SlotId, out string? Json);

    bool Delete(string SlotId);

    bool Exists(string SlotId);

    IReadOnlyList<string> ListSlotIds();
}

public interface ISaveGameRuntime
{
    int CurrentSchemaVersion
    {
        get;
    }

    ISaveGameStorage Storage
    {
        get;
    }

    void RegisterMigration(int FromVersion, SaveGameMigrator Migrator);

    SaveGameDocument Save(
        string SlotId,
        string WorldId,
        JsonObject Payload,
        JsonObject? Metadata = null,
        JsonObject? SceneSnapshot = null);

    SaveGameDocument Save(SaveGameDocument Document);

    SaveGameDocument Load(string SlotId);

    bool TryLoad(string SlotId, out SaveGameDocument? Document);

    bool Delete(string SlotId);

    bool Exists(string SlotId);

    IReadOnlyList<SaveSlotInfo> ListSlots();
}
