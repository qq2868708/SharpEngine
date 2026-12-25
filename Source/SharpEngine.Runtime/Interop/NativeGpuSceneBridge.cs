using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpEngine.Assets;
using SharpEngine.World;

namespace SharpEngine.Interop;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuResourceId(
    ulong High,
    ulong Low,
    uint Section)
{
    public static NativeGpuResourceId Unbound
    {
        get
        {
            return new NativeGpuResourceId(0, 0, 0);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeGpuMeshUpload
{
    public NativeGpuResourceId Resource;
    public GpuSceneVertex* Vertices;
    public uint VertexCount;
    public byte Skinned;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeGpuTextureUpload
{
    public NativeGpuResourceId Resource;
    public byte* Pixels;
    public uint Width;
    public uint Height;
    public uint Format;
    public uint WrapU;
    public uint WrapV;
    public uint Filter;
    public byte GenerateMipmaps;
    public fixed byte Reserved[7];
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuDirectionalLight(
    Vector3 Direction,
    float ShadowBias,
    Vector3 Radiance,
    uint CastShadows);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuPointLight(
    Vector3 Position,
    float Range,
    Vector3 Radiance,
    uint Padding);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeGpuSpotLight(
    Vector3 Position,
    float Range,
    Vector3 Direction,
    float InnerConeCos,
    Vector3 Radiance,
    float OuterConeCos);

[StructLayout(LayoutKind.Sequential)]
internal struct NativeGpuDraw
{
    public NativeGpuResourceId Resource;
    public NativeGpuResourceId AlbedoTexture;
    public NativeGpuResourceId NormalTexture;
    public NativeGpuResourceId MetallicRoughnessTexture;
    public Matrix4x4 Model;
    public Vector4 Color;
    public float Metallic;
    public float Roughness;
    public float NormalScale;
    public uint MaterialFlags;
    public uint SkinMatrixOffset;
    public uint SkinMatrixCount;
    public uint Flags;
    public uint Padding;
    public Vector3 EmissiveColor;
    public float EmissiveIntensity;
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
    public Vector3 CameraPosition;
    public uint ShadowMapSize;
    public Matrix4x4 ViewProjection;
    public Matrix4x4 ShadowViewProjection;
    public NativeGpuDirectionalLight* Lights;
    public uint LightCount;
    public uint PointLightCount;
    public NativeGpuPointLight* PointLights;
    public NativeGpuSpotLight* SpotLights;
    public uint SpotLightCount;
    public uint DrawCount;
    public NativeGpuDraw* Draws;
    public Matrix4x4* SkinMatrices;
    public uint SkinMatrixCount;
    public uint ShadowEnabled;
    public float ShadowNormalBias;
    public uint EnvironmentFlags;
    public Vector3 SkyZenithColor;
    public float FogStart;
    public Vector3 SkyHorizonColor;
    public float FogDensity;
    public Vector3 SkyGroundColor;
    public float ReservedEnv0;
    public Vector3 FogColor;
    public uint ReservedEnv1;
    public uint PostProcessFlags;
    public uint ToneMappingMode;
    public float Exposure;
    public float BloomThreshold;
    public float BloomIntensity;
    public float BloomRadius;
    public float SsaoRadius;
    public float SsaoIntensity;
    public float SsaoBias;
    public float VignetteIntensity;
    public float IblIntensity;
    public uint ReservedPost0;
}

/// <summary>Blittable ABI sizes and offsets exposed for automated contract validation.</summary>
public static class NativeGpuSceneAbi
{
    public const uint MinimumApiVersion = 28;
    public const uint PostProcessFlagBloomEnabled = 1u << 0;
    public const uint PostProcessFlagSsaoEnabled = 1u << 1;
    public const uint ToneMappingNone = 0u;
    public const uint ToneMappingAcesFilmic = 1u;
    public const uint ToneMappingReinhard = 2u;

    public static int VertexSize
    {
        get
        {
            return Marshal.SizeOf<GpuSceneVertex>();
        }
    }

    public static int ResourceIdSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuResourceId>();
        }
    }

    public static int TextureUploadSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuTextureUpload>();
        }
    }

    public static int TextureUploadPixelsOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuTextureUpload>(nameof(NativeGpuTextureUpload.Pixels));
        }
    }

    public static int TextureUploadWidthOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuTextureUpload>(nameof(NativeGpuTextureUpload.Width));
        }
    }

    public static int TextureUploadGenerateMipmapsOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuTextureUpload>(nameof(NativeGpuTextureUpload.GenerateMipmaps));
        }
    }

    public static int DirectionalLightSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuDirectionalLight>();
        }
    }

    public static int PointLightSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuPointLight>();
        }
    }

    public static int SpotLightSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuSpotLight>();
        }
    }

    public static int DrawSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuDraw>();
        }
    }

    public static int DrawEmissiveColorOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuDraw>(nameof(NativeGpuDraw.EmissiveColor));
        }
    }

    public static int DrawEmissiveIntensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuDraw>(nameof(NativeGpuDraw.EmissiveIntensity));
        }
    }

    public static int FrameSize
    {
        get
        {
            return Marshal.SizeOf<NativeGpuSceneFrame>();
        }
    }

    public static int FrameShadowNormalBiasOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.ShadowNormalBias));
        }
    }

    public static int FrameEnvironmentFlagsOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.EnvironmentFlags));
        }
    }

    public static int FrameSkyZenithColorOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SkyZenithColor));
        }
    }

    public static int FrameFogStartOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.FogStart));
        }
    }

    public static int FrameSkyHorizonColorOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SkyHorizonColor));
        }
    }

    public static int FrameFogDensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.FogDensity));
        }
    }

    public static int FrameSkyGroundColorOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SkyGroundColor));
        }
    }

    public static int FrameFogColorOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.FogColor));
        }
    }

    public static int FramePostProcessFlagsOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.PostProcessFlags));
        }
    }

    public static int FrameToneMappingModeOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.ToneMappingMode));
        }
    }

    public static int FrameExposureOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.Exposure));
        }
    }

    public static int FrameBloomThresholdOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.BloomThreshold));
        }
    }

    public static int FrameBloomIntensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.BloomIntensity));
        }
    }

    public static int FrameBloomRadiusOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.BloomRadius));
        }
    }

    public static int FrameSsaoRadiusOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SsaoRadius));
        }
    }

    public static int FrameSsaoIntensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SsaoIntensity));
        }
    }

    public static int FrameSsaoBiasOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.SsaoBias));
        }
    }

    public static int FrameVignetteIntensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.VignetteIntensity));
        }
    }

    public static int FrameIblIntensityOffset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.IblIntensity));
        }
    }

    public static int FrameReservedPost0Offset
    {
        get
        {
            return (int)Marshal.OffsetOf<NativeGpuSceneFrame>(nameof(NativeGpuSceneFrame.ReservedPost0));
        }
    }
}

public sealed unsafe class NativeGpuSceneBridge
{
    private const uint MaterialFlagAlbedoMap = 1u << 0;
    private const uint MaterialFlagNormalMap = 1u << 1;
    private const uint MaterialFlagMetallicRoughnessMap = 1u << 2;
    private const uint MaterialFlagCastShadow = 1u << 3;
    private const int MaterialFlagBlendShift = 4;
    private const uint MaterialFlagBlendMask = 3u << 4;
    private const uint MaterialFlagUnlit = 1u << 6;
    private const uint EnvironmentFlagRenderSkyDome = 1u << 0;
    private const uint EnvironmentFlagFogEnabled = 1u << 1;
    private const uint PostProcessFlagBloomEnabled = NativeGpuSceneAbi.PostProcessFlagBloomEnabled;
    private const uint PostProcessFlagSsaoEnabled = NativeGpuSceneAbi.PostProcessFlagSsaoEnabled;

    private readonly delegate* unmanaged[Cdecl]<NativeGpuMeshUpload*, byte>
        EnsureGpuMeshFunction;
    private readonly delegate* unmanaged[Cdecl]<NativeGpuSceneFrame*, byte>
        SubmitGpuSceneFunction;
    private readonly delegate* unmanaged[Cdecl]<NativeGpuTextureUpload*, byte>
        EnsureGpuTextureFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, byte>
        SupportsHostGpuSceneFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, NativeGpuMeshUpload*, byte>
        EnsureHostGpuMeshFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, byte*, NativeGpuSceneFrame*, byte>
        SubmitHostGpuSceneFunction;
    private readonly delegate* unmanaged[Cdecl]<byte*, NativeGpuTextureUpload*, byte>
        EnsureHostGpuTextureFunction;

    public NativeGpuSceneBridge(nint NativeApi)
    {
        var Table = (NativeEngineApiTable*)NativeApi;
        if (Table is not null && Table->Version >= NativeGpuSceneAbi.MinimumApiVersion)
        {
            EnsureGpuMeshFunction = Table->EnsureGpuMesh;
            SubmitGpuSceneFunction = Table->SubmitGpuScene;
            EnsureGpuTextureFunction = Table->EnsureGpuTexture;
            SupportsHostGpuSceneFunction = Table->SupportsHostGpuScene;
            EnsureHostGpuMeshFunction = Table->EnsureHostGpuMesh;
            SubmitHostGpuSceneFunction = Table->SubmitHostGpuScene;
            EnsureHostGpuTextureFunction = Table->EnsureHostGpuTexture;
        }
    }

    public bool Available
    {
        get
        {
            return EnsureGpuMeshFunction != null && SubmitGpuSceneFunction != null &&
                EnsureGpuTextureFunction != null;
        }
    }

    public bool SupportsHost(string HostId)
    {
        if (string.IsNullOrEmpty(HostId) || SupportsHostGpuSceneFunction == null ||
            EnsureHostGpuMeshFunction == null || SubmitHostGpuSceneFunction == null ||
            EnsureHostGpuTextureFunction == null)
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
        var Draws = new SubmitDrawInput[Frame.Instances.Count];
        for (var Index = 0; Index < Frame.Instances.Count; Index++)
        {
            var Instance = Frame.Instances[Index];
            Draws[Index] = new SubmitDrawInput(
                Instance.Mesh,
                Instance.Model,
                Instance.Color,
                Instance.Metallic,
                Instance.Roughness,
                Instance.NormalScale,
                Instance.AlbedoTexture,
                Instance.NormalTexture,
                Instance.MetallicRoughnessTexture,
                Instance.CastShadow,
                Instance.BlendMode,
                Instance.Unlit,
                Instance.SkinMatrices,
                Instance.Selected,
                Instance.EmissiveColor,
                Instance.EmissiveIntensity);
        }
        var Lights = new NativeGpuDirectionalLight[Frame.Lights.Count];
        for (var Index = 0; Index < Frame.Lights.Count; Index++)
        {
            var Light = Frame.Lights[Index];
            Lights[Index] = new NativeGpuDirectionalLight(
                Light.Direction,
                Light.ShadowBias,
                Light.Radiance,
                Light.CastShadows ? 1u : 0u);
        }
        var PointLights = new NativeGpuPointLight[Frame.PointLights.Count];
        for (var Index = 0; Index < Frame.PointLights.Count; Index++)
        {
            var Light = Frame.PointLights[Index];
            PointLights[Index] = new NativeGpuPointLight(Light.Position, Light.Range, Light.Radiance, 0u);
        }
        var SpotLights = new NativeGpuSpotLight[Frame.SpotLights.Count];
        for (var Index = 0; Index < Frame.SpotLights.Count; Index++)
        {
            var Light = Frame.SpotLights[Index];
            SpotLights[Index] = new NativeGpuSpotLight(
                Light.Position,
                Light.Range,
                Light.Direction,
                Light.InnerConeCos,
                Light.Radiance,
                Light.OuterConeCos);
        }
        return SubmitInstances(
            Frame.Bounds,
            ClientHeight,
            Frame.SkyRadiance,
            Frame.CameraPosition,
            Frame.ViewProjection,
            Frame.ShadowViewProjection,
            Frame.ShadowEnabled,
            Frame.ShadowMapSize,
            Frame.ShadowNormalBias,
            Frame.Environment,
            Frame.PostProcess ?? GpuPostProcessSettings.Default,
            Lights,
            PointLights,
            SpotLights,
            Draws,
            Upload => EnsureGpuMeshFunction((NativeGpuMeshUpload*)Upload) != 0,
            TextureUpload => EnsureGpuTextureFunction((NativeGpuTextureUpload*)TextureUpload) != 0,
            NativeFrame => SubmitGpuSceneFunction((NativeGpuSceneFrame*)NativeFrame) != 0);
    }

    public bool SubmitHost(string HostId, string Kind,
        SharpEngine.Rendering.ViewportGpuScene Scene)
    {
        ArgumentNullException.ThrowIfNull(Scene);
        if (string.IsNullOrEmpty(HostId) || string.IsNullOrEmpty(Kind) ||
            EnsureHostGpuMeshFunction == null || SubmitHostGpuSceneFunction == null ||
            EnsureHostGpuTextureFunction == null)
        {
            return false;
        }
        var HostUtf8 = Encoding.UTF8.GetBytes(HostId + "\0");
        var KindUtf8 = Encoding.UTF8.GetBytes(Kind + "\0");
        var Draws = new SubmitDrawInput[Scene.Draws.Count];
        for (var Index = 0; Index < Scene.Draws.Count; Index++)
        {
            var Draw = Scene.Draws[Index];
            Draws[Index] = new SubmitDrawInput(
                Draw.Mesh.Payload,
                Draw.Model,
                Draw.Color,
                Draw.Metallic,
                Draw.Roughness,
                Draw.NormalScale,
                Draw.AlbedoTexture,
                Draw.NormalTexture,
                Draw.MetallicRoughnessTexture,
                Draw.CastShadow,
                Draw.BlendMode,
                Draw.Unlit,
                Draw.SkinMatrices ?? Array.Empty<Matrix4x4>(),
                Draw.Selected,
                Draw.EmissiveColor,
                Draw.EmissiveIntensity);
        }
        var Lights = new NativeGpuDirectionalLight[Scene.Lights.Count];
        for (var Index = 0; Index < Scene.Lights.Count; Index++)
        {
            var Light = Scene.Lights[Index];
            Lights[Index] = new NativeGpuDirectionalLight(
                Light.Direction,
                Light.ShadowBias,
                Light.Radiance,
                Light.CastShadows ? 1u : 0u);
        }
        var PointLightsList = Scene.PointLights ?? Array.Empty<GpuPointLight>();
        var PointLights = new NativeGpuPointLight[PointLightsList.Count];
        for (var Index = 0; Index < PointLightsList.Count; Index++)
        {
            var Light = PointLightsList[Index];
            PointLights[Index] = new NativeGpuPointLight(Light.Position, Light.Range, Light.Radiance, 0u);
        }
        var SpotLightsList = Scene.SpotLights ?? Array.Empty<GpuSpotLight>();
        var SpotLights = new NativeGpuSpotLight[SpotLightsList.Count];
        for (var Index = 0; Index < SpotLightsList.Count; Index++)
        {
            var Light = SpotLightsList[Index];
            SpotLights[Index] = new NativeGpuSpotLight(
                Light.Position,
                Light.Range,
                Light.Direction,
                Light.InnerConeCos,
                Light.Radiance,
                Light.OuterConeCos);
        }
        fixed (byte* HostPointer = HostUtf8)
        fixed (byte* KindPointer = KindUtf8)
        {
            var HostPtr = HostPointer;
            var KindPtr = KindPointer;
            return SubmitInstances(
                Scene.Bounds,
                Scene.Bounds.Height,
                Scene.SkyRadiance,
                Scene.CameraPosition,
                Scene.ViewProjection,
                Scene.ShadowViewProjection,
                Scene.ShadowEnabled,
                Scene.ShadowMapSize,
                Scene.ShadowNormalBias,
                Scene.Environment,
                Scene.PostProcess ?? GpuPostProcessSettings.Default,
                Lights,
                PointLights,
                SpotLights,
                Draws,
                Upload => EnsureHostGpuMeshFunction(HostPtr, (NativeGpuMeshUpload*)Upload) != 0,
                TextureUpload => EnsureHostGpuTextureFunction(HostPtr, (NativeGpuTextureUpload*)TextureUpload) != 0,
                NativeFrame => SubmitHostGpuSceneFunction(HostPtr, KindPtr, (NativeGpuSceneFrame*)NativeFrame) != 0);
        }
    }

    private readonly record struct SubmitDrawInput(
        GpuMeshPayload Mesh,
        Matrix4x4 Model,
        Vector4 Color,
        float Metallic,
        float Roughness,
        float NormalScale,
        GpuTexturePayload? AlbedoTexture,
        GpuTexturePayload? NormalTexture,
        GpuTexturePayload? MetallicRoughnessTexture,
        bool CastShadow,
        MaterialBlendMode BlendMode,
        bool Unlit,
        IReadOnlyList<Matrix4x4> SkinMatrices,
        bool Selected,
        Vector3 EmissiveColor,
        float EmissiveIntensity);

    private static bool SubmitInstances(
        SharpEngine.UI.UiRect Bounds,
        float ClientHeight,
        Vector3 SkyRadiance,
        Vector3 CameraPosition,
        Matrix4x4 ViewProjection,
        Matrix4x4 ShadowViewProjection,
        bool ShadowEnabled,
        uint ShadowMapSize,
        float ShadowNormalBias,
        GpuEnvironmentSettings Environment,
        GpuPostProcessSettings PostProcess,
        NativeGpuDirectionalLight[] Lights,
        NativeGpuPointLight[] PointLights,
        NativeGpuSpotLight[] SpotLights,
        IReadOnlyList<SubmitDrawInput> Instances,
        Func<IntPtr, bool> EnsureMeshCallback,
        Func<IntPtr, bool> EnsureTextureCallback,
        Func<IntPtr, bool> SubmitSceneCallback)
    {
        var MeshResources = new HashSet<NativeGpuResourceId>();
        var TextureResources = new HashSet<NativeGpuResourceId>();
        foreach (var Instance in Instances)
        {
            if (!EnsureTexture(Instance.AlbedoTexture, TextureResources, EnsureTextureCallback) ||
                !EnsureTexture(Instance.NormalTexture, TextureResources, EnsureTextureCallback) ||
                !EnsureTexture(Instance.MetallicRoughnessTexture, TextureResources, EnsureTextureCallback))
            {
                return false;
            }

            var Sections = Instance.Mesh.SectionSpan;
            for (var SectionIndex = 0; SectionIndex < Sections.Length; SectionIndex++)
            {
                var Resource = ResourceId(Instance.Mesh, SectionIndex);
                if (!MeshResources.Add(Resource))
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
            var MaterialFlags = 0u;
            var AlbedoId = NativeGpuResourceId.Unbound;
            if (Instance.AlbedoTexture is not null)
            {
                MaterialFlags |= MaterialFlagAlbedoMap;
                AlbedoId = TextureResourceId(Instance.AlbedoTexture);
            }
            var NormalId = NativeGpuResourceId.Unbound;
            if (Instance.NormalTexture is not null)
            {
                MaterialFlags |= MaterialFlagNormalMap;
                NormalId = TextureResourceId(Instance.NormalTexture);
            }
            var MetallicRoughnessId = NativeGpuResourceId.Unbound;
            if (Instance.MetallicRoughnessTexture is not null)
            {
                MaterialFlags |= MaterialFlagMetallicRoughnessMap;
                MetallicRoughnessId = TextureResourceId(Instance.MetallicRoughnessTexture);
            }
            if (Instance.CastShadow && Instance.BlendMode == MaterialBlendMode.Opaque)
            {
                MaterialFlags |= MaterialFlagCastShadow;
            }
            MaterialFlags |= (((uint)Instance.BlendMode) << MaterialFlagBlendShift) & MaterialFlagBlendMask;
            if (Instance.Unlit)
            {
                MaterialFlags |= MaterialFlagUnlit;
            }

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
                    AlbedoTexture = AlbedoId,
                    NormalTexture = NormalId,
                    MetallicRoughnessTexture = MetallicRoughnessId,
                    Model = Instance.Model,
                    Color = Instance.Color,
                    Metallic = Instance.Metallic,
                    Roughness = Instance.Roughness,
                    NormalScale = Instance.NormalScale,
                    MaterialFlags = MaterialFlags,
                    SkinMatrixOffset = checked((uint)SkinOffset),
                    SkinMatrixCount = checked((uint)(SkinMatrices.Count - SkinOffset)),
                    Flags = Instance.Selected ? 1u : 0u,
                    Padding = 0u,
                    EmissiveColor = Instance.EmissiveColor,
                    EmissiveIntensity = Instance.EmissiveIntensity,
                });
            }
        }
        var DrawArray = Draws.ToArray();
        var SkinArray = SkinMatrices.ToArray();
        fixed (NativeGpuDirectionalLight* LightPointer = Lights)
        fixed (NativeGpuPointLight* PointLightPointer = PointLights)
        fixed (NativeGpuSpotLight* SpotLightPointer = SpotLights)
        fixed (NativeGpuDraw* DrawPointer = DrawArray)
        fixed (Matrix4x4* SkinPointer = SkinArray)
        {
            var EnvironmentFlags = 0u;
            if (Environment.RenderSkyDome)
            {
                EnvironmentFlags |= EnvironmentFlagRenderSkyDome;
            }
            if (Environment.FogEnabled)
            {
                EnvironmentFlags |= EnvironmentFlagFogEnabled;
            }
            var PostProcessFlags = 0u;
            if (PostProcess.BloomEnabled)
            {
                PostProcessFlags |= PostProcessFlagBloomEnabled;
            }
            if (PostProcess.SsaoEnabled)
            {
                PostProcessFlags |= PostProcessFlagSsaoEnabled;
            }
            var NativeFrame = new NativeGpuSceneFrame
            {
                ViewportX = Bounds.X,
                ViewportY = Bounds.Y,
                ViewportWidth = Bounds.Width,
                ViewportHeight = Bounds.Height,
                ClientHeight = ClientHeight,
                SkyRadiance = SkyRadiance,
                CameraPosition = CameraPosition,
                ShadowMapSize = ShadowMapSize == 0 ? 2048u : ShadowMapSize,
                ViewProjection = ViewProjection,
                ShadowViewProjection = ShadowViewProjection,
                Lights = LightPointer,
                LightCount = checked((uint)Lights.Length),
                PointLightCount = checked((uint)PointLights.Length),
                PointLights = PointLightPointer,
                SpotLights = SpotLightPointer,
                SpotLightCount = checked((uint)SpotLights.Length),
                DrawCount = checked((uint)DrawArray.Length),
                Draws = DrawPointer,
                SkinMatrices = SkinPointer,
                SkinMatrixCount = checked((uint)SkinArray.Length),
                ShadowEnabled = ShadowEnabled ? 1u : 0u,
                ShadowNormalBias = ShadowNormalBias,
                EnvironmentFlags = EnvironmentFlags,
                SkyZenithColor = Environment.SkyZenithColor,
                FogStart = Environment.FogStart,
                SkyHorizonColor = Environment.SkyHorizonColor,
                FogDensity = Environment.FogDensity,
                SkyGroundColor = Environment.SkyGroundColor,
                ReservedEnv0 = 0.0f,
                FogColor = Environment.FogColor,
                ReservedEnv1 = 0u,
                PostProcessFlags = PostProcessFlags,
                ToneMappingMode = (uint)PostProcess.ToneMappingMode,
                Exposure = PostProcess.Exposure,
                BloomThreshold = PostProcess.BloomThreshold,
                BloomIntensity = PostProcess.BloomIntensity,
                BloomRadius = PostProcess.BloomRadius,
                SsaoRadius = PostProcess.SsaoRadius,
                SsaoIntensity = PostProcess.SsaoIntensity,
                SsaoBias = PostProcess.SsaoBias,
                VignetteIntensity = PostProcess.VignetteIntensity,
                IblIntensity = PostProcess.IblIntensity,
                ReservedPost0 = 0u,
            };
            return SubmitSceneCallback((IntPtr)(&NativeFrame));
        }
    }

    private static bool EnsureTexture(
        GpuTexturePayload? Texture,
        HashSet<NativeGpuResourceId> Uploaded,
        Func<IntPtr, bool> EnsureTextureCallback)
    {
        if (Texture is null)
        {
            return true;
        }
        var Id = TextureResourceId(Texture);
        if (!Uploaded.Add(Id))
        {
            return true;
        }
        var Pixels = Texture.PixelSpan;
        fixed (byte* PixelPointer = Pixels)
        {
            var Upload = new NativeGpuTextureUpload
            {
                Resource = Id,
                Pixels = PixelPointer,
                Width = checked((uint)Texture.Width),
                Height = checked((uint)Texture.Height),
                Format = (uint)Texture.ColorSpace,
                WrapU = (uint)Texture.WrapU,
                WrapV = (uint)Texture.WrapV,
                Filter = (uint)Texture.Filter,
                GenerateMipmaps = Texture.GenerateMipmaps ? (byte)1 : (byte)0,
            };
            return EnsureTextureCallback((IntPtr)(&Upload));
        }
    }

    private static NativeGpuResourceId ResourceId(GpuMeshPayload Payload,
        int Section)
    {
        return new NativeGpuResourceId(Payload.ResourceIdHigh, Payload.ResourceIdLow, checked((uint)Section));
    }

    private static NativeGpuResourceId TextureResourceId(GpuTexturePayload Payload)
    {
        return new NativeGpuResourceId(Payload.ResourceIdHigh, Payload.ResourceIdLow, 0u);
    }
}
