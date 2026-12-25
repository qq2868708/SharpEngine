using System.Numerics;

namespace SharpEngine.Spatial;

public readonly record struct NavMeshPortal(
    int NeighborPolygonIndex,
    int LeftVertex,
    int RightVertex);

public sealed record NavMeshBakeSettings(
    Vector2 Size,
    float CellSize,
    float MaxSlopeDegrees,
    float AgentRadius,
    float AgentHeight,
    float StepHeight,
    float VolumeHeight,
    uint WalkableMask,
    uint ObstacleMask);

public sealed record NavMeshSampleHit(
    Vector3 Position,
    Vector3 Normal,
    int PolygonIndex,
    float Distance);

public sealed class NavMeshPolygon
{
    private readonly int[] VertexIndicesArray;
    private readonly int[] NeighborPolygonIndicesArray;
    private readonly NavMeshPortal[] PortalsArray;

    public int Index
    {
        get;
    }

    public IReadOnlyList<int> VertexIndices
    {
        get
        {
            return Array.AsReadOnly(VertexIndicesArray);
        }
    }

    public Vector3 Normal
    {
        get;
    }

    public Vector3 Centroid
    {
        get;
    }

    public Vector3 BoundsMin
    {
        get;
    }

    public Vector3 BoundsMax
    {
        get;
    }

    public IReadOnlyList<int> NeighborPolygonIndices
    {
        get
        {
            return Array.AsReadOnly(NeighborPolygonIndicesArray);
        }
    }

    public IReadOnlyList<NavMeshPortal> Portals
    {
        get
        {
            return Array.AsReadOnly(PortalsArray);
        }
    }

    internal NavMeshPolygon(
        int Index,
        int[] VertexIndices,
        Vector3 Normal,
        Vector3 Centroid,
        Vector3 BoundsMin,
        Vector3 BoundsMax,
        int[] NeighborPolygonIndices,
        NavMeshPortal[] Portals)
    {
        this.Index = Index;
        VertexIndicesArray = VertexIndices;
        this.Normal = Normal;
        this.Centroid = Centroid;
        this.BoundsMin = BoundsMin;
        this.BoundsMax = BoundsMax;
        NeighborPolygonIndicesArray = NeighborPolygonIndices;
        PortalsArray = Portals;
    }

    internal int VertexCount
    {
        get
        {
            return VertexIndicesArray.Length;
        }
    }

    internal int GetVertexIndex(int LocalIndex)
    {
        return VertexIndicesArray[LocalIndex];
    }

    internal int GetNeighborIndex(int EdgeIndex)
    {
        return NeighborPolygonIndicesArray[EdgeIndex];
    }

    internal NavMeshPortal[] PortalArray
    {
        get
        {
            return PortalsArray;
        }
    }

    internal bool TryGetPortal(int NeighborPolygonIndex, out NavMeshPortal Portal)
    {
        for (var PortalIndex = 0; PortalIndex < PortalsArray.Length; PortalIndex++)
        {
            if (PortalsArray[PortalIndex].NeighborPolygonIndex == NeighborPolygonIndex)
            {
                Portal = PortalsArray[PortalIndex];
                return true;
            }
        }
        Portal = default;
        return false;
    }
}

/// <summary>Immutable baked 3D walkable NavMesh polygon and portal graph.</summary>
public sealed class NavMeshData
{
    private readonly Vector3[] VerticesArray;
    private readonly NavMeshPolygon[] PolygonsArray;

    public IReadOnlyList<Vector3> Vertices
    {
        get
        {
            return Array.AsReadOnly(VerticesArray);
        }
    }

    public IReadOnlyList<NavMeshPolygon> Polygons
    {
        get
        {
            return Array.AsReadOnly(PolygonsArray);
        }
    }

    public Vector3 BoundsMin
    {
        get;
    }

    public Vector3 BoundsMax
    {
        get;
    }

    public NavMeshBakeSettings Settings
    {
        get;
    }

    public string Fingerprint
    {
        get;
    }

    public int PolygonCount
    {
        get
        {
            return PolygonsArray.Length;
        }
    }

    public bool IsEmpty
    {
        get
        {
            return PolygonsArray.Length == 0;
        }
    }

    internal NavMeshData(
        Vector3[] Vertices,
        NavMeshPolygon[] Polygons,
        Vector3 BoundsMin,
        Vector3 BoundsMax,
        NavMeshBakeSettings Settings,
        string Fingerprint)
    {
        VerticesArray = Vertices;
        PolygonsArray = Polygons;
        this.BoundsMin = BoundsMin;
        this.BoundsMax = BoundsMax;
        this.Settings = Settings;
        this.Fingerprint = Fingerprint;
    }

    internal static NavMeshData Empty(NavMeshBakeSettings Settings, string Fingerprint)
    {
        return new NavMeshData(
            Array.Empty<Vector3>(),
            Array.Empty<NavMeshPolygon>(),
            Vector3.Zero,
            Vector3.Zero,
            Settings,
            Fingerprint);
    }

    internal Vector3 GetVertex(int Index)
    {
        return VerticesArray[Index];
    }

    internal NavMeshPolygon GetPolygon(int Index)
    {
        return PolygonsArray[Index];
    }

    internal Vector3 ClosestPointOnPolygon(int PolygonIndex, Vector3 Point)
    {
        var Polygon = PolygonsArray[PolygonIndex];
        var Count = Polygon.VertexCount;
        var V0 = VerticesArray[Polygon.GetVertexIndex(0)];
        var BestPoint = V0;
        var BestDistanceSq = float.PositiveInfinity;

        for (var Index = 1; Index + 1 < Count; Index++)
        {
            var V1 = VerticesArray[Polygon.GetVertexIndex(Index)];
            var V2 = VerticesArray[Polygon.GetVertexIndex(Index + 1)];
            var Candidate = ClosestPointOnTriangle(Point, V0, V1, V2);
            var DistSq = Vector3.DistanceSquared(Point, Candidate);
            if (DistSq < BestDistanceSq)
            {
                BestDistanceSq = DistSq;
                BestPoint = Candidate;
            }
        }
        return BestPoint;
    }

    internal static Vector3 ClosestPointOnTriangle(Vector3 Point, Vector3 A, Vector3 B, Vector3 C)
    {
        var Ab = B - A;
        var Ac = C - A;
        var Ap = Point - A;
        var D1 = Vector3.Dot(Ab, Ap);
        var D2 = Vector3.Dot(Ac, Ap);
        if (D1 <= 0f && D2 <= 0f)
        {
            return A;
        }

        var Bp = Point - B;
        var D3 = Vector3.Dot(Ab, Bp);
        var D4 = Vector3.Dot(Ac, Bp);
        if (D3 >= 0f && D4 <= D3)
        {
            return B;
        }

        var Vc = D1 * D4 - D3 * D2;
        if (Vc <= 0f && D1 >= 0f && D3 <= 0f)
        {
            var V = D1 / (D1 - D3);
            return A + Ab * V;
        }

        var Cp = Point - C;
        var D5 = Vector3.Dot(Ab, Cp);
        var D6 = Vector3.Dot(Ac, Cp);
        if (D6 >= 0f && D5 <= D6)
        {
            return C;
        }

        var Vb = D5 * D2 - D1 * D6;
        if (Vb <= 0f && D2 >= 0f && D6 <= 0f)
        {
            var W = D2 / (D2 - D6);
            return A + Ac * W;
        }

        var Va = D3 * D6 - D5 * D4;
        if (Va <= 0f && (D4 - D3) >= 0f && (D5 - D6) >= 0f)
        {
            var W = (D4 - D3) / ((D4 - D3) + (D5 - D6));
            return B + (C - B) * W;
        }

        var Denominator = Va + Vb + Vc;
        if (MathF.Abs(Denominator) <= 1e-12f)
        {
            return A;
        }
        var InvDenom = 1f / Denominator;
        var BaryV = Vb * InvDenom;
        var BaryW = Vc * InvDenom;
        return A + Ab * BaryV + Ac * BaryW;
    }
}
