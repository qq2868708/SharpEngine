#include "NativeWindowShell.h"
#include "NativeUiCanvas.h"
#include "UiFontAtlas.h"
#include "../Logging/EngineLog.h"
#include "../Platform/Windows/SharpEngineBranding.h"
#include "../Platform/Windows/Window/BorderlessFullscreen.h"
#include "../Platform/Windows/Window/GameplayInputCapture.h"
#include "../RenderCore/Private/RenderBackend.h"
#include "../RenderCore/Private/RenderCapture.h"
#include "../RenderCore/Public/RenderCore.h"

#include <dwmapi.h>
#include <imm.h>
#include <objbase.h>
#include <windowsx.h>

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstring>
#include <deque>
#include <iomanip>
#include <map>
#include <sstream>
#include <unordered_map>
#include <utility>
#include <vector>

#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "imm32.lib")

namespace
{
    constexpr wchar_t NativeHostProperty[] = L"SharpEngine.NativeUiHost";
    constexpr wchar_t NativeWindowClass[] = L"SharpEngineNativeUiWindow";

    std::string JsonString(std::string_view Value)
    {
        std::ostringstream Result;
        Result << '"';
        for (const unsigned char Character : Value)
        {
            switch (Character)
            {
                case '"':
                    Result << "\\\"";
                    break;
                case '\\':
                    Result << "\\\\";
                    break;
                case '\b':
                    Result << "\\b";
                    break;
                case '\f':
                    Result << "\\f";
                    break;
                case '\n':
                    Result << "\\n";
                    break;
                case '\r':
                    Result << "\\r";
                    break;
                case '\t':
                    Result << "\\t";
                    break;
                default:
                    if (Character < 0x20)
                    {
                        Result << "\\u" << std::hex << std::setw(4)
                               << std::setfill('0') << static_cast<int>(Character)
                               << std::dec << std::setfill(' ');
                    }
                    else
                    {
                        Result << static_cast<char>(Character);
                    }
                    break;
            }
        }
        Result << '"';
        return Result.str();
    }

    std::string JsonNumber(float Value)
    {
        if (!std::isfinite(Value))
        {
            return "0";
        }
        std::ostringstream Result;
        Result << std::fixed << std::setprecision(3) << Value;
        auto Text = Result.str();
        while (Text.size() > 1 && Text.back() == '0')
        {
            Text.pop_back();
        }
        if (!Text.empty() && Text.back() == '.')
        {
            Text.pop_back();
        }
        return Text;
    }

    std::string RectJson(float X, float Y, float Width, float Height)
    {
        return "{\"x\":" + JsonNumber(X) +
            ",\"y\":" + JsonNumber(Y) +
            ",\"width\":" + JsonNumber((std::max)(0.0f, Width)) +
            ",\"height\":" + JsonNumber((std::max)(0.0f, Height)) + "}";
    }

    std::wstring Utf8ToWide(const char* Text)
    {
        if (!Text)
        {
            return {};
        }
        const int Length = MultiByteToWideChar(CP_UTF8, 0, Text, -1, nullptr, 0);
        if (Length <= 1)
        {
            return {};
        }
        std::wstring Result(static_cast<size_t>(Length), L'\0');
        MultiByteToWideChar(CP_UTF8, 0, Text, -1, Result.data(), Length);
        Result.resize(static_cast<size_t>(Length - 1));
        return Result;
    }

    std::string WideToUtf8(std::wstring_view Wide)
    {
        if (Wide.empty())
        {
            return {};
        }
        const int Bytes = WideCharToMultiByte(
            CP_UTF8,
            0,
            Wide.data(),
            static_cast<int>(Wide.size()),
            nullptr,
            0,
            nullptr,
            nullptr);
        if (Bytes <= 0)
        {
            return {};
        }
        std::string Utf8(static_cast<size_t>(Bytes), '\0');
        WideCharToMultiByte(
            CP_UTF8,
            0,
            Wide.data(),
            static_cast<int>(Wide.size()),
            Utf8.data(),
            Bytes,
            nullptr,
            nullptr);
        return Utf8;
    }

    uint32_t Win32ModifiersMask()
    {
        uint32_t Flags = 0;
        if (GetKeyState(VK_CONTROL) < 0)
        {
            Flags |= 1u;
        }
        if (GetKeyState(VK_SHIFT) < 0)
        {
            Flags |= 2u;
        }
        if (GetKeyState(VK_MENU) < 0)
        {
            Flags |= 4u;
        }
        return Flags;
    }

    bool IsValidHostId(std::string_view Id)
    {
        if (Id.empty() || Id.size() > 128)
        {
            return false;
        }
        for (const unsigned char Character : Id)
        {
            const bool Allowed = std::isalnum(Character) != 0 ||
                Character == '.' || Character == '_' || Character == '-';
            if (!Allowed)
            {
                return false;
            }
        }
        return true;
    }

    bool PointInRectF(int32_t X, int32_t Y, const NativeUiRectF& Rect)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f)
        {
            return false;
        }
        const float Fx = static_cast<float>(X);
        const float Fy = static_cast<float>(Y);
        return Fx >= Rect.X && Fx < (Rect.X + Rect.Width) &&
            Fy >= Rect.Y && Fy < (Rect.Y + Rect.Height);
    }

    LRESULT BorderlessHitTest(HWND Window, POINT Point)
    {
        RECT Client{};
        GetClientRect(Window, &Client);
        if (!IsZoomed(Window))
        {
            const UINT Dpi = GetDpiForWindow(Window);
            const int Padding = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, Dpi);
            const int BorderX = GetSystemMetricsForDpi(SM_CXSIZEFRAME, Dpi) + Padding;
            const int BorderY = GetSystemMetricsForDpi(SM_CYSIZEFRAME, Dpi) + Padding;
            const bool Left = Point.x < BorderX;
            const bool Right = Point.x >= Client.right - BorderX;
            const bool Top = Point.y < BorderY;
            const bool Bottom = Point.y >= Client.bottom - BorderY;
            if (Top && Left)
            {
                return HTTOPLEFT;
            }
            if (Top && Right)
            {
                return HTTOPRIGHT;
            }
            if (Bottom && Left)
            {
                return HTBOTTOMLEFT;
            }
            if (Bottom && Right)
            {
                return HTBOTTOMRIGHT;
            }
            if (Left)
            {
                return HTLEFT;
            }
            if (Right)
            {
                return HTRIGHT;
            }
            if (Top)
            {
                return HTTOP;
            }
            if (Bottom)
            {
                return HTBOTTOM;
            }
        }
        return HTCLIENT;
    }

    LRESULT CALLBACK NativeWindowBaseProcedure(HWND Window, UINT Message, WPARAM WParam, LPARAM LParam)
    {
        if (Message == WM_NCHITTEST)
        {
            POINT Point{GET_X_LPARAM(LParam), GET_Y_LPARAM(LParam)};
            ScreenToClient(Window, &Point);
            return BorderlessHitTest(Window, Point);
        }
        if (Message == WM_NCCALCSIZE)
        {
            return 0;
        }
        if (Message == WM_GETMINMAXINFO)
        {
            MONITORINFO Monitor{sizeof(MONITORINFO)};
            if (GetMonitorInfoW(MonitorFromWindow(Window, MONITOR_DEFAULTTONEAREST), &Monitor))
            {
                auto* Bounds = reinterpret_cast<MINMAXINFO*>(LParam);
                Bounds->ptMaxPosition.x = Monitor.rcWork.left - Monitor.rcMonitor.left;
                Bounds->ptMaxPosition.y = Monitor.rcWork.top - Monitor.rcMonitor.top;
                Bounds->ptMaxSize.x = Monitor.rcWork.right - Monitor.rcWork.left;
                Bounds->ptMaxSize.y = Monitor.rcWork.bottom - Monitor.rcWork.top;
                return 0;
            }
        }
        if (Message == WM_ERASEBKGND)
        {
            return 1;
        }
        if (Message == WM_PAINT)
        {
            PAINTSTRUCT Paint{};
            BeginPaint(Window, &Paint);
            EndPaint(Window, &Paint);
            return 0;
        }
        if (Message == WM_CLOSE)
        {
            ShowWindow(Window, SW_HIDE);
            return 0;
        }
        if (Message == WM_DESTROY)
        {
            return 0;
        }
        return DefWindowProcW(Window, Message, WParam, LParam);
    }

    std::vector<std::string> SplitLines(const char* TextUtf8)
    {
        std::vector<std::string> Lines;
        if (!TextUtf8 || *TextUtf8 == '\0')
        {
            return Lines;
        }
        const std::string_view View(TextUtf8);
        size_t Start = 0;
        while (Start <= View.size())
        {
            const size_t End = View.find('\n', Start);
            std::string_view Segment = End == std::string_view::npos
                ? View.substr(Start)
                : View.substr(Start, End - Start);
            if (!Segment.empty() && Segment.back() == '\r')
            {
                Segment.remove_suffix(1);
            }
            Lines.emplace_back(Segment);
            if (End == std::string_view::npos)
            {
                break;
            }
            Start = End + 1;
        }
        return Lines;
    }

    float WindowContentScale(HWND Window)
    {
        if (!Window)
        {
            return 1.0f;
        }
        const UINT Dpi = GetDpiForWindow(Window);
        if (Dpi == 0)
        {
            return 1.0f;
        }
        return static_cast<float>(Dpi) / 96.0f;
    }

    bool TryExtractJsonStringField(
        std::string_view Json,
        std::string_view Key,
        std::string& Out,
        bool& OutWasNull)
    {
        Out.clear();
        OutWasNull = false;
        if (Json.empty())
        {
            return false;
        }
        const size_t ElementsPos = Json.find("\"elements\":[");
        const std::string_view Scope = ElementsPos != std::string_view::npos
            ? Json.substr(0, ElementsPos)
            : Json;
        const std::string Pattern = "\"" + std::string(Key) + "\":";
        const size_t Pos = Scope.find(Pattern);
        if (Pos == std::string_view::npos)
        {
            return false;
        }
        size_t Cursor = Pos + Pattern.size();
        while (Cursor < Scope.size() &&
               (Scope[Cursor] == ' ' || Scope[Cursor] == '\t' ||
                Scope[Cursor] == '\r' || Scope[Cursor] == '\n'))
        {
            ++Cursor;
        }
        if (Cursor >= Scope.size())
        {
            return false;
        }
        if (Scope.substr(Cursor).starts_with("null"))
        {
            OutWasNull = true;
            return true;
        }
        if (Scope[Cursor] != '"')
        {
            return false;
        }
        ++Cursor;
        std::string Result;
        bool Escaped = false;
        while (Cursor < Scope.size())
        {
            const char Ch = Scope[Cursor++];
            if (Escaped)
            {
                if (Ch == '"' || Ch == '\\' || Ch == '/')
                {
                    Result.push_back(Ch);
                }
                else if (Ch == 'n')
                {
                    Result.push_back('\n');
                }
                else if (Ch == 'r')
                {
                    Result.push_back('\r');
                }
                else if (Ch == 't')
                {
                    Result.push_back('\t');
                }
                else
                {
                    Result.push_back(Ch);
                }
                Escaped = false;
                continue;
            }
            if (Ch == '\\')
            {
                Escaped = true;
                continue;
            }
            if (Ch == '"')
            {
                Out = std::move(Result);
                return true;
            }
            Result.push_back(Ch);
        }
        return false;
    }

    bool IsViewportElementId(std::string_view ElementId)
    {
        if (ElementId.empty())
        {
            return false;
        }
        if (ElementId == "viewportCanvas")
        {
            return true;
        }
        if (ElementId.ends_with("/id/viewportCanvas"))
        {
            return true;
        }
        if (ElementId.starts_with("host/") &&
            ElementId.find("/id/viewport") != std::string_view::npos)
        {
            return true;
        }
        return false;
    }
}

struct NativeWindowShell::Impl
{
    struct CanvasSlot
    {
        NativeUiCanvasSurface Surface;
        std::string SnapshotJson;
        std::string FocusedElementId;
        std::vector<std::string> ViewportSlotKinds;
    };

    struct Host
    {
        Impl* Owner = nullptr;
        std::string Id;
        std::string RootId;
        HWND Window = nullptr;
        WNDPROC OriginalProcedure = nullptr;
        std::unique_ptr<RenderBackend> Surface;
        bool OwnsWindow = false;
        bool TopLevelEditor = false;
        bool ClosedByUser = false;
        bool PendingDestroy = false;
        bool Reported = false;
        bool HasCaptionRect = false;
        NativeUiRectF CaptionRect{};
        std::vector<NativeUiRectF> CaptionExclusions;
        std::map<std::string, CanvasSlot> Canvases;
        std::string PrimarySlotId;
        std::string LastFocusedElementId;
        std::unordered_map<std::string, NativeUiRectF> ViewportRects;
        bool Win32Captured = false;
        bool McpCaptured = false;
        bool ViewportPointerCaptured = false;
        int32_t PointerX = 0;
        int32_t PointerY = 0;
        bool PointerKnown = false;
        wchar_t PendingHighSurrogate = 0;

        void RefreshLastFocusedElementId()
        {
            LastFocusedElementId.clear();
            if (!PrimarySlotId.empty())
            {
                const auto PrimaryIt = Canvases.find(PrimarySlotId);
                if (PrimaryIt != Canvases.end() && !PrimaryIt->second.FocusedElementId.empty())
                {
                    LastFocusedElementId = PrimaryIt->second.FocusedElementId;
                    return;
                }
            }
            for (const auto& Entry : Canvases)
            {
                if (!Entry.second.FocusedElementId.empty())
                {
                    LastFocusedElementId = Entry.second.FocusedElementId;
                    return;
                }
            }
        }

        void ReleaseCanvases()
        {
            INativeUiRenderer* Renderer = Surface ? Surface->GetNativeUiRenderer() : nullptr;
            for (auto& Entry : Canvases)
            {
                Entry.second.Surface.ReleaseResources(Renderer);
            }
            Canvases.clear();
            PrimarySlotId.clear();
            LastFocusedElementId.clear();
            ViewportRects.clear();
            Win32Captured = false;
            McpCaptured = false;
            ViewportPointerCaptured = false;
            PendingHighSurrogate = 0;
        }

        std::string ResolveActiveSlotId() const
        {
            if (!PrimarySlotId.empty() && Canvases.find(PrimarySlotId) != Canvases.end())
            {
                return PrimarySlotId;
            }
            if (!Canvases.empty())
            {
                return Canvases.begin()->first;
            }
            return {};
        }
    };

    struct HostedScene
    {
        std::vector<UiSceneVertex> Triangles;
        std::vector<UiSceneVertex> Lines;
        GpuSceneFrameStorage GpuScene;
    };

    struct FrameHost
    {
        std::string HostId;
        uint32_t Width = 0;
        uint32_t Height = 0;
        std::vector<unsigned char> Pixels;
    };

    struct FrameSet
    {
        uint64_t FrameId = 0;
        uint64_t StateRevision = 0;
        std::vector<FrameHost> Hosts;
    };

    HWND MainWindow = nullptr;
    std::filesystem::path EngineRoot;
    RenderBackendType Backend = RenderBackendType::OpenGL;
    bool EnableVSync = true;
    bool VSyncExplicit = false;
    bool EnableValidation = false;
    bool Ready = false;
    bool OwnsMain = false;
    bool StartupPending = false;
    bool ComInitialized = false;
    int CallbackDepth = 0;
    int WindowProcedureDepth = 0;

    std::vector<std::unique_ptr<Host>> Hosts;
    std::vector<std::pair<std::string, std::string>> DeferredActions;

    std::function<void(const char*, const char*)> ActionHandler;
    std::function<void(const char*, uint32_t, uint32_t, int32_t, int32_t,
                       float, float, uint32_t, uint32_t, bool, bool)> InputEventHandler;
    NativeWindowShell::CanvasPointerCallback CanvasPointer;
    NativeWindowShell::CanvasKeyCallback CanvasKey;

    std::vector<UiSceneVertex> Triangles;
    std::vector<UiSceneVertex> Lines;
    GpuSceneFrameStorage GpuScene;
    std::vector<UiSceneVertex> TimelinePreviewTriangles;
    std::vector<UiSceneVertex> TimelinePreviewLines;
    std::unordered_map<std::string, HostedScene> HostedScenes;

    uint64_t StateRevision = 0;
    uint64_t FrameId = 0;
    std::string LastSemanticHosts;
    std::string LastSemanticRevisionKey;
    std::string LastSnapshot;
    FrameSet CurrentFrame;
    std::deque<FrameSet> PinnedFrames;

    uint32_t McpButtons = 0;
    int InjectedModifiers = -1;

    SharpEngine::Windows::GameplayInputCapture GameplayCapture;
    SharpEngine::Windows::BorderlessFullscreenController Fullscreen;
    int CursorModeRequest = -1;

    static std::string SceneKey(std::string_view HostId, std::string_view Kind)
    {
        return std::string(HostId) + "\n" + std::string(Kind);
    }

    Host* FindHost(std::string_view Id) const
    {
        for (const auto& Entry : Hosts)
        {
            if (Entry->Id == Id)
            {
                return Entry.get();
            }
        }
        return nullptr;
    }

    Host* FindMainHost() const
    {
        return FindHost("main");
    }

    bool GameplayBounds(Host& Main, RECT& Bounds) const
    {
        if (!Main.Window)
        {
            return false;
        }
        const auto FoundScene = Main.ViewportRects.find("scene");
        if (FoundScene != Main.ViewportRects.end() &&
            FoundScene->second.Width > 0.0f && FoundScene->second.Height > 0.0f)
        {
            Bounds.left = static_cast<LONG>(std::lround(FoundScene->second.X));
            Bounds.top = static_cast<LONG>(std::lround(FoundScene->second.Y));
            Bounds.right = Bounds.left + static_cast<LONG>(std::lround(FoundScene->second.Width));
            Bounds.bottom = Bounds.top + static_cast<LONG>(std::lround(FoundScene->second.Height));
            MapWindowPoints(Main.Window, nullptr, reinterpret_cast<POINT*>(&Bounds), 2);
            return true;
        }
        RECT Client{};
        if (!GetClientRect(Main.Window, &Client) || Client.right <= 0 || Client.bottom <= 0)
        {
            return false;
        }
        Bounds = Client;
        MapWindowPoints(Main.Window, nullptr, reinterpret_cast<POINT*>(&Bounds), 2);
        return true;
    }

    void EmitInputEvent(
        const char* HostId,
        uint32_t EventKind,
        uint32_t Code,
        int32_t X,
        int32_t Y,
        float ValueX,
        float ValueY,
        uint32_t Buttons,
        uint32_t Modifiers,
        bool UiHandled,
        bool ViewportFocused)
    {
        if (!InputEventHandler)
        {
            return;
        }
        ++CallbackDepth;
        InputEventHandler(
            HostId,
            EventKind,
            Code,
            X,
            Y,
            ValueX,
            ValueY,
            Buttons,
            Modifiers,
            UiHandled,
            ViewportFocused);
        --CallbackDepth;
    }

    void ApplyGameplayCapture()
    {
        Host* Main = FindMainHost();
        if (!Main || !Main->Window)
        {
            return;
        }
        if (CursorModeRequest < 0)
        {
            RECT Bounds{};
            if (GameplayCapture.IsActive() && GameplayBounds(*Main, Bounds))
            {
                GameplayCapture.UpdateBounds(Bounds);
            }
            return;
        }

        const auto TargetMode = static_cast<SharpEngine::Windows::CursorMode>(CursorModeRequest);
        CursorModeRequest = -1;
        RECT Bounds{};
        if (TargetMode == SharpEngine::Windows::CursorMode::Locked)
        {
            if (GameplayBounds(*Main, Bounds) &&
                GameplayCapture.SetCursorMode(
                    Main->Window,
                    Bounds,
                    SharpEngine::Windows::CursorMode::Locked))
            {
                Main->Win32Captured = false;
                Main->ViewportPointerCaptured = false;
                Main->PointerKnown = false;
            }
            else
            {
                EngineLog::Warning(
                    "Input",
                    "Gameplay capture acquisition failed: foreground=" +
                        std::to_string(GetForegroundWindow() == Main->Window) +
                        " visible=" + std::to_string(IsWindowVisible(Main->Window)) +
                        " error=" + std::to_string(GetLastError()));
                GameplayCapture.Release();
                EmitInputEvent("main", 8u, 0u, 0, 0, 0.0f, 0.0f, 0u, 0u, false, false);
            }
        }
        else if (TargetMode == SharpEngine::Windows::CursorMode::Hidden)
        {
            const bool WasLocked = GameplayCapture.IsActive();
            GameplayBounds(*Main, Bounds);
            GameplayCapture.SetCursorMode(
                Main->Window,
                Bounds,
                SharpEngine::Windows::CursorMode::Hidden);
            if (WasLocked)
            {
                EmitInputEvent("main", 8u, 0u, 0, 0, 0.0f, 0.0f, 0u, 0u, false, false);
            }
        }
        else
        {
            const bool WasLocked = GameplayCapture.IsActive();
            GameplayCapture.Release();
            if (WasLocked &&
                IsWindowVisible(Main->Window) &&
                !IsIconic(Main->Window) &&
                GetForegroundWindow() != Main->Window)
            {
                const bool Activated = SetForegroundWindow(Main->Window) != FALSE;
                SetFocus(Main->Window);
                EngineLog::Info(
                    "Input",
                    "Restored editor activation after gameplay capture release: activated=" +
                        std::to_string(Activated) +
                        " foreground=" + std::to_string(GetForegroundWindow() == Main->Window));
            }
            if (WasLocked)
            {
                EmitInputEvent("main", 8u, 0u, 0, 0, 0.0f, 0.0f, 0u, 0u, false, false);
            }
        }
        ++StateRevision;
    }

    bool IsHostActive(const Host& Target) const
    {
        if (Target.PendingDestroy || Target.ClosedByUser || !Target.Window)
        {
            return false;
        }
        if (Target.OwnsWindow && !StartupPending && !IsWindowVisible(Target.Window))
        {
            return false;
        }
        return true;
    }

    bool MakeHostCurrent(Host& Target) const
    {
        return Target.Surface && Target.Surface->MakeCurrent();
    }

    void EmitAction(const std::string& HostId, const std::string& Action)
    {
        if (!ActionHandler)
        {
            return;
        }
        ++CallbackDepth;
        ActionHandler(HostId.c_str(), Action.c_str());
        --CallbackDepth;
    }

    void QueueAction(const std::string& HostId, const std::string& Action)
    {
        DeferredActions.emplace_back(HostId, Action);
    }

    void FlushDeferredActions()
    {
        auto Actions = std::move(DeferredActions);
        DeferredActions.clear();
        for (const auto& Pair : Actions)
        {
            if (FindHost(Pair.first) != nullptr)
            {
                EmitAction(Pair.first, Pair.second);
            }
        }
    }

    bool CallCanvasPointer(
        std::string_view HostId,
        std::string_view SlotId,
        uint32_t EventKind,
        int32_t LocalX,
        int32_t LocalY,
        uint32_t Button,
        uint32_t ButtonMask,
        uint32_t Modifiers,
        float WheelX,
        float WheelY,
        std::string_view ExpectedElementId,
        uint8_t& OutAccepted,
        uint8_t& OutHandled,
        std::string& OutFragment)
    {
        OutAccepted = 0;
        OutHandled = 0;
        OutFragment.clear();
        if (!CanvasPointer || SlotId.empty())
        {
            return false;
        }
        std::vector<char> Buffer(4096, '\0');
        const std::string HostStr(HostId);
        const std::string SlotStr(SlotId);
        const std::string ExpectedStr(ExpectedElementId);
        ++CallbackDepth;
        const uint32_t Required = CanvasPointer(
            HostStr.c_str(),
            SlotStr.c_str(),
            EventKind,
            LocalX,
            LocalY,
            Button,
            ButtonMask,
            Modifiers,
            WheelX,
            WheelY,
            ExpectedStr.c_str(),
            &OutAccepted,
            &OutHandled,
            Buffer.data(),
            static_cast<uint32_t>(Buffer.size()));
        if (Required > Buffer.size())
        {
            Buffer.assign(Required + 1, '\0');
            CanvasPointer(
                HostStr.c_str(),
                SlotStr.c_str(),
                EventKind,
                LocalX,
                LocalY,
                Button,
                ButtonMask,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedStr.c_str(),
                &OutAccepted,
                &OutHandled,
                Buffer.data(),
                static_cast<uint32_t>(Buffer.size()));
        }
        --CallbackDepth;
        OutFragment = Buffer.data();
        return true;
    }

    bool CallCanvasKey(
        std::string_view HostId,
        std::string_view SlotId,
        uint32_t EventKind,
        uint32_t KeyCode,
        uint32_t Modifiers,
        std::string_view TextUtf8,
        uint8_t& OutAccepted,
        uint8_t& OutHandled,
        std::string& OutFragment)
    {
        OutAccepted = 0;
        OutHandled = 0;
        OutFragment.clear();
        if (!CanvasKey || SlotId.empty())
        {
            return false;
        }
        std::vector<char> Buffer(4096, '\0');
        const std::string HostStr(HostId);
        const std::string SlotStr(SlotId);
        const std::string TextStr(TextUtf8);
        ++CallbackDepth;
        const uint32_t Required = CanvasKey(
            HostStr.c_str(),
            SlotStr.c_str(),
            EventKind,
            KeyCode,
            Modifiers,
            TextStr.c_str(),
            &OutAccepted,
            &OutHandled,
            Buffer.data(),
            static_cast<uint32_t>(Buffer.size()));
        if (Required > Buffer.size())
        {
            Buffer.assign(Required + 1, '\0');
            CanvasKey(
                HostStr.c_str(),
                SlotStr.c_str(),
                EventKind,
                KeyCode,
                Modifiers,
                TextStr.c_str(),
                &OutAccepted,
                &OutHandled,
                Buffer.data(),
                static_cast<uint32_t>(Buffer.size()));
        }
        --CallbackDepth;
        OutFragment = Buffer.data();
        return true;
    }

    void RenderViewportSlot(
        Host& TargetHost,
        const NativeUiRectF& Viewport,
        std::string_view Kind,
        float ClientHeight)
    {
        if (!TargetHost.Surface || Viewport.Width <= 0.0f || Viewport.Height <= 0.0f)
        {
            return;
        }
        TargetHost.ViewportRects[std::string(Kind)] = Viewport;

        const std::vector<UiSceneVertex>* SceneTriangles = nullptr;
        const std::vector<UiSceneVertex>* SceneLines = nullptr;
        const GpuSceneFrame* GpuFrame = nullptr;

        if (TargetHost.Id == "main" && Kind == "scene")
        {
            SceneTriangles = &Triangles;
            SceneLines = &Lines;
            GpuFrame = GpuScene.Get();
            if (GpuFrame == nullptr && SceneTriangles->empty() && SceneLines->empty())
            {
                const auto Found = HostedScenes.find(SceneKey(TargetHost.Id, Kind));
                if (Found != HostedScenes.end())
                {
                    SceneTriangles = &Found->second.Triangles;
                    SceneLines = &Found->second.Lines;
                    GpuFrame = Found->second.GpuScene.Get();
                }
            }
        }
        else if (TargetHost.Id == "main" && Kind == "timeline-preview")
        {
            SceneTriangles = &TimelinePreviewTriangles;
            SceneLines = &TimelinePreviewLines;
            auto Found = HostedScenes.find(SceneKey(TargetHost.Id, Kind));
            if (Found != HostedScenes.end())
            {
                if (SceneTriangles->empty() && !Found->second.Triangles.empty())
                {
                    SceneTriangles = &Found->second.Triangles;
                }
                if (SceneLines->empty() && !Found->second.Lines.empty())
                {
                    SceneLines = &Found->second.Lines;
                }
                GpuFrame = Found->second.GpuScene.Get();
            }
        }
        else
        {
            auto Found = HostedScenes.find(SceneKey(TargetHost.Id, Kind));
            if (Found == HostedScenes.end() &&
                !TargetHost.RootId.empty() && TargetHost.RootId != TargetHost.Id)
            {
                Found = HostedScenes.find(SceneKey(TargetHost.RootId, Kind));
            }
            if (Found == HostedScenes.end())
            {
                return;
            }
            SceneTriangles = &Found->second.Triangles;
            SceneLines = &Found->second.Lines;
            GpuFrame = Found->second.GpuScene.Get();
        }

        if (GpuFrame != nullptr)
        {
            GpuSceneFrame Adjusted = *GpuFrame;
            Adjusted.ViewportX = Viewport.X;
            Adjusted.ViewportY = Viewport.Y;
            Adjusted.ViewportWidth = Viewport.Width;
            Adjusted.ViewportHeight = Viewport.Height;
            Adjusted.ClientHeight = ClientHeight;
            if (TargetHost.Surface->SubmitGpuScene(&Adjusted))
            {
                SceneTriangles = nullptr;
            }
        }

        const RenderFrame Frame
        {
            Viewport.X,
            Viewport.Y,
            Viewport.Width,
            Viewport.Height,
            ClientHeight,
            {
                SceneTriangles ? SceneTriangles->data() : nullptr,
                SceneTriangles ? static_cast<uint32_t>(SceneTriangles->size()) : 0u
            },
            {
                SceneLines ? SceneLines->data() : nullptr,
                SceneLines ? static_cast<uint32_t>(SceneLines->size()) : 0u
            }
        };
        TargetHost.Surface->SubmitFrame(&Frame);
    }

    std::string HostJson(const Host& TargetHost) const
    {
        RECT Client{};
        GetClientRect(TargetHost.Window, &Client);

        std::string Focused;
        std::string Hovered;
        std::string Capture;
        std::string Interaction;
        std::vector<std::string> Elements;

        for (const auto& Entry : TargetHost.Canvases)
        {
            const auto& Snapshot = Entry.second.SnapshotJson;
            if (Snapshot.empty())
            {
                continue;
            }
            NativeUiSnapshotParts Parts;
            if (!ParseAndOffsetNativeUiSnapshot(Snapshot, 0.0f, 0.0f, Parts))
            {
                continue;
            }
            if (Focused.empty() && !Parts.FocusedElementId.empty())
            {
                Focused = std::move(Parts.FocusedElementId);
            }
            if (Hovered.empty() && !Parts.HoveredElementId.empty())
            {
                Hovered = std::move(Parts.HoveredElementId);
            }
            if (Capture.empty() && !Parts.CaptureElementId.empty())
            {
                Capture = std::move(Parts.CaptureElementId);
            }
            if (Interaction.empty() && !Parts.InteractionJson.empty())
            {
                Interaction = std::move(Parts.InteractionJson);
            }
            if (!Parts.ElementsArrayContent.empty())
            {
                Elements.push_back(std::move(Parts.ElementsArrayContent));
            }
        }

        const bool Presented = TargetHost.Window && !TargetHost.ClosedByUser && !TargetHost.PendingDestroy &&
            (!TargetHost.OwnsWindow || IsWindowVisible(TargetHost.Window));

        std::ostringstream Result;
        Result << "{\"hostId\":" << JsonString(TargetHost.Id)
               << ",\"rootId\":" << JsonString(TargetHost.RootId)
               << ",\"kind\":" << JsonString(!TargetHost.OwnsWindow ? "main-editor" :
                    TargetHost.TopLevelEditor ? "top-level-editor" : "floating-tab")
               << ",\"bounds\":" << RectJson(
                    0.0f,
                    0.0f,
                    static_cast<float>(Client.right),
                    static_cast<float>(Client.bottom))
               << ",\"contentScale\":" << JsonNumber(WindowContentScale(TargetHost.Window))
               << ",\"visible\":" << (Presented ? "true" : "false")
               << ",\"focusedElementId\":" << (Focused.empty() ? "null" : JsonString(Focused))
               << ",\"hoveredElementId\":" << (Hovered.empty() ? "null" : JsonString(Hovered))
               << ",\"pointerCapture\":";
        if (Capture.empty())
        {
            Result << "null";
        }
        else
        {
            Result << "{\"pointerId\":0,\"elementId\":" << JsonString(Capture) << '}';
        }
        Result << ",\"elements\":[";
        for (size_t Index = 0; Index < Elements.size(); ++Index)
        {
            if (Index > 0)
            {
                Result << ',';
            }
            Result << Elements[Index];
        }
        Result << "],\"interaction\":" << (Interaction.empty() ? "null" : Interaction) << '}';
        return Result.str();
    }

    std::string BuildHostsJsonString() const
    {
        std::ostringstream Result;
        bool First = true;
        for (const auto& Entry : Hosts)
        {
            if (!IsHostActive(*Entry))
            {
                continue;
            }
            if (!First)
            {
                Result << ',';
            }
            First = false;
            Result << HostJson(*Entry);
        }
        return Result.str();
    }

    void RefreshSemanticUi()
    {
        const std::string HostsJson = BuildHostsJsonString();
        LastSemanticHosts = HostsJson;
        if (HostsJson != LastSemanticRevisionKey)
        {
            LastSemanticRevisionKey = HostsJson;
            ++StateRevision;
        }
    }

    static FrameHost FrameHostMetadata(const Host& TargetHost)
    {
        RECT Client{};
        GetClientRect(TargetHost.Window, &Client);
        FrameHost Frame;
        Frame.HostId = TargetHost.Id;
        Frame.Width = static_cast<uint32_t>((std::max)(0L, Client.right));
        Frame.Height = static_cast<uint32_t>((std::max)(0L, Client.bottom));
        return Frame;
    }

    FrameHost CaptureFrameHost(Host& TargetHost) const
    {
        RECT Client{};
        GetClientRect(TargetHost.Window, &Client);
        FrameHost Frame;
        Frame.HostId = TargetHost.Id;
        Frame.Width = static_cast<uint32_t>((std::max)(0L, Client.right));
        Frame.Height = static_cast<uint32_t>((std::max)(0L, Client.bottom));
        if (Frame.Width == 0 || Frame.Height == 0 || !TargetHost.Surface)
        {
            return Frame;
        }
        if (!TargetHost.Surface->MakeCurrent() ||
            !TargetHost.Surface->ReadPixels(Frame.Pixels, Frame.Width, Frame.Height))
        {
            Frame.Pixels.clear();
        }
        return Frame;
    }

    void PinCurrentFrame()
    {
        if (CurrentFrame.FrameId == 0)
        {
            return;
        }
        if (!PinnedFrames.empty() && PinnedFrames.back().FrameId == CurrentFrame.FrameId)
        {
            return;
        }
        FrameSet Captured = CurrentFrame;
        for (auto& Entry : Captured.Hosts)
        {
            Host* TargetHost = FindHost(Entry.HostId);
            if (!TargetHost || !MakeHostCurrent(*TargetHost))
            {
                continue;
            }
            Entry = CaptureFrameHost(*TargetHost);
        }
        CurrentFrame = Captured;
        PinnedFrames.push_back(std::move(Captured));
        while (PinnedFrames.size() > 8)
        {
            PinnedFrames.pop_front();
        }
        Host* Main = FindMainHost();
        if (Main != nullptr)
        {
            MakeHostCurrent(*Main);
        }
    }

    const FrameHost* FindFrame(uint64_t TargetFrameId, std::string_view HostId) const
    {
        const auto MatchInSet = [HostId](const FrameSet& Set) -> const FrameHost*
        {
            for (const auto& Entry : Set.Hosts)
            {
                if (Entry.HostId == HostId)
                {
                    return &Entry;
                }
            }
            return nullptr;
        };
        if (CurrentFrame.FrameId == TargetFrameId)
        {
            const FrameHost* Found = MatchInSet(CurrentFrame);
            if (Found != nullptr)
            {
                return Found;
            }
        }
        for (auto It = PinnedFrames.rbegin(); It != PinnedFrames.rend(); ++It)
        {
            if (It->FrameId == TargetFrameId)
            {
                const FrameHost* Found = MatchInSet(*It);
                if (Found != nullptr)
                {
                    return Found;
                }
            }
        }
        return nullptr;
    }

    const FrameSet* FindFrameSet(uint64_t TargetFrameId) const
    {
        if (CurrentFrame.FrameId == TargetFrameId)
        {
            return &CurrentFrame;
        }
        for (auto It = PinnedFrames.rbegin(); It != PinnedFrames.rend(); ++It)
        {
            if (It->FrameId == TargetFrameId)
            {
                return &*It;
            }
        }
        return nullptr;
    }

    bool DestroyHostNow(std::string_view HostId)
    {
        auto Found = Hosts.end();
        for (auto It = Hosts.begin(); It != Hosts.end(); ++It)
        {
            if ((*It)->Id == HostId)
            {
                Found = It;
                break;
            }
        }
        if (Found == Hosts.end() || !(*Found)->OwnsWindow)
        {
            return false;
        }

        auto& TargetHost = **Found;
        if (TargetHost.Surface)
        {
            TargetHost.Surface->MakeCurrent();
        }
        TargetHost.ReleaseCanvases();
        TargetHost.Surface.reset();

        Host* Main = FindMainHost();
        if (Main != nullptr && Main != &TargetHost)
        {
            MakeHostCurrent(*Main);
        }

        if (TargetHost.Window)
        {
            if (TargetHost.OriginalProcedure)
            {
                SetWindowLongPtrW(
                    TargetHost.Window,
                    GWLP_WNDPROC,
                    reinterpret_cast<LONG_PTR>(TargetHost.OriginalProcedure));
            }
            RemovePropW(TargetHost.Window, NativeHostProperty);
            DestroyWindow(TargetHost.Window);
            TargetHost.Window = nullptr;
        }

        EngineLog::Info("NativeWindowShell", "Destroyed native host id=" + TargetHost.Id);

        const std::string Prefix = TargetHost.Id + "\n";
        for (auto SceneIt = HostedScenes.begin(); SceneIt != HostedScenes.end();)
        {
            if (SceneIt->first.starts_with(Prefix))
            {
                SceneIt = HostedScenes.erase(SceneIt);
            }
            else
            {
                ++SceneIt;
            }
        }

        const bool WasMcpCaptured = TargetHost.McpCaptured;
        Hosts.erase(Found);
        if (WasMcpCaptured)
        {
            bool AnyCaptured = false;
            for (const auto& Remaining : Hosts)
            {
                if (Remaining->McpCaptured)
                {
                    AnyCaptured = true;
                    break;
                }
            }
            if (!AnyCaptured)
            {
                McpButtons = 0;
            }
        }
        LastSnapshot.clear();
        ++StateRevision;
        return true;
    }

    void FlushPendingDestroy()
    {
        if (CallbackDepth != 0 || WindowProcedureDepth != 0)
        {
            return;
        }
        for (size_t Index = Hosts.size(); Index > 0; --Index)
        {
            if (Hosts[Index - 1]->PendingDestroy)
            {
                DestroyHostNow(Hosts[Index - 1]->Id);
            }
        }
    }
};

NativeWindowShell::NativeWindowShell()
    : State(std::make_unique<Impl>())
{
}

NativeWindowShell::~NativeWindowShell()
{
    Shutdown();
}

bool NativeWindowShell::Initialize(
    HWND MainWindow,
    const std::filesystem::path& EngineRoot,
    RenderBackendType Backend,
    bool EnableVSync,
    bool EnableValidation,
    bool VSyncExplicit)
{
    auto& S = *State;
    if (S.Ready || !MainWindow)
    {
        return false;
    }

    S.MainWindow = MainWindow;
    S.EngineRoot = EngineRoot;
    S.Backend = Backend;
    S.EnableVSync = EnableVSync;
    S.VSyncExplicit = VSyncExplicit;
    S.EnableValidation = EnableValidation;
    S.OwnsMain = true;
    S.StartupPending = !IsWindowVisible(MainWindow);
    S.ComInitialized = SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED));

    auto MainHost = std::make_unique<Impl::Host>();
    MainHost->Owner = &S;
    MainHost->Id = "main";
    MainHost->RootId = "main";
    MainHost->Window = MainWindow;
    MainHost->OwnsWindow = false;
    MainHost->TopLevelEditor = true;

    RECT Client{};
    GetClientRect(MainWindow, &Client);
    const RenderInitDesc SurfaceDesc
    {
        MainWindow,
        static_cast<uint32_t>((std::max)(1L, Client.right)),
        static_cast<uint32_t>((std::max)(1L, Client.bottom)),
        EnableValidation,
        Backend,
        EnableVSync,
        VSyncExplicit
    };
    MainHost->Surface = CreateRenderBackend(SurfaceDesc);
    if (!MainHost->Surface)
    {
        if (S.ComInitialized)
        {
            CoUninitialize();
            S.ComInitialized = false;
        }
        return false;
    }

    UiFontAtlas::Shared().Initialize();

    Impl::Host* MainPtr = MainHost.get();
    S.Hosts.push_back(std::move(MainHost));

    SetPropW(MainWindow, NativeHostProperty, MainPtr);
    MainPtr->OriginalProcedure = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(
        MainWindow,
        GWLP_WNDPROC,
        reinterpret_cast<LONG_PTR>(&NativeWindowShell::WindowProcedure)));

    S.Ready = true;
    EngineLog::Info("NativeWindowShell", "Initialized primary zero-RmlUi shell host=main");
    return true;
}

bool NativeWindowShell::InitializeSecondary(
    HWND MainWindow,
    const std::filesystem::path& EngineRoot,
    RenderBackendType Backend,
    bool EnableVSync,
    bool EnableValidation,
    bool VSyncExplicit)
{
    auto& S = *State;
    if (S.Ready || !MainWindow)
    {
        return false;
    }

    S.MainWindow = MainWindow;
    S.EngineRoot = EngineRoot;
    S.Backend = Backend;
    S.EnableVSync = EnableVSync;
    S.VSyncExplicit = VSyncExplicit;
    S.EnableValidation = EnableValidation;
    S.OwnsMain = false;
    S.StartupPending = !IsWindowVisible(MainWindow);
    S.ComInitialized = SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED));

    UiFontAtlas::Shared().Initialize();

    S.Ready = true;
    EngineLog::Info("NativeWindowShell", "Initialized secondary zero-RmlUi shell");
    return true;
}

void NativeWindowShell::Shutdown()
{
    auto& S = *State;
    S.CursorModeRequest = -1;
    S.GameplayCapture.Release();
    S.CallbackDepth = 0;
    S.WindowProcedureDepth = 0;
    S.DeferredActions.clear();

    for (size_t Index = S.Hosts.size(); Index > 0; --Index)
    {
        auto& Entry = *S.Hosts[Index - 1];
        if (Entry.OwnsWindow)
        {
            S.DestroyHostNow(Entry.Id);
        }
    }

    if (!S.Hosts.empty())
    {
        auto& Main = *S.Hosts.front();
        if (Main.Surface)
        {
            Main.Surface->MakeCurrent();
        }
        Main.ReleaseCanvases();
        if (Main.Window && Main.OriginalProcedure)
        {
            SetWindowLongPtrW(
                Main.Window,
                GWLP_WNDPROC,
                reinterpret_cast<LONG_PTR>(Main.OriginalProcedure));
            Main.OriginalProcedure = nullptr;
        }
        if (Main.Window)
        {
            RemovePropW(Main.Window, NativeHostProperty);
        }
        Main.Surface.reset();
    }

    S.Hosts.clear();
    S.HostedScenes.clear();
    S.Triangles.clear();
    S.Lines.clear();
    S.GpuScene.Clear();
    S.TimelinePreviewTriangles.clear();
    S.TimelinePreviewLines.clear();
    S.PinnedFrames.clear();
    S.CurrentFrame = {};
    S.LastSnapshot.clear();
    S.LastSemanticHosts.clear();
    S.LastSemanticRevisionKey.clear();
    S.ActionHandler = {};
    S.InputEventHandler = {};
    S.CanvasPointer = {};
    S.CanvasKey = {};
    S.Ready = false;
    S.OwnsMain = false;
    S.MainWindow = nullptr;

    if (S.ComInitialized)
    {
        CoUninitialize();
        S.ComInitialized = false;
    }
}

bool NativeWindowShell::IsInitialized() const { return State->Ready; }

bool NativeWindowShell::OwnsMainWindow() const { return State->OwnsMain; }

void NativeWindowShell::ShowWindows()
{
    auto& S = *State;
    S.StartupPending = false;
    if (S.OwnsMain && S.MainWindow)
    {
        ShowWindow(S.MainWindow, SW_SHOW);
    }
    for (const auto& Entry : S.Hosts)
    {
        if (Entry->OwnsWindow && !Entry->ClosedByUser && !Entry->PendingDestroy && Entry->Window)
        {
            const LONG_PTR Style = GetWindowLongPtrW(Entry->Window, GWL_EXSTYLE);
            SetWindowLongPtrW(Entry->Window, GWL_EXSTYLE, Style & ~WS_EX_NOACTIVATE);
            ShowWindow(Entry->Window, SW_SHOWNOACTIVATE);
        }
    }
}

HWND NativeWindowShell::CreateWindowHost(
    std::string_view RootId,
    std::string_view HostId,
    const char* TitleUtf8,
    bool TopLevelEditor,
    int Width,
    int Height)
{
    auto& S = *State;
    if (!S.Ready || !IsValidHostId(RootId) || !IsValidHostId(HostId) || HostId == "main")
    {
        return nullptr;
    }
    if (TopLevelEditor && RootId != HostId)
    {
        return nullptr;
    }

    Impl::Host* RootHost = RootId == "main" ? S.FindMainHost() : S.FindHost(RootId);
    if (!TopLevelEditor && S.OwnsMain &&
        (!RootHost || RootHost->PendingDestroy || RootHost->RootId != RootId ||
         (!RootHost->TopLevelEditor && RootHost->Id != "main")))
    {
        return nullptr;
    }

    Impl::Host* Existing = S.FindHost(HostId);
    if (Existing != nullptr)
    {
        if (Existing->RootId != RootId || Existing->TopLevelEditor != TopLevelEditor)
        {
            return nullptr;
        }
        Existing->PendingDestroy = false;
        Existing->ClosedByUser = false;
        if (TitleUtf8)
        {
            SetWindowTextW(Existing->Window, Utf8ToWide(TitleUtf8).c_str());
        }
        if (!S.StartupPending)
        {
            ShowWindow(
                Existing->Window,
                IsWindowVisible(S.MainWindow) ? SW_SHOW : SW_SHOWNOACTIVATE);
            if (IsWindowVisible(S.MainWindow))
            {
                SetForegroundWindow(Existing->Window);
            }
        }
        S.LastSnapshot.clear();
        ++S.StateRevision;
        return Existing->Window;
    }

    WNDCLASSW WindowClass{};
    WindowClass.lpfnWndProc = NativeWindowBaseProcedure;
    WindowClass.style = CS_DBLCLKS | CS_OWNDC;
    WindowClass.hInstance = GetModuleHandleW(nullptr);
    WindowClass.lpszClassName = NativeWindowClass;
    WindowClass.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    WindowClass.hIcon = SharpEngine::Windows::LoadBrandIcon(
        WindowClass.hInstance,
        GetSystemMetrics(SM_CXICON),
        GetSystemMetrics(SM_CYICON));
    if (!RegisterClassW(&WindowClass) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
    {
        return nullptr;
    }

    auto HostPtr = std::make_unique<Impl::Host>();
    HostPtr->Owner = &S;
    HostPtr->Id.assign(HostId);
    HostPtr->RootId.assign(RootId);
    HostPtr->TopLevelEditor = TopLevelEditor;
    HostPtr->OwnsWindow = true;

    HWND OwnerWindow = (RootHost && RootHost->Window) ? RootHost->Window : S.MainWindow;
    RECT OwnerBounds{};
    if (OwnerWindow)
    {
        GetWindowRect(OwnerWindow, &OwnerBounds);
    }

    const int WindowWidth = Width > 0 ? Width : (TopLevelEditor ? 1280 : 720);
    const int WindowHeight = Height > 0 ? Height : (TopLevelEditor ? 760 : 520);
    const std::wstring Title = Utf8ToWide(TitleUtf8);
    const DWORD ExtendedStyle =
        (TopLevelEditor ? 0u : static_cast<DWORD>(WS_EX_TOOLWINDOW)) |
        (IsWindowVisible(S.MainWindow) ? 0u : static_cast<DWORD>(WS_EX_NOACTIVATE));

    HostPtr->Window = CreateWindowExW(
        ExtendedStyle,
        NativeWindowClass,
        Title.empty() ? L"SharpEngine" : Title.c_str(),
        WS_OVERLAPPEDWINDOW,
        OwnerBounds.left + 64,
        OwnerBounds.top + 64,
        WindowWidth,
        WindowHeight,
        OwnerWindow,
        nullptr,
        GetModuleHandleW(nullptr),
        nullptr);
    if (!HostPtr->Window)
    {
        return nullptr;
    }

    SharpEngine::Windows::ApplyBrandIcon(HostPtr->Window, WindowClass.hInstance);
    const COLORREF NoBorder = DWMWA_COLOR_NONE;
    DwmSetWindowAttribute(HostPtr->Window, DWMWA_BORDER_COLOR, &NoBorder, sizeof(NoBorder));

    RECT Client{};
    GetClientRect(HostPtr->Window, &Client);
    const RenderInitDesc SurfaceDesc
    {
        HostPtr->Window,
        static_cast<uint32_t>((std::max)(1L, Client.right)),
        static_cast<uint32_t>((std::max)(1L, Client.bottom)),
        S.EnableValidation,
        S.Backend,
        false,
        false
    };
    HostPtr->Surface = CreateRenderBackend(SurfaceDesc);
    if (!HostPtr->Surface)
    {
        DestroyWindow(HostPtr->Window);
        Impl::Host* Main = S.FindMainHost();
        if (Main != nullptr)
        {
            S.MakeHostCurrent(*Main);
        }
        return nullptr;
    }

    SetPropW(HostPtr->Window, NativeHostProperty, HostPtr.get());
    HostPtr->OriginalProcedure = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(
        HostPtr->Window,
        GWLP_WNDPROC,
        reinterpret_cast<LONG_PTR>(&NativeWindowShell::WindowProcedure)));

    const HWND Result = HostPtr->Window;
    S.Hosts.push_back(std::move(HostPtr));

    Impl::Host* Main = S.FindMainHost();
    if (Main != nullptr)
    {
        S.MakeHostCurrent(*Main);
    }

    if (!S.StartupPending)
    {
        ShowWindow(Result, IsWindowVisible(S.MainWindow) ? SW_SHOW : SW_SHOWNOACTIVATE);
        UpdateWindow(Result);
    }

    S.LastSnapshot.clear();
    ++S.StateRevision;
    EngineLog::Info(
        "NativeWindowShell",
        "Created native host id=" + std::string(HostId) + " root=" + std::string(RootId));
    return Result;
}

bool NativeWindowShell::DestroyWindowHost(std::string_view HostId)
{
    auto& S = *State;
    Impl::Host* TargetHost = S.FindHost(HostId);
    if (!TargetHost || !TargetHost->OwnsWindow)
    {
        return false;
    }
    if (S.CallbackDepth > 0 || S.WindowProcedureDepth > 0)
    {
        TargetHost->PendingDestroy = true;
        TargetHost->ClosedByUser = true;
        if (TargetHost->Window)
        {
            ShowWindow(TargetHost->Window, SW_HIDE);
        }
        S.LastSnapshot.clear();
        ++S.StateRevision;
        return true;
    }
    return S.DestroyHostNow(HostId);
}

bool NativeWindowShell::DestroyEditorWindow(std::string_view RootId)
{
    auto& S = *State;
    Impl::Host* Root = S.FindHost(RootId);
    if (!Root || !Root->OwnsWindow || !Root->TopLevelEditor || Root->RootId != RootId)
    {
        return false;
    }
    std::vector<std::string> Owned;
    for (const auto& Entry : S.Hosts)
    {
        if (Entry->OwnsWindow && Entry->RootId == RootId && Entry->Id != RootId)
        {
            Owned.push_back(Entry->Id);
        }
    }
    for (const auto& ChildId : Owned)
    {
        DestroyWindowHost(ChildId);
    }
    return DestroyWindowHost(RootId);
}

bool NativeWindowShell::SetWindowTitle(std::string_view HostId, const char* TitleUtf8)
{
    Impl::Host* Target = State->FindHost(HostId);
    if (!Target || Target->PendingDestroy || !Target->Window || !TitleUtf8)
    {
        return false;
    }
    SetWindowTextW(Target->Window, Utf8ToWide(TitleUtf8).c_str());
    return true;
}

bool NativeWindowShell::HasHost(std::string_view HostId) const
{
    const Impl::Host* Target = State->FindHost(HostId);
    return Target != nullptr && !Target->PendingDestroy;
}

HWND NativeWindowShell::GetHostWindow(std::string_view HostId) const
{
    const Impl::Host* Target = State->FindHost(HostId);
    if (Target != nullptr && !Target->PendingDestroy)
    {
        return Target->Window;
    }
    return nullptr;
}

bool NativeWindowShell::SetWindowCaptionRegions(
    std::string_view HostId,
    const NativeUiRectF* CaptionRect,
    const NativeUiRectF* ExclusionRects,
    uint32_t ExclusionCount)
{
    Impl::Host* Target = State->FindHost(HostId);
    if (!Target || Target->PendingDestroy)
    {
        return false;
    }
    if (CaptionRect == nullptr)
    {
        Target->HasCaptionRect = false;
        Target->CaptionRect = {};
        Target->CaptionExclusions.clear();
        return true;
    }
    Target->HasCaptionRect = true;
    Target->CaptionRect = *CaptionRect;
    Target->CaptionExclusions.clear();
    if (ExclusionRects != nullptr && ExclusionCount > 0)
    {
        Target->CaptionExclusions.assign(ExclusionRects, ExclusionRects + ExclusionCount);
    }
    return true;
}

bool NativeWindowShell::InvokeWindowCommand(std::string_view HostId, uint32_t Command)
{
    Impl::Host* Target = State->FindHost(HostId);
    if (!Target || Target->PendingDestroy || !Target->Window)
    {
        return false;
    }
    HWND Window = Target->Window;
    if (Command == 0u)
    {
        ShowWindow(Window, SW_MINIMIZE);
        return true;
    }
    if (Command == 1u)
    {
        ShowWindow(Window, IsZoomed(Window) ? SW_RESTORE : SW_MAXIMIZE);
        return true;
    }
    if (Command == 2u)
    {
        PostMessageW(Window, WM_CLOSE, 0, 0);
        return true;
    }
    if (Command == 3u)
    {
        SetForegroundWindow(Window);
        return true;
    }
    return false;
}

bool NativeWindowShell::GetWindowClientSize(
    std::string_view HostId,
    float& OutWidth,
    float& OutHeight,
    uint8_t* OutMaximized) const
{
    OutWidth = 0.0f;
    OutHeight = 0.0f;
    if (OutMaximized != nullptr)
    {
        *OutMaximized = 0;
    }
    const Impl::Host* Target = State->FindHost(HostId);
    if (!Target || Target->PendingDestroy || !Target->Window)
    {
        return false;
    }
    RECT Client{};
    if (!GetClientRect(Target->Window, &Client))
    {
        return false;
    }
    OutWidth = static_cast<float>((std::max)(0L, Client.right));
    OutHeight = static_cast<float>((std::max)(0L, Client.bottom));
    if (OutMaximized != nullptr)
    {
        *OutMaximized = IsZoomed(Target->Window) ? 1u : 0u;
    }
    return true;
}

bool NativeWindowShell::GetHostElementRect(
    std::string_view HostId,
    std::string_view ElementId,
    NativeUiRectF& OutRect) const
{
    const Impl::Host* Target = State->FindHost(HostId);
    if (!Target || Target->PendingDestroy || !Target->Window)
    {
        return false;
    }
    if (!ElementId.empty())
    {
        std::string_view LookupKey = ElementId;
        if (LookupKey == "viewportCanvas" || LookupKey.ends_with("/id/viewportCanvas"))
        {
            LookupKey = "scene";
        }
        else if (LookupKey == "timelinePreviewViewport" ||
                 LookupKey.ends_with("/id/timelinePreviewViewport"))
        {
            LookupKey = "timeline-preview";
        }
        const auto FoundViewport = Target->ViewportRects.find(std::string(LookupKey));
        if (FoundViewport != Target->ViewportRects.end())
        {
            OutRect = FoundViewport->second;
            return OutRect.Width > 0.0f && OutRect.Height > 0.0f;
        }
        if (LookupKey != ElementId)
        {
            const auto FoundDirect = Target->ViewportRects.find(std::string(ElementId));
            if (FoundDirect != Target->ViewportRects.end())
            {
                OutRect = FoundDirect->second;
                return OutRect.Width > 0.0f && OutRect.Height > 0.0f;
            }
        }
    }
    RECT Client{};
    if (!GetClientRect(Target->Window, &Client) || Client.right <= 0 || Client.bottom <= 0)
    {
        return false;
    }
    OutRect = NativeUiRectF
    {
        0.0f,
        0.0f,
        static_cast<float>(Client.right),
        static_cast<float>(Client.bottom)
    };
    return true;
}

bool NativeWindowShell::SetHostUiCanvas(
    std::string_view HostId,
    std::string_view SlotId,
    const NativeUiCanvasBatch* Batch)
{
    auto& S = *State;
    Impl::Host* Target = S.FindHost(HostId);
    if (!Target || Target->PendingDestroy || SlotId.empty() || !S.MakeHostCurrent(*Target))
    {
        return false;
    }
    const std::string SlotKey(SlotId);
    if (Batch == nullptr)
    {
        const auto Found = Target->Canvases.find(SlotKey);
        if (Found != Target->Canvases.end())
        {
            INativeUiRenderer* Renderer = Target->Surface ? Target->Surface->GetNativeUiRenderer() : nullptr;
            Found->second.Surface.ReleaseResources(Renderer);
            Found->second.Surface.Clear();
            Found->second.SnapshotJson.clear();
            Found->second.FocusedElementId.clear();
            Found->second.ViewportSlotKinds.clear();
            Target->Canvases.erase(Found);
        }
        if (Target->PrimarySlotId == SlotKey)
        {
            Target->PrimarySlotId = Target->Canvases.empty()
                ? std::string{}
                : Target->Canvases.begin()->first;
        }
        Target->RefreshLastFocusedElementId();
        S.LastSnapshot.clear();
        return true;
    }
    auto& Slot = Target->Canvases[SlotKey];
    Slot.Surface.SetBatch(Batch);
    Target->PrimarySlotId = SlotKey;
    S.LastSnapshot.clear();
    return true;
}

void NativeWindowShell::PublishHostUiSnapshot(
    std::string_view HostId,
    std::string_view SlotId,
    const char* SnapshotJsonUtf8)
{
    auto& S = *State;
    Impl::Host* Target = S.FindHost(HostId);
    if (!Target || Target->PendingDestroy || SlotId.empty())
    {
        return;
    }
    const std::string SlotKey(SlotId);
    const std::string Next = SnapshotJsonUtf8 ? SnapshotJsonUtf8 : "[]";
    auto& Slot = Target->Canvases[SlotKey];
    if (Target->PrimarySlotId.empty())
    {
        Target->PrimarySlotId = SlotKey;
    }
    if (Slot.SnapshotJson != Next)
    {
        Slot.SnapshotJson = Next;
        bool WasNull = false;
        std::string ParsedFocus;
        if (TryExtractJsonStringField(Next, "focusedElementId", ParsedFocus, WasNull))
        {
            Slot.FocusedElementId = WasNull ? std::string{} : std::move(ParsedFocus);
        }
        else
        {
            Slot.FocusedElementId.clear();
        }
        Target->RefreshLastFocusedElementId();
        ++S.StateRevision;
        S.LastSnapshot.clear();
    }
}

bool NativeWindowShell::SetHostUiViewportSlots(
    std::string_view HostId,
    std::string_view SlotId,
    const char* SlotKindsUtf8)
{
    auto& S = *State;
    Impl::Host* Target = S.FindHost(HostId);
    if (!Target || Target->PendingDestroy || SlotId.empty())
    {
        return false;
    }
    auto& Slot = Target->Canvases[std::string(SlotId)];
    Slot.ViewportSlotKinds = SplitLines(SlotKindsUtf8);
    return true;
}

void NativeWindowShell::SubmitScene(
    const UiSceneVertex* Triangles,
    int TriangleVertices,
    const UiSceneVertex* Lines,
    int LineVertices)
{
    auto& S = *State;
    if (Triangles && TriangleVertices > 0)
    {
        S.GpuScene.Clear();
        S.Triangles.assign(Triangles, Triangles + TriangleVertices);
    }
    else
    {
        S.Triangles.clear();
    }
    if (Lines && LineVertices > 0)
    {
        S.Lines.assign(Lines, Lines + LineVertices);
    }
    else
    {
        S.Lines.clear();
    }
}

void NativeWindowShell::SubmitTimelineScene(
    const UiSceneVertex* Triangles,
    int TriangleVertices,
    const UiSceneVertex* Lines,
    int LineVertices)
{
    auto& S = *State;
    if (Triangles && TriangleVertices > 0)
    {
        S.TimelinePreviewTriangles.assign(Triangles, Triangles + TriangleVertices);
    }
    else
    {
        S.TimelinePreviewTriangles.clear();
    }
    if (Lines && LineVertices > 0)
    {
        S.TimelinePreviewLines.assign(Lines, Lines + LineVertices);
    }
    else
    {
        S.TimelinePreviewLines.clear();
    }
}

void NativeWindowShell::SubmitHostScene(
    std::string_view HostId,
    std::string_view Kind,
    const UiSceneVertex* Triangles,
    int TriangleVertices,
    const UiSceneVertex* Lines,
    int LineVertices)
{
    auto& S = *State;
    if (!S.FindHost(HostId) || Kind.empty())
    {
        return;
    }
    auto& Scene = S.HostedScenes[Impl::SceneKey(HostId, Kind)];
    if (Triangles && TriangleVertices > 0)
    {
        Scene.Triangles.assign(Triangles, Triangles + TriangleVertices);
        Scene.GpuScene.Clear();
    }
    else
    {
        Scene.Triangles.clear();
    }
    if (Lines && LineVertices > 0)
    {
        Scene.Lines.assign(Lines, Lines + LineVertices);
    }
    else
    {
        Scene.Lines.clear();
    }
}

bool NativeWindowShell::EnsureGpuMesh(const GpuMeshUpload* Upload)
{
    Impl::Host* Main = State->FindMainHost();
    return Main != nullptr && State->MakeHostCurrent(*Main) && Main->Surface->EnsureGpuMesh(Upload);
}

bool NativeWindowShell::EnsureGpuTexture(const GpuTextureUpload* Upload)
{
    Impl::Host* Main = State->FindMainHost();
    return Main != nullptr && State->MakeHostCurrent(*Main) && Main->Surface->EnsureGpuTexture(Upload);
}

bool NativeWindowShell::SubmitGpuScene(const GpuSceneFrame* Frame)
{
    return State->GpuScene.Assign(Frame);
}

bool NativeWindowShell::SupportsHostGpuScene(std::string_view HostId) const
{
    bool Matched = false;
    for (const auto& Entry : State->Hosts)
    {
        if (Entry->PendingDestroy || (Entry->Id != HostId && Entry->RootId != HostId))
        {
            continue;
        }
        if (!Entry->Surface || !Entry->Surface->SupportsGpuScene())
        {
            return false;
        }
        Matched = true;
    }
    return Matched;
}

bool NativeWindowShell::EnsureHostGpuMesh(std::string_view HostId, const GpuMeshUpload* Upload)
{
    if (!Upload)
    {
        return false;
    }
    bool Matched = false;
    for (const auto& Entry : State->Hosts)
    {
        if (Entry->PendingDestroy || (Entry->Id != HostId && Entry->RootId != HostId))
        {
            continue;
        }
        if (!Entry->Surface || !State->MakeHostCurrent(*Entry) || !Entry->Surface->EnsureGpuMesh(Upload))
        {
            return false;
        }
        Matched = true;
    }
    return Matched;
}

bool NativeWindowShell::EnsureHostGpuTexture(std::string_view HostId, const GpuTextureUpload* Upload)
{
    if (!Upload)
    {
        return false;
    }
    bool Matched = false;
    for (const auto& Entry : State->Hosts)
    {
        if (Entry->PendingDestroy || (Entry->Id != HostId && Entry->RootId != HostId))
        {
            continue;
        }
        if (!Entry->Surface || !State->MakeHostCurrent(*Entry) || !Entry->Surface->EnsureGpuTexture(Upload))
        {
            return false;
        }
        Matched = true;
    }
    return Matched;
}

bool NativeWindowShell::SubmitHostGpuScene(
    std::string_view HostId,
    std::string_view Kind,
    const GpuSceneFrame* Frame)
{
    if (Kind.empty() || !Frame || !SupportsHostGpuScene(HostId))
    {
        return false;
    }
    auto& Scene = State->HostedScenes[Impl::SceneKey(HostId, Kind)];
    return Scene.GpuScene.Assign(Frame);
}

bool NativeWindowShell::GetRenderStats(RenderStats& Stats) const
{
    Impl::Host* Main = State->FindMainHost();
    if (!Main || !Main->Surface)
    {
        return false;
    }
    Stats = Main->Surface->GetStats().Public();
    Stats.Backend = static_cast<uint32_t>(State->Backend);
    Stats.SupportsGpuScene = Main->Surface->SupportsGpuScene() ? 1u : 0u;
    return true;
}

bool NativeWindowShell::SetGameplayInputCapture(bool Enabled)
{
    return SetCursorMode(Enabled ? 2u : 0u);
}

bool NativeWindowShell::IsGameplayInputCaptured() const
{
    return State->GameplayCapture.IsActive();
}

bool NativeWindowShell::SetCursorMode(uint32_t Mode)
{
    if (!State->Ready || Mode > 2u)
    {
        return false;
    }
    const auto TargetMode = static_cast<SharpEngine::Windows::CursorMode>(Mode);
    const auto CurrentMode = State->GameplayCapture.GetCursorMode();
    if (CurrentMode != SharpEngine::Windows::CursorMode::Locked &&
        TargetMode != SharpEngine::Windows::CursorMode::Locked)
    {
        Impl::Host* Main = State->FindMainHost();
        if (Main == nullptr || Main->Window == nullptr)
        {
            return false;
        }
        RECT Bounds{};
        State->GameplayBounds(*Main, Bounds);
        State->CursorModeRequest = -1;
        return State->GameplayCapture.SetCursorMode(Main->Window, Bounds, TargetMode);
    }
    State->CursorModeRequest = static_cast<int>(Mode);
    return true;
}

uint32_t NativeWindowShell::GetCursorMode() const
{
    return static_cast<uint32_t>(State->GameplayCapture.GetCursorMode());
}

bool NativeWindowShell::SetWindowMode(uint32_t Mode)
{
    if (!State->Ready || Mode > 1u)
    {
        return false;
    }
    Impl::Host* Main = State->FindMainHost();
    if (Main == nullptr || Main->Window == nullptr)
    {
        return false;
    }
    return State->Fullscreen.SetMode(
        Main->Window,
        static_cast<SharpEngine::Windows::WindowMode>(Mode));
}

uint32_t NativeWindowShell::GetWindowMode() const
{
    return static_cast<uint32_t>(State->Fullscreen.GetMode());
}

LRESULT CALLBACK NativeWindowShell::WindowProcedure(HWND Window, UINT Message, WPARAM WParam, LPARAM LParam)
{
    auto* HostPtr = reinterpret_cast<Impl::Host*>(GetPropW(Window, NativeHostProperty));
    if (!HostPtr || !HostPtr->Owner)
    {
        return DefWindowProcW(Window, Message, WParam, LParam);
    }

    auto& S = *HostPtr->Owner;
    const std::string TargetHostId = HostPtr->Id;

    struct WindowProcedureScope
    {
        Impl& Owner;

        explicit WindowProcedureScope(Impl& Target)
            : Owner(Target)
        {
            ++Owner.WindowProcedureDepth;
        }

        ~WindowProcedureScope()
        {
            --Owner.WindowProcedureDepth;
            if (Owner.WindowProcedureDepth == 0)
            {
                Owner.FlushDeferredActions();
                Owner.FlushPendingDestroy();
            }
        }
    } Scope(S);

    const auto CallOriginal = [&]() -> LRESULT
    {
        Impl::Host* Current = S.FindHost(TargetHostId);
        if (Current != nullptr && Current->OriginalProcedure != nullptr)
        {
            return CallWindowProcW(Current->OriginalProcedure, Window, Message, WParam, LParam);
        }
        return DefWindowProcW(Window, Message, WParam, LParam);
    };

    if (Message == WM_CLOSE)
    {
        if (!HostPtr->OwnsWindow || HostPtr->TopLevelEditor)
        {
            S.EmitAction(TargetHostId, "window.close-requested");
        }
        else
        {
            ShowWindow(Window, SW_HIDE);
            HostPtr->ClosedByUser = true;
            ++S.StateRevision;
            S.LastSnapshot.clear();
            S.EmitAction(TargetHostId, "window.closed");
        }
        return 0;
    }

    if (Message == WM_NCHITTEST)
    {
        const LRESULT Hit = CallOriginal();
        if (Hit != HTCLIENT)
        {
            return Hit;
        }
        POINT Point{GET_X_LPARAM(LParam), GET_Y_LPARAM(LParam)};
        ScreenToClient(Window, &Point);
        if (HostPtr->HasCaptionRect && PointInRectF(Point.x, Point.y, HostPtr->CaptionRect))
        {
            for (const auto& Exclusion : HostPtr->CaptionExclusions)
            {
                if (PointInRectF(Point.x, Point.y, Exclusion))
                {
                    return HTCLIENT;
                }
            }
            return HTCAPTION;
        }
        return HTCLIENT;
    }

    if (Message == WM_ERASEBKGND)
    {
        return 1;
    }

    if (Message == WM_PAINT)
    {
        PAINTSTRUCT Paint{};
        BeginPaint(Window, &Paint);
        EndPaint(Window, &Paint);
        return 0;
    }

    if (HostPtr->Id == "main")
    {
        LRESULT FullscreenResult = 0;
        if (S.Fullscreen.HandleMessage(Window, Message, WParam, LParam, FullscreenResult))
        {
            return FullscreenResult;
        }
    }

    if (Message == WM_SETCURSOR && S.GameplayCapture.HandleSetCursor(Window, LParam))
    {
        return TRUE;
    }

    if (Message == WM_INPUT &&
        S.GameplayCapture.IsActive() &&
        S.GameplayCapture.Window() == Window)
    {
        float DeltaX = 0.0f;
        float DeltaY = 0.0f;
        const bool Moved = S.GameplayCapture.ReadMouseDelta(LParam, DeltaX, DeltaY);
        if (Moved)
        {
            S.EmitInputEvent(
                TargetHostId.c_str(),
                2u,
                0u,
                HostPtr->PointerX,
                HostPtr->PointerY,
                DeltaX,
                DeltaY,
                0u,
                Win32ModifiersMask(),
                false,
                true);
        }
        return DefWindowProcW(Window, Message, WParam, LParam);
    }

    if (Message == WM_ACTIVATE && LOWORD(WParam) == WA_INACTIVE)
    {
        if (HostPtr->Id == "main")
        {
            const bool WasLocked = S.GameplayCapture.IsActive();
            if (S.GameplayCapture.HandleFocusLoss(Window))
            {
                S.CursorModeRequest = -1;
                if (WasLocked)
                {
                    S.EmitInputEvent(
                        TargetHostId.c_str(),
                        8u,
                        0u,
                        0,
                        0,
                        0.0f,
                        0.0f,
                        0u,
                        0u,
                        false,
                        false);
                }
            }
        }
        return CallOriginal();
    }

    if (S.InjectedModifiers >= 0)
    {
        return CallOriginal();
    }

    const std::string SlotId = HostPtr->ResolveActiveSlotId();
    const uint32_t Modifiers = Win32ModifiersMask();

    if (Message == WM_KILLFOCUS)
    {
        HostPtr->Win32Captured = false;
        HostPtr->ViewportPointerCaptured = false;
        HostPtr->PointerKnown = false;
        HostPtr->PendingHighSurrogate = 0;
        if (HostPtr->Id == "main")
        {
            const bool WasLocked = S.GameplayCapture.IsActive();
            S.CursorModeRequest = -1;
            const bool Released = S.GameplayCapture.HandleFocusLoss(Window);
            if (Released && WasLocked)
            {
                S.EmitInputEvent(
                    TargetHostId.c_str(),
                    8u,
                    0u,
                    0,
                    0,
                    0.0f,
                    0.0f,
                    0u,
                    0u,
                    false,
                    false);
                HostPtr = S.FindHost(TargetHostId);
                if (!HostPtr)
                {
                    return 0;
                }
            }
        }
        if (!SlotId.empty() && S.CanvasPointer)
        {
            uint8_t Accepted = 0;
            uint8_t Handled = 0;
            std::string Unused;
            S.CallCanvasPointer(
                TargetHostId,
                SlotId,
                5u,
                0,
                0,
                0,
                0,
                0,
                0.0f,
                0.0f,
                "",
                Accepted,
                Handled,
                Unused);
            HostPtr = S.FindHost(TargetHostId);
        }
        S.EmitInputEvent(TargetHostId.c_str(), 6u, 0, 0, 0, 0.0f, 0.0f, 0, 0, true, false);
        return CallOriginal();
    }

    if (Message == WM_CAPTURECHANGED && reinterpret_cast<HWND>(LParam) != Window)
    {
        const bool WasCaptured = HostPtr->Win32Captured;
        HostPtr->Win32Captured = false;
        HostPtr->ViewportPointerCaptured = false;
        if (WasCaptured && !SlotId.empty() && S.CanvasPointer)
        {
            uint8_t Accepted = 0;
            uint8_t Handled = 0;
            std::string Unused;
            S.CallCanvasPointer(
                TargetHostId,
                SlotId,
                3u,
                0,
                0,
                0,
                0,
                Modifiers,
                0.0f,
                0.0f,
                "",
                Accepted,
                Handled,
                Unused);
            HostPtr = S.FindHost(TargetHostId);
        }
        if (S.GameplayCapture.IsActive() && S.GameplayCapture.Window() == Window)
        {
            S.CursorModeRequest = -1;
            S.GameplayCapture.Release();
            S.EmitInputEvent(TargetHostId.c_str(), 8u, 0, 0, 0, 0.0f, 0.0f, 0, 0, false, false);
        }
        S.EmitInputEvent(TargetHostId.c_str(), 7u, 0, 0, 0, 0.0f, 0.0f, 0, Modifiers, true, false);
        return CallOriginal();
    }

    const bool GameplayPointer = S.GameplayCapture.IsActive() &&
        S.GameplayCapture.Window() == Window;

    const bool IsButtonDown =
        Message == WM_LBUTTONDOWN || Message == WM_LBUTTONDBLCLK ||
        Message == WM_RBUTTONDOWN || Message == WM_RBUTTONDBLCLK ||
        Message == WM_MBUTTONDOWN || Message == WM_MBUTTONDBLCLK ||
        Message == WM_XBUTTONDOWN;
    const bool IsButtonUp =
        Message == WM_LBUTTONUP || Message == WM_RBUTTONUP ||
        Message == WM_MBUTTONUP || Message == WM_XBUTTONUP;
    const bool IsXButton = Message == WM_XBUTTONDOWN || Message == WM_XBUTTONUP;
    const bool IsWheel = Message == WM_MOUSEWHEEL || Message == WM_MOUSEHWHEEL;

    if (Message == WM_MOUSEMOVE || IsButtonDown || IsButtonUp || IsWheel)
    {
        int32_t X = static_cast<int32_t>(static_cast<short>(LOWORD(LParam)));
        int32_t Y = static_cast<int32_t>(static_cast<short>(HIWORD(LParam)));
        if (IsWheel)
        {
            POINT Point{GET_X_LPARAM(LParam), GET_Y_LPARAM(LParam)};
            ScreenToClient(Window, &Point);
            X = Point.x;
            Y = Point.y;
        }

        const float DeltaX = HostPtr->PointerKnown ? static_cast<float>(X - HostPtr->PointerX) : 0.0f;
        const float DeltaY = HostPtr->PointerKnown ? static_cast<float>(Y - HostPtr->PointerY) : 0.0f;
        HostPtr->PointerX = X;
        HostPtr->PointerY = Y;
        HostPtr->PointerKnown = true;

        uint32_t EventKind = 0u;
        uint32_t Button = 0u;
        uint32_t ButtonBit = 0u;
        uint32_t InputCode = 0u;
        float WheelX = 0.0f;
        float WheelY = 0.0f;

        if (IsButtonDown)
        {
            EventKind = 1u;
            if (Message == WM_LBUTTONDOWN || Message == WM_LBUTTONDBLCLK)
            {
                Button = 1u;
                ButtonBit = MK_LBUTTON;
                InputCode = 0u;
            }
            else if (Message == WM_RBUTTONDOWN || Message == WM_RBUTTONDBLCLK)
            {
                Button = 2u;
                ButtonBit = MK_RBUTTON;
                InputCode = 1u;
            }
            else if (Message == WM_MBUTTONDOWN || Message == WM_MBUTTONDBLCLK)
            {
                Button = 3u;
                ButtonBit = MK_MBUTTON;
                InputCode = 2u;
            }
            else
            {
                InputCode = GET_XBUTTON_WPARAM(WParam) == XBUTTON1 ? 3u : 4u;
            }
            if (!GameplayPointer)
            {
                if (GetFocus() != Window)
                {
                    SetFocus(Window);
                }
                SetCapture(Window);
                HostPtr->Win32Captured = true;
            }
        }
        else if (IsButtonUp)
        {
            EventKind = 2u;
            if (Message == WM_LBUTTONUP)
            {
                Button = 1u;
                ButtonBit = MK_LBUTTON;
                InputCode = 0u;
            }
            else if (Message == WM_RBUTTONUP)
            {
                Button = 2u;
                ButtonBit = MK_RBUTTON;
                InputCode = 1u;
            }
            else if (Message == WM_MBUTTONUP)
            {
                Button = 3u;
                ButtonBit = MK_MBUTTON;
                InputCode = 2u;
            }
            else
            {
                InputCode = GET_XBUTTON_WPARAM(WParam) == XBUTTON1 ? 3u : 4u;
            }
        }
        else if (IsWheel)
        {
            EventKind = 4u;
            const float Delta = static_cast<float>(GET_WHEEL_DELTA_WPARAM(WParam)) / static_cast<float>(WHEEL_DELTA);
            WheelX = Message == WM_MOUSEHWHEEL ? Delta : 0.0f;
            WheelY = Message == WM_MOUSEWHEEL ? -Delta : 0.0f;
        }

        const uint32_t Mask = static_cast<uint32_t>(LOWORD(WParam)) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON);
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Fragment;
        if (!GameplayPointer && !IsXButton && !SlotId.empty() && S.CanvasPointer)
        {
            S.CallCanvasPointer(
                TargetHostId,
                SlotId,
                EventKind,
                X,
                Y,
                Button,
                Mask,
                Modifiers,
                WheelX,
                WheelY,
                "",
                Accepted,
                Handled,
                Fragment);
            HostPtr = S.FindHost(TargetHostId);
            if (!HostPtr)
            {
                return 0;
            }
        }

        if (IsButtonUp && (Mask & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON)) == 0 &&
            !S.GameplayCapture.IsActive())
        {
            HostPtr->Win32Captured = false;
            if (GetCapture() == Window)
            {
                ReleaseCapture();
            }
        }

        bool TargetWasNull = false;
        std::string TargetElementId;
        TryExtractJsonStringField(Fragment, "targetElementId", TargetElementId, TargetWasNull);
        bool HitViewport = GameplayPointer || IsViewportElementId(TargetElementId);
        if (!HitViewport && Handled == 0 && TargetElementId.empty())
        {
            const auto FoundScene = HostPtr->ViewportRects.find("scene");
            if (FoundScene != HostPtr->ViewportRects.end() &&
                PointInRectF(X, Y, FoundScene->second))
            {
                HitViewport = true;
            }
        }
        if (IsButtonDown && HitViewport && Handled == 0 && !GameplayPointer)
        {
            HostPtr->ViewportPointerCaptured = true;
            HostPtr->LastFocusedElementId = !TargetElementId.empty()
                ? TargetElementId
                : ("host/" + TargetHostId + "/id/viewportCanvas");
        }
        const bool UiHandled = !GameplayPointer && Handled != 0;
        const bool PointerViewport = GameplayPointer ||
            (!UiHandled && (HitViewport || HostPtr->ViewportPointerCaptured));
        if (IsButtonUp && (Mask & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON)) == 0)
        {
            HostPtr->ViewportPointerCaptured = false;
        }

        if (!(Message == WM_MOUSEMOVE && GameplayPointer))
        {
            uint32_t InputKind = 2u;
            float ValueX = DeltaX;
            float ValueY = DeltaY;
            uint32_t InputButtons = static_cast<uint32_t>(LOWORD(WParam)) &
                (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON | MK_SHIFT | MK_CONTROL);
            if (IsButtonDown)
            {
                InputKind = 3u;
            }
            else if (IsButtonUp)
            {
                InputKind = 4u;
                InputButtons |= ButtonBit;
            }
            else if (IsWheel)
            {
                InputKind = 5u;
                ValueX = WheelX;
                ValueY = Message == WM_MOUSEWHEEL ? -WheelY : 0.0f;
            }
            S.EmitInputEvent(
                TargetHostId.c_str(),
                InputKind,
                InputCode,
                X,
                Y,
                ValueX,
                ValueY,
                InputButtons,
                Modifiers,
                UiHandled,
                PointerViewport);
        }

        if (GameplayPointer || Handled != 0)
        {
            return 0;
        }
        return CallOriginal();
    }

    if (Message == WM_KEYDOWN || Message == WM_SYSKEYDOWN ||
        Message == WM_KEYUP || Message == WM_SYSKEYUP)
    {
        const uint32_t EventKind = (Message == WM_KEYDOWN || Message == WM_SYSKEYDOWN) ? 0u : 1u;
        if (GameplayPointer)
        {
            S.EmitInputEvent(
                TargetHostId.c_str(),
                EventKind,
                static_cast<uint32_t>(WParam),
                0,
                0,
                0.0f,
                0.0f,
                0u,
                Modifiers,
                false,
                true);
            return 0;
        }
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Fragment;
        if (!SlotId.empty() && S.CanvasKey)
        {
            S.CallCanvasKey(
                TargetHostId,
                SlotId,
                EventKind,
                static_cast<uint32_t>(WParam),
                Modifiers,
                "",
                Accepted,
                Handled,
                Fragment);
            HostPtr = S.FindHost(TargetHostId);
            if (!HostPtr)
            {
                return 0;
            }
            bool FocusWasNull = false;
            std::string FocusAfter;
            if (TryExtractJsonStringField(Fragment, "focusAfter", FocusAfter, FocusWasNull))
            {
                HostPtr->LastFocusedElementId = FocusWasNull ? std::string{} : std::move(FocusAfter);
            }
        }
        const bool ViewportFocused = Handled == 0 && IsViewportElementId(HostPtr->LastFocusedElementId);
        S.EmitInputEvent(
            TargetHostId.c_str(),
            EventKind,
            static_cast<uint32_t>(WParam),
            0,
            0,
            0.0f,
            0.0f,
            0u,
            Modifiers,
            Handled != 0,
            ViewportFocused);
        if (Handled != 0)
        {
            return 0;
        }
        if ((Message == WM_SYSKEYDOWN || Message == WM_SYSKEYUP) && WParam != VK_F4)
        {
            return 0;
        }
        return CallOriginal();
    }

    if (Message == WM_SYSCHAR)
    {
        if (WParam != VK_F4)
        {
            return 0;
        }
        return CallOriginal();
    }

    if (Message == WM_CHAR)
    {
        if (GameplayPointer)
        {
            return 0;
        }
        const wchar_t Ch = static_cast<wchar_t>(WParam);
        if (IS_HIGH_SURROGATE(Ch))
        {
            HostPtr->PendingHighSurrogate = Ch;
            return 0;
        }
        std::wstring Wide;
        if (IS_LOW_SURROGATE(Ch) && HostPtr->PendingHighSurrogate != 0)
        {
            Wide.push_back(HostPtr->PendingHighSurrogate);
            Wide.push_back(Ch);
            HostPtr->PendingHighSurrogate = 0;
        }
        else
        {
            HostPtr->PendingHighSurrogate = 0;
            if (Ch >= 0x20 && Ch != 0x7F)
            {
                Wide.push_back(Ch);
            }
        }
        if (!Wide.empty() && !SlotId.empty() && S.CanvasKey)
        {
            const std::string Utf8 = WideToUtf8(Wide);
            uint8_t Accepted = 0;
            uint8_t Handled = 0;
            std::string Unused;
            S.CallCanvasKey(
                TargetHostId,
                SlotId,
                2u,
                0u,
                Modifiers,
                Utf8,
                Accepted,
                Handled,
                Unused);
            HostPtr = S.FindHost(TargetHostId);
            if (!HostPtr || Handled != 0)
            {
                return 0;
            }
        }
        return CallOriginal();
    }

    if (Message == WM_IME_COMPOSITION && (LParam & GCS_RESULTSTR) != 0)
    {
        if (GameplayPointer)
        {
            return 0;
        }
        const HIMC Imc = ImmGetContext(Window);
        if (Imc)
        {
            const LONG ByteLen = ImmGetCompositionStringW(Imc, GCS_RESULTSTR, nullptr, 0);
            if (ByteLen > 0 && !SlotId.empty() && S.CanvasKey)
            {
                std::wstring Result(static_cast<size_t>(ByteLen) / sizeof(wchar_t), L'\0');
                ImmGetCompositionStringW(Imc, GCS_RESULTSTR, Result.data(), static_cast<DWORD>(ByteLen));
                const std::string Utf8 = WideToUtf8(Result);
                if (!Utf8.empty())
                {
                    uint8_t Accepted = 0;
                    uint8_t Handled = 0;
                    std::string Unused;
                    S.CallCanvasKey(
                        TargetHostId,
                        SlotId,
                        2u,
                        0u,
                        Modifiers,
                        Utf8,
                        Accepted,
                        Handled,
                        Unused);
                    HostPtr = S.FindHost(TargetHostId);
                }
            }
            if (IsWindow(Window))
            {
                ImmReleaseContext(Window, Imc);
            }
            return 0;
        }
    }

    return CallOriginal();
}

bool NativeWindowShell::Render(bool ObserveUi, uint64_t ForcedFrameId)
{
    auto& S = *State;
    if (!S.Ready)
    {
        return false;
    }

    S.ApplyGameplayCapture();
    S.FlushPendingDestroy();

    bool Presented = true;
    Impl::FrameSet Frame;
    Frame.FrameId = ForcedFrameId > 0 ? ForcedFrameId : (S.FrameId + 1);

    for (const auto& Entry : S.Hosts)
    {
        auto& TargetHost = *Entry;
        if (!S.IsHostActive(TargetHost) || IsIconic(TargetHost.Window))
        {
            continue;
        }
        RECT Client{};
        GetClientRect(TargetHost.Window, &Client);
        if (Client.right <= 0 || Client.bottom <= 0)
        {
            continue;
        }
        if (!S.MakeHostCurrent(TargetHost))
        {
            EngineLog::Error("NativeWindowShell", "Could not activate graphics surface for host=" + TargetHost.Id);
            Presented = false;
            continue;
        }

        TargetHost.Surface->Resize(
            static_cast<uint32_t>(Client.right),
            static_cast<uint32_t>(Client.bottom));
        if (ObserveUi)
        {
            TargetHost.Surface->RequestReadback();
        }

        TargetHost.ViewportRects.clear();
        TargetHost.Surface->BeginFrame();
        INativeUiRenderer* Renderer = TargetHost.Surface->GetNativeUiRenderer();
        if (Renderer != nullptr)
        {
            for (auto& CanvasEntry : TargetHost.Canvases)
            {
                auto& Slot = CanvasEntry.second;
                const auto OnViewportSlot = [&](
                    int32_t SlotIndex,
                    float OriginX,
                    float OriginY,
                    const NativeUiDrawCommand& Command)
                {
                    std::string_view Kind = "scene";
                    if (SlotIndex >= 0 &&
                        static_cast<size_t>(SlotIndex) < Slot.ViewportSlotKinds.size() &&
                        !Slot.ViewportSlotKinds[static_cast<size_t>(SlotIndex)].empty())
                    {
                        Kind = Slot.ViewportSlotKinds[static_cast<size_t>(SlotIndex)];
                    }
                    const NativeUiRectF ViewportRect
                    {
                        OriginX + static_cast<float>(Command.ScissorX),
                        OriginY + static_cast<float>(Command.ScissorY),
                        static_cast<float>(Command.ScissorWidth),
                        static_cast<float>(Command.ScissorHeight)
                    };
                    S.RenderViewportSlot(TargetHost, ViewportRect, Kind, static_cast<float>(Client.bottom));
                };
                Slot.Surface.Render(Renderer, 0.0f, 0.0f, OnViewportSlot);
            }
        }
        TargetHost.Surface->EndFrame();

        const bool HostPresented = TargetHost.Surface->WasPresented();
        Presented = Presented && HostPresented;
        if (HostPresented)
        {
            Frame.Hosts.push_back(Impl::FrameHostMetadata(TargetHost));
        }
        if (HostPresented && !TargetHost.Reported)
        {
            EngineLog::Info(
                "NativeWindowShell",
                "First frame presented host=" + TargetHost.Id +
                    " ui-draw-calls=" + std::to_string(TargetHost.Surface->GetUiDrawCalls()));
            TargetHost.Reported = true;
        }
    }

    if (Presented && (!Frame.Hosts.empty() || !S.OwnsMain))
    {
        if (Frame.FrameId > S.FrameId)
        {
            S.FrameId = Frame.FrameId;
        }
        S.CurrentFrame = std::move(Frame);
        S.LastSnapshot.clear();
        if (ObserveUi)
        {
            S.RefreshSemanticUi();
        }
        S.CurrentFrame.StateRevision = S.StateRevision;
    }

    return Presented;
}

bool NativeWindowShell::RenderAndPinForFrame(uint64_t TargetFrameId)
{
    auto& S = *State;
    if (!S.Ready)
    {
        return false;
    }
    const bool Ok = Render(true, TargetFrameId);
    if (!Ok)
    {
        return false;
    }
    if (TargetFrameId > S.FrameId)
    {
        S.FrameId = TargetFrameId;
    }
    if (S.CurrentFrame.FrameId != TargetFrameId && TargetFrameId > 0)
    {
        S.CurrentFrame.FrameId = TargetFrameId;
    }
    S.PinCurrentFrame();
    return true;
}

bool NativeWindowShell::CaptureScreenshot(const std::filesystem::path& Path)
{
    auto& S = *State;
    Impl::Host* Main = S.FindMainHost();
    if (!Main || !S.MakeHostCurrent(*Main))
    {
        return false;
    }
    Main->Surface->RequestReadback();
    if (!Render(false))
    {
        return false;
    }
    Main = S.FindMainHost();
    if (!Main || !S.MakeHostCurrent(*Main))
    {
        return false;
    }
    std::vector<unsigned char> Pixels;
    uint32_t Width = 0;
    uint32_t Height = 0;
    return Main->Surface->ReadPixels(Pixels, Width, Height) && WriteRenderCapture(Path, Pixels, Width, Height);
}

std::string NativeWindowShell::BuildHostsJson() const
{
    return State->BuildHostsJsonString();
}

std::string NativeWindowShell::DescribeUi(
    uint64_t LayoutRevision,
    uint64_t DocumentRevision,
    bool Refresh)
{
    auto& S = *State;
    if (!Refresh && !S.LastSnapshot.empty())
    {
        return S.LastSnapshot;
    }
    const bool Presented = Render(true);
    if (!Presented || (S.OwnsMain && S.FrameId == 0))
    {
        S.LastSnapshot = "{\"schemaVersion\":1,\"stateRevision\":" +
            std::to_string(S.StateRevision) +
            ",\"layoutRevision\":" + std::to_string(LayoutRevision) +
            ",\"documentRevision\":" + std::to_string(DocumentRevision) +
            ",\"frameId\":0,\"hosts\":[],\"diagnostics\":[{\"code\":\"UI_SNAPSHOT_UNAVAILABLE\",\"severity\":\"error\",\"objectId\":null,\"fieldPath\":null,\"expected\":\"one completed presentation\",\"actual\":\"none\",\"stateRevision\":" +
            std::to_string(S.StateRevision) +
            ",\"retryable\":true,\"message\":\"No completed NativeWindowShell frame is available\"}]}";
        return S.LastSnapshot;
    }
    S.PinCurrentFrame();
    S.LastSnapshot = "{\"schemaVersion\":1,\"stateRevision\":" +
        std::to_string(S.StateRevision) +
        ",\"layoutRevision\":" + std::to_string(LayoutRevision) +
        ",\"documentRevision\":" + std::to_string(DocumentRevision) +
        ",\"frameId\":" + std::to_string(S.FrameId) +
        ",\"hosts\":[" + S.LastSemanticHosts + "],\"diagnostics\":[]}";
    return S.LastSnapshot;
}

std::string NativeWindowShell::PointerInput(
    std::string_view HostId,
    uint32_t Event,
    int32_t X,
    int32_t Y,
    uint32_t Button,
    uint32_t Buttons,
    uint32_t Modifiers,
    uint32_t PointerId,
    uint64_t ExpectedFrameId,
    float WheelX,
    float WheelY,
    std::string_view ExpectedElementId)
{
    auto& S = *State;
    const auto Failure = [&](
        std::string_view Code,
        std::string_view Field,
        std::string_view Expected,
        std::string_view Actual,
        bool Retryable) -> std::string
    {
        return "{\"accepted\":false,\"beforeStateRevision\":" +
            std::to_string(S.StateRevision) +
            ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
            ",\"frameId\":" + std::to_string(S.FrameId) +
            ",\"targetElementId\":null,\"eventPath\":[],\"capture\":null,\"diagnostics\":[{\"code\":" +
            JsonString(Code) + ",\"severity\":\"error\",\"objectId\":" +
            JsonString(HostId) + ",\"fieldPath\":" + JsonString(Field) +
            ",\"expected\":" + JsonString(Expected) + ",\"actual\":" +
            JsonString(Actual) + ",\"stateRevision\":" +
            std::to_string(S.StateRevision) + ",\"retryable\":" +
            (Retryable ? "true" : "false") + "}]}";
    };

    if (PointerId != 0)
    {
        return Failure("UI_POINTER_SEQUENCE_INVALID", "pointerId", "0", std::to_string(PointerId), false);
    }
    if (!Render(true))
    {
        return Failure(
            "UI_RENDER_UNAVAILABLE",
            "frameId",
            "a completed presentation",
            std::to_string(S.FrameId),
            true);
    }

    Impl::Host* TargetHost = S.FindHost(HostId);
    if (!TargetHost || !S.IsHostActive(*TargetHost))
    {
        return Failure("UI_HOST_NOT_FOUND", "hostId", "a live host", std::string(HostId), true);
    }

    const Impl::FrameSet* ExpectedFrame = S.FindFrameSet(ExpectedFrameId);
    const bool ContinuingCapture = S.McpButtons != 0 && TargetHost->McpCaptured;
    if ((!ExpectedFrame && !(Event == 3 && ContinuingCapture)) ||
        (ExpectedFrame && ExpectedFrame->StateRevision != S.StateRevision &&
         !ContinuingCapture && ExpectedElementId.empty()))
    {
        return Failure(
            "UI_FRAME_STALE",
            "expectedFrameId",
            "a retained frame at the current stateRevision or the active capture",
            std::to_string(ExpectedFrameId),
            true);
    }

    RECT Client{};
    GetClientRect(TargetHost->Window, &Client);
    if (ExpectedFrame != nullptr)
    {
        const Impl::FrameHost* ExpectedHostFrame = S.FindFrame(ExpectedFrameId, HostId);
        if (ExpectedHostFrame != nullptr &&
            (ExpectedHostFrame->Width != static_cast<uint32_t>((std::max)(0L, Client.right)) ||
             ExpectedHostFrame->Height != static_cast<uint32_t>((std::max)(0L, Client.bottom))))
        {
            return Failure(
                "UI_FRAME_STALE",
                "expectedFrameId",
                "unchanged host dimensions",
                "resized",
                true);
        }
    }

    if (X < 0 || Y < 0 || X >= Client.right || Y >= Client.bottom)
    {
        return Failure(
            "UI_COORDINATE_OUT_OF_BOUNDS",
            "x,y",
            "host-local bounds",
            std::to_string(X) + "," + std::to_string(Y),
            false);
    }

    if (!std::isfinite(WheelX) || !std::isfinite(WheelY) ||
        (Event != 4 && (WheelX != 0.0f || WheelY != 0.0f)))
    {
        return Failure(
            "UI_POINTER_SEQUENCE_INVALID",
            "wheelX,wheelY",
            "finite values used only by a wheel event",
            JsonNumber(WheelX) + "," + JsonNumber(WheelY),
            false);
    }

    const uint32_t ButtonBit = Button == 1 ? static_cast<uint32_t>(MK_LBUTTON) :
        Button == 2 ? static_cast<uint32_t>(MK_RBUTTON) :
        Button == 3 ? static_cast<uint32_t>(MK_MBUTTON) : 0u;
    if (Event > 4)
    {
        return Failure(
            "UI_POINTER_SEQUENCE_INVALID",
            "event",
            "move, down, up, cancel, or wheel",
            std::to_string(Event),
            false);
    }
    if (Event == 1 && (!ButtonBit || (S.McpButtons & ButtonBit) != 0))
    {
        return Failure("UI_POINTER_SEQUENCE_INVALID", "event", "a new button down", std::to_string(Button), false);
    }
    if (Event == 2 && (!ButtonBit || (S.McpButtons & ButtonBit) == 0))
    {
        return Failure("UI_POINTER_SEQUENCE_INVALID", "event", "a matching button up", std::to_string(Button), false);
    }
    if (Event == 1)
    {
        const HWND Capture = GetCapture();
        if (Capture && Capture != TargetHost->Window)
        {
            return Failure("UI_POINTER_CAPTURE_CONFLICT", "hostId", std::string(HostId), "another host", true);
        }
    }

    const std::string SlotId = TargetHost->ResolveActiveSlotId();
    if (SlotId.empty() || !S.CanvasPointer)
    {
        return Failure("UI_TARGET_NOT_INTERACTIVE", "x,y", "an interactive retained UI host", std::string(HostId), false);
    }

    uint32_t NextButtons = Buttons | S.McpButtons;
    if (Event == 1)
    {
        NextButtons |= ButtonBit;
    }
    else if (Event == 2)
    {
        NextButtons &= ~ButtonBit;
    }
    else if (Event == 3)
    {
        NextButtons = 0;
    }

    const std::string TargetHostId = TargetHost->Id;
    const uint64_t BeforeRevision = S.StateRevision;
    const float DeltaX = TargetHost->PointerKnown
        ? static_cast<float>(X - TargetHost->PointerX)
        : 0.0f;
    const float DeltaY = TargetHost->PointerKnown
        ? static_cast<float>(Y - TargetHost->PointerY)
        : 0.0f;
    uint8_t Accepted = 0;
    uint8_t Handled = 0;
    std::string Fragment;

    S.InjectedModifiers = static_cast<int>(Modifiers);
    S.CallCanvasPointer(
        TargetHostId,
        SlotId,
        Event,
        X,
        Y,
        Button,
        NextButtons,
        Modifiers,
        WheelX,
        WheelY,
        ExpectedElementId,
        Accepted,
        Handled,
        Fragment);
    S.InjectedModifiers = -1;

    // Re-lookup Host* after callback in case the click closed or destroyed this window.
    TargetHost = S.FindHost(TargetHostId);
    if (!Accepted)
    {
        NativeUiRejection Rejection;
        if (TryParseNativeUiRejection(Fragment, Rejection))
        {
            return Failure(
                Rejection.Code,
                Rejection.Field,
                Rejection.Expected,
                Rejection.Actual,
                Rejection.Retryable);
        }
        return Failure("UI_TARGET_CHANGED", "expectedElementId", std::string(ExpectedElementId), Fragment, true);
    }

    if (TargetHost != nullptr)
    {
        TargetHost->PointerX = X;
        TargetHost->PointerY = Y;
        TargetHost->PointerKnown = true;
    }

    if (Event == 1)
    {
        S.McpButtons |= ButtonBit;
        if (TargetHost != nullptr)
        {
            TargetHost->McpCaptured = true;
        }
    }
    else if (Event == 2)
    {
        S.McpButtons &= ~ButtonBit;
        if (S.McpButtons == 0 && TargetHost != nullptr)
        {
            TargetHost->McpCaptured = false;
        }
    }
    else if (Event == 3)
    {
        S.McpButtons = 0;
        if (TargetHost != nullptr)
        {
            TargetHost->McpCaptured = false;
            if (GetCapture() == TargetHost->Window && !S.GameplayCapture.IsActive())
            {
                ReleaseCapture();
            }
        }
    }

    if (TargetHost != nullptr)
    {
        if (Event == 3)
        {
            TargetHost->ViewportPointerCaptured = false;
            S.EmitInputEvent(
                TargetHostId.c_str(),
                7u,
                0u,
                0,
                0,
                0.0f,
                0.0f,
                0u,
                Modifiers,
                true,
                false);
        }
        else
        {
            bool TargetWasNull = false;
            std::string TargetElementId;
            TryExtractJsonStringField(Fragment, "targetElementId", TargetElementId, TargetWasNull);
            bool HitViewport = IsViewportElementId(TargetElementId);
            if (!HitViewport && Handled == 0)
            {
                if (!ExpectedElementId.empty())
                {
                    HitViewport = IsViewportElementId(ExpectedElementId);
                }
                else if (TargetElementId.empty())
                {
                    const auto FoundScene = TargetHost->ViewportRects.find("scene");
                    if (FoundScene != TargetHost->ViewportRects.end() &&
                        PointInRectF(X, Y, FoundScene->second))
                    {
                        HitViewport = true;
                    }
                }
            }
            if (Event == 1 && HitViewport && Handled == 0)
            {
                TargetHost->ViewportPointerCaptured = true;
                TargetHost->LastFocusedElementId = !TargetElementId.empty()
                    ? TargetElementId
                    : ("host/" + TargetHostId + "/id/viewportCanvas");
            }
            const bool UiHandled = Handled != 0;
            const bool PointerViewport = !UiHandled &&
                (HitViewport || TargetHost->ViewportPointerCaptured);

            uint32_t InputKind = 2u;
            uint32_t InputCode = 0u;
            float ValueX = DeltaX;
            float ValueY = DeltaY;
            uint32_t InputButtons = NextButtons;
            if (Event == 1)
            {
                InputKind = 3u;
                InputCode = Button == 1 ? 0u : Button == 2 ? 1u : Button == 3 ? 2u : 0u;
            }
            else if (Event == 2)
            {
                InputKind = 4u;
                InputCode = Button == 1 ? 0u : Button == 2 ? 1u : Button == 3 ? 2u : 0u;
                InputButtons |= ButtonBit;
            }
            else if (Event == 4)
            {
                InputKind = 5u;
                ValueX = WheelX;
                ValueY = -WheelY;
            }
            if (Event == 2 && S.McpButtons == 0)
            {
                TargetHost->ViewportPointerCaptured = false;
            }
            S.EmitInputEvent(
                TargetHostId.c_str(),
                InputKind,
                InputCode,
                X,
                Y,
                ValueX,
                ValueY,
                InputButtons,
                Modifiers,
                UiHandled,
                PointerViewport);
        }
    }

    if (!Render(true))
    {
        return Failure(
            "UI_RENDER_UNAVAILABLE",
            "frameId",
            "a completed presentation",
            std::to_string(S.FrameId),
            true);
    }
    S.PinCurrentFrame();

    const bool HasDiag = Fragment.find("\"diagnostics\"") != std::string::npos;
    return "{\"accepted\":true,\"beforeStateRevision\":" + std::to_string(BeforeRevision) +
        ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
        ",\"frameId\":" + std::to_string(S.FrameId) +
        (Fragment.empty() ? std::string(",\"targetElementId\":null,\"eventPath\":[],\"capture\":null") : "," + Fragment) +
        (HasDiag ? std::string{} : std::string(",\"diagnostics\":[]")) + "}";
}

std::string NativeWindowShell::KeyInput(
    std::string_view HostId,
    uint32_t Event,
    uint32_t Key,
    uint32_t Modifiers,
    std::string_view Text,
    uint64_t ExpectedFrameId)
{
    auto& S = *State;
    const auto Failure = [&](std::string_view Code, std::string_view Message, bool Retryable) -> std::string
    {
        return "{\"accepted\":false,\"beforeStateRevision\":" +
            std::to_string(S.StateRevision) +
            ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
            ",\"frameId\":" + std::to_string(S.FrameId) +
            ",\"targetElementId\":null,\"eventPath\":[],\"focusBefore\":null,\"focusAfter\":null,\"diagnostics\":[{\"code\":" +
            JsonString(Code) + ",\"severity\":\"error\",\"objectId\":" +
            JsonString(HostId) + ",\"fieldPath\":null,\"expected\":null,\"actual\":null,\"stateRevision\":" +
            std::to_string(S.StateRevision) + ",\"retryable\":" +
            (Retryable ? "true" : "false") + ",\"message\":" +
            JsonString(Message) + "}]}";
    };

    if (!Render(true))
    {
        return Failure("UI_RENDER_UNAVAILABLE", "No completed presentation is available", true);
    }

    const Impl::FrameSet* ExpectedFrame = S.FindFrameSet(ExpectedFrameId);
    if (!ExpectedFrame || ExpectedFrame->StateRevision != S.StateRevision)
    {
        return Failure("UI_FRAME_STALE", "The observed frame is no longer current", true);
    }

    Impl::Host* TargetHost = S.FindHost(HostId);
    if (!TargetHost || !S.IsHostActive(*TargetHost))
    {
        return Failure("UI_HOST_NOT_FOUND", "The requested host is not live", true);
    }
    if (Event > 2)
    {
        return Failure("UI_KEY_SEQUENCE_INVALID", "Unknown key event", false);
    }

    const std::string SlotId = TargetHost->ResolveActiveSlotId();
    if (SlotId.empty() || !S.CanvasKey)
    {
        return Failure("UI_TARGET_NOT_INTERACTIVE", "The host has no interactive retained UI canvas", false);
    }

    const std::string TargetHostId = TargetHost->Id;
    const uint64_t BeforeRevision = S.StateRevision;
    uint8_t Accepted = 0;
    uint8_t Handled = 0;
    std::string Fragment;

    S.InjectedModifiers = static_cast<int>(Modifiers);
    S.CallCanvasKey(
        TargetHostId,
        SlotId,
        Event,
        Key,
        Modifiers,
        Text,
        Accepted,
        Handled,
        Fragment);
    S.InjectedModifiers = -1;

    // Re-lookup Host* after callback in case key action closed or destroyed this window.
    TargetHost = S.FindHost(TargetHostId);
    if (!Accepted)
    {
        NativeUiRejection Rejection;
        if (TryParseNativeUiRejection(Fragment, Rejection))
        {
            return Failure(Rejection.Code, Rejection.Expected, Rejection.Retryable);
        }
        return Failure("UI_TARGET_NOT_INTERACTIVE", "The host has no focused element", false);
    }

    if (TargetHost != nullptr)
    {
        bool FocusWasNull = false;
        std::string FocusAfter;
        if (TryExtractJsonStringField(Fragment, "focusAfter", FocusAfter, FocusWasNull))
        {
            TargetHost->LastFocusedElementId = FocusWasNull ? std::string{} : std::move(FocusAfter);
        }
    }

    if (Event <= 1 && TargetHost != nullptr)
    {
        const bool ViewportFocused = (Handled == 0 && IsViewportElementId(TargetHost->LastFocusedElementId)) ||
            (TargetHostId == "main" && S.GameplayCapture.IsActive());
        S.EmitInputEvent(
            TargetHostId.c_str(),
            Event,
            Key,
            0,
            0,
            0.0f,
            0.0f,
            0u,
            Modifiers,
            Handled != 0,
            ViewportFocused);
    }

    if (!Render(true))
    {
        return Failure("UI_RENDER_UNAVAILABLE", "The input was accepted but no frame was presented", true);
    }
    S.PinCurrentFrame();

    const bool HasDiag = Fragment.find("\"diagnostics\"") != std::string::npos;
    return "{\"accepted\":true,\"beforeStateRevision\":" + std::to_string(BeforeRevision) +
        ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
        ",\"frameId\":" + std::to_string(S.FrameId) +
        (Fragment.empty() ? std::string(",\"targetElementId\":null,\"eventPath\":[],\"focusBefore\":null,\"focusAfter\":null") : "," + Fragment) +
        (HasDiag ? std::string{} : std::string(",\"diagnostics\":[]")) + "}";
}

uint32_t NativeWindowShell::ReadFrame(
    uint64_t TargetFrameId,
    std::string_view HostId,
    unsigned char* Pixels,
    uint32_t Capacity,
    uint32_t& Width,
    uint32_t& Height) const
{
    Width = 0;
    Height = 0;
    const Impl::FrameHost* Frame = State->FindFrame(TargetFrameId, HostId);
    if (!Frame || Frame->Pixels.size() > UINT32_MAX)
    {
        return 0;
    }
    Width = Frame->Width;
    Height = Frame->Height;
    const uint32_t Required = static_cast<uint32_t>(Frame->Pixels.size());
    if (Pixels != nullptr && Capacity >= Required)
    {
        std::memcpy(Pixels, Frame->Pixels.data(), Required);
    }
    return Required;
}

uint64_t NativeWindowShell::CurrentFrameId() const { return State->FrameId; }

uint64_t NativeWindowShell::CurrentStateRevision() const { return State->StateRevision; }

void NativeWindowShell::SyncMinimumFrameId(uint64_t TargetFrameId)
{
    if (TargetFrameId > State->FrameId)
    {
        State->FrameId = TargetFrameId;
    }
}

void NativeWindowShell::SetActionHandler(std::function<void(const char*, const char*)> Handler)
{
    State->ActionHandler = std::move(Handler);
}

void NativeWindowShell::SetInputEventHandler(
    std::function<void(const char*, uint32_t, uint32_t, int32_t, int32_t,
                       float, float, uint32_t, uint32_t, bool, bool)> Handler)
{
    State->InputEventHandler = std::move(Handler);
}

void NativeWindowShell::SetCanvasPointerCallback(CanvasPointerCallback Handler)
{
    State->CanvasPointer = std::move(Handler);
}

void NativeWindowShell::SetCanvasKeyCallback(CanvasKeyCallback Handler)
{
    State->CanvasKey = std::move(Handler);
}
