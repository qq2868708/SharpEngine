using SharpEngine.Modules;
using SharpEngine.UI;

[assembly: SharpEngineModule("TacticalShooter3D.Runtime", "Runtime")]

namespace TacticalShooter3D.Runtime;

public sealed class TacticalShooterRuntimeModule : ISharpEngineModule
{
    private IDisposable? HudContract;
    private ShooterHudViewModel? HudViewModel;

    public static ShooterHudViewModel? ActiveHudViewModel
    {
        get;
        private set;
    }

    public static FpsTpsShooterController? ActiveController
    {
        get;
        internal set;
    }

    public void Startup(ModuleContext Context)
    {
        HudViewModel = new ShooterHudViewModel();
        ActiveHudViewModel = HudViewModel;
#if !SHARPENGINE_SERVER
        if (Context.Ui is not null)
        {
            HudContract = Context.Ui.RegisterViewModel<ShooterHudViewModel>("shooter.hud", 1);
            _ = Context.Ui.ShowScreen("project://ui/shooter-hud", HudViewModel);
        }
#endif
        Context.Logger.Info("TacticalShooter3D.Runtime module started");
    }

    public void Shutdown()
    {
        if (ReferenceEquals(ActiveHudViewModel, HudViewModel))
        {
            ActiveHudViewModel = null;
        }
        ActiveController = null;
        HudContract?.Dispose();
        HudContract = null;
        HudViewModel = null;
    }
}
