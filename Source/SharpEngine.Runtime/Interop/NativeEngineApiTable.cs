using System.Runtime.InteropServices;
namespace SharpEngine.Interop;
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NativeEngineApiTable
    {
        public uint Version;
        public delegate* unmanaged[Cdecl]<nint, byte*, void>
            SetWindowTitle;
        public delegate* unmanaged[Cdecl]<nint, uint, uint, void> BeginUi;
        public delegate* unmanaged[Cdecl]<float, float, float, float,
            byte, byte, byte, byte, void> UiPanel;
        public delegate* unmanaged[Cdecl]<float, float, float, float, byte*,
            byte, byte, byte, byte, void> UiText;
        public delegate* unmanaged[Cdecl]<float, float, float, float, byte*,
            byte, byte, byte, byte, byte, void> UiButton;
        public delegate* unmanaged[Cdecl]<nint, void> EndUi;
        public delegate* unmanaged[Cdecl]<float, float, float, float, byte*,
            byte, byte, byte, byte, byte, void> UiInput;
        public delegate* unmanaged[Cdecl]<byte*, byte*, void> SetUiText;
        public delegate* unmanaged[Cdecl]<float*, float*, float*, float*, byte> GetViewportRect;
        public delegate* unmanaged[Cdecl]<float*, uint, float*, uint, void> SubmitViewportFrame;
        public delegate* unmanaged[Cdecl]<byte*, byte*, void> SetUiMarkup;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, void> SetUiProperty;
        public delegate* unmanaged[Cdecl]<nint, int, int, uint, uint, int, void> ViewportInput;
        public delegate* unmanaged[Cdecl]<byte*, byte*, nint> CreateDockWindow;
        public delegate* unmanaged[Cdecl]<byte*, byte> DestroyDockWindow;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte> SetHostMarkup;
        public delegate* unmanaged[Cdecl]<nint, byte*, byte*, uint, byte> ChooseWorldSavePath;
        public delegate* unmanaged[Cdecl]<ulong, ulong, byte*, uint, uint> GetUiSnapshot;
        public delegate* unmanaged[Cdecl]<byte*, uint, int, int, uint, uint, uint,
            uint, ulong, float, float, byte*, byte*, uint, uint> UiPointer;
        public delegate* unmanaged[Cdecl]<byte*, uint, uint, uint, byte*, ulong,
            byte*, uint, uint> UiKey;
        public delegate* unmanaged[Cdecl]<ulong, byte*, byte*, uint, uint*, uint*, uint>
            ReadUiFrame;
        public delegate* unmanaged[Cdecl]<int, byte*, byte*, void> ReportStartupProgress;
        public delegate* unmanaged[Cdecl]<byte*, float*, float*, float*, float*, byte> GetUiElementRect;
        public delegate* unmanaged[Cdecl]<float*, uint, float*, uint, void> SubmitTimelinePreviewFrame;
        public delegate* unmanaged[Cdecl]<byte*, byte*, nint> CreateEditorWindow;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, nint> CreateOwnedDockWindow;
        public delegate* unmanaged[Cdecl]<byte*, byte> DestroyEditorWindow;
        public delegate* unmanaged[Cdecl]<byte*, byte*, float*, float*, float*, float*, byte>
            GetHostUiElementRect;
        public delegate* unmanaged[Cdecl]<byte*, byte*, float*, uint, float*, uint, void>
            SubmitHostViewportFrame;
        public delegate* unmanaged[Cdecl]<NativeGpuMeshUpload*, byte> EnsureGpuMesh;
        public delegate* unmanaged[Cdecl]<NativeGpuSceneFrame*, byte> SubmitGpuScene;
        public delegate* unmanaged[Cdecl]<NativeRenderStats*, byte> GetRenderStats;
        public delegate* unmanaged[Cdecl]<byte, byte> SetGameplayInputCapture;
        public delegate* unmanaged[Cdecl]<byte> GetGameplayInputCapture;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, byte>
            SetHostUiProperty;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte> SetUiDocument;
        public delegate* unmanaged[Cdecl]<byte> ClearUiDocument;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, float, float, byte>
            SetHostUiDocument;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, uint, uint>
            GetHostUiElementLayout;
        public delegate* unmanaged[Cdecl]<byte*, byte>
            SupportsHostGpuScene;
        public delegate* unmanaged[Cdecl]<byte*, NativeGpuMeshUpload*, byte>
            EnsureHostGpuMesh;
        public delegate* unmanaged[Cdecl]<byte*, byte*, NativeGpuSceneFrame*, byte>
            SubmitHostGpuScene;
        public delegate* unmanaged[Cdecl]<uint, float, uint*, uint, nint, float*, float*, byte>
            QueryUiGlyphs;
        public delegate* unmanaged[Cdecl]<byte*, int*, int*, int>
            RegisterUiTexture;
        public delegate* unmanaged[Cdecl]<byte*, byte*, nint, byte>
            SubmitUiCanvas;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, void>
            PublishUiSnapshot;
        public delegate* unmanaged[Cdecl]<NativeGpuTextureUpload*, byte>
            EnsureGpuTexture;
        public delegate* unmanaged[Cdecl]<byte*, NativeGpuTextureUpload*, byte>
            EnsureHostGpuTexture;
        public delegate* unmanaged[Cdecl]<uint*, uint*, byte>
            AudioGetStatus;
        public delegate* unmanaged[Cdecl]<float*, uint, byte>
            AudioSubmitSamples;
        public delegate* unmanaged[Cdecl]<void>
            AudioClear;
        public delegate* unmanaged[Cdecl]<uint, NativeGamepadState*, byte>
            GetGamepadState;
        public delegate* unmanaged[Cdecl]<uint, float, float, byte>
            SetGamepadVibration;
        public delegate* unmanaged[Cdecl]<uint, byte>
            SetCursorMode;
        public delegate* unmanaged[Cdecl]<uint>
            GetCursorMode;
        public delegate* unmanaged[Cdecl]<uint, byte>
            SetWindowMode;
        public delegate* unmanaged[Cdecl]<uint>
            GetWindowMode;
        public delegate* unmanaged[Cdecl]<byte*, NativeUiRectF*, NativeUiRectF*, uint, byte>
            SetWindowCaptionRegions;
        public delegate* unmanaged[Cdecl]<byte*, uint, byte>
            InvokeWindowCommand;
        public delegate* unmanaged[Cdecl]<byte*, float*, float*, byte*, byte>
            GetWindowClientSize;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte>
            SetUiViewportSlots;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeUiRectF
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeGamepadState
    {
        public uint Connected;
        public uint PacketNumber;
        public uint Buttons;
        public float LeftStickX;
        public float LeftStickY;
        public float RightStickX;
        public float RightStickY;
        public float LeftTrigger;
        public float RightTrigger;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeUiGlyphMetric
    {
        public uint Codepoint;
        public float AdvanceX;
        public float BearingX;
        public float BearingY;
        public float Width;
        public float Height;
        public float U0;
        public float V0;
        public float U1;
        public float V1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeUiVertex
    {
        public float X;
        public float Y;
        public float U;
        public float V;
        public byte R;
        public byte G;
        public byte B;
        public byte A;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeUiDrawCommand
    {
        public int IndexOffset;
        public int IndexCount;
        public int TextureId;
        public int ScissorEnabled;
        public int ScissorX;
        public int ScissorY;
        public int ScissorWidth;
        public int ScissorHeight;
        public int ViewportSlotIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NativeUiCanvasBatch
    {
        public NativeUiVertex* Vertices;
        public int* Indices;
        public NativeUiDrawCommand* Commands;
        public int VertexCount;
        public int IndexCount;
        public int CommandCount;
        public int Reserved;
        public float Width;
        public float Height;
    }
