using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Logging;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>Incremental disk-backed cache of derived asset thumbnails under Saved/Thumbnails.</summary>
public sealed class EditorAssetThumbnailService
{
    private readonly record struct FileStampRecord(string FilePath, long Length, long LastWriteTicks);

    private sealed class CacheEntry
    {
        public required string Key;
        public required string Prefix;
        public required string Fingerprint;
        public required string? ThumbnailPath;
        public required HashSet<string> DependencyAssetIds;
        public required FileStampRecord[] TrackedFiles;
    }

    private sealed class PendingRequest
    {
        public required string Key;
        public AssetDescriptor? Asset;
        public string? RawFilePath;
        public AssetSource RawSource;
        public string? RawRelativePath;
    }

    private AssetRegistry? Assets;
    private ComponentRegistry? Components;
    private string CacheDirectoryValue = string.Empty;
    private readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<PendingRequest> PendingQueue = new();
    private readonly HashSet<string> PendingKeys = new(StringComparer.OrdinalIgnoreCase);
    private int VersionValue;

    public int Version
    {
        get
        {
            return VersionValue;
        }
    }

    public int PendingCount
    {
        get
        {
            return PendingQueue.Count;
        }
    }

    public string CacheDirectory
    {
        get
        {
            return CacheDirectoryValue;
        }
    }

    public static bool SupportsAssetType(string? Type)
    {
        if (string.IsNullOrWhiteSpace(Type))
        {
            return false;
        }
        return string.Equals(Type, "Texture", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "Material", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "Mesh", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "StaticMesh", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "SkeletalMesh", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "Prefab", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Type, "World", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SupportsRawImageFile(string? FilePath)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return false;
        }
        return TextureAsset.IsSupportedImageExtension(FilePath);
    }

    public void Bind(
        AssetRegistry? Assets,
        ComponentRegistry? Components,
        string? ProjectRoot,
        string? ExplicitCacheDirectory = null)
    {
        this.Assets = Assets;
        this.Components = Components;

        string ResolvedCacheDir;
        if (!string.IsNullOrWhiteSpace(ExplicitCacheDirectory))
        {
            ResolvedCacheDir = Path.GetFullPath(ExplicitCacheDirectory);
        }
        else if (!string.IsNullOrWhiteSpace(ProjectRoot))
        {
            ResolvedCacheDir = Path.Combine(Path.GetFullPath(ProjectRoot), "Saved", "Thumbnails");
        }
        else
        {
            ResolvedCacheDir = Path.Combine(Path.GetTempPath(), "SharpEngine", "Thumbnails");
        }

        if (!string.Equals(CacheDirectoryValue, ResolvedCacheDir, StringComparison.OrdinalIgnoreCase))
        {
            CacheDirectoryValue = ResolvedCacheDir;
            Cache.Clear();
            PendingQueue.Clear();
            PendingKeys.Clear();
            VersionValue++;
        }
    }

    public void SetComponents(ComponentRegistry? Components)
    {
        this.Components = Components;
    }

    public string? TryGetOrQueueAssetThumbnail(AssetDescriptor Asset)
    {
        ArgumentNullException.ThrowIfNull(Asset);
        if (Assets is null || !SupportsAssetType(Asset.Type) || string.IsNullOrWhiteSpace(CacheDirectoryValue))
        {
            return null;
        }

        var Key = BuildAssetKey(Asset);
        var Found = Cache.TryGetValue(Key, out var Existing);
        if (Found && Existing is not null &&
            AreTrackedFilesUnchanged(Existing.TrackedFiles) &&
            (Existing.ThumbnailPath is null || File.Exists(Existing.ThumbnailPath)))
        {
            return Existing.ThumbnailPath;
        }

        var Prefix = BuildSafePrefix(Key);
        var Fingerprint = ComputeAssetFingerprint(Asset, out var Dependencies, out var TrackedFiles);
        if (Fingerprint is null)
        {
            return null;
        }

        var ExpectedPath = BuildCacheFilePath(Prefix, Fingerprint);
        if (File.Exists(ExpectedPath))
        {
            var FileInfo = new FileInfo(ExpectedPath);
            if (FileInfo.Length > 0)
            {
                Cache[Key] = new CacheEntry
                {
                    Key = Key,
                    Prefix = Prefix,
                    Fingerprint = Fingerprint,
                    ThumbnailPath = ExpectedPath,
                    DependencyAssetIds = Dependencies,
                    TrackedFiles = TrackedFiles,
                };
                return ExpectedPath;
            }
        }

        if (PendingKeys.Add(Key))
        {
            PendingQueue.Enqueue(new PendingRequest
            {
                Key = Key,
                Asset = Asset,
            });
        }

        if (Found && Existing is not null && Existing.ThumbnailPath is not null && File.Exists(Existing.ThumbnailPath))
        {
            return Existing.ThumbnailPath;
        }
        return null;
    }

    public string? TryGetOrQueueRawFileThumbnail(string AbsolutePath, AssetSource Source, string RelativePath)
    {
        if (string.IsNullOrWhiteSpace(AbsolutePath) ||
            string.IsNullOrWhiteSpace(CacheDirectoryValue) ||
            !SupportsRawImageFile(AbsolutePath) ||
            !File.Exists(AbsolutePath))
        {
            return null;
        }

        var Key = BuildRawFileKey(Source, RelativePath);
        var Found = Cache.TryGetValue(Key, out var Existing);
        if (Found && Existing is not null &&
            AreTrackedFilesUnchanged(Existing.TrackedFiles) &&
            (Existing.ThumbnailPath is null || File.Exists(Existing.ThumbnailPath)))
        {
            return Existing.ThumbnailPath;
        }

        var Prefix = BuildSafePrefix(Key);
        var Fingerprint = ComputeRawFileFingerprint(AbsolutePath, Key, out var TrackedFiles);
        if (Fingerprint is null)
        {
            return null;
        }

        var ExpectedPath = BuildCacheFilePath(Prefix, Fingerprint);
        if (File.Exists(ExpectedPath))
        {
            var FileInfo = new FileInfo(ExpectedPath);
            if (FileInfo.Length > 0)
            {
                Cache[Key] = new CacheEntry
                {
                    Key = Key,
                    Prefix = Prefix,
                    Fingerprint = Fingerprint,
                    ThumbnailPath = ExpectedPath,
                    DependencyAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    TrackedFiles = TrackedFiles,
                };
                return ExpectedPath;
            }
        }

        if (PendingKeys.Add(Key))
        {
            PendingQueue.Enqueue(new PendingRequest
            {
                Key = Key,
                RawFilePath = AbsolutePath,
                RawSource = Source,
                RawRelativePath = RelativePath,
            });
        }

        if (Found && Existing is not null && Existing.ThumbnailPath is not null && File.Exists(Existing.ThumbnailPath))
        {
            return Existing.ThumbnailPath;
        }
        return null;
    }

    public string? GenerateAssetThumbnailNow(AssetDescriptor Asset)
    {
        ArgumentNullException.ThrowIfNull(Asset);
        if (Assets is null || !SupportsAssetType(Asset.Type) || string.IsNullOrWhiteSpace(CacheDirectoryValue))
        {
            return null;
        }

        var Key = BuildAssetKey(Asset);
        PendingKeys.Remove(Key);
        return RenderAndCacheAsset(Asset, Key);
    }

    public string? GenerateRawFileThumbnailNow(string AbsolutePath, AssetSource Source, string RelativePath)
    {
        if (string.IsNullOrWhiteSpace(AbsolutePath) ||
            string.IsNullOrWhiteSpace(CacheDirectoryValue) ||
            !SupportsRawImageFile(AbsolutePath) ||
            !File.Exists(AbsolutePath))
        {
            return null;
        }

        var Key = BuildRawFileKey(Source, RelativePath);
        PendingKeys.Remove(Key);
        return RenderAndCacheRawFile(AbsolutePath, Key);
    }

    public int ProcessPending(int MaxItems = 2, double MaxMilliseconds = 6.0)
    {
        if (PendingQueue.Count == 0 || MaxItems <= 0)
        {
            return 0;
        }

        var Processed = 0;
        var AnyChanged = false;
        var Watch = Stopwatch.StartNew();

        while (PendingQueue.Count > 0 && Processed < MaxItems)
        {
            if (Processed > 0 && MaxMilliseconds > 0.0 && Watch.Elapsed.TotalMilliseconds >= MaxMilliseconds)
            {
                break;
            }

            var Request = PendingQueue.Dequeue();
            PendingKeys.Remove(Request.Key);

            string? ResultPath = null;
            if (Request.Asset is not null)
            {
                var LatestDescriptor = Assets?.Find(Request.Asset.Id) ?? Request.Asset;
                ResultPath = RenderAndCacheAsset(LatestDescriptor, Request.Key);
            }
            else if (!string.IsNullOrWhiteSpace(Request.RawFilePath))
            {
                ResultPath = RenderAndCacheRawFile(Request.RawFilePath, Request.Key);
            }

            Processed++;
            if (ResultPath is not null)
            {
                AnyChanged = true;
            }
        }

        if (AnyChanged)
        {
            VersionValue++;
        }
        return Processed;
    }

    public int FlushPending(int MaxItems = 128)
    {
        return ProcessPending(MaxItems, MaxMilliseconds: 0.0);
    }

    public void InvalidateAsset(string? AssetId)
    {
        if (string.IsNullOrWhiteSpace(AssetId))
        {
            return;
        }

        var KeysToRemove = new List<string>();
        foreach (var Pair in Cache)
        {
            if (Pair.Value.DependencyAssetIds.Contains(AssetId) ||
                string.Equals(Pair.Key, "asset:" + AssetId, StringComparison.OrdinalIgnoreCase))
            {
                KeysToRemove.Add(Pair.Key);
            }
        }

        for (var Index = 0; Index < KeysToRemove.Count; Index++)
        {
            Cache.Remove(KeysToRemove[Index]);
        }

        if (Assets is not null)
        {
            var Descriptor = Assets.Find(AssetId);
            if (Descriptor is not null && SupportsAssetType(Descriptor.Type))
            {
                var Key = BuildAssetKey(Descriptor);
                if (PendingKeys.Add(Key))
                {
                    PendingQueue.Enqueue(new PendingRequest
                    {
                        Key = Key,
                        Asset = Descriptor,
                    });
                }
            }
        }

        VersionValue++;
    }

    public void InvalidateAll()
    {
        Cache.Clear();
        PendingQueue.Clear();
        PendingKeys.Clear();
        VersionValue++;
    }

    private string? RenderAndCacheAsset(AssetDescriptor Asset, string Key)
    {
        if (Assets is null)
        {
            return null;
        }

        var Prefix = BuildSafePrefix(Key);
        var Fingerprint = ComputeAssetFingerprint(Asset, out var Dependencies, out var TrackedFiles);
        if (Fingerprint is null)
        {
            Cache[Key] = new CacheEntry
            {
                Key = Key,
                Prefix = Prefix,
                Fingerprint = string.Empty,
                ThumbnailPath = null,
                DependencyAssetIds = Dependencies,
                TrackedFiles = TrackedFiles,
            };
            return null;
        }

        var TargetPath = BuildCacheFilePath(Prefix, Fingerprint);
        if (File.Exists(TargetPath) && new FileInfo(TargetPath).Length > 0)
        {
            Cache[Key] = new CacheEntry
            {
                Key = Key,
                Prefix = Prefix,
                Fingerprint = Fingerprint,
                ThumbnailPath = TargetPath,
                DependencyAssetIds = Dependencies,
                TrackedFiles = TrackedFiles,
            };
            return TargetPath;
        }

        byte[]? PngBytes = null;
        try
        {
            PngBytes = RenderAssetPng(Asset);
        }
        catch (Exception Exception)
        {
            SharpLog.Warning("Thumbnails", $"Failed to render thumbnail for '{Asset.Id}': {Exception.Message}");
        }

        string? WrittenPath = null;
        if (PngBytes is not null && PngBytes.Length > 0)
        {
            WrittenPath = WriteAtomicCacheFile(TargetPath, Prefix, PngBytes);
        }

        Cache[Key] = new CacheEntry
        {
            Key = Key,
            Prefix = Prefix,
            Fingerprint = Fingerprint,
            ThumbnailPath = WrittenPath,
            DependencyAssetIds = Dependencies,
            TrackedFiles = TrackedFiles,
        };
        return WrittenPath;
    }

    private string? RenderAndCacheRawFile(string AbsolutePath, string Key)
    {
        var Prefix = BuildSafePrefix(Key);
        var Fingerprint = ComputeRawFileFingerprint(AbsolutePath, Key, out var TrackedFiles);
        if (Fingerprint is null)
        {
            return null;
        }

        var TargetPath = BuildCacheFilePath(Prefix, Fingerprint);
        if (File.Exists(TargetPath) && new FileInfo(TargetPath).Length > 0)
        {
            Cache[Key] = new CacheEntry
            {
                Key = Key,
                Prefix = Prefix,
                Fingerprint = Fingerprint,
                ThumbnailPath = TargetPath,
                DependencyAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                TrackedFiles = TrackedFiles,
            };
            return TargetPath;
        }

        byte[]? PngBytes = null;
        try
        {
            var Decoded = TextureImageDecoder.DecodeFile(AbsolutePath);
            PngBytes = AssetThumbnailRenderer.RenderTextureThumbnail(Decoded);
        }
        catch (Exception Exception)
        {
            SharpLog.Warning("Thumbnails", $"Failed to render thumbnail for file '{AbsolutePath}': {Exception.Message}");
        }

        string? WrittenPath = null;
        if (PngBytes is not null && PngBytes.Length > 0)
        {
            WrittenPath = WriteAtomicCacheFile(TargetPath, Prefix, PngBytes);
        }

        Cache[Key] = new CacheEntry
        {
            Key = Key,
            Prefix = Prefix,
            Fingerprint = Fingerprint,
            ThumbnailPath = WrittenPath,
            DependencyAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            TrackedFiles = TrackedFiles,
        };
        return WrittenPath;
    }

    private byte[]? RenderAssetPng(AssetDescriptor Asset)
    {
        var Registry = Assets;
        if (Registry is null)
        {
            return null;
        }

        if (string.Equals(Asset.Type, "Texture", StringComparison.OrdinalIgnoreCase))
        {
            var Decoded = AssetContent.LoadDecodedTexture(Registry, Asset.Id);
            return AssetThumbnailRenderer.RenderTextureThumbnail(Decoded.Image);
        }

        if (string.Equals(Asset.Type, "Material", StringComparison.OrdinalIgnoreCase))
        {
            var Material = AssetContent.LoadMaterial(Registry, Asset.Id);
            return AssetThumbnailRenderer.RenderMaterialThumbnail(Material, Registry);
        }

        if (string.Equals(Asset.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase))
        {
            var Mesh = AssetContent.LoadStaticMesh(Registry, Asset.Id);
            return AssetThumbnailRenderer.RenderMeshThumbnail(
                Mesh.Positions,
                Mesh.Indices,
                Mesh.Normals,
                Mesh.Uvs,
                Mesh.DefaultMaterial,
                Registry);
        }

        if (string.Equals(Asset.Type, "Mesh", StringComparison.OrdinalIgnoreCase))
        {
            var Mesh = AssetContent.LoadMesh(Registry, Asset.Id);
            return AssetThumbnailRenderer.RenderMeshThumbnail(
                Mesh.Positions,
                Mesh.Indices,
                Mesh.Normals,
                Mesh.Uvs,
                Mesh.DefaultMaterial,
                Registry);
        }

        if (string.Equals(Asset.Type, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
        {
            var Mesh = AssetContent.LoadSkeletalMesh(Registry, Asset.Id);
            return AssetThumbnailRenderer.RenderMeshThumbnail(
                Mesh.Positions,
                Mesh.Indices,
                Mesh.Normals,
                Mesh.Uvs,
                Mesh.DefaultMaterial,
                Registry);
        }

        if (string.Equals(Asset.Type, "Prefab", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Asset.Type, "World", StringComparison.OrdinalIgnoreCase))
        {
            if (Components is null)
            {
                return null;
            }
            var FilePath = Registry.ResolvePath(Asset);
            if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath))
            {
                return null;
            }
            var Document = WorldDocument.Load(FilePath, Components);
            var IsWorld = string.Equals(Asset.Type, "World", StringComparison.OrdinalIgnoreCase);
            return AssetThumbnailRenderer.RenderWorldOrPrefabThumbnail(
                Document,
                Registry,
                PreferActiveCamera: IsWorld);
        }

        return null;
    }

    private string? ComputeAssetFingerprint(
        AssetDescriptor Asset,
        out HashSet<string> DependencyAssetIds,
        out FileStampRecord[] TrackedFiles)
    {
        DependencyAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Asset.Id,
        };
        var TrackedList = new List<FileStampRecord>();

        var Registry = Assets;
        if (Registry is null)
        {
            TrackedFiles = [];
            return null;
        }

        var PrimaryPath = Registry.ResolvePath(Asset);
        if (string.IsNullOrWhiteSpace(PrimaryPath) || !File.Exists(PrimaryPath))
        {
            TrackedFiles = [];
            return null;
        }

        var Builder = new StringBuilder(256);
        Builder.Append(AssetThumbnailRenderer.RendererVersion)
            .Append('|')
            .Append(Asset.Id)
            .Append('|')
            .Append(Asset.Type);
        AppendFileStamp(Builder, PrimaryPath, TrackedList);

        if (string.Equals(Asset.Type, "Texture", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var Texture = AssetContent.LoadTexture(Registry, Asset.Id);
                var ImagePath = Texture.ResolveImagePath(Registry, Asset);
                AppendFileStamp(Builder, ImagePath, TrackedList);
            }
            catch
            {
            }
        }
        else if (string.Equals(Asset.Type, "Material", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var Material = AssetContent.LoadMaterial(Registry, Asset.Id);
                AppendDependencyAssetStamp(Builder, Registry, Material.AlbedoMap, DependencyAssetIds, TrackedList);
                AppendDependencyAssetStamp(Builder, Registry, Material.NormalMap, DependencyAssetIds, TrackedList);
                AppendDependencyAssetStamp(Builder, Registry, Material.MetallicRoughnessMap, DependencyAssetIds, TrackedList);
            }
            catch
            {
            }
        }
        else if (string.Equals(Asset.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var Mesh = AssetContent.LoadStaticMesh(Registry, Asset.Id);
                AppendDependencyAssetStamp(Builder, Registry, Mesh.DefaultMaterial, DependencyAssetIds, TrackedList);
            }
            catch
            {
            }
        }
        else if (string.Equals(Asset.Type, "Mesh", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var Mesh = AssetContent.LoadMesh(Registry, Asset.Id);
                AppendDependencyAssetStamp(Builder, Registry, Mesh.DefaultMaterial, DependencyAssetIds, TrackedList);
            }
            catch
            {
            }
        }
        else if (string.Equals(Asset.Type, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var Mesh = AssetContent.LoadSkeletalMesh(Registry, Asset.Id);
                AppendDependencyAssetStamp(Builder, Registry, Mesh.DefaultMaterial, DependencyAssetIds, TrackedList);
            }
            catch
            {
            }
        }

        TrackedFiles = TrackedList.ToArray();
        return HashShortHex(Builder.ToString());
    }

    private static void AppendDependencyAssetStamp(
        StringBuilder Builder,
        AssetRegistry Registry,
        string? AssetId,
        HashSet<string> DependencyAssetIds,
        List<FileStampRecord> TrackedList)
    {
        if (string.IsNullOrWhiteSpace(AssetId))
        {
            return;
        }
        DependencyAssetIds.Add(AssetId);
        var Dep = Registry.Find(AssetId);
        if (Dep is null)
        {
            return;
        }
        var DepPath = Registry.ResolvePath(Dep);
        if (!string.IsNullOrWhiteSpace(DepPath) && File.Exists(DepPath))
        {
            Builder.Append('|').Append(AssetId);
            AppendFileStamp(Builder, DepPath, TrackedList);
            if (string.Equals(Dep.Type, "Texture", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var Texture = AssetContent.LoadTexture(Registry, Dep.Id);
                    var ImagePath = Texture.ResolveImagePath(Registry, Dep);
                    AppendFileStamp(Builder, ImagePath, TrackedList);
                }
                catch
                {
                }
            }
        }
    }

    private static string? ComputeRawFileFingerprint(
        string AbsolutePath,
        string Key,
        out FileStampRecord[] TrackedFiles)
    {
        if (!File.Exists(AbsolutePath))
        {
            TrackedFiles = [];
            return null;
        }
        var TrackedList = new List<FileStampRecord>(1);
        var Builder = new StringBuilder(160);
        Builder.Append(AssetThumbnailRenderer.RendererVersion).Append('|').Append(Key);
        AppendFileStamp(Builder, AbsolutePath, TrackedList);
        TrackedFiles = TrackedList.ToArray();
        return HashShortHex(Builder.ToString());
    }

    private static void AppendFileStamp(StringBuilder Builder, string FilePath, List<FileStampRecord> TrackedList)
    {
        if (!File.Exists(FilePath))
        {
            Builder.Append("|missing");
            TrackedList.Add(new FileStampRecord(FilePath, -1, 0));
            return;
        }
        var Info = new FileInfo(FilePath);
        Builder.Append('|')
            .Append(Info.Length)
            .Append(':')
            .Append(Info.LastWriteTimeUtc.Ticks);
        TrackedList.Add(new FileStampRecord(FilePath, Info.Length, Info.LastWriteTimeUtc.Ticks));
    }

    private static bool AreTrackedFilesUnchanged(FileStampRecord[] TrackedFiles)
    {
        if (TrackedFiles.Length == 0)
        {
            return false;
        }
        for (var Index = 0; Index < TrackedFiles.Length; Index++)
        {
            var Record = TrackedFiles[Index];
            if (!File.Exists(Record.FilePath))
            {
                if (Record.Length != -1)
                {
                    return false;
                }
                continue;
            }
            var Info = new FileInfo(Record.FilePath);
            if (Info.Length != Record.Length || Info.LastWriteTimeUtc.Ticks != Record.LastWriteTicks)
            {
                return false;
            }
        }
        return true;
    }

    private string BuildCacheFilePath(string Prefix, string Fingerprint)
    {
        return Path.Combine(CacheDirectoryValue, $"{Prefix}-{Fingerprint}.png");
    }

    private string? WriteAtomicCacheFile(string TargetPath, string Prefix, byte[] PngBytes)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectoryValue);
            var TemporaryPath = TargetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(TemporaryPath, PngBytes);
                File.Move(TemporaryPath, TargetPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(TemporaryPath))
                {
                    try
                    {
                        File.Delete(TemporaryPath);
                    }
                    catch
                    {
                    }
                }
            }

            CleanupSupersededCacheFiles(Prefix, TargetPath);
            return TargetPath;
        }
        catch (Exception Exception)
        {
            SharpLog.Warning("Thumbnails", $"Failed to write thumbnail cache '{TargetPath}': {Exception.Message}");
            return null;
        }
    }

    private void CleanupSupersededCacheFiles(string Prefix, string KeepPath)
    {
        try
        {
            var Pattern = Prefix + "-*.png";
            var Existing = Directory.GetFiles(CacheDirectoryValue, Pattern);
            for (var Index = 0; Index < Existing.Length; Index++)
            {
                var Candidate = Existing[Index];
                if (string.Equals(Candidate, KeepPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    File.Delete(Candidate);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static string BuildAssetKey(AssetDescriptor Asset)
    {
        return "asset:" + Asset.Id;
    }

    private static string BuildRawFileKey(AssetSource Source, string RelativePath)
    {
        return "file:" + Source.ToString().ToLowerInvariant() + ":" + RelativePath.Replace('\\', '/');
    }

    private static string BuildSafePrefix(string Key)
    {
        var KeyHash = HashShortHex(Key);
        var Builder = new StringBuilder(36);
        for (var Index = 0; Index < Key.Length && Builder.Length < 24; Index++)
        {
            var Ch = Key[Index];
            if (char.IsAsciiLetterOrDigit(Ch))
            {
                Builder.Append(char.ToLowerInvariant(Ch));
            }
            else if (Builder.Length > 0 && Builder[Builder.Length - 1] != '_')
            {
                Builder.Append('_');
            }
        }
        var Slug = Builder.ToString().Trim('_');
        if (Slug.Length == 0)
        {
            Slug = "thumb";
        }
        return $"{Slug}_{KeyHash[..8]}";
    }

    private static string HashShortHex(string Value)
    {
        var Bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Value));
        return Convert.ToHexString(Bytes, 0, 6).ToLowerInvariant();
    }
}
