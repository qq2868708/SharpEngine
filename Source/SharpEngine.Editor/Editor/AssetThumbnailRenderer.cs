using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>Deterministic 2D/3D studio-lit PNG thumbnail renderer for editor asset browsers.</summary>
public static class AssetThumbnailRenderer
{
    public const int DefaultSize = 128;
    internal const string RendererVersion = "v1";

    private const int MaximumSceneMeshInstances = 256;
    private const int MaximumSceneTriangles = 64000;
    private const int SupersampleTriangleThreshold = 4000;

    private static readonly Vector3 KeyLightDirection = Vector3.Normalize(new Vector3(0.55f, 0.72f, 0.42f));
    private static readonly Vector3 KeyLightRadiance = new Vector3(2.35f, 2.22f, 2.02f);
    private static readonly Vector3 FillLightDirection = Vector3.Normalize(new Vector3(-0.68f, 0.35f, 0.64f));
    private static readonly Vector3 FillLightRadiance = new Vector3(0.72f, 0.86f, 1.12f);
    private static readonly Vector3 RimLightDirection = Vector3.Normalize(new Vector3(-0.35f, 0.62f, -0.70f));
    private static readonly Vector3 RimLightRadiance = new Vector3(0.95f, 1.08f, 1.32f);

    private static readonly Vector3[] FallbackCubeVertices =
    [
        new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f),
        new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f),
        new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f),
        new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f),
    ];

    private static readonly int[] FallbackCubeIndices =
    [
        0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
        0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
        3, 7, 6, 3, 6, 2, 0, 1, 5, 0, 5, 4,
    ];

    private static readonly Vector3[] FallbackPlaneVertices =
    [
        new(-0.5f, 0.0f, -0.5f), new(-0.5f, 0.0f, 0.5f),
        new(0.5f, 0.0f, 0.5f), new(0.5f, 0.0f, -0.5f),
    ];

    private static readonly int[] FallbackPlaneIndices =
    [
        0, 1, 2, 0, 2, 3,
    ];

    private readonly record struct ThumbnailCamera(Vector3 Position, Matrix4x4 ViewProjection);

    private sealed class ResolvedMaterialData
    {
        public Vector3 BaseColorLinear;
        public float Alpha;
        public float Metallic;
        public float Roughness;
        public float NormalScale;
        public Vector3 EmissiveLinear;
        public MaterialBlendMode BlendMode;
        public DecodedImageData? AlbedoImage;
        public DecodedImageData? NormalImage;
        public DecodedImageData? MetallicRoughnessImage;
    }

    private sealed class MeshRenderInstance
    {
        public required Vector3[] WorldPositions;
        public required Vector3[] WorldNormals;
        public required Vector2[]? Uvs;
        public required int[] Indices;
        public required ResolvedMaterialData Material;
    }

    public static byte[]? RenderTextureThumbnail(DecodedImageData SourceImage, int Size = DefaultSize)
    {
        ArgumentNullException.ThrowIfNull(SourceImage);
        if (Size <= 0 || SourceImage.Width <= 0 || SourceImage.Height <= 0)
        {
            return null;
        }

        var Pixels = new byte[checked(Size * Size * 4)];
        var HasTransparency = ImageHasTransparency(SourceImage);

        var Aspect = (float)SourceImage.Width / SourceImage.Height;
        int DrawWidth;
        int DrawHeight;
        if (Aspect >= 1.0f)
        {
            DrawWidth = Size;
            DrawHeight = Math.Clamp((int)MathF.Round(Size / Aspect), 1, Size);
        }
        else
        {
            DrawHeight = Size;
            DrawWidth = Math.Clamp((int)MathF.Round(Size * Aspect), 1, Size);
        }

        var OffsetX = (Size - DrawWidth) / 2;
        var OffsetY = (Size - DrawHeight) / 2;
        var ScaleX = (float)SourceImage.Width / DrawWidth;
        var ScaleY = (float)SourceImage.Height / DrawHeight;

        for (var TopY = 0; TopY < Size; TopY++)
        {
            var BottomY = Size - 1 - TopY;
            var RowOffset = BottomY * Size * 4;
            for (var X = 0; X < Size; X++)
            {
                var Bg = HasTransparency
                    ? CheckerColor(X, TopY)
                    : BackdropColor(X, TopY, Size);

                byte OutR = Bg.R;
                byte OutG = Bg.G;
                byte OutB = Bg.B;

                var LocalX = X - OffsetX;
                var LocalY = TopY - OffsetY;
                if (LocalX >= 0 && LocalX < DrawWidth && LocalY >= 0 && LocalY < DrawHeight)
                {
                    var Sample = SampleImageBoxOrBilinear(SourceImage, LocalX, LocalY, ScaleX, ScaleY);
                    var Alpha = Sample.W;
                    OutR = ClampByte(Sample.X * Alpha + Bg.R * (1.0f - Alpha));
                    OutG = ClampByte(Sample.Y * Alpha + Bg.G * (1.0f - Alpha));
                    OutB = ClampByte(Sample.Z * Alpha + Bg.B * (1.0f - Alpha));
                }

                var Dest = RowOffset + (X * 4);
                Pixels[Dest] = OutB;
                Pixels[Dest + 1] = OutG;
                Pixels[Dest + 2] = OutR;
                Pixels[Dest + 3] = 255;
            }
        }

        return EncodeBottomUpBgraPng(Pixels, Size, Size);
    }

    public static byte[] RenderMaterialThumbnail(
        MaterialAssetDescription Material,
        AssetRegistry? Assets,
        int Size = DefaultSize)
    {
        ArgumentNullException.ThrowIfNull(Material);
        var ClampedSize = Math.Max(16, Size);
        var Resolved = ResolveMaterial(Material, Assets);
        var Pixels = new byte[checked(ClampedSize * ClampedSize * 4)];

        const float SphereRadius = 0.78f;
        var CameraPos = new Vector3(0.0f, 0.08f, 2.35f);
        var CameraTarget = new Vector3(0.0f, 0.0f, 0.0f);
        var CameraForward = Vector3.Normalize(CameraTarget - CameraPos);
        var CameraRight = Vector3.Normalize(Vector3.Cross(CameraForward, Vector3.UnitY));
        var CameraUp = Vector3.Cross(CameraRight, CameraForward);
        var TanHalfFov = MathF.Tan(24.0f * MathF.PI / 180.0f);

        var EmissiveMagnitude = MathF.Max(Resolved.EmissiveLinear.X,
            MathF.Max(Resolved.EmissiveLinear.Y, Resolved.EmissiveLinear.Z));

        for (var TopY = 0; TopY < ClampedSize; TopY++)
        {
            var BottomY = ClampedSize - 1 - TopY;
            var RowOffset = BottomY * ClampedSize * 4;
            for (var X = 0; X < ClampedSize; X++)
            {
                var AccumLinear = Vector3.Zero;
                for (var Sy = 0; Sy < 2; Sy++)
                {
                    for (var Sx = 0; Sx < 2; Sx++)
                    {
                        var SampleX = X + (Sx == 0 ? 0.25f : 0.75f);
                        var SampleY = TopY + (Sy == 0 ? 0.25f : 0.75f);
                        var NdcX = (SampleX / ClampedSize) * 2.0f - 1.0f;
                        var NdcY = 1.0f - (SampleY / ClampedSize) * 2.0f;
                        var RayDir = Vector3.Normalize(
                            CameraForward +
                            CameraRight * (NdcX * TanHalfFov) +
                            CameraUp * (NdcY * TanHalfFov));

                        var BgLinear = SampleMaterialBackdropLinear(
                            X,
                            TopY,
                            ClampedSize,
                            Resolved.BlendMode == MaterialBlendMode.AlphaBlend);

                        var B = Vector3.Dot(CameraPos, RayDir);
                        var C = Vector3.Dot(CameraPos, CameraPos) - (SphereRadius * SphereRadius);
                        var Discriminant = (B * B) - C;
                        if (Discriminant >= 0.0f)
                        {
                            var T = -B - MathF.Sqrt(Discriminant);
                            if (T > 0.0f)
                            {
                                var HitPos = CameraPos + RayDir * T;
                                var GeomNormal = Vector3.Normalize(HitPos);
                                var ViewDir = Vector3.Normalize(CameraPos - HitPos);
                                var Shaded = ShadeMaterialSpherePoint(
                                    GeomNormal,
                                    ViewDir,
                                    Resolved,
                                    BgLinear);
                                AccumLinear += Shaded;
                                continue;
                            }
                        }

                        var RadialDist = MathF.Sqrt(NdcX * NdcX + (NdcY + 0.04f) * (NdcY + 0.04f));
                        var ShadowY = (NdcY + 0.78f) / 0.16f;
                        var ShadowX = NdcX / 0.62f;
                        var FloorShadowDist = (ShadowX * ShadowX) + (ShadowY * ShadowY);
                        if (FloorShadowDist < 1.0f)
                        {
                            var ShadowFactor = 1.0f - (0.38f * (1.0f - FloorShadowDist) * (1.0f - FloorShadowDist));
                            BgLinear *= ShadowFactor;
                        }

                        if (EmissiveMagnitude > 0.01f)
                        {
                            var EdgeDist = MathF.Max(0.0f, RadialDist - 0.72f);
                            var Glow = MathF.Exp(-EdgeDist * 9.0f) * 0.28f;
                            BgLinear += Resolved.EmissiveLinear * Glow;
                        }

                        AccumLinear += BgLinear;
                    }
                }

                var FinalLinear = AccumLinear * 0.25f;
                var FinalSrgb = ToneMapAcesToSrgb(FinalLinear);
                var Dest = RowOffset + (X * 4);
                Pixels[Dest] = ClampByte(FinalSrgb.Z * 255.0f);
                Pixels[Dest + 1] = ClampByte(FinalSrgb.Y * 255.0f);
                Pixels[Dest + 2] = ClampByte(FinalSrgb.X * 255.0f);
                Pixels[Dest + 3] = 255;
            }
        }

        return EncodeBottomUpBgraPng(Pixels, ClampedSize, ClampedSize);
    }

    public static byte[]? RenderMeshThumbnail(
        IReadOnlyList<AssetVector3> Positions,
        IReadOnlyList<int> Indices,
        IReadOnlyList<AssetVector3>? Normals,
        IReadOnlyList<AssetVector2>? Uvs,
        string? DefaultMaterialId,
        AssetRegistry? Assets,
        int Size = DefaultSize)
    {
        if (Positions is null || Indices is null || Positions.Count < 3 || Indices.Count < 3)
        {
            return null;
        }

        var Material = TryResolveMaterialById(Assets, DefaultMaterialId);
        var LocalPositions = new Vector3[Positions.Count];
        for (var Index = 0; Index < Positions.Count; Index++)
        {
            var P = Positions[Index];
            LocalPositions[Index] = new Vector3(P.X, P.Y, P.Z);
        }

        var IndexArray = Indices as int[] ?? Indices.ToArray();
        var LocalNormals = BuildVertexNormals(LocalPositions, IndexArray, Normals);
        Vector2[]? LocalUvs = null;
        if (Uvs is not null && Uvs.Count == Positions.Count)
        {
            LocalUvs = new Vector2[Uvs.Count];
            for (var Index = 0; Index < Uvs.Count; Index++)
            {
                LocalUvs[Index] = new Vector2(Uvs[Index].U, Uvs[Index].V);
            }
        }

        var Instance = new MeshRenderInstance
        {
            WorldPositions = LocalPositions,
            WorldNormals = LocalNormals,
            Uvs = LocalUvs,
            Indices = IndexArray,
            Material = Material,
        };

        return RenderMeshInstances([Instance], OverrideCamera: null, Size);
    }

    public static byte[]? RenderWorldOrPrefabThumbnail(
        WorldDocument Document,
        AssetRegistry Assets,
        bool PreferActiveCamera,
        int Size = DefaultSize)
    {
        ArgumentNullException.ThrowIfNull(Document);
        ArgumentNullException.ThrowIfNull(Assets);

        var Instances = new List<MeshRenderInstance>();
        var TotalTriangles = 0;

        foreach (var Entity in Document.Entities)
        {
            if (Instances.Count >= MaximumSceneMeshInstances || TotalTriangles >= MaximumSceneTriangles)
            {
                break;
            }

            var WorldMatrix = Document.WorldMatrix(Entity);
            for (var ComponentIndex = 0; ComponentIndex < Entity.Components.Count; ComponentIndex++)
            {
                var Component = Entity.Components[ComponentIndex];
                if (!Component.Enabled)
                {
                    continue;
                }
                if (Component.TypeId is not ("engine.mesh-renderer" or "engine.static-mesh" or "engine.skeletal-mesh"))
                {
                    continue;
                }

                var MeshId = Component.State["Mesh"]?.GetValue<string>();
                var MaterialId = Component.State["Material"]?.GetValue<string>();
                var Built = TryBuildEntityMeshInstance(
                    Assets,
                    Component.TypeId,
                    MeshId,
                    MaterialId,
                    WorldMatrix,
                    MaximumSceneTriangles - TotalTriangles);
                if (Built is not null)
                {
                    Instances.Add(Built);
                    TotalTriangles += Built.Indices.Length / 3;
                }
            }
        }

        if (Instances.Count == 0)
        {
            return null;
        }

        ThumbnailCamera? OverrideCamera = null;
        if (PreferActiveCamera && Document.ActiveCamera is not null)
        {
            OverrideCamera = TryBuildDocumentCamera(Document, Document.ActiveCamera);
        }

        return RenderMeshInstances(Instances, OverrideCamera, Size);
    }

    private static ThumbnailCamera? TryBuildDocumentCamera(WorldDocument Document, WorldEntity CameraEntity)
    {
        var CamWorld = Document.WorldMatrix(CameraEntity);
        var Position = new Vector3(CamWorld.M41, CamWorld.M42, CamWorld.M43);
        var Forward = Vector3.TransformNormal(-Vector3.UnitZ, CamWorld);
        if (Forward.LengthSquared() < 1e-6f)
        {
            return null;
        }
        Forward = Vector3.Normalize(Forward);
        var Up = Vector3.TransformNormal(Vector3.UnitY, CamWorld);
        if (Up.LengthSquared() < 1e-6f)
        {
            Up = Vector3.UnitY;
        }
        else
        {
            Up = Vector3.Normalize(Up);
        }

        var FovDegrees = 55.0f;
        var CameraComponent = CameraEntity.Components.FirstOrDefault(C => C.TypeId == "engine.camera" && C.Enabled);
        if (CameraComponent is not null && CameraComponent.State["FieldOfView"] is not null)
        {
            var RawFov = CameraComponent.State["FieldOfView"]!.GetValue<float>();
            if (float.IsFinite(RawFov) && RawFov >= 15.0f && RawFov <= 120.0f)
            {
                FovDegrees = RawFov;
            }
        }

        var View = Matrix4x4.CreateLookAt(Position, Position + Forward, Up);
        var Projection = Matrix4x4.CreatePerspectiveFieldOfView(FovDegrees * MathF.PI / 180.0f, 1.0f, 0.05f, 500.0f);
        return new ThumbnailCamera(Position, View * Projection);
    }

    private static MeshRenderInstance? TryBuildEntityMeshInstance(
        AssetRegistry Assets,
        string ComponentType,
        string? MeshId,
        string? MaterialId,
        Matrix4x4 WorldMatrix,
        int RemainingTriangles)
    {
        if (RemainingTriangles <= 0)
        {
            return null;
        }

        Vector3[] LocalPositions;
        int[] Indices;
        IReadOnlyList<AssetVector3>? SourceNormals = null;
        IReadOnlyList<AssetVector2>? SourceUvs = null;
        string? DefaultMaterial = null;

        try
        {
            if (string.IsNullOrWhiteSpace(MeshId))
            {
                LocalPositions = FallbackCubeVertices;
                Indices = FallbackCubeIndices;
            }
            else if (ComponentType == "engine.static-mesh")
            {
                var Asset = AssetContent.LoadStaticMesh(Assets, MeshId);
                LocalPositions = ToVector3Array(Asset.Positions);
                Indices = Asset.Indices as int[] ?? Asset.Indices.ToArray();
                SourceNormals = Asset.Normals;
                SourceUvs = Asset.Uvs;
                DefaultMaterial = Asset.DefaultMaterial;
            }
            else if (ComponentType == "engine.skeletal-mesh")
            {
                var Asset = AssetContent.LoadSkeletalMesh(Assets, MeshId);
                LocalPositions = ToVector3Array(Asset.Positions);
                Indices = Asset.Indices as int[] ?? Asset.Indices.ToArray();
                SourceNormals = Asset.Normals;
                SourceUvs = Asset.Uvs;
                DefaultMaterial = Asset.DefaultMaterial;
            }
            else
            {
                var Asset = AssetContent.LoadMesh(Assets, MeshId);
                if (Asset.Positions.Count >= 3 && Asset.Indices.Count >= 3)
                {
                    LocalPositions = ToVector3Array(Asset.Positions);
                    Indices = Asset.Indices as int[] ?? Asset.Indices.ToArray();
                    SourceNormals = Asset.Normals;
                    SourceUvs = Asset.Uvs;
                    DefaultMaterial = Asset.DefaultMaterial;
                }
                else if (string.Equals(Asset.Primitive, "Plane", StringComparison.OrdinalIgnoreCase))
                {
                    LocalPositions = FallbackPlaneVertices;
                    Indices = FallbackPlaneIndices;
                    DefaultMaterial = Asset.DefaultMaterial;
                }
                else
                {
                    LocalPositions = FallbackCubeVertices;
                    Indices = FallbackCubeIndices;
                    DefaultMaterial = Asset.DefaultMaterial;
                }
            }
        }
        catch
        {
            return null;
        }

        if (LocalPositions.Length < 3 || Indices.Length < 3)
        {
            return null;
        }

        var ClampedIndexCount = Math.Min(Indices.Length, RemainingTriangles * 3);
        ClampedIndexCount -= ClampedIndexCount % 3;
        if (ClampedIndexCount < 3)
        {
            return null;
        }
        if (ClampedIndexCount != Indices.Length)
        {
            Array.Resize(ref Indices, ClampedIndexCount);
        }

        var LocalNormals = BuildVertexNormals(LocalPositions, Indices, SourceNormals);
        var WorldPositions = new Vector3[LocalPositions.Length];
        var WorldNormals = new Vector3[LocalNormals.Length];
        Matrix4x4.Invert(WorldMatrix, out var InverseWorld);
        var NormalMatrix = Matrix4x4.Transpose(InverseWorld);

        for (var Index = 0; Index < LocalPositions.Length; Index++)
        {
            WorldPositions[Index] = Vector3.Transform(LocalPositions[Index], WorldMatrix);
            var TransformedNormal = Vector3.TransformNormal(LocalNormals[Index], NormalMatrix);
            WorldNormals[Index] = TransformedNormal.LengthSquared() > 1e-8f
                ? Vector3.Normalize(TransformedNormal)
                : Vector3.UnitY;
        }

        Vector2[]? Uvs = null;
        if (SourceUvs is not null && SourceUvs.Count == LocalPositions.Length)
        {
            Uvs = new Vector2[SourceUvs.Count];
            for (var Index = 0; Index < SourceUvs.Count; Index++)
            {
                Uvs[Index] = new Vector2(SourceUvs[Index].U, SourceUvs[Index].V);
            }
        }

        var EffectiveMaterialId = !string.IsNullOrWhiteSpace(MaterialId) ? MaterialId : DefaultMaterial;
        var Material = TryResolveMaterialById(Assets, EffectiveMaterialId);

        return new MeshRenderInstance
        {
            WorldPositions = WorldPositions,
            WorldNormals = WorldNormals,
            Uvs = Uvs,
            Indices = Indices,
            Material = Material,
        };
    }

    private static byte[]? RenderMeshInstances(
        IReadOnlyList<MeshRenderInstance> Instances,
        ThumbnailCamera? OverrideCamera,
        int Size)
    {
        var ClampedSize = Math.Max(16, Size);
        var BoundsMin = new Vector3(float.PositiveInfinity);
        var BoundsMax = new Vector3(float.NegativeInfinity);
        var TotalTriangles = 0;

        for (var InstanceIndex = 0; InstanceIndex < Instances.Count; InstanceIndex++)
        {
            var Instance = Instances[InstanceIndex];
            TotalTriangles += Instance.Indices.Length / 3;
            for (var Index = 0; Index < Instance.WorldPositions.Length; Index++)
            {
                var P = Instance.WorldPositions[Index];
                if (!float.IsFinite(P.X) || !float.IsFinite(P.Y) || !float.IsFinite(P.Z))
                {
                    continue;
                }
                BoundsMin = Vector3.Min(BoundsMin, P);
                BoundsMax = Vector3.Max(BoundsMax, P);
            }
        }

        if (!float.IsFinite(BoundsMin.X) || !float.IsFinite(BoundsMax.X))
        {
            return null;
        }

        var Center = (BoundsMin + BoundsMax) * 0.5f;
        var HalfExtents = (BoundsMax - BoundsMin) * 0.5f;
        var Radius = MathF.Max(HalfExtents.Length(), 0.25f);

        var Camera = OverrideCamera ?? BuildFramedHeroCamera(Center, Radius);
        var Supersample = TotalTriangles <= SupersampleTriangleThreshold ? 2 : 1;
        var RenderSize = ClampedSize * Supersample;
        var ColorBuffer = new Vector3[checked(RenderSize * RenderSize)];
        var DepthBuffer = new float[checked(RenderSize * RenderSize)];

        for (var Y = 0; Y < RenderSize; Y++)
        {
            var RowOffset = Y * RenderSize;
            for (var X = 0; X < RenderSize; X++)
            {
                ColorBuffer[RowOffset + X] = SampleStudioBackdropLinear(X, Y, RenderSize);
                DepthBuffer[RowOffset + X] = float.PositiveInfinity;
            }
        }

        var ViewProjection = Camera.ViewProjection;
        var RenderedAnyPixel = false;
        for (var InstanceIndex = 0; InstanceIndex < Instances.Count; InstanceIndex++)
        {
            if (RasterizeInstance(
                Instances[InstanceIndex],
                ViewProjection,
                Camera.Position,
                RenderSize,
                ColorBuffer,
                DepthBuffer))
            {
                RenderedAnyPixel = true;
            }
        }

        if (!RenderedAnyPixel && OverrideCamera is not null)
        {
            Camera = BuildFramedHeroCamera(Center, Radius);
            ViewProjection = Camera.ViewProjection;
            for (var InstanceIndex = 0; InstanceIndex < Instances.Count; InstanceIndex++)
            {
                RasterizeInstance(
                    Instances[InstanceIndex],
                    ViewProjection,
                    Camera.Position,
                    RenderSize,
                    ColorBuffer,
                    DepthBuffer);
            }
        }

        var Pixels = new byte[checked(ClampedSize * ClampedSize * 4)];
        for (var TopY = 0; TopY < ClampedSize; TopY++)
        {
            var BottomY = ClampedSize - 1 - TopY;
            var RowOffset = BottomY * ClampedSize * 4;
            for (var X = 0; X < ClampedSize; X++)
            {
                Vector3 LinearColor;
                if (Supersample == 2)
                {
                    var SrcX = X * 2;
                    var SrcY = TopY * 2;
                    LinearColor = (
                        ColorBuffer[SrcY * RenderSize + SrcX] +
                        ColorBuffer[SrcY * RenderSize + SrcX + 1] +
                        ColorBuffer[(SrcY + 1) * RenderSize + SrcX] +
                        ColorBuffer[(SrcY + 1) * RenderSize + SrcX + 1]) * 0.25f;
                }
                else
                {
                    LinearColor = ColorBuffer[TopY * RenderSize + X];
                }

                var Srgb = ToneMapAcesToSrgb(LinearColor);
                var Dest = RowOffset + (X * 4);
                Pixels[Dest] = ClampByte(Srgb.Z * 255.0f);
                Pixels[Dest + 1] = ClampByte(Srgb.Y * 255.0f);
                Pixels[Dest + 2] = ClampByte(Srgb.X * 255.0f);
                Pixels[Dest + 3] = 255;
            }
        }

        return EncodeBottomUpBgraPng(Pixels, ClampedSize, ClampedSize);
    }

    private static ThumbnailCamera BuildFramedHeroCamera(Vector3 Center, float Radius)
    {
        const float FovDegrees = 36.0f;
        var FovRadians = FovDegrees * MathF.PI / 180.0f;
        var Distance = (Radius / MathF.Sin(FovRadians * 0.5f)) * 1.12f;
        var Azimuth = 38.0f * MathF.PI / 180.0f;
        var Elevation = 22.0f * MathF.PI / 180.0f;
        var CosElev = MathF.Cos(Elevation);
        var Offset = new Vector3(
            MathF.Sin(Azimuth) * CosElev,
            MathF.Sin(Elevation),
            MathF.Cos(Azimuth) * CosElev) * Distance;
        var Position = Center + Offset;
        var NearPlane = MathF.Max(0.01f, Distance * 0.01f);
        var FarPlane = MathF.Max(100.0f, Distance * 8.0f);
        var View = Matrix4x4.CreateLookAt(Position, Center, Vector3.UnitY);
        var Projection = Matrix4x4.CreatePerspectiveFieldOfView(FovRadians, 1.0f, NearPlane, FarPlane);
        return new ThumbnailCamera(Position, View * Projection);
    }

    private static bool RasterizeInstance(
        MeshRenderInstance Instance,
        Matrix4x4 ViewProjection,
        Vector3 CameraPosition,
        int RenderSize,
        Vector3[] ColorBuffer,
        float[] DepthBuffer)
    {
        var Positions = Instance.WorldPositions;
        var Normals = Instance.WorldNormals;
        var Uvs = Instance.Uvs;
        var Indices = Instance.Indices;
        var Material = Instance.Material;
        var HasUvs = Uvs is not null && Uvs.Length == Positions.Length;
        var WroteAny = false;

        var ClipCoords = new Vector4[Positions.Length];
        var ScreenCoords = new Vector3[Positions.Length];
        var InvW = new float[Positions.Length];
        var ValidVertex = new bool[Positions.Length];

        for (var Index = 0; Index < Positions.Length; Index++)
        {
            var Clip = Vector4.Transform(new Vector4(Positions[Index], 1.0f), ViewProjection);
            ClipCoords[Index] = Clip;
            if (Clip.W > 0.001f && float.IsFinite(Clip.X) && float.IsFinite(Clip.Y) &&
                float.IsFinite(Clip.Z) && float.IsFinite(Clip.W))
            {
                var RecipW = 1.0f / Clip.W;
                InvW[Index] = RecipW;
                ScreenCoords[Index] = new Vector3(
                    (Clip.X * RecipW + 1.0f) * 0.5f * RenderSize,
                    (1.0f - Clip.Y * RecipW) * 0.5f * RenderSize,
                    Clip.Z * RecipW);
                ValidVertex[Index] = true;
            }
        }

        for (var Tri = 0; Tri + 2 < Indices.Length; Tri += 3)
        {
            var I0 = Indices[Tri];
            var I1 = Indices[Tri + 1];
            var I2 = Indices[Tri + 2];
            if ((uint)I0 >= (uint)Positions.Length ||
                (uint)I1 >= (uint)Positions.Length ||
                (uint)I2 >= (uint)Positions.Length)
            {
                continue;
            }
            if (!ValidVertex[I0] || !ValidVertex[I1] || !ValidVertex[I2])
            {
                continue;
            }

            var S0 = ScreenCoords[I0];
            var S1 = ScreenCoords[I1];
            var S2 = ScreenCoords[I2];

            var Area = EdgeFunction(S0.X, S0.Y, S1.X, S1.Y, S2.X, S2.Y);
            if (MathF.Abs(Area) < 1e-4f)
            {
                continue;
            }

            var FlipWinding = Area < 0.0f;
            if (FlipWinding)
            {
                (I1, I2) = (I2, I1);
                (S1, S2) = (S2, S1);
                Area = -Area;
            }

            var MinX = Math.Clamp((int)MathF.Floor(MathF.Min(S0.X, MathF.Min(S1.X, S2.X))), 0, RenderSize - 1);
            var MaxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(S0.X, MathF.Max(S1.X, S2.X))), 0, RenderSize - 1);
            var MinY = Math.Clamp((int)MathF.Floor(MathF.Min(S0.Y, MathF.Min(S1.Y, S2.Y))), 0, RenderSize - 1);
            var MaxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(S0.Y, MathF.Max(S1.Y, S2.Y))), 0, RenderSize - 1);
            if (MinX > MaxX || MinY > MaxY)
            {
                continue;
            }

            var InvArea = 1.0f / Area;
            var P0 = Positions[I0];
            var P1 = Positions[I1];
            var P2 = Positions[I2];
            var N0 = Normals[I0];
            var N1 = Normals[I1];
            var N2 = Normals[I2];
            var W0Inv = InvW[I0];
            var W1Inv = InvW[I1];
            var W2Inv = InvW[I2];
            var Uv0 = HasUvs ? Uvs![I0] : Vector2.Zero;
            var Uv1 = HasUvs ? Uvs![I1] : Vector2.Zero;
            var Uv2 = HasUvs ? Uvs![I2] : Vector2.Zero;

            for (var Py = MinY; Py <= MaxY; Py++)
            {
                var SampleY = Py + 0.5f;
                var RowOffset = Py * RenderSize;
                for (var Px = MinX; Px <= MaxX; Px++)
                {
                    var SampleX = Px + 0.5f;
                    var B0 = EdgeFunction(S1.X, S1.Y, S2.X, S2.Y, SampleX, SampleY) * InvArea;
                    if (B0 < 0.0f)
                    {
                        continue;
                    }
                    var B1 = EdgeFunction(S2.X, S2.Y, S0.X, S0.Y, SampleX, SampleY) * InvArea;
                    if (B1 < 0.0f)
                    {
                        continue;
                    }
                    var B2 = 1.0f - B0 - B1;
                    if (B2 < 0.0f)
                    {
                        continue;
                    }

                    var Depth = (B0 * S0.Z) + (B1 * S1.Z) + (B2 * S2.Z);
                    if (Depth < 0.0f || Depth > 1.0f)
                    {
                        continue;
                    }

                    var PixelIdx = RowOffset + Px;
                    if (Depth >= DepthBuffer[PixelIdx])
                    {
                        continue;
                    }

                    var PerspDenom = (B0 * W0Inv) + (B1 * W1Inv) + (B2 * W2Inv);
                    if (PerspDenom <= 1e-8f)
                    {
                        continue;
                    }
                    var RecipPersp = 1.0f / PerspDenom;
                    var Pw0 = B0 * W0Inv * RecipPersp;
                    var Pw1 = B1 * W1Inv * RecipPersp;
                    var Pw2 = B2 * W2Inv * RecipPersp;

                    var WorldPos = (P0 * Pw0) + (P1 * Pw1) + (P2 * Pw2);
                    var Normal = (N0 * Pw0) + (N1 * Pw1) + (N2 * Pw2);
                    if (Normal.LengthSquared() < 1e-8f)
                    {
                        Normal = Vector3.UnitY;
                    }
                    else
                    {
                        Normal = Vector3.Normalize(Normal);
                    }

                    var ViewDir = CameraPosition - WorldPos;
                    if (ViewDir.LengthSquared() < 1e-8f)
                    {
                        ViewDir = Vector3.UnitZ;
                    }
                    else
                    {
                        ViewDir = Vector3.Normalize(ViewDir);
                    }

                    if (Vector3.Dot(Normal, ViewDir) < 0.0f)
                    {
                        Normal = -Normal;
                    }

                    var Albedo = Material.BaseColorLinear;
                    var Alpha = Material.Alpha;
                    if (Material.AlbedoImage is not null)
                    {
                        var SampleUv = HasUvs
                            ? (Uv0 * Pw0) + (Uv1 * Pw1) + (Uv2 * Pw2)
                            : FallbackBoxUv(WorldPos, Normal);
                        var Tex = SampleImageBilinearLinear(Material.AlbedoImage, SampleUv.X, SampleUv.Y);
                        Albedo *= new Vector3(Tex.X, Tex.Y, Tex.Z);
                        Alpha *= Tex.W;
                    }

                    var Lit = EvaluateStudioPbr(
                        Normal,
                        ViewDir,
                        Albedo,
                        Material.Metallic,
                        Material.Roughness,
                        Material.EmissiveLinear);

                    if (Material.BlendMode == MaterialBlendMode.AlphaBlend && Alpha < 0.995f)
                    {
                        ColorBuffer[PixelIdx] = Vector3.Lerp(ColorBuffer[PixelIdx], Lit, Math.Clamp(Alpha, 0.0f, 1.0f));
                    }
                    else if (Material.BlendMode == MaterialBlendMode.Additive)
                    {
                        ColorBuffer[PixelIdx] += Lit * Math.Clamp(Alpha, 0.0f, 1.0f);
                    }
                    else
                    {
                        DepthBuffer[PixelIdx] = Depth;
                        ColorBuffer[PixelIdx] = Lit;
                    }
                    WroteAny = true;
                }
            }
        }

        return WroteAny;
    }

    private static Vector3 ShadeMaterialSpherePoint(
        Vector3 GeomNormal,
        Vector3 ViewDir,
        ResolvedMaterialData Material,
        Vector3 BackdropLinear)
    {
        var U = 0.5f + MathF.Atan2(GeomNormal.X, GeomNormal.Z) / (2.0f * MathF.PI);
        var V = 0.5f - MathF.Asin(Math.Clamp(GeomNormal.Y, -1.0f, 1.0f)) / MathF.PI;
        var TiledU = U * 2.0f;
        var TiledV = V * 1.0f;

        var Albedo = Material.BaseColorLinear;
        var Alpha = Material.Alpha;
        if (Material.AlbedoImage is not null)
        {
            var Tex = SampleImageBilinearLinear(Material.AlbedoImage, TiledU, TiledV);
            Albedo *= new Vector3(Tex.X, Tex.Y, Tex.Z);
            Alpha *= Tex.W;
        }

        var Metallic = Material.Metallic;
        var Roughness = Material.Roughness;
        if (Material.MetallicRoughnessImage is not null)
        {
            var Mr = SampleImageBilinearRaw(Material.MetallicRoughnessImage, TiledU, TiledV);
            Roughness = Math.Clamp(Roughness * Mr.Y, 0.04f, 1.0f);
            Metallic = Math.Clamp(Metallic * Mr.Z, 0.0f, 1.0f);
        }

        var ShadingNormal = GeomNormal;
        if (Material.NormalImage is not null)
        {
            var MapSample = SampleImageBilinearRaw(Material.NormalImage, TiledU, TiledV);
            var TangentNormal = new Vector3(
                (MapSample.X * 2.0f - 1.0f) * Material.NormalScale,
                (MapSample.Y * 2.0f - 1.0f) * Material.NormalScale,
                MapSample.Z * 2.0f - 1.0f);
            if (TangentNormal.LengthSquared() > 1e-6f)
            {
                TangentNormal = Vector3.Normalize(TangentNormal);
                var UpRef = MathF.Abs(GeomNormal.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitZ;
                var Tangent = Vector3.Normalize(Vector3.Cross(UpRef, GeomNormal));
                var Bitangent = Vector3.Cross(GeomNormal, Tangent);
                ShadingNormal = Vector3.Normalize(
                    Tangent * TangentNormal.X +
                    Bitangent * TangentNormal.Y +
                    GeomNormal * TangentNormal.Z);
            }
        }

        var Lit = EvaluateStudioPbr(
            ShadingNormal,
            ViewDir,
            Albedo,
            Metallic,
            Roughness,
            Material.EmissiveLinear);

        if (Material.BlendMode == MaterialBlendMode.AlphaBlend)
        {
            var FresnelAlpha = Math.Clamp(Alpha + MathF.Pow(1.0f - MathF.Max(0.0f, Vector3.Dot(ShadingNormal, ViewDir)), 4.0f) * 0.35f, 0.0f, 1.0f);
            return Vector3.Lerp(BackdropLinear, Lit, FresnelAlpha);
        }
        if (Material.BlendMode == MaterialBlendMode.Additive)
        {
            return BackdropLinear + (Lit * Math.Clamp(Alpha, 0.0f, 1.0f));
        }
        return Lit;
    }

    private static Vector3 EvaluateStudioPbr(
        Vector3 Normal,
        Vector3 ViewDir,
        Vector3 AlbedoLinear,
        float Metallic,
        float Roughness,
        Vector3 EmissiveLinear)
    {
        var ClampedMetallic = Math.Clamp(Metallic, 0.0f, 1.0f);
        var ClampedRoughness = Math.Clamp(Roughness, 0.04f, 1.0f);
        var NdotV = MathF.Max(0.001f, Vector3.Dot(Normal, ViewDir));
        var F0 = Vector3.Lerp(new Vector3(0.04f), AlbedoLinear, ClampedMetallic);

        var Direct =
            EvaluateDirectLight(Normal, ViewDir, NdotV, KeyLightDirection, KeyLightRadiance, AlbedoLinear, ClampedMetallic, ClampedRoughness, F0) +
            EvaluateDirectLight(Normal, ViewDir, NdotV, FillLightDirection, FillLightRadiance, AlbedoLinear, ClampedMetallic, ClampedRoughness, F0) +
            EvaluateDirectLight(Normal, ViewDir, NdotV, RimLightDirection, RimLightRadiance, AlbedoLinear, ClampedMetallic, ClampedRoughness, F0);

        var ReflectDir = Vector3.Reflect(-ViewDir, Normal);
        var EnvSpec = SampleStudioEnvironment(ReflectDir, ClampedRoughness);
        var EnvDiff = SampleStudioEnvironment(Normal, 1.0f);

        var FresnelFactor = MathF.Pow(1.0f - NdotV, 5.0f);
        var FresnelRough = F0 + (Vector3.Max(new Vector3(1.0f - ClampedRoughness), F0) - F0) * FresnelFactor;
        var Kd = (Vector3.One - FresnelRough) * (1.0f - ClampedMetallic);
        var SpecEnvScale = 0.85f * (1.0f - ClampedRoughness * 0.55f);

        var Indirect = (Kd * AlbedoLinear * EnvDiff * 0.65f) + (FresnelRough * EnvSpec * SpecEnvScale);
        return Direct + Indirect + EmissiveLinear;
    }

    private static Vector3 EvaluateDirectLight(
        Vector3 Normal,
        Vector3 ViewDir,
        float NdotV,
        Vector3 LightDir,
        Vector3 Radiance,
        Vector3 AlbedoLinear,
        float Metallic,
        float Roughness,
        Vector3 F0)
    {
        var NdotL = Vector3.Dot(Normal, LightDir);
        if (NdotL <= 0.0f)
        {
            return Vector3.Zero;
        }

        var HalfVec = Vector3.Normalize(ViewDir + LightDir);
        var NdotH = MathF.Max(0.0f, Vector3.Dot(Normal, HalfVec));
        var VdotH = MathF.Max(0.0f, Vector3.Dot(ViewDir, HalfVec));

        var Alpha = Roughness * Roughness;
        var Alpha2 = Alpha * Alpha;
        var Denom = (NdotH * NdotH) * (Alpha2 - 1.0f) + 1.0f;
        var D = Alpha2 / MathF.Max(1e-5f, MathF.PI * Denom * Denom);

        var K = ((Roughness + 1.0f) * (Roughness + 1.0f)) * 0.125f;
        var Gv = NdotV / (NdotV * (1.0f - K) + K);
        var Gl = NdotL / (NdotL * (1.0f - K) + K);
        var G = Gv * Gl;

        var Fresnel = F0 + (Vector3.One - F0) * MathF.Pow(1.0f - VdotH, 5.0f);
        var Specular = (D * G / MathF.Max(1e-4f, 4.0f * NdotV * NdotL)) * Fresnel;
        var Kd = (Vector3.One - Fresnel) * (1.0f - Metallic);
        var Diffuse = (Kd * AlbedoLinear) / MathF.PI;

        return (Diffuse + Specular) * Radiance * NdotL;
    }

    private static Vector3 SampleStudioEnvironment(Vector3 Direction, float Roughness)
    {
        var Y = Math.Clamp(Direction.Y, -1.0f, 1.0f);
        var SkyTop = new Vector3(0.42f, 0.56f, 0.78f);
        var Horizon = new Vector3(0.28f, 0.31f, 0.37f);
        var Ground = new Vector3(0.08f, 0.09f, 0.11f);

        Vector3 BaseEnv;
        if (Y >= 0.0f)
        {
            BaseEnv = Vector3.Lerp(Horizon, SkyTop, MathF.Pow(Y, 0.65f));
        }
        else
        {
            BaseEnv = Vector3.Lerp(Horizon, Ground, MathF.Pow(-Y, 0.6f));
        }

        var SoftboxDot = MathF.Max(0.0f, Vector3.Dot(Direction, KeyLightDirection));
        var SoftboxExp = LerpScalar(28.0f, 2.5f, Roughness);
        var Softbox = MathF.Pow(SoftboxDot, SoftboxExp) * LerpScalar(1.6f, 0.25f, Roughness);
        var StripDot = MathF.Max(0.0f, Vector3.Dot(Direction, RimLightDirection));
        var Strip = MathF.Pow(StripDot, LerpScalar(16.0f, 2.0f, Roughness)) * LerpScalar(0.7f, 0.15f, Roughness);

        return BaseEnv + (new Vector3(1.0f, 0.96f, 0.90f) * Softbox) + (new Vector3(0.75f, 0.88f, 1.05f) * Strip);
    }

    private static ResolvedMaterialData TryResolveMaterialById(AssetRegistry? Assets, string? MaterialId)
    {
        if (Assets is not null && !string.IsNullOrWhiteSpace(MaterialId))
        {
            try
            {
                var Description = AssetContent.LoadMaterial(Assets, MaterialId);
                return ResolveMaterial(Description, Assets);
            }
            catch
            {
            }
        }

        return new ResolvedMaterialData
        {
            BaseColorLinear = new Vector3(0.46f, 0.50f, 0.56f),
            Alpha = 1.0f,
            Metallic = 0.05f,
            Roughness = 0.55f,
            NormalScale = 1.0f,
            EmissiveLinear = Vector3.Zero,
            BlendMode = MaterialBlendMode.Opaque,
        };
    }

    private static ResolvedMaterialData ResolveMaterial(MaterialAssetDescription Material, AssetRegistry? Assets)
    {
        var BaseLinear = new Vector3(
            SrgbToLinear(Material.BaseColor.R),
            SrgbToLinear(Material.BaseColor.G),
            SrgbToLinear(Material.BaseColor.B));
        var EmissiveLinear = new Vector3(
            SrgbToLinear(Material.EmissiveColor.R),
            SrgbToLinear(Material.EmissiveColor.G),
            SrgbToLinear(Material.EmissiveColor.B)) * MathF.Max(0.0f, Material.EmissiveIntensity);

        return new ResolvedMaterialData
        {
            BaseColorLinear = BaseLinear,
            Alpha = Math.Clamp(Material.BaseColor.A, 0.0f, 1.0f),
            Metallic = Math.Clamp(Material.Metallic, 0.0f, 1.0f),
            Roughness = Math.Clamp(Material.Roughness, 0.04f, 1.0f),
            NormalScale = Math.Clamp(Material.NormalScale, 0.0f, 4.0f),
            EmissiveLinear = EmissiveLinear,
            BlendMode = Material.BlendMode,
            AlbedoImage = TryDecodeTextureImage(Assets, Material.AlbedoMap),
            NormalImage = TryDecodeTextureImage(Assets, Material.NormalMap),
            MetallicRoughnessImage = TryDecodeTextureImage(Assets, Material.MetallicRoughnessMap),
        };
    }

    private static DecodedImageData? TryDecodeTextureImage(AssetRegistry? Assets, string? TextureAssetId)
    {
        if (Assets is null || string.IsNullOrWhiteSpace(TextureAssetId))
        {
            return null;
        }
        try
        {
            return AssetContent.LoadDecodedTexture(Assets, TextureAssetId).Image;
        }
        catch
        {
            return null;
        }
    }

    private static Vector3[] ToVector3Array(IReadOnlyList<AssetVector3> Source)
    {
        var Result = new Vector3[Source.Count];
        for (var Index = 0; Index < Source.Count; Index++)
        {
            var Item = Source[Index];
            Result[Index] = new Vector3(Item.X, Item.Y, Item.Z);
        }
        return Result;
    }

    private static Vector3[] BuildVertexNormals(
        Vector3[] Positions,
        int[] Indices,
        IReadOnlyList<AssetVector3>? ProvidedNormals)
    {
        var Result = new Vector3[Positions.Length];
        if (ProvidedNormals is not null && ProvidedNormals.Count == Positions.Length)
        {
            for (var Index = 0; Index < Positions.Length; Index++)
            {
                var N = ProvidedNormals[Index];
                var Vec = new Vector3(N.X, N.Y, N.Z);
                Result[Index] = Vec.LengthSquared() > 1e-8f ? Vector3.Normalize(Vec) : Vector3.UnitY;
            }
            return Result;
        }

        for (var Tri = 0; Tri + 2 < Indices.Length; Tri += 3)
        {
            var I0 = Indices[Tri];
            var I1 = Indices[Tri + 1];
            var I2 = Indices[Tri + 2];
            if ((uint)I0 >= (uint)Positions.Length ||
                (uint)I1 >= (uint)Positions.Length ||
                (uint)I2 >= (uint)Positions.Length)
            {
                continue;
            }
            var FaceNormal = Vector3.Cross(Positions[I1] - Positions[I0], Positions[I2] - Positions[I0]);
            Result[I0] += FaceNormal;
            Result[I1] += FaceNormal;
            Result[I2] += FaceNormal;
        }

        for (var Index = 0; Index < Result.Length; Index++)
        {
            if (Result[Index].LengthSquared() > 1e-8f)
            {
                Result[Index] = Vector3.Normalize(Result[Index]);
            }
            else
            {
                Result[Index] = Vector3.UnitY;
            }
        }
        return Result;
    }

    private static Vector2 FallbackBoxUv(Vector3 Position, Vector3 Normal)
    {
        var AbsX = MathF.Abs(Normal.X);
        var AbsY = MathF.Abs(Normal.Y);
        var AbsZ = MathF.Abs(Normal.Z);
        if (AbsY >= AbsX && AbsY >= AbsZ)
        {
            return new Vector2(Position.X + 0.5f, Position.Z + 0.5f);
        }
        if (AbsX >= AbsZ)
        {
            return new Vector2(Position.Z + 0.5f, 0.5f - Position.Y);
        }
        return new Vector2(Position.X + 0.5f, 0.5f - Position.Y);
    }

    private static float EdgeFunction(float Ax, float Ay, float Bx, float By, float Px, float Py)
    {
        return (Px - Ax) * (By - Ay) - (Py - Ay) * (Bx - Ax);
    }

    private static bool ImageHasTransparency(DecodedImageData Image)
    {
        var Pixels = Image.RgbaPixels;
        var Step = Math.Max(1, (Image.Width * Image.Height) / 4096);
        for (var Index = 0; Index < Image.Width * Image.Height; Index += Step)
        {
            if (Pixels[Index * 4 + 3] < 250)
            {
                return true;
            }
        }
        return false;
    }

    private static Vector4 SampleImageBoxOrBilinear(
        DecodedImageData Image,
        int DestX,
        int DestY,
        float ScaleX,
        float ScaleY)
    {
        if (ScaleX <= 1.25f && ScaleY <= 1.25f)
        {
            var U = (DestX + 0.5f) * ScaleX / Image.Width;
            var V = (DestY + 0.5f) * ScaleY / Image.Height;
            var Sample = SampleImageBilinearRaw(Image, U, V, ClampEdge: true);
            return new Vector4(Sample.X * 255.0f, Sample.Y * 255.0f, Sample.Z * 255.0f, Sample.W);
        }

        var MinX = Math.Clamp((int)MathF.Floor(DestX * ScaleX), 0, Image.Width - 1);
        var MaxX = Math.Clamp((int)MathF.Ceiling((DestX + 1) * ScaleX) - 1, MinX, Image.Width - 1);
        var MinY = Math.Clamp((int)MathF.Floor(DestY * ScaleY), 0, Image.Height - 1);
        var MaxY = Math.Clamp((int)MathF.Ceiling((DestY + 1) * ScaleY) - 1, MinY, Image.Height - 1);

        var StepX = Math.Max(1, (MaxX - MinX + 1) / 8);
        var StepY = Math.Max(1, (MaxY - MinY + 1) / 8);

        var SumR = 0.0f;
        var SumG = 0.0f;
        var SumB = 0.0f;
        var SumA = 0.0f;
        var Count = 0;
        var Pixels = Image.RgbaPixels;

        for (var Sy = MinY; Sy <= MaxY; Sy += StepY)
        {
            var RowOffset = Sy * Image.Width * 4;
            for (var Sx = MinX; Sx <= MaxX; Sx += StepX)
            {
                var Offset = RowOffset + (Sx * 4);
                var A = Pixels[Offset + 3] / 255.0f;
                SumR += Pixels[Offset] * A;
                SumG += Pixels[Offset + 1] * A;
                SumB += Pixels[Offset + 2] * A;
                SumA += A;
                Count++;
            }
        }

        if (Count == 0)
        {
            return new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        }

        var AvgA = SumA / Count;
        if (SumA <= 1e-4f)
        {
            return new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        }
        return new Vector4(SumR / SumA, SumG / SumA, SumB / SumA, AvgA);
    }

    private static Vector4 SampleImageBilinearLinear(DecodedImageData Image, float U, float V)
    {
        var Raw = SampleImageBilinearRaw(Image, U, V, ClampEdge: false);
        return new Vector4(
            SrgbToLinear(Raw.X),
            SrgbToLinear(Raw.Y),
            SrgbToLinear(Raw.Z),
            Raw.W);
    }

    private static Vector4 SampleImageBilinearRaw(
        DecodedImageData Image,
        float U,
        float V,
        bool ClampEdge = false)
    {
        float WrappedU;
        float WrappedV;
        if (ClampEdge)
        {
            WrappedU = Math.Clamp(U, 0.0f, 1.0f);
            WrappedV = Math.Clamp(V, 0.0f, 1.0f);
        }
        else
        {
            WrappedU = U - MathF.Floor(U);
            WrappedV = V - MathF.Floor(V);
        }

        var Fx = WrappedU * Image.Width - 0.5f;
        var Fy = WrappedV * Image.Height - 0.5f;
        var X0 = (int)MathF.Floor(Fx);
        var Y0 = (int)MathF.Floor(Fy);
        var Tx = Fx - X0;
        var Ty = Fy - Y0;

        var X1 = X0 + 1;
        var Y1 = Y0 + 1;
        if (ClampEdge)
        {
            X0 = Math.Clamp(X0, 0, Image.Width - 1);
            X1 = Math.Clamp(X1, 0, Image.Width - 1);
            Y0 = Math.Clamp(Y0, 0, Image.Height - 1);
            Y1 = Math.Clamp(Y1, 0, Image.Height - 1);
        }
        else
        {
            X0 = WrapIndex(X0, Image.Width);
            X1 = WrapIndex(X1, Image.Width);
            Y0 = WrapIndex(Y0, Image.Height);
            Y1 = WrapIndex(Y1, Image.Height);
        }

        var C00 = ReadPixelNormalized(Image, X0, Y0);
        var C10 = ReadPixelNormalized(Image, X1, Y0);
        var C01 = ReadPixelNormalized(Image, X0, Y1);
        var C11 = ReadPixelNormalized(Image, X1, Y1);

        var Top = Vector4.Lerp(C00, C10, Tx);
        var Bottom = Vector4.Lerp(C01, C11, Tx);
        return Vector4.Lerp(Top, Bottom, Ty);
    }

    private static int WrapIndex(int Value, int Modulo)
    {
        var Mod = Value % Modulo;
        return Mod < 0 ? Mod + Modulo : Mod;
    }

    private static Vector4 ReadPixelNormalized(DecodedImageData Image, int X, int Y)
    {
        var Offset = (Y * Image.Width + X) * 4;
        var Pixels = Image.RgbaPixels;
        return new Vector4(
            Pixels[Offset] / 255.0f,
            Pixels[Offset + 1] / 255.0f,
            Pixels[Offset + 2] / 255.0f,
            Pixels[Offset + 3] / 255.0f);
    }

    private static Vector3 SampleMaterialBackdropLinear(int X, int Y, int Size, bool ShowChecker)
    {
        if (ShowChecker)
        {
            var Checker = CheckerColor(X, Y);
            return new Vector3(
                SrgbToLinear(Checker.R / 255.0f),
                SrgbToLinear(Checker.G / 255.0f),
                SrgbToLinear(Checker.B / 255.0f));
        }
        return SampleStudioBackdropLinear(X, Y, Size);
    }

    private static Vector3 SampleStudioBackdropLinear(int X, int Y, int Size)
    {
        var Nx = ((X + 0.5f) / Size) * 2.0f - 1.0f;
        var Ny = ((Y + 0.5f) / Size) * 2.0f - 1.0f;
        var Dist = MathF.Min(1.25f, MathF.Sqrt(Nx * Nx + Ny * Ny));
        var Vignette = Math.Clamp(1.0f - (Dist * 0.62f), 0.0f, 1.0f);
        var TopGrad = Math.Clamp(1.0f - ((Y + 0.5f) / Size), 0.0f, 1.0f);

        var EdgeColor = new Vector3(0.015f, 0.019f, 0.027f);
        var CenterColor = new Vector3(0.044f, 0.056f, 0.076f);
        var BaseColor = Vector3.Lerp(EdgeColor, CenterColor, Vignette);
        return BaseColor + new Vector3(0.008f, 0.011f, 0.016f) * TopGrad;
    }

    private static (byte R, byte G, byte B) CheckerColor(int X, int Y)
    {
        var Light = (((X / 10) + (Y / 10)) & 1) == 0;
        return Light ? ((byte)54, (byte)61, (byte)73) : ((byte)36, (byte)41, (byte)50);
    }

    private static (byte R, byte G, byte B) BackdropColor(int X, int Y, int Size)
    {
        var Linear = SampleStudioBackdropLinear(X, Y, Size);
        return (
            ClampByte(LinearToSrgb(Linear.X) * 255.0f),
            ClampByte(LinearToSrgb(Linear.Y) * 255.0f),
            ClampByte(LinearToSrgb(Linear.Z) * 255.0f));
    }

    private static Vector3 ToneMapAcesToSrgb(Vector3 Linear)
    {
        var R = AcesChannel(Linear.X);
        var G = AcesChannel(Linear.Y);
        var B = AcesChannel(Linear.Z);
        return new Vector3(LinearToSrgb(R), LinearToSrgb(G), LinearToSrgb(B));
    }

    private static float LerpScalar(float A, float B, float T)
    {
        return A + (B - A) * T;
    }

    private static float AcesChannel(float X)
    {
        var Clamped = MathF.Max(0.0f, X);
        var Numerator = Clamped * (2.51f * Clamped + 0.03f);
        var Denominator = Clamped * (2.43f * Clamped + 0.59f) + 0.14f;
        return Math.Clamp(Numerator / Denominator, 0.0f, 1.0f);
    }

    private static float SrgbToLinear(float Value)
    {
        var Clamped = Math.Clamp(Value, 0.0f, 1.0f);
        if (Clamped <= 0.04045f)
        {
            return Clamped / 12.92f;
        }
        return MathF.Pow((Clamped + 0.055f) / 1.055f, 2.4f);
    }

    private static float LinearToSrgb(float Value)
    {
        var Clamped = Math.Clamp(Value, 0.0f, 1.0f);
        if (Clamped <= 0.0031308f)
        {
            return Clamped * 12.92f;
        }
        return (1.055f * MathF.Pow(Clamped, 1.0f / 2.4f)) - 0.055f;
    }

    private static byte ClampByte(float Value)
    {
        if (!float.IsFinite(Value) || Value <= 0.0f)
        {
            return 0;
        }
        if (Value >= 255.0f)
        {
            return 255;
        }
        return (byte)MathF.Round(Value);
    }

    private static byte[] EncodeBottomUpBgraPng(byte[] BgraPixels, int Width, int Height)
    {
        return UiPngEncoder.Encode(new NativeUiFrame(
            checked((uint)Width),
            checked((uint)Height),
            BgraPixels));
    }
}
