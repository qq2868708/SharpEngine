namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private bool PlayInputRequested;
    internal bool PlayInputCaptured => _nativeApi.IsGameplayInputCaptured();

    internal void RequestPlayInputCapture()
    {
        if (PlayState != EditorPlayState.Playing || !HasLiveUi)
        {
            return;
        }
        MainShell?.FocusViewport();
        PlayInputRequested = _nativeApi.SetGameplayInputCapture(true);
        if (!PlayInputRequested)
        {
            SetStatus("Gameplay input capture is unavailable in this native host");
        }
    }

    internal void ReleasePlayInputCapture()
    {
        PlayInputRequested = false;
        _runtimeWorld?.ClearPlayerInput();
        var Service = _inputRuntime as SharpEngine.Input.InputRuntimeService;
        Service?.SetRouteEnabled(SharpEngine.Input.InputRoute.Gameplay, false);
        Service?.SetCursorMode(SharpEngine.Input.CursorMode.Normal);
        _nativeApi.SetCursorMode(SharpEngine.Input.CursorMode.Normal);
        _nativeApi.SetGameplayInputCapture(false);
        for (var Slot = 0; Slot < 4; Slot++)
        {
            _nativeApi.SetGamepadVibration(Slot, 0f, 0f);
        }
    }

    internal void NotifyPlayInputCaptureLost()
    {
        PlayInputRequested = false;
        _runtimeWorld?.ClearPlayerInput();
        var Service = _inputRuntime as SharpEngine.Input.InputRuntimeService;
        Service?.SetRouteEnabled(SharpEngine.Input.InputRoute.Gameplay, false);
        Service?.SetCursorMode(SharpEngine.Input.CursorMode.Normal);
    }
}
