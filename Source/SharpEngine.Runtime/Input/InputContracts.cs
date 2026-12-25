namespace SharpEngine.Input;

public enum InputDeviceKind
{
    Keyboard,
    Mouse,
    Gamepad,
}

public enum InputActionValueType
{
    Button,
    Axis1D,
    Axis2D,
}

public enum InputActionPhase
{
    Started,
    Performed,
    Canceled,
}

public enum InputRoute
{
    Editor,
    RuntimeUi,
    Gameplay,
}

public enum CursorMode : uint
{
    Normal = 0,
    Hidden = 1,
    Locked = 2,
}

public enum WindowMode : uint
{
    Windowed = 0,
    BorderlessFullscreen = 1,
}

public enum GamepadButton
{
    DPadUp = 0,
    DPadDown = 1,
    DPadLeft = 2,
    DPadRight = 3,
    Start = 4,
    Back = 5,
    LeftStick = 6,
    RightStick = 7,
    LeftShoulder = 8,
    RightShoulder = 9,
    South = 10,
    East = 11,
    West = 12,
    North = 13,
}

public enum GamepadAxis
{
    LeftStickX = 0,
    LeftStickY = 1,
    RightStickX = 2,
    RightStickY = 3,
    LeftTrigger = 4,
    RightTrigger = 5,
}

public readonly record struct GamepadState(
    int UserIndex,
    bool Connected,
    uint PacketNumber,
    uint ButtonsMask,
    float LeftStickX,
    float LeftStickY,
    float RightStickX,
    float RightStickY,
    float LeftTrigger,
    float RightTrigger)
{
    public bool IsButtonPressed(GamepadButton Button)
    {
        if (!Connected)
        {
            return false;
        }
        var BitIndex = (int)Button;
        if (BitIndex < 0 || BitIndex > 13)
        {
            return false;
        }
        return (ButtonsMask & (1u << BitIndex)) != 0;
    }

    public float GetAxis(GamepadAxis Axis)
    {
        if (!Connected)
        {
            return 0f;
        }
        return Axis switch
        {
            GamepadAxis.LeftStickX => LeftStickX,
            GamepadAxis.LeftStickY => LeftStickY,
            GamepadAxis.RightStickX => RightStickX,
            GamepadAxis.RightStickY => RightStickY,
            GamepadAxis.LeftTrigger => LeftTrigger,
            GamepadAxis.RightTrigger => RightTrigger,
            _ => 0f,
        };
    }

    public static GamepadState Disconnected(int UserIndex)
    {
        return new GamepadState(UserIndex, false, 0, 0, 0f, 0f, 0f, 0f, 0f, 0f);
    }
}

public sealed record RuntimeInputSnapshot(
    int SchemaVersion,
    ulong StateRevision,
    ulong FrameId,
    string HostId,
    CursorMode CursorMode,
    WindowMode WindowMode,
    bool GameplayCaptured,
    IReadOnlyList<GamepadState> Gamepads,
    IReadOnlyList<string> ActiveContexts,
    IReadOnlyList<InputActionEvent> RecentEvents);

public readonly record struct InputActionValue(float X, float Y = 0)
{
    public bool IsZero => MathF.Abs(X) <= 0.0001f && MathF.Abs(Y) <= 0.0001f;
}

public sealed record InputActionDefinition(
    int SchemaVersion,
    string Id,
    InputActionValueType ValueType,
    bool Continuous);

public sealed record InputBindingDefinition(
    string ActionId,
    string Control,
    float ScaleX,
    float ScaleY,
    IReadOnlyList<string> Modifiers,
    bool ExactModifiers);

public sealed record InputMappingContextDefinition(
    int SchemaVersion,
    string Id,
    InputRoute Route,
    int Priority,
    bool ActivateByDefault,
    IReadOnlyList<InputBindingDefinition> Bindings);

public sealed record InputActionEvent(
    ulong FrameId,
    ulong Sequence,
    string HostId,
    string ContextId,
    string ActionId,
    InputRoute Route,
    InputActionPhase Phase,
    InputActionValue Value,
    InputDeviceKind Device,
    string DeviceId,
    string Control);

public interface IInputRuntime
{
    IReadOnlyList<InputActionDefinition> Actions { get; }
    IReadOnlyList<InputMappingContextDefinition> MappingContexts { get; }
    CursorMode CursorMode
    {
        get;
    }
    WindowMode WindowMode
    {
        get;
    }
    IReadOnlyList<GamepadState> Gamepads
    {
        get;
    }
    IDisposable BindAction(InputRoute route, string actionId, int priority,
        Func<InputActionEvent, bool> handler);
    IDisposable ActivateContext(string contextId);
    bool IsContextActive(string contextId);
    GamepadState GetGamepadState(int UserIndex);
    bool SetGamepadVibration(int UserIndex, float LeftMotor, float RightMotor);
    bool SetCursorMode(CursorMode Mode);
    bool SetWindowMode(WindowMode Mode);
    RuntimeInputSnapshot CaptureSnapshot();
    string DescribeJson();
}
