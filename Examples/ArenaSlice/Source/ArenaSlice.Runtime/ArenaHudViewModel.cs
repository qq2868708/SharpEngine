using SharpEngine.UI;

namespace ArenaSlice.Runtime;

[UiViewModel("arena.hud", 1)]
public sealed partial class ArenaHudViewModel : UiViewModelBase
{
    private string TitleValue = "ARENA VERTICAL SLICE";
    private string ScoreTextValue = "Score: 0";
    private string PhysicsStatusValue = "Physics: Initializing";
    private string NavStatusValue = "AI Nav: Initializing";
    private string AudioStatusValue = "Audio: Standby";
    private double GoalProgressValue = 0.0;
    private int ScoreValue = 0;

    public string Title
    {
        get
        {
            return TitleValue;
        }
        set
        {
            SetField(ref TitleValue, value);
        }
    }

    public string ScoreText
    {
        get
        {
            return ScoreTextValue;
        }
        set
        {
            SetField(ref ScoreTextValue, value);
        }
    }

    public string PhysicsStatus
    {
        get
        {
            return PhysicsStatusValue;
        }
        set
        {
            SetField(ref PhysicsStatusValue, value);
        }
    }

    public string NavStatus
    {
        get
        {
            return NavStatusValue;
        }
        set
        {
            SetField(ref NavStatusValue, value);
        }
    }

    public string AudioStatus
    {
        get
        {
            return AudioStatusValue;
        }
        set
        {
            SetField(ref AudioStatusValue, value);
        }
    }

    public double GoalProgress
    {
        get
        {
            return GoalProgressValue;
        }
        set
        {
            SetField(ref GoalProgressValue, Math.Clamp(value, 0.0, 100.0));
        }
    }

    public int Score
    {
        get
        {
            return ScoreValue;
        }
    }

    public void UpdateTelemetry(
        int CurrentScore,
        int TargetScore,
        int DynamicBodyCount,
        int CollisionCount,
        string NavSummary,
        int ActiveVoices,
        int ChimeCount)
    {
        ScoreValue = CurrentScore;
        ScoreText = $"Score: {CurrentScore}";
        var SafeTarget = Math.Max(1, TargetScore);
        GoalProgress = Math.Clamp((double)CurrentScore / SafeTarget * 100.0, 0.0, 100.0);
        PhysicsStatus = $"Physics: {DynamicBodyCount} dynamic | {CollisionCount} hits";
        NavStatus = NavSummary;
        AudioStatus = $"Audio: {ActiveVoices} voices | Chime x{ChimeCount}";
    }

    [UiCommand("resetScore")]
    public void ResetScore()
    {
        ScoreValue = 0;
        ScoreText = "Score: 0";
        GoalProgress = 0.0;
    }
}
