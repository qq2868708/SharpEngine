using System.Buffers.Binary;
using System.Security.Cryptography;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.Interop;
using SharpEngine.UI;
using SharpEngine.World;

internal static class AssetThumbnailValidation
{
    internal static void Run(string EngineRoot, string TemporaryRoot, Action<bool, string> Require)
    {
        var Sandbox = Path.Combine(TemporaryRoot, "AssetThumbnailValidation");
        var ContentDir = Path.Combine(Sandbox, "Content");
        var AssetsDir = Path.Combine(ContentDir, "Assets");
        var TexturesDir = Path.Combine(ContentDir, "Textures");
        var MaterialsDir = Path.Combine(ContentDir, "Materials");
        Directory.CreateDirectory(AssetsDir);
        Directory.CreateDirectory(TexturesDir);
        Directory.CreateDirectory(MaterialsDir);

        // 1. Create a translucent 32x16 test PNG texture + .stexture + .smaterial + raw unindexed PNG.
        var SourcePngPath = Path.Combine(TexturesDir, "CheckerSample.png");
        var SourcePixels = new byte[32 * 16 * 4];
        for (var Y = 0; Y < 16; Y++)
        {
            for (var X = 0; X < 32; X++)
            {
                var Offset = (Y * 32 + X) * 4;
                var IsLeft = X < 16;
                SourcePixels[Offset] = IsLeft ? (byte)40 : (byte)220;
                SourcePixels[Offset + 1] = IsLeft ? (byte)190 : (byte)90;
                SourcePixels[Offset + 2] = IsLeft ? (byte)230 : (byte)40;
                SourcePixels[Offset + 3] = Y < 8 ? (byte)255 : (byte)128;
            }
        }
        var RawPngBytes = UiPngEncoder.Encode(new NativeUiFrame(32, 16, SourcePixels));
        File.WriteAllBytes(SourcePngPath, RawPngBytes);

        var RawUnindexedPath = Path.Combine(TexturesDir, "LooseSprite.png");
        File.WriteAllBytes(RawUnindexedPath, RawPngBytes);

        var SourceSha = Convert.ToHexString(SHA256.HashData(RawPngBytes));
        var TextureAssetPath = Path.Combine(TexturesDir, "CheckerSample.stexture");
        File.WriteAllText(TextureAssetPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "texture",
              "assetId": "project://textures/checker-sample",
              "name": "Checker Sample",
              "sourcePath": "Textures/CheckerSample.png",
              "colorSpace": "sRGB",
              "wrapU": "Repeat",
              "wrapV": "Repeat",
              "filter": "Linear",
              "generateMipmaps": true,
              "sourceSha256": "{{SourceSha}}"
            }
            """);

        var MaterialPath = Path.Combine(MaterialsDir, "SampleGold.smaterial");
        File.WriteAllText(MaterialPath, """
            {
              "schemaVersion": 2,
              "name": "Sample Gold",
              "shader": "PBR",
              "baseColor": [0.92, 0.72, 0.24, 1.0],
              "metallic": 0.9,
              "roughness": 0.22,
              "albedoMap": "project://textures/checker-sample",
              "emissiveColor": [0.1, 0.05, 0.0],
              "emissiveIntensity": 0.4
            }
            """);

        File.WriteAllText(Path.Combine(AssetsDir, "assets.json"), """
            {
              "schemaVersion": 2,
              "assets": [
                {
                  "id": "textures/checker-sample",
                  "type": "Texture",
                  "name": "Checker Sample",
                  "path": "Textures/CheckerSample.stexture",
                  "importer": "SharpEngine.TextureJson"
                },
                {
                  "id": "materials/sample-gold",
                  "type": "Material",
                  "name": "Sample Gold",
                  "path": "Materials/SampleGold.smaterial",
                  "importer": "SharpEngine.MaterialJson"
                }
              ]
            }
            """);

        var ManifestPath = Path.Combine(Sandbox, "ThumbProject.sharpproject");
        File.WriteAllText(ManifestPath, """
            {
              "schemaVersion": 3,
              "name": "ThumbProject",
              "engineVersion": "0.2.0-dev",
              "startupWorld": "engine://worlds/main"
            }
            """);

        var Registry = AssetRegistry.Load(EngineRoot, Sandbox, ManifestPath);
        var Components = ComponentRegistry.CreateBuiltin();
        var Service = new EditorAssetThumbnailService();
        Service.Bind(Registry, Components, Sandbox);

        var ExpectedCacheDir = Path.Combine(Sandbox, "Saved", "Thumbnails");
        Require(string.Equals(Path.GetFullPath(Service.CacheDirectory), Path.GetFullPath(ExpectedCacheDir), StringComparison.OrdinalIgnoreCase),
            "Thumbnail service must place project cache under Saved/Thumbnails");

        // 2. Verify incremental queue + bounded ProcessPending across Texture, Material, Mesh, SkeletalMesh, Prefab, World.
        var TextureDesc = Registry.Find("project://textures/checker-sample");
        var MaterialDesc = Registry.Find("project://materials/sample-gold");
        var SphereDesc = Registry.Find("engine://meshes/sphere");
        var SkeletalDesc = Registry.Find("engine://meshes/robot-skeletal");
        var PrefabDesc = Registry.Find("engine://prefabs/capsule-character");
        var WorldDesc = Registry.Find("engine://worlds/main");
        Require(TextureDesc is not null && MaterialDesc is not null && SphereDesc is not null &&
                SkeletalDesc is not null && PrefabDesc is not null && WorldDesc is not null,
            "AssetThumbnailValidation requires Texture, Material, Mesh, SkeletalMesh, Prefab, and World descriptors");

        var ColdTex = Service.TryGetOrQueueAssetThumbnail(TextureDesc!);
        var ColdMat = Service.TryGetOrQueueAssetThumbnail(MaterialDesc!);
        var ColdMesh = Service.TryGetOrQueueAssetThumbnail(SphereDesc!);
        var ColdSkel = Service.TryGetOrQueueAssetThumbnail(SkeletalDesc!);
        var ColdPrefab = Service.TryGetOrQueueAssetThumbnail(PrefabDesc!);
        var ColdWorld = Service.TryGetOrQueueAssetThumbnail(WorldDesc!);
        var ColdRaw = Service.TryGetOrQueueRawFileThumbnail(RawUnindexedPath, AssetSource.Project, "Textures/LooseSprite.png");

        Require(ColdTex is null && ColdMat is null && ColdMesh is null && ColdSkel is null &&
                ColdPrefab is null && ColdWorld is null && ColdRaw is null,
            "Cold thumbnail lookups must queue asynchronously instead of blocking UI sync");
        Require(Service.PendingCount == 7,
            $"All 7 cold thumbnail requests must be queued once (got {Service.PendingCount})");

        var VersionBefore = Service.Version;
        var FirstBatch = Service.ProcessPending(MaxItems: 2, MaxMilliseconds: 0.0);
        Require(FirstBatch == 2 && Service.Version > VersionBefore && Service.PendingCount == 5,
            $"Bounded ProcessPending(2) must render exactly 2 items and bump Version (processed={FirstBatch}, pending={Service.PendingCount})");

        Service.FlushPending(MaxItems: 32);
        Require(Service.PendingCount == 0, "FlushPending must drain all remaining thumbnail requests");

        var TexThumb = Service.TryGetOrQueueAssetThumbnail(TextureDesc!);
        var MatThumb = Service.TryGetOrQueueAssetThumbnail(MaterialDesc!);
        var MeshThumb = Service.TryGetOrQueueAssetThumbnail(SphereDesc!);
        var SkelThumb = Service.TryGetOrQueueAssetThumbnail(SkeletalDesc!);
        var PrefabThumb = Service.TryGetOrQueueAssetThumbnail(PrefabDesc!);
        var WorldThumb = Service.TryGetOrQueueAssetThumbnail(WorldDesc!);
        var RawThumb = Service.TryGetOrQueueRawFileThumbnail(RawUnindexedPath, AssetSource.Project, "Textures/LooseSprite.png");

        VerifyValidPng128(TexThumb, "Texture", Require);
        VerifyValidPng128(MatThumb, "Material", Require);
        VerifyValidPng128(MeshThumb, "Mesh", Require);
        VerifyValidPng128(SkelThumb, "SkeletalMesh", Require);
        VerifyValidPng128(PrefabThumb, "Prefab", Require);
        VerifyValidPng128(WorldThumb, "World", Require);
        VerifyValidPng128(RawThumb, "Raw PNG file", Require);

        // 3. Warm cache hit must not re-queue or change path.
        var WarmMatThumb = Service.TryGetOrQueueAssetThumbnail(MaterialDesc!);
        Require(string.Equals(WarmMatThumb, MatThumb, StringComparison.OrdinalIgnoreCase) && Service.PendingCount == 0,
            "Warm thumbnail lookup must return cached path immediately with zero pending work");

        // 4. Editing material + InvalidateAsset must produce a new cache-busting PNG path and clean up the old file.
        File.WriteAllText(MaterialPath, """
            {
              "schemaVersion": 2,
              "name": "Sample Gold",
              "shader": "PBR",
              "baseColor": [0.18, 0.52, 0.94, 1.0],
              "metallic": 0.15,
              "roughness": 0.65,
              "albedoMap": "project://textures/checker-sample"
            }
            """);
        File.SetLastWriteTimeUtc(MaterialPath, DateTime.UtcNow.AddSeconds(5));
        Service.InvalidateAsset(MaterialDesc!.Id);
        Service.FlushPending(MaxItems: 16);
        var UpdatedMatThumb = Service.TryGetOrQueueAssetThumbnail(MaterialDesc);
        VerifyValidPng128(UpdatedMatThumb, "Updated Material", Require);
        Require(!string.Equals(UpdatedMatThumb, MatThumb, StringComparison.OrdinalIgnoreCase),
            "Edited material thumbnail must emit a new hash-qualified filename for NativeUiTextureRegistry cache busting");
        Require(!File.Exists(MatThumb!),
            "Superseded thumbnail PNG file must be cleaned up after regeneration");

        // 5. Modifying the dependent texture + InvalidateAsset(texture) must also invalidate dependent material thumbnail.
        var UpdatedPixels = (byte[])SourcePixels.Clone();
        UpdatedPixels[0] = 250;
        UpdatedPixels[1] = 20;
        UpdatedPixels[2] = 20;
        var UpdatedPngBytes = UiPngEncoder.Encode(new NativeUiFrame(32, 16, UpdatedPixels));
        File.WriteAllBytes(SourcePngPath, UpdatedPngBytes);
        File.SetLastWriteTimeUtc(SourcePngPath, DateTime.UtcNow.AddSeconds(10));
        var UpdatedSha = Convert.ToHexString(SHA256.HashData(UpdatedPngBytes));
        File.WriteAllText(TextureAssetPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "texture",
              "assetId": "project://textures/checker-sample",
              "name": "Checker Sample",
              "sourcePath": "Textures/CheckerSample.png",
              "colorSpace": "sRGB",
              "wrapU": "Repeat",
              "wrapV": "Repeat",
              "filter": "Linear",
              "generateMipmaps": true,
              "sourceSha256": "{{UpdatedSha}}"
            }
            """);
        File.SetLastWriteTimeUtc(TextureAssetPath, DateTime.UtcNow.AddSeconds(10));
        Service.InvalidateAsset(TextureDesc!.Id);
        var AfterDepInvalidateMat = Service.TryGetOrQueueAssetThumbnail(MaterialDesc);
        Service.FlushPending(MaxItems: 16);
        var RegeneratedDepMat = Service.TryGetOrQueueAssetThumbnail(MaterialDesc);
        VerifyValidPng128(RegeneratedDepMat, "Dependency-invalidated Material", Require);
        Require(AfterDepInvalidateMat is null &&
                !string.Equals(RegeneratedDepMat, UpdatedMatThumb, StringComparison.OrdinalIgnoreCase),
            "Invalidating a Texture asset must invalidate and regenerate dependent Material thumbnails");

        // 6. Verify fresh service instance picks up existing disk cache immediately with zero re-render.
        var SecondService = new EditorAssetThumbnailService();
        SecondService.Bind(Registry, Components, Sandbox);
        var DiskCacheHit = SecondService.TryGetOrQueueAssetThumbnail(MaterialDesc);
        Require(string.Equals(DiskCacheHit, RegeneratedDepMat, StringComparison.OrdinalIgnoreCase) &&
                SecondService.PendingCount == 0,
            "Fresh thumbnail service must reuse valid disk-cached thumbnails immediately on startup");
    }

    private static void VerifyValidPng128(string? PathValue, string Label, Action<bool, string> Require)
    {
        Require(!string.IsNullOrWhiteSpace(PathValue) && File.Exists(PathValue),
            $"{Label} thumbnail PNG must exist on disk");
        var Bytes = File.ReadAllBytes(PathValue!);
        Require(Bytes.Length > 64 &&
                Bytes[0] == 137 &&
                Bytes[1] == 80 &&
                Bytes[2] == 78 &&
                Bytes[3] == 71,
            $"{Label} thumbnail must have a valid PNG signature");
        var Width = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(16, 4));
        var Height = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(20, 4));
        Require(Width == AssetThumbnailRenderer.DefaultSize && Height == AssetThumbnailRenderer.DefaultSize,
            $"{Label} thumbnail dimensions must be {AssetThumbnailRenderer.DefaultSize}x{AssetThumbnailRenderer.DefaultSize} (got {Width}x{Height})");
    }
}
