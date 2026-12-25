using SharpEngine.Rendering;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Animation;
using SharpEngine.Components;
using SharpEngine.Particles;
using SharpEngine.UI;

namespace SharpEngine.World;

public sealed record WorldViewportFrame(UiRect Bounds,
    ViewportVertex[] Triangles, ViewportVertex[] Lines,
    int EntityCount, int MeshCount, string CameraId) : ViewportFrame(Bounds, Triangles, Lines);

public static class SceneRenderer
{
    private sealed record MeshGeometry(Vector3[] Positions, int[] Indices,
        Vector4 BaseColor, float Metallic = 0.0f, float Roughness = 0.7f,
        Vector2[]? Uvs = null, DecodedTextureAsset? AlbedoTexture = null,
        string? Error = null,
        MaterialBlendMode BlendMode = MaterialBlendMode.Opaque,
        Vector3[]? Normals = null,
        BoneInfluences[]? Influences = null,
        Vector3 EmissiveColor = default,
        float EmissiveIntensity = 0.0f);
    private readonly record struct TransparentTriangle(
        float DistanceSq,
        int Order,
        ViewportVertex First,
        ViewportVertex Second,
        ViewportVertex Third);
    private enum TriangleClipState
    {
        Outside,
        Inside,
        Intersecting,
    }
    private static readonly ConditionalWeakTable<AssetRegistry,
        ConcurrentDictionary<string, MeshGeometry>> AssetCaches = new();
    private static readonly Vector3[] CubeVertices =
    {
        new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f),
        new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f),
        new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f),
        new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f),
    };
    private static readonly int[] CubeTriangles =
    {
        0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
        0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
        3, 7, 6, 3, 6, 2, 0, 1, 5, 0, 5, 4,
    };
    private static readonly Vector3[] PlaneVertices =
    {
        new(-0.5f, 0, -0.5f), new(-0.5f, 0, 0.5f),
        new(0.5f, 0, 0.5f), new(0.5f, 0, -0.5f),
    };
    private static readonly int[] PlaneTriangles = { 0, 1, 2, 0, 2, 3 };

    public static WorldViewportFrame BuildFrame(WorldDocument world,
        UiRect bounds, AssetRegistry? assets = null, string? selectedEntityId = null,
        Camera3D? ViewCamera = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        var Triangles = new List<ViewportVertex>();
        var Lines = new List<ViewportVertex>();
        var Diagnostics = new List<string>();
        var Camera = world.ActiveCamera;
        if ((Camera is null && ViewCamera is null) || bounds.Width <= 0 || bounds.Height <= 0 ||
            !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height))
            return new WorldViewportFrame(bounds, [], [], world.Entities.Count,
                world.MeshCount, Camera?.Id ?? string.Empty);

        var ViewProjection = ViewCamera?.ViewProjection(bounds.Width / bounds.Height) ??
            CameraMatrix(world, Camera!, bounds.Width / bounds.Height);
        Vector3 CameraPosition;
        Vector3 CameraRight;
        Vector3 CameraUp;
        if (ViewCamera is not null)
        {
            CameraPosition = ViewCamera.Position;
            CameraRight = ViewCamera.Right;
            CameraUp = ViewCamera.Up;
        }
        else
        {
            var CamWorld = world.WorldMatrix(Camera!);
            CameraPosition = new Vector3(CamWorld.M41, CamWorld.M42, CamWorld.M43);
            CameraRight = WorldDirection(world, Camera!, Vector3.UnitX);
            CameraUp = WorldDirection(world, Camera!, Vector3.UnitY);
        }
        var Lights = world.Entities.SelectMany(Entity => Entity.RenderViews("engine.directional-light"))
            .Where(Entity => Entity.HasEnabledComponent("engine.directional-light") && Entity.Intensity > 0)
            .Select(Light =>
            {
                return (Direction: WorldDirection(world, Light, -Vector3.UnitZ),
                    Radiance: Light.LinearColor("engine.directional-light") *
                        Light.Intensity);
            })
            .ToArray();
        var PointLights = world.Entities.SelectMany(Entity => Entity.RenderViews("engine.point-light"))
            .Where(Entity => Entity.HasEnabledComponent("engine.point-light") && Entity.Intensity > 0)
            .Select(Light =>
            {
                var LightWorld = world.WorldMatrix(Light);
                var State = ComponentState(Light, "engine.point-light");
                var Range = State?["Range"]?.GetValue<float>() ?? 10.0f;
                return new GpuPointLight(
                    new Vector3(LightWorld.M41, LightWorld.M42, LightWorld.M43),
                    Range,
                    Light.LinearColor("engine.point-light") * Light.Intensity);
            })
            .Where(Light => Light.Range > 0.0f)
            .ToArray();
        var SpotLights = world.Entities.SelectMany(Entity => Entity.RenderViews("engine.spot-light"))
            .Where(Entity => Entity.HasEnabledComponent("engine.spot-light") && Entity.Intensity > 0)
            .Select(Light =>
            {
                var LightWorld = world.WorldMatrix(Light);
                var State = ComponentState(Light, "engine.spot-light");
                var Range = State?["Range"]?.GetValue<float>() ?? 15.0f;
                var InnerAngle = State?["InnerConeAngle"]?.GetValue<float>() ?? 20.0f;
                var OuterAngle = State?["OuterConeAngle"]?.GetValue<float>() ?? 35.0f;
                return new GpuSpotLight(
                    new Vector3(LightWorld.M41, LightWorld.M42, LightWorld.M43),
                    Range,
                    WorldDirection(world, Light, -Vector3.UnitZ),
                    MathF.Cos(InnerAngle * MathF.PI / 180.0f),
                    Light.LinearColor("engine.spot-light") * Light.Intensity,
                    MathF.Cos(OuterAngle * MathF.PI / 180.0f));
            })
            .Where(Light => Light.Range > 0.0f)
            .ToArray();
        var SkyRadiance = ResolveSkyRadiance(world);
        var Environment = GpuSceneBuilder.ResolveEnvironmentSettings(world);
        var PostProcess = GpuSceneBuilder.ResolvePostProcessSettings(world);
        if (Environment.RenderSkyDome)
        {
            AppendSkyDomeStrips(Triangles, bounds, ViewProjection, CameraPosition, Environment, PostProcess);
        }
        var TransparentTriangles = new List<TransparentTriangle>();
        var TransparentOrder = 0;
        Span<Vector4> ClippedPolygon = stackalloc Vector4[12];
        Span<Vector4> ClipScratch = stackalloc Vector4[12];
        Span<Vector4> ClippedColors = stackalloc Vector4[12];
        Span<Vector4> ClipColorScratch = stackalloc Vector4[12];

        foreach (var (Entity, ComponentType) in Renderables(world))
        {
            var ComponentId = Entity.Record.Components.First(Component => Component.TypeId == ComponentType).ComponentId;
            var SkeletonState = world.RenderStates.GetValueOrDefault(ComponentId) as SkeletonFrameState;
            if (SkeletonState is not null && SkeletonState.Code != "SKELETON_READY")
            {
                Diagnostics.Add($"{Entity.Id}: {SkeletonState.Code}: {SkeletonState.Message}");
            }
            var Geometry = ResolveGeometry(Entity, ComponentType, assets);
            if (Geometry.Error is not null)
            {
                Diagnostics.Add($"{Entity.Id}: {Geometry.Error}");
                continue;
            }
            var Vertices = PreparedPositions(world, Geometry, Entity, ComponentType);
            var Indices = Geometry.Indices;
            var Model = world.WorldMatrix(Entity);
            var ModelViewProjection = Model * ViewProjection;
            var WorldPositions = new Vector3[Vertices.Count];
            var ClipPositions = new Vector4[Vertices.Count];
            for (var Index = 0; Index < Vertices.Count; Index++)
            {
                var Position = Vertices[Index];
                WorldPositions[Index] = Vector3.Transform(Position, Model);
                ClipPositions[Index] = Vector4.Transform(new Vector4(Position, 1),
                    ModelViewProjection);
            }
            var HasAuthoredNormals = Geometry.Normals is not null && Geometry.Normals.Length == Vertices.Count;
            Vector3[]? WorldNormals = null;
            if (HasAuthoredNormals)
            {
                WorldNormals = PrepareWorldNormals(
                    Geometry,
                    Vertices.Count,
                    Model,
                    ComponentType,
                    Entity,
                    SkeletonState);
            }
            Triangles.EnsureCapacity(Triangles.Count + Indices.Length);
            var SurfaceColor = new Vector3(Entity.Color.R / 255f * Geometry.BaseColor.X,
                Entity.Color.G / 255f * Geometry.BaseColor.Y,
                Entity.Color.B / 255f * Geometry.BaseColor.Z);
            var Metallic = Math.Clamp(Geometry.Metallic, 0.0f, 1.0f);
            var Roughness = Math.Clamp(Geometry.Roughness, 0.04f, 1.0f);
            var HasUvs = Geometry.Uvs is not null && Geometry.Uvs.Length == Vertices.Count;
            for (var Index = 0; Index < Indices.Length; Index += 3)
            {
                var FirstIndex = Indices[Index];
                var SecondIndex = Indices[Index + 1];
                var ThirdIndex = Indices[Index + 2];
                var WorldFirst = WorldPositions[FirstIndex];
                var WorldSecond = WorldPositions[SecondIndex];
                var WorldThird = WorldPositions[ThirdIndex];
                var FaceNormal = Vector3.Normalize(Vector3.Cross(WorldSecond - WorldFirst,
                    WorldThird - WorldFirst));
                if (!IsFinite(FaceNormal))
                {
                    continue;
                }

                var WorldCentroid = (WorldFirst + WorldSecond + WorldThird) / 3.0f;
                Vector4 Color0;
                Vector4 Color1;
                Vector4 Color2;
                if (HasAuthoredNormals && WorldNormals is not null)
                {
                    var Normal0 = ResolveCornerNormal(WorldNormals[FirstIndex], FaceNormal);
                    var Normal1 = ResolveCornerNormal(WorldNormals[SecondIndex], FaceNormal);
                    var Normal2 = ResolveCornerNormal(WorldNormals[ThirdIndex], FaceNormal);
                    var Albedo0 = ResolveCornerAlbedo(
                        Geometry, SurfaceColor, HasUvs, Vertices, FirstIndex, SecondIndex, ThirdIndex, FirstIndex);
                    var Albedo1 = ResolveCornerAlbedo(
                        Geometry, SurfaceColor, HasUvs, Vertices, FirstIndex, SecondIndex, ThirdIndex, SecondIndex);
                    var Albedo2 = ResolveCornerAlbedo(
                        Geometry, SurfaceColor, HasUvs, Vertices, FirstIndex, SecondIndex, ThirdIndex, ThirdIndex);
                    Color0 = EvaluateSurfaceColor(
                        WorldFirst, Normal0, Albedo0, CameraPosition, Metallic, Roughness,
                        SkyRadiance, Lights, PointLights, SpotLights, Environment, PostProcess,
                        Geometry.BlendMode, Geometry.BaseColor.W,
                        Geometry.EmissiveColor, Geometry.EmissiveIntensity);
                    Color1 = EvaluateSurfaceColor(
                        WorldSecond, Normal1, Albedo1, CameraPosition, Metallic, Roughness,
                        SkyRadiance, Lights, PointLights, SpotLights, Environment, PostProcess,
                        Geometry.BlendMode, Geometry.BaseColor.W,
                        Geometry.EmissiveColor, Geometry.EmissiveIntensity);
                    Color2 = EvaluateSurfaceColor(
                        WorldThird, Normal2, Albedo2, CameraPosition, Metallic, Roughness,
                        SkyRadiance, Lights, PointLights, SpotLights, Environment, PostProcess,
                        Geometry.BlendMode, Geometry.BaseColor.W,
                        Geometry.EmissiveColor, Geometry.EmissiveIntensity);
                }
                else
                {
                    var Albedo = SurfaceColor;
                    if (Geometry.AlbedoTexture is not null)
                    {
                        Vector2 CentroidUv;
                        if (HasUvs)
                        {
                            CentroidUv = (Geometry.Uvs![FirstIndex] + Geometry.Uvs![SecondIndex] +
                                Geometry.Uvs![ThirdIndex]) / 3.0f;
                        }
                        else
                        {
                            var LocalCentroid = (Vertices[FirstIndex] + Vertices[SecondIndex] + Vertices[ThirdIndex]) / 3.0f;
                            var LocalNormal = Vector3.Normalize(Vector3.Cross(
                                Vertices[SecondIndex] - Vertices[FirstIndex],
                                Vertices[ThirdIndex] - Vertices[FirstIndex]));
                            if (!IsFinite(LocalNormal))
                            {
                                LocalNormal = Vector3.UnitY;
                            }
                            CentroidUv = GpuSceneBuilder.FallbackBoxUv(LocalCentroid, LocalNormal);
                        }
                        var TexSample = SampleTextureSrgb(Geometry.AlbedoTexture, CentroidUv);
                        Albedo = new Vector3(Albedo.X * TexSample.X, Albedo.Y * TexSample.Y, Albedo.Z * TexSample.Z);
                    }
                    var FlatColor = EvaluateSurfaceColor(
                        WorldCentroid, FaceNormal, Albedo, CameraPosition, Metallic, Roughness,
                        SkyRadiance, Lights, PointLights, SpotLights, Environment, PostProcess,
                        Geometry.BlendMode, Geometry.BaseColor.W,
                        Geometry.EmissiveColor, Geometry.EmissiveIntensity);
                    Color0 = FlatColor;
                    Color1 = FlatColor;
                    Color2 = FlatColor;
                }
                var IsTransparent = Geometry.BlendMode != MaterialBlendMode.Opaque || Geometry.BaseColor.W < 0.999f;
                var ClipFirst = ClipPositions[FirstIndex];
                var ClipSecond = ClipPositions[SecondIndex];
                var ClipThird = ClipPositions[ThirdIndex];
                var ClipState = ClassifyTriangle(ClipFirst, ClipSecond, ClipThird);
                if (ClipState == TriangleClipState.Outside)
                {
                    continue;
                }
                if (ClipState == TriangleClipState.Inside)
                {
                    var Vertex0 = ToVertex(ClipFirst, bounds, Color0);
                    var Vertex1 = ToVertex(ClipSecond, bounds, Color1);
                    var Vertex2 = ToVertex(ClipThird, bounds, Color2);
                    if (IsTransparent)
                    {
                        var DistanceSq = Vector3.DistanceSquared(CameraPosition, WorldCentroid);
                        TransparentTriangles.Add(new TransparentTriangle(DistanceSq, TransparentOrder++, Vertex0, Vertex1, Vertex2));
                    }
                    else
                    {
                        Triangles.Add(Vertex0);
                        Triangles.Add(Vertex1);
                        Triangles.Add(Vertex2);
                    }
                    continue;
                }
                var ClippedCount = ClipTriangleColored(
                    ClipFirst, ClipSecond, ClipThird,
                    Color0, Color1, Color2,
                    ClippedPolygon, ClipScratch,
                    ClippedColors, ClipColorScratch);
                var ClippedDistanceSq = IsTransparent ? Vector3.DistanceSquared(CameraPosition, WorldCentroid) : 0.0f;
                for (var Fan = 1; Fan + 1 < ClippedCount; Fan++)
                {
                    var Vertex0 = ToVertex(ClippedPolygon[0], bounds, ClippedColors[0]);
                    var Vertex1 = ToVertex(ClippedPolygon[Fan], bounds, ClippedColors[Fan]);
                    var Vertex2 = ToVertex(ClippedPolygon[Fan + 1], bounds, ClippedColors[Fan + 1]);
                    if (IsTransparent)
                    {
                        TransparentTriangles.Add(new TransparentTriangle(ClippedDistanceSq, TransparentOrder++, Vertex0, Vertex1, Vertex2));
                    }
                    else
                    {
                        Triangles.Add(Vertex0);
                        Triangles.Add(Vertex1);
                        Triangles.Add(Vertex2);
                    }
                }
            }

            if (string.Equals(Entity.Id, selectedEntityId,
                StringComparison.OrdinalIgnoreCase))
            {
                for (var Index = 0; Index < Indices.Length; Index += 3)
                    for (var Edge = 0; Edge < 3; Edge++)
                        AddLine(Lines, Vertices[Indices[Index + Edge]],
                            Vertices[Indices[Index + (Edge + 1) % 3]], ModelViewProjection,
                            bounds, new Vector4(1, 0.68f, 0.18f, 1));
            }
        }

        AppendParticleBillboards(
            world,
            bounds,
            ViewProjection,
            CameraPosition,
            CameraRight,
            CameraUp,
            Environment,
            PostProcess,
            TransparentTriangles,
            ref TransparentOrder,
            ClippedPolygon,
            ClipScratch);

        if (TransparentTriangles.Count > 0)
        {
            TransparentTriangles.Sort((Left, Right) =>
            {
                var DistanceComparison = Right.DistanceSq.CompareTo(Left.DistanceSq);
                if (DistanceComparison != 0)
                {
                    return DistanceComparison;
                }
                return Left.Order.CompareTo(Right.Order);
            });
            Triangles.EnsureCapacity(Triangles.Count + TransparentTriangles.Count * 3);
            for (var Index = 0; Index < TransparentTriangles.Count; Index++)
            {
                var Triangle = TransparentTriangles[Index];
                Triangles.Add(Triangle.First);
                Triangles.Add(Triangle.Second);
                Triangles.Add(Triangle.Third);
            }
        }

        return new WorldViewportFrame(bounds, Triangles.ToArray(), Lines.ToArray(),
            world.Entities.Count, world.MeshCount, ViewCamera is null ? Camera!.Id : "viewport-observer")
        { Diagnostics = Diagnostics.AsReadOnly() };
    }

    private static void AppendSkyDomeStrips(
        List<ViewportVertex> Triangles,
        UiRect Bounds,
        Matrix4x4 ViewProjection,
        Vector3 CameraPosition,
        GpuEnvironmentSettings Environment,
        GpuPostProcessSettings PostProcess)
    {
        const int StripCount = 24;
        const float FarDepth = 0.9999f;
        var Invertible = Matrix4x4.Invert(ViewProjection, out var InverseViewProjection);
        var ZenithLinear = ToLinear(Environment.SkyZenithColor);
        var HorizonLinear = ToLinear(Environment.SkyHorizonColor);
        var GroundLinear = ToLinear(Environment.SkyGroundColor);
        var FogLinear = ToLinear(Environment.FogColor);
        var RowColors = new Vector3[StripCount + 1];
        for (var Row = 0; Row <= StripCount; Row++)
        {
            var V = Row / (float)StripCount;
            var NdcY = 1.0f - 2.0f * V;
            Vector3 RayDir;
            if (Invertible)
            {
                var WorldPoint4 = Vector4.Transform(new Vector4(0.0f, NdcY, 1.0f, 1.0f), InverseViewProjection);
                if (IsFinite(WorldPoint4) && MathF.Abs(WorldPoint4.W) > 1e-6f)
                {
                    var WorldPoint = new Vector3(WorldPoint4.X, WorldPoint4.Y, WorldPoint4.Z) / WorldPoint4.W;
                    var Candidate = Vector3.Normalize(WorldPoint - CameraPosition);
                    RayDir = IsFinite(Candidate) ? Candidate : Vector3.Normalize(new Vector3(0.0f, NdcY, -1.0f));
                }
                else
                {
                    RayDir = Vector3.Normalize(new Vector3(0.0f, NdcY, -1.0f));
                }
            }
            else
            {
                RayDir = Vector3.Normalize(new Vector3(0.0f, NdcY, -1.0f));
            }

            var SkyLinear = SampleSkyEnvironment(RayDir, ZenithLinear, HorizonLinear, GroundLinear);
            if (Environment.FogEnabled && Environment.FogDensity > 0.0f)
            {
                var HorizonBand = MathF.Pow(1.0f - Math.Clamp(MathF.Abs(RayDir.Y), 0.0f, 1.0f), 4.0f);
                var HazeAmount = Math.Clamp(1.0f - MathF.Exp(-Environment.FogDensity * 25.0f), 0.0f, 0.85f) * HorizonBand;
                SkyLinear = Vector3.Lerp(SkyLinear, FogLinear, HazeAmount);
            }
            RowColors[Row] = ApplyPostProcessToneMap(SkyLinear, PostProcess);
        }

        Triangles.EnsureCapacity(Triangles.Count + StripCount * 6);
        for (var Row = 0; Row < StripCount; Row++)
        {
            var TopY = (Row / (float)StripCount) * Bounds.Height;
            var BottomY = ((Row + 1) / (float)StripCount) * Bounds.Height;
            var TopColor = RowColors[Row];
            var BottomColor = RowColors[Row + 1];
            var TopLeft = new ViewportVertex(0.0f, TopY, FarDepth, TopColor.X, TopColor.Y, TopColor.Z, 1.0f);
            var BottomLeft = new ViewportVertex(0.0f, BottomY, FarDepth, BottomColor.X, BottomColor.Y, BottomColor.Z, 1.0f);
            var BottomRight = new ViewportVertex(Bounds.Width, BottomY, FarDepth, BottomColor.X, BottomColor.Y, BottomColor.Z, 1.0f);
            var TopRight = new ViewportVertex(Bounds.Width, TopY, FarDepth, TopColor.X, TopColor.Y, TopColor.Z, 1.0f);
            Triangles.Add(TopLeft);
            Triangles.Add(BottomLeft);
            Triangles.Add(BottomRight);
            Triangles.Add(TopLeft);
            Triangles.Add(BottomRight);
            Triangles.Add(TopRight);
        }
    }

    private static void AppendParticleBillboards(
        WorldDocument World,
        UiRect Bounds,
        Matrix4x4 ViewProjection,
        Vector3 CameraPosition,
        Vector3 CameraRight,
        Vector3 CameraUp,
        GpuEnvironmentSettings Environment,
        GpuPostProcessSettings PostProcess,
        List<TransparentTriangle> TransparentTriangles,
        ref int TransparentOrder,
        Span<Vector4> ClippedPolygon,
        Span<Vector4> ClipScratch)
    {
        var Right = IsFinite(CameraRight) && CameraRight.LengthSquared() > 1e-8f
            ? Vector3.Normalize(CameraRight)
            : Vector3.UnitX;
        var Up = IsFinite(CameraUp) && CameraUp.LengthSquared() > 1e-8f
            ? Vector3.Normalize(CameraUp)
            : Vector3.UnitY;

        foreach (var Entity in World.Entities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            var ParticleComponents = Entity.Record.Components
                .Where(Component => Component.TypeId == "engine.particle-system" && Component.Enabled)
                .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal);
            foreach (var Component in ParticleComponents)
            {
                var RenderState = World.RenderStates.GetValueOrDefault(Component.ComponentId) as ParticleFrameState;
                if (RenderState is null || RenderState.Particles.Count == 0)
                {
                    continue;
                }
                var IsAdditive = RenderState.BlendMode == ParticleBlendMode.Additive;
                for (var Index = 0; Index < RenderState.Particles.Count; Index++)
                {
                    var Item = RenderState.Particles[Index];
                    if (!IsFinite(Item.Position) || !float.IsFinite(Item.Size) || Item.Size <= 0.0f ||
                        !float.IsFinite(Item.Color.W) || Item.Color.W <= 0.0f)
                    {
                        continue;
                    }
                    var Rgb = ToLinear(new Vector3(Item.Color.X, Item.Color.Y, Item.Color.Z));
                    if (Environment.FogEnabled && Environment.FogDensity > 0.0f)
                    {
                        var FogDist = MathF.Max(Vector3.Distance(Item.Position, CameraPosition) - Environment.FogStart, 0.0f);
                        var FogFactor = Math.Clamp(1.0f - MathF.Exp(-FogDist * Environment.FogDensity), 0.0f, 1.0f);
                        var FogLinear = ToLinear(Environment.FogColor);
                        if (IsAdditive)
                        {
                            Rgb *= 1.0f - FogFactor;
                        }
                        else
                        {
                            Rgb = Vector3.Lerp(Rgb, FogLinear, FogFactor);
                        }
                    }
                    var ToneMapped = ApplyPostProcessToneMap(Rgb, PostProcess);
                    var ParticleColor = new Vector4(
                        ToneMapped.X,
                        ToneMapped.Y,
                        ToneMapped.Z,
                        Math.Clamp(Item.Color.W, 0.0f, 1.0f));
                    var HalfRight = Right * (Item.Size * 0.5f);
                    var HalfUp = Up * (Item.Size * 0.5f);
                    var Clip0 = Vector4.Transform(new Vector4(Item.Position - HalfRight - HalfUp, 1.0f), ViewProjection);
                    var Clip1 = Vector4.Transform(new Vector4(Item.Position + HalfRight - HalfUp, 1.0f), ViewProjection);
                    var Clip2 = Vector4.Transform(new Vector4(Item.Position + HalfRight + HalfUp, 1.0f), ViewProjection);
                    var Clip3 = Vector4.Transform(new Vector4(Item.Position - HalfRight + HalfUp, 1.0f), ViewProjection);
                    var DistanceSq = Vector3.DistanceSquared(CameraPosition, Item.Position);
                    EmitClippedTransparentTriangle(
                        Clip0, Clip1, Clip2,
                        Bounds, ParticleColor, DistanceSq,
                        TransparentTriangles, ref TransparentOrder, ClippedPolygon, ClipScratch);
                    EmitClippedTransparentTriangle(
                        Clip0, Clip2, Clip3,
                        Bounds, ParticleColor, DistanceSq,
                        TransparentTriangles, ref TransparentOrder, ClippedPolygon, ClipScratch);
                }
            }
        }
    }

    private static void EmitClippedTransparentTriangle(
        Vector4 ClipFirst,
        Vector4 ClipSecond,
        Vector4 ClipThird,
        UiRect Bounds,
        Vector4 Color,
        float DistanceSq,
        List<TransparentTriangle> TransparentTriangles,
        ref int TransparentOrder,
        Span<Vector4> ClippedPolygon,
        Span<Vector4> ClipScratch)
    {
        var ClipState = ClassifyTriangle(ClipFirst, ClipSecond, ClipThird);
        if (ClipState == TriangleClipState.Outside)
        {
            return;
        }
        if (ClipState == TriangleClipState.Inside)
        {
            TransparentTriangles.Add(new TransparentTriangle(
                DistanceSq,
                TransparentOrder++,
                ToVertex(ClipFirst, Bounds, Color),
                ToVertex(ClipSecond, Bounds, Color),
                ToVertex(ClipThird, Bounds, Color)));
            return;
        }
        var ClippedCount = ClipTriangle(ClipFirst, ClipSecond, ClipThird, ClippedPolygon, ClipScratch);
        for (var Fan = 1; Fan + 1 < ClippedCount; Fan++)
        {
            TransparentTriangles.Add(new TransparentTriangle(
                DistanceSq,
                TransparentOrder++,
                ToVertex(ClippedPolygon[0], Bounds, Color),
                ToVertex(ClippedPolygon[Fan], Bounds, Color),
                ToVertex(ClippedPolygon[Fan + 1], Bounds, Color)));
        }
    }

    public static bool TryPick(WorldDocument world, UiRect bounds, float x,
        float y, out WorldEntity? entity, AssetRegistry? assets = null)
    {
        entity = null;
        var camera = world.ActiveCamera;
        if (camera is null || bounds.Width <= 0 || bounds.Height <= 0 ||
            x < bounds.X || y < bounds.Y || x > bounds.Right || y > bounds.Bottom)
            return false;
        if (!Matrix4x4.Invert(CameraMatrix(world, camera, bounds.Width / bounds.Height),
            out var inverse)) return false;
        var ndc = new Vector2((x - bounds.X) / bounds.Width * 2 - 1,
            1 - (y - bounds.Y) / bounds.Height * 2);
        var origin4 = Vector4.Transform(new Vector4(ndc, 0, 1), inverse);
        var end4 = Vector4.Transform(new Vector4(ndc, 1, 1), inverse);
        var origin = new Vector3(origin4.X, origin4.Y, origin4.Z) / origin4.W;
        var end = new Vector3(end4.X, end4.Y, end4.Z) / end4.W;
        var direction = Vector3.Normalize(end - origin);
        var nearest = float.MaxValue;
        var farDistance = Vector3.Distance(origin, end);
        foreach (var (candidate, componentType) in Renderables(world))
        {
            var geometry = ResolveGeometry(candidate, componentType, assets);
            if (geometry.Error is not null) continue;
            if (!Matrix4x4.Invert(world.WorldMatrix(candidate), out var modelInverse)) continue;
            var localOrigin = Vector3.Transform(origin, modelInverse);
            var localDirection = Vector3.TransformNormal(direction, modelInverse);
            if (assets is not null && componentType == "engine.static-mesh")
            {
                var AssetId = StateString(ComponentState(candidate, componentType),
                    "Mesh");
                if (AssetId.Length == 0)
                {
                    AssetId = candidate.Asset;
                }
                GpuMeshPayload? Payload = null;
                try
                {
                    Payload = GpuSceneBuilder.ResolvePayload(assets, AssetId,
                        false);
                }
                catch (Exception Exception) when (Exception is IOException or
                    InvalidDataException or KeyNotFoundException or
                    UnauthorizedAccessException)
                {
                }
                if (Payload is not null)
                {
                    if (RayBvh(localOrigin, localDirection, Payload, nearest,
                        farDistance, out var BvhDistance))
                    {
                        nearest = BvhDistance;
                        entity = candidate;
                    }
                    continue;
                }
            }
            var vertices = PreparedPositions(world, geometry, candidate, componentType);
            for (var index = 0; index < geometry.Indices.Length; index += 3)
            {
                if (RayTriangle(localOrigin, localDirection,
                    vertices[geometry.Indices[index]],
                    vertices[geometry.Indices[index + 1]],
                    vertices[geometry.Indices[index + 2]],
                    out var distance) && distance < nearest && distance <= farDistance)
                {
                    nearest = distance;
                    entity = candidate;
                }
            }
        }
        return entity is not null;
    }

    internal static Vector3 ResolveSkyRadiance(WorldDocument World)
    {
        var Radiance = Vector3.Zero;
        foreach (var Light in World.Entities.SelectMany(Entity =>
                     Entity.RenderViews("engine.sky-light")))
        {
            if (!Light.HasEnabledComponent("engine.sky-light") || Light.Intensity <= 0)
            {
                continue;
            }
            Radiance += Light.LinearColor("engine.sky-light") * Light.Intensity;
        }
        return Radiance;
    }

    private static bool RayBvh(Vector3 Origin, Vector3 Direction,
        GpuMeshPayload Payload, float Nearest, float FarDistance,
        out float Distance)
    {
        Distance = Nearest;
        if (Payload.BvhNodes.Count == 0)
        {
            return false;
        }
        var Hit = false;
        var LocalStack = new int[64];
        var OverflowStack = new Stack<int>();
        var StackCount = 1;
        LocalStack[0] = 0;
        while (StackCount > 0 || OverflowStack.Count > 0)
        {
            int NodeIndex;
            if (StackCount > 0)
            {
                NodeIndex = LocalStack[--StackCount];
            }
            else
            {
                NodeIndex = OverflowStack.Pop();
            }
            var Node = Payload.BvhNodes[NodeIndex];
            if (!RayBounds(Origin, Direction, Node.Minimum, Node.Maximum,
                Math.Min(Distance, FarDistance)))
            {
                continue;
            }
            if (Node.TriangleCount > 0)
            {
                for (var Item = Node.FirstTriangle;
                     Item < Node.FirstTriangle + Node.TriangleCount; Item++)
                {
                    var Triangle = Payload.BvhTriangles[Item];
                    var First = Payload.Vertices[Triangle * 3].Position;
                    var Second = Payload.Vertices[Triangle * 3 + 1].Position;
                    var Third = Payload.Vertices[Triangle * 3 + 2].Position;
                    if (RayTriangle(Origin, Direction, First, Second, Third,
                        out var CandidateDistance) &&
                        CandidateDistance < Distance &&
                        CandidateDistance <= FarDistance)
                    {
                        Distance = CandidateDistance;
                        Hit = true;
                    }
                }
                continue;
            }
            PushNode(Node.Left);
            PushNode(Node.Right);
        }
        return Hit;

        void PushNode(int NodeIndex)
        {
            if (NodeIndex < 0)
            {
                return;
            }
            if (StackCount < LocalStack.Length)
            {
                LocalStack[StackCount++] = NodeIndex;
            }
            else
            {
                OverflowStack.Push(NodeIndex);
            }
        }
    }

    private static bool RayBounds(Vector3 Origin, Vector3 Direction,
        Vector3 Minimum, Vector3 Maximum, float MaximumDistance)
    {
        var Near = 0f;
        var Far = MaximumDistance;
        for (var Axis = 0; Axis < 3; Axis++)
        {
            var AxisOrigin = Axis == 0 ? Origin.X : Axis == 1 ? Origin.Y :
                Origin.Z;
            var AxisDirection = Axis == 0 ? Direction.X : Axis == 1 ?
                Direction.Y : Direction.Z;
            var AxisMinimum = Axis == 0 ? Minimum.X : Axis == 1 ? Minimum.Y :
                Minimum.Z;
            var AxisMaximum = Axis == 0 ? Maximum.X : Axis == 1 ? Maximum.Y :
                Maximum.Z;
            if (Math.Abs(AxisDirection) < 1e-8f)
            {
                if (AxisOrigin < AxisMinimum || AxisOrigin > AxisMaximum)
                {
                    return false;
                }
                continue;
            }
            var Inverse = 1f / AxisDirection;
            var First = (AxisMinimum - AxisOrigin) * Inverse;
            var Second = (AxisMaximum - AxisOrigin) * Inverse;
            if (First > Second)
            {
                (First, Second) = (Second, First);
            }
            Near = Math.Max(Near, First);
            Far = Math.Min(Far, Second);
            if (Near > Far)
            {
                return false;
            }
        }
        return Far >= 0;
    }

    private static bool RayTriangle(Vector3 origin, Vector3 direction,
        Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(direction, e2);
        var determinant = Vector3.Dot(e1, p);
        if (Math.Abs(determinant) < 1e-7f) return false;
        var inverse = 1 / determinant;
        var offset = origin - a;
        var u = Vector3.Dot(offset, p) * inverse;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(offset, e1);
        var v = Vector3.Dot(direction, q) * inverse;
        if (v < 0 || u + v > 1) return false;
        distance = Vector3.Dot(e2, q) * inverse;
        return distance >= 0;
    }

    internal static Matrix4x4 CameraMatrix(WorldDocument world, WorldEntity camera,
        float aspect)
    {
        var matrix = world.WorldMatrix(camera);
        var position = new Vector3(matrix.M41, matrix.M42, matrix.M43);
        var forward = WorldDirection(world, camera, -Vector3.UnitZ);
        var up = WorldDirection(world, camera, Vector3.UnitY);
        return Matrix4x4.CreateLookAt(position, position + forward, up) *
            Matrix4x4.CreatePerspectiveFieldOfView(camera.FieldOfView * MathF.PI / 180,
                aspect, camera.NearPlane, camera.FarPlane);
    }

    internal static Vector3 WorldDirection(WorldDocument world, WorldEntity entity,
        Vector3 localDirection)
    {
        var direction = localDirection;
        var current = entity;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            if (!visited.Add(current.Id))
                throw new InvalidDataException($"World parent cycle includes '{current.Id}'");
            direction = Vector3.Transform(direction, Rotation(current.Rotation));
            if (current.ParentId.Length == 0) break;
            current = world.Entities.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, current.ParentId,
                    StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException(
                $"World entity '{current.Id}' references missing parent '{current.ParentId}'");
        }
        return Vector3.Normalize(direction);
    }

    internal static Quaternion Rotation(WorldVector3 euler) =>
        Quaternion.CreateFromYawPitchRoll(euler.Y * MathF.PI / 180,
            euler.X * MathF.PI / 180, euler.Z * MathF.PI / 180);

    internal static Vector3 ToVector(WorldVector3 vector) =>
        new(vector.X, vector.Y, vector.Z);

    private static IEnumerable<(WorldEntity Entity, string Type)> Renderables(WorldDocument world)
    {
        foreach (var entity in world.Entities)
            foreach (var type in new[] { "engine.mesh-renderer", "engine.static-mesh", "engine.skeletal-mesh" })
                foreach (var view in entity.RenderViews(type))
                    yield return (view, type);
    }

    private static MeshGeometry ResolveGeometry(WorldEntity entity, string componentType,
        AssetRegistry? assets)
    {
        var state = ComponentState(entity, componentType);
        var assetId = StateString(state, "Mesh");
        if (assetId.Length == 0) assetId = entity.Asset;
        var materialId = StateString(state, "Material");
        if (materialId.Length == 0) materialId = entity.Material;
        if (assets is null)
        {
            if (string.Equals(assetId, "engine://meshes/cube",
                StringComparison.OrdinalIgnoreCase))
                return new MeshGeometry(CubeVertices, CubeTriangles, Vector4.One);
            if (string.Equals(assetId, "engine://meshes/plane",
                StringComparison.OrdinalIgnoreCase))
                return new MeshGeometry(PlaneVertices, PlaneTriangles, Vector4.One);
            return new MeshGeometry([], [], Vector4.One,
                Error: $"Mesh '{assetId}' is unavailable without an asset registry");
        }

        var cache = AssetCaches.GetOrCreateValue(assets);
        return cache.GetOrAdd(componentType + "|" + assetId + "|" + materialId, _ =>
        {
            try
            {
                object mesh;
                if (componentType == "engine.static-mesh")
                    mesh = AssetContent.LoadStaticMesh(assets, assetId);
                else if (componentType == "engine.skeletal-mesh")
                    mesh = AssetContent.LoadSkeletalMesh(assets, assetId);
                else
                    mesh = AssetContent.LoadMesh(assets, assetId);
                var meshMaterial = GetString(mesh, "DefaultMaterial");
                var resolvedMaterial = materialId.Length > 0 ? materialId : meshMaterial;
                var baseColor = Vector4.One;
                var metallic = 0.0f;
                var roughness = 0.7f;
                var blendMode = MaterialBlendMode.Opaque;
                var EmissiveColor = Vector3.Zero;
                var EmissiveIntensity = 0.0f;
                DecodedTextureAsset? albedoTexture = null;
                if (!string.IsNullOrWhiteSpace(resolvedMaterial))
                {
                    var material = AssetContent.LoadMaterial(assets, resolvedMaterial);
                    baseColor = new Vector4(material.BaseColor.R, material.BaseColor.G,
                        material.BaseColor.B, material.BaseColor.A);
                    metallic = material.Metallic;
                    roughness = material.Roughness;
                    blendMode = material.BlendMode;
                    EmissiveColor = new Vector3(material.EmissiveColor.R, material.EmissiveColor.G,
                        material.EmissiveColor.B);
                    EmissiveIntensity = material.EmissiveIntensity;
                    if (!string.IsNullOrWhiteSpace(material.AlbedoMap))
                    {
                        try
                        {
                            albedoTexture = AssetContent.LoadDecodedTexture(assets, material.AlbedoMap);
                        }
                        catch (Exception Exception) when (Exception is KeyNotFoundException or
                            IOException or InvalidDataException or JsonException or
                            UnauthorizedAccessException or PlatformNotSupportedException)
                        {
                            albedoTexture = null;
                        }
                    }
                }
                var positions = GetEnumerable(mesh, "Positions").Select(ReadVector3).ToArray();
                var indices = GetEnumerable(mesh, "Indices").Select(ReadInt).ToArray();
                var uvsProperty = GetProperty(mesh, "Uvs") as IEnumerable;
                Vector2[]? uvs = null;
                if (uvsProperty is not null)
                {
                    uvs = uvsProperty.Cast<object>().Select(ReadVector2).ToArray();
                }
                var normalsProperty = GetProperty(mesh, "Normals") as IEnumerable;
                Vector3[]? normals = null;
                if (normalsProperty is not null)
                {
                    normals = normalsProperty.Cast<object>().Select(ReadVector3).ToArray();
                }
                BoneInfluences[]? influences = null;
                var SkeletalMesh = mesh as SkeletalMeshAsset;
                if (SkeletalMesh is not null)
                {
                    influences = SkeletalMesh.Influences.ToArray();
                }
                return new MeshGeometry(
                    positions,
                    indices,
                    baseColor,
                    metallic,
                    roughness,
                    uvs,
                    albedoTexture,
                    BlendMode: blendMode,
                    Normals: normals,
                    Influences: influences,
                    EmissiveColor: EmissiveColor,
                    EmissiveIntensity: EmissiveIntensity);
            }
            catch (Exception exception) when (exception is KeyNotFoundException or
                IOException or InvalidDataException or JsonException or
                UnauthorizedAccessException or InvalidOperationException)
            {
                return new MeshGeometry([], [], Vector4.One, Error: exception.Message);
            }
        });
    }

    private static JsonObject? ComponentState(WorldEntity entity, string type) =>
        entity.Record.Components.FirstOrDefault(c => c.TypeId == type)?.State;

    private static string StateString(JsonObject? state, string name)
    {
        var node = state?[name];
        return node is null || node.GetValueKind() == JsonValueKind.Null
            ? string.Empty : node.GetValue<string>();
    }

    private static IEnumerable<object> GetEnumerable(object value, string name) =>
        (GetProperty(value, name) as IEnumerable)?.Cast<object>() ?? [];

    private static object? GetProperty(object value, string name) =>
        value.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(value);

    private static string GetString(object value, string name) =>
        GetProperty(value, name) as string ?? string.Empty;

    private static int ReadInt(object value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    private static Vector2 ReadVector2(object Value)
    {
        if (Value is Vector2)
        {
            return (Vector2)Value;
        }
        if (Value is AssetVector2)
        {
            var AssetUv = (AssetVector2)Value;
            return new Vector2(AssetUv.U, AssetUv.V);
        }
        return new Vector2(Convert.ToSingle(GetProperty(Value, "U")), Convert.ToSingle(GetProperty(Value, "V")));
    }

    private static Vector3 EvaluatePbrLight(
        Vector3 Normal,
        Vector3 ViewDir,
        Vector3 LightDir,
        Vector3 Radiance,
        Vector3 DiffuseTint,
        Vector3 F0,
        float Roughness,
        bool IncludeSpecular)
    {
        var NdotL = MathF.Max(0.0f, Vector3.Dot(Normal, LightDir));
        if (NdotL <= 0.0f)
        {
            return Vector3.Zero;
        }
        if (!IncludeSpecular)
        {
            return DiffuseTint * (Radiance * NdotL);
        }
        var HalfVec = Vector3.Normalize(ViewDir + LightDir);
        if (!IsFinite(HalfVec))
        {
            HalfVec = Normal;
        }
        var NdotH = MathF.Max(0.0f, Vector3.Dot(Normal, HalfVec));
        var VdotH = MathF.Max(0.0f, Vector3.Dot(ViewDir, HalfVec));
        var Alpha = Roughness * Roughness;
        var Alpha2 = Alpha * Alpha;
        var Denom = NdotH * NdotH * (Alpha2 - 1.0f) + 1.0f;
        var SpecDistribution = Alpha2 / MathF.Max(1e-5f, Denom * Denom);
        var FresnelFactor = MathF.Pow(Math.Clamp(1.0f - VdotH, 0.0f, 1.0f), 5.0f);
        var Fresnel = F0 + (Vector3.One - F0) * FresnelFactor;
        var Specular = Fresnel * (SpecDistribution * 0.25f);
        return (DiffuseTint + Specular) * (Radiance * NdotL);
    }

    private static Vector3 ResolveCornerNormal(Vector3 WorldNormal, Vector3 FallbackNormal)
    {
        if (IsFinite(WorldNormal) && WorldNormal.LengthSquared() > 1e-10f)
        {
            return WorldNormal;
        }
        return FallbackNormal;
    }

    private static Vector3 ResolveCornerAlbedo(
        MeshGeometry Geometry,
        Vector3 SurfaceColor,
        bool HasUvs,
        IReadOnlyList<Vector3> Vertices,
        int FirstIndex,
        int SecondIndex,
        int ThirdIndex,
        int CornerIndex)
    {
        if (Geometry.AlbedoTexture is null)
        {
            return SurfaceColor;
        }
        Vector2 SampleUv;
        if (HasUvs)
        {
            SampleUv = Geometry.Uvs![CornerIndex];
        }
        else
        {
            var LocalNormal = Vector3.Normalize(Vector3.Cross(
                Vertices[SecondIndex] - Vertices[FirstIndex],
                Vertices[ThirdIndex] - Vertices[FirstIndex]));
            if (!IsFinite(LocalNormal))
            {
                LocalNormal = Vector3.UnitY;
            }
            SampleUv = GpuSceneBuilder.FallbackBoxUv(Vertices[CornerIndex], LocalNormal);
        }
        var TexSample = SampleTextureSrgb(Geometry.AlbedoTexture, SampleUv);
        return new Vector3(
            SurfaceColor.X * TexSample.X,
            SurfaceColor.Y * TexSample.Y,
            SurfaceColor.Z * TexSample.Z);
    }

    private static Vector4 EvaluateSurfaceColor(
        Vector3 WorldPoint,
        Vector3 Normal,
        Vector3 Albedo,
        Vector3 CameraPosition,
        float Metallic,
        float Roughness,
        Vector3 SkyRadiance,
        (Vector3 Direction, Vector3 Radiance)[] Lights,
        GpuPointLight[] PointLights,
        GpuSpotLight[] SpotLights,
        GpuEnvironmentSettings Environment,
        GpuPostProcessSettings PostProcess,
        MaterialBlendMode BlendMode,
        float Alpha,
        Vector3 EmissiveColor,
        float EmissiveIntensity)
    {
        var ViewDir = Vector3.Normalize(CameraPosition - WorldPoint);
        if (!IsFinite(ViewDir))
        {
            ViewDir = Vector3.UnitZ;
        }
        var AlbedoLinear = ToLinear(Albedo);
        var UseSpecular = Metallic > 0.0f || Roughness < 0.699f;
        var F0 = Vector3.Lerp(new Vector3(0.04f), AlbedoLinear, Metallic);
        var DiffuseTint = AlbedoLinear * (1.0f - Metallic);
        var Shaded = EvaluateSkyIbl(
            Normal,
            ViewDir,
            AlbedoLinear,
            Metallic,
            Roughness,
            F0,
            SkyRadiance,
            Environment,
            PostProcess.IblIntensity);
        foreach (var Light in Lights)
        {
            Shaded += EvaluatePbrLight(Normal, ViewDir, -Light.Direction, Light.Radiance, DiffuseTint, F0, Roughness, UseSpecular);
        }
        foreach (var Point in PointLights)
        {
            var ToLight = Point.Position - WorldPoint;
            var Distance = ToLight.Length();
            if (Distance <= 1e-5f || Distance >= Point.Range)
            {
                continue;
            }
            var Attenuation = EvaluateDistanceAttenuation(Distance, Point.Range);
            Shaded += EvaluatePbrLight(Normal, ViewDir, ToLight / Distance, Point.Radiance * Attenuation,
                DiffuseTint, F0, Roughness, UseSpecular);
        }
        foreach (var Spot in SpotLights)
        {
            var ToLight = Spot.Position - WorldPoint;
            var Distance = ToLight.Length();
            if (Distance <= 1e-5f || Distance >= Spot.Range)
            {
                continue;
            }
            var LightDir = ToLight / Distance;
            var CosTheta = Vector3.Dot(-LightDir, Spot.Direction);
            var SpotFactor = SmoothStep(Spot.OuterConeCos, Spot.InnerConeCos, CosTheta);
            if (SpotFactor <= 0.0f)
            {
                continue;
            }
            var Attenuation = EvaluateDistanceAttenuation(Distance, Spot.Range) * SpotFactor;
            Shaded += EvaluatePbrLight(Normal, ViewDir, LightDir, Spot.Radiance * Attenuation,
                DiffuseTint, F0, Roughness, UseSpecular);
        }
        if (EmissiveIntensity > 0.0f)
        {
            Shaded += ToLinear(EmissiveColor) * EmissiveIntensity;
        }
        if (Environment.FogEnabled && Environment.FogDensity > 0.0f)
        {
            var FogDist = MathF.Max(Vector3.Distance(WorldPoint, CameraPosition) - Environment.FogStart, 0.0f);
            var FogFactor = Math.Clamp(1.0f - MathF.Exp(-FogDist * Environment.FogDensity), 0.0f, 1.0f);
            var FogLinear = ToLinear(Environment.FogColor);
            if (BlendMode == MaterialBlendMode.Additive)
            {
                Shaded *= 1.0f - FogFactor;
            }
            else
            {
                Shaded = Vector3.Lerp(Shaded, FogLinear, FogFactor);
            }
        }
        var FinalSrgb = ApplyPostProcessToneMap(Shaded, PostProcess);
        return new Vector4(
            FinalSrgb.X,
            FinalSrgb.Y,
            FinalSrgb.Z,
            Alpha);
    }

    private static Vector3 SampleSkyEnvironment(
        Vector3 Direction,
        Vector3 ZenithLinear,
        Vector3 HorizonLinear,
        Vector3 GroundLinear)
    {
        if (Direction.Y >= 0.0f)
        {
            var Factor = MathF.Pow(Math.Clamp(Direction.Y, 0.0f, 1.0f), 0.55f);
            return Vector3.Lerp(HorizonLinear, ZenithLinear, Factor);
        }
        var GroundFactor = MathF.Pow(Math.Clamp(-Direction.Y, 0.0f, 1.0f), 0.45f);
        return Vector3.Lerp(HorizonLinear, GroundLinear, GroundFactor);
    }

    private static Vector3 EvaluateSkyIbl(
        Vector3 Normal,
        Vector3 ViewDir,
        Vector3 AlbedoLinear,
        float Metallic,
        float Roughness,
        Vector3 F0,
        Vector3 SkyRadiance,
        GpuEnvironmentSettings Environment,
        float IblIntensity)
    {
        if (IblIntensity <= 1e-6f ||
            (SkyRadiance.X <= 1e-6f && SkyRadiance.Y <= 1e-6f && SkyRadiance.Z <= 1e-6f))
        {
            return Vector3.Zero;
        }
        var ZenithLinear = ToLinear(Environment.SkyZenithColor);
        var HorizonLinear = ToLinear(Environment.SkyHorizonColor);
        var GroundLinear = ToLinear(Environment.SkyGroundColor);
        var EnvAvg = (ZenithLinear + HorizonLinear * 2.0f + GroundLinear) * 0.25f;
        var EnvAvgLum = Vector3.Dot(EnvAvg, new Vector3(0.2126f, 0.7152f, 0.0722f));
        Vector3 DiffuseEnv;
        Vector3 SpecEnvNormalized;
        if (EnvAvgLum <= 1e-4f)
        {
            DiffuseEnv = Vector3.One;
            SpecEnvNormalized = Vector3.One;
        }
        else
        {
            DiffuseEnv = SampleSkyEnvironment(Normal, ZenithLinear, HorizonLinear, GroundLinear) / EnvAvgLum;
            var ReflectDir = Vector3.Reflect(-ViewDir, Normal);
            var SpecEnv = Vector3.Lerp(
                SampleSkyEnvironment(ReflectDir, ZenithLinear, HorizonLinear, GroundLinear),
                EnvAvg,
                Roughness * Roughness);
            SpecEnvNormalized = SpecEnv / EnvAvgLum;
        }
        var Irradiance = SkyRadiance * DiffuseEnv;
        var PrefilteredSpec = SkyRadiance * SpecEnvNormalized;
        var NdotV = Math.Clamp(Vector3.Dot(Normal, ViewDir), 0.0f, 1.0f);
        var MaxFresnel = Vector3.Max(new Vector3(1.0f - Roughness), F0);
        var Fresnel = F0 + (MaxFresnel - F0) * MathF.Pow(1.0f - NdotV, 5.0f);
        var Kd = (Vector3.One - Fresnel) * (1.0f - Metallic);
        return (Kd * AlbedoLinear * Irradiance + PrefilteredSpec * Fresnel * (1.0f - Roughness * 0.65f)) * IblIntensity;
    }

    private static Vector3 ApplyPostProcessToneMap(Vector3 Hdr, GpuPostProcessSettings PostProcess)
    {
        var Exposed = Vector3.Max(Hdr, Vector3.Zero) * MathF.Max(PostProcess.Exposure, 0.0f);
        Vector3 Mapped;
        if (PostProcess.ToneMappingMode == ToneMappingMode.None)
        {
            Mapped = Vector3.Clamp(Exposed, Vector3.Zero, Vector3.One);
        }
        else if (PostProcess.ToneMappingMode == ToneMappingMode.Reinhard)
        {
            Mapped = new Vector3(
                Exposed.X / (1.0f + Exposed.X),
                Exposed.Y / (1.0f + Exposed.Y),
                Exposed.Z / (1.0f + Exposed.Z));
        }
        else
        {
            Mapped = AcesToneMap(Exposed);
        }
        return ToSrgb(Mapped);
    }

    private static Vector3 AcesToneMap(Vector3 Color)
    {
        const float A = 2.51f;
        const float B = 0.03f;
        const float C = 2.43f;
        const float D = 0.59f;
        const float E = 0.14f;
        var Numerator = Color * (Color * A + new Vector3(B));
        var Denominator = Color * (Color * C + new Vector3(D)) + new Vector3(E);
        return Vector3.Clamp(
            new Vector3(
                Numerator.X / MathF.Max(Denominator.X, 1e-6f),
                Numerator.Y / MathF.Max(Denominator.Y, 1e-6f),
                Numerator.Z / MathF.Max(Denominator.Z, 1e-6f)),
            Vector3.Zero,
            Vector3.One);
    }

    private static Vector3 ToLinear(Vector3 Srgb)
    {
        return new Vector3(
            MathF.Pow(MathF.Max(Srgb.X, 0.0f), 2.2f),
            MathF.Pow(MathF.Max(Srgb.Y, 0.0f), 2.2f),
            MathF.Pow(MathF.Max(Srgb.Z, 0.0f), 2.2f));
    }

    private static Vector3 ToSrgb(Vector3 Linear)
    {
        const float InvGamma = 1.0f / 2.2f;
        return new Vector3(
            MathF.Pow(Math.Clamp(Linear.X, 0.0f, 1.0f), InvGamma),
            MathF.Pow(Math.Clamp(Linear.Y, 0.0f, 1.0f), InvGamma),
            MathF.Pow(Math.Clamp(Linear.Z, 0.0f, 1.0f), InvGamma));
    }

    private static Matrix4x4 ComputeSafeNormalMatrix(Matrix4x4 WorldMatrix)
    {
        var Linear = new Matrix4x4(
            WorldMatrix.M11, WorldMatrix.M12, WorldMatrix.M13, 0.0f,
            WorldMatrix.M21, WorldMatrix.M22, WorldMatrix.M23, 0.0f,
            WorldMatrix.M31, WorldMatrix.M32, WorldMatrix.M33, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f);
        var Determinant = Linear.GetDeterminant();
        if (float.IsFinite(Determinant) && MathF.Abs(Determinant) > 1e-8f)
        {
            var Inverted = Matrix4x4.Invert(Linear, out var Inverse);
            if (Inverted)
            {
                return Matrix4x4.Transpose(Inverse);
            }
        }
        return Linear;
    }

    private static Vector3[] PrepareWorldNormals(
        MeshGeometry Geometry,
        int VertexCount,
        Matrix4x4 Model,
        string ComponentType,
        WorldEntity Entity,
        SkeletonFrameState? SkeletonState)
    {
        var Result = new Vector3[VertexCount];
        var StaticNormalMatrix = ComputeSafeNormalMatrix(Model);
        var MeshAssetId = ComponentType == "engine.skeletal-mesh"
            ? StateString(ComponentState(Entity, ComponentType), "Mesh")
            : string.Empty;
        var HasSkin = ComponentType == "engine.skeletal-mesh" &&
            SkeletonState is not null &&
            SkeletonState.MeshId == MeshAssetId &&
            SkeletonState.SkinMatrices.Count > 0 &&
            Geometry.Influences is not null &&
            Geometry.Influences.Length == VertexCount;
        var SkinMatrices = HasSkin ? SkeletonState!.SkinMatrices : null;
        var BoneCount = SkinMatrices?.Count ?? 0;

        for (var Index = 0; Index < VertexCount; Index++)
        {
            var LocalNormal = Geometry.Normals![Index];
            if (!IsFinite(LocalNormal) || LocalNormal.LengthSquared() <= 1e-10f)
            {
                Result[Index] = Vector3.Zero;
                continue;
            }
            Matrix4x4 NormalMatrix;
            if (HasSkin && SkinMatrices is not null && BoneCount > 0)
            {
                var Influence = Geometry.Influences![Index];
                var WeightTotal = 0.0f;
                var Weighted = new Matrix4x4();
                for (var Item = 0; Item < Influence.BoneIndices.Count; Item++)
                {
                    var Weight = Influence.Weights[Item];
                    if (Weight <= 0.0f)
                    {
                        continue;
                    }
                    var BoneIndex = Math.Clamp(Influence.BoneIndices[Item], 0, BoneCount - 1);
                    Weighted += SkinMatrices[BoneIndex] * Weight;
                    WeightTotal += Weight;
                }
                if (WeightTotal > 0.0f)
                {
                    var SkinMatrix = Weighted * (1.0f / WeightTotal);
                    NormalMatrix = ComputeSafeNormalMatrix(SkinMatrix * Model);
                }
                else
                {
                    NormalMatrix = StaticNormalMatrix;
                }
            }
            else
            {
                NormalMatrix = StaticNormalMatrix;
            }
            var WorldNormal = Vector3.TransformNormal(LocalNormal, NormalMatrix);
            if (IsFinite(WorldNormal) && WorldNormal.LengthSquared() > 1e-10f)
            {
                Result[Index] = Vector3.Normalize(WorldNormal);
            }
            else
            {
                Result[Index] = Vector3.Zero;
            }
        }
        return Result;
    }

    private static float EvaluateDistanceAttenuation(float Distance, float Range)
    {
        var Ratio = Distance / Range;
        var Ratio2 = Ratio * Ratio;
        var Window = Math.Clamp(1.0f - Ratio2 * Ratio2, 0.0f, 1.0f);
        return (Window * Window) / (Distance * Distance + 1.0f);
    }

    private static float SmoothStep(float Edge0, float Edge1, float Value)
    {
        if (MathF.Abs(Edge1 - Edge0) < 1e-6f)
        {
            return Value >= Edge1 ? 1.0f : 0.0f;
        }
        var T = Math.Clamp((Value - Edge0) / (Edge1 - Edge0), 0.0f, 1.0f);
        return T * T * (3.0f - 2.0f * T);
    }

    private static Vector3 SampleTextureSrgb(DecodedTextureAsset Texture, Vector2 Uv)
    {
        var U = WrapCoord(Uv.X, Texture.Asset.WrapU);
        var V = WrapCoord(Uv.Y, Texture.Asset.WrapV);
        var Width = Texture.Image.Width;
        var Height = Texture.Image.Height;
        var X = Math.Clamp((int)MathF.Floor(U * Width), 0, Width - 1);
        var Y = Math.Clamp((int)MathF.Floor(V * Height), 0, Height - 1);
        var Offset = (Y * Width + X) * 4;
        var Pixels = Texture.Image.RgbaPixels;
        return new Vector3(
            Pixels[Offset] / 255.0f,
            Pixels[Offset + 1] / 255.0f,
            Pixels[Offset + 2] / 255.0f);
    }

    private static float WrapCoord(float Value, TextureWrapMode Mode)
    {
        if (Mode == TextureWrapMode.ClampToEdge)
        {
            return Math.Clamp(Value, 0.0f, 1.0f);
        }
        if (Mode == TextureWrapMode.MirroredRepeat)
        {
            var Mod = Value - MathF.Floor(Value * 0.5f) * 2.0f;
            return Mod <= 1.0f ? Mod : 2.0f - Mod;
        }
        return Value - MathF.Floor(Value);
    }

    private static Vector3 ReadVector3(object Value)
    {
        if (Value is Vector3)
        {
            return (Vector3)Value;
        }
        if (Value is AssetVector3)
        {
            var Vector = (AssetVector3)Value;
            return new(Vector.X, Vector.Y, Vector.Z);
        }
        return new(Convert.ToSingle(GetProperty(Value, "X")), Convert.ToSingle(GetProperty(Value, "Y")),
            Convert.ToSingle(GetProperty(Value, "Z")));
    }

    private static IReadOnlyList<Vector3> PreparedPositions(WorldDocument World, MeshGeometry Geometry,
        WorldEntity Entity, string ComponentType)
    {
        if (ComponentType != "engine.skeletal-mesh")
        {
            return Geometry.Positions;
        }
        var Component = Entity.Record.Components.First(Component => Component.TypeId == ComponentType);
        var State = World.RenderStates.GetValueOrDefault(Component.ComponentId) as SkeletonFrameState;
        if (State is null || State.MeshId != StateString(Component.State, "Mesh") || State.Positions.Count != Geometry.Positions.Length)
        {
            return Geometry.Positions;
        }
        return State.Positions;
    }

    public static void InvalidateAssets(AssetRegistry assets)
    {
        AssetCaches.Remove(assets);
        AnimatorContent.Invalidate(assets);
        GpuSceneBuilder.InvalidateAssets(assets);
    }

    internal static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    internal static bool IsFinite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) &&
            float.IsFinite(v.W);

    private static float ClipDistance(Vector4 v, int plane) => plane switch
    {
        0 => v.X + v.W,
        1 => v.W - v.X,
        2 => v.Y + v.W,
        3 => v.W - v.Y,
        4 => v.Z,
        _ => v.W - v.Z,
    };

    private static TriangleClipState ClassifyTriangle(Vector4 First, Vector4 Second,
        Vector4 Third)
    {
        if (!IsFinite(First) || !IsFinite(Second) || !IsFinite(Third))
        {
            return TriangleClipState.Outside;
        }
        var Intersecting = First.W < 1e-6f || Second.W < 1e-6f || Third.W < 1e-6f;
        for (var Plane = 0; Plane < 6; Plane++)
        {
            var FirstInside = ClipDistance(First, Plane) >= 0;
            var SecondInside = ClipDistance(Second, Plane) >= 0;
            var ThirdInside = ClipDistance(Third, Plane) >= 0;
            if (!FirstInside && !SecondInside && !ThirdInside)
            {
                return TriangleClipState.Outside;
            }
            Intersecting |= !FirstInside || !SecondInside || !ThirdInside;
        }
        return Intersecting ? TriangleClipState.Intersecting : TriangleClipState.Inside;
    }

    private static int ClipTriangle(Vector4 First, Vector4 Second, Vector4 Third,
        Span<Vector4> Result, Span<Vector4> Scratch)
    {
        Result[0] = First;
        Result[1] = Second;
        Result[2] = Third;
        var InputCount = 3;
        var InputIsResult = true;
        for (var Plane = 0; Plane < 6 && InputCount > 0; Plane++)
        {
            var Input = InputIsResult ? Result : Scratch;
            var Output = InputIsResult ? Scratch : Result;
            var OutputCount = 0;
            var Previous = Input[InputCount - 1];
            var PreviousDistance = ClipDistance(Previous, Plane);
            for (var Index = 0; Index < InputCount; Index++)
            {
                var Vertex = Input[Index];
                var Distance = ClipDistance(Vertex, Plane);
                if ((Distance >= 0) != (PreviousDistance >= 0))
                {
                    var Interpolation = PreviousDistance / (PreviousDistance - Distance);
                    Output[OutputCount++] = Vector4.Lerp(Previous, Vertex, Interpolation);
                }
                if (Distance >= 0)
                {
                    Output[OutputCount++] = Vertex;
                }
                Previous = Vertex;
                PreviousDistance = Distance;
            }
            InputCount = OutputCount;
            InputIsResult = !InputIsResult;
        }
        var Final = InputIsResult ? Result : Scratch;
        var ResultCount = 0;
        for (var Index = 0; Index < InputCount; Index++)
        {
            var Vertex = Final[Index];
            if (IsFinite(Vertex) && Vertex.W >= 1e-6f)
            {
                Result[ResultCount++] = Vertex;
            }
        }
        return ResultCount;
    }

    private static int ClipTriangleColored(
        Vector4 First, Vector4 Second, Vector4 Third,
        Vector4 ColorFirst, Vector4 ColorSecond, Vector4 ColorThird,
        Span<Vector4> Result, Span<Vector4> Scratch,
        Span<Vector4> ColorResult, Span<Vector4> ColorScratch)
    {
        Result[0] = First;
        Result[1] = Second;
        Result[2] = Third;
        ColorResult[0] = ColorFirst;
        ColorResult[1] = ColorSecond;
        ColorResult[2] = ColorThird;
        var InputCount = 3;
        var InputIsResult = true;
        for (var Plane = 0; Plane < 6 && InputCount > 0; Plane++)
        {
            var Input = InputIsResult ? Result : Scratch;
            var Output = InputIsResult ? Scratch : Result;
            var InputColors = InputIsResult ? ColorResult : ColorScratch;
            var OutputColors = InputIsResult ? ColorScratch : ColorResult;
            var OutputCount = 0;
            var Previous = Input[InputCount - 1];
            var PreviousColor = InputColors[InputCount - 1];
            var PreviousDistance = ClipDistance(Previous, Plane);
            for (var Index = 0; Index < InputCount; Index++)
            {
                var Vertex = Input[Index];
                var VertexColor = InputColors[Index];
                var Distance = ClipDistance(Vertex, Plane);
                if ((Distance >= 0) != (PreviousDistance >= 0))
                {
                    var Interpolation = PreviousDistance / (PreviousDistance - Distance);
                    Output[OutputCount] = Vector4.Lerp(Previous, Vertex, Interpolation);
                    OutputColors[OutputCount] = Vector4.Lerp(PreviousColor, VertexColor, Interpolation);
                    OutputCount++;
                }
                if (Distance >= 0)
                {
                    Output[OutputCount] = Vertex;
                    OutputColors[OutputCount] = VertexColor;
                    OutputCount++;
                }
                Previous = Vertex;
                PreviousColor = VertexColor;
                PreviousDistance = Distance;
            }
            InputCount = OutputCount;
            InputIsResult = !InputIsResult;
        }
        var Final = InputIsResult ? Result : Scratch;
        var FinalColors = InputIsResult ? ColorResult : ColorScratch;
        var ResultCount = 0;
        for (var Index = 0; Index < InputCount; Index++)
        {
            var Vertex = Final[Index];
            if (IsFinite(Vertex) && Vertex.W >= 1e-6f)
            {
                Result[ResultCount] = Vertex;
                ColorResult[ResultCount] = FinalColors[Index];
                ResultCount++;
            }
        }
        return ResultCount;
    }

    internal static void AddLine(List<ViewportVertex> lines, Vector3 a,
        Vector3 b, Matrix4x4 matrix, UiRect bounds, Vector4 color)
    {
        var start = Vector4.Transform(new Vector4(a, 1), matrix);
        var end = Vector4.Transform(new Vector4(b, 1), matrix);
        if (!IsFinite(start) || !IsFinite(end)) return;
        for (var plane = 0; plane < 6; plane++)
        {
            var d0 = ClipDistance(start, plane);
            var d1 = ClipDistance(end, plane);
            if (d0 < 0 && d1 < 0) return;
            if ((d0 >= 0) == (d1 >= 0)) continue;
            var point = Vector4.Lerp(start, end, d0 / (d0 - d1));
            if (d0 < 0) start = point; else end = point;
        }
        if (start.W < 1e-6f || end.W < 1e-6f) return;
        var first = ToVertex(start, bounds, color);
        var second = ToVertex(end, bounds, color);
        lines.Add(first with { Z = Math.Max(0, first.Z - 0.00005f) });
        lines.Add(second with { Z = Math.Max(0, second.Z - 0.00005f) });
    }

    internal static ViewportVertex ToVertex(Vector4 clip, UiRect bounds,
        Vector4 color) => new((clip.X / clip.W + 1) * 0.5f * bounds.Width,
            (1 - clip.Y / clip.W) * 0.5f * bounds.Height,
            Math.Clamp(clip.Z / clip.W, 0, 1), color.X, color.Y, color.Z, color.W);
}
