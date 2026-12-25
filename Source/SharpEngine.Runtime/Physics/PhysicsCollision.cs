using System.Numerics;
using SharpEngine.Mathematics;

namespace SharpEngine.Physics;

internal readonly record struct PhysicsContactPoint(Vector3 Position, float Penetration);

internal sealed class PhysicsManifold
{
    public readonly PhysicsPairKey Pair;
    public readonly PhysicsColliderGeometry ColliderA;
    public readonly PhysicsColliderGeometry ColliderB;
    public readonly Vector3 Normal;
    public readonly PhysicsContactPoint[] Points;
    public readonly float MaxPenetration;

    public PhysicsManifold(
        PhysicsPairKey Pair,
        PhysicsColliderGeometry ColliderA,
        PhysicsColliderGeometry ColliderB,
        Vector3 Normal,
        PhysicsContactPoint[] Points)
    {
        this.Pair = Pair;
        this.ColliderA = ColliderA;
        this.ColliderB = ColliderB;
        this.Normal = Normal;
        this.Points = Points;
        var Deepest = 0f;
        for (var Index = 0; Index < Points.Length; Index++)
        {
            if (Points[Index].Penetration > Deepest)
            {
                Deepest = Points[Index].Penetration;
            }
        }
        MaxPenetration = Deepest;
    }
}

internal static class PhysicsCollision
{
    private const float AabbOverlapEpsilon = 1e-5f;
    private const float ParallelAxisEpsilon = 1e-8f;
    private const float BoxFaceAxisPreference = 1.001f;
    private const int MaxGjkIterations = 64;
    private const int MaxEpaIterations = 64;
    private const int MaxEpaFaces = 256;

    public static bool OverlapsAabb(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        return First.AabbMax.X >= Second.AabbMin.X - AabbOverlapEpsilon &&
            First.AabbMin.X <= Second.AabbMax.X + AabbOverlapEpsilon &&
            First.AabbMax.Y >= Second.AabbMin.Y - AabbOverlapEpsilon &&
            First.AabbMin.Y <= Second.AabbMax.Y + AabbOverlapEpsilon &&
            First.AabbMax.Z >= Second.AabbMin.Z - AabbOverlapEpsilon &&
            First.AabbMin.Z <= Second.AabbMax.Z + AabbOverlapEpsilon;
    }

    public static bool TestOverlap(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        if (!OverlapsAabb(First, Second))
        {
            return false;
        }
        if (First.Kind == PhysicsShapeKind.Mesh || Second.Kind == PhysicsShapeKind.Mesh)
        {
            var MeshManifold = GenerateManifold(First, Second);
            return MeshManifold is not null;
        }
        if (First.UseGjkFallback || Second.UseGjkFallback)
        {
            return TryRunGjk(First, Second, out _);
        }
        var Manifold = GenerateManifold(First, Second);
        return Manifold is not null;
    }

    public static PhysicsManifold? GenerateManifold(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        if (!OverlapsAabb(First, Second))
        {
            return null;
        }

        if (First.Kind == PhysicsShapeKind.Mesh && Second.Kind == PhysicsShapeKind.Mesh)
        {
            return null;
        }
        if (First.Kind != PhysicsShapeKind.Mesh && Second.Kind == PhysicsShapeKind.Mesh)
        {
            return CollidePrimitiveMesh(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Mesh && Second.Kind != PhysicsShapeKind.Mesh)
        {
            return FlipManifold(CollidePrimitiveMesh(Second, First), First, Second);
        }

        if (First.UseGjkFallback || Second.UseGjkFallback)
        {
            return CollideGjkEpa(First, Second);
        }

        if (First.Kind == PhysicsShapeKind.Sphere && Second.Kind == PhysicsShapeKind.Sphere)
        {
            return CollideSphereSphere(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Sphere && Second.Kind == PhysicsShapeKind.Box)
        {
            return CollideSphereBox(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Box && Second.Kind == PhysicsShapeKind.Sphere)
        {
            return FlipManifold(CollideSphereBox(Second, First), First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Sphere && Second.Kind == PhysicsShapeKind.Capsule)
        {
            return CollideSphereCapsule(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Capsule && Second.Kind == PhysicsShapeKind.Sphere)
        {
            return FlipManifold(CollideSphereCapsule(Second, First), First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Capsule && Second.Kind == PhysicsShapeKind.Capsule)
        {
            return CollideCapsuleCapsule(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Capsule && Second.Kind == PhysicsShapeKind.Box)
        {
            return CollideCapsuleBox(First, Second);
        }
        if (First.Kind == PhysicsShapeKind.Box && Second.Kind == PhysicsShapeKind.Capsule)
        {
            return FlipManifold(CollideCapsuleBox(Second, First), First, Second);
        }
        return CollideBoxBox(First, Second);
    }

    private static PhysicsManifold? FlipManifold(
        PhysicsManifold? Flipped,
        PhysicsColliderGeometry First,
        PhysicsColliderGeometry Second)
    {
        if (Flipped is null)
        {
            return null;
        }
        var Pair = new PhysicsPairKey(First.Input.ColliderId, Second.Input.ColliderId);
        return new PhysicsManifold(Pair, First, Second, -Flipped.Normal, Flipped.Points);
    }

    private static PhysicsManifold? CollideSphereSphere(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        return CollideSpherePair(
            First,
            Second,
            First.WorldCenter,
            First.WorldRadius,
            Second.WorldCenter,
            Second.WorldRadius);
    }

    private static PhysicsManifold? CollideSpherePair(
        PhysicsColliderGeometry First,
        PhysicsColliderGeometry Second,
        Vector3 CenterA,
        float RadiusA,
        Vector3 CenterB,
        float RadiusB)
    {
        var Delta = CenterB - CenterA;
        var DistanceSquared = Delta.LengthSquared();
        var RadiusSum = RadiusA + RadiusB;
        if (DistanceSquared > RadiusSum * RadiusSum)
        {
            return null;
        }

        Vector3 Normal;
        float Penetration;
        Vector3 Position;
        if (DistanceSquared > 1e-12f)
        {
            var Distance = MathF.Sqrt(DistanceSquared);
            Normal = Delta / Distance;
            Penetration = RadiusSum - Distance;
            Position = CenterA + Normal * (RadiusA - Penetration * 0.5f);
        }
        else
        {
            Normal = Vector3.UnitY;
            Penetration = RadiusSum;
            Position = CenterA;
        }

        var Pair = new PhysicsPairKey(First.Input.ColliderId, Second.Input.ColliderId);
        var Points = new PhysicsContactPoint[]
        {
            new PhysicsContactPoint(Position, MathF.Max(0f, Penetration)),
        };
        return new PhysicsManifold(Pair, First, Second, Normal, Points);
    }

    private static PhysicsManifold? CollideSphereBox(PhysicsColliderGeometry Sphere, PhysicsColliderGeometry Box)
    {
        var Offset = Sphere.WorldCenter - Box.WorldCenter;
        var Local = new Vector3(
            Vector3.Dot(Offset, Box.AxisX),
            Vector3.Dot(Offset, Box.AxisY),
            Vector3.Dot(Offset, Box.AxisZ));

        var Clamped = new Vector3(
            Math.Clamp(Local.X, -Box.HalfExtents.X, Box.HalfExtents.X),
            Math.Clamp(Local.Y, -Box.HalfExtents.Y, Box.HalfExtents.Y),
            Math.Clamp(Local.Z, -Box.HalfExtents.Z, Box.HalfExtents.Z));

        var LocalDifference = Local - Clamped;
        var DistanceSquared = LocalDifference.LengthSquared();

        Vector3 NormalBoxToSphere;
        float Penetration;
        Vector3 ContactPosition;

        if (DistanceSquared > 1e-12f)
        {
            if (DistanceSquared > Sphere.WorldRadius * Sphere.WorldRadius)
            {
                return null;
            }
            var Distance = MathF.Sqrt(DistanceSquared);
            var LocalNormal = LocalDifference / Distance;
            NormalBoxToSphere = NormalizeOrFallback(
                LocalNormal.X * Box.AxisX + LocalNormal.Y * Box.AxisY + LocalNormal.Z * Box.AxisZ,
                Vector3.UnitY);
            Penetration = Sphere.WorldRadius - Distance;
            var ClosestWorld = Box.WorldCenter +
                Clamped.X * Box.AxisX + Clamped.Y * Box.AxisY + Clamped.Z * Box.AxisZ;
            ContactPosition = ClosestWorld - NormalBoxToSphere * (Penetration * 0.5f);
        }
        else
        {
            var FaceDistanceX = Box.HalfExtents.X - MathF.Abs(Local.X);
            var FaceDistanceY = Box.HalfExtents.Y - MathF.Abs(Local.Y);
            var FaceDistanceZ = Box.HalfExtents.Z - MathF.Abs(Local.Z);

            var ClosestLocal = Local;
            float FaceDepth;
            if (FaceDistanceX <= FaceDistanceY && FaceDistanceX <= FaceDistanceZ)
            {
                var Sign = Local.X >= 0f ? 1f : -1f;
                NormalBoxToSphere = Box.AxisX * Sign;
                FaceDepth = FaceDistanceX;
                ClosestLocal.X = Box.HalfExtents.X * Sign;
            }
            else if (FaceDistanceY <= FaceDistanceZ)
            {
                var Sign = Local.Y >= 0f ? 1f : -1f;
                NormalBoxToSphere = Box.AxisY * Sign;
                FaceDepth = FaceDistanceY;
                ClosestLocal.Y = Box.HalfExtents.Y * Sign;
            }
            else
            {
                var Sign = Local.Z >= 0f ? 1f : -1f;
                NormalBoxToSphere = Box.AxisZ * Sign;
                FaceDepth = FaceDistanceZ;
                ClosestLocal.Z = Box.HalfExtents.Z * Sign;
            }

            Penetration = Sphere.WorldRadius + FaceDepth;
            ContactPosition = Box.WorldCenter +
                ClosestLocal.X * Box.AxisX + ClosestLocal.Y * Box.AxisY + ClosestLocal.Z * Box.AxisZ;
        }

        var NormalSphereToBox = -NormalBoxToSphere;
        var Pair = new PhysicsPairKey(Sphere.Input.ColliderId, Box.Input.ColliderId);
        var Points = new PhysicsContactPoint[]
        {
            new PhysicsContactPoint(ContactPosition, MathF.Max(0f, Penetration)),
        };
        return new PhysicsManifold(Pair, Sphere, Box, NormalSphereToBox, Points);
    }

    private static PhysicsManifold? CollideSphereCapsule(PhysicsColliderGeometry Sphere, PhysicsColliderGeometry Capsule)
    {
        var ClosestOnCapsule = ClosestPointOnSegment(Sphere.WorldCenter, Capsule.SegmentA, Capsule.SegmentB);
        return CollideSpherePair(
            Sphere,
            Capsule,
            Sphere.WorldCenter,
            Sphere.WorldRadius,
            ClosestOnCapsule,
            Capsule.WorldRadius);
    }

    private static PhysicsManifold? CollideCapsuleCapsule(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        var DirA = First.SegmentB - First.SegmentA;
        var DirB = Second.SegmentB - Second.SegmentA;
        var LenSqA = DirA.LengthSquared();
        var LenSqB = DirB.LengthSquared();
        var RadiusSum = First.WorldRadius + Second.WorldRadius;

        if (LenSqA > 1e-10f && LenSqB > 1e-10f)
        {
            var CrossAxis = Vector3.Cross(DirA, DirB);
            if (CrossAxis.LengthSquared() <= 1e-8f * LenSqA * LenSqB)
            {
                var ProjB0 = Vector3.Dot(Second.SegmentA - First.SegmentA, DirA) / LenSqA;
                var ProjB1 = Vector3.Dot(Second.SegmentB - First.SegmentA, DirA) / LenSqA;
                var OverlapMin = MathF.Max(0f, MathF.Min(ProjB0, ProjB1));
                var OverlapMax = MathF.Min(1f, MathF.Max(ProjB0, ProjB1));

                if (OverlapMax - OverlapMin > 1e-3f)
                {
                    var PointA0 = First.SegmentA + DirA * OverlapMin;
                    var PointA1 = First.SegmentA + DirA * OverlapMax;
                    var PointB0 = ClosestPointOnSegment(PointA0, Second.SegmentA, Second.SegmentB);
                    var PointB1 = ClosestPointOnSegment(PointA1, Second.SegmentA, Second.SegmentB);

                    var MidA = (PointA0 + PointA1) * 0.5f;
                    var MidB = (PointB0 + PointB1) * 0.5f;
                    var Delta = MidB - MidA;
                    var DistSq = Delta.LengthSquared();
                    if (DistSq <= RadiusSum * RadiusSum)
                    {
                        Vector3 Normal;
                        float Depth;
                        if (DistSq > 1e-12f)
                        {
                            var Dist = MathF.Sqrt(DistSq);
                            Normal = Delta / Dist;
                            Depth = RadiusSum - Dist;
                        }
                        else
                        {
                            Normal = Vector3.UnitY;
                            Depth = RadiusSum;
                        }

                        var Contact0 = PointA0 + Normal * (First.WorldRadius - Depth * 0.5f);
                        var Contact1 = PointA1 + Normal * (First.WorldRadius - Depth * 0.5f);
                        var PairParallel = new PhysicsPairKey(First.Input.ColliderId, Second.Input.ColliderId);
                        var ParallelPoints = new PhysicsContactPoint[]
                        {
                            new PhysicsContactPoint(Contact0, MathF.Max(0f, Depth)),
                            new PhysicsContactPoint(Contact1, MathF.Max(0f, Depth)),
                        };
                        return new PhysicsManifold(PairParallel, First, Second, Normal, ParallelPoints);
                    }
                }
            }
        }

        ClosestPointsBetweenSegments(
            First.SegmentA,
            First.SegmentB,
            Second.SegmentA,
            Second.SegmentB,
            out var ClosestA,
            out var ClosestB);

        return CollideSpherePair(
            First,
            Second,
            ClosestA,
            First.WorldRadius,
            ClosestB,
            Second.WorldRadius);
    }

    private static PhysicsManifold? CollideCapsuleBox(PhysicsColliderGeometry Capsule, PhysicsColliderGeometry Box)
    {
        var LocalP0 = WorldToBoxLocal(Capsule.SegmentA, Box);
        var LocalP1 = WorldToBoxLocal(Capsule.SegmentB, Box);

        ClosestPointSegmentAabb(LocalP0, LocalP1, Box.HalfExtents, out var BestSegmentLocal, out var BestBoxLocal);
        var LocalDiff = BestSegmentLocal - BestBoxLocal;
        var DistanceSquared = LocalDiff.LengthSquared();

        Vector3 LocalNormalBoxToCapsule;
        float PrimaryDepth;
        Vector3 PrimaryContactLocal;

        if (DistanceSquared > 1e-12f)
        {
            if (DistanceSquared > Capsule.WorldRadius * Capsule.WorldRadius)
            {
                return null;
            }
            var Distance = MathF.Sqrt(DistanceSquared);
            LocalNormalBoxToCapsule = LocalDiff / Distance;
            PrimaryDepth = Capsule.WorldRadius - Distance;
            PrimaryContactLocal = BestBoxLocal - LocalNormalBoxToCapsule * (PrimaryDepth * 0.5f);
        }
        else
        {
            var DeepestPoint = FindDeepestSegmentPointInAabb(LocalP0, LocalP1, Box.HalfExtents);
            var FaceDistX = Box.HalfExtents.X - MathF.Abs(DeepestPoint.X);
            var FaceDistY = Box.HalfExtents.Y - MathF.Abs(DeepestPoint.Y);
            var FaceDistZ = Box.HalfExtents.Z - MathF.Abs(DeepestPoint.Z);

            var SurfacePoint = DeepestPoint;
            float FaceDepth;
            if (FaceDistX <= FaceDistY && FaceDistX <= FaceDistZ)
            {
                var Sign = DeepestPoint.X >= 0f ? 1f : -1f;
                LocalNormalBoxToCapsule = new Vector3(Sign, 0f, 0f);
                FaceDepth = FaceDistX;
                SurfacePoint.X = Box.HalfExtents.X * Sign;
            }
            else if (FaceDistY <= FaceDistZ)
            {
                var Sign = DeepestPoint.Y >= 0f ? 1f : -1f;
                LocalNormalBoxToCapsule = new Vector3(0f, Sign, 0f);
                FaceDepth = FaceDistY;
                SurfacePoint.Y = Box.HalfExtents.Y * Sign;
            }
            else
            {
                var Sign = DeepestPoint.Z >= 0f ? 1f : -1f;
                LocalNormalBoxToCapsule = new Vector3(0f, 0f, Sign);
                FaceDepth = FaceDistZ;
                SurfacePoint.Z = Box.HalfExtents.Z * Sign;
            }

            PrimaryDepth = Capsule.WorldRadius + FaceDepth;
            PrimaryContactLocal = SurfacePoint;
        }

        var WorldNormalCapsuleToBox = NormalizeOrFallback(
            -(LocalNormalBoxToCapsule.X * Box.AxisX +
              LocalNormalBoxToCapsule.Y * Box.AxisY +
              LocalNormalBoxToCapsule.Z * Box.AxisZ),
            -Vector3.UnitY);

        var Contacts = new List<PhysicsContactPoint>(2);
        var SegDelta = LocalP1 - LocalP0;
        var SegLengthSq = SegDelta.LengthSquared();
        if (SegLengthSq > 1e-8f)
        {
            var SegDir = SegDelta / MathF.Sqrt(SegLengthSq);
            if (MathF.Abs(Vector3.Dot(SegDir, LocalNormalBoxToCapsule)) < 0.25f)
            {
                var DominantAxis = FindDominantAxis(LocalNormalBoxToCapsule);
                var Clipped = ClipSegmentToFaceBounds(LocalP0, LocalP1, Box.HalfExtents, DominantAxis, out var ClippedA, out var ClippedB);
                if (Clipped)
                {
                    TryAddCapsuleEndcapContact(ClippedA, Box, Capsule.WorldRadius, LocalNormalBoxToCapsule, Contacts);
                    if (Vector3.DistanceSquared(ClippedA, ClippedB) > 1e-6f)
                    {
                        TryAddCapsuleEndcapContact(ClippedB, Box, Capsule.WorldRadius, LocalNormalBoxToCapsule, Contacts);
                    }
                }
            }
        }

        if (Contacts.Count == 0)
        {
            var PrimaryWorld = BoxLocalToWorld(PrimaryContactLocal, Box);
            Contacts.Add(new PhysicsContactPoint(PrimaryWorld, MathF.Max(0f, PrimaryDepth)));
        }

        var Pair = new PhysicsPairKey(Capsule.Input.ColliderId, Box.Input.ColliderId);
        return new PhysicsManifold(Pair, Capsule, Box, WorldNormalCapsuleToBox, Contacts.ToArray());
    }

    private static void TryAddCapsuleEndcapContact(
        Vector3 LocalEndPoint,
        PhysicsColliderGeometry Box,
        float CapsuleRadius,
        Vector3 LocalNormalBoxToCapsule,
        List<PhysicsContactPoint> Contacts)
    {
        var Clamped = new Vector3(
            Math.Clamp(LocalEndPoint.X, -Box.HalfExtents.X, Box.HalfExtents.X),
            Math.Clamp(LocalEndPoint.Y, -Box.HalfExtents.Y, Box.HalfExtents.Y),
            Math.Clamp(LocalEndPoint.Z, -Box.HalfExtents.Z, Box.HalfExtents.Z));

        var Diff = LocalEndPoint - Clamped;
        var DistSq = Diff.LengthSquared();
        if (DistSq > CapsuleRadius * CapsuleRadius)
        {
            return;
        }

        float Depth;
        Vector3 ContactLocal;
        if (DistSq > 1e-12f)
        {
            var SignedDist = Vector3.Dot(Diff, LocalNormalBoxToCapsule);
            Depth = CapsuleRadius - MathF.Max(0f, SignedDist);
            if (Depth < 0f)
            {
                return;
            }
            ContactLocal = Clamped - LocalNormalBoxToCapsule * (Depth * 0.5f);
        }
        else
        {
            var Axis = FindDominantAxis(LocalNormalBoxToCapsule);
            var Sign = GetComponent(LocalNormalBoxToCapsule, Axis) >= 0f ? 1f : -1f;
            var FaceCoord = Box.GetHalfExtent(Axis) * Sign;
            var InsideDepth = (FaceCoord - GetComponent(LocalEndPoint, Axis)) * Sign;
            Depth = CapsuleRadius + MathF.Max(0f, InsideDepth);
            ContactLocal = LocalEndPoint;
            SetComponent(ref ContactLocal, Axis, FaceCoord);
        }

        var ContactWorld = BoxLocalToWorld(ContactLocal, Box);
        Contacts.Add(new PhysicsContactPoint(ContactWorld, MathF.Max(0f, Depth)));
    }

    private static PhysicsManifold? CollideBoxBox(PhysicsColliderGeometry BoxA, PhysicsColliderGeometry BoxB)
    {
        var Translation = BoxB.WorldCenter - BoxA.WorldCenter;

        var BestFaceOverlap = float.PositiveInfinity;
        var BestFaceAxis = Vector3.UnitY;
        var BestFaceIndex = -1;

        for (var AxisIndex = 0; AxisIndex < 3; AxisIndex++)
        {
            var Axis = BoxA.GetAxis(AxisIndex);
            var Overlap = ComputeBoxAxisOverlap(BoxA, BoxB, Translation, Axis);
            if (Overlap < 0f)
            {
                return null;
            }
            if (Overlap < BestFaceOverlap)
            {
                BestFaceOverlap = Overlap;
                BestFaceAxis = Axis;
                BestFaceIndex = AxisIndex;
            }
        }

        for (var AxisIndex = 0; AxisIndex < 3; AxisIndex++)
        {
            var Axis = BoxB.GetAxis(AxisIndex);
            var Overlap = ComputeBoxAxisOverlap(BoxA, BoxB, Translation, Axis);
            if (Overlap < 0f)
            {
                return null;
            }
            if (Overlap < BestFaceOverlap)
            {
                BestFaceOverlap = Overlap;
                BestFaceAxis = Axis;
                BestFaceIndex = 3 + AxisIndex;
            }
        }

        var BestEdgeOverlap = float.PositiveInfinity;
        var BestEdgeAxis = Vector3.UnitY;
        var BestEdgeIndex = -1;

        for (var IndexA = 0; IndexA < 3; IndexA++)
        {
            var AxisA = BoxA.GetAxis(IndexA);
            for (var IndexB = 0; IndexB < 3; IndexB++)
            {
                var AxisB = BoxB.GetAxis(IndexB);
                var Cross = Vector3.Cross(AxisA, AxisB);
                var CrossLenSq = Cross.LengthSquared();
                if (CrossLenSq < ParallelAxisEpsilon)
                {
                    continue;
                }
                var UnitAxis = Cross / MathF.Sqrt(CrossLenSq);
                var Overlap = ComputeBoxAxisOverlap(BoxA, BoxB, Translation, UnitAxis);
                if (Overlap < 0f)
                {
                    return null;
                }
                if (Overlap < BestEdgeOverlap)
                {
                    BestEdgeOverlap = Overlap;
                    BestEdgeAxis = UnitAxis;
                    BestEdgeIndex = 6 + IndexA * 3 + IndexB;
                }
            }
        }

        var UseEdge = BestEdgeIndex >= 0 && BestEdgeOverlap * BoxFaceAxisPreference + 1e-5f < BestFaceOverlap;
        var BestIndex = UseEdge ? BestEdgeIndex : BestFaceIndex;
        var BestOverlap = UseEdge ? BestEdgeOverlap : BestFaceOverlap;
        var Normal = UseEdge ? BestEdgeAxis : BestFaceAxis;
        if (Vector3.Dot(Normal, Translation) < 0f)
        {
            Normal = -Normal;
        }

        var Pair = new PhysicsPairKey(BoxA.Input.ColliderId, BoxB.Input.ColliderId);

        if (UseEdge)
        {
            var EdgeIndexA = (BestIndex - 6) / 3;
            var EdgeIndexB = (BestIndex - 6) % 3;
            GetBoxSupportEdge(BoxA, EdgeIndexA, Normal, out var EdgeA0, out var EdgeA1);
            GetBoxSupportEdge(BoxB, EdgeIndexB, -Normal, out var EdgeB0, out var EdgeB1);
            ClosestPointsBetweenSegments(EdgeA0, EdgeA1, EdgeB0, EdgeB1, out var PointA, out var PointB);
            var EdgeContact = (PointA + PointB) * 0.5f;
            var EdgePoints = new PhysicsContactPoint[]
            {
                new PhysicsContactPoint(EdgeContact, MathF.Max(0f, BestOverlap)),
            };
            return new PhysicsManifold(Pair, BoxA, BoxB, Normal, EdgePoints);
        }

        PhysicsColliderGeometry ReferenceBox;
        PhysicsColliderGeometry IncidentBox;
        int ReferenceAxisIndex;
        Vector3 ReferenceNormal;

        if (BestIndex < 3)
        {
            ReferenceBox = BoxA;
            IncidentBox = BoxB;
            ReferenceAxisIndex = BestIndex;
            ReferenceNormal = Normal;
        }
        else
        {
            ReferenceBox = BoxB;
            IncidentBox = BoxA;
            ReferenceAxisIndex = BestIndex - 3;
            ReferenceNormal = -Normal;
        }

        var ReferenceExtent = ReferenceBox.GetHalfExtent(ReferenceAxisIndex);
        var ReferenceFaceCenter = ReferenceBox.WorldCenter + ReferenceNormal * ReferenceExtent;
        var TangentAxisIndex1 = (ReferenceAxisIndex + 1) % 3;
        var TangentAxisIndex2 = (ReferenceAxisIndex + 2) % 3;
        var TangentAxis1 = ReferenceBox.GetAxis(TangentAxisIndex1);
        var TangentAxis2 = ReferenceBox.GetAxis(TangentAxisIndex2);
        var TangentExtent1 = ReferenceBox.GetHalfExtent(TangentAxisIndex1);
        var TangentExtent2 = ReferenceBox.GetHalfExtent(TangentAxisIndex2);

        var IncidentPolygon = BuildIncidentFacePolygon(IncidentBox, ReferenceNormal);

        var Clipped = ClipPolygonAgainstPlane(IncidentPolygon, ReferenceFaceCenter + TangentAxis1 * TangentExtent1, TangentAxis1);
        Clipped = ClipPolygonAgainstPlane(Clipped, ReferenceFaceCenter - TangentAxis1 * TangentExtent1, -TangentAxis1);
        Clipped = ClipPolygonAgainstPlane(Clipped, ReferenceFaceCenter + TangentAxis2 * TangentExtent2, TangentAxis2);
        Clipped = ClipPolygonAgainstPlane(Clipped, ReferenceFaceCenter - TangentAxis2 * TangentExtent2, -TangentAxis2);

        var Candidates = new List<PhysicsContactPoint>(Clipped.Count);
        for (var Index = 0; Index < Clipped.Count; Index++)
        {
            var Vertex = Clipped[Index];
            var Separation = Vector3.Dot(Vertex - ReferenceFaceCenter, ReferenceNormal);
            if (Separation <= 1e-4f)
            {
                var Depth = MathF.Max(0f, -Separation);
                var ContactPos = Vertex - ReferenceNormal * (Separation * 0.5f);
                Candidates.Add(new PhysicsContactPoint(ContactPos, Depth));
            }
        }

        if (Candidates.Count == 0)
        {
            var FallbackPoint = ReferenceFaceCenter - ReferenceNormal * (BestOverlap * 0.5f);
            Candidates.Add(new PhysicsContactPoint(FallbackPoint, MathF.Max(0f, BestOverlap)));
        }

        var FinalPoints = Candidates.Count <= 4
            ? Candidates.ToArray()
            : ReduceManifoldToFour(Candidates, ReferenceNormal);

        return new PhysicsManifold(Pair, BoxA, BoxB, Normal, FinalPoints);
    }

    private static float ComputeBoxAxisOverlap(
        PhysicsColliderGeometry BoxA,
        PhysicsColliderGeometry BoxB,
        Vector3 Translation,
        Vector3 Axis)
    {
        var ProjectionA =
            BoxA.HalfExtents.X * MathF.Abs(Vector3.Dot(BoxA.AxisX, Axis)) +
            BoxA.HalfExtents.Y * MathF.Abs(Vector3.Dot(BoxA.AxisY, Axis)) +
            BoxA.HalfExtents.Z * MathF.Abs(Vector3.Dot(BoxA.AxisZ, Axis));
        var ProjectionB =
            BoxB.HalfExtents.X * MathF.Abs(Vector3.Dot(BoxB.AxisX, Axis)) +
            BoxB.HalfExtents.Y * MathF.Abs(Vector3.Dot(BoxB.AxisY, Axis)) +
            BoxB.HalfExtents.Z * MathF.Abs(Vector3.Dot(BoxB.AxisZ, Axis));
        var CenterDistance = MathF.Abs(Vector3.Dot(Translation, Axis));
        return ProjectionA + ProjectionB - CenterDistance;
    }

    private static void GetBoxSupportEdge(
        PhysicsColliderGeometry Box,
        int EdgeAxisIndex,
        Vector3 Direction,
        out Vector3 EdgeStart,
        out Vector3 EdgeEnd)
    {
        var MidPoint = Box.WorldCenter;
        for (var AxisIndex = 0; AxisIndex < 3; AxisIndex++)
        {
            if (AxisIndex == EdgeAxisIndex)
            {
                continue;
            }
            var Axis = Box.GetAxis(AxisIndex);
            var Sign = Vector3.Dot(Axis, Direction) >= 0f ? 1f : -1f;
            MidPoint += Axis * (Box.GetHalfExtent(AxisIndex) * Sign);
        }
        var EdgeAxis = Box.GetAxis(EdgeAxisIndex);
        var EdgeExtent = Box.GetHalfExtent(EdgeAxisIndex);
        EdgeStart = MidPoint - EdgeAxis * EdgeExtent;
        EdgeEnd = MidPoint + EdgeAxis * EdgeExtent;
    }

    private static List<Vector3> BuildIncidentFacePolygon(PhysicsColliderGeometry IncidentBox, Vector3 ReferenceNormal)
    {
        var BestDot = float.PositiveInfinity;
        var IncidentAxisIndex = 0;
        var IncidentSign = 1f;

        for (var AxisIndex = 0; AxisIndex < 3; AxisIndex++)
        {
            var Axis = IncidentBox.GetAxis(AxisIndex);
            var DotPositive = Vector3.Dot(Axis, ReferenceNormal);
            if (DotPositive < BestDot)
            {
                BestDot = DotPositive;
                IncidentAxisIndex = AxisIndex;
                IncidentSign = 1f;
            }
            var DotNegative = -DotPositive;
            if (DotNegative < BestDot)
            {
                BestDot = DotNegative;
                IncidentAxisIndex = AxisIndex;
                IncidentSign = -1f;
            }
        }

        var FaceNormal = IncidentBox.GetAxis(IncidentAxisIndex) * IncidentSign;
        var FaceCenter = IncidentBox.WorldCenter + FaceNormal * IncidentBox.GetHalfExtent(IncidentAxisIndex);
        var UAxisIndex = (IncidentAxisIndex + 1) % 3;
        var VAxisIndex = (IncidentAxisIndex + 2) % 3;
        var UOffset = IncidentBox.GetAxis(UAxisIndex) * IncidentBox.GetHalfExtent(UAxisIndex);
        var VOffset = IncidentBox.GetAxis(VAxisIndex) * IncidentBox.GetHalfExtent(VAxisIndex);

        return new List<Vector3>(4)
        {
            FaceCenter + UOffset + VOffset,
            FaceCenter - UOffset + VOffset,
            FaceCenter - UOffset - VOffset,
            FaceCenter + UOffset - VOffset,
        };
    }

    private static List<Vector3> ClipPolygonAgainstPlane(List<Vector3> Polygon, Vector3 PlanePoint, Vector3 OutwardNormal)
    {
        var Output = new List<Vector3>(Polygon.Count + 1);
        if (Polygon.Count == 0)
        {
            return Output;
        }

        var Previous = Polygon[Polygon.Count - 1];
        var PreviousDist = Vector3.Dot(Previous - PlanePoint, OutwardNormal);

        for (var Index = 0; Index < Polygon.Count; Index++)
        {
            var Current = Polygon[Index];
            var CurrentDist = Vector3.Dot(Current - PlanePoint, OutwardNormal);

            var PreviousInside = PreviousDist <= 0f;
            var CurrentInside = CurrentDist <= 0f;

            if (CurrentInside)
            {
                if (!PreviousInside)
                {
                    var Denom = PreviousDist - CurrentDist;
                    var Fraction = MathF.Abs(Denom) > 1e-12f ? PreviousDist / Denom : 0f;
                    Output.Add(Previous + (Current - Previous) * Math.Clamp(Fraction, 0f, 1f));
                }
                Output.Add(Current);
            }
            else if (PreviousInside)
            {
                var Denom = PreviousDist - CurrentDist;
                var Fraction = MathF.Abs(Denom) > 1e-12f ? PreviousDist / Denom : 0f;
                Output.Add(Previous + (Current - Previous) * Math.Clamp(Fraction, 0f, 1f));
            }

            Previous = Current;
            PreviousDist = CurrentDist;
        }

        return Output;
    }

    private static PhysicsContactPoint[] ReduceManifoldToFour(List<PhysicsContactPoint> Candidates, Vector3 ReferenceNormal)
    {
        var Index0 = 0;
        var Deepest = Candidates[0].Penetration;
        for (var Index = 1; Index < Candidates.Count; Index++)
        {
            if (Candidates[Index].Penetration > Deepest)
            {
                Deepest = Candidates[Index].Penetration;
                Index0 = Index;
            }
        }

        var Index1 = Index0;
        var MaxDistSq = -1f;
        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            var DistSq = Vector3.DistanceSquared(Candidates[Index].Position, Candidates[Index0].Position);
            if (DistSq > MaxDistSq)
            {
                MaxDistSq = DistSq;
                Index1 = Index;
            }
        }

        var Index2 = Index0;
        var MaxTriArea = -1f;
        var Edge01 = Candidates[Index1].Position - Candidates[Index0].Position;
        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            var Cross = Vector3.Cross(Edge01, Candidates[Index].Position - Candidates[Index0].Position);
            var Area = MathF.Abs(Vector3.Dot(Cross, ReferenceNormal));
            if (Area > MaxTriArea)
            {
                MaxTriArea = Area;
                Index2 = Index;
            }
        }

        var Index3 = Index0;
        var MaxQuadMetric = -1f;
        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            if (Index == Index0 || Index == Index1 || Index == Index2)
            {
                continue;
            }
            var Point = Candidates[Index].Position;
            var AreaA = MathF.Abs(Vector3.Dot(Vector3.Cross(Candidates[Index1].Position - Candidates[Index0].Position, Point - Candidates[Index0].Position), ReferenceNormal));
            var AreaB = MathF.Abs(Vector3.Dot(Vector3.Cross(Candidates[Index2].Position - Candidates[Index1].Position, Point - Candidates[Index1].Position), ReferenceNormal));
            var AreaC = MathF.Abs(Vector3.Dot(Vector3.Cross(Candidates[Index0].Position - Candidates[Index2].Position, Point - Candidates[Index2].Position), ReferenceNormal));
            var Metric = AreaA + AreaB + AreaC;
            if (Metric > MaxQuadMetric)
            {
                MaxQuadMetric = Metric;
                Index3 = Index;
            }
        }

        var Unique = new List<PhysicsContactPoint>(4);
        AddUniqueIndex(Unique, Candidates, Index0);
        if (Index1 != Index0)
        {
            AddUniqueIndex(Unique, Candidates, Index1);
        }
        if (Index2 != Index0 && Index2 != Index1)
        {
            AddUniqueIndex(Unique, Candidates, Index2);
        }
        if (Index3 != Index0 && Index3 != Index1 && Index3 != Index2)
        {
            AddUniqueIndex(Unique, Candidates, Index3);
        }
        return Unique.ToArray();
    }

    private static void AddUniqueIndex(List<PhysicsContactPoint> Destination, List<PhysicsContactPoint> Source, int Index)
    {
        var Candidate = Source[Index];
        for (var Existing = 0; Existing < Destination.Count; Existing++)
        {
            if (Vector3.DistanceSquared(Destination[Existing].Position, Candidate.Position) <= 1e-8f)
            {
                return;
            }
        }
        Destination.Add(Candidate);
    }

    private readonly record struct SupportVertex(Vector3 Point, Vector3 SupportA, Vector3 SupportB);

    private readonly record struct EpaFace(int Index0, int Index1, int Index2, Vector3 Normal, float Distance);

    private static SupportVertex ComputeMinkowskiSupport(
        PhysicsColliderGeometry First,
        PhysicsColliderGeometry Second,
        Vector3 Direction)
    {
        var UnitDir = NormalizeOrFallback(Direction, Vector3.UnitX);
        var SupA = First.Support(UnitDir);
        var SupB = Second.Support(-UnitDir);
        return new SupportVertex(SupA - SupB, SupA, SupB);
    }

    private static bool TryRunGjk(
        PhysicsColliderGeometry First,
        PhysicsColliderGeometry Second,
        out List<SupportVertex> Simplex)
    {
        Simplex = new List<SupportVertex>(4);
        var Direction = Vector3.UnitX;
        var Initial = ComputeMinkowskiSupport(First, Second, Direction);
        Simplex.Add(Initial);
        Direction = -Initial.Point;
        if (Direction.LengthSquared() <= 1e-12f)
        {
            return true;
        }

        for (var Iteration = 0; Iteration < MaxGjkIterations; Iteration++)
        {
            if (Direction.LengthSquared() <= 1e-12f)
            {
                return true;
            }
            var NextVertex = ComputeMinkowskiSupport(First, Second, Direction);
            if (Vector3.Dot(NextVertex.Point, Direction) < 0f)
            {
                return false;
            }

            var Duplicate = false;
            for (var Index = 0; Index < Simplex.Count; Index++)
            {
                if (Vector3.DistanceSquared(Simplex[Index].Point, NextVertex.Point) <= 1e-12f)
                {
                    Duplicate = true;
                    break;
                }
            }
            if (Duplicate)
            {
                return false;
            }

            Simplex.Add(NextVertex);
            var ContainsOrigin = UpdateGjkSimplex(Simplex, ref Direction);
            if (ContainsOrigin)
            {
                return true;
            }
        }

        return false;
    }

    private static bool UpdateGjkSimplex(List<SupportVertex> Simplex, ref Vector3 Direction)
    {
        if (Simplex.Count == 2)
        {
            var PointA = Simplex[1].Point;
            var PointB = Simplex[0].Point;
            var Ab = PointB - PointA;
            var Ao = -PointA;
            if (Vector3.Dot(Ab, Ao) > 0f)
            {
                Direction = Vector3.Cross(Vector3.Cross(Ab, Ao), Ab);
                if (Direction.LengthSquared() <= 1e-12f)
                {
                    Direction = AnyPerpendicular(Ab);
                }
            }
            else
            {
                Simplex.RemoveAt(0);
                Direction = Ao;
            }
            return false;
        }

        if (Simplex.Count == 3)
        {
            var VertexA = Simplex[2];
            var VertexB = Simplex[1];
            var VertexC = Simplex[0];
            var Ab = VertexB.Point - VertexA.Point;
            var Ac = VertexC.Point - VertexA.Point;
            var Ao = -VertexA.Point;
            var Abc = Vector3.Cross(Ab, Ac);

            if (Vector3.Dot(Vector3.Cross(Abc, Ac), Ao) > 0f)
            {
                if (Vector3.Dot(Ac, Ao) > 0f)
                {
                    Simplex.Clear();
                    Simplex.Add(VertexC);
                    Simplex.Add(VertexA);
                    Direction = Vector3.Cross(Vector3.Cross(Ac, Ao), Ac);
                    if (Direction.LengthSquared() <= 1e-12f)
                    {
                        Direction = AnyPerpendicular(Ac);
                    }
                }
                else
                {
                    Simplex.Clear();
                    Simplex.Add(VertexB);
                    Simplex.Add(VertexA);
                    return UpdateGjkSimplex(Simplex, ref Direction);
                }
                return false;
            }

            if (Vector3.Dot(Vector3.Cross(Ab, Abc), Ao) > 0f)
            {
                Simplex.Clear();
                Simplex.Add(VertexB);
                Simplex.Add(VertexA);
                return UpdateGjkSimplex(Simplex, ref Direction);
            }

            if (Vector3.Dot(Abc, Ao) >= 0f)
            {
                Direction = Abc;
            }
            else
            {
                Simplex[0] = VertexB;
                Simplex[1] = VertexC;
                Direction = -Abc;
            }
            return false;
        }

        var A = Simplex[3];
        var B = Simplex[2];
        var C = Simplex[1];
        var D = Simplex[0];
        var EdgeAb = B.Point - A.Point;
        var EdgeAc = C.Point - A.Point;
        var EdgeAd = D.Point - A.Point;
        var OriginVec = -A.Point;

        var NormalAbc = Vector3.Cross(EdgeAb, EdgeAc);
        if (Vector3.Dot(NormalAbc, EdgeAd) > 0f)
        {
            NormalAbc = -NormalAbc;
        }
        var NormalAcd = Vector3.Cross(EdgeAc, EdgeAd);
        if (Vector3.Dot(NormalAcd, EdgeAb) > 0f)
        {
            NormalAcd = -NormalAcd;
        }
        var NormalAdb = Vector3.Cross(EdgeAd, EdgeAb);
        if (Vector3.Dot(NormalAdb, EdgeAc) > 0f)
        {
            NormalAdb = -NormalAdb;
        }

        if (Vector3.Dot(NormalAbc, OriginVec) > 0f)
        {
            Simplex.Clear();
            Simplex.Add(C);
            Simplex.Add(B);
            Simplex.Add(A);
            return UpdateGjkSimplex(Simplex, ref Direction);
        }
        if (Vector3.Dot(NormalAcd, OriginVec) > 0f)
        {
            Simplex.Clear();
            Simplex.Add(D);
            Simplex.Add(C);
            Simplex.Add(A);
            return UpdateGjkSimplex(Simplex, ref Direction);
        }
        if (Vector3.Dot(NormalAdb, OriginVec) > 0f)
        {
            Simplex.Clear();
            Simplex.Add(B);
            Simplex.Add(D);
            Simplex.Add(A);
            return UpdateGjkSimplex(Simplex, ref Direction);
        }

        return true;
    }

    private static PhysicsManifold? CollideGjkEpa(PhysicsColliderGeometry First, PhysicsColliderGeometry Second)
    {
        var Intersects = TryRunGjk(First, Second, out var Simplex);
        if (!Intersects)
        {
            return null;
        }

        var Expanded = ExpandSimplexToTetrahedron(First, Second, Simplex);
        if (!Expanded)
        {
            var FallbackDelta = Second.WorldCenter - First.WorldCenter;
            var FallbackNormal = NormalizeOrFallback(FallbackDelta, Vector3.UnitY);
            var FallbackPoint = (First.WorldCenter + Second.WorldCenter) * 0.5f;
            var FallbackPair = new PhysicsPairKey(First.Input.ColliderId, Second.Input.ColliderId);
            var FallbackContacts = new PhysicsContactPoint[]
            {
                new PhysicsContactPoint(FallbackPoint, 0f),
            };
            return new PhysicsManifold(FallbackPair, First, Second, FallbackNormal, FallbackContacts);
        }

        var Vertices = new List<SupportVertex>(Simplex);
        var Faces = new List<EpaFace>(16);

        var Interior = (Vertices[0].Point + Vertices[1].Point + Vertices[2].Point + Vertices[3].Point) * 0.25f;
        AddOrientedEpaFace(Faces, Vertices, 0, 1, 2, Interior);
        AddOrientedEpaFace(Faces, Vertices, 0, 3, 1, Interior);
        AddOrientedEpaFace(Faces, Vertices, 0, 2, 3, Interior);
        AddOrientedEpaFace(Faces, Vertices, 1, 3, 2, Interior);

        if (Faces.Count == 0)
        {
            return null;
        }

        var BestFaceIndex = 0;
        for (var Iteration = 0; Iteration < MaxEpaIterations; Iteration++)
        {
            BestFaceIndex = FindClosestEpaFace(Faces);
            var ClosestFace = Faces[BestFaceIndex];
            var NewVertex = ComputeMinkowskiSupport(First, Second, ClosestFace.Normal);
            var Projection = Vector3.Dot(NewVertex.Point, ClosestFace.Normal);

            if (Projection - ClosestFace.Distance <= 1e-4f)
            {
                break;
            }

            var Duplicate = false;
            for (var Index = 0; Index < Vertices.Count; Index++)
            {
                if (Vector3.DistanceSquared(Vertices[Index].Point, NewVertex.Point) <= 1e-12f)
                {
                    Duplicate = true;
                    break;
                }
            }
            if (Duplicate)
            {
                break;
            }

            var NewVertexIndex = Vertices.Count;
            Vertices.Add(NewVertex);

            var BoundaryEdges = new List<(int Start, int End)>(16);
            for (var Index = Faces.Count - 1; Index >= 0; Index--)
            {
                var Face = Faces[Index];
                if (Vector3.Dot(Face.Normal, NewVertex.Point - Vertices[Face.Index0].Point) > 1e-6f)
                {
                    AddOrCancelBoundaryEdge(BoundaryEdges, Face.Index0, Face.Index1);
                    AddOrCancelBoundaryEdge(BoundaryEdges, Face.Index1, Face.Index2);
                    AddOrCancelBoundaryEdge(BoundaryEdges, Face.Index2, Face.Index0);
                    Faces.RemoveAt(Index);
                }
            }

            if (BoundaryEdges.Count == 0 || Faces.Count + BoundaryEdges.Count > MaxEpaFaces)
            {
                if (Faces.Count == 0)
                {
                    Faces.Add(ClosestFace);
                }
                break;
            }

            for (var EdgeIndex = 0; EdgeIndex < BoundaryEdges.Count; EdgeIndex++)
            {
                var Edge = BoundaryEdges[EdgeIndex];
                AddOrientedEpaFace(Faces, Vertices, Edge.Start, Edge.End, NewVertexIndex, Interior);
            }

            if (Faces.Count == 0)
            {
                Faces.Add(ClosestFace);
                break;
            }
        }

        BestFaceIndex = FindClosestEpaFace(Faces);
        var WinningFace = Faces[BestFaceIndex];
        var Normal = NormalizeOrFallback(WinningFace.Normal, Vector3.UnitY);
        var Depth = MathF.Max(0f, WinningFace.Distance);

        var V0 = Vertices[WinningFace.Index0];
        var V1 = Vertices[WinningFace.Index1];
        var V2 = Vertices[WinningFace.Index2];
        var ProjectedOrigin = Normal * WinningFace.Distance;
        ComputeBarycentric(ProjectedOrigin, V0.Point, V1.Point, V2.Point, out var U, out var V, out var W);

        var ContactA = V0.SupportA * U + V1.SupportA * V + V2.SupportA * W;
        var ContactB = V0.SupportB * U + V1.SupportB * V + V2.SupportB * W;
        var ContactPoint = (ContactA + ContactB) * 0.5f;

        if (!VectorMath.IsFinite(Normal) || !float.IsFinite(Depth) || !VectorMath.IsFinite(ContactPoint))
        {
            return null;
        }

        var Pair = new PhysicsPairKey(First.Input.ColliderId, Second.Input.ColliderId);
        var Points = new PhysicsContactPoint[]
        {
            new PhysicsContactPoint(ContactPoint, Depth),
        };
        return new PhysicsManifold(Pair, First, Second, Normal, Points);
    }

    private static bool ExpandSimplexToTetrahedron(
        PhysicsColliderGeometry First,
        PhysicsColliderGeometry Second,
        List<SupportVertex> Simplex)
    {
        var CandidateAxes = new Vector3[]
        {
            Vector3.UnitX,
            -Vector3.UnitX,
            Vector3.UnitY,
            -Vector3.UnitY,
            Vector3.UnitZ,
            -Vector3.UnitZ,
        };

        if (Simplex.Count == 1)
        {
            for (var Index = 0; Index < CandidateAxes.Length; Index++)
            {
                var Vertex = ComputeMinkowskiSupport(First, Second, CandidateAxes[Index]);
                if (Vector3.DistanceSquared(Vertex.Point, Simplex[0].Point) > 1e-8f)
                {
                    Simplex.Add(Vertex);
                    break;
                }
            }
        }

        if (Simplex.Count == 2)
        {
            var Edge = Simplex[1].Point - Simplex[0].Point;
            var Perp = AnyPerpendicular(Edge);
            var SearchDirs = new Vector3[]
            {
                Perp,
                -Perp,
                Vector3.Cross(Edge, Perp),
                -Vector3.Cross(Edge, Perp),
            };
            for (var Index = 0; Index < SearchDirs.Length; Index++)
            {
                var Vertex = ComputeMinkowskiSupport(First, Second, SearchDirs[Index]);
                var Cross = Vector3.Cross(Edge, Vertex.Point - Simplex[0].Point);
                if (Cross.LengthSquared() > 1e-8f)
                {
                    Simplex.Add(Vertex);
                    break;
                }
            }
        }

        if (Simplex.Count == 3)
        {
            var Normal = Vector3.Cross(Simplex[1].Point - Simplex[0].Point, Simplex[2].Point - Simplex[0].Point);
            var SearchDirs = new Vector3[]
            {
                Normal,
                -Normal,
            };
            for (var Index = 0; Index < SearchDirs.Length; Index++)
            {
                var Vertex = ComputeMinkowskiSupport(First, Second, SearchDirs[Index]);
                var Volume = MathF.Abs(Vector3.Dot(Vertex.Point - Simplex[0].Point, Normal));
                if (Volume > 1e-8f)
                {
                    Simplex.Add(Vertex);
                    break;
                }
            }
        }

        if (Simplex.Count < 4)
        {
            return false;
        }

        var TetVolume = MathF.Abs(Vector3.Dot(
            Simplex[3].Point - Simplex[0].Point,
            Vector3.Cross(Simplex[1].Point - Simplex[0].Point, Simplex[2].Point - Simplex[0].Point)));
        return TetVolume > 1e-10f;
    }

    private static void AddOrientedEpaFace(
        List<EpaFace> Faces,
        List<SupportVertex> Vertices,
        int Index0,
        int Index1,
        int Index2,
        Vector3 Interior)
    {
        var A = Vertices[Index0].Point;
        var B = Vertices[Index1].Point;
        var C = Vertices[Index2].Point;
        var Cross = Vector3.Cross(B - A, C - A);
        var LenSq = Cross.LengthSquared();
        if (LenSq <= 1e-14f)
        {
            return;
        }
        var Normal = Cross / MathF.Sqrt(LenSq);
        if (Vector3.Dot(Normal, A - Interior) < 0f)
        {
            Normal = -Normal;
            var Temp = Index1;
            Index1 = Index2;
            Index2 = Temp;
        }
        var Distance = Vector3.Dot(Normal, A);
        Faces.Add(new EpaFace(Index0, Index1, Index2, Normal, Distance));
    }

    private static int FindClosestEpaFace(List<EpaFace> Faces)
    {
        var BestIndex = 0;
        var BestDistance = Faces[0].Distance;
        for (var Index = 1; Index < Faces.Count; Index++)
        {
            if (Faces[Index].Distance < BestDistance)
            {
                BestDistance = Faces[Index].Distance;
                BestIndex = Index;
            }
        }
        return BestIndex;
    }

    private static void AddOrCancelBoundaryEdge(List<(int Start, int End)> Edges, int Start, int End)
    {
        for (var Index = 0; Index < Edges.Count; Index++)
        {
            if (Edges[Index].Start == End && Edges[Index].End == Start)
            {
                Edges.RemoveAt(Index);
                return;
            }
        }
        Edges.Add((Start, End));
    }

    private static void ComputeBarycentric(
        Vector3 Point,
        Vector3 A,
        Vector3 B,
        Vector3 C,
        out float U,
        out float V,
        out float W)
    {
        var V0 = B - A;
        var V1 = C - A;
        var V2 = Point - A;
        var D00 = Vector3.Dot(V0, V0);
        var D01 = Vector3.Dot(V0, V1);
        var D11 = Vector3.Dot(V1, V1);
        var D20 = Vector3.Dot(V2, V0);
        var D21 = Vector3.Dot(V2, V1);
        var Denom = D00 * D11 - D01 * D01;
        if (MathF.Abs(Denom) <= 1e-12f)
        {
            U = 1f / 3f;
            V = 1f / 3f;
            W = 1f / 3f;
            return;
        }

        V = (D11 * D20 - D01 * D21) / Denom;
        W = (D00 * D21 - D01 * D20) / Denom;
        U = 1f - V - W;

        U = MathF.Max(0f, U);
        V = MathF.Max(0f, V);
        W = MathF.Max(0f, W);
        var Sum = U + V + W;
        if (Sum > 1e-12f)
        {
            U /= Sum;
            V /= Sum;
            W /= Sum;
        }
        else
        {
            U = 1f / 3f;
            V = 1f / 3f;
            W = 1f / 3f;
        }
    }

    private static Vector3 ClosestPointOnSegment(Vector3 Point, Vector3 SegmentStart, Vector3 SegmentEnd)
    {
        var Delta = SegmentEnd - SegmentStart;
        var LenSq = Delta.LengthSquared();
        if (LenSq <= 1e-12f)
        {
            return SegmentStart;
        }
        var T = Math.Clamp(Vector3.Dot(Point - SegmentStart, Delta) / LenSq, 0f, 1f);
        return SegmentStart + Delta * T;
    }

    private static void ClosestPointsBetweenSegments(
        Vector3 P1,
        Vector3 Q1,
        Vector3 P2,
        Vector3 Q2,
        out Vector3 Closest1,
        out Vector3 Closest2)
    {
        var D1 = Q1 - P1;
        var D2 = Q2 - P2;
        var R = P1 - P2;
        var A = Vector3.Dot(D1, D1);
        var E = Vector3.Dot(D2, D2);
        var F = Vector3.Dot(D2, R);

        float S;
        float T;

        if (A <= 1e-12f && E <= 1e-12f)
        {
            S = 0f;
            T = 0f;
        }
        else if (A <= 1e-12f)
        {
            S = 0f;
            T = Math.Clamp(F / E, 0f, 1f);
        }
        else
        {
            var C = Vector3.Dot(D1, R);
            if (E <= 1e-12f)
            {
                T = 0f;
                S = Math.Clamp(-C / A, 0f, 1f);
            }
            else
            {
                var B = Vector3.Dot(D1, D2);
                var Denom = A * E - B * B;
                if (Denom > 1e-12f)
                {
                    S = Math.Clamp((B * F - C * E) / Denom, 0f, 1f);
                }
                else
                {
                    var Proj20 = Vector3.Dot(P2 - P1, D1) / A;
                    var Proj21 = Vector3.Dot(Q2 - P1, D1) / A;
                    var OverlapMin = MathF.Max(0f, MathF.Min(Proj20, Proj21));
                    var OverlapMax = MathF.Min(1f, MathF.Max(Proj20, Proj21));
                    S = OverlapMin <= OverlapMax
                        ? 0.5f * (OverlapMin + OverlapMax)
                        : Math.Clamp(0.5f * (Proj20 + Proj21), 0f, 1f);
                }

                T = (B * S + F) / E;
                if (T < 0f)
                {
                    T = 0f;
                    S = Math.Clamp(-C / A, 0f, 1f);
                }
                else if (T > 1f)
                {
                    T = 1f;
                    S = Math.Clamp((B - C) / A, 0f, 1f);
                }
            }
        }

        Closest1 = P1 + D1 * S;
        Closest2 = P2 + D2 * T;
    }

    private static void ClosestPointSegmentAabb(
        Vector3 P0,
        Vector3 P1,
        Vector3 HalfExtents,
        out Vector3 BestSegmentPoint,
        out Vector3 BestBoxPoint)
    {
        var Delta = P1 - P0;
        var Breakpoints = new List<float>(8)
        {
            0f,
            1f,
        };

        AddAxisBreakpoints(P0.X, Delta.X, HalfExtents.X, Breakpoints);
        AddAxisBreakpoints(P0.Y, Delta.Y, HalfExtents.Y, Breakpoints);
        AddAxisBreakpoints(P0.Z, Delta.Z, HalfExtents.Z, Breakpoints);
        Breakpoints.Sort();

        var BestDistSq = float.PositiveInfinity;
        BestSegmentPoint = P0;
        BestBoxPoint = ClampToAabb(P0, HalfExtents);

        for (var Index = 0; Index < Breakpoints.Count; Index++)
        {
            EvaluateSegmentAabbCandidate(P0, Delta, Breakpoints[Index], HalfExtents, ref BestDistSq, ref BestSegmentPoint, ref BestBoxPoint);

            if (Index + 1 < Breakpoints.Count)
            {
                var T0 = Breakpoints[Index];
                var T1 = Breakpoints[Index + 1];
                if (T1 - T0 <= 1e-7f)
                {
                    continue;
                }

                var MidT = 0.5f * (T0 + T1);
                var MidPoint = P0 + Delta * MidT;
                var Numerator = 0f;
                var Denominator = 0f;

                AccumulateAxisQuadratic(P0.X, Delta.X, MidPoint.X, HalfExtents.X, ref Numerator, ref Denominator);
                AccumulateAxisQuadratic(P0.Y, Delta.Y, MidPoint.Y, HalfExtents.Y, ref Numerator, ref Denominator);
                AccumulateAxisQuadratic(P0.Z, Delta.Z, MidPoint.Z, HalfExtents.Z, ref Numerator, ref Denominator);

                if (Denominator > 1e-12f)
                {
                    var OptimalT = Math.Clamp(-Numerator / Denominator, T0, T1);
                    EvaluateSegmentAabbCandidate(P0, Delta, OptimalT, HalfExtents, ref BestDistSq, ref BestSegmentPoint, ref BestBoxPoint);
                }
            }
        }
    }

    private static void AddAxisBreakpoints(float Start, float Delta, float HalfExtent, List<float> Breakpoints)
    {
        if (MathF.Abs(Delta) <= 1e-8f)
        {
            return;
        }
        var TMin = (-HalfExtent - Start) / Delta;
        if (TMin > 0f && TMin < 1f)
        {
            Breakpoints.Add(TMin);
        }
        var TMax = (HalfExtent - Start) / Delta;
        if (TMax > 0f && TMax < 1f)
        {
            Breakpoints.Add(TMax);
        }
    }

    private static void AccumulateAxisQuadratic(
        float Start,
        float Delta,
        float MidValue,
        float HalfExtent,
        ref float Numerator,
        ref float Denominator)
    {
        if (MidValue > HalfExtent)
        {
            Numerator += Delta * (Start - HalfExtent);
            Denominator += Delta * Delta;
        }
        else if (MidValue < -HalfExtent)
        {
            Numerator += Delta * (Start + HalfExtent);
            Denominator += Delta * Delta;
        }
    }

    private static void EvaluateSegmentAabbCandidate(
        Vector3 P0,
        Vector3 Delta,
        float T,
        Vector3 HalfExtents,
        ref float BestDistSq,
        ref Vector3 BestSegmentPoint,
        ref Vector3 BestBoxPoint)
    {
        var SegPt = P0 + Delta * T;
        var BoxPt = ClampToAabb(SegPt, HalfExtents);
        var DistSq = Vector3.DistanceSquared(SegPt, BoxPt);
        if (DistSq < BestDistSq)
        {
            BestDistSq = DistSq;
            BestSegmentPoint = SegPt;
            BestBoxPoint = BoxPt;
        }
    }

    private static Vector3 FindDeepestSegmentPointInAabb(Vector3 P0, Vector3 P1, Vector3 HalfExtents)
    {
        var Delta = P1 - P0;
        var TEnter = 0f;
        var TExit = 1f;

        ClipSlab(P0.X, Delta.X, HalfExtents.X, ref TEnter, ref TExit);
        ClipSlab(P0.Y, Delta.Y, HalfExtents.Y, ref TEnter, ref TExit);
        ClipSlab(P0.Z, Delta.Z, HalfExtents.Z, ref TEnter, ref TExit);

        var Candidates = new float[]
        {
            Math.Clamp(TEnter, 0f, 1f),
            Math.Clamp(TExit, 0f, 1f),
            Math.Clamp(0.5f * (TEnter + TExit), 0f, 1f),
        };

        var BestPoint = P0 + Delta * Candidates[0];
        var BestDepth = InsideAabbDepth(BestPoint, HalfExtents);
        for (var Index = 1; Index < Candidates.Length; Index++)
        {
            var Point = P0 + Delta * Candidates[Index];
            var Depth = InsideAabbDepth(Point, HalfExtents);
            if (Depth > BestDepth)
            {
                BestDepth = Depth;
                BestPoint = Point;
            }
        }
        return BestPoint;
    }

    private static void ClipSlab(float Start, float Delta, float HalfExtent, ref float TEnter, ref float TExit)
    {
        if (MathF.Abs(Delta) <= 1e-8f)
        {
            return;
        }
        var T1 = (-HalfExtent - Start) / Delta;
        var T2 = (HalfExtent - Start) / Delta;
        if (T1 > T2)
        {
            var Temp = T1;
            T1 = T2;
            T2 = Temp;
        }
        if (T1 > TEnter)
        {
            TEnter = T1;
        }
        if (T2 < TExit)
        {
            TExit = T2;
        }
    }

    private static float InsideAabbDepth(Vector3 Point, Vector3 HalfExtents)
    {
        var Dx = HalfExtents.X - MathF.Abs(Point.X);
        var Dy = HalfExtents.Y - MathF.Abs(Point.Y);
        var Dz = HalfExtents.Z - MathF.Abs(Point.Z);
        return MathF.Min(Dx, MathF.Min(Dy, Dz));
    }

    private static bool ClipSegmentToFaceBounds(
        Vector3 P0,
        Vector3 P1,
        Vector3 HalfExtents,
        int NormalAxis,
        out Vector3 ClippedA,
        out Vector3 ClippedB)
    {
        var Delta = P1 - P0;
        var TMin = 0f;
        var TMax = 1f;

        for (var Axis = 0; Axis < 3; Axis++)
        {
            if (Axis == NormalAxis)
            {
                continue;
            }
            var Start = GetComponent(P0, Axis);
            var Step = GetComponent(Delta, Axis);
            var Limit = GetComponent(HalfExtents, Axis);
            if (MathF.Abs(Step) <= 1e-8f)
            {
                if (MathF.Abs(Start) > Limit)
                {
                    ClippedA = P0;
                    ClippedB = P1;
                    return false;
                }
                continue;
            }

            var First = (-Limit - Start) / Step;
            var Second = (Limit - Start) / Step;
            if (First > Second)
            {
                var Temp = First;
                First = Second;
                Second = Temp;
            }
            if (First > TMin)
            {
                TMin = First;
            }
            if (Second < TMax)
            {
                TMax = Second;
            }
            if (TMin > TMax)
            {
                ClippedA = P0;
                ClippedB = P1;
                return false;
            }
        }

        ClippedA = P0 + Delta * TMin;
        ClippedB = P0 + Delta * TMax;
        return true;
    }

    private static Vector3 ClampToAabb(Vector3 Point, Vector3 HalfExtents)
    {
        return new Vector3(
            Math.Clamp(Point.X, -HalfExtents.X, HalfExtents.X),
            Math.Clamp(Point.Y, -HalfExtents.Y, HalfExtents.Y),
            Math.Clamp(Point.Z, -HalfExtents.Z, HalfExtents.Z));
    }

    private static Vector3 WorldToBoxLocal(Vector3 WorldPoint, PhysicsColliderGeometry Box)
    {
        var Offset = WorldPoint - Box.WorldCenter;
        return new Vector3(
            Vector3.Dot(Offset, Box.AxisX),
            Vector3.Dot(Offset, Box.AxisY),
            Vector3.Dot(Offset, Box.AxisZ));
    }

    private static Vector3 BoxLocalToWorld(Vector3 LocalPoint, PhysicsColliderGeometry Box)
    {
        return Box.WorldCenter +
            LocalPoint.X * Box.AxisX +
            LocalPoint.Y * Box.AxisY +
            LocalPoint.Z * Box.AxisZ;
    }

    private static int FindDominantAxis(Vector3 Vector)
    {
        var Ax = MathF.Abs(Vector.X);
        var Ay = MathF.Abs(Vector.Y);
        var Az = MathF.Abs(Vector.Z);
        if (Ax >= Ay && Ax >= Az)
        {
            return 0;
        }
        if (Ay >= Az)
        {
            return 1;
        }
        return 2;
    }

    private static float GetComponent(Vector3 Value, int Axis)
    {
        if (Axis == 0)
        {
            return Value.X;
        }
        if (Axis == 1)
        {
            return Value.Y;
        }
        return Value.Z;
    }

    private static void SetComponent(ref Vector3 Value, int Axis, float Component)
    {
        if (Axis == 0)
        {
            Value.X = Component;
        }
        else if (Axis == 1)
        {
            Value.Y = Component;
        }
        else
        {
            Value.Z = Component;
        }
    }

    private static Vector3 AnyPerpendicular(Vector3 Vector)
    {
        var Reference = MathF.Abs(Vector.X) < 0.57735f ? Vector3.UnitX : Vector3.UnitY;
        return NormalizeOrFallback(Vector3.Cross(Vector, Reference), Vector3.UnitZ);
    }

    internal static void TransformWorldAabbToMeshLocal(
        Vector3 WorldMin,
        Vector3 WorldMax,
        PhysicsColliderGeometry Mesh,
        out Vector3 LocalMin,
        out Vector3 LocalMax)
    {
        LocalMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        LocalMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        for (var Corner = 0; Corner < 8; Corner++)
        {
            var WorldCorner = new Vector3(
                (Corner & 1) != 0 ? WorldMax.X : WorldMin.X,
                (Corner & 2) != 0 ? WorldMax.Y : WorldMin.Y,
                (Corner & 4) != 0 ? WorldMax.Z : WorldMin.Z);
            var LocalCorner = Vector3.Transform(WorldCorner, Mesh.InverseWorldMatrix) - Mesh.Input.Center;
            LocalMin = Vector3.Min(LocalMin, LocalCorner);
            LocalMax = Vector3.Max(LocalMax, LocalCorner);
        }
    }

    private readonly record struct MeshCandidateContact(Vector3 Position, float Penetration, Vector3 NormalPrimitiveToMesh);

    private static PhysicsManifold? CollidePrimitiveMesh(PhysicsColliderGeometry Primitive, PhysicsColliderGeometry Mesh)
    {
        var Bvh = Mesh.MeshBvh;
        if (Bvh is null || Bvh.TriangleCount == 0)
        {
            return null;
        }

        TransformWorldAabbToMeshLocal(Primitive.AabbMin, Primitive.AabbMax, Mesh, out var LocalMin, out var LocalMax);
        var CandidateTriangles = new List<int>(16);
        Bvh.QueryAabb(LocalMin, LocalMax, CandidateTriangles);
        if (CandidateTriangles.Count == 0)
        {
            return null;
        }

        var Contacts = new List<MeshCandidateContact>(16);

        for (var Index = 0; Index < CandidateTriangles.Count; Index++)
        {
            var Tri = Bvh.GetTriangle(CandidateTriangles[Index]);
            var W0 = Vector3.Transform(Tri.V0 + Mesh.Input.Center, Mesh.Input.WorldMatrix);
            var W1 = Vector3.Transform(Tri.V1 + Mesh.Input.Center, Mesh.Input.WorldMatrix);
            var W2 = Vector3.Transform(Tri.V2 + Mesh.Input.Center, Mesh.Input.WorldMatrix);

            var Cross = Vector3.Cross(W1 - W0, W2 - W0);
            var CrossLenSq = Cross.LengthSquared();
            if (!float.IsFinite(CrossLenSq) || CrossLenSq <= 1e-12f)
            {
                continue;
            }
            var TriNormal = Cross / MathF.Sqrt(CrossLenSq);

            if (!Primitive.UseGjkFallback && Primitive.Kind == PhysicsShapeKind.Sphere)
            {
                CollectSphereTriangleContact(Primitive, W0, W1, W2, TriNormal, Mesh.DoubleSided, Contacts);
            }
            else if (!Primitive.UseGjkFallback && Primitive.Kind == PhysicsShapeKind.Capsule)
            {
                CollectCapsuleTriangleContact(Primitive, W0, W1, W2, TriNormal, Mesh.DoubleSided, Contacts);
            }
            else if (!Primitive.UseGjkFallback && Primitive.Kind == PhysicsShapeKind.Box)
            {
                CollectBoxTriangleContacts(Primitive, W0, W1, W2, TriNormal, Mesh.DoubleSided, Contacts);
            }
            else
            {
                CollectGjkPrimitiveTriangleContact(Primitive, W0, W1, W2, TriNormal, Mesh.DoubleSided, Contacts);
            }
        }

        if (Contacts.Count == 0)
        {
            return null;
        }

        var DeepestIndex = 0;
        var DeepestDepth = Contacts[0].Penetration;
        for (var Index = 1; Index < Contacts.Count; Index++)
        {
            if (Contacts[Index].Penetration > DeepestDepth)
            {
                DeepestDepth = Contacts[Index].Penetration;
                DeepestIndex = Index;
            }
        }

        var AnchorNormal = Contacts[DeepestIndex].NormalPrimitiveToMesh;
        var NormalAccum = Vector3.Zero;
        for (var Index = 0; Index < Contacts.Count; Index++)
        {
            var Candidate = Contacts[Index];
            if (Vector3.Dot(Candidate.NormalPrimitiveToMesh, AnchorNormal) >= 0.5f)
            {
                var Weight = MathF.Max(Candidate.Penetration, 1e-4f);
                NormalAccum += Candidate.NormalPrimitiveToMesh * Weight;
            }
        }
        var FinalNormal = NormalizeOrFallback(NormalAccum, AnchorNormal);

        var FilteredPoints = new List<PhysicsContactPoint>(Contacts.Count);
        for (var Index = 0; Index < Contacts.Count; Index++)
        {
            var Candidate = Contacts[Index];
            if (Vector3.Dot(Candidate.NormalPrimitiveToMesh, FinalNormal) >= 0.5f)
            {
                FilteredPoints.Add(new PhysicsContactPoint(Candidate.Position, MathF.Max(0f, Candidate.Penetration)));
            }
        }

        if (FilteredPoints.Count == 0)
        {
            var Deepest = Contacts[DeepestIndex];
            FilteredPoints.Add(new PhysicsContactPoint(Deepest.Position, MathF.Max(0f, Deepest.Penetration)));
        }

        var FinalPoints = FilteredPoints.Count <= 4
            ? DeduplicateContacts(FilteredPoints)
            : ReduceManifoldToFour(FilteredPoints, FinalNormal);

        var Pair = new PhysicsPairKey(Primitive.Input.ColliderId, Mesh.Input.ColliderId);
        return new PhysicsManifold(Pair, Primitive, Mesh, FinalNormal, FinalPoints);
    }

    private static PhysicsContactPoint[] DeduplicateContacts(List<PhysicsContactPoint> Points)
    {
        var Unique = new List<PhysicsContactPoint>(Points.Count);
        for (var Index = 0; Index < Points.Count; Index++)
        {
            AddUniqueIndex(Unique, Points, Index);
        }
        return Unique.ToArray();
    }

    private static void CollectSphereTriangleContact(
        PhysicsColliderGeometry Sphere,
        Vector3 W0,
        Vector3 W1,
        Vector3 W2,
        Vector3 TriNormal,
        bool DoubleSided,
        List<MeshCandidateContact> OutContacts)
    {
        var Closest = ClosestPointOnTriangle(Sphere.WorldCenter, W0, W1, W2);
        var Delta = Sphere.WorldCenter - Closest;
        var DistSq = Delta.LengthSquared();
        var Radius = Sphere.WorldRadius;
        if (DistSq > Radius * Radius)
        {
            return;
        }

        var SignedPlaneDist = Vector3.Dot(Sphere.WorldCenter - W0, TriNormal);
        if (!DoubleSided && SignedPlaneDist < -0.05f * Radius)
        {
            return;
        }

        Vector3 NormalTriToSphere;
        float Depth;
        if (DistSq > 1e-12f)
        {
            var Dist = MathF.Sqrt(DistSq);
            NormalTriToSphere = Delta / Dist;
            if (!DoubleSided && Vector3.Dot(NormalTriToSphere, TriNormal) < 0f)
            {
                NormalTriToSphere = TriNormal;
            }
            Depth = Radius - Dist;
        }
        else
        {
            NormalTriToSphere = DoubleSided && SignedPlaneDist < 0f ? -TriNormal : TriNormal;
            Depth = Radius;
        }

        var ContactPos = Closest + NormalTriToSphere * (Depth * 0.5f);
        OutContacts.Add(new MeshCandidateContact(ContactPos, MathF.Max(0f, Depth), -NormalTriToSphere));
    }

    private static void CollectCapsuleTriangleContact(
        PhysicsColliderGeometry Capsule,
        Vector3 W0,
        Vector3 W1,
        Vector3 W2,
        Vector3 TriNormal,
        bool DoubleSided,
        List<MeshCandidateContact> OutContacts)
    {
        ClosestPointSegmentTriangle(
            Capsule.SegmentA,
            Capsule.SegmentB,
            W0,
            W1,
            W2,
            TriNormal,
            out var ClosestSeg,
            out var ClosestTri);

        var Delta = ClosestSeg - ClosestTri;
        var DistSq = Delta.LengthSquared();
        var Radius = Capsule.WorldRadius;
        if (DistSq > Radius * Radius)
        {
            return;
        }

        var SignedPlaneDist = Vector3.Dot(ClosestSeg - W0, TriNormal);
        if (!DoubleSided && SignedPlaneDist < -0.05f * Radius)
        {
            return;
        }

        Vector3 NormalTriToCapsule;
        float Depth;
        if (DistSq > 1e-12f)
        {
            var Dist = MathF.Sqrt(DistSq);
            NormalTriToCapsule = Delta / Dist;
            if (!DoubleSided && Vector3.Dot(NormalTriToCapsule, TriNormal) < 0f)
            {
                NormalTriToCapsule = TriNormal;
            }
            Depth = Radius - Dist;
        }
        else
        {
            var CenterSide = Vector3.Dot(Capsule.WorldCenter - W0, TriNormal);
            NormalTriToCapsule = DoubleSided && CenterSide < 0f ? -TriNormal : TriNormal;
            Depth = Radius + MathF.Max(0f, -Vector3.Dot(ClosestSeg - W0, NormalTriToCapsule));
        }

        var ContactPos = ClosestTri + NormalTriToCapsule * (Depth * 0.5f);
        OutContacts.Add(new MeshCandidateContact(ContactPos, MathF.Max(0f, Depth), -NormalTriToCapsule));
    }

    private static void CollectBoxTriangleContacts(
        PhysicsColliderGeometry Box,
        Vector3 W0,
        Vector3 W1,
        Vector3 W2,
        Vector3 WorldTriNormal,
        bool DoubleSided,
        List<MeshCandidateContact> OutContacts)
    {
        var LocalV0 = WorldToBoxLocal(W0, Box);
        var LocalV1 = WorldToBoxLocal(W1, Box);
        var LocalV2 = WorldToBoxLocal(W2, Box);

        var LocalTriNormal = NormalizeOrFallback(Vector3.Cross(LocalV1 - LocalV0, LocalV2 - LocalV0), Vector3.UnitY);
        var Half = Box.HalfExtents;

        // Axis 0: Triangle face normal.
        var BoxRadiusTri = Half.X * MathF.Abs(LocalTriNormal.X) +
            Half.Y * MathF.Abs(LocalTriNormal.Y) +
            Half.Z * MathF.Abs(LocalTriNormal.Z);
        var TriProj = Vector3.Dot(LocalV0, LocalTriNormal);

        if (!DoubleSided && TriProj > 0.05f * BoxRadiusTri)
        {
            return;
        }

        float TriFaceOverlap;
        Vector3 TriFacePushDir;
        if (!DoubleSided)
        {
            TriFaceOverlap = BoxRadiusTri + TriProj;
            if (TriFaceOverlap < 0f)
            {
                return;
            }
            TriFacePushDir = LocalTriNormal;
        }
        else
        {
            var OverlapFront = BoxRadiusTri + TriProj;
            var OverlapBack = BoxRadiusTri - TriProj;
            if (OverlapFront < 0f || OverlapBack < 0f)
            {
                return;
            }
            if (OverlapFront <= OverlapBack)
            {
                TriFaceOverlap = OverlapFront;
                TriFacePushDir = LocalTriNormal;
            }
            else
            {
                TriFaceOverlap = OverlapBack;
                TriFacePushDir = -LocalTriNormal;
            }
        }

        var BestOverlap = TriFaceOverlap;
        var BestPushDir = TriFacePushDir;

        // Axes 1..3: Box face axes.
        var TriMin = Vector3.Min(LocalV0, Vector3.Min(LocalV1, LocalV2));
        var TriMax = Vector3.Max(LocalV0, Vector3.Max(LocalV1, LocalV2));

        for (var Axis = 0; Axis < 3; Axis++)
        {
            var Extent = GetComponent(Half, Axis);
            var MinC = GetComponent(TriMin, Axis);
            var MaxC = GetComponent(TriMax, Axis);
            var OverlapPos = Extent - MinC;
            var OverlapNeg = MaxC + Extent;
            if (OverlapPos < 0f || OverlapNeg < 0f)
            {
                return;
            }

            float AxisOverlap;
            var PushDir = Vector3.Zero;
            if (OverlapPos <= OverlapNeg)
            {
                AxisOverlap = OverlapPos;
                SetComponent(ref PushDir, Axis, -1f);
            }
            else
            {
                AxisOverlap = OverlapNeg;
                SetComponent(ref PushDir, Axis, 1f);
            }

            if (AxisOverlap * BoxFaceAxisPreference + 1e-5f < BestOverlap)
            {
                if (DoubleSided || Vector3.Dot(PushDir, LocalTriNormal) >= -0.05f)
                {
                    BestOverlap = AxisOverlap;
                    BestPushDir = PushDir;
                }
            }
        }

        // Axes 4..12: Cross products of Box axes and Triangle edges.
        var Edges = new Vector3[]
        {
            LocalV1 - LocalV0,
            LocalV2 - LocalV1,
            LocalV0 - LocalV2,
        };
        var BoxAxes = new Vector3[]
        {
            Vector3.UnitX,
            Vector3.UnitY,
            Vector3.UnitZ,
        };

        for (var BoxAxisIndex = 0; BoxAxisIndex < 3; BoxAxisIndex++)
        {
            var BoxAxis = BoxAxes[BoxAxisIndex];
            for (var EdgeIndex = 0; EdgeIndex < 3; EdgeIndex++)
            {
                var Cross = Vector3.Cross(BoxAxis, Edges[EdgeIndex]);
                var CrossLenSq = Cross.LengthSquared();
                if (CrossLenSq < ParallelAxisEpsilon)
                {
                    continue;
                }
                var Axis = Cross / MathF.Sqrt(CrossLenSq);
                var R = Half.X * MathF.Abs(Axis.X) + Half.Y * MathF.Abs(Axis.Y) + Half.Z * MathF.Abs(Axis.Z);
                var P0 = Vector3.Dot(LocalV0, Axis);
                var P1 = Vector3.Dot(LocalV1, Axis);
                var P2 = Vector3.Dot(LocalV2, Axis);
                var MinP = MathF.Min(P0, MathF.Min(P1, P2));
                var MaxP = MathF.Max(P0, MathF.Max(P1, P2));
                var OverlapPos = R - MinP;
                var OverlapNeg = MaxP + R;
                if (OverlapPos < 0f || OverlapNeg < 0f)
                {
                    return;
                }

                float AxisOverlap;
                Vector3 PushDir;
                if (OverlapPos <= OverlapNeg)
                {
                    AxisOverlap = OverlapPos;
                    PushDir = -Axis;
                }
                else
                {
                    AxisOverlap = OverlapNeg;
                    PushDir = Axis;
                }

                if (AxisOverlap * BoxFaceAxisPreference + 1e-5f < BestOverlap)
                {
                    if (DoubleSided || Vector3.Dot(PushDir, LocalTriNormal) >= -0.05f)
                    {
                        BestOverlap = AxisOverlap;
                        BestPushDir = PushDir;
                    }
                }
            }
        }

        var WorldNormalTriToBox = NormalizeOrFallback(
            BestPushDir.X * Box.AxisX + BestPushDir.Y * Box.AxisY + BestPushDir.Z * Box.AxisZ,
            WorldTriNormal);
        var NormalBoxToMesh = -WorldNormalTriToBox;

        // Collect contact points by clipping box incident face against triangle prism AND triangle against box AABB.
        var LocalContacts = new List<PhysicsContactPoint>(8);

        // 1. Incident box face clipped to triangle edge planes.
        var IncidentAxis = FindDominantAxis(BestPushDir);
        var IncidentSign = GetComponent(BestPushDir, IncidentAxis) >= 0f ? -1f : 1f;
        var UAxis = (IncidentAxis + 1) % 3;
        var VAxis = (IncidentAxis + 2) % 3;
        var FaceCenter = Vector3.Zero;
        SetComponent(ref FaceCenter, IncidentAxis, GetComponent(Half, IncidentAxis) * IncidentSign);
        var UVec = Vector3.Zero;
        var VVec = Vector3.Zero;
        SetComponent(ref UVec, UAxis, GetComponent(Half, UAxis));
        SetComponent(ref VVec, VAxis, GetComponent(Half, VAxis));

        var BoxFace = new List<Vector3>(4)
        {
            FaceCenter + UVec + VVec,
            FaceCenter - UVec + VVec,
            FaceCenter - UVec - VVec,
            FaceCenter + UVec - VVec,
        };

        var EdgePlaneNormal0 = Vector3.Cross(LocalV1 - LocalV0, LocalTriNormal);
        var EdgePlaneNormal1 = Vector3.Cross(LocalV2 - LocalV1, LocalTriNormal);
        var EdgePlaneNormal2 = Vector3.Cross(LocalV0 - LocalV2, LocalTriNormal);
        var ClippedFace = ClipPolygonAgainstPlane(BoxFace, LocalV0, EdgePlaneNormal0);
        ClippedFace = ClipPolygonAgainstPlane(ClippedFace, LocalV1, EdgePlaneNormal1);
        ClippedFace = ClipPolygonAgainstPlane(ClippedFace, LocalV2, EdgePlaneNormal2);

        for (var Index = 0; Index < ClippedFace.Count; Index++)
        {
            var Vertex = ClippedFace[Index];
            var Separation = Vector3.Dot(Vertex - LocalV0, BestPushDir);
            if (Separation <= 1e-4f)
            {
                var Depth = MathF.Max(0f, -Separation);
                var ContactLocal = Vertex - BestPushDir * (Separation * 0.5f);
                LocalContacts.Add(new PhysicsContactPoint(ContactLocal, MathF.Min(Depth, BestOverlap + 0.05f)));
            }
        }

        // 2. Triangle clipped to Box AABB planes (handles sharp triangle vertices poking into box).
        var ClippedTri = new List<Vector3>(3)
        {
            LocalV0,
            LocalV1,
            LocalV2,
        };
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(Half.X, 0f, 0f), Vector3.UnitX);
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(-Half.X, 0f, 0f), -Vector3.UnitX);
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(0f, Half.Y, 0f), Vector3.UnitY);
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(0f, -Half.Y, 0f), -Vector3.UnitY);
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(0f, 0f, Half.Z), Vector3.UnitZ);
        ClippedTri = ClipPolygonAgainstPlane(ClippedTri, new Vector3(0f, 0f, -Half.Z), -Vector3.UnitZ);

        var BoxSupportMin = -(Half.X * MathF.Abs(BestPushDir.X) + Half.Y * MathF.Abs(BestPushDir.Y) + Half.Z * MathF.Abs(BestPushDir.Z));
        for (var Index = 0; Index < ClippedTri.Count; Index++)
        {
            var Vertex = ClippedTri[Index];
            var Depth = Vector3.Dot(Vertex, BestPushDir) - BoxSupportMin;
            if (Depth >= -1e-4f)
            {
                LocalContacts.Add(new PhysicsContactPoint(Vertex, Math.Clamp(Depth, 0f, BestOverlap)));
            }
        }

        if (LocalContacts.Count == 0)
        {
            var FallbackLocal = ClampToAabb((LocalV0 + LocalV1 + LocalV2) * (1f / 3f), Half);
            LocalContacts.Add(new PhysicsContactPoint(FallbackLocal, MathF.Max(0f, BestOverlap)));
        }

        for (var Index = 0; Index < LocalContacts.Count; Index++)
        {
            var Point = LocalContacts[Index];
            var WorldPoint = BoxLocalToWorld(Point.Position, Box);
            OutContacts.Add(new MeshCandidateContact(WorldPoint, Point.Penetration, NormalBoxToMesh));
        }
    }

    private static void CollectGjkPrimitiveTriangleContact(
        PhysicsColliderGeometry Primitive,
        Vector3 W0,
        Vector3 W1,
        Vector3 W2,
        Vector3 WorldTriNormal,
        bool DoubleSided,
        List<MeshCandidateContact> OutContacts)
    {
        var LocalV0 = Vector3.Transform(W0, Primitive.InverseWorldMatrix) - Primitive.Input.Center;
        var LocalV1 = Vector3.Transform(W1, Primitive.InverseWorldMatrix) - Primitive.Input.Center;
        var LocalV2 = Vector3.Transform(W2, Primitive.InverseWorldMatrix) - Primitive.Input.Center;

        var LocalTriNormal = NormalizeOrFallback(Vector3.Cross(LocalV1 - LocalV0, LocalV2 - LocalV0), Vector3.UnitY);
        Vector3 ClosestOnPrimitiveLocal;
        Vector3 ClosestOnTriangleLocal;

        if (Primitive.Kind == PhysicsShapeKind.Capsule && Primitive.LocalHalfSegment > 0f)
        {
            var SegA = new Vector3(0f, -Primitive.LocalHalfSegment, 0f);
            var SegB = new Vector3(0f, Primitive.LocalHalfSegment, 0f);
            ClosestPointSegmentTriangle(
                SegA,
                SegB,
                LocalV0,
                LocalV1,
                LocalV2,
                LocalTriNormal,
                out ClosestOnPrimitiveLocal,
                out ClosestOnTriangleLocal);
        }
        else
        {
            ClosestOnPrimitiveLocal = Vector3.Zero;
            ClosestOnTriangleLocal = ClosestPointOnTriangle(Vector3.Zero, LocalV0, LocalV1, LocalV2);
        }

        var LocalDelta = ClosestOnPrimitiveLocal - ClosestOnTriangleLocal;
        var LocalDistSq = LocalDelta.LengthSquared();
        var LocalRadius = Primitive.LocalRadius;
        if (LocalDistSq > LocalRadius * LocalRadius)
        {
            return;
        }

        var SignedPlane = Vector3.Dot(Primitive.WorldCenter - W0, WorldTriNormal);
        if (!DoubleSided && SignedPlane < 0f)
        {
            return;
        }

        var WorldClosestTri = Vector3.Transform(ClosestOnTriangleLocal + Primitive.Input.Center, Primitive.Input.WorldMatrix);
        Vector3 LocalNormal;
        if (LocalDistSq > 1e-12f)
        {
            LocalNormal = LocalDelta / MathF.Sqrt(LocalDistSq);
        }
        else
        {
            LocalNormal = LocalTriNormal;
        }

        var WorldSurfacePoint = Vector3.Transform(
            ClosestOnPrimitiveLocal - LocalNormal * LocalRadius + Primitive.Input.Center,
            Primitive.Input.WorldMatrix);
        var PenetrationVec = WorldClosestTri - WorldSurfacePoint;
        var Depth = PenetrationVec.Length();
        var NormalTriToPrimitive = NormalizeOrFallback(
            Vector3.TransformNormal(LocalNormal, Matrix4x4.Transpose(Primitive.InverseWorldMatrix)),
            DoubleSided && SignedPlane < 0f ? -WorldTriNormal : WorldTriNormal);
        if (!DoubleSided && Vector3.Dot(NormalTriToPrimitive, WorldTriNormal) < 0f)
        {
            NormalTriToPrimitive = WorldTriNormal;
        }

        OutContacts.Add(new MeshCandidateContact(WorldClosestTri, MathF.Max(0f, Depth), -NormalTriToPrimitive));
    }

    private static Vector3 ClosestPointOnTriangle(Vector3 Point, Vector3 A, Vector3 B, Vector3 C)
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

        var Denom = 1f / (Va + Vb + Vc);
        var VCoord = Vb * Denom;
        var WCoord = Vc * Denom;
        return A + Ab * VCoord + Ac * WCoord;
    }

    private static void ClosestPointSegmentTriangle(
        Vector3 SegA,
        Vector3 SegB,
        Vector3 V0,
        Vector3 V1,
        Vector3 V2,
        Vector3 TriNormal,
        out Vector3 BestSeg,
        out Vector3 BestTri)
    {
        var SegDir = SegB - SegA;
        var Denom = Vector3.Dot(SegDir, TriNormal);
        if (MathF.Abs(Denom) > 1e-8f)
        {
            var T = Vector3.Dot(V0 - SegA, TriNormal) / Denom;
            if (T >= 0f && T <= 1f)
            {
                var PlanePoint = SegA + SegDir * T;
                var Clamped = ClosestPointOnTriangle(PlanePoint, V0, V1, V2);
                if (Vector3.DistanceSquared(PlanePoint, Clamped) <= 1e-10f)
                {
                    BestSeg = PlanePoint;
                    BestTri = Clamped;
                    return;
                }
            }
        }

        BestSeg = SegA;
        BestTri = ClosestPointOnTriangle(SegA, V0, V1, V2);
        var BestDistSq = Vector3.DistanceSquared(BestSeg, BestTri);

        var TriFromB = ClosestPointOnTriangle(SegB, V0, V1, V2);
        var DistSqB = Vector3.DistanceSquared(SegB, TriFromB);
        if (DistSqB < BestDistSq)
        {
            BestDistSq = DistSqB;
            BestSeg = SegB;
            BestTri = TriFromB;
        }

        TestSegmentEdgeCandidate(SegA, SegB, V0, V1, ref BestDistSq, ref BestSeg, ref BestTri);
        TestSegmentEdgeCandidate(SegA, SegB, V1, V2, ref BestDistSq, ref BestSeg, ref BestTri);
        TestSegmentEdgeCandidate(SegA, SegB, V2, V0, ref BestDistSq, ref BestSeg, ref BestTri);
    }

    private static void TestSegmentEdgeCandidate(
        Vector3 SegA,
        Vector3 SegB,
        Vector3 EdgeA,
        Vector3 EdgeB,
        ref float BestDistSq,
        ref Vector3 BestSeg,
        ref Vector3 BestTri)
    {
        ClosestPointsBetweenSegments(SegA, SegB, EdgeA, EdgeB, out var CandidateSeg, out var CandidateEdge);
        var DistSq = Vector3.DistanceSquared(CandidateSeg, CandidateEdge);
        if (DistSq < BestDistSq)
        {
            BestDistSq = DistSq;
            BestSeg = CandidateSeg;
            BestTri = CandidateEdge;
        }
    }

    private static Vector3 NormalizeOrFallback(Vector3 Value, Vector3 Fallback)
    {
        var LenSq = Value.LengthSquared();
        if (LenSq <= 1e-16f || !float.IsFinite(LenSq))
        {
            return Fallback;
        }
        return Value / MathF.Sqrt(LenSq);
    }
}
