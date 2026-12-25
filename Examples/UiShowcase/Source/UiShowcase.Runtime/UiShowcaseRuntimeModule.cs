using SharpEngine.Modules;
using SharpEngine.UI;

[assembly: SharpEngineModule("UiShowcase.Runtime", "Runtime")]

namespace UiShowcase.Runtime;

public sealed class UiShowcaseRuntimeModule : ISharpEngineModule
{
    private IDisposable? DashboardContract;
    private IDisposable? ConfirmModalContract;
    private ShowcaseDashboardViewModel? DashboardViewModel;

    public static ShowcaseDashboardViewModel? ActiveDashboardViewModel
    {
        get;
        private set;
    }

    public static IUiRuntime? ActiveUiRuntime
    {
        get;
        private set;
    }

    public static string? ProjectRootPath
    {
        get;
        private set;
    }

    public void Startup(ModuleContext Context)
    {
        ProjectRootPath = Context.ProjectRoot;
        DashboardViewModel = new ShowcaseDashboardViewModel();
        ActiveDashboardViewModel = DashboardViewModel;

        // Keep explicit references to all showcase UI asset URIs so ProjectCookPipeline discovers them.
        _ = ShowcaseAssetUris.DarkTheme;
        _ = ShowcaseAssetUris.LightTheme;
        _ = ShowcaseAssetUris.Styles;
        _ = ShowcaseAssetUris.StatCard;
        _ = ShowcaseAssetUris.ConfirmModal;

#if !SHARPENGINE_SERVER
        if (Context.Ui is not null)
        {
            ActiveUiRuntime = Context.Ui;
            DashboardContract = Context.Ui.RegisterViewModel<ShowcaseDashboardViewModel>("showcase.dashboard", 1);
            ConfirmModalContract = Context.Ui.RegisterViewModel<ConfirmModalViewModel>("showcase.confirm-modal", 1);
            _ = Context.Ui.ShowScreen(ShowcaseAssetUris.Dashboard, DashboardViewModel);
        }
#endif
        Context.Logger.Info("UiShowcase.Runtime module started");
    }

    public void Shutdown()
    {
        if (ReferenceEquals(ActiveDashboardViewModel, DashboardViewModel))
        {
            ActiveDashboardViewModel = null;
        }
        ActiveUiRuntime = null;
        DashboardContract?.Dispose();
        DashboardContract = null;
        ConfirmModalContract?.Dispose();
        ConfirmModalContract = null;
        DashboardViewModel = null;
    }
}
