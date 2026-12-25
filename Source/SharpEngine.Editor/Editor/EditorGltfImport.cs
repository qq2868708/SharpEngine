using System.Security.Cryptography;
using SharpEngine.Assets;
using SharpEngine.Logging;

namespace SharpEngine.Editor;

public sealed record ImportGltfAssetRequest(
    int SchemaVersion,
    string SourcePath,
    string Folder,
    string? NamePrefix = null,
    string? ExpectedRevision = null);

public sealed record ImportGltfAssetResult(
    int SchemaVersion,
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
    IReadOnlyList<string>? TextureIds = null,
    string? BeforeRevision = null,
    string? AfterRevision = null);

public sealed partial class EditorRuntime
{
    /// <summary>Imports a glTF 2.0 (.glb / .gltf) file into the open project, verifies
    /// optional manifest revision preconditions, atomically updates assets.json, and reloads
    /// the AssetRegistry on the editor thread.</summary>
    public ImportGltfAssetResult ImportGltfAsset(ImportGltfAssetRequest Request)
    {
        ArgumentNullException.ThrowIfNull(Request);
        if (Environment.CurrentManagedThreadId != _sourceOwnerThread)
        {
            return RejectGltfImport("GLTF_IMPORT_THREAD", "glTF import must run on the editor thread.");
        }
        if (Request.SchemaVersion != 1)
        {
            return RejectGltfImport("GLTF_IMPORT_SCHEMA", "Only glTF import schemaVersion 1 is supported.");
        }
        if (PlayState != EditorPlayState.Stopped || _projectManifest is null || _projectRoot is null)
        {
            return RejectGltfImport("GLTF_IMPORT_UNAVAILABLE", "Open a project and stop Play before importing glTF assets.");
        }
        var ManifestPath = ProjectAssetManifestPath();
        if (ManifestPath is null || !File.Exists(ManifestPath))
        {
            return RejectGltfImport("GLTF_IMPORT_MANIFEST_UNAVAILABLE", "The project asset manifest could not be resolved.");
        }

        string BeforeRevision;
        try
        {
            BeforeRevision = ComputeAssetManifestRevision(ManifestPath);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            return RejectGltfImport("GLTF_IMPORT_MANIFEST_UNAVAILABLE", Error.Message);
        }

        if (!string.IsNullOrWhiteSpace(Request.ExpectedRevision) &&
            !string.Equals(BeforeRevision, Request.ExpectedRevision.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return RejectGltfImport(
                "GLTF_IMPORT_CONFLICT",
                "The project asset manifest changed; refresh content.describe before importing.",
                BeforeRevision,
                BeforeRevision);
        }

        var ImportResult = GltfImporter.ImportToProject(
            Request.SourcePath,
            _projectRoot,
            Request.Folder,
            Request.NamePrefix,
            ManifestPath);

        if (!ImportResult.Success)
        {
            SetStatus($"glTF import failed: {ImportResult.Message}");
            SharpLog.Warning("Assets", $"{ImportResult.Code}: {ImportResult.Message}");
            return new ImportGltfAssetResult(
                1,
                false,
                ImportResult.Code,
                ImportResult.Message,
                ImportResult.Assets,
                ImportResult.Diagnostics,
                ImportResult.PrimaryStaticMeshId,
                ImportResult.PrimarySkeletalMeshId,
                ImportResult.PrimarySkeletonId,
                ImportResult.AnimationIds,
                ImportResult.MaterialIds,
                ImportResult.TextureIds,
                BeforeRevision,
                BeforeRevision);
        }

        string AfterRevision;
        try
        {
            AfterRevision = ComputeAssetManifestRevision(ManifestPath);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            AfterRevision = BeforeRevision;
        }

        ReloadAssetRegistry();
        MarkExtensionUiDirty();
        SetStatus(ImportResult.Message);
        SharpLog.Info("Assets", ImportResult.Message, new Dictionary<string, string>
        {
            ["assetCount"] = ImportResult.Assets.Count.ToString(),
            ["folder"] = Request.Folder,
        });

        return new ImportGltfAssetResult(
            1,
            true,
            ImportResult.Code,
            ImportResult.Message,
            ImportResult.Assets,
            ImportResult.Diagnostics,
            ImportResult.PrimaryStaticMeshId,
            ImportResult.PrimarySkeletalMeshId,
            ImportResult.PrimarySkeletonId,
            ImportResult.AnimationIds,
            ImportResult.MaterialIds,
            ImportResult.TextureIds,
            BeforeRevision,
            AfterRevision);
    }

    private static string ComputeAssetManifestRevision(string ManifestPath)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ManifestPath)));
    }

    private ImportGltfAssetResult RejectGltfImport(
        string Code,
        string Message,
        string? BeforeRevision = null,
        string? AfterRevision = null)
    {
        SetStatus($"glTF import rejected: {Message}");
        return new ImportGltfAssetResult(
            1,
            false,
            Code,
            Message,
            Array.Empty<GltfImportAssetEntry>(),
            Array.Empty<string>(),
            null,
            null,
            null,
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            BeforeRevision,
            AfterRevision);
    }
}
