using System.Numerics;
using SharpEngine.Mathematics;

namespace SharpEngine.Physics;

/// <summary>Swept continuous collision detection (TOI bracketing + bisection) for fast dynamic bodies.</summary>
internal static class PhysicsCcd
{
    internal const float SpeedRadiusThresholdRatio = 0.25f;
    internal const int MaxBisectionSteps = 12;
    internal const int MaxSubsteps = 8;
    private const int MaxMarchSamples = 64;
    private const float SkinTolerance = 1e-4f;

    internal readonly record struct CcdSweepHit(
        float Toi,
        float OverlapT,
        PhysicsColliderGeometry SweptBodyCollider,
        PhysicsColliderGeometry TargetCollider,
        PhysicsManifold Manifold);

    internal static bool ShouldRunCcd(
        bool EnableCcd,
        Vector3 LinearVelocity,
        float DeltaSeconds,
        float MinCharacteristicRadius)
    {
        if (!EnableCcd || !float.IsFinite(MinCharacteristicRadius) || MinCharacteristicRadius <= 1e-5f)
        {
            return false;
        }
        var DisplacementLength = (LinearVelocity * DeltaSeconds).Length();
        if (!float.IsFinite(DisplacementLength))
        {
            return false;
        }
        return DisplacementLength > SpeedRadiusThresholdRatio * MinCharacteristicRadius;
    }

    internal static bool TryFindEarliestHit(
        IReadOnlyList<PhysicsColliderGeometry> BodyColliders,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        float RemainingTime,
        IReadOnlyList<PhysicsColliderGeometry> AllColliders,
        PhysicsLayerMatrix LayerMatrix,
        Func<string, Vector3> GetTargetLinearVelocity,
        out CcdSweepHit EarliestHit)
    {
        EarliestHit = default;
        var DisplacementLen = BodyDisplacement.Length();
        if (!float.IsFinite(DisplacementLen) || DisplacementLen <= 1e-6f)
        {
            return false;
        }

        var Found = false;
        var BestToi = 1.0f;

        for (var BodyColliderIndex = 0; BodyColliderIndex < BodyColliders.Count; BodyColliderIndex++)
        {
            var BodyCollider = BodyColliders[BodyColliderIndex];
            var MinRadius = MathF.Max(BodyCollider.GetMinCharacteristicRadius(), 0.01f);
            var HalfExtents = (BodyCollider.AabbMax - BodyCollider.AabbMin) * 0.5f;
            var BodyAabbCenter = (BodyCollider.AabbMin + BodyCollider.AabbMax) * 0.5f;

            var SweptMin = Vector3.Min(BodyCollider.AabbMin, BodyCollider.AabbMin + BodyDisplacement);
            var SweptMax = Vector3.Max(BodyCollider.AabbMax, BodyCollider.AabbMax + BodyDisplacement);

            for (var TargetIndex = 0; TargetIndex < AllColliders.Count; TargetIndex++)
            {
                var Target = AllColliders[TargetIndex];
                if (Target.Input.IsTrigger)
                {
                    continue;
                }
                if (string.Equals(BodyCollider.Input.EntityId, Target.Input.EntityId, StringComparison.Ordinal))
                {
                    continue;
                }
                if (!LayerMatrix.CanCollide(
                    BodyCollider.Input.Layer,
                    BodyCollider.Input.CollisionMask,
                    Target.Input.Layer,
                    Target.Input.CollisionMask))
                {
                    continue;
                }

                var TargetVel = GetTargetLinearVelocity(Target.Input.EntityId);
                var TargetDisp = TargetVel * RemainingTime;
                var RelativeDisp = BodyDisplacement - TargetDisp;
                var RelativeLen = RelativeDisp.Length();
                if (!float.IsFinite(RelativeLen) || RelativeLen <= 1e-6f)
                {
                    continue;
                }

                var TargetSweptMin = Vector3.Min(Target.AabbMin, Target.AabbMin + TargetDisp);
                var TargetSweptMax = Vector3.Max(Target.AabbMax, Target.AabbMax + TargetDisp);
                if (!AabbOverlaps(SweptMin, SweptMax, TargetSweptMin, TargetSweptMax))
                {
                    continue;
                }

                var RelativeIntervalHit = IntersectRayInflatedAabb(
                    BodyAabbCenter,
                    RelativeDisp,
                    Target.AabbMin - HalfExtents - new Vector3(0.01f),
                    Target.AabbMax + HalfExtents + new Vector3(0.01f),
                    BestToi,
                    out var TEnter,
                    out var TExit);
                if (!RelativeIntervalHit)
                {
                    continue;
                }

                var CandidateFound = TrySweepPair(
                    BodyCollider,
                    Target,
                    BodyPosition,
                    BodyOrientation,
                    BodyDisplacement,
                    BodyAngularVelocity,
                    TargetDisp,
                    RemainingTime,
                    MinRadius,
                    RelativeLen,
                    TEnter,
                    MathF.Min(TExit, BestToi),
                    out var CandidateHit);

                if (CandidateFound)
                {
                    var Better = !Found || CandidateHit.Toi < BestToi - 1e-6f ||
                        (MathF.Abs(CandidateHit.Toi - BestToi) <= 1e-6f &&
                         string.CompareOrdinal(CandidateHit.TargetCollider.Input.ColliderId, EarliestHit.TargetCollider.Input.ColliderId) < 0);
                    if (Better)
                    {
                        BestToi = CandidateHit.Toi;
                        EarliestHit = CandidateHit;
                        Found = true;
                    }
                }
            }
        }

        return Found;
    }

    internal static void CollectSweptTriggers(
        IReadOnlyList<PhysicsColliderGeometry> BodyColliders,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        float RemainingTime,
        float SweepFraction,
        IReadOnlyList<PhysicsColliderGeometry> AllColliders,
        PhysicsLayerMatrix LayerMatrix,
        List<PhysicsTriggerOutput> Triggers)
    {
        var EffectiveDisp = BodyDisplacement * SweepFraction;
        var EffectiveTime = RemainingTime * SweepFraction;
        var DispLen = EffectiveDisp.Length();
        if (!float.IsFinite(DispLen) || DispLen <= 1e-6f)
        {
            return;
        }

        for (var BodyIndex = 0; BodyIndex < BodyColliders.Count; BodyIndex++)
        {
            var BodyCollider = BodyColliders[BodyIndex];
            var MinRadius = MathF.Max(BodyCollider.GetMinCharacteristicRadius(), 0.01f);
            var HalfExtents = (BodyCollider.AabbMax - BodyCollider.AabbMin) * 0.5f;
            var BodyAabbCenter = (BodyCollider.AabbMin + BodyCollider.AabbMax) * 0.5f;

            for (var TargetIndex = 0; TargetIndex < AllColliders.Count; TargetIndex++)
            {
                var Target = AllColliders[TargetIndex];
                if (!Target.Input.IsTrigger)
                {
                    continue;
                }
                if (string.Equals(BodyCollider.Input.EntityId, Target.Input.EntityId, StringComparison.Ordinal))
                {
                    continue;
                }
                if (!LayerMatrix.CanCollide(
                    BodyCollider.Input.Layer,
                    BodyCollider.Input.CollisionMask,
                    Target.Input.Layer,
                    Target.Input.CollisionMask))
                {
                    continue;
                }

                var HitsBounds = IntersectRayInflatedAabb(
                    BodyAabbCenter,
                    EffectiveDisp,
                    Target.AabbMin - HalfExtents - new Vector3(0.01f),
                    Target.AabbMax + HalfExtents + new Vector3(0.01f),
                    1.0f,
                    out var TEnter,
                    out var TExit);
                if (!HitsBounds)
                {
                    continue;
                }

                var SpanLen = (TExit - TEnter) * DispLen;
                var Samples = Math.Clamp((int)MathF.Ceiling(SpanLen / (0.5f * MinRadius)) + 1, 2, MaxMarchSamples);
                var Overlapped = false;
                for (var Sample = 0; Sample <= Samples; Sample++)
                {
                    var T = TEnter + (TExit - TEnter) * (Sample / (float)Samples);
                    var Moved = AdvanceCollider(BodyCollider, BodyPosition, BodyOrientation, EffectiveDisp, BodyAngularVelocity, EffectiveTime, T);
                    if (PhysicsCollision.TestOverlap(Moved, Target))
                    {
                        Overlapped = true;
                        break;
                    }
                }

                if (Overlapped)
                {
                    var Pair = PhysicsPairKey.Create(BodyCollider.Input.ColliderId, Target.Input.ColliderId);
                    var FirstIsBody = string.Equals(Pair.ColliderIdA, BodyCollider.Input.ColliderId, StringComparison.Ordinal);
                    Triggers.Add(new PhysicsTriggerOutput(
                        Pair,
                        FirstIsBody ? BodyCollider.Input.EntityId : Target.Input.EntityId,
                        FirstIsBody ? Target.Input.EntityId : BodyCollider.Input.EntityId,
                        FirstIsBody ? BodyCollider.Input.IsTrigger : Target.Input.IsTrigger,
                        FirstIsBody ? Target.Input.IsTrigger : BodyCollider.Input.IsTrigger));
                }
            }
        }
    }

    private static bool TrySweepPair(
        PhysicsColliderGeometry BodyCollider,
        PhysicsColliderGeometry Target,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        Vector3 TargetDisplacement,
        float RemainingTime,
        float MinRadius,
        float RelativeDispLen,
        float TEnter,
        float TExit,
        out CcdSweepHit Hit)
    {
        Hit = default;
        if (TExit < TEnter)
        {
            return false;
        }

        // Check initial state at t = 0: avoid pinning a body sliding tangentially or separating from a resting contact.
        var InitialManifold = EvaluateManifoldAt(
            BodyCollider,
            Target,
            BodyPosition,
            BodyOrientation,
            BodyDisplacement,
            BodyAngularVelocity,
            TargetDisplacement,
            RemainingTime,
            0f,
            out var InitialBodyMoved,
            out var InitialTargetMoved);

        if (InitialManifold is not null)
        {
            var RelVelocity = (TargetDisplacement - BodyDisplacement) / MathF.Max(RemainingTime, 1e-6f);
            var ApproachSpeed = Vector3.Dot(RelVelocity, InitialManifold.Normal);
            if (ApproachSpeed < -1e-3f)
            {
                Hit = new CcdSweepHit(0f, 0f, InitialBodyMoved, InitialTargetMoved, InitialManifold);
                return true;
            }
            // Already touching and separating/sliding: do not trigger a false t=0 stop on this pair.
            return false;
        }

        // For MeshCollider targets, narrow the search intervals per-triangle via BVH swept query
        // so large meshes stay fast and never miss thin triangles.
        if (Target.Kind == PhysicsShapeKind.Mesh && Target.MeshBvh is not null)
        {
            return TrySweepAgainstMesh(
                BodyCollider,
                Target,
                BodyPosition,
                BodyOrientation,
                BodyDisplacement,
                BodyAngularVelocity,
                TargetDisplacement,
                RemainingTime,
                MinRadius,
                RelativeDispLen,
                TExit,
                out Hit);
        }

        return TryBracketAndBisect(
            BodyCollider,
            Target,
            BodyPosition,
            BodyOrientation,
            BodyDisplacement,
            BodyAngularVelocity,
            TargetDisplacement,
            RemainingTime,
            MinRadius,
            RelativeDispLen,
            TEnter,
            TExit,
            out Hit);
    }

    private static bool TrySweepAgainstMesh(
        PhysicsColliderGeometry BodyCollider,
        PhysicsColliderGeometry MeshTarget,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        Vector3 TargetDisplacement,
        float RemainingTime,
        float MinRadius,
        float RelativeDispLen,
        float MaxToi,
        out CcdSweepHit Hit)
    {
        Hit = default;
        var RelativeDisp = BodyDisplacement - TargetDisplacement;
        var SweptWorldMin = Vector3.Min(BodyCollider.AabbMin, BodyCollider.AabbMin + RelativeDisp * MaxToi);
        var SweptWorldMax = Vector3.Max(BodyCollider.AabbMax, BodyCollider.AabbMax + RelativeDisp * MaxToi);

        PhysicsCollision.TransformWorldAabbToMeshLocal(
            SweptWorldMin,
            SweptWorldMax,
            MeshTarget,
            out var LocalMin,
            out var LocalMax);

        var CandidateTriangles = new List<int>(16);
        MeshTarget.MeshBvh!.QueryAabb(LocalMin, LocalMax, CandidateTriangles);
        if (CandidateTriangles.Count == 0)
        {
            return false;
        }

        var HalfExtents = (BodyCollider.AabbMax - BodyCollider.AabbMin) * 0.5f;
        var BodyAabbCenter = (BodyCollider.AabbMin + BodyCollider.AabbMax) * 0.5f;

        var Intervals = new List<(float Start, float End)>(CandidateTriangles.Count);
        for (var Index = 0; Index < CandidateTriangles.Count; Index++)
        {
            var Tri = MeshTarget.MeshBvh.GetTriangle(CandidateTriangles[Index]);
            var W0 = Vector3.Transform(Tri.V0 + MeshTarget.Input.Center, MeshTarget.Input.WorldMatrix);
            var W1 = Vector3.Transform(Tri.V1 + MeshTarget.Input.Center, MeshTarget.Input.WorldMatrix);
            var W2 = Vector3.Transform(Tri.V2 + MeshTarget.Input.Center, MeshTarget.Input.WorldMatrix);
            var TriMin = Vector3.Min(W0, Vector3.Min(W1, W2));
            var TriMax = Vector3.Max(W0, Vector3.Max(W1, W2));

            var Intersects = IntersectRayInflatedAabb(
                BodyAabbCenter,
                RelativeDisp,
                TriMin - HalfExtents - new Vector3(0.01f),
                TriMax + HalfExtents + new Vector3(0.01f),
                MaxToi,
                out var TEnter,
                out var TExit);
            if (Intersects && TExit >= TEnter)
            {
                Intervals.Add((TEnter, MathF.Min(TExit, MaxToi)));
            }
        }

        if (Intervals.Count == 0)
        {
            return false;
        }

        Intervals.Sort((Left, Right) => Left.Start.CompareTo(Right.Start));

        var BestMaxToi = MaxToi;
        var Found = false;
        for (var Index = 0; Index < Intervals.Count; Index++)
        {
            var Interval = Intervals[Index];
            if (Interval.Start > BestMaxToi)
            {
                break;
            }
            var ClampedEnd = MathF.Min(Interval.End, BestMaxToi);
            var CandidateFound = TryBracketAndBisect(
                BodyCollider,
                MeshTarget,
                BodyPosition,
                BodyOrientation,
                BodyDisplacement,
                BodyAngularVelocity,
                TargetDisplacement,
                RemainingTime,
                MinRadius,
                RelativeDispLen,
                Interval.Start,
                ClampedEnd,
                out var CandidateHit);
            if (CandidateFound)
            {
                if (!Found || CandidateHit.Toi < BestMaxToi)
                {
                    BestMaxToi = CandidateHit.Toi;
                    Hit = CandidateHit;
                    Found = true;
                }
            }
        }

        return Found;
    }

    private static bool TryBracketAndBisect(
        PhysicsColliderGeometry BodyCollider,
        PhysicsColliderGeometry Target,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        Vector3 TargetDisplacement,
        float RemainingTime,
        float MinRadius,
        float RelativeDispLen,
        float TEnter,
        float TExit,
        out CcdSweepHit Hit)
    {
        Hit = default;
        var IntervalSpatialLength = MathF.Max(0f, TExit - TEnter) * RelativeDispLen;
        var StepCount = Math.Clamp((int)MathF.Ceiling(IntervalSpatialLength / (0.5f * MinRadius)) + 1, 2, MaxMarchSamples);

        var LowT = 0f;
        var HighT = -1f;
        PhysicsManifold? HighManifold = null;
        PhysicsColliderGeometry? HighBodyMoved = null;
        PhysicsColliderGeometry? HighTargetMoved = null;

        for (var Step = 0; Step <= StepCount; Step++)
        {
            var SampleT = TEnter + (TExit - TEnter) * (Step / (float)StepCount);
            var Manifold = EvaluateManifoldAt(
                BodyCollider,
                Target,
                BodyPosition,
                BodyOrientation,
                BodyDisplacement,
                BodyAngularVelocity,
                TargetDisplacement,
                RemainingTime,
                SampleT,
                out var BodyMoved,
                out var TargetMoved);
            if (Manifold is not null)
            {
                HighT = SampleT;
                HighManifold = Manifold;
                HighBodyMoved = BodyMoved;
                HighTargetMoved = TargetMoved;
                break;
            }
            LowT = SampleT;
        }

        if (HighManifold is null || HighT < 0f)
        {
            return false;
        }

        if (LowT > HighT)
        {
            LowT = 0f;
        }

        for (var Iteration = 0; Iteration < MaxBisectionSteps; Iteration++)
        {
            var MidT = 0.5f * (LowT + HighT);
            var MidManifold = EvaluateManifoldAt(
                BodyCollider,
                Target,
                BodyPosition,
                BodyOrientation,
                BodyDisplacement,
                BodyAngularVelocity,
                TargetDisplacement,
                RemainingTime,
                MidT,
                out var MidBodyMoved,
                out var MidTargetMoved);
            if (MidManifold is not null)
            {
                HighT = MidT;
                HighManifold = MidManifold;
                HighBodyMoved = MidBodyMoved;
                HighTargetMoved = MidTargetMoved;
            }
            else
            {
                LowT = MidT;
            }

            if ((HighT - LowT) * RelativeDispLen <= SkinTolerance)
            {
                break;
            }
        }

        Hit = new CcdSweepHit(LowT, HighT, HighBodyMoved!, HighTargetMoved!, HighManifold);
        return true;
    }

    private static PhysicsManifold? EvaluateManifoldAt(
        PhysicsColliderGeometry BodyCollider,
        PhysicsColliderGeometry Target,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        Vector3 TargetDisplacement,
        float RemainingTime,
        float Fraction,
        out PhysicsColliderGeometry MovedBodyCollider,
        out PhysicsColliderGeometry MovedTargetCollider)
    {
        MovedBodyCollider = AdvanceCollider(
            BodyCollider,
            BodyPosition,
            BodyOrientation,
            BodyDisplacement,
            BodyAngularVelocity,
            RemainingTime,
            Fraction);

        if (TargetDisplacement.LengthSquared() > 1e-12f)
        {
            MovedTargetCollider = Target.WithWorldTranslationOffset(TargetDisplacement * Fraction);
        }
        else
        {
            MovedTargetCollider = Target;
        }

        return PhysicsCollision.GenerateManifold(MovedBodyCollider, MovedTargetCollider);
    }

    internal static PhysicsColliderGeometry AdvanceCollider(
        PhysicsColliderGeometry Collider,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        Vector3 BodyDisplacement,
        Vector3 BodyAngularVelocity,
        float RemainingTime,
        float Fraction)
    {
        var DeltaTranslation = BodyDisplacement * Fraction;
        var DeltaOrientation = Quaternion.Identity;
        var AngSpeedSq = BodyAngularVelocity.LengthSquared();
        if (AngSpeedSq > 1e-12f && RemainingTime > 0f && Fraction > 0f)
        {
            var AngSpeed = MathF.Sqrt(AngSpeedSq);
            var Angle = AngSpeed * RemainingTime * Fraction;
            if (Angle > 1e-6f)
            {
                DeltaOrientation = Quaternion.CreateFromAxisAngle(BodyAngularVelocity / AngSpeed, Angle);
            }
        }
        return Collider.WithRigidDelta(BodyPosition, DeltaTranslation, DeltaOrientation);
    }

    private static bool IntersectRayInflatedAabb(
        Vector3 Origin,
        Vector3 Delta,
        Vector3 Min,
        Vector3 Max,
        float MaxFraction,
        out float TEnter,
        out float TExit)
    {
        TEnter = 0f;
        TExit = MaxFraction;

        if (!ClipSlab(Origin.X, Delta.X, Min.X, Max.X, ref TEnter, ref TExit))
        {
            return false;
        }
        if (!ClipSlab(Origin.Y, Delta.Y, Min.Y, Max.Y, ref TEnter, ref TExit))
        {
            return false;
        }
        if (!ClipSlab(Origin.Z, Delta.Z, Min.Z, Max.Z, ref TEnter, ref TExit))
        {
            return false;
        }
        return TExit >= TEnter;
    }

    private static bool ClipSlab(
        float Origin,
        float Delta,
        float Min,
        float Max,
        ref float TEnter,
        ref float TExit)
    {
        if (MathF.Abs(Delta) <= 1e-12f)
        {
            return Origin >= Min && Origin <= Max;
        }
        var InvDelta = 1f / Delta;
        var T1 = (Min - Origin) * InvDelta;
        var T2 = (Max - Origin) * InvDelta;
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
        return TExit >= TEnter;
    }

    private static bool AabbOverlaps(Vector3 MinA, Vector3 MaxA, Vector3 MinB, Vector3 MaxB)
    {
        const float Epsilon = 1e-4f;
        return MaxA.X >= MinB.X - Epsilon &&
            MinA.X <= MaxB.X + Epsilon &&
            MaxA.Y >= MinB.Y - Epsilon &&
            MinA.Y <= MaxB.Y + Epsilon &&
            MaxA.Z >= MinB.Z - Epsilon &&
            MinA.Z <= MaxB.Z + Epsilon;
    }
}
