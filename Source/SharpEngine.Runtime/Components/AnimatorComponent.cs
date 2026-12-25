using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Playables;
using System.Text.Json.Nodes;
using System.Numerics;

namespace SharpEngine.Components;

[ComponentTypeId("engine.animator"), ComponentSchemaVersion(3), DisallowMultipleComponent,
    AddComponentMenu("Animation/Animator")]
public sealed partial class AnimatorComponent : SharpComponent
{
    public SkeletalMeshComponent? Target;
    public AssetRef<SkeletalAnimationAsset> Clip;
    [Tooltip("Playable playhead in seconds. Seek and advancement follow the clip's loop mode.")]
    public double Time;
    public float Speed = 1;
    public bool Playing = true;
    public bool Loop = true;
    public AssetRef<AnimationStateMachineAsset> Controller;
    [Tooltip("Empty selects the initial state. A state request uses its declared blend; overriding an active blend resets it.")]
    public string StateId = "";
    public List<AnimatorParameter> Parameters = [];
    public MovementComponent? MovementSource;
    [Tooltip("Optional controller parameter bound to MovementSource speed, measured after movement evaluation.")]
    public string MovementSpeedParameter = "";

    private SkeletalMeshComponent? BoundTarget;
    private SkeletalAnimationPlayable? Playable;
    private AssetRegistry? BoundAssets;
    private int BoundGeneration;
    private string? BoundClip;
    private string? BoundMesh;
    private bool BoundLoop;
    private SkeletalPose? Pose;
    private double SampledTime = double.NaN;
    private ulong SampleCount;
    private string Status = "Idle";
    private string Code = "ANIMATOR_IDLE";
    private string? Message;
    private readonly ListPlayableOutputSink Output = new();
    private AnimatorControllerBinding? ControllerBinding;
    private string? BoundController;
    private int ControllerGeneration;
    private AssetRegistry? ControllerAssets;
    private Dictionary<string, double> EffectiveParameters = new(StringComparer.Ordinal);
    private string? TransitionId;
    private AnimationStateMachinePlayer? ControllerPlayer;
    private ulong SampledControllerRevision;
    private Matrix4x4 PendingRootDelta = Matrix4x4.Identity;
    private double PendingRootAdvance;
    private Vector3 AppliedRootTranslation;
    private bool RootApplied;
    private bool RootRedirectedByPlayer;
    private string RootCode = "ROOT_MOTION_DISABLED";
    private string? RootMessage;
    private string? RootConsumedBy;
    private readonly AnimationNotifyTracker NotifyTracker = new();
    private IReadOnlyList<AnimationNotifyEvent> CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
    private readonly List<AnimationLayerState> RuntimeLayers = new();
    private (string StateId, double? DurationOverride, string? BlendCurve)? PendingCrossFade;

    public event Action<AnimationNotifyEvent>? NotifyTriggered;

    public IReadOnlyList<AnimationNotifyEvent> FrameNotifies
    {
        get
        {
            return CurrentFrameNotifies;
        }
    }

    public string CurrentStateId
    {
        get
        {
            if (ControllerPlayer is not null)
            {
                return ControllerPlayer.StateId;
            }
            return StateId;
        }
    }

    public double NormalizedTime
    {
        get
        {
            if (ControllerPlayer is not null)
            {
                return ControllerPlayer.NormalizedTime;
            }
            if (Playable is not null && Playable.Duration > 0)
            {
                return Playable.Time / Playable.Duration;
            }
            return 0;
        }
    }

    public bool IsInTransition
    {
        get
        {
            return ControllerPlayer?.IsBlending ?? false;
        }
    }

    public IReadOnlyList<AnimationLayerState> Layers
    {
        get
        {
            return RuntimeLayers.AsReadOnly();
        }
    }

    public void SetFloat(string ParameterId, float Value)
    {
        ValidateParameterId(ParameterId);
        if (!float.IsFinite(Value))
        {
            throw new ArgumentOutOfRangeException(nameof(Value), "Animation float parameter must be finite.");
        }
        SetParameterValue(ParameterId, Value);
    }

    public float GetFloat(string ParameterId)
    {
        ValidateParameterId(ParameterId);
        return (float)GetParameterValue(ParameterId);
    }

    public void SetInt(string ParameterId, int Value)
    {
        ValidateParameterId(ParameterId);
        SetParameterValue(ParameterId, Value);
    }

    public int GetInt(string ParameterId)
    {
        ValidateParameterId(ParameterId);
        return (int)Math.Round(GetParameterValue(ParameterId));
    }

    public void SetBool(string ParameterId, bool Value)
    {
        ValidateParameterId(ParameterId);
        SetParameterValue(ParameterId, Value ? 1d : 0d);
    }

    public bool GetBool(string ParameterId)
    {
        ValidateParameterId(ParameterId);
        return GetParameterValue(ParameterId) != 0;
    }

    public void SetTrigger(string ParameterId)
    {
        ValidateParameterId(ParameterId);
        SetParameterValue(ParameterId, 1d);
    }

    public void ResetTrigger(string ParameterId)
    {
        ValidateParameterId(ParameterId);
        SetParameterValue(ParameterId, 0d);
    }

    public void CrossFade(string StateId, double? DurationOverride = null, string? BlendCurve = null)
    {
        if (Controller.Id is null)
        {
            throw new InvalidOperationException("CrossFade requires an active animation state machine controller.");
        }
        if (string.IsNullOrWhiteSpace(StateId))
        {
            throw new ArgumentException("State ID is required.", nameof(StateId));
        }
        if (ControllerPlayer is not null)
        {
            ControllerPlayer.CrossFade(StateId, DurationOverride, BlendCurve);
            this.StateId = ControllerPlayer.StateId;
            Time = ControllerPlayer.Time;
            TransitionId = ControllerPlayer.TransitionId;
            NotifyTracker.Reset();
            PendingCrossFade = null;
        }
        else
        {
            PendingCrossFade = (StateId, DurationOverride, BlendCurve);
        }
    }

    public void PlayState(string StateId, double Time = 0)
    {
        if (Controller.Id is null)
        {
            throw new InvalidOperationException("PlayState requires an active animation state machine controller.");
        }
        if (string.IsNullOrWhiteSpace(StateId))
        {
            throw new ArgumentException("State ID is required.", nameof(StateId));
        }
        if (!double.IsFinite(Time) || Time < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Time), "Animation time must be finite and nonnegative.");
        }
        PendingCrossFade = null;
        if (ControllerPlayer is not null)
        {
            ControllerPlayer.Seek(StateId, Time);
            this.StateId = ControllerPlayer.StateId;
            this.Time = ControllerPlayer.Time;
            TransitionId = ControllerPlayer.TransitionId;
            NotifyTracker.Reset();
        }
        else
        {
            this.StateId = StateId;
            this.Time = Time;
        }
    }

    public void SetLayerClip(
        string LayerId,
        string ClipId,
        float Weight = 1f,
        AnimationLayerBlendMode BlendMode = AnimationLayerBlendMode.Override,
        AnimationBoneMask? Mask = null,
        bool Loop = true,
        float Speed = 1f,
        double Time = 0,
        string? ReferenceClipId = null)
    {
        var Candidate = new AnimationLayerState(
            LayerId,
            ClipId,
            Weight,
            BlendMode,
            Mask,
            Loop,
            Speed,
            Time,
            true,
            ReferenceClipId);
        for (var Index = 0; Index < RuntimeLayers.Count; Index++)
        {
            if (string.Equals(RuntimeLayers[Index].LayerId, Candidate.LayerId, StringComparison.Ordinal))
            {
                RuntimeLayers[Index] = Candidate;
                return;
            }
        }
        RuntimeLayers.Add(Candidate);
    }

    public void SetLayerWeight(string LayerId, float Weight)
    {
        if (string.IsNullOrWhiteSpace(LayerId))
        {
            throw new ArgumentException("Layer ID is required.", nameof(LayerId));
        }
        var Trimmed = LayerId.Trim();
        for (var Index = 0; Index < RuntimeLayers.Count; Index++)
        {
            if (string.Equals(RuntimeLayers[Index].LayerId, Trimmed, StringComparison.Ordinal))
            {
                RuntimeLayers[Index].Weight = Weight;
                return;
            }
        }
        throw new KeyNotFoundException($"Unknown animation layer '{Trimmed}'.");
    }

    public bool ClearLayer(string LayerId)
    {
        if (string.IsNullOrWhiteSpace(LayerId))
        {
            return false;
        }
        var Trimmed = LayerId.Trim();
        for (var Index = 0; Index < RuntimeLayers.Count; Index++)
        {
            if (string.Equals(RuntimeLayers[Index].LayerId, Trimmed, StringComparison.Ordinal))
            {
                RuntimeLayers.RemoveAt(Index);
                return true;
            }
        }
        return false;
    }

    public void ClearLayers()
    {
        RuntimeLayers.Clear();
    }
    internal SharpEntity? RootMotionTarget
    {
        get;
        private set;
    }
    internal Matrix4x4 RootMotionDelta
    {
        get
        {
            return PendingRootDelta;
        }
    }
    internal double RootMotionAdvance
    {
        get
        {
            return PendingRootAdvance;
        }
    }
    internal SkeletalMeshComponent? RootMotionMesh
    {
        get
        {
            return BoundTarget;
        }
    }

    protected override void OnEvaluate(float DeltaSeconds)
    {
        if (DeltaSeconds == 0)
        {
            Evaluate(DeltaSeconds);
        }
    }

    internal void PrepareAnimationFrame(float DeltaSeconds) { Evaluate(DeltaSeconds); }

    private void Evaluate(float DeltaSeconds)
    {
        List<AnimationNotifyEvent>? FrameNotifyBuffer = null;
        RootMotionTarget = null;
        if (DeltaSeconds > 0)
        {
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
            PendingRootDelta = Matrix4x4.Identity;
            PendingRootAdvance = 0;
            AppliedRootTranslation = Vector3.Zero;
            RootApplied = false;
            RootRedirectedByPlayer = false;
            RootConsumedBy = null;
            RootCode = "ROOT_MOTION_DISABLED";
            RootMessage = null;
        }
        var Assets = World.Assets;
        if (BoundTarget != Target)
        {
            ReleaseTarget();
            BoundTarget = Target;
            ClearPlayable();
            Pose = null;
            ControllerBinding = null;
            ControllerPlayer = null;
            NotifyTracker.Reset();
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
        }
        Message = null;
        Status = "Idle";
        Code = "ANIMATOR_IDLE";
        if (Target is null || !Target.IsAlive)
        {
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
            Status = "Unbound";
            Code = "ANIMATOR_TARGET_MISSING";
            return;
        }
        if (!Target.Enabled || !Target.Entity.ActiveInHierarchy)
        {
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
            Target.ClearPose(this);
            Status = "Disabled";
            Code = "ANIMATOR_TARGET_DISABLED";
            return;
        }
        Target.SetPose(this, null);
        if (Clip.Id is null && Controller.Id is null)
        {
            ClearPlayable();
            Pose = null;
            ControllerPlayer = null;
            ControllerBinding = null;
            TransitionId = null;
            EffectiveParameters.Clear();
            NotifyTracker.Reset();
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
            PendingCrossFade = null;
            return;
        }
        Status = "Unavailable";
        Code = Assets is null ? "ANIMATOR_ASSETS_UNAVAILABLE" : "ANIMATOR_MESH_MISSING";
        if (Assets is null || Target.Mesh.Id is null)
        {
            return;
        }
        try
        {
            var Generation = AnimatorContent.Generation(Assets);
            var ClipId = Clip.Id;
            var ClipLoop = Loop;
            var RootFromTime = Time;
            var RootAdvance = 0d;
            if (Controller.Id is not null)
            {
                if (ControllerBinding is null || ControllerAssets != Assets || BoundController != Controller.Id ||
                    ControllerGeneration != Generation || BoundMesh != Target.Mesh.Id)
                {
                    var Candidate = AnimatorControllerBinding.Load(Assets, Controller.Id, Target.Mesh.Id);
                    // Validate live selections before committing a reloaded asset.
                    _ = Candidate.Asset.State(StateId == "" ? Candidate.Asset.InitialStateId : StateId);
                    _ = Candidate.Asset.ResolveParameters(Parameters);
                    ValidateMovementBinding(Candidate.Asset);
                    var CandidatePlayer = new AnimationStateMachinePlayer(Candidate.Asset, Candidate.Clips,
                        AnimatorContent.Mesh(Assets, Target.Mesh.Id).Bones,
                        StateId == "" ? Candidate.Asset.InitialStateId : StateId, Time);
                    ControllerBinding = Candidate;
                    ControllerPlayer = CandidatePlayer;
                    SampledControllerRevision = ulong.MaxValue;
                    ControllerAssets = Assets;
                    BoundController = Controller.Id;
                    ControllerGeneration = Generation;
                    NotifyTracker.Reset();
                    if (PendingCrossFade is not null)
                    {
                        var Pending = PendingCrossFade.Value;
                        PendingCrossFade = null;
                        CandidatePlayer.CrossFade(Pending.StateId, Pending.DurationOverride, Pending.BlendCurve);
                        StateId = CandidatePlayer.StateId;
                        Time = CandidatePlayer.Time;
                    }
                }
                var Graph = ControllerBinding.Asset;
                var State = Graph.State(StateId == "" ? Graph.InitialStateId : StateId);
                var Values = Graph.ResolveParameters(Parameters);
                ValidateMovementBinding(Graph);
                if (MovementSource is not null && MovementSpeedParameter != "")
                {
                    Values[MovementSpeedParameter] = MovementSource.IsAlive && MovementSource.Enabled && MovementSource.Entity.ActiveInHierarchy
                        ? MovementSource.AnimationIntentVelocity.Length() : 0;
                }
                var Player = ControllerPlayer!;
                if (Player.StateId != State.StateId)
                {
                    if (Player.IsBlending)
                    {
                        Player.Seek(State.StateId, 0);
                    }
                    else
                    {
                        Player.RequestState(State.StateId);
                    }
                    NotifyTracker.Reset();
                }
                else if (Player.Time != Time)
                {
                    Player.Seek(State.StateId, Time);
                    NotifyTracker.Reset();
                }
                if (DeltaSeconds > 0 && Playing)
                {
                    var PreviousState = Graph.State(Player.StateId);
                    var PreviousClip = ControllerBinding.Clips[PreviousState.ClipId];
                    var PreviousTime = Player.Time;
                    var RevisionBefore = Player.StateRevision;
                    var AdvanceSeconds = (double)DeltaSeconds * Speed;
                    Player.Advance(AdvanceSeconds, Values);
                    RootAdvance = AdvanceSeconds;
                    foreach (var TriggerId in Player.ConsumedTriggers)
                    {
                        SetParameterValue(TriggerId, 0d);
                        Values[TriggerId] = 0d;
                    }
                    var StateAdvance = AdvanceSeconds * PreviousState.Speed;
                    var Events = NotifyTracker.Advance(
                        PreviousClip,
                        PreviousTime,
                        StateAdvance,
                        PreviousState.Loop,
                        PreviousState.StateId);
                    AppendNotifies(ref FrameNotifyBuffer, Events);
                    var Transitioned = Player.StateRevision - RevisionBefore > 1;
                    if (Transitioned)
                    {
                        var Flushed = NotifyTracker.FlushActive(
                            PreviousClip,
                            PreviousTime + StateAdvance,
                            PreviousState.StateId);
                        AppendNotifies(ref FrameNotifyBuffer, Flushed);
                    }
                }
                StateId = Player.StateId;
                State = Graph.State(StateId);
                TransitionId = Player.TransitionId;
                Time = Player.Time;
                EffectiveParameters = Values;
                ClipId = State.ClipId;
                ClipLoop = State.Loop;
            }
            else
            {
                EffectiveParameters.Clear();
                TransitionId = null;
                ControllerBinding = null;
                ControllerPlayer = null;
                PendingCrossFade = null;
            }
            if (Playable is null || BoundAssets != Assets || BoundGeneration != Generation || BoundClip != ClipId || BoundMesh != Target.Mesh.Id || BoundLoop != ClipLoop)
            {
                ClearPlayable();
                Playable = AnimatorContent.CreatePlayable(Assets, ComponentId, Target.ComponentId, ClipId!, Target.Mesh.Id, Time, Playing, ClipLoop);
                Playable.PoseEvaluated += ReceivePose;
                BoundAssets = Assets;
                BoundGeneration = Generation;
                BoundClip = ClipId;
                BoundMesh = Target.Mesh.Id;
                BoundLoop = ClipLoop;
                SampledTime = double.NaN;
                Pose = null;
                if (Controller.Id is null)
                {
                    NotifyTracker.Reset();
                }
            }
            if (Playing)
            {
                Playable.Play();
            }
            else
            {
                Playable.Pause();
            }
            if (Controller.Id is null && Math.Abs(Playable.Time - Time) > 1e-12)
            {
                NotifyTracker.Reset();
            }
            Playable.Seek(Time);
            if (DeltaSeconds > 0 && Controller.Id is null)
            {
                RootFromTime = Playable.Time;
                RootAdvance = Playing ? (double)DeltaSeconds * Speed : 0;
                Playable.Advance((double)DeltaSeconds * Speed);
                Time = Playable.Time;
                Playing = Playable.State == PlayableState.Playing;
                if (RootAdvance > 0)
                {
                    var Events = NotifyTracker.Advance(Playable.Asset, RootFromTime, RootAdvance, ClipLoop, null);
                    AppendNotifies(ref FrameNotifyBuffer, Events);
                }
            }
            if (Pose is null || SampledTime != Playable.Time ||
                (ControllerPlayer is not null && SampledControllerRevision != ControllerPlayer.StateRevision))
            {
                if (DeltaSeconds == 0)
                {
                    PendingRootDelta = Matrix4x4.Identity;
                    PendingRootAdvance = 0;
                    AppliedRootTranslation = Vector3.Zero;
                    RootApplied = false;
                    RootConsumedBy = null;
                    RootCode = "ROOT_MOTION_DISABLED";
                }
                if (ControllerPlayer is null)
                {
                    Output.Clear();
                    Playable.Evaluate(new(Playable.Time, DeltaSeconds, 0, DeltaSeconds == 0), Output);
                }
                else
                {
                    Pose = ControllerPlayer.Sample();
                    SampledControllerRevision = ControllerPlayer.StateRevision;
                }
                SampledTime = Playable.Time;
                SampleCount++;
            }
            SkeletalPose? OutputPose;
            var ControllerRootMotion = ControllerPlayer is not null &&
                (ControllerPlayer.RootMotionEnabled ||
                    (DeltaSeconds > 0 && Playing && ControllerPlayer.RootDelta != Matrix4x4.Identity));
            if (ControllerPlayer is null ? Playable.Asset.RootMotion.Enabled : ControllerRootMotion)
            {
                var Candidate = MovementSource?.Entity ?? Entity;
                var Ancestor = Target.Entity;
                while (Ancestor is not null && Ancestor != Candidate)
                {
                    Ancestor = Ancestor.Parent;
                }
                if (Ancestor is null)
                {
                    throw new InvalidDataException("Root motion target must own the animated mesh hierarchy");
                }
                RootMotionTarget = Candidate;
                if (DeltaSeconds > 0)
                {
                    PendingRootAdvance = RootAdvance;
                    PendingRootDelta = ControllerPlayer is null
                        ? RootMotionSampler.Delta(Playable.Asset, RootFromTime, RootAdvance, ClipLoop)
                        : Playing ? ControllerPlayer.RootDelta : Matrix4x4.Identity;
                }
                if (RootCode == "ROOT_MOTION_DISABLED")
                {
                    RootCode = "ROOT_MOTION_READY";
                }
                OutputPose = ControllerPlayer is null
                    ? RootMotionSampler.RemoveRootMotion(Playable.Asset, Pose!) : Pose;
            }
            else
            {
                RootCode = "ROOT_MOTION_DISABLED";
                RootConsumedBy = null;
                RootApplied = false;
                AppliedRootTranslation = Vector3.Zero;
                OutputPose = Pose;
            }
            if (RuntimeLayers.Count > 0 && OutputPose is not null)
            {
                OutputPose = EvaluateLayers(Assets, Target.Mesh.Id, OutputPose, DeltaSeconds);
            }
            Target.SetPose(this, OutputPose);
            Status = Playable.State.ToString();
            var RootFailed = RootCode is "ROOT_MOTION_CONFLICT" or "ROOT_MOTION_TRANSFORM_INVALID" or
                "ROOT_MOTION_CONSUMER_CONFLICT";
            Code = RootFailed ? RootCode : "ANIMATOR_READY";
            if (RootFailed)
            {
                Message = RootMessage;
            }
            if (FrameNotifyBuffer is not null && FrameNotifyBuffer.Count > 0)
            {
                CurrentFrameNotifies = Array.AsReadOnly(FrameNotifyBuffer.ToArray());
            }
        }
        catch (Exception Error) when (Error is IOException or InvalidDataException or KeyNotFoundException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            // A failed staged reload freezes the last committed pose on the same mesh.
            if (Controller.Id is not null && BoundAssets == Assets && BoundMesh == Target.Mesh.Id)
            {
                Target.SetPose(this, Pose);
            }
            else
            {
                ClearPlayable();
                Pose = null;
            }
            Code = "ANIMATOR_BINDING_INVALID";
            Message = Error.Message;
            RootMotionTarget = null;
            RootCode = "ROOT_MOTION_BINDING_INVALID";
            CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
            return;
        }
        if (FrameNotifyBuffer is not null && FrameNotifyBuffer.Count > 0 && NotifyTriggered is not null)
        {
            foreach (var NotifyEvent in CurrentFrameNotifies)
            {
                NotifyTriggered.Invoke(NotifyEvent);
            }
        }
    }

    internal void CompleteRootMotion(Vector3 Translation, bool RedirectedByPlayer = false,
        string? ConsumedBy = null)
    {
        AppliedRootTranslation = Translation;
        RootApplied = PendingRootAdvance > 0;
        RootRedirectedByPlayer = RedirectedByPlayer;
        RootConsumedBy = ConsumedBy;
        RootCode = ConsumedBy is not null ? "ROOT_MOTION_CONSUMED" :
            RootApplied ? "ROOT_MOTION_APPLIED" : "ROOT_MOTION_READY";
        RootMessage = null;
    }

    internal void RejectRootMotion(string DiagnosticCode, string DiagnosticMessage)
    {
        RootApplied = false;
        AppliedRootTranslation = Vector3.Zero;
        RootConsumedBy = null;
        RootCode = DiagnosticCode;
        Code = DiagnosticCode;
        Message = DiagnosticMessage;
        RootMessage = DiagnosticMessage;
    }

    private SkeletalPose EvaluateLayers(
        AssetRegistry Assets,
        string MeshId,
        SkeletalPose BasePose,
        float DeltaSeconds)
    {
        var Mesh = AnimatorContent.Mesh(Assets, MeshId);
        var Skeleton = AnimatorContent.Skeleton(Assets, Mesh.SkeletonId);
        var Samples = new List<AnimationLayerSample>(RuntimeLayers.Count);
        foreach (var Layer in RuntimeLayers)
        {
            var LayerClip = AnimatorContent.Resolve(Assets, Layer.ClipId, MeshId);
            if (DeltaSeconds > 0 && Playing && Layer.Playing)
            {
                var LayerAdvance = (double)DeltaSeconds * Speed * Layer.Speed;
                var NextTime = Layer.Time + LayerAdvance;
                if (Layer.Loop)
                {
                    Layer.Time = NextTime % LayerClip.Duration;
                }
                else
                {
                    Layer.Time = Math.Min(NextTime, LayerClip.Duration);
                }
            }
            if (Layer.Weight <= 0f)
            {
                continue;
            }
            var LayerPose = Layer.Loop ? LayerClip.SampleLooped(Layer.Time) : LayerClip.Sample(Layer.Time);
            if (LayerClip.RootMotion.Enabled)
            {
                LayerPose = RootMotionSampler.RemoveRootMotion(LayerClip, LayerPose);
            }
            SkeletalPose? ReferencePose = null;
            if (Layer.ReferenceClipId is not null)
            {
                var ReferenceClip = AnimatorContent.Resolve(Assets, Layer.ReferenceClipId, MeshId);
                ReferencePose = ReferenceClip.Sample(0);
            }
            Samples.Add(new AnimationLayerSample(LayerPose, Layer.Weight, Layer.BlendMode, Layer.Mask, ReferencePose));
        }
        if (Samples.Count == 0)
        {
            return BasePose;
        }
        return AnimationPoseBlender.BlendLayers(Skeleton, BasePose, Samples);
    }

    private void SetParameterValue(string ParameterId, double Value)
    {
        AnimatorParameter? Existing = null;
        foreach (var Entry in Parameters)
        {
            if (Entry is not null && string.Equals(Entry.ParameterId, ParameterId, StringComparison.Ordinal))
            {
                Existing = Entry;
                break;
            }
        }
        if (Existing is not null)
        {
            Existing.Value = Value;
        }
        else
        {
            Parameters.Add(new AnimatorParameter
            {
                ParameterId = ParameterId,
                Value = Value,
            });
        }
        if (EffectiveParameters.ContainsKey(ParameterId))
        {
            EffectiveParameters[ParameterId] = Value;
        }
    }

    private double GetParameterValue(string ParameterId)
    {
        foreach (var Entry in Parameters)
        {
            if (Entry is not null && string.Equals(Entry.ParameterId, ParameterId, StringComparison.Ordinal))
            {
                return Entry.Value;
            }
        }
        var FoundEffective = EffectiveParameters.TryGetValue(ParameterId, out var EffectiveValue);
        if (FoundEffective)
        {
            return EffectiveValue;
        }
        var Definition = ControllerBinding?.Asset.FindParameter(ParameterId);
        if (Definition is not null)
        {
            return Definition.DefaultValue;
        }
        return 0d;
    }

    private static void ValidateParameterId(string ParameterId)
    {
        if (string.IsNullOrWhiteSpace(ParameterId))
        {
            throw new ArgumentException("Parameter ID is required.", nameof(ParameterId));
        }
    }

    private static void AppendNotifies(
        ref List<AnimationNotifyEvent>? Buffer,
        IReadOnlyList<AnimationNotifyEvent> Events)
    {
        if (Events.Count == 0)
        {
            return;
        }
        if (Buffer is null)
        {
            Buffer = new List<AnimationNotifyEvent>(Events.Count);
        }
        foreach (var Item in Events)
        {
            Buffer.Add(Item);
        }
    }

    private void ValidateMovementBinding(AnimationStateMachineAsset Graph)
    {
        if (MovementSpeedParameter != "" && !Graph.Parameters.Any(Parameter => Parameter.ParameterId == MovementSpeedParameter))
        {
            throw new InvalidDataException("MovementSpeedParameter must name a declared controller parameter.");
        }
    }

    private void ReceivePose(SkeletalPose Pose) { this.Pose = Pose; }

    private void ClearPlayable()
    {
        if (Playable is not null)
        {
            Playable.PoseEvaluated -= ReceivePose;
            Playable = null;
        }
    }

    private void ReleaseTarget()
    {
        if (BoundTarget?.IsAlive == true)
        {
            BoundTarget.ClearPose(this);
        }
        BoundTarget = null;
    }

    protected override void OnDisable()
    {
        RootMotionTarget = null;
        ReleaseTarget();
        CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
        Status = "Disabled";
        Code = "ANIMATOR_DISABLED";
    }

    protected override void OnUninitialize()
    {
        ReleaseTarget();
        ClearPlayable();
        Pose = null;
        ControllerBinding = null;
        ControllerPlayer = null;
        NotifyTracker.Reset();
        CurrentFrameNotifies = Array.Empty<AnimationNotifyEvent>();
        RuntimeLayers.Clear();
        PendingCrossFade = null;
    }

    protected internal override ComponentFrameState CaptureFrameState()
    {
        return new AnimatorFrameState(new JsonObject
        {
            ["schemaVersion"] = 5,
            ["entityId"] = Entity.EntityId,
            ["componentId"] = ComponentId,
            ["targetComponentId"] = Target?.ComponentId,
            ["clipId"] = Controller.Id is null ? Clip.Id : BoundClip,
            ["controllerId"] = Controller.Id,
            ["stateId"] = Controller.Id is null ? null : StateId,
            ["transitionId"] = TransitionId,
            ["controllerPlayback"] = ControllerPlayer?.Describe(),
            ["parameters"] = new JsonObject(EffectiveParameters.OrderBy(Entry => Entry.Key, StringComparer.Ordinal)
                .Select(Entry => new KeyValuePair<string, JsonNode?>(Entry.Key, JsonValue.Create(Entry.Value)))),
            ["status"] = Status,
            ["code"] = Code,
            ["message"] = Message,
            ["duration"] = Code == "ANIMATOR_READY" ? Playable?.Duration : null,
            ["sampleTime"] = Code == "ANIMATOR_READY" ? Playable?.Time : null,
            ["sampleCount"] = SampleCount,
            ["rootMotion"] = new JsonObject
            {
                ["enabled"] = ControllerPlayer?.RootMotionEnabled ?? Playable?.Asset.RootMotion.Enabled ?? false,
                ["boneId"] = Playable?.Asset.RootMotion.BoneId,
                ["targetEntityId"] = RootMotionTarget?.EntityId,
                ["applied"] = RootApplied,
                ["redirectedByPlayer"] = RootRedirectedByPlayer,
                ["consumedBy"] = RootConsumedBy,
                ["code"] = RootCode,
                ["worldTranslation"] = new JsonArray(AppliedRootTranslation.X, AppliedRootTranslation.Y, AppliedRootTranslation.Z),
            },
        });
    }

    public static JsonObject Migrate(int Version, JsonObject State, IReadOnlyList<ComponentRecord> Siblings)
    {
        var Fields = Version == 1 ? new[] { "Clip", "Time", "Speed", "Playing", "Loop" } :
            new[] { "Target", "Clip", "Time", "Speed", "Playing", "Loop" };
        if ((Version != 1 && Version != 2) || State.Count != Fields.Length || Fields.Any(Field => !State.ContainsKey(Field)))
        {
            throw new ComponentValidationException("ANIMATOR_MIGRATION", "state", "Only complete Animator v1/v2 state can migrate to v3.");
        }
        if (Version == 1)
        {
            var Mesh = Siblings.SingleOrDefault(Component => Component.TypeId == "engine.skeletal-mesh");
            if (Mesh is null)
            {
                throw new ComponentValidationException("ANIMATOR_MIGRATION_TARGET", "Target", "Animator v1 requires its original same-entity skeletal mesh.");
            }
            State["Target"] = Mesh.ComponentId;
        }
        State["Controller"] = null;
        State["StateId"] = "";
        State["Parameters"] = new JsonArray();
        State["MovementSource"] = null;
        State["MovementSpeedParameter"] = "";
        return State;
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.Time < 0)
        {
            Diagnostics.Error("ANIMATOR_TIME", nameof(Time), "Animation time must be nonnegative.");
        }
        if (State.Speed < 0)
        {
            Diagnostics.Error("ANIMATOR_SPEED", nameof(Speed), "Playback speed must be nonnegative.");
        }
        var Parameters = State.Parameters;
        if (State.StateId is null || State.MovementSpeedParameter is null || Parameters is null ||
            Parameters.Any(Parameter => Parameter is null || string.IsNullOrWhiteSpace(Parameter.ParameterId) || !double.IsFinite(Parameter.Value)) ||
            Parameters.Select(Parameter => Parameter.ParameterId).Distinct(StringComparer.Ordinal).Count() != Parameters.Count)
        {
            Diagnostics.Error("ANIMATOR_PARAMETERS", nameof(Parameters), "State IDs must be strings and parameter overrides must have unique nonempty IDs and finite values.");
        }
    }
}
