using SharpEngine.Editor;
using SharpEngine.Modules;

[assembly: SharpEngineModule("UiShowcase.Editor", "Editor")]

namespace UiShowcase.Editor;

public sealed class UiShowcaseEditorModule : ISharpEngineModule
{
    public void Startup(ModuleContext Context)
    {
        if (Context is not EditorModuleContext)
        {
            throw new InvalidOperationException("Editor Module requires EditorModuleContext");
        }
        Context.Logger.Info("UiShowcase.Editor module started");
    }

    public void Shutdown()
    {
    }
}
