using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class UiAssetEditorInstance
{
    private enum DragOperationKind
    {
        None,
        Pan,
        Move,
        ResizeSE,
    }

    private DragOperationKind ActiveDrag = DragOperationKind.None;
    private float DragStartX;
    private float DragStartY;
    private float DragStartPanX;
    private float DragStartPanY;
    private UiWidgetSlotData DragStartSlot = UiWidgetSlotData.Default;
    private string DragParentType = string.Empty;
    private float DragInitialWidth;
    private float DragInitialHeight;
    private string DragBaselineSource = string.Empty;

    private void UpdateCanvas(float DeltaSeconds)
    {
        UiEditorHostBridge.UpdateCanvasHost(
            Context,
            CanvasHost,
            "uiEditorDesignCanvas",
            DeltaSeconds,
            CurrentDocument?.ReferenceSize.Width ?? 1280.0f,
            CurrentDocument?.ReferenceSize.Height ?? 720.0f);
    }

    private void RebuildCanvas(bool Force = false)
    {
        var Sig = $"{Document.Revision}|{Mode}|{SelectedNodeId}|{ActiveSampleName}|{Zoom:0.###}|{PanX:0.###}|{PanY:0.###}";
        if (!Force && string.Equals(LastCanvasSignature, Sig, StringComparison.Ordinal))
        {
            return;
        }
        LastCanvasSignature = Sig;

        ActiveScreenInstance?.Dispose();
        ActiveScreenInstance = null;
        LiveDiagnostics.Clear();

        if (CurrentDocument is null)
        {
            CanvasHost.Root = null;
            UpdateCanvas(0.0f);
            return;
        }

        var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException("Asset registry unavailable");
        var SampleJson = ResolveActiveSampleJson(CurrentDocument);
        object? PreviewVm = null;
        if (string.Equals(Mode, "Preview", StringComparison.Ordinal) &&
            SampleJson is null &&
            !string.IsNullOrWhiteSpace(CurrentDocument.ViewModelContract))
        {
            PreviewVm = UiViewModelRegistry.TryCreateDefault(CurrentDocument.ViewModelContract);
        }

        var Instantiator = new UiScreenInstantiator(Assets);
        ActiveScreenInstance = Instantiator.Instantiate(
            CurrentDocument,
            PreviewVm,
            SampleJson ?? new JsonObject(),
            DocumentAssetId: Context.Asset.Id);
        ActiveScreenInstance.Session.RefreshAll();

        for (var Index = 0; Index < ActiveScreenInstance.Diagnostics.Count; Index++)
        {
            var Item = ActiveScreenInstance.Diagnostics[Index];
            LiveDiagnostics.Add(new AssetDocumentDiagnostic(Item.Severity, Item.Code, $"{Item.NodeId}: {Item.Message}"));
        }

        CanvasHost.Theme = ActiveScreenInstance.Theme;

        var RefWidth = MathF.Max(100.0f, CurrentDocument.ReferenceSize.Width * Zoom);
        var RefHeight = MathF.Max(100.0f, CurrentDocument.ReferenceSize.Height * Zoom);

        var Workspace = new CanvasWidget
        {
            Id = "ui-editor-workspace",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var Artboard = new PanelWidget
        {
            Id = "ui-editor-artboard",
            Slot = new UiLayoutSlot
            {
                AnchorX = 0.0f,
                AnchorY = 0.0f,
                OffsetX = PanX,
                OffsetY = PanY,
                Width = UiAxisSize.Fixed(RefWidth),
                Height = UiAxisSize.Fixed(RefHeight),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(16, 20, 27, 255),
                BorderColor = new UiColor(58, 75, 99, 255),
                BorderThickness = 1.0f,
            },
        };
        Artboard.AddChild(ActiveScreenInstance.Root);
        Workspace.AddChild(Artboard);

        if (string.Equals(Mode, "Design", StringComparison.Ordinal))
        {
            var SelectionOverlay = new CustomPaintWidget
            {
                Id = "ui-editor-gizmo-overlay",
                Interactive = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            SelectionOverlay.PaintCustom += PaintDesignSelection;
            Workspace.AddChild(SelectionOverlay);
        }

        CanvasHost.Root = Workspace;
        UpdateCanvas(0.0f);
    }

    private JsonObject? ResolveActiveSampleJson(UiDocumentAsset Doc)
    {
        if (!string.IsNullOrEmpty(ActiveSampleName))
        {
            JsonObject? Found;
            if (Doc.DesignSamples.TryGetValue(ActiveSampleName, out Found))
            {
                return Found;
            }
        }
        return Doc.DesignSamples.Values.FirstOrDefault();
    }

    private bool HandleCanvasPointer(
        string HostId,
        string SlotIdArg,
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        string ExpectedElementId,
        out bool Handled,
        out string ResultFragment)
    {
        if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
        {
            var PreviewOk = CanvasHost.DispatchPointer(
                EventKind,
                X,
                Y,
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedElementId,
                out Handled,
                out ResultFragment);
            if (PreviewOk && Handled && ActiveScreenInstance is not null)
            {
                ActiveScreenInstance.Session.FlushDirty();
                UpdateCanvas(0.0f);
            }
            return PreviewOk;
        }

        Handled = true;
        var Fx = (float)X;
        var Fy = (float)Y;

        if (EventKind == 4)
        {
            var Factor = WheelY > 0.0f ? 1.1f : 0.9f;
            Zoom = Math.Clamp(Zoom * Factor, 0.25f, 4.0f);
            RebuildCanvas(Force: true);
            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        if (EventKind == 1)
        {
            if (Button == 2 || Button == 3)
            {
                ActiveDrag = DragOperationKind.Pan;
                DragStartX = Fx;
                DragStartY = Fy;
                DragStartPanX = PanX;
                DragStartPanY = PanY;
                ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                return true;
            }

            if (Button == 1 && CurrentDocument is not null)
            {
                var SelectedWidget = CanvasHost.FindById(SelectedNodeId);
                if (SelectedWidget is not null && !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
                {
                    var HandleRect = ComputeResizeHandleRect(SelectedWidget.ArrangedBounds);
                    if (!IsReadOnly && HandleRect.Contains(Fx, Fy))
                    {
                        StartGeometryDrag(DragOperationKind.ResizeSE, Fx, Fy, SelectedWidget);
                        ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                        return true;
                    }
                }

                var Hit = FindDocumentNodeAtPoint(Fx, Fy);
                if (Hit is not null)
                {
                    SelectedNodeId = Hit.Id;
                    RebuildCanvas(Force: true);
                    var TargetWidget = CanvasHost.FindById(Hit.Id);
                    if (!IsReadOnly && TargetWidget is not null && !string.Equals(Hit.Id, CurrentDocument.Root.Id, StringComparison.Ordinal))
                    {
                        StartGeometryDrag(DragOperationKind.Move, Fx, Fy, TargetWidget);
                    }
                }
            }

            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        if (EventKind == 0 && ActiveDrag != DragOperationKind.None)
        {
            ApplyActiveDrag(Fx - DragStartX, Fy - DragStartY);
            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        if ((EventKind == 2 || EventKind == 3) && ActiveDrag != DragOperationKind.None)
        {
            FinishActiveDrag(EventKind == 3);
            ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
            return true;
        }

        ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
        return true;
    }

    private bool HandleCanvasKey(
        string HostId,
        string SlotIdArg,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
        {
            var PreviewOk = CanvasHost.DispatchKey(
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                out Handled,
                out ResultFragment);
            if (PreviewOk && Handled && ActiveScreenInstance is not null)
            {
                ActiveScreenInstance.Session.FlushDirty();
                UpdateCanvas(0.0f);
            }
            return PreviewOk;
        }

        Handled = false;
        if (EventKind == 0 && !IsReadOnly && CurrentDocument is not null &&
            !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            if (KeyCode == 0x2E)
            {
                DeleteSelectedNode();
                Handled = true;
            }
            else if (KeyCode >= 0x25 && KeyCode <= 0x28)
            {
                var Step = (Modifiers & 2) != 0 ? 10.0f : 1.0f;
                var Dx = KeyCode == 0x25 ? -Step : (KeyCode == 0x27 ? Step : 0.0f);
                var Dy = KeyCode == 0x26 ? -Step : (KeyCode == 0x28 ? Step : 0.0f);
                EditSelectedNode(Node => Node with
                {
                    Slot = Node.Slot with
                    {
                        OffsetX = Node.Slot.OffsetX + Dx,
                        OffsetY = Node.Slot.OffsetY + Dy,
                    },
                });
                Handled = true;
            }
        }

        ResultFragment = $"\"focusBefore\":null,\"focusAfter\":null,\"eventPath\":[]";
        return true;
    }

    private UiWidgetNode? FindDocumentNodeAtPoint(float X, float Y)
    {
        if (CurrentDocument is null)
        {
            return null;
        }
        UiWidgetNode? Best = null;
        Visit(CurrentDocument.Root);
        return Best;

        void Visit(UiWidgetNode Node)
        {
            var Widget = CanvasHost.FindById(Node.Id);
            if (Widget is not null && Widget.Visible && Widget.ArrangedBounds.Contains(X, Y))
            {
                Best = Node;
            }
            if (!string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
            {
                for (var Index = 0; Index < Node.Children.Count; Index++)
                {
                    Visit(Node.Children[Index]);
                }
            }
        }
    }

    private void StartGeometryDrag(DragOperationKind Kind, float X, float Y, UiWidget Target)
    {
        var Doc = CurrentDocument;
        var Node = FindSelectedNode();
        if (Doc is null || Node is null)
        {
            return;
        }
        ActiveDrag = Kind;
        DragStartX = X;
        DragStartY = Y;
        DragStartSlot = Node.Slot;
        var Parent = FindParentNode(Doc.Root, Node.Id);
        DragParentType = Parent?.Type ?? string.Empty;
        DragInitialWidth = Target.ArrangedBounds.Width;
        DragInitialHeight = Target.ArrangedBounds.Height;
        DragBaselineSource = Document.Source;
    }

    private void ApplyActiveDrag(float DeltaX, float DeltaY)
    {
        if (ActiveDrag == DragOperationKind.Pan)
        {
            PanX = DragStartPanX + DeltaX;
            PanY = DragStartPanY + DeltaY;
            RebuildCanvas(Force: true);
            return;
        }
        if (CurrentDocument is null)
        {
            return;
        }

        var NextSlot = DragStartSlot;
        if (ActiveDrag == DragOperationKind.Move)
        {
            if (string.Equals(DragParentType, "Canvas", StringComparison.Ordinal))
            {
                NextSlot = DragStartSlot with
                {
                    OffsetX = MathF.Round(DragStartSlot.OffsetX + DeltaX),
                    OffsetY = MathF.Round(DragStartSlot.OffsetY + DeltaY),
                };
            }
            else
            {
                var NextLeft = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Left + DeltaX));
                var NextTop = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Top + DeltaY));
                NextSlot = DragStartSlot with
                {
                    Margin = new UiThickness(NextLeft, NextTop, DragStartSlot.Margin.Right, DragStartSlot.Margin.Bottom),
                };
            }
        }
        else if (ActiveDrag == DragOperationKind.ResizeSE)
        {
            NextSlot = DragStartSlot with
            {
                WidthMode = "Fixed",
                Width = MathF.Max(20.0f, MathF.Round(DragInitialWidth + DeltaX)),
                HeightMode = "Fixed",
                Height = MathF.Max(20.0f, MathF.Round(DragInitialHeight + DeltaY)),
            };
        }

        var Replaced = ReplaceNodeRecursive(CurrentDocument.Root, SelectedNodeId, N => N with
        {
            Slot = NextSlot,
        });
        CurrentDocument = CurrentDocument.WithRoot(Replaced);
        RebuildCanvas(Force: true);
    }

    private void FinishActiveDrag(bool Cancelled)
    {
        var Kind = ActiveDrag;
        ActiveDrag = DragOperationKind.None;
        if (Kind == DragOperationKind.Pan || CurrentDocument is null)
        {
            return;
        }
        if (Cancelled)
        {
            SyncFromDocument();
            return;
        }
        var Serialized = CurrentDocument.Serialize() + Environment.NewLine;
        if (!string.Equals(Serialized, DragBaselineSource, StringComparison.Ordinal))
        {
            Document.Replace(Serialized);
            SyncFromDocument();
        }
    }

    private static UiRect ComputeResizeHandleRect(UiRect Bounds)
    {
        return new UiRect(Bounds.Right - 8.0f, Bounds.Bottom - 8.0f, 8.0f, 8.0f);
    }

    private static string BuildDesignPointerFragment(string SelectedId)
    {
        return "\"targetElementId\":" + JsonValue.Create(SelectedId)!.ToJsonString() + ",\"eventPath\":[]";
    }

    private void PaintDesignSelection(UiCanvasDrawList DrawList, UiRect Bounds)
    {
        var Target = CanvasHost.FindById(SelectedNodeId);
        if (Target is null || !Target.Visible)
        {
            return;
        }
        var Box = Target.ArrangedBounds;
        if (Box.Width <= 0.0f || Box.Height <= 0.0f)
        {
            return;
        }
        var Accent = new UiColor(88, 166, 255, 255);
        DrawList.AddRoundedRectBorder(Box, new UiBorderSpec(1.5f, Accent), UiCornerRadius.Zero);
        if (CurrentDocument is not null &&
            !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
        {
            var Handle = ComputeResizeHandleRect(Box);
            DrawList.AddRectFilled(Handle, UiColor.White);
            DrawList.AddRoundedRectBorder(Handle, new UiBorderSpec(1.0f, Accent), UiCornerRadius.Zero);
        }
    }
}
