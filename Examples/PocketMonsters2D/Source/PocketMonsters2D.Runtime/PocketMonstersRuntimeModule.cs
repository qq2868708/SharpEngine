using SharpEngine.Modules;
using SharpEngine.UI;

[assembly: SharpEngineModule("PocketMonsters2D.Runtime", "Runtime")]

namespace PocketMonsters2D.Runtime;

public sealed class PocketMonstersRuntimeModule : ISharpEngineModule
{
    private IDisposable? ScreenContract;
    private PocketHudViewModel? ViewModel;
    private PocketGameState? GameState;

    public static PocketGameState? ActiveGameState
    {
        get;
        private set;
    }

    public static PocketHudViewModel? ActiveViewModel
    {
        get;
        private set;
    }

    public void Startup(ModuleContext Context)
    {
        GameState = new PocketGameState();
        ViewModel = new PocketHudViewModel(GameState);
        ActiveGameState = GameState;
        ActiveViewModel = ViewModel;
#if !SHARPENGINE_SERVER
        if (Context.Ui is not null)
        {
            ScreenContract = Context.Ui.RegisterViewModel<PocketHudViewModel>("pocket.game", 1);
            _ = Context.Ui.ShowScreen("project://ui/pocket-game", ViewModel);
        }
#endif
        Context.Logger.Info("PocketMonsters2D.Runtime module started");
    }

    public void Shutdown()
    {
        if (ReferenceEquals(ActiveGameState, GameState))
        {
            ActiveGameState = null;
        }
        if (ReferenceEquals(ActiveViewModel, ViewModel))
        {
            ActiveViewModel = null;
        }
        ScreenContract?.Dispose();
        ScreenContract = null;
        ViewModel = null;
        GameState = null;
    }
}
