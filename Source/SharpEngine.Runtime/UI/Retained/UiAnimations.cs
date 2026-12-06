using SharpEngine.Assets;

namespace SharpEngine.UI;

public static class UiEasing
{
    public static float Evaluate(string? Name, float T)
    {
        var Clamped = Math.Clamp(T, 0.0f, 1.0f);
        if (string.IsNullOrWhiteSpace(Name))
        {
            return SmoothStep(Clamped);
        }
        switch (Name.Trim())
        {
            case "Linear":
                return Clamped;
            case "EaseIn":
                return Clamped * Clamped * Clamped;
            case "EaseOut":
            {
                var Inv = 1.0f - Clamped;
                return 1.0f - Inv * Inv * Inv;
            }
            case "EaseInOut":
                return Clamped < 0.5f
                    ? 4.0f * Clamped * Clamped * Clamped
                    : 1.0f - MathF.Pow(-2.0f * Clamped + 2.0f, 3.0f) * 0.5f;
            case "BackOut":
            {
                const float C1 = 1.70158f;
                const float C3 = C1 + 1.0f;
                var Delta = Clamped - 1.0f;
                return 1.0f + C3 * Delta * Delta * Delta + C1 * Delta * Delta;
            }
            default:
                return SmoothStep(Clamped);
        }
    }

    private static float SmoothStep(float T)
    {
        return T * T * (3.0f - 2.0f * T);
    }
}

public sealed class UiAnimationHandle
{
    private readonly UiAnimationPlayer Player;

    internal UiAnimationHandle(UiAnimationPlayer Player, UiAnimationClipData Clip)
    {
        this.Player = Player;
        this.Clip = Clip;
    }

    internal UiAnimationClipData Clip
    {
        get;
    }

    public string Name
    {
        get
        {
            return Clip.Name;
        }
    }

    public float Duration
    {
        get
        {
            return Clip.Duration;
        }
    }

    public bool Loop
    {
        get
        {
            return Clip.Loop;
        }
    }

    public bool IsPlaying
    {
        get
        {
            return Player.IsPlaying(Name);
        }
    }

    public void Play(bool Restart = true, bool Reverse = false)
    {
        Player.Play(Name, Restart, Reverse);
    }

    public void Stop(bool ResetToStart = false)
    {
        Player.Stop(Name, ResetToStart);
    }
}

internal sealed class UiAnimationPlayer
{
    private sealed class PlaybackState
    {
        public PlaybackState(UiAnimationClipData Clip, UiAnimationHandle Handle)
        {
            this.Clip = Clip;
            this.Handle = Handle;
        }

        public UiAnimationClipData Clip
        {
            get;
        }

        public UiAnimationHandle Handle
        {
            get;
        }

        public float ElapsedSeconds
        {
            get;
            set;
        }

        public bool Reverse
        {
            get;
            set;
        }

        public bool Active
        {
            get;
            set;
        }
    }

    private readonly IReadOnlyDictionary<string, UiWidget> WidgetsById;
    private readonly Dictionary<string, PlaybackState> ClipsByName = new(StringComparer.OrdinalIgnoreCase);

    public UiAnimationPlayer(
        IReadOnlyList<UiAnimationClipData> Clips,
        IReadOnlyDictionary<string, UiWidget> WidgetsById,
        List<UiInstantiationDiagnostic>? Diagnostics = null)
    {
        this.WidgetsById = WidgetsById;
        for (var Index = 0; Index < Clips.Count; Index++)
        {
            var Clip = Clips[Index];
            var Handle = new UiAnimationHandle(this, Clip);
            ClipsByName[Clip.Name] = new PlaybackState(Clip, Handle);
            ValidateTrackTargets(Clip, Diagnostics);
        }
    }

    public bool HasActivePlayback
    {
        get
        {
            foreach (var State in ClipsByName.Values)
            {
                if (State.Active)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public bool TryGetHandle(string Name, out UiAnimationHandle? Handle)
    {
        Handle = null;
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }
        PlaybackState? Found;
        if (ClipsByName.TryGetValue(Name.Trim(), out Found) && Found is not null)
        {
            Handle = Found.Handle;
            return true;
        }
        return false;
    }

    public void StartAutoPlay()
    {
        foreach (var State in ClipsByName.Values)
        {
            if (State.Clip.AutoPlay)
            {
                State.Active = true;
                State.Reverse = false;
                State.ElapsedSeconds = 0.0f;
                ApplyClipAtTime(State.Clip, 0.0f);
            }
        }
    }

    public bool Play(string Name, bool Restart = true, bool Reverse = false)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }
        PlaybackState? State;
        if (!ClipsByName.TryGetValue(Name.Trim(), out State) || State is null)
        {
            return false;
        }
        var Duration = MathF.Max(0.01f, State.Clip.Duration);
        if (Restart || !State.Active)
        {
            State.ElapsedSeconds = Reverse ? Duration : 0.0f;
        }
        State.Reverse = Reverse;
        State.Active = true;
        ApplyClipAtTime(State.Clip, State.ElapsedSeconds);
        return true;
    }

    public bool Stop(string Name, bool ResetToStart = false)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }
        PlaybackState? State;
        if (!ClipsByName.TryGetValue(Name.Trim(), out State) || State is null)
        {
            return false;
        }
        State.Active = false;
        if (ResetToStart)
        {
            State.ElapsedSeconds = 0.0f;
            ResetClipTargets(State.Clip);
        }
        return true;
    }

    public void StopAll(bool ResetTargets = true)
    {
        foreach (var State in ClipsByName.Values)
        {
            State.Active = false;
            State.ElapsedSeconds = 0.0f;
            if (ResetTargets)
            {
                ResetClipTargets(State.Clip);
            }
        }
    }

    public bool IsPlaying(string Name)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }
        PlaybackState? State;
        return ClipsByName.TryGetValue(Name.Trim(), out State) && State is not null && State.Active;
    }

    public void Tick(float DeltaSeconds)
    {
        if (DeltaSeconds <= 0.0f)
        {
            return;
        }
        foreach (var State in ClipsByName.Values)
        {
            if (!State.Active)
            {
                continue;
            }
            var Duration = MathF.Max(0.01f, State.Clip.Duration);
            State.ElapsedSeconds += State.Reverse ? -DeltaSeconds : DeltaSeconds;
            if (State.Clip.Loop)
            {
                while (State.ElapsedSeconds >= Duration)
                {
                    State.ElapsedSeconds -= Duration;
                }
                while (State.ElapsedSeconds < 0.0f)
                {
                    State.ElapsedSeconds += Duration;
                }
                ApplyClipAtTime(State.Clip, State.ElapsedSeconds);
            }
            else
            {
                if (!State.Reverse && State.ElapsedSeconds >= Duration)
                {
                    State.ElapsedSeconds = Duration;
                    ApplyClipAtTime(State.Clip, Duration);
                    State.Active = false;
                }
                else if (State.Reverse && State.ElapsedSeconds <= 0.0f)
                {
                    State.ElapsedSeconds = 0.0f;
                    ApplyClipAtTime(State.Clip, 0.0f);
                    State.Active = false;
                }
                else
                {
                    ApplyClipAtTime(State.Clip, State.ElapsedSeconds);
                }
            }
        }
    }

    private void ValidateTrackTargets(UiAnimationClipData Clip, List<UiInstantiationDiagnostic>? Diagnostics)
    {
        if (Diagnostics is null || Clip.Tracks is null)
        {
            return;
        }
        for (var Index = 0; Index < Clip.Tracks.Count; Index++)
        {
            var Track = Clip.Tracks[Index];
            if (!WidgetsById.ContainsKey(Track.TargetId))
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_ANIMATION_TARGET_MISSING",
                    "warning",
                    Track.TargetId,
                    $"Animation '{Clip.Name}' track '{Track.Property}' references missing widget '#{Track.TargetId}'."));
            }
        }
    }

    private void ResetClipTargets(UiAnimationClipData Clip)
    {
        if (Clip.Tracks is null)
        {
            return;
        }
        for (var Index = 0; Index < Clip.Tracks.Count; Index++)
        {
            UiWidget? Target;
            if (WidgetsById.TryGetValue(Clip.Tracks[Index].TargetId, out Target) && Target is not null)
            {
                Target.ResetAnimationState();
            }
        }
    }

    private void ApplyClipAtTime(UiAnimationClipData Clip, float TimeSeconds)
    {
        if (Clip.Tracks is null)
        {
            return;
        }
        for (var Index = 0; Index < Clip.Tracks.Count; Index++)
        {
            var Track = Clip.Tracks[Index];
            UiWidget? Widget;
            if (!WidgetsById.TryGetValue(Track.TargetId, out Widget) || Widget is null)
            {
                continue;
            }
            if (Track.Keyframes.Count == 0)
            {
                continue;
            }
            EvaluateTrack(Track, TimeSeconds, Widget);
            Widget.InvalidatePaint();
        }
    }

    private static void EvaluateTrack(UiAnimationTrackData Track, float TimeSeconds, UiWidget Target)
    {
        var Keys = Track.Keyframes;
        var Prev = Keys[0];
        var Next = Keys[Keys.Count - 1];
        if (TimeSeconds <= Prev.Time)
        {
            ApplyScalarOrColor(Target, Track.Property, Prev.Value, ParseOptionalColor(Prev.Color));
            return;
        }
        if (TimeSeconds >= Next.Time)
        {
            ApplyScalarOrColor(Target, Track.Property, Next.Value, ParseOptionalColor(Next.Color));
            return;
        }

        for (var Index = 0; Index < Keys.Count - 1; Index++)
        {
            var A = Keys[Index];
            var B = Keys[Index + 1];
            if (TimeSeconds >= A.Time && TimeSeconds <= B.Time)
            {
                var Span = MathF.Max(0.0001f, B.Time - A.Time);
                var RawT = Math.Clamp((TimeSeconds - A.Time) / Span, 0.0f, 1.0f);
                var EasedT = UiEasing.Evaluate(B.Easing, RawT);

                float? InterpValue = null;
                if (A.Value.HasValue && B.Value.HasValue)
                {
                    InterpValue = A.Value.Value + (B.Value.Value - A.Value.Value) * EasedT;
                }
                else
                {
                    InterpValue = B.Value ?? A.Value;
                }

                UiColor? InterpColor = null;
                var ColorA = ParseOptionalColor(A.Color);
                var ColorB = ParseOptionalColor(B.Color);
                if (ColorA.HasValue && ColorB.HasValue)
                {
                    InterpColor = UiColorUtilities.Lerp(ColorA.Value, ColorB.Value, EasedT);
                }
                else
                {
                    InterpColor = ColorB ?? ColorA;
                }

                ApplyScalarOrColor(Target, Track.Property, InterpValue, InterpColor);
                return;
            }
        }
    }

    private static UiColor? ParseOptionalColor(string? Spec)
    {
        if (string.IsNullOrWhiteSpace(Spec))
        {
            return null;
        }
        return UiColor.Parse(Spec.Trim(), UiColor.Transparent);
    }

    private static void ApplyScalarOrColor(UiWidget Target, string Property, float? Value, UiColor? Color)
    {
        switch (Property)
        {
            case "Opacity":
                if (Value.HasValue)
                {
                    Target.RenderOpacityMultiplier = Math.Clamp(Value.Value, 0.0f, 1.0f);
                }
                break;
            case "OffsetX":
                if (Value.HasValue)
                {
                    Target.RenderOffsetX = Value.Value;
                }
                break;
            case "OffsetY":
                if (Value.HasValue)
                {
                    Target.RenderOffsetY = Value.Value;
                }
                break;
            case "Scale":
                if (Value.HasValue)
                {
                    Target.RenderScale = Math.Clamp(Value.Value, 0.05f, 8.0f);
                }
                break;
            case "BackgroundColor":
                Target.AnimatedBackgroundColor = Color;
                break;
            case "TextColor":
                Target.AnimatedTextColor = Color;
                break;
            case "BorderColor":
                Target.AnimatedBorderColor = Color;
                break;
        }
    }
}
