using SharpEngine.Modules;
using SharpEngine.UI;

[assembly: SharpEngineModule("ArenaSlice.Runtime", "Runtime")]

namespace ArenaSlice.Runtime;

public sealed class ArenaSliceRuntimeModule : ISharpEngineModule
{
    private IDisposable? HudContract;
    private ArenaHudViewModel? HudViewModel;

    public static ArenaHudViewModel? ActiveHudViewModel
    {
        get;
        private set;
    }

    public void Startup(ModuleContext Context)
    {
        HudViewModel = new ArenaHudViewModel();
        ActiveHudViewModel = HudViewModel;
#if !SHARPENGINE_SERVER
        if (Context.Ui is not null)
        {
            HudContract = Context.Ui.RegisterViewModel<ArenaHudViewModel>("arena.hud", 1);
            _ = Context.Ui.ShowScreen("project://ui/arena-hud", HudViewModel);
        }
#endif
        Context.Logger.Info("ArenaSlice.Runtime module started");
    }

    public void Shutdown()
    {
        if (ReferenceEquals(ActiveHudViewModel, HudViewModel))
        {
            ActiveHudViewModel = null;
        }
        HudContract?.Dispose();
        HudContract = null;
        HudViewModel = null;
    }
}
