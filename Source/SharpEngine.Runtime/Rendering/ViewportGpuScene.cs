using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Rendering;

/// <summary>Directional light in a viewport-submitted GPU scene.</summary>
public readonly record struct ViewportGpuLight(
    Vector3 Direction,
    Vector3 Radiance,
    bool CastShadows = false,
    float ShadowBias = 0.0015f,
    float ShadowNormalBias = 0.02f);

/// <summary>Cached GPU mesh geometry handle decoupled from World or asset registries.</summary>
public sealed class ViewportGpuMesh
{
    private readonly GpuMeshPayload PayloadValue;

    private ViewportGpuMesh(GpuMeshPayload Payload)
    {
        PayloadValue = Payload;
    }

    internal GpuMeshPayload Payload
    {
        get
        {
            return PayloadValue;
        }
    }

    public string ResourceKey
    {
        get
        {
            return PayloadValue.ResourceKey;
        }
    }

    public bool Skinned
    {
        get
        {
            return PayloadValue.Skinned;
        }
    }

    public int VertexCount
    {
        get
        {
            return PayloadValue.Vertices.Count;
        }
    }

    public int TriangleCount
    {
        get
        {
            return PayloadValue.Vertices.Count / 3;
        }
    }

    public ulong ResourceIdHigh
    {
        get
        {
            return PayloadValue.ResourceIdHigh;
        }
    }

    public ulong ResourceIdLow
    {
        get
        {
            return PayloadValue.ResourceIdLow;
        }
    }

    public static ViewportGpuMesh CreateStatic(string ResourceKey,
        IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices,
        IReadOnlyList<Vector2>? Uvs = null)
    {
        if (string.IsNullOrWhiteSpace(ResourceKey))
        {
            throw new ArgumentException("GPU mesh resource key is required", nameof(ResourceKey));
        }
        ArgumentNullException.ThrowIfNull(Positions);
        ArgumentNullException.ThrowIfNull(Indices);
        if (Positions.Count < 3)
        {
            throw new ArgumentException("GPU mesh requires at least 3 vertex positions", nameof(Positions));
        }
        if (Indices.Count < 3 || Indices.Count % 3 != 0)
        {
            throw new ArgumentException("GPU mesh requires non-empty triangle indices", nameof(Indices));
        }
        foreach (var Index in Indices)
        {
            if (Index < 0 || Index >= Positions.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(Indices), Index,
                    "Triangle index is outside the vertex position range");
            }
        }
        var Payload = GpuSceneBuilder.CreateProceduralStaticPayload(ResourceKey, Positions, Indices, Uvs);
        return new ViewportGpuMesh(Payload);
    }

    public static ViewportGpuMesh FromPayload(GpuMeshPayload Payload)
    {
        ArgumentNullException.ThrowIfNull(Payload);
        return new ViewportGpuMesh(Payload);
    }
}

/// <summary>Single mesh draw entry for a generic GPU-rendered 3D viewport.</summary>
public sealed record ViewportGpuDraw(
    ViewportGpuMesh Mesh,
    Matrix4x4 Model,
    Vector4 Color,
    IReadOnlyList<Matrix4x4>? SkinMatrices = null,
    bool Selected = false,
    float Metallic = 0.0f,
    float Roughness = 0.7f,
    float NormalScale = 1.0f,
    GpuTexturePayload? AlbedoTexture = null,
    GpuTexturePayload? NormalTexture = null,
    GpuTexturePayload? MetallicRoughnessTexture = null,
    bool CastShadow = true,
    MaterialBlendMode BlendMode = MaterialBlendMode.Opaque,
    bool Unlit = false,
    Vector3 EmissiveColor = default,
    float EmissiveIntensity = 0.0f);

/// <summary>World-free retained GPU scene frame submitted by a Viewport3D host.</summary>
public sealed record ViewportGpuScene(
    UiRect Bounds,
    Matrix4x4 ViewProjection,
    Vector3 SkyRadiance,
    IReadOnlyList<ViewportGpuLight> Lights,
    IReadOnlyList<ViewportGpuDraw> Draws,
    Vector3 CameraPosition = default,
    IReadOnlyList<GpuPointLight>? PointLights = null,
    IReadOnlyList<GpuSpotLight>? SpotLights = null,
    Matrix4x4 ShadowViewProjection = default,
    bool ShadowEnabled = false,
    uint ShadowMapSize = 2048u,
    float ShadowNormalBias = 0.02f,
    GpuEnvironmentSettings Environment = default,
    GpuPostProcessSettings? PostProcess = null);
