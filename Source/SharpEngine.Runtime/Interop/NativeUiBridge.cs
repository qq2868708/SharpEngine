using System.Runtime.InteropServices;
using System.Text;

namespace SharpEngine.Interop;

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

    internal static void Attach(nint TableAddress)
    {
        QueryUiGlyphsFn = null;
        RegisterUiTextureFn = null;
        SubmitUiCanvasFn = null;
        PublishUiSnapshotFn = null;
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
