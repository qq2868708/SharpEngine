using SharpEngine.Rendering;
using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

internal static class MaterialPreviewRenderer
{
    private static readonly Vector3 LightDirection = Vector3.Normalize(
        new Vector3(0.35f, 0.8f, 0.45f));

    public static ViewportFrame BuildMeshFrame(
        IReadOnlyList<AssetVector3> SourcePositions, IReadOnlyList<int> Indices,
        UiRect Bounds, Vector4 BaseColor, Camera3D Camera,
        float Metallic = 0.0f, float Roughness = 0.7f,
        IReadOnlyList<AssetVector2>? SourceUvs = null,
        DecodedTextureAsset? AlbedoTexture = null)
    {
        var Positions = SourcePositions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)).ToArray();
        Vector2[]? Uvs = SourceUvs?.Select(Uv => new Vector2(Uv.U, Uv.V)).ToArray();
        return BuildMeshFrame(Positions, Indices, Bounds, BaseColor, Camera,
            Metallic, Roughness, Uvs, AlbedoTexture);
    }

    public static ViewportFrame BuildMeshFrame(
        IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices,
        UiRect Bounds, Vector4 BaseColor, Camera3D Camera,
        float Metallic = 0.0f, float Roughness = 0.7f,
        IReadOnlyList<Vector2>? Uvs = null,
        DecodedTextureAsset? AlbedoTexture = null)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0 || Positions.Count < 3)
        {
            return new ViewportFrame(Bounds, [], []);
        }

        var ViewProjection = Camera.ViewProjection(Bounds.Width / Bounds.Height);
        var ClampedMetallic = Math.Clamp(Metallic, 0.0f, 1.0f);
        var ClampedRoughness = Math.Clamp(Roughness, 0.04f, 1.0f);
        var HasUvs = Uvs is not null && Uvs.Count == Positions.Count;
        var Triangles = new List<ViewportVertex>(Indices.Count);
        for (var Index = 0; Index + 2 < Indices.Count; Index += 3)
        {
            var Index0 = Indices[Index];
            var Index1 = Indices[Index + 1];
            var Index2 = Indices[Index + 2];
            var Position0 = Positions[Index0];
            var Position1 = Positions[Index1];
            var Position2 = Positions[Index2];
            var Normal = Vector3.Cross(Position1 - Position0, Position2 - Position0);
            if (Normal.LengthSquared() < 1e-8f)
            {
                continue;
            }

            Normal = Vector3.Normalize(Normal);
            var Albedo = new Vector3(BaseColor.X, BaseColor.Y, BaseColor.Z);
            if (AlbedoTexture is not null)
            {
                Vector2 CentroidUv;
                if (HasUvs)
                {
                    CentroidUv = (Uvs![Index0] + Uvs![Index1] + Uvs![Index2]) / 3.0f;
                }
                else
                {
                    var LocalCentroid = (Position0 + Position1 + Position2) / 3.0f;
                    CentroidUv = GpuSceneBuilder.FallbackBoxUv(LocalCentroid, Normal);
                }
                var Sample = SampleTexture(AlbedoTexture, CentroidUv);
                Albedo = new Vector3(Albedo.X * Sample.X, Albedo.Y * Sample.Y, Albedo.Z * Sample.Z);
            }

            var Centroid = (Position0 + Position1 + Position2) / 3.0f;
            var ViewDir = Vector3.Normalize(Camera.Position - Centroid);
            var HalfVec = Vector3.Normalize(ViewDir + LightDirection);
            var NdotL = MathF.Max(0.0f, Vector3.Dot(Normal, LightDirection));
            var NdotH = MathF.Max(0.0f, Vector3.Dot(Normal, HalfVec));
            var Alpha = ClampedRoughness * ClampedRoughness;
            var Alpha2 = Alpha * Alpha;
            var Denom = NdotH * NdotH * (Alpha2 - 1.0f) + 1.0f;
            var SpecDist = Alpha2 / MathF.Max(1e-5f, Denom * Denom);
            var F0 = Vector3.Lerp(new Vector3(0.04f), Albedo, ClampedMetallic);
            var Direct = (Albedo * (1.0f - ClampedMetallic) + F0 * (SpecDist * 0.25f)) * (0.78f * NdotL);
            var Ambient = (Albedo * (1.0f - 0.5f * ClampedMetallic) + F0 * (1.0f - ClampedRoughness) * 0.35f) * 0.22f;
            var Shaded = Direct + Ambient;
            var Color = new Vector4(
                Math.Clamp(Shaded.X, 0.0f, 1.0f),
                Math.Clamp(Shaded.Y, 0.0f, 1.0f),
                Math.Clamp(Shaded.Z, 0.0f, 1.0f),
                BaseColor.W);
            var Clip0 = Vector4.Transform(new Vector4(Position0, 1), ViewProjection);
            var Clip1 = Vector4.Transform(new Vector4(Position1, 1), ViewProjection);
            var Clip2 = Vector4.Transform(new Vector4(Position2, 1), ViewProjection);
            if (!CanProject(Clip0) || !CanProject(Clip1) || !CanProject(Clip2))
            {
                continue;
            }

            Triangles.Add(ToVertex(Clip0, Bounds, Color));
            Triangles.Add(ToVertex(Clip1, Bounds, Color));
            Triangles.Add(ToVertex(Clip2, Bounds, Color));
        }

        return new ViewportFrame(Bounds, Triangles.ToArray(), []);
    }

    private static Vector3 SampleTexture(DecodedTextureAsset Texture, Vector2 Uv)
    {
        var U = Uv.X - MathF.Floor(Uv.X);
        var V = Uv.Y - MathF.Floor(Uv.Y);
        var Width = Texture.Image.Width;
        var Height = Texture.Image.Height;
        var X = Math.Clamp((int)MathF.Floor(U * Width), 0, Width - 1);
        var Y = Math.Clamp((int)MathF.Floor(V * Height), 0, Height - 1);
        var Offset = (Y * Width + X) * 4;
        var Pixels = Texture.Image.RgbaPixels;
        return new Vector3(
            Pixels[Offset] / 255.0f,
            Pixels[Offset + 1] / 255.0f,
            Pixels[Offset + 2] / 255.0f);
    }

    private static bool CanProject(Vector4 Value) => Value.W > 0.001f &&
        float.IsFinite(Value.X) && float.IsFinite(Value.Y) &&
        float.IsFinite(Value.Z) && float.IsFinite(Value.W);

    private static ViewportVertex ToVertex(Vector4 Clip, UiRect Bounds,
        Vector4 Color)
    {
        var ReciprocalW = 1 / Clip.W;
        return new ViewportVertex(
            (Clip.X * ReciprocalW + 1) * 0.5f * Bounds.Width,
            (1 - Clip.Y * ReciprocalW) * 0.5f * Bounds.Height,
            Math.Clamp(Clip.Z * ReciprocalW, 0, 1),
            Color.X, Color.Y, Color.Z, Color.W);
    }
}
