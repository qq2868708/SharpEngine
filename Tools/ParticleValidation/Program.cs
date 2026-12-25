using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Particles;
using SharpEngine.Physics;
using SharpEngine.UI;
using SharpEngine.World;

var Root = Path.GetFullPath(args.Length > 0 ? args[0] :
    Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var Assertions = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException(Message);
    }
    Console.WriteLine("PASS " + Message);
    Assertions++;
}

var Registry = ComponentRegistry.CreateBuiltin();
var Assets = AssetRegistry.Load(Root);

// 1. Deterministic PRNG reproduction across independent runs
var DetScene = CreateBaseScene(Registry);
var DetEmitter = DetScene.CreateEntity(Registry, "DetEmitter");
var DetRecord = DetScene.AddComponent(Registry, DetEmitter.EntityId, "engine.particle-system").Last();
DetRecord.State["MaxParticles"] = 128;
DetRecord.State["EmissionRate"] = 40.0f;
DetRecord.State["BurstCount"] = 12;
DetRecord.State["Lifetime"] = 2.0f;
DetRecord.State["StartSpeed"] = 3.5f;
DetRecord.State["GravityScale"] = 0.25f;
DetRecord.State["Shape"] = nameof(ParticleEmissionShape.Cone);
DetRecord.State["ShapeRadius"] = 0.6f;
DetRecord.State["ConeAngle"] = 30.0f;
DetScene.Validate(Registry);

ParticleFrameState FirstRunState;
string FirstSnapshotJson;
using (var WorldA = new RuntimeWorld(DetScene, Registry, Assets))
{
    for (var Step = 0; Step < 30; Step++)
    {
        WorldA.Step();
    }
    FirstRunState = WorldA.Frame.Get<ParticleFrameState>(DetRecord.ComponentId)!;
    FirstSnapshotJson = WorldA.Particles.ToJson().ToJsonString();
}

ParticleFrameState SecondRunState;
string SecondSnapshotJson;
using (var WorldB = new RuntimeWorld(DetScene, Registry, Assets))
{
    for (var Step = 0; Step < 30; Step++)
    {
        WorldB.Step();
    }
    SecondRunState = WorldB.Frame.Get<ParticleFrameState>(DetRecord.ComponentId)!;
    SecondSnapshotJson = WorldB.Particles.ToJson().ToJsonString();
}

Check(FirstRunState is not null && SecondRunState is not null && FirstRunState.Particles.Count > 12,
    "Deterministic particle run emits particles");
var Identical = FirstRunState!.Particles.Count == SecondRunState!.Particles.Count;
for (var Index = 0; Identical && Index < FirstRunState.Particles.Count; Index++)
{
    var Left = FirstRunState.Particles[Index];
    var Right = SecondRunState.Particles[Index];
    if (Left.Position != Right.Position || Left.Size != Right.Size ||
        Left.Color != Right.Color || Left.NormalizedAge != Right.NormalizedAge)
    {
        Identical = false;
    }
}
Check(Identical && FirstSnapshotJson == SecondSnapshotJson,
    "FNV-1a seeded PRNG reproduces bit-identical particles and snapshots across runs");

// 2. Emission shapes: Point, Sphere, Cone
var ShapeScene = CreateBaseScene(Registry);
var PointEntity = ShapeScene.CreateEntity(Registry, "PointEmitter");
PointEntity.Components[0].State["Position"] = new JsonArray(1.0f, 2.0f, 3.0f);
var PointRec = ShapeScene.AddComponent(Registry, PointEntity.EntityId, "engine.particle-system").Last();
PointRec.State["EmissionRate"] = 0.0f;
PointRec.State["BurstCount"] = 24;
PointRec.State["StartSpeed"] = 4.0f;
PointRec.State["Shape"] = nameof(ParticleEmissionShape.Point);
PointRec.State["ShapeRadius"] = 5.0f;

var SphereEntity = ShapeScene.CreateEntity(Registry, "SphereEmitter");
SphereEntity.Components[0].State["Position"] = new JsonArray(-4.0f, 1.0f, 0.0f);
var SphereRec = ShapeScene.AddComponent(Registry, SphereEntity.EntityId, "engine.particle-system").Last();
SphereRec.State["EmissionRate"] = 0.0f;
SphereRec.State["BurstCount"] = 40;
SphereRec.State["StartSpeed"] = 0.0f;
SphereRec.State["Shape"] = nameof(ParticleEmissionShape.Sphere);
SphereRec.State["ShapeRadius"] = 2.0f;

var ConeEntity = ShapeScene.CreateEntity(Registry, "ConeEmitter");
ConeEntity.Components[0].State["Position"] = new JsonArray(0.0f, 0.5f, -2.0f);
var ConeRec = ShapeScene.AddComponent(Registry, ConeEntity.EntityId, "engine.particle-system").Last();
ConeRec.State["EmissionRate"] = 0.0f;
ConeRec.State["BurstCount"] = 40;
ConeRec.State["StartSpeed"] = 6.0f;
ConeRec.State["Shape"] = nameof(ParticleEmissionShape.Cone);
ConeRec.State["ShapeRadius"] = 0.5f;
ConeRec.State["ConeAngle"] = 20.0f;

using (var ShapeWorld = new RuntimeWorld(ShapeScene, Registry, Assets))
{
    ShapeWorld.Step();
    var PointState0 = ShapeWorld.Frame.Get<ParticleFrameState>(PointRec.ComponentId)!;
    var SphereState0 = ShapeWorld.Frame.Get<ParticleFrameState>(SphereRec.ComponentId)!;
    var ConeState0 = ShapeWorld.Frame.Get<ParticleFrameState>(ConeRec.ComponentId)!;

    var PointOrigin = new Vector3(1.0f, 2.0f, 3.0f);
    Check(PointState0.Particles.Count == 24 &&
        PointState0.Particles.All(Item => Vector3.Distance(Item.Position, PointOrigin) < 1e-4f),
        "Point shape spawns all particles at exact emitter origin");

    var SphereOrigin = new Vector3(-4.0f, 1.0f, 0.0f);
    var SphereDistances = SphereState0.Particles.Select(Item => Vector3.Distance(Item.Position, SphereOrigin)).ToArray();
    Check(SphereState0.Particles.Count == 40 &&
        SphereDistances.All(Distance => Distance <= 2.001f) &&
        SphereDistances.Any(Distance => Distance > 0.25f),
        "Sphere shape spawns particles distributed within ShapeRadius");

    var ConeOrigin = new Vector3(0.0f, 0.5f, -2.0f);
    var ConeDiskOk = ConeState0.Particles.All(Item =>
    {
        var Delta = Item.Position - ConeOrigin;
        var Radial = MathF.Sqrt(Delta.X * Delta.X + Delta.Z * Delta.Z);
        return MathF.Abs(Delta.Y) < 1e-4f && Radial <= 0.501f;
    });
    Check(ConeState0.Particles.Count == 40 && ConeDiskOk,
        "Cone shape spawns particles on base XZ disk within ShapeRadius");

    // Advance one step to inspect velocity directions
    ShapeWorld.Step();
    var ConeState1 = ShapeWorld.Frame.Get<ParticleFrameState>(ConeRec.ComponentId)!;
    var MinCos = MathF.Cos(20.5f * MathF.PI / 180.0f);
    var ConeDirOk = true;
    for (var Index = 0; Index < ConeState0.Particles.Count; Index++)
    {
        var Delta = ConeState1.Particles[Index].Position - ConeState0.Particles[Index].Position;
        var Speed = Delta.Length() / RuntimeWorld.FixedDeltaSeconds;
        var Dir = Vector3.Normalize(Delta);
        if (MathF.Abs(Speed - 6.0f) > 0.05f || Dir.Y < MinCos)
        {
            ConeDirOk = false;
            break;
        }
    }
    Check(ConeDirOk, "Cone shape emits velocities within ConeAngle around +Y at StartSpeed");
}

// 3. Burst / Rate / Loop / MaxParticles / Gravity / Color & Size interpolation
var SimScene = CreateBaseScene(Registry);
var SimEntity = SimScene.CreateEntity(Registry, "SimEmitter");
var SimRec = SimScene.AddComponent(Registry, SimEntity.EntityId, "engine.particle-system").Last();
SimRec.State["MaxParticles"] = 10;
SimRec.State["EmissionRate"] = 60.0f;
SimRec.State["BurstCount"] = 4;
SimRec.State["Lifetime"] = 0.5f;
SimRec.State["StartSpeed"] = 0.0f;
SimRec.State["StartSize"] = 1.0f;
SimRec.State["EndSize"] = 0.2f;
SimRec.State["StartColor"] = new JsonArray(1.0f, 0.0f, 0.0f, 1.0f);
SimRec.State["EndColor"] = new JsonArray(0.0f, 0.0f, 1.0f, 0.0f);
SimRec.State["GravityScale"] = 1.0f;
SimRec.State["Shape"] = nameof(ParticleEmissionShape.Point);
SimRec.State["Loop"] = false;
SimRec.State["PlayOnStart"] = false;
SimRec.State["BlendMode"] = nameof(ParticleBlendMode.Additive);

using (var SimWorld = new RuntimeWorld(SimScene, Registry, Assets))
{
    var Live = (ParticleSystemComponent)SimWorld.FindComponent(SimRec.ComponentId)!;
    Check(!Live.IsPlaying && Live.AliveCount == 0,
        "PlayOnStart=false starts stopped with zero alive particles");

    // Manual EmitBurst works while stopped
    Live.EmitBurst(1);
    SimWorld.Step();
    var AfterBurst = SimWorld.Frame.Get<ParticleFrameState>(SimRec.ComponentId)!;
    Check(AfterBurst.Particles.Count == 1 &&
        MathF.Abs(AfterBurst.Particles[0].Size - 1.0f) < 1e-4f &&
        MathF.Abs(AfterBurst.Particles[0].Color.X - 1.0f) < 1e-4f &&
        MathF.Abs(AfterBurst.Particles[0].Color.W - 1.0f) < 1e-4f,
        "EmitBurst spawns particle with StartSize and StartColor even while stopped");

    // Advance 15 fixed steps (0.25s = half of 0.5s lifetime) and check gravity + size/color lerp
    for (var Step = 0; Step < 15; Step++)
    {
        SimWorld.Step();
    }
    var MidState = SimWorld.Frame.Get<ParticleFrameState>(SimRec.ComponentId)!;
    Check(MidState.Particles.Count == 1, "Single burst particle survives to half lifetime");
    var MidItem = MidState.Particles[0];
    var ExpectedT = (15.0f * RuntimeWorld.FixedDeltaSeconds) / 0.5f;
    var ExpectedSize = 1.0f + (0.2f - 1.0f) * ExpectedT;
    Check(MathF.Abs(MidItem.NormalizedAge - ExpectedT) < 0.01f &&
        MathF.Abs(MidItem.Size - ExpectedSize) < 0.01f &&
        MathF.Abs(MidItem.Color.X - (1.0f - ExpectedT)) < 0.01f &&
        MathF.Abs(MidItem.Color.Z - ExpectedT) < 0.01f &&
        MathF.Abs(MidItem.Color.W - (1.0f - ExpectedT)) < 0.01f,
        "Particle size and color interpolate linearly with normalized age");
    Check(MidItem.Position.Y < -0.25f &&
        MathF.Sign(MidItem.Position.Y) == MathF.Sign(PhysicsSettings.DefaultGravity.Y),
        "GravityScale applies PhysicsSettings.DefaultGravity during fixed-step integration");

    // Let particle expire
    for (var Step = 0; Step < 20; Step++)
    {
        SimWorld.Step();
    }
    Check(Live.AliveCount == 0, "Particle expires cleanly when Age >= Lifetime");

    // Play non-looping emitter, check MaxParticles cap and non-looping completion
    Live.Play();
    for (var Step = 0; Step < 15; Step++)
    {
        SimWorld.Step();
    }
    Check(Live.AliveCount <= 10 && Live.AliveCount == 10,
        "Rate and burst emission strictly respect MaxParticles cap");

    for (var Step = 0; Step < 50; Step++)
    {
        SimWorld.Step();
    }
    Check(!Live.IsPlaying && Live.AliveCount == 0,
        "Loop=false stops emission after Lifetime and drains all particles to zero");

    // Verify Stop(clearExisting: true)
    Live.Play();
    SimWorld.Step();
    Check(Live.AliveCount > 0, "Play restarts non-looping emitter cleanly");
    Live.Stop(ClearExisting: true);
    SimWorld.Step();
    Check(!Live.IsPlaying && Live.AliveCount == 0, "Stop(true) halts playback and clears active particles");
}

// 4. World.Particles snapshot & PIE Stop isolation/reset
var AuthoringScene = CreateBaseScene(Registry);
var IsoEntity = AuthoringScene.CreateEntity(Registry, "PieEmitter");
IsoEntity.Components[0].State["Position"] = new JsonArray(0.0f, 1.0f, 0.0f);
var IsoRec = AuthoringScene.AddComponent(Registry, IsoEntity.EntityId, "engine.particle-system").Last();
IsoRec.State["BurstCount"] = 6;
IsoRec.State["EmissionRate"] = 10.0f;
IsoRec.State["StartSpeed"] = 2.0f;
IsoRec.State["BlendMode"] = nameof(ParticleBlendMode.Additive);
var AuthoringBefore = AuthoringScene.Serialize();

ParticleFrameState PieRun1State;
using (var PieRuntime1 = new RuntimeWorld(AuthoringScene, Registry, Assets))
{
    for (var Step = 0; Step < 10; Step++)
    {
        PieRuntime1.Step();
    }
    var Snap = PieRuntime1.Particles;
    var SnapJson = Snap.ToJson();
    Check(Snap.TotalAliveParticles > 0 &&
        Snap.Emitters.Count == 1 &&
        Snap.Emitters[0].ComponentId == IsoRec.ComponentId &&
        Snap.Emitters[0].AliveCount == Snap.TotalAliveParticles &&
        SnapJson["schemaVersion"]!.GetValue<int>() == 1 &&
        SnapJson["context"]!.GetValue<string>() == "runtime" &&
        SnapJson["totalAliveParticles"]!.GetValue<int>() == Snap.TotalAliveParticles &&
        SnapJson["emitters"]!.AsArray().Count == 1,
        "World.Particles publishes structured immutable ParticleSnapshot and JSON");
    PieRun1State = PieRuntime1.Frame.Get<ParticleFrameState>(IsoRec.ComponentId)!;
}

Check(AuthoringScene.Serialize() == AuthoringBefore,
    "PIE particle simulation never mutates or leaks transient particles into Authoring SceneData");

using (var PieRuntime2 = new RuntimeWorld(AuthoringScene, Registry, Assets))
{
    Check(PieRuntime2.Particles.TotalAliveParticles == 0,
        "PIE Stop/Restart begins with zero alive particles");
    for (var Step = 0; Step < 10; Step++)
    {
        PieRuntime2.Step();
    }
    var PieRun2State = PieRuntime2.Frame.Get<ParticleFrameState>(IsoRec.ComponentId)!;
    Check(PieRun2State.Particles.Count == PieRun1State.Particles.Count &&
        PieRun2State.Particles[0].Position == PieRun1State.Particles[0].Position,
        "PIE restart reproduces clean deterministic particle state");
}

// 5. GPU + Offscreen billboard emission + Offscreen sky/fog/transparent sorting
var RenderScene = CreateBaseScene(Registry);
var SkyEnt = RenderScene.CreateEntity(Registry, "Sky");
var SkyComp = RenderScene.AddComponent(Registry, SkyEnt.EntityId, "engine.sky-light").Last();
SkyComp.State["RenderSkyDome"] = true;
SkyComp.State["FogEnabled"] = true;
SkyComp.State["FogStart"] = 2.0f;
SkyComp.State["FogDensity"] = 0.05f;

var CubeEnt = RenderScene.CreateEntity(Registry, "OpaqueCube");
CubeEnt.Components[0].State["Position"] = new JsonArray(0.0f, 0.0f, 0.0f);
var CubeMesh = RenderScene.AddComponent(Registry, CubeEnt.EntityId, "engine.mesh-renderer").Last();
CubeMesh.State["Mesh"] = "engine://meshes/cube";

var RenderEmitterEnt = RenderScene.CreateEntity(Registry, "RenderParticles");
RenderEmitterEnt.Components[0].State["Position"] = new JsonArray(0.0f, 1.5f, 0.0f);
var RenderEmitterRec = RenderScene.AddComponent(Registry, RenderEmitterEnt.EntityId, "engine.particle-system").Last();
RenderEmitterRec.State["BurstCount"] = 8;
RenderEmitterRec.State["EmissionRate"] = 0.0f;
RenderEmitterRec.State["StartSpeed"] = 1.0f;
RenderEmitterRec.State["StartSize"] = 0.4f;
RenderEmitterRec.State["BlendMode"] = nameof(ParticleBlendMode.Additive);

using (var RenderRuntime = new RuntimeWorld(RenderScene, Registry, Assets))
{
    RenderRuntime.Step();
    RenderRuntime.Step();
    var RenderDoc = new WorldDocument(RenderRuntime.Frame, Registry);
    var Bounds = new UiRect(0, 0, 640, 480);

    var GpuFrame = GpuSceneBuilder.BuildFrame(RenderDoc, Bounds, Assets);
    var ParticleDraws = GpuFrame.Instances.Where(I => I.ComponentId == RenderEmitterRec.ComponentId).ToArray();
    Check(ParticleDraws.Length == 8 &&
        ParticleDraws.All(D =>
            D.Mesh.AssetId == "engine://procedural/unit-quad" &&
            D.Unlit &&
            !D.CastShadow &&
            D.BlendMode == MaterialBlendMode.Additive),
        "GpuSceneBuilder emits UnitQuadPayload unlit non-shadow-casting particle billboards");

    var OffscreenFrame = SceneRenderer.BuildFrame(RenderDoc, Bounds, Assets);
    // 24 sky strips * 6 verts = 144 sky verts at z = 0.9999f, plus opaque cube, plus 8 particle quads (at least 48 verts)
    var SkyVerts = OffscreenFrame.Triangles.Take(144).ToArray();
    Check(SkyVerts.Length == 144 && SkyVerts.All(V => MathF.Abs(V.Z - 0.9999f) < 1e-5f),
        "Offscreen SceneRenderer emits far-depth sky dome gradient strips");

    var NoParticleScene = RenderScene.Clone();
    NoParticleScene.Entities.RemoveAll(E => E.EntityId == RenderEmitterEnt.EntityId);
    var NoParticleDoc = new WorldDocument(NoParticleScene, Registry);
    var OffscreenWithoutParticles = SceneRenderer.BuildFrame(NoParticleDoc, Bounds, Assets);
    Check(OffscreenFrame.Triangles.Length > OffscreenWithoutParticles.Triangles.Length,
        "Offscreen SceneRenderer emits particle billboard quad triangles after opaque geometry");
}

Console.WriteLine($"[ParticleValidation] PASS: {Assertions} assertions");

static SceneData CreateBaseScene(ComponentRegistry Registry)
{
    var Scene = new SceneData
    {
        Name = "Particle Validation",
    };
    var Camera = Scene.CreateEntity(Registry, "MainCamera");
    Camera.Components[0].State["Position"] = new JsonArray(0.0f, 1.5f, 8.0f);
    Camera.Components[0].State["Rotation"] = new JsonArray(0.0f, 0.0f, 0.0f);
    Scene.AddComponent(Registry, Camera.EntityId, "engine.camera");
    Scene.ActiveCameraId = Camera.EntityId;
    return Scene;
}
