using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Physics;

namespace SharpEngine.Spatial;

public sealed record CollisionHit(string EntityId, string ComponentId, float Distance,
    Vector3 Point, Vector3 Normal, int Layer, bool IsTrigger);

public sealed record ColliderDescription(string EntityId, string ComponentId, string TypeId,
    int Layer, bool IsTrigger, bool BlocksNavigation, uint CollisionMask = uint.MaxValue);

/// <summary>Immutable, derived queries over one committed runtime revision.</summary>
public sealed class CollisionSnapshot
{
    private readonly ShapeGeometry[] Shapes;
    private readonly PhysicsLayerMatrix LayerMatrixValue;

    public ulong Revision
    {
        get;
    }

    public PhysicsLayerMatrix LayerMatrix
    {
        get
        {
            return LayerMatrixValue.Clone();
        }
    }

    public IReadOnlyList<ColliderDescription> Colliders
    {
        get
        {
            return Array.AsReadOnly(Shapes.Select(Shape => Shape.Description).ToArray());
        }
    }

    internal CollisionSnapshot(SpatialScene Scene, ulong Revision, PhysicsLayerMatrix? LayerMatrix = null)
    {
        this.Revision = Revision;
        LayerMatrixValue = LayerMatrix is null ? PhysicsLayerMatrix.CreateDefault() : LayerMatrix.Clone();
        foreach (var Component in Scene.Data.Entities.Where(Entity => Scene.Active.Contains(Entity.EntityId))
            .SelectMany(Entity => Entity.Components).Where(Component => Component.Enabled &&
                IsSupportedCollider(Component.TypeId)))
        {
            Scene.Registry.ValidateState(Scene.Registry.Find(Component.TypeId)!, Component.State);
        }
        Shapes = Scene.Data.Entities.Where(Entity => Scene.Active.Contains(Entity.EntityId))
            .SelectMany(Entity => Entity.Components.Where(Component => Component.Enabled &&
                IsSupportedCollider(Component.TypeId))
                .Select(Component => new ShapeGeometry(Entity.EntityId, Component, Scene.Matrices[Entity.EntityId], Scene.Assets)))
            .OrderBy(Shape => Shape.Description.ComponentId, StringComparer.Ordinal).ToArray();
    }

    private static bool IsSupportedCollider(string TypeId)
    {
        return TypeId is "engine.box-collider" or "engine.sphere-collider" or "engine.capsule-collider" or "engine.mesh-collider";
    }

    public IReadOnlyList<CollisionHit> RaycastAll(Vector3 Origin, Vector3 Direction, float MaxDistance,
        uint LayerMask = uint.MaxValue, bool IncludeTriggers = false, string? IgnoreEntityId = null,
        int QueryLayer = -1)
    {
        SpatialScene.RequireFinite(Origin);
        SpatialScene.RequireFinite(Direction);
        if (Direction.LengthSquared() <= 0 || !float.IsFinite(Direction.LengthSquared()) ||
            !float.IsFinite(MaxDistance) || MaxDistance < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Direction), "Ray requires a nonzero direction and finite nonnegative distance.");
        }
        Direction = Vector3.Normalize(Direction);
        var Hits = new List<CollisionHit>();
        foreach (var Shape in Filter(LayerMask, IncludeTriggers, IgnoreEntityId, QueryLayer))
        {
            var Hit = Shape.Raycast(Origin, Direction, MaxDistance);
            if (Hit is not null)
            {
                Hits.Add(Hit);
            }
        }
        return Hits.OrderBy(Hit => Hit.Distance).ThenBy(Hit => Hit.ComponentId, StringComparer.Ordinal).ToArray();
    }

    public CollisionHit? Raycast(Vector3 Origin, Vector3 Direction, float MaxDistance,
        uint LayerMask = uint.MaxValue, bool IncludeTriggers = false, string? IgnoreEntityId = null,
        int QueryLayer = -1)
    {
        return RaycastAll(Origin, Direction, MaxDistance, LayerMask, IncludeTriggers, IgnoreEntityId, QueryLayer).FirstOrDefault();
    }

    public IReadOnlyList<ColliderDescription> OverlapSphere(Vector3 Center, float Radius,
        uint LayerMask = uint.MaxValue, bool IncludeTriggers = false, string? IgnoreEntityId = null,
        int QueryLayer = -1)
    {
        SpatialScene.RequireFinite(Center);
        if (!float.IsFinite(Radius) || Radius < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Radius));
        }
        Vector3 Support(Vector3 Direction) { return Center + Vector3.Normalize(Direction) * Radius; }
        return Filter(LayerMask, IncludeTriggers, IgnoreEntityId, QueryLayer).Where(Shape => Shape.Intersects(Support))
            .Select(Shape => Shape.Description).ToArray();
    }

    public IReadOnlyList<ColliderDescription> OverlapShape(string ComponentId,
        uint LayerMask = uint.MaxValue, bool IncludeTriggers = false)
    {
        var Source = Shapes.SingleOrDefault(Shape => Shape.Description.ComponentId == ComponentId)
            ?? throw new ArgumentException("Collider is absent or inactive in this snapshot.", nameof(ComponentId));
        return Filter(LayerMask, IncludeTriggers, null, -1)
            .Where(Shape => Shape != Source &&
                LayerMatrixValue.CanCollide(
                    Source.Description.Layer,
                    Source.Description.CollisionMask,
                    Shape.Description.Layer,
                    Shape.Description.CollisionMask) &&
                Source.IntersectsShape(Shape))
            .Select(Shape => Shape.Description).ToArray();
    }

    private IEnumerable<ShapeGeometry> Filter(uint LayerMask, bool IncludeTriggers, string? IgnoreEntityId, int QueryLayer)
    {
        if (QueryLayer >= PhysicsLayerMatrix.LayerCount)
        {
            throw new ArgumentOutOfRangeException(nameof(QueryLayer), "QueryLayer must be negative (ignored) or within [0, 31].");
        }
        return Shapes.Where(Shape =>
            (LayerMask & (1u << Shape.Description.Layer)) != 0u &&
            (QueryLayer < 0 ||
                (LayerMatrixValue.CanLayersCollide(QueryLayer, Shape.Description.Layer) &&
                 (Shape.Description.CollisionMask & (1u << QueryLayer)) != 0u)) &&
            (IncludeTriggers || !Shape.Description.IsTrigger) &&
            Shape.Description.EntityId != IgnoreEntityId);
    }

    internal ShapeGeometry[] Obstacles(uint LayerMask, string? IgnoreEntityId)
    {
        return Filter(LayerMask, false, IgnoreEntityId, -1).Where(Shape => Shape.Description.BlocksNavigation).ToArray();
    }

    internal ShapeGeometry[] WalkableShapes(uint WalkableMask, string? IgnoreEntityId)
    {
        return Filter(WalkableMask, false, IgnoreEntityId, -1)
            .Where(Shape => Shape.Description.TypeId is "engine.box-collider" or "engine.mesh-collider")
            .ToArray();
    }

    internal static bool IsCapsuleClear(
        ShapeGeometry[] ObstacleShapes,
        Vector3 FeetStart,
        Vector3 FeetEnd,
        float Radius,
        float Height,
        float FootClearance)
    {
        if (ObstacleShapes.Length == 0)
        {
            return true;
        }
        var TopOffset = MathF.Max(Radius, Height - Radius);
        var BottomOffset = MathF.Min(TopOffset, FootClearance + Radius);
        var SweptMin = new Vector3(
            MathF.Min(FeetStart.X, FeetEnd.X) - Radius,
            MathF.Min(FeetStart.Y, FeetEnd.Y) + BottomOffset - Radius,
            MathF.Min(FeetStart.Z, FeetEnd.Z) - Radius);
        var SweptMax = new Vector3(
            MathF.Max(FeetStart.X, FeetEnd.X) + Radius,
            MathF.Max(FeetStart.Y, FeetEnd.Y) + TopOffset + Radius,
            MathF.Max(FeetStart.Z, FeetEnd.Z) + Radius);
        var Tolerance = ConvexDistance.ContactTolerance;

        Vector3 Support(Vector3 Direction)
        {
            var Base = Vector3.Dot(FeetStart, Direction) >= Vector3.Dot(FeetEnd, Direction) ? FeetStart : FeetEnd;
            var CapOffset = Direction.Y >= 0f ? TopOffset : BottomOffset;
            var LenSq = Direction.LengthSquared();
            var UnitDir = LenSq > 1e-16f ? Direction / MathF.Sqrt(LenSq) : Vector3.UnitY;
            return Base + Vector3.UnitY * CapOffset + UnitDir * Radius;
        }

        for (var Index = 0; Index < ObstacleShapes.Length; Index++)
        {
            var Shape = ObstacleShapes[Index];
            if (Shape.BoundsMax.X < SweptMin.X - Tolerance || Shape.BoundsMin.X > SweptMax.X + Tolerance ||
                Shape.BoundsMax.Y < SweptMin.Y - Tolerance || Shape.BoundsMin.Y > SweptMax.Y + Tolerance ||
                Shape.BoundsMax.Z < SweptMin.Z - Tolerance || Shape.BoundsMin.Z > SweptMax.Z + Tolerance)
            {
                continue;
            }
            if (Shape.Intersects(Support))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool IsPointCapsuleClear(
        ShapeGeometry[] ObstacleShapes,
        Vector3 Feet,
        float Radius,
        float Height,
        float FootClearance)
    {
        return IsCapsuleClear(ObstacleShapes, Feet, Feet, Radius, Height, FootClearance);
    }
}

internal readonly record struct NavSourceTriangle(
    Vector3 V0,
    Vector3 V1,
    Vector3 V2,
    Vector3 Normal,
    Vector3 BoundsMin,
    Vector3 BoundsMax,
    string ComponentId,
    string EntityId);

internal sealed class ShapeGeometry
{
    internal readonly ColliderDescription Description;
    internal readonly string Fingerprint;
    private readonly Matrix4x4 Matrix;
    private readonly Matrix4x4 Inverse;
    private readonly Vector3 Center;
    private readonly Vector3 HalfSize;
    private readonly float Radius;
    private readonly float HalfSegment;
    private readonly PhysicsMeshBvh? MeshBvh;
    private readonly bool DoubleSided;
    private readonly Vector3 Minimum;
    private readonly Vector3 Maximum;

    internal Vector3 BoundsMin
    {
        get
        {
            return Minimum;
        }
    }

    internal Vector3 BoundsMax
    {
        get
        {
            return Maximum;
        }
    }

    internal ShapeGeometry(string EntityId, ComponentRecord Component, Matrix4x4 Matrix, AssetRegistry? Assets)
    {
        var State = Component.State;
        var CollisionMask = State.ContainsKey("CollisionMask")
            ? State["CollisionMask"]!.GetValue<uint>()
            : uint.MaxValue;
        Description = new(EntityId, Component.ComponentId, Component.TypeId, State["Layer"]!.GetValue<int>(),
            State["IsTrigger"]!.GetValue<bool>(), State["BlocksNavigation"]!.GetValue<bool>(), CollisionMask);
        this.Matrix = Matrix;
        var Invertible = Matrix4x4.Invert(Matrix, out Inverse);
        if (!Invertible || !SpatialScene.IsFinite(Inverse))
        {
            throw new InvalidOperationException($"COLLIDER_TRANSFORM: {Component.ComponentId} has a singular world transform.");
        }
        Center = SpatialScene.Vector(State, "Center");
        if (Component.TypeId == "engine.mesh-collider")
        {
            var MeshId = State["Mesh"]?.GetValue<string>();
            DoubleSided = State["DoubleSided"]!.GetValue<bool>();
            MeshBvh = PhysicsMeshBvhCache.Resolve(Assets, MeshId);
            if (MeshBvh is not null)
            {
                var LocalMin = MeshBvh.BoundsMin + Center;
                var LocalMax = MeshBvh.BoundsMax + Center;
                var WorldMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var WorldMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                for (var Corner = 0; Corner < 8; Corner++)
                {
                    var LocalCorner = new Vector3(
                        (Corner & 1) != 0 ? LocalMax.X : LocalMin.X,
                        (Corner & 2) != 0 ? LocalMax.Y : LocalMin.Y,
                        (Corner & 4) != 0 ? LocalMax.Z : LocalMin.Z);
                    var WorldCorner = Vector3.Transform(LocalCorner, Matrix);
                    WorldMin = Vector3.Min(WorldMin, WorldCorner);
                    WorldMax = Vector3.Max(WorldMax, WorldCorner);
                }
                Minimum = WorldMin;
                Maximum = WorldMax;
            }
            else
            {
                Minimum = Vector3.Zero;
                Maximum = Vector3.Zero;
            }
            SpatialScene.RequireFinite(Minimum);
            SpatialScene.RequireFinite(Maximum);
            Fingerprint = Component.ToJson().ToJsonString() +
                SpatialScene.Json(Matrix).ToJsonString() +
                (MeshBvh?.GeometryFingerprint ?? string.Empty);
            return;
        }

        HalfSize = Component.TypeId == "engine.box-collider" ? SpatialScene.Vector(State, "Size") / 2 : Vector3.Zero;
        Radius = Component.TypeId == "engine.box-collider" ? 0 : State["Radius"]!.GetValue<float>();
        HalfSegment = Component.TypeId == "engine.capsule-collider" ? State["Height"]!.GetValue<float>() / 2 - Radius : 0;
        Minimum = new(Support(-Vector3.UnitX).X, Support(-Vector3.UnitY).Y, Support(-Vector3.UnitZ).Z);
        Maximum = new(Support(Vector3.UnitX).X, Support(Vector3.UnitY).Y, Support(Vector3.UnitZ).Z);
        SpatialScene.RequireFinite(Minimum);
        SpatialScene.RequireFinite(Maximum);
        Fingerprint = Component.ToJson().ToJsonString() + SpatialScene.Json(Matrix).ToJsonString();
    }

    internal Vector3 Support(Vector3 Direction)
    {
        var Local = Vector3.TransformNormal(Direction, Matrix4x4.Transpose(Matrix));
        Vector3 Point;
        if (Description.TypeId == "engine.box-collider")
        {
            Point = new(MathF.CopySign(HalfSize.X, Local.X), MathF.CopySign(HalfSize.Y, Local.Y), MathF.CopySign(HalfSize.Z, Local.Z));
        }
        else
        {
            Point = Vector3.Normalize(Local) * Radius;
            Point.Y += MathF.CopySign(HalfSegment, Local.Y);
        }
        return Vector3.Transform(Center + Point, Matrix);
    }

    internal bool IntersectsShape(ShapeGeometry Other)
    {
        var ThisIsMesh = Description.TypeId == "engine.mesh-collider";
        var OtherIsMesh = Other.Description.TypeId == "engine.mesh-collider";
        if (!ThisIsMesh && !OtherIsMesh)
        {
            return Intersects(Other.Support);
        }
        if (ThisIsMesh && !OtherIsMesh)
        {
            return Intersects(Other.Support);
        }
        if (!ThisIsMesh && OtherIsMesh)
        {
            return Other.Intersects(Support);
        }
        return IntersectsMeshMesh(Other);
    }

    internal bool Intersects(Func<Vector3, Vector3> Other)
    {
        if (Description.TypeId == "engine.mesh-collider")
        {
            return IntersectsMeshWithConvex(Other);
        }
        var Tolerance = ConvexDistance.ContactTolerance;
        if (Other(Vector3.UnitX).X < Minimum.X - Tolerance || Other(-Vector3.UnitX).X > Maximum.X + Tolerance ||
            Other(Vector3.UnitY).Y < Minimum.Y - Tolerance || Other(-Vector3.UnitY).Y > Maximum.Y + Tolerance ||
            Other(Vector3.UnitZ).Z < Minimum.Z - Tolerance || Other(-Vector3.UnitZ).Z > Maximum.Z + Tolerance)
        {
            return false;
        }
        return ConvexDistance.Intersects(Support, Other);
    }

    private bool IntersectsMeshWithConvex(Func<Vector3, Vector3> Other)
    {
        if (MeshBvh is null || MeshBvh.TriangleCount == 0)
        {
            return false;
        }

        var Tolerance = ConvexDistance.ContactTolerance;
        var OtherMin = new Vector3(Other(-Vector3.UnitX).X, Other(-Vector3.UnitY).Y, Other(-Vector3.UnitZ).Z);
        var OtherMax = new Vector3(Other(Vector3.UnitX).X, Other(Vector3.UnitY).Y, Other(Vector3.UnitZ).Z);
        if (OtherMax.X < Minimum.X - Tolerance || OtherMin.X > Maximum.X + Tolerance ||
            OtherMax.Y < Minimum.Y - Tolerance || OtherMin.Y > Maximum.Y + Tolerance ||
            OtherMax.Z < Minimum.Z - Tolerance || OtherMin.Z > Maximum.Z + Tolerance)
        {
            return false;
        }

        TransformWorldAabbToLocal(OtherMin, OtherMax, out var LocalMin, out var LocalMax);
        var CandidateTriangles = new List<int>(16);
        MeshBvh.QueryAabb(LocalMin, LocalMax, CandidateTriangles);
        if (CandidateTriangles.Count == 0)
        {
            return false;
        }

        for (var Index = 0; Index < CandidateTriangles.Count; Index++)
        {
            var Tri = MeshBvh.GetTriangle(CandidateTriangles[Index]);
            var W0 = Vector3.Transform(Tri.V0 + Center, Matrix);
            var W1 = Vector3.Transform(Tri.V1 + Center, Matrix);
            var W2 = Vector3.Transform(Tri.V2 + Center, Matrix);
            var TriMin = Vector3.Min(W0, Vector3.Min(W1, W2));
            var TriMax = Vector3.Max(W0, Vector3.Max(W1, W2));
            if (OtherMax.X < TriMin.X - Tolerance || OtherMin.X > TriMax.X + Tolerance ||
                OtherMax.Y < TriMin.Y - Tolerance || OtherMin.Y > TriMax.Y + Tolerance ||
                OtherMax.Z < TriMin.Z - Tolerance || OtherMin.Z > TriMax.Z + Tolerance)
            {
                continue;
            }
            Vector3 TriangleSupport(Vector3 Direction)
            {
                return SupportTriangle(W0, W1, W2, Direction);
            }
            if (ConvexDistance.Intersects(TriangleSupport, Other))
            {
                return true;
            }
        }
        return false;
    }

    private bool IntersectsMeshMesh(ShapeGeometry Other)
    {
        if (MeshBvh is null || Other.MeshBvh is null || MeshBvh.TriangleCount == 0 || Other.MeshBvh.TriangleCount == 0)
        {
            return false;
        }

        var Tolerance = ConvexDistance.ContactTolerance;
        if (Other.Maximum.X < Minimum.X - Tolerance || Other.Minimum.X > Maximum.X + Tolerance ||
            Other.Maximum.Y < Minimum.Y - Tolerance || Other.Minimum.Y > Maximum.Y + Tolerance ||
            Other.Maximum.Z < Minimum.Z - Tolerance || Other.Minimum.Z > Maximum.Z + Tolerance)
        {
            return false;
        }

        var OverlapMin = Vector3.Max(Minimum, Other.Minimum);
        var OverlapMax = Vector3.Min(Maximum, Other.Maximum);

        TransformWorldAabbToLocal(OverlapMin, OverlapMax, out var LocalMinA, out var LocalMaxA);
        Other.TransformWorldAabbToLocal(OverlapMin, OverlapMax, out var LocalMinB, out var LocalMaxB);

        var TrisA = new List<int>(16);
        var TrisB = new List<int>(16);
        MeshBvh.QueryAabb(LocalMinA, LocalMaxA, TrisA);
        Other.MeshBvh.QueryAabb(LocalMinB, LocalMaxB, TrisB);

        for (var IndexA = 0; IndexA < TrisA.Count; IndexA++)
        {
            var TriA = MeshBvh.GetTriangle(TrisA[IndexA]);
            var A0 = Vector3.Transform(TriA.V0 + Center, Matrix);
            var A1 = Vector3.Transform(TriA.V1 + Center, Matrix);
            var A2 = Vector3.Transform(TriA.V2 + Center, Matrix);
            var AMin = Vector3.Min(A0, Vector3.Min(A1, A2));
            var AMax = Vector3.Max(A0, Vector3.Max(A1, A2));

            Vector3 SupportA(Vector3 Direction)
            {
                return SupportTriangle(A0, A1, A2, Direction);
            }

            for (var IndexB = 0; IndexB < TrisB.Count; IndexB++)
            {
                var TriB = Other.MeshBvh.GetTriangle(TrisB[IndexB]);
                var B0 = Vector3.Transform(TriB.V0 + Other.Center, Other.Matrix);
                var B1 = Vector3.Transform(TriB.V1 + Other.Center, Other.Matrix);
                var B2 = Vector3.Transform(TriB.V2 + Other.Center, Other.Matrix);
                var BMin = Vector3.Min(B0, Vector3.Min(B1, B2));
                var BMax = Vector3.Max(B0, Vector3.Max(B1, B2));
                if (BMax.X < AMin.X - Tolerance || BMin.X > AMax.X + Tolerance ||
                    BMax.Y < AMin.Y - Tolerance || BMin.Y > AMax.Y + Tolerance ||
                    BMax.Z < AMin.Z - Tolerance || BMin.Z > AMax.Z + Tolerance)
                {
                    continue;
                }

                Vector3 SupportB(Vector3 Direction)
                {
                    return SupportTriangle(B0, B1, B2, Direction);
                }

                if (ConvexDistance.Intersects(SupportA, SupportB))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private void TransformWorldAabbToLocal(Vector3 WorldMin, Vector3 WorldMax, out Vector3 LocalMin, out Vector3 LocalMax)
    {
        LocalMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        LocalMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (var Corner = 0; Corner < 8; Corner++)
        {
            var WorldCorner = new Vector3(
                (Corner & 1) != 0 ? WorldMax.X : WorldMin.X,
                (Corner & 2) != 0 ? WorldMax.Y : WorldMin.Y,
                (Corner & 4) != 0 ? WorldMax.Z : WorldMin.Z);
            var LocalCorner = Vector3.Transform(WorldCorner, Inverse) - Center;
            LocalMin = Vector3.Min(LocalMin, LocalCorner);
            LocalMax = Vector3.Max(LocalMax, LocalCorner);
        }
    }

    private static Vector3 SupportTriangle(Vector3 V0, Vector3 V1, Vector3 V2, Vector3 Direction)
    {
        var D0 = Vector3.Dot(V0, Direction);
        var D1 = Vector3.Dot(V1, Direction);
        var D2 = Vector3.Dot(V2, Direction);
        if (D0 >= D1 && D0 >= D2)
        {
            return V0;
        }
        if (D1 >= D2)
        {
            return V1;
        }
        return V2;
    }

    internal void AppendWorldTriangles(List<NavSourceTriangle> Output, Vector3 QueryMin, Vector3 QueryMax)
    {
        const float OverlapEpsilon = 1e-4f;
        if (Maximum.X < QueryMin.X - OverlapEpsilon || Minimum.X > QueryMax.X + OverlapEpsilon ||
            Maximum.Y < QueryMin.Y - OverlapEpsilon || Minimum.Y > QueryMax.Y + OverlapEpsilon ||
            Maximum.Z < QueryMin.Z - OverlapEpsilon || Minimum.Z > QueryMax.Z + OverlapEpsilon)
        {
            return;
        }

        if (Description.TypeId == "engine.box-collider")
        {
            AppendBoxWorldTriangles(Output, QueryMin, QueryMax, OverlapEpsilon);
            return;
        }

        if (Description.TypeId == "engine.mesh-collider")
        {
            AppendMeshWorldTriangles(Output, QueryMin, QueryMax, OverlapEpsilon);
        }
    }

    private void AppendBoxWorldTriangles(List<NavSourceTriangle> Output, Vector3 QueryMin, Vector3 QueryMax, float OverlapEpsilon)
    {
        var WorldBoxCenter = Vector3.Transform(Center, Matrix);
        var C000 = Vector3.Transform(Center + new Vector3(-HalfSize.X, -HalfSize.Y, -HalfSize.Z), Matrix);
        var C100 = Vector3.Transform(Center + new Vector3(HalfSize.X, -HalfSize.Y, -HalfSize.Z), Matrix);
        var C110 = Vector3.Transform(Center + new Vector3(HalfSize.X, HalfSize.Y, -HalfSize.Z), Matrix);
        var C010 = Vector3.Transform(Center + new Vector3(-HalfSize.X, HalfSize.Y, -HalfSize.Z), Matrix);
        var C001 = Vector3.Transform(Center + new Vector3(-HalfSize.X, -HalfSize.Y, HalfSize.Z), Matrix);
        var C101 = Vector3.Transform(Center + new Vector3(HalfSize.X, -HalfSize.Y, HalfSize.Z), Matrix);
        var C111 = Vector3.Transform(Center + new Vector3(HalfSize.X, HalfSize.Y, HalfSize.Z), Matrix);
        var C011 = Vector3.Transform(Center + new Vector3(-HalfSize.X, HalfSize.Y, HalfSize.Z), Matrix);

        // Emit all 6 oriented box faces (12 triangles) with guaranteed outward normals.
        AppendBoxQuad(Output, C010, C011, C111, C110, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendBoxQuad(Output, C000, C100, C101, C001, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendBoxQuad(Output, C100, C110, C111, C101, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendBoxQuad(Output, C000, C001, C011, C010, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendBoxQuad(Output, C001, C101, C111, C011, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendBoxQuad(Output, C000, C010, C110, C100, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
    }

    private void AppendBoxQuad(
        List<NavSourceTriangle> Output,
        Vector3 A,
        Vector3 B,
        Vector3 C,
        Vector3 D,
        Vector3 WorldBoxCenter,
        Vector3 QueryMin,
        Vector3 QueryMax,
        float OverlapEpsilon)
    {
        AppendOrientedBoxTriangle(Output, A, B, C, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
        AppendOrientedBoxTriangle(Output, A, C, D, WorldBoxCenter, QueryMin, QueryMax, OverlapEpsilon);
    }

    private void AppendOrientedBoxTriangle(
        List<NavSourceTriangle> Output,
        Vector3 V0,
        Vector3 V1,
        Vector3 V2,
        Vector3 WorldBoxCenter,
        Vector3 QueryMin,
        Vector3 QueryMax,
        float OverlapEpsilon)
    {
        var Cross = Vector3.Cross(V1 - V0, V2 - V0);
        var LengthSq = Cross.LengthSquared();
        if (!float.IsFinite(LengthSq) || LengthSq <= 1e-12f)
        {
            return;
        }
        var Centroid = (V0 + V1 + V2) * (1f / 3f);
        if (Vector3.Dot(Cross, Centroid - WorldBoxCenter) < 0f)
        {
            var Temp = V1;
            V1 = V2;
            V2 = Temp;
            Cross = -Cross;
        }
        var TriMin = Vector3.Min(V0, Vector3.Min(V1, V2));
        var TriMax = Vector3.Max(V0, Vector3.Max(V1, V2));
        if (TriMax.X < QueryMin.X - OverlapEpsilon || TriMin.X > QueryMax.X + OverlapEpsilon ||
            TriMax.Y < QueryMin.Y - OverlapEpsilon || TriMin.Y > QueryMax.Y + OverlapEpsilon ||
            TriMax.Z < QueryMin.Z - OverlapEpsilon || TriMin.Z > QueryMax.Z + OverlapEpsilon)
        {
            return;
        }
        var Normal = Cross / MathF.Sqrt(LengthSq);
        Output.Add(new NavSourceTriangle(V0, V1, V2, Normal, TriMin, TriMax, Description.ComponentId, Description.EntityId));
    }

    private void AppendMeshWorldTriangles(List<NavSourceTriangle> Output, Vector3 QueryMin, Vector3 QueryMax, float OverlapEpsilon)
    {
        if (MeshBvh is null || MeshBvh.TriangleCount == 0)
        {
            return;
        }

        TransformWorldAabbToLocal(QueryMin, QueryMax, out var LocalMin, out var LocalMax);
        var CandidateTriangles = new List<int>(32);
        MeshBvh.QueryAabb(LocalMin, LocalMax, CandidateTriangles);
        if (CandidateTriangles.Count == 0)
        {
            return;
        }
        CandidateTriangles.Sort();

        var NormalMatrix = Matrix4x4.Transpose(Inverse);
        for (var Index = 0; Index < CandidateTriangles.Count; Index++)
        {
            var Tri = MeshBvh.GetTriangle(CandidateTriangles[Index]);
            var W0 = Vector3.Transform(Tri.V0 + Center, Matrix);
            var W1 = Vector3.Transform(Tri.V1 + Center, Matrix);
            var W2 = Vector3.Transform(Tri.V2 + Center, Matrix);

            var Cross = Vector3.Cross(W1 - W0, W2 - W0);
            var LengthSq = Cross.LengthSquared();
            if (!float.IsFinite(LengthSq) || LengthSq <= 1e-12f)
            {
                continue;
            }
            var WorldNormal = Vector3.TransformNormal(Tri.Normal, NormalMatrix);
            var WorldNormalLenSq = WorldNormal.LengthSquared();
            if (!float.IsFinite(WorldNormalLenSq) || WorldNormalLenSq <= 1e-12f)
            {
                WorldNormal = Cross / MathF.Sqrt(LengthSq);
            }
            else
            {
                WorldNormal /= MathF.Sqrt(WorldNormalLenSq);
            }

            if (DoubleSided && WorldNormal.Y < 0f)
            {
                WorldNormal = -WorldNormal;
            }
            if (Vector3.Dot(Cross, WorldNormal) < 0f)
            {
                var Temp = W1;
                W1 = W2;
                W2 = Temp;
            }

            var TriMin = Vector3.Min(W0, Vector3.Min(W1, W2));
            var TriMax = Vector3.Max(W0, Vector3.Max(W1, W2));
            if (TriMax.X < QueryMin.X - OverlapEpsilon || TriMin.X > QueryMax.X + OverlapEpsilon ||
                TriMax.Y < QueryMin.Y - OverlapEpsilon || TriMin.Y > QueryMax.Y + OverlapEpsilon ||
                TriMax.Z < QueryMin.Z - OverlapEpsilon || TriMin.Z > QueryMax.Z + OverlapEpsilon)
            {
                continue;
            }

            Output.Add(new NavSourceTriangle(W0, W1, W2, WorldNormal, TriMin, TriMax, Description.ComponentId, Description.EntityId));
        }
    }

    internal CollisionHit? Raycast(Vector3 Origin, Vector3 Direction, float MaxDistance)
    {
        var LocalOrigin = Vector3.Transform(Origin, Inverse) - Center;
        var LocalDirection = Vector3.TransformNormal(Direction, Inverse);
        var Distance = float.PositiveInfinity;
        var Normal = Vector3.Zero;
        if (Description.TypeId == "engine.mesh-collider")
        {
            if (MeshBvh is null)
            {
                return null;
            }
            var HitMesh = MeshBvh.Raycast(LocalOrigin, LocalDirection, MaxDistance, DoubleSided, out var MeshHit);
            if (!HitMesh)
            {
                return null;
            }
            Distance = MeshHit.Distance;
            Normal = MeshHit.LocalNormal;
        }
        else if (Description.TypeId == "engine.box-collider")
        {
            var Near = 0f;
            var Far = MaxDistance;
            var Axes = new[]
            {
                Vector3.UnitX,
                Vector3.UnitY,
                Vector3.UnitZ,
            };
            foreach (var Axis in Axes)
            {
                var Start = Vector3.Dot(LocalOrigin, Axis);
                var Delta = Vector3.Dot(LocalDirection, Axis);
                var Extent = Vector3.Dot(HalfSize, Axis);
                if (Delta == 0)
                {
                    if (MathF.Abs(Start) > Extent)
                    {
                        return null;
                    }
                    continue;
                }
                var First = (-Extent - Start) / Delta;
                var Last = (Extent - Start) / Delta;
                var EntryNormal = -Axis * MathF.Sign(Delta);
                if (First > Last)
                {
                    (First, Last) = (Last, First);
                }
                if (First > Near)
                {
                    Near = First;
                    Normal = EntryNormal;
                }
                Far = MathF.Min(Far, Last);
                if (Near > Far)
                {
                    return null;
                }
            }
            Distance = Near;
        }
        else
        {
            var Nearest = new Vector3(0, Math.Clamp(LocalOrigin.Y, -HalfSegment, HalfSegment), 0);
            if (Vector3.DistanceSquared(LocalOrigin, Nearest) <= Radius * Radius)
            {
                Distance = 0;
            }
            else
            {
                foreach (var CapY in new[]
                {
                    -HalfSegment,
                    HalfSegment,
                })
                {
                    var Offset = LocalOrigin - Vector3.UnitY * CapY;
                    var Root = EntryRoot(Vector3.Dot(LocalDirection, LocalDirection), Vector3.Dot(Offset, LocalDirection), Offset.LengthSquared() - Radius * Radius);
                    if (Root >= 0 && Root < Distance)
                    {
                        Distance = Root;
                        Normal = LocalOrigin + LocalDirection * Root - Vector3.UnitY * CapY;
                    }
                }
                if (HalfSegment > 0)
                {
                    var Root = EntryRoot(LocalDirection.X * LocalDirection.X + LocalDirection.Z * LocalDirection.Z,
                        LocalOrigin.X * LocalDirection.X + LocalOrigin.Z * LocalDirection.Z,
                        LocalOrigin.X * LocalOrigin.X + LocalOrigin.Z * LocalOrigin.Z - Radius * Radius);
                    var Y = LocalOrigin.Y + LocalDirection.Y * Root;
                    if (Root >= 0 && Root < Distance && MathF.Abs(Y) <= HalfSegment)
                    {
                        Distance = Root;
                        Normal = LocalOrigin + LocalDirection * Root;
                        Normal.Y = 0;
                    }
                }
            }
        }
        if (!float.IsFinite(Distance) || Distance > MaxDistance)
        {
            return null;
        }
        var WorldNormal = Normal == Vector3.Zero ? -Direction :
            Vector3.Normalize(Vector3.TransformNormal(Normal, Matrix4x4.Transpose(Inverse)));
        if (Description.TypeId == "engine.mesh-collider" && DoubleSided && Vector3.Dot(WorldNormal, Direction) > 0f)
        {
            WorldNormal = -WorldNormal;
        }
        return new(Description.EntityId, Description.ComponentId, Distance, Origin + Direction * Distance,
            WorldNormal, Description.Layer, Description.IsTrigger);
    }

    private static float EntryRoot(double A, double B, double C)
    {
        var Discriminant = B * B - A * C;
        if (A <= 0 || Discriminant < 0)
        {
            return float.PositiveInfinity;
        }
        return (float)((-B - Math.Sqrt(Discriminant)) / A);
    }
}
