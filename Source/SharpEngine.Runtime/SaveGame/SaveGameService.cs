using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace SharpEngine.SaveGame;

/// <summary>Versioned SaveGame runtime service supporting deterministic serialization and sequential schema migrations.</summary>
public sealed class SaveGameService : ISaveGameRuntime
{
    private readonly object MigrationSync = new();
    private readonly Dictionary<int, SaveGameMigrator> Migrations = new();

    public int CurrentSchemaVersion
    {
        get;
    }

    public ISaveGameStorage Storage
    {
        get;
    }

    public SaveGameService(
        ISaveGameStorage? Storage = null,
        int CurrentSchemaVersion = SaveGameDocument.CurrentSchemaVersion)
    {
        if (CurrentSchemaVersion < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(CurrentSchemaVersion),
                "CurrentSchemaVersion must be >= 1.");
        }
        this.Storage = Storage ?? new MemorySaveGameStorage();
        this.CurrentSchemaVersion = CurrentSchemaVersion;
    }

    public void RegisterMigration(int FromVersion, SaveGameMigrator Migrator)
    {
        ArgumentNullException.ThrowIfNull(Migrator);
        if (FromVersion < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(FromVersion),
                "Migration source schema version must be >= 1.");
        }
        lock (MigrationSync)
        {
            if (Migrations.ContainsKey(FromVersion))
            {
                throw new InvalidOperationException(
                    $"SAVEGAME_DUPLICATE_MIGRATION: Migration from schema v{FromVersion} is already registered.");
            }
            Migrations.Add(FromVersion, Migrator);
        }
    }

    public SaveGameDocument Save(
        string SlotId,
        string WorldId,
        JsonObject Payload,
        JsonObject? Metadata = null,
        JsonObject? SceneSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(Payload);
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        var Document = new SaveGameDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            SlotId = CanonicalSlotId,
            WorldId = WorldId ?? string.Empty,
            SavedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Metadata = Metadata is null ? new JsonObject() : (JsonObject)Metadata.DeepClone(),
            Payload = (JsonObject)Payload.DeepClone(),
            SceneSnapshot = SceneSnapshot is null ? null : (JsonObject)SceneSnapshot.DeepClone(),
        };
        return Save(Document);
    }

    public SaveGameDocument Save(SaveGameDocument Document)
    {
        ArgumentNullException.ThrowIfNull(Document);
        var Copy = Document.Clone();
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(Copy.SlotId);
        Copy.SlotId = CanonicalSlotId;
        if (Copy.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"SAVEGAME_SCHEMA_MISMATCH: Expected schema v{CurrentSchemaVersion}, got v{Copy.SchemaVersion}.");
        }
        if (string.IsNullOrWhiteSpace(Copy.SavedUtc))
        {
            Copy.SavedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        }
        var CanonicalJson = Copy.Serialize(Indented: true);
        Storage.Write(CanonicalSlotId, CanonicalJson);
        return SaveGameDocument.Parse(CanonicalJson);
    }

    public SaveGameDocument Load(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        var Found = Storage.TryRead(CanonicalSlotId, out var Json);
        if (!Found || Json is null)
        {
            throw new FileNotFoundException(
                $"SAVEGAME_SLOT_NOT_FOUND: SaveGame slot '{CanonicalSlotId}' does not exist.",
                CanonicalSlotId);
        }
        return ParseAndMigrate(CanonicalSlotId, Json);
    }

    public bool TryLoad(string SlotId, out SaveGameDocument? Document)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        var Found = Storage.TryRead(CanonicalSlotId, out var Json);
        if (!Found || Json is null)
        {
            Document = null;
            return false;
        }
        Document = ParseAndMigrate(CanonicalSlotId, Json);
        return true;
    }

    public bool Delete(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        return Storage.Delete(CanonicalSlotId);
    }

    public bool Exists(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        return Storage.Exists(CanonicalSlotId);
    }

    public IReadOnlyList<SaveSlotInfo> ListSlots()
    {
        var SlotIds = Storage.ListSlotIds();
        var Results = new List<SaveSlotInfo>(SlotIds.Count);
        foreach (var SlotId in SlotIds)
        {
            var Found = Storage.TryRead(SlotId, out var Json);
            if (!Found || Json is null)
            {
                continue;
            }
            var Document = SaveGameDocument.Parse(Json);
            if (!string.Equals(Document.SlotId, SlotId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"SAVEGAME_SLOT_MISMATCH: Stored slotId '{Document.SlotId}' does not match slot '{SlotId}'.");
            }
            var SizeBytes = Encoding.UTF8.GetByteCount(Json);
            var ClonedMetadata = (JsonObject)Document.Metadata.DeepClone();
            Results.Add(new SaveSlotInfo(
                Document.SlotId,
                Document.SchemaVersion,
                Document.WorldId,
                Document.SavedUtc,
                SizeBytes,
                ClonedMetadata));
        }
        return Results.AsReadOnly();
    }

    private SaveGameDocument ParseAndMigrate(string CanonicalSlotId, string Json)
    {
        var Document = SaveGameDocument.Parse(Json);
        if (!string.Equals(Document.SlotId, CanonicalSlotId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"SAVEGAME_SLOT_MISMATCH: Stored slotId '{Document.SlotId}' does not match requested slot '{CanonicalSlotId}'.");
        }
        if (Document.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"SAVEGAME_UNSUPPORTED_SCHEMA: SaveGame schema v{Document.SchemaVersion} exceeds supported v{CurrentSchemaVersion}.");
        }
        while (Document.SchemaVersion < CurrentSchemaVersion)
        {
            var FromVersion = Document.SchemaVersion;
            SaveGameMigrator? Migrator;
            lock (MigrationSync)
            {
                Migrations.TryGetValue(FromVersion, out Migrator);
            }
            if (Migrator is null)
            {
                throw new InvalidDataException(
                    $"SAVEGAME_MIGRATION_MISSING: No migration registered from schema v{FromVersion} to v{FromVersion + 1}.");
            }
            var Migrated = Migrator(Document.Clone());
            if (Migrated is null)
            {
                throw new InvalidDataException(
                    $"SAVEGAME_MIGRATION_FAILED: Migration from v{FromVersion} returned null.");
            }
            Migrated.SchemaVersion = FromVersion + 1;
            if (!string.Equals(Migrated.SlotId, CanonicalSlotId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"SAVEGAME_MIGRATION_FAILED: Migration from v{FromVersion} altered slotId.");
            }
            Migrated.Validate();
            Document = Migrated;
        }
        return Document;
    }
}
