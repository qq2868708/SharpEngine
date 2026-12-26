using System.Runtime.InteropServices;
using SharpEngine.Input;

namespace SharpEngine.Interop;

/// <summary>Managed abstraction over ManagedHostApi v27 gamepad, cursor mode, and window mode callbacks.</summary>
public interface INativeInputWindowBridge
{
    bool IsGamepadApiAvailable
    {
        get;
    }

    bool IsCursorApiAvailable
    {
        get;
    }

    bool IsWindowApiAvailable
    {
        get;
    }

    bool TryGetGamepadState(int UserIndex, out GamepadState State);

    bool SetGamepadVibration(int UserIndex, float LeftMotor, float RightMotor);

    bool SetCursorMode(CursorMode Mode);

    CursorMode GetCursorMode();

    bool SetWindowMode(WindowMode Mode);

    WindowMode GetWindowMode();
}

internal static unsafe class NativeInputWindowAbi
{
    public const uint MinimumApiVersion = 27;

    public static int GamepadStateSize
    {
        get
        {
            return Marshal.SizeOf<NativeGamepadState>();
        }
    }

    public static int HostApiTableSize
    {
        get
        {
            return sizeof(NativeEngineApiTable);
        }
    }

    public static int GetGamepadStateOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.GetGamepadState - (byte*)&Table);
        }
    }

    public static int SetGamepadVibrationOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.SetGamepadVibration - (byte*)&Table);
        }
    }

    public static int SetCursorModeOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.SetCursorMode - (byte*)&Table);
        }
    }

    public static int GetCursorModeOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.GetCursorMode - (byte*)&Table);
        }
    }

    public static int SetWindowModeOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.SetWindowMode - (byte*)&Table);
        }
    }

    public static int GetWindowModeOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.GetWindowMode - (byte*)&Table);
        }
    }

    public static int UiRectSize
    {
        get
        {
            return Marshal.SizeOf<NativeUiRectF>();
        }
    }

    public static int SetWindowCaptionRegionsOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.SetWindowCaptionRegions - (byte*)&Table);
        }
    }

    public static int InvokeWindowCommandOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.InvokeWindowCommand - (byte*)&Table);
        }
    }

    public static int GetWindowClientSizeOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.GetWindowClientSize - (byte*)&Table);
        }
    }

    public static int SetUiViewportSlotsOffset
    {
        get
        {
            NativeEngineApiTable Table = default;
            return (int)((byte*)&Table.SetUiViewportSlots - (byte*)&Table);
        }
    }
}

/// <summary>Managed wrapper over ManagedHostApi v27 gamepad, cursor mode, and borderless fullscreen callbacks.</summary>
public sealed unsafe class NativeInputWindowBridge : INativeInputWindowBridge
{
    public const uint MinimumApiVersion = NativeInputWindowAbi.MinimumApiVersion;
    public const int MaxGamepadSlots = 4;

    private readonly delegate* unmanaged[Cdecl]<uint, NativeGamepadState*, byte> GetGamepadStateFunction;
    private readonly delegate* unmanaged[Cdecl]<uint, float, float, byte> SetGamepadVibrationFunction;
    private readonly delegate* unmanaged[Cdecl]<uint, byte> SetCursorModeFunction;
    private readonly delegate* unmanaged[Cdecl]<uint> GetCursorModeFunction;
    private readonly delegate* unmanaged[Cdecl]<uint, byte> SetWindowModeFunction;
    private readonly delegate* unmanaged[Cdecl]<uint> GetWindowModeFunction;

    public NativeInputWindowBridge(nint NativeApi)
    {
        if (NativeApi == nint.Zero)
        {
            return;
        }
        var Table = (NativeEngineApiTable*)NativeApi;
        if (Table != null && Table->Version >= MinimumApiVersion)
        {
            GetGamepadStateFunction = Table->GetGamepadState;
            SetGamepadVibrationFunction = Table->SetGamepadVibration;
            SetCursorModeFunction = Table->SetCursorMode;
            GetCursorModeFunction = Table->GetCursorMode;
            SetWindowModeFunction = Table->SetWindowMode;
            GetWindowModeFunction = Table->GetWindowMode;
        }
    }

    public bool IsGamepadApiAvailable
    {
        get
        {
            return GetGamepadStateFunction != null;
        }
    }

    public bool IsCursorApiAvailable
    {
        get
        {
            return SetCursorModeFunction != null && GetCursorModeFunction != null;
        }
    }

    public bool IsWindowApiAvailable
    {
        get
        {
            return SetWindowModeFunction != null && GetWindowModeFunction != null;
        }
    }

    public bool TryGetGamepadState(int UserIndex, out GamepadState State)
    {
        State = GamepadState.Disconnected(UserIndex);
        if (GetGamepadStateFunction == null || UserIndex < 0 || UserIndex >= MaxGamepadSlots)
        {
            return false;
        }

        NativeGamepadState Raw = default;
        var Succeeded = GetGamepadStateFunction((uint)UserIndex, &Raw) != 0;
        if (!Succeeded)
        {
            return false;
        }

        if (Raw.Connected == 0)
        {
            State = GamepadState.Disconnected(UserIndex);
            return true;
        }

        State = new GamepadState(
            UserIndex,
            true,
            Raw.PacketNumber,
            Raw.Buttons & 0x3FFFu,
            SanitizeAxis(Raw.LeftStickX),
            SanitizeAxis(Raw.LeftStickY),
            SanitizeAxis(Raw.RightStickX),
            SanitizeAxis(Raw.RightStickY),
            SanitizeTrigger(Raw.LeftTrigger),
            SanitizeTrigger(Raw.RightTrigger));
        return true;
    }

    public bool SetGamepadVibration(int UserIndex, float LeftMotor, float RightMotor)
    {
        if (SetGamepadVibrationFunction == null || UserIndex < 0 || UserIndex >= MaxGamepadSlots)
        {
            return false;
        }

        var ClampedLeft = SanitizeTrigger(LeftMotor);
        var ClampedRight = SanitizeTrigger(RightMotor);
        return SetGamepadVibrationFunction((uint)UserIndex, ClampedLeft, ClampedRight) != 0;
    }

    public bool SetCursorMode(CursorMode Mode)
    {
        if (SetCursorModeFunction == null || !Enum.IsDefined(Mode))
        {
            return false;
        }
        return SetCursorModeFunction((uint)Mode) != 0;
    }

    public CursorMode GetCursorMode()
    {
        if (GetCursorModeFunction == null)
        {
            return CursorMode.Normal;
        }
        var RawMode = GetCursorModeFunction();
        if (RawMode <= (uint)CursorMode.Locked)
        {
            return (CursorMode)RawMode;
        }
        return CursorMode.Normal;
    }

    public bool SetWindowMode(WindowMode Mode)
    {
        if (SetWindowModeFunction == null || !Enum.IsDefined(Mode))
        {
            return false;
        }
        return SetWindowModeFunction((uint)Mode) != 0;
    }

    public WindowMode GetWindowMode()
    {
        if (GetWindowModeFunction == null)
        {
            return WindowMode.Windowed;
        }
        var RawMode = GetWindowModeFunction();
        if (RawMode <= (uint)WindowMode.BorderlessFullscreen)
        {
            return (WindowMode)RawMode;
        }
        return WindowMode.Windowed;
    }

    private static float SanitizeAxis(float Value)
    {
        if (!float.IsFinite(Value))
        {
            return 0f;
        }
        return Math.Clamp(Value, -1f, 1f);
    }

    private static float SanitizeTrigger(float Value)
    {
        if (!float.IsFinite(Value))
        {
            return 0f;
        }
        return Math.Clamp(Value, 0f, 1f);
    }
}
