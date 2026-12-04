using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpEngine.World;

namespace SharpEngine.Interop;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuResourceId(
    ulong High,
    ulong Low,
    uint Section);

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeGpuMeshUpload
{
    public NativeGpuResourceId Resource;
    public GpuSceneVertex* Vertices;
    public uint VertexCount;
    public byte Skinned;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuLight(Vector3 Direction, Vector3 Radiance);

[StructLayout(LayoutKind.Sequential)]
internal struct NativeGpuDraw
{
    public NativeGpuResourceId Resource;
    public Matrix4x4 Model;
    public Vector4 Color;
    public uint SkinMatrixOffset;
    public uint SkinMatrixCount;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeGpuSceneFrame
{
    public float ViewportX;
    public float ViewportY;
    public float ViewportWidth;
    public float ViewportHeight;
    public float ClientHeight;
    public Vector3 SkyRadiance;
    public Matrix4x4 ViewProjection;
    public NativeGpuLight* Lights;
    public uint LightCount;
    public NativeGpuDraw* Draws;
    public uint DrawCount;
    public Matrix4x4* SkinMatrices;
    public uint SkinMatrixCount;
}

public sealed unsafe class NativeGpuSceneBridge
{
    private readonly delegate* unmanaged[Cdecl]<NativeGpuMeshUpload*, byte>
        EnsureGpuMeshFunction;
    private readonly delegate* unmanaged[Cdecl]<NativeGpuSceneFrame*, byte>
        SubmitGpuSceneFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, byte>
        SupportsHostGpuSceneFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, NativeGpuMeshUpload*, byte>
        EnsureHostGpuMeshFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, byte*, NativeGpuSceneFrame*, byte>
        SubmitHostGpuSceneFunction;

    public NativeGpuSceneBridge(nint NativeApi)
    {
        var Table = (NativeEngineApiTable*)NativeApi;
        if (Table is not null && Table->Version >= 16)
        {
            EnsureGpuMeshFunction = Table->EnsureGpuMesh;
            SubmitGpuSceneFunction = Table->SubmitGpuScene;
        }
        if (Table is not null && Table->Version >= 22)
        {
            SupportsHostGpuSceneFunction = Table->SupportsHostGpuScene;
            EnsureHostGpuMeshFunction = Table->EnsureHostGpuMesh;
            SubmitHostGpuSceneFunction = Table->SubmitHostGpuScene;
        }
    }

    public bool Available
    {
        get
        {
            return EnsureGpuMeshFunction != null && SubmitGpuSceneFunction != null;
        }
    }

    public bool SupportsHost(string HostId)
    {
        if (string.IsNullOrEmpty(HostId) || SupportsHostGpuSceneFunction == null ||
            EnsureHostGpuMeshFunction == null || SubmitHostGpuSceneFunction == null)
        {
            return false;
        }
        var HostUtf8 = Encoding.UTF8.GetBytes(HostId + "\0");
        fixed (byte* HostPointer = HostUtf8)
        {
            return SupportsHostGpuSceneFunction(HostPointer) != 0;
        }
    }

    public bool Submit(GpuSceneFrame Frame, float ClientHeight)
    {
        if (!Available)
        {
            return false;
        }
        var Instances = new (GpuMeshPayload Mesh, Matrix4x4 Model, Vector4 Color,
            IReadOnlyList<Matrix4x4> SkinMatrices, bool Selected)[Frame.Instances.Count];
        for (var Index = 0; Index < Frame.Instances.Count; Index++)
        {
            var Instance = Frame.Instances[Index];
            Instances[Index] = (Instance.Mesh, Instance.Model, Instance.Color,
                Instance.SkinMatrices, Instance.Selected);
        }
        var Lights = new NativeGpuLight[Frame.Lights.Count];
        for (var Index = 0; Index < Frame.Lights.Count; Index++)
        {
            Lights[Index] = new NativeGpuLight(Frame.Lights[Index].Direction,
                Frame.Lights[Index].Radiance);
        }
        return SubmitInstances(Frame.Bounds, ClientHeight, Frame.SkyRadiance,
            Frame.ViewProjection, Lights, Instances,
            Upload => EnsureGpuMeshFunction((NativeGpuMeshUpload*)Upload) != 0,
            NativeFrame => SubmitGpuSceneFunction((NativeGpuSceneFrame*)NativeFrame) != 0);
    }

    public bool SubmitHost(string HostId, string Kind,
        SharpEngine.Rendering.ViewportGpuScene Scene)
    {
        ArgumentNullException.ThrowIfNull(Scene);
        if (string.IsNullOrEmpty(HostId) || string.IsNullOrEmpty(Kind) ||
            EnsureHostGpuMeshFunction == null || SubmitHostGpuSceneFunction == null)
        {
            return false;
        }
        var HostUtf8 = Encoding.UTF8.GetBytes(HostId + "\0");
        var KindUtf8 = Encoding.UTF8.GetBytes(Kind + "\0");
        var Instances = new (GpuMeshPayload Mesh, Matrix4x4 Model, Vector4 Color,
            IReadOnlyList<Matrix4x4> SkinMatrices, bool Selected)[Scene.Draws.Count];
        for (var Index = 0; Index < Scene.Draws.Count; Index++)
        {
            var Draw = Scene.Draws[Index];
            Instances[Index] = (Draw.Mesh.Payload, Draw.Model, Draw.Color,
                Draw.SkinMatrices ?? Array.Empty<Matrix4x4>(), Draw.Selected);
        }
        var Lights = new NativeGpuLight[Scene.Lights.Count];
        for (var Index = 0; Index < Scene.Lights.Count; Index++)
        {
            Lights[Index] = new NativeGpuLight(Scene.Lights[Index].Direction,
                Scene.Lights[Index].Radiance);
        }
        fixed (byte* HostPointer = HostUtf8)
        fixed (byte* KindPointer = KindUtf8)
        {
            var HostPtr = HostPointer;
            var KindPtr = KindPointer;
            return SubmitInstances(Scene.Bounds, Scene.Bounds.Height, Scene.SkyRadiance,
                Scene.ViewProjection, Lights, Instances,
                Upload => EnsureHostGpuMeshFunction(HostPtr, (NativeGpuMeshUpload*)Upload) != 0,
                NativeFrame => SubmitHostGpuSceneFunction(HostPtr, KindPtr, (NativeGpuSceneFrame*)NativeFrame) != 0);
        }
    }

    private static bool SubmitInstances(
        SharpEngine.UI.UiRect Bounds,
        float ClientHeight,
        Vector3 SkyRadiance,
        Matrix4x4 ViewProjection,
        NativeGpuLight[] Lights,
        IReadOnlyList<(GpuMeshPayload Mesh, Matrix4x4 Model, Vector4 Color, IReadOnlyList<Matrix4x4> SkinMatrices, bool Selected)> Instances,
        Func<IntPtr, bool> EnsureMeshCallback,
        Func<IntPtr, bool> SubmitSceneCallback)
    {
        var Resources = new HashSet<NativeGpuResourceId>();
        foreach (var Instance in Instances)
        {
            var Sections = Instance.Mesh.SectionSpan;
            for (var SectionIndex = 0; SectionIndex < Sections.Length; SectionIndex++)
            {
                var Resource = ResourceId(Instance.Mesh, SectionIndex);
                if (!Resources.Add(Resource))
                {
                    continue;
                }
                var Section = Sections[SectionIndex];
                var Vertices = Instance.Mesh.VertexSpan.Slice(Section.FirstIndex,
                    Section.IndexCount);
                fixed (GpuSceneVertex* VertexPointer = Vertices)
                {
                    var Upload = new NativeGpuMeshUpload
                    {
                        Resource = Resource,
                        Vertices = VertexPointer,
                        VertexCount = checked((uint)Vertices.Length),
                        Skinned = Instance.Mesh.Skinned ? (byte)1 : (byte)0,
                    };
                    if (!EnsureMeshCallback((IntPtr)(&Upload)))
                    {
                        return false;
                    }
                }
            }
        }

        var Draws = new List<NativeGpuDraw>();
        var SkinMatrices = new List<Matrix4x4>();
        foreach (var Instance in Instances)
        {
            var Sections = Instance.Mesh.SectionSpan;
            for (var SectionIndex = 0; SectionIndex < Sections.Length; SectionIndex++)
            {
                var Section = Sections[SectionIndex];
                var SkinOffset = SkinMatrices.Count;
                if (Instance.Mesh.Skinned)
                {
                    foreach (var Bone in Section.BoneMap)
                    {
                        if (Instance.SkinMatrices.Count == 0)
                        {
                            SkinMatrices.Add(Matrix4x4.Identity);
                        }
                        else if (Bone < 0 || Bone >= Instance.SkinMatrices.Count)
                        {
                            return false;
                        }
                        else
                        {
                            SkinMatrices.Add(Instance.SkinMatrices[Bone]);
                        }
                    }
                }
                Draws.Add(new NativeGpuDraw
                {
                    Resource = ResourceId(Instance.Mesh, SectionIndex),
                    Model = Instance.Model,
                    Color = Instance.Color,
                    SkinMatrixOffset = checked((uint)SkinOffset),
                    SkinMatrixCount = checked((uint)(SkinMatrices.Count - SkinOffset)),
                    Flags = Instance.Selected ? 1u : 0u,
                });
            }
        }
        var DrawArray = Draws.ToArray();
        var SkinArray = SkinMatrices.ToArray();
        fixed (NativeGpuLight* LightPointer = Lights)
        fixed (NativeGpuDraw* DrawPointer = DrawArray)
        fixed (Matrix4x4* SkinPointer = SkinArray)
        {
            var NativeFrame = new NativeGpuSceneFrame
            {
                ViewportX = Bounds.X,
                ViewportY = Bounds.Y,
                ViewportWidth = Bounds.Width,
                ViewportHeight = Bounds.Height,
                ClientHeight = ClientHeight,
                SkyRadiance = SkyRadiance,
                ViewProjection = ViewProjection,
                Lights = LightPointer,
                LightCount = checked((uint)Lights.Length),
                Draws = DrawPointer,
                DrawCount = checked((uint)DrawArray.Length),
                SkinMatrices = SkinPointer,
                SkinMatrixCount = checked((uint)SkinArray.Length),
            };
            return SubmitSceneCallback((IntPtr)(&NativeFrame));
        }
    }

    private static NativeGpuResourceId ResourceId(GpuMeshPayload Payload,
        int Section)
    {
        return new(Payload.ResourceIdHigh, Payload.ResourceIdLow, checked((uint)Section));
    }
}
