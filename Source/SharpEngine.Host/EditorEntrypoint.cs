using SharpEngine.Input;
using System.Runtime.InteropServices;
using SharpEngine.Editor;
using SharpEngine.Logging;
using SharpEngine.Modules;
using SharpEngine.Interop;
using SharpEngine.Timeline;
using SharpEngine.Animation;

namespace SharpEngine.Host;

public static class HostEntrypoint
{

    private static EditorRuntime? s_runtime;
    private static EngineModuleHost? s_engineModules;
    private static ProjectModuleHost? s_modules;
    private static ProjectCodeService? s_projectCode;
    private static InputRuntimeService? s_input;
    private static NativeInputWindowBridge? InputWindowBridge;
    private static readonly List<IDisposable> s_inputHandlers = new();

    [UnmanagedCallersOnly]
    public static int Initialize(
        nint WindowHandle,
        uint Width,
        uint Height,
        nint NativeApi)
    {
        var Progress = new NativeStartupProgress(NativeApi);
        try
        {
            var ProjectManifest = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
            if (string.IsNullOrWhiteSpace(ProjectManifest) || !File.Exists(ProjectManifest))
            {
                throw new InvalidDataException("EDITOR_PROJECT_REQUIRED: Open or create a project through Project Selector");
            }
            s_runtime = new EditorRuntime(WindowHandle, Width, Height, NativeApi);
            s_runtime.Initialize(Progress.Report);
            Progress.Report(66, "EditorIntegration", "Registering editor tools and input bindings");
            EditorFirstUse.TryRegister(s_runtime.EngineRoot,
                Path.GetDirectoryName(typeof(HostEntrypoint).Assembly.Location)!);
            s_input = InputRuntimeService.Load(s_runtime.Assets ??
                throw new InvalidOperationException("The asset registry is unavailable"));
            InputWindowBridge = new NativeInputWindowBridge(NativeApi);
            s_input.AttachNativeBridge(InputWindowBridge);
            s_runtime.AttachInputRuntime(s_input);
            RegisterEditorInput(s_runtime, s_input);
            var ModuleRoot = Path.GetDirectoryName(s_runtime.ProjectManifest ??
                Path.Combine(s_runtime.EngineRoot, "engine.json"))!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(TimelineRuntimeModule).Assembly.ManifestModule.ModuleHandle);
            SharpEngine.UI.UiCustomWidgetRegistry.RegisterAssembly(typeof(TimelineRuntimeModule).Assembly);
            SharpEngine.UI.UiControllerRegistry.RegisterAssembly(typeof(TimelineRuntimeModule).Assembly);
            SharpEngine.UI.UiBehaviorRegistry.RegisterAssembly(typeof(TimelineRuntimeModule).Assembly);
            System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(TimelineEditorModule).Assembly.ManifestModule.ModuleHandle);
            SharpEngine.UI.UiCustomWidgetRegistry.RegisterAssembly(typeof(TimelineEditorModule).Assembly);
            SharpEngine.UI.UiControllerRegistry.RegisterAssembly(typeof(TimelineEditorModule).Assembly);
            SharpEngine.UI.UiBehaviorRegistry.RegisterAssembly(typeof(TimelineEditorModule).Assembly);
            System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(AnimationEditorModule).Assembly.ManifestModule.ModuleHandle);
            SharpEngine.UI.UiCustomWidgetRegistry.RegisterAssembly(typeof(AnimationEditorModule).Assembly);
            SharpEngine.UI.UiControllerRegistry.RegisterAssembly(typeof(AnimationEditorModule).Assembly);
            SharpEngine.UI.UiBehaviorRegistry.RegisterAssembly(typeof(AnimationEditorModule).Assembly);
            s_engineModules = EngineModuleHost.Prepare("Editor",
                typeof(TimelineRuntimeModule).Assembly,
                typeof(TimelineEditorModule).Assembly,
                typeof(AnimationEditorModule).Assembly);
            s_engineModules.Start((Id, Type) => Type == "Editor"
                ? new EditorModuleContext(ModuleRoot, Id, s_runtime, s_input)
                : new ModuleContext(ModuleRoot, Id, Type, s_runtime.UiRuntime, s_input, s_runtime, s_runtime.AudioRuntime),
                (Id, Index, Count) => Progress.Report(70 + Index * 7 / Count, Id, "Starting engine module"));
            try
            {
                s_modules = ProjectModuleIntegration.Load(s_runtime, s_input, Progress.Report);
                if (s_modules is null)
                {
                    s_runtime.CompleteComponentRegistration();
                }
            }
            catch (Exception Error)
            {
                s_runtime.SetProjectCodeAvailable(false, "Project code failed to load; edit code and rebuild to recover");
                SharpLog.Error("ProjectModules", "Project code failed to load", Error);
                s_runtime.SetProjectBuildStatus("ReloadFailed", Error.ToString());
            }
            Progress.Report(95, "ProjectCode", "Initializing project build and reload services");
            s_projectCode = new ProjectCodeService(s_runtime, s_input, s_modules);
            s_modules = null; // Ownership transferred to the build/reload service.
            return 0;
        }
        catch (Exception Exception)
        {
            SharpLog.Critical("Editor", "Initialize failed", Exception);
            s_runtime?.StopRuntimeInstance();
            s_modules?.Dispose();
            s_modules = null;
            s_engineModules?.Dispose();
            s_engineModules = null;
            DisposeInputHandlers();
            s_input?.AttachNativeBridge(null);
            InputWindowBridge = null;
            s_runtime?.AttachInputRuntime(null);
            s_input = null;
            s_runtime?.Shutdown();
            s_runtime = null;
            return -1;
        }
    }

    [UnmanagedCallersOnly]
    public static void Update(float deltaSeconds)
    {
        try
        {
            if (s_runtime is { } runtime && s_input is { } input)
            {
                input.SetRouteEnabled(InputRoute.Editor, true);
                input.ObserveGameplayCapture("main", runtime.PlayInputCaptured);
                input.SetRouteEnabled(InputRoute.RuntimeUi,
                    runtime.PlayState != EditorPlayState.Stopped);
                input.SetRouteEnabled(InputRoute.Gameplay,
                    runtime.PlayState == EditorPlayState.Playing && runtime.PlayInputCaptured);
                input.AdvanceFrame(deltaSeconds);
            }
            s_projectCode?.Tick();
            s_runtime?.Update(deltaSeconds);
        }
        catch (Exception exception)
        {
            SharpLog.Error("Editor", "Update failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static void Shutdown()
    {
        try
        {
            s_runtime?.StopRuntimeInstance();
            s_projectCode?.Dispose();
            s_projectCode = null;
            s_modules?.Dispose();
            s_modules = null;
            s_engineModules?.Dispose();
            s_engineModules = null;
            DisposeInputHandlers();
            s_input?.AttachNativeBridge(null);
            InputWindowBridge = null;
            s_runtime?.AttachInputRuntime(null);
            s_input = null;
            s_runtime?.Shutdown();
        }
        catch (Exception exception)
        {
            SharpLog.Error("Editor", "Shutdown failed", exception);
        }
        finally
        {
            s_modules = null;
            s_input = null;
            InputWindowBridge = null;
            s_runtime = null;
            SharpLog.Shutdown();
        }
    }

    [UnmanagedCallersOnly]
    public static void PointerDown(nint windowHandle, int x, int y, uint button)
    {
        try
        {
            s_runtime?.PointerDown(windowHandle, x, y, button);
        }
        catch (Exception exception)
        {
            SharpLog.Error("EditorInput", "PointerDown failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static void InvokeUiAction(nint actionUtf8)
    {
        try
        {
            if (Marshal.PtrToStringUTF8(actionUtf8) is { } action)
                s_runtime?.InvokeUiAction(action);
        }
        catch (Exception exception)
        {
            SharpLog.Error("EditorInput", "UI action failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static void ViewportInput(nint windowHandle, int x, int y,
        uint inputEvent, uint buttons, int wheelDelta)
    {
        try
        {
            s_runtime?.ViewportInput(windowHandle, x, y, inputEvent, buttons, wheelDelta);
        }
        catch (Exception exception)
        {
            SharpLog.Error("EditorInput", "ViewportInput failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static void ViewportKey(uint key, byte pressed, byte viewportFocused)
    {
        try
        {
            s_runtime?.ViewportKey(key, pressed != 0, viewportFocused != 0);
        }
        catch (Exception exception)
        {
            SharpLog.Error("EditorInput", "ViewportKey failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static void InputEvent(nint hostIdUtf8, uint eventKind, uint code,
        int x, int y, float valueX, float valueY, uint buttons, uint modifiers,
        byte uiHandled, byte viewportFocused)
    {
        try
        {
            if (s_runtime is not { } runtime || s_input is not { } input) return;
            var hostId = Marshal.PtrToStringUTF8(hostIdUtf8) ?? "main";
            if (!Enum.IsDefined(typeof(NativeInputEventKind), eventKind)) return;
            var kind = (NativeInputEventKind)eventKind;
            if (hostId == "main" && runtime.PlayState == EditorPlayState.Playing &&
                kind == NativeInputEventKind.PointerDown && code == 0 && viewportFocused != 0)
            {
                runtime.RequestPlayInputCapture();
            }
            input.SetRouteEnabled(InputRoute.RuntimeUi, runtime.PlayState != EditorPlayState.Stopped);
            input.SetRouteEnabled(InputRoute.Gameplay,
                runtime.PlayState == EditorPlayState.Playing && runtime.PlayInputCaptured);
            var handled = input.ProcessNative(hostId, kind, code, x, y, valueX,
                valueY, modifiers, uiHandled != 0, viewportFocused != 0);
            if (kind is NativeInputEventKind.FocusLost or NativeInputEventKind.GameplayCaptureLost)
            {
                if (hostId == "main")
                {
                    runtime.NotifyPlayInputCaptureLost();
                }
                runtime.ViewportKey(0, false, false);
                return;
            }
            if (hostId != "main") return;
            var EditorViewportInputEnabled = runtime.PlayState == EditorPlayState.Stopped;
            if (viewportFocused == 0 && kind is NativeInputEventKind.KeyDown or NativeInputEventKind.PointerDown)
                runtime.ViewportKey(0, false, false);
            if (kind == NativeInputEventKind.CaptureLost)
            {
                runtime.ViewportInput(0, x, y, 2, 0x13, 0);
                return;
            }
            var NonNavigationModifierHeld = (modifiers & (1u | 4u)) != 0;
            var IsCtrlOrAltKey = code is 0x11 or 0xA2 or 0xA3 or 0x12 or 0xA4 or 0xA5;
            if (kind is NativeInputEventKind.KeyUp)
            {
                runtime.ViewportKey(code, false, viewportFocused != 0);
            }
            else if (kind is NativeInputEventKind.KeyDown && (NonNavigationModifierHeld || IsCtrlOrAltKey))
            {
                runtime.ViewportKey(0, false, false);
            }
            else if (EditorViewportInputEnabled && !handled && kind is NativeInputEventKind.KeyDown &&
                     viewportFocused != 0)
            {
                runtime.ViewportKey(code, true, true);
            }
            if (!EditorViewportInputEnabled || viewportFocused == 0) return;
            var viewportEvent = kind switch
            {
                NativeInputEventKind.PointerDown => 1u,
                NativeInputEventKind.PointerUp => 2u,
                NativeInputEventKind.Wheel => 3u,
                NativeInputEventKind.PointerMove => 0u,
                _ => uint.MaxValue,
            };
            if (viewportEvent == uint.MaxValue) return;
            if (!handled || kind == NativeInputEventKind.PointerUp)
                runtime.ViewportInput(0, x, y, viewportEvent, buttons,
                    kind == NativeInputEventKind.Wheel
                        ? (int)MathF.Round(valueY * 120) : 0);
            if (!handled && kind == NativeInputEventKind.PointerDown && code == 0)
                runtime.PointerDown(0, x, y, 1);
        }
        catch (Exception exception)
        {
            SharpLog.Error("EditorInput", "InputEvent failed", exception);
        }
    }

    [UnmanagedCallersOnly]
    public static int RunMcp()
    {
        try
        {
            return McpStdioBridge.Run();
        }
        catch (Exception exception)
        {
            SharpLog.Error("MCP", "MCP failed", exception);
            return -1;
        }
    }

    [UnmanagedCallersOnly]
    public static unsafe uint UiCanvasPointer(
        nint HostIdUtf8,
        nint SlotIdUtf8,
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        nint ExpectedElementIdUtf8,
        byte* OutAccepted,
        byte* OutHandled,
        byte* ResultFragment,
        uint FragmentCapacity)
    {
        try
        {
            return NativeUiBridge.InvokePointer(
                HostIdUtf8,
                SlotIdUtf8,
                EventKind,
                X,
                Y,
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedElementIdUtf8,
                OutAccepted,
                OutHandled,
                ResultFragment,
                FragmentCapacity);
        }
        catch (Exception Exception)
        {
            SharpLog.Error("EditorUiCanvas", "UiCanvasPointer failed", Exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    public static unsafe uint UiCanvasKey(
        nint HostIdUtf8,
        nint SlotIdUtf8,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        nint TextUtf8,
        byte* OutAccepted,
        byte* OutHandled,
        byte* ResultFragment,
        uint FragmentCapacity)
    {
        try
        {
            return NativeUiBridge.InvokeKey(
                HostIdUtf8,
                SlotIdUtf8,
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                OutAccepted,
                OutHandled,
                ResultFragment,
                FragmentCapacity);
        }
        catch (Exception Exception)
        {
            SharpLog.Error("EditorUiCanvas", "UiCanvasKey failed", Exception);
            return 0;
        }
    }

    private static void RegisterEditorInput(EditorRuntime runtime,
        InputRuntimeService input)
    {
        s_inputHandlers.Add(input.BindAction(InputRoute.Editor,
            "engine://input/actions/player.release-pointer", EditorShortcutSettings.GlobalPriority, Event =>
            {
                if (Event.Phase != InputActionPhase.Performed || runtime.PlayState == EditorPlayState.Stopped)
                {
                    return false;
                }
                runtime.ReleasePlayInputCapture();
                return true;
            }));
        // Shortcuts execute the same editor commands as the toolbar and menus. A gesture is
        // consumed even when its command is currently disabled, exactly like a disabled
        // toolbar button still swallows the click: the editor route owns the key either way.
        foreach (var (ActionId, CommandId) in new EditorShortcutSettings().CommandRoutes())
        {
            s_inputHandlers.Add(input.BindAction(InputRoute.Editor, ActionId,
                EditorShortcutSettings.GlobalPriority, Event =>
                {
                    if (Event.Phase != InputActionPhase.Performed)
                    {
                        return false;
                    }
                    if (runtime.ShouldSuppressShortcutForTextInput(Event.HostId, ActionId))
                    {
                        return false;
                    }
                    runtime.InvokeUiAction("editor.command:" + CommandId);
                    return true;
                }));
        }
    }

    private static void DisposeInputHandlers()
    {
        for (var index = s_inputHandlers.Count - 1; index >= 0; index--)
            s_inputHandlers[index].Dispose();
        s_inputHandlers.Clear();
    }
}

