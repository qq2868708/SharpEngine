using System.Globalization;

namespace SharpEngine.UI;

public sealed class RetainedViewport3DWidget : UiWidget
{
    private const uint LeftButton = 1;
    private const uint RightButton = 2;
    private const uint MiddleButton = 3;
    private const uint EscapeKeyCode = 0x1B;

    private string SlotKindValue = "scene";
    private uint ActiveCaptureButton;
    private float LastPointerX;
    private float LastPointerY;

    public RetainedViewport3DWidget() : base("Viewport3D", "viewport")
    {
        Id = "viewportCanvas";
        Interactive = true;
        Focusable = true;
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
            ClipContent = true,
        };
    }

    public string SlotKind
    {
        get
        {
            return SlotKindValue;
        }
        set
        {
            var Next = string.IsNullOrWhiteSpace(value) ? "scene" : value;
            if (!string.Equals(SlotKindValue, Next, StringComparison.Ordinal))
            {
                SlotKindValue = Next;
                InvalidatePaint();
            }
        }
    }

    public bool EnableLeftPointerInput
    {
        get;
        set;
    }

    public bool PassiveInputMode
    {
        get;
        set;
    }

    public OrbitCameraController? CameraController
    {
        get;
        set;
    }

    public Viewport3D? BoundViewport
    {
        get;
        set;
    }

    public bool IsCapturingPointer
    {
        get
        {
            return ActiveCaptureButton != 0;
        }
    }

    public string ActiveCaptureKind
    {
        get
        {
            if (ActiveCaptureButton == LeftButton)
            {
                return "pointer";
            }
            if (ActiveCaptureButton == RightButton)
            {
                return "orbit";
            }
            if (ActiveCaptureButton == MiddleButton)
            {
                return "pan";
            }
            return string.Empty;
        }
    }

    public event Action<string>? SemanticActionEmitted;
    public event Action<float, float>? OrbitInput;
    public event Action<float, float>? PanInput;
    public event Action<float>? ZoomInput;
    public event Action<string, float, float>? LeftPointerInput;
    public event Action<bool, uint, uint>? KeyInput;

    public bool CancelActiveCapture()
    {
        if (ActiveCaptureButton == 0)
        {
            return false;
        }
        var PreviousButton = ActiveCaptureButton;
        ActiveCaptureButton = 0;
        ReleasePointerCapture();
        if (PreviousButton == LeftButton)
        {
            EmitSemanticAction("ui.viewport3d:" + ResolveActionElementId() + ":pointer-cancel");
            LeftPointerInput?.Invoke("cancel", LastPointerX, LastPointerY);
        }
        InvalidatePaint();
        return true;
    }

    public override UiWidget? HitTest(float X, float Y)
    {
        if (!Visible || !HitTestVisible || !ClipBounds.Contains(X, Y))
        {
            return null;
        }
        for (var I = Children.Count - 1; I >= 0; I--)
        {
            var Hit = Children[I].HitTest(X, Y);
            if (Hit is not null && HasInteractiveOverlayTarget(Hit))
            {
                return Hit;
            }
        }
        return this;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        for (var I = 0; I < Children.Count; I++)
        {
            Children[I].Measure(Available);
        }
        return new UiSize(
            MathF.Max(0.0f, Available.Width),
            MathF.Max(0.0f, Available.Height));
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Controller = ResolveCameraController();
        if (Controller is not null && Bounds.Width > 0.0f && Bounds.Height > 0.0f)
        {
            Controller.Aspect = Bounds.Width / Bounds.Height;
        }
        for (var I = 0; I < Children.Count; I++)
        {
            var Child = Children[I];
            if (!Child.Visible)
            {
                Child.Arrange(new UiRect(Bounds.X, Bounds.Y, 0.0f, 0.0f), ChildClip);
                continue;
            }
            var ChildSlot = Child.Slot;
            var UsesCanvasPositioning =
                MathF.Abs(ChildSlot.AnchorX) > 0.0001f ||
                MathF.Abs(ChildSlot.AnchorY) > 0.0001f ||
                MathF.Abs(ChildSlot.OffsetX) > 0.0001f ||
                MathF.Abs(ChildSlot.OffsetY) > 0.0001f;
            if (!UsesCanvasPositioning)
            {
                Child.Arrange(Bounds, ChildClip);
                continue;
            }

            var Width = ChildSlot.Width.Mode == UiSizeMode.Percent
                ? ChildSlot.Width.ClampResult(Bounds.Width * MathF.Max(0.0f, ChildSlot.Width.Value)) + ChildSlot.Margin.Horizontal
                : ChildSlot.Width.Mode == UiSizeMode.Fill
                    ? Bounds.Width
                    : Child.DesiredSize.Width;
            var Height = ChildSlot.Height.Mode == UiSizeMode.Percent
                ? ChildSlot.Height.ClampResult(Bounds.Height * MathF.Max(0.0f, ChildSlot.Height.Value)) + ChildSlot.Margin.Vertical
                : ChildSlot.Height.Mode == UiSizeMode.Fill
                    ? Bounds.Height
                    : Child.DesiredSize.Height;

            var AnchorOriginX = Bounds.X + ChildSlot.AnchorX * Bounds.Width;
            var AnchorOriginY = Bounds.Y + ChildSlot.AnchorY * Bounds.Height;
            var Left = AnchorOriginX + ChildSlot.OffsetX - ChildSlot.AnchorX * Width;
            var Top = AnchorOriginY + ChildSlot.OffsetY - ChildSlot.AnchorY * Height;
            Child.ArrangeSlot(new UiRect(Left, Top, Width, Height), ChildClip, true, true);
        }
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        if (ArrangedBounds.Width <= 0.0f || ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        DrawList.AddViewportSlot(ArrangedBounds, SlotKindValue);
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        Host?.Focus(this);
        if (PassiveInputMode)
        {
            return false;
        }

        if (Button == RightButton || Button == MiddleButton)
        {
            CancelActiveCapture();
            ActiveCaptureButton = Button;
            LastPointerX = X;
            LastPointerY = Y;
            CapturePointer();
            return true;
        }

        if (Button == LeftButton)
        {
            if (IsLeftPointerInputEnabled())
            {
                CancelActiveCapture();
                ActiveCaptureButton = LeftButton;
                LastPointerX = X;
                LastPointerY = Y;
                CapturePointer();
                EmitLeftPointerAction("down", X, Y);
                LeftPointerInput?.Invoke("down", X, Y);
                return true;
            }
            return true;
        }

        return false;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (PassiveInputMode)
        {
            return false;
        }
        if (ActiveCaptureButton == 0)
        {
            return false;
        }
        var DeltaX = X - LastPointerX;
        var DeltaY = Y - LastPointerY;
        LastPointerX = X;
        LastPointerY = Y;

        if (MathF.Abs(DeltaX) > 0.0001f || MathF.Abs(DeltaY) > 0.0001f)
        {
            if (ActiveCaptureButton == LeftButton)
            {
                EmitLeftPointerAction("move", X, Y);
                LeftPointerInput?.Invoke("move", X, Y);
            }
            else if (ActiveCaptureButton == RightButton)
            {
                var Controller = ResolveCameraController();
                if (Controller is not null)
                {
                    Controller.Orbit(DeltaX, DeltaY);
                }
                OrbitInput?.Invoke(DeltaX, DeltaY);
                EmitSemanticAction(
                    "ui.viewport3d:" + ResolveActionElementId() + ":orbit:" +
                    FormatNumber(DeltaX) + ":" + FormatNumber(DeltaY));
            }
            else if (ActiveCaptureButton == MiddleButton)
            {
                var Controller = ResolveCameraController();
                if (Controller is not null)
                {
                    Controller.Pan(DeltaX, DeltaY);
                }
                PanInput?.Invoke(DeltaX, DeltaY);
                EmitSemanticAction(
                    "ui.viewport3d:" + ResolveActionElementId() + ":pan:" +
                    FormatNumber(DeltaX) + ":" + FormatNumber(DeltaY));
            }
        }
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (PassiveInputMode)
        {
            return false;
        }
        if (ActiveCaptureButton != 0 && Button == ActiveCaptureButton)
        {
            var CompletedButton = ActiveCaptureButton;
            LastPointerX = X;
            LastPointerY = Y;
            ActiveCaptureButton = 0;
            ReleasePointerCapture();
            if (CompletedButton == LeftButton)
            {
                EmitLeftPointerAction("up", X, Y);
                LeftPointerInput?.Invoke("up", X, Y);
            }
            return true;
        }
        if (Button == LeftButton)
        {
            return true;
        }
        return false;
    }

    internal protected override bool OnPointerCancel()
    {
        return CancelActiveCapture();
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        if (!Enabled || PassiveInputMode)
        {
            return false;
        }
        var ZoomDelta = -WheelY;
        if (!float.IsFinite(ZoomDelta) || MathF.Abs(ZoomDelta) <= 0.0001f)
        {
            return false;
        }
        var Controller = ResolveCameraController();
        if (Controller is not null)
        {
            Controller.Zoom(ZoomDelta);
        }
        ZoomInput?.Invoke(ZoomDelta);
        EmitSemanticAction(
            "ui.viewport3d:" + ResolveActionElementId() + ":zoom:0:" + FormatNumber(ZoomDelta));
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (PassiveInputMode)
        {
            return false;
        }
        if (KeyCode == EscapeKeyCode && ActiveCaptureButton != 0)
        {
            CancelActiveCapture();
            return true;
        }
        var Handler = KeyInput;
        if (Handler is not null)
        {
            Handler.Invoke(true, KeyCode, Modifiers);
            return true;
        }
        return false;
    }

    internal protected override bool OnKeyUp(uint KeyCode, uint Modifiers)
    {
        if (PassiveInputMode)
        {
            return false;
        }
        var Handler = KeyInput;
        if (Handler is not null)
        {
            Handler.Invoke(false, KeyCode, Modifiers);
            return true;
        }
        return false;
    }

    private bool HasInteractiveOverlayTarget(UiWidget Leaf)
    {
        for (var Cursor = (UiWidget?)Leaf; Cursor is not null && !ReferenceEquals(Cursor, this); Cursor = Cursor.Parent)
        {
            if (Cursor.Enabled &&
                Cursor.Visible &&
                (Cursor.Interactive || Cursor.ContextMenuRequested is not null || Cursor.HasRightClickHandler))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsLeftPointerInputEnabled()
    {
        if (EnableLeftPointerInput)
        {
            return true;
        }
        return BoundViewport is not null && BoundViewport.PointerInput;
    }

    private OrbitCameraController? ResolveCameraController()
    {
        if (CameraController is not null)
        {
            return CameraController;
        }
        return BoundViewport?.Navigation;
    }

    private string ResolveActionElementId()
    {
        if (!string.IsNullOrWhiteSpace(Id))
        {
            return Id;
        }
        if (BoundViewport is not null && !string.IsNullOrWhiteSpace(BoundViewport.ElementId))
        {
            return BoundViewport.ElementId;
        }
        return "viewportCanvas";
    }

    private void EmitLeftPointerAction(string Phase, float X, float Y)
    {
        var IntX = (int)MathF.Round(X);
        var IntY = (int)MathF.Round(Y);
        EmitSemanticAction(
            "ui.viewport3d:" + ResolveActionElementId() + ":pointer-" + Phase + ":" +
            IntX.ToString(CultureInfo.InvariantCulture) + ":" +
            IntY.ToString(CultureInfo.InvariantCulture));
    }

    private void EmitSemanticAction(string Action)
    {
        SemanticActionEmitted?.Invoke(Action);
        Host?.RaiseAction(Action);
    }

    private static string FormatNumber(float Value)
    {
        if (MathF.Abs(Value - MathF.Round(Value)) < 0.0005f)
        {
            return ((int)MathF.Round(Value)).ToString(CultureInfo.InvariantCulture);
        }
        return Value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
