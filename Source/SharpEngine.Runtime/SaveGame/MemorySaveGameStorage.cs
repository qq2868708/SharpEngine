namespace SharpEngine.SaveGame;

/// <summary>Thread-safe in-memory SaveGame storage for tests, headless servers, and isolated PIE sessions.</summary>
public sealed class MemorySaveGameStorage : ISaveGameStorage
{
    private readonly object SyncRoot = new();
    private readonly Dictionary<string, string> Slots = new(StringComparer.Ordinal);

    public void Write(string SlotId, string CanonicalJson)
    {
        ArgumentNullException.ThrowIfNull(CanonicalJson);
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        var NormalizedJson = CanonicalJson.Replace("\r\n", "\n", StringComparison.Ordinal);
        _ = SaveGameDocument.Parse(NormalizedJson);
        lock (SyncRoot)
        {
            Slots[CanonicalSlotId] = NormalizedJson;
        }
    }

    public bool TryRead(string SlotId, out string? Json)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        lock (SyncRoot)
        {
            var Found = Slots.TryGetValue(CanonicalSlotId, out var StoredJson);
            if (Found)
            {
                Json = StoredJson;
                return true;
            }
            Json = null;
            return false;
        }
    }

    public bool Delete(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        lock (SyncRoot)
        {
            return Slots.Remove(CanonicalSlotId);
        }
    }

    public bool Exists(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        lock (SyncRoot)
        {
            return Slots.ContainsKey(CanonicalSlotId);
        }
    }

    public IReadOnlyList<string> ListSlotIds()
    {
        lock (SyncRoot)
        {
            var Keys = Slots.Keys.ToList();
            Keys.Sort(StringComparer.Ordinal);
            return Keys.AsReadOnly();
        }
    }

    public void Clear()
    {
        lock (SyncRoot)
        {
            Slots.Clear();
        }
    }
}
