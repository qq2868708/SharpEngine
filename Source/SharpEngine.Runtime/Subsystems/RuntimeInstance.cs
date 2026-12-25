using System.Text.Json;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Logging;
using SharpEngine.SaveGame;
using SharpEngine.Worlds;

namespace SharpEngine.Subsystems;

/// <summary>One game run / Editor Play session. Survives worlds created and destroyed within that run.</summary>
public sealed class RuntimeInstance : IWorldTransitionRuntime, IDisposable
{
    private readonly List<RuntimeWorld> ActiveWorlds = new();
    private readonly bool OwnsEngine;
    private readonly bool OwnsAudio;
    private ComponentRegistry? LastRegistry;
    private WorldTransitionRequest? PendingTransition;
    private WorldTransitionStatus TransitionStatus = WorldTransitionStatus.None;
    private string? TransitionError;
    private bool Disposed;
    private bool Disposing;
    private bool Updating;
    public string Id
    {
        get;
    } = Guid.NewGuid().ToString("N");
    public EngineLifetime Engine
    {
        get;
    }
    public AssetRegistry? Assets
    {
        get;
    }
    public IInputRuntime? Input
    {
        get;
    }
    public string? InputHostId
    {
        get;
    }
    public IAudioRuntime Audio
    {
        get;
    }
    public ISaveGameRuntime SaveGame
    {
        get;
    }
    public SubsystemCollection Subsystems
    {
        get;
    }
    internal Action? OnClearRuntimeUi
    {
        get;
        set;
    }
    internal Action<SceneData>? ValidateTransitionScene
    {
        get;
        set;
    }
    public IReadOnlyList<RuntimeWorld> Worlds
    {
        get
        {
            Engine.CheckAccess();
            ObjectDisposedException.ThrowIf(Disposed, this);
            return ActiveWorlds.AsReadOnly();
        }
    }
    public RuntimeWorld? ActiveWorld
    {
        get
        {
            Engine.CheckAccess();
            ObjectDisposedException.ThrowIf(Disposed, this);
            return ActiveWorlds.Count > 0 ? ActiveWorlds[^1] : null;
        }
    }
    public bool HasPendingWorldTransition
    {
        get
        {
            Engine.CheckAccess();
            ObjectDisposedException.ThrowIf(Disposed, this);
            return PendingTransition is not null;
        }
    }
    public WorldTransitionStatus LastTransitionStatus
    {
        get
        {
            Engine.CheckAccess();
            ObjectDisposedException.ThrowIf(Disposed, this);
            return TransitionStatus;
        }
    }
    public string? LastTransitionError
    {
        get
        {
            Engine.CheckAccess();
            ObjectDisposedException.ThrowIf(Disposed, this);
            return TransitionError;
        }
    }
    public event Action<WorldTransitionEvent>? WorldUnloading;
    public event Action<WorldTransitionEvent>? WorldLoaded;

    public RuntimeInstance(AssetRegistry? Assets = null, EngineLifetime? Engine = null)
        : this(Assets, Engine, null, null, null, null)
    {
    }

    public RuntimeInstance(AssetRegistry? Assets, EngineLifetime? Engine,
        IInputRuntime? Input, string? InputHostId, IAudioRuntime? Audio = null,
        ISaveGameRuntime? SaveGame = null)
    {
        OwnsEngine = Engine is null;
        OwnsAudio = Audio is null;
        this.Engine = Engine ?? new();
        this.Assets = Assets;
        this.Input = Input;
        this.InputHostId = InputHostId;
        this.Audio = Audio ?? new AudioRuntimeService(Assets);
        this.SaveGame = SaveGame ?? new SaveGameService(new MemorySaveGameStorage());
        try
        {
            Subsystems = new(this.Engine.Registry, SubsystemScope.Instance, this, this.Engine.Subsystems);
            this.Engine.Attach(this);
        }
        catch
        {
            if (OwnsAudio)
            {
                this.Audio.Dispose();
            }
            if (OwnsEngine)
            {
                this.Engine.Dispose();
            }
            throw;
        }
    }

    public RuntimeWorld CreateWorld(SceneData Scene, ComponentRegistry Registry)
    {
        CheckAccess();
        LastRegistry = Registry;
        return new(Scene, Registry, Assets, this);
    }

    public WorldTransitionRequest RequestLoadWorld(
        string WorldIdOrPath,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        CheckAccess();
        if (string.IsNullOrWhiteSpace(WorldIdOrPath))
        {
            throw new ArgumentException(
                "WORLD_TRANSITION_TARGET_REQUIRED: World id or path is required.",
                nameof(WorldIdOrPath));
        }
        var Request = new WorldTransitionRequest(
            Guid.NewGuid().ToString("N"),
            WorldIdOrPath.Trim(),
            null,
            null,
            null,
            ClearRuntimeUi,
            StopAllAudio);
        PendingTransition = Request;
        TransitionStatus = WorldTransitionStatus.Pending;
        TransitionError = null;
        return Request;
    }

    public WorldTransitionRequest RequestLoadWorld(
        SceneData Scene,
        ComponentRegistry? Registry = null,
        string? SourcePath = null,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        CheckAccess();
        ArgumentNullException.ThrowIfNull(Scene);
        var Request = new WorldTransitionRequest(
            Guid.NewGuid().ToString("N"),
            null,
            Scene.Clone(),
            string.IsNullOrWhiteSpace(SourcePath) ? "<memory>" : SourcePath,
            Registry,
            ClearRuntimeUi,
            StopAllAudio);
        PendingTransition = Request;
        TransitionStatus = WorldTransitionStatus.Pending;
        TransitionError = null;
        return Request;
    }

    public bool CancelPendingWorldTransition()
    {
        CheckAccess();
        if (PendingTransition is null)
        {
            return false;
        }
        PendingTransition = null;
        TransitionStatus = WorldTransitionStatus.Cancelled;
        TransitionError = null;
        return true;
    }

    public bool FlushPendingWorldTransition()
    {
        CheckAccess();
        if (Updating)
        {
            throw new InvalidOperationException(
                "WORLD_TRANSITION_IN_TICK: Pending world transitions flush only outside ticks.");
        }
        if (PendingTransition is null)
        {
            return false;
        }
        var Request = PendingTransition;
        PendingTransition = null;

        var TargetRegistry = Request.Registry ?? ActiveWorld?.Registry ?? LastRegistry ?? ComponentRegistry.CreateBuiltin();
        SceneData NextScene;
        string ResolvedSourcePath;
        try
        {
            if (Request.InlineScene is not null)
            {
                NextScene = Request.InlineScene.Clone();
                ResolvedSourcePath = string.IsNullOrWhiteSpace(Request.SourcePath) ? "<memory>" : Request.SourcePath;
                if (NextScene.IsPrefab)
                {
                    throw new InvalidDataException(
                        "WORLD_TRANSITION_INVALID_KIND: Target scene must be a world, not a prefab.");
                }
                TargetRegistry.MigrateScene(NextScene);
                NextScene.Validate(TargetRegistry);
            }
            else
            {
                ResolvedSourcePath = ResolveWorldPath(Request.WorldIdOrPath!);
                NextScene = ParseWorldFile(ResolvedSourcePath, TargetRegistry);
            }
            ValidateTransitionScene?.Invoke(NextScene);
        }
        catch (Exception Error)
        {
            TransitionStatus = WorldTransitionStatus.Rejected;
            TransitionError = Error.Message;
            SharpLog.Error("World", $"World transition '{Request.TransitionId}' rejected", Error);
            if (Error is InvalidDataException)
            {
                throw;
            }
            throw new InvalidDataException(
                "WORLD_TRANSITION_VALIDATION_FAILED: " + Error.Message,
                Error);
        }

        var PreviousWorld = ActiveWorld;
        var PreviousWorldId = PreviousWorld?.Frame.AuthoritativeScene.WorldId;
        var EventInfo = new WorldTransitionEvent(
            PreviousWorldId,
            NextScene.WorldId,
            ResolvedSourcePath,
            Request.TransitionId);

        WorldUnloading?.Invoke(EventInfo);

        foreach (var World in ActiveWorlds.ToArray().Reverse())
        {
            World.Dispose();
        }

        if (Request.StopAllAudio)
        {
            Audio.StopAll();
        }
        if (Request.ClearRuntimeUi)
        {
            OnClearRuntimeUi?.Invoke();
        }

        _ = CreateWorld(NextScene, TargetRegistry);
        TransitionStatus = WorldTransitionStatus.Succeeded;
        TransitionError = null;
        WorldLoaded?.Invoke(EventInfo);
        return true;
    }

    internal void Attach(RuntimeWorld World)
    {
        CheckAccess();
        Engine.Registry.Run(() =>
        {
        });
        LastRegistry = World.Registry;
        ActiveWorlds.Add(World);
    }

    internal void Detach(RuntimeWorld World)
    {
        ActiveWorlds.Remove(World);
        if (!Disposing && !Disposed)
        {
            Commit();
        }
    }

    internal void Commit() { Subsystems.Commit(); }

    public void Tick(float DeltaSeconds)
    {
        CheckAccess();
        if (Updating)
        {
            throw new InvalidOperationException("Runtime Instance ticks cannot be nested.");
        }
        Updating = true;
        try
        {
            Subsystems.Update(DeltaSeconds);
            foreach (var World in ActiveWorlds.ToArray())
            {
                if (ActiveWorlds.Contains(World))
                {
                    World.Tick(DeltaSeconds);
                }
            }
            Subsystems.Commit();
        }
        finally
        {
            Updating = false;
        }
        _ = FlushPendingWorldTransition();
    }

    public void Step() { Tick(RuntimeWorld.FixedDeltaSeconds); }

    private string ResolveWorldPath(string Target)
    {
        if (Assets is not null)
        {
            var Descriptor = Assets.Find(Target);
            if (Descriptor is not null)
            {
                if (!string.Equals(Descriptor.Type, "World", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"WORLD_TRANSITION_INVALID_TYPE: Asset '{Target}' has type '{Descriptor.Type}', expected 'World'.");
                }
                var ResolvedAssetPath = Assets.ResolvePath(Descriptor);
                if (!Descriptor.Exists || string.IsNullOrWhiteSpace(ResolvedAssetPath) || !File.Exists(ResolvedAssetPath))
                {
                    throw new InvalidDataException(
                        $"WORLD_TRANSITION_NOT_FOUND: World asset '{Target}' file does not exist.");
                }
                return ResolvedAssetPath;
            }
        }

        if (Target.Contains("://", StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"WORLD_TRANSITION_ASSET_NOT_FOUND: World asset '{Target}' was not found in AssetRegistry.");
        }

        if (Target.Any(Character => char.IsControl(Character)))
        {
            throw new InvalidDataException(
                $"WORLD_TRANSITION_INVALID_PATH: World path '{Target}' contains invalid characters.");
        }

        if (!Target.EndsWith(".sworld", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"WORLD_TRANSITION_INVALID_PATH: World path '{Target}' must end with '.sworld'.");
        }

        var Segments = Target.Replace('\\', '/').Split('/');
        foreach (var Segment in Segments)
        {
            if (Segment == "..")
            {
                throw new InvalidDataException(
                    $"WORLD_TRANSITION_INVALID_PATH: World path '{Target}' must be canonical without '..' segments.");
            }
        }

        if (Path.IsPathRooted(Target))
        {
            var FullPath = Path.GetFullPath(Target);
            if (!File.Exists(FullPath))
            {
                throw new InvalidDataException(
                    $"WORLD_TRANSITION_FILE_NOT_FOUND: World file '{Target}' does not exist.");
            }
            return FullPath;
        }

        if (Assets is not null)
        {
            if (!string.IsNullOrWhiteSpace(Assets.ProjectRoot))
            {
                var ProjectCandidate = TryResolveUnderRoot(Assets.ProjectRoot, Target);
                if (ProjectCandidate is not null)
                {
                    return ProjectCandidate;
                }
            }
            if (!string.IsNullOrWhiteSpace(Assets.EngineRoot))
            {
                var EngineCandidate = TryResolveUnderRoot(Assets.EngineRoot, Target);
                if (EngineCandidate is not null)
                {
                    return EngineCandidate;
                }
            }
        }
        else
        {
            var CurrentCandidate = Path.GetFullPath(Target);
            if (File.Exists(CurrentCandidate))
            {
                return CurrentCandidate;
            }
        }

        throw new InvalidDataException(
            $"WORLD_TRANSITION_FILE_NOT_FOUND: World file '{Target}' does not exist.");
    }

    private static string? TryResolveUnderRoot(string Root, string RelativePath)
    {
        var FullRoot = Path.GetFullPath(Root);
        var FullPath = Path.GetFullPath(Path.Combine(FullRoot, RelativePath));
        var ExpectedPrefix = FullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? FullRoot
            : FullRoot + Path.DirectorySeparatorChar;
        if (!FullPath.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"WORLD_TRANSITION_PATH_ESCAPE: World path '{RelativePath}' escapes root directory.");
        }
        if (File.Exists(FullPath))
        {
            return FullPath;
        }
        return null;
    }

    private static SceneData ParseWorldFile(string WorldPath, ComponentRegistry Registry)
    {
        try
        {
            var JsonText = File.ReadAllText(WorldPath);
            var Parsed = SceneData.Parse(JsonText, Registry);
            if (Parsed.IsPrefab)
            {
                throw new InvalidDataException(
                    $"WORLD_TRANSITION_INVALID_KIND: '{WorldPath}' is a prefab, not a world.");
            }
            return Parsed;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or InvalidOperationException or FormatException or NullReferenceException or IOException)
        {
            throw new InvalidDataException(
                $"WORLD_TRANSITION_INVALID_WORLD: Failed to parse '{WorldPath}': {Error.Message}",
                Error);
        }
    }

    private void CheckAccess()
    {
        Engine.CheckAccess();
        ObjectDisposedException.ThrowIf(Disposed || Disposing, this);
    }

    public void Dispose()
    {
        if (Disposed || Disposing)
        {
            return;
        }
        CheckDisposal();
        Disposing = true;
        PendingTransition = null;
        foreach (var World in ActiveWorlds.ToArray().Reverse())
        {
            World.Dispose();
        }
        Subsystems.Dispose();
        if (OwnsAudio)
        {
            Audio.Dispose();
        }
        Engine.Detach(this);
        Disposed = true;
        Disposing = false;
        if (OwnsEngine)
        {
            Engine.Dispose();
        }
    }

    internal void CheckDisposal()
    {
        CheckAccess();
        if (Updating)
        {
            throw new InvalidOperationException("Runtime Instance disposal requires a completed tick.");
        }
        Engine.Registry.Run(() =>
        {
        });
        foreach (var World in ActiveWorlds)
        {
            World.CheckDisposal();
        }
    }
}
