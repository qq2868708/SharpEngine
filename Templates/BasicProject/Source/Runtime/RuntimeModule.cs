using SharpEngine.Input;
using SharpEngine.Modules;
using SharpEngine.UI;

namespace __PROJECT_NAMESPACE__;

public sealed class __PROJECT_NAMESPACE__Module : ISharpEngineModule
{
    private IDisposable? MainScreenContract;
    private IDisposable? MoveInput;
    private IDisposable? PrimaryInput;
    private MainScreenViewModel? ViewModel;

    public void Startup(ModuleContext Context)
    {
        ViewModel = new MainScreenViewModel();
        MainScreenContract = Context.Ui?.RegisterViewModel<MainScreenViewModel>(
            "game.main-screen", 1);
        Context.Ui?.ShowScreen("project://ui/main", ViewModel);

        MoveInput = Context.Input?.BindAction(InputRoute.Gameplay,
            "project://input/actions/gameplay.move", 0, Input =>
            {
                if (Input.Phase != InputActionPhase.Performed)
                {
                    Context.Logger.Info($"Move {Input.Phase}: {Input.Value.X}, {Input.Value.Y}");
                }
                return true;
            });
        PrimaryInput = Context.Input?.BindAction(InputRoute.Gameplay,
            "project://input/actions/gameplay.primary", 0, Input =>
            {
                if (Input.Phase == InputActionPhase.Performed)
                {
                    Context.Logger.Info("Primary");
                }
                return true;
            });
    }

    public void Shutdown()
    {
        PrimaryInput?.Dispose();
        PrimaryInput = null;
        MoveInput?.Dispose();
        MoveInput = null;
        MainScreenContract?.Dispose();
        MainScreenContract = null;
        ViewModel = null;
    }
}

[UiViewModel("game.main-screen", 1)]
public sealed partial class MainScreenViewModel : UiViewModelBase
{
    private string TitleValue = "__DISPLAY_NAME__";
    private string SubtitleValue = "Minimal 3D Sample";
    private double HealthValue = 100.0;
    private string StatusMessageValue = "Connected";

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

    public string Subtitle
    {
        get
        {
            return SubtitleValue;
        }
        set
        {
            SetField(ref SubtitleValue, value);
        }
    }

    public double Health
    {
        get
        {
            return HealthValue;
        }
        set
        {
            SetField(ref HealthValue, Math.Clamp(value, 0.0, 100.0));
        }
    }

    public string StatusMessage
    {
        get
        {
            return StatusMessageValue;
        }
        set
        {
            SetField(ref StatusMessageValue, value);
        }
    }

    [UiCommand("heal")]
    public void Heal()
    {
        Health = Math.Min(100.0, Health + 20.0);
        StatusMessage = $"Healed ({Health:0}%)";
    }

    [UiCommand("reset")]
    public void Reset()
    {
        Health = 100.0;
        StatusMessage = "Ready";
    }
}

[UiController("game.main-hud", "Main HUD Controller")]
public sealed partial class MainHudController : UiControllerBase
{
    [UiBindWidget("hud-health-bar")]
    private ProgressBarWidget? HealthBar;

    [UiBindWidget("hud-status-text")]
    private TextWidget? StatusText;

    [UiBindAnimation("HudIntro")]
    private UiAnimationHandle? IntroAnimation;

    protected override void OnMount()
    {
        if (HealthBar is not null && StatusText is not null && IntroAnimation is not null)
        {
            StatusText.Tooltip = $"Animation: {IntroAnimation.Name}";
        }
    }
}
