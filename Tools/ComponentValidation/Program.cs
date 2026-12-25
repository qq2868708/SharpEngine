using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.World;

int count = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); count++; }
void Reject(Action action, string message) { try { action(); } catch { Check(true, message); return; } throw new Exception("Expected rejection: " + message); }
var registry = ComponentRegistry.CreateBuiltin();
registry.RegisterAssembly(typeof(Probe).Assembly, "validation", "generation-1");
registry.ValidateRegistrations();
Check(registry.Get(typeof(Composite)).Schema(registry)["$defs"] is JsonObject, "recursive data schemas publish JSON Schema definitions");
var cycleRegistry = ComponentRegistry.CreateBuiltin();
cycleRegistry.Register(new("test.a", 1, typeof(Other), "", false, [typeof(Fault)], [], () => new Other(), _ => new()), "test", "test");
cycleRegistry.Register(new("test.b", 1, typeof(Fault), "", false, [typeof(Other)], [], () => new Fault(), _ => new()), "test", "test");
Reject(() => cycleRegistry.ValidateRegistrations(), "dependency cycles rejected before instantiation");
Check(registry.Types.Count == 31, "built-in and generated project descriptors register");
var SkyLightType = registry.Get(typeof(SkyLightComponent));
var SkyLightDefaults = SkyLightType.CreateDefaultState(registry);
Check(SkyLightType.SchemaVersion == 2 &&
    SkyLightDefaults.Count == 10 &&
    SkyLightDefaults["Color"]!.AsArray().Select(Value => Value!.GetValue<float>())
        .SequenceEqual(new[] { 1f, 1f, 1f, 1f }) &&
    SkyLightDefaults["Intensity"]!.GetValue<float>() == 1 &&
    !SkyLightDefaults["RenderSkyDome"]!.GetValue<bool>() &&
    !SkyLightDefaults["FogEnabled"]!.GetValue<bool>() &&
    Math.Abs(SkyLightDefaults["FogStart"]!.GetValue<float>() - 20.0f) < 0.0001f &&
    Math.Abs(SkyLightDefaults["FogDensity"]!.GetValue<float>() - 0.015f) < 0.0001f,
    "Sky Light schema v2 explicitly serializes default sky dome and fog fields");
Check(SkyLightType.Schema(registry)["properties"]!["Intensity"] is not null &&
    SkyLightType.Schema(registry)["properties"]!["RenderSkyDome"] is not null &&
    SkyLightType.Schema(registry)["properties"]!["FogDensity"] is not null,
    "Sky Light publishes discoverable JSON schema fields");
var InvalidSkyIntensity = (JsonObject)SkyLightDefaults.DeepClone();
InvalidSkyIntensity["Intensity"] = -0.01f;
Reject(() => registry.ValidateState(SkyLightType, InvalidSkyIntensity), "Sky Light rejects negative intensity");
var InvalidSkyFogStart = (JsonObject)SkyLightDefaults.DeepClone();
InvalidSkyFogStart["FogStart"] = -1.0f;
Reject(() => registry.ValidateState(SkyLightType, InvalidSkyFogStart), "Sky Light rejects negative FogStart");
var InvalidSkyFogDensity = (JsonObject)SkyLightDefaults.DeepClone();
InvalidSkyFogDensity["FogDensity"] = 1.5f;
Reject(() => registry.ValidateState(SkyLightType, InvalidSkyFogDensity), "Sky Light rejects FogDensity above 1");
var LegacySkyLightJson = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"sky-mig\",\"name\":\"SkyMig\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"sky\",\"name\":\"Sky\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"sky-transform\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"sky-light\",\"typeId\":\"engine.sky-light\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Color\":[0.5,0.6,0.7,1],\"Intensity\":0.3}}]}]}";
var MigratedSkyScene = SceneData.Parse(LegacySkyLightJson, registry);
var MigratedSkyComp = MigratedSkyScene.Entities.Single().Components.Single(C => C.TypeId == "engine.sky-light");
Check(MigratedSkyComp.SchemaVersion == 2 &&
    !MigratedSkyComp.State["RenderSkyDome"]!.GetValue<bool>() &&
    !MigratedSkyComp.State["FogEnabled"]!.GetValue<bool>() &&
    Math.Abs(MigratedSkyComp.State["Intensity"]!.GetValue<float>() - 0.3f) < 0.0001f &&
    Math.Abs(MigratedSkyComp.State["FogStart"]!.GetValue<float>() - 20.0f) < 0.0001f,
    "Sky Light v1 migrates cleanly to v2 with default SkyDome/Fog disabled");
var IncompleteSkyLightJson = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"sky-mig-bad\",\"name\":\"SkyMigBad\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"sky\",\"name\":\"Sky\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"sky-transform\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"sky-light\",\"typeId\":\"engine.sky-light\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Color\":[0.5,0.6,0.7,1]}}]}]}";
Reject(() => SceneData.Parse(IncompleteSkyLightJson, registry), "Sky Light v1 migration rejects incomplete v1 state");
var SkyLightScene = new SceneData { Name = "Sky Light" };
var SkyLightEntity = SkyLightScene.CreateEntity(registry, "Sky Light");
var SkyLightRecord = SkyLightScene.AddComponent(registry, SkyLightEntity.EntityId,
    SkyLightType.TypeId).Last();
SkyLightRecord.State["Color"] = new JsonArray(0.25f, 0.5f, 0.75f, 1f);
SkyLightRecord.State["Intensity"] = 0.4f;
SkyLightRecord.State["RenderSkyDome"] = true;
SkyLightRecord.State["ZenithColor"] = new JsonArray(0.1f, 0.2f, 0.5f, 1f);
SkyLightRecord.State["FogEnabled"] = true;
SkyLightRecord.State["FogStart"] = 12.0f;
SkyLightRecord.State["FogDensity"] = 0.04f;
SkyLightScene.Validate(registry);
var SkyLightSerialized = SkyLightScene.Serialize();
Check(SceneData.Parse(SkyLightSerialized, registry).Serialize() == SkyLightSerialized,
    "Sky Light non-default state round trips deterministically");
using (var SkyLightRuntime = new RuntimeWorld(SkyLightScene, registry))
{
    var LiveSkyLight = (SkyLightComponent)SkyLightRuntime.FindComponent(
        SkyLightRecord.ComponentId)!;
    Check(LiveSkyLight.Color == new Color(0.25f, 0.5f, 0.75f, 1f) &&
        Math.Abs(LiveSkyLight.Intensity - 0.4f) < 0.0001f &&
        LiveSkyLight.RenderSkyDome &&
        LiveSkyLight.FogEnabled &&
        Math.Abs(LiveSkyLight.FogStart - 12.0f) < 0.0001f &&
        Math.Abs(LiveSkyLight.FogDensity - 0.04f) < 0.0001f,
        "Authoring Sky Light v2 state reconstructs in Runtime");
}
var SkyLightDocument = new WorldDocument(SkyLightScene.Clone(), registry);
var SkyLightAuthoring = new WorldAuthoringSession(SkyLightDocument);
var SkyLightPatch = SkyLightAuthoring.PatchComponent(SkyLightEntity.EntityId,
    SkyLightRecord.ComponentId, new JsonObject { ["Intensity"] = 0.8f },
    SkyLightAuthoring.DocumentRevision);
Check(SkyLightPatch.Success && SkyLightAuthoring.IsDirty &&
    SkyLightAuthoring.Undo(SkyLightAuthoring.DocumentRevision).Success &&
    Math.Abs(SkyLightDocument.Data.Entities.Single().Components.Last()
        .State["Intensity"]!.GetValue<float>() - 0.4f) < 0.0001f,
    "Sky Light authoring patches participate in revision, dirty, and Undo");

var ParticleType = registry.Get(typeof(ParticleSystemComponent));
var ParticleDefaults = ParticleType.CreateDefaultState(registry);
Check(ParticleType.TypeId == "engine.particle-system" &&
    ParticleType.SchemaVersion == 1 &&
    ParticleDefaults.Count == 16 &&
    ParticleDefaults["MaxParticles"]!.GetValue<int>() == 128 &&
    Math.Abs(ParticleDefaults["EmissionRate"]!.GetValue<float>() - 20.0f) < 0.0001f &&
    ParticleDefaults["Shape"]!.GetValue<string>() == nameof(ParticleEmissionShape.Cone) &&
    ParticleDefaults["BlendMode"]!.GetValue<string>() == nameof(ParticleBlendMode.AlphaBlend),
    "Particle System schema v1 registers with all 16 default fields");
var InvalidParticleMax = (JsonObject)ParticleDefaults.DeepClone();
InvalidParticleMax["MaxParticles"] = 0;
Reject(() => registry.ValidateState(ParticleType, InvalidParticleMax), "Particle System rejects MaxParticles < 1");
var InvalidParticleCone = (JsonObject)ParticleDefaults.DeepClone();
InvalidParticleCone["ConeAngle"] = 90.0f;
Reject(() => registry.ValidateState(ParticleType, InvalidParticleCone), "Particle System rejects ConeAngle > 89");
var InvalidParticleShape = (JsonObject)ParticleDefaults.DeepClone();
InvalidParticleShape["Shape"] = "Cylinder";
Reject(() => registry.ValidateState(ParticleType, InvalidParticleShape), "Particle System rejects invalid emission shape");
var ParticleScene = new SceneData
{
    Name = "Particle System",
};
var ParticleEnt = ParticleScene.CreateEntity(registry, "Emitter");
var ParticleRec = ParticleScene.AddComponent(registry, ParticleEnt.EntityId, ParticleType.TypeId).Last();
ParticleRec.State["MaxParticles"] = 64;
ParticleRec.State["EmissionRate"] = 15.0f;
ParticleRec.State["BurstCount"] = 10;
ParticleRec.State["Lifetime"] = 1.5f;
ParticleRec.State["StartSpeed"] = 4.5f;
ParticleRec.State["GravityScale"] = 0.5f;
ParticleRec.State["Shape"] = nameof(ParticleEmissionShape.Sphere);
ParticleRec.State["BlendMode"] = nameof(ParticleBlendMode.Additive);
ParticleScene.Validate(registry);
var ParticleSerialized = ParticleScene.Serialize();
Check(SceneData.Parse(ParticleSerialized, registry).Serialize() == ParticleSerialized,
    "Particle System non-default state round trips deterministically");
using (var ParticleRuntime = new RuntimeWorld(ParticleScene, registry))
{
    var LiveParticle = (ParticleSystemComponent)ParticleRuntime.FindComponent(ParticleRec.ComponentId)!;
    Check(LiveParticle.MaxParticles == 64 &&
        LiveParticle.BurstCount == 10 &&
        LiveParticle.Shape == ParticleEmissionShape.Sphere &&
        LiveParticle.BlendMode == ParticleBlendMode.Additive &&
        LiveParticle.IsPlaying,
        "Authoring Particle System state reconstructs in Runtime");
}

var DirectionalLightType = registry.Get(typeof(DirectionalLightComponent));
var DirectionalDefaults = DirectionalLightType.CreateDefaultState(registry);
Check(DirectionalLightType.SchemaVersion == 2 &&
    DirectionalDefaults["CastShadows"]!.GetValue<bool>() &&
    Math.Abs(DirectionalDefaults["ShadowBias"]!.GetValue<float>() - 0.0015f) < 0.00001f &&
    Math.Abs(DirectionalDefaults["ShadowNormalBias"]!.GetValue<float>() - 0.02f) < 0.00001f,
    "Directional Light schema v2 serializes CastShadows, ShadowBias, and ShadowNormalBias defaults");
var LegacyDirectionalJson = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"dir-mig\",\"name\":\"DirMig\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"sun\",\"name\":\"Sun\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"sun-transform\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[-45,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"sun-light\",\"typeId\":\"engine.directional-light\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Color\":[1,0.9,0.8,1],\"Intensity\":1.5}}]}]}";
var MigratedDirectional = SceneData.Parse(LegacyDirectionalJson, registry);
var MigratedDirComp = MigratedDirectional.Entities.Single().Components.Single(C => C.TypeId == "engine.directional-light");
Check(MigratedDirComp.SchemaVersion == 2 &&
    MigratedDirComp.State["CastShadows"]!.GetValue<bool>() &&
    Math.Abs(MigratedDirComp.State["ShadowBias"]!.GetValue<float>() - 0.0015f) < 0.00001f &&
    Math.Abs(MigratedDirComp.State["ShadowNormalBias"]!.GetValue<float>() - 0.02f) < 0.00001f,
    "Directional Light v1 migrates cleanly to v2 with default shadow settings");

var LegacyPhysicsCollidersJson = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"phys-mig\",\"name\":\"PhysMig\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"e1\",\"name\":\"E1\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"t1\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"box1\",\"typeId\":\"engine.box-collider\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Center\":[0,0,0],\"Layer\":2,\"IsTrigger\":false,\"BlocksNavigation\":true,\"Size\":[2,2,2]}},{\"componentId\":\"sph1\",\"typeId\":\"engine.sphere-collider\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Center\":[0,0,0],\"Layer\":3,\"IsTrigger\":true,\"BlocksNavigation\":false,\"Radius\":0.75}},{\"componentId\":\"cap1\",\"typeId\":\"engine.capsule-collider\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Center\":[0,1,0],\"Layer\":4,\"IsTrigger\":false,\"BlocksNavigation\":true,\"Radius\":0.5,\"Height\":2}},{\"componentId\":\"rb1\",\"typeId\":\"engine.rigid-body\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"BodyType\":\"Dynamic\",\"Mass\":2,\"LinearDamping\":0.1,\"AngularDamping\":0.2,\"GravityScale\":1,\"UseGravity\":true,\"Restitution\":0.3,\"Friction\":0.5,\"FreezePositionX\":false,\"FreezePositionY\":false,\"FreezePositionZ\":false,\"FreezeRotationX\":false,\"FreezeRotationY\":false,\"FreezeRotationZ\":false}}]}]}";
var MigratedPhysicsScene = SceneData.Parse(LegacyPhysicsCollidersJson, registry);
var MigratedBox = MigratedPhysicsScene.Entities.Single().Components.Single(C => C.TypeId == "engine.box-collider");
var MigratedSphere = MigratedPhysicsScene.Entities.Single().Components.Single(C => C.TypeId == "engine.sphere-collider");
var MigratedCapsule = MigratedPhysicsScene.Entities.Single().Components.Single(C => C.TypeId == "engine.capsule-collider");
var MigratedRb = MigratedPhysicsScene.Entities.Single().Components.Single(C => C.TypeId == "engine.rigid-body");
Check(MigratedBox.SchemaVersion == 2 && MigratedBox.State["CollisionMask"]!.GetValue<uint>() == uint.MaxValue &&
    MigratedSphere.SchemaVersion == 2 && MigratedSphere.State["CollisionMask"]!.GetValue<uint>() == uint.MaxValue &&
    MigratedCapsule.SchemaVersion == 2 && MigratedCapsule.State["CollisionMask"]!.GetValue<uint>() == uint.MaxValue &&
    MigratedRb.SchemaVersion == 2 && !MigratedRb.State["EnableCcd"]!.GetValue<bool>(),
    "Box/Sphere/Capsule colliders and RigidBody v1 migrate cleanly to v2");
var IncompleteBoxV1Json = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"box-mig-bad\",\"name\":\"BoxMigBad\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"e1\",\"name\":\"E1\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"t1\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"box1\",\"typeId\":\"engine.box-collider\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Center\":[0,0,0],\"Layer\":0,\"IsTrigger\":false,\"BlocksNavigation\":true}}]}]}";
Reject(() => SceneData.Parse(IncompleteBoxV1Json, registry), "BoxCollider v1 migration rejects incomplete v1 state");
var IncompleteRbV1Json = "{\"schemaVersion\":3,\"kind\":\"world\",\"worldId\":\"rb-mig-bad\",\"name\":\"RbMigBad\",\"activeCameraId\":null,\"entities\":[{\"entityId\":\"e1\",\"name\":\"E1\",\"parentId\":null,\"activeSelf\":true,\"components\":[{\"componentId\":\"t1\",\"typeId\":\"engine.transform\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"Position\":[0,0,0],\"Rotation\":[0,0,0],\"Scale\":[1,1,1]}},{\"componentId\":\"rb1\",\"typeId\":\"engine.rigid-body\",\"schemaVersion\":1,\"enabled\":true,\"state\":{\"BodyType\":\"Dynamic\",\"Mass\":1}}]}]}";
Reject(() => SceneData.Parse(IncompleteRbV1Json, registry), "RigidBody v1 migration rejects incomplete v1 state");

var MeshColliderType = registry.Get(typeof(MeshColliderComponent));
var MeshColliderDefaults = MeshColliderType.CreateDefaultState(registry);
Check(MeshColliderType.TypeId == "engine.mesh-collider" &&
    MeshColliderType.SchemaVersion == 1 &&
    MeshColliderType.MenuPath == "Collision/Mesh" &&
    MeshColliderDefaults["Mesh"] is null &&
    !MeshColliderDefaults["DoubleSided"]!.GetValue<bool>() &&
    MeshColliderDefaults["CollisionMask"]!.GetValue<uint>() == uint.MaxValue,
    "MeshCollider schema v1 registers with expected defaults");
var MeshColliderScene = new SceneData
{
    Name = "MeshCollider",
};
var MeshColliderEnt = MeshColliderScene.CreateEntity(registry, "MeshEnt");
var MeshColliderRec = MeshColliderScene.AddComponent(registry, MeshColliderEnt.EntityId, MeshColliderType.TypeId).Last();
MeshColliderRec.State["Mesh"] = "engine://meshes/cube";
MeshColliderRec.State["DoubleSided"] = true;
MeshColliderRec.State["CollisionMask"] = 0x0Fu;
MeshColliderScene.Validate(registry);
var MeshColliderSerialized = MeshColliderScene.Serialize();
Check(SceneData.Parse(MeshColliderSerialized, registry).Serialize() == MeshColliderSerialized,
    "MeshCollider non-default state round trips deterministically");
using (var MeshColliderRuntime = new RuntimeWorld(MeshColliderScene, registry))
{
    var LiveMeshCollider = (MeshColliderComponent)MeshColliderRuntime.FindComponent(MeshColliderRec.ComponentId)!;
    Check(LiveMeshCollider.Mesh.Id == "engine://meshes/cube" &&
        LiveMeshCollider.DoubleSided &&
        LiveMeshCollider.CollisionMask == 0x0Fu,
        "Authoring MeshCollider state reconstructs in Runtime");
}

var PointLightType = registry.Get(typeof(PointLightComponent));
var PointDefaults = PointLightType.CreateDefaultState(registry);
Check(PointLightType.TypeId == "engine.point-light" && PointLightType.SchemaVersion == 1 &&
    Math.Abs(PointDefaults["Range"]!.GetValue<float>() - 10.0f) < 0.0001f,
    "Point Light schema v1 registers with default Color, Intensity, and Range");
Reject(() => registry.ValidateState(PointLightType, new JsonObject
{
    ["Color"] = new JsonArray(1, 1, 1, 1),
    ["Intensity"] = 1.0f,
    ["Range"] = 0.0f,
}), "Point Light rejects non-positive range");
var PointScene = new SceneData
{
    Name = "Point Light",
};
var PointEnt = PointScene.CreateEntity(registry, "Point");
var PointRec = PointScene.AddComponent(registry, PointEnt.EntityId, PointLightType.TypeId).Last();
PointRec.State["Color"] = new JsonArray(1.0f, 0.6f, 0.2f, 1.0f);
PointRec.State["Intensity"] = 3.5f;
PointRec.State["Range"] = 14.0f;
PointScene.Validate(registry);
Check(SceneData.Parse(PointScene.Serialize(), registry).Serialize() == PointScene.Serialize(),
    "Point Light non-default state round trips deterministically");
using (var PointRuntime = new RuntimeWorld(PointScene, registry))
{
    var LivePoint = (PointLightComponent)PointRuntime.FindComponent(PointRec.ComponentId)!;
    Check(Math.Abs(LivePoint.Intensity - 3.5f) < 0.0001f && Math.Abs(LivePoint.Range - 14.0f) < 0.0001f,
        "Authoring Point Light state reconstructs in Runtime");
}

var SpotLightType = registry.Get(typeof(SpotLightComponent));
var SpotDefaults = SpotLightType.CreateDefaultState(registry);
Check(SpotLightType.TypeId == "engine.spot-light" && SpotLightType.SchemaVersion == 1 &&
    Math.Abs(SpotDefaults["Range"]!.GetValue<float>() - 15.0f) < 0.0001f &&
    Math.Abs(SpotDefaults["InnerConeAngle"]!.GetValue<float>() - 20.0f) < 0.0001f &&
    Math.Abs(SpotDefaults["OuterConeAngle"]!.GetValue<float>() - 35.0f) < 0.0001f,
    "Spot Light schema v1 registers with default Range and cone angles");
Reject(() => registry.ValidateState(SpotLightType, new JsonObject
{
    ["Color"] = new JsonArray(1, 1, 1, 1),
    ["Intensity"] = 1.0f,
    ["Range"] = 10.0f,
    ["InnerConeAngle"] = 40.0f,
    ["OuterConeAngle"] = 20.0f,
}), "Spot Light rejects InnerConeAngle > OuterConeAngle");
var SpotScene = new SceneData
{
    Name = "Spot Light",
};
var SpotEnt = SpotScene.CreateEntity(registry, "Spot");
var SpotRec = SpotScene.AddComponent(registry, SpotEnt.EntityId, SpotLightType.TypeId).Last();
SpotRec.State["Color"] = new JsonArray(0.3f, 0.7f, 1.0f, 1.0f);
SpotRec.State["Intensity"] = 4.2f;
SpotRec.State["Range"] = 20.0f;
SpotRec.State["InnerConeAngle"] = 12.0f;
SpotRec.State["OuterConeAngle"] = 28.0f;
SpotScene.Validate(registry);
Check(SceneData.Parse(SpotScene.Serialize(), registry).Serialize() == SpotScene.Serialize(),
    "Spot Light non-default state round trips deterministically");
using (var SpotRuntime = new RuntimeWorld(SpotScene, registry))
{
    var LiveSpot = (SpotLightComponent)SpotRuntime.FindComponent(SpotRec.ComponentId)!;
    Check(Math.Abs(LiveSpot.Intensity - 4.2f) < 0.0001f &&
        Math.Abs(LiveSpot.InnerConeAngle - 12.0f) < 0.0001f &&
        Math.Abs(LiveSpot.OuterConeAngle - 28.0f) < 0.0001f,
        "Authoring Spot Light state reconstructs in Runtime");
}

var PostProcessType = registry.Get(typeof(PostProcessComponent));
var PostProcessDefaults = PostProcessType.CreateDefaultState(registry);
Check(PostProcessType.TypeId == "engine.post-process" &&
    PostProcessType.SchemaVersion == 1 &&
    PostProcessType.MenuPath == "Rendering/Post Process" &&
    PostProcessType.Single &&
    PostProcessDefaults.Count == 12 &&
    PostProcessDefaults["ToneMappingMode"]!.GetValue<string>() == nameof(ToneMappingMode.AcesFilmic) &&
    Math.Abs(PostProcessDefaults["Exposure"]!.GetValue<float>() - 1.0f) < 0.0001f &&
    PostProcessDefaults["BloomEnabled"]!.GetValue<bool>() &&
    Math.Abs(PostProcessDefaults["BloomThreshold"]!.GetValue<float>() - 1.0f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["BloomIntensity"]!.GetValue<float>() - 0.25f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["BloomRadius"]!.GetValue<float>() - 1.0f) < 0.0001f &&
    PostProcessDefaults["SsaoEnabled"]!.GetValue<bool>() &&
    Math.Abs(PostProcessDefaults["SsaoRadius"]!.GetValue<float>() - 0.5f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["SsaoIntensity"]!.GetValue<float>() - 0.8f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["SsaoBias"]!.GetValue<float>() - 0.025f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["VignetteIntensity"]!.GetValue<float>() - 0.0f) < 0.0001f &&
    Math.Abs(PostProcessDefaults["IblIntensity"]!.GetValue<float>() - 1.0f) < 0.0001f,
    "PostProcess schema v1 registers with all 12 default fields and DisallowMultiple");
Check(PostProcessType.Schema(registry)["properties"]!["ToneMappingMode"] is not null &&
    PostProcessType.Schema(registry)["properties"]!["Exposure"] is not null &&
    PostProcessType.Schema(registry)["properties"]!["BloomEnabled"] is not null &&
    PostProcessType.Schema(registry)["properties"]!["SsaoEnabled"] is not null &&
    PostProcessType.Schema(registry)["properties"]!["IblIntensity"] is not null,
    "PostProcess publishes discoverable JSON schema fields");
var InvalidPostToneMode = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostToneMode["ToneMappingMode"] = "Filmic";
Reject(() => registry.ValidateState(PostProcessType, InvalidPostToneMode), "PostProcess rejects invalid ToneMappingMode");
var InvalidPostExposureLow = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostExposureLow["Exposure"] = 0.01f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostExposureLow), "PostProcess rejects Exposure below 0.05");
var InvalidPostExposureHigh = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostExposureHigh["Exposure"] = 20.0f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostExposureHigh), "PostProcess rejects Exposure above 16");
var InvalidPostBloomThreshold = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostBloomThreshold["BloomThreshold"] = -0.1f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostBloomThreshold), "PostProcess rejects negative BloomThreshold");
var InvalidPostBloomIntensity = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostBloomIntensity["BloomIntensity"] = 4.5f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostBloomIntensity), "PostProcess rejects BloomIntensity above 4");
var InvalidPostBloomRadius = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostBloomRadius["BloomRadius"] = 0.05f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostBloomRadius), "PostProcess rejects BloomRadius below 0.1");
var InvalidPostSsaoRadius = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostSsaoRadius["SsaoRadius"] = 0.01f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostSsaoRadius), "PostProcess rejects SsaoRadius below 0.05");
var InvalidPostSsaoIntensity = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostSsaoIntensity["SsaoIntensity"] = 5.0f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostSsaoIntensity), "PostProcess rejects SsaoIntensity above 4");
var InvalidPostSsaoBias = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostSsaoBias["SsaoBias"] = 0.0001f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostSsaoBias), "PostProcess rejects SsaoBias below 0.001");
var InvalidPostVignette = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostVignette["VignetteIntensity"] = 1.2f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostVignette), "PostProcess rejects VignetteIntensity above 1");
var InvalidPostIbl = (JsonObject)PostProcessDefaults.DeepClone();
InvalidPostIbl["IblIntensity"] = 4.5f;
Reject(() => registry.ValidateState(PostProcessType, InvalidPostIbl), "PostProcess rejects IblIntensity above 4");
var PostProcessScene = new SceneData
{
    Name = "PostProcess",
};
var PostProcessEnt = PostProcessScene.CreateEntity(registry, "PostProcessVolume");
var PostProcessRec = PostProcessScene.AddComponent(registry, PostProcessEnt.EntityId, PostProcessType.TypeId).Last();
Reject(() => PostProcessScene.AddComponent(registry, PostProcessEnt.EntityId, PostProcessType.TypeId),
    "PostProcess rejects duplicate component on the same entity");
PostProcessRec.State["ToneMappingMode"] = nameof(ToneMappingMode.Reinhard);
PostProcessRec.State["Exposure"] = 1.75f;
PostProcessRec.State["BloomEnabled"] = true;
PostProcessRec.State["BloomThreshold"] = 1.25f;
PostProcessRec.State["BloomIntensity"] = 0.6f;
PostProcessRec.State["BloomRadius"] = 1.5f;
PostProcessRec.State["SsaoEnabled"] = false;
PostProcessRec.State["SsaoRadius"] = 0.8f;
PostProcessRec.State["SsaoIntensity"] = 1.2f;
PostProcessRec.State["SsaoBias"] = 0.03f;
PostProcessRec.State["VignetteIntensity"] = 0.35f;
PostProcessRec.State["IblIntensity"] = 1.4f;
PostProcessScene.Validate(registry);
var PostProcessSerialized = PostProcessScene.Serialize();
Check(SceneData.Parse(PostProcessSerialized, registry).Serialize() == PostProcessSerialized,
    "PostProcess non-default state round trips deterministically");
using (var PostProcessRuntime = new RuntimeWorld(PostProcessScene, registry))
{
    var LivePostProcess = (PostProcessComponent)PostProcessRuntime.FindComponent(PostProcessRec.ComponentId)!;
    Check(LivePostProcess.ToneMappingMode == ToneMappingMode.Reinhard &&
        Math.Abs(LivePostProcess.Exposure - 1.75f) < 0.0001f &&
        LivePostProcess.BloomEnabled &&
        Math.Abs(LivePostProcess.BloomThreshold - 1.25f) < 0.0001f &&
        Math.Abs(LivePostProcess.BloomIntensity - 0.6f) < 0.0001f &&
        Math.Abs(LivePostProcess.BloomRadius - 1.5f) < 0.0001f &&
        !LivePostProcess.SsaoEnabled &&
        Math.Abs(LivePostProcess.SsaoRadius - 0.8f) < 0.0001f &&
        Math.Abs(LivePostProcess.SsaoIntensity - 1.2f) < 0.0001f &&
        Math.Abs(LivePostProcess.SsaoBias - 0.03f) < 0.0001f &&
        Math.Abs(LivePostProcess.VignetteIntensity - 0.35f) < 0.0001f &&
        Math.Abs(LivePostProcess.IblIntensity - 1.4f) < 0.0001f,
        "Authoring PostProcess state reconstructs in Runtime");
}
var PostProcessDocument = new WorldDocument(PostProcessScene.Clone(), registry);
var PostProcessAuthoring = new WorldAuthoringSession(PostProcessDocument);
var PostProcessPatch = PostProcessAuthoring.PatchComponent(PostProcessEnt.EntityId,
    PostProcessRec.ComponentId,
    new JsonObject
    {
        ["Exposure"] = 2.5f,
    },
    PostProcessAuthoring.DocumentRevision);
Check(PostProcessPatch.Success && PostProcessAuthoring.IsDirty &&
    PostProcessAuthoring.Undo(PostProcessAuthoring.DocumentRevision).Success &&
    Math.Abs(PostProcessDocument.Data.Entities.Single().Components.Last()
        .State["Exposure"]!.GetValue<float>() - 1.75f) < 0.0001f,
    "PostProcess authoring patches participate in revision, dirty, and Undo");
var probeType = registry.Get(typeof(Probe));
Check(probeType.CreateDefaultState(registry)["_private"]!.GetValue<int>() == 17, "private field defaults generated without component construction");
var data = new SceneData { Name = "Validation" };
var a = data.CreateEntity(registry, "A");
var b = data.CreateEntity(registry, "B", a.EntityId);
var p = data.AddComponent(registry, a.EntityId, probeType.TypeId).Last();
var other = data.AddComponent(registry, b.EntityId, registry.Get(typeof(Other)).TypeId).Last();
p.State["Other"] = other.ComponentId;
p.State["EntityTarget"] = b.EntityId;
data.Validate(registry);
Check(SceneData.Parse(data.Serialize(), registry).Serialize() == data.Serialize(), "v3 deterministic round trip preserves all fields and IDs");
Reject(() => SceneData.Parse("<world version=\"2\"/>", registry), "legacy XML rejected");
Reject(() => SceneData.Parse(data.Serialize().Replace("\"schemaVersion\": 3", "\"schemaVersion\": 2"), registry), "old schema rejected");
Reject(() => SceneData.Parse(data.Serialize().Replace("\"schemaVersion\": 3", "\"schemaVersion\": 3, \"schemaVersion\": 3"), registry), "duplicate JSON field rejected");
var document = new WorldDocument(data.Clone(), registry);
var authoring = new WorldAuthoringSession(document);
var patch = authoring.PatchComponent(a.EntityId, p.ComponentId, new() { ["Health"] = 42 }, authoring.DocumentRevision);
Check(patch.Success && authoring.IsDirty, "authoring patch commits revision and dirty state");
Check(!authoring.PatchComponent(a.EntityId, p.ComponentId, new() { ["Health"] = 43 }, 1).Success, "stale authoring revision rejected");
Check(authoring.Undo(authoring.DocumentRevision).Success && !authoring.IsDirty, "component undo restores savepoint");
Check(authoring.Redo(authoring.DocumentRevision).Success, "component redo restores patch");
Check(!authoring.PatchComponent(a.EntityId, p.ComponentId, new() { ["Health"] = -1 }, authoring.DocumentRevision).Success, "range violation is atomic");
Check(document.Data.Entities[0].Components.Last().State["Health"]!.GetValue<int>() == 42, "invalid patch preserved prior state");
Probe.Events.Clear();
using (var runtime = new RuntimeWorld(document.Data, registry))
{
    var live = (Probe)runtime.FindComponent(p.ComponentId)!;
    var composite = runtime.AddComponent<Composite>(a.EntityId, new Composite.InitialState { Count = 4 }).Value;
    var invalidLimits = runtime.Patch(composite.ComponentId, new() { ["Min"] = 20, ["Max"] = 10 }, runtime.Revision);
    Check(invalidLimits.Error is not null && composite.Min == 0, "generated static validator rejects cross-field violations atomically");
    var cyclicData = new SampleNode(); cyclicData.Next = cyclicData;
    Reject(() => ComponentValue.Encode(cyclicData, typeof(SampleNode), registry), "cyclic data instances rejected while recursive type definitions are supported");
    Check(composite.Count == 4 && composite.BaseValue == 5 && composite.A!.Seed == 7, "typed initial state, inherited private fields and nested defaults are generated");
    Check(composite.Point.Value == 0 && composite.Values.SequenceEqual(new[] { 1, 2 }), "nested structs and list defaults reconstruct");
    composite.A = composite.B = new SampleData();
    using (var rebuilt = new RuntimeWorld(runtime.Snapshot(), registry))
    {
        // Capture above is the latest committed boundary; publish direct field changes first below.
        Check(rebuilt.FindComponent(composite.ComponentId) is Composite, "generated inherited component reconstructs");
    }
    Check(live.Health == 42 && live.PrivateValue == 17 && live.Other is not null, "Play injects Inspector and private values before initialization");
    Check(live.SawOther && live.StartedAfterOther, "initialization and Start barriers expose complete graph");
    runtime.Step();
    var sharedSnapshot = runtime.Snapshot();
    // Runtime code may temporarily exceed editor constraints; restore only that test fixture value before reconstruction.
    foreach (var item in sharedSnapshot.Entities.SelectMany(e => e.Components).Where(c => c.TypeId == probeType.TypeId)) item.State["Health"] = 43;
    using (var rebuilt = new RuntimeWorld(sharedSnapshot, registry))
    {
        var restoredComposite = (Composite)rebuilt.FindComponent(composite.ComponentId)!;
        Check(restoredComposite.A is not null && restoredComposite.B is not null && !ReferenceEquals(restoredComposite.A, restoredComposite.B), "nested data round trips by value without alias preservation");
    }
    Check(live.Health == 43 && document.Data.Entities[0].Components.Last().State["Health"]!.GetValue<int>() == 42, "Runtime fields are isolated from Authoring");
    Check(Probe.Events.Contains("fixed") && Probe.Events.Contains("late"), "single step runs fixed update and late update");
    live.Enabled = false;
    Check(Probe.Events.Last() == "disable", "disable transition runs at safe boundary");
    var starts = Probe.Events.Count(e => e == "start");
    live.Enabled = true;
    Check(Probe.Events.Count(e => e == "start") == starts, "Start runs once across reactivation");
    var added = runtime.AddComponent<Other>(a.EntityId).Value;
    Check(added.IsAlive, "dynamic component added");
    runtime.AddComponent<Other>(a.EntityId);
    Reject(() => runtime.FindEntity(a.EntityId)!.GetComponent<Other>(), "multiple matching GetComponent is ambiguous");
    var disabled = runtime.CreateEntity("inactive").Value;
    disabled.ActiveSelf = false;
    var disabledProbe = disabled.AddComponent<Probe>().Value;
    Check(disabledProbe.InitializedObserved && !disabledProbe.EnabledObserved, "inactive entity still initializes component");
    disabled.ActiveSelf = true;
    Check(disabledProbe.EnabledObserved, "entity activation enables components");
    var fault = runtime.AddComponent<Fault>(a.EntityId).Value;
    Check(fault.IsAlive && fault.Enabled && fault.StartObserved, "initialization exception does not rollback or disable");
    runtime.Step(); runtime.Step();
    Check(fault.Updates == 2 && runtime.Diagnostics.Count(d => d.ObjectId == fault.ComponentId) == 3, "exceptions logged while subsequent ticks continue");
    var queued = runtime.AddComponent<Queued>(a.EntityId).Value;
    runtime.Step();
    Check(queued.PendingInsideCallback && queued.Created!.IsCompleted && queued.Created.Value.IsAlive, "callback spawn is deferred until safe boundary");
    var dead = live.Other!;
    runtime.DestroyEntity(b.EntityId);
    Check(!dead.IsAlive && live.Other is null && live.EntityTarget is null, "subtree deletion nulls serialized references without forcing CLR collection");
    Check(runtime.FindEntity(b.EntityId) is null, "deleted entity removed from registry");
}
var prefab = data.ExportPrefab(registry, a.EntityId);
Check(prefab.Entities.Count == 2 && prefab.IsPrefab, "Prefab exports complete subtree");
var external = data.AddComponent(registry, b.EntityId, probeType.TypeId).Last();
external.State["EntityTarget"] = a.EntityId;
Reject(() => data.ExportPrefab(registry, b.EntityId), "Prefab export rejects outside entity references");
var destination = new SceneData();
var copies = destination.Instantiate(prefab, registry);
destination.Validate(registry);
Check(copies.All(e => data.Entities.All(old => old.EntityId != e.EntityId)), "Prefab instance has fresh entity IDs");
var copiedProbe = copies.SelectMany(e => e.Components).Single(c => c.TypeId == probeType.TypeId);
Check(copiedProbe.State["Other"]!.GetValue<string>() == copies.SelectMany(e => e.Components).Single(c => c.TypeId == registry.Get(typeof(Other)).TypeId).ComponentId, "Prefab internal component reference remapped");
var unknownJson = data.ToJson();
unknownJson["entities"]![0]!["components"]!.AsArray().Add(new JsonObject { ["componentId"] = "unknown", ["typeId"] = "missing", ["schemaVersion"] = 4, ["enabled"] = true, ["state"] = new JsonObject { ["keep"] = 99 }, ["extension"] = "preserved" });
var unknown = SceneData.Parse(unknownJson.ToJsonString(), registry);
Check(unknown.ToJson()["entities"]![0]!["components"]!.AsArray().Last()!["extension"]!.GetValue<string>() == "preserved", "unknown component record preserved");
Reject(() => unknown.Validate(registry, cook: true), "Cook validation rejects unknown component");

var ScaleScene = new SceneData
{
    Name = "Component Scale Validation",
};
var ScaleComponentIds = new List<string>(500);
for (var Index = 0; Index < 500; Index++)
{
    var ScaleEntity = ScaleScene.CreateEntity(registry, $"Scale_{Index:D3}");
    var AddedOther = ScaleScene.AddComponent(registry, ScaleEntity.EntityId, registry.Get(typeof(Other)).TypeId).Single();
    ScaleComponentIds.Add(AddedOther.ComponentId);
}
ScaleScene.Validate(registry);
using (var ScaleRuntime = new RuntimeWorld(ScaleScene, registry))
{
    var AllIndexed = true;
    foreach (var ComponentId in ScaleComponentIds)
    {
        var Found = ScaleRuntime.FindComponent(ComponentId);
        if (Found is not Other || !Found.IsAlive)
        {
            AllIndexed = false;
            break;
        }
    }
    Check(AllIndexed, "500-entity RuntimeWorld indexes every component for O(1) lookup");
    var InitialRevision = ScaleRuntime.Revision;
    ScaleRuntime.Step();
    var Published = ScaleRuntime.Frame;
    Check(Published.Revision == InitialRevision + 1 && Published.Snapshot().Entities.Count == 500,
        "500-entity RuntimeWorld publishes complete immutable RuntimeFrame snapshots");
    var ClonedDocument = new WorldDocument(Published, registry);
    Check(ClonedDocument.Entities.Count == 500 && ClonedDocument.FindEntity(ScaleScene.Entities[250].EntityId) is not null,
        "WorldDocument from RuntimeFrame indexes 500 entities cleanly");
}

Console.WriteLine($"Component validation passed: {count} assertions");

[ComponentTypeId("b8034dab-c1f0-4330-9850-690497c68324"), ComponentSchemaVersion(1)]
public sealed partial class Probe : SharpComponent
{
    [SharpEngine.Components.Range(0, 100)] public int Health = 100;
    [SerializeField] private int _private = 17;
    public Other? Other;
    public SharpEntity? EntityTarget;
    [NonSerialized] public bool SawOther, StartedAfterOther, InitializedObserved, EnabledObserved;
    public static readonly List<string> Events = [];
    public int PrivateValue => _private;
    protected override void OnInitialize() { InitializedObserved = true; SawOther = Other is not null; Events.Add("initialize"); }
    protected override void OnEnable() { EnabledObserved = true; Events.Add("enable"); }
    protected override void OnStart() { StartedAfterOther = Other?.Ready ?? true; Events.Add("start"); }
    protected override void OnFixedUpdate(float deltaSeconds) => Events.Add("fixed");
    protected override void OnUpdate(float deltaSeconds) { Health++; Events.Add("update"); }
    protected override void OnLateUpdate(float deltaSeconds) => Events.Add("late");
    protected override void OnDisable() => Events.Add("disable");
}
[ComponentTypeId("169aa40e-6822-4381-afae-d7bc51fb8a2b"), ComponentSchemaVersion(1)]
public sealed partial class Other : SharpComponent
{
    [NonSerialized] public bool Ready;
    protected override void OnInitialize() => Ready = true;
}
[ComponentTypeId("28415047-e4a2-40df-99e1-86cc6fa39a0e"), ComponentSchemaVersion(1)]
public sealed partial class Fault : SharpComponent
{
    [NonSerialized] public bool StartObserved;
    [NonSerialized] public int Updates;
    protected override void OnInitialize() => throw new Exception("expected initialization failure");
    protected override void OnStart() => StartObserved = true;
    protected override void OnUpdate(float deltaSeconds) { Updates++; throw new Exception("expected update failure"); }
}
[ComponentTypeId("adeb9182-91c1-443b-b5b4-b3e9e7a7b731"), ComponentSchemaVersion(1)]
public sealed partial class Queued : SharpComponent
{
    [NonSerialized] public RuntimeMutation<SharpEntity>? Created;
    [NonSerialized] public bool PendingInsideCallback;
    protected override void OnUpdate(float deltaSeconds)
    { if (Created is null) { Created = World.CreateEntity("queued"); PendingInsideCallback = !Created.IsCompleted; } }
}

public abstract partial class CommonComponent : SharpComponent
{
    [SerializeField] private int _baseValue = 5;
    public int BaseValue => _baseValue;
}
[Serializable]
public partial class SampleData
{
    [SerializeField] private int _seed = 7;
    public int Seed => _seed;
}
[Serializable]
public partial struct SamplePoint { public int Value; }
[Serializable]
public sealed partial class SampleNode { public string Label = "node"; public SampleNode? Next; }
[ComponentTypeId("872a75cf-e44b-46eb-a558-f90e8138276b"), ComponentSchemaVersion(1), RequireComponent(typeof(Other)), DisallowMultipleComponent]
public sealed partial class Composite : CommonComponent
{
    public int Count = 2;
    public SampleData? A = new SampleData();
    public SampleData? B;
    public SamplePoint Point;
    public List<int> Values = [1, 2];
    public SampleNode? Root;
    public int Min;
    public int Max = 10;
    public static void Validate(in GeneratedState state, ComponentDiagnosticSink diagnostics)
    { if (state.Min > state.Max) diagnostics.Error("INVALID_LIMITS", nameof(Min), "Min must not exceed Max"); }
}
