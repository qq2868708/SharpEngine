using System.Numerics;
using System.Text.Json.Nodes;

namespace SharpEngine.Animation;

/// <summary>One transient controller instance shared by Runtime and editor preview.</summary>
public sealed class AnimationStateMachinePlayer
{
    private readonly AnimationStateMachineAsset Asset;
    private readonly IReadOnlyDictionary<string, SkeletalAnimationAsset> Clips;
    private readonly IReadOnlyList<SkeletonBone> Bones;
    private AnimationStateDefinition? SourceState;
    private double SourceTime;
    private SkeletalPose? FrozenSourcePose;
    private SkeletalPose? FrozenPreviewSourcePose;
    private double BlendElapsed;
    private double BlendDuration;
    private string BlendCurve = "Linear";
    private double BlendWeight = 1;
    private IReadOnlyList<string> LastConsumedTriggers = Array.Empty<string>();

    public AnimationStateMachinePlayer(AnimationStateMachineAsset Asset,
        IReadOnlyDictionary<string, SkeletalAnimationAsset> Clips, IReadOnlyList<SkeletonBone> Bones,
        string? StateId = null, double Time = 0)
    {
        ArgumentNullException.ThrowIfNull(Asset);
        ArgumentNullException.ThrowIfNull(Clips);
        ArgumentNullException.ThrowIfNull(Bones);
        this.Asset = Asset;
        var ResolvedClips = new Dictionary<string, SkeletalAnimationAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var Id in Asset.ClipIds)
        {
            var Found = Clips.TryGetValue(Id, out var Animation);
            if (!Found || Animation is null)
            {
                throw new InvalidDataException($"Missing animation clip '{Id}' for state machine '{Asset.AssetId}'.");
            }
            ResolvedClips.Add(Id, Animation);
        }
        this.Clips = ResolvedClips;
        this.Bones = Bones.ToArray();
        foreach (var Clip in this.Clips.Values)
        {
            SkeletonBinding.Validate(this.Bones, Clip.Bones, "State machine clip");
        }
        Seek(StateId ?? Asset.InitialStateId, Time);
    }

    public string StateId
    {
        get;
        private set;
    } = string.Empty;
    public double Time
    {
        get;
        private set;
    }
    public double NormalizedTime
    {
        get
        {
            return Time / Clip(Asset.State(StateId)).Duration;
        }
    }
    public string? TransitionId
    {
        get;
        private set;
    }
    public bool IsBlending
    {
        get
        {
            return SourceState is not null || FrozenSourcePose is not null;
        }
    }
    public IReadOnlyList<string> ConsumedTriggers
    {
        get
        {
            return LastConsumedTriggers;
        }
    }
    public event Action<string>? TriggerConsumed;
    public ulong StateRevision
    {
        get;
        private set;
    }
    public Matrix4x4 RootDelta
    {
        get;
        private set;
    } = Matrix4x4.Identity;
    public bool RootMotionEnabled
    {
        get
        {
            return Clip(Asset.State(StateId)).RootMotion.Enabled ||
                (SourceState is not null && Clip(SourceState).RootMotion.Enabled);
        }
    }

    public void Seek(string StateId, double Time)
    {
        var State = Asset.State(StateId);
        ValidateTime(Time);
        this.StateId = StateId;
        this.Time = Normalize(State, Time);
        SourceState = null;
        SourceTime = 0;
        FrozenSourcePose = null;
        FrozenPreviewSourcePose = null;
        TransitionId = null;
        BlendElapsed = 0;
        BlendDuration = 0;
        BlendWeight = 1;
        RootDelta = Matrix4x4.Identity;
        LastConsumedTriggers = Array.Empty<string>();
        StateRevision++;
    }

    /// <summary>Explicit requests use the first declared edge, ignoring its automatic conditions.</summary>
    public void RequestState(string StateId)
    {
        _ = Asset.State(StateId);
        if (StateId == this.StateId)
        {
            return;
        }
        if (IsBlending)
        {
            throw new InvalidOperationException("Wait for the current transition to finish or reset the preview.");
        }
        var Edge = Asset.Transitions.FirstOrDefault(Transition =>
            Transition.FromStateId == this.StateId && Transition.ToStateId == StateId) ??
            Asset.Transitions.FirstOrDefault(Transition =>
            Transition.FromStateId == AnimationStateMachineAsset.AnyStateId && Transition.ToStateId == StateId);
        BeginTransition(StateId, Edge?.TransitionId, Edge?.BlendDuration ?? 0, Edge?.BlendCurve ?? "Linear");
        RootDelta = Matrix4x4.Identity;
    }

    /// <summary>Cross-fade to a target state, freezing the current blended pose when interrupting an active blend.</summary>
    public void CrossFade(string StateId, double? DurationOverride = null, string? BlendCurve = null)
    {
        _ = Asset.State(StateId);
        if (DurationOverride is not null)
        {
            ValidateTime(DurationOverride.Value);
        }
        if (BlendCurve is not null && BlendCurve is not ("Linear" or "SmoothStep"))
        {
            throw new InvalidDataException("CrossFade requires a Linear or SmoothStep blendCurve.");
        }
        var Edge = Asset.Transitions.FirstOrDefault(Transition =>
            Transition.FromStateId == this.StateId && Transition.ToStateId == StateId) ??
            Asset.Transitions.FirstOrDefault(Transition =>
            Transition.FromStateId == AnimationStateMachineAsset.AnyStateId && Transition.ToStateId == StateId);
        var ResolvedDuration = DurationOverride ?? Edge?.BlendDuration ?? 0;
        var ResolvedCurve = BlendCurve ?? Edge?.BlendCurve ?? "Linear";
        BeginTransition(StateId, Edge?.TransitionId, ResolvedDuration, ResolvedCurve);
        RootDelta = Matrix4x4.Identity;
    }

    public void TriggerTransition(string TransitionId)
    {
        var Edge = Asset.Transitions.SingleOrDefault(Transition => Transition.TransitionId == TransitionId) ??
            throw new InvalidDataException("Unknown animation transition.");
        var IsAnyState = Edge.FromStateId == AnimationStateMachineAsset.AnyStateId;
        var SourceMatches = IsAnyState || Edge.FromStateId == StateId;
        var SelfAllowed = Edge.ToStateId != StateId || Edge.CanTransitionToSelf;
        var BlendAllowed = !IsBlending || Edge.CanInterrupt;
        if (!SourceMatches || !SelfAllowed || !BlendAllowed)
        {
            throw new InvalidOperationException("A transition can only start from its source state while no blend is active.");
        }
        BeginTransition(Edge.ToStateId, Edge.TransitionId, Edge.BlendDuration, Edge.BlendCurve);
        RootDelta = Matrix4x4.Identity;
    }

    /// <summary>Blend seconds use the controller clock; each state's speed controls its own clip.</summary>
    public void Advance(double DeltaSeconds, IReadOnlyDictionary<string, double> Parameters)
    {
        ValidateTime(DeltaSeconds);
        foreach (var Definition in Asset.Parameters)
        {
            var Found = Parameters.TryGetValue(Definition.ParameterId, out var Value);
            if (!Found || !double.IsFinite(Value))
            {
                throw new InvalidDataException("State machine parameters must contain every declared finite value.");
            }
        }
        RootDelta = Matrix4x4.Identity;
        LastConsumedTriggers = Array.Empty<string>();
        if (DeltaSeconds == 0)
        {
            return;
        }
        var State = Asset.State(StateId);
        var Advance = DeltaSeconds * State.Speed;
        var PreviousTime = Time;
        ValidateTime(PreviousTime + Advance);
        var NextTime = PreviousTime + Advance;
        Time = Normalize(State, NextTime);
        if (IsBlending)
        {
            var Remaining = Math.Max(0, BlendDuration - BlendElapsed);
            var BlendStep = Math.Min(DeltaSeconds, Remaining);
            var SourceDelta = Matrix4x4.Identity;
            if (SourceState is not null)
            {
                var SourceAdvance = BlendStep * SourceState.Speed;
                ValidateTime(SourceTime + SourceAdvance);
                SourceDelta = RootMotionSampler.Delta(Clip(SourceState), SourceTime, SourceAdvance, SourceState.Loop);
                SourceTime = Normalize(SourceState, SourceTime + SourceAdvance);
            }
            var Before = BlendWeight;
            BlendElapsed = Math.Min(BlendDuration, BlendElapsed + BlendStep);
            var Progress = Math.Clamp(BlendElapsed / BlendDuration, 0, 1);
            BlendWeight = BlendCurve == "SmoothStep" ? Progress * Progress * (3 - 2 * Progress) : Progress;
            var TargetBlendDelta = RootMotionSampler.Delta(Clip(State),
                Normalize(State, NextTime - Advance), BlendStep * State.Speed, State.Loop);
            RootDelta = BlendTransform(SourceDelta, TargetBlendDelta, (Before + BlendWeight) * 0.5);
            if (DeltaSeconds > BlendStep)
            {
                var Tail = RootMotionSampler.Delta(Clip(State),
                    Normalize(State, NextTime - Advance + BlendStep * State.Speed),
                    (DeltaSeconds - BlendStep) * State.Speed, State.Loop);
                RootDelta = Tail * RootDelta;
            }
            if (BlendElapsed >= BlendDuration)
            {
                SourceState = null;
                SourceTime = 0;
                FrozenSourcePose = null;
                FrozenPreviewSourcePose = null;
            }
        }
        else
        {
            RootDelta = RootMotionSampler.Delta(Clip(State), PreviousTime, Advance, State.Loop);
        }
        var Edge = Asset.SelectTransition(StateId, NextTime / Clip(State).Duration, Parameters, IsBlending);
        if (Edge is not null)
        {
            var Consumed = ConsumeTriggers(Edge, Parameters);
            BeginTransition(Edge.ToStateId, Edge.TransitionId, Edge.BlendDuration, Edge.BlendCurve);
            foreach (var TriggerId in Consumed)
            {
                TriggerConsumed?.Invoke(TriggerId);
            }
        }
        StateRevision++;
    }

    /// <summary>Runtime strips each clip's root before blending; preview retains enabled source trajectories.</summary>
    public SkeletalPose Sample(bool Preview = false)
    {
        SkeletalPose Pose(AnimationStateDefinition State, double SampleTime)
        {
            var Animation = Clip(State);
            var Result = Animation.Sample(SampleTime);
            return Preview && Animation.RootMotion.Enabled ? Result : RootMotionSampler.RemoveRootMotion(Animation, Result);
        }
        var Target = Pose(Asset.State(StateId), Time);
        var TargetBones = Target.Bones.ToDictionary(Bone => Bone.BoneId, Bone => Bone.Transform, StringComparer.Ordinal);
        SkeletalPose? SourcePose = null;
        if (FrozenSourcePose is not null)
        {
            SourcePose = Preview && FrozenPreviewSourcePose is not null ? FrozenPreviewSourcePose : FrozenSourcePose;
        }
        else if (SourceState is not null)
        {
            SourcePose = Pose(SourceState, SourceTime);
        }
        var SourceBones = SourcePose is null ? null :
            SourcePose.Bones.ToDictionary(Bone => Bone.BoneId, Bone => Bone.Transform, StringComparer.Ordinal);
        var Result = Bones.Select(Bone =>
        {
            var To = TargetBones.GetValueOrDefault(Bone.BoneId, Bone.BindTransform);
            var From = SourceBones?.GetValueOrDefault(Bone.BoneId, Bone.BindTransform) ?? To;
            return (Bone.BoneId, Blend(From, To, BlendWeight));
        }).ToArray();
        return new SkeletalPose(Time, Array.AsReadOnly(Result));
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["stateRevision"] = StateRevision,
            ["stateId"] = StateId,
            ["time"] = Time,
            ["clipId"] = Asset.State(StateId).ClipId,
            ["transitionId"] = TransitionId,
            ["blending"] = IsBlending,
            ["sourceStateId"] = SourceState?.StateId,
            ["sourceTime"] = SourceState is null ? null : JsonValue.Create(SourceTime),
            ["blendDuration"] = BlendDuration,
            ["blendElapsed"] = BlendElapsed,
            ["blendCurve"] = BlendCurve,
            ["blendWeight"] = BlendWeight,
        };
    }

    private void BeginTransition(
        string TargetStateId,
        string? EdgeTransitionId,
        double TargetBlendDuration,
        string TargetBlendCurve)
    {
        if (TargetBlendDuration > 0)
        {
            if (IsBlending)
            {
                var CapturedRuntime = Sample(false);
                var CapturedPreview = Sample(true);
                FrozenSourcePose = CapturedRuntime;
                FrozenPreviewSourcePose = CapturedPreview;
                SourceState = null;
                SourceTime = 0;
            }
            else
            {
                FrozenSourcePose = null;
                FrozenPreviewSourcePose = null;
                SourceState = Asset.State(this.StateId);
                SourceTime = Time;
            }
        }
        else
        {
            FrozenSourcePose = null;
            FrozenPreviewSourcePose = null;
            SourceState = null;
            SourceTime = 0;
        }
        this.StateId = TargetStateId;
        Time = 0;
        TransitionId = EdgeTransitionId;
        BlendElapsed = 0;
        BlendDuration = TargetBlendDuration;
        BlendCurve = TargetBlendCurve;
        BlendWeight = IsBlending ? 0 : 1;
        StateRevision++;
    }

    private IReadOnlyList<string> ConsumeTriggers(
        AnimationTransitionDefinition Edge,
        IReadOnlyDictionary<string, double> Parameters)
    {
        var Consumed = new List<string>();
        var Seen = new HashSet<string>(StringComparer.Ordinal);
        var Mutable = Parameters as IDictionary<string, double>;
        foreach (var Condition in Edge.Conditions)
        {
            var Definition = Asset.FindParameter(Condition.ParameterId);
            if (Definition is null || Definition.Type != AnimationParameterType.Trigger)
            {
                continue;
            }
            if (Parameters[Condition.ParameterId] == 0)
            {
                continue;
            }
            if (!Seen.Add(Condition.ParameterId))
            {
                continue;
            }
            Consumed.Add(Condition.ParameterId);
            if (Mutable is not null && !Mutable.IsReadOnly)
            {
                Mutable[Condition.ParameterId] = 0d;
            }
        }
        if (Consumed.Count == 0)
        {
            LastConsumedTriggers = Array.Empty<string>();
            return LastConsumedTriggers;
        }
        LastConsumedTriggers = Array.AsReadOnly(Consumed.ToArray());
        return LastConsumedTriggers;
    }

    private SkeletalAnimationAsset Clip(AnimationStateDefinition State) { return Clips[State.ClipId]; }
    private double Normalize(AnimationStateDefinition State, double Time)
    {
        var Duration = Clip(State).Duration;
        return State.Loop ? Time % Duration : Math.Min(Time, Duration);
    }
    private static void ValidateTime(double Time)
    {
        if (!double.IsFinite(Time) || Time < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Time), "Animation time must be finite and nonnegative.");
        }
    }
    private static BoneTransform Blend(BoneTransform From, BoneTransform To, double Weight)
    {
        return new BoneTransform(Vector3.Lerp(From.Position, To.Position, (float)Weight),
            Quaternion.Normalize(Quaternion.Slerp(From.Rotation, To.Rotation, (float)Weight)),
            Vector3.Lerp(From.Scale, To.Scale, (float)Weight));
    }
    private static Matrix4x4 BlendTransform(Matrix4x4 From, Matrix4x4 To, double Weight)
    {
        var FromValid = Matrix4x4.Decompose(From, out var FromScale, out var FromRotation, out var FromPosition);
        var ToValid = Matrix4x4.Decompose(To, out var ToScale, out var ToRotation, out var ToPosition);
        if (!FromValid || !ToValid)
        {
            throw new InvalidDataException("Root motion blend requires decomposable transforms.");
        }
        var Value = Blend(new(FromPosition, FromRotation, FromScale), new(ToPosition, ToRotation, ToScale), Weight);
        return Matrix4x4.CreateScale(Value.Scale) * Matrix4x4.CreateFromQuaternion(Value.Rotation) *
            Matrix4x4.CreateTranslation(Value.Position);
    }
}
