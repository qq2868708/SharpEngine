using System.Diagnostics;
using SharpEngine.Components;
using SharpEngine.World;

internal static class AuthoringPerformanceValidation
{
    internal static void Run(Action<bool, string> Check)
    {
        var Registry = ComponentRegistry.CreateBuiltin();
        var Data = new SceneData
        {
            WorldId = "authoring-scale-fixture",
            Name = "Authoring Scale Fixture",
        };
        string? ParentId = null;
        var EntityIds = new List<string>(500);
        for (var Index = 0; Index < 500; Index++)
        {
            var Entity = Data.CreateEntity(Registry, $"Entity_{Index:D3}", Index % 5 == 0 ? null : ParentId);
            var Transform = Entity.Components[0];
            Transform.State["Position"] = new System.Text.Json.Nodes.JsonArray(Index * 1.5f, Index % 7, -Index * 0.25f);
            EntityIds.Add(Entity.EntityId);
            if (Index % 5 == 0)
            {
                ParentId = Entity.EntityId;
            }
        }

        Data.Validate(Registry);
        var Document = new WorldDocument(Data, Registry);
        var Session = new WorldAuthoringSession(Document);
        Check(!Session.IsDirty, "500-entity authoring session must start clean");

        var Warmed = Session.IsDirty;
        Check(!Warmed, "Warmup read of 500-entity IsDirty must be clean");

        var AllocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var Started = Stopwatch.GetTimestamp();
        var AnyDirty = false;
        for (var Iteration = 0; Iteration < 5000; Iteration++)
        {
            AnyDirty |= Session.IsDirty;
        }
        var ElapsedMilliseconds = Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
        var AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - AllocatedBefore;
        Console.WriteLine($"[AuthoringPerformance] 500 entities x 5000 IsDirty reads: {AllocatedBytes} bytes, {ElapsedMilliseconds:0.###} ms");
        Check(!AnyDirty && AllocatedBytes < 1024,
            $"5000 unchanged 500-entity IsDirty reads must allocate under 1024 bytes: actual={AllocatedBytes}");

        var TargetId = EntityIds[250];
        var Target = Document.FindEntity(TargetId)!;
        var OriginalTransform = new WorldLocalTransform(Target.Position, Target.Rotation, Target.Scale);
        var EditedTransform = new WorldLocalTransform(new WorldVector3(42f, 3f, -7f), Target.Rotation, Target.Scale);

        var FirstEdit = Session.SetTransform(new WorldTransformRequest(TargetId, EditedTransform, Session.DocumentRevision));
        Check(FirstEdit.Success && Session.IsDirty, "Editing an entity must mark the 500-entity session dirty");
        Session.MarkSavepoint();
        Check(!Session.IsDirty && Session.SavepointRevision == Session.DocumentRevision,
            "MarkSavepoint must clear dirty on a 500-entity session");

        var SecondEdit = Session.SetTransform(new WorldTransformRequest(TargetId, OriginalTransform, Session.DocumentRevision));
        Check(SecondEdit.Success && Session.IsDirty, "Moving away from the savepoint transform must mark dirty");
        var Undone = Session.Undo(Session.DocumentRevision);
        Check(Undone.Success && !Session.IsDirty, "Undo back to saved content must clear dirty");
        var Redone = Session.Redo(Session.DocumentRevision);
        Check(Redone.Success && Session.IsDirty, "Redo away from saved content must restore dirty");
        var RestoredByEdit = Session.SetTransform(new WorldTransformRequest(TargetId, EditedTransform, Session.DocumentRevision));
        Check(RestoredByEdit.Success && !Session.IsDirty,
            "Editing a property back to exact savepoint content must clear dirty cleanly");
    }
}
