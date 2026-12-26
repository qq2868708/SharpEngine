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
    RmlUiShell* GUi{};
    NativeWindowShell* GNativeShell{};
    std::string GHybridLastSnapshot;
    ManagedHost* GManaged{};
    StartupSplash* GSplash{};
    AudioOutput* GAudio{};
    SharpEngine::Windows::XInputGamepad GGamepad;

    bool IsStandaloneRetainedHost(std::string_view HostId)
    {
        return HostId == "settings.engine" ||
            HostId == "settings.project" ||
            HostId == "source.create" ||
            HostId == "content.create" ||
            HostId == "settings.mcp" ||
            HostId == "settings.plugins";
    }

    size_t FindMatchingJsonBracket(std::string_view Json, size_t OpenPos)
    {
        if (OpenPos >= Json.size() || Json[OpenPos] != '[')
        {
            return std::string_view::npos;
        }
        int Depth = 0;
        bool InString = false;
        bool Escaped = false;
        for (size_t Index = OpenPos; Index < Json.size(); ++Index)
        {
            const char Ch = Json[Index];
            if (InString)
            {
                if (Escaped)
                {
                    Escaped = false;
                }
                else if (Ch == '\\')
                {
                    Escaped = true;
                }
                else if (Ch == '"')
                {
                    InString = false;
                }
                continue;
            }
            if (Ch == '"')
            {
                InString = true;
            }
            else if (Ch == '[')
            {
                ++Depth;
            }
            else if (Ch == ']')
            {
                --Depth;
                if (Depth == 0)
                {
                    return Index;
                }
            }
        }
        return std::string_view::npos;
    }

    std::string MergeHybridUiSnapshot(
        const std::string& RmlJson,
        const std::string& ExtraHostsJson,
        uint64_t CombinedStateRevision)
    {
        std::string Merged = RmlJson;
        const std::string RevPrefix = "\"stateRevision\":";
        const size_t RevPos = Merged.find(RevPrefix);
        if (RevPos != std::string::npos)
        {
            const size_t ValueStart = RevPos + RevPrefix.size();
            size_t ValueEnd = ValueStart;
            while (ValueEnd < Merged.size() &&
                   Merged[ValueEnd] >= '0' && Merged[ValueEnd] <= '9')
            {
                ++ValueEnd;
            }
            if (ValueEnd > ValueStart)
            {
                Merged.replace(ValueStart, ValueEnd - ValueStart, std::to_string(CombinedStateRevision));
            }
        }

        if (!ExtraHostsJson.empty())
        {
            const std::string HostsPrefix = "\"hosts\":[";
            const size_t HostsPos = Merged.find(HostsPrefix);
            if (HostsPos != std::string::npos)
            {
                const size_t ArrayOpen = HostsPos + HostsPrefix.size() - 1;
                const size_t ArrayClose = FindMatchingJsonBracket(Merged, ArrayOpen);
                if (ArrayClose != std::string_view::npos)
                {
                    bool HasExistingHosts = false;
                    for (size_t Index = ArrayOpen + 1; Index < ArrayClose; ++Index)
                    {
                        const char Ch = Merged[Index];
                        if (Ch != ' ' && Ch != '\t' && Ch != '\r' && Ch != '\n')
                        {
                            HasExistingHosts = true;
                            break;
                        }
                    }
                    std::string Insertion;
                    if (HasExistingHosts)
                    {
                        Insertion.push_back(',');
                    }
                    Insertion.append(ExtraHostsJson);
                    Merged.insert(ArrayClose, Insertion);
                }
            }
        }
        return Merged;
    }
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
        if (GUi)
        {
            return GUi->SetCursorMode(Mode) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->SetCursorMode(Mode) ? 1 : 0;
    }
    uint32_t __cdecl GetCursorMode()
    {
        if (GUi)
        {
            return GUi->GetCursorMode();
        }
        return GNativeShell ? GNativeShell->GetCursorMode() : 0u;
    }
    uint8_t __cdecl SetWindowMode(uint32_t Mode)
    {
        if (GUi)
        {
            return GUi->SetWindowMode(Mode) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->SetWindowMode(Mode) ? 1 : 0;
    }
    uint32_t __cdecl GetWindowMode()
    {
        if (GUi)
        {
            return GUi->GetWindowMode();
        }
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
    void __cdecl SetUiText(const char* id, const char* text) { if (GUi) GUi->SetText(id,text); }
    void __cdecl SetUiMarkup(const char* id, const char* markup) { if (GUi) GUi->SetMarkup(id,markup); }
    void __cdecl SetUiProperty(const char* id, const char* name, const char* value) { if (GUi) GUi->SetProperty(id,name,value); }
    void* __cdecl CreateDockWindow(const char* hostId, const char* title)
    {
        GHybridLastSnapshot.clear();
        if (!hostId || !title)
        {
            return nullptr;
        }
        if (GNativeShell && (GUi == nullptr || IsStandaloneRetainedHost(hostId)))
        {
            return GNativeShell->CreateWindowHost("main", hostId, title, false);
        }
        return GUi ? GUi->CreateDockWindow(hostId, title) : nullptr;
    }
    uint8_t __cdecl DestroyDockWindow(const char* hostId)
    {
        GHybridLastSnapshot.clear();
        if (!hostId)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            return GNativeShell->DestroyWindowHost(hostId) ? 1 : 0;
        }
        return GUi && GUi->DestroyDockWindow(hostId) ? 1 : 0;
    }
    void* __cdecl CreateEditorWindow(const char* hostId, const char* title)
    {
        GHybridLastSnapshot.clear();
        if (!hostId || !title)
        {
            return nullptr;
        }
        if (GUi)
        {
            return GUi->CreateEditorWindow(hostId, title);
        }
        return GNativeShell ? GNativeShell->CreateWindowHost(hostId, hostId, title, true) : nullptr;
    }
    void* __cdecl CreateOwnedDockWindow(const char* rootId, const char* hostId,
                                        const char* title)
    {
        GHybridLastSnapshot.clear();
        if (!rootId || !hostId || !title)
        {
            return nullptr;
        }
        if (GUi)
        {
            return GUi->CreateOwnedDockWindow(rootId, hostId, title);
        }
        return GNativeShell ? GNativeShell->CreateWindowHost(rootId, hostId, title, false) : nullptr;
    }
    uint8_t __cdecl DestroyEditorWindow(const char* rootId)
    {
        GHybridLastSnapshot.clear();
        if (!rootId)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(rootId))
        {
            return GNativeShell->DestroyEditorWindow(rootId) ? 1 : 0;
        }
        return GUi && GUi->DestroyEditorWindow(rootId) ? 1 : 0;
    }
    uint8_t __cdecl SetHostMarkup(const char* hostId, const char* id,
                                  const char* markup)
    {
        return GUi && hostId && id && markup &&
            GUi->SetHostMarkup(hostId,id,markup) ? 1 : 0;
    }
    uint8_t __cdecl SetHostUiProperty(const char* hostId, const char* id,
                                      const char* name, const char* value)
    {
        return GUi && hostId && id && name && value &&
            GUi->SetHostUiProperty(hostId,id,name,value) ? 1 : 0;
    }
    uint8_t __cdecl GetViewportRect(float* x,float* y,float* w,float* h)
    {
        if (!x || !y || !w || !h)
        {
            return 0;
        }
        if (GUi)
        {
            UiViewportRect r{};
            if (!GUi->GetViewport(r))
            {
                return 0;
            }
            *x = r.X;
            *y = r.Y;
            *w = r.Width;
            *h = r.Height;
            return 1;
        }
        if (GNativeShell)
        {
            NativeUiRectF Rect{};
            if (!GNativeShell->GetHostElementRect("main", "scene", Rect))
            {
                return 0;
            }
            *x = Rect.X;
            *y = Rect.Y;
            *w = Rect.Width;
            *h = Rect.Height;
            return 1;
        }
        return 0;
    }
    uint8_t __cdecl SetHostUiDocument(const char* HostId, const char* AnchorId,
        const char* Rml, const char* SourcePath, float Width, float Height)
    {
        return GUi && HostId && AnchorId && Rml && SourcePath &&
            GUi->SetHostUiDocument(HostId, AnchorId, Rml, SourcePath, Width, Height) ? 1 : 0;
    }
    uint8_t __cdecl GetUiElementRect(const char* id, float* x, float* y,
                                     float* w, float* h)
    {
        if (!id || !x || !y || !w || !h)
        {
            return 0;
        }
        if (GUi)
        {
            UiViewportRect r{};
            if (!GUi->GetUiElementRect(id, r))
            {
                return 0;
            }
            *x = r.X;
            *y = r.Y;
            *w = r.Width;
            *h = r.Height;
            return 1;
        }
        if (GNativeShell)
        {
            NativeUiRectF Rect{};
            if (!GNativeShell->GetHostElementRect("main", id, Rect))
            {
                return 0;
            }
            *x = Rect.X;
            *y = Rect.Y;
            *w = Rect.Width;
            *h = Rect.Height;
            return 1;
        }
        return 0;
    }
    uint32_t __cdecl GetHostUiElementLayout(const char* HostId, const char* Id, char* Result, uint32_t Capacity)
    {
        if (!GUi || !HostId || !Id)
        {
            return 0;
        }
        const auto Text = GUi->GetHostUiElementLayout(HostId, Id);
        const auto Required = static_cast<uint32_t>(Text.size() + 1);
        if (Result && Capacity >= Required)
        {
            memcpy(Result, Text.c_str(), Required);
        }
        return Required;
    }
    uint8_t __cdecl GetHostUiElementRect(const char* hostId, const char* id,
                                         float* x, float* y, float* w, float* h)
    {
        if (!hostId || !id || !x || !y || !w || !h)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            NativeUiRectF Rect{};
            if (!GNativeShell->GetHostElementRect(hostId, id, Rect))
            {
                return 0;
            }
            *x = Rect.X;
            *y = Rect.Y;
            *w = Rect.Width;
            *h = Rect.Height;
            return 1;
        }
        UiViewportRect r{};
        if (!GUi || !GUi->GetHostUiElementRect(hostId, id, r))
        {
            return 0;
        }
        *x = r.X;
        *y = r.Y;
        *w = r.Width;
        *h = r.Height;
        return 1;
    }
    void __cdecl SubmitViewportFrame(const float* triangles,uint32_t triangleVertices,const float* lines,uint32_t lineVertices)
    {
        if (GUi)
        {
            UiViewportRect r{};
            if (!GUi->GetViewport(r))
            {
                return;
            }
            GUi->SubmitScene(r, reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices), reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
            return;
        }
        if (GNativeShell)
        {
            GNativeShell->SubmitScene(
                reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices),
                reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
        }
    }
    void __cdecl SubmitTimelinePreviewFrame(const float* triangles,
                                            uint32_t triangleVertices,
                                            const float* lines,
                                            uint32_t lineVertices)
    {
        if (GUi)
        {
            GUi->SubmitTimelineScene(reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices),
                reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
            return;
        }
        if (GNativeShell)
        {
            GNativeShell->SubmitTimelineScene(
                reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices),
                reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
        }
    }
    void __cdecl SubmitHostViewportFrame(const char* hostId, const char* kind,
                                         const float* triangles,
                                         uint32_t triangleVertices,
                                         const float* lines,
                                         uint32_t lineVertices)
    {
        if (!hostId || !kind)
        {
            return;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            GNativeShell->SubmitHostScene(hostId, kind,
                reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices),
                reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
            return;
        }
        if (GUi)
        {
            GUi->SubmitHostScene(hostId, kind,
                reinterpret_cast<const UiSceneVertex*>(triangles),
                static_cast<int>(triangleVertices),
                reinterpret_cast<const UiSceneVertex*>(lines),
                static_cast<int>(lineVertices));
        }
    }
    uint8_t __cdecl EnsureGpuMesh(const GpuMeshUpload* upload)
    {
        if (GUi)
        {
            return GUi->EnsureGpuMesh(upload) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->EnsureGpuMesh(upload) ? 1 : 0;
    }
    uint8_t __cdecl EnsureGpuTexture(const GpuTextureUpload* upload)
    {
        if (GUi)
        {
            return GUi->EnsureGpuTexture(upload) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->EnsureGpuTexture(upload) ? 1 : 0;
    }
    uint8_t __cdecl SubmitGpuScene(const GpuSceneFrame* frame)
    {
        if (GUi)
        {
            return GUi->SubmitGpuScene(frame) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->SubmitGpuScene(frame) ? 1 : 0;
    }
    uint8_t __cdecl SupportsHostGpuScene(const char* hostId)
    {
        if (!hostId)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            return GNativeShell->SupportsHostGpuScene(hostId) ? 1 : 0;
        }
        return GUi && GUi->SupportsHostGpuScene(hostId) ? 1 : 0;
    }
    uint8_t __cdecl EnsureHostGpuMesh(const char* hostId, const GpuMeshUpload* upload)
    {
        if (!hostId)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            return GNativeShell->EnsureHostGpuMesh(hostId, upload) ? 1 : 0;
        }
        return GUi && GUi->EnsureHostGpuMesh(hostId, upload) ? 1 : 0;
    }
    uint8_t __cdecl EnsureHostGpuTexture(const char* hostId, const GpuTextureUpload* upload)
    {
        if (!hostId)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            return GNativeShell->EnsureHostGpuTexture(hostId, upload) ? 1 : 0;
        }
        return GUi && GUi->EnsureHostGpuTexture(hostId, upload) ? 1 : 0;
    }
    uint8_t __cdecl SubmitHostGpuScene(const char* hostId, const char* kind, const GpuSceneFrame* frame)
    {
        if (!hostId || !kind)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostId))
        {
            return GNativeShell->SubmitHostGpuScene(hostId, kind, frame) ? 1 : 0;
        }
        return GUi && GUi->SubmitHostGpuScene(hostId, kind, frame) ? 1 : 0;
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
    uint8_t __cdecl SubmitUiCanvas(const char* hostIdUtf8, const char* slotIdUtf8,
                                   const NativeUiCanvasBatch* batch)
    {
        GHybridLastSnapshot.clear();
        if (!hostIdUtf8 || !slotIdUtf8)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostIdUtf8))
        {
            return GNativeShell->SetHostUiCanvas(hostIdUtf8, slotIdUtf8, batch) ? 1 : 0;
        }
        return GUi && GUi->SetHostUiCanvas(hostIdUtf8, slotIdUtf8, batch) ? 1 : 0;
    }
    void __cdecl PublishUiSnapshot(const char* hostIdUtf8, const char* slotIdUtf8,
                                   const char* elementsJsonUtf8)
    {
        GHybridLastSnapshot.clear();
        if (!hostIdUtf8 || !slotIdUtf8 || !elementsJsonUtf8)
        {
            return;
        }
        if (GNativeShell && GNativeShell->HasHost(hostIdUtf8))
        {
            GNativeShell->PublishHostUiSnapshot(hostIdUtf8, slotIdUtf8, elementsJsonUtf8);
            return;
        }
        if (GUi)
        {
            GUi->PublishHostUiSnapshot(hostIdUtf8, slotIdUtf8, elementsJsonUtf8);
        }
    }
    uint8_t __cdecl SetWindowCaptionRegions(
        const char* hostIdUtf8,
        const NativeUiRectF* captionRect,
        const NativeUiRectF* exclusionRects,
        uint32_t exclusionCount)
    {
        if (!hostIdUtf8 || !GNativeShell || !GNativeShell->HasHost(hostIdUtf8))
        {
            return 0;
        }
        return GNativeShell->SetWindowCaptionRegions(
            hostIdUtf8, captionRect, exclusionRects, exclusionCount) ? 1 : 0;
    }
    uint8_t __cdecl InvokeWindowCommand(const char* hostIdUtf8, uint32_t command)
    {
        if (!hostIdUtf8)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostIdUtf8))
        {
            return GNativeShell->InvokeWindowCommand(hostIdUtf8, command) ? 1 : 0;
        }
        if (GUi)
        {
            HWND Window = GUi->GetHostWindow(hostIdUtf8);
            if (!Window)
            {
                return 0;
            }
            if (command == 0u)
            {
                ShowWindow(Window, SW_MINIMIZE);
                return 1;
            }
            if (command == 1u)
            {
                ShowWindow(Window, IsZoomed(Window) ? SW_RESTORE : SW_MAXIMIZE);
                return 1;
            }
            if (command == 2u)
            {
                PostMessageW(Window, WM_CLOSE, 0, 0);
                return 1;
            }
            if (command == 3u)
            {
                SetForegroundWindow(Window);
                return 1;
            }
        }
        return 0;
    }
    uint8_t __cdecl GetWindowClientSize(
        const char* hostIdUtf8,
        float* outWidth,
        float* outHeight,
        uint8_t* outMaximized)
    {
        if (!hostIdUtf8 || !outWidth || !outHeight)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostIdUtf8))
        {
            return GNativeShell->GetWindowClientSize(
                hostIdUtf8, *outWidth, *outHeight, outMaximized) ? 1 : 0;
        }
        if (GUi)
        {
            HWND Window = GUi->GetHostWindow(hostIdUtf8);
            RECT Client{};
            if (!Window || !GetClientRect(Window, &Client))
            {
                return 0;
            }
            *outWidth = static_cast<float>(Client.right > 0 ? Client.right : 0);
            *outHeight = static_cast<float>(Client.bottom > 0 ? Client.bottom : 0);
            if (outMaximized != nullptr)
            {
                *outMaximized = IsZoomed(Window) ? 1u : 0u;
            }
            return 1;
        }
        return 0;
    }
    uint8_t __cdecl SetUiViewportSlots(
        const char* hostIdUtf8,
        const char* slotIdUtf8,
        const char* slotKindsUtf8)
    {
        if (!hostIdUtf8 || !slotIdUtf8)
        {
            return 0;
        }
        if (GNativeShell && GNativeShell->HasHost(hostIdUtf8))
        {
            return GNativeShell->SetHostUiViewportSlots(hostIdUtf8, slotIdUtf8, slotKindsUtf8) ? 1 : 0;
        }
        return 0;
    }
    uint8_t __cdecl GetRenderStats(RenderStats* stats)
    {
        if (!stats)
        {
            return 0;
        }
        if (GUi)
        {
            return GUi->GetRenderStats(*stats) ? 1 : 0;
        }
        return GNativeShell && GNativeShell->GetRenderStats(*stats) ? 1 : 0;
    }
    uint8_t __cdecl SetGameplayInputCapture(uint8_t Enabled)
    {
        return GUi && GUi->SetGameplayInputCapture(Enabled != 0) ? 1 : 0;
    }
    uint8_t __cdecl GetGameplayInputCapture()
    {
        return GUi && GUi->IsGameplayInputCaptured() ? 1 : 0;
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
    uint32_t __cdecl GetUiSnapshot(uint64_t layoutRevision,
                                    uint64_t documentRevision,
                                    char* result, uint32_t capacity)
    {
        if (GUi == nullptr)
        {
            if (GNativeShell == nullptr)
            {
                return 0;
            }
            return CopyUtf8Result(
                GNativeShell->DescribeUi(layoutRevision, documentRevision, result == nullptr),
                result,
                capacity);
        }
        if (GNativeShell == nullptr)
        {
            return CopyUtf8Result(
                GUi->DescribeUi(layoutRevision, documentRevision, result == nullptr),
                result,
                capacity);
        }
        if (result != nullptr && !GHybridLastSnapshot.empty())
        {
            return CopyUtf8Result(GHybridLastSnapshot, result, capacity);
        }
        const std::string RmlJson = GUi->DescribeUi(layoutRevision, documentRevision, true);
        const uint64_t SharedFrameId = GUi->CurrentFrameId();
        GNativeShell->RenderAndPinForFrame(SharedFrameId);
        const std::string ExtraHosts = GNativeShell->BuildHostsJson();
        const uint64_t CombinedRevision =
            GUi->CurrentStateRevision() + GNativeShell->CurrentStateRevision();
        GHybridLastSnapshot = MergeHybridUiSnapshot(RmlJson, ExtraHosts, CombinedRevision);
        return CopyUtf8Result(GHybridLastSnapshot, result, capacity);
    }
    uint32_t __cdecl UiPointer(const char* hostId, uint32_t event,
                               int32_t x, int32_t y, uint32_t button,
                               uint32_t buttons, uint32_t modifiers,
                               uint32_t pointerId, uint64_t expectedFrameId,
                               float wheelX, float wheelY,
                               const char* expectedElementId,
                               char* result, uint32_t capacity)
    {
        GHybridLastSnapshot.clear();
        if (!hostId)
        {
            return 0;
        }
        const std::string_view Expected = expectedElementId ? expectedElementId : "";
        if (GNativeShell && (GUi == nullptr || GNativeShell->HasHost(hostId)))
        {
            const std::string Json = GNativeShell->PointerInput(
                hostId, event, x, y, button, buttons,
                modifiers, pointerId, expectedFrameId, wheelX, wheelY, Expected);
            if (GUi)
            {
                GUi->SyncMinimumFrameId(GNativeShell->CurrentFrameId());
            }
            return CopyUtf8Result(Json, result, capacity);
        }
        if (!GUi)
        {
            return 0;
        }
        const std::string Json = GUi->PointerInput(
            hostId, event, x, y, button, buttons,
            modifiers, pointerId, expectedFrameId, wheelX, wheelY, Expected);
        if (GNativeShell)
        {
            GNativeShell->SyncMinimumFrameId(GUi->CurrentFrameId());
        }
        return CopyUtf8Result(Json, result, capacity);
    }
    uint32_t __cdecl UiKey(const char* hostId, uint32_t event, uint32_t key,
                           uint32_t modifiers, const char* text,
                           uint64_t expectedFrameId,
                           char* result, uint32_t capacity)
    {
        GHybridLastSnapshot.clear();
        if (!hostId)
        {
            return 0;
        }
        const std::string_view TextView = text ? text : "";
        if (GNativeShell && (GUi == nullptr || GNativeShell->HasHost(hostId)))
        {
            const std::string Json = GNativeShell->KeyInput(
                hostId, event, key, modifiers, TextView, expectedFrameId);
            if (GUi)
            {
                GUi->SyncMinimumFrameId(GNativeShell->CurrentFrameId());
            }
            return CopyUtf8Result(Json, result, capacity);
        }
        if (!GUi)
        {
            return 0;
        }
        const std::string Json = GUi->KeyInput(
            hostId, event, key, modifiers, TextView, expectedFrameId);
        if (GNativeShell)
        {
            GNativeShell->SyncMinimumFrameId(GUi->CurrentFrameId());
        }
        return CopyUtf8Result(Json, result, capacity);
    }
    uint32_t __cdecl ReadUiFrame(uint64_t frameId, const char* hostId,
                                 uint8_t* pixels, uint32_t capacity,
                                 uint32_t* width, uint32_t* height)
    {
        if (!hostId || !width || !height)
        {
            return 0;
        }
        if (GNativeShell)
        {
            const uint32_t Bytes = GNativeShell->ReadFrame(
                frameId, hostId, pixels, capacity, *width, *height);
            if (Bytes > 0)
            {
                return Bytes;
            }
        }
        if (GUi)
        {
            return GUi->ReadFrame(frameId, hostId, pixels, capacity, *width, *height);
        }
        return 0;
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
    std::unique_ptr<RmlUiShell> ui;
    NativeWindowShell nativeShell;
    if (BrowserMode)
    {
        Splash.Report(16, "RenderCore / NativeUI", "Initializing graphics, fonts and native project browser shell");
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
    }
    else
    {
        ui = std::make_unique<RmlUiShell>();
        Splash.Report(16, "RenderCore / RmlUi", "Initializing graphics, fonts and editor shell");
        if (!ui->Initialize(static_cast<HWND>(window.Window), engineRoot,
            renderOptions.Backend, renderOptions.EnableVSync,
            renderOptions.EnableValidation, "Content/UI/Rml/Editor.rml",
            renderOptions.VSyncExplicit))
        {
            EngineLog::Error("RmlUi", "Initialization failed");
            ui->Shutdown();
            Platform::Shutdown();
            return -1;
        }
        if (!nativeShell.InitializeSecondary(
            static_cast<HWND>(window.Window),
            engineRoot,
            renderOptions.Backend,
            renderOptions.EnableVSync,
            renderOptions.EnableValidation,
            renderOptions.VSyncExplicit))
        {
            EngineLog::Error("NativeWindowShell", "Secondary initialization failed");
            nativeShell.Shutdown();
            ui->Shutdown();
            Platform::Shutdown();
            return -1;
        }
        GUi = ui.get();
        GNativeShell = &nativeShell;
    }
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
        GHybridLastSnapshot.clear();
        GNativeShell = nullptr;
        nativeShell.Shutdown();
        GUi = nullptr;
        if (ui)
        {
            ui->Shutdown();
            ui.reset();
        }
        Platform::Shutdown();
        return -1;
    }
    const auto HandleShellAction = [&managed, &ui, &nativeShell, BrowserMode](const char* hostId, const char* action)
    {
        const std::string_view command = action ? action : "";
        const std::string_view host = hostId ? hostId : "";
        HWND hostWindow = nativeShell.GetHostWindow(host);
        if (!hostWindow && ui)
        {
            hostWindow = ui->GetHostWindow(host);
        }
        if (command == "window.minimize")
        {
            if (hostWindow)
            {
                ShowWindow(hostWindow, SW_MINIMIZE);
            }
            return;
        }
        if (command == "window.maximize")
        {
            if (hostWindow)
            {
                ShowWindow(hostWindow, IsZoomed(hostWindow) ? SW_RESTORE : SW_MAXIMIZE);
            }
            return;
        }
        if (command == "window.close")
        {
            if (hostWindow)
            {
                PostMessageW(hostWindow, WM_CLOSE, 0, 0);
            }
            return;
        }
        if (BrowserMode)
        {
            managed.InvokeUiAction(action);
            return;
        }
        std::string routed = "editor.host-action:";
        routed.append(host).push_back(':');
        routed.append(command);
        managed.InvokeUiAction(routed.c_str());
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
    if (ui)
    {
        ui->SetActionHandler(HandleShellAction);
        ui->SetInputEventHandler(HandleInputEvent);
        ui->SetCanvasPointerCallback(HandleCanvasPointer);
        ui->SetCanvasKeyCallback(HandleCanvasKey);
    }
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
        if (BrowserMode)
        {
            if (!nativeShell.Render(false))
            {
                EngineLog::Error("NativeWindowShell", "Present failed");
                renderFailed = true;
                break;
            }
        }
        else
        {
            if (!ui->Render(false))
            {
                EngineLog::Error("RmlUi", "Present failed");
                renderFailed = true;
                break;
            }
            if (!nativeShell.Render(false, ui->CurrentFrameId()))
            {
                EngineLog::Error("NativeWindowShell", "Secondary present failed");
                renderFailed = true;
                break;
            }
        }
        if (frames == 0)
        {
            Splash.Report(100, BrowserMode ? "ProjectBrowser" : "Editor", BrowserMode ? "Project browser ready" : "Editor ready");
            if (!mcpIsolated || McpVisible)
            {
                if (ui)
                {
                    ui->ShowWindows();
                }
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
        const bool Captured = ui
            ? ui->CaptureScreenshot(screenshot)
            : nativeShell.CaptureScreenshot(screenshot);
        if (!Captured)
        {
            EngineLog::Error(ui ? "RmlUi" : "NativeWindowShell", "Screenshot write failed");
            renderFailed = true;
        }
    }
    managed.Shutdown();
    GGamepad.Shutdown();
    GAudio = nullptr;
    Audio.Shutdown();
    GHybridLastSnapshot.clear();
    GNativeShell = nullptr;
    nativeShell.Shutdown();
    GUi = nullptr;
    if (ui)
    {
        ui->Shutdown();
        ui.reset();
    }
    NativeUiTextureRegistry::Shared().Clear();
    UiFontAtlas::Shared().Shutdown();
    Platform::Shutdown();
    GManaged=nullptr;
    return renderFailed ? -1 : 0;
}
