using System.Diagnostics;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Networking;

internal static class ReplicationScaleValidation
{
    internal static void Run(Action<bool, string> Check)
    {
        var Registry = ComponentRegistry.CreateBuiltin();
        var Schema = new NetworkSchemaCatalog();
        Schema.RegisterComponent(new NetworkComponentDescriptor("engine.transform", 1,
        [
            new NetworkPropertyDescriptor("transform.position", "Position", Reliability: NetworkReliability.UnreliableSequenced),
            new NetworkPropertyDescriptor("transform.rotation", "Rotation", Reliability: NetworkReliability.UnreliableSequenced),
            new NetworkPropertyDescriptor("transform.scale", "Scale"),
        ]));

        var Scene = new SceneData
        {
            WorldId = "replication-scale-fixture",
            Name = "Replication Scale Fixture",
        };
        var EntityIds = new List<string>(500);
        for (var Index = 0; Index < 500; Index++)
        {
            var Entity = new EntityRecord
            {
                EntityId = $"entity-{Index:D3}",
                Name = $"Entity {Index:D3}",
            };
            Entity.Components.Add(new ComponentRecord
            {
                ComponentId = $"transform-{Index:D3}",
                TypeId = "engine.transform",
                SchemaVersion = 1,
                State = new JsonObject
                {
                    ["Position"] = new JsonArray(Index, 0, 0),
                    ["Rotation"] = new JsonArray(0, 0, 0),
                    ["Scale"] = new JsonArray(1, 1, 1),
                },
            });
            Scene.Entities.Add(Entity);
            EntityIds.Add(Entity.EntityId);
        }
        Scene.Validate(Registry);

        using var Server = new DedicatedServerSession(Scene, Registry, Schema);
        const int ClientCount = 16;
        var Replicas = new NetworkReplicaState[ClientCount];
        var Baselines = new NetworkReplicationBaseline[ClientCount];
        for (var ClientIndex = 0; ClientIndex < ClientCount; ClientIndex++)
        {
            var Replica = new NetworkReplicaState(Schema);
            var Initial = Server.BuildSnapshot();
            Check(Initial.IsFull && Initial.Revision == Server.World.Revision,
                "Scale test initial snapshots must be full snapshots");
            Replica.Apply(new JsonObject
            {
                ["schemaVersion"] = NetworkProtocol.SchemaVersion,
                ["snapshotId"] = 1UL,
                ["baselineId"] = 0UL,
                ["serverTick"] = Server.ServerTick,
                ["snapshot"] = Initial.ToJson(),
            });
            Replicas[ClientIndex] = Replica;
            Baselines[ClientIndex] = Initial.CreateBaseline();
        }
        Check(Server.Replication.PreparedFrameBuildCount == 1,
            $"Building initial full snapshots for 16 clients must prepare the RuntimeFrame only once: actual={Server.Replication.PreparedFrameBuildCount}");

        for (var MutatedIndex = 0; MutatedIndex < 5; MutatedIndex++)
        {
            var Transform = Server.World.FindComponent($"transform-{MutatedIndex * 100:D3}")!;
            var Patch = Server.World.Patch(Transform.ComponentId, new JsonObject
            {
                ["Position"] = new JsonArray(900 + MutatedIndex, 1, -2),
            }, Server.World.Revision);
            _ = Patch.Value;
        }
        var TickFrame = Server.Tick(RuntimeWorld.FixedDeltaSeconds);
        Check(TickFrame.RuntimeFrame.Revision == Server.World.Revision,
            "Authoritative server tick must publish the updated RuntimeFrame");

        var Started = Stopwatch.GetTimestamp();
        for (var ClientIndex = 0; ClientIndex < ClientCount; ClientIndex++)
        {
            var Delta = Server.BuildSnapshot(Baselines[ClientIndex]);
            var DeltaJson = Delta.ToJson();
            Check(!Delta.IsFull &&
                DeltaJson["spawned"]!.AsArray().Count == 0 &&
                DeltaJson["destroyed"]!.AsArray().Count == 0 &&
                DeltaJson["updated"]!.AsArray().Count == 5,
                "Multi-client scale delta must report only the 5 changed entities");
            Replicas[ClientIndex].Apply(new JsonObject
            {
                ["schemaVersion"] = NetworkProtocol.SchemaVersion,
                ["snapshotId"] = 2UL,
                ["baselineId"] = 1UL,
                ["serverTick"] = TickFrame.ServerTick,
                ["snapshot"] = DeltaJson,
            });
            Baselines[ClientIndex] = Delta.CreateBaseline();
        }
        var ElapsedMilliseconds = Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
        Console.WriteLine($"[ReplicationScale] 500 entities x 16 clients (5 mutated): {ElapsedMilliseconds:0.###} ms");
        Check(Server.Replication.PreparedFrameBuildCount == 2,
            $"Building 16 client deltas from the same tick must reuse one PreparedReplicationFrame: actual={Server.Replication.PreparedFrameBuildCount}");

        var ReferenceJson = Replicas[0].ToJson().ToJsonString();
        for (var ClientIndex = 1; ClientIndex < ClientCount; ClientIndex++)
        {
            Check(Replicas[ClientIndex].ToJson().ToJsonString() == ReferenceJson,
                "Every client replica must converge identically across all 500 entities");
        }
        var EntitiesArray = Replicas[ClientCount - 1].ToJson()["entities"]!.AsArray();
        Check(EntitiesArray.Count == 500 &&
            MathF.Abs(EntitiesArray[0]!["components"]![0]!["state"]!["transform.position"]![0]!.GetValue<float>() - 900f) < 0.001f &&
            MathF.Abs(EntitiesArray[400]!["components"]![0]!["state"]!["transform.position"]![0]!.GetValue<float>() - 904f) < 0.001f,
            "Converged replica must match mutated entity positions");

        var RelevantIds = new HashSet<string>(EntityIds.Take(50), StringComparer.Ordinal);
        var FilteredDelta = Server.BuildSnapshot(Baselines[0], RelevantIds);
        var FilteredJson = FilteredDelta.ToJson();
        Check(FilteredJson["destroyed"]!.AsArray().Count == 450 &&
            FilteredJson["spawned"]!.AsArray().Count == 0 &&
            FilteredJson["updated"]!.AsArray().Count == 0 &&
            Server.Replication.PreparedFrameBuildCount == 2,
            "Relevancy-filtered delta on the same RuntimeFrame must reuse the shared prepared frame and emit 450 destroyed entities");
        Replicas[0].Apply(new JsonObject
        {
            ["schemaVersion"] = NetworkProtocol.SchemaVersion,
            ["snapshotId"] = 3UL,
            ["baselineId"] = 2UL,
            ["serverTick"] = TickFrame.ServerTick,
            ["snapshot"] = FilteredJson,
        });
        var FilteredBaseline = FilteredDelta.CreateBaseline();
        var RestoredDelta = Server.BuildSnapshot(FilteredBaseline);
        var RestoredJson = RestoredDelta.ToJson();
        Check(RestoredJson["spawned"]!.AsArray().Count == 450 &&
            RestoredJson["destroyed"]!.AsArray().Count == 0 &&
            Server.Replication.PreparedFrameBuildCount == 2,
            "Restoring full relevancy on the same RuntimeFrame must respawn the 450 filtered entities");
        Replicas[0].Apply(new JsonObject
        {
            ["schemaVersion"] = NetworkProtocol.SchemaVersion,
            ["snapshotId"] = 4UL,
            ["baselineId"] = 3UL,
            ["serverTick"] = TickFrame.ServerTick,
            ["snapshot"] = RestoredJson,
        });
        Check(Replicas[0].ToJson()["entities"]!.AsArray().Count == 500,
            "Client replica after relevancy restore must hold all 500 entities");
    }
}
