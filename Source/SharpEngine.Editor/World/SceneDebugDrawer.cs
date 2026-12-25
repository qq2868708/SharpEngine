using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Physics;
using SharpEngine.Rendering;
using SharpEngine.Spatial;
using SharpEngine.UI;

using static SharpEngine.World.SceneRenderer;

namespace SharpEngine.World;

/// <summary>Transient editor scene viewport debug visualization toggles.
/// Never serialized into .sworld / SceneData or Undo history.</summary>
public readonly record struct SceneDebugDrawOptions(
    bool ShowColliders = false,
    bool ShowLights = false,
    bool ShowNavigation = false,
    bool ShowAudio = false)
{
    public bool AnyEnabled
    {
        get
        {
            return ShowColliders || ShowLights || ShowNavigation || ShowAudio;
        }
    }
}

/// <summary>Generates deterministic 3D wireframe overlay line primitives for editor debug visualization
/// of colliders, lights, navigation surfaces/agents, and spatial audio sources.</summary>
public static class SceneDebugDrawer
{
    private const int CircleSegments = 24;
    private const int ArcSegments = 12;
    private const int MaxNavigationGridLinesPerAxis = 64;
    private const int MaxNavMeshEdges = 4096;
    private const int MaxMeshColliderEdges = 2048;

    private static readonly Vector4 SolidColliderColor = new(0.22f, 0.90f, 0.36f, 1.0f);
    private static readonly Vector4 TriggerColliderColor = new(1.00f, 0.78f, 0.16f, 1.0f);
    private static readonly Vector4 DirectionalLightColor = new(1.00f, 0.86f, 0.25f, 1.0f);
    private static readonly Vector4 PointLightColor = new(1.00f, 0.78f, 0.30f, 1.0f);
    private static readonly Vector4 SpotLightOuterColor = new(1.00f, 0.82f, 0.35f, 1.0f);
    private static readonly Vector4 SpotLightInnerColor = new(1.00f, 0.94f, 0.55f, 1.0f);
    private static readonly Vector4 NavSurfaceBorderColor = new(0.24f, 0.95f, 0.88f, 1.0f);
    private static readonly Vector4 NavSurfaceGridColor = new(0.14f, 0.62f, 0.60f, 1.0f);
    private static readonly Vector4 NavAgentColor = new(0.20f, 0.88f, 1.00f, 1.0f);
    private static readonly Vector4 NavPathColor = new(0.95f, 0.30f, 0.88f, 1.0f);
    private static readonly Vector4 AudioMinDistanceColor = new(0.28f, 0.68f, 1.00f, 1.0f);
    private static readonly Vector4 AudioMaxDistanceColor = new(0.20f, 0.42f, 0.72f, 1.0f);

    public static void AppendOverlayLines(
        List<ViewportVertex> Lines,
        WorldDocument World,
        UiRect Bounds,
        Matrix4x4 ViewProjection,
        SceneDebugDrawOptions Options,
        NavigationSnapshot? LiveNavigation = null,
        AssetRegistry? Assets = null)
    {
        ArgumentNullException.ThrowIfNull(Lines);
        ArgumentNullException.ThrowIfNull(World);

        if (!Options.AnyEnabled || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        Dictionary<string, NavAgentObservation>? LiveAgentsByComponentId = null;
        Dictionary<string, NavMeshData?>? CachedNavMeshes = null;
        SceneData? EditSceneData = null;
        if (Options.ShowNavigation && LiveNavigation is not null && LiveNavigation.Agents.Count > 0)
        {
            LiveAgentsByComponentId = new Dictionary<string, NavAgentObservation>(StringComparer.Ordinal);
            foreach (var Agent in LiveNavigation.Agents)
            {
                LiveAgentsByComponentId[Agent.ComponentId] = Agent;
            }
        }

        NavMeshData? ResolveNavMesh(string SurfaceComponentId)
        {
            if (string.IsNullOrWhiteSpace(SurfaceComponentId))
            {
                return null;
            }
            CachedNavMeshes ??= new Dictionary<string, NavMeshData?>(StringComparer.Ordinal);
            var Found = CachedNavMeshes.TryGetValue(SurfaceComponentId, out var Existing);
            if (Found)
            {
                return Existing;
            }
            NavMeshData? Resolved = null;
            if (LiveNavigation is not null)
            {
                Resolved = LiveNavigation.GetNavMesh(SurfaceComponentId);
            }
            else
            {
                EditSceneData ??= World.Data;
                Resolved = NavMeshBaker.BakeForScene(EditSceneData, World.Registry, Assets, SurfaceComponentId);
            }
            CachedNavMeshes[SurfaceComponentId] = Resolved;
            return Resolved;
        }

        foreach (var Entity in World.Entities)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }

            var Components = Entity.Components;
            if (Components.Count == 0)
            {
                continue;
            }

            var HasMatrix = false;
            var WorldMatrix = Matrix4x4.Identity;

            var OrderedComponents = Components
                .Where(Component => Component.Enabled)
                .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal);

            foreach (var Component in OrderedComponents)
            {
                if (Options.ShowColliders)
                {
                    if (Component.TypeId == "engine.box-collider")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawBoxCollider(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                    if (Component.TypeId == "engine.sphere-collider")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawSphereCollider(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                    if (Component.TypeId == "engine.capsule-collider")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawCapsuleCollider(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                    if (Component.TypeId == "engine.mesh-collider")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawMeshCollider(Lines, Component.State, WorldMatrix, ViewProjection, Bounds, Assets);
                        continue;
                    }
                }

                if (Options.ShowLights)
                {
                    if (Component.TypeId == "engine.directional-light")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawDirectionalLight(Lines, World, Entity, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                    if (Component.TypeId == "engine.point-light")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawPointLight(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                    if (Component.TypeId == "engine.spot-light")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        DrawSpotLight(Lines, World, Entity, Component.State, WorldMatrix, ViewProjection, Bounds);
                        continue;
                    }
                }

                if (Options.ShowNavigation)
                {
                    if (Component.TypeId == "engine.nav-surface")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        if (ReadNavSurfaceMode(Component.State) == NavSurfaceMode.NavMesh3D)
                        {
                            var NavMesh = ResolveNavMesh(Component.ComponentId);
                            DrawNavMesh3D(Lines, NavMesh, Component.State, WorldMatrix, ViewProjection, Bounds);
                        }
                        else
                        {
                            DrawNavSurface(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                        }
                        continue;
                    }
                    if (Component.TypeId == "engine.nav-agent")
                    {
                        EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                        NavAgentObservation? LiveAgent = null;
                        if (LiveAgentsByComponentId is not null)
                        {
                            var Found = LiveAgentsByComponentId.TryGetValue(Component.ComponentId, out var Matched);
                            if (Found)
                            {
                                LiveAgent = Matched;
                            }
                        }
                        DrawNavAgent(Lines, Component.State, WorldMatrix, ViewProjection, Bounds, LiveAgent, ResolveNavMesh);
                        continue;
                    }
                }

                if (Options.ShowAudio && Component.TypeId == "engine.audio-source")
                {
                    EnsureWorldMatrix(World, Entity, ref HasMatrix, ref WorldMatrix);
                    DrawAudioSource(Lines, Component.State, WorldMatrix, ViewProjection, Bounds);
                }
            }
        }
    }

    private static void EnsureWorldMatrix(WorldDocument World, WorldEntity Entity, ref bool HasMatrix, ref Matrix4x4 WorldMatrix)
    {
        if (!HasMatrix)
        {
            WorldMatrix = World.WorldMatrix(Entity);
            HasMatrix = true;
        }
    }

    private static void DrawBoxCollider(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Center = ReadVector3(State, "Center", Vector3.Zero);
        var Size = ReadVector3(State, "Size", Vector3.One);
        if (Size.X <= 0.0f || Size.Y <= 0.0f || Size.Z <= 0.0f)
        {
            return;
        }

        var IsTrigger = ReadBool(State, "IsTrigger", false);
        var Color = IsTrigger ? TriggerColliderColor : SolidColliderColor;
        var Half = Size * 0.5f;

        var Corners = new Vector3[8];
        Corners[0] = Vector3.Transform(Center + new Vector3(-Half.X, -Half.Y, -Half.Z), WorldMatrix);
        Corners[1] = Vector3.Transform(Center + new Vector3(Half.X, -Half.Y, -Half.Z), WorldMatrix);
        Corners[2] = Vector3.Transform(Center + new Vector3(Half.X, Half.Y, -Half.Z), WorldMatrix);
        Corners[3] = Vector3.Transform(Center + new Vector3(-Half.X, Half.Y, -Half.Z), WorldMatrix);
        Corners[4] = Vector3.Transform(Center + new Vector3(-Half.X, -Half.Y, Half.Z), WorldMatrix);
        Corners[5] = Vector3.Transform(Center + new Vector3(Half.X, -Half.Y, Half.Z), WorldMatrix);
        Corners[6] = Vector3.Transform(Center + new Vector3(Half.X, Half.Y, Half.Z), WorldMatrix);
        Corners[7] = Vector3.Transform(Center + new Vector3(-Half.X, Half.Y, Half.Z), WorldMatrix);

        AddLine(Lines, Corners[0], Corners[1], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[1], Corners[2], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[2], Corners[3], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[3], Corners[0], ViewProjection, Bounds, Color);

        AddLine(Lines, Corners[4], Corners[5], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[5], Corners[6], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[6], Corners[7], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[7], Corners[4], ViewProjection, Bounds, Color);

        AddLine(Lines, Corners[0], Corners[4], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[1], Corners[5], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[2], Corners[6], ViewProjection, Bounds, Color);
        AddLine(Lines, Corners[3], Corners[7], ViewProjection, Bounds, Color);
    }

    private static void DrawSphereCollider(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Center = ReadVector3(State, "Center", Vector3.Zero);
        var Radius = ReadFloat(State, "Radius", 0.5f);
        if (!float.IsFinite(Radius) || Radius <= 0.0f)
        {
            return;
        }

        var IsTrigger = ReadBool(State, "IsTrigger", false);
        var Color = IsTrigger ? TriggerColliderColor : SolidColliderColor;

        DrawTransformedCircle(Lines, Center, Vector3.UnitX * Radius, Vector3.UnitY * Radius, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedCircle(Lines, Center, Vector3.UnitX * Radius, Vector3.UnitZ * Radius, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedCircle(Lines, Center, Vector3.UnitY * Radius, Vector3.UnitZ * Radius, WorldMatrix, ViewProjection, Bounds, Color);
    }

    private static void DrawCapsuleCollider(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Center = ReadVector3(State, "Center", Vector3.Zero);
        var Radius = ReadFloat(State, "Radius", 0.5f);
        var Height = ReadFloat(State, "Height", 2.0f);
        if (!float.IsFinite(Radius) || !float.IsFinite(Height) || Radius <= 0.0f || Height < 2.0f * Radius)
        {
            return;
        }

        var IsTrigger = ReadBool(State, "IsTrigger", false);
        var Color = IsTrigger ? TriggerColliderColor : SolidColliderColor;
        DrawTransformedCapsule(Lines, Center, Radius, Height, WorldMatrix, ViewProjection, Bounds, Color);
    }

    private static void DrawMeshCollider(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        AssetRegistry? Assets)
    {
        if (Assets is null)
        {
            return;
        }

        var MeshNode = State["Mesh"] as JsonValue;
        if (MeshNode is null || MeshNode.GetValueKind() != JsonValueKind.String)
        {
            return;
        }
        var MeshId = MeshNode.GetValue<string>();
        var Bvh = PhysicsMeshBvhCache.Resolve(Assets, MeshId);
        if (Bvh is null || Bvh.TriangleCount == 0)
        {
            return;
        }

        var Center = ReadVector3(State, "Center", Vector3.Zero);
        var IsTrigger = ReadBool(State, "IsTrigger", false);
        var Color = IsTrigger ? TriggerColliderColor : SolidColliderColor;

        var Triangles = Bvh.Triangles;
        var TotalEdges = Triangles.Count * 3;
        var TriangleStride = TotalEdges <= MaxMeshColliderEdges
            ? 1
            : (int)MathF.Ceiling(TotalEdges / (float)MaxMeshColliderEdges);
        var EdgesDrawn = 0;

        for (var Index = 0; Index < Triangles.Count && EdgesDrawn < MaxMeshColliderEdges; Index += TriangleStride)
        {
            var Tri = Triangles[Index];
            var W0 = Vector3.Transform(Tri.V0 + Center, WorldMatrix);
            var W1 = Vector3.Transform(Tri.V1 + Center, WorldMatrix);
            var W2 = Vector3.Transform(Tri.V2 + Center, WorldMatrix);

            if (EdgesDrawn < MaxMeshColliderEdges)
            {
                AddLine(Lines, W0, W1, ViewProjection, Bounds, Color);
                EdgesDrawn++;
            }
            if (EdgesDrawn < MaxMeshColliderEdges)
            {
                AddLine(Lines, W1, W2, ViewProjection, Bounds, Color);
                EdgesDrawn++;
            }
            if (EdgesDrawn < MaxMeshColliderEdges)
            {
                AddLine(Lines, W2, W0, ViewProjection, Bounds, Color);
                EdgesDrawn++;
            }
        }
    }

    private static void DrawDirectionalLight(
        List<ViewportVertex> Lines,
        WorldDocument World,
        WorldEntity Entity,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Origin = WorldMatrix.Translation;
        var Forward = NormalizeOrDefault(WorldDirection(World, Entity, -Vector3.UnitZ), -Vector3.UnitZ);
        var Right = NormalizeOrDefault(WorldDirection(World, Entity, Vector3.UnitX), Vector3.UnitX);
        var Up = NormalizeOrDefault(WorldDirection(World, Entity, Vector3.UnitY), Vector3.UnitY);

        var StarRadius = 0.45f;
        AddLine(Lines, Origin - Right * StarRadius, Origin + Right * StarRadius, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Origin - Up * StarRadius, Origin + Up * StarRadius, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Origin - Forward * StarRadius, Origin + Forward * StarRadius, ViewProjection, Bounds, DirectionalLightColor);

        var DiagA = Vector3.Normalize(Right + Up) * (StarRadius * 0.7f);
        var DiagB = Vector3.Normalize(Right - Up) * (StarRadius * 0.7f);
        AddLine(Lines, Origin - DiagA, Origin + DiagA, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Origin - DiagB, Origin + DiagB, ViewProjection, Bounds, DirectionalLightColor);

        var Tip = Origin + Forward * 2.5f;
        AddLine(Lines, Origin, Tip, ViewProjection, Bounds, DirectionalLightColor);

        var BarbBack = Tip - Forward * 0.4f;
        var BarbSpread = 0.22f;
        AddLine(Lines, Tip, BarbBack + Right * BarbSpread, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Tip, BarbBack - Right * BarbSpread, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Tip, BarbBack + Up * BarbSpread, ViewProjection, Bounds, DirectionalLightColor);
        AddLine(Lines, Tip, BarbBack - Up * BarbSpread, ViewProjection, Bounds, DirectionalLightColor);
    }

    private static void DrawPointLight(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Range = ReadFloat(State, "Range", 10.0f);
        if (!float.IsFinite(Range) || Range <= 0.0f)
        {
            return;
        }

        var Origin = WorldMatrix.Translation;
        var CrossSize = 0.35f;
        AddLine(Lines, Origin - Vector3.UnitX * CrossSize, Origin + Vector3.UnitX * CrossSize, ViewProjection, Bounds, PointLightColor);
        AddLine(Lines, Origin - Vector3.UnitY * CrossSize, Origin + Vector3.UnitY * CrossSize, ViewProjection, Bounds, PointLightColor);
        AddLine(Lines, Origin - Vector3.UnitZ * CrossSize, Origin + Vector3.UnitZ * CrossSize, ViewProjection, Bounds, PointLightColor);

        DrawWorldCircle(Lines, Origin, Vector3.UnitX * Range, Vector3.UnitY * Range, ViewProjection, Bounds, PointLightColor);
        DrawWorldCircle(Lines, Origin, Vector3.UnitX * Range, Vector3.UnitZ * Range, ViewProjection, Bounds, PointLightColor);
        DrawWorldCircle(Lines, Origin, Vector3.UnitY * Range, Vector3.UnitZ * Range, ViewProjection, Bounds, PointLightColor);
    }

    private static void DrawSpotLight(
        List<ViewportVertex> Lines,
        WorldDocument World,
        WorldEntity Entity,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Range = ReadFloat(State, "Range", 15.0f);
        var InnerAngle = Math.Clamp(ReadFloat(State, "InnerConeAngle", 20.0f), 0.0f, 89.0f);
        var OuterAngle = Math.Clamp(ReadFloat(State, "OuterConeAngle", 35.0f), 0.1f, 89.5f);
        if (!float.IsFinite(Range) || Range <= 0.0f)
        {
            return;
        }

        var Origin = WorldMatrix.Translation;
        var Forward = NormalizeOrDefault(WorldDirection(World, Entity, -Vector3.UnitZ), -Vector3.UnitZ);
        var Right = NormalizeOrDefault(WorldDirection(World, Entity, Vector3.UnitX), Vector3.UnitX);
        var Up = NormalizeOrDefault(WorldDirection(World, Entity, Vector3.UnitY), Vector3.UnitY);

        var BaseCenter = Origin + Forward * Range;
        var OuterRadius = Range * MathF.Tan(OuterAngle * (MathF.PI / 180.0f));
        var InnerRadius = Range * MathF.Tan(MathF.Min(InnerAngle, OuterAngle) * (MathF.PI / 180.0f));

        AddLine(Lines, Origin, BaseCenter + Right * OuterRadius, ViewProjection, Bounds, SpotLightOuterColor);
        AddLine(Lines, Origin, BaseCenter - Right * OuterRadius, ViewProjection, Bounds, SpotLightOuterColor);
        AddLine(Lines, Origin, BaseCenter + Up * OuterRadius, ViewProjection, Bounds, SpotLightOuterColor);
        AddLine(Lines, Origin, BaseCenter - Up * OuterRadius, ViewProjection, Bounds, SpotLightOuterColor);

        DrawWorldCircle(Lines, BaseCenter, Right * OuterRadius, Up * OuterRadius, ViewProjection, Bounds, SpotLightOuterColor);
        if (InnerRadius > 1e-4f)
        {
            DrawWorldCircle(Lines, BaseCenter, Right * InnerRadius, Up * InnerRadius, ViewProjection, Bounds, SpotLightInnerColor);
        }
    }

    private static void DrawNavSurface(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Size = ReadVector2(State, "Size", new Vector2(20.0f, 20.0f));
        var CellSize = ReadFloat(State, "CellSize", 1.0f);
        if (!float.IsFinite(Size.X) || !float.IsFinite(Size.Y) || !float.IsFinite(CellSize) ||
            Size.X <= 0.0f || Size.Y <= 0.0f || CellSize <= 0.0f)
        {
            return;
        }

        var HalfX = Size.X * 0.5f;
        var HalfZ = Size.Y * 0.5f;
        var LiftY = 0.02f;

        var Corner00 = Vector3.Transform(new Vector3(-HalfX, LiftY, -HalfZ), WorldMatrix);
        var Corner10 = Vector3.Transform(new Vector3(HalfX, LiftY, -HalfZ), WorldMatrix);
        var Corner11 = Vector3.Transform(new Vector3(HalfX, LiftY, HalfZ), WorldMatrix);
        var Corner01 = Vector3.Transform(new Vector3(-HalfX, LiftY, HalfZ), WorldMatrix);

        AddLine(Lines, Corner00, Corner10, ViewProjection, Bounds, NavSurfaceBorderColor);
        AddLine(Lines, Corner10, Corner11, ViewProjection, Bounds, NavSurfaceBorderColor);
        AddLine(Lines, Corner11, Corner01, ViewProjection, Bounds, NavSurfaceBorderColor);
        AddLine(Lines, Corner01, Corner00, ViewProjection, Bounds, NavSurfaceBorderColor);

        var Columns = (int)MathF.Ceiling(Size.X / CellSize);
        var Rows = (int)MathF.Ceiling(Size.Y / CellSize);
        var StepX = Columns > MaxNavigationGridLinesPerAxis
            ? Size.X / MaxNavigationGridLinesPerAxis
            : CellSize;
        var StepZ = Rows > MaxNavigationGridLinesPerAxis
            ? Size.Y / MaxNavigationGridLinesPerAxis
            : CellSize;

        var LinesX = 0;
        for (var LocalX = -HalfX + StepX; LocalX < HalfX - 1e-4f && LinesX < MaxNavigationGridLinesPerAxis; LocalX += StepX)
        {
            var Start = Vector3.Transform(new Vector3(LocalX, LiftY, -HalfZ), WorldMatrix);
            var End = Vector3.Transform(new Vector3(LocalX, LiftY, HalfZ), WorldMatrix);
            AddLine(Lines, Start, End, ViewProjection, Bounds, NavSurfaceGridColor);
            LinesX++;
        }

        var LinesZ = 0;
        for (var LocalZ = -HalfZ + StepZ; LocalZ < HalfZ - 1e-4f && LinesZ < MaxNavigationGridLinesPerAxis; LocalZ += StepZ)
        {
            var Start = Vector3.Transform(new Vector3(-HalfX, LiftY, LocalZ), WorldMatrix);
            var End = Vector3.Transform(new Vector3(HalfX, LiftY, LocalZ), WorldMatrix);
            AddLine(Lines, Start, End, ViewProjection, Bounds, NavSurfaceGridColor);
            LinesZ++;
        }
    }

    private static void DrawNavMesh3D(
        List<ViewportVertex> Lines,
        NavMeshData? NavMesh,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        if (NavMesh is null || NavMesh.IsEmpty)
        {
            var Size = ReadVector2(State, "Size", new Vector2(20.0f, 20.0f));
            var VolumeHeight = ReadFloat(State, "VolumeHeight", 20.0f);
            if (!float.IsFinite(Size.X) || !float.IsFinite(Size.Y) || !float.IsFinite(VolumeHeight) ||
                Size.X <= 0.0f || Size.Y <= 0.0f || VolumeHeight <= 0.0f)
            {
                return;
            }
            var HalfX = Size.X * 0.5f;
            var HalfY = VolumeHeight * 0.5f;
            var HalfZ = Size.Y * 0.5f;
            var C000 = Vector3.Transform(new Vector3(-HalfX, -HalfY, -HalfZ), WorldMatrix);
            var C100 = Vector3.Transform(new Vector3(HalfX, -HalfY, -HalfZ), WorldMatrix);
            var C101 = Vector3.Transform(new Vector3(HalfX, -HalfY, HalfZ), WorldMatrix);
            var C001 = Vector3.Transform(new Vector3(-HalfX, -HalfY, HalfZ), WorldMatrix);
            var C010 = Vector3.Transform(new Vector3(-HalfX, HalfY, -HalfZ), WorldMatrix);
            var C110 = Vector3.Transform(new Vector3(HalfX, HalfY, -HalfZ), WorldMatrix);
            var C111 = Vector3.Transform(new Vector3(HalfX, HalfY, HalfZ), WorldMatrix);
            var C011 = Vector3.Transform(new Vector3(-HalfX, HalfY, HalfZ), WorldMatrix);

            AddLine(Lines, C000, C100, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C100, C101, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C101, C001, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C001, C000, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C010, C110, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C110, C111, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C111, C011, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C011, C010, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C000, C010, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C100, C110, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C101, C111, ViewProjection, Bounds, NavSurfaceGridColor);
            AddLine(Lines, C001, C011, ViewProjection, Bounds, NavSurfaceGridColor);
            return;
        }

        var Lift = new Vector3(0.0f, 0.03f, 0.0f);
        var Vertices = NavMesh.Vertices;
        var Polygons = NavMesh.Polygons;
        var EdgesDrawn = 0;

        // Pass 1: Draw all outer boundary edges in bright cyan so walkable silhouette is always visible.
        for (var PolyIndex = 0; PolyIndex < Polygons.Count && EdgesDrawn < MaxNavMeshEdges; PolyIndex++)
        {
            var Polygon = Polygons[PolyIndex];
            var Indices = Polygon.VertexIndices;
            var Neighbors = Polygon.NeighborPolygonIndices;
            var Count = Indices.Count;
            for (var EdgeIndex = 0; EdgeIndex < Count && EdgesDrawn < MaxNavMeshEdges; EdgeIndex++)
            {
                if (Neighbors[EdgeIndex] >= 0)
                {
                    continue;
                }
                var A = Vertices[Indices[EdgeIndex]] + Lift;
                var B = Vertices[Indices[(EdgeIndex + 1) % Count]] + Lift;
                AddLine(Lines, A, B, ViewProjection, Bounds, NavSurfaceBorderColor);
                EdgesDrawn++;
            }
        }

        // Pass 2: Draw interior shared portal edges once each in teal up to the edge cap.
        for (var PolyIndex = 0; PolyIndex < Polygons.Count && EdgesDrawn < MaxNavMeshEdges; PolyIndex++)
        {
            var Polygon = Polygons[PolyIndex];
            var Indices = Polygon.VertexIndices;
            var Neighbors = Polygon.NeighborPolygonIndices;
            var Count = Indices.Count;
            for (var EdgeIndex = 0; EdgeIndex < Count && EdgesDrawn < MaxNavMeshEdges; EdgeIndex++)
            {
                var Neighbor = Neighbors[EdgeIndex];
                if (Neighbor < 0 || Polygon.Index >= Neighbor)
                {
                    continue;
                }
                var A = Vertices[Indices[EdgeIndex]] + Lift;
                var B = Vertices[Indices[(EdgeIndex + 1) % Count]] + Lift;
                AddLine(Lines, A, B, ViewProjection, Bounds, NavSurfaceGridColor);
                EdgesDrawn++;
            }
        }
    }

    private static void DrawNavAgent(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        NavAgentObservation? LiveAgent,
        Func<string, NavMeshData?> ResolveNavMesh)
    {
        var Radius = ReadFloat(State, "Radius", 0.3f);
        var Height = ReadFloat(State, "Height", 1.8f);
        if (!float.IsFinite(Radius) || !float.IsFinite(Height) || Radius <= 0.0f || Height < 2.0f * Radius)
        {
            return;
        }

        var FeetPosition = LiveAgent?.Position ?? WorldMatrix.Translation;
        var Center = FeetPosition + Vector3.UnitY * (Height * 0.5f);
        DrawTransformedCapsule(Lines, Center, Radius, Height, Matrix4x4.Identity, ViewProjection, Bounds, NavAgentColor);

        var PathLift = new Vector3(0.0f, 0.05f, 0.0f);
        if (LiveAgent is not null && LiveAgent.Path.Count >= 2)
        {
            for (var Index = 0; Index + 1 < LiveAgent.Path.Count; Index++)
            {
                AddLine(Lines, LiveAgent.Path[Index] + PathLift, LiveAgent.Path[Index + 1] + PathLift, ViewProjection, Bounds, NavPathColor);
            }
            return;
        }

        var HasDestination = ReadBool(State, "HasDestination", false);
        if (HasDestination)
        {
            var Destination = ReadVector3(State, "Destination", Vector3.Zero);
            var SurfaceNode = State["Surface"] as JsonValue;
            if (SurfaceNode is not null && SurfaceNode.GetValueKind() == JsonValueKind.String)
            {
                var SurfaceId = SurfaceNode.GetValue<string>();
                var NavMesh = ResolveNavMesh(SurfaceId);
                if (NavMesh is not null && !NavMesh.IsEmpty)
                {
                    var PreviewPath = NavMeshQuery.FindPath(NavMesh, FeetPosition, Destination);
                    if (PreviewPath.Success && PreviewPath.Points.Count >= 2)
                    {
                        for (var Index = 0; Index + 1 < PreviewPath.Points.Count; Index++)
                        {
                            AddLine(Lines, PreviewPath.Points[Index] + PathLift, PreviewPath.Points[Index + 1] + PathLift, ViewProjection, Bounds, NavPathColor);
                        }
                        var Marker = 0.25f;
                        var DestTop = PreviewPath.Points[PreviewPath.Points.Count - 1] + PathLift;
                        AddLine(Lines, DestTop - Vector3.UnitX * Marker, DestTop + Vector3.UnitX * Marker, ViewProjection, Bounds, NavPathColor);
                        AddLine(Lines, DestTop - Vector3.UnitZ * Marker, DestTop + Vector3.UnitZ * Marker, ViewProjection, Bounds, NavPathColor);
                        return;
                    }
                }
            }

            AddLine(Lines, FeetPosition + PathLift, Destination + PathLift, ViewProjection, Bounds, NavPathColor);
            var FallbackMarker = 0.25f;
            var FallbackDestTop = Destination + PathLift;
            AddLine(Lines, FallbackDestTop - Vector3.UnitX * FallbackMarker, FallbackDestTop + Vector3.UnitX * FallbackMarker, ViewProjection, Bounds, NavPathColor);
            AddLine(Lines, FallbackDestTop - Vector3.UnitZ * FallbackMarker, FallbackDestTop + Vector3.UnitZ * FallbackMarker, ViewProjection, Bounds, NavPathColor);
        }
    }

    private static void DrawAudioSource(
        List<ViewportVertex> Lines,
        JsonObject State,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds)
    {
        var Spatial = ReadBool(State, "Spatial", false);
        if (!Spatial)
        {
            return;
        }

        var MinDistance = ReadFloat(State, "MinDistance", 1.0f);
        var MaxDistance = ReadFloat(State, "MaxDistance", 50.0f);
        var Origin = WorldMatrix.Translation;

        if (float.IsFinite(MinDistance) && MinDistance > 0.0f)
        {
            DrawWorldCircle(Lines, Origin, Vector3.UnitX * MinDistance, Vector3.UnitY * MinDistance, ViewProjection, Bounds, AudioMinDistanceColor);
            DrawWorldCircle(Lines, Origin, Vector3.UnitX * MinDistance, Vector3.UnitZ * MinDistance, ViewProjection, Bounds, AudioMinDistanceColor);
            DrawWorldCircle(Lines, Origin, Vector3.UnitY * MinDistance, Vector3.UnitZ * MinDistance, ViewProjection, Bounds, AudioMinDistanceColor);
        }

        if (float.IsFinite(MaxDistance) && MaxDistance > 0.0f)
        {
            DrawWorldCircle(Lines, Origin, Vector3.UnitX * MaxDistance, Vector3.UnitY * MaxDistance, ViewProjection, Bounds, AudioMaxDistanceColor);
            DrawWorldCircle(Lines, Origin, Vector3.UnitX * MaxDistance, Vector3.UnitZ * MaxDistance, ViewProjection, Bounds, AudioMaxDistanceColor);
            DrawWorldCircle(Lines, Origin, Vector3.UnitY * MaxDistance, Vector3.UnitZ * MaxDistance, ViewProjection, Bounds, AudioMaxDistanceColor);
        }
    }

    private static void DrawTransformedCapsule(
        List<ViewportVertex> Lines,
        Vector3 Center,
        float Radius,
        float Height,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        Vector4 Color)
    {
        var HalfCylinder = MathF.Max(0.0f, Height * 0.5f - Radius);
        var TopCap = Center + Vector3.UnitY * HalfCylinder;
        var BottomCap = Center - Vector3.UnitY * HalfCylinder;

        DrawTransformedCircle(Lines, TopCap, Vector3.UnitX * Radius, Vector3.UnitZ * Radius, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedCircle(Lines, BottomCap, Vector3.UnitX * Radius, Vector3.UnitZ * Radius, WorldMatrix, ViewProjection, Bounds, Color);

        var TopPosX = Vector3.Transform(TopCap + Vector3.UnitX * Radius, WorldMatrix);
        var BotPosX = Vector3.Transform(BottomCap + Vector3.UnitX * Radius, WorldMatrix);
        var TopNegX = Vector3.Transform(TopCap - Vector3.UnitX * Radius, WorldMatrix);
        var BotNegX = Vector3.Transform(BottomCap - Vector3.UnitX * Radius, WorldMatrix);
        var TopPosZ = Vector3.Transform(TopCap + Vector3.UnitZ * Radius, WorldMatrix);
        var BotPosZ = Vector3.Transform(BottomCap + Vector3.UnitZ * Radius, WorldMatrix);
        var TopNegZ = Vector3.Transform(TopCap - Vector3.UnitZ * Radius, WorldMatrix);
        var BotNegZ = Vector3.Transform(BottomCap - Vector3.UnitZ * Radius, WorldMatrix);

        AddLine(Lines, BotPosX, TopPosX, ViewProjection, Bounds, Color);
        AddLine(Lines, BotNegX, TopNegX, ViewProjection, Bounds, Color);
        AddLine(Lines, BotPosZ, TopPosZ, ViewProjection, Bounds, Color);
        AddLine(Lines, BotNegZ, TopNegZ, ViewProjection, Bounds, Color);

        DrawTransformedArc(Lines, TopCap, Vector3.UnitX * Radius, Vector3.UnitY * Radius, 0.0f, MathF.PI, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedArc(Lines, TopCap, Vector3.UnitZ * Radius, Vector3.UnitY * Radius, 0.0f, MathF.PI, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedArc(Lines, BottomCap, Vector3.UnitX * Radius, -Vector3.UnitY * Radius, 0.0f, MathF.PI, WorldMatrix, ViewProjection, Bounds, Color);
        DrawTransformedArc(Lines, BottomCap, Vector3.UnitZ * Radius, -Vector3.UnitY * Radius, 0.0f, MathF.PI, WorldMatrix, ViewProjection, Bounds, Color);
    }

    private static void DrawTransformedCircle(
        List<ViewportVertex> Lines,
        Vector3 Center,
        Vector3 AxisA,
        Vector3 AxisB,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        Vector4 Color)
    {
        var Step = MathF.Tau / CircleSegments;
        var Previous = Vector3.Transform(Center + AxisA, WorldMatrix);
        for (var Segment = 1; Segment <= CircleSegments; Segment++)
        {
            var Angle = Segment * Step;
            var Current = Vector3.Transform(Center + AxisA * MathF.Cos(Angle) + AxisB * MathF.Sin(Angle), WorldMatrix);
            AddLine(Lines, Previous, Current, ViewProjection, Bounds, Color);
            Previous = Current;
        }
    }

    private static void DrawTransformedArc(
        List<ViewportVertex> Lines,
        Vector3 Center,
        Vector3 AxisA,
        Vector3 AxisB,
        float StartAngle,
        float EndAngle,
        Matrix4x4 WorldMatrix,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        Vector4 Color)
    {
        var Step = (EndAngle - StartAngle) / ArcSegments;
        var Previous = Vector3.Transform(Center + AxisA * MathF.Cos(StartAngle) + AxisB * MathF.Sin(StartAngle), WorldMatrix);
        for (var Segment = 1; Segment <= ArcSegments; Segment++)
        {
            var Angle = StartAngle + Segment * Step;
            var Current = Vector3.Transform(Center + AxisA * MathF.Cos(Angle) + AxisB * MathF.Sin(Angle), WorldMatrix);
            AddLine(Lines, Previous, Current, ViewProjection, Bounds, Color);
            Previous = Current;
        }
    }

    private static void DrawWorldCircle(
        List<ViewportVertex> Lines,
        Vector3 Center,
        Vector3 AxisA,
        Vector3 AxisB,
        Matrix4x4 ViewProjection,
        UiRect Bounds,
        Vector4 Color)
    {
        var Step = MathF.Tau / CircleSegments;
        var Previous = Center + AxisA;
        for (var Segment = 1; Segment <= CircleSegments; Segment++)
        {
            var Angle = Segment * Step;
            var Current = Center + AxisA * MathF.Cos(Angle) + AxisB * MathF.Sin(Angle);
            AddLine(Lines, Previous, Current, ViewProjection, Bounds, Color);
            Previous = Current;
        }
    }

    private static Vector3 NormalizeOrDefault(Vector3 Value, Vector3 Fallback)
    {
        var LengthSquared = Value.LengthSquared();
        if (!float.IsFinite(LengthSquared) || LengthSquared < 1e-8f)
        {
            return Fallback;
        }
        return Vector3.Normalize(Value);
    }

    private static NavSurfaceMode ReadNavSurfaceMode(JsonObject State)
    {
        var Node = State["Mode"] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.String)
        {
            return NavSurfaceMode.PlanarGrid;
        }
        var Text = Node.GetValue<string>();
        var Parsed = Enum.TryParse<NavSurfaceMode>(Text, false, out var Mode);
        return Parsed && Enum.IsDefined(typeof(NavSurfaceMode), Mode)
            ? Mode
            : NavSurfaceMode.PlanarGrid;
    }

    private static bool ReadBool(JsonObject State, string FieldName, bool DefaultValue)
    {
        var Node = State[FieldName] as JsonValue;
        if (Node is null)
        {
            return DefaultValue;
        }
        var Kind = Node.GetValueKind();
        if (Kind == JsonValueKind.True)
        {
            return true;
        }
        if (Kind == JsonValueKind.False)
        {
            return false;
        }
        return DefaultValue;
    }

    private static float ReadFloat(JsonObject State, string FieldName, float DefaultValue)
    {
        var Node = State[FieldName] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.Number)
        {
            return DefaultValue;
        }
        var Parsed = Node.TryGetValue<float>(out var Value);
        return Parsed && float.IsFinite(Value) ? Value : DefaultValue;
    }

    private static Vector2 ReadVector2(JsonObject State, string FieldName, Vector2 DefaultValue)
    {
        var ArrayNode = State[FieldName] as JsonArray;
        if (ArrayNode is null || ArrayNode.Count != 2)
        {
            return DefaultValue;
        }
        var XNode = ArrayNode[0] as JsonValue;
        var YNode = ArrayNode[1] as JsonValue;
        if (XNode is null || YNode is null)
        {
            return DefaultValue;
        }
        var ParsedX = XNode.TryGetValue<float>(out var X);
        var ParsedY = YNode.TryGetValue<float>(out var Y);
        if (!ParsedX || !ParsedY || !float.IsFinite(X) || !float.IsFinite(Y))
        {
            return DefaultValue;
        }
        return new Vector2(X, Y);
    }

    private static Vector3 ReadVector3(JsonObject State, string FieldName, Vector3 DefaultValue)
    {
        var ArrayNode = State[FieldName] as JsonArray;
        if (ArrayNode is null || ArrayNode.Count != 3)
        {
            return DefaultValue;
        }
        var XNode = ArrayNode[0] as JsonValue;
        var YNode = ArrayNode[1] as JsonValue;
        var ZNode = ArrayNode[2] as JsonValue;
        if (XNode is null || YNode is null || ZNode is null)
        {
            return DefaultValue;
        }
        var ParsedX = XNode.TryGetValue<float>(out var X);
        var ParsedY = YNode.TryGetValue<float>(out var Y);
        var ParsedZ = ZNode.TryGetValue<float>(out var Z);
        if (!ParsedX || !ParsedY || !ParsedZ || !float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z))
        {
            return DefaultValue;
        }
        return new Vector3(X, Y, Z);
    }
}
