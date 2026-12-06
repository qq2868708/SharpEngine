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

    private sealed class UiArtboardViewportWidget : UiWidget
    {
        private UiWidget? ScreenRootValue;

        public UiArtboardViewportWidget() : base("ArtboardViewport", "group")
        {
            Interactive = true;
        }

        internal UiWidget? ScreenRoot
        {
            get
            {
                return ScreenRootValue;
            }
        }

        internal float PreviewWidth
        {
            get;
            set;
        } = 1280.0f;

        internal float PreviewHeight
        {
            get;
            set;
        } = 720.0f;

        internal float ReferenceWidth
        {
            get;
            set;
        } = 1280.0f;

        internal float ReferenceHeight
        {
            get;
            set;
        } = 720.0f;

        internal bool AutoFit
        {
            get;
            set;
        } = true;

        internal float Zoom
        {
            get;
            set;
        } = 1.0f;

        internal float PanX
        {
            get;
            set;
        } = 24.0f;

        internal float PanY
        {
            get;
            set;
        } = 24.0f;

        internal float PanOffsetX
        {
            get;
            set;
        }

        internal float PanOffsetY
        {
            get;
            set;
        }

        internal UiRect ArtboardRect
        {
            get;
            private set;
        }

        internal float DpiScale
        {
            get;
            private set;
        } = 1.0f;

        internal float FitScale
        {
            get;
            private set;
        } = 1.0f;

        internal float EffectiveZoom
        {
            get;
            private set;
        } = 1.0f;

        internal float VisualScale
        {
            get;
            private set;
        } = 1.0f;

        internal float LogicalWidth
        {
            get;
            private set;
        } = 1280.0f;

        internal float LogicalHeight
        {
            get;
            private set;
        } = 720.0f;

        internal Action<UiCanvasDrawList>? PaintOverlay
        {
            get;
            set;
        }

        internal void SetScreenRoot(UiWidget? NextRoot)
        {
            ClearChildren();
            ScreenRootValue = NextRoot;
            if (NextRoot is not null)
            {
                AddChild(NextRoot);
            }
        }

        internal UiRect LogicalToScreen(UiRect Logical)
        {
            return new UiRect(
                ArtboardRect.X + Logical.X * VisualScale,
                ArtboardRect.Y + Logical.Y * VisualScale,
                Logical.Width * VisualScale,
                Logical.Height * VisualScale);
        }

        internal (float X, float Y) ScreenToLogical(float ScreenX, float ScreenY)
        {
            var Scale = MathF.Max(0.01f, VisualScale);
            return ((ScreenX - ArtboardRect.X) / Scale, (ScreenY - ArtboardRect.Y) / Scale);
        }

        private void ComputeLogicalMetrics()
        {
            var SafePrevW = MathF.Max(100.0f, PreviewWidth);
            var SafePrevH = MathF.Max(100.0f, PreviewHeight);
            var SafeRefW = MathF.Max(1.0f, ReferenceWidth);
            var SafeRefH = MathF.Max(1.0f, ReferenceHeight);

            DpiScale = Math.Clamp(MathF.Min(SafePrevW / SafeRefW, SafePrevH / SafeRefH), 0.05f, 16.0f);
            LogicalWidth = SafePrevW / DpiScale;
            LogicalHeight = SafePrevH / DpiScale;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            ComputeLogicalMetrics();
            if (ScreenRootValue is not null)
            {
                ScreenRootValue.Measure(new UiSize(LogicalWidth, LogicalHeight));
            }
            return Available;
        }

        protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
        {
            ComputeLogicalMetrics();

            var SafePrevW = MathF.Max(100.0f, PreviewWidth);
            var SafePrevH = MathF.Max(100.0f, PreviewHeight);

            if (AutoFit)
            {
                var AvailW = MathF.Max(40.0f, Bounds.Width - 36.0f);
                var AvailH = MathF.Max(40.0f, Bounds.Height - 36.0f);
                FitScale = Math.Clamp(MathF.Min(AvailW / SafePrevW, AvailH / SafePrevH), 0.05f, 8.0f);
            }
            else
            {
                FitScale = 1.0f;
            }

            EffectiveZoom = Math.Clamp(FitScale * Zoom, 0.05f, 8.0f);
            VisualScale = MathF.Max(0.01f, EffectiveZoom * DpiScale);

            var ArtW = SafePrevW * EffectiveZoom;
            var ArtH = SafePrevH * EffectiveZoom;
            var ArtX = AutoFit
                ? MathF.Round((Bounds.Width - ArtW) * 0.5f + PanOffsetX)
                : MathF.Round(PanX);
            var ArtY = AutoFit
                ? MathF.Round((Bounds.Height - ArtH) * 0.5f + PanOffsetY)
                : MathF.Round(PanY);
            ArtboardRect = new UiRect(Bounds.X + ArtX, Bounds.Y + ArtY, ArtW, ArtH);

            if (ScreenRootValue is not null)
            {
                ScreenRootValue.Measure(new UiSize(LogicalWidth, LogicalHeight));
                var LogicalRect = new UiRect(0.0f, 0.0f, LogicalWidth, LogicalHeight);
                ScreenRootValue.Arrange(LogicalRect, LogicalRect);
            }
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            DrawList.AddRectFilled(ArrangedBounds, new UiColor(13, 17, 23, 255));
            DrawList.AddRectFilled(ArtboardRect, new UiColor(16, 20, 27, 255));
        }

        protected override void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
        {
            var ClippedArtboard = ArtboardRect.Intersect(CurrentClip);
            if (ScreenRootValue is not null && ClippedArtboard.Width > 0.0f && ClippedArtboard.Height > 0.0f)
            {
                DrawList.PushClip(ClippedArtboard);
                DrawList.PushTransform(ArtboardRect.X, ArtboardRect.Y, VisualScale);
                var LogicalRect = new UiRect(0.0f, 0.0f, LogicalWidth, LogicalHeight);
                ScreenRootValue.PaintTree(DrawList, LogicalRect);
                DrawList.PopTransform();
                DrawList.PopClip();
            }

            DrawList.AddRoundedRectBorder(
                ArtboardRect,
                new UiBorderSpec(1.0f, new UiColor(58, 75, 99, 255)),
                UiCornerRadius.Zero);

            PaintOverlay?.Invoke(DrawList);
        }

        public override UiWidget? HitTest(float X, float Y)
        {
            if (!Visible)
            {
                return null;
            }
            if (ScreenRootValue is not null)
            {
                var Hit = ScreenRootValue.HitTest(X, Y);
                if (Hit is not null)
                {
                    return Hit;
                }
            }
            return this;
        }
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
    private UiArtboardViewportWidget? ArtboardViewport;

    private void UpdateCanvas(float DeltaSeconds)
    {
        if (DeltaSeconds > 0.0f && ActiveScreenInstance is not null)
        {
            if (string.Equals(Mode, "Preview", StringComparison.Ordinal))
            {
                ActiveScreenInstance.Tick(DeltaSeconds);
            }
            else if (ActiveScreenInstance.HasPlayingAnimations)
            {
                ActiveScreenInstance.TickAnimationsOnly(DeltaSeconds);
            }
        }
        UiEditorHostBridge.UpdateCanvasHost(
            Context,
            CanvasHost,
            "uiEditorDesignCanvas",
            DeltaSeconds,
            CurrentDocument?.ReferenceSize.Width ?? 1280.0f,
            CurrentDocument?.ReferenceSize.Height ?? 720.0f);
    }

    private void SyncArtboardParameters()
    {
        var Viewport = ArtboardViewport;
        if (Viewport is null || CurrentDocument is null)
        {
            RebuildCanvas(Force: true);
            return;
        }

        Viewport.PreviewWidth = PreviewWidth;
        Viewport.PreviewHeight = PreviewHeight;
        Viewport.ReferenceWidth = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Width);
        Viewport.ReferenceHeight = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Height);
        Viewport.AutoFit = AutoFit;
        Viewport.Zoom = Zoom;
        Viewport.PanX = PanX;
        Viewport.PanY = PanY;
        Viewport.PanOffsetX = PanOffsetX;
        Viewport.PanOffsetY = PanOffsetY;
        Viewport.InvalidateLayout();
        UpdateCanvas(0.0f);
    }

    private void RebuildCanvas(bool Force = false)
    {
        var Sig = $"{Document.Revision}|{Mode}|{ActiveSampleName}";
        if (!Force && string.Equals(LastCanvasSignature, Sig, StringComparison.Ordinal))
        {
            SyncArtboardParameters();
            return;
        }
        LastCanvasSignature = Sig;

        ActiveScreenInstance?.Dispose();
        ActiveScreenInstance = null;
        LiveDiagnostics.Clear();

        if (CurrentDocument is null)
        {
            ArtboardViewport = null;
            CanvasHost.Root = null;
            UpdateCanvas(0.0f);
            return;
        }

        var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException("Asset registry unavailable");
        var RawSampleJson = ResolveActiveSampleJson(CurrentDocument);
        var IsPreviewMode = string.Equals(Mode, "Preview", StringComparison.Ordinal);
        var EffectiveSampleJson = IsPreviewMode
            ? (RawSampleJson?.DeepClone() as JsonObject ?? new JsonObject())
            : (RawSampleJson ?? new JsonObject());
        object? PreviewVm = null;
        if (IsPreviewMode && !string.IsNullOrWhiteSpace(CurrentDocument.ViewModelContract))
        {
            PreviewVm = UiViewModelRegistry.TryCreateDefault(CurrentDocument.ViewModelContract);
            if (PreviewVm is not null && RawSampleJson is not null)
            {
                var SeedTarget = new UiBindingDataSource(PreviewVm);
                foreach (var SamplePair in RawSampleJson)
                {
                    object? SampleValue;
                    if (SamplePair.Value is not null &&
                        UiBindingDataSource.TryResolveJsonPath(RawSampleJson, SamplePair.Key, out SampleValue))
                    {
                        SeedTarget.TrySetValue(SamplePair.Key, SampleValue);
                    }
                }
            }
        }

        var Instantiator = new UiScreenInstantiator(Assets);
        ActiveScreenInstance = Instantiator.Instantiate(
            CurrentDocument,
            PreviewVm,
            EffectiveSampleJson,
            DocumentAssetId: Context.Asset.Id);
        ActiveScreenInstance.Session.RefreshAll();
        if (!IsPreviewMode)
        {
            ActiveScreenInstance.StopAllDocumentAnimations(ResetTargets: true);
        }

        for (var Index = 0; Index < ActiveScreenInstance.Diagnostics.Count; Index++)
        {
            var Item = ActiveScreenInstance.Diagnostics[Index];
            LiveDiagnostics.Add(new AssetDocumentDiagnostic(Item.Severity, Item.Code, $"{Item.NodeId}: {Item.Message}"));
        }

        CanvasHost.Theme = ActiveScreenInstance.Theme;

        var Viewport = new UiArtboardViewportWidget
        {
            Id = "ui-editor-artboard",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            PreviewWidth = PreviewWidth,
            PreviewHeight = PreviewHeight,
            ReferenceWidth = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Width),
            ReferenceHeight = MathF.Max(1.0f, CurrentDocument.ReferenceSize.Height),
            AutoFit = AutoFit,
            Zoom = Zoom,
            PanX = PanX,
            PanY = PanY,
            PanOffsetX = PanOffsetX,
            PanOffsetY = PanOffsetY,
            PaintOverlay = IsPreviewMode ? null : PaintDesignSelection,
        };
        Viewport.SetScreenRoot(ActiveScreenInstance.Root);
        ArtboardViewport = Viewport;
        CanvasHost.Root = Viewport;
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
            var DispatchX = X;
            var DispatchY = Y;
            var ViewportRef = ArtboardViewport;
            if (ViewportRef is not null)
            {
                var (MappedX, MappedY) = ViewportRef.ScreenToLogical(X, Y);
                DispatchX = (int)MathF.Round(MappedX);
                DispatchY = (int)MathF.Round(MappedY);
            }
            var PreviewOk = CanvasHost.DispatchPointer(
                EventKind,
                DispatchX,
                DispatchY,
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
        var Viewport = ArtboardViewport;

        if (EventKind == 4)
        {
            var Factor = WheelY > 0.0f ? 1.1f : 0.9f;
            Zoom = Math.Clamp(Zoom * Factor, 0.25f, 4.0f);
            SyncArtboardParameters();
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
                DragStartPanX = AutoFit ? PanOffsetX : PanX;
                DragStartPanY = AutoFit ? PanOffsetY : PanY;
                ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                return true;
            }

            if (Button == 1 && CurrentDocument is not null && Viewport is not null)
            {
                var SelectedWidget = CanvasHost.FindById(SelectedNodeId);
                if (SelectedWidget is not null && !string.Equals(SelectedNodeId, CurrentDocument.Root.Id, StringComparison.Ordinal))
                {
                    var SelectedScreenBox = Viewport.LogicalToScreen(SelectedWidget.ArrangedBounds);
                    var HandleRect = ComputeResizeHandleRect(SelectedScreenBox);
                    if (!IsReadOnly && HandleRect.Contains(Fx, Fy))
                    {
                        StartGeometryDrag(DragOperationKind.ResizeSE, Fx, Fy, SelectedWidget);
                        ResultFragment = BuildDesignPointerFragment(SelectedNodeId);
                        return true;
                    }
                }

                var (Lx, Ly) = Viewport.ScreenToLogical(Fx, Fy);
                var Hit = FindDocumentNodeAtPoint(Lx, Ly);
                if (Hit is not null)
                {
                    SelectedNodeId = Hit.Id;
                    SyncArtboardParameters();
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

        ResultFragment = "\"focusBefore\":null,\"focusAfter\":null,\"eventPath\":[]";
        return true;
    }

    private UiWidgetNode? FindDocumentNodeAtPoint(float LogicalX, float LogicalY)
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
            if (Widget is not null && Widget.Visible && Widget.ArrangedBounds.Contains(LogicalX, LogicalY))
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

    private void ApplyActiveDrag(float DeltaScreenX, float DeltaScreenY)
    {
        if (ActiveDrag == DragOperationKind.Pan)
        {
            if (AutoFit)
            {
                PanOffsetX = DragStartPanX + DeltaScreenX;
                PanOffsetY = DragStartPanY + DeltaScreenY;
            }
            else
            {
                PanX = DragStartPanX + DeltaScreenX;
                PanY = DragStartPanY + DeltaScreenY;
            }
            SyncArtboardParameters();
            return;
        }
        if (CurrentDocument is null)
        {
            return;
        }

        var Scale = MathF.Max(0.01f, ArtboardViewport?.VisualScale ?? 1.0f);
        var DeltaLx = DeltaScreenX / Scale;
        var DeltaLy = DeltaScreenY / Scale;

        var NextSlot = DragStartSlot;
        if (ActiveDrag == DragOperationKind.Move)
        {
            if (string.Equals(DragParentType, "Canvas", StringComparison.Ordinal))
            {
                NextSlot = DragStartSlot with
                {
                    OffsetX = MathF.Round(DragStartSlot.OffsetX + DeltaLx),
                    OffsetY = MathF.Round(DragStartSlot.OffsetY + DeltaLy),
                };
            }
            else
            {
                var NextLeft = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Left + DeltaLx));
                var NextTop = MathF.Max(0.0f, MathF.Round(DragStartSlot.Margin.Top + DeltaLy));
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
                Width = MathF.Max(20.0f, MathF.Round(DragInitialWidth + DeltaLx)),
                HeightMode = "Fixed",
                Height = MathF.Max(20.0f, MathF.Round(DragInitialHeight + DeltaLy)),
            };
        }

        var Replaced = ReplaceNodeRecursive(CurrentDocument.Root, SelectedNodeId, N => N with
        {
            Slot = NextSlot,
        });
        CurrentDocument = CurrentDocument.WithRoot(Replaced);

        var LiveWidget = CanvasHost.FindById(SelectedNodeId);
        if (LiveWidget is not null)
        {
            LiveWidget.Slot = NextSlot.ToRuntimeSlot();
            UpdateCanvas(0.0f);
        }
        else
        {
            SyncArtboardParameters();
        }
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

    private void PaintDesignSelection(UiCanvasDrawList DrawList)
    {
        if (!string.Equals(Mode, "Design", StringComparison.Ordinal))
        {
            return;
        }
        var Viewport = ArtboardViewport;
        var Target = CanvasHost.FindById(SelectedNodeId);
        if (Viewport is null || Target is null || !Target.Visible)
        {
            return;
        }
        if (Target.ArrangedBounds.Width <= 0.0f || Target.ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        var Box = Viewport.LogicalToScreen(Target.ArrangedBounds);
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
