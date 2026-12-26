#pragma once

#include <cstdint>
#include <filesystem>
#include <string>
#include "RenderCore/Public/GpuScene.h"
#include "RenderCore/Public/RenderCore.h"

struct NativeUiGlyphMetric;
struct NativeUiCanvasBatch;

using ManagedSetWindowTitleFn = void(__cdecl*)(void* windowHandle,
                                               const char* titleUtf8);
using ManagedBeginUiFn = void(__cdecl*)(void* windowHandle,
                                        uint32_t width,
                                        uint32_t height);
using ManagedUiPanelFn = void(__cdecl*)(float x, float y, float width,
                                        float height, uint8_t r, uint8_t g,
                                        uint8_t b, uint8_t a);
using ManagedUiTextFn = void(__cdecl*)(float x, float y, float width,
                                       float height, const char* textUtf8,
                                       uint8_t r, uint8_t g, uint8_t b,
                                       uint8_t a);
using ManagedUiButtonFn = void(__cdecl*)(float x, float y, float width,
                                         float height, const char* textUtf8,
                                         uint8_t r, uint8_t g, uint8_t b,
                                         uint8_t a, uint8_t enabled);
using ManagedEndUiFn = void(__cdecl*)(void* windowHandle);
using ManagedUiInputFn = void(__cdecl*)(float x, float y, float width,
                                        float height, const char* textUtf8,
                                        uint8_t r, uint8_t g, uint8_t b,
                                        uint8_t a, uint8_t enabled);

using ManagedSetUiTextFn = void(__cdecl*)(const char* id, const char* textUtf8);
using ManagedGetViewportRectFn = uint8_t(__cdecl*)(float* x, float* y, float* width, float* height);
using ManagedSubmitViewportFrameFn = void(__cdecl*)(const float* triangles, uint32_t triangleVertices, const float* lines, uint32_t lineVertices);
using ManagedSetUiMarkupFn = void(__cdecl*)(const char* id, const char* markupUtf8);
using ManagedSetUiPropertyFn = void(__cdecl*)(const char* id, const char* nameUtf8, const char* valueUtf8);
// event: 0=move, 1=button down, 2=button up, 3=wheel. buttons uses MK_* bits.
using ManagedViewportInputFn = void(__cdecl*)(void* windowHandle,
                                              int32_t x, int32_t y,
                                              uint32_t event, uint32_t buttons,
                                              int32_t wheelDelta);
using ManagedInputEventFn = void(__cdecl*)(const char* hostIdUtf8,
                                           uint32_t eventKind,
                                           uint32_t code,
                                           int32_t x, int32_t y,
                                           float valueX, float valueY,
                                           uint32_t buttons,
                                           uint32_t modifiers,
                                           uint8_t uiHandled,
                                           uint8_t viewportFocused);
using ManagedCreateDockWindowFn = void*(__cdecl*)(const char* hostIdUtf8,
                                                   const char* titleUtf8);
using ManagedDestroyDockWindowFn = uint8_t(__cdecl*)(const char* hostIdUtf8);
using ManagedSetHostMarkupFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
                                                  const char* elementIdUtf8,
                                                  const char* markupUtf8);
using ManagedSetHostUiPropertyFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
                                                     const char* elementIdUtf8,
                                                     const char* nameUtf8,
                                                     const char* valueUtf8);
// Runtime UI screens are chosen by game code. The managed host reads the project
// asset, then hands the RML text and its source path to the native shell so
// relative stylesheet links keep resolving against the authoritative file.
using ManagedSetUiDocumentFn = uint8_t(__cdecl*)(const char* rmlUtf8,
                                                 const char* sourcePathUtf8);
using ManagedClearUiDocumentFn = uint8_t(__cdecl*)();
using ManagedSetHostUiDocumentFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
    const char* anchorIdUtf8, const char* rmlUtf8, const char* sourcePathUtf8,
    float width, float height);
using ManagedChooseWorldSavePathFn = uint8_t(__cdecl*)(void* ownerWindow,
                                                        const char* contentRootUtf8,
                                                        char* resultUtf8,
                                                        uint32_t resultCapacity);
using ManagedGetUiSnapshotFn = uint32_t(__cdecl*)(uint64_t layoutRevision,
                                                   uint64_t documentRevision,
                                                   char* resultUtf8,
                                                   uint32_t resultCapacity);
using ManagedUiPointerFn = uint32_t(__cdecl*)(const char* hostIdUtf8,
                                               uint32_t event, int32_t x, int32_t y,
                                               uint32_t button, uint32_t buttons,
                                               uint32_t modifiers, uint32_t pointerId,
                                               uint64_t expectedFrameId,
                                               float wheelX, float wheelY,
                                               const char* expectedElementIdUtf8,
                                               char* resultUtf8,
                                               uint32_t resultCapacity);
using ManagedUiKeyFn = uint32_t(__cdecl*)(const char* hostIdUtf8,
                                           uint32_t event, uint32_t key,
                                           uint32_t modifiers, const char* textUtf8,
                                           uint64_t expectedFrameId,
                                           char* resultUtf8,
                                           uint32_t resultCapacity);
using ManagedReadUiFrameFn = uint32_t(__cdecl*)(uint64_t frameId,
                                                 const char* hostIdUtf8,
                                                 uint8_t* pixels,
                                                 uint32_t pixelCapacity,
                                                 uint32_t* width,
                                                 uint32_t* height);

using ManagedReportStartupProgressFn = void(__cdecl*)(int32_t Percent,
    const char* ModuleUtf8, const char* DetailUtf8);
using ManagedGetUiElementRectFn = uint8_t(__cdecl*)(const char* idUtf8,
                                                    float* x, float* y,
                                                    float* width, float* height);
using ManagedSubmitTimelinePreviewFrameFn = void(__cdecl*)(
    const float* triangles, uint32_t triangleVertices,
    const float* lines, uint32_t lineVertices);
using ManagedCreateEditorWindowFn = void*(__cdecl*)(const char* hostIdUtf8,
                                                     const char* titleUtf8);
using ManagedCreateOwnedDockWindowFn = void*(__cdecl*)(const char* rootIdUtf8,
                                                        const char* hostIdUtf8,
                                                        const char* titleUtf8);
using ManagedDestroyEditorWindowFn = uint8_t(__cdecl*)(const char* rootIdUtf8);
using ManagedGetHostUiElementRectFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
    const char* idUtf8, float* x, float* y, float* width, float* height);
using ManagedSubmitHostViewportFrameFn = void(__cdecl*)(const char* hostIdUtf8,
    const char* kindUtf8, const float* triangles, uint32_t triangleVertices,
    const float* lines, uint32_t lineVertices);
using ManagedEnsureGpuMeshFn = uint8_t(__cdecl*)(const GpuMeshUpload* upload);
using ManagedSubmitGpuSceneFn = uint8_t(__cdecl*)(const GpuSceneFrame* frame);
using ManagedGetRenderStatsFn = uint8_t(__cdecl*)(RenderStats* stats);
using ManagedSetGameplayInputCaptureFn = uint8_t(__cdecl*)(uint8_t enabled);
using ManagedGetGameplayInputCaptureFn = uint8_t(__cdecl*)();
using ManagedSupportsHostGpuSceneFn = uint8_t(__cdecl*)(const char* hostIdUtf8);
using ManagedEnsureHostGpuMeshFn = uint8_t(__cdecl*)(const char* hostIdUtf8, const GpuMeshUpload* upload);
using ManagedSubmitHostGpuSceneFn = uint8_t(__cdecl*)(const char* hostIdUtf8, const char* kindUtf8, const GpuSceneFrame* frame);
using ManagedQueryUiGlyphsFn = uint8_t(__cdecl*)(uint32_t fontRole, float pixelSize,
    const uint32_t* codepoints, uint32_t count, NativeUiGlyphMetric* outMetrics,
    float* outLineHeight, float* outAscender);
using ManagedRegisterUiTextureFn = int32_t(__cdecl*)(const char* uriOrPathUtf8,
    int32_t* outWidth, int32_t* outHeight);
using ManagedSubmitUiCanvasFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
    const char* slotIdUtf8, const NativeUiCanvasBatch* batch);
using ManagedPublishUiSnapshotFn = void(__cdecl*)(const char* hostIdUtf8,
    const char* slotIdUtf8, const char* elementsJsonUtf8);
using ManagedEnsureGpuTextureFn = uint8_t(__cdecl*)(const GpuTextureUpload* upload);
using ManagedEnsureHostGpuTextureFn = uint8_t(__cdecl*)(const char* hostIdUtf8,
    const GpuTextureUpload* upload);
using ManagedAudioGetStatusFn = uint8_t(__cdecl*)(uint32_t* outSampleRate,
    uint32_t* outQueuedFrames);
using ManagedAudioSubmitSamplesFn = uint8_t(__cdecl*)(const float* interleavedStereo,
    uint32_t frameCount);
using ManagedAudioClearFn = void(__cdecl*)();

struct NativeGamepadState
{
    uint32_t Connected = 0;
    uint32_t PacketNumber = 0;
    uint32_t Buttons = 0;
    float LeftStickX = 0.0f;
    float LeftStickY = 0.0f;
    float RightStickX = 0.0f;
    float RightStickY = 0.0f;
    float LeftTrigger = 0.0f;
    float RightTrigger = 0.0f;
    uint32_t Reserved = 0;
};
static_assert(sizeof(NativeGamepadState) == 40, "NativeGamepadState ABI must remain 40 bytes");

using ManagedGetGamepadStateFn = uint8_t(__cdecl*)(uint32_t userIndex,
    NativeGamepadState* outState);
using ManagedSetGamepadVibrationFn = uint8_t(__cdecl*)(uint32_t userIndex,
    float leftMotor, float rightMotor);
using ManagedSetCursorModeFn = uint8_t(__cdecl*)(uint32_t mode);
using ManagedGetCursorModeFn = uint32_t(__cdecl*)();
using ManagedSetWindowModeFn = uint8_t(__cdecl*)(uint32_t mode);
using ManagedGetWindowModeFn = uint32_t(__cdecl*)();

struct NativeUiRectF
{
    float X = 0.0f;
    float Y = 0.0f;
    float Width = 0.0f;
    float Height = 0.0f;
};
static_assert(sizeof(NativeUiRectF) == 16, "NativeUiRectF ABI must remain 16 bytes");

using ManagedSetWindowCaptionRegionsFn = uint8_t(__cdecl*)(
    const char* hostIdUtf8,
    const NativeUiRectF* captionRect,
    const NativeUiRectF* exclusionRects,
    uint32_t exclusionCount);
using ManagedInvokeWindowCommandFn = uint8_t(__cdecl*)(
    const char* hostIdUtf8,
    uint32_t command);
using ManagedGetWindowClientSizeFn = uint8_t(__cdecl*)(
    const char* hostIdUtf8,
    float* outWidth,
    float* outHeight,
    uint8_t* outMaximized);
using ManagedSetUiViewportSlotsFn = uint8_t(__cdecl*)(
    const char* hostIdUtf8,
    const char* slotIdUtf8,
    const char* slotKindsUtf8);

struct ManagedHostApi
{
    uint32_t Version = 29;
    ManagedSetWindowTitleFn SetWindowTitle = nullptr;
    ManagedBeginUiFn BeginUi = nullptr;
    ManagedUiPanelFn UiPanel = nullptr;
    ManagedUiTextFn UiText = nullptr;
    ManagedUiButtonFn UiButton = nullptr;
    ManagedEndUiFn EndUi = nullptr;
    ManagedUiInputFn UiInput = nullptr;
    ManagedSetUiTextFn SetUiText = nullptr;
    ManagedGetViewportRectFn GetViewportRect = nullptr;
    ManagedSubmitViewportFrameFn SubmitViewportFrame = nullptr;
    ManagedSetUiMarkupFn SetUiMarkup = nullptr;
    ManagedSetUiPropertyFn SetUiProperty = nullptr;
    ManagedViewportInputFn ViewportInput = nullptr;
    // Version 7 appends transient native Dock Host operations. Field order is
    // ABI-significant and must match Source/SharpEngine.Editor/Editor/NativeEngineApi.cs.
    ManagedCreateDockWindowFn CreateDockWindow = nullptr;
    ManagedDestroyDockWindowFn DestroyDockWindow = nullptr;
    ManagedSetHostMarkupFn SetHostMarkup = nullptr;
    // Version 8 appends the project-scoped .sworld Save As dialog.
    ManagedChooseWorldSavePathFn ChooseWorldSavePath = nullptr;
    // Version 9 appends live RmlUi observation and input. All calls execute on
    // the Editor thread; returned IDs and JSON never expose native handles.
    ManagedGetUiSnapshotFn GetUiSnapshot = nullptr;
    ManagedUiPointerFn UiPointer = nullptr;
    ManagedUiKeyFn UiKey = nullptr;
    ManagedReadUiFrameFn ReadUiFrame = nullptr;
    // Version 10 appends an optional startup-only callback. Call synchronously
    // during Initialize; never retain it in project state or module contexts.
    ManagedReportStartupProgressFn ReportStartupProgress = nullptr;
    // Version 11 appends the Timeline 3D preview viewport bridge.
    ManagedGetUiElementRectFn GetUiElementRect = nullptr;
    ManagedSubmitTimelinePreviewFrameFn SubmitTimelinePreviewFrame = nullptr;
    // Version 12 appends editor-root ownership and per-host preview rendering.
    ManagedCreateEditorWindowFn CreateEditorWindow = nullptr;
    ManagedCreateOwnedDockWindowFn CreateOwnedDockWindow = nullptr;
    ManagedDestroyEditorWindowFn DestroyEditorWindow = nullptr;
    ManagedGetHostUiElementRectFn GetHostUiElementRect = nullptr;
    ManagedSubmitHostViewportFrameFn SubmitHostViewportFrame = nullptr;
    // Version 13 appends backend-neutral retained GPU scene submission.
    ManagedEnsureGpuMeshFn EnsureGpuMesh = nullptr;
    ManagedSubmitGpuSceneFn SubmitGpuScene = nullptr;
    // Version 14 appends read-only transient render telemetry.
    ManagedGetRenderStatsFn GetRenderStats = nullptr;
    // Version 15 extends the v13 GpuSceneFrame payload with SkyRadiance.
    // Version 16 extends GpuSceneVertex to twelve skin influences (120 bytes).
    // Version 17 appends foreground gameplay focus and bounded relative mouse capture.
    ManagedSetGameplayInputCaptureFn SetGameplayInputCapture = nullptr;
    ManagedGetGameplayInputCaptureFn GetGameplayInputCapture = nullptr;
    // Version 18 appends host-scoped RCSS property updates so live design gestures
    // can move an element without replacing the markup that owns its identity.
    ManagedSetHostUiPropertyFn SetHostUiProperty = nullptr;
    // Version 19 appends code-driven runtime UI screens for the Game target.
    ManagedSetUiDocumentFn SetUiDocument = nullptr;
    ManagedClearUiDocumentFn ClearUiDocument = nullptr;
    // Version 20 appends independent native documents inside Editor preview panes.
    ManagedSetHostUiDocumentFn SetHostUiDocument = nullptr;
    // Version 21 exposes native layout measurements for unit-preserving UI authoring.
    uint32_t(__cdecl* GetHostUiElementLayout)(const char*, const char*, char*, uint32_t) = nullptr;
    // Version 22 appends host-scoped retained GPU scene capability and submission for generic 3D viewports.
    ManagedSupportsHostGpuSceneFn SupportsHostGpuScene = nullptr;
    ManagedEnsureHostGpuMeshFn EnsureHostGpuMesh = nullptr;
    ManagedSubmitHostGpuSceneFn SubmitHostGpuScene = nullptr;
    // Version 23 appends FreeType glyph atlas queries, texture registration, retained UI canvas batches, and host snapshots.
    ManagedQueryUiGlyphsFn QueryUiGlyphs = nullptr;
    ManagedRegisterUiTextureFn RegisterUiTexture = nullptr;
    ManagedSubmitUiCanvasFn SubmitUiCanvas = nullptr;
    ManagedPublishUiSnapshotFn PublishUiSnapshot = nullptr;
    // Version 24 extends GpuScene ABI with UVs/tangents, PBR material maps, directional shadows, point/spot lights, and GPU textures.
    ManagedEnsureGpuTextureFn EnsureGpuTexture = nullptr;
    ManagedEnsureHostGpuTextureFn EnsureHostGpuTexture = nullptr;
    // Version 25 appends push-based native audio output ring buffer hooks.
    ManagedAudioGetStatusFn AudioGetStatus = nullptr;
    ManagedAudioSubmitSamplesFn AudioSubmitSamples = nullptr;
    ManagedAudioClearFn AudioClear = nullptr;
    // Version 26 extends GpuSceneFrame with sky dome and fog environment fields
    // and adds blend/unlit MaterialFlags.
    // Version 27 appends XInput gamepad polling/rumble, cursor mode control
    // (0=Normal, 1=Hidden, 2=Locked), and borderless fullscreen window mode
    // (0=Windowed, 1=BorderlessFullscreen).
    ManagedGetGamepadStateFn GetGamepadState = nullptr;
    ManagedSetGamepadVibrationFn SetGamepadVibration = nullptr;
    ManagedSetCursorModeFn SetCursorMode = nullptr;
    ManagedGetCursorModeFn GetCursorMode = nullptr;
    ManagedSetWindowModeFn SetWindowMode = nullptr;
    ManagedGetWindowModeFn GetWindowMode = nullptr;
    // Version 28 extends GpuSceneDraw (224B) with EmissiveColor/EmissiveIntensity
    // and GpuSceneFrame (360B) with HDR post-processing (SSAO, Bloom, ToneMapping, IBL).
    // Version 29 appends zero-RmlUi NativeWindowShell chrome commands, client size,
    // borderless WM_NCHITTEST caption regions, and interleaved 3D ViewportSlot kinds.
    ManagedSetWindowCaptionRegionsFn SetWindowCaptionRegions = nullptr;
    ManagedInvokeWindowCommandFn InvokeWindowCommand = nullptr;
    ManagedGetWindowClientSizeFn GetWindowClientSize = nullptr;
    ManagedSetUiViewportSlotsFn SetUiViewportSlots = nullptr;
};
static_assert(sizeof(ManagedHostApi) == 496, "ManagedHostApi v29 ABI must remain 496 bytes");

// Resolved from a root .sharpproject manifest. User Module loading remains in
// the engine-owned managed bootstrap; native code resolves only project/engine roots.
struct ManagedProjectSelection
{
    std::filesystem::path ProjectManifest;
    std::filesystem::path ProjectRoot;
    std::filesystem::path EngineRoot;
};

bool ResolveManagedProject(const std::filesystem::path& projectManifest,
                           ManagedProjectSelection& selection);

// The native host owns the .NET runtime lifetime. The managed side only sees
// the small, POD-shaped calls exposed by this class.
class ManagedHost
{
public:
    ManagedHost() = default;
    ~ManagedHost();

    ManagedHost(const ManagedHost&) = delete;
    ManagedHost& operator=(const ManagedHost&) = delete;

    bool Initialize(const std::wstring& runtimeConfigPath,
                    const std::wstring& assemblyPath,
                    const std::wstring& entryPointTypeName = {});
    bool Start(void* windowHandle,
               uint32_t width,
               uint32_t height,
               const ManagedHostApi* api);
    void Update(float deltaSeconds);
    void PointerDown(void* windowHandle, int32_t x, int32_t y,
                     uint32_t button);
    void InvokeUiAction(const char* actionUtf8);
    void ViewportInput(void* windowHandle, int32_t x, int32_t y,
                       uint32_t event, uint32_t buttons, int32_t wheelDelta);
    void ViewportKey(uint32_t key, uint8_t pressed, uint8_t viewportFocused);
    void InputEvent(const char* hostIdUtf8, uint32_t eventKind, uint32_t code,
                    int32_t x, int32_t y, float valueX, float valueY,
                    uint32_t buttons, uint32_t modifiers,
                    uint8_t uiHandled, uint8_t viewportFocused);
    uint32_t UiCanvasPointer(const char* hostIdUtf8, const char* slotIdUtf8,
                             uint32_t eventKind, int32_t x, int32_t y,
                             uint32_t button, uint32_t buttons, uint32_t modifiers,
                             float wheelX, float wheelY, const char* expectedElementIdUtf8,
                             uint8_t* outAccepted, uint8_t* outHandled,
                             char* resultUtf8, uint32_t resultCapacity);
    uint32_t UiCanvasKey(const char* hostIdUtf8, const char* slotIdUtf8,
                         uint32_t eventKind, uint32_t keyCode, uint32_t modifiers,
                         const char* textUtf8, uint8_t* outAccepted, uint8_t* outHandled,
                         char* resultUtf8, uint32_t resultCapacity);
    // Runs the embedded MCP stdio transport. The managed entry point owns
    // JSON-RPC dispatch so the same serialized scene/asset model is exposed
    // to AI clients without desktop automation.
    int RunMcp();
    void Shutdown();

    bool IsInitialized() const { return RuntimeContext != nullptr; }

private:
    void ResetRuntime();

    void* HostFxrModule = nullptr;
    void* RuntimeContext = nullptr;
    void* LoadAssemblyAndGetFunctionPointerFunction = nullptr;

    void* ManagedInitializeFunction = nullptr;
    void* ManagedUpdateFunction = nullptr;
    void* ManagedShutdownFunction = nullptr;
    void* ManagedPointerDownFunction = nullptr;
    void* ManagedInvokeUiActionFunction = nullptr;
    void* ManagedViewportInputFunction = nullptr;
    void* ManagedViewportKeyFunction = nullptr;
    void* ManagedInputEventFunction = nullptr;
    void* ManagedRunMcpFunction = nullptr;
    void* ManagedUiCanvasPointerFunction = nullptr;
    void* ManagedUiCanvasKeyFunction = nullptr;
};

