using SharpEngine.Modules;
using System.Text.Json;
using System.Reflection;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.SaveGame;
using SharpEngine.Settings;
using SharpEngine.UI;
using SharpEngine.World;
using SharpEngine.Worlds;
using SharpEngine.Subsystems;

namespace SharpEngine.Hosting;

/// <summary>Standalone game composition. Editor Play uses the same RuntimeWorld,
/// input service, component catalogs, and scene renderer.</summary>
internal sealed class GameSession : IComponentRuntime, ISubsystemRuntime, IWorldTransitionRuntime, IDisposable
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
    private ComponentRegistry? WorldRegistry;
    public RuntimeWorld? RuntimeWorld
    {
        get;
        private set;
    }
    public RuntimeWorld? ActiveWorld
    {
        get
        {
            return RuntimeWorld;
        }
    }
    public bool HasPendingWorldTransition
    {
        get
        {
            return Instance is not null && Instance.HasPendingWorldTransition;
        }
    }
    public WorldTransitionStatus LastTransitionStatus
    {
        get
        {
            return Instance?.LastTransitionStatus ?? WorldTransitionStatus.None;
        }
    }
    public string? LastTransitionError
    {
        get
        {
            return Instance?.LastTransitionError;
        }
    }
    public event Action<WorldTransitionEvent>? WorldUnloading;
    public event Action<WorldTransitionEvent>? WorldLoaded;
    public AssetRegistry Assets
    {
        get;
    }
    public InputRuntimeService Input
    {
        get;
    }
    public AudioRuntimeService Audio
    {
        get;
    }
    public ISaveGameRuntime SaveGame
    {
        get;
    }
    public UiRuntimeService Ui
    {
        get;
    } = new();
    public WorldDocument World
    {
        get;
        private set;
    } = null!;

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
        {
            throw new InvalidDataException("GAME_PROJECT_REQUIRED: Game requires --project <file.sharpproject>");
        }
        manifestPath = Path.GetFullPath(manifestPath);
        var projectRoot = Path.GetDirectoryName(manifestPath)!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var HasWorld = manifest.RootElement.TryGetProperty("world", out var WorldElement);
        JsonElement StartupElement = default;
        var HasStartup = HasWorld && WorldElement.TryGetProperty("startup", out StartupElement);
        if (!HasStartup || StartupElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(StartupElement.GetString()))
        {
            throw new InvalidDataException("GAME_STARTUP_REQUIRED: Project world.startup must name a saved .sworld");
        }
        var worldPath = Path.GetFullPath(Path.Combine(projectRoot, StartupElement.GetString()!));
        if (!worldPath.StartsWith(projectRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !worldPath.EndsWith(".sworld", StringComparison.OrdinalIgnoreCase) || !File.Exists(worldPath))
        {
            throw new InvalidDataException("GAME_STARTUP_INVALID: world.startup must resolve to an existing project .sworld");
        }
        SharpLog.Initialize("Game", projectRoot, engineRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", engineRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", manifestPath);
        Assets = AssetRegistry.Load(engineRoot, projectRoot, manifestPath);
        _ = CookBundleRuntime.VerifyProjectIfCooked(engineRoot, projectRoot, manifestPath, "Game", Assets);
        Input = InputRuntimeService.Load(Assets);
        Audio = new AudioRuntimeService(Assets, audioBridge);
        var SaveStorage = new FileSaveGameStorage(Path.Combine(projectRoot, "Saved", "SaveGames"));
        SaveGame = new SaveGameService(SaveStorage);
        // Project Modules choose the visible screen; bind the native presentation and
        // asset source before any Module starts so ModuleContext.Ui is usable.
        Ui.AttachScreenHost(screenHost, Assets);
        try
        {
            Instance = new RuntimeInstance(Assets, SubsystemLifetime, Input, "game", Audio, SaveGame);
            Instance.OnClearRuntimeUi = Ui.ClearScreen;
            Instance.ValidateTransitionScene = ValidateGameWorldScene;
            Instance.WorldUnloading += HandleWorldUnloading;
            Instance.WorldLoaded += HandleWorldLoaded;
            _settings = new DevelopmentSettingsRegistry(projectRoot, engineRoot);
            var registry = ComponentRegistry.CreateBuiltin();
            WorldRegistry = registry;
            foreach (var EngineAsm in engineModuleAssemblies)
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(EngineAsm.ManifestModule.ModuleHandle);
                UiCustomWidgetRegistry.RegisterAssembly(EngineAsm);
                UiControllerRegistry.RegisterAssembly(EngineAsm);
                UiBehaviorRegistry.RegisterAssembly(EngineAsm);
            }
            _engineModules = EngineModuleHost.Prepare("Game", engineModuleAssemblies);
            _engineModules.Start((id, type) =>
                new ModuleContext(projectRoot, id, type, Ui, Input, this, Audio, this, SaveGame));
            _modules = ProjectModuleHost.Prepare() ?? throw new InvalidDataException("GAME_MODULES_REQUIRED");
            foreach (var (assembly, id, type, hash) in _modules.Assemblies)
            {
                if (type != "Runtime")
                {
                    throw new InvalidDataException("Game may only start Runtime Modules");
                }
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
                UiCustomWidgetRegistry.RegisterAssembly(assembly);
                UiControllerRegistry.RegisterAssembly(assembly);
                UiBehaviorRegistry.RegisterAssembly(assembly);
                registry.RegisterAssembly(assembly, id, hash);
                _settings.RegisterAssembly(assembly, SettingsScope.Project);
            }
            registry.ValidateRegistrations();
            _modules.Start((id, type) =>
                new ModuleContext(projectRoot, id, type, Ui, Input, this, Audio, this, SaveGame));
            World = WorldDocument.Load(worldPath, registry);
            if (World.ActiveCamera is null)
            {
                throw new InvalidDataException("GAME_CAMERA_REQUIRED: Startup World must contain an active camera");
            }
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
        catch
        {
            Dispose();
            throw;
        }
    }

    public WorldTransitionRequest RequestLoadWorld(
        string WorldIdOrPath,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        if (Instance is null)
        {
            throw new ObjectDisposedException(nameof(GameSession));
        }
        return Instance.RequestLoadWorld(WorldIdOrPath, ClearRuntimeUi, StopAllAudio);
    }

    public WorldTransitionRequest RequestLoadWorld(
        SceneData Scene,
        ComponentRegistry? Registry = null,
        string? SourcePath = null,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        if (Instance is null)
        {
            throw new ObjectDisposedException(nameof(GameSession));
        }
        return Instance.RequestLoadWorld(
            Scene,
            Registry ?? WorldRegistry,
            SourcePath,
            ClearRuntimeUi,
            StopAllAudio);
    }

    public void Update(float Seconds)
    {
        Input.AdvanceFrame(Seconds);
        SubsystemLifetime.Update(Seconds);
        Instance!.Tick(Seconds);
        if (RuntimeWorld is not null)
        {
            World.ApplyRuntimeFrame(RuntimeWorld.Frame);
        }
        Audio.PumpOutput(Seconds);
    }

    private void ValidateGameWorldScene(SceneData Scene)
    {
        var Registry = WorldRegistry ?? ComponentRegistry.CreateBuiltin();
        var Candidate = new WorldDocument(Scene.Clone(), Registry);
        if (Candidate.ActiveCamera is null)
        {
            throw new InvalidDataException("GAME_CAMERA_REQUIRED: Target World must contain an active camera");
        }
    }

    private void HandleWorldUnloading(WorldTransitionEvent Event)
    {
        WorldUnloading?.Invoke(Event);
    }

    private void HandleWorldLoaded(WorldTransitionEvent Event)
    {
        if (Instance is null)
        {
            return;
        }
        var NextWorld = Instance.ActiveWorld;
        if (NextWorld is null)
        {
            return;
        }
        RuntimeWorld = NextWorld;
        WorldRegistry = NextWorld.Registry;
        World = new WorldDocument(NextWorld.Frame, NextWorld.Registry, Event.SourcePath);
        SharpLog.Info("Game", $"Loaded World={Event.SourcePath}; worldId={Event.NextWorldId}; entities={World.Entities.Count}",
            new Dictionary<string, string>
            {
                ["worldId"] = Event.NextWorldId,
                ["world"] = Event.SourcePath,
                ["transitionId"] = Event.TransitionId,
                ["entityCount"] = World.Entities.Count.ToString(),
            });
        WorldLoaded?.Invoke(Event);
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
        if (Instance is not null)
        {
            Instance.WorldUnloading -= HandleWorldUnloading;
            Instance.WorldLoaded -= HandleWorldLoaded;
            Instance.OnClearRuntimeUi = null;
            Instance.ValidateTransitionScene = null;
            Instance.Dispose();
            Instance = null;
        }
        RuntimeWorld = null;
        Audio?.StopAll();
        Audio?.ClearNativeBuffer();
        Audio?.Dispose();
        _modules?.Dispose();
        _modules = null;
        _engineModules?.Dispose();
        _engineModules = null;
        SubsystemLifetime.Dispose();
        _settings?.Dispose();
        _settings = null;
    }
}
