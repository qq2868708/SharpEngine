using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Mathematics;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class SkeletonAssetEditorInstance
{
    private string SelectedKind = "bone";
    private string SelectedId = string.Empty;
    private string Diagnostic = string.Empty;

    private void EnsureSelection()
    {
        var Exists = SelectedKind switch
        {
            "socket" => Skeleton.Sockets.Any(Socket => Socket.SocketId == SelectedId),
            "virtual" => Skeleton.VirtualBones.Any(Bone => Bone.BoneId == SelectedId),
            _ => Skeleton.Bones.Any(Bone => Bone.BoneId == SelectedId),
        };
        if (!Exists)
        {
            SelectedKind = "bone";
            SelectedId = Skeleton.Bones[0].BoneId;
        }
    }

    private bool EditRig(string Kind, Action<JsonObject> Mutation, bool DeferSync = false)
    {
        InteractionRevision++;
        var Changed = Document.Edit(Kind, Root =>
        {
            Root["schemaVersion"] = SkeletonAsset.CurrentSchemaVersion;
            Root["previewMeshId"] ??= null;
            Root["sockets"] ??= new JsonArray();
            Root["virtualBones"] ??= new JsonArray();
            Mutation(Root);
        }, out var Message);
        Diagnostic = Changed || Message.Length == 0 ? string.Empty : Message;
        if (Changed)
        {
            RefreshAsset();
        }
        else if (Diagnostic.Length != 0)
        {
            Context.SetStatus(Diagnostic);
        }
        if (!DeferSync)
        {
            if (Changed)
            {
                RetainedPanes.SyncAll();
            }
            else
            {
                RetainedPanes.SyncPane("details", Force: true);
                RetainedPanes.SyncPane("diagnostics");
            }
        }
        return Changed;
    }

    private void HandleRigAction(string Operation)
    {
        var Parts = Operation.Split(':', 3);
        if (Parts[0] == "select" && Parts.Length == 3)
        {
            if (Parts[1] is not ("bone" or "socket" or "virtual"))
            {
                Diagnostic = "Unsupported skeleton selection kind";
                RetainedPanes.SyncPane("details", Force: true);
                RetainedPanes.SyncPane("diagnostics");
                return;
            }
            SelectedKind = Parts[1];
            SelectedId = Parts[2];
            EnsureSelection();
            RetainedPanes.SyncAll();
            return;
        }
        if (Operation.StartsWith("axis:", StringComparison.Ordinal))
        {
            var AxisParts = Operation.Split(':', 5);
            if (AxisParts.Length != 5 || SelectedKind != "socket" || Uri.UnescapeDataString(AxisParts[1]) != SelectedId ||
                AxisParts[2] is not ("position" or "rotation" or "scale"))
            {
                Diagnostic = "SKELETON_SELECTION: invalid or stale axis input";
                RetainedPanes.SyncPane("details", Force: true);
                RetainedPanes.SyncPane("diagnostics");
                return;
            }
            EditRig("socket-axis", Root =>
            {
                var Node = Root["sockets"]!.AsArray().Single(Node => Node!["socketId"]!.GetValue<string>() == SelectedId)!.AsObject();
                EditorValueControls.SetVectorAxis(Node, AxisParts[2], int.Parse(AxisParts[3], CultureInfo.InvariantCulture),
                    float.Parse(AxisParts[4], NumberStyles.Float, CultureInfo.InvariantCulture), AxisParts[2] == "rotation");
            });
            return;
        }
        var Kind = SelectedKind;
        var Id = SelectedId;
        string? CreatedId = null;
        string? CreatedKind = null;
        var Changed = EditRig(Operation, Root =>
        {
            var Sockets = Root["sockets"]!.AsArray();
            var VirtualBones = Root["virtualBones"]!.AsArray();
            var Parent = Kind == "socket" ? Skeleton.Sockets.Single(Socket => Socket.SocketId == Id).ParentBoneId : Id;
            if (Operation is "add-socket" or "add-virtual-bone")
            {
                CreatedKind = Operation == "add-socket" ? "socket" : "virtual";
                CreatedId = Guid.NewGuid().ToString("N");
                if (CreatedKind == "socket")
                {
                    Sockets.Add(new JsonObject
                    {
                        ["socketId"] = CreatedId,
                        ["name"] = UniqueName("Socket", Skeleton.Sockets.Select(Socket => Socket.Name)),
                        ["parentBoneId"] = Parent,
                        ["position"] = new JsonArray(0, 0, 0),
                        ["rotation"] = new JsonArray(0, 0, 0, 1),
                        ["scale"] = new JsonArray(1, 1, 1),
                    });
                }
                else
                {
                    VirtualBones.Add(new JsonObject
                    {
                        ["boneId"] = CreatedId,
                        ["name"] = UniqueName("VB", Skeleton.VirtualBones.Select(Bone => Bone.Name)),
                        ["sourceBoneId"] = Skeleton.Bones[0].BoneId,
                        ["targetBoneId"] = Parent,
                    });
                }
                return;
            }
            var Values = Kind == "socket" ? Sockets : VirtualBones;
            var IdKey = Kind == "socket" ? "socketId" : "boneId";
            var Node = Values.FirstOrDefault(Node => Node![IdKey]!.GetValue<string>() == Id)?.AsObject();
            if (Kind == "bone" || Node is null)
            {
                throw new InvalidDataException("Select a Socket or Virtual Bone; imported bones are read only");
            }
            if (Operation == "remove")
            {
                Values.Remove(Node);
            }
            else if (Operation == "duplicate")
            {
                var Copy = Node.DeepClone().AsObject();
                CreatedId = Guid.NewGuid().ToString("N");
                CreatedKind = Kind;
                Copy[IdKey] = CreatedId;
                Copy["name"] = UniqueName(Node["name"]!.GetValue<string>(), Values.Select(Value => Value!["name"]!.GetValue<string>()));
                Values.Add(Copy);
            }
            else if (Parts[0] == "field" && Parts.Length == 3)
            {
                var Key = Parts[1];
                var Text = Parts[2].Trim();
                var Allowed = Kind == "socket"
                    ? new[] { "name", "parentBoneId", "position", "rotation", "scale" }
                    : new[] { "name", "sourceBoneId", "targetBoneId" };
                if (!Allowed.Contains(Key, StringComparer.Ordinal))
                {
                    throw new InvalidDataException("Unsupported skeleton field: " + Key);
                }
                if (Key is "position" or "scale" or "rotation")
                {
                    var Numbers = Text.Split(',', StringSplitOptions.TrimEntries).Select(Value =>
                        float.Parse(Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                    if (Numbers.Length != 3 || Numbers.Any(Value => !float.IsFinite(Value)))
                    {
                        throw new InvalidDataException("Enter three finite numbers separated by commas");
                    }
                    if (Key == "rotation")
                    {
                        var Rotation = QuaternionMath.Euler(new Vector3(Numbers[0], Numbers[1], Numbers[2]));
                        Node["rotation"] = new JsonArray(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W);
                    }
                    else
                    {
                        Node[Key] = new JsonArray(Numbers.Select(Value => JsonValue.Create(Value)).ToArray());
                    }
                }
                else
                {
                    Node[Key] = Text;
                }
            }
            else
            {
                throw new InvalidDataException("Unsupported skeleton operation: " + Operation);
            }
        }, DeferSync: true);
        if (CreatedId is not null && Diagnostic.Length == 0)
        {
            SelectedKind = CreatedKind!;
            SelectedId = CreatedId;
        }
        if (Changed)
        {
            RetainedPanes.SyncAll();
        }
        else
        {
            RetainedPanes.SyncPane("details", Force: true);
            RetainedPanes.SyncPane("diagnostics");
        }
    }

    private static string UniqueName(string Prefix, IEnumerable<string> Existing)
    {
        var Names = Existing.ToHashSet(StringComparer.Ordinal);
        var Name = Prefix;
        var Index = 1;
        while (Names.Contains(Name))
        {
            Name = Prefix + "_" + Index.ToString(CultureInfo.InvariantCulture);
            Index++;
        }
        return Name;
    }

    private void BuildRigDetails(VerticalStackWidget Content)
    {
        var SectionTitle = SelectedKind switch
        {
            "socket" => "Selected Socket",
            "virtual" => "Selected Virtual Bone",
            _ => "Selected Bone",
        };
        var (SelectionCard, SelectionBody) = AssetEditorRetainedUi.CreateSectionCard(
            SectionTitle,
            SelectedKind);
        SelectionBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Stable ID",
            SelectedId));

        if (Diagnostic.Length != 0)
        {
            var DiagnosticCard = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(50, 31, 35, 255),
                    BorderColor = AssetEditorRetainedUi.DangerColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.Symmetric(8.0f, 6.0f),
                },
            };
            DiagnosticCard.AddChild(new TextWidget
            {
                Text = Diagnostic,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            SelectionBody.AddChild(DiagnosticCard);
        }

        if (SelectedKind == "bone")
        {
            SelectionBody.AddChild(new TextWidget
            {
                Text = "Imported bone: read only. Add a Socket or Virtual Bone using the toolbar.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Content.AddChild(SelectionCard);
            return;
        }

        var BoneOptions = BuildBoneOptions();
        if (SelectedKind == "socket")
        {
            var Socket = Skeleton.Sockets.Single(Candidate => Candidate.SocketId == SelectedId);
            var EscapedSocketId = Uri.EscapeDataString(Socket.SocketId);
            var Euler = QuaternionMath.ToEuler(Socket.LocalTransform.Rotation);

            SelectionBody.AddChild(CreateRigTextField("Name", "name", Socket.Name));
            SelectionBody.AddChild(CreateBoneSelectField("Parent Bone", "parentBoneId", Socket.ParentBoneId, BoneOptions));
            SelectionBody.AddChild(CreateSocketVectorRow("Position", EscapedSocketId, "position", Socket.LocalTransform.Position));
            SelectionBody.AddChild(CreateSocketVectorRow("Rotation", EscapedSocketId, "rotation", Euler));
            SelectionBody.AddChild(CreateSocketVectorRow("Scale", EscapedSocketId, "scale", Socket.LocalTransform.Scale));
        }
        else
        {
            var Bone = Skeleton.VirtualBones.Single(Candidate => Candidate.BoneId == SelectedId);
            SelectionBody.AddChild(CreateRigTextField("Name", "name", Bone.Name));
            SelectionBody.AddChild(CreateBoneSelectField("Source / Parent", "sourceBoneId", Bone.SourceBoneId, BoneOptions));
            SelectionBody.AddChild(CreateBoneSelectField("Target", "targetBoneId", Bone.TargetBoneId, BoneOptions));
        }

        SelectionBody.AddChild(AssetEditorRetainedUi.CreateButton(
            "skeletonRemove",
            "Remove Selected",
            () => InvokeRigAction("remove"),
            Enabled: !IsReadOnly,
            Danger: true,
            ActionName: "editor.skeleton:remove"));

        if (SelectedKind == "socket")
        {
            var TargetSocketId = SelectedId;
            var PreviewMeshId = SocketPreviewMeshes.GetValueOrDefault(TargetSocketId) ?? string.Empty;
            var Options = AssetEditorInstanceUtilities.BuildStaticMeshPreviewOptions(Context.Runtime.Assets);
            SelectionBody.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
                "Preview Mesh",
                "skeletonField-socketPreviewMesh",
                PreviewMeshId,
                Options,
                ReadOnly: false,
                Value => ApplySocketPreviewMesh(TargetSocketId, Value),
                "editor.skeleton-socket-preview:" + Uri.EscapeDataString(TargetSocketId) + ":"));
        }

        Content.AddChild(SelectionCard);
    }

    private IReadOnlyList<(string Id, string Label)> BuildBoneOptions()
    {
        var Options = new List<(string Id, string Label)>(Skeleton.Bones.Count + Skeleton.VirtualBones.Count);
        for (var Index = 0; Index < Skeleton.Bones.Count; Index++)
        {
            var Bone = Skeleton.Bones[Index];
            Options.Add((Bone.BoneId, Bone.Name));
        }
        for (var Index = 0; Index < Skeleton.VirtualBones.Count; Index++)
        {
            var Bone = Skeleton.VirtualBones[Index];
            if (!string.Equals(Bone.BoneId, SelectedId, StringComparison.Ordinal))
            {
                Options.Add((Bone.BoneId, Bone.Name));
            }
        }
        return Options;
    }

    private UiWidget CreateRigTextField(string Label, string Key, string Value)
    {
        return AssetEditorRetainedUi.CreateTextFieldRow(
            Label,
            Value,
            IsReadOnly,
            Next => InvokeRigAction("field:" + Key + ":" + Next),
            "skeletonField-" + Key,
            ActionName: "editor.skeleton:field:" + Key + ":");
    }

    private UiWidget CreateBoneSelectField(
        string Label,
        string Key,
        string Value,
        IReadOnlyList<(string Id, string Label)> Options)
    {
        return AssetEditorRetainedUi.CreateSelectFieldRow(
            Label,
            "skeletonField-" + Key,
            Value,
            Options,
            IsReadOnly,
            Next => InvokeRigAction("field:" + Key + ":" + Next),
            "editor.skeleton:field:" + Key + ":");
    }

    private UiWidget CreateSocketVectorRow(
        string Label,
        string EscapedSocketId,
        string Field,
        Vector3 Value)
    {
        var ActionPrefix = "editor.skeleton:axis:" + EscapedSocketId + ":" + Field + ":";
        return AssetEditorRetainedUi.CreateVectorFieldRow(
            Label,
            [
                ("X", "skeletonField-" + Field + "-X", UiValueEditors.Format(Value.X), Next => ApplySocketAxis(EscapedSocketId, Field, 0, Next), ActionPrefix + "0:"),
                ("Y", "skeletonField-" + Field + "-Y", UiValueEditors.Format(Value.Y), Next => ApplySocketAxis(EscapedSocketId, Field, 1, Next), ActionPrefix + "1:"),
                ("Z", "skeletonField-" + Field + "-Z", UiValueEditors.Format(Value.Z), Next => ApplySocketAxis(EscapedSocketId, Field, 2, Next), ActionPrefix + "2:"),
            ],
            IsReadOnly);
    }

    private void ApplySocketAxis(string EscapedSocketId, string Field, int Axis, string Value)
    {
        InvokeRigAction("axis:" + EscapedSocketId + ":" + Field + ":" + Axis.ToString(CultureInfo.InvariantCulture) + ":" + Value);
    }
}
