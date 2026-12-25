using System.Numerics;
using SharpEngine.Mathematics;

namespace SharpEngine.Physics;

internal enum PhysicsShapeKind
{
    Box = 0,
    Sphere = 1,
    Capsule = 2,
    Mesh = 3,
}

internal readonly struct SymmetricMatrix3x3
{
    public static readonly SymmetricMatrix3x3 Zero = new(0f, 0f, 0f, 0f, 0f, 0f);

    public readonly float M00;
    public readonly float M01;
    public readonly float M02;
    public readonly float M11;
    public readonly float M12;
    public readonly float M22;

    public SymmetricMatrix3x3(float M00, float M01, float M02, float M11, float M12, float M22)
    {
        this.M00 = M00;
        this.M01 = M01;
        this.M02 = M02;
        this.M11 = M11;
        this.M12 = M12;
        this.M22 = M22;
    }

    public Vector3 Transform(Vector3 Value)
    {
        return new Vector3(
            M00 * Value.X + M01 * Value.Y + M02 * Value.Z,
            M01 * Value.X + M11 * Value.Y + M12 * Value.Z,
            M02 * Value.X + M12 * Value.Y + M22 * Value.Z);
    }
}

internal sealed class PhysicsColliderGeometry
{
    public readonly PhysicsColliderInput Input;
    public readonly PhysicsShapeKind Kind;
    public readonly bool IsValid;
    public readonly bool UseGjkFallback;
    public readonly Matrix4x4 TransposeWorldMatrix;
    public readonly Matrix4x4 InverseWorldMatrix;
    public readonly Vector3 WorldCenter;
    public readonly Vector3 AxisX;
    public readonly Vector3 AxisY;
    public readonly Vector3 AxisZ;
    public readonly Vector3 HalfExtents;
    public readonly float WorldRadius;
    public readonly float WorldHalfSegment;
    public readonly Vector3 SegmentA;
    public readonly Vector3 SegmentB;
    public readonly Vector3 AabbMin;
    public readonly Vector3 AabbMax;
    public readonly Vector3 LocalHalfSize;
    public readonly float LocalRadius;
    public readonly float LocalHalfSegment;
    public readonly PhysicsMeshBvh? MeshBvh;
    public readonly bool DoubleSided;

    public PhysicsColliderGeometry(PhysicsColliderInput Input)
    {
        this.Input = Input;
        AxisX = Vector3.UnitX;
        AxisY = Vector3.UnitY;
        AxisZ = Vector3.UnitZ;

        if (Input.TypeId == "engine.box-collider")
        {
            Kind = PhysicsShapeKind.Box;
        }
        else if (Input.TypeId == "engine.sphere-collider")
        {
            Kind = PhysicsShapeKind.Sphere;
        }
        else if (Input.TypeId == "engine.capsule-collider")
        {
            Kind = PhysicsShapeKind.Capsule;
        }
        else if (Input.TypeId == "engine.mesh-collider")
        {
            Kind = PhysicsShapeKind.Mesh;
        }
        else
        {
            IsValid = false;
            return;
        }

        var FiniteTransform = TransformMath.IsAffine(Input.WorldMatrix) && VectorMath.IsFinite(Input.Center);
        if (!FiniteTransform)
        {
            IsValid = false;
            return;
        }

        var Invertible = TransformMath.TryInverse(Input.WorldMatrix, out InverseWorldMatrix);
        if (!Invertible)
        {
            IsValid = false;
            return;
        }

        if (Kind == PhysicsShapeKind.Mesh)
        {
            if (Input.MeshBvh is null || Input.MeshBvh.TriangleCount <= 0)
            {
                IsValid = false;
                return;
            }

            MeshBvh = Input.MeshBvh;
            DoubleSided = Input.DoubleSided;
            TransposeWorldMatrix = Matrix4x4.Transpose(Input.WorldMatrix);
            UseGjkFallback = false;

            var LocalMin = MeshBvh.BoundsMin + Input.Center;
            var LocalMax = MeshBvh.BoundsMax + Input.Center;
            var LocalMid = (LocalMin + LocalMax) * 0.5f;
            WorldCenter = Vector3.Transform(LocalMid, Input.WorldMatrix);

            var WorldMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var WorldMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (var Corner = 0; Corner < 8; Corner++)
            {
                var LocalCorner = new Vector3(
                    (Corner & 1) != 0 ? LocalMax.X : LocalMin.X,
                    (Corner & 2) != 0 ? LocalMax.Y : LocalMin.Y,
                    (Corner & 4) != 0 ? LocalMax.Z : LocalMin.Z);
                var WorldCorner = Vector3.Transform(LocalCorner, Input.WorldMatrix);
                WorldMin = Vector3.Min(WorldMin, WorldCorner);
                WorldMax = Vector3.Max(WorldMax, WorldCorner);
            }

            AabbMin = WorldMin;
            AabbMax = WorldMax;
            IsValid = VectorMath.IsFinite(WorldCenter) && VectorMath.IsFinite(AabbMin) && VectorMath.IsFinite(AabbMax);
            return;
        }

        if (Kind == PhysicsShapeKind.Box)
        {
            var ValidSize = VectorMath.IsFinite(Input.Size) && Input.Size.X > 0f && Input.Size.Y > 0f && Input.Size.Z > 0f;
            if (!ValidSize)
            {
                IsValid = false;
                return;
            }
            LocalHalfSize = Input.Size * 0.5f;
        }
        else if (Kind == PhysicsShapeKind.Sphere)
        {
            var ValidRadius = float.IsFinite(Input.Radius) && Input.Radius > 0f;
            if (!ValidRadius)
            {
                IsValid = false;
                return;
            }
            LocalRadius = Input.Radius;
        }
        else
        {
            var ValidCapsule = float.IsFinite(Input.Radius) && float.IsFinite(Input.Height) &&
                Input.Radius > 0f && Input.Height >= 2f * Input.Radius;
            if (!ValidCapsule)
            {
                IsValid = false;
                return;
            }
            LocalRadius = Input.Radius;
            LocalHalfSegment = MathF.Max(0f, Input.Height * 0.5f - Input.Radius);
        }

        TransposeWorldMatrix = Matrix4x4.Transpose(Input.WorldMatrix);
        WorldCenter = Vector3.Transform(Input.Center, Input.WorldMatrix);
        if (!VectorMath.IsFinite(WorldCenter))
        {
            IsValid = false;
            return;
        }

        var Decomposed = TransformMath.TryDecompose(Input.WorldMatrix, out _, out var Rotation, out var Scale);
        if (!Decomposed)
        {
            UseGjkFallback = true;
        }
        else
        {
            var UnitRotation = QuaternionMath.Normalize(Rotation);
            AxisX = Vector3.Transform(Vector3.UnitX, UnitRotation);
            AxisY = Vector3.Transform(Vector3.UnitY, UnitRotation);
            AxisZ = Vector3.Transform(Vector3.UnitZ, UnitRotation);
            var AbsScaleX = MathF.Abs(Scale.X);
            var AbsScaleY = MathF.Abs(Scale.Y);
            var AbsScaleZ = MathF.Abs(Scale.Z);

            if (Kind == PhysicsShapeKind.Box)
            {
                HalfExtents = new Vector3(
                    LocalHalfSize.X * AbsScaleX,
                    LocalHalfSize.Y * AbsScaleY,
                    LocalHalfSize.Z * AbsScaleZ);
                UseGjkFallback = false;
            }
            else
            {
                var UniformScale = MathF.Abs(AbsScaleX - AbsScaleY) <= 1e-4f &&
                    MathF.Abs(AbsScaleY - AbsScaleZ) <= 1e-4f;
                if (!UniformScale)
                {
                    UseGjkFallback = true;
                }
                else
                {
                    WorldRadius = LocalRadius * AbsScaleX;
                    WorldHalfSegment = LocalHalfSegment * AbsScaleY;
                    SegmentA = WorldCenter - AxisY * WorldHalfSegment;
                    SegmentB = WorldCenter + AxisY * WorldHalfSegment;
                    UseGjkFallback = false;
                }
            }
        }

        var MinX = Support(-Vector3.UnitX).X;
        var MinY = Support(-Vector3.UnitY).Y;
        var MinZ = Support(-Vector3.UnitZ).Z;
        var MaxX = Support(Vector3.UnitX).X;
        var MaxY = Support(Vector3.UnitY).Y;
        var MaxZ = Support(Vector3.UnitZ).Z;
        AabbMin = new Vector3(MinX, MinY, MinZ);
        AabbMax = new Vector3(MaxX, MaxY, MaxZ);

        IsValid = VectorMath.IsFinite(AabbMin) && VectorMath.IsFinite(AabbMax);
    }

    public Vector3 Support(Vector3 WorldDirection)
    {
        var LocalDirection = Vector3.TransformNormal(WorldDirection, TransposeWorldMatrix);
        Vector3 LocalPoint;
        if (Kind == PhysicsShapeKind.Box)
        {
            LocalPoint = new Vector3(
                LocalDirection.X >= 0f ? LocalHalfSize.X : -LocalHalfSize.X,
                LocalDirection.Y >= 0f ? LocalHalfSize.Y : -LocalHalfSize.Y,
                LocalDirection.Z >= 0f ? LocalHalfSize.Z : -LocalHalfSize.Z);
        }
        else
        {
            var UnitLocal = NormalizeOrUnitX(LocalDirection);
            LocalPoint = UnitLocal * LocalRadius;
            if (Kind == PhysicsShapeKind.Capsule && LocalHalfSegment > 0f)
            {
                LocalPoint.Y += LocalDirection.Y >= 0f ? LocalHalfSegment : -LocalHalfSegment;
            }
        }
        return Vector3.Transform(Input.Center + LocalPoint, Input.WorldMatrix);
    }

    public Vector3 GetAxis(int Index)
    {
        if (Index == 0)
        {
            return AxisX;
        }
        if (Index == 1)
        {
            return AxisY;
        }
        return AxisZ;
    }

    public float GetHalfExtent(int Index)
    {
        if (Index == 0)
        {
            return HalfExtents.X;
        }
        if (Index == 1)
        {
            return HalfExtents.Y;
        }
        return HalfExtents.Z;
    }

    public float GetMinCharacteristicRadius()
    {
        if (Kind == PhysicsShapeKind.Mesh)
        {
            return 0f;
        }
        if (!UseGjkFallback)
        {
            if (Kind == PhysicsShapeKind.Box)
            {
                return MathF.Min(HalfExtents.X, MathF.Min(HalfExtents.Y, HalfExtents.Z));
            }
            return WorldRadius;
        }
        var Extent = (AabbMax - AabbMin) * 0.5f;
        return MathF.Min(Extent.X, MathF.Min(Extent.Y, Extent.Z));
    }

    public PhysicsColliderGeometry WithWorldTranslationOffset(Vector3 Delta)
    {
        var Shifted = Input.WorldMatrix;
        Shifted.M41 += Delta.X;
        Shifted.M42 += Delta.Y;
        Shifted.M43 += Delta.Z;
        var Updated = Input with
        {
            WorldMatrix = Shifted,
        };
        return new PhysicsColliderGeometry(Updated);
    }

    public PhysicsColliderGeometry WithRigidDelta(Vector3 PivotWorld, Vector3 DeltaTranslation, Quaternion DeltaRotation)
    {
        var HasRotation = MathF.Abs(DeltaRotation.X) > 1e-6f ||
            MathF.Abs(DeltaRotation.Y) > 1e-6f ||
            MathF.Abs(DeltaRotation.Z) > 1e-6f;
        if (!HasRotation)
        {
            return WithWorldTranslationOffset(DeltaTranslation);
        }

        var MovedMatrix = Input.WorldMatrix *
            Matrix4x4.CreateTranslation(-PivotWorld) *
            Matrix4x4.CreateFromQuaternion(DeltaRotation) *
            Matrix4x4.CreateTranslation(PivotWorld + DeltaTranslation);
        var Updated = Input with
        {
            WorldMatrix = MovedMatrix,
        };
        return new PhysicsColliderGeometry(Updated);
    }

    private static Vector3 NormalizeOrUnitX(Vector3 Value)
    {
        var LengthSquared = Value.LengthSquared();
        if (LengthSquared <= 1e-20f || !float.IsFinite(LengthSquared))
        {
            return Vector3.UnitX;
        }
        return Value / MathF.Sqrt(LengthSquared);
    }
}

internal static class PhysicsShapes
{
    private const float MinimumInertia = 1e-6f;
    private const float DefaultColliderlessRadius = 0.5f;

    public static Vector3 ComputeLocalInverseInertia(
        float Mass,
        Vector3 BodyPosition,
        Quaternion BodyOrientation,
        IReadOnlyList<PhysicsColliderGeometry> SolidColliders)
    {
        var SafeMass = MathF.Max(Mass, PhysicsSettings.MinimumMass);
        if (SolidColliders.Count == 0)
        {
            var DefaultInertia = 0.4f * SafeMass * DefaultColliderlessRadius * DefaultColliderlessRadius;
            var DefaultInv = 1f / MathF.Max(DefaultInertia, MinimumInertia);
            return new Vector3(DefaultInv, DefaultInv, DefaultInv);
        }

        var Volumes = new float[SolidColliders.Count];
        var TotalVolume = 0f;
        for (var Index = 0; Index < SolidColliders.Count; Index++)
        {
            var Volume = EstimateVolume(SolidColliders[Index]);
            Volumes[Index] = Volume;
            TotalVolume += Volume;
        }

        var InverseBodyRotation = Quaternion.Inverse(QuaternionMath.Normalize(BodyOrientation));
        var TotalIx = 0f;
        var TotalIy = 0f;
        var TotalIz = 0f;

        for (var Index = 0; Index < SolidColliders.Count; Index++)
        {
            var Collider = SolidColliders[Index];
            var PartMass = TotalVolume > 1e-12f
                ? SafeMass * (Volumes[Index] / TotalVolume)
                : SafeMass / SolidColliders.Count;

            var PartInertia = ComputeShapePrincipalInertia(Collider, PartMass);
            var WorldOffset = Collider.WorldCenter - BodyPosition;
            var LocalOffset = Vector3.Transform(WorldOffset, InverseBodyRotation);

            var OffsetX = LocalOffset.X;
            var OffsetY = LocalOffset.Y;
            var OffsetZ = LocalOffset.Z;

            TotalIx += PartInertia.X + PartMass * (OffsetY * OffsetY + OffsetZ * OffsetZ);
            TotalIy += PartInertia.Y + PartMass * (OffsetX * OffsetX + OffsetZ * OffsetZ);
            TotalIz += PartInertia.Z + PartMass * (OffsetX * OffsetX + OffsetY * OffsetY);
        }

        return new Vector3(
            1f / MathF.Max(TotalIx, MinimumInertia),
            1f / MathF.Max(TotalIy, MinimumInertia),
            1f / MathF.Max(TotalIz, MinimumInertia));
    }

    public static SymmetricMatrix3x3 ComputeWorldInverseInertia(
        Vector3 InvInertiaLocal,
        Quaternion Orientation,
        Vector3 RotationFreezeMask)
    {
        var UnitRotation = QuaternionMath.Normalize(Orientation);
        var AxisX = Vector3.Transform(Vector3.UnitX, UnitRotation);
        var AxisY = Vector3.Transform(Vector3.UnitY, UnitRotation);
        var AxisZ = Vector3.Transform(Vector3.UnitZ, UnitRotation);

        var Ix = InvInertiaLocal.X;
        var Iy = InvInertiaLocal.Y;
        var Iz = InvInertiaLocal.Z;

        var M00 = Ix * AxisX.X * AxisX.X + Iy * AxisY.X * AxisY.X + Iz * AxisZ.X * AxisZ.X;
        var M01 = Ix * AxisX.X * AxisX.Y + Iy * AxisY.X * AxisY.Y + Iz * AxisZ.X * AxisZ.Y;
        var M02 = Ix * AxisX.X * AxisX.Z + Iy * AxisY.X * AxisY.Z + Iz * AxisZ.X * AxisZ.Z;
        var M11 = Ix * AxisX.Y * AxisX.Y + Iy * AxisY.Y * AxisY.Y + Iz * AxisZ.Y * AxisZ.Y;
        var M12 = Ix * AxisX.Y * AxisX.Z + Iy * AxisY.Y * AxisY.Z + Iz * AxisZ.Y * AxisZ.Z;
        var M22 = Ix * AxisX.Z * AxisX.Z + Iy * AxisY.Z * AxisY.Z + Iz * AxisZ.Z * AxisZ.Z;

        var MaskX = RotationFreezeMask.X;
        var MaskY = RotationFreezeMask.Y;
        var MaskZ = RotationFreezeMask.Z;

        return new SymmetricMatrix3x3(
            M00 * MaskX * MaskX,
            M01 * MaskX * MaskY,
            M02 * MaskX * MaskZ,
            M11 * MaskY * MaskY,
            M12 * MaskY * MaskZ,
            M22 * MaskZ * MaskZ);
    }

    private static float EstimateVolume(PhysicsColliderGeometry Collider)
    {
        if (Collider.Kind == PhysicsShapeKind.Mesh)
        {
            var Extent = Collider.AabbMax - Collider.AabbMin;
            return MathF.Max(Extent.X * Extent.Y * Extent.Z, 1e-6f);
        }
        var Scale = ExtractAxisLengths(Collider.Input.WorldMatrix);
        if (Collider.Kind == PhysicsShapeKind.Box)
        {
            var FullX = Collider.Input.Size.X * Scale.X;
            var FullY = Collider.Input.Size.Y * Scale.Y;
            var FullZ = Collider.Input.Size.Z * Scale.Z;
            return MathF.Max(FullX * FullY * FullZ, 1e-6f);
        }
        if (Collider.Kind == PhysicsShapeKind.Sphere)
        {
            var Rx = Collider.Input.Radius * Scale.X;
            var Ry = Collider.Input.Radius * Scale.Y;
            var Rz = Collider.Input.Radius * Scale.Z;
            return MathF.Max((4f / 3f) * MathF.PI * Rx * Ry * Rz, 1e-6f);
        }

        var Radius = Collider.Input.Radius * MathF.Max(Scale.X, Scale.Z);
        var CylinderHeight = MathF.Max(0f, Collider.Input.Height - 2f * Collider.Input.Radius) * Scale.Y;
        var CylinderVolume = MathF.PI * Radius * Radius * CylinderHeight;
        var HemisphereVolume = (4f / 3f) * MathF.PI * Radius * Radius * Radius;
        return MathF.Max(CylinderVolume + HemisphereVolume, 1e-6f);
    }

    private static Vector3 ComputeShapePrincipalInertia(PhysicsColliderGeometry Collider, float PartMass)
    {
        if (Collider.Kind == PhysicsShapeKind.Mesh)
        {
            var Extent = Collider.AabbMax - Collider.AabbMin;
            var Factor = PartMass / 12f;
            return new Vector3(
                Factor * (Extent.Y * Extent.Y + Extent.Z * Extent.Z),
                Factor * (Extent.X * Extent.X + Extent.Z * Extent.Z),
                Factor * (Extent.X * Extent.X + Extent.Y * Extent.Y));
        }
        var Scale = ExtractAxisLengths(Collider.Input.WorldMatrix);
        if (Collider.Kind == PhysicsShapeKind.Box)
        {
            var FullX = Collider.Input.Size.X * Scale.X;
            var FullY = Collider.Input.Size.Y * Scale.Y;
            var FullZ = Collider.Input.Size.Z * Scale.Z;
            var Factor = PartMass / 12f;
            return new Vector3(
                Factor * (FullY * FullY + FullZ * FullZ),
                Factor * (FullX * FullX + FullZ * FullZ),
                Factor * (FullX * FullX + FullY * FullY));
        }

        if (Collider.Kind == PhysicsShapeKind.Sphere)
        {
            var Rx = Collider.Input.Radius * Scale.X;
            var Ry = Collider.Input.Radius * Scale.Y;
            var Rz = Collider.Input.Radius * Scale.Z;
            var Factor = 0.2f * PartMass;
            return new Vector3(
                Factor * (Ry * Ry + Rz * Rz),
                Factor * (Rx * Rx + Rz * Rz),
                Factor * (Rx * Rx + Ry * Ry));
        }

        var Radius = Collider.Input.Radius * (0.5f * (Scale.X + Scale.Z));
        var CylinderLength = MathF.Max(0f, Collider.Input.Height - 2f * Collider.Input.Radius) * Scale.Y;
        var RadiusSq = Radius * Radius;
        var CylinderVolume = MathF.PI * RadiusSq * CylinderLength;
        var HemisphereVolume = (4f / 3f) * MathF.PI * RadiusSq * Radius;
        var TotalVolume = CylinderVolume + HemisphereVolume;
        var CylinderMass = TotalVolume > 1e-12f ? PartMass * (CylinderVolume / TotalVolume) : 0f;
        var HemisphereMass = PartMass - CylinderMass;

        var Iy = 0.5f * CylinderMass * RadiusSq + 0.4f * HemisphereMass * RadiusSq;
        var Ixz = CylinderMass * ((1f / 12f) * CylinderLength * CylinderLength + 0.25f * RadiusSq) +
            HemisphereMass * (0.4f * RadiusSq + 0.25f * CylinderLength * CylinderLength + 0.375f * CylinderLength * Radius);
        return new Vector3(Ixz, Iy, Ixz);
    }

    private static Vector3 ExtractAxisLengths(Matrix4x4 WorldMatrix)
    {
        var LengthX = new Vector3(WorldMatrix.M11, WorldMatrix.M12, WorldMatrix.M13).Length();
        var LengthY = new Vector3(WorldMatrix.M21, WorldMatrix.M22, WorldMatrix.M23).Length();
        var LengthZ = new Vector3(WorldMatrix.M31, WorldMatrix.M32, WorldMatrix.M33).Length();
        return new Vector3(
            MathF.Max(LengthX, 1e-5f),
            MathF.Max(LengthY, 1e-5f),
            MathF.Max(LengthZ, 1e-5f));
    }
}
