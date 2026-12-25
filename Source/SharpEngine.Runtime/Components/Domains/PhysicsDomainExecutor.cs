using System.Globalization;
using System.Numerics;
using SharpEngine.Mathematics;
using SharpEngine.Physics;

namespace SharpEngine.Components.Domains;

/// <summary>Owns runtime rigid body simulation state, fixed-step physics solving, transform writeback, and contact/trigger event delivery.</summary>
internal sealed class PhysicsDomainExecutor : RuntimeWorldDomainExecutorBase
{
    private Vector3 GravityValue = PhysicsSettings.DefaultGravity;
    private readonly PhysicsLayerMatrix LayerMatrixValue = new();
    private readonly Dictionary<string, KinematicPoseState> PreviousKinematicPoses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BodyTrackingState> PhysicsBodyTrackers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Matrix4x4> LastColliderWorldMatrices = new(StringComparer.Ordinal);
    private readonly Dictionary<PhysicsPairKey, ActiveCollisionPairState> ActiveCollisionPairs = new();
    private readonly Dictionary<PhysicsPairKey, ActiveTriggerPairState> ActiveTriggerPairs = new();
    private IReadOnlyList<PhysicsContactObservation> LastPhysicsContacts = Array.Empty<PhysicsContactObservation>();
    private IReadOnlyList<PhysicsTriggerObservation> LastPhysicsTriggers = Array.Empty<PhysicsTriggerObservation>();
    private IReadOnlyList<PhysicsDiagnostic> LastPhysicsDiagnostics = Array.Empty<PhysicsDiagnostic>();

    public override string DomainId
    {
        get
        {
            return "physics";
        }
    }

    public Vector3 Gravity
    {
        get
        {
            return GravityValue;
        }
        set
        {
            if (!IsFiniteVector(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Physics gravity must be finite.");
            }
            GravityValue = value;
        }
    }

    public PhysicsLayerMatrix LayerMatrix
    {
        get
        {
            return LayerMatrixValue;
        }
    }

    public PhysicsDomainExecutor(IRuntimeWorldDomainHost Host)
        : base(Host)
    {
    }

    public PhysicsSnapshot BuildSnapshot()
    {
        var BodyObservations = new List<PhysicsBodyObservation>();
        var AllBodies = Host.LiveEntities
            .SelectMany(Entity => Entity.MutableComponents)
            .OfType<RigidBodyComponent>()
            .Where(Body => Body.IsAlive)
            .OrderBy(Body => Body.ComponentId, StringComparer.Ordinal)
            .ToArray();
        foreach (var Body in AllBodies)
        {
            var WorldMatrix = EntityTransformMath.WorldMatrix(Body.Entity);
            var Decomposed = TransformMath.TryDecompose(WorldMatrix, out var Position, out var Orientation, out _);
            if (!Decomposed)
            {
                Position = WorldMatrix.Translation;
                Orientation = Quaternion.Identity;
            }
            var Status = Body.Status;
            var Code = Body.DiagnosticCode;
            var EffectiveBodyType = Body.BodyType;
            var Yielding = Body.IsYieldingToAuthority;
            if (!Body.EffectiveEnabled || !Body.Entity.ActiveInHierarchy)
            {
                Status = PhysicsBodyStatus.Disabled;
                Code = "PHYSICS_DISABLED";
                Yielding = false;
            }
            else
            {
                var AuthorityCode = string.Empty;
                var HasAuthorityConflict = Body.BodyType == RigidBodyType.Dynamic &&
                    TryFindConflictingAuthority(Body.Entity, out AuthorityCode);
                if (HasAuthorityConflict)
                {
                    Status = PhysicsBodyStatus.SuspendedAuthority;
                    Code = AuthorityCode;
                    EffectiveBodyType = RigidBodyType.Kinematic;
                    Yielding = true;
                }
                else if (!Decomposed && Body.BodyType == RigidBodyType.Dynamic)
                {
                    Status = PhysicsBodyStatus.InvalidTransform;
                    Code = "PHYSICS_TRANSFORM_INVALID";
                    EffectiveBodyType = RigidBodyType.Static;
                    Yielding = false;
                }
            }
            BodyObservations.Add(new PhysicsBodyObservation(
                Body.Entity.EntityId,
                Body.ComponentId,
                Body.BodyType,
                EffectiveBodyType,
                Status,
                Code,
                Position,
                Orientation,
                Body.LinearVelocity,
                Body.AngularVelocity,
                Body.Mass,
                Body.IsSleeping,
                Yielding));
        }
        return new PhysicsSnapshot(
            Host.Revision,
            GravityValue,
            Array.AsReadOnly(BodyObservations.ToArray()),
            LastPhysicsContacts,
            LastPhysicsTriggers,
            LastPhysicsDiagnostics,
            LayerMatrixValue);
    }

    public override void OnFixedPostUpdate(in RuntimeWorldDomainContext Context)
    {
        StepPhysics(Context.DeltaSeconds, Context.ActiveComponents);
    }

    public override void OnDispose()
    {
        ClearPhysicsState();
    }

    private void StepPhysics(float DeltaSeconds, SharpComponent[] ActiveComponents)
    {
        var ActiveBodies = ActiveComponents
            .OfType<RigidBodyComponent>()
            .Where(Body => Body.IsAlive && Body.EffectiveEnabled && Body.Entity.ActiveInHierarchy)
            .OrderBy(Body => Body.ComponentId, StringComparer.Ordinal)
            .ToArray();

        var ActiveColliders = Host.LiveEntities
            .Where(Entity => Entity.IsAlive && Entity.ActiveInHierarchy)
            .SelectMany(Entity => Entity.MutableComponents)
            .OfType<ColliderComponent>()
            .Where(Collider => Collider.IsAlive && Collider.EffectiveEnabled)
            .OrderBy(Collider => Collider.ComponentId, StringComparer.Ordinal)
            .ToArray();

        var ActiveBodyIds = ActiveBodies
            .Select(Body => Body.ComponentId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var StaleId in PreviousKinematicPoses.Keys.Where(Key => !ActiveBodyIds.Contains(Key)).ToArray())
        {
            PreviousKinematicPoses.Remove(StaleId);
        }
        foreach (var StaleId in PhysicsBodyTrackers.Keys.Where(Key => !ActiveBodyIds.Contains(Key)).ToArray())
        {
            PhysicsBodyTrackers.Remove(StaleId);
        }

        var StepDiagnostics = new List<PhysicsDiagnostic>();
        var DynamicBodyEntities = ActiveBodies
            .Where(Body => Body.BodyType == RigidBodyType.Dynamic)
            .Select(Body => Body.Entity.EntityId)
            .ToHashSet(StringComparer.Ordinal);

        var ColliderInputs = new List<PhysicsColliderInput>(ActiveColliders.Length);
        var CurrentColliderMatrices = new Dictionary<string, Matrix4x4>(ActiveColliders.Length, StringComparer.Ordinal);
        var CurrentSolidColliderMatrices = new Dictionary<string, Matrix4x4>(ActiveColliders.Length, StringComparer.Ordinal);
        foreach (var Collider in ActiveColliders)
        {
            var WorldMatrix = EntityTransformMath.WorldMatrix(Collider.Entity);
            CurrentColliderMatrices[Collider.ComponentId] = WorldMatrix;
            if (!Collider.IsTrigger)
            {
                CurrentSolidColliderMatrices[Collider.ComponentId] = WorldMatrix;
            }
            var Box = Collider as BoxColliderComponent;
            var Sphere = Collider as SphereColliderComponent;
            var Capsule = Collider as CapsuleColliderComponent;
            var MeshCollider = Collider as MeshColliderComponent;
            if (Box is not null)
            {
                ColliderInputs.Add(new PhysicsColliderInput(
                    Collider.Entity.EntityId,
                    Collider.ComponentId,
                    Box.TypeId,
                    WorldMatrix,
                    Box.Center,
                    Box.Size,
                    0f,
                    0f,
                    Box.Layer,
                    Box.IsTrigger,
                    Box.CollisionMask));
            }
            else if (Sphere is not null)
            {
                ColliderInputs.Add(new PhysicsColliderInput(
                    Collider.Entity.EntityId,
                    Collider.ComponentId,
                    Sphere.TypeId,
                    WorldMatrix,
                    Sphere.Center,
                    Vector3.Zero,
                    Sphere.Radius,
                    0f,
                    Sphere.Layer,
                    Sphere.IsTrigger,
                    Sphere.CollisionMask));
            }
            else if (Capsule is not null)
            {
                ColliderInputs.Add(new PhysicsColliderInput(
                    Collider.Entity.EntityId,
                    Collider.ComponentId,
                    Capsule.TypeId,
                    WorldMatrix,
                    Capsule.Center,
                    Vector3.Zero,
                    Capsule.Radius,
                    Capsule.Height,
                    Capsule.Layer,
                    Capsule.IsTrigger,
                    Capsule.CollisionMask));
            }
            else if (MeshCollider is not null)
            {
                if (DynamicBodyEntities.Contains(Collider.Entity.EntityId))
                {
                    StepDiagnostics.Add(new PhysicsDiagnostic(
                        "PHYSICS_MESH_COLLIDER_DYNAMIC_UNSUPPORTED",
                        Collider.Entity.EntityId,
                        Collider.ComponentId,
                        "MeshColliderComponent is supported only on static or kinematic entities; skipped for dynamic RigidBody."));
                    continue;
                }

                var MeshBvh = PhysicsMeshBvhCache.Resolve(Host.Assets, MeshCollider.Mesh.Id);
                if (MeshBvh is null)
                {
                    if (!string.IsNullOrWhiteSpace(MeshCollider.Mesh.Id))
                    {
                        StepDiagnostics.Add(new PhysicsDiagnostic(
                            "PHYSICS_MESH_COLLIDER_UNRESOLVED",
                            Collider.Entity.EntityId,
                            Collider.ComponentId,
                            $"MeshColliderComponent could not resolve static mesh asset '{MeshCollider.Mesh.Id}'."));
                    }
                    continue;
                }

                ColliderInputs.Add(new PhysicsColliderInput(
                    Collider.Entity.EntityId,
                    Collider.ComponentId,
                    MeshCollider.TypeId,
                    WorldMatrix,
                    MeshCollider.Center,
                    Vector3.Zero,
                    0f,
                    0f,
                    MeshCollider.Layer,
                    MeshCollider.IsTrigger,
                    MeshCollider.CollisionMask,
                    MeshBvh,
                    MeshCollider.DoubleSided));
            }
        }

        var LayerMatrixFingerprint = LayerMatrixValue.ComputeFingerprint();
        var BodyInputs = new List<PhysicsBodyInput>(ActiveBodies.Length);
        var BodyLookup = new Dictionary<string, PreparedBodyContext>(ActiveBodies.Length, StringComparer.Ordinal);

        foreach (var Body in ActiveBodies)
        {
            var WorldMatrix = EntityTransformMath.WorldMatrix(Body.Entity);
            var TransformDecomposed = TransformMath.TryDecompose(WorldMatrix, out var WorldPosition, out var WorldOrientation, out var WorldScale);
            if (!TransformDecomposed)
            {
                WorldPosition = IsFiniteVector(WorldMatrix.Translation) ? WorldMatrix.Translation : Vector3.Zero;
                WorldOrientation = Quaternion.Identity;
                WorldScale = Vector3.One;
            }
            else
            {
                WorldOrientation = QuaternionMath.Normalize(WorldOrientation);
            }

            var Yielding = false;
            var AuthorityCode = string.Empty;
            if (Body.BodyType == RigidBodyType.Dynamic)
            {
                Yielding = TryFindConflictingAuthority(Body.Entity, out AuthorityCode);
                if (Yielding)
                {
                    Host.ReportNoteOnce(AuthorityCode, Body.ComponentId, AuthorityMessageForCode(AuthorityCode));
                }
            }

            var EffectiveBodyType = Body.BodyType;
            var InitialStatus = RigidBodyComponent.DefaultStatusForBodyType(Body.BodyType);
            var InitialCode = RigidBodyComponent.DefaultCodeForBodyType(Body.BodyType);
            if (Yielding)
            {
                EffectiveBodyType = RigidBodyType.Kinematic;
                InitialStatus = PhysicsBodyStatus.SuspendedAuthority;
                InitialCode = AuthorityCode;
            }
            else if (Body.BodyType == RigidBodyType.Dynamic && !TransformDecomposed)
            {
                EffectiveBodyType = RigidBodyType.Static;
                InitialStatus = PhysicsBodyStatus.InvalidTransform;
                InitialCode = "PHYSICS_TRANSFORM_INVALID";
                StepDiagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_TRANSFORM_INVALID",
                    Body.Entity.EntityId,
                    Body.ComponentId,
                    "Dynamic RigidBody transform cannot be decomposed without shear or singularity."));
            }
            else if (Body.BodyType == RigidBodyType.Dynamic && Body.IsSleeping)
            {
                InitialStatus = PhysicsBodyStatus.Sleeping;
                InitialCode = "PHYSICS_SLEEPING";
            }

            var TrackerFound = PhysicsBodyTrackers.TryGetValue(Body.ComponentId, out var Tracker);
            if (!TrackerFound)
            {
                Tracker = new BodyTrackingState();
                PhysicsBodyTrackers[Body.ComponentId] = Tracker;
            }

            var InputLinearVelocity = Body.LinearVelocity;
            var InputAngularVelocity = Body.AngularVelocity;
            var InputPendingForce = Body.PendingForce;
            var InputPendingTorque = Body.PendingTorque;
            var InputSleeping = Body.IsSleeping;
            var InputSleepTimer = Body.SleepTimer;
            var ForceWake = Body.ConsumeForceWake();
            var ConfigFingerprint = BuildBodyConfigFingerprint(Body, GravityValue, LayerMatrixFingerprint);

            if (EffectiveBodyType == RigidBodyType.Kinematic)
            {
                InputSleeping = false;
                InputSleepTimer = 0f;
                InputPendingForce = Vector3.Zero;
                InputPendingTorque = Vector3.Zero;
                var HasPrevPose = PreviousKinematicPoses.TryGetValue(Body.ComponentId, out var PrevPose);
                if (HasPrevPose)
                {
                    var DeltaPosition = WorldPosition - PrevPose.Position;
                    if (DeltaPosition.LengthSquared() > 1e-12f && DeltaSeconds > 0f)
                    {
                        InputLinearVelocity = DeltaPosition / DeltaSeconds;
                        Body.ClearExplicitKinematicVelocity();
                    }
                    else if (!Body.HasExplicitKinematicVelocity)
                    {
                        InputLinearVelocity = Vector3.Zero;
                    }

                    var AngleDelta = QuaternionAngleRadians(PrevPose.Orientation, WorldOrientation);
                    if (AngleDelta > 1e-6f && DeltaSeconds > 0f)
                    {
                        InputAngularVelocity = DeriveAngularVelocity(PrevPose.Orientation, WorldOrientation, DeltaSeconds);
                        Body.ClearExplicitKinematicAngularVelocity();
                    }
                    else if (!Body.HasExplicitKinematicAngularVelocity)
                    {
                        InputAngularVelocity = Vector3.Zero;
                    }
                }
                else
                {
                    if (!Body.HasExplicitKinematicVelocity)
                    {
                        InputLinearVelocity = Vector3.Zero;
                    }
                    if (!Body.HasExplicitKinematicAngularVelocity)
                    {
                        InputAngularVelocity = Vector3.Zero;
                    }
                }
                PreviousKinematicPoses[Body.ComponentId] = new KinematicPoseState(WorldPosition, WorldOrientation);
            }
            else
            {
                PreviousKinematicPoses.Remove(Body.ComponentId);
            }

            if (EffectiveBodyType == RigidBodyType.Static)
            {
                InputLinearVelocity = Vector3.Zero;
                InputAngularVelocity = Vector3.Zero;
                InputPendingForce = Vector3.Zero;
                InputPendingTorque = Vector3.Zero;
                InputSleeping = false;
                InputSleepTimer = 0f;
            }
            else if (EffectiveBodyType == RigidBodyType.Dynamic)
            {
                if (Tracker!.WasYielding)
                {
                    ForceWake = true;
                    InputSleeping = false;
                    InputSleepTimer = 0f;
                    InputLinearVelocity = Vector3.Zero;
                    InputAngularVelocity = Vector3.Zero;
                }
                else if (InputSleeping)
                {
                    if (ShouldWakeSleepingBody(Tracker, WorldPosition, WorldOrientation, ConfigFingerprint, CurrentSolidColliderMatrices))
                    {
                        ForceWake = true;
                    }
                }
            }

            Body.ClearAccumulatedForces();

            var BodyInput = new PhysicsBodyInput(
                Body.Entity.EntityId,
                Body.ComponentId,
                EffectiveBodyType,
                Body.BodyType,
                InitialStatus,
                InitialCode,
                WorldPosition,
                WorldOrientation,
                InputLinearVelocity,
                InputAngularVelocity,
                InputPendingForce,
                InputPendingTorque,
                Body.Mass,
                Body.LinearDamping,
                Body.AngularDamping,
                Body.GravityScale,
                Body.UseGravity,
                Body.Restitution,
                Body.Friction,
                Body.FreezePositionX,
                Body.FreezePositionY,
                Body.FreezePositionZ,
                Body.FreezeRotationX,
                Body.FreezeRotationY,
                Body.FreezeRotationZ,
                InputSleeping,
                InputSleepTimer,
                ForceWake,
                Body.EnableCcd);

            BodyInputs.Add(BodyInput);
            BodyLookup[Body.ComponentId] = new PreparedBodyContext(
                Body,
                EffectiveBodyType,
                Yielding,
                AuthorityCode,
                TransformDecomposed,
                WorldPosition,
                WorldOrientation,
                WorldScale,
                InputSleeping,
                ConfigFingerprint,
                Tracker!);
        }

        var StepInput = new PhysicsStepInput(
            DeltaSeconds,
            GravityValue,
            BodyInputs,
            ColliderInputs,
            LayerMatrixValue.Clone());
        var StepOutput = PhysicsSolver.Step(StepInput);

        foreach (var SolverDiagnostic in StepOutput.Diagnostics)
        {
            StepDiagnostics.Add(SolverDiagnostic);
        }

        var Writebacks = new List<(PreparedBodyContext Context, PhysicsBodyOutput Output)>();
        foreach (var Output in StepOutput.Bodies)
        {
            if (Output.ComponentId is null)
            {
                continue;
            }
            var FoundContext = BodyLookup.TryGetValue(Output.ComponentId, out var Context);
            if (!FoundContext)
            {
                continue;
            }

            if (!IsFiniteVector(Output.Position) ||
                !IsFiniteQuaternion(Output.Orientation) ||
                !IsFiniteVector(Output.LinearVelocity) ||
                !IsFiniteVector(Output.AngularVelocity))
            {
                StepDiagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_NON_FINITE_STATE",
                    Context!.Body.Entity.EntityId,
                    Context.Body.ComponentId,
                    "Physics solver produced non-finite state; transform writeback skipped and velocities zeroed."));
                Context.Body.ApplyInvalidState(PhysicsBodyStatus.InvalidTransform, "PHYSICS_NON_FINITE_STATE");
                Context.Tracker.HasCommittedPose = false;
                continue;
            }

            if (Context!.EffectiveBodyType == RigidBodyType.Dynamic && Context.TransformDecomposed)
            {
                if (!Context.WasSleepingBeforeStep || !Output.IsSleeping)
                {
                    Writebacks.Add((Context, Output));
                }
                else
                {
                    Context.Body.ApplyStepOutput(
                        Output.LinearVelocity,
                        Output.AngularVelocity,
                        Output.IsSleeping,
                        Output.SleepTimer,
                        Output.Status,
                        Output.Code,
                        false);
                    Context.Tracker.LastCommittedPosition = Context.BeforeWorldPosition;
                    Context.Tracker.LastCommittedOrientation = Context.BeforeWorldOrientation;
                    Context.Tracker.LastConfigFingerprint = Context.ConfigFingerprint;
                    Context.Tracker.WasYielding = false;
                    Context.Tracker.HasCommittedPose = true;
                }
            }
            else if (Context.Yielding)
            {
                Context.Body.ApplyStepOutput(
                    Output.LinearVelocity,
                    Output.AngularVelocity,
                    false,
                    0f,
                    PhysicsBodyStatus.SuspendedAuthority,
                    Context.AuthorityCode,
                    true);
                Context.Tracker.WasYielding = true;
                Context.Tracker.HasCommittedPose = false;
            }
            else if (!Context.TransformDecomposed && Context.Body.BodyType == RigidBodyType.Dynamic)
            {
                Context.Body.ApplyInvalidState(PhysicsBodyStatus.InvalidTransform, "PHYSICS_TRANSFORM_INVALID");
                Context.Tracker.WasYielding = false;
                Context.Tracker.HasCommittedPose = false;
            }
            else
            {
                Context.Body.ApplyStepOutput(
                    Output.LinearVelocity,
                    Output.AngularVelocity,
                    false,
                    0f,
                    Output.Status,
                    Output.Code,
                    false);
                Context.Tracker.WasYielding = false;
                Context.Tracker.HasCommittedPose = false;
            }
        }

        foreach (var Entry in Writebacks
            .OrderBy(Item => RuntimeWorldDomainHierarchy.GetEntityDepth(Item.Context.Body.Entity))
            .ThenBy(Item => Item.Context.Body.ComponentId, StringComparer.Ordinal))
        {
            var Context = Entry.Context;
            var Output = Entry.Output;
            var WriteSuccess = TryWriteDynamicTransform(Context, Output, StepDiagnostics);
            if (!WriteSuccess)
            {
                Context.Body.ApplyInvalidState(PhysicsBodyStatus.InvalidTransform, "PHYSICS_TRANSFORM_INVALID");
                Context.Tracker.WasYielding = false;
                Context.Tracker.HasCommittedPose = false;
                continue;
            }

            Context.Body.ApplyStepOutput(
                Output.LinearVelocity,
                Output.AngularVelocity,
                Output.IsSleeping,
                Output.SleepTimer,
                Output.Status,
                Output.Code,
                false);

            var CommittedWorld = EntityTransformMath.WorldMatrix(Context.Body.Entity);
            var CommittedDecomposed = TransformMath.TryDecompose(CommittedWorld, out var CommittedPosition, out var CommittedOrientation, out _);
            Context.Tracker.LastCommittedPosition = CommittedDecomposed ? CommittedPosition : Output.Position;
            Context.Tracker.LastCommittedOrientation = CommittedDecomposed ? QuaternionMath.Normalize(CommittedOrientation) : QuaternionMath.Normalize(Output.Orientation);
            Context.Tracker.LastConfigFingerprint = Context.ConfigFingerprint;
            Context.Tracker.WasYielding = false;
            Context.Tracker.HasCommittedPose = true;
        }

        LastColliderWorldMatrices.Clear();
        foreach (var Collider in ActiveColliders)
        {
            if (Collider.Entity.IsAlive && Collider.Entity.ActiveInHierarchy)
            {
                LastColliderWorldMatrices[Collider.ComponentId] = EntityTransformMath.WorldMatrix(Collider.Entity);
            }
        }

        var ContactPartnersByEntity = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var Contact in StepOutput.Contacts)
        {
            AddContactPartner(ContactPartnersByEntity, Contact.EntityIdA, Contact.Pair.ColliderIdB);
            AddContactPartner(ContactPartnersByEntity, Contact.EntityIdB, Contact.Pair.ColliderIdA);
        }
        foreach (var Body in ActiveBodies)
        {
            var FoundTracker = PhysicsBodyTrackers.TryGetValue(Body.ComponentId, out var Tracker);
            if (!FoundTracker)
            {
                continue;
            }
            Tracker!.LastContactPartnerColliders.Clear();
            var HasPartners = ContactPartnersByEntity.TryGetValue(Body.Entity.EntityId, out var Partners);
            if (HasPartners)
            {
                foreach (var PartnerColliderId in Partners!)
                {
                    Tracker.LastContactPartnerColliders.Add(PartnerColliderId);
                }
            }
        }

        var ContactObservations = StepOutput.Contacts
            .OrderBy(Contact => Contact.Pair)
            .Select(Contact => new PhysicsContactObservation(
                Contact.EntityIdA,
                Contact.Pair.ColliderIdA,
                Contact.EntityIdB,
                Contact.Pair.ColliderIdB,
                Contact.Point,
                Contact.Normal,
                Contact.PenetrationDepth,
                Contact.RelativeVelocityAtoB,
                Contact.NormalImpulse))
            .ToArray();
        var TriggerObservations = StepOutput.Triggers
            .OrderBy(Trigger => Trigger.Pair)
            .Select(Trigger => new PhysicsTriggerObservation(
                Trigger.EntityIdA,
                Trigger.Pair.ColliderIdA,
                Trigger.EntityIdB,
                Trigger.Pair.ColliderIdB,
                Trigger.IsTriggerA,
                Trigger.IsTriggerB))
            .ToArray();
        LastPhysicsContacts = Array.AsReadOnly(ContactObservations);
        LastPhysicsTriggers = Array.AsReadOnly(TriggerObservations);
        LastPhysicsDiagnostics = Array.AsReadOnly(StepDiagnostics.ToArray());

        DispatchPhysicsContactAndTriggerEvents(StepOutput.Contacts, StepOutput.Triggers);
    }

    private void DispatchPhysicsContactAndTriggerEvents(
        IReadOnlyList<PhysicsContactOutput> Contacts,
        IReadOnlyList<PhysicsTriggerOutput> Triggers)
    {
        var CurrentCollisions = new Dictionary<PhysicsPairKey, ActiveCollisionPairState>();
        foreach (var Contact in Contacts)
        {
            var Exists = CurrentCollisions.TryGetValue(Contact.Pair, out var Existing);
            if (!Exists)
            {
                CurrentCollisions[Contact.Pair] = new ActiveCollisionPairState(
                    Contact.Pair,
                    Contact.EntityIdA,
                    Contact.EntityIdB,
                    Contact.Point,
                    Contact.Normal,
                    Contact.PenetrationDepth,
                    Contact.RelativeVelocityAtoB,
                    Contact.NormalImpulse);
            }
            else
            {
                var PickNew = Contact.PenetrationDepth > Existing!.PenetrationDepth;
                CurrentCollisions[Contact.Pair] = new ActiveCollisionPairState(
                    Contact.Pair,
                    Contact.EntityIdA,
                    Contact.EntityIdB,
                    PickNew ? Contact.Point : Existing.ContactPoint,
                    PickNew ? Contact.Normal : Existing.Normal,
                    MathF.Max(Existing.PenetrationDepth, Contact.PenetrationDepth),
                    PickNew ? Contact.RelativeVelocityAtoB : Existing.RelativeVelocityAtoB,
                    Existing.NormalImpulse + Contact.NormalImpulse);
            }
        }

        var CurrentTriggers = new Dictionary<PhysicsPairKey, ActiveTriggerPairState>();
        foreach (var Trigger in Triggers)
        {
            CurrentTriggers[Trigger.Pair] = new ActiveTriggerPairState(
                Trigger.Pair,
                Trigger.EntityIdA,
                Trigger.EntityIdB,
                Trigger.IsTriggerA,
                Trigger.IsTriggerB);
        }

        var CollisionEnters = new List<ActiveCollisionPairState>();
        var CollisionStays = new List<ActiveCollisionPairState>();
        var CollisionExits = new List<ActiveCollisionPairState>();
        foreach (var Pair in CurrentCollisions.Keys.OrderBy(Key => Key))
        {
            if (ActiveCollisionPairs.ContainsKey(Pair))
            {
                CollisionStays.Add(CurrentCollisions[Pair]);
            }
            else
            {
                CollisionEnters.Add(CurrentCollisions[Pair]);
            }
        }
        foreach (var Pair in ActiveCollisionPairs.Keys.OrderBy(Key => Key))
        {
            if (!CurrentCollisions.ContainsKey(Pair))
            {
                var Previous = ActiveCollisionPairs[Pair];
                CollisionExits.Add(new ActiveCollisionPairState(
                    Previous.Pair,
                    Previous.EntityIdA,
                    Previous.EntityIdB,
                    Previous.ContactPoint,
                    Previous.Normal,
                    0f,
                    Vector3.Zero,
                    0f));
            }
        }

        var TriggerEnters = new List<ActiveTriggerPairState>();
        var TriggerStays = new List<ActiveTriggerPairState>();
        var TriggerExits = new List<ActiveTriggerPairState>();
        foreach (var Pair in CurrentTriggers.Keys.OrderBy(Key => Key))
        {
            if (ActiveTriggerPairs.ContainsKey(Pair))
            {
                TriggerStays.Add(CurrentTriggers[Pair]);
            }
            else
            {
                TriggerEnters.Add(CurrentTriggers[Pair]);
            }
        }
        foreach (var Pair in ActiveTriggerPairs.Keys.OrderBy(Key => Key))
        {
            if (!CurrentTriggers.ContainsKey(Pair))
            {
                TriggerExits.Add(ActiveTriggerPairs[Pair]);
            }
        }

        ActiveCollisionPairs.Clear();
        foreach (var Entry in CurrentCollisions)
        {
            ActiveCollisionPairs[Entry.Key] = Entry.Value;
        }
        ActiveTriggerPairs.Clear();
        foreach (var Entry in CurrentTriggers)
        {
            ActiveTriggerPairs[Entry.Key] = Entry.Value;
        }

        if (CollisionEnters.Count == 0 &&
            CollisionStays.Count == 0 &&
            CollisionExits.Count == 0 &&
            TriggerEnters.Count == 0 &&
            TriggerStays.Count == 0 &&
            TriggerExits.Count == 0)
        {
            return;
        }

        Host.RunInPhase(() =>
        {
            DeliverCollisionStage("CollisionEnter", CollisionEnters);
            DeliverCollisionStage("CollisionStay", CollisionStays);
            DeliverCollisionStage("CollisionExit", CollisionExits);
            DeliverTriggerStage("TriggerEnter", TriggerEnters);
            DeliverTriggerStage("TriggerStay", TriggerStays);
            DeliverTriggerStage("TriggerExit", TriggerExits);
        });
    }

    private void DeliverCollisionStage(string Stage, List<ActiveCollisionPairState> Pairs)
    {
        foreach (var PairState in Pairs)
        {
            // Canonical manifold Normal points A -> B, RelativeVelocityAtoB is VelB - VelA.
            // Delivered Normal points Other -> Self, RelativeVelocity is SelfVelocity - OtherVelocity.
            var EventForA = new CollisionEvent(
                PairState.EntityIdA,
                PairState.Pair.ColliderIdA,
                PairState.EntityIdB,
                PairState.Pair.ColliderIdB,
                PairState.ContactPoint,
                -PairState.Normal,
                PairState.PenetrationDepth,
                -PairState.RelativeVelocityAtoB,
                PairState.NormalImpulse);
            DeliverCollisionToEntity(PairState.EntityIdA, Stage, EventForA);

            var EventForB = new CollisionEvent(
                PairState.EntityIdB,
                PairState.Pair.ColliderIdB,
                PairState.EntityIdA,
                PairState.Pair.ColliderIdA,
                PairState.ContactPoint,
                PairState.Normal,
                PairState.PenetrationDepth,
                PairState.RelativeVelocityAtoB,
                PairState.NormalImpulse);
            DeliverCollisionToEntity(PairState.EntityIdB, Stage, EventForB);
        }
    }

    private void DeliverCollisionToEntity(string EntityId, string Stage, CollisionEvent Event)
    {
        var Target = Host.FindEntity(EntityId);
        if (Target is null || !Target.IsAlive || !Target.ActiveInHierarchy)
        {
            return;
        }
        var Components = Target.MutableComponents
            .Where(Component => Component.Started && Component.IsAlive && Component.EffectiveEnabled)
            .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal)
            .ToArray();
        foreach (var Component in Components)
        {
            if (!Component.IsAlive || !Component.EffectiveEnabled || !Target.IsAlive || !Target.ActiveInHierarchy)
            {
                continue;
            }
            try
            {
                Component.InvokeCollision(Stage, Event);
            }
            catch (Exception Error)
            {
                Host.ReportDiagnostic("PHYSICS_CALLBACK_EXCEPTION", Component.ComponentId, Stage, Error);
            }
        }
    }

    private void DeliverTriggerStage(string Stage, List<ActiveTriggerPairState> Pairs)
    {
        foreach (var PairState in Pairs)
        {
            var EventForA = new TriggerEvent(
                PairState.EntityIdA,
                PairState.Pair.ColliderIdA,
                PairState.EntityIdB,
                PairState.Pair.ColliderIdB,
                PairState.IsTriggerA,
                PairState.IsTriggerB);
            DeliverTriggerToEntity(PairState.EntityIdA, Stage, EventForA);

            var EventForB = new TriggerEvent(
                PairState.EntityIdB,
                PairState.Pair.ColliderIdB,
                PairState.EntityIdA,
                PairState.Pair.ColliderIdA,
                PairState.IsTriggerB,
                PairState.IsTriggerA);
            DeliverTriggerToEntity(PairState.EntityIdB, Stage, EventForB);
        }
    }

    private void DeliverTriggerToEntity(string EntityId, string Stage, TriggerEvent Event)
    {
        var Target = Host.FindEntity(EntityId);
        if (Target is null || !Target.IsAlive || !Target.ActiveInHierarchy)
        {
            return;
        }
        var Components = Target.MutableComponents
            .Where(Component => Component.Started && Component.IsAlive && Component.EffectiveEnabled)
            .OrderBy(Component => Component.ComponentId, StringComparer.Ordinal)
            .ToArray();
        foreach (var Component in Components)
        {
            if (!Component.IsAlive || !Component.EffectiveEnabled || !Target.IsAlive || !Target.ActiveInHierarchy)
            {
                continue;
            }
            try
            {
                Component.InvokeTrigger(Stage, Event);
            }
            catch (Exception Error)
            {
                Host.ReportDiagnostic("PHYSICS_CALLBACK_EXCEPTION", Component.ComponentId, Stage, Error);
            }
        }
    }

    private static bool TryWriteDynamicTransform(
        PreparedBodyContext Context,
        PhysicsBodyOutput Output,
        List<PhysicsDiagnostic> Diagnostics)
    {
        var Entity = Context.Body.Entity;
        var Transform = Entity.GetComponent<TransformComponent>();
        if (Transform is null)
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_TRANSFORM_INVALID",
                Entity.EntityId,
                Context.Body.ComponentId,
                "RigidBody entity is missing TransformComponent."));
            return false;
        }

        var AllRotationFrozen = Context.Body.FreezeRotationX &&
            Context.Body.FreezeRotationY &&
            Context.Body.FreezeRotationZ;
        var TargetOrientation = QuaternionMath.Normalize(Output.Orientation);
        var WriteRotation = !AllRotationFrozen &&
            Output.OrientationChanged &&
            QuaternionAngleRadians(Context.BeforeWorldOrientation, TargetOrientation) > 1e-6f;

        if (Entity.Parent is null)
        {
            Transform.Position = Output.Position;
            if (WriteRotation)
            {
                var Euler = QuaternionMath.ToEuler(TargetOrientation);
                if (!IsFiniteVector(Euler))
                {
                    Diagnostics.Add(new PhysicsDiagnostic(
                        "PHYSICS_NON_FINITE_STATE",
                        Entity.EntityId,
                        Context.Body.ComponentId,
                        "Computed Euler rotation is non-finite."));
                    return false;
                }
                Transform.Rotation = Euler;
            }
            return true;
        }

        var ParentWorld = EntityTransformMath.WorldMatrix(Entity.Parent);
        var ParentInvertible = TransformMath.TryInverse(ParentWorld, out var ParentInverse);
        if (!ParentInvertible)
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_TRANSFORM_INVALID",
                Entity.EntityId,
                Context.Body.ComponentId,
                "Parent transform is singular and cannot receive physics writeback."));
            return false;
        }

        var ParentDecomposed = TransformMath.TryDecompose(ParentWorld, out _, out _, out _);
        if (!ParentDecomposed)
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_TRANSFORM_INVALID",
                Entity.EntityId,
                Context.Body.ComponentId,
                "Parent transform contains shear and cannot receive physics writeback."));
            return false;
        }

        if (!WriteRotation)
        {
            var LocalPosition = Vector3.Transform(Output.Position, ParentInverse);
            if (!IsFiniteVector(LocalPosition))
            {
                Diagnostics.Add(new PhysicsDiagnostic(
                    "PHYSICS_NON_FINITE_STATE",
                    Entity.EntityId,
                    Context.Body.ComponentId,
                    "Computed local position is non-finite."));
                return false;
            }
            Transform.Position = LocalPosition;
            return true;
        }

        var DesiredWorld = TransformMath.Trs(Output.Position, TargetOrientation, Context.BeforeWorldScale);
        var LocalMatrix = DesiredWorld * ParentInverse;
        var LocalRepresentable = TransformMath.TryDecompose(LocalMatrix, out var DecomposedPosition, out var DecomposedRotation, out _);
        if (!LocalRepresentable || !IsFiniteVector(DecomposedPosition) || !IsFiniteQuaternion(DecomposedRotation))
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_TRANSFORM_INVALID",
                Entity.EntityId,
                Context.Body.ComponentId,
                "Physics orientation writeback under non-uniform parent scale produces shear and was skipped."));
            return false;
        }

        var LocalEuler = QuaternionMath.ToEuler(DecomposedRotation);
        if (!IsFiniteVector(LocalEuler))
        {
            Diagnostics.Add(new PhysicsDiagnostic(
                "PHYSICS_NON_FINITE_STATE",
                Entity.EntityId,
                Context.Body.ComponentId,
                "Computed local Euler rotation is non-finite."));
            return false;
        }
        Transform.Position = DecomposedPosition;
        Transform.Rotation = LocalEuler;
        return true;
    }

    private void ClearPhysicsState()
    {
        PreviousKinematicPoses.Clear();
        PhysicsBodyTrackers.Clear();
        LastColliderWorldMatrices.Clear();
        ActiveCollisionPairs.Clear();
        ActiveTriggerPairs.Clear();
        LastPhysicsContacts = Array.Empty<PhysicsContactObservation>();
        LastPhysicsTriggers = Array.Empty<PhysicsTriggerObservation>();
        LastPhysicsDiagnostics = Array.Empty<PhysicsDiagnostic>();
    }

    private static bool TryFindConflictingAuthority(SharpEntity Entity, out string Code)
    {
        var HasNavAgent = false;
        var HasMovement = false;
        foreach (var Component in Entity.MutableComponents)
        {
            if (!Component.IsAlive || !Component.EffectiveEnabled)
            {
                continue;
            }
            if (Component is IMovementAuthority)
            {
                Code = "PHYSICS_MOVEMENT_AUTHORITY";
                return true;
            }
            if (Component is NavAgentComponent)
            {
                HasNavAgent = true;
            }
            else if (Component is MovementComponent)
            {
                HasMovement = true;
            }
        }
        if (HasNavAgent)
        {
            Code = "PHYSICS_NAV_AGENT_AUTHORITY";
            return true;
        }
        if (HasMovement)
        {
            Code = "PHYSICS_MOVEMENT_COMPONENT_AUTHORITY";
            return true;
        }
        Code = string.Empty;
        return false;
    }

    private static string AuthorityMessageForCode(string Code)
    {
        return Code switch
        {
            "PHYSICS_MOVEMENT_AUTHORITY" => "Dynamic RigidBody yields Transform writes while an IMovementAuthority is enabled on this entity.",
            "PHYSICS_NAV_AGENT_AUTHORITY" => "Dynamic RigidBody yields Transform writes while a NavAgentComponent is enabled on this entity.",
            "PHYSICS_MOVEMENT_COMPONENT_AUTHORITY" => "Dynamic RigidBody yields Transform writes while a MovementComponent is enabled on this entity.",
            _ => "Dynamic RigidBody yields Transform writes to a coexisting movement authority.",
        };
    }

    private bool ShouldWakeSleepingBody(
        BodyTrackingState Tracker,
        Vector3 WorldPosition,
        Quaternion WorldOrientation,
        string ConfigFingerprint,
        Dictionary<string, Matrix4x4> CurrentSolidColliderMatrices)
    {
        if (!Tracker.HasCommittedPose)
        {
            return true;
        }
        if (Vector3.Distance(WorldPosition, Tracker.LastCommittedPosition) > 1e-4f)
        {
            return true;
        }
        if (QuaternionAngleRadians(WorldOrientation, Tracker.LastCommittedOrientation) > 1e-4f)
        {
            return true;
        }
        if (!string.Equals(Tracker.LastConfigFingerprint, ConfigFingerprint, StringComparison.Ordinal))
        {
            return true;
        }
        foreach (var PartnerColliderId in Tracker.LastContactPartnerColliders)
        {
            var StillActive = CurrentSolidColliderMatrices.TryGetValue(PartnerColliderId, out var CurrentMatrix);
            if (!StillActive)
            {
                return true;
            }
            var HadPreviousMatrix = LastColliderWorldMatrices.TryGetValue(PartnerColliderId, out var PreviousMatrix);
            if (!HadPreviousMatrix || MatrixDiffers(PreviousMatrix, CurrentMatrix))
            {
                return true;
            }
        }
        return false;
    }

    private static string BuildBodyConfigFingerprint(RigidBodyComponent Body, Vector3 Gravity, string LayerMatrixFingerprint)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Body.BodyType}|{Body.Mass:R}|{Body.LinearDamping:R}|{Body.AngularDamping:R}|{Body.GravityScale:R}|{Body.UseGravity}|{Body.Restitution:R}|{Body.Friction:R}|{Body.FreezePositionX}|{Body.FreezePositionY}|{Body.FreezePositionZ}|{Body.FreezeRotationX}|{Body.FreezeRotationY}|{Body.FreezeRotationZ}|{Body.EnableCcd}|{Gravity.X:R}|{Gravity.Y:R}|{Gravity.Z:R}|{LayerMatrixFingerprint}");
    }

    private static void AddContactPartner(Dictionary<string, HashSet<string>> Map, string EntityId, string PartnerColliderId)
    {
        var Found = Map.TryGetValue(EntityId, out var Set);
        if (!Found)
        {
            Set = new HashSet<string>(StringComparer.Ordinal);
            Map[EntityId] = Set;
        }
        Set!.Add(PartnerColliderId);
    }

    private static bool MatrixDiffers(Matrix4x4 First, Matrix4x4 Second)
    {
        const float Tolerance = 1e-4f;
        return MathF.Abs(First.M11 - Second.M11) > Tolerance ||
            MathF.Abs(First.M12 - Second.M12) > Tolerance ||
            MathF.Abs(First.M13 - Second.M13) > Tolerance ||
            MathF.Abs(First.M21 - Second.M21) > Tolerance ||
            MathF.Abs(First.M22 - Second.M22) > Tolerance ||
            MathF.Abs(First.M23 - Second.M23) > Tolerance ||
            MathF.Abs(First.M31 - Second.M31) > Tolerance ||
            MathF.Abs(First.M32 - Second.M32) > Tolerance ||
            MathF.Abs(First.M33 - Second.M33) > Tolerance ||
            MathF.Abs(First.M41 - Second.M41) > Tolerance ||
            MathF.Abs(First.M42 - Second.M42) > Tolerance ||
            MathF.Abs(First.M43 - Second.M43) > Tolerance;
    }

    private static float QuaternionAngleRadians(Quaternion First, Quaternion Second)
    {
        var Dot = MathF.Abs(First.X * Second.X + First.Y * Second.Y + First.Z * Second.Z + First.W * Second.W);
        var Clamped = Math.Clamp(Dot, 0f, 1f);
        return 2f * MathF.Acos(Clamped);
    }

    private static Vector3 DeriveAngularVelocity(Quaternion Previous, Quaternion Current, float DeltaSeconds)
    {
        var Delta = Quaternion.Concatenate(Quaternion.Inverse(Previous), Current);
        if (Delta.W < 0f)
        {
            Delta = new Quaternion(-Delta.X, -Delta.Y, -Delta.Z, -Delta.W);
        }
        var VectorPart = new Vector3(Delta.X, Delta.Y, Delta.Z);
        var SinHalfAngle = VectorPart.Length();
        if (SinHalfAngle <= 1e-6f || DeltaSeconds <= 0f)
        {
            return Vector3.Zero;
        }
        var HalfAngle = MathF.Atan2(SinHalfAngle, Delta.W);
        var Axis = VectorPart / SinHalfAngle;
        return Axis * (2f * HalfAngle / DeltaSeconds);
    }

    private static bool IsFiniteVector(Vector3 Value)
    {
        return float.IsFinite(Value.X) && float.IsFinite(Value.Y) && float.IsFinite(Value.Z);
    }

    private static bool IsFiniteQuaternion(Quaternion Value)
    {
        return float.IsFinite(Value.X) && float.IsFinite(Value.Y) && float.IsFinite(Value.Z) && float.IsFinite(Value.W);
    }

    private readonly record struct KinematicPoseState(Vector3 Position, Quaternion Orientation);

    private sealed class BodyTrackingState
    {
        internal Vector3 LastCommittedPosition;
        internal Quaternion LastCommittedOrientation = Quaternion.Identity;
        internal string LastConfigFingerprint = string.Empty;
        internal bool WasYielding;
        internal bool HasCommittedPose;
        internal HashSet<string> LastContactPartnerColliders = new(StringComparer.Ordinal);
    }

    private sealed record PreparedBodyContext(
        RigidBodyComponent Body,
        RigidBodyType EffectiveBodyType,
        bool Yielding,
        string AuthorityCode,
        bool TransformDecomposed,
        Vector3 BeforeWorldPosition,
        Quaternion BeforeWorldOrientation,
        Vector3 BeforeWorldScale,
        bool WasSleepingBeforeStep,
        string ConfigFingerprint,
        BodyTrackingState Tracker);

    private sealed record ActiveCollisionPairState(
        PhysicsPairKey Pair,
        string EntityIdA,
        string EntityIdB,
        Vector3 ContactPoint,
        Vector3 Normal,
        float PenetrationDepth,
        Vector3 RelativeVelocityAtoB,
        float NormalImpulse);

    private sealed record ActiveTriggerPairState(
        PhysicsPairKey Pair,
        string EntityIdA,
        string EntityIdB,
        bool IsTriggerA,
        bool IsTriggerB);
}
