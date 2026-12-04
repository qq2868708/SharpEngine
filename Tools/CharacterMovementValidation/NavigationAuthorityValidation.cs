using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.CharacterMovement;
using SharpEngine.Components;

namespace CharacterMovementValidation;

internal static class NavigationAuthorityValidation
{
    internal static void Run(ComponentRegistry Registry, Action<bool, string> Check)
    {
        ValidateBlockingAuthority(Registry, Check);
        ValidateCharacterNavigationComposition(Registry, Check);
    }

    private static void ValidateBlockingAuthority(ComponentRegistry Registry, Action<bool, string> Check)
    {
        var Scene = new SceneData();
        var Surface = Scene.CreateEntity(Registry, "Surface");
        var SurfaceComponent = Scene.AddComponent(Registry, Surface.EntityId, "engine.nav-surface").Single();
        var Agent = Scene.CreateEntity(Registry, "Navigation authority probe");
        Scene.AddComponent(Registry, Agent.EntityId, "engine.nav-agent", new JsonObject
        {
            ["Surface"] = SurfaceComponent.ComponentId,
            ["Destination"] = new JsonArray(4f, 0f, 0f),
            ["HasDestination"] = true,
        });
        Scene.AddComponent(Registry, Agent.EntityId, Registry.Get(typeof(ProbeMovementAuthorityComponent)).TypeId);
        using var World = new RuntimeWorld(Scene, Registry);
        var Entity = World.FindEntity(Agent.EntityId)!;
        var Authority = Entity.GetComponent<ProbeMovementAuthorityComponent>()!;
        var Transform = Entity.GetComponent<TransformComponent>()!;
        World.Step();
        Check(Transform.Position == Vector3.Zero && World.Navigation.Agents.Single().Code == "NAV_MOVEMENT_AUTHORITY",
            "Navigation cannot move an entity owned by an active movement authority");
        World.Step();
        Check(Transform.Position == Vector3.Zero && World.Diagnostics.Count == 0,
            "Suspended navigation stays stable without recurring error diagnostics");
        Authority.Enabled = false;
        World.Step();
        Check(Transform.Position.X > 0 && World.Navigation.Agents.Single().Status == NavAgentStatus.Moving,
            "Disabling the authority lets navigation resume and replan");
        var Before = Transform.Position;
        Authority.Enabled = true;
        Check(World.Navigation.Agents.Single().Code == "NAV_MOVEMENT_AUTHORITY",
            "Published activation changes immediately expose navigation ownership");
        World.Step();
        Check(Transform.Position == Before, "Re-enabling the authority stops navigation writes again");
        World.RemoveComponent(Entity.EntityId, Authority.ComponentId);
        World.Step();
        Check(Transform.Position.X > Before.X, "Removing the authority restores standalone NavAgent movement");
    }

    private static void ValidateCharacterNavigationComposition(ComponentRegistry Registry, Action<bool, string> Check)
    {
        var Scene = new SceneData
        {
            WorldId = "validation://character-navigation",
            Name = "Character Navigation Composition",
        };
        var Floor = Scene.CreateEntity(Registry, "Floor");
        Scene.AddComponent(Registry, Floor.EntityId, "engine.box-collider", new JsonObject
        {
            ["Size"] = new JsonArray(40, 1, 40),
            ["Center"] = new JsonArray(0, -0.5f, 0),
        });
        var SurfaceEntity = Scene.CreateEntity(Registry, "Surface");
        var SurfaceComponent = Scene.AddComponent(Registry, SurfaceEntity.EntityId, "engine.nav-surface", new JsonObject
        {
            ["Size"] = new JsonArray(30, 30),
        }).Single();

        var CharacterEntity = Scene.CreateEntity(Registry, "Navigating Character");
        Scene.AddComponent(Registry, CharacterEntity.EntityId, "engine.ai-controller", new JsonObject
        {
            ["ControlledEntity"] = CharacterEntity.EntityId,
        });
        Scene.AddComponent(Registry, CharacterEntity.EntityId, "engine.capsule-collider", new JsonObject
        {
            ["Radius"] = 0.35f,
            ["Height"] = 1.8f,
            ["Center"] = new JsonArray(0, 0.9f, 0),
        });
        Scene.AddComponent(Registry, CharacterEntity.EntityId, CharacterMovementIds.WalkingMode);
        Scene.AddComponent(Registry, CharacterEntity.EntityId, CharacterMovementIds.FallingMode);
        Scene.AddComponent(Registry, CharacterEntity.EntityId, CharacterMovementIds.CharacterMovement);
        var AgentRecord = Scene.AddComponent(Registry, CharacterEntity.EntityId, "engine.nav-agent", new JsonObject
        {
            ["Surface"] = SurfaceComponent.ComponentId,
            ["Radius"] = 0.3f,
            ["Height"] = 1.8f,
            ["Speed"] = 3f,
            ["StoppingDistance"] = 0.1f,
            ["Destination"] = new JsonArray(4f, 0f, 0f),
            ["HasDestination"] = true,
        }).Single();
        Scene.Validate(Registry);

        using var World = new RuntimeWorld(Scene, Registry);
        var Entity = World.FindEntity(CharacterEntity.EntityId)!;
        var Transform = Entity.GetComponent<TransformComponent>()!;
        var Controller = Entity.GetComponent<AiControllerComponent>()!;
        var Character = Entity.GetComponent<CharacterMovementComponent>()!;
        var NavAgent = Entity.GetComponent<NavAgentComponent>()!;

        World.Step();
        var FirstObservation = World.Navigation.Agents.Single();
        var FirstFrame = World.Frame.Get<CharacterMovementFrameState>(Character.ComponentId)!.ToJson();
        Check(FirstObservation.Status == NavAgentStatus.Moving &&
            FirstObservation.Code == "NAV_MOVING" &&
            Transform.Position.X > 0 &&
            Character.IsGrounded &&
            Character.LinearVelocity.X > 0 &&
            FirstFrame["navigationSourceComponentId"]?.GetValue<string>() == AgentRecord.ComponentId,
            $"NavAgent path intent drives CharacterMovementComponent as single Transform writer: status={FirstObservation.Status}, code={FirstObservation.Code}, pos={Transform.Position}, grounded={Character.IsGrounded}, vel={Character.LinearVelocity}, navSrc={FirstFrame["navigationSourceComponentId"]?.ToJsonString()}, charCode={FirstFrame["code"]?.ToJsonString()}, charMsg={FirstFrame["message"]?.ToJsonString()}");

        var Arrived = false;
        for (var Step = 0; Step < 240; Step++)
        {
            World.Step();
            var Observation = World.Navigation.Agents.Single();
            if (Observation.Status == NavAgentStatus.Arrived)
            {
                Arrived = true;
                break;
            }
        }
        Check(Arrived &&
            World.Navigation.Agents.Single().Code == "NAV_ARRIVED" &&
            MathF.Abs(Transform.Position.X - 4f) <= 0.12f,
            $"CharacterMovement driven by NavAgent must arrive smoothly within stopping distance: pos={Transform.Position}");

        NavAgent.Destination = new Vector3(8f, 0f, 0f);
        Controller.SetMoveInput(new Vector2(0, 1));
        var BeforeOverride = Transform.Position;
        World.Tick(0.15f);
        var OverrideFrame = World.Frame.Get<CharacterMovementFrameState>(Character.ComponentId)!.ToJson();
        Check(Transform.Position.Z > BeforeOverride.Z + 0.01f &&
            OverrideFrame["navigationSourceComponentId"] is null,
            "Controller movement input takes priority over NavAgent intent while active");

        Controller.SetMoveInput(Vector2.Zero);
        World.Step();
        Check(World.Navigation.Agents.Single().Status == NavAgentStatus.Moving &&
            World.Navigation.Agents.Single().Code == "NAV_MOVING",
            "Releasing controller input resumes navigation intent toward Destination");

        Character.AcceptNavigationIntent = false;
        Check(World.Navigation.Agents.Single().Code == "NAV_MOVEMENT_AUTHORITY",
            "Disabling AcceptNavigationIntent immediately restores NAV_MOVEMENT_AUTHORITY ownership status");
        var SuspendedPosition = Transform.Position;
        for (var Step = 0; Step < 20; Step++)
        {
            World.Step();
        }
        Check(Vector3.Distance(Transform.Position, SuspendedPosition) <= 0.25f &&
            World.Navigation.Agents.Single().Code == "NAV_MOVEMENT_AUTHORITY",
            "Suspended navigation stops feeding new intent into CharacterMovementComponent");

        Character.AcceptNavigationIntent = true;
        World.Step();
        Check(World.Navigation.Agents.Single().Status == NavAgentStatus.Moving,
            "Re-enabling AcceptNavigationIntent resumes CharacterMovement navigation composition");

        NavAgent.HasDestination = false;
        World.Step();
        Check(World.Navigation.Agents.Single().Code == "NAV_IDLE",
            "Clearing HasDestination clears navigation intent and settles to NAV_IDLE");
    }
}
