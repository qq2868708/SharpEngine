using System.Runtime.InteropServices;
using System.Text;
using SharpEngine.UI;

namespace SharpEngine.Interop;

internal enum NativeWindowCommand : uint
{
    Minimize = 0,
    MaximizeOrRestore = 1,
    Close = 2,
    Focus = 3,
}

internal delegate bool NativeUiPointerHandler(
    string HostId,
    string SlotId,
    uint EventKind,
    int X,
    int Y,
    uint Button,
    uint Buttons,
    uint Modifiers,
    float WheelX,
    float WheelY,
    string ExpectedElementId,
    out bool Handled,
    out string ResultFragment);

internal delegate bool NativeUiKeyHandler(
    string HostId,
    string SlotId,
    uint EventKind,
    uint KeyCode,
    uint Modifiers,
    string TextUtf8,
    out bool Handled,
    out string ResultFragment);

internal static unsafe class NativeUiBridge
{
    private static delegate* unmanaged[Cdecl]<uint, float, uint*, uint, nint, float*, float*, byte> QueryUiGlyphsFn;
    private static delegate* unmanaged[Cdecl]<byte*, int*, int*, int> RegisterUiTextureFn;
    private static delegate* unmanaged[Cdecl]<byte*, byte*, nint, byte> SubmitUiCanvasFn;
    private static delegate* unmanaged[Cdecl]<byte*, byte*, byte*, void> PublishUiSnapshotFn;
    private static delegate* unmanaged[Cdecl]<byte*, NativeUiRectF*, NativeUiRectF*, uint, byte> SetWindowCaptionRegionsFn;
    private static delegate* unmanaged[Cdecl]<byte*, uint, byte> InvokeWindowCommandFn;
    private static delegate* unmanaged[Cdecl]<byte*, float*, float*, byte*, byte> GetWindowClientSizeFn;
    private static delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte> SetUiViewportSlotsFn;
    private static NativeUiPointerHandler? PointerHandler;
    private static NativeUiKeyHandler? KeyHandler;

    internal static bool HasCanvasApi
    {
        get
        {
            return SubmitUiCanvasFn != null;
        }
    }

    internal static bool HasFontApi
    {
        get
        {
            return QueryUiGlyphsFn != null;
        }
    }

    internal static bool HasWindowShellApi
    {
        get
        {
            return InvokeWindowCommandFn != null && GetWindowClientSizeFn != null;
        }
    }

    internal static void Attach(nint TableAddress)
    {
        QueryUiGlyphsFn = null;
        RegisterUiTextureFn = null;
        SubmitUiCanvasFn = null;
        PublishUiSnapshotFn = null;
        SetWindowCaptionRegionsFn = null;
        InvokeWindowCommandFn = null;
        GetWindowClientSizeFn = null;
        SetUiViewportSlotsFn = null;
        if (TableAddress == 0)
        {
            return;
        }
        var Api = (NativeEngineApiTable*)TableAddress;
        if (Api->Version >= 23)
        {
            QueryUiGlyphsFn = Api->QueryUiGlyphs;
            RegisterUiTextureFn = Api->RegisterUiTexture;
            SubmitUiCanvasFn = Api->SubmitUiCanvas;
            PublishUiSnapshotFn = Api->PublishUiSnapshot;
        }
        if (Api->Version >= 29)
        {
            SetWindowCaptionRegionsFn = Api->SetWindowCaptionRegions;
            InvokeWindowCommandFn = Api->InvokeWindowCommand;
            GetWindowClientSizeFn = Api->GetWindowClientSize;
            SetUiViewportSlotsFn = Api->SetUiViewportSlots;
        }
    }

    internal static void SetInputHandlers(NativeUiPointerHandler? Pointer, NativeUiKeyHandler? Key)
    {
        PointerHandler = Pointer;
        KeyHandler = Key;
    }

    internal static bool TryQueryGlyphs(
        uint FontRole,
        float PixelSize,
        ReadOnlySpan<uint> Codepoints,
        Span<NativeUiGlyphMetric> OutMetrics,
        out float LineHeight,
        out float Ascender)
    {
        LineHeight = PixelSize * 1.25f;
        Ascender = PixelSize * 0.85f;
        if (QueryUiGlyphsFn == null || Codepoints.Length == 0 || OutMetrics.Length < Codepoints.Length)
        {
            return false;
        }
        float LineH = LineHeight;
        float Asc = Ascender;
        byte Ok;
        fixed (uint* CpPtr = Codepoints)
        fixed (NativeUiGlyphMetric* OutPtr = OutMetrics)
        {
            Ok = QueryUiGlyphsFn(FontRole, PixelSize, CpPtr, (uint)Codepoints.Length, (nint)OutPtr, &LineH, &Asc);
        }
        if (Ok == 0)
        {
            return false;
        }
        LineHeight = LineH;
        Ascender = Asc;
        return true;
    }

    internal static int RegisterTexture(string AssetUriOrPath, out int Width, out int Height)
    {
        Width = 0;
        Height = 0;
        if (RegisterUiTextureFn == null || string.IsNullOrWhiteSpace(AssetUriOrPath))
        {
            return 0;
        }
        var KeyBytes = Encoding.UTF8.GetBytes(AssetUriOrPath + '\0');
        int W = 0;
        int H = 0;
        int Id;
        fixed (byte* KeyPtr = KeyBytes)
        {
            Id = RegisterUiTextureFn(KeyPtr, &W, &H);
        }
        Width = W;
        Height = H;
        return Id;
    }

    internal static bool SubmitCanvas(string HostId, string SlotId, NativeUiCanvasBatch* Batch)
    {
        if (SubmitUiCanvasFn == null || string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(SlotId))
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        var SlotBytes = Encoding.UTF8.GetBytes(SlotId + '\0');
        fixed (byte* HostPtr = HostBytes)
        fixed (byte* SlotPtr = SlotBytes)
        {
            return SubmitUiCanvasFn(HostPtr, SlotPtr, (nint)Batch) != 0;
        }
    }

    internal static void PublishSnapshot(string HostId, string SlotId, string SnapshotJson)
    {
        if (PublishUiSnapshotFn == null || string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(SlotId))
        {
            return;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        var SlotBytes = Encoding.UTF8.GetBytes(SlotId + '\0');
        var JsonBytes = Encoding.UTF8.GetBytes(SnapshotJson + '\0');
        fixed (byte* HostPtr = HostBytes)
        fixed (byte* SlotPtr = SlotBytes)
        fixed (byte* JsonPtr = JsonBytes)
        {
            PublishUiSnapshotFn(HostPtr, SlotPtr, JsonPtr);
        }
    }

    internal static bool SetWindowCaptionRegions(
        string HostId,
        UiRect? CaptionRect,
        ReadOnlySpan<UiRect> ExclusionRects)
    {
        if (SetWindowCaptionRegionsFn == null || string.IsNullOrWhiteSpace(HostId))
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        NativeUiRectF NativeCaption = default;
        NativeUiRectF* CaptionPtr = null;
        if (CaptionRect.HasValue)
        {
            var Rect = CaptionRect.Value;
            NativeCaption = new NativeUiRectF
            {
                X = Rect.X,
                Y = Rect.Y,
                Width = Rect.Width,
                Height = Rect.Height,
            };
            CaptionPtr = &NativeCaption;
        }

        if (ExclusionRects.IsEmpty)
        {
            fixed (byte* HostPtr = HostBytes)
            {
                return SetWindowCaptionRegionsFn(HostPtr, CaptionPtr, null, 0u) != 0;
            }
        }

        var NativeExclusions = new NativeUiRectF[ExclusionRects.Length];
        for (var Index = 0; Index < ExclusionRects.Length; ++Index)
        {
            var Exclusion = ExclusionRects[Index];
            NativeExclusions[Index] = new NativeUiRectF
            {
                X = Exclusion.X,
                Y = Exclusion.Y,
                Width = Exclusion.Width,
                Height = Exclusion.Height,
            };
        }
        fixed (byte* HostPtr = HostBytes)
        fixed (NativeUiRectF* ExclusionsPtr = NativeExclusions)
        {
            return SetWindowCaptionRegionsFn(HostPtr, CaptionPtr, ExclusionsPtr, (uint)NativeExclusions.Length) != 0;
        }
    }

    internal static void PublishTitleBarCaptionRegions(
        string HostId,
        UiWindowTitleBarWidget? TitleBar,
        float Scale = 1.0f)
    {
        if (SetWindowCaptionRegionsFn == null || string.IsNullOrWhiteSpace(HostId))
        {
            return;
        }
        if (TitleBar is null || !TitleBar.Visible ||
            TitleBar.ArrangedBounds.Width <= 0.0f || TitleBar.ArrangedBounds.Height <= 0.0f)
        {
            SetWindowCaptionRegions(HostId, null, ReadOnlySpan<UiRect>.Empty);
            return;
        }
        var EffectiveScale = Scale > 0.0f && float.IsFinite(Scale) ? Scale : 1.0f;
        var Bounds = TitleBar.ArrangedBounds;
        var Caption = new UiRect(
            Bounds.X * EffectiveScale,
            Bounds.Y * EffectiveScale,
            Bounds.Width * EffectiveScale,
            Bounds.Height * EffectiveScale);
        var NonCaption = TitleBar.GetNonCaptionRects();
        if (NonCaption.Count == 0)
        {
            SetWindowCaptionRegions(HostId, Caption, ReadOnlySpan<UiRect>.Empty);
            return;
        }
        var Exclusions = new UiRect[NonCaption.Count];
        for (var Index = 0; Index < NonCaption.Count; ++Index)
        {
            var Rect = NonCaption[Index];
            Exclusions[Index] = new UiRect(
                Rect.X * EffectiveScale,
                Rect.Y * EffectiveScale,
                Rect.Width * EffectiveScale,
                Rect.Height * EffectiveScale);
        }
        SetWindowCaptionRegions(HostId, Caption, Exclusions);
    }

    internal static bool InvokeWindowCommand(string HostId, NativeWindowCommand Command)
    {
        if (InvokeWindowCommandFn == null || string.IsNullOrWhiteSpace(HostId))
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        fixed (byte* HostPtr = HostBytes)
        {
            return InvokeWindowCommandFn(HostPtr, (uint)Command) != 0;
        }
    }

    internal static bool TryGetWindowClientSize(
        string HostId,
        out float Width,
        out float Height,
        out bool IsMaximized)
    {
        Width = 0.0f;
        Height = 0.0f;
        IsMaximized = false;
        if (GetWindowClientSizeFn == null || string.IsNullOrWhiteSpace(HostId))
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        float OutWidth = 0.0f;
        float OutHeight = 0.0f;
        byte OutMaximized = 0;
        byte Ok;
        fixed (byte* HostPtr = HostBytes)
        {
            Ok = GetWindowClientSizeFn(HostPtr, &OutWidth, &OutHeight, &OutMaximized);
        }
        if (Ok == 0)
        {
            return false;
        }
        Width = OutWidth;
        Height = OutHeight;
        IsMaximized = OutMaximized != 0;
        return true;
    }

    internal static bool SetViewportSlots(string HostId, string SlotId, string SlotKindsNewlineSeparated)
    {
        if (SetUiViewportSlotsFn == null || string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(SlotId))
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(HostId + '\0');
        var SlotBytes = Encoding.UTF8.GetBytes(SlotId + '\0');
        var KindsBytes = Encoding.UTF8.GetBytes((SlotKindsNewlineSeparated ?? string.Empty) + '\0');
        fixed (byte* HostPtr = HostBytes)
        fixed (byte* SlotPtr = SlotBytes)
        fixed (byte* KindsPtr = KindsBytes)
        {
            return SetUiViewportSlotsFn(HostPtr, SlotPtr, KindsPtr) != 0;
        }
    }

    internal static uint InvokePointer(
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
        if (OutAccepted != null)
        {
            *OutAccepted = 0;
        }
        if (OutHandled != null)
        {
            *OutHandled = 0;
        }
        if (PointerHandler is null)
        {
            return WriteFragment(
                "UI_INPUT_UNAVAILABLE|pointer|managed UI handler|none|1",
                ResultFragment,
                FragmentCapacity);
        }
        var HostId = Marshal.PtrToStringUTF8(HostIdUtf8) ?? string.Empty;
        var SlotId = Marshal.PtrToStringUTF8(SlotIdUtf8) ?? string.Empty;
        var ExpectedId = Marshal.PtrToStringUTF8(ExpectedElementIdUtf8) ?? string.Empty;
        var Accepted = PointerHandler(
            HostId,
            SlotId,
            EventKind,
            X,
            Y,
            Button,
            Buttons,
            Modifiers,
            WheelX,
            WheelY,
            ExpectedId,
            out var Handled,
            out var Fragment);
        if (OutAccepted != null)
        {
            *OutAccepted = Accepted ? (byte)1 : (byte)0;
        }
        if (OutHandled != null)
        {
            *OutHandled = Handled ? (byte)1 : (byte)0;
        }
        return WriteFragment(Fragment, ResultFragment, FragmentCapacity);
    }

    internal static uint InvokeKey(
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
        if (OutAccepted != null)
        {
            *OutAccepted = 0;
        }
        if (OutHandled != null)
        {
            *OutHandled = 0;
        }
        if (KeyHandler is null)
        {
            return WriteFragment(
                "UI_INPUT_UNAVAILABLE|key|managed UI handler|none|1",
                ResultFragment,
                FragmentCapacity);
        }
        var HostId = Marshal.PtrToStringUTF8(HostIdUtf8) ?? string.Empty;
        var SlotId = Marshal.PtrToStringUTF8(SlotIdUtf8) ?? string.Empty;
        var Text = Marshal.PtrToStringUTF8(TextUtf8) ?? string.Empty;
        var Accepted = KeyHandler(
            HostId,
            SlotId,
            EventKind,
            KeyCode,
            Modifiers,
            Text,
            out var Handled,
            out var Fragment);
        if (OutAccepted != null)
        {
            *OutAccepted = Accepted ? (byte)1 : (byte)0;
        }
        if (OutHandled != null)
        {
            *OutHandled = Handled ? (byte)1 : (byte)0;
        }
        return WriteFragment(Fragment, ResultFragment, FragmentCapacity);
    }

    private static uint WriteFragment(string Fragment, byte* Destination, uint Capacity)
    {
        if (string.IsNullOrEmpty(Fragment))
        {
            if (Destination != null && Capacity > 0)
            {
                Destination[0] = 0;
            }
            return 1;
        }
        var Utf8 = Encoding.UTF8.GetBytes(Fragment);
        var Required = checked((uint)(Utf8.Length + 1));
        if (Destination != null && Capacity >= Required)
        {
            fixed (byte* Src = Utf8)
            {
                Buffer.MemoryCopy(Src, Destination, Capacity, Utf8.Length);
            }
            Destination[Utf8.Length] = 0;
        }
        return Required;
    }
}
