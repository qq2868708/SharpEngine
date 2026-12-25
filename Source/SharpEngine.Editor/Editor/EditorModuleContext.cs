using SharpEngine.Input;
using SharpEngine.Modules;

namespace SharpEngine.Editor;

public sealed class EditorModuleContext : ModuleContext
{
    private readonly EditorRuntime _runtime;

    internal EditorModuleContext(string projectRoot, string moduleId,
        EditorRuntime runtime, IInputRuntime input) : base(projectRoot, moduleId,
            "Editor", runtime.UiRuntime, input, runtime, runtime.AudioRuntime)
    {
        _runtime = runtime;
    }

    internal EditorRuntime EditorRuntime => _runtime;
    public EditorContext Editor => _runtime.Context;

    public IDisposable RegisterEditorExtension(IEditorExtension extension) =>
        _runtime.RegisterExtension(extension);
}
