#include <windows.h>
#include <windowsx.h>
#include <shobjidl.h>
#include <chrono>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>
#include "ManagedHost.h"
#include "Audio/AudioOutput.h"
#include "Platform/Windows/SharpEngineBranding.h"
#include "Logging/EngineLog.h"
#include "RenderCore/Public/RenderCore.h"
#include "RenderCore/Public/PreviewRenderer.h"
#include "RenderCore/Public/RenderOptions.h"
#include "RenderCore/Private/RenderBackend.h"
#include "UI/GameUiShell.h"
#include "UI/NativeUiCanvas.h"
#include "UI/UiFontAtlas.h"
#include "Platform/Windows/Input/XInputGamepad.h"
#include "Platform/Windows/Window/BorderlessFullscreen.h"
#include "Platform/Windows/Window/GameplayInputCapture.h"

namespace
{
    ManagedHost* Managed{};
    GameUiShell* Ui{};
    AudioOutput* GAudio{};
    uint8_t __cdecl AudioGetStatus(uint32_t* OutSampleRate, uint32_t* OutQueuedFrames)
    {
        if (!GAudio)
        {
            if (OutSampleRate)
            {
                *OutSampleRate = 48000;
            }
            if (OutQueuedFrames)
            {
                *OutQueuedFrames = 0;
            }
            return 0;
        }
        return GAudio->GetStatus(OutSampleRate, OutQueuedFrames) ? 1 : 0;
    }
    uint8_t __cdecl AudioSubmitSamples(const float* InterleavedStereo, uint32_t FrameCount)
    {
        if (!GAudio)
        {
            return 0;
        }
        return GAudio->SubmitSamples(InterleavedStereo, FrameCount) ? 1 : 0;
    }
    void __cdecl AudioClear()
    {
        if (GAudio)
        {
            GAudio->Clear();
        }
    }
    std::filesystem::path GEngineRoot;
    std::filesystem::path GProjectRoot;
    HWND Window{};
    uint32_t RenderWidth = 1280;
    uint32_t RenderHeight = 720;
    POINT LastPointer{};
    bool PointerKnown{};
    SharpEngine::Windows::GameplayInputCapture GameplayCapture;
    SharpEngine::Windows::XInputGamepad GGamepad;
    SharpEngine::Windows::BorderlessFullscreenController GFullscreen;
    SharpEngine::Windows::CursorMode RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
    uint8_t __cdecl SetGameplayCapture(uint8_t Enabled)
    {
        RequestedCursorMode = Enabled != 0
            ? SharpEngine::Windows::CursorMode::Locked
            : SharpEngine::Windows::CursorMode::Normal;
        return Window ? 1 : 0;
    }
    uint8_t __cdecl GetGameplayCapture() { return GameplayCapture.IsActive() ? 1 : 0; }
    uint8_t __cdecl GetGamepadState(uint32_t UserIndex, NativeGamepadState* OutState)
    {
        if (OutState == nullptr)
        {
            return 0;
        }
        return GGamepad.GetState(UserIndex, *OutState) ? 1 : 0;
    }
    uint8_t __cdecl SetGamepadVibration(uint32_t UserIndex, float LeftMotor, float RightMotor)
    {
        return GGamepad.SetVibration(UserIndex, LeftMotor, RightMotor) ? 1 : 0;
    }
    uint8_t __cdecl SetCursorMode(uint32_t Mode)
    {
        if (Mode > 2u || Window == nullptr)
        {
            return 0;
        }
        const auto TargetMode = static_cast<SharpEngine::Windows::CursorMode>(Mode);
        RequestedCursorMode = TargetMode;
        const auto CurrentMode = GameplayCapture.GetCursorMode();
        if (CurrentMode != SharpEngine::Windows::CursorMode::Locked &&
            TargetMode != SharpEngine::Windows::CursorMode::Locked)
        {
            RECT Bounds{};
            GetClientRect(Window, &Bounds);
            MapWindowPoints(Window, nullptr, reinterpret_cast<POINT*>(&Bounds), 2);
            return GameplayCapture.SetCursorMode(Window, Bounds, TargetMode) ? 1 : 0;
        }
        return 1;
    }
    uint32_t __cdecl GetCursorMode()
    {
        return static_cast<uint32_t>(GameplayCapture.GetCursorMode());
    }
    uint8_t __cdecl SetWindowMode(uint32_t Mode)
    {
        if (Mode > 1u || Window == nullptr)
        {
            return 0;
        }
        return GFullscreen.SetMode(Window, static_cast<SharpEngine::Windows::WindowMode>(Mode)) ? 1 : 0;
    }
    uint32_t __cdecl GetWindowMode()
    {
        return static_cast<uint32_t>(GFullscreen.GetMode());
    }
    std::vector<UiSceneVertex> Triangles, Lines;
    GpuSceneFrameStorage GpuScene;
    uint8_t __cdecl Viewport(float* x, float* y, float* w, float* h)
    {
        uint32_t width = RenderWidth;
        uint32_t height = RenderHeight;
        if (Window)
        {
            RECT r{};
            if (GetClientRect(Window, &r) && r.right > 0 && r.bottom > 0)
            {
                width = static_cast<uint32_t>(r.right);
                height = static_cast<uint32_t>(r.bottom);
            }
        }
        *x = 0;
        *y = 0;
        *w = static_cast<float>(width);
        *h = static_cast<float>(height);
        return width > 0 && height > 0;
    }
    void __cdecl Submit(const float* t, uint32_t nt, const float* l, uint32_t nl)
    {
        Triangles.clear();
        Lines.clear();
        if (nt)
        {
            auto* p = reinterpret_cast<const UiSceneVertex*>(t);
            Triangles.assign(p, p + nt);
        }
        if (nl)
        {
            auto* p = reinterpret_cast<const UiSceneVertex*>(l);
            Lines.assign(p, p + nl);
        }
    }
    uint8_t __cdecl EnsureGpuMesh(const GpuMeshUpload* upload)
    {
        return RC_EnsureGpuMesh(upload) ? 1 : 0;
    }
    uint8_t __cdecl EnsureGpuTexture(const GpuTextureUpload* upload)
    {
        return RC_EnsureGpuTexture(upload) ? 1 : 0;
    }
    uint8_t __cdecl SubmitGpuScene(const GpuSceneFrame* frame)
    {
        return GpuScene.Assign(frame) ? 1 : 0;
    }
    uint8_t __cdecl GetRenderStats(RenderStats* stats)
    {
        if (!stats)
        {
            return 0;
        }
        RC_GetStats(stats);
        return 1;
    }
    uint32_t CopyUtf8Result(const std::string& value, char* result, uint32_t capacity)
    {
        if (value.size() >= UINT32_MAX)
        {
            return 0;
        }
        const auto required = static_cast<uint32_t>(value.size() + 1);
        if (result && capacity >= required)
        {
            memcpy(result, value.c_str(), required);
        }
        return required;
    }
    uint32_t __cdecl GetUiSnapshot(uint64_t layoutRevision, uint64_t documentRevision, char* result, uint32_t capacity)
    {
        return Ui ? CopyUtf8Result(Ui->DescribeUi(layoutRevision, documentRevision), result, capacity) : 0;
    }
    uint8_t __cdecl SetUiDocument(const char* rml, const char* sourcePath)
    {
        (void)rml;
        (void)sourcePath;
        return 0;
    }
    uint8_t __cdecl ClearUiDocument()
    {
        return Ui && Ui->ClearCanvas() ? 1 : 0;
    }
    uint8_t __cdecl QueryUiGlyphs(uint32_t fontRole, float pixelSize,
                                  const uint32_t* codepoints, uint32_t count,
                                  NativeUiGlyphMetric* outMetrics,
                                  float* outLineHeight, float* outAscender)
    {
        return UiFontAtlas::Shared().QueryGlyphs(fontRole, pixelSize, codepoints, count,
            outMetrics, outLineHeight, outAscender) ? 1 : 0;
    }
    int32_t __cdecl RegisterUiTexture(const char* uriOrPathUtf8, int32_t* outWidth, int32_t* outHeight)
    {
        if (!uriOrPathUtf8)
        {
            return 0;
        }
        return NativeUiTextureRegistry::Shared().RegisterFromPathOrUri(
            uriOrPathUtf8, GEngineRoot, GProjectRoot, outWidth, outHeight);
    }
    uint8_t __cdecl SubmitUiCanvas(const char* hostIdUtf8, const char* slotIdUtf8,
                                   const NativeUiCanvasBatch* batch)
    {
        (void)slotIdUtf8;
        if (!Ui || !hostIdUtf8 || std::string_view(hostIdUtf8) != "game")
        {
            return 0;
        }
        return Ui->SetCanvasBatch(batch) ? 1 : 0;
    }
    void __cdecl PublishUiSnapshot(const char* hostIdUtf8, const char* slotIdUtf8,
                                   const char* elementsJsonUtf8)
    {
        (void)slotIdUtf8;
        if (Ui && hostIdUtf8 && std::string_view(hostIdUtf8) == "game" && elementsJsonUtf8)
        {
            Ui->PublishSnapshot(elementsJsonUtf8);
        }
    }
    uint32_t __cdecl UiPointer(const char* hostId, uint32_t event, int32_t x, int32_t y, uint32_t button, uint32_t buttons,
                               uint32_t modifiers, uint32_t pointerId, uint64_t expectedFrameId, float wheelX, float wheelY,
                               const char* expectedElementId, char* result, uint32_t capacity)
    {
        if (!Ui || !hostId)
        {
            return 0;
        }
        return CopyUtf8Result(Ui->PointerInput(hostId, event, x, y, button, buttons, modifiers, pointerId, expectedFrameId,
                                               wheelX, wheelY, expectedElementId ? expectedElementId : ""),
                              result, capacity);
    }
    uint32_t __cdecl UiKey(const char* hostId, uint32_t event, uint32_t key, uint32_t modifiers, const char* text,
                           uint64_t expectedFrameId, char* result, uint32_t capacity)
    {
        if (!Ui || !hostId)
        {
            return 0;
        }
        return CopyUtf8Result(Ui->KeyInput(hostId, event, key, modifiers, text ? text : "", expectedFrameId), result, capacity);
    }
    uint32_t __cdecl ReadUiFrame(uint64_t frameId, const char* hostId, uint8_t* pixels, uint32_t capacity, uint32_t* width,
                                 uint32_t* height)
    {
        if (!Ui || !hostId || !width || !height)
        {
            return 0;
        }
        return Ui->ReadFrame(frameId, hostId, pixels, capacity, *width, *height);
    }
    bool RenderGameFrame()
    {
        uint32_t width = RenderWidth;
        uint32_t height = RenderHeight;
        if (Window)
        {
            RECT bounds{};
            if (IsIconic(Window) || !GetClientRect(Window, &bounds) || bounds.right <= 0 || bounds.bottom <= 0)
            {
                return false;
            }
            width = static_cast<uint32_t>(bounds.right);
            height = static_cast<uint32_t>(bounds.bottom);
        }
        if (Window)
        {
            RECT Bounds{};
            GetClientRect(Window, &Bounds);
            MapWindowPoints(Window, nullptr, reinterpret_cast<POINT*>(&Bounds), 2);
            const auto CurrentMode = GameplayCapture.GetCursorMode();
            if (RequestedCursorMode == SharpEngine::Windows::CursorMode::Locked &&
                !GameplayCapture.IsActive())
            {
                if (!GameplayCapture.SetCursorMode(Window, Bounds, SharpEngine::Windows::CursorMode::Locked))
                {
                    RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
                }
            }
            else if (RequestedCursorMode == SharpEngine::Windows::CursorMode::Hidden &&
                CurrentMode != SharpEngine::Windows::CursorMode::Hidden)
            {
                const bool WasLocked = GameplayCapture.IsActive();
                GameplayCapture.SetCursorMode(Window, Bounds, SharpEngine::Windows::CursorMode::Hidden);
                if (WasLocked && Managed)
                {
                    Managed->InputEvent("game", 8, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                }
            }
            else if (RequestedCursorMode == SharpEngine::Windows::CursorMode::Normal &&
                CurrentMode != SharpEngine::Windows::CursorMode::Normal)
            {
                const bool WasLocked = GameplayCapture.IsActive();
                GameplayCapture.Release();
                if (WasLocked && Managed)
                {
                    Managed->InputEvent("game", 8, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                }
            }
            GameplayCapture.UpdateBounds(Bounds);
        }
        if (Ui)
        {
            Ui->Update(width, height);
        }
        RC_Resize(width, height);
        RC_BeginFrame();
        const bool gpuSceneSubmitted = RC_SubmitGpuScene(GpuScene.Get());
        const RenderFrame frame
        {
            0, 0, static_cast<float>(width), static_cast<float>(height), static_cast<float>(height),
            {
                gpuSceneSubmitted ? nullptr : Triangles.data(),
                gpuSceneSubmitted ? 0 : static_cast<uint32_t>(Triangles.size())
            },
            {
                Lines.data(), static_cast<uint32_t>(Lines.size())
            }
        };
        RC_SubmitFrame(&frame);
        if (Ui)
        {
            Ui->Render();
        }
        RC_EndFrame();
        if (Ui)
        {
            Ui->CommitPresentation();
        }
        return !Window || GetActiveRenderBackend()->WasPresented();
    }
    LRESULT CALLBACK Procedure(HWND window, UINT message, WPARAM wp, LPARAM lp)
    {
        LRESULT FullscreenResult = 0;
        if (GFullscreen.HandleMessage(window, message, wp, lp, FullscreenResult))
        {
            return FullscreenResult;
        }
        if (message == WM_SETCURSOR && GameplayCapture.HandleSetCursor(window, lp))
        {
            return TRUE;
        }
        const bool uiHandled = Ui && Ui->HandleMessage(message, wp, lp, GameplayCapture.IsActive());
        if (message == WM_CLOSE)
        {
            PostQuitMessage(0);
            return 0;
        }
        if (message == WM_ERASEBKGND)
        {
            return 1;
        }
        if (message == WM_ACTIVATE && LOWORD(wp) == WA_INACTIVE)
        {
            const bool WasLocked = GameplayCapture.IsActive();
            if (GameplayCapture.HandleFocusLoss(window))
            {
                RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
                PointerKnown = false;
                if (WasLocked && Managed)
                {
                    Managed->InputEvent("game", 8, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                }
            }
        }
        if (Managed)
        {
            uint32_t modifiers = (GetKeyState(VK_SHIFT) < 0 ? 2u : 0u) | (GetKeyState(VK_CONTROL) < 0 ? 1u : 0u) |
                                 (GetKeyState(VK_MENU) < 0 ? 4u : 0u);
            if (Ui)
            {
                modifiers = Ui->InputModifiers(modifiers);
            }
            uint32_t kind = 99, code = 0;
            float dx = 0, dy = 0;
            int x = GET_X_LPARAM(lp), y = GET_Y_LPARAM(lp);
            if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
            {
                kind = 0;
                code = static_cast<uint32_t>(wp);
            }
            if (message == WM_KEYUP || message == WM_SYSKEYUP)
            {
                kind = 1;
                code = static_cast<uint32_t>(wp);
            }
            if (message == WM_LBUTTONDOWN || message == WM_RBUTTONDOWN || message == WM_MBUTTONDOWN)
            {
                kind = 3;
                code = message == WM_LBUTTONDOWN ? 0 : message == WM_RBUTTONDOWN ? 1 : 2;
                if (window)
                {
                    SetCapture(window);
                }
            }
            if (message == WM_LBUTTONUP || message == WM_RBUTTONUP || message == WM_MBUTTONUP)
            {
                kind = 4;
                code = message == WM_LBUTTONUP ? 0 : message == WM_RBUTTONUP ? 1 : 2;
                if (window && !GameplayCapture.IsActive())
                {
                    ReleaseCapture();
                }
            }
            if (message == WM_XBUTTONDOWN || message == WM_XBUTTONUP)
            {
                kind = message == WM_XBUTTONDOWN ? 3 : 4;
                code = GET_XBUTTON_WPARAM(wp) == XBUTTON1 ? 3 : 4;
                if (kind == 3)
                {
                    SetCapture(window);
                }
                else
                {
                    if (!GameplayCapture.IsActive())
                    {
                        ReleaseCapture();
                    }
                }
            }
            if (message == WM_INPUT)
            {
                if (GameplayCapture.ReadMouseDelta(lp, dx, dy))
                {
                    kind = 2;
                }
            }
            if (message == WM_MOUSEMOVE && !GameplayCapture.IsActive())
            {
                kind = 2;
                if (PointerKnown)
                {
                    dx = static_cast<float>(x - LastPointer.x);
                    dy = static_cast<float>(y - LastPointer.y);
                }
                LastPointer.x = x;
                LastPointer.y = y;
                PointerKnown = true;
            }
            if (message == WM_MOUSEWHEEL || message == WM_MOUSEHWHEEL)
            {
                kind = 5;
                POINT point
                {
                    x, y
                };
                ScreenToClient(window, &point);
                x = point.x;
                y = point.y;
                const float wheel = static_cast<float>(GET_WHEEL_DELTA_WPARAM(wp)) / WHEEL_DELTA;
                if (message == WM_MOUSEWHEEL)
                {
                    dy = wheel;
                }
                else
                {
                    dx = wheel;
                }
            }
            if (message == WM_KILLFOCUS)
            {
                kind = 6;
                RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
                GameplayCapture.HandleFocusLoss(window);
                PointerKnown = false;
            }
            if (message == WM_CAPTURECHANGED)
            {
                kind = 7;
                if (GameplayCapture.IsActive() && reinterpret_cast<HWND>(lp) != window)
                {
                    RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
                    GameplayCapture.Release();
                    kind = 8;
                }
            }
            if (kind != 99)
            {
                Managed->InputEvent("game", kind, code, x, y, dx, dy, 0, modifiers, uiHandled ? 1 : 0,
                                    GameplayCapture.IsActive() || (Ui && Ui->IsFocused()) ? 1 : 0);
            }
        }
        if (uiHandled)
        {
            return 0;
        }
        return window ? DefWindowProcW(window, message, wp, lp) : 0;
    }
} // namespace

int wmain(int argc, wchar_t** argv)
{
    std::filesystem::path project, screenshot;
    uint32_t limit = 0;
    bool hidden = false;
    RenderOptions renderOptions;
    std::string renderError;
    bool mcpStdio = false;
    bool renderOffscreen = false;
    bool nullRhi = false;
    bool NoAudio = false;
    for (int i = 1; i < argc; ++i)
    {
        const std::wstring arg = argv[i];
        if (renderOptions.Parse(i, argc, argv, renderError))
        {
            continue;
        }
        if (arg == L"--project" && i + 1 < argc)
        {
            project = argv[++i];
        }
        else if (arg == L"--frames" && i + 1 < argc)
        {
            limit = std::stoul(argv[++i]);
        }
        else if (arg == L"--smoke-test")
        {
            limit = 30;
        }
        else if (arg == L"--screenshot" && i + 1 < argc)
        {
            screenshot = argv[++i];
        }
        else if (arg == L"--hidden")
        {
            hidden = true;
        }
        else if (arg == L"--mcp-stdio")
        {
            mcpStdio = true;
        }
        else if (arg == L"--render-offscreen" || arg == L"-RenderOffscreen")
        {
            renderOffscreen = true;
        }
        else if (arg == L"--null-rhi" || arg == L"-NullRHI")
        {
            nullRhi = true;
        }
        else if (arg == L"--no-audio")
        {
            NoAudio = true;
        }
    }
    if (!renderError.empty())
    {
        EngineLog::Error("Game", renderError);
        return 2;
    }
    if (renderOptions.BackendExplicit && (renderOffscreen || nullRhi))
    {
        EngineLog::Error("Game", "RENDER_BACKEND_CONFLICT: graphics and headless modes cannot be combined");
        return 2;
    }
    if (mcpStdio)
    {
        std::wstring executable(32768, L'\0');
        executable.resize(GetModuleFileNameW(nullptr, executable.data(), static_cast<DWORD>(executable.size())));
        const auto directory = std::filesystem::path(executable).parent_path();
        ManagedHost bridge;
        if (!bridge.Initialize((directory / L"SharpEngine.Host.runtimeconfig.json").wstring(),
                               (directory / L"SharpEngine.Host.dll").wstring()))
        {
            return 4;
        }
        return bridge.RunMcp();
    }
    if (project.empty())
    {
        EngineLog::Error("Game", "GAME_PROJECT_REQUIRED: use --project <file.sharpproject>");
        return 2;
    }
    if (renderOffscreen && nullRhi)
    {
        EngineLog::Error("Game", "RENDER_BACKEND_CONFLICT: RenderOffscreen and NullRHI cannot be selected together");
        return 2;
    }
    std::wstring exe(32768, L'\0');
    exe.resize(GetModuleFileNameW(nullptr, exe.data(), static_cast<DWORD>(exe.size())));
    const auto directory = std::filesystem::path(exe).parent_path();
    auto root = directory;
    while (!root.empty() && !std::filesystem::exists(root / L"engine.json"))
    {
        auto parent = root.parent_path();
        if (parent == root)
        {
            break;
        }
        root = parent;
    }
    SetEnvironmentVariableW(L"SHARPENGINE_ROOT", root.c_str());
    ManagedProjectSelection selection;
    if (!ResolveManagedProject(project, selection))
    {
        return 2;
    }
    SetEnvironmentVariableW(L"SHARPENGINE_PROJECT_MANIFEST", selection.ProjectManifest.c_str());
    SetEnvironmentVariableW(L"SHARPENGINE_ROOT", selection.EngineRoot.c_str());
    GEngineRoot = selection.EngineRoot;
    GProjectRoot = selection.ProjectRoot;
    EngineLog::Configure(selection.ProjectRoot, "Game");
    const bool headless = renderOffscreen || nullRhi;
    if (headless && limit == 0)
    {
        limit = 1;
    }
    if (renderOffscreen && screenshot.empty())
    {
        screenshot = selection.ProjectRoot / L"Saved/Validation/RenderOffscreen/frame.bmp";
    }

    RenderBackendType backendType = renderOptions.Backend;
    if (renderOffscreen)
    {
        backendType = RenderBackendType::Offscreen;
    }
    if (nullRhi)
    {
        backendType = RenderBackendType::NullRHI;
    }

    if (!headless)
    {
        SetCurrentProcessExplicitAppUserModelID(L"SharpEngine.Game");
        WNDCLASSW wc{};
        wc.lpfnWndProc = Procedure;
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.lpszClassName = L"SharpEngineGameWindow";
        wc.style = CS_OWNDC;
        wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
        wc.hIcon = SharpEngine::Windows::LoadBrandIcon(wc.hInstance, GetSystemMetrics(SM_CXICON), GetSystemMetrics(SM_CYICON));
        RegisterClassW(&wc);
        RECT windowRect{ 0, 0, static_cast<LONG>(RenderWidth), static_cast<LONG>(RenderHeight) };
        AdjustWindowRect(&windowRect, WS_OVERLAPPEDWINDOW, FALSE);
        Window =
            CreateWindowW(wc.lpszClassName, L"SharpEngine Game", WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT,
                          windowRect.right - windowRect.left, windowRect.bottom - windowRect.top, nullptr, nullptr, wc.hInstance, nullptr);
        if (!Window)
        {
            return 3;
        }
        SharpEngine::Windows::ApplyBrandIcon(Window, wc.hInstance);
    }
    const RenderInitDesc renderDesc
    {
        Window, RenderWidth, RenderHeight, renderOptions.EnableValidation,
        backendType,
        renderOptions.EnableVSync,
        renderOptions.VSyncExplicit
    };
    if (!RC_Initialize(&renderDesc))
    {
        if (Window)
        {
            DestroyWindow(Window);
        }
        return 3;
    }
    GameUiShell ui;
    if (!nullRhi && !ui.Initialize(Window, selection.EngineRoot, GetActiveRenderBackend()->GetNativeUiRenderer(),
        RenderWidth, RenderHeight))
    {
        ui.Shutdown();
        RC_Shutdown();
        if (Window)
        {
            DestroyWindow(Window);
        }
        return 3;
    }
    Ui = nullRhi ? nullptr : &ui;
    AudioOutput Audio;
    const bool AudioSilentMode = headless || hidden || limit > 0 || NoAudio;
    Audio.Initialize(AudioSilentMode);
    GAudio = &Audio;
    ManagedHost managed;
    ManagedHostApi api{};
    api.GetViewportRect = Viewport;
    api.SubmitViewportFrame = Submit;
    api.EnsureGpuMesh = EnsureGpuMesh;
    api.SubmitGpuScene = SubmitGpuScene;
    api.GetRenderStats = GetRenderStats;
    api.SetGameplayInputCapture = SetGameplayCapture;
    api.GetGameplayInputCapture = GetGameplayCapture;
    api.GetUiSnapshot = Ui ? GetUiSnapshot : nullptr;
    api.UiPointer = Ui ? UiPointer : nullptr;
    api.UiKey = Ui ? UiKey : nullptr;
    api.ReadUiFrame = Ui ? ReadUiFrame : nullptr;
    api.SetUiDocument = Ui ? SetUiDocument : nullptr;
    api.ClearUiDocument = Ui ? ClearUiDocument : nullptr;
    api.QueryUiGlyphs = Ui ? QueryUiGlyphs : nullptr;
    api.RegisterUiTexture = Ui ? RegisterUiTexture : nullptr;
    api.SubmitUiCanvas = Ui ? SubmitUiCanvas : nullptr;
    api.PublishUiSnapshot = Ui ? PublishUiSnapshot : nullptr;
    api.EnsureGpuTexture = EnsureGpuTexture;
    api.EnsureHostGpuTexture = nullptr;
    api.AudioGetStatus = AudioGetStatus;
    api.AudioSubmitSamples = AudioSubmitSamples;
    api.AudioClear = AudioClear;
    api.GetGamepadState = GetGamepadState;
    api.SetGamepadVibration = SetGamepadVibration;
    api.SetCursorMode = SetCursorMode;
    api.GetCursorMode = GetCursorMode;
    api.SetWindowMode = SetWindowMode;
    api.GetWindowMode = GetWindowMode;
    if (Ui)
    {
        Ui->SetPresentHandler(RenderGameFrame);
        Ui->SetInputHandler([](UINT Message, WPARAM WParam, LPARAM LParam)
        {
            Procedure(Window, Message, WParam, LParam);
        });
        Ui->SetActionHandler([](const char* hostId, const char* action)
        {
            (void)hostId;
            if (Managed && action)
            {
                Managed->InvokeUiAction(action);
            }
        });
        Ui->SetPointerCallback([](
            const char* hostId, const char* slotId, uint32_t eventKind,
            int32_t x, int32_t y, uint32_t button, uint32_t buttons, uint32_t modifiers,
            float wheelX, float wheelY, const char* expectedElementId,
            uint8_t* outAccepted, uint8_t* outHandled,
            char* resultFragment, uint32_t fragmentCapacity) -> uint32_t
        {
            if (!Managed)
            {
                return 0;
            }
            return Managed->UiCanvasPointer(
                hostId, slotId, eventKind, x, y, button, buttons, modifiers,
                wheelX, wheelY, expectedElementId, outAccepted, outHandled,
                resultFragment, fragmentCapacity);
        });
        Ui->SetKeyCallback([](
            const char* hostId, const char* slotId, uint32_t eventKind,
            uint32_t keyCode, uint32_t modifiers, const char* textUtf8,
            uint8_t* outAccepted, uint8_t* outHandled,
            char* resultFragment, uint32_t fragmentCapacity) -> uint32_t
        {
            if (!Managed)
            {
                return 0;
            }
            return Managed->UiCanvasKey(
                hostId, slotId, eventKind, keyCode, modifiers, textUtf8,
                outAccepted, outHandled, resultFragment, fragmentCapacity);
        });
    }
    if (!managed.Initialize((directory / L"SharpEngine.Host.runtimeconfig.json").wstring(),
                            (directory / L"SharpEngine.Host.dll").wstring()) ||
        !managed.Start(Window, RenderWidth, RenderHeight, &api))
    {
        managed.Shutdown();
        GGamepad.Shutdown();
        GAudio = nullptr;
        Audio.Shutdown();
        Ui = nullptr;
        ui.Shutdown();
        RC_Shutdown();
        if (Window)
        {
            DestroyWindow(Window);
        }
        return 4;
    }
    Managed = &managed;
    if (Window && !hidden)
    {
        ShowWindow(Window, SW_SHOW);
        RequestedCursorMode = !renderOffscreen
            ? SharpEngine::Windows::CursorMode::Locked
            : SharpEngine::Windows::CursorMode::Normal;
    }
    auto last = std::chrono::steady_clock::now();
    uint32_t frames = 0;
    bool running = true;
    while (running)
    {
        if (Window)
        {
            MSG message{};
            while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
            {
                if (message.message == WM_QUIT)
                {
                    running = false;
                    break;
                }
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
        }
        if (!running)
        {
            break;
        }
        auto now = std::chrono::steady_clock::now();
        float delta = std::chrono::duration<float>(now - last).count();
        last = now;
        managed.Update(limit ? 1.0f / 60.0f : (delta > 0.1f ? 0.1f : delta));
        const bool captureFrame = limit && frames + 1 >= limit &&
            !screenshot.empty();
        if (captureFrame)
        {
            GetActiveRenderBackend()->RequestReadback();
        }
        if (!RenderGameFrame())
        {
            Sleep(10);
            continue;
        }
        if (captureFrame)
        {
            RC_RequestScreenshot(screenshot.c_str());
        }
        ++frames;
        if (limit && frames >= limit)
        {
            break;
        }
        if (headless || hidden)
        {
            Sleep(1);
        }
    }
    RenderStats stats{};
    RC_GetStats(&stats);
    EngineLog::Info("Game", "Render backend completed frames=" + std::to_string(stats.FramesBegun) + " submitted=" +
                                std::to_string(stats.FramesSubmitted) + " triangles=" + std::to_string(stats.TriangleVertices) +
                                " lines=" + std::to_string(stats.LineVertices) +
                                " framebuffer=" + std::to_string(stats.HasFramebuffer));
    RequestedCursorMode = SharpEngine::Windows::CursorMode::Normal;
    GameplayCapture.Release();
    Managed = nullptr;
    managed.Shutdown();
    GGamepad.Shutdown();
    GAudio = nullptr;
    Audio.Shutdown();
    Ui = nullptr;
    ui.Shutdown();
    NativeUiTextureRegistry::Shared().Clear();
    UiFontAtlas::Shared().Shutdown();
    RC_Shutdown();
    if (Window)
    {
        DestroyWindow(Window);
    }
    return 0;
}
