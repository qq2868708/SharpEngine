using System.Numerics;

namespace SharpEngine.Spatial;

/// <summary>3D NavMesh spatial queries: surface projection, polygon-portal A*, and 3D Simple Stupid Funnel Algorithm.</summary>
public static class NavMeshQuery
{
    private const float SamePointEpsilonSq = 1e-8f;
    private const float SlopeBreakTolerance = 0.015f;

    public static NavMeshSampleHit? SamplePosition(NavMeshData NavMesh, Vector3 Point, float MaxDistance = 2.0f)
    {
        ArgumentNullException.ThrowIfNull(NavMesh);
        SpatialScene.RequireFinite(Point);
        if (!float.IsFinite(MaxDistance) || MaxDistance < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxDistance), "MaxDistance must be finite and nonnegative.");
        }
        if (NavMesh.IsEmpty)
        {
            return null;
        }

        var MaxDistanceSq = MaxDistance * MaxDistance;
        var BestDistanceSq = MaxDistanceSq;
        var BestPolygonIndex = -1;
        var BestPoint = Vector3.Zero;

        var PolygonCount = NavMesh.PolygonCount;
        for (var PolyIndex = 0; PolyIndex < PolygonCount; PolyIndex++)
        {
            var Polygon = NavMesh.GetPolygon(PolyIndex);
            var Clamped = Vector3.Clamp(Point, Polygon.BoundsMin, Polygon.BoundsMax);
            if (Vector3.DistanceSquared(Point, Clamped) > BestDistanceSq + 1e-6f)
            {
                continue;
            }

            var Candidate = NavMesh.ClosestPointOnPolygon(PolyIndex, Point);
            var DistanceSq = Vector3.DistanceSquared(Point, Candidate);
            if (DistanceSq < BestDistanceSq - 1e-7f ||
                (BestPolygonIndex < 0 && DistanceSq <= BestDistanceSq + 1e-7f))
            {
                BestDistanceSq = DistanceSq;
                BestPolygonIndex = PolyIndex;
                BestPoint = Candidate;
            }
        }

        if (BestPolygonIndex < 0)
        {
            return null;
        }

        var BestPolygon = NavMesh.GetPolygon(BestPolygonIndex);
        return new NavMeshSampleHit(BestPoint, BestPolygon.Normal, BestPolygonIndex, MathF.Sqrt(MathF.Max(0f, BestDistanceSq)));
    }

    public static NavPathResult FindPath(
        NavMeshData NavMesh,
        Vector3 Start,
        Vector3 Destination,
        float MaxSnapDistance = 0f)
    {
        return FindPathInternal(NavMesh, Start, Destination, MaxSnapDistance, null);
    }

    internal static NavPathResult FindPathInternal(
        NavMeshData NavMesh,
        Vector3 Start,
        Vector3 Destination,
        float MaxSnapDistance,
        ShapeGeometry[]? Obstacles)
    {
        ArgumentNullException.ThrowIfNull(NavMesh);
        SpatialScene.RequireFinite(Start);
        SpatialScene.RequireFinite(Destination);
        if (NavMesh.IsEmpty)
        {
            return Failure("NAV_MESH_EMPTY");
        }

        var Settings = NavMesh.Settings;
        var SnapDistance = MaxSnapDistance > 0f
            ? MaxSnapDistance
            : MathF.Max(Settings.CellSize * 0.75f, Settings.StepHeight + 0.25f);

        var StartHit = SamplePosition(NavMesh, Start, SnapDistance);
        var GoalHit = SamplePosition(NavMesh, Destination, SnapDistance);
        if (StartHit is null || GoalHit is null)
        {
            var Margin = Settings.CellSize + Settings.AgentRadius;
            var Outside = !IsWithinBounds(Start, NavMesh.BoundsMin, NavMesh.BoundsMax, Margin) ||
                !IsWithinBounds(Destination, NavMesh.BoundsMin, NavMesh.BoundsMax, Margin);
            return Failure(Outside ? "NAV_ENDPOINT_OUTSIDE_SURFACE" : "NAV_ENDPOINT_BLOCKED");
        }

        if (Obstacles is not null && Obstacles.Length > 0)
        {
            if (!IsEndpointClearIfOffset(Start, StartHit, Settings, Obstacles) ||
                !IsEndpointClearIfOffset(Destination, GoalHit, Settings, Obstacles))
            {
                return Failure("NAV_ENDPOINT_BLOCKED");
            }
        }

        if (StartHit.PolygonIndex == GoalHit.PolygonIndex)
        {
            return Success(new[]
            {
                StartHit.Position,
                GoalHit.Position,
            });
        }

        var Corridor = FindPolygonCorridor(NavMesh, StartHit, GoalHit);
        if (Corridor is null || Corridor.Count == 0)
        {
            return Failure("NAV_NO_PATH");
        }

        var Portals = ExtractOrderedPortals(NavMesh, Corridor, StartHit.Position, GoalHit.Position);
        var FunnelCorners = RunFunnelStringPull(Portals);
        var Smooth3DPath = BuildSlopeFollowing3DPath(FunnelCorners, Portals);
        return Success(Smooth3DPath);
    }

    private static bool IsEndpointClearIfOffset(
        Vector3 Requested,
        NavMeshSampleHit Hit,
        NavMeshBakeSettings Settings,
        ShapeGeometry[] Obstacles)
    {
        var Dx = Requested.X - Hit.Position.X;
        var Dz = Requested.Z - Hit.Position.Z;
        if (Dx * Dx + Dz * Dz <= 0.0025f)
        {
            return true;
        }
        var SlopeFootLift = Settings.AgentRadius * (1f / MathF.Max(Hit.Normal.Y, 0.2f) - 1f) + 0.02f;
        var MaxAllowedFootLift = MathF.Max(0.02f, Settings.AgentHeight - 2f * Settings.AgentRadius - 0.01f);
        var FootClearance = MathF.Min(MathF.Max(Settings.StepHeight + 0.005f, SlopeFootLift), MaxAllowedFootLift);
        return CollisionSnapshot.IsPointCapsuleClear(
            Obstacles,
            Requested,
            Settings.AgentRadius,
            Settings.AgentHeight,
            FootClearance);
    }

    private static List<int>? FindPolygonCorridor(
        NavMeshData NavMesh,
        NavMeshSampleHit StartHit,
        NavMeshSampleHit GoalHit)
    {
        var PolyCount = NavMesh.PolygonCount;
        var StartPoly = StartHit.PolygonIndex;
        var GoalPoly = GoalHit.PolygonIndex;

        var GScore = new float[PolyCount];
        Array.Fill(GScore, float.PositiveInfinity);
        var Previous = new int[PolyCount];
        Array.Fill(Previous, -1);
        var EntryPoints = new Vector3[PolyCount];
        var Closed = new bool[PolyCount];
        var Open = new PriorityQueue<int, (float FScore, int PolyIndex)>();

        GScore[StartPoly] = 0f;
        EntryPoints[StartPoly] = StartHit.Position;
        Open.Enqueue(StartPoly, (Vector3.Distance(StartHit.Position, GoalHit.Position), StartPoly));

        while (Open.Count > 0)
        {
            var Current = Open.Dequeue();
            if (Closed[Current])
            {
                continue;
            }
            if (Current == GoalPoly)
            {
                var Corridor = new List<int>();
                for (var Index = GoalPoly; Index != -1; Index = Previous[Index])
                {
                    Corridor.Add(Index);
                }
                Corridor.Reverse();
                return Corridor;
            }

            Closed[Current] = true;
            var CurrentPoly = NavMesh.GetPolygon(Current);
            var CurrentEntry = EntryPoints[Current];
            var Portals = CurrentPoly.PortalArray;

            for (var PortalIndex = 0; PortalIndex < Portals.Length; PortalIndex++)
            {
                var Portal = Portals[PortalIndex];
                var Neighbor = Portal.NeighborPolygonIndex;
                if (Closed[Neighbor])
                {
                    continue;
                }

                var PortalMidpoint = (NavMesh.GetVertex(Portal.LeftVertex) + NavMesh.GetVertex(Portal.RightVertex)) * 0.5f;
                var TentativeG = GScore[Current] + Vector3.Distance(CurrentEntry, PortalMidpoint);
                if (TentativeG >= GScore[Neighbor] - 1e-6f)
                {
                    continue;
                }

                GScore[Neighbor] = TentativeG;
                Previous[Neighbor] = Current;
                EntryPoints[Neighbor] = PortalMidpoint;
                var FScore = TentativeG + Vector3.Distance(PortalMidpoint, GoalHit.Position);
                Open.Enqueue(Neighbor, (FScore, Neighbor));
            }
        }

        return null;
    }

    private static List<PortalSegment> ExtractOrderedPortals(
        NavMeshData NavMesh,
        List<int> Corridor,
        Vector3 StartPos,
        Vector3 GoalPos)
    {
        var Portals = new List<PortalSegment>(Corridor.Count + 1)
        {
            new PortalSegment(StartPos, StartPos),
        };

        for (var Index = 0; Index + 1 < Corridor.Count; Index++)
        {
            var CurrentPoly = NavMesh.GetPolygon(Corridor[Index]);
            var NextPolyIndex = Corridor[Index + 1];
            var Found = CurrentPoly.TryGetPortal(NextPolyIndex, out var Portal);
            if (Found)
            {
                var Left = NavMesh.GetVertex(Portal.LeftVertex);
                var Right = NavMesh.GetVertex(Portal.RightVertex);
                Portals.Add(new PortalSegment(Left, Right));
            }
        }

        Portals.Add(new PortalSegment(GoalPos, GoalPos));
        return Portals;
    }

    private static List<FunnelCorner> RunFunnelStringPull(List<PortalSegment> Portals)
    {
        var Result = new List<FunnelCorner>
        {
            new FunnelCorner(Portals[0].Left, 0),
        };

        var PortalApex = Portals[0].Left;
        var PortalLeft = Portals[0].Left;
        var PortalRight = Portals[0].Right;
        var ApexIndex = 0;
        var LeftIndex = 0;
        var RightIndex = 0;

        var MaxIterations = Portals.Count * Portals.Count + 64;
        var Iterations = 0;

        for (var Index = 1; Index < Portals.Count && Iterations < MaxIterations; Index++)
        {
            Iterations++;
            var Left = Portals[Index].Left;
            var Right = Portals[Index].Right;

            // Update right boundary of funnel.
            if (SignedAreaLeftXZ(PortalApex, PortalRight, Right) >= -1e-6f)
            {
                if (SamePointXZ(PortalApex, PortalRight) ||
                    SamePointXZ(PortalApex, PortalLeft) ||
                    SignedAreaLeftXZ(PortalApex, PortalLeft, Right) < 0f)
                {
                    PortalRight = Right;
                    RightIndex = Index;
                }
                else
                {
                    AppendCornerIfDistinct(Result, PortalLeft, LeftIndex);
                    PortalApex = PortalLeft;
                    ApexIndex = LeftIndex;
                    PortalLeft = PortalApex;
                    PortalRight = PortalApex;
                    LeftIndex = ApexIndex;
                    RightIndex = ApexIndex;
                    Index = ApexIndex;
                    continue;
                }
            }

            // Update left boundary of funnel.
            if (SignedAreaLeftXZ(PortalApex, PortalLeft, Left) <= 1e-6f)
            {
                if (SamePointXZ(PortalApex, PortalLeft) ||
                    SamePointXZ(PortalApex, PortalRight) ||
                    SignedAreaLeftXZ(PortalApex, PortalRight, Left) > 0f)
                {
                    PortalLeft = Left;
                    LeftIndex = Index;
                }
                else
                {
                    AppendCornerIfDistinct(Result, PortalRight, RightIndex);
                    PortalApex = PortalRight;
                    ApexIndex = RightIndex;
                    PortalLeft = PortalApex;
                    PortalRight = PortalApex;
                    LeftIndex = ApexIndex;
                    RightIndex = ApexIndex;
                    Index = ApexIndex;
                    continue;
                }
            }
        }

        var LastIndex = Portals.Count - 1;
        AppendCornerIfDistinct(Result, Portals[LastIndex].Left, LastIndex);
        if (Result.Count == 1)
        {
            Result.Add(new FunnelCorner(Portals[LastIndex].Left, LastIndex));
        }
        return Result;
    }

    private static List<Vector3> BuildSlopeFollowing3DPath(
        List<FunnelCorner> Corners,
        List<PortalSegment> Portals)
    {
        var Output = new List<Vector3>(Corners.Count * 2)
        {
            Corners[0].Position,
        };

        for (var SegIndex = 0; SegIndex + 1 < Corners.Count; SegIndex++)
        {
            var SegStart = Corners[SegIndex];
            var SegEnd = Corners[SegIndex + 1];

            var FirstPortal = Math.Max(1, SegStart.PortalIndex + 1);
            var LastPortal = Math.Min(Portals.Count - 2, SegEnd.PortalIndex - 1);

            if (FirstPortal > LastPortal)
            {
                AppendPointIfDistinct(Output, SegEnd.Position);
                continue;
            }

            var Crossings = new List<(float SegT, Vector3 Point)>(LastPortal - FirstPortal + 1);
            for (var PortalIdx = FirstPortal; PortalIdx <= LastPortal; PortalIdx++)
            {
                var Portal = Portals[PortalIdx];
                var Intersected = TryIntersectSegmentsXZ(
                    SegStart.Position,
                    SegEnd.Position,
                    Portal.Left,
                    Portal.Right,
                    out var SegT,
                    out var PortalT);
                if (!Intersected || SegT <= 1e-4f || SegT >= 1f - 1e-4f)
                {
                    continue;
                }
                var ClampedPortalT = Math.Clamp(PortalT, 0f, 1f);
                var CrossingPoint = Vector3.Lerp(Portal.Left, Portal.Right, ClampedPortalT);
                Crossings.Add((SegT, CrossingPoint));
            }

            if (Crossings.Count == 0)
            {
                AppendPointIfDistinct(Output, SegEnd.Position);
                continue;
            }

            Crossings.Sort((First, Second) => First.SegT.CompareTo(Second.SegT));
            var SegmentPoints = new List<Vector3>(Crossings.Count + 2)
            {
                SegStart.Position,
            };
            for (var Index = 0; Index < Crossings.Count; Index++)
            {
                AppendPointIfDistinct(SegmentPoints, Crossings[Index].Point);
            }
            AppendPointIfDistinct(SegmentPoints, SegEnd.Position);

            var Simplified = SimplifyCollinear3D(SegmentPoints, SlopeBreakTolerance);
            for (var Index = 1; Index < Simplified.Count; Index++)
            {
                AppendPointIfDistinct(Output, Simplified[Index]);
            }
        }

        if (Output.Count == 1)
        {
            Output.Add(Corners[Corners.Count - 1].Position);
        }
        return Output;
    }

    private static List<Vector3> SimplifyCollinear3D(List<Vector3> Points, float Tolerance)
    {
        if (Points.Count <= 2)
        {
            return Points;
        }
        var Result = new List<Vector3>(Points.Count);
        SimplifyRecursive(Points, 0, Points.Count - 1, Tolerance * Tolerance, Result);
        Result.Add(Points[Points.Count - 1]);
        return Result;
    }

    private static void SimplifyRecursive(
        List<Vector3> Points,
        int StartIndex,
        int EndIndex,
        float ToleranceSq,
        List<Vector3> Output)
    {
        var Start = Points[StartIndex];
        var End = Points[EndIndex];
        var MaxDistSq = -1f;
        var SplitIndex = -1;

        for (var Index = StartIndex + 1; Index < EndIndex; Index++)
        {
            var DistSq = DistanceToSegmentSquared3D(Points[Index], Start, End);
            if (DistSq > MaxDistSq)
            {
                MaxDistSq = DistSq;
                SplitIndex = Index;
            }
        }

        if (SplitIndex > StartIndex && MaxDistSq > ToleranceSq)
        {
            SimplifyRecursive(Points, StartIndex, SplitIndex, ToleranceSq, Output);
            SimplifyRecursive(Points, SplitIndex, EndIndex, ToleranceSq, Output);
        }
        else
        {
            Output.Add(Start);
        }
    }

    private static float DistanceToSegmentSquared3D(Vector3 Point, Vector3 Start, Vector3 End)
    {
        var Segment = End - Start;
        var LengthSq = Segment.LengthSquared();
        if (LengthSq <= 1e-12f)
        {
            return Vector3.DistanceSquared(Point, Start);
        }
        var T = Math.Clamp(Vector3.Dot(Point - Start, Segment) / LengthSq, 0f, 1f);
        return Vector3.DistanceSquared(Point, Start + Segment * T);
    }

    private static bool TryIntersectSegmentsXZ(
        Vector3 SegA,
        Vector3 SegB,
        Vector3 PortalA,
        Vector3 PortalB,
        out float SegT,
        out float PortalT)
    {
        var DAx = SegB.X - SegA.X;
        var DAz = SegB.Z - SegA.Z;
        var DBx = PortalB.X - PortalA.X;
        var DBz = PortalB.Z - PortalA.Z;

        var Denom = DAx * DBz - DAz * DBx;
        if (MathF.Abs(Denom) <= 1e-10f)
        {
            SegT = 0f;
            PortalT = 0f;
            return false;
        }

        var Rx = PortalA.X - SegA.X;
        var Rz = PortalA.Z - SegA.Z;
        SegT = (Rx * DBz - Rz * DBx) / Denom;
        PortalT = (Rx * DAz - Rz * DAx) / Denom;
        return float.IsFinite(SegT) && float.IsFinite(PortalT);
    }

    // Positive when C is strictly to the LEFT of directed ray A -> B in right-handed (+Y up) XZ space.
    private static float SignedAreaLeftXZ(Vector3 A, Vector3 B, Vector3 C)
    {
        return (C.X - A.X) * (B.Z - A.Z) - (C.Z - A.Z) * (B.X - A.X);
    }

    private static bool SamePointXZ(Vector3 First, Vector3 Second)
    {
        var Dx = First.X - Second.X;
        var Dz = First.Z - Second.Z;
        return Dx * Dx + Dz * Dz <= SamePointEpsilonSq;
    }

    private static void AppendCornerIfDistinct(List<FunnelCorner> List, Vector3 Point, int PortalIndex)
    {
        if (List.Count == 0 || Vector3.DistanceSquared(List[List.Count - 1].Position, Point) > SamePointEpsilonSq)
        {
            List.Add(new FunnelCorner(Point, PortalIndex));
        }
    }

    private static void AppendPointIfDistinct(List<Vector3> List, Vector3 Point)
    {
        if (List.Count == 0 || Vector3.DistanceSquared(List[List.Count - 1], Point) > SamePointEpsilonSq)
        {
            List.Add(Point);
        }
    }

    private static bool IsWithinBounds(Vector3 Point, Vector3 Min, Vector3 Max, float Margin)
    {
        return Point.X >= Min.X - Margin && Point.X <= Max.X + Margin &&
            Point.Y >= Min.Y - Margin && Point.Y <= Max.Y + Margin &&
            Point.Z >= Min.Z - Margin && Point.Z <= Max.Z + Margin;
    }

    private static NavPathResult Failure(string Code)
    {
        return new NavPathResult(false, Code, Array.Empty<Vector3>());
    }

    private static NavPathResult Success(IReadOnlyList<Vector3> Points)
    {
        return new NavPathResult(true, "NAV_PATH_COMPLETE", Array.AsReadOnly(Points.ToArray()));
    }

    private readonly record struct PortalSegment(Vector3 Left, Vector3 Right);

    private readonly record struct FunnelCorner(Vector3 Position, int PortalIndex);
}
