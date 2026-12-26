#include <windows.h>
#include <chrono>
#include <cstring>
#include <filesystem>
#include <iostream>
#include <memory>
#include <shobjidl.h>
#include <string>
#include <string_view>
#include <thread>
#include "Platform/Platform.h"
#include "Platform/Windows/Input/XInputGamepad.h"
#include "Platform/Windows/StartupSplash.h"
#include "ManagedHost.h"
#include "Audio/AudioOutput.h"
#include "Logging/EngineLog.h"
#include "UI/RmlUiShell.h"
#include "UI/NativeWindowShell.h"
#include "UI/NativeUiCanvas.h"
#include "UI/UiFontAtlas.h"
#include "RenderCore/Public/RenderOptions.h"

namespace
{
    [[maybe_unused]] RmlUiShell* GUi{};
    NativeWindowShell* GNativeShell{};
    ManagedHost* GManaged{};
    StartupSplash* GSplash{};
    AudioOutput* GAudio{};
    SharpEngine::Windows::XInputGamepad GGamepad;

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
        return GNativeShell && GNativeShell->SetCursorMode(Mode) ? 1 : 0;
    }
    uint32_t __cdecl GetCursorMode()
    {
        return GNativeShell ? GNativeShell->GetCursorMode() : 0u;
    }
    uint8_t __cdecl SetWindowMode(uint32_t Mode)
    {
        return GNativeShell && GNativeShell->SetWindowMode(Mode) ? 1 : 0;
    }
    uint32_t __cdecl GetWindowMode()
    {
        return GNativeShell ? GNativeShell->GetWindowMode() : 0u;
    }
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
    void __cdecl ReportStartupProgress(int32_t Percent, const char* Module, const char* Detail)
    {
        if (GSplash)
        {
            GSplash->Report(Percent, Module, Detail);
        }
    }
    void __cdecl SetWindowTitleUtf8(void* window, const char* text)
    {
        if (!window || !text) return;
        const int length = MultiByteToWideChar(CP_UTF8, 0, text, -1, nullptr, 0);
        std::wstring wide(length > 0 ? length : 1, L'\0');
        MultiByteToWideChar(CP_UTF8, 0, text, -1, wide.data(), length);
        SetWindowTextW(static_cast<HWND>(window), wide.c_str());
    }
    std::wstring Utf8ToWide(const char* text)
    {
        if (!text) return {};
        const int length=MultiByteToWideChar(CP_UTF8,0,text,-1,nullptr,0);
        if (length<=0) return {};
        std::wstring result(static_cast<size_t>(length),L'\0');
        MultiByteToWideChar(CP_UTF8,0,text,-1,result.data(),length);
        result.resize(static_cast<size_t>(length-1));
        return result;
    }
    std::string WideToUtf8(const wchar_t* text)
    {
        if (!text) return {};
        const int length=WideCharToMultiByte(CP_UTF8,0,text,-1,nullptr,0,nullptr,nullptr);
        if (length<=0) return {};
        std::string result(static_cast<size_t>(length),'\0');
        WideCharToMultiByte(CP_UTF8,0,text,-1,result.data(),length,nullptr,nullptr);
        result.resize(static_cast<size_t>(length-1));
        return result;
    }
    uint8_t __cdecl ChooseWorldSavePath(void* ownerWindow, const char* contentRoot,
                                        char* result, uint32_t capacity)
    {
        if (!ownerWindow || !contentRoot || !result || capacity==0) return 0;
        result[0]='\0';
        IFileSaveDialog* dialog=nullptr;
        if (FAILED(CoCreateInstance(CLSID_FileSaveDialog,nullptr,CLSCTX_INPROC_SERVER,
                                    IID_PPV_ARGS(&dialog)))) return 0;
        DWORD options{};
        dialog->GetOptions(&options);
        dialog->SetOptions(options|FOS_FORCEFILESYSTEM|FOS_PATHMUSTEXIST|
                           FOS_NOCHANGEDIR|FOS_OVERWRITEPROMPT);
        dialog->SetTitle(L"Save SharpEngine World");
        dialog->SetOkButtonLabel(L"Save World");
        dialog->SetDefaultExtension(L"sworld");
        dialog->SetFileName(L"Main.sworld");
        const COMDLG_FILTERSPEC filter{L"SharpEngine World",L"*.sworld"};
        dialog->SetFileTypes(1,&filter);
        IShellItem* folder=nullptr;
        const auto root=Utf8ToWide(contentRoot);
        if (!root.empty() && SUCCEEDED(SHCreateItemFromParsingName(root.c_str(),nullptr,
                                                IID_PPV_ARGS(&folder))))
        {
            dialog->SetFolder(folder);
            folder->Release();
        }
        uint8_t succeeded=0;
        if (SUCCEEDED(dialog->Show(static_cast<HWND>(ownerWindow))))
        {
            IShellItem* item=nullptr;
            if (SUCCEEDED(dialog->GetResult(&item)))
            {
                PWSTR path=nullptr;
                if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH,&path)))
                {
                    const auto utf8=WideToUtf8(path);
                    if (utf8.size()+1<=capacity)
                    {
                        memcpy(result,utf8.c_str(),utf8.size()+1);
                        succeeded=1;
                    }
                    CoTaskMemFree(path);
                }
                item->Release();
            }
        }
        dialog->Release();
        return succeeded;
    }
    void __cdecl SetUiText(const char*, const char*)
    {
    }
    void __cdecl SetUiMarkup(const char*, const char*)
    {
    }
    void __cdecl SetUiProperty(const char*, const char*, const char*)
    {
    }
    void* __cdecl CreateDockWindow(const char* HostId, const char* Title)
    {
        if (!HostId || !Title || !GNativeShell)
        {
            return nullptr;
        }
        return GNativeShell->CreateWindowHost("main", HostId, Title, false);
    }
    uint8_t __cdecl DestroyDockWindow(const char* HostId)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->DestroyWindowHost(HostId) ? 1 : 0;
    }
    void* __cdecl CreateEditorWindow(const char* HostId, const char* Title)
    {
        if (!HostId || !Title || !GNativeShell)
        {
            return nullptr;
        }
        return GNativeShell->CreateWindowHost(HostId, HostId, Title, true);
    }
    void* __cdecl CreateOwnedDockWindow(const char* RootId, const char* HostId,
                                        const char* Title)
    {
        if (!RootId || !HostId || !Title || !GNativeShell)
        {
            return nullptr;
        }
        return GNativeShell->CreateWindowHost(RootId, HostId, Title, false);
    }
    uint8_t __cdecl DestroyEditorWindow(const char* RootId)
    {
        if (!RootId || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->DestroyEditorWindow(RootId) ? 1 : 0;
    }
    uint8_t __cdecl SetHostMarkup(const char* HostId, const char* Id,
                                  const char* Markup)
    {
        return (HostId && Id && Markup) ? 1 : 0;
    }
    uint8_t __cdecl SetHostUiProperty(const char* HostId, const char* Id,
                                      const char* Name, const char* Value)
    {
        return (HostId && Id && Name && Value) ? 1 : 0;
    }
    uint8_t __cdecl GetViewportRect(float* X, float* Y, float* W, float* H)
    {
        if (!X || !Y || !W || !H || !GNativeShell)
        {
            return 0;
        }
        NativeUiRectF Rect{};
        if (!GNativeShell->GetHostElementRect("main", "scene", Rect))
        {
            return 0;
        }
        *X = Rect.X;
        *Y = Rect.Y;
        *W = Rect.Width;
        *H = Rect.Height;
        return 1;
    }
    uint8_t __cdecl SetHostUiDocument(const char* HostId, const char* AnchorId,
        const char* Rml, const char* SourcePath, float, float)
    {
        return (HostId && AnchorId && Rml && SourcePath) ? 1 : 0;
    }
    uint8_t __cdecl GetUiElementRect(const char* Id, float* X, float* Y,
                                     float* W, float* H)
    {
        if (!Id || !X || !Y || !W || !H || !GNativeShell)
        {
            return 0;
        }
        NativeUiRectF Rect{};
        if (!GNativeShell->GetHostElementRect("main", Id, Rect))
        {
            return 0;
        }
        *X = Rect.X;
        *Y = Rect.Y;
        *W = Rect.Width;
        *H = Rect.Height;
        return 1;
    }
    uint32_t __cdecl GetHostUiElementLayout(const char*, const char*, char*, uint32_t)
    {
        return 0;
    }
    uint8_t __cdecl GetHostUiElementRect(const char* HostId, const char* Id,
                                         float* X, float* Y, float* W, float* H)
    {
        if (!HostId || !Id || !X || !Y || !W || !H || !GNativeShell)
        {
            return 0;
        }
        NativeUiRectF Rect{};
        if (!GNativeShell->GetHostElementRect(HostId, Id, Rect))
        {
            return 0;
        }
        *X = Rect.X;
        *Y = Rect.Y;
        *W = Rect.Width;
        *H = Rect.Height;
        return 1;
    }
    void __cdecl SubmitViewportFrame(const float* Triangles, uint32_t TriangleVertices,
                                     const float* Lines, uint32_t LineVertices)
    {
        if (GNativeShell)
        {
            GNativeShell->SubmitScene(
                reinterpret_cast<const UiSceneVertex*>(Triangles),
                static_cast<int>(TriangleVertices),
                reinterpret_cast<const UiSceneVertex*>(Lines),
                static_cast<int>(LineVertices));
        }
    }
    void __cdecl SubmitTimelinePreviewFrame(const float* Triangles,
                                            uint32_t TriangleVertices,
                                            const float* Lines,
                                            uint32_t LineVertices)
    {
        if (GNativeShell)
        {
            GNativeShell->SubmitTimelineScene(
                reinterpret_cast<const UiSceneVertex*>(Triangles),
                static_cast<int>(TriangleVertices),
                reinterpret_cast<const UiSceneVertex*>(Lines),
                static_cast<int>(LineVertices));
        }
    }
    void __cdecl SubmitHostViewportFrame(const char* HostId, const char* Kind,
                                         const float* Triangles,
                                         uint32_t TriangleVertices,
                                         const float* Lines,
                                         uint32_t LineVertices)
    {
        if (!HostId || !Kind || !GNativeShell)
        {
            return;
        }
        GNativeShell->SubmitHostScene(
            HostId,
            Kind,
            reinterpret_cast<const UiSceneVertex*>(Triangles),
            static_cast<int>(TriangleVertices),
            reinterpret_cast<const UiSceneVertex*>(Lines),
            static_cast<int>(LineVertices));
    }
    uint8_t __cdecl EnsureGpuMesh(const GpuMeshUpload* Upload)
    {
        return GNativeShell && GNativeShell->EnsureGpuMesh(Upload) ? 1 : 0;
    }
    uint8_t __cdecl EnsureGpuTexture(const GpuTextureUpload* Upload)
    {
        return GNativeShell && GNativeShell->EnsureGpuTexture(Upload) ? 1 : 0;
    }
    uint8_t __cdecl SubmitGpuScene(const GpuSceneFrame* Frame)
    {
        return GNativeShell && GNativeShell->SubmitGpuScene(Frame) ? 1 : 0;
    }
    uint8_t __cdecl SupportsHostGpuScene(const char* HostId)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->SupportsHostGpuScene(HostId) ? 1 : 0;
    }
    uint8_t __cdecl EnsureHostGpuMesh(const char* HostId, const GpuMeshUpload* Upload)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->EnsureHostGpuMesh(HostId, Upload) ? 1 : 0;
    }
    uint8_t __cdecl EnsureHostGpuTexture(const char* HostId, const GpuTextureUpload* Upload)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->EnsureHostGpuTexture(HostId, Upload) ? 1 : 0;
    }
    uint8_t __cdecl SubmitHostGpuScene(const char* HostId, const char* Kind, const GpuSceneFrame* Frame)
    {
        if (!HostId || !Kind || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->SubmitHostGpuScene(HostId, Kind, Frame) ? 1 : 0;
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
        wchar_t RootBuf[32768]{};
        std::filesystem::path EngineRootPath;
        if (GetEnvironmentVariableW(L"SHARPENGINE_ROOT", RootBuf, 32768) > 0)
        {
            EngineRootPath = RootBuf;
        }
        std::filesystem::path ProjectRootPath;
        if (GetEnvironmentVariableW(L"SHARPENGINE_PROJECT_MANIFEST", RootBuf, 32768) > 0)
        {
            ProjectRootPath = std::filesystem::path(RootBuf).parent_path();
        }
        return NativeUiTextureRegistry::Shared().RegisterFromPathOrUri(
            uriOrPathUtf8, EngineRootPath, ProjectRootPath, outWidth, outHeight);
    }
    uint8_t __cdecl SubmitUiCanvas(const char* HostIdUtf8, const char* SlotIdUtf8,
                                   const NativeUiCanvasBatch* Batch)
    {
        if (!HostIdUtf8 || !SlotIdUtf8 || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->SetHostUiCanvas(HostIdUtf8, SlotIdUtf8, Batch) ? 1 : 0;
    }
    void __cdecl PublishUiSnapshot(const char* HostIdUtf8, const char* SlotIdUtf8,
                                   const char* ElementsJsonUtf8)
    {
        if (!HostIdUtf8 || !SlotIdUtf8 || !ElementsJsonUtf8 || !GNativeShell)
        {
            return;
        }
        GNativeShell->PublishHostUiSnapshot(HostIdUtf8, SlotIdUtf8, ElementsJsonUtf8);
    }
    uint8_t __cdecl SetWindowCaptionRegions(
        const char* HostIdUtf8,
        const NativeUiRectF* CaptionRect,
        const NativeUiRectF* ExclusionRects,
        uint32_t ExclusionCount)
    {
        if (!HostIdUtf8 || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->SetWindowCaptionRegions(
            HostIdUtf8, CaptionRect, ExclusionRects, ExclusionCount) ? 1 : 0;
    }
    uint8_t __cdecl InvokeWindowCommand(const char* HostIdUtf8, uint32_t Command)
    {
        if (!HostIdUtf8 || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->InvokeWindowCommand(HostIdUtf8, Command) ? 1 : 0;
    }
    uint8_t __cdecl GetWindowClientSize(
        const char* HostIdUtf8,
        float* OutWidth,
        float* OutHeight,
        uint8_t* OutMaximized)
    {
        if (!HostIdUtf8 || !OutWidth || !OutHeight || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->GetWindowClientSize(
            HostIdUtf8, *OutWidth, *OutHeight, OutMaximized) ? 1 : 0;
    }
    uint8_t __cdecl SetUiViewportSlots(
        const char* HostIdUtf8,
        const char* SlotIdUtf8,
        const char* SlotKindsUtf8)
    {
        if (!HostIdUtf8 || !SlotIdUtf8 || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->SetHostUiViewportSlots(HostIdUtf8, SlotIdUtf8, SlotKindsUtf8) ? 1 : 0;
    }
    uint8_t __cdecl GetRenderStats(RenderStats* Stats)
    {
        if (!Stats || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->GetRenderStats(*Stats) ? 1 : 0;
    }
    uint8_t __cdecl SetGameplayInputCapture(uint8_t Enabled)
    {
        return GNativeShell && GNativeShell->SetGameplayInputCapture(Enabled != 0) ? 1 : 0;
    }
    uint8_t __cdecl GetGameplayInputCapture()
    {
        return GNativeShell && GNativeShell->IsGameplayInputCaptured() ? 1 : 0;
    }
    void __cdecl ViewportInput(void* windowHandle, int32_t x, int32_t y,
                               uint32_t inputEvent, uint32_t buttons,
                               int32_t wheelDelta)
    {
        if (GManaged) GManaged->ViewportInput(windowHandle, x, y, inputEvent, buttons, wheelDelta);
    }
    uint32_t CopyUtf8Result(const std::string& value, char* result,
                            uint32_t capacity)
    {
        if (value.size() >= UINT32_MAX) return 0;
        const auto required=static_cast<uint32_t>(value.size()+1);
        if (result && capacity>=required)
            memcpy(result,value.c_str(),required);
        return required;
    }
    uint32_t __cdecl GetUiSnapshot(uint64_t LayoutRevision,
                                    uint64_t DocumentRevision,
                                    char* Result, uint32_t Capacity)
    {
        if (GNativeShell == nullptr)
        {
            return 0;
        }
        return CopyUtf8Result(
            GNativeShell->DescribeUi(LayoutRevision, DocumentRevision, Result == nullptr),
            Result,
            Capacity);
    }
    uint32_t __cdecl UiPointer(const char* HostId, uint32_t Event,
                               int32_t X, int32_t Y, uint32_t Button,
                               uint32_t Buttons, uint32_t Modifiers,
                               uint32_t PointerId, uint64_t ExpectedFrameId,
                               float WheelX, float WheelY,
                               const char* ExpectedElementId,
                               char* Result, uint32_t Capacity)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        const std::string_view Expected = ExpectedElementId ? ExpectedElementId : "";
        const std::string Json = GNativeShell->PointerInput(
            HostId, Event, X, Y, Button, Buttons,
            Modifiers, PointerId, ExpectedFrameId, WheelX, WheelY, Expected);
        return CopyUtf8Result(Json, Result, Capacity);
    }
    uint32_t __cdecl UiKey(const char* HostId, uint32_t Event, uint32_t Key,
                           uint32_t Modifiers, const char* Text,
                           uint64_t ExpectedFrameId,
                           char* Result, uint32_t Capacity)
    {
        if (!HostId || !GNativeShell)
        {
            return 0;
        }
        const std::string_view TextView = Text ? Text : "";
        const std::string Json = GNativeShell->KeyInput(
            HostId, Event, Key, Modifiers, TextView, ExpectedFrameId);
        return CopyUtf8Result(Json, Result, Capacity);
    }
    uint32_t __cdecl ReadUiFrame(uint64_t FrameId, const char* HostId,
                                 uint8_t* Pixels, uint32_t Capacity,
                                 uint32_t* Width, uint32_t* Height)
    {
        if (!HostId || !Width || !Height || !GNativeShell)
        {
            return 0;
        }
        return GNativeShell->ReadFrame(
            FrameId, HostId, Pixels, Capacity, *Width, *Height);
    }
    std::filesystem::path ExecutableDirectory()
    {
        std::wstring path(32768,L'\0');
        path.resize(GetModuleFileNameW(nullptr,path.data(),static_cast<DWORD>(path.size())));
        return std::filesystem::path(path).parent_path();
    }
    std::filesystem::path FindEngineRoot(
        const std::filesystem::path& executableDirectory)
    {
        for (auto candidate=executableDirectory; !candidate.empty();
             candidate=candidate.parent_path())
        {
            if (std::filesystem::exists(candidate/L"engine.json"))
                return candidate;
            if (candidate==candidate.root_path()) break;
        }
        return {};
    }

}
int wmain(int argc,wchar_t** argv)
{
    RenderOptions renderOptions;
    std::string renderError;
    std::filesystem::path projectManifest;
    uint32_t frameLimit=0;
    std::filesystem::path screenshot;
    bool mcpStdio=false;
    bool mcpIsolated=false;
    bool McpVisible = false;
    bool NoSplash = false;
    bool BrowserRequested = false;
    bool RenderOffscreen = false;
    bool NoAudio = false;
    for (int i=1;i<argc;++i)
    {
        const std::wstring_view argument(argv[i]);
        if (renderOptions.Parse(i, argc, argv, renderError))
        {
            continue;
        }
        if (argument==L"--project" && i+1<argc) projectManifest=argv[++i];
        else if (argument == L"--render-offscreen" || argument == L"-RenderOffscreen")
        {
            RenderOffscreen = true;
        }
        else if (argument==L"--frames" && i+1<argc) frameLimit=static_cast<uint32_t>(std::stoul(argv[++i]));
        else if (argument==L"--smoke-test") frameLimit=10;
        else if (argument==L"--screenshot" && i+1<argc) screenshot=argv[++i];
        else if (argument==L"--mcp-stdio") mcpStdio=true;
        else if (argument==L"--mcp-isolated") mcpIsolated=true;
        else if (argument == L"--mcp-visible") McpVisible = true;
        else if (argument == L"--project-browser")
        {
            BrowserRequested = true;
        }
        else if (argument == L"--no-splash")
        {
            NoSplash = true;
        }
        else if (argument == L"--no-audio")
        {
            NoAudio = true;
        }
    }
    if (RenderOffscreen && renderOptions.BackendExplicit)
    {
        renderError = "RENDER_BACKEND_CONFLICT: graphics and offscreen modes cannot be combined";
    }
    if (!renderError.empty())
    {
        EngineLog::Error("Editor", renderError);
        return 2;
    }
    if (RenderOffscreen)
    {
        renderOptions.Backend = RenderBackendType::Offscreen;
    }
    const auto executableDirectory=ExecutableDirectory();
    auto engineRoot=FindEngineRoot(executableDirectory);
    if (engineRoot.empty())
    {
        EngineLog::Error("Editor", "Could not locate engine.json from " + executableDirectory.string());
        return -1;
    }
    SetEnvironmentVariableW(L"SHARPENGINE_ROOT", engineRoot.c_str());
    if (BrowserRequested && (mcpStdio || !projectManifest.empty()))
    {
        EngineLog::Error("ProjectBrowser", "Project browser cannot be combined with --project or --mcp-stdio");
        return -1;
    }
    const bool BrowserMode = BrowserRequested || (projectManifest.empty() && !mcpStdio);
    if (BrowserMode && mcpIsolated && !BrowserRequested)
    {
        EngineLog::Error("Editor", "EDITOR_PROJECT_REQUIRED: Isolated Editor requires --project");
        return -1;
    }
    StartupSplash Splash(!BrowserMode && !mcpStdio && !mcpIsolated && !NoSplash, projectManifest.stem().wstring());
    ManagedProjectSelection selection;
    if (!BrowserMode && !projectManifest.empty())
    {
        if (!ResolveManagedProject(projectManifest,selection)) return -1;
        engineRoot=selection.EngineRoot;
        SetEnvironmentVariableW(L"SHARPENGINE_PROJECT_MANIFEST", selection.ProjectManifest.c_str());
    }
    else SetEnvironmentVariableW(L"SHARPENGINE_PROJECT_MANIFEST", nullptr);
    SetEnvironmentVariableW(L"SHARPENGINE_ROOT", engineRoot.c_str());
    EngineLog::Configure(selection.ProjectRoot.empty() ? engineRoot : selection.ProjectRoot,
                         BrowserMode ? "ProjectBrowser" : "Editor", mcpStdio);

    if (mcpStdio)
    {
        // The stdio process is only a session selector and bridge. It must not
        // initialize an EditorRuntime or execute project Modules before the
        // user explicitly attaches to an existing or isolated Editor.
        ManagedHost managed;
        const bool loaded=managed.Initialize(
            (executableDirectory/L"SharpEngine.Host.runtimeconfig.json").wstring(),
            (executableDirectory/L"SharpEngine.Host.dll").wstring());
        if (!loaded)
        {
            EngineLog::Error("MCP", "Managed bridge initialization failed");
            managed.Shutdown();
            return -1;
        }
        const int result=managed.RunMcp();
        managed.Shutdown();
        return result;
    }

    SetCurrentProcessExplicitAppUserModelID(L"SharpEngine.Editor");
    Splash.Report(8, "Platform", "Initializing native editor window");
    Platform::Initialize();
    const uint32_t WindowWidth = BrowserMode ? 1100 : 1440;
    const uint32_t WindowHeight = BrowserMode ? 760 : 900;
    auto window=Platform::CreateMainWindow(WindowWidth, WindowHeight,
        BrowserMode ? L"SharpEngine Project Browser" : L"SharpEngine Editor", false);
    if (!window.Window) { Platform::Shutdown(); return -1; }
    if (mcpIsolated) ShowWindow(static_cast<HWND>(window.Window),SW_HIDE);
    NativeWindowShell nativeShell;
    Splash.Report(
        16,
        "RenderCore / NativeUI",
        BrowserMode
            ? "Initializing graphics, fonts and native project browser shell"
            : "Initializing graphics, fonts and native editor shell");
    if (!nativeShell.Initialize(
        static_cast<HWND>(window.Window),
        engineRoot,
        renderOptions.Backend,
        renderOptions.EnableVSync,
        renderOptions.EnableValidation,
        renderOptions.VSyncExplicit))
    {
        EngineLog::Error("NativeWindowShell", "Initialization failed");
        nativeShell.Shutdown();
        Platform::Shutdown();
        return -1;
    }
    GUi = nullptr;
    GNativeShell = &nativeShell;
    AudioOutput Audio;
    const bool AudioSilentMode = BrowserMode || RenderOffscreen || mcpIsolated || frameLimit > 0 || NoAudio;
    Audio.Initialize(AudioSilentMode);
    GAudio = &Audio;
    ManagedHost managed;
    GManaged=&managed;
    ManagedHostApi api{};
    api.SetWindowTitle = SetWindowTitleUtf8;
    api.SetUiText = SetUiText;
    api.GetViewportRect = GetViewportRect;
    api.SubmitViewportFrame = SubmitViewportFrame;
    api.SetUiMarkup = SetUiMarkup;
    api.SetUiProperty = SetUiProperty;
    api.ViewportInput = ViewportInput;
    api.CreateDockWindow = CreateDockWindow;
    api.DestroyDockWindow = DestroyDockWindow;
    api.SetHostMarkup = SetHostMarkup;
    api.ChooseWorldSavePath = ChooseWorldSavePath;
    api.GetUiSnapshot = GetUiSnapshot;
    api.UiPointer = UiPointer;
    api.UiKey = UiKey;
    api.ReadUiFrame = ReadUiFrame;
    api.ReportStartupProgress = ReportStartupProgress;
    api.GetUiElementRect = GetUiElementRect;
    api.SubmitTimelinePreviewFrame = SubmitTimelinePreviewFrame;
    api.CreateEditorWindow = CreateEditorWindow;
    api.CreateOwnedDockWindow = CreateOwnedDockWindow;
    api.DestroyEditorWindow = DestroyEditorWindow;
    api.GetHostUiElementRect = GetHostUiElementRect;
    api.SubmitHostViewportFrame = SubmitHostViewportFrame;
    api.EnsureGpuMesh = EnsureGpuMesh;
    api.SubmitGpuScene = SubmitGpuScene;
    api.GetRenderStats = GetRenderStats;
    api.SetGameplayInputCapture = SetGameplayInputCapture;
    api.GetGameplayInputCapture = GetGameplayInputCapture;
    api.SetHostUiProperty = SetHostUiProperty;
    api.SetHostUiDocument = SetHostUiDocument;
    api.GetHostUiElementLayout = GetHostUiElementLayout;
    api.SupportsHostGpuScene = SupportsHostGpuScene;
    api.EnsureHostGpuMesh = EnsureHostGpuMesh;
    api.SubmitHostGpuScene = SubmitHostGpuScene;
    api.QueryUiGlyphs = QueryUiGlyphs;
    api.RegisterUiTexture = RegisterUiTexture;
    api.SubmitUiCanvas = SubmitUiCanvas;
    api.PublishUiSnapshot = PublishUiSnapshot;
    api.EnsureGpuTexture = EnsureGpuTexture;
    api.EnsureHostGpuTexture = EnsureHostGpuTexture;
    api.AudioGetStatus = AudioGetStatus;
    api.AudioSubmitSamples = AudioSubmitSamples;
    api.AudioClear = AudioClear;
    api.GetGamepadState = GetGamepadState;
    api.SetGamepadVibration = SetGamepadVibration;
    api.SetCursorMode = SetCursorMode;
    api.GetCursorMode = GetCursorMode;
    api.SetWindowMode = SetWindowMode;
    api.GetWindowMode = GetWindowMode;
    api.SetWindowCaptionRegions = SetWindowCaptionRegions;
    api.InvokeWindowCommand = InvokeWindowCommand;
    api.GetWindowClientSize = GetWindowClientSize;
    api.SetUiViewportSlots = SetUiViewportSlots;
    Splash.Report(28, "CoreCLR / SharpEngine.Host", "Loading .NET runtime and managed host");
    const auto ManagedDirectory = BrowserMode ? executableDirectory.parent_path() / L"Tools" : executableDirectory;
    const bool loaded=managed.Initialize(
        (ManagedDirectory / (BrowserMode ? L"SharpEngine.ProjectSelector.runtimeconfig.json" : L"SharpEngine.Host.runtimeconfig.json")).wstring(),
        (ManagedDirectory / (BrowserMode ? L"SharpEngine.ProjectSelector.dll" : L"SharpEngine.Host.dll")).wstring(),
        BrowserMode ? L"SharpEngine.ProjectSelector.BrowserEntrypoint, SharpEngine.ProjectSelector" : L"");
    GSplash = &Splash;
    const bool Started = loaded && managed.Start(window.Window, WindowWidth, WindowHeight, &api);
    GSplash = nullptr;
    if (!Started)
    {
        EngineLog::Error("ManagedHost", "Initialization failed");
        GGamepad.Shutdown();
        GAudio = nullptr;
        Audio.Shutdown();
        GManaged = nullptr;
        GNativeShell = nullptr;
        nativeShell.Shutdown();
        GUi = nullptr;
        Platform::Shutdown();
        return -1;
    }
    const auto HandleShellAction = [&managed, &nativeShell, BrowserMode](const char* HostId, const char* Action)
    {
        const std::string_view Command = Action ? Action : "";
        const std::string_view Host = HostId ? HostId : "";
        HWND HostWindow = nativeShell.GetHostWindow(Host);
        if (Command == "window.minimize")
        {
            if (HostWindow)
            {
                ShowWindow(HostWindow, SW_MINIMIZE);
            }
            return;
        }
        if (Command == "window.maximize")
        {
            if (HostWindow)
            {
                ShowWindow(HostWindow, IsZoomed(HostWindow) ? SW_RESTORE : SW_MAXIMIZE);
            }
            return;
        }
        if (Command == "window.close")
        {
            if (HostWindow)
            {
                PostMessageW(HostWindow, WM_CLOSE, 0, 0);
            }
            return;
        }
        if (BrowserMode)
        {
            managed.InvokeUiAction(Action);
            return;
        }
        std::string Routed = "editor.host-action:";
        Routed.append(Host).push_back(':');
        Routed.append(Command);
        managed.InvokeUiAction(Routed.c_str());
    };
    const auto HandleInputEvent = [&managed](const char* hostId, uint32_t eventKind,
        uint32_t code, int32_t x, int32_t y, float valueX, float valueY,
        uint32_t buttons, uint32_t modifiers, bool uiHandled,
        bool viewportFocused)
    {
        managed.InputEvent(hostId, eventKind, code, x, y, valueX, valueY,
            buttons, modifiers, uiHandled ? 1 : 0, viewportFocused ? 1 : 0);
    };
    const auto HandleCanvasPointer = [&managed](const char* hostId, const char* slotId,
        uint32_t eventKind, int32_t x, int32_t y, uint32_t button, uint32_t buttons,
        uint32_t modifiers, float wheelX, float wheelY, const char* expectedElementId,
        uint8_t* outAccepted, uint8_t* outHandled, char* resultFragment, uint32_t fragmentCapacity) -> uint32_t
    {
        return managed.UiCanvasPointer(hostId, slotId, eventKind, x, y, button, buttons,
            modifiers, wheelX, wheelY, expectedElementId, outAccepted, outHandled,
            resultFragment, fragmentCapacity);
    };
    const auto HandleCanvasKey = [&managed](const char* hostId, const char* slotId,
        uint32_t eventKind, uint32_t keyCode, uint32_t modifiers, const char* textUtf8,
        uint8_t* outAccepted, uint8_t* outHandled, char* resultFragment, uint32_t fragmentCapacity) -> uint32_t
    {
        return managed.UiCanvasKey(hostId, slotId, eventKind, keyCode, modifiers,
            textUtf8, outAccepted, outHandled, resultFragment, fragmentCapacity);
    };
    nativeShell.SetActionHandler(HandleShellAction);
    nativeShell.SetInputEventHandler(HandleInputEvent);
    nativeShell.SetCanvasPointerCallback(HandleCanvasPointer);
    nativeShell.SetCanvasKeyCallback(HandleCanvasKey);
    Splash.Report(98, "Editor", "Preparing the first editor frame");
    auto previous=std::chrono::steady_clock::now();
    uint32_t frames=0;
    bool renderFailed=false;
    bool running=true;
    while (running)
    {
        running=Platform::PollEvents();
        if (!running) break;
        const auto now=std::chrono::steady_clock::now();
        managed.Update(std::chrono::duration<float>(now-previous).count()); previous=now;
        if (!nativeShell.Render(false))
        {
            EngineLog::Error("NativeWindowShell", "Present failed");
            renderFailed = true;
            break;
        }
        if (frames == 0)
        {
            Splash.Report(100, BrowserMode ? "ProjectBrowser" : "Editor", BrowserMode ? "Project browser ready" : "Editor ready");
            if (!mcpIsolated || McpVisible)
            {
                nativeShell.ShowWindows();
            }
            Splash.Close();
        }
        ++frames;
        if (frameLimit && frames >= frameLimit)
        {
            break;
        }
        if (IsIconic(static_cast<HWND>(window.Window)))
        {
            Sleep(10);
        }
    }
    EngineLog::Info(BrowserMode ? "ProjectBrowser" : "Editor", "Frames rendered=" + std::to_string(frames));
    if (!screenshot.empty())
    {
        if (!nativeShell.CaptureScreenshot(screenshot))
        {
            EngineLog::Error("NativeWindowShell", "Screenshot write failed");
            renderFailed = true;
        }
    }
    managed.Shutdown();
    GGamepad.Shutdown();
    GAudio = nullptr;
    Audio.Shutdown();
    GNativeShell = nullptr;
    nativeShell.Shutdown();
    GUi = nullptr;
    NativeUiTextureRegistry::Shared().Clear();
    UiFontAtlas::Shared().Shutdown();
    Platform::Shutdown();
    GManaged=nullptr;
    return renderFailed ? -1 : 0;
}
