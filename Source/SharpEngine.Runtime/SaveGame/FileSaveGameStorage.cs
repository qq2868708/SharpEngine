using System.Text;

namespace SharpEngine.SaveGame;

/// <summary>Atomic, crash-safe file-backed SaveGame storage under a dedicated root directory.</summary>
public sealed class FileSaveGameStorage : ISaveGameStorage
{
    public const string SlotFileSuffix = ".sav.json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string RootDirectory
    {
        get;
    }

    public FileSaveGameStorage(string RootDirectory)
    {
        if (string.IsNullOrWhiteSpace(RootDirectory))
        {
            throw new ArgumentException("SaveGame root directory is required.", nameof(RootDirectory));
        }
        this.RootDirectory = Path.GetFullPath(RootDirectory);
    }

    public string ResolveSlotPath(string SlotId)
    {
        var CanonicalSlotId = SaveGameDocument.ValidateSlotId(SlotId);
        var FileName = CanonicalSlotId + SlotFileSuffix;
        var FullPath = Path.GetFullPath(Path.Combine(RootDirectory, FileName));
        var ExpectedPrefix = RootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? RootDirectory
            : RootDirectory + Path.DirectorySeparatorChar;
        if (!FullPath.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"SAVEGAME_PATH_ESCAPE: Slot '{CanonicalSlotId}' resolved outside SaveGame root.");
        }
        return FullPath;
    }

    public void Write(string SlotId, string CanonicalJson)
    {
        ArgumentNullException.ThrowIfNull(CanonicalJson);
        var TargetPath = ResolveSlotPath(SlotId);
        var NormalizedJson = CanonicalJson.Replace("\r\n", "\n", StringComparison.Ordinal);
        _ = SaveGameDocument.Parse(NormalizedJson);
        Directory.CreateDirectory(RootDirectory);
        var TempPath = TargetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var PayloadBytes = Utf8NoBom.GetBytes(NormalizedJson);
            using (var Stream = new FileStream(
                TempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                Stream.Write(PayloadBytes, 0, PayloadBytes.Length);
                Stream.Flush(flushToDisk: true);
            }
            var WrittenText = File.ReadAllText(TempPath, Utf8NoBom);
            _ = SaveGameDocument.Parse(WrittenText);
            File.Move(TempPath, TargetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(TempPath))
            {
                try
                {
                    File.Delete(TempPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public bool TryRead(string SlotId, out string? Json)
    {
        var TargetPath = ResolveSlotPath(SlotId);
        if (!File.Exists(TargetPath))
        {
            Json = null;
            return false;
        }
        Json = File.ReadAllText(TargetPath, Utf8NoBom);
        return true;
    }

    public bool Delete(string SlotId)
    {
        var TargetPath = ResolveSlotPath(SlotId);
        if (!File.Exists(TargetPath))
        {
            return false;
        }
        File.Delete(TargetPath);
        return true;
    }

    public bool Exists(string SlotId)
    {
        var TargetPath = ResolveSlotPath(SlotId);
        return File.Exists(TargetPath);
    }

    public IReadOnlyList<string> ListSlotIds()
    {
        if (!Directory.Exists(RootDirectory))
        {
            return Array.Empty<string>();
        }
        var SlotIds = new List<string>();
        foreach (var FilePath in Directory.EnumerateFiles(RootDirectory, "*" + SlotFileSuffix, SearchOption.TopDirectoryOnly))
        {
            var FileName = Path.GetFileName(FilePath);
            if (!FileName.EndsWith(SlotFileSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var Candidate = FileName[..^SlotFileSuffix.Length];
            if (SaveGameDocument.IsValidSlotId(Candidate))
            {
                SlotIds.Add(Candidate);
            }
        }
        SlotIds.Sort(StringComparer.Ordinal);
        return SlotIds.AsReadOnly();
    }
}
