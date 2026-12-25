using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Physics;
using SharpEngine.Spatial;

namespace ArenaSlice.Runtime;

[ComponentTypeId("a5e4a101-7c2b-4d9f-8e14-3b6c9d2e5f01")]
[ComponentSchemaVersion(1)]
[AddComponentMenu("Arena/Arena Game Controller")]
public sealed partial class ArenaGameController : SharpComponent
{
    public string GoalEntityId = "goal-zone";
    public string PatrolAgentEntityId = "arena-patrol-bot";
    public AssetRef<AudioClipAsset> ScoreClip;
    [Range(1, 100)]
    public int TargetScore = 1;

    private int ScoreValue;
    private int CollisionCountValue;
    private int TriggerCountValue;
    private int ChimePlayCountValue;
    private string LastCollisionEntityIdValue = string.Empty;
    private string LastTriggerEntityIdValue = string.Empty;
    private ArenaHudViewModel? AttachedHud;

    public int Score
    {
        get
        {
            return ScoreValue;
        }
    }

    public int CollisionCount
    {
        get
        {
            return CollisionCountValue;
        }
    }

    public int TriggerCount
    {
        get
        {
            return TriggerCountValue;
        }
    }

    public int ChimePlayCount
    {
        get
        {
            return ChimePlayCountValue;
        }
    }

    public string LastCollisionEntityId
    {
        get
        {
            return LastCollisionEntityIdValue;
        }
    }

    public string LastTriggerEntityId
    {
        get
        {
            return LastTriggerEntityIdValue;
        }
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.TargetScore < 1)
        {
            Diagnostics.Error("ARENA_TARGET_SCORE_INVALID", nameof(TargetScore),
                "TargetScore must be at least 1");
        }
    }

    public void AttachHud(ArenaHudViewModel? ViewModel)
    {
        AttachedHud = ViewModel;
        RefreshHud();
    }

    protected override void OnStart()
    {
        RefreshHud();
    }

    protected override void OnFixedUpdate(float DeltaSeconds)
    {
        RefreshHud();
    }

    protected override void OnCollisionEnter(CollisionEvent Event)
    {
        CollisionCountValue++;
        LastCollisionEntityIdValue = Event.OtherEntityId;
        RefreshHud();
    }

    protected override void OnTriggerEnter(TriggerEvent Event)
    {
        TriggerCountValue++;
        LastTriggerEntityIdValue = Event.OtherEntityId;
        var MatchesGoal = string.IsNullOrWhiteSpace(GoalEntityId) ||
            string.Equals(Event.OtherEntityId, GoalEntityId, StringComparison.Ordinal);
        if (MatchesGoal)
        {
            ScoreValue++;
            TriggerScoreAudio();
        }
        RefreshHud();
    }

    private void TriggerScoreAudio()
    {
        var ClipId = ScoreClip.Id;
        if (string.IsNullOrWhiteSpace(ClipId))
        {
            return;
        }

        var Emitter = FindScoreAudioSource();
        if (Emitter is not null && Emitter.IsAlive)
        {
            Emitter.PlayOneShot(ScoreClip, 1.0f);
            ChimePlayCountValue++;
            return;
        }

        var Handle = World.Audio.PlayOneShot(ClipId, Volume: 0.9f, Bus: AudioBus.Sfx);
        if (Handle.IsValid)
        {
            ChimePlayCountValue++;
        }
    }

    private AudioSourceComponent? FindScoreAudioSource()
    {
        var OwnSource = Entity.GetComponent<AudioSourceComponent>();
        if (OwnSource is not null && OwnSource.IsAlive)
        {
            return OwnSource;
        }
        if (!string.IsNullOrWhiteSpace(GoalEntityId))
        {
            var GoalEntity = World.FindEntity(GoalEntityId);
            if (GoalEntity is not null)
            {
                return GoalEntity.GetComponent<AudioSourceComponent>();
            }
        }
        return null;
    }

    private void RefreshHud()
    {
        var Hud = AttachedHud ?? ArenaSliceRuntimeModule.ActiveHudViewModel;
        if (Hud is null || !IsAlive)
        {
            return;
        }

        var DynamicBodies = 0;
        var PhysicsSnapshot = World.Physics;
        for (var Index = 0; Index < PhysicsSnapshot.Bodies.Count; Index++)
        {
            if (PhysicsSnapshot.Bodies[Index].EffectiveBodyType == RigidBodyType.Dynamic)
            {
                DynamicBodies++;
            }
        }

        var NavSummary = "AI Nav: Idle";
        var NavSnapshot = World.Navigation;
        for (var Index = 0; Index < NavSnapshot.Agents.Count; Index++)
        {
            var Agent = NavSnapshot.Agents[Index];
            var MatchesPatrol = string.IsNullOrWhiteSpace(PatrolAgentEntityId) ||
                string.Equals(Agent.EntityId, PatrolAgentEntityId, StringComparison.Ordinal);
            if (MatchesPatrol)
            {
                NavSummary = $"AI Nav: {Agent.Status} ({Agent.RemainingDistance:0.0}m)";
                break;
            }
        }

        var AudioSnapshot = World.Audio.Describe();
        Hud.UpdateTelemetry(
            ScoreValue,
            TargetScore,
            DynamicBodies,
            CollisionCountValue,
            NavSummary,
            AudioSnapshot.ActiveVoiceCount,
            ChimePlayCountValue);
    }
}
