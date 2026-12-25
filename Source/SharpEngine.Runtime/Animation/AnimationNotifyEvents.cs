namespace SharpEngine.Animation;

public enum AnimationNotifyEventKind
{
    Triggered = 0,
    Begin = 1,
    End = 2,
}

public sealed record AnimationNotifyEvent(
    string NotifyId,
    string Name,
    string ClipId,
    string? StateId,
    double NotifyTime,
    double NotifyDuration,
    double SampleTime,
    AnimationNotifyEventKind Kind);

/// <summary>Deterministic interval evaluator and runtime tracker for clip notifies.</summary>
public sealed class AnimationNotifyTracker
{
    private const long MaximumCyclesPerStep = 1_000_000;
    private const double BoundaryEpsilon = 1e-12;

    private readonly struct NotifyCandidate
    {
        public NotifyCandidate(
            double UnfoldedTime,
            long Cycle,
            int KindOrder,
            int NotifyIndex,
            AnimationNotifyEvent Event)
        {
            this.UnfoldedTime = UnfoldedTime;
            this.Cycle = Cycle;
            this.KindOrder = KindOrder;
            this.NotifyIndex = NotifyIndex;
            this.Event = Event;
        }

        public double UnfoldedTime
        {
            get;
        }

        public long Cycle
        {
            get;
        }

        public int KindOrder
        {
            get;
        }

        public int NotifyIndex
        {
            get;
        }

        public AnimationNotifyEvent Event
        {
            get;
        }
    }

    private readonly List<AnimationNotify> ActiveNotifies = new();
    private readonly HashSet<string> ActiveNotifyIdSet = new(StringComparer.Ordinal);
    private string? TrackedClipId;
    private string? TrackedStateId;
    private bool HasSampled;

    public IReadOnlyCollection<string> ActiveNotifyIds
    {
        get
        {
            return ActiveNotifyIdSet;
        }
    }

    public void Reset()
    {
        ActiveNotifies.Clear();
        ActiveNotifyIdSet.Clear();
        TrackedClipId = null;
        TrackedStateId = null;
        HasSampled = false;
    }

    public IReadOnlyList<AnimationNotifyEvent> Advance(
        SkeletalAnimationAsset Clip,
        double PreviousTime,
        double AdvanceSeconds,
        bool Loop,
        string? StateId = null)
    {
        ArgumentNullException.ThrowIfNull(Clip);
        if (!string.Equals(TrackedClipId, Clip.AssetId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(TrackedStateId, StateId, StringComparison.Ordinal))
        {
            ActiveNotifies.Clear();
            ActiveNotifyIdSet.Clear();
            TrackedClipId = Clip.AssetId;
            TrackedStateId = StateId;
            HasSampled = false;
        }
        var IncludeStart = !HasSampled && PreviousTime == 0;
        var Events = EvaluateAdvance(
            Clip.Notifies,
            Clip.Duration,
            Clip.AssetId,
            PreviousTime,
            AdvanceSeconds,
            Loop,
            StateId,
            IncludeStart);
        if (AdvanceSeconds > 0)
        {
            HasSampled = true;
        }
        if (Events.Count > 0)
        {
            var ById = new Dictionary<string, AnimationNotify>(StringComparer.Ordinal);
            foreach (var Notify in Clip.Notifies)
            {
                ById[Notify.NotifyId] = Notify;
            }
            foreach (var Item in Events)
            {
                if (Item.Kind == AnimationNotifyEventKind.Begin)
                {
                    if (ActiveNotifyIdSet.Add(Item.NotifyId))
                    {
                        var Found = ById.TryGetValue(Item.NotifyId, out var Definition);
                        if (Found && Definition is not null)
                        {
                            ActiveNotifies.Add(Definition);
                        }
                    }
                }
                else if (Item.Kind == AnimationNotifyEventKind.End)
                {
                    if (ActiveNotifyIdSet.Remove(Item.NotifyId))
                    {
                        RemoveActiveNotify(Item.NotifyId);
                    }
                }
            }
        }
        return Events;
    }

    public IReadOnlyList<AnimationNotifyEvent> FlushActive(
        SkeletalAnimationAsset Clip,
        double SampleTime,
        string? StateId = null)
    {
        ArgumentNullException.ThrowIfNull(Clip);
        if (!double.IsFinite(SampleTime) || SampleTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleTime), "Notify sample time must be finite and nonnegative.");
        }
        if (ActiveNotifies.Count == 0)
        {
            Reset();
            return Array.Empty<AnimationNotifyEvent>();
        }
        var ClampedTime = Math.Min(SampleTime, Clip.Duration);
        var Results = new List<AnimationNotifyEvent>(ActiveNotifies.Count);
        foreach (var Notify in ActiveNotifies)
        {
            Results.Add(new AnimationNotifyEvent(
                Notify.NotifyId,
                Notify.Name,
                Clip.AssetId,
                StateId,
                Notify.Time,
                Notify.Duration,
                ClampedTime,
                AnimationNotifyEventKind.End));
        }
        Reset();
        return Array.AsReadOnly(Results.ToArray());
    }

    public static IReadOnlyList<AnimationNotifyEvent> EvaluateInterval(
        SkeletalAnimationAsset Clip,
        double PreviousTime,
        double CurrentTime,
        bool Loop,
        string? StateId = null,
        bool IncludeStart = false)
    {
        ArgumentNullException.ThrowIfNull(Clip);
        return EvaluateInterval(
            Clip.Notifies,
            Clip.Duration,
            Clip.AssetId,
            PreviousTime,
            CurrentTime,
            Loop,
            StateId,
            IncludeStart);
    }

    public static IReadOnlyList<AnimationNotifyEvent> EvaluateInterval(
        IReadOnlyList<AnimationNotify> Notifies,
        double ClipDuration,
        string ClipId,
        double PreviousTime,
        double CurrentTime,
        bool Loop,
        string? StateId = null,
        bool IncludeStart = false)
    {
        ValidateCommon(Notifies, ClipDuration, ClipId, PreviousTime);
        if (!double.IsFinite(CurrentTime) || CurrentTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CurrentTime), "Current animation time must be finite and nonnegative.");
        }
        if (Notifies.Count == 0)
        {
            return Array.Empty<AnimationNotifyEvent>();
        }
        double AdvanceSeconds;
        if (CurrentTime >= PreviousTime)
        {
            AdvanceSeconds = CurrentTime - PreviousTime;
        }
        else if (Loop)
        {
            var NormalizedPrevious = PreviousTime % ClipDuration;
            var NormalizedCurrent = CurrentTime % ClipDuration;
            if (NormalizedPrevious == 0 && PreviousTime > 0)
            {
                AdvanceSeconds = NormalizedCurrent;
            }
            else
            {
                AdvanceSeconds = (ClipDuration - NormalizedPrevious) + NormalizedCurrent;
            }
        }
        else
        {
            return Array.Empty<AnimationNotifyEvent>();
        }
        return EvaluateAdvance(
            Notifies,
            ClipDuration,
            ClipId,
            PreviousTime,
            AdvanceSeconds,
            Loop,
            StateId,
            IncludeStart);
    }

    public static IReadOnlyList<AnimationNotifyEvent> EvaluateAdvance(
        SkeletalAnimationAsset Clip,
        double PreviousTime,
        double AdvanceSeconds,
        bool Loop,
        string? StateId = null,
        bool IncludeStart = false)
    {
        ArgumentNullException.ThrowIfNull(Clip);
        return EvaluateAdvance(
            Clip.Notifies,
            Clip.Duration,
            Clip.AssetId,
            PreviousTime,
            AdvanceSeconds,
            Loop,
            StateId,
            IncludeStart);
    }

    public static IReadOnlyList<AnimationNotifyEvent> EvaluateAdvance(
        IReadOnlyList<AnimationNotify> Notifies,
        double ClipDuration,
        string ClipId,
        double PreviousTime,
        double AdvanceSeconds,
        bool Loop,
        string? StateId = null,
        bool IncludeStart = false)
    {
        ValidateCommon(Notifies, ClipDuration, ClipId, PreviousTime);
        if (!double.IsFinite(AdvanceSeconds) || AdvanceSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(AdvanceSeconds), "Animation advance must be finite and nonnegative.");
        }
        if (Notifies.Count == 0 || (AdvanceSeconds == 0 && !IncludeStart))
        {
            return Array.Empty<AnimationNotifyEvent>();
        }
        var Candidates = new List<NotifyCandidate>();
        if (!Loop)
        {
            var Start = Math.Clamp(PreviousTime, 0, ClipDuration);
            var End = Math.Clamp(PreviousTime + AdvanceSeconds, 0, ClipDuration);
            if (End > Start || (IncludeStart && End == Start))
            {
                CollectCycleCandidates(Notifies, ClipDuration, ClipId, StateId, 0, Start, End, IncludeStart, Candidates);
            }
        }
        else
        {
            var Start = PreviousTime % ClipDuration;
            if (Start < 0)
            {
                Start += ClipDuration;
            }
            var End = Start + AdvanceSeconds;
            if (!double.IsFinite(End))
            {
                throw new InvalidDataException("Animation notify evaluation time must remain finite.");
            }
            var CycleCount = Math.Floor((End + BoundaryEpsilon) / ClipDuration);
            if (CycleCount > MaximumCyclesPerStep)
            {
                throw new InvalidDataException("Animation notify advance exceeds the supported cycle count.");
            }
            var MaxCycle = (long)CycleCount;
            for (long Cycle = 0; Cycle <= MaxCycle; Cycle++)
            {
                CollectCycleCandidates(Notifies, ClipDuration, ClipId, StateId, Cycle, Start, End, IncludeStart, Candidates);
            }
        }
        if (Candidates.Count == 0)
        {
            return Array.Empty<AnimationNotifyEvent>();
        }
        Candidates.Sort(CompareCandidates);
        var Result = new AnimationNotifyEvent[Candidates.Count];
        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            Result[Index] = Candidates[Index].Event;
        }
        return Array.AsReadOnly(Result);
    }

    private static void CollectCycleCandidates(
        IReadOnlyList<AnimationNotify> Notifies,
        double ClipDuration,
        string ClipId,
        string? StateId,
        long Cycle,
        double Start,
        double End,
        bool IncludeStart,
        List<NotifyCandidate> Candidates)
    {
        var CycleOffset = Cycle * ClipDuration;
        for (var Index = 0; Index < Notifies.Count; Index++)
        {
            var Notify = Notifies[Index];
            if (Notify is null)
            {
                continue;
            }
            if (Notify.Duration <= 0)
            {
                var TriggerTime = CycleOffset + Notify.Time;
                if (IsInRange(TriggerTime, Start, End, IncludeStart))
                {
                    Candidates.Add(new NotifyCandidate(
                        TriggerTime,
                        Cycle,
                        1,
                        Index,
                        new AnimationNotifyEvent(
                            Notify.NotifyId,
                            Notify.Name,
                            ClipId,
                            StateId,
                            Notify.Time,
                            Notify.Duration,
                            Notify.Time,
                            AnimationNotifyEventKind.Triggered)));
                }
            }
            else
            {
                var BeginTime = CycleOffset + Notify.Time;
                if (IsInRange(BeginTime, Start, End, IncludeStart))
                {
                    Candidates.Add(new NotifyCandidate(
                        BeginTime,
                        Cycle,
                        1,
                        Index,
                        new AnimationNotifyEvent(
                            Notify.NotifyId,
                            Notify.Name,
                            ClipId,
                            StateId,
                            Notify.Time,
                            Notify.Duration,
                            Notify.Time,
                            AnimationNotifyEventKind.Begin)));
                }
                var LocalEnd = Math.Min(ClipDuration, Notify.Time + Notify.Duration);
                var EndTime = CycleOffset + LocalEnd;
                if (IsInRange(EndTime, Start, End, IncludeStart))
                {
                    Candidates.Add(new NotifyCandidate(
                        EndTime,
                        Cycle,
                        0,
                        Index,
                        new AnimationNotifyEvent(
                            Notify.NotifyId,
                            Notify.Name,
                            ClipId,
                            StateId,
                            Notify.Time,
                            Notify.Duration,
                            LocalEnd,
                            AnimationNotifyEventKind.End)));
                }
            }
        }
    }

    private static bool IsInRange(double Value, double Start, double End, bool IncludeStart)
    {
        if (IncludeStart)
        {
            return Value >= Start - BoundaryEpsilon && Value <= End + BoundaryEpsilon;
        }
        return Value > Start + BoundaryEpsilon && Value <= End + BoundaryEpsilon;
    }

    private static int CompareCandidates(NotifyCandidate Left, NotifyCandidate Right)
    {
        var TimeOrder = Left.UnfoldedTime.CompareTo(Right.UnfoldedTime);
        if (TimeOrder != 0)
        {
            return TimeOrder;
        }
        var CycleOrder = Left.Cycle.CompareTo(Right.Cycle);
        if (CycleOrder != 0)
        {
            return CycleOrder;
        }
        var KindOrder = Left.KindOrder.CompareTo(Right.KindOrder);
        if (KindOrder != 0)
        {
            return KindOrder;
        }
        return Left.NotifyIndex.CompareTo(Right.NotifyIndex);
    }

    private void RemoveActiveNotify(string NotifyId)
    {
        for (var Index = ActiveNotifies.Count - 1; Index >= 0; Index--)
        {
            if (string.Equals(ActiveNotifies[Index].NotifyId, NotifyId, StringComparison.Ordinal))
            {
                ActiveNotifies.RemoveAt(Index);
            }
        }
    }

    private static void ValidateCommon(
        IReadOnlyList<AnimationNotify> Notifies,
        double ClipDuration,
        string ClipId,
        double PreviousTime)
    {
        ArgumentNullException.ThrowIfNull(Notifies);
        if (!double.IsFinite(ClipDuration) || ClipDuration <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ClipDuration), "Clip duration must be finite and positive.");
        }
        if (string.IsNullOrWhiteSpace(ClipId))
        {
            throw new ArgumentException("Clip ID is required.", nameof(ClipId));
        }
        if (!double.IsFinite(PreviousTime) || PreviousTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(PreviousTime), "Previous animation time must be finite and nonnegative.");
        }
    }
}
