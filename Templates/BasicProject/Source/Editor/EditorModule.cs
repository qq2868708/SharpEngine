using SharpEngine.Modules;
using SharpEngine.Editor;

namespace __PROJECT_NAMESPACE__.Editor;

public sealed class __PROJECT_NAMESPACE__EditorModule : ISharpEngineModule
{
    public void Startup(ModuleContext Context)
    {
        if (Context is not EditorModuleContext)
        {
            throw new InvalidOperationException("Editor Module requires EditorModuleContext");
        }
    }

    public void Shutdown()
    {
    }
}
