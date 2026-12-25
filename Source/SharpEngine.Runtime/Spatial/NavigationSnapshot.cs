using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Components;

namespace SharpEngine.Spatial;

public sealed record NavPathResult(bool Success, string Code, IReadOnlyList<Vector3> Points);

public sealed record NavAgentObservation(string EntityId, string ComponentId, NavAgentStatus Status,
    string Code, Vector3 Position, Vector3 Velocity, float RemainingDistance, IReadOnlyList<Vector3> Path);

/// <summary>Planar XZ and 3D NavMesh navigation. Configuration is authoritative; baked meshes and paths are derived.</summary>
public sealed class NavigationSnapshot
{
    private readonly SpatialScene Scene;
    private readonly CollisionSnapshot Collision;
    public ulong Revision
    {
        get;
    }
    public IReadOnlyList<NavAgentObservation> Agents
    {
        get;
    }

    internal NavigationSnapshot(SpatialScene Scene, ulong Revision, IReadOnlyList<NavAgentObservation> Agents)
    {
        this.Scene = Scene;
        this.Revision = Revision;
        this.Agents = Agents;
        Collision = new(Scene, Revision);
    }

    public NavPathResult FindPath(string SurfaceComponentId, Vector3 Start, Vector3 Destination,
        float? Radius = null, float? Height = null, string? IgnoreEntityId = null)
    {
        var Planner = CreatePlanner(SurfaceComponentId, Radius, Height, IgnoreEntityId);
        return Planner.FindPath(Start, Destination);
    }

    public NavMeshData? GetNavMesh(string SurfaceComponentId)
    {
        if (string.IsNullOrWhiteSpace(SurfaceComponentId))
        {
            return null;
        }
        return NavMeshBaker.BakeCached(Scene, Collision, SurfaceComponentId, null, null, null, out _);
    }

    public NavMeshSampleHit? SamplePosition(string SurfaceComponentId, Vector3 Point, float MaxDistance = 2.0f)
    {
        SpatialScene.RequireFinite(Point);
        if (!float.IsFinite(MaxDistance) || MaxDistance < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxDistance), "MaxDistance must be finite and nonnegative.");
        }
        if (string.IsNullOrWhiteSpace(SurfaceComponentId))
        {
            return null;
        }
        var ReadOk = NavMeshBaker.TryReadSurface(
            Scene,
            SurfaceComponentId,
            out var Mode,
            out var Matrix,
            out var Inverse,
            out var Settings,
            out _,
            out _);
        if (!ReadOk)
        {
            return null;
        }
        if (Mode == NavSurfaceMode.NavMesh3D)
        {
            var NavMesh = NavMeshBaker.BakeCached(Scene, Collision, SurfaceComponentId, null, null, null, out _);
            if (NavMesh is null)
            {
                return null;
            }
            return NavMeshQuery.SamplePosition(NavMesh, Point, MaxDistance);
        }

        var Local = Vector3.Transform(Point, Inverse);
        var HalfX = Settings.Size.X * 0.5f;
        var HalfZ = Settings.Size.Y * 0.5f;
        var ClampedLocal = new Vector3(
            Math.Clamp(Local.X, -HalfX, HalfX),
            0f,
            Math.Clamp(Local.Z, -HalfZ, HalfZ));
        var Projected = Vector3.Transform(ClampedLocal, Matrix);
        var Distance = Vector3.Distance(Point, Projected);
        if (Distance > MaxDistance)
        {
            return null;
        }
        return new NavMeshSampleHit(Projected, Vector3.UnitY, 0, Distance);
    }

    internal NavPlanner CreatePlanner(string SurfaceComponentId, float? Radius, float? Height, string? IgnoreEntityId)
    {
        return new(Scene, Collision, SurfaceComponentId, Radius, Height, IgnoreEntityId);
    }

    public JsonObject ToJson()
    {
        return new()
        {
            ["schemaVersion"] = 1,
            ["context"] = "runtime",
            ["revision"] = Revision,
            ["agents"] = new JsonArray(Agents.Select(Agent => (JsonNode)new JsonObject
            {
                ["entityId"] = Agent.EntityId,
                ["componentId"] = Agent.ComponentId,
                ["status"] = Agent.Status.ToString(),
                ["code"] = Agent.Code,
                ["position"] = SpatialScene.Json(Agent.Position),
                ["velocity"] = SpatialScene.Json(Agent.Velocity),
                ["remainingDistance"] = Agent.RemainingDistance,
                ["path"] = new JsonArray(Agent.Path.Select(Point => (JsonNode)SpatialScene.Json(Point)).ToArray()),
            }).ToArray()),
        };
    }
}

internal sealed class NavPlanner
{
    private readonly Matrix4x4 Matrix;
    private readonly Matrix4x4 Inverse;
    private readonly Vector2 Size;
    private readonly Vector2 Margin;
    private readonly int Columns;
    private readonly int Rows;
    private readonly ShapeGeometry[] Obstacles = [];
    private readonly float Radius;
    private readonly float Height;
    private readonly string? Error;
    private readonly NavMeshData? BakedNavMesh;
    internal readonly bool IsNavMesh3D;
    internal readonly float StepHeight;
    internal readonly string Fingerprint = "";

    internal NavPlanner(SpatialScene Scene, CollisionSnapshot Collision, string SurfaceComponentId,
        float? RadiusOverride, float? HeightOverride, string? IgnoreEntityId)
    {
        var ReadOk = NavMeshBaker.TryReadSurface(
            Scene,
            SurfaceComponentId,
            out var Mode,
            out Matrix,
            out Inverse,
            out var Settings,
            out var Surface,
            out var ReadError);
        if (!ReadOk)
        {
            Error = ReadError;
            return;
        }

        if (Mode == NavSurfaceMode.NavMesh3D)
        {
            IsNavMesh3D = true;
            StepHeight = Settings.StepHeight;
            var EffectiveRadius = RadiusOverride ?? Settings.AgentRadius;
            var EffectiveHeight = HeightOverride ?? Settings.AgentHeight;
            Radius = EffectiveRadius;
            Height = EffectiveHeight;
            if (!float.IsFinite(EffectiveRadius) || !float.IsFinite(EffectiveHeight) ||
                EffectiveRadius <= 0f || EffectiveHeight < EffectiveRadius * 2f)
            {
                Error = "NAV_AGENT_SHAPE";
                return;
            }
            BakedNavMesh = NavMeshBaker.BakeCached(
                Scene,
                Collision,
                SurfaceComponentId,
                EffectiveRadius,
                EffectiveHeight,
                IgnoreEntityId,
                out Error);
            if (BakedNavMesh is not null)
            {
                Obstacles = Collision.Obstacles(Settings.ObstacleMask, IgnoreEntityId);
                Fingerprint = BakedNavMesh.Fingerprint;
            }
            return;
        }

        Radius = RadiusOverride ?? 0.3f;
        Height = HeightOverride ?? 1.8f;
        if (!float.IsFinite(Radius) || !float.IsFinite(Height) || Radius <= 0 || Height < Radius * 2)
        {
            Error = "NAV_AGENT_SHAPE";
            return;
        }
        Size = Settings.Size;
        var CellSize = Settings.CellSize;
        Columns = (int)MathF.Ceiling(Size.X / CellSize);
        Rows = (int)MathF.Ceiling(Size.Y / CellSize);
        Margin = Radius * new Vector2(new Vector3(Inverse.M11, Inverse.M21, Inverse.M31).Length(),
            new Vector3(Inverse.M13, Inverse.M23, Inverse.M33).Length());
        Obstacles = Collision.Obstacles(Settings.ObstacleMask, IgnoreEntityId);
        Fingerprint = Surface!.ToJson().ToJsonString() + SpatialScene.Json(Matrix).ToJsonString() +
            string.Join('|', Obstacles.Select(Shape => Shape.Fingerprint));
    }

    internal NavMeshSampleHit? SampleSurfacePosition(Vector3 Point, float MaxDistance)
    {
        if (!IsNavMesh3D || BakedNavMesh is null || BakedNavMesh.IsEmpty)
        {
            return null;
        }
        return NavMeshQuery.SamplePosition(BakedNavMesh, Point, MaxDistance);
    }

    internal NavPathResult FindPath(Vector3 Start, Vector3 Destination)
    {
        if (Error is not null)
        {
            return Failure(Error);
        }
        if (IsNavMesh3D)
        {
            if (BakedNavMesh is null)
            {
                return Failure("NAV_SURFACE_UNAVAILABLE");
            }
            return NavMeshQuery.FindPathInternal(BakedNavMesh, Start, Destination, 0f, Obstacles);
        }
        SpatialScene.RequireFinite(Start);
        SpatialScene.RequireFinite(Destination);
        var LocalStart = Vector3.Transform(Start, Inverse);
        var LocalDestination = Vector3.Transform(Destination, Inverse);
        if (MathF.Abs(Start.Y - Matrix.M42) > 0.01f || MathF.Abs(Destination.Y - Matrix.M42) > 0.01f)
        {
            return Failure("NAV_ENDPOINT_OFF_PLANE");
        }
        if (!Inside(LocalStart) || !Inside(LocalDestination))
        {
            return Failure("NAV_ENDPOINT_OUTSIDE_SURFACE");
        }
        if (!Clear(Start, Start) || !Clear(Destination, Destination))
        {
            return Failure("NAV_ENDPOINT_BLOCKED");
        }
        if (Clear(Start, Destination))
        {
            return Success([Start, Destination]);
        }
        var StartIndex = Cell(LocalStart);
        var GoalIndex = Cell(LocalDestination);
        if (!Inside(Vector3.Transform(Center(StartIndex), Inverse)) || !Inside(Vector3.Transform(Center(GoalIndex), Inverse)) ||
            !Clear(Start, Center(StartIndex)) || !Clear(Center(GoalIndex), Destination))
        {
            return Failure("NAV_CELL_CONNECTION_BLOCKED");
        }
        var Costs = Enumerable.Repeat(float.PositiveInfinity, Columns * Rows).ToArray();
        var Previous = Enumerable.Repeat(-1, Costs.Length).ToArray();
        var Closed = new bool[Costs.Length];
        var Queue = new PriorityQueue<int, (float Score, int Index)>();
        var Edges = new Dictionary<(int, int), bool>();
        Costs[StartIndex] = 0;
        Queue.Enqueue(StartIndex, (0, StartIndex));
        while (Queue.Count > 0)
        {
            var Current = Queue.Dequeue();
            if (Closed[Current])
            {
                continue;
            }
            if (Current == GoalIndex)
            {
                var Indices = new List<int>();
                for (var Index = GoalIndex; Index != -1; Index = Previous[Index])
                {
                    Indices.Add(Index);
                }
                Indices.Reverse();
                var Points = new List<Vector3>
                {
                    Start,
                };
                Points.AddRange(Indices.Select(Center));
                Points.Add(Destination);
                return Success(Simplify(Points));
            }
            Closed[Current] = true;
            foreach (var Next in Neighbors(Current))
            {
                if (Closed[Next])
                {
                    continue;
                }
                var Key = (Math.Min(Current, Next), Math.Max(Current, Next));
                var Known = Edges.TryGetValue(Key, out var Passable);
                if (!Known)
                {
                    Passable = Clear(Center(Current), Center(Next));
                    Edges.Add(Key, Passable);
                }
                if (!Passable)
                {
                    continue;
                }
                var Cost = Costs[Current] + Vector3.Distance(Center(Current), Center(Next));
                if (Cost >= Costs[Next])
                {
                    continue;
                }
                Costs[Next] = Cost;
                Previous[Next] = Current;
                Queue.Enqueue(Next, (Cost + Vector3.Distance(Center(Next), Center(GoalIndex)), Next));
            }
        }
        return Failure("NAV_NO_PATH");
    }

    private List<Vector3> Simplify(List<Vector3> Points)
    {
        var Result = new List<Vector3>
        {
            Points[0],
        };
        var Current = 0;
        while (Current < Points.Count - 1)
        {
            var Next = Points.Count - 1;
            while (Next > Current + 1 && !Clear(Points[Current], Points[Next]))
            {
                Next--;
            }
            Result.Add(Points[Next]);
            Current = Next;
        }
        return Result;
    }

    internal bool Clear(Vector3 Start, Vector3 End)
    {
        Vector3 Support(Vector3 Direction)
        {
            var Base = Vector3.Dot(Start, Direction) >= Vector3.Dot(End, Direction) ? Start : End;
            var Cap = Direction.Y >= 0 ? Height - Radius : Radius;
            // Keep a small ground clearance so a collider ending at the walk plane
            // does not block the agent solely through numerical contact.
            return Base + Vector3.UnitY * (Cap + 0.002f) + Vector3.Normalize(Direction) * Radius;
        }
        return Obstacles.All(Shape => !Shape.Intersects(Support));
    }

    private bool Inside(Vector3 Point)
    {
        return MathF.Abs(Point.X) <= Size.X / 2 - Margin.X && MathF.Abs(Point.Z) <= Size.Y / 2 - Margin.Y;
    }

    private int Cell(Vector3 Point)
    {
        var X = Math.Clamp((int)((Point.X / Size.X + 0.5f) * Columns), 0, Columns - 1);
        var Z = Math.Clamp((int)((Point.Z / Size.Y + 0.5f) * Rows), 0, Rows - 1);
        return Z * Columns + X;
    }

    private Vector3 Center(int Index)
    {
        return Vector3.Transform(new Vector3(((Index % Columns + 0.5f) / Columns - 0.5f) * Size.X,
            0, ((Index / Columns + 0.5f) / Rows - 0.5f) * Size.Y), Matrix);
    }

    private IEnumerable<int> Neighbors(int Index)
    {
        var X = Index % Columns;
        var Z = Index / Columns;
        foreach (var Offset in new[]
        {
            (-1, 0),
            (1, 0),
            (0, -1),
            (0, 1),
        })
        {
            var NextX = X + Offset.Item1;
            var NextZ = Z + Offset.Item2;
            if (NextX < 0 || NextX >= Columns || NextZ < 0 || NextZ >= Rows)
            {
                continue;
            }
            var Next = NextZ * Columns + NextX;
            var Local = Vector3.Transform(Center(Next), Inverse);
            if (Inside(Local))
            {
                yield return Next;
            }
        }
    }

    private static NavPathResult Failure(string Code) { return new(false, Code, Array.Empty<Vector3>()); }
    private static NavPathResult Success(IEnumerable<Vector3> Points) { return new(true, "NAV_PATH_COMPLETE", Array.AsReadOnly(Points.ToArray())); }
}
