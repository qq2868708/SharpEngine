using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Mathematics;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class MeshAssetEditorInstance
{
    private string? SelectedSocketId;
    private string Diagnostic = string.Empty;

    private void EnsureSocketSelection()
    {
        if (SelectedSocketId is not null && !StaticMesh!.Sockets.Any(Socket => Socket.SocketId == SelectedSocketId))
        {
            SelectedSocketId = StaticMesh.Sockets.FirstOrDefault()?.SocketId;
        }
    }

    private bool EditSockets(string Kind, Action<JsonObject> Mutation)
    {
        InteractionRevision++;
        var Changed = Document.Edit(Kind, Root =>
        {
            var Candidate = StaticMeshAsset.Parse(Root.ToJsonString(), Context.Path, Asset.Id).ToJson();
            Mutation(Candidate);
            Root.Clear();
            foreach (var Field in Candidate)
            {
                Root[Field.Key] = Field.Value?.DeepClone();
            }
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
        return Changed;
    }

    private void HandleSocketAction(string Operation)
    {
        InteractionRevision++;
        if (Operation == "select-root")
        {
            EndTextInput();
            SelectedSocketId = null;
            Diagnostic = string.Empty;
            return;
        }
        if (Operation.StartsWith("select:", StringComparison.Ordinal))
        {
            EndTextInput();
            var Id = Operation["select:".Length..];
            if (StaticMesh!.Sockets.Any(Socket => Socket.SocketId == Id))
            {
                SelectedSocketId = Id;
                Diagnostic = string.Empty;
            }
            else
            {
                Diagnostic = "STATIC_MESH_SOCKET_SELECTION: socket does not exist";
            }
            return;
        }
        if (Operation.StartsWith("field-for:", StringComparison.Ordinal))
        {
            var Target = Operation.Split(':', 4);
            if (Target.Length != 4 || Uri.UnescapeDataString(Target[1]) != SelectedSocketId)
            {
                Diagnostic = "STATIC_MESH_SOCKET_SELECTION: field target no longer matches the selected Socket";
                return;
            }
            Operation = "field:" + Target[2] + ":" + Target[3];
        }
        if (Operation.StartsWith("axis:", StringComparison.Ordinal))
        {
            var Parts = Operation.Split(':', 5);
            if (Parts.Length != 5 || Uri.UnescapeDataString(Parts[1]) != SelectedSocketId || Parts[2] is not ("position" or "rotation" or "scale"))
            {
                Diagnostic = "STATIC_MESH_SOCKET_SELECTION: invalid or stale axis input";
                RetainedPanes.SyncPane("details", Force: true);
                return;
            }
            var AxisChanged = EditSockets("socket-axis", Root =>
            {
                var Node = Root["sockets"]!.AsArray().Single(Node => Node!["socketId"]!.GetValue<string>() == SelectedSocketId)!.AsObject();
                var Axis = int.Parse(Parts[3], CultureInfo.InvariantCulture);
                var Number = float.Parse(Parts[4], NumberStyles.Float, CultureInfo.InvariantCulture);
                EditorValueControls.SetVectorAxis(Node, Parts[2], Axis, Number, Parts[2] == "rotation");
            });
            if (!AxisChanged)
            {
                RetainedPanes.SyncPane("details", Force: true);
            }
            return;
        }
        string? CreatedId = null;
        var Changed = EditSockets(Operation, Root =>
        {
            var Sockets = Root["sockets"]!.AsArray();
            if (Operation == "add-socket")
            {
                CreatedId = Guid.NewGuid().ToString("N");
                Sockets.Add(new JsonObject
                {
                    ["socketId"] = CreatedId,
                    ["name"] = UniqueSocketName("Socket"),
                    ["parentSocketId"] = SelectedSocketId,
                    ["position"] = new JsonArray(0, 0, 0),
                    ["rotation"] = new JsonArray(0, 0, 0, 1),
                    ["scale"] = new JsonArray(1, 1, 1),
                });
                return;
            }
            var Node = Sockets.FirstOrDefault(Node => Node!["socketId"]!.GetValue<string>() == SelectedSocketId) as JsonObject;
            if (Node is null)
            {
                throw new InvalidDataException("STATIC_MESH_SOCKET_SELECTION: select a Socket first");
            }
            if (Operation == "remove")
            {
                if (StaticMesh!.SocketHierarchy.HasChildren(SelectedSocketId!))
                {
                    throw new InvalidDataException("STATIC_MESH_SOCKET_CHILDREN: move or remove child Sockets before deleting this node");
                }
                Sockets.Remove(Node);
                return;
            }
            if (Operation == "duplicate")
            {
                var Copy = Node.DeepClone().AsObject();
                CreatedId = Guid.NewGuid().ToString("N");
                Copy["socketId"] = CreatedId;
                Copy["name"] = UniqueSocketName(Node["name"]!.GetValue<string>());
                Sockets.Add(Copy);
                return;
            }
            var Parts = Operation.Split(':', 3);
            if (Parts.Length != 3 || Parts[0] != "field" || Parts[1] is not ("name" or "parentSocketId" or "position" or "rotation" or "scale"))
            {
                throw new InvalidDataException("STATIC_MESH_SOCKET_OPERATION: unsupported operation or field");
            }
            var Key = Parts[1];
            var Text = Parts[2].Trim();
            if (Key == "parentSocketId")
            {
                ReparentSocket(Node, Text.Length == 0 ? null : Text);
                return;
            }
            if (Key == "name")
            {
                Node[Key] = Text;
                return;
            }
            var Numbers = Text.Split(',', StringSplitOptions.TrimEntries)
                .Select(Value => float.Parse(Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            if (Numbers.Length != 3 || Numbers.Any(Value => !float.IsFinite(Value)))
            {
                throw new InvalidDataException("STATIC_MESH_SOCKET_TRANSFORM: enter three finite numbers separated by commas");
            }
            if (Key == "rotation")
            {
                var Rotation = QuaternionMath.Euler(new Vector3(Numbers[0], Numbers[1], Numbers[2]));
                Node[Key] = new JsonArray(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W);
            }
            else
            {
                Node[Key] = new JsonArray(Numbers.Select(Value => JsonValue.Create(Value)).ToArray());
            }
        });
        if (Changed && CreatedId is not null)
        {
            SelectedSocketId = CreatedId;
        }
        else if (!Changed)
        {
            RetainedPanes.SyncPane("details", Force: true);
        }
    }

    private string UniqueSocketName(string Prefix)
    {
        var Names = StaticMesh!.Sockets.Select(Socket => Socket.Name).ToHashSet(StringComparer.Ordinal);
        var Name = Prefix;
        var Index = 1;
        while (Names.Contains(Name))
        {
            Name = Prefix + "_" + Index++;
        }
        return Name;
    }

    private readonly HashSet<string> CollapsedSocketNodes = new(StringComparer.Ordinal);
    private ulong CollapsedRevision;

    private string BuildSocketsSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
            (SelectedSocketId ?? string.Empty) + "|" +
            CollapsedRevision.ToString(CultureInfo.InvariantCulture);
    }

    private void RebuildSocketsPane(UiHost Host)
    {
        var RootKey = "mesh:" + Asset.Id;
        var Nodes = new List<UiTreeNode>(StaticMesh!.Sockets.Count + 1)
        {
            new UiTreeNode(RootKey, null),
        };
        var ById = new Dictionary<string, StaticMeshSocket>(StaticMesh.Sockets.Count, StringComparer.Ordinal);
        for (var Index = 0; Index < StaticMesh.Sockets.Count; Index++)
        {
            var Socket = StaticMesh.Sockets[Index];
            ById[Socket.SocketId] = Socket;
            Nodes.Add(new UiTreeNode(
                "socket:" + Socket.SocketId,
                Socket.ParentSocketId is null ? RootKey : "socket:" + Socket.ParentSocketId));
        }
        var Projected = UiTreeProjection.Visible(Nodes, CollapsedSocketNodes);
        var Rows = new UiTreeRow[Projected.Count];
        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Node = Projected[Index];
            var IsRoot = string.Equals(Node.Key, RootKey, StringComparison.Ordinal);
            var SocketId = IsRoot ? string.Empty : Node.Key["socket:".Length..];
            var IsSelected = IsRoot
                ? SelectedSocketId is null
                : string.Equals(SelectedSocketId, SocketId, StringComparison.Ordinal);
            Rows[Index] = new UiTreeRow(
                Key: Node.Key,
                Name: IsRoot ? Asset.Name : ById[SocketId].Name,
                Detail: IsRoot ? "Mesh (read only)" : "Socket",
                Icon: EditorResourceUris.IconSource(IsRoot ? "mesh" : "move"),
                Depth: Node.Depth,
                Selected: IsSelected,
                HasChildren: Node.HasChildren,
                Expanded: Node.Expanded,
                SelectAction: IsRoot ? "editor.mesh-socket:select-root" : "editor.mesh-socket:select:" + SocketId,
                ToggleAction: Node.HasChildren ? "editor.mesh-tree-toggle:" + Node.Key : string.Empty,
                ElementId: IsRoot ? "meshSocketRoot" : "meshSocketNode-" + SocketId,
                ToggleId: Node.HasChildren ? "meshSocketToggle-" + Node.Key : string.Empty);
        }
        SocketTreeWidget!.SetRows(Rows);
        if (!ReferenceEquals(Host.Root, SocketTreeWidget))
        {
            Host.Root = SocketTreeWidget;
        }
    }

    private void AppendSocketDetails(VerticalStackWidget Content)
    {
        var (Card, Body) = AssetEditorRetainedUi.CreateSectionCard("Socket");
        if (Diagnostic.Length != 0)
        {
            var Banner = new PanelWidget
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
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(8.0f, 6.0f),
                },
            };
            Banner.AddChild(new TextWidget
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
                    TextColor = new UiColor(255, 214, 216, 255),
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Body.AddChild(Banner);
        }

        var Socket = StaticMesh!.Sockets.FirstOrDefault(Candidate => Candidate.SocketId == SelectedSocketId);
        if (Socket is null)
        {
            Body.AddChild(new TextWidget
            {
                Text = "Mesh root: read only. Select it to add a root Socket; select a Socket to add its child.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Content.AddChild(Card);
            return;
        }

        var EscapedSocketId = Uri.EscapeDataString(Socket.SocketId);
        Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Stable ID", Socket.SocketId));

        var NameActionPrefix = "editor.mesh-socket:field-for:" + EscapedSocketId + ":name:";
        Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Name",
            Socket.Name,
            IsReadOnly,
            Value =>
            {
                TryHandleAction(NameActionPrefix + Value);
            },
            "meshSocketField-name",
            ActionName: NameActionPrefix));

        var Excluded = StaticMesh.SocketHierarchy.GetSubtreeIds(Socket.SocketId).ToHashSet(StringComparer.Ordinal);
        var ParentOptions = new List<(string Id, string Label)>
        {
            (string.Empty, Asset.Name + " (Mesh root)"),
        };
        for (var Index = 0; Index < StaticMesh.Sockets.Count; Index++)
        {
            var Parent = StaticMesh.Sockets[Index];
            if (!Excluded.Contains(Parent.SocketId))
            {
                ParentOptions.Add((Parent.SocketId, Parent.Name));
            }
        }
        Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Parent",
            "meshSocketField-parentSocketId",
            Socket.ParentSocketId ?? string.Empty,
            ParentOptions,
            IsReadOnly,
            Value =>
            {
                TryHandleAction("editor.mesh-socket:field:parentSocketId:" + Value);
            },
            "editor.mesh-socket:field:parentSocketId:"));

        if (Excluded.Count > 1)
        {
            Body.AddChild(new TextWidget
            {
                Text = "Move or remove child Sockets before deleting this node.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.WarningColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
        }

        Body.AddChild(CreateSocketVectorRow("Position", "position", Socket.Position, EscapedSocketId));
        Body.AddChild(CreateSocketVectorRow("Rotation", "rotation", QuaternionMath.ToEuler(Socket.Rotation), EscapedSocketId));
        Body.AddChild(CreateSocketVectorRow("Scale", "scale", Socket.Scale, EscapedSocketId));

        var PreviewMeshId = SocketPreviewMeshes.GetValueOrDefault(Socket.SocketId) ?? string.Empty;
        var PreviewOptions = AssetEditorInstanceUtilities.BuildStaticMeshPreviewOptions(Context.Runtime.Assets);
        var PreviewActionPrefix = "editor.mesh-socket-preview:" + EscapedSocketId + ":";
        Body.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Preview Mesh",
            "meshSocketField-previewMesh",
            PreviewMeshId,
            PreviewOptions,
            ReadOnly: false,
            Value =>
            {
                TryHandleAction(PreviewActionPrefix + Value);
            },
            PreviewActionPrefix));

        Body.AddChild(new TextWidget
        {
            Text = "TRS is relative to Parent. Reparent keeps the Mesh-space frame. Esc cancels a Gizmo drag.",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });

        Content.AddChild(Card);
    }

    private UiWidget CreateSocketVectorRow(string Label, string Field, Vector3 Value, string EscapedSocketId)
    {
        var ActionX = "editor.mesh-socket:axis:" + EscapedSocketId + ":" + Field + ":0:";
        var ActionY = "editor.mesh-socket:axis:" + EscapedSocketId + ":" + Field + ":1:";
        var ActionZ = "editor.mesh-socket:axis:" + EscapedSocketId + ":" + Field + ":2:";
        return AssetEditorRetainedUi.CreateVectorFieldRow(
            Label,
            [
                ("X", "meshSocketField-" + Field + "-X", UiValueEditors.Format(Value.X), Next =>
                {
                    TryHandleAction(ActionX + Next);
                }, ActionX),
                ("Y", "meshSocketField-" + Field + "-Y", UiValueEditors.Format(Value.Y), Next =>
                {
                    TryHandleAction(ActionY + Next);
                }, ActionY),
                ("Z", "meshSocketField-" + Field + "-Z", UiValueEditors.Format(Value.Z), Next =>
                {
                    TryHandleAction(ActionZ + Next);
                }, ActionZ),
            ],
            IsReadOnly);
    }

    private void ReparentSocket(JsonObject Node, string? ParentId)
    {
        var Id = Node["socketId"]!.GetValue<string>();
        var Value = StaticMesh!;
        if (ParentId is not null && (!Value.SocketHierarchy.ModelMatrices.ContainsKey(ParentId) ||
            Value.SocketHierarchy.GetSubtreeIds(Id).Contains(ParentId, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("STATIC_MESH_SOCKET_PARENT: select the Mesh root or an existing Socket outside the selected subtree");
        }
        if (Node["parentSocketId"]?.GetValue<string>() == ParentId)
        {
            return;
        }
        var Parent = ParentId is null ? Matrix4x4.Identity : Value.SocketHierarchy.ModelMatrices[ParentId];
        var Invertible = TransformMath.TryInverse(Parent, out var Inverse);
        if (!Invertible)
        {
            throw new InvalidDataException("STATIC_MESH_SOCKET_TRANSFORM: parent frame is not invertible");
        }
        var Representable = TransformMath.TryDecompose(Value.SocketHierarchy.ModelMatrices[Id] * Inverse,
            out var Position, out var Rotation, out var Scale);
        if (!Representable || Scale.X <= 0 || Scale.Y <= 0 || Scale.Z <= 0)
        {
            throw new InvalidDataException("STATIC_MESH_SOCKET_REPARENT: preserving the Mesh-space frame would require shear or invalid local TRS");
        }
        Node["parentSocketId"] = ParentId;
        Node["position"] = Vector(Position);
        Node["rotation"] = new JsonArray(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W);
        Node["scale"] = Vector(Scale);
    }

    private JsonObject DescribeSocketTree()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["root"] = new JsonObject
            {
                ["kind"] = "mesh",
                ["assetId"] = Asset.Id,
                ["name"] = Asset.Name,
                ["editable"] = false,
            },
            ["selectedKind"] = SelectedSocketId is null ? "mesh" : "socket",
            ["collapsedKeys"] = new JsonArray(CollapsedSocketNodes.Order(StringComparer.Ordinal).Select(Key => (JsonNode)Key).ToArray()),
            ["nodes"] = new JsonArray(StaticMesh!.Sockets.Select(Socket => (JsonNode)new JsonObject
            {
                ["socketId"] = Socket.SocketId,
                ["name"] = Socket.Name,
                ["parentSocketId"] = Socket.ParentSocketId,
            }).ToArray()),
        };
    }

    private IReadOnlyList<AssetDocumentDiagnostic> SocketDiagnostics()
    {
        return Diagnostic.Length == 0 ? [] : [new("error", "STATIC_MESH_SOCKET_AUTHORING_INVALID", Diagnostic)];
    }

    private JsonArray DescribeSocketDiagnostics()
    {
        return new JsonArray(SocketDiagnostics().Select(Value => (JsonNode)new JsonObject
        {
            ["code"] = Value.Code,
            ["severity"] = Value.Severity,
            ["objectId"] = Asset.Id,
            ["fieldPath"] = "sockets",
            ["message"] = Value.Message,
            ["documentRevision"] = Document.Revision,
        }).ToArray());
    }
}
