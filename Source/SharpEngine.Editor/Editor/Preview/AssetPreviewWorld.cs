using System.Numerics;
using SharpEngine.Rendering;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Mathematics;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>A transient scene owned by an asset editor. It never writes an asset or the main World.</summary>
public sealed class AssetPreviewWorld
{
    private const string SocketAttachmentEntityPrefix = "preview-socket-attachment:";
    private readonly ComponentRegistry Registry;
    private readonly Dictionary<string, string> SocketAttachments = new(StringComparer.Ordinal);
    private SkeletonInstance? Skeleton;
    private string? MeshId;
    private string? MeshComponentId;
    private SkeletonAsset? DisplaySkeleton;
    private readonly Dictionary<string, Vector3> BonePositions = new(StringComparer.Ordinal);
    private SkeletonRigPose? RigPose;

    public AssetPreviewWorld(ComponentRegistry Registry, string Id)
    {
        this.Registry = Registry;
        var Data = new SceneData
        {
            WorldId = Id,
            Name = "Asset Preview",
        };
        var Sky = Data.CreateEntity(Registry, "Preview Sky Light");
        Sky.EntityId = "preview-sky-light";
        Data.AddComponent(Registry, Sky.EntityId, "engine.sky-light", new JsonObject
        {
            ["Intensity"] = 0.45,
        });
        var Light = Data.CreateEntity(Registry, "Preview Key Light");
        Light.EntityId = "preview-key-light";
        Light.Components[0].State["Rotation"] = new JsonArray(-35, -35, 0);
        Data.AddComponent(Registry, Light.EntityId, "engine.directional-light", new JsonObject
        {
            ["Intensity"] = 0.8,
        });
        Data.Validate(Registry);
        World = new WorldDocument(Data, Registry);
    }

    public WorldDocument World
    {
        get;
    }

    public void SetMesh(string? AssetId, string ComponentType, string? MaterialId = null,
        SkeletalMeshAsset? SkeletalMesh = null, SkeletonAsset? Definition = null)
    {
        var Data = World.Data.Clone();
        Data.Entities.RemoveAll(Entity => Entity.EntityId == "preview-model");
        MeshId = AssetId;
        MeshComponentId = null;
        Skeleton = null;
        DisplaySkeleton = null;
        RigPose = null;
        BonePositions.Clear();
        if (AssetId is not null)
        {
            var Model = Data.CreateEntity(Registry, "Preview Model");
            Model.EntityId = "preview-model";
            var Added = Data.AddComponent(Registry, Model.EntityId, ComponentType, new JsonObject
            {
                ["Mesh"] = AssetId,
                ["Material"] = MaterialId,
            });
            MeshComponentId = Added.Single(Component => Component.TypeId == ComponentType).ComponentId;
            Skeleton = SkeletalMesh is null ? null : new SkeletonInstance(SkeletalMesh, Definition);
        }
        var InitialPose = Definition is not null ? new SkeletonRigPose(Definition) : null;
        RebuildSocketAttachmentEntities(Data, InitialPose?.SocketModelMatrices);
        Data.Validate(Registry);
        World.Replace(Data);
        SetPose(null);
        if (Definition is not null)
        {
            DisplaySkeleton = Definition;
            RigPose = InitialPose;
            UpdateBonePositions();
            if (RigPose is not null && SocketAttachments.Count > 0)
            {
                UpdateSocketAttachmentTransforms(RigPose.SocketModelMatrices);
            }
        }
    }

    public void SetPose(SkeletalPose? Pose)
    {
        if (Skeleton is null || MeshComponentId is null)
        {
            return;
        }
        var Frame = Skeleton.Prepare("preview-model", MeshComponentId, Pose, "SKELETON_READY");
        RigPose = Frame.RigPose;
        UpdateBonePositions();
        World.RenderStates = new Dictionary<string, ComponentFrameState>(StringComparer.Ordinal)
        {
            [MeshComponentId] = Frame,
        };
        if (RigPose is not null && SocketAttachments.Count > 0)
        {
            UpdateSocketAttachmentTransforms(RigPose.SocketModelMatrices);
        }
    }

    public void SetSocketAttachments(IReadOnlyDictionary<string, string> Attachments,
        IReadOnlyDictionary<string, Matrix4x4> SocketModelMatrices)
    {
        SocketAttachments.Clear();
        foreach (var Pair in Attachments)
        {
            if (!string.IsNullOrWhiteSpace(Pair.Key) && !string.IsNullOrWhiteSpace(Pair.Value))
            {
                SocketAttachments[Pair.Key] = Pair.Value;
            }
        }
        var Data = World.Data.Clone();
        RebuildSocketAttachmentEntities(Data, SocketModelMatrices);
        Data.Validate(Registry);
        var PreviousRenderStates = World.RenderStates;
        World.Replace(Data);
        World.RenderStates = PreviousRenderStates;
    }

    public void UpdateSocketAttachmentTransforms(IReadOnlyDictionary<string, Matrix4x4> SocketModelMatrices)
    {
        if (SocketAttachments.Count == 0)
        {
            return;
        }
        foreach (var SocketId in SocketAttachments.Keys)
        {
            var Entity = World.FindEntity(SocketAttachmentEntityPrefix + SocketId);
            if (Entity is null)
            {
                continue;
            }
            var FoundMatrix = SocketModelMatrices.TryGetValue(SocketId, out var Matrix);
            if (!FoundMatrix)
            {
                continue;
            }
            var Extracted = TryExtractAttachmentTrs(Matrix, out var Position, out var RotationDegrees, out var Scale);
            if (!Extracted)
            {
                continue;
            }
            Entity.Position = new WorldVector3(Position.X, Position.Y, Position.Z);
            Entity.Rotation = new WorldVector3(RotationDegrees.X, RotationDegrees.Y, RotationDegrees.Z);
            Entity.Scale = new WorldVector3(Scale.X, Scale.Y, Scale.Z);
        }
    }

    private void RebuildSocketAttachmentEntities(SceneData Data,
        IReadOnlyDictionary<string, Matrix4x4>? SocketModelMatrices)
    {
        Data.Entities.RemoveAll(Entity =>
            Entity.EntityId.StartsWith(SocketAttachmentEntityPrefix, StringComparison.Ordinal));
        if (SocketAttachments.Count == 0 || SocketModelMatrices is null)
        {
            return;
        }
        foreach (var Pair in SocketAttachments.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
        {
            var FoundMatrix = SocketModelMatrices.TryGetValue(Pair.Key, out var Matrix);
            if (!FoundMatrix)
            {
                continue;
            }
            var Extracted = TryExtractAttachmentTrs(Matrix, out var Position, out var RotationDegrees, out var Scale);
            if (!Extracted)
            {
                continue;
            }
            var AttachmentEntity = Data.CreateEntity(Registry, "Preview Socket Attachment (" + Pair.Key + ")");
            AttachmentEntity.EntityId = SocketAttachmentEntityPrefix + Pair.Key;
            var Transform = AttachmentEntity.Components[0];
            Transform.State["Position"] = new JsonArray(Position.X, Position.Y, Position.Z);
            Transform.State["Rotation"] = new JsonArray(RotationDegrees.X, RotationDegrees.Y, RotationDegrees.Z);
            Transform.State["Scale"] = new JsonArray(Scale.X, Scale.Y, Scale.Z);
            Data.AddComponent(Registry, AttachmentEntity.EntityId, "engine.static-mesh", new JsonObject
            {
                ["Mesh"] = Pair.Value,
            });
        }
    }

    private static bool TryExtractAttachmentTrs(Matrix4x4 Matrix, out Vector3 Position,
        out Vector3 RotationDegrees, out Vector3 Scale)
    {
        Position = Vector3.Zero;
        RotationDegrees = Vector3.Zero;
        Scale = Vector3.One;
        var Normalized = default(Quaternion);
        var Clean = TransformMath.TryDecompose(Matrix, out Position, out var Rotation, out Scale);
        if (Clean)
        {
            Normalized = QuaternionMath.Normalize(Rotation);
        }
        else
        {
            if (!TransformMath.IsAffine(Matrix))
            {
                return false;
            }
            var Decomposed = Matrix4x4.Decompose(Matrix, out Scale, out Rotation, out Position);
            if (Decomposed)
            {
                Normalized = QuaternionMath.Normalize(Rotation);
            }
            else
            {
                // Sheared hierarchies (e.g. rotated child under non-uniform parent scale) still need a
                // finite preview attachment frame at the socket origin and orthonormalized axes.
                Position = Matrix.Translation;
                var RowX = new Vector3(Matrix.M11, Matrix.M12, Matrix.M13);
                var RowY = new Vector3(Matrix.M21, Matrix.M22, Matrix.M23);
                var RowZ = new Vector3(Matrix.M31, Matrix.M32, Matrix.M33);
                Scale = new Vector3(RowX.Length(), RowY.Length(), RowZ.Length());
                if (!VectorMath.IsFinite(Scale) || Scale.X <= 0.000001f ||
                    Scale.Y <= 0.000001f || Scale.Z <= 0.000001f)
                {
                    return false;
                }
                var UnitX = RowX / Scale.X;
                var OrthogonalZ = Vector3.Cross(UnitX, RowY);
                if (OrthogonalZ.LengthSquared() <= 0.000001f)
                {
                    return false;
                }
                var UnitZ = Vector3.Normalize(OrthogonalZ);
                var UnitY = Vector3.Cross(UnitZ, UnitX);
                if (Vector3.Dot(UnitY, RowY) < 0f)
                {
                    UnitY = -UnitY;
                }
                var RotationMatrix = new Matrix4x4(
                    UnitX.X, UnitX.Y, UnitX.Z, 0f,
                    UnitY.X, UnitY.Y, UnitY.Z, 0f,
                    UnitZ.X, UnitZ.Y, UnitZ.Z, 0f,
                    0f, 0f, 0f, 1f);
                Normalized = QuaternionMath.Normalize(Quaternion.CreateFromRotationMatrix(RotationMatrix));
            }
        }
        if (!VectorMath.IsFinite(Position) || !VectorMath.IsFinite(Scale) ||
            Scale.X <= 0f || Scale.Y <= 0f || Scale.Z <= 0f)
        {
            return false;
        }
        if (!float.IsFinite(Normalized.X) || !float.IsFinite(Normalized.Y) ||
            !float.IsFinite(Normalized.Z) || !float.IsFinite(Normalized.W))
        {
            return false;
        }
        RotationDegrees = QuaternionMath.ToEuler(Normalized);
        return VectorMath.IsFinite(RotationDegrees);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["context"] = "preview",
            ["transient"] = true,
            ["meshId"] = MeshId,
            ["socketAttachments"] = AssetEditorInstanceUtilities.DescribeSocketPreviewMeshes(SocketAttachments),
            ["world"] = World.Data.ToJson(),
        };
    }

    public IReadOnlyList<Vector3> SkeletonPositions
    {
        get
        {
            return BonePositions.Values.Concat(RigPose?.SocketModelMatrices.Values.Select(Matrix => Matrix.Translation) ?? []).ToArray();
        }
    }

    public void SetSkeleton(SkeletonAsset Value)
    {
        SetMesh(null, "engine.skeletal-mesh");
        DisplaySkeleton = Value;
        RigPose = new SkeletonRigPose(Value);
        UpdateBonePositions();
        if (SocketAttachments.Count > 0)
        {
            SetSocketAttachments(new Dictionary<string, string>(SocketAttachments, StringComparer.Ordinal),
                RigPose.SocketModelMatrices);
        }
    }

    /// <summary>Change only the derived rig overlay during an authoring gesture, retaining the preview mesh.</summary>
    public void SetRigPreview(SkeletonAsset Value)
    {
        DisplaySkeleton = Value;
        RigPose = new SkeletonRigPose(Value);
        UpdateBonePositions();
        if (SocketAttachments.Count > 0)
        {
            UpdateSocketAttachmentTransforms(RigPose.SocketModelMatrices);
        }
    }

    private void UpdateBonePositions()
    {
        BonePositions.Clear();
        if (RigPose is null)
        {
            return;
        }
        foreach (var Bone in RigPose.BoneModelMatrices)
        {
            BonePositions.Add(Bone.Key, Bone.Value.Translation);
        }
    }

    public ViewportFrame Decorate(SharpEngine.UI.ViewportRenderContext Context, ViewportFrame Frame)
    {
        if (DisplaySkeleton is null)
        {
            return Frame;
        }
        var Matrix = Context.Camera.ViewProjection(Frame.Bounds.Width / Frame.Bounds.Height);
        var Lines = Frame.Lines.ToList();
        foreach (var Bone in DisplaySkeleton.Bones)
        {
            if (Bone.ParentBoneId is not null)
            {
                SceneRenderer.AddLine(Lines, BonePositions[Bone.ParentBoneId], BonePositions[Bone.BoneId],
                    Matrix, Frame.Bounds, new Vector4(0.91f, 0.72f, 0.35f, 1));
            }
        }
        foreach (var Bone in DisplaySkeleton.VirtualBones)
        {
            SceneRenderer.AddLine(Lines, BonePositions[Bone.SourceBoneId], BonePositions[Bone.BoneId],
                Matrix, Frame.Bounds, new Vector4(0.2f, 0.8f, 1, 1));
        }
        if (RigPose is not null)
        {
            foreach (var Socket in DisplaySkeleton.Sockets)
            {
                var Transform = RigPose.SocketModelMatrices[Socket.SocketId];
                var Origin = Transform.Translation;
                SceneRenderer.AddLine(Lines, BonePositions[Socket.ParentBoneId], Origin,
                    Matrix, Frame.Bounds, new Vector4(0.8f, 0.4f, 1, 1));
            }
        }
        return Frame with
        {
            Lines = Lines.ToArray(),
        };
    }
}
