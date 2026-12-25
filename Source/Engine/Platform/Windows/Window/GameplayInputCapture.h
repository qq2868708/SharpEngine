#pragma once

#include <windows.h>
#include <cstdint>
#include <vector>

namespace SharpEngine::Windows
{
    enum class CursorMode : uint32_t
    {
        Normal = 0,
        Hidden = 1,
        Locked = 2,
    };

    // Process-local native mechanics. Semantic input still flows through RmlUi/InputRuntime.
    class GameplayInputCapture
    {
    public:
        ~GameplayInputCapture()
        {
            Release();
        }

        bool Acquire(HWND Window, const RECT& ScreenBounds)
        {
            return SetCursorMode(Window, ScreenBounds, CursorMode::Locked);
        }

        bool SetCursorMode(HWND Window, const RECT& ScreenBounds, CursorMode Mode)
        {
            if (Mode == CursorMode::Normal)
            {
                Release();
                return true;
            }
            if (Window == nullptr || !IsWindow(Window))
            {
                Release();
                return false;
            }
            if (Mode == CursorMode::Hidden)
            {
                if (Active)
                {
                    Release();
                }
                Owner = Window;
                Bounds = ScreenBounds;
                CurrentMode = CursorMode::Hidden;
                ApplyHiddenCursorIfInClient(Window);
                return true;
            }

            if (!IsWindowVisible(Window) || IsIconic(Window))
            {
                return false;
            }
            if (Active && Owner == Window)
            {
                Bounds = ScreenBounds;
                CurrentMode = CursorMode::Locked;
                return ClipCursor(&Bounds) != FALSE;
            }
            Release();
            SetForegroundWindow(Window);
            SetFocus(Window);
            if (GetForegroundWindow() != Window)
            {
                return false;
            }
            RAWINPUTDEVICE Mouse{};
            Mouse.usUsagePage = 1;
            Mouse.usUsage = 2;
            Mouse.hwndTarget = Window;
            if (!RegisterRawInputDevices(&Mouse, 1, sizeof(Mouse)))
            {
                return false;
            }
            Owner = Window;
            Bounds = ScreenBounds;
            MouseRegistered = true;
            Active = true;
            CurrentMode = CursorMode::Locked;
            SetCapture(Window);
            if (GetCapture() != Window)
            {
                Release();
                return false;
            }
            if (!ClipCursor(&Bounds))
            {
                Release();
                return false;
            }
            while (ShowCursor(FALSE) >= 0)
            {
                ++CursorAdjustments;
            }
            ++CursorAdjustments;
            AbsoluteKnown = false;
            return true;
        }

        void UpdateBounds(const RECT& ScreenBounds)
        {
            if (Active)
            {
                Bounds = ScreenBounds;
                ClipCursor(&Bounds);
            }
            else if (CurrentMode == CursorMode::Hidden)
            {
                Bounds = ScreenBounds;
            }
        }

        void Release()
        {
            const bool WasActive = Active;
            const bool WasHidden = CurrentMode == CursorMode::Hidden;
            HWND PreviousOwner = Owner;
            Active = false;
            CurrentMode = CursorMode::Normal;
            if (WasActive && GetCapture() == PreviousOwner)
            {
                ReleaseCapture();
            }
            RECT Current{};
            if (WasActive && GetClipCursor(&Current) && EqualRect(&Current, &Bounds))
            {
                ClipCursor(nullptr);
            }
            while (CursorAdjustments > 0)
            {
                ShowCursor(TRUE);
                --CursorAdjustments;
            }
            if (MouseRegistered)
            {
                RAWINPUTDEVICE Mouse{};
                Mouse.usUsagePage = 1;
                Mouse.usUsage = 2;
                Mouse.dwFlags = RIDEV_REMOVE;
                RegisterRawInputDevices(&Mouse, 1, sizeof(Mouse));
            }
            MouseRegistered = false;
            Owner = nullptr;
            AbsoluteKnown = false;
            if (WasHidden && PreviousOwner != nullptr && IsWindow(PreviousOwner))
            {
                RestoreDefaultCursorIfInClient(PreviousOwner);
            }
        }

        bool HandleSetCursor(HWND Window, LPARAM LParam) const
        {
            if (CurrentMode == CursorMode::Normal || Owner != Window)
            {
                return false;
            }
            if (LOWORD(LParam) != HTCLIENT)
            {
                return false;
            }
            SetCursor(nullptr);
            return true;
        }

        bool HandleFocusLoss(HWND Window)
        {
            if (CurrentMode == CursorMode::Normal)
            {
                return false;
            }
            if (Owner != nullptr && Window != nullptr && Owner != Window)
            {
                return false;
            }
            Release();
            return true;
        }

        CursorMode GetCursorMode() const { return CurrentMode; }
        bool IsActive() const { return Active; }
        HWND Window() const { return Owner; }

        bool ReadMouseDelta(LPARAM Message, float& X, float& Y)
        {
            X = 0;
            Y = 0;
            if (!Active)
            {
                return false;
            }
            UINT Size = 0;
            if (GetRawInputData(reinterpret_cast<HRAWINPUT>(Message), RID_INPUT,
                nullptr, &Size, sizeof(RAWINPUTHEADER)) != 0 || Size == 0)
            {
                return false;
            }
            std::vector<BYTE> Data(Size);
            if (GetRawInputData(reinterpret_cast<HRAWINPUT>(Message), RID_INPUT,
                Data.data(), &Size, sizeof(RAWINPUTHEADER)) != Size)
            {
                return false;
            }
            const auto* Input = reinterpret_cast<const RAWINPUT*>(Data.data());
            if (Input->header.dwType != RIM_TYPEMOUSE)
            {
                return false;
            }
            if ((Input->data.mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0)
            {
                X = static_cast<float>(Input->data.mouse.lLastX);
                Y = static_cast<float>(Input->data.mouse.lLastY);
            }
            else
            {
                const bool Virtual = (Input->data.mouse.usFlags & MOUSE_VIRTUAL_DESKTOP) != 0;
                POINT Position{};
                Position.x = MulDiv(Input->data.mouse.lLastX,
                    GetSystemMetrics(Virtual ? SM_CXVIRTUALSCREEN : SM_CXSCREEN), 65535);
                Position.y = MulDiv(Input->data.mouse.lLastY,
                    GetSystemMetrics(Virtual ? SM_CYVIRTUALSCREEN : SM_CYSCREEN), 65535);
                if (AbsoluteKnown)
                {
                    X = static_cast<float>(Position.x - AbsolutePosition.x);
                    Y = static_cast<float>(Position.y - AbsolutePosition.y);
                }
                AbsolutePosition = Position;
                AbsoluteKnown = true;
            }
            return X != 0 || Y != 0;
        }

    private:
        static bool IsCursorInClient(HWND Window)
        {
            POINT Point{};
            if (!GetCursorPos(&Point))
            {
                return false;
            }
            if (!ScreenToClient(Window, &Point))
            {
                return false;
            }
            RECT Client{};
            if (!GetClientRect(Window, &Client))
            {
                return false;
            }
            return PtInRect(&Client, Point) != FALSE;
        }

        static void ApplyHiddenCursorIfInClient(HWND Window)
        {
            if (IsCursorInClient(Window))
            {
                SetCursor(nullptr);
            }
        }

        static void RestoreDefaultCursorIfInClient(HWND Window)
        {
            if (IsCursorInClient(Window))
            {
                SetCursor(LoadCursorW(nullptr, IDC_ARROW));
            }
        }

        HWND Owner = nullptr;
        RECT Bounds{};
        CursorMode CurrentMode = CursorMode::Normal;
        bool Active = false;
        bool MouseRegistered = false;
        int CursorAdjustments = 0;
        bool AbsoluteKnown = false;
        POINT AbsolutePosition{};
    };
}
