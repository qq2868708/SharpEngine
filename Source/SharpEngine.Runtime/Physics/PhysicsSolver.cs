using System.Numerics;
using SharpEngine.Mathematics;

namespace SharpEngine.Physics;

internal static class PhysicsSolver
{
    private sealed class SolverBodyState
    {
        public readonly PhysicsBodyInput? Source;
        public readonly string EntityId;
        public readonly string? ComponentId;
        public readonly RigidBodyType EffectiveBodyType;
        public readonly PhysicsBodyStatus InitialStatus;
        public readonly string InitialCode;
        public readonly Vector3 InitialPosition;
        public readonly Quaternion InitialOrientation;
        public readonly float InvMass;
        public readonly Vector3 PositionMask;
        public readonly Vector3 RotationMask;
        public readonly Vector3 InvMassVec;
        public readonly float LinearDamping;
        public readonly float AngularDamping;
        public readonly float GravityScale;
        public readonly bool UseGravity;
        public readonly float Restitution;
        public readonly float Friction;
        public readonly Vector3 PendingForce;
        public readonly Vector3 PendingTorque;
        public readonly bool EnableCcd;

        public Vector3 Position;
        public Quaternion Orientation;
        public bool OrientationChanged;
        public Vector3 LinearVelocity;
        public Vector3 AngularVelocity;
        public Vector3 InvInertiaLocal;
        public SymmetricMatrix3x3 InvInertiaWorld;
        public bool IsSleeping;
        public float SleepTimer;
        public bool ForcesApplied;
        public bool CcdHandled;

        public bool IsDynamic
        {
            get
            {
                return EffectiveBodyType == RigidBodyType.Dynamic;
            }
        }

        public bool IsKinematic
        {
            get
            {
                return EffectiveBodyType == RigidBodyType.Kinematic;
            }
        }

        public SolverBodyState(PhysicsBodyInput Source, List<PhysicsDiagnostic> Diagnostics)
        {
            this.Source = Source;
            EntityId = Source.EntityId;
            ComponentId = Source.ComponentId;
            EffectiveBodyType = Source.EffectiveBodyType;
            InitialStatus = Source.InitialStatus;
            InitialCode = Source.InitialCode;

            var SafePosition = VectorMath.IsFinite(Source.Position) ? Source.Position : Vector3.Zero;
            var OrientationValid = TryNormalizeQuaternion(Source.Orientation, out var NormalizedQ);
            var SafeOrientation = OrientationValid ? NormalizedQ : Quaternion.Identity;
            if (!VectorMath.IsFinite(Source.Position) || !OrientationValid)
            {
                Diagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_TRANSFORM_INVALID",
                    Source.EntityId,
                    Source.ComponentId,
                    "Rigid body input transform contained non-finite or degenerate values."));
            }

            InitialPosition = SafePosition;
            InitialOrientation = SafeOrientation;
            Position = SafePosition;
            Orientation = SafeOrientation;

            LinearDamping = float.IsFinite(Source.LinearDamping) && Source.LinearDamping >= 0f ? Source.LinearDamping : 0f;
            AngularDamping = float.IsFinite(Source.AngularDamping) && Source.AngularDamping >= 0f ? Source.AngularDamping : 0f;
            GravityScale = float.IsFinite(Source.GravityScale) ? Source.GravityScale : 1f;
            UseGravity = Source.UseGravity;
            Restitution = float.IsFinite(Source.Restitution) ? Math.Clamp(Source.Restitution, 0f, 1f) : 0f;
            Friction = float.IsFinite(Source.Friction) && Source.Friction >= 0f ? Source.Friction : 0f;
            PendingForce = VectorMath.IsFinite(Source.PendingForce) ? Source.PendingForce : Vector3.Zero;
            PendingTorque = VectorMath.IsFinite(Source.PendingTorque) ? Source.PendingTorque : Vector3.Zero;
            EnableCcd = Source.EnableCcd;

            if (EffectiveBodyType == RigidBodyType.Dynamic)
            {
                var SafeMass = float.IsFinite(Source.Mass) ? MathF.Max(Source.Mass, PhysicsSettings.MinimumMass) : 1f;
                InvMass = 1f / SafeMass;
                PositionMask = new Vector3(
                    Source.FreezePositionX ? 0f : 1f,
                    Source.FreezePositionY ? 0f : 1f,
                    Source.FreezePositionZ ? 0f : 1f);
                RotationMask = new Vector3(
                    Source.FreezeRotationX ? 0f : 1f,
                    Source.FreezeRotationY ? 0f : 1f,
                    Source.FreezeRotationZ ? 0f : 1f);
                InvMassVec = PositionMask * InvMass;
                LinearVelocity = (VectorMath.IsFinite(Source.LinearVelocity) ? Source.LinearVelocity : Vector3.Zero) * PositionMask;
                AngularVelocity = (VectorMath.IsFinite(Source.AngularVelocity) ? Source.AngularVelocity : Vector3.Zero) * RotationMask;

                var HasExplicitWake = Source.ForceWake ||
                    PendingForce.LengthSquared() > 0f ||
                    PendingTorque.LengthSquared() > 0f ||
                    (Source.IsSleeping && (LinearVelocity.LengthSquared() > 0f || AngularVelocity.LengthSquared() > 0f));

                if (HasExplicitWake)
                {
                    IsSleeping = false;
                    SleepTimer = 0f;
                }
                else
                {
                    IsSleeping = Source.IsSleeping;
                    SleepTimer = float.IsFinite(Source.SleepTimer) && Source.SleepTimer >= 0f ? Source.SleepTimer : 0f;
                }
            }
            else
            {
                InvMass = 0f;
                PositionMask = Vector3.Zero;
                RotationMask = Vector3.Zero;
                InvMassVec = Vector3.Zero;
                InvInertiaLocal = Vector3.Zero;
                InvInertiaWorld = SymmetricMatrix3x3.Zero;
                IsSleeping = false;
                SleepTimer = 0f;

                if (EffectiveBodyType == RigidBodyType.Kinematic)
                {
                    LinearVelocity = VectorMath.IsFinite(Source.LinearVelocity) ? Source.LinearVelocity : Vector3.Zero;
                    AngularVelocity = VectorMath.IsFinite(Source.AngularVelocity) ? Source.AngularVelocity : Vector3.Zero;
                }
                else
                {
                    LinearVelocity = Vector3.Zero;
                    AngularVelocity = Vector3.Zero;
                }
            }
        }

        public SolverBodyState(string ImplicitStaticEntityId)
        {
            Source = null;
            EntityId = ImplicitStaticEntityId;
            ComponentId = null;
            EffectiveBodyType = RigidBodyType.Static;
            InitialStatus = PhysicsBodyStatus.Active;
            InitialCode = "PHYSICS_OK";
            InitialPosition = Vector3.Zero;
            InitialOrientation = Quaternion.Identity;
            Position = Vector3.Zero;
            Orientation = Quaternion.Identity;
            InvMass = 0f;
            PositionMask = Vector3.Zero;
            RotationMask = Vector3.Zero;
            InvMassVec = Vector3.Zero;
            InvInertiaLocal = Vector3.Zero;
            InvInertiaWorld = SymmetricMatrix3x3.Zero;
            LinearVelocity = Vector3.Zero;
            AngularVelocity = Vector3.Zero;
            Restitution = PhysicsSettings.DefaultStaticRestitution;
            Friction = PhysicsSettings.DefaultStaticFriction;
            IsSleeping = false;
            SleepTimer = 0f;
        }

        public void ApplyImpulse(Vector3 Impulse, Vector3 LeverArm)
        {
            if (!IsDynamic || IsSleeping)
            {
                return;
            }
            LinearVelocity += Impulse * InvMassVec;
            AngularVelocity += InvInertiaWorld.Transform(Vector3.Cross(LeverArm, Impulse));
        }

        public void ApplyForcesAndDamping(Vector3 Gravity, float DeltaSeconds)
        {
            if (!IsDynamic || IsSleeping || ForcesApplied)
            {
                return;
            }
            ForcesApplied = true;

            var Acceleration = PendingForce * InvMass;
            if (UseGravity)
            {
                Acceleration += Gravity * GravityScale;
            }

            LinearVelocity += (Acceleration * PositionMask) * DeltaSeconds;
            AngularVelocity += InvInertiaWorld.Transform(PendingTorque) * DeltaSeconds;

            var LinearDampFactor = 1f / (1f + LinearDamping * DeltaSeconds);
            var AngularDampFactor = 1f / (1f + AngularDamping * DeltaSeconds);
            LinearVelocity *= LinearDampFactor;
            AngularVelocity *= AngularDampFactor;

            LinearVelocity *= PositionMask;
            AngularVelocity *= RotationMask;
        }
    }

    private sealed class ContactConstraintPoint
    {
        public readonly Vector3 Position;
        public readonly float Penetration;
        public readonly Vector3 LeverA;
        public readonly Vector3 LeverB;
        public readonly float NormalMass;
        public readonly float Tangent1Mass;
        public readonly float Tangent2Mass;
        public readonly float RestitutionBias;
        public readonly Vector3 PreSolveRelativeVelocity;

        public float AccNormal;
        public float AccTangent1;
        public float AccTangent2;

        public ContactConstraintPoint(
            Vector3 Position,
            float Penetration,
            Vector3 LeverA,
            Vector3 LeverB,
            float NormalMass,
            float Tangent1Mass,
            float Tangent2Mass,
            float RestitutionBias,
            Vector3 PreSolveRelativeVelocity)
        {
            this.Position = Position;
            this.Penetration = Penetration;
            this.LeverA = LeverA;
            this.LeverB = LeverB;
            this.NormalMass = NormalMass;
            this.Tangent1Mass = Tangent1Mass;
            this.Tangent2Mass = Tangent2Mass;
            this.RestitutionBias = RestitutionBias;
            this.PreSolveRelativeVelocity = PreSolveRelativeVelocity;
        }
    }

    private sealed class ManifoldConstraint
    {
        public readonly PhysicsManifold Manifold;
        public readonly SolverBodyState BodyA;
        public readonly SolverBodyState BodyB;
        public readonly Vector3 Normal;
        public readonly Vector3 Tangent1;
        public readonly Vector3 Tangent2;
        public readonly float Friction;
        public readonly bool IsActiveForSolver;
        public readonly ContactConstraintPoint[] Points;

        public ManifoldConstraint(
            PhysicsManifold Manifold,
            SolverBodyState BodyA,
            SolverBodyState BodyB,
            Vector3 Normal,
            Vector3 Tangent1,
            Vector3 Tangent2,
            float Friction,
            bool IsActiveForSolver,
            ContactConstraintPoint[] Points)
        {
            this.Manifold = Manifold;
            this.BodyA = BodyA;
            this.BodyB = BodyB;
            this.Normal = Normal;
            this.Tangent1 = Tangent1;
            this.Tangent2 = Tangent2;
            this.Friction = Friction;
            this.IsActiveForSolver = IsActiveForSolver;
            this.Points = Points;
        }
    }

    internal static PhysicsStepOutput Step(PhysicsStepInput Input)
    {
        var Diagnostics = new List<PhysicsDiagnostic>();
        var DeltaSeconds = Input.DeltaSeconds;
        if (!float.IsFinite(DeltaSeconds) || DeltaSeconds <= 0f)
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_STEP_INVALID",
                null,
                null,
                "Physics step requires a finite positive DeltaSeconds."));
            return new PhysicsStepOutput(
                Array.Empty<PhysicsBodyOutput>(),
                Array.Empty<PhysicsContactOutput>(),
                Array.Empty<PhysicsTriggerOutput>(),
                Diagnostics);
        }

        var Gravity = Input.Gravity;
        if (!VectorMath.IsFinite(Gravity))
        {
            Gravity = Vector3.Zero;
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_GRAVITY_INVALID",
                null,
                null,
                "Physics gravity must be finite."));
        }

        var SortedBodyInputs = new List<PhysicsBodyInput>(Input.Bodies);
        SortedBodyInputs.Sort((Left, Right) => string.CompareOrdinal(Left.EntityId, Right.EntityId));

        var ExplicitBodies = new List<SolverBodyState>(SortedBodyInputs.Count);
        var BodyByEntity = new Dictionary<string, SolverBodyState>(SortedBodyInputs.Count, StringComparer.Ordinal);
        for (var Index = 0; Index < SortedBodyInputs.Count; Index++)
        {
            var BodyInput = SortedBodyInputs[Index];
            var State = new SolverBodyState(BodyInput, Diagnostics);
            ExplicitBodies.Add(State);
            BodyByEntity[BodyInput.EntityId] = State;
        }

        var SortedColliderInputs = new List<PhysicsColliderInput>(Input.Colliders);
        SortedColliderInputs.Sort((Left, Right) => string.CompareOrdinal(Left.ColliderId, Right.ColliderId));

        var Colliders = new List<PhysicsColliderGeometry>(SortedColliderInputs.Count);
        var SolidCollidersByEntity = new Dictionary<string, List<PhysicsColliderGeometry>>(StringComparer.Ordinal);

        for (var Index = 0; Index < SortedColliderInputs.Count; Index++)
        {
            var ColliderInput = SortedColliderInputs[Index];
            var Geometry = new PhysicsColliderGeometry(ColliderInput);
            if (!Geometry.IsValid)
            {
                Diagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_COLLIDER_INVALID",
                    ColliderInput.EntityId,
                    ColliderInput.ColliderId,
                    "Collider has a non-finite, singular, or invalid transform/shape."));
                continue;
            }
            Colliders.Add(Geometry);

            if (!BodyByEntity.ContainsKey(ColliderInput.EntityId))
            {
                BodyByEntity[ColliderInput.EntityId] = new SolverBodyState(ColliderInput.EntityId);
            }

            if (!ColliderInput.IsTrigger)
            {
                var HasList = SolidCollidersByEntity.TryGetValue(ColliderInput.EntityId, out var EntityColliders);
                if (!HasList)
                {
                    EntityColliders = new List<PhysicsColliderGeometry>(2);
                    SolidCollidersByEntity[ColliderInput.EntityId] = EntityColliders;
                }
                EntityColliders!.Add(Geometry);
            }
        }

        // Compute exact local & world inverse inertia for dynamic bodies.
        for (var Index = 0; Index < ExplicitBodies.Count; Index++)
        {
            var Body = ExplicitBodies[Index];
            if (!Body.IsDynamic)
            {
                continue;
            }
            var HasColliders = SolidCollidersByEntity.TryGetValue(Body.EntityId, out var SolidColliders);
            IReadOnlyList<PhysicsColliderGeometry> ShapeList = HasColliders
                ? SolidColliders!
                : Array.Empty<PhysicsColliderGeometry>();
            Body.InvInertiaLocal = PhysicsShapes.ComputeLocalInverseInertia(
                Body.Source!.Mass,
                Body.Position,
                Body.Orientation,
                ShapeList);
            Body.InvInertiaWorld = PhysicsShapes.ComputeWorldInverseInertia(
                Body.InvInertiaLocal,
                Body.Orientation,
                Body.RotationMask);
        }

        // Step 3: Forces & implicit damping for awake dynamic bodies.
        for (var Index = 0; Index < ExplicitBodies.Count; Index++)
        {
            ExplicitBodies[Index].ApplyForcesAndDamping(Gravity, DeltaSeconds);
        }

        // Step 4: Broad-phase + Narrow-phase manifolds & triggers.
        var LayerMatrix = Input.LayerMatrix ?? PhysicsLayerMatrix.CreateDefault();
        var Manifolds = new List<PhysicsManifold>();
        var Triggers = new List<PhysicsTriggerOutput>();

        for (var IndexA = 0; IndexA < Colliders.Count; IndexA++)
        {
            var ColliderA = Colliders[IndexA];
            var BodyA = BodyByEntity[ColliderA.Input.EntityId];

            for (var IndexB = IndexA + 1; IndexB < Colliders.Count; IndexB++)
            {
                var ColliderB = Colliders[IndexB];
                if (string.Equals(ColliderA.Input.EntityId, ColliderB.Input.EntityId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!LayerMatrix.CanCollide(
                    ColliderA.Input.Layer,
                    ColliderA.Input.CollisionMask,
                    ColliderB.Input.Layer,
                    ColliderB.Input.CollisionMask))
                {
                    continue;
                }

                if (!PhysicsCollision.OverlapsAabb(ColliderA, ColliderB))
                {
                    continue;
                }

                var Pair = new PhysicsPairKey(ColliderA.Input.ColliderId, ColliderB.Input.ColliderId);

                if (ColliderA.Input.IsTrigger || ColliderB.Input.IsTrigger)
                {
                    if (PhysicsCollision.TestOverlap(ColliderA, ColliderB))
                    {
                        Triggers.Add(new PhysicsTriggerOutput(
                            Pair,
                            ColliderA.Input.EntityId,
                            ColliderB.Input.EntityId,
                            ColliderA.Input.IsTrigger,
                            ColliderB.Input.IsTrigger));
                    }
                    continue;
                }

                var BodyB = BodyByEntity[ColliderB.Input.EntityId];
                var EitherDynamicOrKinematic =
                    BodyA.EffectiveBodyType != RigidBodyType.Static ||
                    BodyB.EffectiveBodyType != RigidBodyType.Static;
                if (!EitherDynamicOrKinematic)
                {
                    continue;
                }

                var Manifold = PhysicsCollision.GenerateManifold(ColliderA, ColliderB);
                if (Manifold is not null)
                {
                    Manifolds.Add(Manifold);
                }
            }
        }

        // Propagate contact wake across touching dynamic/kinematic bodies.
        PropagateContactWake(Manifolds, BodyByEntity, Gravity, DeltaSeconds);

        // Step 5: Build sequential impulse contact constraints & run 8 velocity iterations.
        var Constraints = BuildManifoldConstraints(Manifolds, BodyByEntity);
        for (var Iteration = 0; Iteration < PhysicsSettings.SolverVelocityIterations; Iteration++)
        {
            SolveVelocityIteration(Constraints);
        }

        // Step 5.5: Swept CCD substepping for fast dynamic bodies with EnableCcd.
        var CcdContacts = new List<PhysicsContactOutput>();
        RunCcdSubsteps(
            ExplicitBodies,
            BodyByEntity,
            SolidCollidersByEntity,
            Colliders,
            LayerMatrix,
            DeltaSeconds,
            CcdContacts,
            Triggers);

        // Step 6: Semi-implicit integration for awake dynamic bodies not already integrated by CCD.
        for (var Index = 0; Index < ExplicitBodies.Count; Index++)
        {
            var Body = ExplicitBodies[Index];
            if (!Body.IsDynamic || Body.IsSleeping || Body.CcdHandled)
            {
                continue;
            }

            IntegrateBodyPose(Body, DeltaSeconds);
        }

        // Step 7: Split-impulse positional penetration correction.
        ApplyPositionalCorrection(Constraints);

        // Step 8: Sleep timer update.
        var SleepLinThresholdSq = PhysicsSettings.SleepLinearVelocityThreshold * PhysicsSettings.SleepLinearVelocityThreshold;
        var SleepAngThresholdSq = PhysicsSettings.SleepAngularVelocityThreshold * PhysicsSettings.SleepAngularVelocityThreshold;

        for (var Index = 0; Index < ExplicitBodies.Count; Index++)
        {
            var Body = ExplicitBodies[Index];
            if (!Body.IsDynamic)
            {
                continue;
            }

            Body.LinearVelocity *= Body.PositionMask;
            Body.AngularVelocity *= Body.RotationMask;

            if (!Body.IsSleeping)
            {
                var LinSpeedSq = Body.LinearVelocity.LengthSquared();
                var AngSpeedSq = Body.AngularVelocity.LengthSquared();
                if (LinSpeedSq < SleepLinThresholdSq && AngSpeedSq < SleepAngThresholdSq)
                {
                    Body.SleepTimer += DeltaSeconds;
                    if (Body.SleepTimer >= PhysicsSettings.SleepTimeThreshold)
                    {
                        Body.IsSleeping = true;
                        Body.LinearVelocity = Vector3.Zero;
                        Body.AngularVelocity = Vector3.Zero;
                    }
                }
                else
                {
                    Body.SleepTimer = 0f;
                }
            }
        }

        // Build deterministic outputs with non-finite guards.
        var BodyOutputs = new List<PhysicsBodyOutput>(ExplicitBodies.Count);
        for (var Index = 0; Index < ExplicitBodies.Count; Index++)
        {
            var Body = ExplicitBodies[Index];
            var OrientationValid = TryNormalizeQuaternion(Body.Orientation, out var FinalOrientation);
            var IsFiniteBody = VectorMath.IsFinite(Body.Position) &&
                OrientationValid &&
                VectorMath.IsFinite(Body.LinearVelocity) &&
                VectorMath.IsFinite(Body.AngularVelocity);

            if (!IsFiniteBody)
            {
                Diagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_NON_FINITE_STATE",
                    Body.EntityId,
                    Body.ComponentId,
                    "Physics solver produced a non-finite body state; reverted to previous pose."));
                BodyOutputs.Add(new PhysicsBodyOutput(
                    Body.EntityId,
                    Body.ComponentId,
                    Body.InitialPosition,
                    Body.InitialOrientation,
                    false,
                    Vector3.Zero,
                    Vector3.Zero,
                    false,
                    0f,
                    PhysicsBodyStatus.InvalidTransform,
                    "PHYSICS_NON_FINITE_STATE"));
                continue;
            }

            PhysicsBodyStatus FinalStatus;
            string FinalCode;
            if (Body.InitialStatus == PhysicsBodyStatus.SuspendedAuthority)
            {
                FinalStatus = Body.InitialStatus;
                FinalCode = Body.InitialCode;
            }
            else if (Body.IsDynamic && Body.IsSleeping)
            {
                FinalStatus = PhysicsBodyStatus.Sleeping;
                FinalCode = "PHYSICS_SLEEPING";
            }
            else
            {
                FinalStatus = PhysicsBodyStatus.Active;
                FinalCode = "PHYSICS_OK";
            }

            BodyOutputs.Add(new PhysicsBodyOutput(
                Body.EntityId,
                Body.ComponentId,
                Body.Position,
                FinalOrientation,
                Body.OrientationChanged,
                Body.LinearVelocity,
                Body.AngularVelocity,
                Body.IsSleeping,
                Body.SleepTimer,
                FinalStatus,
                FinalCode));
        }

        var ContactOutputs = new List<PhysicsContactOutput>(Constraints.Count);
        for (var Index = 0; Index < Constraints.Count; Index++)
        {
            var Constraint = Constraints[Index];
            var TotalImpulse = 0f;
            var WeightedPosition = Vector3.Zero;
            var ArithmeticPosition = Vector3.Zero;
            var DeepestIndex = 0;
            var DeepestPenetration = -1f;

            for (var PointIndex = 0; PointIndex < Constraint.Points.Length; PointIndex++)
            {
                var Point = Constraint.Points[PointIndex];
                TotalImpulse += Point.AccNormal;
                WeightedPosition += Point.Position * Point.AccNormal;
                ArithmeticPosition += Point.Position;
                if (Point.Penetration > DeepestPenetration)
                {
                    DeepestPenetration = Point.Penetration;
                    DeepestIndex = PointIndex;
                }
            }

            var RepresentativePosition = TotalImpulse > 1e-8f
                ? WeightedPosition / TotalImpulse
                : ArithmeticPosition / MathF.Max(1, Constraint.Points.Length);

            var RepresentativeRelVel = Constraint.Points[DeepestIndex].PreSolveRelativeVelocity;

            ContactOutputs.Add(new PhysicsContactOutput(
                Constraint.Manifold.Pair,
                Constraint.BodyA.EntityId,
                Constraint.BodyB.EntityId,
                RepresentativePosition,
                Constraint.Normal,
                Constraint.Manifold.MaxPenetration,
                RepresentativeRelVel,
                TotalImpulse));
        }

        for (var Index = 0; Index < CcdContacts.Count; Index++)
        {
            ContactOutputs.Add(CcdContacts[Index]);
        }

        ContactOutputs.Sort((Left, Right) => Left.Pair.CompareTo(Right.Pair));
        Triggers = DeduplicateAndSortTriggers(Triggers);

        return new PhysicsStepOutput(BodyOutputs, ContactOutputs, Triggers, Diagnostics);
    }

    private static void IntegrateBodyPose(SolverBodyState Body, float StepDelta)
    {
        Body.LinearVelocity *= Body.PositionMask;
        Body.AngularVelocity *= Body.RotationMask;
        Body.Position += Body.LinearVelocity * StepDelta;

        var AngularSpeedSq = Body.AngularVelocity.LengthSquared();
        if (AngularSpeedSq > 1e-12f)
        {
            var AngularSpeed = MathF.Sqrt(AngularSpeedSq);
            var Axis = Body.AngularVelocity / AngularSpeed;
            var Angle = AngularSpeed * StepDelta;
            if (Angle > 1e-6f)
            {
                var DeltaQ = Quaternion.CreateFromAxisAngle(Axis, Angle);
                var Composed = Quaternion.Concatenate(Body.Orientation, DeltaQ);
                var NormalizedOk = TryNormalizeQuaternion(Composed, out var Normalized);
                if (NormalizedOk)
                {
                    Body.Orientation = Normalized;
                    Body.OrientationChanged = true;
                    Body.InvInertiaWorld = PhysicsShapes.ComputeWorldInverseInertia(
                        Body.InvInertiaLocal,
                        Body.Orientation,
                        Body.RotationMask);
                }
            }
        }
    }

    private static void RunCcdSubsteps(
        List<SolverBodyState> ExplicitBodies,
        Dictionary<string, SolverBodyState> BodyByEntity,
        Dictionary<string, List<PhysicsColliderGeometry>> SolidCollidersByEntity,
        List<PhysicsColliderGeometry> AllColliders,
        PhysicsLayerMatrix LayerMatrix,
        float DeltaSeconds,
        List<PhysicsContactOutput> CcdContacts,
        List<PhysicsTriggerOutput> Triggers)
    {
        Vector3 GetTargetLinearVelocity(string EntityId)
        {
            var Found = BodyByEntity.TryGetValue(EntityId, out var Target);
            if (!Found || Target!.IsSleeping || Target.EffectiveBodyType == RigidBodyType.Static)
            {
                return Vector3.Zero;
            }
            return Target.LinearVelocity;
        }

        for (var BodyIndex = 0; BodyIndex < ExplicitBodies.Count; BodyIndex++)
        {
            var Body = ExplicitBodies[BodyIndex];
            if (!Body.IsDynamic || Body.IsSleeping || !Body.EnableCcd)
            {
                continue;
            }

            var HasColliders = SolidCollidersByEntity.TryGetValue(Body.EntityId, out var InitialColliders);
            if (!HasColliders || InitialColliders!.Count == 0)
            {
                continue;
            }

            var MinRadius = float.PositiveInfinity;
            for (var Index = 0; Index < InitialColliders.Count; Index++)
            {
                var Radius = InitialColliders[Index].GetMinCharacteristicRadius();
                if (Radius > 0f && Radius < MinRadius)
                {
                    MinRadius = Radius;
                }
            }

            if (!float.IsFinite(MinRadius))
            {
                continue;
            }

            Body.LinearVelocity *= Body.PositionMask;
            Body.AngularVelocity *= Body.RotationMask;
            if (!PhysicsCcd.ShouldRunCcd(Body.EnableCcd, Body.LinearVelocity, DeltaSeconds, MinRadius))
            {
                continue;
            }

            var CurrentColliders = new List<PhysicsColliderGeometry>(InitialColliders);
            var RemainingTime = DeltaSeconds;

            for (var Substep = 0; Substep < PhysicsCcd.MaxSubsteps && RemainingTime > 1e-5f; Substep++)
            {
                var BodyDisplacement = Body.LinearVelocity * RemainingTime;
                if (BodyDisplacement.LengthSquared() <= 1e-12f)
                {
                    IntegrateBodyPose(Body, RemainingTime);
                    RemainingTime = 0f;
                    break;
                }

                var HitFound = PhysicsCcd.TryFindEarliestHit(
                    CurrentColliders,
                    Body.Position,
                    Body.Orientation,
                    BodyDisplacement,
                    Body.AngularVelocity,
                    RemainingTime,
                    AllColliders,
                    LayerMatrix,
                    GetTargetLinearVelocity,
                    out var Hit);

                var SweepFraction = HitFound ? Hit.OverlapT : 1.0f;
                PhysicsCcd.CollectSweptTriggers(
                    CurrentColliders,
                    Body.Position,
                    Body.Orientation,
                    BodyDisplacement,
                    Body.AngularVelocity,
                    RemainingTime,
                    SweepFraction,
                    AllColliders,
                    LayerMatrix,
                    Triggers);

                if (!HitFound)
                {
                    IntegrateBodyPose(Body, RemainingTime);
                    RemainingTime = 0f;
                    break;
                }

                var AdvanceTime = Hit.Toi * RemainingTime;
                var OldPos = Body.Position;
                var OldOri = Body.Orientation;
                if (AdvanceTime > 0f)
                {
                    IntegrateBodyPose(Body, AdvanceTime);
                }

                var TargetBody = BodyByEntity[Hit.TargetCollider.Input.EntityId];
                if (TargetBody.IsDynamic && TargetBody.IsSleeping)
                {
                    TargetBody.IsSleeping = false;
                    TargetBody.SleepTimer = 0f;
                }

                var ContactOutput = SolveCcdImpactImpulse(Body, TargetBody, Hit.Manifold);
                CcdContacts.Add(ContactOutput);

                // Ensure clean separation if we started touching at t = 0 so the next substep can slide/rebound.
                if (Hit.Toi <= 1e-4f && Hit.Manifold.MaxPenetration > 0f)
                {
                    Body.Position -= Hit.Manifold.Normal * (Hit.Manifold.MaxPenetration + 1e-4f) * Body.PositionMask;
                }

                var DeltaTranslation = Body.Position - OldPos;
                var DeltaRotation = Quaternion.Concatenate(Quaternion.Inverse(OldOri), Body.Orientation);
                for (var ColliderIndex = 0; ColliderIndex < CurrentColliders.Count; ColliderIndex++)
                {
                    CurrentColliders[ColliderIndex] = CurrentColliders[ColliderIndex].WithRigidDelta(
                        OldPos,
                        DeltaTranslation,
                        DeltaRotation);
                }

                RemainingTime -= AdvanceTime;
                if (Body.LinearVelocity.LengthSquared() <= 1e-10f)
                {
                    break;
                }
            }

            Body.CcdHandled = true;
        }
    }

    private static PhysicsContactOutput SolveCcdImpactImpulse(
        SolverBodyState BodyA,
        SolverBodyState BodyB,
        PhysicsManifold Manifold)
    {
        var Normal = Manifold.Normal;
        var RefAxis = MathF.Abs(Normal.X) < 0.57735f ? Vector3.UnitX : Vector3.UnitY;
        var Tangent1 = Vector3.Normalize(Vector3.Cross(Normal, RefAxis));
        var Tangent2 = Vector3.Cross(Normal, Tangent1);

        var Restitution = MathF.Max(BodyA.Restitution, BodyB.Restitution);
        var Friction = MathF.Sqrt(MathF.Max(0f, BodyA.Friction) * MathF.Max(0f, BodyB.Friction));

        var ConstraintPoints = new ContactConstraintPoint[Manifold.Points.Length];
        for (var PointIndex = 0; PointIndex < Manifold.Points.Length; PointIndex++)
        {
            var Contact = Manifold.Points[PointIndex];
            var LeverA = Contact.Position - BodyA.Position;
            var LeverB = Contact.Position - BodyB.Position;

            var VelA = BodyA.LinearVelocity + Vector3.Cross(BodyA.AngularVelocity, LeverA);
            var VelB = BodyB.LinearVelocity + Vector3.Cross(BodyB.AngularVelocity, LeverB);
            var RelVel0 = VelB - VelA;
            var Vn0 = Vector3.Dot(RelVel0, Normal);

            var RestitutionBias = -Vn0 > PhysicsSettings.RestitutionVelocityThreshold
                ? -Restitution * Vn0
                : 0f;

            var NormalMass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Normal);
            var Tangent1Mass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Tangent1);
            var Tangent2Mass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Tangent2);

            ConstraintPoints[PointIndex] = new ContactConstraintPoint(
                Contact.Position,
                Contact.Penetration,
                LeverA,
                LeverB,
                NormalMass,
                Tangent1Mass,
                Tangent2Mass,
                RestitutionBias,
                RelVel0);
        }

        var SingleList = new List<ManifoldConstraint>(1)
        {
            new ManifoldConstraint(
                Manifold,
                BodyA,
                BodyB,
                Normal,
                Tangent1,
                Tangent2,
                Friction,
                true,
                ConstraintPoints),
        };

        for (var Iteration = 0; Iteration < PhysicsSettings.SolverVelocityIterations; Iteration++)
        {
            SolveVelocityIteration(SingleList);
        }

        var TotalImpulse = 0f;
        var WeightedPosition = Vector3.Zero;
        var ArithmeticPosition = Vector3.Zero;
        var DeepestIndex = 0;
        var DeepestPenetration = -1f;

        for (var PointIndex = 0; PointIndex < ConstraintPoints.Length; PointIndex++)
        {
            var Point = ConstraintPoints[PointIndex];
            TotalImpulse += Point.AccNormal;
            WeightedPosition += Point.Position * Point.AccNormal;
            ArithmeticPosition += Point.Position;
            if (Point.Penetration > DeepestPenetration)
            {
                DeepestPenetration = Point.Penetration;
                DeepestIndex = PointIndex;
            }
        }

        var RepresentativePosition = TotalImpulse > 1e-8f
            ? WeightedPosition / TotalImpulse
            : ArithmeticPosition / MathF.Max(1, ConstraintPoints.Length);
        var RepresentativeRelVel = ConstraintPoints[DeepestIndex].PreSolveRelativeVelocity;

        var CanonicalPair = PhysicsPairKey.Create(Manifold.ColliderA.Input.ColliderId, Manifold.ColliderB.Input.ColliderId);
        var SameOrder = string.Equals(CanonicalPair.ColliderIdA, Manifold.ColliderA.Input.ColliderId, StringComparison.Ordinal);
        if (SameOrder)
        {
            return new PhysicsContactOutput(
                CanonicalPair,
                BodyA.EntityId,
                BodyB.EntityId,
                RepresentativePosition,
                Normal,
                Manifold.MaxPenetration,
                RepresentativeRelVel,
                TotalImpulse);
        }

        return new PhysicsContactOutput(
            CanonicalPair,
            BodyB.EntityId,
            BodyA.EntityId,
            RepresentativePosition,
            -Normal,
            Manifold.MaxPenetration,
            -RepresentativeRelVel,
            TotalImpulse);
    }

    private static List<PhysicsTriggerOutput> DeduplicateAndSortTriggers(List<PhysicsTriggerOutput> Triggers)
    {
        if (Triggers.Count <= 1)
        {
            return Triggers;
        }
        Triggers.Sort((Left, Right) => Left.Pair.CompareTo(Right.Pair));
        var Deduplicated = new List<PhysicsTriggerOutput>(Triggers.Count);
        for (var Index = 0; Index < Triggers.Count; Index++)
        {
            if (Deduplicated.Count == 0 || Deduplicated[Deduplicated.Count - 1].Pair != Triggers[Index].Pair)
            {
                Deduplicated.Add(Triggers[Index]);
            }
        }
        return Deduplicated;
    }

    private static void PropagateContactWake(
        List<PhysicsManifold> Manifolds,
        Dictionary<string, SolverBodyState> BodyByEntity,
        Vector3 Gravity,
        float DeltaSeconds)
    {
        var Changed = true;
        var Pass = 0;
        while (Changed && Pass < 8)
        {
            Changed = false;
            Pass++;
            for (var Index = 0; Index < Manifolds.Count; Index++)
            {
                var Manifold = Manifolds[Index];
                var BodyA = BodyByEntity[Manifold.ColliderA.Input.EntityId];
                var BodyB = BodyByEntity[Manifold.ColliderB.Input.EntityId];

                var ActiveA = IsWakeTrigger(BodyA);
                var ActiveB = IsWakeTrigger(BodyB);

                if (ActiveA && BodyB.IsDynamic && BodyB.IsSleeping)
                {
                    BodyB.IsSleeping = false;
                    BodyB.SleepTimer = 0f;
                    BodyB.ApplyForcesAndDamping(Gravity, DeltaSeconds);
                    Changed = true;
                }
                if (ActiveB && BodyA.IsDynamic && BodyA.IsSleeping)
                {
                    BodyA.IsSleeping = false;
                    BodyA.SleepTimer = 0f;
                    BodyA.ApplyForcesAndDamping(Gravity, DeltaSeconds);
                    Changed = true;
                }
            }
        }
    }

    private static bool IsWakeTrigger(SolverBodyState Body)
    {
        if (Body.IsDynamic)
        {
            return !Body.IsSleeping;
        }
        if (Body.IsKinematic)
        {
            return Body.LinearVelocity.LengthSquared() > 1e-8f ||
                Body.AngularVelocity.LengthSquared() > 1e-8f;
        }
        return false;
    }

    private static List<ManifoldConstraint> BuildManifoldConstraints(
        List<PhysicsManifold> Manifolds,
        Dictionary<string, SolverBodyState> BodyByEntity)
    {
        var Constraints = new List<ManifoldConstraint>(Manifolds.Count);

        for (var Index = 0; Index < Manifolds.Count; Index++)
        {
            var Manifold = Manifolds[Index];
            var BodyA = BodyByEntity[Manifold.ColliderA.Input.EntityId];
            var BodyB = BodyByEntity[Manifold.ColliderB.Input.EntityId];

            var Normal = Manifold.Normal;
            var RefAxis = MathF.Abs(Normal.X) < 0.57735f ? Vector3.UnitX : Vector3.UnitY;
            var Tangent1 = Vector3.Normalize(Vector3.Cross(Normal, RefAxis));
            var Tangent2 = Vector3.Cross(Normal, Tangent1);

            var Restitution = MathF.Max(BodyA.Restitution, BodyB.Restitution);
            var Friction = MathF.Sqrt(MathF.Max(0f, BodyA.Friction) * MathF.Max(0f, BodyB.Friction));
            var IsActiveForSolver = (BodyA.IsDynamic && !BodyA.IsSleeping) || (BodyB.IsDynamic && !BodyB.IsSleeping);

            var ConstraintPoints = new ContactConstraintPoint[Manifold.Points.Length];
            for (var PointIndex = 0; PointIndex < Manifold.Points.Length; PointIndex++)
            {
                var Contact = Manifold.Points[PointIndex];
                var LeverA = Contact.Position - BodyA.Position;
                var LeverB = Contact.Position - BodyB.Position;

                var VelA = BodyA.LinearVelocity + Vector3.Cross(BodyA.AngularVelocity, LeverA);
                var VelB = BodyB.LinearVelocity + Vector3.Cross(BodyB.AngularVelocity, LeverB);
                var RelVel0 = VelB - VelA;
                var Vn0 = Vector3.Dot(RelVel0, Normal);

                var RestitutionBias = -Vn0 > PhysicsSettings.RestitutionVelocityThreshold
                    ? -Restitution * Vn0
                    : 0f;

                var NormalMass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Normal);
                var Tangent1Mass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Tangent1);
                var Tangent2Mass = ComputeEffectiveMass(BodyA, BodyB, LeverA, LeverB, Tangent2);

                ConstraintPoints[PointIndex] = new ContactConstraintPoint(
                    Contact.Position,
                    Contact.Penetration,
                    LeverA,
                    LeverB,
                    NormalMass,
                    Tangent1Mass,
                    Tangent2Mass,
                    RestitutionBias,
                    RelVel0);
            }

            Constraints.Add(new ManifoldConstraint(
                Manifold,
                BodyA,
                BodyB,
                Normal,
                Tangent1,
                Tangent2,
                Friction,
                IsActiveForSolver,
                ConstraintPoints));
        }

        return Constraints;
    }

    private static float ComputeEffectiveMass(
        SolverBodyState BodyA,
        SolverBodyState BodyB,
        Vector3 LeverA,
        Vector3 LeverB,
        Vector3 Axis)
    {
        var LinearTermA = BodyA.IsDynamic && !BodyA.IsSleeping
            ? Vector3.Dot(Axis * BodyA.InvMassVec, Axis)
            : 0f;
        var LinearTermB = BodyB.IsDynamic && !BodyB.IsSleeping
            ? Vector3.Dot(Axis * BodyB.InvMassVec, Axis)
            : 0f;

        var AngularTermA = 0f;
        if (BodyA.IsDynamic && !BodyA.IsSleeping)
        {
            var CrossA = Vector3.Cross(LeverA, Axis);
            AngularTermA = Vector3.Dot(CrossA, BodyA.InvInertiaWorld.Transform(CrossA));
        }

        var AngularTermB = 0f;
        if (BodyB.IsDynamic && !BodyB.IsSleeping)
        {
            var CrossB = Vector3.Cross(LeverB, Axis);
            AngularTermB = Vector3.Dot(CrossB, BodyB.InvInertiaWorld.Transform(CrossB));
        }

        var Denominator = LinearTermA + LinearTermB + AngularTermA + AngularTermB;
        if (Denominator <= 1e-12f)
        {
            return 0f;
        }
        return 1f / Denominator;
    }

    private static void SolveVelocityIteration(List<ManifoldConstraint> Constraints)
    {
        for (var Index = 0; Index < Constraints.Count; Index++)
        {
            var Constraint = Constraints[Index];
            if (!Constraint.IsActiveForSolver)
            {
                continue;
            }

            var BodyA = Constraint.BodyA;
            var BodyB = Constraint.BodyB;
            var Normal = Constraint.Normal;
            var Tangent1 = Constraint.Tangent1;
            var Tangent2 = Constraint.Tangent2;

            for (var PointIndex = 0; PointIndex < Constraint.Points.Length; PointIndex++)
            {
                var Point = Constraint.Points[PointIndex];

                // Normal impulse.
                var VelA = BodyA.LinearVelocity + Vector3.Cross(BodyA.AngularVelocity, Point.LeverA);
                var VelB = BodyB.LinearVelocity + Vector3.Cross(BodyB.AngularVelocity, Point.LeverB);
                var Vn = Vector3.Dot(VelB - VelA, Normal);
                var DeltaJn = (Point.RestitutionBias - Vn) * Point.NormalMass;
                var NewAccNormal = MathF.Max(0f, Point.AccNormal + DeltaJn);
                var AppliedJn = NewAccNormal - Point.AccNormal;
                Point.AccNormal = NewAccNormal;

                if (AppliedJn != 0f)
                {
                    var ImpulseN = Normal * AppliedJn;
                    BodyA.ApplyImpulse(-ImpulseN, Point.LeverA);
                    BodyB.ApplyImpulse(ImpulseN, Point.LeverB);
                }

                // Isotropic 2-tangent Coulomb friction cone.
                if (Constraint.Friction > 0f && Point.AccNormal > 0f)
                {
                    VelA = BodyA.LinearVelocity + Vector3.Cross(BodyA.AngularVelocity, Point.LeverA);
                    VelB = BodyB.LinearVelocity + Vector3.Cross(BodyB.AngularVelocity, Point.LeverB);
                    var RelVel = VelB - VelA;
                    var Vt1 = Vector3.Dot(RelVel, Tangent1);
                    var Vt2 = Vector3.Dot(RelVel, Tangent2);

                    var CandidateT1 = Point.AccTangent1 - Vt1 * Point.Tangent1Mass;
                    var CandidateT2 = Point.AccTangent2 - Vt2 * Point.Tangent2Mass;
                    var MaxFriction = Constraint.Friction * Point.AccNormal;
                    var MagSq = CandidateT1 * CandidateT1 + CandidateT2 * CandidateT2;

                    if (MagSq > MaxFriction * MaxFriction && MagSq > 1e-16f)
                    {
                        var Scale = MaxFriction / MathF.Sqrt(MagSq);
                        CandidateT1 *= Scale;
                        CandidateT2 *= Scale;
                    }

                    var AppliedT1 = CandidateT1 - Point.AccTangent1;
                    var AppliedT2 = CandidateT2 - Point.AccTangent2;
                    Point.AccTangent1 = CandidateT1;
                    Point.AccTangent2 = CandidateT2;

                    if (AppliedT1 != 0f || AppliedT2 != 0f)
                    {
                        var ImpulseF = Tangent1 * AppliedT1 + Tangent2 * AppliedT2;
                        BodyA.ApplyImpulse(-ImpulseF, Point.LeverA);
                        BodyB.ApplyImpulse(ImpulseF, Point.LeverB);
                    }
                }
            }
        }
    }

    private static void ApplyPositionalCorrection(List<ManifoldConstraint> Constraints)
    {
        for (var Index = 0; Index < Constraints.Count; Index++)
        {
            var Constraint = Constraints[Index];
            if (!Constraint.IsActiveForSolver)
            {
                continue;
            }

            var Excess = MathF.Max(0f, Constraint.Manifold.MaxPenetration - PhysicsSettings.PenetrationSlop);
            if (Excess <= 0f)
            {
                continue;
            }

            var BodyA = Constraint.BodyA;
            var BodyB = Constraint.BodyB;
            var Normal = Constraint.Normal;

            var InvMassA = BodyA.IsDynamic && !BodyA.IsSleeping
                ? Vector3.Dot(Normal * BodyA.InvMassVec, Normal)
                : 0f;
            var InvMassB = BodyB.IsDynamic && !BodyB.IsSleeping
                ? Vector3.Dot(Normal * BodyB.InvMassVec, Normal)
                : 0f;
            var InvMassSum = InvMassA + InvMassB;
            if (InvMassSum <= 1e-12f)
            {
                continue;
            }

            var CorrectionMagnitude = MathF.Min(
                PhysicsSettings.MaxPositionalCorrection,
                Excess * PhysicsSettings.PositionalCorrectionFactor) / InvMassSum;
            var Correction = Normal * CorrectionMagnitude;

            if (BodyA.IsDynamic && !BodyA.IsSleeping)
            {
                BodyA.Position -= Correction * BodyA.InvMassVec;
            }
            if (BodyB.IsDynamic && !BodyB.IsSleeping)
            {
                BodyB.Position += Correction * BodyB.InvMassVec;
            }
        }
    }

    private static bool TryNormalizeQuaternion(Quaternion Value, out Quaternion Normalized)
    {
        var LengthSq = (double)Value.X * Value.X +
            (double)Value.Y * Value.Y +
            (double)Value.Z * Value.Z +
            (double)Value.W * Value.W;
        if (!double.IsFinite(LengthSq) || LengthSq <= 1e-20)
        {
            Normalized = Quaternion.Identity;
            return false;
        }
        var InvLength = 1.0 / Math.Sqrt(LengthSq);
        Normalized = new Quaternion(
            (float)(Value.X * InvLength),
            (float)(Value.Y * InvLength),
            (float)(Value.Z * InvLength),
            (float)(Value.W * InvLength));
        return true;
    }
}
