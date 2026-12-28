using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;

namespace PocketMonsters2D.Runtime;

[ComponentTypeId("d821a4b2-5e3c-4f9b-8a22-9c6d1e5f2201")]
[ComponentSchemaVersion(1)]
[AddComponentMenu("PocketRPG/Pocket Game Driver")]
public sealed partial class PocketGameDriverComponent : SharpComponent
{
    public AssetRef<AudioClipAsset> BeepClip = new("project://audio/ui-beep");
    public AssetRef<AudioClipAsset> EncounterClip = new("project://audio/encounter-alert");
    public AssetRef<AudioClipAsset> AttackClip = new("project://audio/attack-hit");
    public AssetRef<AudioClipAsset> CaptureClip = new("project://audio/capture-success");

    private PocketGameState? BoundState;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
    }

    protected override void OnStart()
    {
        BindState();
    }

    protected override void OnDisable()
    {
        UnbindState();
    }

    protected override void OnUpdate(float DeltaSeconds)
    {
        if (BoundState is null)
        {
            BindState();
        }
        if (BoundState is null)
        {
            return;
        }

        BoundState.Tick(DeltaSeconds);
        var ViewModel = PocketMonstersRuntimeModule.ActiveViewModel;
        if (ViewModel is not null)
        {
            var AnimTick = (int)(BoundState.ElapsedSeconds * 20.0f);
            ViewModel.SyncFromState(AnimTick);
        }
    }

    private void BindState()
    {
        var State = PocketMonstersRuntimeModule.ActiveGameState;
        if (State is null || ReferenceEquals(BoundState, State))
        {
            return;
        }
        BoundState = State;
        BoundState.SoundRequested += HandleSoundRequested;
    }

    private void UnbindState()
    {
        if (BoundState is not null)
        {
            BoundState.SoundRequested -= HandleSoundRequested;
            BoundState = null;
        }
    }

    private void HandleSoundRequested(PocketSoundKind Kind)
    {
        if (!IsAlive)
        {
            return;
        }
        var Clip = Kind switch
        {
            PocketSoundKind.Encounter => EncounterClip,
            PocketSoundKind.Attack => AttackClip,
            PocketSoundKind.Capture => CaptureClip,
            _ => BeepClip,
        };
        if (!string.IsNullOrWhiteSpace(Clip.Id))
        {
            _ = World.Audio.PlayOneShot(Clip.Id, Volume: 0.8f, Bus: AudioBus.Sfx);
        }
    }
}
