using System.Text;

namespace SharpEngine.UI;

public delegate bool UiEmbeddedPointerRouter(
    string HostId,
    string SlotId,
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
    out string ResultFragment);

public delegate bool UiEmbeddedKeyRouter(
    string HostId,
    string SlotId,
    uint EventKind,
    uint KeyCode,
    uint Modifiers,
    string TextUtf8,
    out bool Handled,
    out string ResultFragment);

public sealed class UiEmbeddedHostWidget : UiWidget, IDisposable
{
    private readonly Func<string, float, float, int, int, float, float, int, bool>? FuncPointerRouter;
    private readonly Func<string, int, uint, uint, int, string?, bool>? FuncKeyRouter;
    private readonly UiEmbeddedPointerRouter? NativePointerRouter;
    private readonly UiEmbeddedKeyRouter? NativeKeyRouter;
    private UiHost? BoundParentHost;

    public UiEmbeddedHostWidget(
        string SlotId,
        UiHost ChildHost,
        string ElementId,
        Func<string, float, float, int, int, float, float, int, bool>? PointerRouter = null,
        Func<string, int, uint, uint, int, string?, bool>? KeyRouter = null)
        : base("EmbeddedHost", "region")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SlotId);
        ArgumentNullException.ThrowIfNull(ChildHost);
        var ResolvedElementId = string.IsNullOrWhiteSpace(ElementId) ? SlotId : ElementId;
        this.SlotId = SlotId;
        this.ChildHost = ChildHost;
        this.ElementId = ResolvedElementId;
        FuncPointerRouter = PointerRouter;
        FuncKeyRouter = KeyRouter;
        InitializeWidgetState(ResolvedElementId);
    }

    public UiEmbeddedHostWidget(
        string SlotId,
        UiHost ChildHost,
        string ElementId,
        UiEmbeddedPointerRouter PointerRouter,
        UiEmbeddedKeyRouter? KeyRouter = null)
        : base("EmbeddedHost", "region")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SlotId);
        ArgumentNullException.ThrowIfNull(ChildHost);
        ArgumentNullException.ThrowIfNull(PointerRouter);
        var ResolvedElementId = string.IsNullOrWhiteSpace(ElementId) ? SlotId : ElementId;
        this.SlotId = SlotId;
        this.ChildHost = ChildHost;
        this.ElementId = ResolvedElementId;
        NativePointerRouter = PointerRouter;
        NativeKeyRouter = KeyRouter;
        InitializeWidgetState(ResolvedElementId);
    }

    public string SlotId
    {
        get;
    }

    public UiHost ChildHost
    {
        get;
    }

    public string ElementId
    {
        get;
    }

    public void Dispose()
    {
        var PreviousParent = BoundParentHost;
        if (PreviousParent is not null)
        {
            DetachFromParentHost(PreviousParent);
        }
    }

    internal void DetachFromParentHost(UiHost PreviousParent)
    {
        ChildHost.ClearHoverState();
        ChildHost.DetachEmbeddingParent(PreviousParent);
        if (ReferenceEquals(BoundParentHost, PreviousParent))
        {
            BoundParentHost = null;
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(
            MathF.Max(0.0f, Available.Width),
            MathF.Max(0.0f, Available.Height));
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var ParentHost = Host;
        if (BoundParentHost is not null && !ReferenceEquals(BoundParentHost, ParentHost))
        {
            ChildHost.DetachEmbeddingParent(BoundParentHost);
            BoundParentHost = null;
        }
        if (ParentHost is not null)
        {
            ChildHost.AttachEmbeddingParent(ParentHost);
            BoundParentHost = ParentHost;
        }
        ChildHost.EmbeddedBoundsInParent = Bounds;
        ChildHost.EnsureEmbeddedLayout(Bounds.Width, Bounds.Height);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        if (ArrangedBounds.Width <= 0.0f || ArrangedBounds.Height <= 0.0f ||
            ClipBounds.Width <= 0.0f || ClipBounds.Height <= 0.0f)
        {
            return;
        }
        DrawList.PushClip(ClipBounds);
        DrawList.PushTransform(ArrangedBounds.X, ArrangedBounds.Y, 1.0f);
        ChildHost.PaintEmbedded(DrawList);
        DrawList.PopTransform();
        DrawList.PopClip();
    }

    internal override void AdvanceAnimation(float DeltaSeconds, ref bool KeepAnimating)
    {
        ChildHost.AdvanceEmbeddedAnimation(DeltaSeconds, ref KeepAnimating);
        base.AdvanceAnimation(DeltaSeconds, ref KeepAnimating);
    }

    internal protected override void OnHoverChanged(bool IsHoveredState)
    {
        if (!IsHoveredState && !ChildHost.HasActivePointerCaptureOrDrag)
        {
            ChildHost.ClearHoverState();
        }
    }

    internal protected override void OnFocusLost()
    {
        ChildHost.Focus(null);
        Host?.MarkPaintDirty();
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        var LocalX = X - ArrangedBounds.X;
        var LocalY = Y - ArrangedBounds.Y;
        var Handled = RoutePointer(0, LocalX, LocalY, 0, Buttons, Modifiers, 0.0f, 0.0f);
        if (Buttons == 0 && !ChildHost.HasActivePointerCaptureOrDrag)
        {
            var ParentHost = Host;
            if (ParentHost is not null && ParentHost.IsWidgetCaptured(this))
            {
                ReleasePointerCapture();
            }
        }
        return Handled;
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        var LocalX = X - ArrangedBounds.X;
        var LocalY = Y - ArrangedBounds.Y;
        var ButtonsMask = ButtonToMask(Button);
        var Handled = RoutePointer(1, LocalX, LocalY, Button, ButtonsMask, Modifiers, 0.0f, 0.0f);
        if (ChildHost.HasActivePointerCaptureOrDrag)
        {
            CapturePointer();
        }
        return Handled;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        var ParentHost = Host;
        var LocalX = X - ArrangedBounds.X;
        var LocalY = Y - ArrangedBounds.Y;
        var Handled = RoutePointer(2, LocalX, LocalY, Button, 0, Modifiers, 0.0f, 0.0f);
        if (!ChildHost.HasActivePointerCaptureOrDrag)
        {
            ParentHost?.ReleasePointerCapture(this);
        }
        return Handled;
    }

    internal protected override bool OnPointerCancel()
    {
        var Handled = RoutePointer(3, 0.0f, 0.0f, 0, 0, 0, 0.0f, 0.0f);
        ReleasePointerCapture();
        return Handled;
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        var LocalX = X - ArrangedBounds.X;
        var LocalY = Y - ArrangedBounds.Y;
        return RoutePointer(4, LocalX, LocalY, 0, 0, Modifiers, WheelX, WheelY);
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        return RouteKey(0, KeyCode, Modifiers, string.Empty);
    }

    internal protected override bool OnKeyUp(uint KeyCode, uint Modifiers)
    {
        return RouteKey(1, KeyCode, Modifiers, string.Empty);
    }

    internal protected override bool OnTextInput(string Text)
    {
        return RouteKey(2, 0, 0, Text ?? string.Empty);
    }

    internal override void AppendSemanticChildren(StringBuilder Builder, string HostId, float Scale, ref bool NeedComma)
    {
        if (!Visible || ArrangedBounds.Width <= 0.0f || ArrangedBounds.Height <= 0.0f ||
            ClipBounds.Width <= 0.0f || ClipBounds.Height <= 0.0f)
        {
            return;
        }
        var ParentSnapshotId = string.IsNullOrEmpty(AssignedSnapshotId) ? null : AssignedSnapshotId;
        ChildHost.AppendEmbeddedElementsJson(
            Builder,
            HostId,
            ParentSnapshotId,
            ArrangedBounds,
            ClipBounds,
            Scale,
            ref NeedComma);
    }

    internal override string? ResolveSemanticTargetId(string HostId, float LogicalX, float LogicalY)
    {
        if (!Visible)
        {
            return null;
        }
        var LocalX = LogicalX - ArrangedBounds.X;
        var LocalY = LogicalY - ArrangedBounds.Y;
        return ChildHost.ResolveHitElementId(LocalX, LocalY);
    }

    internal bool MatchesExpectedTarget(
        float LogicalX,
        float LogicalY,
        string ExpectedElementId,
        out string? MatchedId)
    {
        var LocalX = LogicalX - ArrangedBounds.X;
        var LocalY = LogicalY - ArrangedBounds.Y;
        return ChildHost.MatchesExpectedTarget(LocalX, LocalY, ExpectedElementId, out MatchedId);
    }

    internal protected override string? DescribeInteractionJson()
    {
        return ChildHost.FindActiveInteractionJson();
    }

    private void InitializeWidgetState(string ResolvedElementId)
    {
        Id = ResolvedElementId;
        SemanticId = ResolvedElementId;
        Interactive = true;
        Focusable = true;
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
            ClipContent = true,
        };
    }

    private bool RoutePointer(
        uint EventKind,
        float LocalX,
        float LocalY,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY)
    {
        var EffectiveHostId = Host?.HostId ?? ChildHost.HostId;
        if (NativePointerRouter is not null)
        {
            bool Handled;
            string ResultFragment;
            var Ok = NativePointerRouter(
                EffectiveHostId,
                SlotId,
                EventKind,
                (int)MathF.Round(LocalX),
                (int)MathF.Round(LocalY),
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                string.Empty,
                out Handled,
                out ResultFragment);
            return Ok && Handled;
        }
        if (FuncPointerRouter is not null)
        {
            var ButtonOrButtons = EventKind == 0 ? (int)Buttons : (int)Button;
            return FuncPointerRouter(
                SlotId,
                LocalX,
                LocalY,
                (int)EventKind,
                ButtonOrButtons,
                WheelX,
                WheelY,
                (int)Modifiers);
        }
        bool DirectHandled;
        string DirectFragment;
        var DirectOk = ChildHost.DispatchPointer(
            EventKind,
            (int)MathF.Round(LocalX),
            (int)MathF.Round(LocalY),
            Button,
            Buttons,
            Modifiers,
            WheelX,
            WheelY,
            string.Empty,
            out DirectHandled,
            out DirectFragment);
        return DirectOk && DirectHandled;
    }

    private bool RouteKey(uint EventKind, uint KeyCode, uint Modifiers, string TextUtf8)
    {
        var EffectiveHostId = Host?.HostId ?? ChildHost.HostId;
        if (NativeKeyRouter is not null)
        {
            bool Handled;
            string ResultFragment;
            var Ok = NativeKeyRouter(
                EffectiveHostId,
                SlotId,
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                out Handled,
                out ResultFragment);
            return Ok && Handled;
        }
        if (FuncKeyRouter is not null)
        {
            var TextArg = EventKind == 2 ? TextUtf8 : null;
            return FuncKeyRouter(
                SlotId,
                (int)EventKind,
                KeyCode,
                Modifiers,
                0,
                TextArg);
        }
        bool DirectHandled;
        string DirectFragment;
        var DirectOk = ChildHost.DispatchKey(
            EventKind,
            KeyCode,
            Modifiers,
            TextUtf8,
            out DirectHandled,
            out DirectFragment);
        return DirectOk && DirectHandled;
    }

    private static uint ButtonToMask(uint Button)
    {
        if (Button == 1)
        {
            return 1;
        }
        if (Button == 2)
        {
            return 2;
        }
        if (Button == 3)
        {
            return 4;
        }
        return 0;
    }
}
