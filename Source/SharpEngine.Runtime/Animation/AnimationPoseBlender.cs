using System.Numerics;

namespace SharpEngine.Animation;

public enum AnimationLayerBlendMode
{
    Override = 0,
    Additive = 1,
}

/// <summary>Immutable per-bone weight mask in [0, 1] used to isolate animation layers.</summary>
public sealed class AnimationBoneMask
{
    private readonly Dictionary<string, float> WeightMap;

    public static AnimationBoneMask Full
    {
        get;
    } = new AnimationBoneMask(new Dictionary<string, float>(StringComparer.Ordinal), 1f);

    public AnimationBoneMask(IReadOnlyDictionary<string, float> Weights, float DefaultWeight = 0f)
    {
        ArgumentNullException.ThrowIfNull(Weights);
        ValidateWeight(DefaultWeight, nameof(DefaultWeight));
        this.DefaultWeight = DefaultWeight;
        WeightMap = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var Entry in Weights)
        {
            if (string.IsNullOrWhiteSpace(Entry.Key))
            {
                throw new ArgumentException("Mask bone ID must be nonempty.", nameof(Weights));
            }
            ValidateWeight(Entry.Value, nameof(Weights));
            WeightMap[Entry.Key] = Entry.Value;
        }
    }

    public float DefaultWeight
    {
        get;
    }

    public IReadOnlyDictionary<string, float> Weights
    {
        get
        {
            return WeightMap;
        }
    }

    public float GetWeight(string BoneId)
    {
        var Found = WeightMap.TryGetValue(BoneId, out var Weight);
        if (Found)
        {
            return Weight;
        }
        return DefaultWeight;
    }

    public static AnimationBoneMask FromBoneSubtree(
        SkeletonAsset Skeleton,
        string RootBoneId,
        float SubtreeWeight = 1f)
    {
        ArgumentNullException.ThrowIfNull(Skeleton);
        return FromBoneSubtree(Skeleton.Bones, RootBoneId, SubtreeWeight);
    }

    public static AnimationBoneMask FromBoneSubtree(
        IReadOnlyList<SkeletonBone> Bones,
        string RootBoneId,
        float SubtreeWeight = 1f)
    {
        ArgumentNullException.ThrowIfNull(Bones);
        if (string.IsNullOrWhiteSpace(RootBoneId))
        {
            throw new ArgumentException("Root bone ID is required.", nameof(RootBoneId));
        }
        ValidateWeight(SubtreeWeight, nameof(SubtreeWeight));
        var BoneExists = false;
        var ChildrenByParent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var Bone in Bones)
        {
            if (string.Equals(Bone.BoneId, RootBoneId, StringComparison.Ordinal))
            {
                BoneExists = true;
            }
            if (Bone.ParentBoneId is not null)
            {
                var HasList = ChildrenByParent.TryGetValue(Bone.ParentBoneId, out var Children);
                if (!HasList || Children is null)
                {
                    Children = new List<string>();
                    ChildrenByParent[Bone.ParentBoneId] = Children;
                }
                Children.Add(Bone.BoneId);
            }
        }
        if (!BoneExists)
        {
            throw new InvalidDataException($"Unknown bone '{RootBoneId}' in skeleton.");
        }
        var Included = new HashSet<string>(StringComparer.Ordinal);
        var Queue = new Queue<string>();
        Included.Add(RootBoneId);
        Queue.Enqueue(RootBoneId);
        while (Queue.Count > 0)
        {
            var Current = Queue.Dequeue();
            var HasChildren = ChildrenByParent.TryGetValue(Current, out var Children);
            if (!HasChildren || Children is null)
            {
                continue;
            }
            foreach (var Child in Children)
            {
                if (Included.Add(Child))
                {
                    Queue.Enqueue(Child);
                }
            }
        }
        var MaskWeights = new Dictionary<string, float>(Bones.Count, StringComparer.Ordinal);
        foreach (var Bone in Bones)
        {
            MaskWeights[Bone.BoneId] = Included.Contains(Bone.BoneId) ? SubtreeWeight : 0f;
        }
        return new AnimationBoneMask(MaskWeights, 0f);
    }

    private static void ValidateWeight(float Weight, string ParameterName)
    {
        if (!float.IsFinite(Weight) || Weight < 0f || Weight > 1f)
        {
            throw new ArgumentOutOfRangeException(ParameterName, "Bone mask weights must be finite and in [0, 1].");
        }
    }
}

/// <summary>Mutable runtime state for one animation layer blended over the base pose.</summary>
public sealed class AnimationLayerState
{
    private float WeightValue;
    private float SpeedValue;
    private double TimeValue;

    public AnimationLayerState(
        string LayerId,
        string ClipId,
        float Weight = 1f,
        AnimationLayerBlendMode BlendMode = AnimationLayerBlendMode.Override,
        AnimationBoneMask? Mask = null,
        bool Loop = true,
        float Speed = 1f,
        double Time = 0,
        bool Playing = true,
        string? ReferenceClipId = null)
    {
        if (string.IsNullOrWhiteSpace(LayerId))
        {
            throw new ArgumentException("Layer ID is required.", nameof(LayerId));
        }
        if (string.IsNullOrWhiteSpace(ClipId))
        {
            throw new ArgumentException("Layer clip ID is required.", nameof(ClipId));
        }
        this.LayerId = LayerId.Trim();
        this.ClipId = ClipId.Trim();
        this.Weight = Weight;
        this.BlendMode = BlendMode;
        this.Mask = Mask;
        this.Loop = Loop;
        this.Speed = Speed;
        this.Time = Time;
        this.Playing = Playing;
        this.ReferenceClipId = string.IsNullOrWhiteSpace(ReferenceClipId) ? null : ReferenceClipId.Trim();
    }

    public string LayerId
    {
        get;
    }

    public string ClipId
    {
        get;
        set;
    }

    public float Weight
    {
        get
        {
            return WeightValue;
        }
        set
        {
            if (!float.IsFinite(value) || value < 0f || value > 1f)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Layer weight must be finite and in [0, 1].");
            }
            WeightValue = value;
        }
    }

    public AnimationLayerBlendMode BlendMode
    {
        get;
        set;
    }

    public AnimationBoneMask? Mask
    {
        get;
        set;
    }

    public bool Loop
    {
        get;
        set;
    }

    public float Speed
    {
        get
        {
            return SpeedValue;
        }
        set
        {
            if (!float.IsFinite(value) || value < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Layer speed must be finite and nonnegative.");
            }
            SpeedValue = value;
        }
    }

    public double Time
    {
        get
        {
            return TimeValue;
        }
        set
        {
            if (!double.IsFinite(value) || value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Layer time must be finite and nonnegative.");
            }
            TimeValue = value;
        }
    }

    public bool Playing
    {
        get;
        set;
    }

    public string? ReferenceClipId
    {
        get;
        set;
    }
}

public sealed record AnimationLayerSample(
    SkeletalPose Pose,
    float Weight,
    AnimationLayerBlendMode BlendMode = AnimationLayerBlendMode.Override,
    AnimationBoneMask? Mask = null,
    SkeletalPose? ReferencePose = null);

/// <summary>Pure skeletal pose layer blender supporting bone-masked Override and Additive layers.</summary>
public static class AnimationPoseBlender
{
    public static SkeletalPose BlendLayers(
        SkeletonAsset Skeleton,
        SkeletalPose BasePose,
        IReadOnlyList<AnimationLayerSample> Layers)
    {
        ArgumentNullException.ThrowIfNull(Skeleton);
        return BlendLayers(Skeleton.Bones, BasePose, Layers);
    }

    public static SkeletalPose BlendLayers(
        IReadOnlyList<SkeletonBone> Bones,
        SkeletalPose BasePose,
        IReadOnlyList<AnimationLayerSample> Layers)
    {
        ArgumentNullException.ThrowIfNull(Bones);
        ArgumentNullException.ThrowIfNull(BasePose);
        ArgumentNullException.ThrowIfNull(Layers);
        var BaseByBone = ToBoneMap(BasePose);
        var Current = new BoneTransform[Bones.Count];
        for (var Index = 0; Index < Bones.Count; Index++)
        {
            var Bone = Bones[Index];
            var Found = BaseByBone.TryGetValue(Bone.BoneId, out var Transform);
            Current[Index] = Found ? Transform : Bone.BindTransform;
        }
        foreach (var Layer in Layers)
        {
            if (Layer is null)
            {
                throw new ArgumentNullException(nameof(Layers), "Animation layer sample cannot be null.");
            }
            if (Layer.Pose is null)
            {
                throw new ArgumentNullException(nameof(Layers), "Animation layer sample pose cannot be null.");
            }
            if (!float.IsFinite(Layer.Weight) || Layer.Weight < 0f || Layer.Weight > 1f)
            {
                throw new ArgumentOutOfRangeException(nameof(Layers), "Animation layer weight must be finite and in [0, 1].");
            }
            if (Layer.Weight == 0f)
            {
                continue;
            }
            var LayerByBone = ToBoneMap(Layer.Pose);
            Dictionary<string, BoneTransform>? ReferenceByBone = null;
            if (Layer.BlendMode == AnimationLayerBlendMode.Additive && Layer.ReferencePose is not null)
            {
                ReferenceByBone = ToBoneMap(Layer.ReferencePose);
            }
            for (var Index = 0; Index < Bones.Count; Index++)
            {
                var Bone = Bones[Index];
                var MaskWeight = Layer.Mask is null ? 1f : Layer.Mask.GetWeight(Bone.BoneId);
                var EffectiveWeight = Layer.Weight * MaskWeight;
                if (EffectiveWeight <= 0f)
                {
                    continue;
                }
                if (Layer.BlendMode == AnimationLayerBlendMode.Override)
                {
                    var FoundLayer = LayerByBone.TryGetValue(Bone.BoneId, out var TargetTransform);
                    if (!FoundLayer)
                    {
                        TargetTransform = Bone.BindTransform;
                    }
                    Current[Index] = BlendOverride(Current[Index], TargetTransform, EffectiveWeight);
                }
                else if (Layer.BlendMode == AnimationLayerBlendMode.Additive)
                {
                    var FoundLayer = LayerByBone.TryGetValue(Bone.BoneId, out var LayerTransform);
                    if (!FoundLayer)
                    {
                        continue;
                    }
                    var ReferenceTransform = Bone.BindTransform;
                    if (ReferenceByBone is not null)
                    {
                        var FoundReference = ReferenceByBone.TryGetValue(Bone.BoneId, out var ExplicitReference);
                        if (FoundReference)
                        {
                            ReferenceTransform = ExplicitReference;
                        }
                    }
                    Current[Index] = BlendAdditive(Current[Index], LayerTransform, ReferenceTransform, EffectiveWeight);
                }
                else
                {
                    throw new InvalidDataException($"Unsupported animation layer blend mode '{Layer.BlendMode}'.");
                }
            }
        }
        var Result = new (string BoneId, BoneTransform Transform)[Bones.Count];
        for (var Index = 0; Index < Bones.Count; Index++)
        {
            Result[Index] = (Bones[Index].BoneId, Current[Index]);
        }
        return new SkeletalPose(BasePose.Time, Array.AsReadOnly(Result));
    }

    private static Dictionary<string, BoneTransform> ToBoneMap(SkeletalPose Pose)
    {
        var Map = new Dictionary<string, BoneTransform>(Pose.Bones.Count, StringComparer.Ordinal);
        foreach (var Entry in Pose.Bones)
        {
            Map[Entry.BoneId] = Entry.Transform;
        }
        return Map;
    }

    private static BoneTransform BlendOverride(BoneTransform Base, BoneTransform Target, float Weight)
    {
        var Position = Vector3.Lerp(Base.Position, Target.Position, Weight);
        var Rotation = Quaternion.Normalize(Quaternion.Slerp(Base.Rotation, Target.Rotation, Weight));
        var Scale = Vector3.Lerp(Base.Scale, Target.Scale, Weight);
        return new BoneTransform(Position, Rotation, Scale);
    }

    private static BoneTransform BlendAdditive(
        BoneTransform Base,
        BoneTransform Layer,
        BoneTransform Reference,
        float Weight)
    {
        var DeltaPosition = Layer.Position - Reference.Position;
        var Position = Base.Position + DeltaPosition * Weight;

        var ReferenceRotation = Quaternion.Normalize(Reference.Rotation);
        var LayerRotation = Quaternion.Normalize(Layer.Rotation);
        var DeltaRotation = Quaternion.Normalize(LayerRotation * Quaternion.Conjugate(ReferenceRotation));
        var ScaledDeltaRotation = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, DeltaRotation, Weight));
        var Rotation = Quaternion.Normalize(ScaledDeltaRotation * Quaternion.Normalize(Base.Rotation));

        var ScaleRatio = new Vector3(
            SafeDivide(Layer.Scale.X, Reference.Scale.X),
            SafeDivide(Layer.Scale.Y, Reference.Scale.Y),
            SafeDivide(Layer.Scale.Z, Reference.Scale.Z));
        var BlendedRatio = Vector3.Lerp(Vector3.One, ScaleRatio, Weight);
        var Scale = Base.Scale * BlendedRatio;
        return new BoneTransform(Position, Rotation, Scale);
    }

    private static float SafeDivide(float Numerator, float Denominator)
    {
        if (MathF.Abs(Denominator) <= 1e-6f)
        {
            return 1f;
        }
        return Numerator / Denominator;
    }
}
