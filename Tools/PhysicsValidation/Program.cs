using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.Physics;
using SharpEngine.UI;
using SharpEngine.World;

var Count = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new Exception("FAILED: " + Message);
    }
    Console.WriteLine("PASS " + Message);
    Count++;
}

void Reject(Action Action, string Message, string? ExpectedCode = null)
{
    try
    {
        Action();
    }
    catch (Exception Error)
    {
        if (ExpectedCode is not null)
        {
            var Matched = Error is ComponentValidationException Validation && Validation.Code == ExpectedCode;
            Check(Matched, Message + " (code=" + ExpectedCode + ")");
        }
        else
        {
            Check(true, Message);
        }
        return;
    }
    throw new Exception("Expected rejection: " + Message);
}

bool Near(float First, float Second, float Tolerance = 0.001f)
{
    return MathF.Abs(First - Second) <= Tolerance;
}

bool IsFiniteVec(Vector3 Value)
{
    return float.IsFinite(Value.X) && float.IsFinite(Value.Y) && float.IsFinite(Value.Z);
}

var Registry = ComponentRegistry.CreateBuiltin();
Registry.RegisterAssembly(typeof(PhysicsEventProbe).Assembly, "physics-validation", "1");
Registry.ValidateRegistrations();

// =========================================================================
// 1. Serialization, JSON Schema, Validation, Authoring, Cook, Prefab, Play Isolation
// =========================================================================
var RigidBodyDescriptor = Registry.Find("engine.rigid-body");
Check(RigidBodyDescriptor is not null &&
    RigidBodyDescriptor.SchemaVersion == 2 &&
    RigidBodyDescriptor.Single &&
    RigidBodyDescriptor.MenuPath == "Physics/Rigid Body" &&
    RigidBodyDescriptor.Requires.Contains(typeof(TransformComponent)),
    "engine.rigid-body v2 registers with expected metadata and Transform requirement");

var DefaultState = RigidBodyDescriptor!.CreateDefaultState(Registry);
Check(DefaultState.Count == 15 &&
    DefaultState["BodyType"]!.GetValue<string>() == "Dynamic" &&
    Near(DefaultState["Mass"]!.GetValue<float>(), 1.0f) &&
    Near(DefaultState["LinearDamping"]!.GetValue<float>(), 0.05f) &&
    Near(DefaultState["AngularDamping"]!.GetValue<float>(), 0.05f) &&
    Near(DefaultState["GravityScale"]!.GetValue<float>(), 1.0f) &&
    DefaultState["UseGravity"]!.GetValue<bool>() &&
    Near(DefaultState["Restitution"]!.GetValue<float>(), 0.0f) &&
    Near(DefaultState["Friction"]!.GetValue<float>(), 0.5f) &&
    !DefaultState["FreezePositionX"]!.GetValue<bool>() &&
    !DefaultState["FreezePositionY"]!.GetValue<bool>() &&
    !DefaultState["FreezePositionZ"]!.GetValue<bool>() &&
    !DefaultState["FreezeRotationX"]!.GetValue<bool>() &&
    !DefaultState["FreezeRotationY"]!.GetValue<bool>() &&
    !DefaultState["FreezeRotationZ"]!.GetValue<bool>() &&
    !DefaultState["EnableCcd"]!.GetValue<bool>(),
    "engine.rigid-body explicit defaults match v2 contract");

var RigidBodySchema = RigidBodyDescriptor.Schema(Registry);
var SchemaProps = RigidBodySchema["properties"]!.AsObject();
var ExpectedBodyTypes = new[]
{
    "Dynamic",
    "Kinematic",
    "Static",
};
Check(RigidBodySchema["$schema"]!.GetValue<string>().Contains("2020-12") &&
    SchemaProps.Count == 15 &&
    SchemaProps["BodyType"]!["enum"]!.AsArray().Select(Node => Node!.GetValue<string>()).SequenceEqual(ExpectedBodyTypes) &&
    Near((float)SchemaProps["Mass"]!["minimum"]!.GetValue<double>(), 0.001f),
    "engine.rigid-body publishes complete JSON Schema discovery");

var DefaultScene = new SceneData
{
    Name = "RigidBodyDefaults",
};
var DefaultEntity = DefaultScene.CreateEntity(Registry, "Body");
var DefaultRbRecord = DefaultScene.AddComponent(Registry, DefaultEntity.EntityId, "engine.rigid-body").Last();
DefaultScene.Validate(Registry, cook: true);
var DefaultJson = DefaultScene.Serialize();
Check(SceneData.Parse(DefaultJson, Registry).Serialize() == DefaultJson,
    "engine.rigid-body default deterministic JSON v3 round-trip");

var NonDefaultScene = new SceneData
{
    Name = "RigidBodyNonDefaults",
};
var NonDefaultEntity = NonDefaultScene.CreateEntity(Registry, "CustomBody");
var NonDefaultRbRecord = NonDefaultScene.AddComponent(Registry, NonDefaultEntity.EntityId, "engine.rigid-body", new JsonObject
{
    ["BodyType"] = "Kinematic",
    ["Mass"] = 4.5f,
    ["LinearDamping"] = 0.25f,
    ["AngularDamping"] = 0.4f,
    ["GravityScale"] = 0.5f,
    ["UseGravity"] = false,
    ["Restitution"] = 0.75f,
    ["Friction"] = 1.25f,
    ["FreezePositionX"] = true,
    ["FreezePositionY"] = false,
    ["FreezePositionZ"] = true,
    ["FreezeRotationX"] = false,
    ["FreezeRotationY"] = true,
    ["FreezeRotationZ"] = false,
    ["EnableCcd"] = true,
}).Last();
NonDefaultScene.Validate(Registry, cook: true);
var NonDefaultJson = NonDefaultScene.Serialize();
Check(SceneData.Parse(NonDefaultJson, Registry).Serialize() == NonDefaultJson,
    "engine.rigid-body non-default deterministic JSON v3 round-trip and Cook prevalidation");

using (var Reconstructed = new RuntimeWorld(NonDefaultScene, Registry))
{
    var LiveRb = (RigidBodyComponent)Reconstructed.FindComponent(NonDefaultRbRecord.ComponentId)!;
    Check(LiveRb.BodyType == RigidBodyType.Kinematic &&
        Near(LiveRb.Mass, 4.5f) &&
        Near(LiveRb.LinearDamping, 0.25f) &&
        Near(LiveRb.AngularDamping, 0.4f) &&
        Near(LiveRb.GravityScale, 0.5f) &&
        !LiveRb.UseGravity &&
        Near(LiveRb.Restitution, 0.75f) &&
        Near(LiveRb.Friction, 1.25f) &&
        LiveRb.FreezePositionX && !LiveRb.FreezePositionY && LiveRb.FreezePositionZ &&
        !LiveRb.FreezeRotationX && LiveRb.FreezeRotationY && !LiveRb.FreezeRotationZ &&
        LiveRb.EnableCcd,
        "non-default RigidBodyComponent reconstructs accurately in RuntimeWorld");
    Check(Reconstructed.Snapshot().Serialize() == NonDefaultJson,
        "RuntimeWorld snapshot matches authoritative non-default scene without leaking transient state");
}

// Schema v0 and v3 rejection, plus v1 -> v2 migration
var V0Scene = DefaultScene.Clone();
V0Scene.Entities.Single().Components.Single(C => C.TypeId == "engine.rigid-body").SchemaVersion = 0;
Reject(() => V0Scene.Validate(Registry), "engine.rigid-body rejects schema v0");
var V3Scene = DefaultScene.Clone();
V3Scene.Entities.Single().Components.Single(C => C.TypeId == "engine.rigid-body").SchemaVersion = 3;
Reject(() => V3Scene.Validate(Registry), "engine.rigid-body rejects schema v3");
var LegacyRbJson = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"rb-v1\",\"name\":\"RbV1\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"b1\",\"name\":\"B1\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"t1\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"rb1\",\"typeId\":\"engine.rigid-body\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"BodyType\":\"Dynamic\",\"Mass\":2.5,\"LinearDamping\":0.05,\"AngularDamping\":0.05,\"GravityScale\":1,\"UseGravity\":true,\"Restitution\":0.4,\"Friction\":0.5,\"FreezePositionX\":false,\"FreezePositionY\":false,\"FreezePositionZ\":false,\"FreezeRotationX\":false,\"FreezeRotationY\":false,\"FreezeRotationZ\":false}}]}]}";
var MigratedRbScene = SceneData.Parse(LegacyRbJson, Registry);
var MigratedRbRec = MigratedRbScene.Entities.Single().Components.Single(C => C.TypeId == "engine.rigid-body");
Check(MigratedRbRec.SchemaVersion == 2 &&
    Near(MigratedRbRec.State["Mass"]!.GetValue<float>(), 2.5f) &&
    !MigratedRbRec.State["EnableCcd"]!.GetValue<bool>(),
    "engine.rigid-body v1 migrates cleanly to v2 with EnableCcd=false");

// Range and enum validation
void RejectField(string FieldName, JsonNode Value, string? Code = null)
{
    var State = RigidBodyDescriptor.CreateDefaultState(Registry);
    State[FieldName] = Value;
    Reject(() => Registry.ValidateState(RigidBodyDescriptor, State), "rejects invalid " + FieldName, Code);
}

RejectField("Mass", JsonValue.Create(0f)!, "FIELD_RANGE");
RejectField("Mass", JsonValue.Create(-5f)!, "FIELD_RANGE");
RejectField("LinearDamping", JsonValue.Create(-0.1f)!, "FIELD_RANGE");
RejectField("AngularDamping", JsonValue.Create(-0.1f)!, "FIELD_RANGE");
RejectField("Restitution", JsonValue.Create(1.5f)!, "FIELD_RANGE");
RejectField("Friction", JsonValue.Create(-0.2f)!, "FIELD_RANGE");
RejectField("GravityScale", JsonValue.Create(15f)!, "FIELD_RANGE");
RejectField("BodyType", JsonValue.Create("InvalidType")!);

// Direct static Validate semantic diagnostics
void CheckValidateDiagnostic(string FieldName, JsonNode Value, string ExpectedCode)
{
    var StateJson = RigidBodyDescriptor.CreateDefaultState(Registry);
    StateJson[FieldName] = Value;
    var State = new RigidBodyComponent.GeneratedState(StateJson, Registry);
    var Sink = new ComponentDiagnosticSink();
    RigidBodyComponent.Validate(in State, Sink);
    Check(Sink.Items.Any(Item => Item.Code == ExpectedCode), "Validate emits " + ExpectedCode);
}

CheckValidateDiagnostic("Mass", JsonValue.Create(0f)!, "PHYSICS_MASS_INVALID");
CheckValidateDiagnostic("Mass", JsonValue.Create(-2f)!, "PHYSICS_MASS_INVALID");
CheckValidateDiagnostic("LinearDamping", JsonValue.Create(-1f)!, "PHYSICS_DAMPING_INVALID");
CheckValidateDiagnostic("AngularDamping", JsonValue.Create(-0.5f)!, "PHYSICS_DAMPING_INVALID");
CheckValidateDiagnostic("Restitution", JsonValue.Create(1.1f)!, "PHYSICS_RESTITUTION_INVALID");
CheckValidateDiagnostic("Friction", JsonValue.Create(-0.5f)!, "PHYSICS_FRICTION_INVALID");
RejectField("GravityScale", JsonValue.Create(float.NaN)!);

// Authoring transaction + Undo/Redo + Save + Play isolation + Prefab
var AuthDoc = new WorldDocument(DefaultScene.Clone(), Registry);
var AuthSession = new WorldAuthoringSession(AuthDoc);
var RevBefore = AuthSession.DocumentRevision;
var PatchResult = AuthSession.PatchComponent(DefaultEntity.EntityId, DefaultRbRecord.ComponentId, new JsonObject
{
    ["Mass"] = 3.0f,
    ["Restitution"] = 0.6f,
}, RevBefore);
Check(PatchResult.Success && AuthSession.DocumentRevision > RevBefore && AuthSession.IsDirty,
    "Authoring patch commits RigidBody edits with revision and dirty state");
Check(!AuthSession.PatchComponent(DefaultEntity.EntityId, DefaultRbRecord.ComponentId, new JsonObject
{
    ["Mass"] = 0.0f,
}, AuthSession.DocumentRevision).Success, "Invalid Authoring RigidBody patch rejected atomically");
Check(AuthSession.Undo(AuthSession.DocumentRevision).Success && !AuthSession.IsDirty && AuthDoc.Serialize() == DefaultJson,
    "Authoring Undo restores RigidBody savepoint");
Check(AuthSession.Redo(AuthSession.DocumentRevision).Success && AuthSession.IsDirty,
    "Authoring Redo restores RigidBody patch");
var BeforePlayAuthSerialized = AuthDoc.Serialize();

using (var PlayWorld = new RuntimeWorld(AuthDoc.Data, Registry))
{
    var LiveRb = (RigidBodyComponent)PlayWorld.FindComponent(DefaultRbRecord.ComponentId)!;
    // Validate NaN/Inf rejection on runtime API
    Reject(() => LiveRb.SetVelocity(new Vector3(float.NaN, 0f, 0f)), "SetVelocity rejects NaN");
    Reject(() => LiveRb.SetAngularVelocity(new Vector3(0f, float.PositiveInfinity, 0f)), "SetAngularVelocity rejects Inf");
    Reject(() => LiveRb.AddForce(new Vector3(0f, 0f, float.NegativeInfinity)), "AddForce rejects -Inf");
    Reject(() => LiveRb.AddImpulse(new Vector3(float.NaN, 0f, 0f)), "AddImpulse rejects NaN");
    Reject(() => LiveRb.AddTorque(new Vector3(0f, float.NaN, 0f)), "AddTorque rejects NaN");
    Reject(() => PlayWorld.PhysicsGravity = new Vector3(0f, float.NaN, 0f), "PhysicsGravity rejects NaN");

    LiveRb.AddImpulse(new Vector3(3f, 0f, 0f));
    PlayWorld.Step();
    var FrameState = PlayWorld.Frame.Get<RigidBodyFrameState>(LiveRb.ComponentId);
    Check(FrameState is not null &&
        FrameState.ToJson()["schemaVersion"]!.GetValue<int>() == 1 &&
        FrameState.ToJson()["bodyType"]!.GetValue<string>() == "Dynamic" &&
        FrameState.ToJson()["linearVelocity"]!.AsArray()[0]!.GetValue<float>() > 0.5f,
        "RigidBodyFrameState publishes schemaVersion 1 transient runtime kinematics");
    var PlaySnapshot = PlayWorld.Snapshot().Serialize();
    Check(!PlaySnapshot.Contains("linearVelocity", StringComparison.Ordinal) &&
        !PlaySnapshot.Contains("isSleeping", StringComparison.Ordinal),
        "Transient physics velocities and sleep state never serialize into scene snapshots");
}
Check(AuthDoc.Serialize() == BeforePlayAuthSerialized,
    "Play simulation never mutates or leaks transient state into Authoring document");

// Prefab export & instantiation
var PrefabScene = new SceneData
{
    Name = "PrefabHost",
};
var PrefabRoot = PrefabScene.CreateEntity(Registry, "Root");
var PrefabRb = PrefabScene.AddComponent(Registry, PrefabRoot.EntityId, "engine.rigid-body", new JsonObject
{
    ["Mass"] = 2.5f,
    ["Friction"] = 0.8f,
}).Last();
PrefabScene.AddComponent(Registry, PrefabRoot.EntityId, "engine.box-collider");
var ExportedPrefab = PrefabScene.ExportPrefab(Registry, PrefabRoot.EntityId);
var DestScene = new SceneData
{
    Name = "PrefabDest",
};
var Instantiated = DestScene.Instantiate(ExportedPrefab, Registry);
DestScene.Validate(Registry, cook: true);
var InstantiatedRb = Instantiated.Single().Components.Single(C => C.TypeId == "engine.rigid-body");
Check(InstantiatedRb.ComponentId != PrefabRb.ComponentId &&
    Near(InstantiatedRb.State["Mass"]!.GetValue<float>(), 2.5f) &&
    Near(InstantiatedRb.State["Friction"]!.GetValue<float>(), 0.8f),
    "Prefab export and instantiation preserve RigidBody state with fresh IDs");

// =========================================================================
// 2. Gravity Free-Fall, GravityScale, UseGravity, Force/Impulse/Torque, Damping, Freeze Axes
// =========================================================================
{
    var Scene = new SceneData
    {
        Name = "FreeFall",
    };
    var Ball = Scene.CreateEntity(Registry, "Ball");
    Ball.Components[0].State["Position"] = new JsonArray(0f, 10f, 0f);
    Scene.AddComponent(Registry, Ball.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["AngularDamping"] = 0.0f,
        ["UseGravity"] = true,
        ["GravityScale"] = 1.0f,
    });
    var NoGrav = Scene.CreateEntity(Registry, "NoGrav");
    NoGrav.Components[0].State["Position"] = new JsonArray(5f, 10f, 0f);
    Scene.AddComponent(Registry, NoGrav.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["UseGravity"] = false,
    });
    var HalfGrav = Scene.CreateEntity(Registry, "HalfGrav");
    HalfGrav.Components[0].State["Position"] = new JsonArray(10f, 10f, 0f);
    Scene.AddComponent(Registry, HalfGrav.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["UseGravity"] = true,
        ["GravityScale"] = 0.5f,
    });

    using var World = new RuntimeWorld(Scene, Registry);
    for (var Step = 0; Step < 60; Step++)
    {
        World.Step();
    }
    var BallY = World.FindEntity(Ball.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
    var BallVy = World.FindEntity(Ball.EntityId)!.GetComponent<RigidBodyComponent>()!.LinearVelocity.Y;
    var NoGravY = World.FindEntity(NoGrav.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
    var HalfGravY = World.FindEntity(HalfGrav.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
    // Semi-implicit Euler after N=60 steps of dt=1/60: y = 10 - 0.5*g*t^2 - 0.5*g*t*dt ~= 5.01325 (analytic 5.095)
    var AnalyticY = 10f - 0.5f * 9.81f * 1.0f * 1.0f;
    Check(MathF.Abs(BallY - AnalyticY) < 0.12f && Near(BallVy, -9.81f, 0.05f),
        "Gravity free-fall matches -0.5*g*t^2 with damping=0 (Y=" + BallY + ", Vy=" + BallVy + ")");
    Check(Near(NoGravY, 10f, 1e-5f), "UseGravity=false keeps body stationary");
    Check(Near(10f - HalfGravY, (10f - BallY) * 0.5f, 0.01f), "GravityScale=0.5 halves gravitational displacement");
}

// AddForce, AddImpulse, AddTorque, SetVelocity, Damping, Freeze masks
{
    var Scene = new SceneData
    {
        Name = "ForcesAndFreeze",
    };
    var ForceEnt = Scene.CreateEntity(Registry, "ForceBody");
    Scene.AddComponent(Registry, ForceEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["Mass"] = 2.0f,
        ["LinearDamping"] = 0.0f,
        ["UseGravity"] = false,
    });
    Scene.AddComponent(Registry, ForceEnt.EntityId, Registry.Get(typeof(ConstantForceDriver)).TypeId);

    var ImpulseEnt = Scene.CreateEntity(Registry, "ImpulseBody");
    Scene.AddComponent(Registry, ImpulseEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["Mass"] = 2.0f,
        ["LinearDamping"] = 0.0f,
        ["UseGravity"] = false,
    });

    var TorqueEnt = Scene.CreateEntity(Registry, "TorqueBody");
    Scene.AddComponent(Registry, TorqueEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["Mass"] = 1.0f,
        ["AngularDamping"] = 0.0f,
        ["UseGravity"] = false,
    });
    Scene.AddComponent(Registry, TorqueEnt.EntityId, "engine.box-collider");

    var DampedEnt = Scene.CreateEntity(Registry, "DampedBody");
    Scene.AddComponent(Registry, DampedEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 5.0f,
        ["AngularDamping"] = 5.0f,
        ["UseGravity"] = false,
    });

    var FreezePosEnt = Scene.CreateEntity(Registry, "FreezePosBody");
    Scene.AddComponent(Registry, FreezePosEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["UseGravity"] = true,
        ["FreezePositionY"] = true,
        ["FreezePositionZ"] = true,
    });

    var FreezeRotEnt = Scene.CreateEntity(Registry, "FreezeRotBody");
    Scene.AddComponent(Registry, FreezeRotEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["AngularDamping"] = 0.0f,
        ["UseGravity"] = false,
        ["FreezeRotationX"] = true,
        ["FreezeRotationY"] = true,
        ["FreezeRotationZ"] = true,
    });
    Scene.AddComponent(Registry, FreezeRotEnt.EntityId, "engine.box-collider");

    using var World = new RuntimeWorld(Scene, Registry);
    var ImpulseRb = World.FindEntity(ImpulseEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var TorqueRb = World.FindEntity(TorqueEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var DampedRb = World.FindEntity(DampedEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var FreezePosRb = World.FindEntity(FreezePosEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var FreezeRotRb = World.FindEntity(FreezeRotEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;

    ImpulseRb.AddImpulse(new Vector3(6f, 0f, 0f));
    Check(Near(ImpulseRb.LinearVelocity.X, 3.0f, 1e-4f), "AddImpulse divides by Mass immediately");

    DampedRb.SetVelocity(new Vector3(10f, 0f, 0f));
    DampedRb.SetAngularVelocity(new Vector3(0f, 5f, 0f));
    FreezePosRb.SetVelocity(new Vector3(4f, -5f, 3f));
    Check(Near(FreezePosRb.LinearVelocity.X, 4f) && FreezePosRb.LinearVelocity.Y == 0f && FreezePosRb.LinearVelocity.Z == 0f,
        "SetVelocity respects FreezePosition mask");

    for (var Step = 0; Step < 30; Step++)
    {
        TorqueRb.AddTorque(new Vector3(0f, 2f, 0f));
        FreezeRotRb.AddTorque(new Vector3(5f, 5f, 5f));
        World.Step();
    }

    var ForceRb = World.FindEntity(ForceEnt.EntityId)!.GetComponent<RigidBodyComponent>()!;
    Check(Near(ForceRb.LinearVelocity.X, 2.5f, 0.05f), "AddForce accelerates body by F/m * t");
    Check(World.FindEntity(ImpulseEnt.EntityId)!.GetComponent<TransformComponent>()!.Position.X > 1.4f,
        "AddImpulse translates body deterministically");
    Check(TorqueRb.AngularVelocity.Y > 1.0f &&
        MathF.Abs(World.FindEntity(TorqueEnt.EntityId)!.GetComponent<TransformComponent>()!.Rotation.Y) > 5f,
        "AddTorque spins body around Y axis and updates Transform.Rotation");
    Check(DampedRb.LinearVelocity.X < 2.0f && DampedRb.LinearVelocity.X > 0f &&
        DampedRb.AngularVelocity.Y < 1.0f && DampedRb.AngularVelocity.Y > 0f,
        "LinearDamping and AngularDamping decay velocities stably");
    var FreezePosTransform = World.FindEntity(FreezePosEnt.EntityId)!.GetComponent<TransformComponent>()!;
    Check(FreezePosTransform.Position.X > 1.5f && Near(FreezePosTransform.Position.Y, 0f, 1e-5f) && Near(FreezePosTransform.Position.Z, 0f, 1e-5f),
        "FreezePositionY/Z blocks gravity and Z motion while allowing X");
    var FreezeRotTransform = World.FindEntity(FreezeRotEnt.EntityId)!.GetComponent<TransformComponent>()!;
    Check(FreezeRotTransform.Rotation == Vector3.Zero && FreezeRotRb.AngularVelocity == Vector3.Zero,
        "FreezeRotationX/Y/Z preserves Transform.Rotation exactly");
}

// =========================================================================
// 3. All 6 Collider Pair Combinations + Non-Uniform Scale / Rotated / Offset Center / Parented / GJK-EPA Fallback
// =========================================================================
var ShapePairs = new[]
{
    ("engine.box-collider", "engine.box-collider", "Box-Box"),
    ("engine.sphere-collider", "engine.sphere-collider", "Sphere-Sphere"),
    ("engine.sphere-collider", "engine.box-collider", "Sphere-Box"),
    ("engine.sphere-collider", "engine.capsule-collider", "Sphere-Capsule"),
    ("engine.capsule-collider", "engine.capsule-collider", "Capsule-Capsule"),
    ("engine.capsule-collider", "engine.box-collider", "Capsule-Box"),
};

foreach (var (DynamicShape, StaticShape, Label) in ShapePairs)
{
    var Scene = new SceneData
    {
        Name = "Pair_" + Label,
    };
    var StaticEnt = Scene.CreateEntity(Registry, "StaticFloor");
    StaticEnt.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
    Scene.AddComponent(Registry, StaticEnt.EntityId, StaticShape);
    Scene.AddComponent(Registry, StaticEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Static",
    });

    var DynamicEnt = Scene.CreateEntity(Registry, "DynamicDrop");
    DynamicEnt.Components[0].State["Position"] = new JsonArray(0f, 2.2f, 0f);
    Scene.AddComponent(Registry, DynamicEnt.EntityId, DynamicShape);
    Scene.AddComponent(Registry, DynamicEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Dynamic",
        ["Restitution"] = 0.0f,
    });

    using var World = new RuntimeWorld(Scene, Registry);
    var SawContact = false;
    var AllFinite = true;
    for (var Step = 0; Step < 90; Step++)
    {
        World.Step();
        var Snapshot = World.Physics;
        if (Snapshot.Contacts.Count > 0)
        {
            SawContact = true;
            foreach (var Contact in Snapshot.Contacts)
            {
                AllFinite &= IsFiniteVec(Contact.Point) && IsFiniteVec(Contact.Normal) &&
                    MathF.Abs(Contact.Normal.Length() - 1f) < 0.02f &&
                    float.IsFinite(Contact.PenetrationDepth);
            }
        }
        var Pos = World.FindEntity(DynamicEnt.EntityId)!.GetComponent<TransformComponent>()!.Position;
        AllFinite &= IsFiniteVec(Pos);
    }
    var FinalY = World.FindEntity(DynamicEnt.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
    Check(SawContact && AllFinite && FinalY > 0.5f && FinalY < 2.2f,
        Label + " pair collides cleanly with finite poses and unit normals (FinalY=" + FinalY + ")");
}

// Non-uniform scale, rotated, offset Center, parented transform (scale preserved), and GJK/EPA fallback
{
    var Scene = new SceneData
    {
        Name = "ComplexTransformsAndGjk",
    };
    // Non-uniformly scaled, rotated, offset-center static floor (OBB)
    var Floor = Scene.CreateEntity(Registry, "ScaledFloor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    Floor.Components[0].State["Rotation"] = new JsonArray(0f, 25f, 0f);
    Floor.Components[0].State["Scale"] = new JsonArray(6f, 1f, 6f);
    Scene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Center"] = new JsonArray(0f, 0.25f, 0f),
        ["Size"] = new JsonArray(1f, 0.5f, 1f),
    });

    // Parented dynamic box with non-unit local scale (must preserve scale!)
    var Parent = Scene.CreateEntity(Registry, "Parent");
    Parent.Components[0].State["Position"] = new JsonArray(0f, 1.0f, 0f);
    Parent.Components[0].State["Rotation"] = new JsonArray(0f, 90f, 0f);
    Parent.Components[0].State["Scale"] = new JsonArray(1f, 1f, 1f);
    var Child = Scene.CreateEntity(Registry, "ChildBox", Parent.EntityId);
    Child.Components[0].State["Position"] = new JsonArray(0f, 1.5f, 0f);
    Child.Components[0].State["Scale"] = new JsonArray(1.2f, 0.8f, 1.5f);
    Scene.AddComponent(Registry, Child.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Child.EntityId, "engine.rigid-body");

    // Non-uniformly scaled Sphere & Capsule -> exercises GJK/EPA fallback!
    var Ellipsoid = Scene.CreateEntity(Registry, "NonUniformSphere");
    Ellipsoid.Components[0].State["Position"] = new JsonArray(1.5f, 1.5f, 0f);
    Ellipsoid.Components[0].State["Scale"] = new JsonArray(1.5f, 0.75f, 1.0f);
    Scene.AddComponent(Registry, Ellipsoid.EntityId, "engine.sphere-collider");
    Scene.AddComponent(Registry, Ellipsoid.EntityId, "engine.rigid-body");

    var StretchedCapsule = Scene.CreateEntity(Registry, "NonUniformCapsule");
    StretchedCapsule.Components[0].State["Position"] = new JsonArray(-1.5f, 2.0f, 0f);
    StretchedCapsule.Components[0].State["Scale"] = new JsonArray(1.3f, 1.0f, 0.8f);
    Scene.AddComponent(Registry, StretchedCapsule.EntityId, "engine.capsule-collider");
    Scene.AddComponent(Registry, StretchedCapsule.EntityId, "engine.rigid-body");

    // Sheared hierarchy static collider (non-uniform parent + rotated child) -> GJK/EPA fallback
    var ShearParent = Scene.CreateEntity(Registry, "ShearParent");
    ShearParent.Components[0].State["Position"] = new JsonArray(0f, 0f, 5f);
    ShearParent.Components[0].State["Scale"] = new JsonArray(2f, 1f, 0.5f);
    var ShearChild = Scene.CreateEntity(Registry, "ShearChild", ShearParent.EntityId);
    ShearChild.Components[0].State["Rotation"] = new JsonArray(0f, 0f, 35f);
    Scene.AddComponent(Registry, ShearChild.EntityId, "engine.box-collider");
    var DropOnShear = Scene.CreateEntity(Registry, "DropOnShear");
    DropOnShear.Components[0].State["Position"] = new JsonArray(0f, 2.0f, 5f);
    Scene.AddComponent(Registry, DropOnShear.EntityId, "engine.sphere-collider");
    Scene.AddComponent(Registry, DropOnShear.EntityId, "engine.rigid-body");

    // Dynamic body under sheared parent -> emits PHYSICS_TRANSFORM_INVALID and skips writeback cleanly
    var InvalidDyn = Scene.CreateEntity(Registry, "InvalidDynUnderShear", ShearChild.EntityId);
    InvalidDyn.Components[0].State["Position"] = new JsonArray(0f, 3f, 0f);
    Scene.AddComponent(Registry, InvalidDyn.EntityId, "engine.rigid-body");

    using var World = new RuntimeWorld(Scene, Registry);
    var AllFinite = true;
    var SawShearContact = false;
    var SawTransformInvalid = false;
    for (var Step = 0; Step < 90; Step++)
    {
        World.Step();
        var Snap = World.Physics;
        if (Snap.Contacts.Any(C => C.EntityIdA == DropOnShear.EntityId || C.EntityIdB == DropOnShear.EntityId))
        {
            SawShearContact = true;
        }
        if (Snap.Diagnostics.Any(D => D.Code == "PHYSICS_TRANSFORM_INVALID" && D.EntityId == InvalidDyn.EntityId))
        {
            SawTransformInvalid = true;
        }
        foreach (var Body in Snap.Bodies)
        {
            AllFinite &= IsFiniteVec(Body.Position) && IsFiniteVec(Body.LinearVelocity) && IsFiniteVec(Body.AngularVelocity);
        }
    }
    var ChildTransform = World.FindEntity(Child.EntityId)!.GetComponent<TransformComponent>()!;
    var EllipsoidPos = World.FindEntity(Ellipsoid.EntityId)!.GetComponent<TransformComponent>()!.Position;
    var CapsulePos = World.FindEntity(StretchedCapsule.EntityId)!.GetComponent<TransformComponent>()!.Position;
    Check(AllFinite &&
        ChildTransform.Scale == new Vector3(1.2f, 0.8f, 1.5f) &&
        EllipsoidPos.Y > -0.2f && EllipsoidPos.Y < 1.5f &&
        CapsulePos.Y > 0.2f && CapsulePos.Y < 2.0f,
        "Parented Transform preserves Scale; non-uniform Sphere/Capsule GJK/EPA land cleanly with zero NaN");
    Check(SawShearContact && SawTransformInvalid,
        "Sheared static collider contacts via GJK/EPA and sheared Dynamic body reports PHYSICS_TRANSFORM_INVALID");
}

// =========================================================================
// 4. Floor Landing, Multi-Box Stacking, Elastic/Inelastic Momentum Conservation, Friction, Kinematic Pusher
// =========================================================================
// Multi-box stacking on implicit static floor (no RigidBody on floor!)
{
    var Scene = new SceneData
    {
        Name = "Stacking",
    };
    var Floor = Scene.CreateEntity(Registry, "ImplicitStaticFloor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    Scene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(20f, 1f, 20f),
    });

    var BoxIds = new string[3];
    for (var Index = 0; Index < 3; Index++)
    {
        var Box = Scene.CreateEntity(Registry, "Box" + Index);
        Box.Components[0].State["Position"] = new JsonArray(0f, 0.55f + Index * 1.05f, 0f);
        Scene.AddComponent(Registry, Box.EntityId, "engine.box-collider");
        Scene.AddComponent(Registry, Box.EntityId, "engine.rigid-body", new JsonObject
        {
            ["Restitution"] = 0.0f,
            ["Friction"] = 0.6f,
        });
        BoxIds[Index] = Box.EntityId;
    }

    using var World = new RuntimeWorld(Scene, Registry);
    for (var Step = 0; Step < 180; Step++)
    {
        World.Step();
    }
    var Y0 = World.FindEntity(BoxIds[0])!.GetComponent<TransformComponent>()!.Position.Y;
    var Y1 = World.FindEntity(BoxIds[1])!.GetComponent<TransformComponent>()!.Position.Y;
    var Y2 = World.FindEntity(BoxIds[2])!.GetComponent<TransformComponent>()!.Position.Y;
    Check(Near(Y0, 0.5f, 0.08f) && Near(Y1, 1.5f, 0.12f) && Near(Y2, 2.5f, 0.16f),
        "3-box stack rests stably on implicit static floor (Y=" + Y0 + ", " + Y1 + ", " + Y2 + ")");
}

// Dynamic-Dynamic Elastic (Restitution=1) & Inelastic (Restitution=0) momentum conservation
{
    void RunCollisionMomentumTest(float Restitution, string Label)
    {
        var Scene = new SceneData
        {
            Name = Label,
        };
        var Left = Scene.CreateEntity(Registry, "Left");
        Left.Components[0].State["Position"] = new JsonArray(-1.5f, 0f, 0f);
        Scene.AddComponent(Registry, Left.EntityId, "engine.sphere-collider");
        Scene.AddComponent(Registry, Left.EntityId, "engine.rigid-body", new JsonObject
        {
            ["Mass"] = 2.0f,
            ["LinearDamping"] = 0.0f,
            ["AngularDamping"] = 0.0f,
            ["UseGravity"] = false,
            ["Restitution"] = Restitution,
            ["Friction"] = 0.0f,
        });
        var Right = Scene.CreateEntity(Registry, "Right");
        Right.Components[0].State["Position"] = new JsonArray(1.5f, 0f, 0f);
        Scene.AddComponent(Registry, Right.EntityId, "engine.sphere-collider");
        Scene.AddComponent(Registry, Right.EntityId, "engine.rigid-body", new JsonObject
        {
            ["Mass"] = 2.0f,
            ["LinearDamping"] = 0.0f,
            ["AngularDamping"] = 0.0f,
            ["UseGravity"] = false,
            ["Restitution"] = Restitution,
            ["Friction"] = 0.0f,
        });

        using var World = new RuntimeWorld(Scene, Registry);
        var LeftRb = World.FindEntity(Left.EntityId)!.GetComponent<RigidBodyComponent>()!;
        var RightRb = World.FindEntity(Right.EntityId)!.GetComponent<RigidBodyComponent>()!;
        LeftRb.SetVelocity(new Vector3(4.0f, 0f, 0f));
        RightRb.SetVelocity(new Vector3(0.0f, 0f, 0f));
        var MomentumBefore = LeftRb.Mass * LeftRb.LinearVelocity.X + RightRb.Mass * RightRb.LinearVelocity.X;

        for (var Step = 0; Step < 45; Step++)
        {
            World.Step();
        }
        var MomentumAfter = LeftRb.Mass * LeftRb.LinearVelocity.X + RightRb.Mass * RightRb.LinearVelocity.X;
        Check(Near(MomentumAfter, MomentumBefore, 0.05f),
            Label + " conserves linear momentum (before=" + MomentumBefore + ", after=" + MomentumAfter + ")");
        if (Restitution > 0.5f)
        {
            Check(Near(LeftRb.LinearVelocity.X, 0.0f, 0.15f) && Near(RightRb.LinearVelocity.X, 4.0f, 0.15f),
                "Elastic equal-mass collision transfers velocity (vL=" + LeftRb.LinearVelocity.X + ", vR=" + RightRb.LinearVelocity.X + ")");
        }
        else
        {
            Check(Near(LeftRb.LinearVelocity.X, 2.0f, 0.15f) && Near(RightRb.LinearVelocity.X, 2.0f, 0.15f),
                "Inelastic equal-mass collision merges velocities (vL=" + LeftRb.LinearVelocity.X + ", vR=" + RightRb.LinearVelocity.X + ")");
        }
    }
    RunCollisionMomentumTest(1.0f, "Elastic");
    RunCollisionMomentumTest(0.0f, "Inelastic");
}

// Coulomb friction on horizontal surface & sloped ramp
{
    var Scene = new SceneData
    {
        Name = "HorizontalFriction",
    };
    var Floor = Scene.CreateEntity(Registry, "Floor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    Scene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(50f, 1f, 20f),
    });
    Scene.AddComponent(Registry, Floor.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Static",
        ["Friction"] = 0.8f,
    });

    var HighFric = Scene.CreateEntity(Registry, "HighFric");
    HighFric.Components[0].State["Position"] = new JsonArray(0f, 0.5f, -3f);
    Scene.AddComponent(Registry, HighFric.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, HighFric.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["Friction"] = 0.8f,
        ["FreezeRotationX"] = true,
        ["FreezeRotationY"] = true,
        ["FreezeRotationZ"] = true,
    });

    var ZeroFric = Scene.CreateEntity(Registry, "ZeroFric");
    ZeroFric.Components[0].State["Position"] = new JsonArray(0f, 0.5f, 3f);
    Scene.AddComponent(Registry, ZeroFric.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, ZeroFric.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["Friction"] = 0.0f,
        ["FreezeRotationX"] = true,
        ["FreezeRotationY"] = true,
        ["FreezeRotationZ"] = true,
    });

    using var World = new RuntimeWorld(Scene, Registry);
    var HighRb = World.FindEntity(HighFric.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var ZeroRb = World.FindEntity(ZeroFric.EntityId)!.GetComponent<RigidBodyComponent>()!;
    HighRb.SetVelocity(new Vector3(5f, 0f, 0f));
    ZeroRb.SetVelocity(new Vector3(5f, 0f, 0f));
    for (var Step = 0; Step < 90; Step++)
    {
        World.Step();
    }
    Check(HighRb.LinearVelocity.X < 0.2f && ZeroRb.LinearVelocity.X > 4.5f,
        "Coulomb friction decelerates sliding box on horizontal floor while zero-friction glides");
}

{
    // Sloped ramp friction
    var Scene = new SceneData
    {
        Name = "SlopeFriction",
    };
    var Ramp = Scene.CreateEntity(Registry, "Ramp");
    Ramp.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    Ramp.Components[0].State["Rotation"] = new JsonArray(0f, 0f, -20f);
    Scene.AddComponent(Registry, Ramp.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(20f, 1f, 12f),
    });
    Scene.AddComponent(Registry, Ramp.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Static",
        ["Friction"] = 1.0f,
    });

    var GripBox = Scene.CreateEntity(Registry, "GripBox");
    GripBox.Components[0].State["Position"] = new JsonArray(0f, 0.55f, -2.5f);
    GripBox.Components[0].State["Rotation"] = new JsonArray(0f, 0f, -20f);
    Scene.AddComponent(Registry, GripBox.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, GripBox.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["Friction"] = 1.0f,
        ["FreezeRotationX"] = true,
        ["FreezeRotationY"] = true,
        ["FreezeRotationZ"] = true,
    });

    var IceBox = Scene.CreateEntity(Registry, "IceBox");
    IceBox.Components[0].State["Position"] = new JsonArray(0f, 0.55f, 2.5f);
    IceBox.Components[0].State["Rotation"] = new JsonArray(0f, 0f, -20f);
    Scene.AddComponent(Registry, IceBox.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, IceBox.EntityId, "engine.rigid-body", new JsonObject
    {
        ["LinearDamping"] = 0.0f,
        ["Friction"] = 0.0f,
        ["FreezeRotationX"] = true,
        ["FreezeRotationY"] = true,
        ["FreezeRotationZ"] = true,
    });

    using var World = new RuntimeWorld(Scene, Registry);
    for (var Step = 0; Step < 90; Step++)
    {
        World.Step();
    }
    var GripX = World.FindEntity(GripBox.EntityId)!.GetComponent<TransformComponent>()!.Position.X;
    var IceX = World.FindEntity(IceBox.EntityId)!.GetComponent<TransformComponent>()!.Position.X;
    Check(IceX > GripX + 1.5f && GripX < 0.6f,
        "Sloped ramp Coulomb friction holds high-friction box while low-friction box slides (GripX=" + GripX + ", IceX=" + IceX + ")");
}

// Dynamic-Kinematic pusher imparting momentum
{
    var Scene = new SceneData
    {
        Name = "KinematicPusher",
    };
    var Pusher = Scene.CreateEntity(Registry, "Pusher");
    Pusher.Components[0].State["Position"] = new JsonArray(-2.0f, 0f, 0f);
    Scene.AddComponent(Registry, Pusher.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Pusher.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Kinematic",
    });
    Scene.AddComponent(Registry, Pusher.EntityId, Registry.Get(typeof(KinematicPusherDriver)).TypeId);

    var Target = Scene.CreateEntity(Registry, "Target");
    Target.Components[0].State["Position"] = new JsonArray(0.0f, 0f, 0f);
    Scene.AddComponent(Registry, Target.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Target.EntityId, "engine.rigid-body", new JsonObject
    {
        ["UseGravity"] = false,
        ["LinearDamping"] = 0.0f,
    });

    using var World = new RuntimeWorld(Scene, Registry);
    for (var Step = 0; Step < 45; Step++)
    {
        World.Step();
    }
    var TargetRb = World.FindEntity(Target.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var TargetPos = World.FindEntity(Target.EntityId)!.GetComponent<TransformComponent>()!.Position;
    Check(TargetRb.LinearVelocity.X > 1.0f && TargetPos.X > 0.5f,
        "Kinematic pusher imparts momentum to Dynamic body (TargetX=" + TargetPos.X + ", Vx=" + TargetRb.LinearVelocity.X + ")");
}

// =========================================================================
// 5. Sleep & Wake (threshold, AddImpulse, external Transform move, contact by moving body, floor removal)
// =========================================================================
{
    (RuntimeWorld World, SharpEntity Floor, SharpEntity Box, RigidBodyComponent Rb) CreateSleepingBox()
    {
        var Scene = new SceneData
        {
            Name = "SleepScene",
        };
        var FloorRec = Scene.CreateEntity(Registry, "Floor");
        FloorRec.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
        Scene.AddComponent(Registry, FloorRec.EntityId, "engine.box-collider", new JsonObject
        {
            ["Size"] = new JsonArray(10f, 1f, 10f),
        });
        var BoxRec = Scene.CreateEntity(Registry, "Box");
        BoxRec.Components[0].State["Position"] = new JsonArray(0f, 0.5f, 0f);
        Scene.AddComponent(Registry, BoxRec.EntityId, "engine.box-collider");
        Scene.AddComponent(Registry, BoxRec.EntityId, "engine.rigid-body");
        var World = new RuntimeWorld(Scene, Registry);
        for (var Step = 0; Step < 80; Step++)
        {
            World.Step();
        }
        var BoxEnt = World.FindEntity(BoxRec.EntityId)!;
        return (World, World.FindEntity(FloorRec.EntityId)!, BoxEnt, BoxEnt.GetComponent<RigidBodyComponent>()!);
    }

    // (a) Sleeps after threshold and wakes on AddImpulse
    using (var Fixture = CreateSleepingBox().World)
    {
        var Box = Fixture.Entities.Single(E => E.Name == "Box");
        var Rb = Box.GetComponent<RigidBodyComponent>()!;
        Check(Rb.IsSleeping && Rb.Status == PhysicsBodyStatus.Sleeping && Rb.LinearVelocity == Vector3.Zero,
            "Resting body sleeps after SleepTimeThreshold");
        Rb.AddImpulse(new Vector3(3f, 0f, 0f));
        Fixture.Step();
        Check(!Rb.IsSleeping && Rb.LinearVelocity.X > 1.0f, "Sleeping body wakes on AddImpulse");
    }

    // (b) Wakes on external Transform move
    {
        var (World, _, Box, Rb) = CreateSleepingBox();
        using (World)
        {
            Check(Rb.IsSleeping, "Box asleep before external Transform move");
            Box.GetComponent<TransformComponent>()!.Position += new Vector3(0f, 1.0f, 0f);
            World.Step();
            Check(!Rb.IsSleeping && Rb.LinearVelocity.Y < -0.05f, "Sleeping body wakes on external Transform move");
        }
    }

    // (c) Wakes on contact by moving body
    {
        var (World, _, Box, Rb) = CreateSleepingBox();
        using (World)
        {
            Check(Rb.IsSleeping, "Box asleep before moving striker contact");
            var Striker = World.CreateEntity("Striker").Value;
            Striker.GetComponent<TransformComponent>()!.Position = new Vector3(-1.3f, 0.5f, 0f);
            Striker.AddComponent<BoxColliderComponent>();
            var StrikerRb = Striker.AddComponent<RigidBodyComponent>(new JsonObject
            {
                ["UseGravity"] = false,
                ["LinearDamping"] = 0.0f,
            }).Value;
            StrikerRb.SetVelocity(new Vector3(6f, 0f, 0f));
            for (var Step = 0; Step < 20; Step++)
            {
                World.Step();
            }
            Check(!Rb.IsSleeping && Box.GetComponent<TransformComponent>()!.Position.X > 0.1f,
                "Sleeping body wakes when contacted by moving body");
        }
    }

    // (d) Wakes on floor removal
    {
        var (World, Floor, Box, Rb) = CreateSleepingBox();
        using (World)
        {
            Check(Rb.IsSleeping, "Box asleep before floor removal");
            var YBefore = Box.GetComponent<TransformComponent>()!.Position.Y;
            World.DestroyEntity(Floor.EntityId);
            for (var Step = 0; Step < 15; Step++)
            {
                World.Step();
            }
            Check(!Rb.IsSleeping && Box.GetComponent<TransformComponent>()!.Position.Y < YBefore - 0.1f,
                "Sleeping body wakes and falls when floor is removed");
        }
    }
}

// =========================================================================
// 6. Collision & Trigger Enter/Stay/Exit, Normal Direction, Partner Disable/Destroy Exit,
//    Deferred Mutation in Callbacks, Exception Isolation
// =========================================================================
{
    var Scene = new SceneData
    {
        Name = "CollisionEvents",
    };
    var Floor = Scene.CreateEntity(Registry, "Floor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    Scene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(10f, 1f, 10f),
    });
    Scene.AddComponent(Registry, Floor.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    var Box = Scene.CreateEntity(Registry, "FallingBox");
    Box.Components[0].State["Position"] = new JsonArray(0f, 0.7f, 0f);
    Scene.AddComponent(Registry, Box.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Box.EntityId, "engine.rigid-body");
    Scene.AddComponent(Registry, Box.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var FloorProbe = World.FindEntity(Floor.EntityId)!.GetComponent<PhysicsEventProbe>()!;
    var BoxProbe = World.FindEntity(Box.EntityId)!.GetComponent<PhysicsEventProbe>()!;
    for (var Step = 0; Step < 25; Step++)
    {
        World.Step();
    }
    Check(BoxProbe.CollisionEnters.Count == 1 && BoxProbe.CollisionStays.Count >= 5 && BoxProbe.CollisionExits.Count == 0,
        "Collision Enter fires once and Stay fires while resting");
    Check(BoxProbe.CollisionEnters[0].Normal.Y > 0.9f && FloorProbe.CollisionEnters[0].Normal.Y < -0.9f,
        "CollisionEvent Normal points Other -> Self on both entities");

    // Partner collider disabled -> Exit fires!
    World.FindEntity(Floor.EntityId)!.GetComponent<BoxColliderComponent>()!.Enabled = false;
    World.Step();
    Check(BoxProbe.CollisionExits.Count == 1 && BoxProbe.CollisionExits[0].PenetrationDepth == 0f,
        "CollisionExit fires when partner collider is disabled");

    // Re-enable, re-contact, then destroy partner -> Exit fires!
    World.FindEntity(Box.EntityId)!.GetComponent<TransformComponent>()!.Position = new Vector3(0f, 0.52f, 0f);
    World.FindEntity(Box.EntityId)!.GetComponent<RigidBodyComponent>()!.SetVelocity(new Vector3(0f, -1f, 0f));
    World.FindEntity(Floor.EntityId)!.GetComponent<BoxColliderComponent>()!.Enabled = true;
    for (var Step = 0; Step < 5; Step++)
    {
        World.Step();
    }
    Check(BoxProbe.CollisionEnters.Count == 2, "Re-contacting fires second CollisionEnter");
    World.DestroyEntity(Floor.EntityId);
    World.Step();
    Check(BoxProbe.CollisionExits.Count == 2, "CollisionExit fires when partner entity is destroyed");
}

// Trigger Enter/Stay/Exit + deferred DestroyEntity inside callback + exception isolation
{
    var Scene = new SceneData
    {
        Name = "TriggerAndIsolation",
    };
    var Gate = Scene.CreateEntity(Registry, "TriggerGate");
    Gate.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
    Scene.AddComponent(Registry, Gate.EntityId, "engine.box-collider", new JsonObject
    {
        ["IsTrigger"] = true,
    });
    Scene.AddComponent(Registry, Gate.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    var Runner = Scene.CreateEntity(Registry, "Runner");
    Runner.Components[0].State["Position"] = new JsonArray(-2.0f, 0f, 0f);
    Scene.AddComponent(Registry, Runner.EntityId, "engine.sphere-collider");
    Scene.AddComponent(Registry, Runner.EntityId, "engine.rigid-body", new JsonObject
    {
        ["UseGravity"] = false,
        ["LinearDamping"] = 0.0f,
    });
    Scene.AddComponent(Registry, Runner.EntityId, Registry.Get(typeof(FaultyPhysicsCallbackProbe)).TypeId);
    Scene.AddComponent(Registry, Runner.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var GateProbe = World.FindEntity(Gate.EntityId)!.GetComponent<PhysicsEventProbe>()!;
    var RunnerProbe = World.FindEntity(Runner.EntityId)!.GetComponent<PhysicsEventProbe>()!;
    var RunnerRb = World.FindEntity(Runner.EntityId)!.GetComponent<RigidBodyComponent>()!;
    RunnerRb.SetVelocity(new Vector3(4.0f, 0f, 0f));

    for (var Step = 0; Step < 60; Step++)
    {
        World.Step();
    }
    Check(RunnerProbe.TriggerEnters.Count == 1 && RunnerProbe.TriggerStays.Count >= 5 && RunnerProbe.TriggerExits.Count == 1 &&
        GateProbe.TriggerEnters.Count == 1 && GateProbe.TriggerExits.Count == 1,
        "Trigger Enter/Stay/Exit fire exact transition counts on both entities");
    Check(RunnerProbe.CollisionEnters.Count == 0 && Near(RunnerRb.LinearVelocity.X, 4.0f, 0.01f),
        "Trigger overlap produces no solid collision impulse");
    Check(World.Diagnostics.Any(D => D.Code == "PHYSICS_CALLBACK_EXCEPTION") &&
        RunnerProbe.TriggerEnters.Count == 1 && GateProbe.TriggerEnters.Count == 1,
        "Callback exception isolated with PHYSICS_CALLBACK_EXCEPTION while sibling and partner callbacks continue");
}

// Deferred DestroyEntity inside OnCollisionEnter and OnTriggerEnter
{
    var Scene = new SceneData
    {
        Name = "DeferredMutation",
    };
    var Target = Scene.CreateEntity(Registry, "DestroyTarget");
    Target.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
    Scene.AddComponent(Registry, Target.EntityId, "engine.box-collider");

    var Bullet = Scene.CreateEntity(Registry, "Bullet");
    Bullet.Components[0].State["Position"] = new JsonArray(0f, 1.1f, 0f);
    Scene.AddComponent(Registry, Bullet.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Bullet.EntityId, "engine.rigid-body");
    Scene.AddComponent(Registry, Bullet.EntityId, Registry.Get(typeof(DestroyPartnerOnContactProbe)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var Probe = World.FindEntity(Bullet.EntityId)!.GetComponent<DestroyPartnerOnContactProbe>()!;
    for (var Step = 0; Step < 20; Step++)
    {
        World.Step();
    }
    Check(Probe.MutationWasPendingInsideCallback &&
        Probe.DestroyMutation is not null &&
        Probe.DestroyMutation.IsCompleted &&
        World.FindEntity(Target.EntityId) is null,
        "DestroyEntity inside OnCollisionEnter defers safely and completes at post-physics boundary");
}

{
    var Scene = new SceneData
    {
        Name = "DeferredTriggerMutation",
    };
    var Zone = Scene.CreateEntity(Registry, "TriggerZone");
    Zone.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
    Scene.AddComponent(Registry, Zone.EntityId, "engine.box-collider", new JsonObject
    {
        ["IsTrigger"] = true,
    });

    var Visitor = Scene.CreateEntity(Registry, "Visitor");
    Visitor.Components[0].State["Position"] = new JsonArray(0f, 0.2f, 0f);
    Scene.AddComponent(Registry, Visitor.EntityId, "engine.sphere-collider");
    Scene.AddComponent(Registry, Visitor.EntityId, Registry.Get(typeof(DestroyPartnerOnContactProbe)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var Probe = World.FindEntity(Visitor.EntityId)!.GetComponent<DestroyPartnerOnContactProbe>()!;
    World.Step();
    Check(Probe.MutationWasPendingInsideCallback &&
        Probe.DestroyMutation is not null &&
        Probe.DestroyMutation.IsCompleted &&
        World.FindEntity(Zone.EntityId) is null,
        "DestroyEntity inside OnTriggerEnter defers safely and completes at post-physics boundary");
}

// =========================================================================
// 7. Single-Writer Authority Discipline (A-03)
// =========================================================================
// (a) Dynamic RigidBody + IMovementAuthority -> yields (PHYSICS_MOVEMENT_AUTHORITY), resumes when disabled
{
    var Scene = new SceneData
    {
        Name = "AuthorityYield",
    };
    var Ent = Scene.CreateEntity(Registry, "Character");
    Ent.Components[0].State["Position"] = new JsonArray(0f, 5f, 0f);
    Scene.AddComponent(Registry, Ent.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Ent.EntityId, "engine.rigid-body");
    Scene.AddComponent(Registry, Ent.EntityId, Registry.Get(typeof(DummyMovementAuthority)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var Rb = World.FindEntity(Ent.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var Auth = World.FindEntity(Ent.EntityId)!.GetComponent<DummyMovementAuthority>()!;
    var Transform = World.FindEntity(Ent.EntityId)!.GetComponent<TransformComponent>()!;

    for (var Step = 0; Step < 10; Step++)
    {
        World.Step();
    }
    Check(Rb.IsYieldingToAuthority &&
        Rb.Status == PhysicsBodyStatus.SuspendedAuthority &&
        Rb.DiagnosticCode == "PHYSICS_MOVEMENT_AUTHORITY" &&
        Near(Transform.Position.Y, 5f, 1e-5f) &&
        Transform.Position.X > 0.1f &&
        World.Diagnostics.Count == 0,
        "Dynamic RigidBody yields to IMovementAuthority (PHYSICS_MOVEMENT_AUTHORITY) with zero Transform double-write and zero World errors");

    // Disable authority -> resumes Dynamic immediately
    Auth.Enabled = false;
    var YBeforeResume = Transform.Position.Y;
    for (var Step = 0; Step < 20; Step++)
    {
        World.Step();
    }
    Check(!Rb.IsYieldingToAuthority &&
        Rb.Status == PhysicsBodyStatus.Active &&
        Transform.Position.Y < YBeforeResume - 0.3f,
        "Dynamic RigidBody resumes simulation immediately when IMovementAuthority is disabled");
}

// (b) Dynamic RigidBody + NavAgentComponent -> yields (PHYSICS_NAV_AGENT_AUTHORITY)
{
    var Scene = new SceneData
    {
        Name = "NavYield",
    };
    var Ent = Scene.CreateEntity(Registry, "NavBody");
    Ent.Components[0].State["Position"] = new JsonArray(0f, 5f, 0f);
    Scene.AddComponent(Registry, Ent.EntityId, "engine.rigid-body");
    Scene.AddComponent(Registry, Ent.EntityId, "engine.nav-agent");

    using var World = new RuntimeWorld(Scene, Registry);
    var Rb = World.FindEntity(Ent.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var Nav = World.FindEntity(Ent.EntityId)!.GetComponent<NavAgentComponent>()!;
    var Transform = World.FindEntity(Ent.EntityId)!.GetComponent<TransformComponent>()!;
    for (var Step = 0; Step < 10; Step++)
    {
        World.Step();
    }
    Check(Rb.IsYieldingToAuthority &&
        Rb.Status == PhysicsBodyStatus.SuspendedAuthority &&
        Rb.DiagnosticCode == "PHYSICS_NAV_AGENT_AUTHORITY" &&
        Near(Transform.Position.Y, 5f, 1e-5f),
        "Dynamic RigidBody yields to NavAgentComponent (PHYSICS_NAV_AGENT_AUTHORITY)");
    Nav.Enabled = false;
    for (var Step = 0; Step < 15; Step++)
    {
        World.Step();
    }
    Check(!Rb.IsYieldingToAuthority && Transform.Position.Y < 4.7f,
        "Dynamic RigidBody resumes when NavAgentComponent is disabled");
}

// (c) Dynamic RigidBody + MovementComponent -> yields (PHYSICS_MOVEMENT_COMPONENT_AUTHORITY)
{
    var Scene = new SceneData
    {
        Name = "MovementYield",
    };
    var Ent = Scene.CreateEntity(Registry, "MoveBody");
    Ent.Components[0].State["Position"] = new JsonArray(0f, 5f, 0f);
    Scene.AddComponent(Registry, Ent.EntityId, "engine.rigid-body");
    Scene.AddComponent(Registry, Ent.EntityId, "engine.movement");

    using var World = new RuntimeWorld(Scene, Registry);
    var Rb = World.FindEntity(Ent.EntityId)!.GetComponent<RigidBodyComponent>()!;
    var Move = World.FindEntity(Ent.EntityId)!.GetComponent<MovementComponent>()!;
    var Transform = World.FindEntity(Ent.EntityId)!.GetComponent<TransformComponent>()!;
    for (var Step = 0; Step < 10; Step++)
    {
        World.Step();
    }
    Check(Rb.IsYieldingToAuthority &&
        Rb.Status == PhysicsBodyStatus.SuspendedAuthority &&
        Rb.DiagnosticCode == "PHYSICS_MOVEMENT_COMPONENT_AUTHORITY" &&
        Near(Transform.Position.Y, 5f, 1e-5f),
        "Dynamic RigidBody yields to MovementComponent (PHYSICS_MOVEMENT_COMPONENT_AUTHORITY)");
    Move.Enabled = false;
    for (var Step = 0; Step < 15; Step++)
    {
        World.Step();
    }
    Check(!Rb.IsYieldingToAuthority && Transform.Position.Y < 4.7f,
        "Dynamic RigidBody resumes when MovementComponent is disabled");
}

// (d) Kinematic RigidBody coexists cleanly with IMovementAuthority
{
    var Scene = new SceneData
    {
        Name = "KinematicAuthorityCoexist",
    };
    var Ent = Scene.CreateEntity(Registry, "KinematicChar");
    Ent.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
    Scene.AddComponent(Registry, Ent.EntityId, "engine.box-collider");
    Scene.AddComponent(Registry, Ent.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Kinematic",
    });
    Scene.AddComponent(Registry, Ent.EntityId, Registry.Get(typeof(DummyMovementAuthority)).TypeId);

    using var World = new RuntimeWorld(Scene, Registry);
    var Rb = World.FindEntity(Ent.EntityId)!.GetComponent<RigidBodyComponent>()!;
    for (var Step = 0; Step < 10; Step++)
    {
        World.Step();
    }
    Check(!Rb.IsYieldingToAuthority &&
        Rb.Status == PhysicsBodyStatus.Active &&
        Rb.LinearVelocity.X > 0.5f,
        "Kinematic RigidBody coexists cleanly with IMovementAuthority and derives velocity");
}

// =========================================================================
// 8. Exact Bit-for-Bit Determinism Across Two Independent RuntimeWorld Runs
// =========================================================================
{
    var DetScene = new SceneData
    {
        Name = "Determinism",
    };
    var Floor = DetScene.CreateEntity(Registry, "Floor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    DetScene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(20f, 1f, 20f),
    });
    var Trig = DetScene.CreateEntity(Registry, "Trigger");
    Trig.Components[0].State["Position"] = new JsonArray(0f, 1.0f, 0f);
    DetScene.AddComponent(Registry, Trig.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(4f, 2f, 4f),
        ["IsTrigger"] = true,
    });
    for (var Index = 0; Index < 3; Index++)
    {
        var Box = DetScene.CreateEntity(Registry, "DetBox_" + Index);
        Box.Components[0].State["Position"] = new JsonArray(Index * 0.15f, 0.7f + Index * 1.15f, 0f);
        Box.Components[0].State["Rotation"] = new JsonArray(0f, Index * 12f, 0f);
        DetScene.AddComponent(Registry, Box.EntityId, "engine.box-collider");
        DetScene.AddComponent(Registry, Box.EntityId, "engine.rigid-body", new JsonObject
        {
            ["Restitution"] = 0.2f,
            ["Friction"] = 0.5f,
        });
    }

    string RunA;
    string SnapA;
    using (var WorldA = new RuntimeWorld(DetScene, Registry))
    {
        for (var Step = 0; Step < 120; Step++)
        {
            WorldA.Step();
        }
        RunA = WorldA.Snapshot().Serialize();
        SnapA = WorldA.Physics.ToJson().ToJsonString();
    }

    string RunB;
    string SnapB;
    using (var WorldB = new RuntimeWorld(DetScene, Registry))
    {
        for (var Step = 0; Step < 120; Step++)
        {
            WorldB.Step();
        }
        RunB = WorldB.Snapshot().Serialize();
        SnapB = WorldB.Physics.ToJson().ToJsonString();
    }

    Check(RunA == RunB && SnapA == SnapB,
        "Exact bit-for-bit determinism across two independent 120-step RuntimeWorld runs");
}

// =========================================================================
// 9. World.Physics Snapshot & EditorRuntime.DescribeComponentsJson()["physics"]
// =========================================================================
{
    var SnapScene = new SceneData
    {
        Name = "InitialSnapshot",
    };
    var Ent = SnapScene.CreateEntity(Registry, "InitialBody");
    SnapScene.AddComponent(Registry, Ent.EntityId, "engine.rigid-body");
    using var World = new RuntimeWorld(SnapScene, Registry);
    // Valid immediately BEFORE first Step()
    var InitialPhysics = World.Physics;
    var InitialJson = InitialPhysics.ToJson();
    Check(InitialPhysics.Revision == World.Revision &&
        InitialPhysics.Bodies.Count == 1 &&
        InitialJson["schemaVersion"]!.GetValue<int>() == 1 &&
        InitialJson["context"]!.GetValue<string>() == "runtime" &&
        InitialJson["layerMatrix"] is JsonArray LayerArray &&
        LayerArray.Count == 32 &&
        InitialJson["bodies"]!.AsArray().Count == 1,
        "World.Physics snapshot is valid immediately after RuntimeWorld construction with 32-layer matrix");
}

// =========================================================================
// 10. PhysicsLayerMatrix & Per-Collider CollisionMask Filtering
// =========================================================================
{
    var Matrix = new PhysicsLayerMatrix();
    Check(Matrix.CanLayersCollide(1, 2) && Matrix.CanLayersCollide(2, 1),
        "PhysicsLayerMatrix defaults to all layers colliding");
    Matrix.SetLayerCollision(1, 2, false);
    Check(!Matrix.CanLayersCollide(1, 2) && !Matrix.CanLayersCollide(2, 1) && Matrix.CanLayersCollide(1, 3),
        "PhysicsLayerMatrix enforces 32x32 symmetry on SetLayerCollision");
    var RoundTripped = PhysicsLayerMatrix.FromJson(Matrix.ToJson());
    Check(!RoundTripped.CanLayersCollide(1, 2) && !RoundTripped.CanLayersCollide(2, 1) && RoundTripped.CanLayersCollide(0, 0),
        "PhysicsLayerMatrix JSON round-trips deterministically");
    var AsymmetricJson = Matrix.ToJson();
    AsymmetricJson[1] = JsonValue.Create(uint.MaxValue);
    Reject(() => PhysicsLayerMatrix.FromJson(AsymmetricJson), "PhysicsLayerMatrix rejects asymmetric JSON");
    Reject(() => Matrix.SetLayerCollision(-1, 0, false), "PhysicsLayerMatrix rejects negative layer");
    Reject(() => Matrix.SetLayerCollision(0, 32, false), "PhysicsLayerMatrix rejects layer >= 32");
    Matrix.ResetAll();
    Check(Matrix.CanLayersCollide(1, 2), "PhysicsLayerMatrix.ResetAll restores full matrix");

    var LayerScene = new SceneData
    {
        Name = "LayerMatrixFiltering",
    };
    var Floor = LayerScene.CreateEntity(Registry, "Floor");
    Floor.Components[0].State["Position"] = new JsonArray(0f, -0.5f, 0f);
    LayerScene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(10f, 1f, 10f),
        ["Layer"] = 1,
    });
    var Ball = LayerScene.CreateEntity(Registry, "Ball");
    Ball.Components[0].State["Position"] = new JsonArray(0f, 1.0f, 0f);
    LayerScene.AddComponent(Registry, Ball.EntityId, "engine.sphere-collider", new JsonObject
    {
        ["Radius"] = 0.5f,
        ["Layer"] = 2,
    });
    LayerScene.AddComponent(Registry, Ball.EntityId, "engine.rigid-body", new JsonObject
    {
        ["UseGravity"] = true,
    });
    LayerScene.AddComponent(Registry, Ball.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    using (var PassWorld = new RuntimeWorld(LayerScene, Registry))
    {
        PassWorld.PhysicsLayerMatrix.SetLayerCollision(1, 2, false);
        var Probe = PassWorld.FindEntity(Ball.EntityId)!.GetComponent<PhysicsEventProbe>()!;
        for (var Step = 0; Step < 45; Step++)
        {
            PassWorld.Step();
        }
        var FinalY = PassWorld.FindEntity(Ball.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
        var MatrixJson = PassWorld.Physics.ToJson()["layerMatrix"]!.AsArray();
        Check(FinalY < -1.0f && Probe.CollisionEnters.Count == 0 &&
            (MatrixJson[1]!.GetValue<uint>() & (1u << 2)) == 0u,
            "Disabled layer pair in PhysicsLayerMatrix lets body pass through floor without events and publishes in snapshot");
    }

    // Per-collider CollisionMask filtering even when layer matrix allows collision.
    var MaskScene = LayerScene.Clone();
    MaskScene.Entities.Single(E => E.EntityId == Ball.EntityId)
        .Components.Single(C => C.TypeId == "engine.sphere-collider")
        .State["CollisionMask"] = ~(1u << 1);
    using (var MaskWorld = new RuntimeWorld(MaskScene, Registry))
    {
        var Probe = MaskWorld.FindEntity(Ball.EntityId)!.GetComponent<PhysicsEventProbe>()!;
        for (var Step = 0; Step < 45; Step++)
        {
            MaskWorld.Step();
        }
        var FinalY = MaskWorld.FindEntity(Ball.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
        Check(FinalY < -1.0f && Probe.CollisionEnters.Count == 0,
            "Per-collider CollisionMask filters out disallowed layer even when layer matrix permits it");
    }
}

// =========================================================================
// 11. MeshColliderComponent, PhysicsMeshBvh, Dynamic Diagnostic, Debug Wireframe
// =========================================================================
{
    var EngineRoot = FindEngineRoot();
    var Assets = AssetRegistry.Load(EngineRoot);

    // BVH skips degenerate triangles and produces deterministic fingerprint.
    var DegeneratePositions = new Vector3[]
    {
        new(0f, 0f, 0f),
        new(1f, 0f, 0f),
        new(2f, 0f, 0f),
        new(0f, 0f, 1f),
    };
    var DegenerateIndices = new[]
    {
        0, 1, 2,
        0, 3, 1,
    };
    var BvhA = PhysicsMeshBvh.Build(DegeneratePositions, DegenerateIndices);
    var BvhB = PhysicsMeshBvh.Build(DegeneratePositions, DegenerateIndices);
    Check(BvhA is not null && BvhB is not null &&
        BvhA.TriangleCount == 1 &&
        BvhA.GeometryFingerprint == BvhB.GeometryFingerprint,
        "PhysicsMeshBvh skips degenerate triangles and builds deterministic BVH");

    // Sphere, Box, and Capsule resting on static MeshCollider plane.
    var MeshFloorScene = new SceneData
    {
        Name = "MeshColliderFloor",
    };
    var Floor = MeshFloorScene.CreateEntity(Registry, "MeshFloor");
    Floor.Components[0].State["Scale"] = new JsonArray(20f, 1f, 20f);
    MeshFloorScene.AddComponent(Registry, Floor.EntityId, "engine.mesh-collider", new JsonObject
    {
        ["Mesh"] = "engine://meshes/plane",
    });

    var SphereEnt = MeshFloorScene.CreateEntity(Registry, "MeshSphere");
    SphereEnt.Components[0].State["Position"] = new JsonArray(-3f, 1.5f, 0f);
    MeshFloorScene.AddComponent(Registry, SphereEnt.EntityId, "engine.sphere-collider", new JsonObject
    {
        ["Radius"] = 0.5f,
    });
    MeshFloorScene.AddComponent(Registry, SphereEnt.EntityId, "engine.rigid-body");
    MeshFloorScene.AddComponent(Registry, SphereEnt.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    var BoxEnt = MeshFloorScene.CreateEntity(Registry, "MeshBox");
    BoxEnt.Components[0].State["Position"] = new JsonArray(0f, 1.5f, 0f);
    MeshFloorScene.AddComponent(Registry, BoxEnt.EntityId, "engine.box-collider", new JsonObject
    {
        ["Size"] = new JsonArray(1f, 1f, 1f),
    });
    MeshFloorScene.AddComponent(Registry, BoxEnt.EntityId, "engine.rigid-body");
    MeshFloorScene.AddComponent(Registry, BoxEnt.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    var CapsuleEnt = MeshFloorScene.CreateEntity(Registry, "MeshCapsule");
    CapsuleEnt.Components[0].State["Position"] = new JsonArray(3f, 2.0f, 0f);
    MeshFloorScene.AddComponent(Registry, CapsuleEnt.EntityId, "engine.capsule-collider", new JsonObject
    {
        ["Radius"] = 0.4f,
        ["Height"] = 1.6f,
    });
    MeshFloorScene.AddComponent(Registry, CapsuleEnt.EntityId, "engine.rigid-body");
    MeshFloorScene.AddComponent(Registry, CapsuleEnt.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);

    using (var World = new RuntimeWorld(MeshFloorScene, Registry, Assets))
    {
        for (var Step = 0; Step < 90; Step++)
        {
            World.Step();
        }
        var SphereY = World.FindEntity(SphereEnt.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
        var BoxY = World.FindEntity(BoxEnt.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
        var CapsuleY = World.FindEntity(CapsuleEnt.EntityId)!.GetComponent<TransformComponent>()!.Position.Y;
        var SphereProbe = World.FindEntity(SphereEnt.EntityId)!.GetComponent<PhysicsEventProbe>()!;
        var BoxProbe = World.FindEntity(BoxEnt.EntityId)!.GetComponent<PhysicsEventProbe>()!;
        var CapsuleProbe = World.FindEntity(CapsuleEnt.EntityId)!.GetComponent<PhysicsEventProbe>()!;
        Check(Near(SphereY, 0.5f, 0.08f) && SphereProbe.CollisionEnters.Count >= 1,
            "Dynamic Sphere lands cleanly on MeshCollider plane (Y=" + SphereY + ")");
        Check(Near(BoxY, 0.5f, 0.08f) && BoxProbe.CollisionEnters.Count >= 1,
            "Dynamic Box lands cleanly on MeshCollider plane (Y=" + BoxY + ")");
        Check(Near(CapsuleY, 0.8f, 0.08f) && CapsuleProbe.CollisionEnters.Count >= 1,
            "Dynamic Capsule lands cleanly on MeshCollider plane (Y=" + CapsuleY + ")");
    }

    // Dynamic RigidBody with MeshCollider emits PHYSICS_MESH_COLLIDER_DYNAMIC_UNSUPPORTED and skips.
    var DynMeshScene = new SceneData
    {
        Name = "DynamicMeshDiagnostic",
    };
    var DynEnt = DynMeshScene.CreateEntity(Registry, "DynMesh");
    DynMeshScene.AddComponent(Registry, DynEnt.EntityId, "engine.mesh-collider", new JsonObject
    {
        ["Mesh"] = "engine://meshes/cube",
    });
    DynMeshScene.AddComponent(Registry, DynEnt.EntityId, "engine.rigid-body", new JsonObject
    {
        ["BodyType"] = "Dynamic",
    });
    using (var World = new RuntimeWorld(DynMeshScene, Registry, Assets))
    {
        World.Step();
        Check(World.Physics.Diagnostics.Any(Diag => Diag.Code == "PHYSICS_MESH_COLLIDER_DYNAMIC_UNSUPPORTED"),
            "MeshCollider on dynamic RigidBody emits PHYSICS_MESH_COLLIDER_DYNAMIC_UNSUPPORTED");
    }

    // SceneDebugDrawer emits wireframe lines for MeshCollider when Assets provided.
    var DebugScene = new SceneData
    {
        Name = "MeshDebugDraw",
    };
    var Cam = DebugScene.CreateEntity(Registry, "Cam");
    Cam.Components[0].State["Position"] = new JsonArray(0f, 2f, 6f);
    DebugScene.AddComponent(Registry, Cam.EntityId, "engine.camera");
    DebugScene.ActiveCameraId = Cam.EntityId;
    var MeshDebugEnt = DebugScene.CreateEntity(Registry, "MeshCube");
    DebugScene.AddComponent(Registry, MeshDebugEnt.EntityId, "engine.mesh-collider", new JsonObject
    {
        ["Mesh"] = "engine://meshes/cube",
    });
    var DebugDoc = new WorldDocument(DebugScene, Registry);
    var Bounds = new UiRect(0f, 0f, 800f, 600f);
    var WithoutColliders = WorldViewportRenderer.BuildOverlayFrame(
        DebugDoc,
        Bounds,
        DebugDraw: new SceneDebugDrawOptions(ShowColliders: false),
        Assets: Assets);
    var WithColliders = WorldViewportRenderer.BuildOverlayFrame(
        DebugDoc,
        Bounds,
        DebugDraw: new SceneDebugDrawOptions(ShowColliders: true),
        Assets: Assets);
    Check(WithColliders.LineCount > WithoutColliders.LineCount,
        "SceneDebugDrawer renders MeshCollider wireframe overlay lines");
}

// =========================================================================
// 12. Swept CCD Anti-Tunneling (Thin Wall & Zero-Thickness MeshCollider)
// =========================================================================
{
    var EngineRoot = FindEngineRoot();
    var Assets = AssetRegistry.Load(EngineRoot);

    SceneData BuildThinWallScene(bool EnableCcd, bool UseBoxProjectile)
    {
        var Scene = new SceneData
        {
            Name = EnableCcd ? "CcdThinWall" : "DiscreteThinWall",
        };
        var Wall = Scene.CreateEntity(Registry, "ThinWall");
        Wall.Components[0].State["Position"] = new JsonArray(1.0f, 0f, 0f);
        Scene.AddComponent(Registry, Wall.EntityId, "engine.box-collider", new JsonObject
        {
            ["Size"] = new JsonArray(0.1f, 4.0f, 4.0f),
        });

        var Projectile = Scene.CreateEntity(Registry, "Projectile");
        Projectile.Components[0].State["Position"] = new JsonArray(0f, 0f, 0f);
        if (UseBoxProjectile)
        {
            Scene.AddComponent(Registry, Projectile.EntityId, "engine.box-collider", new JsonObject
            {
                ["Size"] = new JsonArray(0.4f, 0.4f, 0.4f),
            });
        }
        else
        {
            Scene.AddComponent(Registry, Projectile.EntityId, "engine.sphere-collider", new JsonObject
            {
                ["Radius"] = 0.25f,
            });
        }
        Scene.AddComponent(Registry, Projectile.EntityId, "engine.rigid-body", new JsonObject
        {
            ["UseGravity"] = false,
            ["LinearDamping"] = 0.0f,
            ["Restitution"] = 0.5f,
            ["EnableCcd"] = EnableCcd,
        });
        Scene.AddComponent(Registry, Projectile.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);
        return Scene;
    }

    // Without CCD: fast sphere (120 m/s -> 2.0 m/step) tunnels right past 0.1m thin wall at x=1.0.
    var DiscreteScene = BuildThinWallScene(false, false);
    using (var DiscreteWorld = new RuntimeWorld(DiscreteScene, Registry))
    {
        var Proj = DiscreteWorld.Entities.Single(E => E.Name == "Projectile");
        Proj.GetComponent<RigidBodyComponent>()!.SetVelocity(new Vector3(120f, 0f, 0f));
        DiscreteWorld.Step();
        var X = Proj.GetComponent<TransformComponent>()!.Position.X;
        Check(X > 1.5f, "Baseline discrete integration tunnels past 0.1m thin wall at 120 m/s (X=" + X + ")");
    }

    // With CCD: fast sphere stops/bounces on near side of 0.1m thin wall and emits OnCollisionEnter.
    var CcdSphereScene = BuildThinWallScene(true, false);
    string CcdSnapA;
    string CcdPhysA;
    using (var CcdWorld = new RuntimeWorld(CcdSphereScene, Registry))
    {
        var Proj = CcdWorld.Entities.Single(E => E.Name == "Projectile");
        var Rb = Proj.GetComponent<RigidBodyComponent>()!;
        var Probe = Proj.GetComponent<PhysicsEventProbe>()!;
        Rb.SetVelocity(new Vector3(120f, 0f, 0f));
        CcdWorld.Step();
        var X = Proj.GetComponent<TransformComponent>()!.Position.X;
        Check(X < 0.95f && Rb.LinearVelocity.X <= 0f && Probe.CollisionEnters.Count >= 1,
            "Swept CCD prevents fast sphere tunneling through 0.1m thin wall and emits collision event (X=" + X + ", Vx=" + Rb.LinearVelocity.X + ")");
        CcdSnapA = CcdWorld.Snapshot().Serialize();
        CcdPhysA = CcdWorld.Physics.ToJson().ToJsonString();
    }

    // Determinism check for CCD.
    using (var CcdWorldB = new RuntimeWorld(CcdSphereScene, Registry))
    {
        var Proj = CcdWorldB.Entities.Single(E => E.Name == "Projectile");
        Proj.GetComponent<RigidBodyComponent>()!.SetVelocity(new Vector3(120f, 0f, 0f));
        CcdWorldB.Step();
        Check(CcdWorldB.Snapshot().Serialize() == CcdSnapA &&
            CcdWorldB.Physics.ToJson().ToJsonString() == CcdPhysA,
            "Swept CCD simulation is bit-for-bit deterministic across independent runs");
    }

    // With CCD: fast box hitting 0.1m thin wall.
    var CcdBoxScene = BuildThinWallScene(true, true);
    using (var CcdWorld = new RuntimeWorld(CcdBoxScene, Registry))
    {
        var Proj = CcdWorld.Entities.Single(E => E.Name == "Projectile");
        var Rb = Proj.GetComponent<RigidBodyComponent>()!;
        var Probe = Proj.GetComponent<PhysicsEventProbe>()!;
        Rb.SetVelocity(new Vector3(100f, 0f, 0f));
        CcdWorld.Step();
        var X = Proj.GetComponent<TransformComponent>()!.Position.X;
        Check(X < 0.95f && Rb.LinearVelocity.X <= 0f && Probe.CollisionEnters.Count >= 1,
            "Swept CCD prevents fast box tunneling through 0.1m thin wall (X=" + X + ", Vx=" + Rb.LinearVelocity.X + ")");
    }

    // With CCD: fast sphere hitting zero-thickness MeshCollider plane.
    var CcdMeshScene = new SceneData
    {
        Name = "CcdMeshPlane",
    };
    var Plane = CcdMeshScene.CreateEntity(Registry, "Plane");
    Plane.Components[0].State["Scale"] = new JsonArray(20f, 1f, 20f);
    CcdMeshScene.AddComponent(Registry, Plane.EntityId, "engine.mesh-collider", new JsonObject
    {
        ["Mesh"] = "engine://meshes/plane",
    });
    var Bullet = CcdMeshScene.CreateEntity(Registry, "Bullet");
    Bullet.Components[0].State["Position"] = new JsonArray(0f, 1.0f, 0f);
    CcdMeshScene.AddComponent(Registry, Bullet.EntityId, "engine.sphere-collider", new JsonObject
    {
        ["Radius"] = 0.25f,
    });
    CcdMeshScene.AddComponent(Registry, Bullet.EntityId, "engine.rigid-body", new JsonObject
    {
        ["UseGravity"] = false,
        ["LinearDamping"] = 0.0f,
        ["Restitution"] = 0.5f,
        ["EnableCcd"] = true,
    });
    CcdMeshScene.AddComponent(Registry, Bullet.EntityId, Registry.Get(typeof(PhysicsEventProbe)).TypeId);
    using (var CcdWorld = new RuntimeWorld(CcdMeshScene, Registry, Assets))
    {
        var BulletEnt = CcdWorld.FindEntity(Bullet.EntityId)!;
        var Rb = BulletEnt.GetComponent<RigidBodyComponent>()!;
        var Probe = BulletEnt.GetComponent<PhysicsEventProbe>()!;
        Rb.SetVelocity(new Vector3(0f, -150f, 0f));
        CcdWorld.Step();
        var Y = BulletEnt.GetComponent<TransformComponent>()!.Position.Y;
        Check(Y >= 0.2f && Rb.LinearVelocity.Y >= 0f && Probe.CollisionEnters.Count >= 1,
            "Swept CCD prevents fast sphere tunneling through zero-thickness MeshCollider plane (Y=" + Y + ", Vy=" + Rb.LinearVelocity.Y + ")");
    }
}

{
    var RepoRoot = FindEngineRoot();
    var PreviousRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT");
    var PreviousManifest = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
    Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", RepoRoot);
    Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", null);
    var Editor = new EditorRuntime(0, 800, 600, 0);
    try
    {
        Editor.Initialize();
        var AuthoringDescribe = JsonNode.Parse(Editor.DescribeComponentsJson())!.AsObject();
        Check(AuthoringDescribe.ContainsKey("physics") && AuthoringDescribe["physics"] is null,
            "EditorRuntime.DescribeComponentsJson()[\"physics\"] is null in Authoring");

        Editor.InvokeUiAction("editor.play");
        var RuntimeDescribe = JsonNode.Parse(Editor.DescribeComponentsJson())!.AsObject();
        var PhysicsNode = RuntimeDescribe["physics"] as JsonObject;
        Check(PhysicsNode is not null &&
            PhysicsNode["schemaVersion"]!.GetValue<int>() == 1 &&
            PhysicsNode["context"]!.GetValue<string>() == "runtime" &&
            PhysicsNode["bodies"] is JsonArray &&
            PhysicsNode["contacts"] is JsonArray &&
            PhysicsNode["triggers"] is JsonArray &&
            PhysicsNode["diagnostics"] is JsonArray,
            "EditorRuntime.DescribeComponentsJson()[\"physics\"] is populated with schemaVersion 1 snapshot in Runtime");

        Editor.InvokeUiAction("editor.stop");
        var StoppedDescribe = JsonNode.Parse(Editor.DescribeComponentsJson())!.AsObject();
        Check(StoppedDescribe.ContainsKey("physics") && StoppedDescribe["physics"] is null,
            "EditorRuntime.DescribeComponentsJson()[\"physics\"] returns to null after Stop");
    }
    finally
    {
        Editor.Shutdown();
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", PreviousRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousManifest);
    }
}

Console.WriteLine($"Physics validation passed: {Count} assertions.");

static string FindEngineRoot()
{
    var Current = new DirectoryInfo(AppContext.BaseDirectory);
    while (Current is not null)
    {
        if (File.Exists(Path.Combine(Current.FullName, "engine.json")))
        {
            return Current.FullName;
        }
        Current = Current.Parent;
    }
    return Directory.GetCurrentDirectory();
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179101"), ComponentSchemaVersion(1)]
public sealed partial class ConstantForceDriver : SharpComponent
{
    protected override void OnFixedUpdate(float DeltaSeconds)
    {
        var Body = Entity.GetComponent<RigidBodyComponent>();
        if (Body is not null)
        {
            Body.AddForce(new Vector3(10f, 0f, 0f));
        }
    }
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179102"), ComponentSchemaVersion(1)]
public sealed partial class KinematicPusherDriver : SharpComponent
{
    protected override void OnFixedUpdate(float DeltaSeconds)
    {
        var Transform = Entity.GetComponent<TransformComponent>();
        if (Transform is not null)
        {
            Transform.Position += new Vector3(4.0f * DeltaSeconds, 0f, 0f);
        }
    }
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179103"), ComponentSchemaVersion(1)]
public sealed partial class PhysicsEventProbe : SharpComponent
{
    [NonSerialized] public readonly List<CollisionEvent> CollisionEnters = [];
    [NonSerialized] public readonly List<CollisionEvent> CollisionStays = [];
    [NonSerialized] public readonly List<CollisionEvent> CollisionExits = [];
    [NonSerialized] public readonly List<TriggerEvent> TriggerEnters = [];
    [NonSerialized] public readonly List<TriggerEvent> TriggerStays = [];
    [NonSerialized] public readonly List<TriggerEvent> TriggerExits = [];

    protected override void OnCollisionEnter(CollisionEvent Event)
    {
        CollisionEnters.Add(Event);
    }

    protected override void OnCollisionStay(CollisionEvent Event)
    {
        CollisionStays.Add(Event);
    }

    protected override void OnCollisionExit(CollisionEvent Event)
    {
        CollisionExits.Add(Event);
    }

    protected override void OnTriggerEnter(TriggerEvent Event)
    {
        TriggerEnters.Add(Event);
    }

    protected override void OnTriggerStay(TriggerEvent Event)
    {
        TriggerStays.Add(Event);
    }

    protected override void OnTriggerExit(TriggerEvent Event)
    {
        TriggerExits.Add(Event);
    }
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179104"), ComponentSchemaVersion(1)]
public sealed partial class FaultyPhysicsCallbackProbe : SharpComponent
{
    protected override void OnCollisionEnter(CollisionEvent Event)
    {
        throw new InvalidOperationException("Intentional collision callback fault");
    }

    protected override void OnTriggerEnter(TriggerEvent Event)
    {
        throw new InvalidOperationException("Intentional trigger callback fault");
    }
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179105"), ComponentSchemaVersion(1)]
public sealed partial class DestroyPartnerOnContactProbe : SharpComponent
{
    [NonSerialized] public RuntimeMutation<bool>? DestroyMutation;
    [NonSerialized] public bool MutationWasPendingInsideCallback;

    protected override void OnCollisionEnter(CollisionEvent Event)
    {
        if (DestroyMutation is null)
        {
            DestroyMutation = World.DestroyEntity(Event.OtherEntityId);
            MutationWasPendingInsideCallback = !DestroyMutation.IsCompleted;
        }
    }

    protected override void OnTriggerEnter(TriggerEvent Event)
    {
        if (DestroyMutation is null)
        {
            DestroyMutation = World.DestroyEntity(Event.OtherEntityId);
            MutationWasPendingInsideCallback = !DestroyMutation.IsCompleted;
        }
    }
}

[ComponentTypeId("9f7f6b1c-8c53-428d-8e52-910a6e179106"), ComponentSchemaVersion(1)]
public sealed partial class DummyMovementAuthority : SharpComponent, IMovementAuthority
{
    public void BeginMovementFrame(float DeltaSeconds)
    {
    }

    public bool ConsumeRootMotion(in RootMotionContribution Contribution)
    {
        return false;
    }

    public void EndMovementFrame(float DeltaSeconds)
    {
        var Transform = Entity.GetComponent<TransformComponent>();
        if (Transform is not null)
        {
            Transform.Position += new Vector3(2.0f * DeltaSeconds, 0f, 0f);
        }
    }
}
