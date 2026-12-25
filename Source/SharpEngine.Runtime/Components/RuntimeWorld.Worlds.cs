using System.Text.Json.Nodes;
using SharpEngine.SaveGame;
using SharpEngine.Worlds;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    public string WorldId
    {
        get
        {
            CheckThread();
            return Frame.AuthoritativeScene.WorldId;
        }
    }

    public ISaveGameRuntime SaveGame
    {
        get
        {
            CheckThread();
            return Instance.SaveGame;
        }
    }

    public bool HasPendingWorldTransition
    {
        get
        {
            CheckThread();
            return Instance.HasPendingWorldTransition;
        }
    }

    public WorldTransitionRequest RequestLoadWorld(
        string WorldIdOrPath,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        CheckThread();
        return Instance.RequestLoadWorld(WorldIdOrPath, ClearRuntimeUi, StopAllAudio);
    }

    public WorldTransitionRequest RequestLoadWorld(
        SceneData Scene,
        ComponentRegistry? Registry = null,
        string? SourcePath = null,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        CheckThread();
        return Instance.RequestLoadWorld(
            Scene,
            Registry ?? this.Registry,
            SourcePath,
            ClearRuntimeUi,
            StopAllAudio);
    }

    public SaveGameDocument SaveWorldState(
        string SlotId,
        JsonObject Payload,
        JsonObject? Metadata = null,
        bool IncludeSceneSnapshot = false)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(Payload);
        var CurrentScene = Snapshot();
        var SceneSnapshotJson = IncludeSceneSnapshot ? CurrentScene.ToJson() : null;
        return Instance.SaveGame.Save(
            SlotId,
            CurrentScene.WorldId,
            Payload,
            Metadata,
            SceneSnapshotJson);
    }
}
