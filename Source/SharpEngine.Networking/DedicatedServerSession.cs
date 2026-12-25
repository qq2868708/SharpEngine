using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.SaveGame;
using SharpEngine.Subsystems;
using SharpEngine.Worlds;

namespace SharpEngine.Networking;

public sealed class NetworkServerFrame
{
    internal NetworkServerFrame(ulong ServerTick, RuntimeFrame RuntimeFrame,
        IReadOnlyList<NetworkCommandResult> CommandResults)
    {
        this.ServerTick = ServerTick;
        this.RuntimeFrame = RuntimeFrame;
        this.CommandResults = Array.AsReadOnly(CommandResults.ToArray());
    }

    public ulong ServerTick
    {
        get;
    }

    public RuntimeFrame RuntimeFrame
    {
        get;
    }

    public IReadOnlyList<NetworkCommandResult> CommandResults
    {
        get;
    }
}

/// <summary>Transport-neutral authoritative host for one RuntimeInstance.</summary>
public sealed class DedicatedServerSession : IWorldTransitionRuntime, IDisposable
{
    private readonly List<NetworkCommandEnvelope> PendingCommands = [];
    private bool Disposed;
    private readonly bool OwnsEngine;
    private RuntimeWorld? CurrentWorld;
    private ComponentRegistry? WorldRegistry;

    public DedicatedServerSession(SceneData Scene, ComponentRegistry Registry,
        NetworkSchemaCatalog Schema, AssetRegistry? Assets = null, EngineLifetime? Engine = null)
        : this(Schema, Assets, Engine)
    {
        try
        {
            StartWorld(Scene, Registry);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Creates the instance scope so modules can register before StartWorld initializes components.</summary>
    public DedicatedServerSession(NetworkSchemaCatalog Schema, AssetRegistry? Assets = null, EngineLifetime? Engine = null)
    {
        ArgumentNullException.ThrowIfNull(Schema);
        this.Schema = Schema;
        CommandRouter = new NetworkCommandRouter(Schema);
        Replication = new NetworkReplicationFrameBuilder(Schema);
        OwnsEngine = Engine is null;
        Instance = new RuntimeInstance(Assets, Engine);
        Instance.WorldUnloading += HandleWorldUnloading;
        Instance.WorldLoaded += HandleWorldLoaded;
    }

    public void StartWorld(SceneData Scene, ComponentRegistry Registry)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (CurrentWorld is not null)
        {
            throw new InvalidOperationException("SERVER_WORLD_ALREADY_STARTED: A session starts one World.");
        }
        WorldRegistry = Registry;
        CurrentWorld = Instance.CreateWorld(Scene, Registry);
    }

    public NetworkSchemaCatalog Schema
    {
        get;
    }

    public NetworkCommandRouter CommandRouter
    {
        get;
    }

    public NetworkReplicationFrameBuilder Replication
    {
        get;
    }

    public RuntimeInstance Instance
    {
        get;
    }

    public ISaveGameRuntime SaveGame
    {
        get
        {
            return Instance.SaveGame;
        }
    }

    public RuntimeWorld World
    {
        get
        {
            return CurrentWorld ?? throw new InvalidOperationException("SERVER_WORLD_NOT_STARTED: Call StartWorld after module registration.");
        }
    }

    public RuntimeWorld? ActiveWorld
    {
        get
        {
            return CurrentWorld;
        }
    }

    public bool HasPendingWorldTransition
    {
        get
        {
            return !Disposed && Instance.HasPendingWorldTransition;
        }
    }

    public WorldTransitionStatus LastTransitionStatus
    {
        get
        {
            return Disposed ? WorldTransitionStatus.None : Instance.LastTransitionStatus;
        }
    }

    public string? LastTransitionError
    {
        get
        {
            return Disposed ? null : Instance.LastTransitionError;
        }
    }

    public event Action<WorldTransitionEvent>? WorldUnloading;

    public event Action<WorldTransitionEvent>? WorldLoaded;

    public ulong ServerTick
    {
        get;
        private set;
    }

    public WorldTransitionRequest RequestLoadWorld(
        string WorldIdOrPath,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        return Instance.RequestLoadWorld(WorldIdOrPath, ClearRuntimeUi, StopAllAudio);
    }

    public WorldTransitionRequest RequestLoadWorld(
        SceneData Scene,
        ComponentRegistry? Registry = null,
        string? SourcePath = null,
        bool ClearRuntimeUi = true,
        bool StopAllAudio = false)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        return Instance.RequestLoadWorld(
            Scene,
            Registry ?? WorldRegistry,
            SourcePath,
            ClearRuntimeUi,
            StopAllAudio);
    }

    public void Enqueue(NetworkCommandEnvelope Command)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        World.CheckThread();
        ArgumentNullException.ThrowIfNull(Command);
        PendingCommands.Add(Command);
    }

    public NetworkServerFrame Tick(float DeltaSeconds)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        World.CheckThread();
        if (!float.IsFinite(DeltaSeconds) || DeltaSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(DeltaSeconds));
        }
        if (OwnsEngine)
        {
            Instance.Engine.Update(DeltaSeconds);
        }
        var Tick = ServerTick + 1;
        var Results = new List<NetworkCommandResult>();
        foreach (var Command in PendingCommands.OrderBy(Command => Command.InputSequence)
                     .ThenBy(Command => Command.ConnectionId, StringComparer.Ordinal).ToArray())
        {
            Results.Add(CommandRouter.Execute(Command, World, Tick));
        }

        PendingCommands.Clear();
        Instance.Tick(DeltaSeconds);
        ServerTick = Tick;
        return new NetworkServerFrame(ServerTick, World.Frame, Results);
    }

    public void ForgetConnection(string ConnectionId)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        World.CheckThread();
        PendingCommands.RemoveAll(Command => Command.ConnectionId == ConnectionId);
        CommandRouter.ForgetConnection(ConnectionId);
    }

    public NetworkSnapshot BuildSnapshot(NetworkReplicationBaseline? Baseline = null,
        IReadOnlySet<string>? RelevantEntityIds = null)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        return Replication.Build(World.Frame, Baseline, RelevantEntityIds);
    }

    private void HandleWorldUnloading(WorldTransitionEvent Event)
    {
        PendingCommands.Clear();
        WorldUnloading?.Invoke(Event);
    }

    private void HandleWorldLoaded(WorldTransitionEvent Event)
    {
        PendingCommands.Clear();
        CurrentWorld = Instance.ActiveWorld;
        if (CurrentWorld is not null)
        {
            WorldRegistry = CurrentWorld.Registry;
        }
        WorldLoaded?.Invoke(Event);
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Instance.WorldUnloading -= HandleWorldUnloading;
        Instance.WorldLoaded -= HandleWorldLoaded;
        Instance.Dispose();
        CurrentWorld = null;
        Disposed = true;
    }
}
