using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using SharpEngine.Assets;
using SharpEngine.Mathematics;

namespace SharpEngine.Physics;

/// <summary>Deterministic local-space median-split BVH over static mesh triangles.</summary>
public sealed class PhysicsMeshBvh
{
    public const int MaxLeafTriangles = 4;

    private const float DegenerateAreaSqEpsilon = 1e-12f;
    private const float RayParallelEpsilon = 1e-8f;
    private const float BarycentricEpsilon = 1e-6f;
    private const int InlineTraversalStackSize = 64;

    public readonly record struct Triangle(
        Vector3 V0,
        Vector3 V1,
        Vector3 V2,
        Vector3 Normal,
        Vector3 BoundsMin,
        Vector3 BoundsMax,
        Vector3 Centroid);

    public readonly record struct RaycastHit(
        int TriangleIndex,
        float Distance,
        Vector3 LocalPoint,
        Vector3 LocalNormal,
        bool HitBackFace);

    private readonly record struct BvhNode(
        Vector3 BoundsMin,
        Vector3 BoundsMax,
        int LeftChild,
        int RightChild,
        int FirstTriangle,
        int TriangleCount);

    private readonly record struct IndexedTriangle(int OriginalIndex, Triangle Data);

    private readonly Triangle[] TriangleList;
    private readonly BvhNode[] Nodes;

    public int TriangleCount
    {
        get
        {
            return TriangleList.Length;
        }
    }

    public int NodeCount
    {
        get
        {
            return Nodes.Length;
        }
    }

    public Vector3 BoundsMin
    {
        get
        {
            return Nodes[0].BoundsMin;
        }
    }

    public Vector3 BoundsMax
    {
        get
        {
            return Nodes[0].BoundsMax;
        }
    }

    public string GeometryFingerprint
    {
        get;
    }

    public IReadOnlyList<Triangle> Triangles
    {
        get
        {
            return Array.AsReadOnly(TriangleList);
        }
    }

    private PhysicsMeshBvh(Triangle[] TriangleList, BvhNode[] Nodes, string GeometryFingerprint)
    {
        this.TriangleList = TriangleList;
        this.Nodes = Nodes;
        this.GeometryFingerprint = GeometryFingerprint;
    }

    public static PhysicsMeshBvh? Build(StaticMeshAsset Mesh)
    {
        ArgumentNullException.ThrowIfNull(Mesh);
        var Positions = new Vector3[Mesh.Positions.Count];
        for (var Index = 0; Index < Mesh.Positions.Count; Index++)
        {
            var Source = Mesh.Positions[Index];
            Positions[Index] = new Vector3(Source.X, Source.Y, Source.Z);
        }
        return Build(Positions, Mesh.Indices);
    }

    public static PhysicsMeshBvh? Build(IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices)
    {
        ArgumentNullException.ThrowIfNull(Positions);
        ArgumentNullException.ThrowIfNull(Indices);

        var ValidTriangles = new List<IndexedTriangle>(Indices.Count / 3);
        var PositionCount = Positions.Count;

        for (var Index = 0; Index + 2 < Indices.Count; Index += 3)
        {
            var I0 = Indices[Index];
            var I1 = Indices[Index + 1];
            var I2 = Indices[Index + 2];
            if (I0 < 0 || I0 >= PositionCount || I1 < 0 || I1 >= PositionCount || I2 < 0 || I2 >= PositionCount)
            {
                continue;
            }

            var V0 = Positions[I0];
            var V1 = Positions[I1];
            var V2 = Positions[I2];
            if (!VectorMath.IsFinite(V0) || !VectorMath.IsFinite(V1) || !VectorMath.IsFinite(V2))
            {
                continue;
            }

            var Cross = Vector3.Cross(V1 - V0, V2 - V0);
            var CrossLenSq = Cross.LengthSquared();
            if (!float.IsFinite(CrossLenSq) || CrossLenSq <= DegenerateAreaSqEpsilon)
            {
                continue;
            }

            var Normal = Cross / MathF.Sqrt(CrossLenSq);
            var Min = Vector3.Min(V0, Vector3.Min(V1, V2));
            var Max = Vector3.Max(V0, Vector3.Max(V1, V2));
            var Centroid = (V0 + V1 + V2) * (1f / 3f);

            var Data = new Triangle(V0, V1, V2, Normal, Min, Max, Centroid);
            ValidTriangles.Add(new IndexedTriangle(ValidTriangles.Count, Data));
        }

        if (ValidTriangles.Count == 0)
        {
            return null;
        }

        var Working = ValidTriangles.ToArray();
        var NodeList = new List<BvhNode>(Working.Length * 2);
        BuildNode(Working, 0, Working.Length, NodeList);

        var OrderedTriangles = new Triangle[Working.Length];
        for (var Index = 0; Index < Working.Length; Index++)
        {
            OrderedTriangles[Index] = Working[Index].Data;
        }

        var Fingerprint = ComputeFingerprint(OrderedTriangles);
        return new PhysicsMeshBvh(OrderedTriangles, NodeList.ToArray(), Fingerprint);
    }

    public void QueryAabb(Vector3 LocalMin, Vector3 LocalMax, List<int> OutTriangleIndices)
    {
        ArgumentNullException.ThrowIfNull(OutTriangleIndices);
        if (Nodes.Length == 0 || !VectorMath.IsFinite(LocalMin) || !VectorMath.IsFinite(LocalMax))
        {
            return;
        }

        Span<int> InlineStack = stackalloc int[InlineTraversalStackSize];
        Stack<int>? OverflowStack = null;
        var StackTop = 0;
        InlineStack[StackTop++] = 0;

        while (StackTop > 0 || (OverflowStack is not null && OverflowStack.Count > 0))
        {
            int NodeIndex;
            if (OverflowStack is not null && OverflowStack.Count > 0)
            {
                NodeIndex = OverflowStack.Pop();
            }
            else
            {
                NodeIndex = InlineStack[--StackTop];
            }

            var Node = Nodes[NodeIndex];
            if (!AabbOverlaps(Node.BoundsMin, Node.BoundsMax, LocalMin, LocalMax))
            {
                continue;
            }

            if (Node.TriangleCount > 0)
            {
                var End = Node.FirstTriangle + Node.TriangleCount;
                for (var TriangleIndex = Node.FirstTriangle; TriangleIndex < End; TriangleIndex++)
                {
                    var Tri = TriangleList[TriangleIndex];
                    if (AabbOverlaps(Tri.BoundsMin, Tri.BoundsMax, LocalMin, LocalMax))
                    {
                        OutTriangleIndices.Add(TriangleIndex);
                    }
                }
                continue;
            }

            PushNode(Node.RightChild, InlineStack, ref StackTop, ref OverflowStack);
            PushNode(Node.LeftChild, InlineStack, ref StackTop, ref OverflowStack);
        }
    }

    public void QuerySweptAabb(
        Vector3 LocalMinStart,
        Vector3 LocalMaxStart,
        Vector3 LocalDisplacement,
        List<int> OutTriangleIndices)
    {
        var EndMin = LocalMinStart + LocalDisplacement;
        var EndMax = LocalMaxStart + LocalDisplacement;
        var SweptMin = Vector3.Min(LocalMinStart, EndMin);
        var SweptMax = Vector3.Max(LocalMaxStart, EndMax);
        QueryAabb(SweptMin, SweptMax, OutTriangleIndices);
    }

    public bool Raycast(
        Vector3 LocalOrigin,
        Vector3 LocalDirection,
        float MaxDistance,
        bool DoubleSided,
        out RaycastHit Hit)
    {
        Hit = default;
        if (Nodes.Length == 0 ||
            !VectorMath.IsFinite(LocalOrigin) ||
            !VectorMath.IsFinite(LocalDirection) ||
            !float.IsFinite(MaxDistance) ||
            MaxDistance < 0f ||
            LocalDirection.LengthSquared() <= 1e-20f)
        {
            return false;
        }

        var InvDirection = new Vector3(
            MathF.Abs(LocalDirection.X) > 1e-20f ? 1f / LocalDirection.X : float.PositiveInfinity,
            MathF.Abs(LocalDirection.Y) > 1e-20f ? 1f / LocalDirection.Y : float.PositiveInfinity,
            MathF.Abs(LocalDirection.Z) > 1e-20f ? 1f / LocalDirection.Z : float.PositiveInfinity);

        var BestDistance = MaxDistance;
        var Found = false;

        Span<int> InlineStack = stackalloc int[InlineTraversalStackSize];
        Stack<int>? OverflowStack = null;
        var StackTop = 0;

        var HitsRoot = RayIntersectsAabb(LocalOrigin, InvDirection, Nodes[0].BoundsMin, Nodes[0].BoundsMax, BestDistance, out _);
        if (!HitsRoot)
        {
            return false;
        }
        InlineStack[StackTop++] = 0;

        while (StackTop > 0 || (OverflowStack is not null && OverflowStack.Count > 0))
        {
            int NodeIndex;
            if (OverflowStack is not null && OverflowStack.Count > 0)
            {
                NodeIndex = OverflowStack.Pop();
            }
            else
            {
                NodeIndex = InlineStack[--StackTop];
            }

            var Node = Nodes[NodeIndex];
            var NodeHit = RayIntersectsAabb(LocalOrigin, InvDirection, Node.BoundsMin, Node.BoundsMax, BestDistance, out _);
            if (!NodeHit)
            {
                continue;
            }

            if (Node.TriangleCount > 0)
            {
                var End = Node.FirstTriangle + Node.TriangleCount;
                for (var TriangleIndex = Node.FirstTriangle; TriangleIndex < End; TriangleIndex++)
                {
                    var Tri = TriangleList[TriangleIndex];
                    var HitTri = TryIntersectTriangle(
                        LocalOrigin,
                        LocalDirection,
                        BestDistance,
                        DoubleSided,
                        in Tri,
                        out var Distance,
                        out var HitBackFace);
                    if (HitTri)
                    {
                        var IsCloser = !Found || Distance < BestDistance - 1e-6f ||
                            (MathF.Abs(Distance - BestDistance) <= 1e-6f && TriangleIndex < Hit.TriangleIndex);
                        if (IsCloser)
                        {
                            BestDistance = Distance;
                            var Normal = HitBackFace ? -Tri.Normal : Tri.Normal;
                            Hit = new RaycastHit(
                                TriangleIndex,
                                Distance,
                                LocalOrigin + LocalDirection * Distance,
                                Normal,
                                HitBackFace);
                            Found = true;
                        }
                    }
                }
                continue;
            }

            var LeftNode = Nodes[Node.LeftChild];
            var RightNode = Nodes[Node.RightChild];
            var LeftHit = RayIntersectsAabb(LocalOrigin, InvDirection, LeftNode.BoundsMin, LeftNode.BoundsMax, BestDistance, out var LeftT);
            var RightHit = RayIntersectsAabb(LocalOrigin, InvDirection, RightNode.BoundsMin, RightNode.BoundsMax, BestDistance, out var RightT);

            if (LeftHit && RightHit)
            {
                if (LeftT <= RightT)
                {
                    PushNode(Node.RightChild, InlineStack, ref StackTop, ref OverflowStack);
                    PushNode(Node.LeftChild, InlineStack, ref StackTop, ref OverflowStack);
                }
                else
                {
                    PushNode(Node.LeftChild, InlineStack, ref StackTop, ref OverflowStack);
                    PushNode(Node.RightChild, InlineStack, ref StackTop, ref OverflowStack);
                }
            }
            else if (LeftHit)
            {
                PushNode(Node.LeftChild, InlineStack, ref StackTop, ref OverflowStack);
            }
            else if (RightHit)
            {
                PushNode(Node.RightChild, InlineStack, ref StackTop, ref OverflowStack);
            }
        }

        return Found;
    }

    internal Triangle GetTriangle(int TriangleIndex)
    {
        return TriangleList[TriangleIndex];
    }

    private static int BuildNode(IndexedTriangle[] Items, int Start, int Count, List<BvhNode> NodeList)
    {
        var NodeIndex = NodeList.Count;
        NodeList.Add(default);

        var BoundsMin = Items[Start].Data.BoundsMin;
        var BoundsMax = Items[Start].Data.BoundsMax;
        var CentroidMin = Items[Start].Data.Centroid;
        var CentroidMax = Items[Start].Data.Centroid;

        for (var Index = Start + 1; Index < Start + Count; Index++)
        {
            var Tri = Items[Index].Data;
            BoundsMin = Vector3.Min(BoundsMin, Tri.BoundsMin);
            BoundsMax = Vector3.Max(BoundsMax, Tri.BoundsMax);
            CentroidMin = Vector3.Min(CentroidMin, Tri.Centroid);
            CentroidMax = Vector3.Max(CentroidMax, Tri.Centroid);
        }

        if (Count <= MaxLeafTriangles)
        {
            NodeList[NodeIndex] = new BvhNode(BoundsMin, BoundsMax, -1, -1, Start, Count);
            return NodeIndex;
        }

        var CentroidExtent = CentroidMax - CentroidMin;
        var Axis = 0;
        if (CentroidExtent.Y > CentroidExtent.X && CentroidExtent.Y >= CentroidExtent.Z)
        {
            Axis = 1;
        }
        else if (CentroidExtent.Z > CentroidExtent.X && CentroidExtent.Z > CentroidExtent.Y)
        {
            Axis = 2;
        }

        Array.Sort(Items, Start, Count, AxisComparer.ForAxis(Axis));
        var Mid = Count / 2;
        var LeftChild = BuildNode(Items, Start, Mid, NodeList);
        var RightChild = BuildNode(Items, Start + Mid, Count - Mid, NodeList);

        NodeList[NodeIndex] = new BvhNode(BoundsMin, BoundsMax, LeftChild, RightChild, 0, 0);
        return NodeIndex;
    }

    private static bool TryIntersectTriangle(
        Vector3 Origin,
        Vector3 Direction,
        float MaxDistance,
        bool DoubleSided,
        in Triangle Tri,
        out float Distance,
        out bool HitBackFace)
    {
        Distance = 0f;
        HitBackFace = false;

        var Edge1 = Tri.V1 - Tri.V0;
        var Edge2 = Tri.V2 - Tri.V0;
        var PVec = Vector3.Cross(Direction, Edge2);
        var Det = Vector3.Dot(Edge1, PVec);

        if (!DoubleSided)
        {
            if (Det <= RayParallelEpsilon)
            {
                return false;
            }
        }
        else
        {
            if (MathF.Abs(Det) <= RayParallelEpsilon)
            {
                return false;
            }
            if (Det < 0f)
            {
                HitBackFace = true;
            }
        }

        var InvDet = 1f / Det;
        var TVec = Origin - Tri.V0;
        var U = Vector3.Dot(TVec, PVec) * InvDet;
        if (U < -BarycentricEpsilon || U > 1f + BarycentricEpsilon)
        {
            return false;
        }

        var QVec = Vector3.Cross(TVec, Edge1);
        var V = Vector3.Dot(Direction, QVec) * InvDet;
        if (V < -BarycentricEpsilon || U + V > 1f + BarycentricEpsilon)
        {
            return false;
        }

        var T = Vector3.Dot(Edge2, QVec) * InvDet;
        if (!float.IsFinite(T) || T < 0f || T > MaxDistance)
        {
            return false;
        }

        Distance = T;
        return true;
    }

    private static bool RayIntersectsAabb(
        Vector3 Origin,
        Vector3 InvDirection,
        Vector3 Min,
        Vector3 Max,
        float MaxDistance,
        out float NearT)
    {
        var TMin = 0f;
        var TMax = MaxDistance;

        if (!ClipRaySlab(Origin.X, InvDirection.X, Min.X, Max.X, ref TMin, ref TMax))
        {
            NearT = float.PositiveInfinity;
            return false;
        }
        if (!ClipRaySlab(Origin.Y, InvDirection.Y, Min.Y, Max.Y, ref TMin, ref TMax))
        {
            NearT = float.PositiveInfinity;
            return false;
        }
        if (!ClipRaySlab(Origin.Z, InvDirection.Z, Min.Z, Max.Z, ref TMin, ref TMax))
        {
            NearT = float.PositiveInfinity;
            return false;
        }

        NearT = TMin;
        return TMax >= TMin && TMax >= 0f;
    }

    private static bool ClipRaySlab(
        float OriginComponent,
        float InvDirComponent,
        float SlabMin,
        float SlabMax,
        ref float TMin,
        ref float TMax)
    {
        if (!float.IsFinite(InvDirComponent))
        {
            return OriginComponent >= SlabMin - 1e-6f && OriginComponent <= SlabMax + 1e-6f;
        }

        var T1 = (SlabMin - OriginComponent) * InvDirComponent;
        var T2 = (SlabMax - OriginComponent) * InvDirComponent;
        if (T1 > T2)
        {
            var Temp = T1;
            T1 = T2;
            T2 = Temp;
        }
        if (T1 > TMin)
        {
            TMin = T1;
        }
        if (T2 < TMax)
        {
            TMax = T2;
        }
        return TMax >= TMin;
    }

    private static bool AabbOverlaps(Vector3 MinA, Vector3 MaxA, Vector3 MinB, Vector3 MaxB)
    {
        const float Epsilon = 1e-5f;
        return MaxA.X >= MinB.X - Epsilon &&
            MinA.X <= MaxB.X + Epsilon &&
            MaxA.Y >= MinB.Y - Epsilon &&
            MinA.Y <= MaxB.Y + Epsilon &&
            MaxA.Z >= MinB.Z - Epsilon &&
            MinA.Z <= MaxB.Z + Epsilon;
    }

    private static void PushNode(
        int NodeIndex,
        Span<int> InlineStack,
        ref int StackTop,
        ref Stack<int>? OverflowStack)
    {
        if (StackTop < InlineStack.Length)
        {
            InlineStack[StackTop++] = NodeIndex;
        }
        else
        {
            OverflowStack ??= new Stack<int>(32);
            OverflowStack.Push(NodeIndex);
        }
    }

    private static string ComputeFingerprint(Triangle[] OrderedTriangles)
    {
        var Builder = new StringBuilder(OrderedTriangles.Length * 48);
        Builder.Append(OrderedTriangles.Length.ToString(CultureInfo.InvariantCulture));
        for (var Index = 0; Index < OrderedTriangles.Length; Index++)
        {
            var Tri = OrderedTriangles[Index];
            AppendVector(Builder, Tri.V0);
            AppendVector(Builder, Tri.V1);
            AppendVector(Builder, Tri.V2);
        }
        var Bytes = Encoding.UTF8.GetBytes(Builder.ToString());
        return Convert.ToHexString(SHA256.HashData(Bytes));
    }

    private static void AppendVector(StringBuilder Builder, Vector3 Value)
    {
        Builder.Append('|');
        Builder.Append(BitConverter.SingleToInt32Bits(Value.X == 0f ? 0f : Value.X).ToString("X8", CultureInfo.InvariantCulture));
        Builder.Append(',');
        Builder.Append(BitConverter.SingleToInt32Bits(Value.Y == 0f ? 0f : Value.Y).ToString("X8", CultureInfo.InvariantCulture));
        Builder.Append(',');
        Builder.Append(BitConverter.SingleToInt32Bits(Value.Z == 0f ? 0f : Value.Z).ToString("X8", CultureInfo.InvariantCulture));
    }

    private sealed class AxisComparer : IComparer<IndexedTriangle>
    {
        private static readonly AxisComparer XComparer = new(0);
        private static readonly AxisComparer YComparer = new(1);
        private static readonly AxisComparer ZComparer = new(2);

        private readonly int Axis;

        private AxisComparer(int Axis)
        {
            this.Axis = Axis;
        }

        public static AxisComparer ForAxis(int Axis)
        {
            if (Axis == 0)
            {
                return XComparer;
            }
            if (Axis == 1)
            {
                return YComparer;
            }
            return ZComparer;
        }

        public int Compare(IndexedTriangle Left, IndexedTriangle Right)
        {
            var LeftCoord = GetCoord(Left.Data.Centroid, Axis);
            var RightCoord = GetCoord(Right.Data.Centroid, Axis);
            var Primary = LeftCoord.CompareTo(RightCoord);
            if (Primary != 0)
            {
                return Primary;
            }
            return Left.OriginalIndex.CompareTo(Right.OriginalIndex);
        }

        private static float GetCoord(Vector3 Value, int AxisIndex)
        {
            if (AxisIndex == 0)
            {
                return Value.X;
            }
            if (AxisIndex == 1)
            {
                return Value.Y;
            }
            return Value.Z;
        }
    }
}

/// <summary>Per-AssetRegistry BVH cache with file stamp freshness validation.</summary>
public static class PhysicsMeshBvhCache
{
    private sealed record CachedEntry(
        string? ResolvedPath,
        DateTime LastWriteUtc,
        long FileLength,
        PhysicsMeshBvh? Bvh);

    private static readonly ConditionalWeakTable<AssetRegistry, ConcurrentDictionary<string, CachedEntry>> RegistryCaches = new();
    private static readonly ConditionalWeakTable<StaticMeshAsset, PhysicsMeshBvh> AssetInstanceCache = new();

    public static PhysicsMeshBvh? Resolve(AssetRegistry? Assets, string? MeshAssetId)
    {
        if (Assets is null || string.IsNullOrWhiteSpace(MeshAssetId))
        {
            return null;
        }

        var Descriptor = Assets.Find(MeshAssetId);
        if (Descriptor is null)
        {
            return null;
        }

        var ResolvedPath = Assets.ResolvePath(Descriptor);
        var LastWriteUtc = DateTime.MinValue;
        var FileLength = -1L;
        if (!string.IsNullOrWhiteSpace(ResolvedPath) && File.Exists(ResolvedPath))
        {
            var Info = new FileInfo(ResolvedPath);
            LastWriteUtc = Info.LastWriteTimeUtc;
            FileLength = Info.Length;
        }

        var Cache = RegistryCaches.GetOrCreateValue(Assets);
        var HasCached = Cache.TryGetValue(MeshAssetId, out var Existing);
        if (HasCached &&
            string.Equals(Existing!.ResolvedPath, ResolvedPath, StringComparison.OrdinalIgnoreCase) &&
            Existing.LastWriteUtc == LastWriteUtc &&
            Existing.FileLength == FileLength)
        {
            return Existing.Bvh;
        }

        PhysicsMeshBvh? Built = null;
        try
        {
            var MeshAsset = AssetContent.LoadStaticMesh(Assets, MeshAssetId);
            Built = PhysicsMeshBvh.Build(MeshAsset);
        }
        catch
        {
            Built = null;
        }

        Cache[MeshAssetId] = new CachedEntry(ResolvedPath, LastWriteUtc, FileLength, Built);
        return Built;
    }

    public static PhysicsMeshBvh? Resolve(StaticMeshAsset Mesh)
    {
        ArgumentNullException.ThrowIfNull(Mesh);
        var Found = AssetInstanceCache.TryGetValue(Mesh, out var Cached);
        if (Found)
        {
            return Cached;
        }
        var Built = PhysicsMeshBvh.Build(Mesh);
        if (Built is not null)
        {
            AssetInstanceCache.AddOrUpdate(Mesh, Built);
        }
        return Built;
    }

    public static void Invalidate(AssetRegistry? Assets)
    {
        if (Assets is null)
        {
            return;
        }
        var HasCache = RegistryCaches.TryGetValue(Assets, out var Cache);
        if (HasCache)
        {
            Cache!.Clear();
        }
    }
}
