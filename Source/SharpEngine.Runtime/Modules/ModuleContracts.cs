using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.UI;
using SharpEngine.Input;
using SharpEngine.Logging;
using SharpEngine.SaveGame;
using SharpEngine.Worlds;

namespace SharpEngine.Modules;

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class SharpEngineModuleAttribute(string id, string type) : Attribute
{
    public string Id { get; } = string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException("A module id is required", nameof(id))
        : id.Trim();

    public string Type { get; } = type is "Runtime" or "Editor"
        ? type
        : throw new ArgumentException("Module type must be Runtime or Editor", nameof(type));
}

public interface ISharpEngineModule
{
    void Startup(ModuleContext context);
    void Shutdown();
}

public class ModuleContext
{
    private readonly IWorldTransitionRuntime? WorldsRuntime;
    private readonly ISaveGameRuntime? SaveGameRuntime;

    protected internal ModuleContext(string projectRoot, string moduleId,
        string moduleType, IUiRuntime? ui = null, IInputRuntime? input = null,
        IComponentRuntime? components = null, IAudioRuntime? audio = null,
        IWorldTransitionRuntime? Worlds = null, ISaveGameRuntime? SaveGame = null)
    {
        ProjectRoot = projectRoot;
        ModuleId = moduleId;
        ModuleType = moduleType;
        Ui = ui;
        Input = input;
        Components = components;
        Audio = audio;
        WorldsRuntime = Worlds;
        SaveGameRuntime = SaveGame;
        Logger = SharpLog.For(moduleId);
    }

    public string ProjectRoot { get; }
    public string ModuleId { get; }
    public string ModuleType { get; }
    public IUiRuntime? Ui { get; }
    public IInputRuntime? Input { get; }
    public IComponentRuntime? Components { get; }
    public IAudioRuntime? Audio
    {
        get;
    }
    public SharpEngine.Subsystems.ISubsystemRuntime? Subsystems
    {
        get
        {
            return Components as SharpEngine.Subsystems.ISubsystemRuntime;
        }
    }
    public IWorldTransitionRuntime? Worlds
    {
        get
        {
            if (WorldsRuntime is not null)
            {
                return WorldsRuntime;
            }
            var DirectWorlds = Components as IWorldTransitionRuntime;
            if (DirectWorlds is not null)
            {
                return DirectWorlds;
            }
            return Subsystems?.Instance;
        }
    }
    public ISaveGameRuntime? SaveGame
    {
        get
        {
            if (SaveGameRuntime is not null)
            {
                return SaveGameRuntime;
            }
            return Subsystems?.Instance?.SaveGame;
        }
    }
    /// <summary>Structured logger scoped to this module id.</summary>
    public ISharpLogger Logger { get; }
}

