#pragma once

#include <windows.h>
#include <cstdint>

namespace SharpEngine::Windows
{
    enum class WindowMode : uint32_t
    {
        Windowed = 0,
        BorderlessFullscreen = 1,
    };

    // Borderless fullscreen controller that preserves WINDOWPLACEMENT and window
    // styles across transitions, sizes to MONITORINFO.rcMonitor, and handles Alt+Enter.
    class BorderlessFullscreenController
    {
    public:
        WindowMode GetMode() const { return CurrentMode; }
        bool IsFullscreen() const { return CurrentMode == WindowMode::BorderlessFullscreen; }

        bool SetMode(HWND Window, WindowMode Mode)
        {
            if (Window == nullptr || !IsWindow(Window))
            {
                return false;
            }
            if (Mode == CurrentMode)
            {
                return true;
            }

            if (Mode == WindowMode::BorderlessFullscreen)
            {
                WINDOWPLACEMENT Placement{};
                Placement.length = sizeof(WINDOWPLACEMENT);
                if (!GetWindowPlacement(Window, &Placement))
                {
                    return false;
                }

                HMONITOR Monitor = MonitorFromWindow(Window, MONITOR_DEFAULTTONEAREST);
                MONITORINFO MonitorInfo{};
                MonitorInfo.cbSize = sizeof(MONITORINFO);
                if (!GetMonitorInfoW(Monitor, &MonitorInfo))
                {
                    return false;
                }

                SavedPlacement = Placement;
                SavedStyle = GetWindowLongPtrW(Window, GWL_STYLE);
                SavedExStyle = GetWindowLongPtrW(Window, GWL_EXSTYLE);
                HasSavedState = true;

                LONG_PTR BorderlessStyle =
                    (SavedStyle & ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX |
                                    WS_MAXIMIZEBOX | WS_SYSMENU | WS_MAXIMIZE)) |
                    WS_POPUP;
                if (IsWindowVisible(Window))
                {
                    BorderlessStyle |= WS_VISIBLE;
                }
                const LONG_PTR BorderlessExStyle =
                    SavedExStyle & ~(WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE |
                                     WS_EX_CLIENTEDGE | WS_EX_STATICEDGE);

                SetWindowLongPtrW(Window, GWL_STYLE, BorderlessStyle);
                SetWindowLongPtrW(Window, GWL_EXSTYLE, BorderlessExStyle);

                const RECT& Rect = MonitorInfo.rcMonitor;
                SetWindowPos(
                    Window,
                    HWND_TOP,
                    Rect.left,
                    Rect.top,
                    Rect.right - Rect.left,
                    Rect.bottom - Rect.top,
                    SWP_NOOWNERZORDER | SWP_FRAMECHANGED);

                CurrentMode = WindowMode::BorderlessFullscreen;
                return true;
            }

            if (HasSavedState)
            {
                SetWindowLongPtrW(Window, GWL_STYLE, SavedStyle);
                SetWindowLongPtrW(Window, GWL_EXSTYLE, SavedExStyle);
                SetWindowPlacement(Window, &SavedPlacement);
                SetWindowPos(
                    Window,
                    nullptr,
                    0,
                    0,
                    0,
                    0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER |
                        SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
            }
            CurrentMode = WindowMode::Windowed;
            return true;
        }

        bool Toggle(HWND Window)
        {
            const WindowMode Target = CurrentMode == WindowMode::BorderlessFullscreen
                ? WindowMode::Windowed
                : WindowMode::BorderlessFullscreen;
            return SetMode(Window, Target);
        }

        bool HandleMessage(HWND Window, UINT Message, WPARAM WParam, LPARAM LParam,
            LRESULT& OutResult)
        {
            if (Message == WM_SYSKEYDOWN && WParam == VK_RETURN)
            {
                const bool AltPressed = (LParam & (static_cast<LPARAM>(1) << 29)) != 0;
                const bool IsRepeat = (LParam & (static_cast<LPARAM>(1) << 30)) != 0;
                if (AltPressed)
                {
                    if (!IsRepeat)
                    {
                        Toggle(Window);
                    }
                    OutResult = 0;
                    return true;
                }
            }
            if (Message == WM_SYSCHAR && WParam == VK_RETURN)
            {
                const bool AltPressed = (LParam & (static_cast<LPARAM>(1) << 29)) != 0;
                if (AltPressed)
                {
                    OutResult = 0;
                    return true;
                }
            }
            return false;
        }

    private:
        WindowMode CurrentMode = WindowMode::Windowed;
        WINDOWPLACEMENT SavedPlacement{};
        LONG_PTR SavedStyle = 0;
        LONG_PTR SavedExStyle = 0;
        bool HasSavedState = false;
    };
}
