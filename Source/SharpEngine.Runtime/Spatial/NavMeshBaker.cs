using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;

namespace SharpEngine.Spatial;

/// <summary>Deterministic layered 3D heightfield/span NavMesh baker with convex polygon merging and portal adjacency.</summary>
public static class NavMeshBaker
{
    private const int MaxCacheEntries = 64;
    private const int MaxMergedPolygonVertices = 12;
    private const int MaxMergePasses = 8;
    private const float WeldScale = 1000f;
    private const float SpanMergeEpsilon = 0.05f;
    private const float CoplanarNormalDotMin = 0.9995f;
    private const float CoplanarPlaneTolerance = 0.01f;
    private const float TJunctionTolerance = 0.005f;
    private const float FlatNormalThreshold = 0.995f;
    private const float BarycentricEpsilon = 1e-4f;
    private const int AmbiguousHalfEdge = -2;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, NavMeshData> BakeCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();

    public static NavMeshData? BakeForScene(
        SceneData SceneData,
        ComponentRegistry Registry,
        AssetRegistry? Assets,
        string SurfaceComponentId)
    {
        ArgumentNullException.ThrowIfNull(SceneData);
        ArgumentNullException.ThrowIfNull(Registry);
        if (string.IsNullOrWhiteSpace(SurfaceComponentId))
        {
            return null;
        }
        try
        {
            var Scene = new SpatialScene(SceneData, Registry, Assets);
            var Collision = new CollisionSnapshot(Scene, 0);
            return BakeCached(Scene, Collision, SurfaceComponentId, null, null, null, out _);
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryReadSurface(
        SpatialScene Scene,
        string SurfaceComponentId,
        out NavSurfaceMode Mode,
        out Matrix4x4 Matrix,
        out Matrix4x4 Inverse,
        out NavMeshBakeSettings Settings,
        out ComponentRecord? SurfaceComponent,
        out string? ErrorCode)
    {
        Mode = NavSurfaceMode.PlanarGrid;
        Matrix = Matrix4x4.Identity;
        Inverse = Matrix4x4.Identity;
        Settings = new NavMeshBakeSettings(new Vector2(20f, 20f), 1f, 45f, 0.3f, 1.8f, 0.4f, 20f, uint.MaxValue, uint.MaxValue);
        SurfaceComponent = null;
        ErrorCode = null;

        var Owner = Scene.Data.Entities.FirstOrDefault(Entity =>
            Entity.Components.Any(Component => Component.ComponentId == SurfaceComponentId));
        var Surface = Owner?.Components.Single(Component => Component.ComponentId == SurfaceComponentId);
        if (Owner is null || Surface is null || Surface.TypeId != "engine.nav-surface" ||
            !Surface.Enabled || !Scene.Active.Contains(Owner.EntityId))
        {
            ErrorCode = "NAV_SURFACE_UNAVAILABLE";
            return false;
        }

        Scene.Registry.ValidateState(Scene.Registry.Get(typeof(NavSurfaceComponent)), Surface.State);
        Matrix = Scene.Matrices[Owner.EntityId];
        var Invertible = Matrix4x4.Invert(Matrix, out Inverse);
        if (!Invertible || !SpatialScene.IsFinite(Inverse) ||
            MathF.Abs(Matrix.M12) > 0.0001f || MathF.Abs(Matrix.M32) > 0.0001f || Matrix.M22 <= 0f)
        {
            ErrorCode = "NAV_SURFACE_MUST_BE_HORIZONTAL";
            return false;
        }

        var SizeArray = Surface.State["Size"]!.AsArray();
        var Size = new Vector2(SizeArray[0]!.GetValue<float>(), SizeArray[1]!.GetValue<float>());
        var CellSize = Surface.State["CellSize"]!.GetValue<float>();
        var ObstacleMask = Surface.State["ObstacleMask"]!.GetValue<uint>();

        Mode = ReadMode(Surface.State);
        var MaxSlopeDegrees = ReadFloatOrDefault(Surface.State, "MaxSlopeDegrees", 45f);
        var AgentRadius = ReadFloatOrDefault(Surface.State, "AgentRadius", 0.3f);
        var AgentHeight = ReadFloatOrDefault(Surface.State, "AgentHeight", 1.8f);
        var StepHeight = ReadFloatOrDefault(Surface.State, "StepHeight", 0.4f);
        var VolumeHeight = ReadFloatOrDefault(Surface.State, "VolumeHeight", 20f);
        var WalkableMask = ReadUIntOrDefault(Surface.State, "WalkableMask", uint.MaxValue);

        Settings = new NavMeshBakeSettings(
            Size,
            CellSize,
            MaxSlopeDegrees,
            AgentRadius,
            AgentHeight,
            StepHeight,
            VolumeHeight,
            WalkableMask,
            ObstacleMask);
        SurfaceComponent = Surface;
        return true;
    }

    internal static NavMeshData? BakeCached(
        SpatialScene Scene,
        CollisionSnapshot Collision,
        string SurfaceComponentId,
        float? AgentRadiusOverride,
        float? AgentHeightOverride,
        string? IgnoreEntityId,
        out string? ErrorCode)
    {
        var ReadOk = TryReadSurface(
            Scene,
            SurfaceComponentId,
            out var Mode,
            out var Matrix,
            out var Inverse,
            out var BaseSettings,
            out var Surface,
            out ErrorCode);
        if (!ReadOk)
        {
            return null;
        }
        if (Mode != NavSurfaceMode.NavMesh3D)
        {
            return null;
        }

        var EffectiveRadius = AgentRadiusOverride ?? BaseSettings.AgentRadius;
        var EffectiveHeight = AgentHeightOverride ?? BaseSettings.AgentHeight;
        if (!float.IsFinite(EffectiveRadius) || !float.IsFinite(EffectiveHeight) ||
            EffectiveRadius <= 0f || EffectiveHeight < 2f * EffectiveRadius)
        {
            ErrorCode = "NAV_AGENT_SHAPE";
            return null;
        }

        var Settings = BaseSettings with
        {
            AgentRadius = EffectiveRadius,
            AgentHeight = EffectiveHeight,
        };

        var WalkableShapes = Collision.WalkableShapes(Settings.WalkableMask, IgnoreEntityId);
        var ObstacleShapes = Collision.Obstacles(Settings.ObstacleMask, IgnoreEntityId);

        var Fingerprint = BuildFingerprint(Surface!, Matrix, Settings, WalkableShapes, ObstacleShapes);
        lock (CacheLock)
        {
            var Found = BakeCache.TryGetValue(Fingerprint, out var Cached);
            if (Found)
            {
                return Cached;
            }
        }

        var Baked = BakeInternal(Matrix, Inverse, Settings, WalkableShapes, ObstacleShapes, Fingerprint);
        lock (CacheLock)
        {
            if (!BakeCache.ContainsKey(Fingerprint))
            {
                if (BakeCache.Count >= MaxCacheEntries && CacheOrder.Count > 0)
                {
                    var Oldest = CacheOrder.Dequeue();
                    BakeCache.Remove(Oldest);
                }
                BakeCache[Fingerprint] = Baked;
                CacheOrder.Enqueue(Fingerprint);
            }
        }
        return Baked;
    }

    private static string BuildFingerprint(
        ComponentRecord Surface,
        Matrix4x4 Matrix,
        NavMeshBakeSettings Settings,
        ShapeGeometry[] WalkableShapes,
        ShapeGeometry[] ObstacleShapes)
    {
        var RadiusBits = BitConverter.SingleToInt32Bits(Settings.AgentRadius).ToString("X8", CultureInfo.InvariantCulture);
        var HeightBits = BitConverter.SingleToInt32Bits(Settings.AgentHeight).ToString("X8", CultureInfo.InvariantCulture);
        return "navmesh3d|" +
            Surface.ToJson().ToJsonString() + "|" +
            SpatialScene.Json(Matrix).ToJsonString() + "|" +
            RadiusBits + "," + HeightBits + "|W:" +
            string.Join('|', WalkableShapes.Select(Shape => Shape.Fingerprint)) + "|O:" +
            string.Join('|', ObstacleShapes.Select(Shape => Shape.Fingerprint));
    }

    private static NavMeshData BakeInternal(
        Matrix4x4 Matrix,
        Matrix4x4 Inverse,
        NavMeshBakeSettings Settings,
        ShapeGeometry[] WalkableShapes,
        ShapeGeometry[] ObstacleShapes,
        string Fingerprint)
    {
        var Columns = Math.Max(1, (int)MathF.Ceiling(Settings.Size.X / Settings.CellSize));
        var Rows = Math.Max(1, (int)MathF.Ceiling(Settings.Size.Y / Settings.CellSize));

        var HalfX = Settings.Size.X * 0.5f;
        var HalfZ = Settings.Size.Y * 0.5f;
        var HalfY = Settings.VolumeHeight * 0.5f;

        var VolumeMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var VolumeMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (var Corner = 0; Corner < 8; Corner++)
        {
            var LocalCorner = new Vector3(
                (Corner & 1) != 0 ? HalfX : -HalfX,
                (Corner & 2) != 0 ? HalfY : -HalfY,
                (Corner & 4) != 0 ? HalfZ : -HalfZ);
            var WorldCorner = Vector3.Transform(LocalCorner, Matrix);
            VolumeMin = Vector3.Min(VolumeMin, WorldCorner);
            VolumeMax = Vector3.Max(VolumeMax, WorldCorner);
        }

        var ScaleX = new Vector3(Matrix.M11, Matrix.M12, Matrix.M13).Length();
        var ScaleZ = new Vector3(Matrix.M31, Matrix.M32, Matrix.M33).Length();
        var WorldCellSize = MathF.Max((Settings.Size.X / Columns) * ScaleX, (Settings.Size.Y / Rows) * ScaleZ);
        var QueryMarginXZ = Settings.AgentRadius + WorldCellSize;
        var QueryMin = new Vector3(VolumeMin.X - QueryMarginXZ, VolumeMin.Y - Settings.StepHeight, VolumeMin.Z - QueryMarginXZ);
        var QueryMax = new Vector3(VolumeMax.X + QueryMarginXZ, VolumeMax.Y + Settings.AgentHeight, VolumeMax.Z + QueryMarginXZ);

        var MaxSlopeRadians = Settings.MaxSlopeDegrees * (MathF.PI / 180f);
        var MinNormalY = MathF.Cos(MaxSlopeRadians) - 1e-4f;
        var MaxSlopeTan = MathF.Tan(MaxSlopeRadians);

        var AllTriangles = new List<NavSourceTriangle>(64);
        for (var ShapeIndex = 0; ShapeIndex < WalkableShapes.Length; ShapeIndex++)
        {
            WalkableShapes[ShapeIndex].AppendWorldTriangles(AllTriangles, QueryMin, QueryMax);
        }

        var WalkableTriangles = new List<NavSourceTriangle>(AllTriangles.Count);
        for (var TriIndex = 0; TriIndex < AllTriangles.Count; TriIndex++)
        {
            var Tri = AllTriangles[TriIndex];
            if (Tri.Normal.Y >= MinNormalY)
            {
                WalkableTriangles.Add(Tri);
            }
        }

        if (WalkableTriangles.Count == 0)
        {
            return NavMeshData.Empty(Settings, Fingerprint);
        }

        // Bucket walkable triangles onto the surface-local XZ cell grid.
        var CellCount = Columns * Rows;
        var CellBuckets = new List<int>?[CellCount];
        for (var TriIndex = 0; TriIndex < WalkableTriangles.Count; TriIndex++)
        {
            var Tri = WalkableTriangles[TriIndex];
            var L0 = Vector3.Transform(Tri.V0, Inverse);
            var L1 = Vector3.Transform(Tri.V1, Inverse);
            var L2 = Vector3.Transform(Tri.V2, Inverse);
            var LocalMinX = MathF.Min(L0.X, MathF.Min(L1.X, L2.X));
            var LocalMaxX = MathF.Max(L0.X, MathF.Max(L1.X, L2.X));
            var LocalMinZ = MathF.Min(L0.Z, MathF.Min(L1.Z, L2.Z));
            var LocalMaxZ = MathF.Max(L0.Z, MathF.Max(L1.Z, L2.Z));

            if (LocalMaxX < -HalfX - 1e-3f || LocalMinX > HalfX + 1e-3f ||
                LocalMaxZ < -HalfZ - 1e-3f || LocalMinZ > HalfZ + 1e-3f)
            {
                continue;
            }

            var MinCol = Math.Clamp((int)MathF.Floor(((LocalMinX / Settings.Size.X) + 0.5f) * Columns) - 1, 0, Columns - 1);
            var MaxCol = Math.Clamp((int)MathF.Floor(((LocalMaxX / Settings.Size.X) + 0.5f) * Columns) + 1, 0, Columns - 1);
            var MinRow = Math.Clamp((int)MathF.Floor(((LocalMinZ / Settings.Size.Y) + 0.5f) * Rows) - 1, 0, Rows - 1);
            var MaxRow = Math.Clamp((int)MathF.Floor(((LocalMaxZ / Settings.Size.Y) + 0.5f) * Rows) + 1, 0, Rows - 1);

            for (var Row = MinRow; Row <= MaxRow; Row++)
            {
                var RowBase = Row * Columns;
                for (var Col = MinCol; Col <= MaxCol; Col++)
                {
                    var BucketIndex = RowBase + Col;
                    var Bucket = CellBuckets[BucketIndex];
                    if (Bucket is null)
                    {
                        Bucket = new List<int>(4);
                        CellBuckets[BucketIndex] = Bucket;
                    }
                    Bucket.Add(TriIndex);
                }
            }
        }

        // Sample multi-level walkable spans per cell and filter by obstacle + headroom clearance.
        var CellSpans = new List<BakedSpan>?[CellCount];
        var AllSpans = new List<BakedSpan>(CellCount);
        var RawHits = new List<RawSpanHit>(8);
        var MergedHits = new List<RawSpanHit>(8);
        var SeamFootLift = MathF.Min(0.15f, Settings.AgentRadius * (1f / MathF.Max(MinNormalY, 0.2f) - 1f) + 0.02f);
        var MaxAllowedFootLift = MathF.Max(0.02f, Settings.AgentHeight - 2f * Settings.AgentRadius - 0.01f);

        for (var Row = 0; Row < Rows; Row++)
        {
            var LocalZ = ((Row + 0.5f) / Rows - 0.5f) * Settings.Size.Y;
            for (var Col = 0; Col < Columns; Col++)
            {
                var CellIndex = Row * Columns + Col;
                var Bucket = CellBuckets[CellIndex];
                if (Bucket is null || Bucket.Count == 0)
                {
                    continue;
                }

                var LocalX = ((Col + 0.5f) / Columns - 0.5f) * Settings.Size.X;
                var WorldBase = Vector3.Transform(new Vector3(LocalX, 0f, LocalZ), Matrix);
                RawHits.Clear();

                for (var ItemIndex = 0; ItemIndex < Bucket.Count; ItemIndex++)
                {
                    var Tri = WalkableTriangles[Bucket[ItemIndex]];
                    if (WorldBase.X < Tri.BoundsMin.X - 1e-3f || WorldBase.X > Tri.BoundsMax.X + 1e-3f ||
                        WorldBase.Z < Tri.BoundsMin.Z - 1e-3f || WorldBase.Z > Tri.BoundsMax.Z + 1e-3f)
                    {
                        continue;
                    }
                    var HitOk = TrySampleTriangleHeightXZ(Tri, WorldBase.X, WorldBase.Z, out var SampleY);
                    if (!HitOk)
                    {
                        continue;
                    }
                    if (SampleY < VolumeMin.Y - 1e-3f || SampleY > VolumeMax.Y + 1e-3f)
                    {
                        continue;
                    }
                    RawHits.Add(new RawSpanHit(SampleY, Tri.Normal));
                }

                if (RawHits.Count == 0)
                {
                    continue;
                }

                RawHits.Sort(CompareRawSpanHits);
                MergedHits.Clear();
                var ClusterBest = RawHits[0];
                for (var HitIndex = 1; HitIndex < RawHits.Count; HitIndex++)
                {
                    var Candidate = RawHits[HitIndex];
                    if (Candidate.Y - ClusterBest.Y <= SpanMergeEpsilon)
                    {
                        ClusterBest = Candidate;
                    }
                    else
                    {
                        MergedHits.Add(ClusterBest);
                        ClusterBest = Candidate;
                    }
                }
                MergedHits.Add(ClusterBest);

                List<BakedSpan>? ValidSpans = null;
                for (var SpanIdx = 0; SpanIdx < MergedHits.Count; SpanIdx++)
                {
                    var Hit = MergedHits[SpanIdx];
                    if (SpanIdx + 1 < MergedHits.Count)
                    {
                        var NextHit = MergedHits[SpanIdx + 1];
                        if (NextHit.Y - Hit.Y < Settings.AgentHeight - 1e-3f)
                        {
                            continue;
                        }
                    }

                    var Position = new Vector3(WorldBase.X, Hit.Y, WorldBase.Z);
                    var SlopeFootLift = Settings.AgentRadius * (1f / MathF.Max(Hit.Normal.Y, 0.2f) - 1f) + 0.02f;
                    var RawFootLift = MathF.Max(Settings.StepHeight + 0.005f, MathF.Max(SlopeFootLift, SeamFootLift));
                    var FootClearance = MathF.Min(RawFootLift, MaxAllowedFootLift);

                    var Clear = CollisionSnapshot.IsPointCapsuleClear(
                        ObstacleShapes,
                        Position,
                        Settings.AgentRadius,
                        Settings.AgentHeight,
                        FootClearance);
                    if (!Clear)
                    {
                        continue;
                    }

                    var Span = new BakedSpan(AllSpans.Count, Col, Row, Position, Hit.Normal, FootClearance);
                    AllSpans.Add(Span);
                    ValidSpans ??= new List<BakedSpan>(2);
                    ValidSpans.Add(Span);
                }

                if (ValidSpans is not null && ValidSpans.Count > 0)
                {
                    CellSpans[CellIndex] = ValidSpans;
                }
            }
        }

        if (AllSpans.Count == 0)
        {
            return NavMeshData.Empty(Settings, Fingerprint);
        }

        // Emit connected 3D quads/triangles across 2x2 neighborhoods with partial diagonal corner handling.
        var ConnectionCache = new Dictionary<long, bool>(AllSpans.Count * 4);
        var UsedSpans = new bool[AllSpans.Count];
        var EmittedTriangles = new List<(Vector3 V0, Vector3 V1, Vector3 V2)>(AllSpans.Count);
        var QuadCols = Math.Max(0, Columns - 1);
        var QuadRows = Math.Max(0, Rows - 1);
        var CellQuads = QuadCols > 0 && QuadRows > 0
            ? new List<GridQuad>?[QuadCols * QuadRows]
            : Array.Empty<List<GridQuad>?>();

        bool AreConnected(BakedSpan First, BakedSpan Second)
        {
            var MinId = Math.Min(First.Id, Second.Id);
            var MaxId = Math.Max(First.Id, Second.Id);
            var PairKey = ((long)MinId << 32) | (uint)MaxId;
            var CachedFound = ConnectionCache.TryGetValue(PairKey, out var CachedResult);
            if (CachedFound)
            {
                return CachedResult;
            }
            var Connected = EvaluateSpanConnection(First, Second, Settings, MaxSlopeTan, ObstacleShapes);
            ConnectionCache[PairKey] = Connected;
            return Connected;
        }

        for (var Row = 0; Row < QuadRows; Row++)
        {
            for (var Col = 0; Col < QuadCols; Col++)
            {
                var S00List = CellSpans[Row * Columns + Col];
                var S10List = CellSpans[Row * Columns + (Col + 1)];
                var S11List = CellSpans[(Row + 1) * Columns + (Col + 1)];
                var S01List = CellSpans[(Row + 1) * Columns + Col];

                var NonEmptyCorners = (S00List is not null ? 1 : 0) +
                    (S10List is not null ? 1 : 0) +
                    (S11List is not null ? 1 : 0) +
                    (S01List is not null ? 1 : 0);
                if (NonEmptyCorners < 3)
                {
                    continue;
                }

                EmitBlockTriangles(
                    Col,
                    Row,
                    QuadCols,
                    S00List,
                    S10List,
                    S11List,
                    S01List,
                    AreConnected,
                    UsedSpans,
                    CellQuads,
                    EmittedTriangles);
            }
        }

        // Fallback for isolated 1-cell-wide walkable strips (e.g. narrow planks with CellSize == width).
        var HalfStepX = (Settings.Size.X / Columns) * 0.5f;
        var HalfStepZ = (Settings.Size.Y / Rows) * 0.5f;
        for (var SpanIndex = 0; SpanIndex < AllSpans.Count; SpanIndex++)
        {
            if (UsedSpans[SpanIndex])
            {
                continue;
            }
            var Span = AllSpans[SpanIndex];
            if (HasUsedConnectedNeighbor(Span, CellSpans, Columns, Rows, UsedSpans, AreConnected))
            {
                continue;
            }
            EmitSingleCellFallbackQuad(Span, Matrix, HalfStepX, HalfStepZ, Settings.Size, Columns, Rows, EmittedTriangles);
        }

        // Greedily merge coplanar connected grid quads into maximal 4-corner rectangles before welding.
        var EmittedPolygons = new List<Vector3[]>(EmittedTriangles.Count + 32);
        MergeMaximalCoplanarRectangles(CellQuads, QuadCols, QuadRows, EmittedPolygons);
        for (var TriIndex = 0; TriIndex < EmittedTriangles.Count; TriIndex++)
        {
            var Tri = EmittedTriangles[TriIndex];
            EmittedPolygons.Add(new[]
            {
                Tri.V0,
                Tri.V1,
                Tri.V2,
            });
        }

        if (EmittedPolygons.Count == 0)
        {
            return NavMeshData.Empty(Settings, Fingerprint);
        }

        // Weld vertices, resolve T-junctions, merge coplanar convex polygons, and compute portal adjacency.
        return BuildMergedNavMesh(EmittedPolygons, Settings, Fingerprint);
    }

    private static bool EvaluateSpanConnection(
        BakedSpan First,
        BakedSpan Second,
        NavMeshBakeSettings Settings,
        float MaxSlopeTan,
        ShapeGeometry[] ObstacleShapes)
    {
        var DeltaX = Second.Position.X - First.Position.X;
        var DeltaY = MathF.Abs(Second.Position.Y - First.Position.Y);
        var DeltaZ = Second.Position.Z - First.Position.Z;
        var HorizDist = MathF.Sqrt(DeltaX * DeltaX + DeltaZ * DeltaZ);
        var BothFlat = First.Normal.Y > FlatNormalThreshold && Second.Normal.Y > FlatNormalThreshold;
        var MaxDeltaY = BothFlat
            ? Settings.StepHeight + 0.02f
            : MathF.Max(Settings.StepHeight + 0.02f, HorizDist * MaxSlopeTan + 0.06f);
        if (DeltaY > MaxDeltaY)
        {
            return false;
        }
        var EdgeFootClearance = MathF.Max(First.FootClearance, Second.FootClearance);
        return CollisionSnapshot.IsCapsuleClear(
            ObstacleShapes,
            First.Position,
            Second.Position,
            Settings.AgentRadius,
            Settings.AgentHeight,
            EdgeFootClearance);
    }

    private static void EmitBlockTriangles(
        int Col,
        int Row,
        int QuadCols,
        List<BakedSpan>? S00List,
        List<BakedSpan>? S10List,
        List<BakedSpan>? S11List,
        List<BakedSpan>? S01List,
        Func<BakedSpan, BakedSpan, bool> AreConnected,
        bool[] UsedSpans,
        List<GridQuad>?[] CellQuads,
        List<(Vector3 V0, Vector3 V1, Vector3 V2)> Output)
    {
        var Nodes = new List<(int Corner, BakedSpan Span)>(8);
        AddCornerSpans(Nodes, 0, S00List);
        AddCornerSpans(Nodes, 1, S10List);
        AddCornerSpans(Nodes, 2, S11List);
        AddCornerSpans(Nodes, 3, S01List);

        var NodeCount = Nodes.Count;
        var Visited = new bool[NodeCount];
        var Queue = new int[NodeCount];

        for (var StartNode = 0; StartNode < NodeCount; StartNode++)
        {
            if (Visited[StartNode])
            {
                continue;
            }
            var Head = 0;
            var Tail = 0;
            Visited[StartNode] = true;
            Queue[Tail++] = StartNode;

            var ComponentNodes = new List<(int Corner, BakedSpan Span)>(4);
            while (Head < Tail)
            {
                var CurrentIndex = Queue[Head++];
                var Current = Nodes[CurrentIndex];
                ComponentNodes.Add(Current);

                for (var OtherIndex = 0; OtherIndex < NodeCount; OtherIndex++)
                {
                    if (Visited[OtherIndex])
                    {
                        continue;
                    }
                    var Other = Nodes[OtherIndex];
                    if (!AreCornersCardinal(Current.Corner, Other.Corner))
                    {
                        continue;
                    }
                    if (AreConnected(Current.Span, Other.Span))
                    {
                        Visited[OtherIndex] = true;
                        Queue[Tail++] = OtherIndex;
                    }
                }
            }

            if (ComponentNodes.Count < 3)
            {
                continue;
            }

            var MeanY = 0f;
            for (var Index = 0; Index < ComponentNodes.Count; Index++)
            {
                MeanY += ComponentNodes[Index].Span.Position.Y;
            }
            MeanY /= ComponentNodes.Count;

            BakedSpan?[] Picked = new BakedSpan?[4];
            for (var Index = 0; Index < ComponentNodes.Count; Index++)
            {
                var Entry = ComponentNodes[Index];
                var Existing = Picked[Entry.Corner];
                if (Existing is null ||
                    MathF.Abs(Entry.Span.Position.Y - MeanY) < MathF.Abs(Existing.Position.Y - MeanY))
                {
                    Picked[Entry.Corner] = Entry.Span;
                }
            }

            var S00 = Picked[0];
            var S10 = Picked[1];
            var S11 = Picked[2];
            var S01 = Picked[3];

            var PresentCount = (S00 is not null ? 1 : 0) +
                (S10 is not null ? 1 : 0) +
                (S11 is not null ? 1 : 0) +
                (S01 is not null ? 1 : 0);

            if (PresentCount == 4)
            {
                var E00_10 = AreConnected(S00!, S10!);
                var E10_11 = AreConnected(S10!, S11!);
                var E11_01 = AreConnected(S11!, S01!);
                var E01_00 = AreConnected(S01!, S00!);

                if (E00_10 && E10_11 && E11_01 && E01_00)
                {
                    var Diag00_11Clear = AreConnected(S00!, S11!);
                    var Diag01_10Clear = AreConnected(S01!, S10!);

                    if (Diag00_11Clear && Diag01_10Clear)
                    {
                        var QuadCross = Vector3.Cross(S01!.Position - S00!.Position, S11!.Position - S00!.Position);
                        var QuadCrossLenSq = QuadCross.LengthSquared();
                        if (float.IsFinite(QuadCrossLenSq) && QuadCrossLenSq > 1e-8f)
                        {
                            var QuadNormal = QuadCross / MathF.Sqrt(QuadCrossLenSq);
                            if (QuadNormal.Y < 0f)
                            {
                                QuadNormal = -QuadNormal;
                            }
                            var QuadPlaneD = -Vector3.Dot(QuadNormal, S00!.Position);
                            var CornerPlaneError = MathF.Abs(Vector3.Dot(QuadNormal, S10!.Position) + QuadPlaneD);
                            if (CornerPlaneError <= CoplanarPlaneTolerance && QuadNormal.Y > 1e-4f)
                            {
                                var QuadIndex = Row * QuadCols + Col;
                                var QuadList = CellQuads[QuadIndex];
                                if (QuadList is null)
                                {
                                    QuadList = new List<GridQuad>(2);
                                    CellQuads[QuadIndex] = QuadList;
                                }
                                QuadList.Add(new GridQuad(S00!, S10!, S11!, S01!, QuadNormal, QuadPlaneD));
                                MarkUsed(UsedSpans, S00!, S10!, S11!, S01!);
                                continue;
                            }
                        }
                    }

                    var Prefer00_11 = MathF.Abs(S00!.Position.Y - S11!.Position.Y) <=
                        MathF.Abs(S01!.Position.Y - S10!.Position.Y);

                    if ((Prefer00_11 && Diag00_11Clear) || (!Diag01_10Clear && Diag00_11Clear))
                    {
                        Output.Add((S00!.Position, S01!.Position, S11!.Position));
                        Output.Add((S00!.Position, S11!.Position, S10!.Position));
                        MarkUsed(UsedSpans, S00!, S10!, S11!, S01!);
                    }
                    else if (Diag01_10Clear)
                    {
                        Output.Add((S00!.Position, S01!.Position, S10!.Position));
                        Output.Add((S10!.Position, S01!.Position, S11!.Position));
                        MarkUsed(UsedSpans, S00!, S10!, S11!, S01!);
                    }
                    continue;
                }

                // 4 corners present in component but one cardinal edge is blocked: emit valid partial corner triangle(s).
                if (E01_00 && E11_01 && AreConnected(S00!, S11!))
                {
                    Output.Add((S00!.Position, S01!.Position, S11!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                }
                else if (E00_10 && E10_11 && AreConnected(S00!, S11!))
                {
                    Output.Add((S00!.Position, S11!.Position, S10!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
                else if (E01_00 && E00_10 && AreConnected(S01!, S10!))
                {
                    Output.Add((S00!.Position, S01!.Position, S10!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
                else if (E10_11 && E11_01 && AreConnected(S01!, S10!))
                {
                    Output.Add((S01!.Position, S11!.Position, S10!.Position));
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
                continue;
            }

            if (PresentCount == 3)
            {
                if (S00 is null && AreConnected(S10!, S11!) && AreConnected(S11!, S01!) && AreConnected(S10!, S01!))
                {
                    Output.Add((S01!.Position, S11!.Position, S10!.Position));
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
                else if (S10 is null && AreConnected(S00!, S01!) && AreConnected(S01!, S11!) && AreConnected(S00!, S11!))
                {
                    Output.Add((S00!.Position, S01!.Position, S11!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                }
                else if (S11 is null && AreConnected(S00!, S01!) && AreConnected(S00!, S10!) && AreConnected(S01!, S10!))
                {
                    Output.Add((S00!.Position, S01!.Position, S10!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S01!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
                else if (S01 is null && AreConnected(S00!, S10!) && AreConnected(S10!, S11!) && AreConnected(S00!, S11!))
                {
                    Output.Add((S00!.Position, S11!.Position, S10!.Position));
                    UsedSpans[S00!.Id] = true;
                    UsedSpans[S11!.Id] = true;
                    UsedSpans[S10!.Id] = true;
                }
            }
        }
    }

    private static bool HasUsedConnectedNeighbor(
        BakedSpan Span,
        List<BakedSpan>?[] CellSpans,
        int Columns,
        int Rows,
        bool[] UsedSpans,
        Func<BakedSpan, BakedSpan, bool> AreConnected)
    {
        for (var DRow = -1; DRow <= 1; DRow++)
        {
            var NextRow = Span.Row + DRow;
            if (NextRow < 0 || NextRow >= Rows)
            {
                continue;
            }
            for (var DCol = -1; DCol <= 1; DCol++)
            {
                if (DCol == 0 && DRow == 0)
                {
                    continue;
                }
                var NextCol = Span.Col + DCol;
                if (NextCol < 0 || NextCol >= Columns)
                {
                    continue;
                }
                var Neighbors = CellSpans[NextRow * Columns + NextCol];
                if (Neighbors is null)
                {
                    continue;
                }
                for (var Index = 0; Index < Neighbors.Count; Index++)
                {
                    var Neighbor = Neighbors[Index];
                    if (UsedSpans[Neighbor.Id] && AreConnected(Span, Neighbor))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static void EmitSingleCellFallbackQuad(
        BakedSpan Span,
        Matrix4x4 Matrix,
        float HalfStepX,
        float HalfStepZ,
        Vector2 Size,
        int Columns,
        int Rows,
        List<(Vector3 V0, Vector3 V1, Vector3 V2)> Output)
    {
        var CenterLocalX = ((Span.Col + 0.5f) / Columns - 0.5f) * Size.X;
        var CenterLocalZ = ((Span.Row + 0.5f) / Rows - 0.5f) * Size.Y;

        var P00 = ProjectToSpanPlane(Vector3.Transform(new Vector3(CenterLocalX - HalfStepX, 0f, CenterLocalZ - HalfStepZ), Matrix), Span);
        var P10 = ProjectToSpanPlane(Vector3.Transform(new Vector3(CenterLocalX + HalfStepX, 0f, CenterLocalZ - HalfStepZ), Matrix), Span);
        var P11 = ProjectToSpanPlane(Vector3.Transform(new Vector3(CenterLocalX + HalfStepX, 0f, CenterLocalZ + HalfStepZ), Matrix), Span);
        var P01 = ProjectToSpanPlane(Vector3.Transform(new Vector3(CenterLocalX - HalfStepX, 0f, CenterLocalZ + HalfStepZ), Matrix), Span);

        Output.Add((P00, P01, P11));
        Output.Add((P00, P11, P10));
    }

    private static Vector3 ProjectToSpanPlane(Vector3 WorldXZ, BakedSpan Span)
    {
        var SafeNormalY = MathF.Max(Span.Normal.Y, 0.2f);
        var Dx = WorldXZ.X - Span.Position.X;
        var Dz = WorldXZ.Z - Span.Position.Z;
        var Y = Span.Position.Y - (Span.Normal.X * Dx + Span.Normal.Z * Dz) / SafeNormalY;
        return new Vector3(WorldXZ.X, Y, WorldXZ.Z);
    }

    private static void MergeMaximalCoplanarRectangles(
        List<GridQuad>?[] CellQuads,
        int QuadCols,
        int QuadRows,
        List<Vector3[]> Output)
    {
        for (var Row = 0; Row < QuadRows; Row++)
        {
            for (var Col = 0; Col < QuadCols; Col++)
            {
                var Bucket = CellQuads[Row * QuadCols + Col];
                if (Bucket is null)
                {
                    continue;
                }

                for (var BucketIndex = 0; BucketIndex < Bucket.Count; BucketIndex++)
                {
                    var Seed = Bucket[BucketIndex];
                    if (Seed.Merged)
                    {
                        continue;
                    }

                    var FirstRow = new List<GridQuad>(8)
                    {
                        Seed,
                    };
                    var Width = 1;
                    while (Col + Width < QuadCols)
                    {
                        var Prev = FirstRow[Width - 1];
                        var RightBucket = CellQuads[Row * QuadCols + (Col + Width)];
                        var Next = FindRightCoplanarQuad(RightBucket, Prev, Seed.Normal, Seed.PlaneD);
                        if (Next is null)
                        {
                            break;
                        }
                        FirstRow.Add(Next);
                        Width++;
                    }

                    var AllRows = new List<List<GridQuad>>(8)
                    {
                        FirstRow,
                    };
                    var Height = 1;
                    while (Row + Height < QuadRows)
                    {
                        var PrevRow = AllRows[Height - 1];
                        var CandidateRow = new List<GridQuad>(Width);
                        var RowComplete = true;
                        for (var Dx = 0; Dx < Width; Dx++)
                        {
                            var BelowBucket = CellQuads[(Row + Height) * QuadCols + (Col + Dx)];
                            var LeftNeighbor = Dx > 0 ? CandidateRow[Dx - 1] : null;
                            var Below = FindBelowCoplanarQuad(BelowBucket, PrevRow[Dx], LeftNeighbor, Seed.Normal, Seed.PlaneD);
                            if (Below is null)
                            {
                                RowComplete = false;
                                break;
                            }
                            CandidateRow.Add(Below);
                        }
                        if (!RowComplete)
                        {
                            break;
                        }
                        AllRows.Add(CandidateRow);
                        Height++;
                    }

                    for (var R = 0; R < AllRows.Count; R++)
                    {
                        var CurrentRow = AllRows[R];
                        for (var C = 0; C < CurrentRow.Count; C++)
                        {
                            CurrentRow[C].Merged = true;
                        }
                    }

                    var TopLeft = AllRows[0][0].S00.Position;
                    var BotLeft = AllRows[Height - 1][0].S01.Position;
                    var BotRight = AllRows[Height - 1][Width - 1].S11.Position;
                    var TopRight = AllRows[0][Width - 1].S10.Position;
                    Output.Add(new[]
                    {
                        TopLeft,
                        BotLeft,
                        BotRight,
                        TopRight,
                    });
                }
            }
        }
    }

    private static GridQuad? FindRightCoplanarQuad(
        List<GridQuad>? Bucket,
        GridQuad LeftQuad,
        Vector3 PlaneNormal,
        float PlaneD)
    {
        if (Bucket is null)
        {
            return null;
        }
        for (var Index = 0; Index < Bucket.Count; Index++)
        {
            var Candidate = Bucket[Index];
            if (Candidate.Merged)
            {
                continue;
            }
            if (Candidate.S00.Id == LeftQuad.S10.Id &&
                Candidate.S01.Id == LeftQuad.S11.Id &&
                IsQuadCoplanarWithPlane(Candidate, PlaneNormal, PlaneD))
            {
                return Candidate;
            }
        }
        return null;
    }

    private static GridQuad? FindBelowCoplanarQuad(
        List<GridQuad>? Bucket,
        GridQuad AboveQuad,
        GridQuad? LeftQuad,
        Vector3 PlaneNormal,
        float PlaneD)
    {
        if (Bucket is null)
        {
            return null;
        }
        for (var Index = 0; Index < Bucket.Count; Index++)
        {
            var Candidate = Bucket[Index];
            if (Candidate.Merged)
            {
                continue;
            }
            if (Candidate.S00.Id != AboveQuad.S01.Id || Candidate.S10.Id != AboveQuad.S11.Id)
            {
                continue;
            }
            if (LeftQuad is not null &&
                (Candidate.S00.Id != LeftQuad.S10.Id || Candidate.S01.Id != LeftQuad.S11.Id))
            {
                continue;
            }
            if (IsQuadCoplanarWithPlane(Candidate, PlaneNormal, PlaneD))
            {
                return Candidate;
            }
        }
        return null;
    }

    private static bool IsQuadCoplanarWithPlane(GridQuad Quad, Vector3 PlaneNormal, float PlaneD)
    {
        if (Vector3.Dot(Quad.Normal, PlaneNormal) < CoplanarNormalDotMin)
        {
            return false;
        }
        return MathF.Abs(Vector3.Dot(PlaneNormal, Quad.S00.Position) + PlaneD) <= CoplanarPlaneTolerance &&
            MathF.Abs(Vector3.Dot(PlaneNormal, Quad.S10.Position) + PlaneD) <= CoplanarPlaneTolerance &&
            MathF.Abs(Vector3.Dot(PlaneNormal, Quad.S11.Position) + PlaneD) <= CoplanarPlaneTolerance &&
            MathF.Abs(Vector3.Dot(PlaneNormal, Quad.S01.Position) + PlaneD) <= CoplanarPlaneTolerance;
    }

    private static NavMeshData BuildMergedNavMesh(
        List<Vector3[]> RawPolygons,
        NavMeshBakeSettings Settings,
        string Fingerprint)
    {
        // Step 1: Deterministic spatial vertex welding.
        var WeldedVertices = new List<Vector3>(RawPolygons.Count * 2);
        var WeldMap = new Dictionary<(long X, long Y, long Z), int>(RawPolygons.Count * 2);

        int WeldVertex(Vector3 Position)
        {
            var Key = (
                (long)MathF.Round(Position.X * WeldScale),
                (long)MathF.Round(Position.Y * WeldScale),
                (long)MathF.Round(Position.Z * WeldScale));
            var Found = WeldMap.TryGetValue(Key, out var ExistingIndex);
            if (Found)
            {
                return ExistingIndex;
            }
            var NewIndex = WeldedVertices.Count;
            WeldedVertices.Add(Position);
            WeldMap.Add(Key, NewIndex);
            return NewIndex;
        }

        // Step 2: Build initial CCW (+Y upward) polygon list.
        var WorkingPolygons = new List<MutablePolygon>(RawPolygons.Count);
        for (var PolyIndex = 0; PolyIndex < RawPolygons.Count; PolyIndex++)
        {
            var Raw = RawPolygons[PolyIndex];
            var Verts = new List<int>(Raw.Length);
            for (var Index = 0; Index < Raw.Length; Index++)
            {
                var WeldedIndex = WeldVertex(Raw[Index]);
                if (Verts.Count == 0 || Verts[Verts.Count - 1] != WeldedIndex)
                {
                    Verts.Add(WeldedIndex);
                }
            }
            if (Verts.Count >= 2 && Verts[Verts.Count - 1] == Verts[0])
            {
                Verts.RemoveAt(Verts.Count - 1);
            }
            if (Verts.Count < 3)
            {
                continue;
            }

            var NormalSum = Vector3.Zero;
            var P0 = WeldedVertices[Verts[0]];
            for (var Index = 1; Index + 1 < Verts.Count; Index++)
            {
                NormalSum += Vector3.Cross(WeldedVertices[Verts[Index]] - P0, WeldedVertices[Verts[Index + 1]] - P0);
            }
            var LenSq = NormalSum.LengthSquared();
            if (!float.IsFinite(LenSq) || LenSq <= 1e-8f)
            {
                continue;
            }
            if (NormalSum.Y < 0f)
            {
                Verts.Reverse();
                NormalSum = -NormalSum;
            }
            if (NormalSum.Y <= 1e-6f)
            {
                continue;
            }
            var Normal = NormalSum / MathF.Sqrt(LenSq);
            var PlaneD = -Vector3.Dot(Normal, WeldedVertices[Verts[0]]);
            WorkingPolygons.Add(new MutablePolygon(Verts, Normal, PlaneD));
        }

        if (WorkingPolygons.Count == 0)
        {
            return NavMeshData.Empty(Settings, Fingerprint);
        }

        // Step 3: Split edges at touching corner vertices so adjacent rectangles/triangles share exact twin half-edges.
        SplitTJunctions(WorkingPolygons, WeldedVertices);

        // Step 4: Build vertex usage counts and directed half-edge map for coplanar convex polygon merging.
        var VertexUseCount = new int[WeldedVertices.Count];
        var HalfEdges = new Dictionary<long, int>(WorkingPolygons.Count * 4);
        for (var PolyIndex = 0; PolyIndex < WorkingPolygons.Count; PolyIndex++)
        {
            var Poly = WorkingPolygons[PolyIndex];
            RegisterPolygonTopology(PolyIndex, Poly.Vertices, VertexUseCount, HalfEdges);
        }

        // Step 4: Deterministic coplanar convex polygon merging without T-junctions.
        for (var Pass = 0; Pass < MaxMergePasses; Pass++)
        {
            var MergedAny = false;
            for (var PolyIndex = 0; PolyIndex < WorkingPolygons.Count; PolyIndex++)
            {
                var Poly = WorkingPolygons[PolyIndex];
                if (!Poly.Active)
                {
                    continue;
                }

                var Count = Poly.Vertices.Count;
                for (var EdgeIndex = 0; EdgeIndex < Count; EdgeIndex++)
                {
                    var A = Poly.Vertices[EdgeIndex];
                    var B = Poly.Vertices[(EdgeIndex + 1) % Count];
                    var TwinKey = HalfEdgeKey(B, A);
                    var HasTwin = HalfEdges.TryGetValue(TwinKey, out var NeighborIndex);
                    if (!HasTwin || NeighborIndex < 0 || NeighborIndex == PolyIndex)
                    {
                        continue;
                    }
                    var Neighbor = WorkingPolygons[NeighborIndex];
                    if (!Neighbor.Active)
                    {
                        continue;
                    }
                    if (!ArePolygonsCoplanar(Poly, Neighbor, WeldedVertices))
                    {
                        continue;
                    }
                    var NeighborEdgeIndex = FindDirectedEdge(Neighbor.Vertices, B, A);
                    if (NeighborEdgeIndex < 0)
                    {
                        continue;
                    }
                    var CandidateVertices = TryBuildMergedConvexLoop(
                        Poly.Vertices,
                        EdgeIndex,
                        Neighbor.Vertices,
                        NeighborEdgeIndex,
                        Poly.Normal,
                        WeldedVertices,
                        VertexUseCount);
                    if (CandidateVertices is null)
                    {
                        continue;
                    }

                    // Ensure no half-edge in the merged loop conflicts with any third polygon.
                    if (WouldCreateNonManifoldEdge(CandidateVertices, PolyIndex, NeighborIndex, HalfEdges))
                    {
                        continue;
                    }

                    UnregisterPolygonTopology(PolyIndex, Poly.Vertices, VertexUseCount, HalfEdges);
                    UnregisterPolygonTopology(NeighborIndex, Neighbor.Vertices, VertexUseCount, HalfEdges);

                    Neighbor.Active = false;
                    Poly.Vertices = CandidateVertices;
                    Poly.Normal = ComputePolygonNormal(CandidateVertices, WeldedVertices, Poly.Normal);
                    Poly.PlaneD = -Vector3.Dot(Poly.Normal, WeldedVertices[CandidateVertices[0]]);

                    RegisterPolygonTopology(PolyIndex, Poly.Vertices, VertexUseCount, HalfEdges);
                    MergedAny = true;
                    break;
                }
            }

            if (!MergedAny)
            {
                break;
            }
        }

        // Step 5: Compact active vertices and polygons, then compute final half-edge portal graph.
        var OldToNewVertex = new int[WeldedVertices.Count];
        Array.Fill(OldToNewVertex, -1);
        var FinalVertices = new List<Vector3>(WeldedVertices.Count);
        var ActivePolygons = new List<MutablePolygon>(WorkingPolygons.Count);

        for (var PolyIndex = 0; PolyIndex < WorkingPolygons.Count; PolyIndex++)
        {
            var Poly = WorkingPolygons[PolyIndex];
            if (!Poly.Active)
            {
                continue;
            }
            ActivePolygons.Add(Poly);
            for (var Index = 0; Index < Poly.Vertices.Count; Index++)
            {
                var OldVert = Poly.Vertices[Index];
                if (OldToNewVertex[OldVert] < 0)
                {
                    OldToNewVertex[OldVert] = FinalVertices.Count;
                    FinalVertices.Add(WeldedVertices[OldVert]);
                }
            }
        }

        var FinalPolyCount = ActivePolygons.Count;
        var FinalVertexIndices = new int[FinalPolyCount][];
        var FinalHalfEdges = new Dictionary<long, int>(FinalPolyCount * 4);

        for (var PolyIndex = 0; PolyIndex < FinalPolyCount; PolyIndex++)
        {
            var Source = ActivePolygons[PolyIndex].Vertices;
            var Mapped = new int[Source.Count];
            for (var Index = 0; Index < Source.Count; Index++)
            {
                Mapped[Index] = OldToNewVertex[Source[Index]];
            }
            FinalVertexIndices[PolyIndex] = Mapped;

            for (var EdgeIndex = 0; EdgeIndex < Mapped.Length; EdgeIndex++)
            {
                var V0 = Mapped[EdgeIndex];
                var V1 = Mapped[(EdgeIndex + 1) % Mapped.Length];
                var Key = HalfEdgeKey(V0, V1);
                if (FinalHalfEdges.ContainsKey(Key))
                {
                    FinalHalfEdges[Key] = AmbiguousHalfEdge;
                }
                else
                {
                    FinalHalfEdges[Key] = PolyIndex;
                }
            }
        }

        var MeshBoundsMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var MeshBoundsMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        var FinalPolygons = new NavMeshPolygon[FinalPolyCount];
        var FinalVerticesArray = FinalVertices.ToArray();

        for (var PolyIndex = 0; PolyIndex < FinalPolyCount; PolyIndex++)
        {
            var Indices = FinalVertexIndices[PolyIndex];
            var Count = Indices.Length;
            var Neighbors = new int[Count];
            var Portals = new List<NavMeshPortal>(Count);

            var PolyMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var PolyMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            var CentroidSum = Vector3.Zero;

            for (var Index = 0; Index < Count; Index++)
            {
                var Vertex = FinalVerticesArray[Indices[Index]];
                CentroidSum += Vertex;
                PolyMin = Vector3.Min(PolyMin, Vertex);
                PolyMax = Vector3.Max(PolyMax, Vertex);
            }

            var Centroid = CentroidSum / Count;
            var Normal = ComputePolygonNormal(Indices, FinalVerticesArray, ActivePolygons[PolyIndex].Normal);

            for (var EdgeIndex = 0; EdgeIndex < Count; EdgeIndex++)
            {
                var V0 = Indices[EdgeIndex];
                var V1 = Indices[(EdgeIndex + 1) % Count];
                var TwinKey = HalfEdgeKey(V1, V0);
                var HasTwin = FinalHalfEdges.TryGetValue(TwinKey, out var NeighborIndex);
                if (HasTwin && NeighborIndex >= 0 && NeighborIndex != PolyIndex)
                {
                    Neighbors[EdgeIndex] = NeighborIndex;
                }
                else
                {
                    Neighbors[EdgeIndex] = -1;
                }
            }

            // Combine maximal contiguous runs of half-edges bordering the same neighbor into one full-span portal.
            var StartOffset = 0;
            for (var EdgeIndex = 0; EdgeIndex < Count; EdgeIndex++)
            {
                if (Neighbors[EdgeIndex] != Neighbors[(EdgeIndex - 1 + Count) % Count])
                {
                    StartOffset = EdgeIndex;
                    break;
                }
            }

            var Step = 0;
            while (Step < Count)
            {
                var EdgeStart = (StartOffset + Step) % Count;
                var Neighbor = Neighbors[EdgeStart];
                if (Neighbor < 0)
                {
                    Step++;
                    continue;
                }
                var RunLength = 1;
                while (Step + RunLength < Count && Neighbors[(StartOffset + Step + RunLength) % Count] == Neighbor)
                {
                    RunLength++;
                }
                var RunEnd = (StartOffset + Step + RunLength - 1) % Count;
                // For CCW (+Y normal) polygons, looking across EdgeStart..RunEnd into Neighbor puts RunEnd+1 on Left and EdgeStart on Right.
                var LeftVertex = Indices[(RunEnd + 1) % Count];
                var RightVertex = Indices[EdgeStart];
                Portals.Add(new NavMeshPortal(Neighbor, LeftVertex, RightVertex));
                Step += RunLength;
            }

            MeshBoundsMin = Vector3.Min(MeshBoundsMin, PolyMin);
            MeshBoundsMax = Vector3.Max(MeshBoundsMax, PolyMax);

            FinalPolygons[PolyIndex] = new NavMeshPolygon(
                PolyIndex,
                Indices,
                Normal,
                Centroid,
                PolyMin,
                PolyMax,
                Neighbors,
                Portals.ToArray());
        }

        return new NavMeshData(
            FinalVerticesArray,
            FinalPolygons,
            MeshBoundsMin,
            MeshBoundsMax,
            Settings,
            Fingerprint);
    }

    private static void SplitTJunctions(List<MutablePolygon> Polygons, List<Vector3> Vertices)
    {
        var TolSq = TJunctionTolerance * TJunctionTolerance;
        var VertexCount = Vertices.Count;
        var Splits = new List<(float T, int VertexIndex)>(8);

        for (var PolyIndex = 0; PolyIndex < Polygons.Count; PolyIndex++)
        {
            var Poly = Polygons[PolyIndex];
            var Source = Poly.Vertices;
            var Count = Source.Count;
            List<int>? Rebuilt = null;

            for (var EdgeIndex = 0; EdgeIndex < Count; EdgeIndex++)
            {
                var A = Source[EdgeIndex];
                var B = Source[(EdgeIndex + 1) % Count];
                var PosA = Vertices[A];
                var PosB = Vertices[B];
                var Seg = PosB - PosA;
                var SegLenSq = Seg.LengthSquared();
                if (SegLenSq <= 1e-10f)
                {
                    if (Rebuilt is not null)
                    {
                        Rebuilt.Add(A);
                    }
                    continue;
                }

                var MinX = MathF.Min(PosA.X, PosB.X) - TJunctionTolerance;
                var MaxX = MathF.Max(PosA.X, PosB.X) + TJunctionTolerance;
                var MinY = MathF.Min(PosA.Y, PosB.Y) - TJunctionTolerance;
                var MaxY = MathF.Max(PosA.Y, PosB.Y) + TJunctionTolerance;
                var MinZ = MathF.Min(PosA.Z, PosB.Z) - TJunctionTolerance;
                var MaxZ = MathF.Max(PosA.Z, PosB.Z) + TJunctionTolerance;

                Splits.Clear();
                for (var CandidateIndex = 0; CandidateIndex < VertexCount; CandidateIndex++)
                {
                    if (CandidateIndex == A || CandidateIndex == B)
                    {
                        continue;
                    }
                    var PosV = Vertices[CandidateIndex];
                    if (PosV.X < MinX || PosV.X > MaxX ||
                        PosV.Y < MinY || PosV.Y > MaxY ||
                        PosV.Z < MinZ || PosV.Z > MaxZ)
                    {
                        continue;
                    }
                    var T = Vector3.Dot(PosV - PosA, Seg) / SegLenSq;
                    if (T <= 1e-4f || T >= 1f - 1e-4f)
                    {
                        continue;
                    }
                    var Projection = PosA + Seg * T;
                    if (Vector3.DistanceSquared(PosV, Projection) <= TolSq && !Source.Contains(CandidateIndex))
                    {
                        Splits.Add((T, CandidateIndex));
                    }
                }

                if (Splits.Count > 0)
                {
                    if (Rebuilt is null)
                    {
                        Rebuilt = new List<int>(Count + Splits.Count + 4);
                        for (var CopyIndex = 0; CopyIndex < EdgeIndex; CopyIndex++)
                        {
                            Rebuilt.Add(Source[CopyIndex]);
                        }
                    }
                    Rebuilt.Add(A);
                    Splits.Sort((First, Second) => First.T.CompareTo(Second.T));
                    for (var SplitIdx = 0; SplitIdx < Splits.Count; SplitIdx++)
                    {
                        Rebuilt.Add(Splits[SplitIdx].VertexIndex);
                    }
                }
                else if (Rebuilt is not null)
                {
                    Rebuilt.Add(A);
                }
            }

            if (Rebuilt is not null)
            {
                Poly.Vertices = Rebuilt;
            }
        }
    }

    private static bool ArePolygonsCoplanar(MutablePolygon First, MutablePolygon Second, List<Vector3> Vertices)
    {
        if (Vector3.Dot(First.Normal, Second.Normal) < CoplanarNormalDotMin)
        {
            return false;
        }
        for (var Index = 0; Index < Second.Vertices.Count; Index++)
        {
            var Dist = MathF.Abs(Vector3.Dot(First.Normal, Vertices[Second.Vertices[Index]]) + First.PlaneD);
            if (Dist > CoplanarPlaneTolerance)
            {
                return false;
            }
        }
        return true;
    }

    private static List<int>? TryBuildMergedConvexLoop(
        List<int> First,
        int FirstEdgeIndex,
        List<int> Second,
        int SecondEdgeIndex,
        Vector3 Normal,
        List<Vector3> Vertices,
        int[] VertexUseCount)
    {
        var FirstCount = First.Count;
        var SecondCount = Second.Count;
        var Merged = new List<int>(FirstCount + SecondCount - 2);

        for (var Step = 0; Step < FirstCount; Step++)
        {
            Merged.Add(First[(FirstEdgeIndex + 1 + Step) % FirstCount]);
        }
        for (var Step = 2; Step < SecondCount; Step++)
        {
            Merged.Add(Second[(SecondEdgeIndex + Step) % SecondCount]);
        }

        // Reject merges that share more than one edge (would create duplicate vertices or holes).
        for (var Outer = 0; Outer < Merged.Count; Outer++)
        {
            for (var Inner = Outer + 1; Inner < Merged.Count; Inner++)
            {
                if (Merged[Outer] == Merged[Inner])
                {
                    return null;
                }
            }
        }

        // Safely simplify collinear vertices ONLY if used exclusively by First & Second (no T-junctions possible).
        var JunctionA = First[FirstEdgeIndex];
        var JunctionB = First[(FirstEdgeIndex + 1) % FirstCount];
        SimplifyCollinearJunctionVertex(Merged, JunctionA, Vertices, VertexUseCount);
        SimplifyCollinearJunctionVertex(Merged, JunctionB, Vertices, VertexUseCount);

        if (Merged.Count < 3 || Merged.Count > MaxMergedPolygonVertices)
        {
            return null;
        }

        // Verify convexity and positive area.
        var AreaNormalSum = Vector3.Zero;
        var Pivot = Vertices[Merged[0]];
        for (var Index = 0; Index < Merged.Count; Index++)
        {
            var Prev = Vertices[Merged[(Index - 1 + Merged.Count) % Merged.Count]];
            var Curr = Vertices[Merged[Index]];
            var Next = Vertices[Merged[(Index + 1) % Merged.Count]];
            var Turn = Vector3.Cross(Curr - Prev, Next - Curr);
            if (Vector3.Dot(Turn, Normal) < -1e-5f || Turn.Y < -1e-5f)
            {
                return null;
            }
            if (Index >= 1 && Index + 1 < Merged.Count)
            {
                AreaNormalSum += Vector3.Cross(Curr - Pivot, Next - Pivot);
            }
        }
        if (AreaNormalSum.LengthSquared() <= 1e-8f || AreaNormalSum.Y <= 1e-6f)
        {
            return null;
        }
        return Merged;
    }

    private static void SimplifyCollinearJunctionVertex(
        List<int> Loop,
        int VertexIndex,
        List<Vector3> Vertices,
        int[] VertexUseCount)
    {
        if (Loop.Count <= 3 || VertexUseCount[VertexIndex] != 2)
        {
            return;
        }
        var PositionInLoop = Loop.IndexOf(VertexIndex);
        if (PositionInLoop < 0)
        {
            return;
        }
        var Prev = Vertices[Loop[(PositionInLoop - 1 + Loop.Count) % Loop.Count]];
        var Curr = Vertices[VertexIndex];
        var Next = Vertices[Loop[(PositionInLoop + 1) % Loop.Count]];
        var Edge1 = Curr - Prev;
        var Edge2 = Next - Curr;
        var Len1Sq = Edge1.LengthSquared();
        var Len2Sq = Edge2.LengthSquared();
        if (Len1Sq <= 1e-10f || Len2Sq <= 1e-10f)
        {
            Loop.RemoveAt(PositionInLoop);
            return;
        }
        var CrossSq = Vector3.Cross(Edge1, Edge2).LengthSquared();
        if (CrossSq <= 1e-6f * Len1Sq * Len2Sq && Vector3.Dot(Edge1, Edge2) > 0f)
        {
            Loop.RemoveAt(PositionInLoop);
        }
    }

    private static bool WouldCreateNonManifoldEdge(
        List<int> Candidate,
        int FirstPolyIndex,
        int SecondPolyIndex,
        Dictionary<long, int> HalfEdges)
    {
        for (var EdgeIndex = 0; EdgeIndex < Candidate.Count; EdgeIndex++)
        {
            var Key = HalfEdgeKey(Candidate[EdgeIndex], Candidate[(EdgeIndex + 1) % Candidate.Count]);
            var Exists = HalfEdges.TryGetValue(Key, out var Owner);
            if (Exists && Owner != FirstPolyIndex && Owner != SecondPolyIndex)
            {
                return true;
            }
        }
        return false;
    }

    private static void RegisterPolygonTopology(
        int PolyIndex,
        List<int> Vertices,
        int[] VertexUseCount,
        Dictionary<long, int> HalfEdges)
    {
        for (var Index = 0; Index < Vertices.Count; Index++)
        {
            VertexUseCount[Vertices[Index]]++;
            var V0 = Vertices[Index];
            var V1 = Vertices[(Index + 1) % Vertices.Count];
            var Key = HalfEdgeKey(V0, V1);
            if (HalfEdges.ContainsKey(Key))
            {
                HalfEdges[Key] = AmbiguousHalfEdge;
            }
            else
            {
                HalfEdges[Key] = PolyIndex;
            }
        }
    }

    private static void UnregisterPolygonTopology(
        int PolyIndex,
        List<int> Vertices,
        int[] VertexUseCount,
        Dictionary<long, int> HalfEdges)
    {
        for (var Index = 0; Index < Vertices.Count; Index++)
        {
            VertexUseCount[Vertices[Index]]--;
            var V0 = Vertices[Index];
            var V1 = Vertices[(Index + 1) % Vertices.Count];
            var Key = HalfEdgeKey(V0, V1);
            var Found = HalfEdges.TryGetValue(Key, out var Existing);
            if (Found && Existing == PolyIndex)
            {
                HalfEdges.Remove(Key);
            }
        }
    }

    private static int FindDirectedEdge(List<int> Vertices, int StartVertex, int EndVertex)
    {
        for (var Index = 0; Index < Vertices.Count; Index++)
        {
            if (Vertices[Index] == StartVertex && Vertices[(Index + 1) % Vertices.Count] == EndVertex)
            {
                return Index;
            }
        }
        return -1;
    }

    private static Vector3 ComputePolygonNormal(IReadOnlyList<int> VertexIndices, IReadOnlyList<Vector3> Vertices, Vector3 Fallback)
    {
        var NormalSum = Vector3.Zero;
        var V0 = Vertices[VertexIndices[0]];
        for (var Index = 1; Index + 1 < VertexIndices.Count; Index++)
        {
            var V1 = Vertices[VertexIndices[Index]];
            var V2 = Vertices[VertexIndices[Index + 1]];
            NormalSum += Vector3.Cross(V1 - V0, V2 - V0);
        }
        var LenSq = NormalSum.LengthSquared();
        if (!float.IsFinite(LenSq) || LenSq <= 1e-12f)
        {
            return Fallback;
        }
        var Normal = NormalSum / MathF.Sqrt(LenSq);
        return Normal.Y < 0f ? -Normal : Normal;
    }

    private static bool TrySampleTriangleHeightXZ(in NavSourceTriangle Tri, float WorldX, float WorldZ, out float HeightY)
    {
        var X0 = Tri.V0.X;
        var Z0 = Tri.V0.Z;
        var X1 = Tri.V1.X;
        var Z1 = Tri.V1.Z;
        var X2 = Tri.V2.X;
        var Z2 = Tri.V2.Z;

        var Denominator = (Z1 - Z2) * (X0 - X2) + (X2 - X1) * (Z0 - Z2);
        if (MathF.Abs(Denominator) <= 1e-10f)
        {
            HeightY = 0f;
            return false;
        }

        var InvDenom = 1f / Denominator;
        var W0 = ((Z1 - Z2) * (WorldX - X2) + (X2 - X1) * (WorldZ - Z2)) * InvDenom;
        var W1 = ((Z2 - Z0) * (WorldX - X2) + (X0 - X2) * (WorldZ - Z2)) * InvDenom;
        var W2 = 1f - W0 - W1;

        if (W0 < -BarycentricEpsilon || W1 < -BarycentricEpsilon || W2 < -BarycentricEpsilon)
        {
            HeightY = 0f;
            return false;
        }

        HeightY = W0 * Tri.V0.Y + W1 * Tri.V1.Y + W2 * Tri.V2.Y;
        return float.IsFinite(HeightY);
    }

    private static void AddCornerSpans(List<(int Corner, BakedSpan Span)> Nodes, int Corner, List<BakedSpan>? Spans)
    {
        if (Spans is null)
        {
            return;
        }
        for (var Index = 0; Index < Spans.Count; Index++)
        {
            Nodes.Add((Corner, Spans[Index]));
        }
    }

    private static bool AreCornersCardinal(int CornerA, int CornerB)
    {
        if (CornerA == CornerB)
        {
            return false;
        }
        // Corners: 0=(0,0), 1=(1,0), 2=(1,1), 3=(0,1). Opposite pairs are (0,2) and (1,3).
        return ((CornerA ^ CornerB) & 1) == 1;
    }

    private static void MarkUsed(bool[] UsedSpans, BakedSpan S00, BakedSpan S10, BakedSpan S11, BakedSpan S01)
    {
        UsedSpans[S00.Id] = true;
        UsedSpans[S10.Id] = true;
        UsedSpans[S11.Id] = true;
        UsedSpans[S01.Id] = true;
    }

    private static long HalfEdgeKey(int StartVertex, int EndVertex)
    {
        return ((long)StartVertex << 32) | (uint)EndVertex;
    }

    private static int CompareRawSpanHits(RawSpanHit Left, RawSpanHit Right)
    {
        var Primary = Left.Y.CompareTo(Right.Y);
        if (Primary != 0)
        {
            return Primary;
        }
        return Right.Normal.Y.CompareTo(Left.Normal.Y);
    }

    private static NavSurfaceMode ReadMode(JsonObject State)
    {
        var Node = State["Mode"] as JsonValue;
        if (Node is null)
        {
            return NavSurfaceMode.PlanarGrid;
        }
        if (Node.GetValueKind() == JsonValueKind.String)
        {
            var Text = Node.GetValue<string>();
            var Parsed = Enum.TryParse<NavSurfaceMode>(Text, false, out var Mode);
            if (Parsed && Enum.IsDefined(typeof(NavSurfaceMode), Mode))
            {
                return Mode;
            }
        }
        return NavSurfaceMode.PlanarGrid;
    }

    private static float ReadFloatOrDefault(JsonObject State, string FieldName, float DefaultValue)
    {
        var Node = State[FieldName] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.Number)
        {
            return DefaultValue;
        }
        var Parsed = Node.TryGetValue<float>(out var Value);
        return Parsed && float.IsFinite(Value) ? Value : DefaultValue;
    }

    private static uint ReadUIntOrDefault(JsonObject State, string FieldName, uint DefaultValue)
    {
        var Node = State[FieldName] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.Number)
        {
            return DefaultValue;
        }
        var Parsed = Node.TryGetValue<uint>(out var Value);
        return Parsed ? Value : DefaultValue;
    }

    private readonly record struct RawSpanHit(float Y, Vector3 Normal);

    private sealed class BakedSpan
    {
        internal readonly int Id;
        internal readonly int Col;
        internal readonly int Row;
        internal readonly Vector3 Position;
        internal readonly Vector3 Normal;
        internal readonly float FootClearance;

        internal BakedSpan(int Id, int Col, int Row, Vector3 Position, Vector3 Normal, float FootClearance)
        {
            this.Id = Id;
            this.Col = Col;
            this.Row = Row;
            this.Position = Position;
            this.Normal = Normal;
            this.FootClearance = FootClearance;
        }
    }

    private sealed class GridQuad
    {
        internal readonly BakedSpan S00;
        internal readonly BakedSpan S10;
        internal readonly BakedSpan S11;
        internal readonly BakedSpan S01;
        internal readonly Vector3 Normal;
        internal readonly float PlaneD;
        internal bool Merged;

        internal GridQuad(
            BakedSpan S00,
            BakedSpan S10,
            BakedSpan S11,
            BakedSpan S01,
            Vector3 Normal,
            float PlaneD)
        {
            this.S00 = S00;
            this.S10 = S10;
            this.S11 = S11;
            this.S01 = S01;
            this.Normal = Normal;
            this.PlaneD = PlaneD;
        }
    }

    private sealed class MutablePolygon
    {
        internal bool Active = true;
        internal List<int> Vertices;
        internal Vector3 Normal;
        internal float PlaneD;

        internal MutablePolygon(List<int> Vertices, Vector3 Normal, float PlaneD)
        {
            this.Vertices = Vertices;
            this.Normal = Normal;
            this.PlaneD = PlaneD;
        }
    }
}
