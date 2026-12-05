#include "GameUiShell.h"
#include "NativeUiCanvas.h"
#include "UiFontAtlas.h"
#include "../Logging/EngineLog.h"
#include "../RenderCore/Private/RenderBackend.h"

#include <windowsx.h>
#include <imm.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <deque>
#include <iomanip>
#include <sstream>
#include <vector>

#pragma comment(lib, "imm32.lib")

namespace
{
    std::string QuoteJson(std::string_view Value)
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

    uint32_t ReadModifiers()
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
}

struct GameUiShell::Impl
{
    struct Frame
    {
        uint64_t Id = 0;
        uint64_t Revision = 0;
        uint32_t Width = 0;
        uint32_t Height = 0;
        std::vector<unsigned char> Pixels;
    };

    HWND Window = nullptr;
    std::filesystem::path Root;
    Rml::RenderInterface* Renderer = nullptr;
    uint32_t Width = 1280;
    uint32_t Height = 720;
    NativeUiCanvasSurface Canvas;
    uint64_t FrameId = 0;
    uint64_t StateRevision = 0;
    std::string Semantic;
    std::deque<Frame> PinnedFrames;
    std::function<bool()> Present;
    std::function<void(UINT, WPARAM, LPARAM)> Input;
    std::function<void(const char*, const char*)> ActionHandler;
    GameUiShell::PointerCallback PointerDispatch;
    GameUiShell::KeyCallback KeyDispatch;
    uint32_t Buttons = 0;
    int InjectedModifiers = -1;
    wchar_t PendingHighSurrogate = 0;

    const Frame* FindFrame(uint64_t Id) const
    {
        for (const auto& Entry : PinnedFrames)
        {
            if (Entry.Id == Id)
            {
                return &Entry;
            }
        }
        return nullptr;
    }

    bool PinFrame(bool ForcePresentation = false)
    {
        if (!ForcePresentation && FindFrame(FrameId))
        {
            return true;
        }
        auto* Backend = GetActiveRenderBackend();
        if (!Backend || !Present)
        {
            return false;
        }
        Backend->RequestReadback();
        if (!Present())
        {
            return false;
        }
        Frame Entry;
        Entry.Id = FrameId;
        Entry.Revision = StateRevision;
        if (!FrameId || !Backend || !Backend->ReadPixels(Entry.Pixels, Entry.Width, Entry.Height))
        {
            return false;
        }
        PinnedFrames.push_back(std::move(Entry));
        while (PinnedFrames.size() > 8)
        {
            PinnedFrames.pop_front();
        }
        return true;
    }

    std::string Failure(const char* Code, const char* Field, const char* Expected, std::string_view Actual, bool Retryable = true) const
    {
        return "{\"accepted\":false,\"frameId\":" + std::to_string(FrameId) +
            ",\"beforeStateRevision\":" + std::to_string(StateRevision) +
            ",\"afterStateRevision\":" + std::to_string(StateRevision) +
            ",\"diagnostics\":[{\"code\":" + QuoteJson(Code) +
            ",\"severity\":\"error\",\"objectId\":\"game\",\"fieldPath\":" + QuoteJson(Field) +
            ",\"expected\":" + QuoteJson(Expected) + ",\"actual\":" + QuoteJson(Actual) +
            ",\"stateRevision\":" + std::to_string(StateRevision) + ",\"retryable\":" +
            (Retryable ? "true" : "false") + "}]}";
    }

    std::string BuildDefaultSemantic() const
    {
        return "{\"hostId\":\"game\",\"rootId\":\"game\",\"kind\":\"runtime\",\"bounds\":{\"x\":0,\"y\":0,\"width\":" +
            std::to_string(Width) + ",\"height\":" + std::to_string(Height) +
            "},\"contentScale\":1,\"visible\":true,\"focusedElementId\":null,\"hoveredElementId\":null,\"elements\":[]}";
    }

    bool CallPointer(
        uint32_t EventKind,
        int32_t X,
        int32_t Y,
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
        if (!PointerDispatch)
        {
            return false;
        }
        std::vector<char> Buffer(4096, '\0');
        const std::string Expected(ExpectedElementId);
        const uint32_t Required = PointerDispatch(
            "game",
            "main",
            EventKind,
            X,
            Y,
            Button,
            ButtonMask,
            Modifiers,
            WheelX,
            WheelY,
            Expected.c_str(),
            &OutAccepted,
            &OutHandled,
            Buffer.data(),
            static_cast<uint32_t>(Buffer.size()));
        if (Required > Buffer.size())
        {
            Buffer.assign(Required + 1, '\0');
            PointerDispatch(
                "game",
                "main",
                EventKind,
                X,
                Y,
                Button,
                ButtonMask,
                Modifiers,
                WheelX,
                WheelY,
                Expected.c_str(),
                &OutAccepted,
                &OutHandled,
                Buffer.data(),
                static_cast<uint32_t>(Buffer.size()));
        }
        OutFragment = Buffer.data();
        return true;
    }

    bool CallKey(
        uint32_t EventKind,
        uint32_t KeyCode,
        uint32_t Modifiers,
        std::string_view Text,
        uint8_t& OutAccepted,
        uint8_t& OutHandled,
        std::string& OutFragment)
    {
        OutAccepted = 0;
        OutHandled = 0;
        if (!KeyDispatch)
        {
            return false;
        }
        std::vector<char> Buffer(4096, '\0');
        const std::string TextCopy(Text);
        const uint32_t Required = KeyDispatch(
            "game",
            "main",
            EventKind,
            KeyCode,
            Modifiers,
            TextCopy.c_str(),
            &OutAccepted,
            &OutHandled,
            Buffer.data(),
            static_cast<uint32_t>(Buffer.size()));
        if (Required > Buffer.size())
        {
            Buffer.assign(Required + 1, '\0');
            KeyDispatch(
                "game",
                "main",
                EventKind,
                KeyCode,
                Modifiers,
                TextCopy.c_str(),
                &OutAccepted,
                &OutHandled,
                Buffer.data(),
                static_cast<uint32_t>(Buffer.size()));
        }
        OutFragment = Buffer.data();
        return true;
    }
};

GameUiShell::GameUiShell() = default;

GameUiShell::~GameUiShell()
{
    Shutdown();
}

bool GameUiShell::Initialize(
    HWND Window,
    const std::filesystem::path& Root,
    Rml::RenderInterface* Renderer,
    uint32_t Width,
    uint32_t Height)
{
    if (State || !Renderer || Width == 0 || Height == 0)
    {
        return false;
    }
    State = std::make_unique<Impl>();
    State->Window = Window;
    State->Root = Root;
    State->Renderer = Renderer;
    State->Width = Width;
    State->Height = Height;
    UiFontAtlas::Shared().Initialize();
    EngineLog::Info("UiCanvas", "Game UI initialized (native 2D canvas)");
    return true;
}

void GameUiShell::Shutdown()
{
    if (!State)
    {
        return;
    }
    State->Canvas.ReleaseResources(State->Renderer);
    State.reset();
}

bool GameUiShell::SetCanvasBatch(const NativeUiCanvasBatch* Batch)
{
    if (!State)
    {
        return false;
    }
    State->Canvas.SetBatch(Batch);
    return true;
}

bool GameUiShell::ClearCanvas()
{
    if (!State)
    {
        return false;
    }
    State->Canvas.Clear();
    if (!State->Semantic.empty())
    {
        State->Semantic.clear();
        ++State->StateRevision;
    }
    return true;
}

void GameUiShell::PublishSnapshot(std::string_view SemanticJson)
{
    if (!State)
    {
        return;
    }
    if (State->Semantic != SemanticJson)
    {
        State->Semantic.assign(SemanticJson.data(), SemanticJson.size());
        ++State->StateRevision;
    }
}

bool GameUiShell::HasDocument() const
{
    return State && State->Canvas.HasBatch();
}

void GameUiShell::Update(uint32_t Width, uint32_t Height)
{
    if (!State)
    {
        return;
    }
    State->Width = Width;
    State->Height = Height;
}

void GameUiShell::Render()
{
    if (!State || !State->Renderer)
    {
        return;
    }
    State->Canvas.Render(State->Renderer, 0.0f, 0.0f);
}

bool GameUiShell::HandleMessage(UINT Message, WPARAM WParam, LPARAM LParam, bool GameplayCaptured)
{
    if (!State)
    {
        return false;
    }
    auto& S = *State;
    if (S.InjectedModifiers >= 0)
    {
        return false;
    }
    const uint32_t Modifiers = ReadModifiers();

    if (Message == WM_LBUTTONUP && GameplayCaptured)
    {
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        const int32_t X = static_cast<int32_t>(static_cast<short>(LOWORD(LParam)));
        const int32_t Y = static_cast<int32_t>(static_cast<short>(HIWORD(LParam)));
        S.CallPointer(2, X, Y, 1, 0, Modifiers, 0.0f, 0.0f, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_MOUSEMOVE)
    {
        const int32_t X = static_cast<int32_t>(static_cast<short>(LOWORD(LParam)));
        const int32_t Y = static_cast<int32_t>(static_cast<short>(HIWORD(LParam)));
        const uint32_t Mask = static_cast<uint32_t>(WParam) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON);
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        S.CallPointer(0, X, Y, 0, Mask, Modifiers, 0.0f, 0.0f, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_LBUTTONDOWN || Message == WM_RBUTTONDOWN || Message == WM_MBUTTONDOWN ||
        Message == WM_LBUTTONDBLCLK || Message == WM_RBUTTONDBLCLK || Message == WM_MBUTTONDBLCLK)
    {
        const int32_t X = static_cast<int32_t>(static_cast<short>(LOWORD(LParam)));
        const int32_t Y = static_cast<int32_t>(static_cast<short>(HIWORD(LParam)));
        const uint32_t Button = (Message == WM_LBUTTONDOWN || Message == WM_LBUTTONDBLCLK) ? 1u :
            (Message == WM_RBUTTONDOWN || Message == WM_RBUTTONDBLCLK) ? 2u : 3u;
        const uint32_t Mask = static_cast<uint32_t>(WParam) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON);
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        S.CallPointer(1, X, Y, Button, Mask, Modifiers, 0.0f, 0.0f, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_LBUTTONUP || Message == WM_RBUTTONUP || Message == WM_MBUTTONUP)
    {
        const int32_t X = static_cast<int32_t>(static_cast<short>(LOWORD(LParam)));
        const int32_t Y = static_cast<int32_t>(static_cast<short>(HIWORD(LParam)));
        const uint32_t Button = Message == WM_LBUTTONUP ? 1u : Message == WM_RBUTTONUP ? 2u : 3u;
        const uint32_t Mask = static_cast<uint32_t>(WParam) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON);
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        S.CallPointer(2, X, Y, Button, Mask, Modifiers, 0.0f, 0.0f, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_MOUSEWHEEL || Message == WM_MOUSEHWHEEL)
    {
        POINT Pt{GET_X_LPARAM(LParam), GET_Y_LPARAM(LParam)};
        if (S.Window)
        {
            ScreenToClient(S.Window, &Pt);
        }
        const float Delta = static_cast<float>(GET_WHEEL_DELTA_WPARAM(WParam)) / static_cast<float>(WHEEL_DELTA);
        const float WheelX = Message == WM_MOUSEHWHEEL ? Delta : 0.0f;
        const float WheelY = Message == WM_MOUSEWHEEL ? -Delta : 0.0f;
        const uint32_t Mask = static_cast<uint32_t>(LOWORD(WParam)) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON);
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        S.CallPointer(4, Pt.x, Pt.y, 0, Mask, Modifiers, WheelX, WheelY, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_KEYDOWN || Message == WM_SYSKEYDOWN || Message == WM_KEYUP || Message == WM_SYSKEYUP)
    {
        const uint32_t EventKind = (Message == WM_KEYDOWN || Message == WM_SYSKEYDOWN) ? 0u : 1u;
        uint8_t Accepted = 0;
        uint8_t Handled = 0;
        std::string Unused;
        S.CallKey(EventKind, static_cast<uint32_t>(WParam), Modifiers, "", Accepted, Handled, Unused);
        return Handled != 0;
    }

    if (Message == WM_CHAR)
    {
        const wchar_t Ch = static_cast<wchar_t>(WParam);
        if (IS_HIGH_SURROGATE(Ch))
        {
            S.PendingHighSurrogate = Ch;
            return true;
        }
        std::wstring Wide;
        if (IS_LOW_SURROGATE(Ch) && S.PendingHighSurrogate != 0)
        {
            Wide.push_back(S.PendingHighSurrogate);
            Wide.push_back(Ch);
            S.PendingHighSurrogate = 0;
        }
        else
        {
            S.PendingHighSurrogate = 0;
            if (Ch >= 0x20 && Ch != 0x7F)
            {
                Wide.push_back(Ch);
            }
        }
        if (!Wide.empty())
        {
            const auto Utf8 = WideToUtf8(Wide);
            uint8_t Accepted = 0;
            uint8_t Handled = 0;
            std::string Unused;
            S.CallKey(2, 0, Modifiers, Utf8, Accepted, Handled, Unused);
            return Handled != 0;
        }
        return false;
    }

    if (Message == WM_IME_COMPOSITION && (LParam & GCS_RESULTSTR) != 0 && S.Window)
    {
        const HIMC Imc = ImmGetContext(S.Window);
        if (Imc)
        {
            const LONG ByteLen = ImmGetCompositionStringW(Imc, GCS_RESULTSTR, nullptr, 0);
            if (ByteLen > 0)
            {
                std::wstring Result(static_cast<size_t>(ByteLen) / sizeof(wchar_t), L'\0');
                ImmGetCompositionStringW(Imc, GCS_RESULTSTR, Result.data(), static_cast<DWORD>(ByteLen));
                const auto Utf8 = WideToUtf8(Result);
                if (!Utf8.empty())
                {
                    uint8_t Accepted = 0;
                    uint8_t Handled = 0;
                    std::string Unused;
                    S.CallKey(2, 0, Modifiers, Utf8, Accepted, Handled, Unused);
                }
            }
            ImmReleaseContext(S.Window, Imc);
            return true;
        }
    }

    return false;
}

bool GameUiShell::IsFocused() const
{
    if (!State || State->Semantic.empty())
    {
        return false;
    }
    return State->Semantic.find("\"focusedElementId\":null") == std::string::npos;
}

uint32_t GameUiShell::InputModifiers(uint32_t NativeModifiers) const
{
    if (State && State->InjectedModifiers >= 0)
    {
        return static_cast<uint32_t>(State->InjectedModifiers);
    }
    return NativeModifiers;
}

void GameUiShell::SetPresentHandler(std::function<bool()> Handler)
{
    if (State)
    {
        State->Present = std::move(Handler);
    }
}

void GameUiShell::SetInputHandler(std::function<void(UINT, WPARAM, LPARAM)> Handler)
{
    if (State)
    {
        State->Input = std::move(Handler);
    }
}

void GameUiShell::SetActionHandler(std::function<void(const char*, const char*)> Handler)
{
    if (State)
    {
        State->ActionHandler = std::move(Handler);
    }
}

void GameUiShell::SetPointerCallback(PointerCallback Handler)
{
    if (State)
    {
        State->PointerDispatch = std::move(Handler);
    }
}

void GameUiShell::SetKeyCallback(KeyCallback Handler)
{
    if (State)
    {
        State->KeyDispatch = std::move(Handler);
    }
}

void GameUiShell::CommitPresentation()
{
    if (!State)
    {
        return;
    }
    auto* Backend = GetActiveRenderBackend();
    if (!Backend || !Backend->WasPresented())
    {
        return;
    }
    ++State->FrameId;
}

std::string GameUiShell::DescribeUi(uint64_t LayoutRevision, uint64_t DocumentRevision)
{
    if (!State)
    {
        return "{}";
    }
    auto& S = *State;
    if (!S.PinFrame())
    {
        return S.Failure("UI_SNAPSHOT_UNAVAILABLE", "frameId", "a completed presentation", "none");
    }
    const std::string HostEntry = S.Semantic.empty() ? S.BuildDefaultSemantic() : S.Semantic;
    return "{\"schemaVersion\":1,\"context\":\"runtime\",\"stateRevision\":" + std::to_string(S.StateRevision) +
        ",\"layoutRevision\":" + std::to_string(LayoutRevision) +
        ",\"documentRevision\":" + std::to_string(DocumentRevision) +
        ",\"frameId\":" + std::to_string(S.FrameId) +
        ",\"hosts\":[" + HostEntry + "],\"diagnostics\":[]}";
}

std::string GameUiShell::PointerInput(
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
    if (!State)
    {
        return "{}";
    }
    auto& S = *State;
    if (HostId != "game")
    {
        return S.Failure("UI_HOST_NOT_FOUND", "hostId", "game", HostId);
    }
    const auto* Frame = S.FindFrame(ExpectedFrameId);
    if (!Frame || (Frame->Revision != S.StateRevision && ExpectedElementId.empty()))
    {
        return S.Failure("UI_FRAME_STALE", "expectedFrameId", "a retained frame", std::to_string(ExpectedFrameId));
    }
    if (Frame->Width != S.Width || Frame->Height != S.Height)
    {
        return S.Failure("UI_FRAME_STALE", "expectedFrameId", "unchanged host dimensions", "resized");
    }
    if (X < 0 || Y < 0 || X >= static_cast<int32_t>(S.Width) || Y >= static_cast<int32_t>(S.Height))
    {
        return S.Failure("UI_COORDINATE_OUT_OF_BOUNDS", "x,y", "host-local bounds",
            std::to_string(X) + "," + std::to_string(Y));
    }
    const uint32_t Bit = Button == 1 ? MK_LBUTTON : Button == 2 ? MK_RBUTTON : Button == 3 ? MK_MBUTTON : 0;
    if (PointerId != 0 || Event > 4 || Modifiers > 7 ||
        (Event == 1 && (!Bit || (S.Buttons & Bit) != 0)) ||
        (Event == 2 && (!Bit || (S.Buttons & Bit) == 0)) ||
        (Event != 1 && Event != 2 && Button != 0) ||
        !std::isfinite(WheelX) || !std::isfinite(WheelY) ||
        (Event != 4 && (WheelX != 0.0f || WheelY != 0.0f)))
    {
        return S.Failure("UI_POINTER_SEQUENCE_INVALID", "event", "a valid pointer sequence", std::to_string(Event));
    }

    uint32_t NextButtons = Buttons | S.Buttons;
    if (Event == 1)
    {
        NextButtons |= Bit;
    }
    else if (Event == 2)
    {
        NextButtons &= ~Bit;
    }
    else if (Event == 3)
    {
        NextButtons = 0;
    }

    const uint64_t Before = S.StateRevision;
    uint8_t Accepted = 0;
    uint8_t Handled = 0;
    std::string Fragment;
    if (!S.CallPointer(Event, X, Y, Button, NextButtons, Modifiers, WheelX, WheelY, ExpectedElementId, Accepted, Handled, Fragment))
    {
        return S.Failure("UI_INPUT_UNAVAILABLE", "pointer", "managed UI input handler", "none");
    }
    if (!Accepted)
    {
        NativeUiRejection Rejection;
        if (TryParseNativeUiRejection(Fragment, Rejection))
        {
            return S.Failure(
                Rejection.Code.c_str(),
                Rejection.Field.c_str(),
                Rejection.Expected.c_str(),
                Rejection.Actual,
                Rejection.Retryable);
        }
        return S.Failure("UI_TARGET_CHANGED", "expectedElementId", "the current hit target", Fragment);
    }

    if (Event == 1)
    {
        S.Buttons |= Bit;
    }
    else if (Event == 2)
    {
        S.Buttons &= ~Bit;
    }
    else if (Event == 3)
    {
        S.Buttons = 0;
        if (S.Window)
        {
            ReleaseCapture();
        }
    }

    if (S.Input && !Handled)
    {
        S.InjectedModifiers = static_cast<int>(Modifiers);
        if (Event == 1)
        {
            S.Input(Button == 1 ? WM_LBUTTONDOWN : Button == 2 ? WM_RBUTTONDOWN : WM_MBUTTONDOWN, S.Buttons, MAKELPARAM(X, Y));
        }
        else if (Event == 2)
        {
            S.Input(Button == 1 ? WM_LBUTTONUP : Button == 2 ? WM_RBUTTONUP : WM_MBUTTONUP, S.Buttons, MAKELPARAM(X, Y));
        }
        S.InjectedModifiers = -1;
    }

    if (!S.PinFrame(true))
    {
        return S.Failure("UI_RENDER_UNAVAILABLE", "frameId", "a completed presentation", "unavailable");
    }
    return "{\"accepted\":true,\"frameId\":" + std::to_string(S.FrameId) +
        ",\"beforeStateRevision\":" + std::to_string(Before) +
        ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
        (Fragment.empty() ? std::string{} : "," + Fragment) +
        ",\"diagnostics\":[]}";
}

std::string GameUiShell::KeyInput(
    std::string_view HostId,
    uint32_t Event,
    uint32_t Key,
    uint32_t Modifiers,
    std::string_view Text,
    uint64_t ExpectedFrameId)
{
    if (!State)
    {
        return "{}";
    }
    auto& S = *State;
    if (HostId != "game")
    {
        return S.Failure("UI_HOST_NOT_FOUND", "hostId", "game", HostId);
    }
    const auto* Frame = S.FindFrame(ExpectedFrameId);
    if (!Frame || Frame->Revision != S.StateRevision)
    {
        return S.Failure("UI_FRAME_STALE", "expectedFrameId", "current stateRevision", std::to_string(ExpectedFrameId));
    }
    if (Event > 2 || Modifiers > 7 || Key > 255)
    {
        return S.Failure("UI_KEY_SEQUENCE_INVALID", "event,key", "a supported key event", std::to_string(Event));
    }

    const uint64_t Before = S.StateRevision;
    uint8_t Accepted = 0;
    uint8_t Handled = 0;
    std::string Fragment;
    if (!S.CallKey(Event, Key, Modifiers, Text, Accepted, Handled, Fragment))
    {
        return S.Failure("UI_INPUT_UNAVAILABLE", "key", "managed UI input handler", "none");
    }
    if (!Accepted)
    {
        NativeUiRejection Rejection;
        if (TryParseNativeUiRejection(Fragment, Rejection))
        {
            return S.Failure(
                Rejection.Code.c_str(),
                Rejection.Field.c_str(),
                Rejection.Expected.c_str(),
                Rejection.Actual,
                Rejection.Retryable);
        }
        return S.Failure("UI_TARGET_NOT_INTERACTIVE", "focus", "a focused element", "none", false);
    }

    if (!S.PinFrame(true))
    {
        return S.Failure("UI_RENDER_UNAVAILABLE", "frameId", "a completed presentation", "unavailable");
    }
    return "{\"accepted\":true,\"frameId\":" + std::to_string(S.FrameId) +
        ",\"beforeStateRevision\":" + std::to_string(Before) +
        ",\"afterStateRevision\":" + std::to_string(S.StateRevision) +
        (Fragment.empty() ? std::string{} : "," + Fragment) +
        ",\"diagnostics\":[]}";
}

uint32_t GameUiShell::ReadFrame(
    uint64_t FrameId,
    std::string_view HostId,
    unsigned char* Pixels,
    uint32_t Capacity,
    uint32_t& Width,
    uint32_t& Height) const
{
    Width = 0;
    Height = 0;
    if (!State)
    {
        return 0;
    }
    const auto* Frame = State->FindFrame(FrameId);
    if (!Frame || HostId != "game" || Frame->Pixels.size() > UINT32_MAX)
    {
        return 0;
    }
    Width = Frame->Width;
    Height = Frame->Height;
    const auto Required = static_cast<uint32_t>(Frame->Pixels.size());
    if (Pixels && Capacity >= Required)
    {
        std::memcpy(Pixels, Frame->Pixels.data(), Required);
    }
    return Required;
}
