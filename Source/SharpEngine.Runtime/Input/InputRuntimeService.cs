using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.Modules;

namespace SharpEngine.Input;

internal enum NativeInputEventKind : uint
{
    KeyDown,
    KeyUp,
    PointerMove,
    PointerDown,
    PointerUp,
    Wheel,
    FocusLost,
    CaptureLost,
    GameplayCaptureLost,
}

internal sealed class InputRuntimeService : IInputRuntime
{
    private const int RecentEventLimit = 64;
    private static readonly Regex IdPattern = new(
        "^(engine|project)://input/(actions|contexts)/[a-z0-9][a-z0-9._/-]*$",
        RegexOptions.CultureInvariant);
    private static readonly Regex ControlPattern = new(
        "^(Keyboard|Mouse|Gamepad)/[A-Za-z0-9._-]+$",
        RegexOptions.CultureInvariant);
    private const int MaxGamepadSlotCount = 4;
    private static readonly (GamepadButton Button, string Control)[] GamepadButtonControls =
    {
        (GamepadButton.DPadUp, "Gamepad/DPadUp"),
        (GamepadButton.DPadDown, "Gamepad/DPadDown"),
        (GamepadButton.DPadLeft, "Gamepad/DPadLeft"),
        (GamepadButton.DPadRight, "Gamepad/DPadRight"),
        (GamepadButton.Start, "Gamepad/Start"),
        (GamepadButton.Back, "Gamepad/Back"),
        (GamepadButton.LeftStick, "Gamepad/LeftStickButton"),
        (GamepadButton.RightStick, "Gamepad/RightStickButton"),
        (GamepadButton.LeftShoulder, "Gamepad/LeftShoulder"),
        (GamepadButton.RightShoulder, "Gamepad/RightShoulder"),
        (GamepadButton.South, "Gamepad/South"),
        (GamepadButton.East, "Gamepad/East"),
        (GamepadButton.West, "Gamepad/West"),
        (GamepadButton.North, "Gamepad/North"),
    };
    private static readonly string[] GamepadAxisControls =
    {
        "Gamepad/LeftStick",
        "Gamepad/RightStick",
        "Gamepad/LeftStickX",
        "Gamepad/LeftStickY",
        "Gamepad/RightStickX",
        "Gamepad/RightStickY",
        "Gamepad/LeftTrigger",
        "Gamepad/RightTrigger",
    };
    private static readonly HashSet<string> SupportedControls = Enumerable.Range(1, 255)
        .Select(key => KeyControl((uint)key))
        .Concat(new[]
        {
            "Mouse/Left",
            "Mouse/Right",
            "Mouse/Middle",
            "Mouse/Button3",
            "Mouse/Button4",
            "Mouse/Delta",
            "Mouse/Position",
            "Mouse/Wheel",
        })
        .Concat(GamepadButtonControls.Select(Item => Item.Control))
        .Concat(GamepadAxisControls)
        .ToHashSet(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(
        JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private IReadOnlyList<InputActionDefinition> _actions;
    private IReadOnlyList<InputMappingContextDefinition> _contexts;
    private Dictionary<string, InputActionDefinition> _actionsById;
    private Dictionary<string, InputMappingContextDefinition> _contextsById;
    private readonly Dictionary<string, IReadOnlyList<InputBindingDefinition>> _contextBindings =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _activationCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> DefaultActivatedContexts = new(StringComparer.Ordinal);
    private readonly Dictionary<InputRoute, bool> _routeEnabled = new()
    {
        [InputRoute.Editor] = true,
        [InputRoute.RuntimeUi] = false,
        [InputRoute.Gameplay] = false,
    };
    private readonly Dictionary<string, InputActionValue> _controls =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _uiSuppressedControls = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gameSuppressedControls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _capturedControls =
        new(StringComparer.Ordinal);
    private readonly Dictionary<(string Context, string Action), (InputDeviceKind Device, string Control, string Host, string DeviceId)> _sources = new();
    private readonly GamepadState[] GamepadSlots =
    {
        GamepadState.Disconnected(0),
        GamepadState.Disconnected(1),
        GamepadState.Disconnected(2),
        GamepadState.Disconnected(3),
    };
    private readonly GamepadState[] PollBuffer = new GamepadState[MaxGamepadSlotCount];
    private INativeInputWindowBridge? NativeBridge;
    private CursorMode CurrentCursorMode = CursorMode.Normal;
    private WindowMode CurrentWindowMode = WindowMode.Windowed;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private bool _evaluating;
    private readonly Dictionary<(string Context, string Action), InputActionValue> _values = new();
    private readonly Dictionary<(InputRoute Route, string Action), List<HandlerRegistration>>
        _handlers = new();
    private readonly Queue<InputActionEvent> _recentEvents = new();
    private readonly List<InputDiagnostic> _diagnostics = new();
    private long _nextRegistration;
    private ulong _frameId;
    private ulong _sequence;
    private ulong _stateRevision = 1;
    private int _pointerX;
    private int _pointerY;
    private string _lastHostId = "main";
    private string? CaptureHost;
    private bool GameplayCaptured;

    internal void ObserveGameplayCapture(string HostId, bool Captured)
    {
        CheckThread();
        if (CaptureHost != HostId || GameplayCaptured != Captured)
        {
            CaptureHost = HostId;
            GameplayCaptured = Captured;
            _stateRevision++;
        }
    }

    private InputRuntimeService(IReadOnlyList<InputActionDefinition> actions,
        IReadOnlyList<InputMappingContextDefinition> contexts)
    {
        _actions = NormalizeActions(actions);
        _contexts = NormalizeContexts(contexts);
        _actionsById = _actions.ToDictionary(Value => Value.Id, StringComparer.Ordinal);
        _contextsById = _contexts.ToDictionary(Value => Value.Id, StringComparer.Ordinal);
        foreach (var Context in _contexts)
        {
            _contextBindings[Context.Id] = Context.Bindings;
        }
        foreach (var Context in _contexts)
        {
            if (Context.ActivateByDefault)
            {
                DefaultActivatedContexts.Add(Context.Id);
                _activationCounts[Context.Id] = 1;
            }
        }
    }

    public IReadOnlyList<InputActionDefinition> Actions => _actions;
    public IReadOnlyList<InputMappingContextDefinition> MappingContexts => _contexts;

    public CursorMode CursorMode
    {
        get
        {
            CheckThread();
            return CurrentCursorMode;
        }
    }

    public WindowMode WindowMode
    {
        get
        {
            CheckThread();
            return CurrentWindowMode;
        }
    }

    public IReadOnlyList<GamepadState> Gamepads
    {
        get
        {
            CheckThread();
            return Array.AsReadOnly(GamepadSlots.ToArray());
        }
    }

    public GamepadState GetGamepadState(int UserIndex)
    {
        CheckThread();
        if (UserIndex < 0 || UserIndex >= MaxGamepadSlotCount)
        {
            return GamepadState.Disconnected(UserIndex);
        }
        return GamepadSlots[UserIndex];
    }

    public bool SetGamepadVibration(int UserIndex, float LeftMotor, float RightMotor)
    {
        CheckThread();
        if (UserIndex < 0 || UserIndex >= MaxGamepadSlotCount)
        {
            return false;
        }
        if (NativeBridge is null || !NativeBridge.IsGamepadApiAvailable)
        {
            return false;
        }
        return NativeBridge.SetGamepadVibration(UserIndex, LeftMotor, RightMotor);
    }

    public bool SetCursorMode(CursorMode Mode)
    {
        CheckThread();
        if (!Enum.IsDefined(Mode))
        {
            return false;
        }
        if (NativeBridge is not null)
        {
            if (!NativeBridge.IsCursorApiAvailable)
            {
                return false;
            }
            var Applied = NativeBridge.SetCursorMode(Mode);
            if (!Applied)
            {
                return false;
            }
        }
        if (CurrentCursorMode != Mode)
        {
            CurrentCursorMode = Mode;
            _stateRevision++;
        }
        return true;
    }

    public bool SetWindowMode(WindowMode Mode)
    {
        CheckThread();
        if (!Enum.IsDefined(Mode))
        {
            return false;
        }
        if (NativeBridge is not null)
        {
            if (!NativeBridge.IsWindowApiAvailable)
            {
                return false;
            }
            var Applied = NativeBridge.SetWindowMode(Mode);
            if (!Applied)
            {
                return false;
            }
        }
        if (CurrentWindowMode != Mode)
        {
            CurrentWindowMode = Mode;
            _stateRevision++;
        }
        return true;
    }

    public RuntimeInputSnapshot CaptureSnapshot()
    {
        CheckThread();
        return new RuntimeInputSnapshot(
            1,
            _stateRevision,
            _frameId,
            _lastHostId,
            CurrentCursorMode,
            CurrentWindowMode,
            GameplayCaptured,
            Array.AsReadOnly(GamepadSlots.ToArray()),
            Array.AsReadOnly(ActiveContexts().Select(Context => Context.Id).ToArray()),
            Array.AsReadOnly(_recentEvents.ToArray()));
    }

    internal void AttachNativeBridge(INativeInputWindowBridge? Bridge)
    {
        CheckThread();
        NativeBridge = Bridge;
        if (Bridge is not null)
        {
            if (Bridge.IsCursorApiAvailable)
            {
                CurrentCursorMode = Bridge.GetCursorMode();
            }
            if (Bridge.IsWindowApiAvailable)
            {
                CurrentWindowMode = Bridge.GetWindowMode();
            }
        }
        _stateRevision++;
    }

    internal void UpdateGamepad(GamepadState State)
    {
        CheckThread();
        UpdateGamepads(new[]
        {
            State,
        });
    }

    internal void UpdateGamepads(IReadOnlyList<GamepadState> States)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(States);
        if (_evaluating)
        {
            throw new InvalidOperationException("Recursive input dispatch is not supported");
        }

        var AnySlotChanged = false;
        for (var Index = 0; Index < States.Count; Index++)
        {
            var Incoming = States[Index];
            if (Incoming.UserIndex < 0 || Incoming.UserIndex >= MaxGamepadSlotCount)
            {
                continue;
            }
            var Normalized = NormalizeGamepadState(Incoming);
            if (GamepadSlots[Incoming.UserIndex] != Normalized)
            {
                GamepadSlots[Incoming.UserIndex] = Normalized;
                AnySlotChanged = true;
            }
        }

        var AnyControlChanged = false;
        for (var ButtonIndex = 0; ButtonIndex < GamepadButtonControls.Length; ButtonIndex++)
        {
            var Entry = GamepadButtonControls[ButtonIndex];
            var Pressed = false;
            var SourceSlot = 0;
            for (var SlotIndex = 0; SlotIndex < MaxGamepadSlotCount; SlotIndex++)
            {
                if (GamepadSlots[SlotIndex].IsButtonPressed(Entry.Button))
                {
                    Pressed = true;
                    SourceSlot = SlotIndex;
                    break;
                }
            }
            var NextValue = Pressed ? new InputActionValue(1f) : default;
            if (ApplyGamepadControlValue(Entry.Control, NextValue, $"gamepad:{SourceSlot}"))
            {
                AnyControlChanged = true;
            }
        }

        if (UpdateGamepadStickControl("Gamepad/LeftStick", true))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadStickControl("Gamepad/RightStick", false))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/LeftStickX", GamepadAxis.LeftStickX))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/LeftStickY", GamepadAxis.LeftStickY))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/RightStickX", GamepadAxis.RightStickX))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/RightStickY", GamepadAxis.RightStickY))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/LeftTrigger", GamepadAxis.LeftTrigger))
        {
            AnyControlChanged = true;
        }
        if (UpdateGamepadAxisControl("Gamepad/RightTrigger", GamepadAxis.RightTrigger))
        {
            AnyControlChanged = true;
        }

        if (AnySlotChanged || AnyControlChanged)
        {
            _stateRevision++;
        }
    }

    private static GamepadState NormalizeGamepadState(GamepadState State)
    {
        if (!State.Connected)
        {
            return GamepadState.Disconnected(State.UserIndex);
        }
        return new GamepadState(
            State.UserIndex,
            true,
            State.PacketNumber,
            State.ButtonsMask & 0x3FFFu,
            ClampAxis(State.LeftStickX),
            ClampAxis(State.LeftStickY),
            ClampAxis(State.RightStickX),
            ClampAxis(State.RightStickY),
            ClampTrigger(State.LeftTrigger),
            ClampTrigger(State.RightTrigger));
    }

    private static float ClampAxis(float Value)
    {
        if (!float.IsFinite(Value))
        {
            return 0f;
        }
        return Math.Clamp(Value, -1f, 1f);
    }

    private static float ClampTrigger(float Value)
    {
        if (!float.IsFinite(Value))
        {
            return 0f;
        }
        return Math.Clamp(Value, 0f, 1f);
    }

    private bool UpdateGamepadStickControl(string ControlName, bool LeftStick)
    {
        InputActionValue NextValue = default;
        var SourceSlot = 0;
        for (var SlotIndex = 0; SlotIndex < MaxGamepadSlotCount; SlotIndex++)
        {
            var Slot = GamepadSlots[SlotIndex];
            if (!Slot.Connected)
            {
                continue;
            }
            var X = LeftStick ? Slot.LeftStickX : Slot.RightStickX;
            var Y = LeftStick ? Slot.LeftStickY : Slot.RightStickY;
            var Candidate = new InputActionValue(X, Y);
            if (!Candidate.IsZero)
            {
                NextValue = Candidate;
                SourceSlot = SlotIndex;
                break;
            }
        }
        return ApplyGamepadControlValue(ControlName, NextValue, $"gamepad:{SourceSlot}");
    }

    private bool UpdateGamepadAxisControl(string ControlName, GamepadAxis Axis)
    {
        InputActionValue NextValue = default;
        var SourceSlot = 0;
        for (var SlotIndex = 0; SlotIndex < MaxGamepadSlotCount; SlotIndex++)
        {
            var Slot = GamepadSlots[SlotIndex];
            if (!Slot.Connected)
            {
                continue;
            }
            var Value = Slot.GetAxis(Axis);
            var Candidate = new InputActionValue(Value);
            if (!Candidate.IsZero)
            {
                NextValue = Candidate;
                SourceSlot = SlotIndex;
                break;
            }
        }
        return ApplyGamepadControlValue(ControlName, NextValue, $"gamepad:{SourceSlot}");
    }

    private bool ApplyGamepadControlValue(string ControlName, InputActionValue NextValue,
        string DeviceId)
    {
        var HadPrevious = _controls.TryGetValue(ControlName, out var PreviousValue);
        if (!HadPrevious && NextValue.IsZero)
        {
            return false;
        }
        if (HadPrevious && PreviousValue == NextValue)
        {
            return false;
        }
        _controls[ControlName] = NextValue;
        if (NextValue.IsZero)
        {
            _uiSuppressedControls.Remove(ControlName);
            _gameSuppressedControls.Remove(ControlName);
            _capturedControls.Remove(ControlName);
        }
        _ = EvaluateAll(ControlName, InputDeviceKind.Gamepad, true, DeviceId);
        return true;
    }

    /// <summary>Replaces the bindings of one active mapping context, for example to apply
    /// engine-owned shortcut settings. Validated atomically; invalid input changes nothing.</summary>
    internal bool SetContextBindings(string ContextId, IReadOnlyList<InputBindingDefinition> Bindings,
        out string Error)
    {
        CheckThread();
        Error = string.Empty;
        if (!_contextsById.ContainsKey(ContextId))
        {
            Error = $"Unknown InputMappingContext '{ContextId}'";
            return false;
        }
        var Validated = new List<InputBindingDefinition>(Bindings.Count);
        var Seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var Binding in Bindings)
        {
            if (!_actionsById.ContainsKey(Binding.ActionId))
            {
                Error = $"Unknown InputAction '{Binding.ActionId}'";
                return false;
            }
            if (!float.IsFinite(Binding.ScaleX) || !float.IsFinite(Binding.ScaleY))
            {
                Error = $"Binding '{Binding.ActionId}' requires finite scales";
                return false;
            }
            try
            {
                ValidateControl(Binding.Control, ContextId);
                foreach (var Modifier in Binding.Modifiers)
                {
                    ValidateControl(Modifier, ContextId);
                }
            }
            catch (InvalidDataException Exception)
            {
                Error = Exception.Message;
                return false;
            }
            var Key = Binding.ActionId + "\n" + Binding.Control + "\n" +
                string.Join(',', Binding.Modifiers.OrderBy(value => value, StringComparer.Ordinal)) +
                "\n" + Binding.ExactModifiers;
            if (!Seen.Add(Key))
            {
                Error = $"Duplicate binding '{Binding.Control}' for '{Binding.ActionId}'";
                return false;
            }
            Validated.Add(Binding with
            {
                Modifiers = Array.AsReadOnly(Binding.Modifiers.ToArray()),
            });
        }
        _contextBindings[ContextId] = Array.AsReadOnly(Validated.ToArray());
        _stateRevision++;
        EvaluateAll("Bindings/Changed", InputDeviceKind.Keyboard);
        return true;
    }

    internal IReadOnlyList<InputBindingDefinition> BindingsFor(string ContextId) =>
        _contextBindings.TryGetValue(ContextId, out var Bindings) ? Bindings :
            Array.Empty<InputBindingDefinition>();

    /// <summary>Atomically reloads InputAction and InputMappingContext definitions from the
    /// asset registry while preserving explicit context activations and bound action handlers.</summary>
    internal bool TryReloadAssets(AssetRegistry Assets, out string Error)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(Assets);
        Error = string.Empty;
        IReadOnlyList<InputActionDefinition> NextActions;
        IReadOnlyList<InputMappingContextDefinition> NextContexts;
        Dictionary<string, InputActionDefinition> NextActionsById;
        Dictionary<string, InputMappingContextDefinition> NextContextsById;
        try
        {
            var Loaded = LoadDefinitions(Assets);
            NextActions = NormalizeActions(Loaded.Actions);
            NextContexts = NormalizeContexts(Loaded.Contexts);
            NextActionsById = NextActions.ToDictionary(Value => Value.Id, StringComparer.Ordinal);
            NextContextsById = NextContexts.ToDictionary(Value => Value.Id, StringComparer.Ordinal);
        }
        catch (Exception Exception) when (Exception is InvalidDataException or IOException or
            JsonException or UnauthorizedAccessException or ArgumentException)
        {
            Error = Exception.Message;
            return false;
        }
        _actions = NextActions;
        _contexts = NextContexts;
        _actionsById = NextActionsById;
        _contextsById = NextContextsById;
        _contextBindings.Clear();
        foreach (var Context in _contexts)
        {
            _contextBindings[Context.Id] = Context.Bindings;
        }
        ReconcileContextActivations();
        PruneObsoleteActionStates();
        _stateRevision++;
        EvaluateAll("Assets/Reloaded", InputDeviceKind.Keyboard);
        return true;
    }

    internal static InputRuntimeService Load(AssetRegistry assets)
    {
        var Loaded = LoadDefinitions(assets);
        return new InputRuntimeService(Loaded.Actions, Loaded.Contexts);
    }

    private static (InputActionDefinition[] Actions, InputMappingContextDefinition[] Contexts)
        LoadDefinitions(AssetRegistry Assets)
    {
        ArgumentNullException.ThrowIfNull(Assets);
        var Actions = Assets.Assets
            .Where(Asset => string.Equals(Asset.Type, "InputAction",
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(Asset => Asset.Id, StringComparer.Ordinal)
            .Select(Asset => LoadAction(Assets, Asset))
            .ToArray();
        var ActionIds = Actions.Select(Value => Value.Id).ToHashSet(StringComparer.Ordinal);
        var Contexts = Assets.Assets
            .Where(Asset => string.Equals(Asset.Type, "InputMappingContext",
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(Asset => Asset.Id, StringComparer.Ordinal)
            .Select(Asset => LoadContext(Assets, Asset, ActionIds))
            .ToArray();
        return (Actions, Contexts);
    }

    private static IReadOnlyList<InputActionDefinition> NormalizeActions(
        IReadOnlyList<InputActionDefinition> Actions)
    {
        return Array.AsReadOnly(Actions.OrderBy(Value => Value.Id, StringComparer.Ordinal).ToArray());
    }

    private static IReadOnlyList<InputMappingContextDefinition> NormalizeContexts(
        IReadOnlyList<InputMappingContextDefinition> Contexts)
    {
        return Array.AsReadOnly(Contexts.OrderBy(Value => Value.Id, StringComparer.Ordinal)
            .Select(Context => Context with
            {
                Bindings = Array.AsReadOnly(Context.Bindings.Select(Binding => Binding with
                {
                    Modifiers = Array.AsReadOnly(Binding.Modifiers.ToArray()),
                }).ToArray()),
            })
            .ToArray());
    }

    private void ReconcileContextActivations()
    {
        var NextDefaultActivated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var Context in _contexts)
        {
            if (Context.ActivateByDefault)
            {
                NextDefaultActivated.Add(Context.Id);
            }
        }
        foreach (var RemovedDefault in DefaultActivatedContexts.Where(Id => !NextDefaultActivated.Contains(Id)).ToArray())
        {
            var HasCount = _activationCounts.TryGetValue(RemovedDefault, out var Current);
            if (HasCount)
            {
                if (Current <= 1)
                {
                    _activationCounts.Remove(RemovedDefault);
                }
                else
                {
                    _activationCounts[RemovedDefault] = Current - 1;
                }
            }
        }
        foreach (var AddedDefault in NextDefaultActivated.Where(Id => !DefaultActivatedContexts.Contains(Id)))
        {
            _activationCounts.TryGetValue(AddedDefault, out var Current);
            _activationCounts[AddedDefault] = Current + 1;
        }
        DefaultActivatedContexts.Clear();
        foreach (var ContextId in NextDefaultActivated)
        {
            DefaultActivatedContexts.Add(ContextId);
        }
        foreach (var StaleContextId in _activationCounts.Keys.Where(Id => !_contextsById.ContainsKey(Id)).ToArray())
        {
            _activationCounts.Remove(StaleContextId);
        }
    }

    private void PruneObsoleteActionStates()
    {
        var ValidPairs = new HashSet<(string Context, string Action)>();
        foreach (var Context in _contexts)
        {
            foreach (var Binding in BindingsFor(Context.Id))
            {
                if (_actionsById.ContainsKey(Binding.ActionId))
                {
                    ValidPairs.Add((Context.Id, Binding.ActionId));
                }
            }
        }
        foreach (var Key in _values.Keys.Where(Pair => !ValidPairs.Contains(Pair)).ToArray())
        {
            _values.Remove(Key);
        }
        foreach (var Key in _sources.Keys.Where(Pair => !ValidPairs.Contains(Pair)).ToArray())
        {
            _sources.Remove(Key);
        }
    }

    internal static InputRuntimeService CreateForValidation(
        IReadOnlyList<InputActionDefinition> actions,
        IReadOnlyList<InputMappingContextDefinition> contexts) =>
        new(actions, contexts);

    public IDisposable BindAction(InputRoute route, string actionId, int priority,
        Func<InputActionEvent, bool> handler)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(handler);
        if (!_actionsById.ContainsKey(actionId))
            throw new ArgumentException($"Unknown InputAction '{actionId}'", nameof(actionId));
        var key = (route, actionId);
        var owner = ModuleRegistrationScope.Current;
        var registration = new HandlerRegistration(priority, ++_nextRegistration,
            owner is null ? handler : input => { using var entered = owner.Enter(); return handler(input); });
        if (!_handlers.TryGetValue(key, out var handlers))
            _handlers.Add(key, handlers = new List<HandlerRegistration>());
        handlers.Add(registration);
        handlers.Sort(HandlerRegistration.Compare);
        _stateRevision++;
        return ModuleRegistrationScope.Track(new Registration(() =>
        {
            CheckThread();
            if (_handlers.TryGetValue(key, out var current) && current.Remove(registration))
            {
                if (current.Count == 0) _handlers.Remove(key);
                _stateRevision++;
            }
        }));
    }

    public IDisposable ActivateContext(string contextId)
    {
        CheckThread();
        if (!_contextsById.ContainsKey(contextId))
            throw new ArgumentException($"Unknown InputMappingContext '{contextId}'",
                nameof(contextId));
        _activationCounts.TryGetValue(contextId, out var count);
        _activationCounts[contextId] = count + 1;
        _stateRevision++;
        return ModuleRegistrationScope.Track(new Registration(() =>
        {
            CheckThread();
            if (!_activationCounts.TryGetValue(contextId, out var current)) return;
            if (current <= 1) _activationCounts.Remove(contextId);
            else _activationCounts[contextId] = current - 1;
            _stateRevision++;
            EvaluateAll("Context/Deactivated", InputDeviceKind.Keyboard);
        }));
    }

    public bool IsContextActive(string contextId) =>
        _activationCounts.TryGetValue(contextId, out var count) && count > 0;

    internal void SetRouteEnabled(InputRoute route, bool enabled)
    {
        CheckThread();
        if (_routeEnabled[route] == enabled) return;
        _routeEnabled[route] = enabled;
        _stateRevision++;
        EvaluateAll("Route/Changed", InputDeviceKind.Keyboard);
    }

    internal bool ProcessNative(string hostId, NativeInputEventKind kind, uint code,
        int x, int y, float valueX, float valueY, uint modifiers, bool uiHandled,
        bool viewportFocused)
    {
        CheckThread();
        if (_evaluating) throw new InvalidOperationException("Recursive input dispatch is not supported");
        _lastHostId = string.IsNullOrWhiteSpace(hostId) ? "main" : hostId;
        if (kind is NativeInputEventKind.PointerMove or NativeInputEventKind.PointerDown or
            NativeInputEventKind.PointerUp or NativeInputEventKind.Wheel)
        { _pointerX = x; _pointerY = y; }
        if (kind is NativeInputEventKind.FocusLost or NativeInputEventKind.GameplayCaptureLost)
        {
            _controls.Clear();
            _uiSuppressedControls.Clear();
            _gameSuppressedControls.Clear();
            _capturedControls.Clear();
            if (kind == NativeInputEventKind.FocusLost || CurrentCursorMode == CursorMode.Locked)
            {
                CurrentCursorMode = CursorMode.Normal;
            }
            _stateRevision++;
            return EvaluateAll("Window/Focus", InputDeviceKind.Keyboard);
        }
        if (kind == NativeInputEventKind.CaptureLost)
        {
            foreach (var mouseControl in _controls.Keys.Where(value =>
                         value.StartsWith("Mouse/", StringComparison.Ordinal)).ToArray())
                _controls.Remove(mouseControl);
            _uiSuppressedControls.RemoveWhere(value =>
                value.StartsWith("Mouse/", StringComparison.Ordinal));
            _gameSuppressedControls.RemoveWhere(value => value.StartsWith("Mouse/", StringComparison.Ordinal));
            foreach (var mouseControl in _capturedControls.Keys.Where(value =>
                         value.StartsWith("Mouse/", StringComparison.Ordinal)).ToArray())
                _capturedControls.Remove(mouseControl);
            _stateRevision++;
            return EvaluateAll("Mouse/Capture", InputDeviceKind.Mouse);
        }

        var (control, device, value, isDown, isUp, transient) = kind switch
        {
            NativeInputEventKind.KeyDown => (KeyControl(code), InputDeviceKind.Keyboard,
                new InputActionValue(1), true, false, false),
            NativeInputEventKind.KeyUp => (KeyControl(code), InputDeviceKind.Keyboard,
                new InputActionValue(), false, true, false),
            NativeInputEventKind.PointerDown => (MouseButtonControl(code), InputDeviceKind.Mouse,
                new InputActionValue(1), true, false, false),
            NativeInputEventKind.PointerUp => (MouseButtonControl(code), InputDeviceKind.Mouse,
                new InputActionValue(), false, true, false),
            NativeInputEventKind.PointerMove => ("Mouse/Delta", InputDeviceKind.Mouse,
                new InputActionValue(valueX, valueY), false, false, true),
            NativeInputEventKind.Wheel => ("Mouse/Wheel", InputDeviceKind.Mouse,
                new InputActionValue(valueX, valueY), false, false, true),
            _ => (string.Empty, InputDeviceKind.Keyboard, new InputActionValue(),
                false, false, false),
        };
        if (control.Length == 0) return false;

        // RmlUi and deterministic injection use the same modifier bit layout.
        foreach (var (Name, Mask) in new[] { ("Keyboard/Control", 1u),
                     ("Keyboard/Shift", 2u), ("Keyboard/Alt", 4u) })
        {
            if (Name != control)
            {
                _controls[Name] = new InputActionValue((modifiers & Mask) != 0 ? 1 : 0);
            }
        }

        if (isDown || transient)
        {
            if (uiHandled) _uiSuppressedControls.Add(control);
            if (!viewportFocused) _gameSuppressedControls.Add(control);
        }
        if (kind == NativeInputEventKind.PointerDown && uiHandled)
            foreach (var heldControl in _controls.Where(pair => !pair.Value.IsZero).Select(pair => pair.Key))
                _uiSuppressedControls.Add(heldControl);
        _controls[control] = value;
        if (kind == NativeInputEventKind.PointerMove)
        {
            _controls["Mouse/Position"] = new InputActionValue(x, y);
            if (uiHandled) _uiSuppressedControls.Add("Mouse/Position");
            else _uiSuppressedControls.Remove("Mouse/Position");
            if (!viewportFocused) _gameSuppressedControls.Add("Mouse/Position");
            else _gameSuppressedControls.Remove("Mouse/Position");
        }
        var handled = EvaluateAll(control, device, true);
        if (isUp)
        {
            _uiSuppressedControls.Remove(control);
            _gameSuppressedControls.Remove(control);
            _capturedControls.Remove(control);
            handled |= EvaluateAll(control, device);
        }
        if (transient)
        {
            _uiSuppressedControls.Remove(control);
            _gameSuppressedControls.Remove(control);
            _controls[control] = default;
            handled |= EvaluateAll(control, device);
            _capturedControls.Remove(control);
            if (kind == NativeInputEventKind.PointerMove) _capturedControls.Remove("Mouse/Position");
        }
        _stateRevision++;
        return handled || uiHandled || _capturedControls.ContainsKey(control) ||
            _uiSuppressedControls.Contains(control);
    }

    internal void AdvanceFrame(float deltaSeconds)
    {
        CheckThread();
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        PollNativeBridge();
        _frameId++;
        _stateRevision++;
        foreach (var context in ActiveContexts().ToArray())
        {
            foreach (var actionId in BindingsFor(context.Id).Select(value => value.ActionId)
                         .Distinct(StringComparer.Ordinal).OrderBy(value => value,
                             StringComparer.Ordinal))
            {
                var key = (context.Id, actionId);
                if (!_values.TryGetValue(key, out var value) || value.IsZero ||
                    !_actionsById[actionId].Continuous) continue;
                var source = _sources[key];
                _ = Dispatch(context, _actionsById[actionId], InputActionPhase.Performed,
                    value, source.Device, source.Control, source.DeviceId);
            }
        }
    }

    private void PollNativeBridge()
    {
        if (NativeBridge is null)
        {
            return;
        }
        if (NativeBridge.IsCursorApiAvailable)
        {
            var NativeCursor = NativeBridge.GetCursorMode();
            if (NativeCursor != CurrentCursorMode)
            {
                CurrentCursorMode = NativeCursor;
                _stateRevision++;
            }
        }
        if (NativeBridge.IsWindowApiAvailable)
        {
            var NativeWindow = NativeBridge.GetWindowMode();
            if (NativeWindow != CurrentWindowMode)
            {
                CurrentWindowMode = NativeWindow;
                _stateRevision++;
            }
        }
        if (NativeBridge.IsGamepadApiAvailable)
        {
            for (var Index = 0; Index < MaxGamepadSlotCount; Index++)
            {
                var ReadOk = NativeBridge.TryGetGamepadState(Index, out var State);
                PollBuffer[Index] = ReadOk ? State : GamepadState.Disconnected(Index);
            }
            UpdateGamepads(PollBuffer);
        }
    }

    public string DescribeJson()
    {
        CheckThread();
        var snapshot = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["stateRevision"] = _stateRevision,
            ["frameId"] = _frameId,
            ["hostId"] = _lastHostId,
            ["capture"] = new JsonObject
            {
                ["hostId"] = CaptureHost,
                ["active"] = GameplayCaptured,
            },
            ["cursorMode"] = CurrentCursorMode.ToString(),
            ["windowMode"] = CurrentWindowMode.ToString(),
            ["pointer"] = new JsonObject { ["x"] = _pointerX, ["y"] = _pointerY },
            ["gamepads"] = new JsonArray(GamepadSlots.Select(Slot => (JsonNode?)new JsonObject
            {
                ["userIndex"] = Slot.UserIndex,
                ["connected"] = Slot.Connected,
                ["packetNumber"] = Slot.PacketNumber,
                ["buttons"] = Slot.ButtonsMask,
                ["leftStickX"] = Slot.LeftStickX,
                ["leftStickY"] = Slot.LeftStickY,
                ["rightStickX"] = Slot.RightStickX,
                ["rightStickY"] = Slot.RightStickY,
                ["leftTrigger"] = Slot.LeftTrigger,
                ["rightTrigger"] = Slot.RightTrigger,
            }).ToArray()),
            ["actions"] = JsonSerializer.SerializeToNode(_actions, SnapshotJsonOptions),
            ["contexts"] = new JsonArray(_contexts.Select(context => (JsonNode?)new JsonObject
            {
                ["schemaVersion"] = context.SchemaVersion,
                ["id"] = context.Id,
                ["route"] = context.Route.ToString(),
                ["priority"] = context.Priority,
                ["active"] = IsContextActive(context.Id),
                ["routeEnabled"] = _routeEnabled[context.Route],
                ["bindings"] = JsonSerializer.SerializeToNode(BindingsFor(context.Id),
                    SnapshotJsonOptions),
            }).ToArray()),
            ["controls"] = new JsonArray(_controls.Where(value => !value.Value.IsZero)
                .OrderBy(value => value.Key, StringComparer.Ordinal)
                .Select(value => (JsonNode?)new JsonObject
                {
                    ["id"] = value.Key,
                    ["x"] = value.Value.X,
                    ["y"] = value.Value.Y,
                    ["uiSuppressed"] = _uiSuppressedControls.Contains(value.Key),
                }).ToArray()),
            ["recentEvents"] = JsonSerializer.SerializeToNode(_recentEvents.ToArray(),
                SnapshotJsonOptions),
            ["diagnostics"] = JsonSerializer.SerializeToNode(_diagnostics,
                SnapshotJsonOptions),
        };
        return snapshot.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
            { WriteIndented = true });
    }

    private bool EvaluateAll(string sourceControl, InputDeviceKind device,
        bool captureOnHandled = false, string? deviceId = null)
    {
        if (_evaluating) return false;
        _evaluating = true;
        var ResolvedDeviceId = deviceId ?? DefaultDeviceId(device);
        try
        {
        var handled = false;
        foreach (var context in _contexts.OrderBy(context => context.Route)
                     .ThenByDescending(context => context.Priority)
                     .ThenBy(context => context.Id, StringComparer.Ordinal).ToArray())
        {
            foreach (var actionId in BindingsFor(context.Id).Select(value => value.ActionId)
                         .Distinct(StringComparer.Ordinal).OrderBy(value => value,
                             StringComparer.Ordinal))
            {
                var action = _actionsById[actionId];
                var key = (context.Id, actionId);
                _values.TryGetValue(key, out var before);
                var after = ValueFor(context, action);
                var actionHandled = false;
                var mayStart = BindingsFor(context.Id).Any(binding =>
                        string.Equals(binding.ActionId, actionId, StringComparison.Ordinal) &&
                        (string.Equals(binding.Control, sourceControl, StringComparison.Ordinal) ||
                         sourceControl == "Mouse/Delta" && binding.Control == "Mouse/Position"));
                if (before.IsZero && !mayStart) after = default;
                _values[key] = after;
                if (before.IsZero && !after.IsZero)
                {
                    _sources[key] = (device, sourceControl, _lastHostId, ResolvedDeviceId);
                    actionHandled |= Dispatch(context, action, InputActionPhase.Started,
                        after, device, sourceControl, ResolvedDeviceId);
                    actionHandled |= Dispatch(context, action, InputActionPhase.Performed,
                        after, device, sourceControl, ResolvedDeviceId);
                }
                else if (!before.IsZero && after.IsZero)
                    actionHandled |= Dispatch(context, action, InputActionPhase.Canceled,
                        after, device, sourceControl, ResolvedDeviceId);
                else if (!after.IsZero && before != after)
                    actionHandled |= Dispatch(context, action, InputActionPhase.Performed,
                        after, device, sourceControl, ResolvedDeviceId);
                handled |= actionHandled;
                if (actionHandled && captureOnHandled && !after.IsZero)
                {
                    foreach (var binding in BindingsFor(context.Id).Where(binding => binding.ActionId == actionId))
                        if (_controls.TryGetValue(binding.Control, out var held) && !held.IsZero)
                            _capturedControls[binding.Control] = context.Id;
                    if (sourceControl == "Mouse/Delta")
                    {
                        _capturedControls["Mouse/Delta"] = context.Id;
                        _capturedControls["Mouse/Position"] = context.Id;
                    }
                }
            }
        }
        return handled;
        }
        finally { _evaluating = false; }
    }

    private InputActionValue ValueFor(InputMappingContextDefinition context,
        InputActionDefinition action)
    {
        if (!IsContextActive(context.Id) || !_routeEnabled[context.Route]) return default;
        var x = 0f;
        var y = 0f;
        foreach (var binding in BindingsFor(context.Id).Where(value =>
                     string.Equals(value.ActionId, action.Id, StringComparison.Ordinal)))
        {
            // RmlUi ownership suppresses runtime UI and gameplay input, but never the
            // Editor route: engine shortcuts must keep working while a text field or
            // any other UI control owns the keyboard.
            var UiSuppressed = context.Route != InputRoute.Editor &&
                _uiSuppressedControls.Contains(binding.Control);
            var GameSuppressed = context.Route == InputRoute.Gameplay &&
                _gameSuppressedControls.Contains(binding.Control);
            if (UiSuppressed || GameSuppressed ||
                (_capturedControls.TryGetValue(binding.Control, out var captured) &&
                 IsBelow(context, _contextsById[captured])) ||
                binding.Modifiers.Any(modifier => !_controls.TryGetValue(modifier,
                    out var modifierValue) || modifierValue.IsZero) ||
                binding.ExactModifiers && !ExactModifiers(binding.Modifiers)) continue;
            if (!_controls.TryGetValue(binding.Control, out var value)) continue;
            if (action.ValueType == InputActionValueType.Axis2D)
            {
                if (binding.Control is "Mouse/Delta" or "Mouse/Wheel" or "Mouse/Position" or
                    "Gamepad/LeftStick" or "Gamepad/RightStick")
                {
                    x += value.X * binding.ScaleX;
                    y += value.Y * binding.ScaleY;
                }
                else
                {
                    x += value.X * binding.ScaleX;
                    y += value.X * binding.ScaleY;
                }
            }
            else x += (binding.Control == "Mouse/Wheel" ? value.Y : value.X) * binding.ScaleX;
        }
        return action.ValueType switch
        {
            InputActionValueType.Button => new InputActionValue(MathF.Abs(x) > 0.0001f ? 1 : 0),
            InputActionValueType.Axis1D => new InputActionValue(x),
            _ => new InputActionValue(x, y),
        };
    }

    private bool Dispatch(InputMappingContextDefinition context,
        InputActionDefinition action, InputActionPhase phase, InputActionValue value,
        InputDeviceKind device, string control, string? deviceId = null)
    {
        var ResolvedDeviceId = deviceId ?? DefaultDeviceId(device);
        var HasOrigin = _sources.TryGetValue((context.Id, action.Id), out var origin);
        if (HasOrigin)
        {
            device = origin.Device;
            control = origin.Control;
            if (!string.IsNullOrEmpty(origin.DeviceId))
            {
                ResolvedDeviceId = origin.DeviceId;
            }
        }
        var input = new InputActionEvent(_frameId, ++_sequence, origin.Host ?? _lastHostId, context.Id,
            action.Id, context.Route, phase, value, device,
            ResolvedDeviceId, control);
        _recentEvents.Enqueue(input);
        while (_recentEvents.Count > RecentEventLimit) _recentEvents.Dequeue();
        _stateRevision++;
        if (!_handlers.TryGetValue((context.Route, action.Id), out var handlers))
            return false;
        foreach (var registration in handlers.ToArray())
        {
            try
            {
                if (registration.Handler(input)) return true;
            }
            catch (Exception exception)
            {
                var diagnostic = new InputDiagnostic("SEINPUT_HANDLER_FAILED", "error",
                    action.Id, "handler", "a non-throwing input handler",
                    exception.GetType().Name, _stateRevision, true, exception.Message);
                _diagnostics.Add(diagnostic);
                if (_diagnostics.Count > RecentEventLimit) _diagnostics.RemoveAt(0);
                SharpLog.Error("Input", $"{diagnostic.Code} {action.Id}", exception,
                    new Dictionary<string, string>
                    {
                        ["code"] = diagnostic.Code,
                        ["action"] = action.Id,
                        ["stateRevision"] = _stateRevision.ToString(),
                    });
            }
        }
        return false;
    }

    private IEnumerable<InputMappingContextDefinition> ActiveContexts() => _contexts
        .Where(context => IsContextActive(context.Id) && _routeEnabled[context.Route])
        .OrderBy(context => context.Route)
        .ThenByDescending(context => context.Priority)
        .ThenBy(context => context.Id, StringComparer.Ordinal);

    private static bool IsBelow(InputMappingContextDefinition context,
        InputMappingContextDefinition owner) => context.Route > owner.Route ||
        context.Route == owner.Route && (context.Priority < owner.Priority ||
            context.Priority == owner.Priority && string.CompareOrdinal(context.Id, owner.Id) > 0);

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Input operations must run on the engine thread");
    }

    private bool ExactModifiers(IReadOnlyList<string> required)
    {
        var requiredSet = required.ToHashSet(StringComparer.Ordinal);
        foreach (var modifier in new[]
                 { "Keyboard/Control", "Keyboard/Shift", "Keyboard/Alt" })
        {
            var pressed = _controls.TryGetValue(modifier, out var value) && !value.IsZero;
            if (pressed != requiredSet.Contains(modifier)) return false;
        }
        return true;
    }

    private static InputActionDefinition LoadAction(AssetRegistry assets,
        AssetDescriptor asset)
    {
        var Path = assets.ResolvePath(asset) ?? throw Error("SEINPUT_ASSET_MISSING",
            asset.Id, "Input asset has no resolvable source path");
        try
        {
            return ParseActionAsset(File.ReadAllText(Path), asset);
        }
        catch (Exception Exception) when (Exception is IOException or JsonException)
        {
            throw Error("SEINPUT_ASSET_INVALID", asset.Id, Exception.Message);
        }
    }

    public static InputActionDefinition ParseActionAsset(string Json,
        AssetDescriptor Asset)
    {
        using var document = JsonDocument.Parse(Json);
        var root = document.RootElement;
        RequireProperties(root, Asset.Id, "$schema", "schemaVersion", "actionId",
            "valueType", "continuous");
        var version = RequiredInt(root, "schemaVersion", Asset.Id);
        if (version != 1)
        {
            throw Error("SEINPUT_SCHEMA_UNSUPPORTED", Asset.Id,
                $"InputAction schemaVersion must be 1, got {version}");
        }
        var id = RequiredString(root, "actionId", Asset.Id);
        ValidateAssetId(Asset, id, "actions");
        var type = ParseEnum<InputActionValueType>(RequiredString(root, "valueType",
            Asset.Id), Asset.Id, "valueType");
        var continuous = RequiredBool(root, "continuous", Asset.Id);
        return new InputActionDefinition(version, id, type, continuous);
    }

    private static InputMappingContextDefinition LoadContext(AssetRegistry assets,
        AssetDescriptor asset, HashSet<string> actionIds)
    {
        var Path = assets.ResolvePath(asset) ?? throw Error("SEINPUT_ASSET_MISSING",
            asset.Id, "Input asset has no resolvable source path");
        try
        {
            return ParseMappingContextAsset(File.ReadAllText(Path), asset, actionIds);
        }
        catch (Exception Exception) when (Exception is IOException or JsonException)
        {
            throw Error("SEINPUT_ASSET_INVALID", asset.Id, Exception.Message);
        }
    }

    public static InputMappingContextDefinition ParseMappingContextAsset(string Json,
        AssetDescriptor Asset, IReadOnlyCollection<string> ActionIds)
    {
        using var document = JsonDocument.Parse(Json);
        var root = document.RootElement;
        RequireProperties(root, Asset.Id, "$schema", "schemaVersion", "contextId",
            "route", "priority", "activateByDefault", "bindings");
        var version = RequiredInt(root, "schemaVersion", Asset.Id);
        if (version != 1)
        {
            throw Error("SEINPUT_SCHEMA_UNSUPPORTED", Asset.Id,
                $"InputMappingContext schemaVersion must be 1, got {version}");
        }
        var id = RequiredString(root, "contextId", Asset.Id);
        ValidateAssetId(Asset, id, "contexts");
        var route = ParseEnum<InputRoute>(RequiredString(root, "route", Asset.Id),
            Asset.Id, "route");
        var priority = RequiredInt(root, "priority", Asset.Id);
        var activate = RequiredBool(root, "activateByDefault", Asset.Id);
        if (!root.TryGetProperty("bindings", out var bindingsNode) ||
            bindingsNode.ValueKind != JsonValueKind.Array)
        {
            throw Error("SEINPUT_FIELD_INVALID", Asset.Id, "bindings must be an array");
        }
        var bindings = new List<InputBindingDefinition>();
        foreach (var binding in bindingsNode.EnumerateArray())
        {
            RequireProperties(binding, Asset.Id, "action", "control", "scaleX",
            "scaleY", "modifiers", "exactModifiers");
            var action = RequiredString(binding, "action", Asset.Id);
            if (!ActionIds.Contains(action))
            {
                throw Error("SEINPUT_ACTION_MISSING", Asset.Id,
                    $"Binding references unknown InputAction '{action}'");
            }
            var control = RequiredString(binding, "control", Asset.Id);
            ValidateControl(control, Asset.Id);
            var scaleX = RequiredFloat(binding, "scaleX", Asset.Id);
            var scaleY = RequiredFloat(binding, "scaleY", Asset.Id);
            if (!binding.TryGetProperty("modifiers", out var modifiersNode) ||
                modifiersNode.ValueKind != JsonValueKind.Array)
            {
                throw Error("SEINPUT_FIELD_INVALID", Asset.Id,
                    "'modifiers' requires an array");
            }
            var modifiers = modifiersNode.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()! :
                throw Error("SEINPUT_FIELD_INVALID", Asset.Id,
                    "modifier controls must be non-empty strings")).ToArray();
            foreach (var modifier in modifiers)
            {
                ValidateControl(modifier, Asset.Id);
            }
            var exactModifiers = RequiredBool(binding, "exactModifiers", Asset.Id);
            bindings.Add(new InputBindingDefinition(action, control, scaleX, scaleY,
                modifiers, exactModifiers));
        }
        return new InputMappingContextDefinition(version, id, route, priority,
            activate, bindings);
    }

    private static void ValidateAssetId(AssetDescriptor asset, string id, string kind)
    {
        if (!string.Equals(asset.Id, id, StringComparison.Ordinal) ||
            !IdPattern.IsMatch(id) || !id.Contains($"/input/{kind}/",
                StringComparison.Ordinal))
            throw Error("SEINPUT_ID_INVALID", asset.Id,
                $"Serialized id '{id}' must exactly match asset id '{asset.Id}'");
    }

    private static void ValidateControl(string control, string assetId)
    {
        if (!ControlPattern.IsMatch(control) || !SupportedControls.Contains(control)) throw Error("SEINPUT_CONTROL_INVALID",
            assetId, $"Invalid input control '{control}'");
    }

    private static void RequireProperties(JsonElement value, string assetId,
        params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw Error("SEINPUT_FIELD_INVALID", assetId, "Expected a JSON object");
        var set = allowed.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw Error("SEINPUT_FIELD_DUPLICATE", assetId, property.Name);
            if (!set.Contains(property.Name))
                throw Error("SEINPUT_FIELD_UNKNOWN", assetId,
                    $"Unknown field '{property.Name}'");
        }
    }

    private static string RequiredString(JsonElement value, string property,
        string assetId) => value.TryGetProperty(property, out var element) &&
        element.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(element.GetString()) ? element.GetString()! :
        throw Error("SEINPUT_FIELD_INVALID", assetId,
            $"'{property}' requires a non-empty string");

    private static int RequiredInt(JsonElement value, string property,
        string assetId) => value.TryGetProperty(property, out var element) &&
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var result) ? result :
        throw Error("SEINPUT_FIELD_INVALID", assetId, $"'{property}' requires an integer");

    private static bool RequiredBool(JsonElement value, string property,
        string assetId) => value.TryGetProperty(property, out var element) &&
        element.ValueKind is JsonValueKind.True or JsonValueKind.False ?
        element.GetBoolean() : throw Error("SEINPUT_FIELD_INVALID", assetId,
            $"'{property}' requires a boolean");

    private static float RequiredFloat(JsonElement value, string property,
        string assetId)
    {
        if (!value.TryGetProperty(property, out var element) ||
            element.ValueKind != JsonValueKind.Number || !element.TryGetSingle(out var result) || !float.IsFinite(result))
            throw Error("SEINPUT_FIELD_INVALID", assetId,
                $"'{property}' requires a finite number");
        return result;
    }

    private static T ParseEnum<T>(string value, string assetId, string property)
        where T : struct, Enum => Enum.TryParse<T>(value, true, out var result) &&
        Enum.IsDefined(result) ? result : throw Error("SEINPUT_FIELD_INVALID", assetId,
            $"'{property}' has unsupported value '{value}'");

    private static InvalidDataException Error(string code, string objectId,
        string message) => new($"{code} [{objectId}] {message}");

    private static string KeyControl(uint key)
    {
        if (key is >= 0x41 and <= 0x5A) return $"Keyboard/{(char)key}";
        if (key is >= 0x30 and <= 0x39) return $"Keyboard/{(char)key}";
        if (key is >= 0x70 and <= 0x87) return $"Keyboard/F{key - 0x6F}";
        return key switch
        {
            0x08 => "Keyboard/Backspace",
            0x09 => "Keyboard/Tab",
            0x0D => "Keyboard/Enter",
            0x10 or 0xA0 or 0xA1 => "Keyboard/Shift",
            0x11 or 0xA2 or 0xA3 => "Keyboard/Control",
            0x12 or 0xA4 or 0xA5 => "Keyboard/Alt",
            0x1B => "Keyboard/Escape",
            0x20 => "Keyboard/Space",
            0x25 => "Keyboard/Left",
            0x26 => "Keyboard/Up",
            0x27 => "Keyboard/Right",
            0x28 => "Keyboard/Down",
            0x2E => "Keyboard/Delete",
            _ => $"Keyboard/VK{key:X2}",
        };
    }

    private static string DefaultDeviceId(InputDeviceKind Device)
    {
        return Device switch
        {
            InputDeviceKind.Mouse => "mouse:0",
            InputDeviceKind.Gamepad => "gamepad:0",
            _ => "keyboard:0",
        };
    }

    private static string MouseButtonControl(uint button) => button switch
    {
        0 => "Mouse/Left",
        1 => "Mouse/Right",
        2 => "Mouse/Middle",
        _ => $"Mouse/Button{button}",
    };

    private sealed record HandlerRegistration(int Priority, long Order,
        Func<InputActionEvent, bool> Handler)
    {
        internal static int Compare(HandlerRegistration left, HandlerRegistration right)
        {
            var priority = right.Priority.CompareTo(left.Priority);
            return priority != 0 ? priority : left.Order.CompareTo(right.Order);
        }
    }

    private sealed class Registration(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private sealed record InputDiagnostic(string Code, string Severity,
        string ObjectId, string FieldPath, string Expected, string Actual,
        ulong StateRevision, bool Retryable, string Message);
}

