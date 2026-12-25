using SharpEngine.Modules;
using System.Text.Json;
using System.Reflection;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.Settings;
using SharpEngine.UI;
using SharpEngine.World;
using SharpEngine.Subsystems;

namespace SharpEngine.Hosting;

/// <summary>Standalone game composition. Editor Play uses the same RuntimeWorld,
/// input service, component catalogs, and scene renderer.</summary>
internal sealed class GameSession : IComponentRuntime, ISubsystemRuntime, IDisposable
{
    public EngineLifetime SubsystemLifetime
    {
        get;
    } = new();
    public RuntimeInstance? Instance
    {
        get;
        private set;
    }
    private ProjectModuleHost? _modules;
    private EngineModuleHost? _engineModules;
    private DevelopmentSettingsRegistry? _settings;
    public RuntimeWorld? RuntimeWorld { get; private set; }
    public AssetRegistry Assets { get; }
    public InputRuntimeService Input { get; }
    public AudioRuntimeService Audio
    {
        get;
    }
    public UiRuntimeService Ui { get; } = new();
    public WorldDocument World { get; private set; } = null!;

    public GameSession(string engineRoot, string manifestPath,
        IUiScreenHost? screenHost, params Assembly[] engineModuleAssemblies)
        : this(engineRoot, manifestPath, screenHost, null, engineModuleAssemblies)
    {
    }

    public GameSession(string engineRoot, string manifestPath,
        IUiScreenHost? screenHost, NativeAudioBridge? audioBridge,
        params Assembly[] engineModuleAssemblies)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
            throw new InvalidDataException("GAME_PROJECT_REQUIRED: Game requires --project <file.sharpproject>");
        manifestPath = Path.GetFullPath(manifestPath);
        var projectRoot = Path.GetDirectoryName(manifestPath)!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (!manifest.RootElement.TryGetProperty("world", out var world) ||
            !world.TryGetProperty("startup", out var startup) ||
            startup.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(startup.GetString()))
            throw new InvalidDataException("GAME_STARTUP_REQUIRED: Project world.startup must name a saved .sworld");
        var worldPath = Path.GetFullPath(Path.Combine(projectRoot, startup.GetString()!));
        if (!worldPath.StartsWith(projectRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !worldPath.EndsWith(".sworld", StringComparison.OrdinalIgnoreCase) || !File.Exists(worldPath))
            throw new InvalidDataException("GAME_STARTUP_INVALID: world.startup must resolve to an existing project .sworld");
        SharpLog.Initialize("Game", projectRoot, engineRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", engineRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", manifestPath);
        Assets = AssetRegistry.Load(engineRoot, projectRoot, manifestPath);
        _ = CookBundleRuntime.VerifyProjectIfCooked(engineRoot, projectRoot, manifestPath, "Game", Assets);
        Input = InputRuntimeService.Load(Assets);
        Audio = new AudioRuntimeService(Assets, audioBridge);
        // Project Modules choose the visible screen; bind the native presentation and
        // asset source before any Module starts so ModuleContext.Ui is usable.
        Ui.AttachScreenHost(screenHost, Assets);
        try
        {
            Instance = new RuntimeInstance(Assets, SubsystemLifetime, Input, "game", Audio);
            _settings = new DevelopmentSettingsRegistry(projectRoot, engineRoot);
            var registry = ComponentRegistry.CreateBuiltin();
            foreach (var EngineAsm in engineModuleAssemblies)
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(EngineAsm.ManifestModule.ModuleHandle);
                UiCustomWidgetRegistry.RegisterAssembly(EngineAsm);
                UiControllerRegistry.RegisterAssembly(EngineAsm);
                UiBehaviorRegistry.RegisterAssembly(EngineAsm);
            }
            _engineModules = EngineModuleHost.Prepare("Game", engineModuleAssemblies);
            _engineModules.Start((id, type) =>
                new ModuleContext(projectRoot, id, type, Ui, Input, this, Audio));
            _modules = ProjectModuleHost.Prepare() ?? throw new InvalidDataException("GAME_MODULES_REQUIRED");
            foreach (var (assembly, id, type, hash) in _modules.Assemblies)
            {
                if (type != "Runtime") throw new InvalidDataException("Game may only start Runtime Modules");
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
                UiCustomWidgetRegistry.RegisterAssembly(assembly);
                UiControllerRegistry.RegisterAssembly(assembly);
                UiBehaviorRegistry.RegisterAssembly(assembly);
                registry.RegisterAssembly(assembly, id, hash);
                _settings.RegisterAssembly(assembly, SettingsScope.Project);
            }
            registry.ValidateRegistrations();
            _modules.Start((id, type) => new ModuleContext(projectRoot, id, type, Ui, Input, this, Audio));
            World = WorldDocument.Load(worldPath, registry);
            if (World.ActiveCamera is null)
                throw new InvalidDataException("GAME_CAMERA_REQUIRED: Startup World must contain an active camera");
            RuntimeWorld = Instance.CreateWorld(World.Data, registry);
            World.ApplyRuntimeFrame(RuntimeWorld.Frame);
            Input.SetRouteEnabled(InputRoute.Editor, false);
            Input.SetRouteEnabled(InputRoute.RuntimeUi, true);
            Input.SetRouteEnabled(InputRoute.Gameplay, true);
            SharpLog.Info("Game", $"Started {manifestPath}; World={worldPath}; entities={World.Entities.Count}",
                new Dictionary<string, string>
                {
                    ["projectManifest"] = manifestPath,
                    ["world"] = worldPath,
                    ["entityCount"] = World.Entities.Count.ToString(),
                });
        }
        catch { Dispose(); throw; }
    }

    public void Update(float Seconds)
    {
        Input.AdvanceFrame(Seconds);
        SubsystemLifetime.Update(Seconds);
        Instance!.Tick(Seconds);
        World.ApplyRuntimeFrame(RuntimeWorld!.Frame);
        Audio.PumpOutput(Seconds);
    }

    /// <summary>Routes one native UI action (for example a click on a composed screen
    /// part) to the runtime UI. Runs on the engine thread during the frame's UI update.</summary>
    public bool HandleScreenAction(string Action)
    {
        try
        {
            return Ui.HandleScreenAction(Action);
        }
        catch (Exception Error)
        {
            SharpLog.Error("Game", $"UI action '{Action}' failed", Error);
            return false;
        }
    }

    public void TickUi(float Seconds, float Width, float Height)
    {
        Ui.Tick(Seconds, Width, Height);
    }

    public void Dispose()
    {
        Ui.ClearScreen();
        Instance?.Dispose();
        Instance = null;
        RuntimeWorld = null;
        Audio?.StopAll();
        Audio?.ClearNativeBuffer();
        Audio?.Dispose();
        _modules?.Dispose(); _modules = null;
        _engineModules?.Dispose(); _engineModules = null;
        SubsystemLifetime.Dispose();
        _settings?.Dispose(); _settings = null;
    }
}
