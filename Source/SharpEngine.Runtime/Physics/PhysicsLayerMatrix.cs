using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpEngine.Physics;

/// <summary>32x32 symmetric layer collision matrix with per-collider mask filtering.</summary>
public sealed class PhysicsLayerMatrix
{
    public const int LayerCount = 32;

    private readonly uint[] LayerMasks = new uint[LayerCount];

    public PhysicsLayerMatrix()
    {
        ResetAll();
    }

    private PhysicsLayerMatrix(uint[] SourceMasks)
    {
        Array.Copy(SourceMasks, LayerMasks, LayerCount);
    }

    public static PhysicsLayerMatrix CreateDefault()
    {
        return new PhysicsLayerMatrix();
    }

    public void SetLayerCollision(int LayerA, int LayerB, bool Collide)
    {
        ValidateLayerIndex(LayerA, nameof(LayerA));
        ValidateLayerIndex(LayerB, nameof(LayerB));

        var BitB = 1u << LayerB;
        var BitA = 1u << LayerA;
        if (Collide)
        {
            LayerMasks[LayerA] |= BitB;
            LayerMasks[LayerB] |= BitA;
        }
        else
        {
            LayerMasks[LayerA] &= ~BitB;
            LayerMasks[LayerB] &= ~BitA;
        }
    }

    public bool CanLayersCollide(int LayerA, int LayerB)
    {
        if (LayerA < 0 || LayerA >= LayerCount || LayerB < 0 || LayerB >= LayerCount)
        {
            return false;
        }
        return (LayerMasks[LayerA] & (1u << LayerB)) != 0u;
    }

    public bool CanCollide(int LayerA, uint CollisionMaskA, int LayerB, uint CollisionMaskB)
    {
        if (!CanLayersCollide(LayerA, LayerB))
        {
            return false;
        }
        var AAcceptsB = (CollisionMaskA & (1u << LayerB)) != 0u;
        var BAcceptsA = (CollisionMaskB & (1u << LayerA)) != 0u;
        return AAcceptsB && BAcceptsA;
    }

    public uint GetLayerMask(int Layer)
    {
        ValidateLayerIndex(Layer, nameof(Layer));
        return LayerMasks[Layer];
    }

    public void SetLayerMask(int Layer, uint Mask)
    {
        ValidateLayerIndex(Layer, nameof(Layer));
        LayerMasks[Layer] = Mask;
        var LayerBit = 1u << Layer;
        for (var Other = 0; Other < LayerCount; Other++)
        {
            if (Other == Layer)
            {
                continue;
            }
            var Collides = (Mask & (1u << Other)) != 0u;
            if (Collides)
            {
                LayerMasks[Other] |= LayerBit;
            }
            else
            {
                LayerMasks[Other] &= ~LayerBit;
            }
        }
    }

    public void ResetAll()
    {
        for (var Index = 0; Index < LayerCount; Index++)
        {
            LayerMasks[Index] = uint.MaxValue;
        }
    }

    public PhysicsLayerMatrix Clone()
    {
        return new PhysicsLayerMatrix(LayerMasks);
    }

    public JsonArray ToJson()
    {
        var Result = new JsonArray();
        for (var Index = 0; Index < LayerCount; Index++)
        {
            Result.Add(JsonValue.Create(LayerMasks[Index]));
        }
        return Result;
    }

    public static PhysicsLayerMatrix FromJson(JsonNode? Node)
    {
        var ArrayNode = Node as JsonArray;
        if (ArrayNode is null || ArrayNode.Count != LayerCount)
        {
            throw new InvalidDataException("PHYSICS_LAYER_MATRIX_INVALID: layerMatrix must be a 32-element uint array.");
        }

        var Parsed = new uint[LayerCount];
        for (var Index = 0; Index < LayerCount; Index++)
        {
            var Element = ArrayNode[Index] as JsonValue;
            if (Element is null || Element.GetValueKind() != JsonValueKind.Number)
            {
                throw new InvalidDataException($"PHYSICS_LAYER_MATRIX_INVALID: layerMatrix[{Index}] must be an unsigned 32-bit integer.");
            }
            var Success = Element.TryGetValue<uint>(out var Value);
            if (!Success)
            {
                throw new InvalidDataException($"PHYSICS_LAYER_MATRIX_INVALID: layerMatrix[{Index}] is out of uint range.");
            }
            Parsed[Index] = Value;
        }

        for (var LayerA = 0; LayerA < LayerCount; LayerA++)
        {
            for (var LayerB = LayerA + 1; LayerB < LayerCount; LayerB++)
            {
                var AB = (Parsed[LayerA] & (1u << LayerB)) != 0u;
                var BA = (Parsed[LayerB] & (1u << LayerA)) != 0u;
                if (AB != BA)
                {
                    throw new InvalidDataException($"PHYSICS_LAYER_MATRIX_ASYMMETRIC: layers {LayerA} and {LayerB} must be symmetric.");
                }
            }
        }

        return new PhysicsLayerMatrix(Parsed);
    }

    internal string ComputeFingerprint()
    {
        var Builder = new StringBuilder(LayerCount * 9);
        for (var Index = 0; Index < LayerCount; Index++)
        {
            if (Index > 0)
            {
                Builder.Append(',');
            }
            Builder.Append(LayerMasks[Index].ToString("X8", CultureInfo.InvariantCulture));
        }
        return Builder.ToString();
    }

    private static void ValidateLayerIndex(int Layer, string ParameterName)
    {
        if (Layer < 0 || Layer >= LayerCount)
        {
            throw new ArgumentOutOfRangeException(ParameterName, "Physics layer index must be within [0, 31].");
        }
    }
}
