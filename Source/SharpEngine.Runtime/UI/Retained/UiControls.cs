using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SharpEngine.UI;

internal static class UiClipboard
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private static string MemoryFallback = string.Empty;

    internal static string GetText()
    {
        if (!OperatingSystem.IsWindows())
        {
            return MemoryFallback;
        }
        try
        {
            if (!OpenClipboard(0))
            {
                return MemoryFallback;
            }
            try
            {
                var Handle = GetClipboardData(CfUnicodeText);
                if (Handle == 0)
                {
                    return MemoryFallback;
                }
                var Ptr = GlobalLock(Handle);
                if (Ptr == 0)
                {
                    return MemoryFallback;
                }
                try
                {
                    var Value = Marshal.PtrToStringUni(Ptr);
                    if (Value is not null)
                    {
                        MemoryFallback = Value;
                        return Value;
                    }
                }
                finally
                {
                    GlobalUnlock(Handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
        }
        return MemoryFallback;
    }

    internal static void SetText(string Text)
    {
        MemoryFallback = Text ?? string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            if (!OpenClipboard(0))
            {
                return;
            }
            try
            {
                EmptyClipboard();
                var Bytes = (MemoryFallback.Length + 1) * 2;
                var Global = GlobalAlloc(GmemMoveable, (nuint)Bytes);
                if (Global == 0)
                {
                    return;
                }
                var Locked = GlobalLock(Global);
                if (Locked == 0)
                {
                    GlobalFree(Global);
                    return;
                }
                Marshal.Copy(MemoryFallback.ToCharArray(), 0, Locked, MemoryFallback.Length);
                Marshal.WriteInt16(Locked, MemoryFallback.Length * 2, 0);
                GlobalUnlock(Global);
                if (SetClipboardData(CfUnicodeText, Global) == 0)
                {
                    GlobalFree(Global);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint WindowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint Format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint Format, nint DataHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint Flags, nuint Bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint Mem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint Mem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint Mem);
}

public sealed class PanelWidget : UiWidget
{
    public PanelWidget() : base("Panel", "panel")
    {
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Padding = ResolveAppearance().Padding;
        var InnerAvail = new UiSize(
            MathF.Max(0.0f, Available.Width - Padding.Horizontal),
            MathF.Max(0.0f, Available.Height - Padding.Vertical));
        var Inner = base.MeasureCore(InnerAvail);
        return new UiSize(Inner.Width + Padding.Horizontal, Inner.Height + Padding.Vertical);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Padding = ResolveAppearance().Padding;
        base.ArrangeCore(Bounds.Deflate(Padding), ChildClip);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
    }
}

public sealed class TextWidget : UiWidget
{
    private string TextValue = string.Empty;

    public TextWidget() : base("Text", "text")
    {
    }

    public string Text
    {
        get
        {
            return TextValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(TextValue, Next, StringComparison.Ordinal))
            {
                TextValue = Next;
                InvalidateLayout();
            }
        }
    }

    internal override string? DescribeText()
    {
        return TextValue;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Appearance = ResolveAppearance();
        var Padding = Appearance.Padding;
        var MaxW = Appearance.TextOverflow == UiTextOverflow.Wrap
            ? MathF.Max(0.0f, Available.Width - Padding.Horizontal)
            : 0.0f;
        var Measured = UiFontEngine.Shared.MeasureText(
            TextValue,
            Appearance.FontRole,
            Appearance.FontSize,
            MaxW,
            Appearance.TextOverflow);
        return new UiSize(Measured.Width + Padding.Horizontal, Measured.Height + Padding.Vertical);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        if (Appearance.Background.Kind != UiBrushKind.None || Appearance.BorderThickness > 0.0f)
        {
            PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        }
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        DrawList.AddText(
            Inner,
            TextValue,
            Appearance.FontRole,
            Appearance.FontSize,
            Appearance.TextColor,
            Appearance.TextAlignment,
            Appearance.VerticalAlignment,
            Appearance.TextOverflow);
    }
}

public sealed class ImageWidget : UiWidget
{
    private string ImageAssetValue = string.Empty;
    private UiColor TintValue = UiColor.White;
    private bool PreserveAspectValue = true;
    private UiThickness? NineSliceMarginsValue;

    public ImageWidget() : base("Image", "image")
    {
    }

    public string ImageAsset
    {
        get
        {
            return ImageAssetValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(ImageAssetValue, Next, StringComparison.Ordinal))
            {
                ImageAssetValue = Next;
                InvalidateLayout();
            }
        }
    }

    public UiColor Tint
    {
        get
        {
            return TintValue;
        }
        set
        {
            if (TintValue != value)
            {
                TintValue = value;
                InvalidatePaint();
            }
        }
    }

    public bool PreserveAspect
    {
        get
        {
            return PreserveAspectValue;
        }
        set
        {
            if (PreserveAspectValue != value)
            {
                PreserveAspectValue = value;
                InvalidatePaint();
            }
        }
    }

    public UiThickness? NineSliceMargins
    {
        get
        {
            return NineSliceMarginsValue;
        }
        set
        {
            if (!Equals(NineSliceMarginsValue, value))
            {
                NineSliceMarginsValue = value;
                InvalidatePaint();
            }
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        if (Host is not null && !string.IsNullOrWhiteSpace(ImageAssetValue))
        {
            var Tex = Host.ResolveTexture(ImageAssetValue);
            if (Tex.TextureId > 0 && Tex.Width > 0 && Tex.Height > 0)
            {
                return new UiSize(Tex.Width, Tex.Height);
            }
        }
        return new UiSize(24.0f, 24.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        if (Host is null || string.IsNullOrWhiteSpace(ImageAssetValue))
        {
            return;
        }
        var Tex = Host.ResolveTexture(ImageAssetValue);
        if (Tex.TextureId <= 0)
        {
            return;
        }
        var Target = ArrangedBounds.Deflate(Appearance.Padding);
        if (NineSliceMarginsValue.HasValue)
        {
            var Margins = NineSliceMarginsValue.Value;
            if (Margins.Left > 0.0f || Margins.Top > 0.0f || Margins.Right > 0.0f || Margins.Bottom > 0.0f)
            {
                DrawList.AddNineSlice(
                    Target,
                    Tex.TextureId,
                    Tex.Width,
                    Tex.Height,
                    Margins,
                    TintValue.MultiplyAlpha(Appearance.Opacity));
                return;
            }
        }
        if (PreserveAspectValue && Tex.Width > 0 && Tex.Height > 0 && Target.Width > 0 && Target.Height > 0)
        {
            var Scale = MathF.Min(Target.Width / Tex.Width, Target.Height / Tex.Height);
            var W = Tex.Width * Scale;
            var H = Tex.Height * Scale;
            Target = new UiRect(
                Target.X + (Target.Width - W) * 0.5f,
                Target.Y + (Target.Height - H) * 0.5f,
                W,
                H);
        }
        DrawList.AddImage(Target, Tex.TextureId, TintValue.MultiplyAlpha(Appearance.Opacity));
    }
}

public sealed class ButtonWidget : UiWidget
{
    private const double DoubleClickThresholdMs = 450.0;
    private const float DoubleClickDistanceTolerance = 6.0f;
    private string TextValue = string.Empty;
    private string ImageAssetValue = string.Empty;
    private bool IsSelectedValue;
    private bool IsExpandedValue;
    private long LastClickTimestamp;
    private float LastClickX;
    private float LastClickY;

    public ButtonWidget() : base("Button", "button")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action? Clicked;
    public event Action? DoubleClicked;

    public bool IsSelected
    {
        get
        {
            return IsSelectedValue;
        }
        set
        {
            if (IsSelectedValue != value)
            {
                IsSelectedValue = value;
                InvalidatePaint();
            }
        }
    }

    public bool IsExpanded
    {
        get
        {
            return IsExpandedValue;
        }
        set
        {
            if (IsExpandedValue != value)
            {
                IsExpandedValue = value;
                InvalidatePaint();
            }
        }
    }

    public string Text
    {
        get
        {
            return TextValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(TextValue, Next, StringComparison.Ordinal))
            {
                TextValue = Next;
                InvalidateLayout();
            }
        }
    }

    public string ImageAsset
    {
        get
        {
            return ImageAssetValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(ImageAssetValue, Next, StringComparison.Ordinal))
            {
                ImageAssetValue = Next;
                InvalidateLayout();
            }
        }
    }

    internal override string? DescribeText()
    {
        return TextValue;
    }

    internal override bool DescribeSelected()
    {
        return IsSelectedValue;
    }

    internal override bool IsVisualSelected()
    {
        return IsSelectedValue;
    }

    internal override bool DescribeExpanded()
    {
        return IsExpandedValue;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Appearance = ResolveAppearance();
        var TextSize = UiFontEngine.Shared.MeasureText(TextValue, Appearance.FontRole, Appearance.FontSize);
        var IconW = string.IsNullOrWhiteSpace(ImageAssetValue) ? 0.0f : Appearance.FontSize + 6.0f;
        var ChildSize = base.MeasureCore(Available);
        var Width = MathF.Max(TextSize.Width + IconW + Appearance.Padding.Horizontal, ChildSize.Width + Appearance.Padding.Horizontal);
        var Height = MathF.Max(TextSize.Height + Appearance.Padding.Vertical, ChildSize.Height + Appearance.Padding.Vertical);
        return new UiSize(Width, MathF.Max(26.0f, Height));
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Appearance = ResolveAppearance();
        base.ArrangeCore(Bounds.Deflate(Appearance.Padding), ChildClip);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        var Content = ArrangedBounds.Deflate(Appearance.Padding);
        if (!string.IsNullOrWhiteSpace(ImageAssetValue) && Host is not null)
        {
            var Tex = Host.ResolveTexture(ImageAssetValue);
            if (Tex.TextureId > 0)
            {
                var IconSize = MathF.Min(Content.Height, Appearance.FontSize + 4.0f);
                var IconRect = new UiRect(Content.X, Content.Y + (Content.Height - IconSize) * 0.5f, IconSize, IconSize);
                DrawList.AddImage(IconRect, Tex.TextureId, Appearance.TextColor);
                Content = new UiRect(Content.X + IconSize + 6.0f, Content.Y, MathF.Max(0.0f, Content.Width - IconSize - 6.0f), Content.Height);
            }
        }
        if (!string.IsNullOrEmpty(TextValue))
        {
            var Align = LocalStyle.TextAlignment ?? UiTextAlignment.Center;
            DrawList.AddText(
                Content,
                TextValue,
                Appearance.FontRole,
                Appearance.FontSize,
                Appearance.TextColor,
                Align,
                Appearance.VerticalAlignment,
                UiTextOverflow.Ellipsis);
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        Host?.CapturePointer(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1)
        {
            return false;
        }
        var WasPressed = IsPressed;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        if (Enabled && WasPressed && ClipBounds.Contains(X, Y))
        {
            var HostRef = Host;
            var IsDoubleClick = IsWithinDoubleClickWindow(HostRef, X, Y);
            TriggerClick();
            if (IsDoubleClick)
            {
                ClearDoubleClickState(HostRef);
                DoubleClicked?.Invoke();
            }
            else
            {
                RecordSingleClickState(HostRef, X, Y);
            }
        }
        return true;
    }

    private bool IsWithinDoubleClickWindow(UiHost? HostRef, float X, float Y)
    {
        if (HostRef is not null)
        {
            return HostRef.IsButtonDoubleClick(this, X, Y, DoubleClickThresholdMs, DoubleClickDistanceTolerance);
        }
        if (LastClickTimestamp == 0)
        {
            return false;
        }
        var ElapsedMs = (Stopwatch.GetTimestamp() - LastClickTimestamp) * 1000.0 / Stopwatch.Frequency;
        return ElapsedMs <= DoubleClickThresholdMs &&
            MathF.Abs(X - LastClickX) <= DoubleClickDistanceTolerance &&
            MathF.Abs(Y - LastClickY) <= DoubleClickDistanceTolerance;
    }

    private void RecordSingleClickState(UiHost? HostRef, float X, float Y)
    {
        var Now = Stopwatch.GetTimestamp();
        LastClickTimestamp = Now;
        LastClickX = X;
        LastClickY = Y;
        if (HostRef is not null)
        {
            HostRef.RecordButtonClick(this, X, Y, Now);
        }
    }

    private void ClearDoubleClickState(UiHost? HostRef)
    {
        LastClickTimestamp = 0;
        if (HostRef is not null)
        {
            HostRef.ClearButtonClickRecord();
        }
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (KeyCode is 0x0D or 0x20)
        {
            TriggerClick();
            return true;
        }
        return false;
    }

    public void PerformClick()
    {
        if (Enabled && Visible)
        {
            TriggerClick();
        }
    }

    private void TriggerClick()
    {
        Clicked?.Invoke();
        if (!string.IsNullOrEmpty(ActionName))
        {
            Host?.RaiseAction(ActionName);
        }
    }
}

public class TextInputWidget : UiWidget
{
    private string CommittedValue = string.Empty;
    private string DraftValue = string.Empty;
    private string OriginalOnFocus = string.Empty;
    private string PlaceholderValue = string.Empty;
    private int CaretIndex;
    private int SelectionAnchor;
    private bool PointerSelecting;

    public TextInputWidget() : base("TextInput", "input")
    {
        Interactive = true;
        Focusable = true;
    }

    protected TextInputWidget(string Tag) : base(Tag, "input")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action<string>? TextChanged;
    public event Action<string>? TextCommitted;
    public event Action<string>? Submitted;
    public event Action? EditCancelled;

    public bool ReadOnly
    {
        get;
        set;
    }
    public bool IsPassword
    {
        get;
        set;
    }
    public bool KeepFocusOnSubmit
    {
        get;
        set;
    } = true;
    public Func<uint, uint, bool>? KeyDownInterceptor
    {
        get;
        set;
    }
    public int MaxLength
    {
        get;
        set;
    } = 4096;

    public string Value
    {
        get
        {
            return CommittedValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(CommittedValue, Next, StringComparison.Ordinal))
            {
                CommittedValue = Next;
                if (!IsFocused)
                {
                    DraftValue = Next;
                    CaretIndex = Next.Length;
                    SelectionAnchor = CaretIndex;
                }
                InvalidatePaint();
            }
        }
    }

    public string DraftText
    {
        get
        {
            return IsFocused ? DraftValue : CommittedValue;
        }
        protected set
        {
            DraftValue = value ?? string.Empty;
            CaretIndex = Math.Clamp(CaretIndex, 0, DraftValue.Length);
            SelectionAnchor = Math.Clamp(SelectionAnchor, 0, DraftValue.Length);
            InvalidatePaint();
        }
    }

    public string Placeholder
    {
        get
        {
            return PlaceholderValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(PlaceholderValue, Next, StringComparison.Ordinal))
            {
                PlaceholderValue = Next;
                InvalidatePaint();
            }
        }
    }

    public void SetText(string Text)
    {
        var Next = Text ?? string.Empty;
        CommittedValue = Next;
        OriginalOnFocus = Next;
        DraftValue = Next;
        CaretIndex = Next.Length;
        SelectionAnchor = CaretIndex;
        InvalidatePaint();
    }

    internal override string? DescribeValue()
    {
        return DraftText;
    }

    protected virtual void OnDraftChanged(string NextDraft)
    {
        TextChanged?.Invoke(NextDraft);
    }

    protected virtual bool CommitDraft()
    {
        CommittedValue = DraftValue;
        OriginalOnFocus = CommittedValue;
        TextCommitted?.Invoke(CommittedValue);
        if (!string.IsNullOrEmpty(ActionName))
        {
            Host?.RaiseAction(ActionName + CommittedValue);
        }
        InvalidatePaint();
        return true;
    }

    protected virtual void CancelDraft()
    {
        DraftValue = OriginalOnFocus;
        CommittedValue = OriginalOnFocus;
        CaretIndex = DraftValue.Length;
        SelectionAnchor = CaretIndex;
        EditCancelled?.Invoke();
        InvalidatePaint();
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Appearance = ResolveAppearance();
        var Sample = string.IsNullOrEmpty(DraftText) ? PlaceholderValue : DraftText;
        var Measured = UiFontEngine.Shared.MeasureText(
            string.IsNullOrEmpty(Sample) ? "W" : Sample,
            Appearance.FontRole,
            Appearance.FontSize);
        return new UiSize(
            MathF.Max(120.0f, Measured.Width + Appearance.Padding.Horizontal),
            MathF.Max(28.0f, Measured.Height + Appearance.Padding.Vertical));
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        if (Inner.Width <= 0.0f || Inner.Height <= 0.0f)
        {
            return;
        }

        DrawList.PushClip(Inner);
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var SelectionPart = ResolvePartStyle("selection");
        var CaretPart = ResolvePartStyle("caret");
        var PlaceholderPart = ResolvePartStyle("placeholder");

        var Current = DraftText;
        var Displayed = IsPassword && !string.IsNullOrEmpty(Current)
            ? new string('*', Current.Length)
            : Current;

        if (IsFocused && SelectionAnchor != CaretIndex)
        {
            var SelMin = Math.Min(SelectionAnchor, CaretIndex);
            var SelMax = Math.Max(SelectionAnchor, CaretIndex);
            var X0 = Inner.X + UiFontEngine.Shared.MeasureCaretOffset(Displayed, Appearance.FontRole, Appearance.FontSize, SelMin);
            var X1 = Inner.X + UiFontEngine.Shared.MeasureCaretOffset(Displayed, Appearance.FontRole, Appearance.FontSize, SelMax);
            var SelRect = new UiRect(X0, Inner.Y + 1.0f, MathF.Max(2.0f, X1 - X0), Inner.Height - 2.0f);
            var DefaultSelColor = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.35f);
            PaintPartBox(
                DrawList,
                SelRect,
                SelectionPart,
                UiBrush.Solid(DefaultSelColor),
                UiColor.Transparent,
                0.0f,
                0.0f,
                Appearance.Opacity,
                Host?.TextureResolver);
        }

        if (string.IsNullOrEmpty(Displayed))
        {
            if (!string.IsNullOrEmpty(PlaceholderValue))
            {
                var PlaceholderColor = (PlaceholderPart?.TextColor ?? Theme.ResolveColor("text.muted", Fallback["text.muted"]))
                    .MultiplyAlpha(Appearance.Opacity * (PlaceholderPart?.Opacity ?? 1.0f));
                DrawList.AddText(
                    Inner,
                    PlaceholderValue,
                    Appearance.FontRole,
                    Appearance.FontSize,
                    PlaceholderColor,
                    UiTextAlignment.Left,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
            }
        }
        else
        {
            DrawList.AddText(
                Inner,
                Displayed,
                Appearance.FontRole,
                Appearance.FontSize,
                Appearance.TextColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }

        if (IsFocused && !ReadOnly)
        {
            var CaretX = Inner.X + UiFontEngine.Shared.MeasureCaretOffset(Displayed, Appearance.FontRole, Appearance.FontSize, CaretIndex);
            var CaretWidth = Math.Clamp(CaretPart?.Size ?? 1.5f, 1.0f, 6.0f);
            var CaretRect = new UiRect(CaretX, Inner.Y + 2.0f, CaretWidth, MathF.Max(8.0f, Inner.Height - 4.0f));
            var DefaultCaretColor = CaretPart?.TextColor ?? CaretPart?.BorderColor ?? Appearance.TextColor;
            PaintPartBox(
                DrawList,
                CaretRect,
                CaretPart,
                UiBrush.Solid(DefaultCaretColor),
                UiColor.Transparent,
                0.0f,
                0.0f,
                Appearance.Opacity,
                Host?.TextureResolver);
        }
        DrawList.PopClip();
    }

    internal protected override void OnFocusGained()
    {
        OriginalOnFocus = CommittedValue;
        DraftValue = CommittedValue;
        CaretIndex = DraftValue.Length;
        SelectionAnchor = 0;
        InvalidatePaint();
    }

    internal protected override void OnFocusLost()
    {
        if (DraftValue != CommittedValue)
        {
            CommitDraft();
        }
        PointerSelecting = false;
        InvalidatePaint();
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        var Appearance = ResolveAppearance();
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        var Displayed = IsPassword ? new string('*', DraftText.Length) : DraftText;
        var LocalX = MathF.Max(0.0f, X - Inner.X);
        CaretIndex = UiFontEngine.Shared.HitTestCaretIndex(Displayed, Appearance.FontRole, Appearance.FontSize, LocalX);
        if ((Modifiers & 2) == 0)
        {
            SelectionAnchor = CaretIndex;
        }
        PointerSelecting = true;
        Host?.CapturePointer(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (!PointerSelecting)
        {
            return false;
        }
        var Appearance = ResolveAppearance();
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        var Displayed = IsPassword ? new string('*', DraftText.Length) : DraftText;
        var LocalX = MathF.Max(0.0f, X - Inner.X);
        CaretIndex = UiFontEngine.Shared.HitTestCaretIndex(Displayed, Appearance.FontRole, Appearance.FontSize, LocalX);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (!PointerSelecting || Button != 1)
        {
            return false;
        }
        PointerSelecting = false;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerCancel()
    {
        PointerSelecting = false;
        return true;
    }

    internal protected override bool OnTextInput(string Text)
    {
        if (!Enabled || ReadOnly || string.IsNullOrEmpty(Text))
        {
            return false;
        }
        var Filtered = new string(Text.Where(Ch => !char.IsControl(Ch)).ToArray());
        if (Filtered.Length == 0)
        {
            return false;
        }
        InsertAtSelection(Filtered);
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (KeyDownInterceptor is not null && KeyDownInterceptor(KeyCode, Modifiers))
        {
            return true;
        }
        var Ctrl = (Modifiers & 1) != 0;
        var Shift = (Modifiers & 2) != 0;

        if (Ctrl && KeyCode == 0x41)
        {
            SelectionAnchor = 0;
            CaretIndex = DraftValue.Length;
            InvalidatePaint();
            return true;
        }
        if (Ctrl && KeyCode == 0x43)
        {
            CopySelectionToClipboard();
            return true;
        }
        if (Ctrl && KeyCode == 0x58)
        {
            CopySelectionToClipboard();
            if (!ReadOnly)
            {
                DeleteSelectionIfAny();
            }
            return true;
        }
        if (Ctrl && KeyCode == 0x56)
        {
            if (!ReadOnly)
            {
                var Paste = UiClipboard.GetText();
                if (!string.IsNullOrEmpty(Paste))
                {
                    var Sanitized = Paste.Replace("\r", string.Empty).Replace("\n", " ");
                    InsertAtSelection(Sanitized);
                }
            }
            return true;
        }

        if (KeyCode == 0x25)
        {
            CaretIndex = Math.Max(0, CaretIndex - 1);
            if (!Shift)
            {
                SelectionAnchor = CaretIndex;
            }
            InvalidatePaint();
            return true;
        }
        if (KeyCode == 0x27)
        {
            CaretIndex = Math.Min(DraftValue.Length, CaretIndex + 1);
            if (!Shift)
            {
                SelectionAnchor = CaretIndex;
            }
            InvalidatePaint();
            return true;
        }
        if (KeyCode == 0x24)
        {
            CaretIndex = 0;
            if (!Shift)
            {
                SelectionAnchor = CaretIndex;
            }
            InvalidatePaint();
            return true;
        }
        if (KeyCode == 0x23)
        {
            CaretIndex = DraftValue.Length;
            if (!Shift)
            {
                SelectionAnchor = CaretIndex;
            }
            InvalidatePaint();
            return true;
        }
        if (KeyCode == 0x08)
        {
            if (ReadOnly)
            {
                return true;
            }
            if (!DeleteSelectionIfAny() && CaretIndex > 0)
            {
                DraftValue = DraftValue.Remove(CaretIndex - 1, 1);
                CaretIndex--;
                SelectionAnchor = CaretIndex;
                OnDraftChanged(DraftValue);
                InvalidatePaint();
            }
            return true;
        }
        if (KeyCode == 0x2E)
        {
            if (ReadOnly)
            {
                return true;
            }
            if (!DeleteSelectionIfAny() && CaretIndex < DraftValue.Length)
            {
                DraftValue = DraftValue.Remove(CaretIndex, 1);
                SelectionAnchor = CaretIndex;
                OnDraftChanged(DraftValue);
                InvalidatePaint();
            }
            return true;
        }
        if (KeyCode == 0x0D)
        {
            CommitDraft();
            Submitted?.Invoke(CommittedValue);
            if (!KeepFocusOnSubmit)
            {
                Host?.Focus(null);
            }
            return true;
        }
        if (KeyCode == 0x1B)
        {
            CancelDraft();
            return true;
        }
        return false;
    }

    private void InsertAtSelection(string Text)
    {
        var Min = Math.Min(SelectionAnchor, CaretIndex);
        var Max = Math.Max(SelectionAnchor, CaretIndex);
        var Next = DraftValue.Remove(Min, Max - Min).Insert(Min, Text);
        if (MaxLength > 0 && Next.Length > MaxLength)
        {
            return;
        }
        DraftValue = Next;
        CaretIndex = Min + Text.Length;
        SelectionAnchor = CaretIndex;
        OnDraftChanged(DraftValue);
        InvalidatePaint();
    }

    private bool DeleteSelectionIfAny()
    {
        if (SelectionAnchor == CaretIndex)
        {
            return false;
        }
        var Min = Math.Min(SelectionAnchor, CaretIndex);
        var Max = Math.Max(SelectionAnchor, CaretIndex);
        DraftValue = DraftValue.Remove(Min, Max - Min);
        CaretIndex = Min;
        SelectionAnchor = Min;
        OnDraftChanged(DraftValue);
        InvalidatePaint();
        return true;
    }

    private void CopySelectionToClipboard()
    {
        if (IsPassword || SelectionAnchor == CaretIndex)
        {
            return;
        }
        var Min = Math.Min(SelectionAnchor, CaretIndex);
        var Max = Math.Max(SelectionAnchor, CaretIndex);
        UiClipboard.SetText(DraftValue[Min..Max]);
    }
}

public sealed class NumberInputWidget : TextInputWidget
{
    private double NumericValue;
    private double MinValue = double.NegativeInfinity;
    private double MaxValue = double.PositiveInfinity;
    private double StepValue = 0.1;

    public NumberInputWidget() : base("NumberInput")
    {
        NumericValue = 0.0;
        base.Value = "0";
    }

    public event Action<double>? NumberChanged;
    public event Action<double>? NumberCommitted;

    public double NumberValue
    {
        get
        {
            return NumericValue;
        }
        set
        {
            var Clamped = ClampNumber(value);
            if (Math.Abs(Clamped - NumericValue) > 1e-6)
            {
                NumericValue = Clamped;
                base.Value = FormatNumber(Clamped);
            }
        }
    }

    public double Min
    {
        get
        {
            return MinValue;
        }
        set
        {
            MinValue = value;
            NumberValue = NumericValue;
        }
    }

    public double Max
    {
        get
        {
            return MaxValue;
        }
        set
        {
            MaxValue = value;
            NumberValue = NumericValue;
        }
    }

    public double Step
    {
        get
        {
            return StepValue;
        }
        set
        {
            StepValue = value > 0.0 ? value : 0.1;
        }
    }

    protected override bool CommitDraft()
    {
        double Parsed;
        if (double.TryParse(DraftText, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) &&
            double.IsFinite(Parsed))
        {
            NumericValue = ClampNumber(Parsed);
            DraftText = FormatNumber(NumericValue);
            var Committed = base.CommitDraft();
            NumberCommitted?.Invoke(NumericValue);
            return Committed;
        }
        CancelDraft();
        return false;
    }

    protected override void CancelDraft()
    {
        base.CancelDraft();
        double Restored;
        if (double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out Restored))
        {
            NumericValue = Restored;
        }
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        if (!Enabled || ReadOnly || MathF.Abs(WheelY) < 0.001f)
        {
            return false;
        }
        var Scale = (Modifiers & 2) != 0 ? 10.0 : 1.0;
        var Delta = -Math.Sign(WheelY) * StepValue * Scale;
        NumericValue = ClampNumber(NumericValue + Delta);
        var Formatted = FormatNumber(NumericValue);
        DraftText = Formatted;
        base.Value = Formatted;
        NumberChanged?.Invoke(NumericValue);
        NumberCommitted?.Invoke(NumericValue);
        return true;
    }

    private double ClampNumber(double Candidate)
    {
        if (double.IsNaN(Candidate) || double.IsInfinity(Candidate))
        {
            return NumericValue;
        }
        var Lower = double.IsNaN(MinValue) ? double.NegativeInfinity : MinValue;
        var Upper = double.IsNaN(MaxValue) ? double.PositiveInfinity : Math.Max(Lower, MaxValue);
        return Math.Clamp(Candidate, Lower, Upper);
    }

    private static string FormatNumber(double Value)
    {
        return Math.Round(Value, 4).ToString("0.####", CultureInfo.InvariantCulture);
    }
}

public sealed class CheckBoxWidget : UiWidget
{
    private bool CheckedValue;
    private string LabelValue = string.Empty;

    public CheckBoxWidget() : base("CheckBox", "checkbox")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action<bool>? CheckedChanged;

    public bool Checked
    {
        get
        {
            return CheckedValue;
        }
        set
        {
            if (CheckedValue != value)
            {
                CheckedValue = value;
                InvalidatePaint();
            }
        }
    }

    public string Label
    {
        get
        {
            return LabelValue;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(LabelValue, Next, StringComparison.Ordinal))
            {
                LabelValue = Next;
                InvalidateLayout();
            }
        }
    }

    internal override bool DescribeChecked()
    {
        return CheckedValue;
    }

    internal override bool IsVisualChecked()
    {
        return CheckedValue;
    }

    internal override string? DescribeText()
    {
        return LabelValue;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Appearance = ResolveAppearance();
        var BoxPart = ResolvePartStyle("box");
        var BoxSize = Math.Clamp(BoxPart?.Size ?? 16.0f, 10.0f, 32.0f);
        var TextSize = string.IsNullOrEmpty(LabelValue)
            ? new UiSize(0.0f, MathF.Max(18.0f, BoxSize))
            : UiFontEngine.Shared.MeasureText(LabelValue, Appearance.FontRole, Appearance.FontSize);
        var LabelGap = string.IsNullOrEmpty(LabelValue) ? 0.0f : 8.0f + TextSize.Width;
        return new UiSize(BoxSize + 2.0f + LabelGap + Appearance.Padding.Horizontal, MathF.Max(BoxSize + 6.0f, TextSize.Height + Appearance.Padding.Vertical));
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Appearance = ResolveAppearance();
        var BaseStyle = ResolveInteractiveStyle();
        var BoxPart = BaseStyle.GetPart("box");
        var CheckPart = BaseStyle.GetPart("checkmark");
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        var BoxSize = Math.Clamp(BoxPart?.Size ?? 16.0f, 10.0f, 32.0f);
        var BoxRect = new UiRect(Inner.X, Inner.Y + (Inner.Height - BoxSize) * 0.5f, BoxSize, BoxSize);
        var DefaultCorner = Appearance.CornerRadius > 0.0f ? Appearance.CornerRadius : 3.0f;
        var DefaultBorderThick = Appearance.BorderThickness > 0.0f ? Appearance.BorderThickness : 1.5f;

        if (CheckedValue)
        {
            var CheckedFill = BaseStyle.Checked?.Background.HasValue == true
                ? Appearance.Background
                : UiBrush.Solid(Appearance.AccentColor.MultiplyAlpha(Appearance.Opacity));
            var CheckedBorder = BaseStyle.Checked?.BorderColor.HasValue == true
                ? Appearance.BorderColor
                : Appearance.AccentColor.MultiplyAlpha(Appearance.Opacity);
            var CheckedBoxPart = BoxPart is null
                ? null
                : BoxPart with
                {
                    Background = BaseStyle.Checked?.Background.HasValue == true ? Appearance.Background : CheckedFill,
                    BorderColor = BaseStyle.Checked?.BorderColor.HasValue == true ? Appearance.BorderColor : CheckedBorder,
                };
            PaintPartBox(
                DrawList,
                BoxRect,
                CheckedBoxPart,
                CheckedFill,
                CheckedBorder,
                DefaultBorderThick,
                DefaultCorner,
                1.0f,
                Host?.TextureResolver);

            var MarkColor = (CheckPart?.TextColor ?? CheckPart?.BorderColor ?? Theme.ResolveColor("text.onAccent", UiColor.White))
                .MultiplyAlpha(Appearance.Opacity * (CheckPart?.Opacity ?? 1.0f));
            var MarkThickness = Math.Clamp(CheckPart?.Size ?? 2.0f, 1.0f, 6.0f);
            Span<Vector2> CheckPts =
            [
                new Vector2(BoxRect.X + BoxSize * 0.22f, BoxRect.Y + BoxSize * 0.52f),
                new Vector2(BoxRect.X + BoxSize * 0.43f, BoxRect.Y + BoxSize * 0.74f),
                new Vector2(BoxRect.X + BoxSize * 0.80f, BoxRect.Y + BoxSize * 0.28f),
            ];
            DrawList.AddPolyline(CheckPts, MarkColor, MarkThickness);
        }
        else
        {
            PaintPartBox(
                DrawList,
                BoxRect,
                BoxPart,
                Appearance.Background,
                Appearance.BorderColor,
                DefaultBorderThick,
                DefaultCorner,
                Appearance.Opacity,
                Host?.TextureResolver);
        }

        if (!string.IsNullOrEmpty(LabelValue))
        {
            var LabelRect = new UiRect(
                BoxRect.Right + 8.0f,
                Inner.Y,
                MathF.Max(0.0f, Inner.Right - (BoxRect.Right + 8.0f)),
                Inner.Height);
            DrawList.AddText(
                LabelRect,
                LabelValue,
                Appearance.FontRole,
                Appearance.FontSize,
                Appearance.TextColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        Host?.CapturePointer(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1)
        {
            return false;
        }
        var WasPressed = IsPressed;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        if (Enabled && WasPressed && ClipBounds.Contains(X, Y))
        {
            Toggle();
        }
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (KeyCode is 0x0D or 0x20)
        {
            Toggle();
            return true;
        }
        return false;
    }

    private void Toggle()
    {
        CheckedValue = !CheckedValue;
        InvalidatePaint();
        CheckedChanged?.Invoke(CheckedValue);
        if (!string.IsNullOrEmpty(ActionName))
        {
            Host?.RaiseAction(ActionName + (CheckedValue ? "true" : "false"));
        }
    }
}

public sealed record UiSelectOption(string Value, string Label);

public sealed class SelectWidget : UiWidget
{
    private readonly List<UiSelectOption> OptionList = new();
    private string SelectedValueString = string.Empty;
    private string PlaceholderValue = "Select...";
    private UiWidget? OpenPopupContent;

    public SelectWidget() : base("Select", "input")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action<string>? SelectionChanged;

    public IReadOnlyList<UiSelectOption> Options
    {
        get
        {
            return OptionList;
        }
    }

    public string SelectedValue
    {
        get
        {
            return SelectedValueString;
        }
        set
        {
            var Next = value ?? string.Empty;
            if (!string.Equals(SelectedValueString, Next, StringComparison.Ordinal))
            {
                SelectedValueString = Next;
                InvalidatePaint();
            }
        }
    }

    public string Placeholder
    {
        get
        {
            return PlaceholderValue;
        }
        set
        {
            PlaceholderValue = value ?? string.Empty;
            InvalidatePaint();
        }
    }

    public void SetOptions(IEnumerable<UiSelectOption> Items)
    {
        OptionList.Clear();
        OptionList.AddRange(Items);
        InvalidateLayout();
    }

    internal override string? DescribeValue()
    {
        return SelectedValueString;
    }

    internal override bool DescribeExpanded()
    {
        return OpenPopupContent is not null && ReferenceEquals(Host?.ActivePopup, OpenPopupContent);
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Appearance = ResolveAppearance();
        var Label = ResolveDisplayLabel();
        var Measured = UiFontEngine.Shared.MeasureText(
            string.IsNullOrEmpty(Label) ? PlaceholderValue : Label,
            Appearance.FontRole,
            Appearance.FontSize);
        return new UiSize(
            MathF.Max(140.0f, Measured.Width + 24.0f + Appearance.Padding.Horizontal),
            MathF.Max(28.0f, Measured.Height + Appearance.Padding.Vertical));
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        var LabelRect = new UiRect(Inner.X, Inner.Y, MathF.Max(0.0f, Inner.Width - 18.0f), Inner.Height);
        var Display = ResolveDisplayLabel();
        var Color = string.IsNullOrEmpty(Display)
            ? Theme.ResolveColor("text.muted", Fallback["text.muted"])
            : Appearance.TextColor;
        DrawList.AddText(
            LabelRect,
            string.IsNullOrEmpty(Display) ? PlaceholderValue : Display,
            Appearance.FontRole,
            Appearance.FontSize,
            Color,
            UiTextAlignment.Left,
            UiVerticalAlignment.Center,
            UiTextOverflow.Ellipsis);

        var ArrowPart = ResolvePartStyle("arrow");
        var ArrowColor = (ArrowPart?.TextColor ?? ArrowPart?.BorderColor ?? Appearance.TextColor)
            .MultiplyAlpha(ArrowPart?.Opacity ?? 1.0f);
        var ArrowScale = ArrowPart?.Size.HasValue == true
            ? Math.Clamp(ArrowPart.Size.Value / 8.0f, 0.5f, 2.5f)
            : 1.0f;
        var HalfW = 4.0f * ArrowScale;
        var HalfH = 2.25f * ArrowScale;
        var ArrowCx = Inner.Right - MathF.Max(8.0f, HalfW + 4.0f);
        var ArrowCy = Inner.Y + Inner.Height * 0.5f;
        Span<Vector2> Chevron =
        [
            new Vector2(ArrowCx - HalfW, ArrowCy - HalfH),
            new Vector2(ArrowCx, ArrowCy + HalfH),
            new Vector2(ArrowCx + HalfW, ArrowCy - HalfH),
        ];
        DrawList.AddPolyline(Chevron, ArrowColor, Math.Clamp(1.5f * ArrowScale, 1.0f, 3.5f));
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        TogglePopup();
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (KeyCode is 0x0D or 0x20)
        {
            TogglePopup();
            return true;
        }
        return false;
    }

    private string ResolveDisplayLabel()
    {
        for (var I = 0; I < OptionList.Count; I++)
        {
            if (string.Equals(OptionList[I].Value, SelectedValueString, StringComparison.Ordinal))
            {
                return OptionList[I].Label;
            }
        }
        return SelectedValueString;
    }

    private void TogglePopup()
    {
        if (Host is null)
        {
            return;
        }
        if (DescribeExpanded())
        {
            Host.ClosePopup();
            OpenPopupContent = null;
            return;
        }

        var Theme = Host.Theme;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var DropdownPart = ResolvePartStyle("dropdown");
        var PopupBg = DropdownPart?.Background.HasValue == true && DropdownPart.Background.Value.Kind != UiBrushKind.None
            ? DropdownPart.Background.Value.Color
            : Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var PopupBorder = DropdownPart?.BorderColor ?? Theme.ResolveColor("border.focus", Fallback["border.focus"]);
        var PopupBorderThick = DropdownPart?.BorderThickness ?? 1.0f;
        var PopupCorner = DropdownPart?.CornerRadius ?? 6.0f;
        var PopupShadow = Theme.ResolveColor("shadow.card", new UiColor(0, 0, 0, 140));

        var Stack = new VerticalStackWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "select" : Id) + "-popup",
            Gap = 2.0f,
            Padding = UiThickness.All(4.0f),
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = PopupBg,
                BorderColor = PopupBorder,
                BorderThickness = PopupBorderThick,
                CornerRadius = PopupCorner,
                Shadow = new UiShadowSpec(0.0f, 4.0f, 8.0f, PopupShadow),
            },
        };
        for (var I = 0; I < OptionList.Count; I++)
        {
            var Option = OptionList[I];
            var Selected = string.Equals(Option.Value, SelectedValueString, StringComparison.Ordinal);
            var ItemBtn = new ButtonWidget
            {
                Id = (string.IsNullOrEmpty(Id) ? "select" : Id) + "-option-" + I,
                Text = Option.Label,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Selected
                        ? Theme.ResolveColor("accent.pressed", Fallback["accent.pressed"])
                        : Theme.ResolveColor("bg.panel", Fallback["bg.panel"]),
                    BorderThickness = 0.0f,
                    CornerRadius = 4.0f,
                    TextAlignment = UiTextAlignment.Left,
                    Padding = UiThickness.Symmetric(8.0f, 3.0f),
                },
            };
            ItemBtn.Clicked += () =>
            {
                SelectedValueString = Option.Value;
                Host?.ClosePopup();
                OpenPopupContent = null;
                InvalidatePaint();
                SelectionChanged?.Invoke(SelectedValueString);
                if (!string.IsNullOrEmpty(ActionName))
                {
                    Host?.RaiseAction(ActionName + SelectedValueString);
                }
            };
            Stack.AddChild(ItemBtn);
        }

        var PopupHeight = MathF.Min(240.0f, OptionList.Count * 28.0f + 10.0f);
        var Scroll = new ScrollViewWidget
        {
            AllowVertical = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(MathF.Max(160.0f, ArrangedBounds.Width)),
                Height = UiAxisSize.Fixed(MathF.Max(36.0f, PopupHeight)),
            },
        };
        Scroll.AddChild(Stack);
        OpenPopupContent = Scroll;
        Host.OpenPopup(Scroll, ArrangedBounds);
    }
}

public sealed class SliderWidget : UiWidget
{
    private double CurrentValue = 0.5;
    private double MinValue = 0.0;
    private double MaxValue = 1.0;
    private double StepValue = 0.01;
    private double OriginalDragValue;
    private bool Dragging;

    public SliderWidget() : base("Slider", "slider")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action<double>? ValueChanged;
    public event Action<double>? ValueCommitted;

    public bool ShowValueText
    {
        get;
        set;
    } = true;

    public double Value
    {
        get
        {
            return CurrentValue;
        }
        set
        {
            var Clamped = QuantizeAndClamp(value);
            if (Math.Abs(Clamped - CurrentValue) > 1e-6)
            {
                CurrentValue = Clamped;
                InvalidatePaint();
            }
        }
    }

    public double Min
    {
        get
        {
            return MinValue;
        }
        set
        {
            MinValue = value;
            Value = CurrentValue;
        }
    }

    public double Max
    {
        get
        {
            return MaxValue;
        }
        set
        {
            MaxValue = value;
            Value = CurrentValue;
        }
    }

    public double Step
    {
        get
        {
            return StepValue;
        }
        set
        {
            StepValue = value;
            Value = CurrentValue;
        }
    }

    internal override string? DescribeValue()
    {
        return CurrentValue.ToString("0.###", CultureInfo.InvariantCulture);
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(160.0f, 26.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Appearance = ResolveAppearance();
        var TrackPart = ResolvePartStyle("track");
        var FillPart = ResolvePartStyle("fill");
        var ThumbPart = ResolvePartStyle("thumb");

        var TextAreaW = ShowValueText ? 46.0f : 0.0f;
        var TrackW = MathF.Max(24.0f, ArrangedBounds.Width - TextAreaW - (ShowValueText ? 6.0f : 0.0f));
        var TrackH = Math.Clamp(TrackPart?.Size ?? 6.0f, 2.0f, MathF.Max(2.0f, ArrangedBounds.Height - 4.0f));
        var TrackY = ArrangedBounds.Y + (ArrangedBounds.Height - TrackH) * 0.5f;
        var TrackRect = new UiRect(ArrangedBounds.X + 4.0f, TrackY, MathF.Max(8.0f, TrackW - 8.0f), TrackH);
        var DefaultTrackFill = Appearance.Background.Kind != UiBrushKind.None
            ? Appearance.Background
            : UiBrush.Solid(Theme.ResolveColor("bg.input", Fallback["bg.input"]));
        PaintPartBox(
            DrawList,
            TrackRect,
            TrackPart,
            DefaultTrackFill,
            UiColor.Transparent,
            0.0f,
            TrackH * 0.5f,
            Appearance.Opacity,
            Host?.TextureResolver);

        var Range = Math.Max(1e-6, MaxValue - MinValue);
        var Normalized = (float)Math.Clamp((CurrentValue - MinValue) / Range, 0.0, 1.0);
        var FillRect = new UiRect(TrackRect.X, TrackRect.Y, TrackRect.Width * Normalized, TrackH);
        PaintPartBox(
            DrawList,
            FillRect,
            FillPart,
            UiBrush.Solid(Appearance.AccentColor),
            UiColor.Transparent,
            0.0f,
            TrackPart?.CornerRadius ?? TrackH * 0.5f,
            Appearance.Opacity,
            Host?.TextureResolver);

        var BaseThumbSize = Math.Clamp(ThumbPart?.Size ?? 14.0f, 8.0f, 32.0f);
        var ThumbSize = Dragging || IsHovered ? BaseThumbSize + 2.0f : BaseThumbSize;
        var ThumbX = TrackRect.X + TrackRect.Width * Normalized - ThumbSize * 0.5f;
        var ThumbY = ArrangedBounds.Y + (ArrangedBounds.Height - ThumbSize) * 0.5f;
        var ThumbRect = new UiRect(ThumbX, ThumbY, ThumbSize, ThumbSize);
        var DefaultThumbFill = UiBrush.Solid(Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]));
        var DefaultThumbBorder = IsFocused
            ? Theme.ResolveColor("border.focus", Fallback["border.focus"])
            : Theme.ResolveColor("accent.primary", Fallback["accent.primary"]);
        PaintPartBox(
            DrawList,
            ThumbRect,
            ThumbPart,
            DefaultThumbFill,
            DefaultThumbBorder,
            2.0f,
            ThumbSize * 0.5f,
            Appearance.Opacity,
            Host?.TextureResolver);

        if (ShowValueText)
        {
            var TextRect = new UiRect(TrackRect.Right + 6.0f, ArrangedBounds.Y, TextAreaW, ArrangedBounds.Height);
            DrawList.AddText(
                TextRect,
                CurrentValue.ToString("0.##", CultureInfo.InvariantCulture),
                Appearance.FontRole,
                12.0f,
                Appearance.TextColor,
                UiTextAlignment.Right,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        OriginalDragValue = CurrentValue;
        Dragging = true;
        Host?.CapturePointer(this);
        UpdateFromPointer(X);
        return true;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (!Dragging)
        {
            return false;
        }
        UpdateFromPointer(X);
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Dragging || Button != 1)
        {
            return false;
        }
        UpdateFromPointer(X);
        Dragging = false;
        Host?.ReleasePointerCapture(this);
        ValueCommitted?.Invoke(CurrentValue);
        if (!string.IsNullOrEmpty(ActionName))
        {
            Host?.RaiseAction(ActionName + DescribeValue());
        }
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerCancel()
    {
        if (!Dragging)
        {
            return false;
        }
        Dragging = false;
        CurrentValue = OriginalDragValue;
        ValueChanged?.Invoke(CurrentValue);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (Dragging && KeyCode == 0x1B)
        {
            OnPointerCancel();
            Host?.ReleasePointerCapture(this);
            return true;
        }
        var StepDelta = StepValue > 0.0 ? StepValue : Math.Max(0.01, (MaxValue - MinValue) * 0.05);
        if (KeyCode is 0x25 or 0x28)
        {
            SetAndCommit(CurrentValue - StepDelta);
            return true;
        }
        if (KeyCode is 0x27 or 0x26)
        {
            SetAndCommit(CurrentValue + StepDelta);
            return true;
        }
        return false;
    }

    private void UpdateFromPointer(float X)
    {
        var TextAreaW = ShowValueText ? 46.0f : 0.0f;
        var TrackW = MathF.Max(8.0f, ArrangedBounds.Width - TextAreaW - (ShowValueText ? 14.0f : 8.0f));
        var TrackLeft = ArrangedBounds.X + 4.0f;
        var Fraction = Math.Clamp((X - TrackLeft) / TrackW, 0.0f, 1.0f);
        var Raw = MinValue + (MaxValue - MinValue) * Fraction;
        var Next = QuantizeAndClamp(Raw);
        if (Math.Abs(Next - CurrentValue) > 1e-6)
        {
            CurrentValue = Next;
            InvalidatePaint();
            ValueChanged?.Invoke(CurrentValue);
        }
    }

    private void SetAndCommit(double Candidate)
    {
        var Next = QuantizeAndClamp(Candidate);
        if (Math.Abs(Next - CurrentValue) > 1e-6)
        {
            CurrentValue = Next;
            InvalidatePaint();
            ValueChanged?.Invoke(CurrentValue);
            ValueCommitted?.Invoke(CurrentValue);
            if (!string.IsNullOrEmpty(ActionName))
            {
                Host?.RaiseAction(ActionName + DescribeValue());
            }
        }
    }

    private double QuantizeAndClamp(double Candidate)
    {
        if (double.IsNaN(Candidate) || double.IsInfinity(Candidate))
        {
            return CurrentValue;
        }
        var Lower = Math.Min(MinValue, MaxValue);
        var Upper = Math.Max(MinValue, MaxValue);
        var Clamped = Math.Clamp(Candidate, Lower, Upper);
        if (StepValue > 0.0)
        {
            Clamped = Lower + Math.Round((Clamped - Lower) / StepValue) * StepValue;
            Clamped = Math.Clamp(Clamped, Lower, Upper);
        }
        return Clamped;
    }
}

public sealed class ProgressBarWidget : UiWidget
{
    private double ValueNumber = 0.5;
    private double MinValue = 0.0;
    private double MaxValue = 1.0;

    public ProgressBarWidget() : base("ProgressBar", "progressbar")
    {
    }

    public bool ShowPercentage
    {
        get;
        set;
    }

    public double Value
    {
        get
        {
            return ValueNumber;
        }
        set
        {
            if (Math.Abs(ValueNumber - value) > 1e-6)
            {
                ValueNumber = value;
                InvalidatePaint();
            }
        }
    }

    public double Min
    {
        get
        {
            return MinValue;
        }
        set
        {
            MinValue = value;
            InvalidatePaint();
        }
    }

    public double Max
    {
        get
        {
            return MaxValue;
        }
        set
        {
            MaxValue = value;
            InvalidatePaint();
        }
    }

    internal override string? DescribeValue()
    {
        return ValueNumber.ToString("0.###", CultureInfo.InvariantCulture);
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(160.0f, 18.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        var TrackPart = ResolvePartStyle("track");
        var FillPart = ResolvePartStyle("fill");
        var TrackCorner = TrackPart?.CornerRadius ?? Appearance.CornerRadius;
        var TrackBorderThick = TrackPart?.BorderThickness ?? Appearance.BorderThickness;

        if (TrackPart is not null)
        {
            if (Appearance.Shadow.Color.A > 0)
            {
                DrawList.AddShadow(ArrangedBounds, UiCornerRadius.All(TrackCorner), Appearance.Shadow);
            }
            PaintPartBox(
                DrawList,
                ArrangedBounds,
                TrackPart,
                Appearance.Background,
                Appearance.BorderColor,
                Appearance.BorderThickness,
                Appearance.CornerRadius,
                Appearance.Opacity,
                Host?.TextureResolver);
        }
        else
        {
            PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        }

        var Range = Math.Max(1e-6, MaxValue - MinValue);
        var Ratio = (float)Math.Clamp((ValueNumber - MinValue) / Range, 0.0, 1.0);
        var Inner = ArrangedBounds.Deflate(UiThickness.All(TrackBorderThick));
        var FillRect = new UiRect(Inner.X, Inner.Y, Inner.Width * Ratio, Inner.Height);
        PaintPartBox(
            DrawList,
            FillRect,
            FillPart,
            UiBrush.Solid(Appearance.AccentColor),
            UiColor.Transparent,
            0.0f,
            MathF.Max(0.0f, TrackCorner - TrackBorderThick),
            Appearance.Opacity,
            Host?.TextureResolver);

        if (ShowPercentage)
        {
            var Label = $"{MathF.Round(Ratio * 100.0f)}%";
            var PercentColor = (FillPart?.TextColor ?? Appearance.TextColor).MultiplyAlpha(FillPart?.Opacity ?? 1.0f);
            DrawList.AddText(
                Inner,
                Label,
                Appearance.FontRole,
                11.0f,
                PercentColor,
                UiTextAlignment.Center,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }
    }
}

public sealed class ColorPickerWidget : UiWidget
{
    private UiColor SelectedColor = new(58, 167, 143, 255);
    private UiWidget? OpenPopupContent;

    public ColorPickerWidget() : base("ColorPicker", "input")
    {
        Interactive = true;
        Focusable = true;
    }

    public event Action<UiColor>? ColorChanged;
    public event Action<UiColor>? ColorCommitted;

    public bool AllowAlpha
    {
        get;
        set;
    } = true;

    public UiColor Color
    {
        get
        {
            return SelectedColor;
        }
        set
        {
            if (SelectedColor != value)
            {
                SelectedColor = value;
                InvalidatePaint();
            }
        }
    }

    internal override string? DescribeValue()
    {
        return UiColorUtilities.ToHex(SelectedColor);
    }

    internal override bool DescribeExpanded()
    {
        return OpenPopupContent is not null && ReferenceEquals(Host?.ActivePopup, OpenPopupContent);
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(140.0f, 28.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        var Inner = ArrangedBounds.Deflate(Appearance.Padding);
        var SwatchPart = ResolvePartStyle("swatch");
        var SwatchSize = MathF.Min(18.0f, Inner.Height);
        var SwatchRect = new UiRect(Inner.X, Inner.Y + (Inner.Height - SwatchSize) * 0.5f, SwatchSize + 8.0f, SwatchSize);
        var SwatchRadius = UiCornerRadius.All(SwatchPart?.CornerRadius ?? 3.0f);
        var SwatchBorderColor = SwatchPart?.BorderColor ?? Appearance.BorderColor;
        var SwatchBorderThickness = SwatchPart?.BorderThickness ?? 1.0f;
        DrawList.AddRoundedRectFilled(SwatchRect, SelectedColor.MultiplyAlpha(Appearance.Opacity * (SwatchPart?.Opacity ?? 1.0f)), SwatchRadius);
        if (SwatchBorderThickness > 0.0f && SwatchBorderColor.A > 0)
        {
            DrawList.AddRoundedRectBorder(SwatchRect, new UiBorderSpec(SwatchBorderThickness, SwatchBorderColor), SwatchRadius);
        }

        var TextRect = new UiRect(SwatchRect.Right + 8.0f, Inner.Y, MathF.Max(0.0f, Inner.Right - (SwatchRect.Right + 8.0f)), Inner.Height);
        DrawList.AddText(
            TextRect,
            UiColorUtilities.ToHex(SelectedColor),
            UiFontRole.Mono,
            12.0f,
            Appearance.TextColor,
            UiTextAlignment.Left,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        TogglePopup();
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled)
        {
            return false;
        }
        if (KeyCode is 0x0D or 0x20)
        {
            TogglePopup();
            return true;
        }
        return false;
    }

    private void TogglePopup()
    {
        if (Host is null)
        {
            return;
        }
        if (DescribeExpanded())
        {
            Host.ClosePopup();
            OpenPopupContent = null;
            return;
        }

        var SnapshotOriginal = SelectedColor;
        var DraftColor = SelectedColor;
        UiColorUtilities.ToHsv(DraftColor, out var Hue, out var Saturation, out var Value);
        var Alpha = DraftColor.A / 255.0f;

        var Theme = Host.Theme;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var DropdownPart = ResolvePartStyle("dropdown");
        var PopupBg = DropdownPart?.Background.HasValue == true && DropdownPart.Background.Value.Kind != UiBrushKind.None
            ? DropdownPart.Background.Value.Color
            : Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var PopupBorder = DropdownPart?.BorderColor ?? Theme.ResolveColor("border.focus", Fallback["border.focus"]);
        var PopupBorderThick = DropdownPart?.BorderThickness ?? 1.0f;
        var PopupCorner = DropdownPart?.CornerRadius ?? 6.0f;
        var PopupShadow = Theme.ResolveColor("shadow.card", new UiColor(0, 0, 0, 150));

        var Container = new VerticalStackWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-popup",
            Gap = 8.0f,
            Padding = UiThickness.All(10.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = PopupBg,
                BorderColor = PopupBorder,
                BorderThickness = PopupBorderThick,
                CornerRadius = PopupCorner,
                Shadow = new UiShadowSpec(0.0f, 4.0f, 10.0f, PopupShadow),
            },
        };

        var SvBox = new CustomPaintWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-sv",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(130.0f),
            },
        };
        var DraggingSv = false;
        void UpdateSv(float Px, float Py)
        {
            var B = SvBox.ArrangedBounds;
            if (B.Width <= 0.0f || B.Height <= 0.0f)
            {
                return;
            }
            Saturation = Math.Clamp((Px - B.X) / B.Width, 0.0f, 1.0f);
            Value = 1.0f - Math.Clamp((Py - B.Y) / B.Height, 0.0f, 1.0f);
            DraftColor = UiColorUtilities.FromHsv(Hue, Saturation, Value, (byte)MathF.Round(Alpha * 255.0f));
            SelectedColor = DraftColor;
            InvalidatePaint();
            SvBox.InvalidatePaint();
            ColorChanged?.Invoke(DraftColor);
        }
        SvBox.PaintCustom += (List, Bounds) =>
        {
            const int Grid = 10;
            var CellW = Bounds.Width / Grid;
            var CellH = Bounds.Height / Grid;
            for (var Row = 0; Row < Grid; Row++)
            {
                var V = 1.0f - (Row + 0.5f) / Grid;
                for (var Col = 0; Col < Grid; Col++)
                {
                    var S = (Col + 0.5f) / Grid;
                    var CellColor = UiColorUtilities.FromHsv(Hue, S, V, 255);
                    List.AddRectFilled(new UiRect(Bounds.X + Col * CellW, Bounds.Y + Row * CellH, CellW + 0.5f, CellH + 0.5f), CellColor);
                }
            }
            var CursorX = Bounds.X + Saturation * Bounds.Width;
            var CursorY = Bounds.Y + (1.0f - Value) * Bounds.Height;
            List.AddRoundedRectBorder(new UiRect(CursorX - 5.0f, CursorY - 5.0f, 10.0f, 10.0f), new UiBorderSpec(2.0f, UiColor.White), UiCornerRadius.All(5.0f));
        };
        SvBox.PointerDownCustom += (Px, Py, Button, Modifiers) =>
        {
            if (Button != 1)
            {
                return false;
            }
            DraggingSv = true;
            Host?.CapturePointer(SvBox);
            UpdateSv(Px, Py);
            return true;
        };
        SvBox.PointerMoveCustom += (Px, Py, Buttons, Modifiers) =>
        {
            if (!DraggingSv)
            {
                return false;
            }
            UpdateSv(Px, Py);
            return true;
        };
        SvBox.PointerUpCustom += (Px, Py, Button, Modifiers) =>
        {
            if (!DraggingSv)
            {
                return false;
            }
            DraggingSv = false;
            Host?.ReleasePointerCapture(SvBox);
            return true;
        };
        Container.AddChild(SvBox);

        var HueSlider = new SliderWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-hue",
            Min = 0.0,
            Max = 360.0,
            Step = 1.0,
            Value = Hue,
            ShowValueText = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(22.0f),
            },
        };
        HueSlider.ValueChanged += NextHue =>
        {
            Hue = (float)NextHue;
            DraftColor = UiColorUtilities.FromHsv(Hue, Saturation, Value, (byte)MathF.Round(Alpha * 255.0f));
            SelectedColor = DraftColor;
            InvalidatePaint();
            SvBox.InvalidatePaint();
            ColorChanged?.Invoke(DraftColor);
        };
        Container.AddChild(HueSlider);

        if (AllowAlpha)
        {
            var AlphaSlider = new SliderWidget
            {
                Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-alpha",
                Min = 0.0,
                Max = 1.0,
                Step = 0.01,
                Value = Alpha,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(22.0f),
                },
            };
            AlphaSlider.ValueChanged += NextAlpha =>
            {
                Alpha = (float)NextAlpha;
                DraftColor = UiColorUtilities.FromHsv(Hue, Saturation, Value, (byte)MathF.Round(Alpha * 255.0f));
                SelectedColor = DraftColor;
                InvalidatePaint();
                ColorChanged?.Invoke(DraftColor);
            };
            Container.AddChild(AlphaSlider);
        }

        var ActionsRow = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };
        var CancelBtn = new ButtonWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-cancel",
            Text = "Cancel",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        CancelBtn.Clicked += () =>
        {
            SelectedColor = SnapshotOriginal;
            Host?.ClosePopup();
            OpenPopupContent = null;
            InvalidatePaint();
            ColorChanged?.Invoke(SnapshotOriginal);
        };
        var ApplyBtn = new ButtonWidget
        {
            Id = (string.IsNullOrEmpty(Id) ? "color-picker" : Id) + "-apply",
            Text = "Apply",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]),
                TextColor = Theme.ResolveColor("text.onAccent", UiColor.White),
            },
        };
        ApplyBtn.Clicked += () =>
        {
            SelectedColor = DraftColor;
            Host?.ClosePopup();
            OpenPopupContent = null;
            InvalidatePaint();
            ColorCommitted?.Invoke(DraftColor);
            if (!string.IsNullOrEmpty(ActionName))
            {
                Host?.RaiseAction(ActionName + UiColorUtilities.ToHex(DraftColor));
            }
        };
        ActionsRow.AddChild(CancelBtn);
        ActionsRow.AddChild(ApplyBtn);
        Container.AddChild(ActionsRow);

        OpenPopupContent = Container;
        Host.OpenPopup(Container, ArrangedBounds);
    }
}

public sealed class TreeViewWidget : UiWidget
{
    private const float RowHeight = 24.0f;
    private readonly List<UiTreeRow> RowList = new();
    private float ScrollYValue;

    public TreeViewWidget() : base("TreeView", "tree")
    {
        Interactive = true;
        Focusable = true;
        Slot = Slot with
        {
            ClipContent = true,
        };
    }

    public event Action<UiTreeRow>? RowSelected;
    public event Action<UiTreeRow>? RowToggled;

    public IReadOnlyList<UiTreeRow> Rows
    {
        get
        {
            return RowList;
        }
    }

    public void SetRows(IReadOnlyList<UiTreeRow> NextRows)
    {
        RowList.Clear();
        RowList.AddRange(NextRows);
        var MaxScroll = MathF.Max(0.0f, RowList.Count * RowHeight - ArrangedBounds.Height);
        ScrollYValue = Math.Clamp(ScrollYValue, 0.0f, MaxScroll);
        InvalidateLayout();
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var MaxDepth = RowList.Count == 0 ? 0 : RowList.Max(Row => Row.Depth);
        return new UiSize(MathF.Max(180.0f, 160.0f + MaxDepth * 16.0f), RowList.Count * RowHeight);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        if (RowList.Count == 0 || ArrangedBounds.Height <= 0.0f)
        {
            return;
        }
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var BaseStyle = ResolveInteractiveStyle();
        var RowPart = BaseStyle.GetPart("row");
        var SelectedRowPart = BaseStyle.GetPart("selectedRow");
        var ChevronPart = BaseStyle.GetPart("chevron");

        var NeedClip = !Slot.ClipContent;
        if (NeedClip)
        {
            DrawList.PushClip(ArrangedBounds);
        }

        var DefaultSelectedBg = BaseStyle.Selected?.Background
            ?? UiBrush.Solid(Theme.ResolveColor("accent.pressed", Fallback["accent.pressed"]).MultiplyAlpha(0.75f));
        var DefaultSelectedBorder = BaseStyle.Selected?.BorderColor ?? UiColor.Transparent;
        var ChevronColor = (ChevronPart?.TextColor ?? ChevronPart?.BorderColor ?? Theme.ResolveColor("text.secondary", Fallback["text.secondary"]))
            .MultiplyAlpha(Appearance.Opacity * (ChevronPart?.Opacity ?? 1.0f));
        var ChevronThickness = Math.Clamp(ChevronPart?.Size ?? 1.5f, 1.0f, 4.0f);

        var FirstIndex = Math.Max(0, (int)MathF.Floor(ScrollYValue / RowHeight));
        var LastIndex = Math.Min(RowList.Count - 1, (int)MathF.Ceiling((ScrollYValue + ArrangedBounds.Height) / RowHeight));
        for (var Index = FirstIndex; Index <= LastIndex; Index++)
        {
            var Row = RowList[Index];
            var Y = ArrangedBounds.Y + Index * RowHeight - ScrollYValue;
            var RowRect = new UiRect(ArrangedBounds.X, Y, ArrangedBounds.Width, RowHeight);
            if (Row.Selected)
            {
                PaintPartBox(
                    DrawList,
                    RowRect,
                    SelectedRowPart,
                    DefaultSelectedBg,
                    DefaultSelectedBorder,
                    0.0f,
                    0.0f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
            else if (RowPart is not null)
            {
                PaintPartBox(
                    DrawList,
                    RowRect,
                    RowPart,
                    UiBrush.None,
                    UiColor.Transparent,
                    0.0f,
                    0.0f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }

            var Indent = 6.0f + Math.Max(0, Row.Depth) * 16.0f;
            if (Row.HasChildren)
            {
                var Cx = ArrangedBounds.X + Indent + 6.0f;
                var Cy = Y + RowHeight * 0.5f;
                if (Row.Expanded)
                {
                    Span<Vector2> Down =
                    [
                        new Vector2(Cx - 3.5f, Cy - 2.0f),
                        new Vector2(Cx, Cy + 2.5f),
                        new Vector2(Cx + 3.5f, Cy - 2.0f),
                    ];
                    DrawList.AddPolyline(Down, ChevronColor, ChevronThickness);
                }
                else
                {
                    Span<Vector2> Right =
                    [
                        new Vector2(Cx - 2.0f, Cy - 3.5f),
                        new Vector2(Cx + 2.5f, Cy),
                        new Vector2(Cx - 2.0f, Cy + 3.5f),
                    ];
                    DrawList.AddPolyline(Right, ChevronColor, ChevronThickness);
                }
            }

            var NameRect = new UiRect(ArrangedBounds.X + Indent + 18.0f, Y, MathF.Max(0.0f, ArrangedBounds.Width - Indent - 24.0f), RowHeight);
            UiColor TextColor;
            if (!Row.Enabled)
            {
                TextColor = Theme.ResolveColor("text.muted", Fallback["text.muted"]);
            }
            else if (Row.Selected)
            {
                TextColor = SelectedRowPart?.TextColor
                    ?? BaseStyle.Selected?.TextColor
                    ?? Theme.ResolveColor("text.primary", Fallback["text.primary"]);
            }
            else
            {
                TextColor = RowPart?.TextColor ?? Appearance.TextColor;
            }
            DrawList.AddText(
                NameRect,
                Row.Name,
                Appearance.FontRole,
                Appearance.FontSize > 0.0f ? Appearance.FontSize : 13.0f,
                TextColor.MultiplyAlpha(Appearance.Opacity),
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);
        }
        if (NeedClip)
        {
            DrawList.PopClip();
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        var Index = (int)MathF.Floor((Y - ArrangedBounds.Y + ScrollYValue) / RowHeight);
        if (Index < 0 || Index >= RowList.Count)
        {
            return false;
        }
        var Row = RowList[Index];
        var ToggleLeft = ArrangedBounds.X + 4.0f + Math.Max(0, Row.Depth) * 16.0f;
        if (Row.HasChildren && X >= ToggleLeft && X <= ToggleLeft + 16.0f)
        {
            RowToggled?.Invoke(Row);
            if (!string.IsNullOrEmpty(Row.ToggleAction))
            {
                Host?.RaiseAction(Row.ToggleAction);
            }
            return true;
        }
        RowSelected?.Invoke(Row);
        if (!string.IsNullOrEmpty(Row.SelectAction))
        {
            Host?.RaiseAction(Row.SelectAction);
        }
        return true;
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        var MaxScroll = MathF.Max(0.0f, RowList.Count * RowHeight - ArrangedBounds.Height);
        if (MaxScroll <= 0.0f)
        {
            return false;
        }
        ScrollYValue = Math.Clamp(ScrollYValue + WheelY * RowHeight * 2.0f, 0.0f, MaxScroll);
        InvalidatePaint();
        return true;
    }
}

public sealed class SlotWidget : UiWidget
{
    public SlotWidget() : base("Slot", "group")
    {
    }

    public string SlotName
    {
        get;
        set;
    } = string.Empty;
    public IUiLayoutPart? MountedPart
    {
        get;
        set;
    }
}

public sealed class UiCompositeWidget : UiWidget
{
    public UiCompositeWidget() : base("WidgetUse", "group")
    {
    }

    public string ComponentAsset
    {
        get;
        set;
    } = string.Empty;
}

public sealed class CustomPaintWidget : UiWidget
{
    public CustomPaintWidget() : base("CustomWidget", "custom")
    {
        Interactive = true;
    }

    public event Action<UiCanvasDrawList, UiRect>? PaintCustom;
    public event Action<UiRect>? CustomPaintRequested;
    public event Func<float, float, uint, uint, bool>? PointerDownCustom;
    public event Func<float, float, uint, uint, bool>? PointerMoveCustom;
    public event Func<float, float, uint, uint, bool>? PointerUpCustom;
    public event Func<float, float, float, float, uint, bool>? WheelCustom;
    public event Func<uint, uint, bool>? KeyDownCustom;
    public event Func<string, bool>? TextInputCustom;

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        PaintCustom?.Invoke(DrawList, ArrangedBounds);
        CustomPaintRequested?.Invoke(ArrangedBounds);
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        return PointerDownCustom?.Invoke(X, Y, Button, Modifiers) ?? false;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        return PointerMoveCustom?.Invoke(X, Y, Buttons, Modifiers) ?? false;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        return PointerUpCustom?.Invoke(X, Y, Button, Modifiers) ?? false;
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        return WheelCustom?.Invoke(X, Y, WheelX, WheelY, Modifiers) ?? false;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        return KeyDownCustom?.Invoke(KeyCode, Modifiers) ?? false;
    }

    internal protected override bool OnTextInput(string Text)
    {
        return TextInputCustom?.Invoke(Text) ?? false;
    }
}

public sealed class ListViewWidget : UiWidget, IUiCommandWidget
{
    private const float DefaultScrollbarWidth = 8.0f;
    private IReadOnlyList<object?> ItemsValue = Array.Empty<object?>();
    private float ItemHeightValue = 32.0f;
    private float GapValue = 2.0f;
    private float ScrollOffsetValue;
    private int SelectedIndexValue = -1;
    private Func<int, object?, UiWidget>? ItemFactoryValue;
    private IReadOnlyList<object?>? MaterializedItemsRef;
    private int MaterializedCount = -1;
    private int MaterializedFirst = -1;
    private int MaterializedLast = -2;
    private Func<int, object?, UiWidget>? MaterializedFactory;
    private float ExtentHeight;
    private bool DraggingThumb;
    private float DragStartY;
    private float DragStartScrollY;
    private int HoveredItemIndex = -1;
    private bool PendingScrollToEnd;
    private long LastClickTicks;
    private int LastClickIndex = -1;

    public ListViewWidget() : base("ListView", "list")
    {
        Interactive = true;
        Focusable = true;
        Slot = Slot with
        {
            ClipContent = true,
        };
    }

    public event Action<int, object?>? ItemInvoked;
    public event Action<int, object?>? ItemDoubleClicked;
    public event Action<int, object?>? SelectionChanged;
    public event Action<object?>? CommandTriggered;

    public Func<object?, string>? CopyTextSelector
    {
        get;
        set;
    }

    public UiThickness Padding
    {
        get;
        set;
    } = UiThickness.All(4.0f);

    public float WheelStep
    {
        get;
        set;
    } = 48.0f;

    public float ItemHeight
    {
        get
        {
            return ItemHeightValue;
        }
        set
        {
            var Clamped = Math.Clamp(value, 14.0f, 512.0f);
            if (MathF.Abs(ItemHeightValue - Clamped) > 0.01f)
            {
                ItemHeightValue = Clamped;
                ForceInvalidateWindow();
            }
        }
    }

    public float Gap
    {
        get
        {
            return GapValue;
        }
        set
        {
            var Clamped = MathF.Max(0.0f, value);
            if (MathF.Abs(GapValue - Clamped) > 0.01f)
            {
                GapValue = Clamped;
                ForceInvalidateWindow();
            }
        }
    }

    public IReadOnlyList<object?> Items
    {
        get
        {
            return ItemsValue;
        }
        set
        {
            ItemsValue = value ?? Array.Empty<object?>();
            if (SelectedIndexValue >= ItemsValue.Count)
            {
                SelectedIndexValue = -1;
                SelectionChanged?.Invoke(-1, null);
            }
            if (HoveredItemIndex >= ItemsValue.Count)
            {
                HoveredItemIndex = -1;
            }
            ForceInvalidateWindow();
        }
    }

    public Func<int, object?, UiWidget>? ItemFactory
    {
        get
        {
            return ItemFactoryValue;
        }
        set
        {
            if (!ReferenceEquals(ItemFactoryValue, value))
            {
                ItemFactoryValue = value;
                ForceInvalidateWindow();
            }
        }
    }

    public float ScrollOffset
    {
        get
        {
            return ScrollOffsetValue;
        }
        set
        {
            UpdateExtentHeight();
            var MaxScroll = MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height);
            var Clamped = Math.Clamp(value, 0.0f, MaxScroll);
            if (MathF.Abs(ScrollOffsetValue - Clamped) > 0.01f)
            {
                ScrollOffsetValue = Clamped;
                InvalidateLayout();
            }
        }
    }

    public int SelectedIndex
    {
        get
        {
            return SelectedIndexValue;
        }
        set
        {
            var Next = value < -1 ? -1 : value;
            if (SelectedIndexValue != Next)
            {
                SelectedIndexValue = Next;
                var Item = Next >= 0 && Next < ItemsValue.Count ? ItemsValue[Next] : null;
                SelectionChanged?.Invoke(Next, Item);
                InvalidatePaint();
            }
        }
    }

    public void RefreshItems()
    {
        ForceInvalidateWindow();
    }

    protected override void OnThemeChanged(UiThemeTokens Theme)
    {
        RefreshItems();
    }

    private float ResolveScrollbarWidth()
    {
        var TrackPart = ResolvePartStyle("scrollbarTrack");
        var ThumbPart = ResolvePartStyle("scrollbarThumb");
        var Size = TrackPart?.Size ?? ThumbPart?.Size ?? DefaultScrollbarWidth;
        return Math.Clamp(Size, 4.0f, 24.0f);
    }

    public void ScrollToEnd()
    {
        PendingScrollToEnd = true;
        UpdateExtentHeight();
        if (ArrangedBounds.Height > 0.0f)
        {
            ScrollOffset = MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height);
        }
        InvalidateLayout();
    }

    public void ScrollIntoView(int Index)
    {
        if (Index < 0 || Index >= ItemsValue.Count)
        {
            return;
        }
        UpdateExtentHeight();
        var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
        var RowTop = Padding.Top + Index * Stride;
        var RowBottom = RowTop + ItemHeightValue;
        var ViewTop = ScrollOffsetValue;
        var ViewBottom = ScrollOffsetValue + MathF.Max(0.0f, ArrangedBounds.Height);
        if (RowTop < ViewTop)
        {
            PendingScrollToEnd = false;
            ScrollOffset = MathF.Max(0.0f, RowTop - Padding.Top);
        }
        else if (RowBottom > ViewBottom && ArrangedBounds.Height > 0.0f)
        {
            PendingScrollToEnd = false;
            ScrollOffset = MathF.Max(0.0f, RowBottom - ArrangedBounds.Height + Padding.Bottom);
        }
    }

    private void UpdateExtentHeight()
    {
        var Count = ItemsValue.Count;
        ExtentHeight = Count == 0
            ? Padding.Vertical
            : Count * ItemHeightValue + Math.Max(0, Count - 1) * GapValue + Padding.Vertical;
    }

    private void ForceInvalidateWindow()
    {
        UpdateExtentHeight();
        MaterializedFirst = -1;
        MaterializedLast = -2;
        MaterializedCount = -1;
        InvalidateLayout();
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var Count = ItemsValue.Count;
        var TotalH = Count == 0
            ? Padding.Vertical
            : Count * ItemHeightValue + Math.Max(0, Count - 1) * GapValue + Padding.Vertical;
        ExtentHeight = TotalH;
        var Width = float.IsFinite(Available.Width) && Available.Width > 0.0f
            ? Available.Width
            : 260.0f;
        var Height = float.IsFinite(Available.Height) && Available.Height > 0.0f
            ? MathF.Min(Available.Height, MathF.Max(ItemHeightValue + Padding.Vertical, TotalH))
            : MathF.Min(320.0f, MathF.Max(ItemHeightValue + Padding.Vertical, TotalH));
        return new UiSize(Width, Height);
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        var Count = ItemsValue.Count;
        var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
        UpdateExtentHeight();
        var MaxScroll = MathF.Max(0.0f, ExtentHeight - Bounds.Height);
        if (PendingScrollToEnd)
        {
            ScrollOffsetValue = MaxScroll;
            PendingScrollToEnd = false;
        }
        else
        {
            ScrollOffsetValue = Math.Clamp(ScrollOffsetValue, 0.0f, MaxScroll);
        }

        var HasVScroll = ExtentHeight > Bounds.Height + 0.5f;
        var BarWidth = ResolveScrollbarWidth();
        var Content = Bounds.Deflate(Padding);
        var RowWidth = MathF.Max(0.0f, Content.Width - (HasVScroll ? BarWidth + 4.0f : 0.0f));
        var InnerClip = Bounds.Intersect(ChildClip);

        if (Count == 0 || RowWidth <= 0.0f)
        {
            if (Children.Count > 0)
            {
                ClearChildren();
            }
            MaterializedFirst = -1;
            MaterializedLast = -2;
            return;
        }

        var ViewStartY = MathF.Max(0.0f, ScrollOffsetValue - Padding.Top);
        var First = Math.Max(0, (int)MathF.Floor(ViewStartY / Stride) - 1);
        var Last = Math.Min(Count - 1, (int)MathF.Ceiling((ViewStartY + Bounds.Height) / Stride) + 1);

        var NeedRebuild =
            !ReferenceEquals(MaterializedItemsRef, ItemsValue) ||
            MaterializedCount != Count ||
            MaterializedFirst != First ||
            MaterializedLast != Last ||
            !ReferenceEquals(MaterializedFactory, ItemFactoryValue) ||
            Children.Count != (Last - First + 1);

        if (NeedRebuild)
        {
            ClearChildren();
            for (var Index = First; Index <= Last; Index++)
            {
                var Item = ItemsValue[Index];
                var RowWidget = CreateRowWidget(Index, Item);
                AddChild(RowWidget);
            }
            MaterializedItemsRef = ItemsValue;
            MaterializedCount = Count;
            MaterializedFirst = First;
            MaterializedLast = Last;
            MaterializedFactory = ItemFactoryValue;
        }

        for (var LocalIdx = 0; LocalIdx < Children.Count; LocalIdx++)
        {
            var ItemIndex = First + LocalIdx;
            var RowWidget = Children[LocalIdx];
            var RowY = Content.Y + ItemIndex * Stride - ScrollOffsetValue;
            RowWidget.Measure(new UiSize(RowWidth, ItemHeightValue));
            RowWidget.ArrangeSlot(new UiRect(Content.X, RowY, RowWidth, ItemHeightValue), InnerClip, true, true);
        }
    }

    private UiWidget CreateRowWidget(int Index, object? Item)
    {
        if (ItemFactoryValue is not null)
        {
            return ItemFactoryValue(Index, Item);
        }
        return new TextWidget
        {
            Text = Convert.ToString(Item, CultureInfo.InvariantCulture) ?? string.Empty,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(ItemHeightValue),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                VerticalAlignment = UiVerticalAlignment.Center,
                TextAlignment = UiTextAlignment.Left,
                Padding = UiThickness.Symmetric(8.0f, 2.0f),
            },
        };
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Appearance = ResolveAppearance();
        PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        if (ItemsValue.Count == 0)
        {
            return;
        }
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var BaseStyle = ResolveInteractiveStyle();
        var RowPart = BaseStyle.GetPart("row");
        var SelectedRowPart = BaseStyle.GetPart("selectedRow");
        var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
        var Content = ArrangedBounds.Deflate(Padding);
        var HasVScroll = ExtentHeight > ArrangedBounds.Height + 0.5f;
        var BarWidth = ResolveScrollbarWidth();
        var RowWidth = MathF.Max(0.0f, Content.Width - (HasVScroll ? BarWidth + 4.0f : 0.0f));

        var DefaultSelectedBrush = BaseStyle.Selected?.Background
            ?? UiBrush.Solid(Theme.ResolveColor("accent.pressed", Fallback["accent.pressed"]).MultiplyAlpha(0.7f));
        var DefaultSelectedBorder = BaseStyle.Selected?.BorderColor ?? UiColor.Transparent;
        var DefaultHoverBrush = BaseStyle.Hovered?.Background
            ?? UiBrush.Solid(Theme.ResolveColor("bg.hover", Fallback["bg.hover"]).MultiplyAlpha(0.55f));
        var DefaultZebraBrush = UiBrush.Solid(Theme.ResolveColor("bg.elevated", Fallback["bg.elevated"]).MultiplyAlpha(0.35f));

        var NeedClip = !Slot.ClipContent;
        if (NeedClip)
        {
            DrawList.PushClip(ArrangedBounds);
        }
        for (var Index = Math.Max(0, MaterializedFirst); Index <= Math.Min(ItemsValue.Count - 1, MaterializedLast); Index++)
        {
            var RowY = Content.Y + Index * Stride - ScrollOffsetValue;
            var RowRect = new UiRect(Content.X, RowY, RowWidth, ItemHeightValue);
            if (Index == SelectedIndexValue)
            {
                PaintPartBox(
                    DrawList,
                    RowRect,
                    SelectedRowPart,
                    DefaultSelectedBrush,
                    DefaultSelectedBorder,
                    0.0f,
                    4.0f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
            else if (Index == HoveredItemIndex)
            {
                var HoverRadius = RowPart?.CornerRadius ?? 4.0f;
                DrawList.AddBrushFilled(
                    RowRect,
                    MultiplyBrushAlpha(DefaultHoverBrush, Appearance.Opacity),
                    UiCornerRadius.All(HoverRadius),
                    Host?.TextureResolver);
                if (BaseStyle.Hovered?.BorderColor.HasValue == true && BaseStyle.Hovered.BorderColor.Value.A > 0)
                {
                    DrawList.AddRoundedRectBorder(
                        RowRect,
                        new UiBorderSpec(1.0f, BaseStyle.Hovered.BorderColor.Value.MultiplyAlpha(Appearance.Opacity)),
                        UiCornerRadius.All(HoverRadius));
                }
            }
            else if (RowPart is not null)
            {
                PaintPartBox(
                    DrawList,
                    RowRect,
                    RowPart,
                    (Index & 1) == 1 ? DefaultZebraBrush : UiBrush.None,
                    UiColor.Transparent,
                    0.0f,
                    4.0f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
            else if ((Index & 1) == 1)
            {
                DrawList.AddBrushFilled(
                    RowRect,
                    MultiplyBrushAlpha(DefaultZebraBrush, Appearance.Opacity),
                    UiCornerRadius.All(4.0f),
                    Host?.TextureResolver);
            }
        }
        if (NeedClip)
        {
            DrawList.PopClip();
        }
    }

    protected override void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
    {
        base.PaintChildren(DrawList, CurrentClip);
        if (ExtentHeight > ArrangedBounds.Height + 0.5f && ArrangedBounds.Height > 16.0f)
        {
            var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
            var Fallback = UiThemeTokens.DefaultDark.Colors;
            var Appearance = ResolveAppearance();
            var TrackPart = ResolvePartStyle("scrollbarTrack");
            var ThumbPart = ResolvePartStyle("scrollbarThumb");
            var BarWidth = ResolveScrollbarWidth();
            var TrackRect = new UiRect(
                ArrangedBounds.Right - BarWidth - 1.0f,
                ArrangedBounds.Y + 2.0f,
                BarWidth,
                ArrangedBounds.Height - 4.0f);
            var DefaultTrackColor = Theme.ResolveColor("bg.input", Fallback["bg.input"]).MultiplyAlpha(0.75f);
            PaintPartBox(
                DrawList,
                TrackRect,
                TrackPart,
                UiBrush.Solid(DefaultTrackColor),
                UiColor.Transparent,
                0.0f,
                BarWidth * 0.5f,
                Appearance.Opacity,
                Host?.TextureResolver);

            var ThumbRect = ComputeThumbRect(TrackRect);
            var DefaultThumbColor = DraggingThumb
                ? Theme.ResolveColor("accent.primary", Fallback["accent.primary"]).MultiplyAlpha(0.92f)
                : Theme.ResolveColor("border.subtle", Fallback["border.subtle"]).MultiplyAlpha(0.88f);
            if (ThumbPart is not null && DraggingThumb && ThumbPart.Background.HasValue)
            {
                var AccentColor = Theme.ResolveColor("accent.primary", Fallback["accent.primary"]);
                var ActiveThumb = ThumbPart with
                {
                    Background = ThumbPart.Background.Value with
                    {
                        Color = UiColorUtilities.Lerp(ThumbPart.Background.Value.Color, AccentColor, 0.35f),
                        EndColor = UiColorUtilities.Lerp(ThumbPart.Background.Value.EndColor, AccentColor, 0.35f),
                    },
                };
                PaintPartBox(
                    DrawList,
                    ThumbRect,
                    ActiveThumb,
                    UiBrush.Solid(DefaultThumbColor),
                    UiColor.Transparent,
                    0.0f,
                    BarWidth * 0.5f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
            else
            {
                PaintPartBox(
                    DrawList,
                    ThumbRect,
                    ThumbPart,
                    UiBrush.Solid(DefaultThumbColor),
                    UiColor.Transparent,
                    0.0f,
                    BarWidth * 0.5f,
                    Appearance.Opacity,
                    Host?.TextureResolver);
            }
        }
    }

    internal protected override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        var MaxScroll = MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height);
        if (MaxScroll <= 0.0f || MathF.Abs(WheelY) <= 0.001f)
        {
            return false;
        }
        PendingScrollToEnd = false;
        ScrollOffset = ScrollOffsetValue + WheelY * WheelStep;
        return true;
    }

    internal protected override void OnHoverChanged(bool IsHovered)
    {
        if (!IsHovered && HoveredItemIndex != -1)
        {
            HoveredItemIndex = -1;
            InvalidatePaint();
        }
    }

    internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (!Enabled || Button != 1)
        {
            return false;
        }
        if (ExtentHeight > ArrangedBounds.Height + 0.5f)
        {
            var BarWidth = ResolveScrollbarWidth();
            var TrackRect = new UiRect(
                ArrangedBounds.Right - BarWidth - 1.0f,
                ArrangedBounds.Y + 2.0f,
                BarWidth,
                ArrangedBounds.Height - 4.0f);
            if (TrackRect.Contains(X, Y))
            {
                PendingScrollToEnd = false;
                var ThumbRect = ComputeThumbRect(TrackRect);
                if (!ThumbRect.Contains(X, Y))
                {
                    var Step = MathF.Max(ItemHeightValue, ArrangedBounds.Height - ItemHeightValue);
                    ScrollOffset = Y < ThumbRect.Y
                        ? ScrollOffsetValue - Step
                        : ScrollOffsetValue + Step;
                    InvalidatePaint();
                    return true;
                }
                DraggingThumb = true;
                DragStartY = Y;
                DragStartScrollY = ScrollOffsetValue;
                Host?.CapturePointer(this);
                InvalidatePaint();
                return true;
            }
        }
        var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
        var LocalY = Y - (ArrangedBounds.Y + Padding.Top) + ScrollOffsetValue;
        var Index = (int)MathF.Floor(LocalY / Stride);
        if (Index < 0 || Index >= ItemsValue.Count)
        {
            return false;
        }
        var NowMs = Environment.TickCount64;
        var IsDoubleClick = Index == LastClickIndex && (NowMs - LastClickTicks) <= 350;
        LastClickIndex = Index;
        LastClickTicks = NowMs;

        SelectedIndex = Index;
        var Item = ItemsValue[Index];
        ItemInvoked?.Invoke(Index, Item);
        if (IsDoubleClick)
        {
            ItemDoubleClicked?.Invoke(Index, Item);
        }
        CommandTriggered?.Invoke(Item);
        if (!string.IsNullOrEmpty(ActionName))
        {
            Host?.RaiseAction(ActionName);
        }
        return true;
    }

    internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (!DraggingThumb)
        {
            var NextHover = -1;
            if (ArrangedBounds.Contains(X, Y) && ItemsValue.Count > 0)
            {
                var BarWidth = ResolveScrollbarWidth();
                var OverScrollbar = ExtentHeight > ArrangedBounds.Height + 0.5f &&
                    X >= ArrangedBounds.Right - BarWidth - 4.0f;
                if (!OverScrollbar)
                {
                    var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
                    var LocalY = Y - (ArrangedBounds.Y + Padding.Top) + ScrollOffsetValue;
                    var Candidate = (int)MathF.Floor(LocalY / Stride);
                    if (Candidate >= 0 && Candidate < ItemsValue.Count)
                    {
                        NextHover = Candidate;
                    }
                }
            }
            if (NextHover != HoveredItemIndex)
            {
                HoveredItemIndex = NextHover;
                InvalidatePaint();
            }
            return false;
        }
        PendingScrollToEnd = false;
        var TrackHeight = MathF.Max(1.0f, ArrangedBounds.Height - 4.0f);
        var MaxScroll = MathF.Max(0.0f, ExtentHeight - ArrangedBounds.Height);
        var ThumbHeight = MathF.Max(20.0f, TrackHeight * (ArrangedBounds.Height / MathF.Max(1.0f, ExtentHeight)));
        var UsableTrack = MathF.Max(1.0f, TrackHeight - ThumbHeight);
        var DeltaY = Y - DragStartY;
        ScrollOffset = DragStartScrollY + (DeltaY / UsableTrack) * MaxScroll;
        return true;
    }

    internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        if (!Enabled || ItemsValue.Count == 0)
        {
            return false;
        }
        var Ctrl = (Modifiers & 1) != 0;
        if (Ctrl && KeyCode == 0x43)
        {
            if (SelectedIndexValue >= 0 && SelectedIndexValue < ItemsValue.Count)
            {
                var Item = ItemsValue[SelectedIndexValue];
                var Text = CopyTextSelector is not null
                    ? CopyTextSelector(Item)
                    : Convert.ToString(Item, CultureInfo.InvariantCulture) ?? string.Empty;
                if (!string.IsNullOrEmpty(Text))
                {
                    UiClipboard.SetText(Text);
                }
            }
            return true;
        }
        if (KeyCode == 0x0D)
        {
            if (SelectedIndexValue >= 0 && SelectedIndexValue < ItemsValue.Count)
            {
                var Item = ItemsValue[SelectedIndexValue];
                ItemInvoked?.Invoke(SelectedIndexValue, Item);
                ItemDoubleClicked?.Invoke(SelectedIndexValue, Item);
                CommandTriggered?.Invoke(Item);
                return true;
            }
            return false;
        }

        var Stride = MathF.Max(1.0f, ItemHeightValue + GapValue);
        var PageRows = Math.Max(1, (int)(ArrangedBounds.Height / Stride) - 1);
        var NextIndex = SelectedIndexValue;
        switch (KeyCode)
        {
            case 0x26:
                NextIndex = SelectedIndexValue <= 0 ? 0 : SelectedIndexValue - 1;
                break;
            case 0x28:
                NextIndex = SelectedIndexValue < 0 ? 0 : Math.Min(ItemsValue.Count - 1, SelectedIndexValue + 1);
                break;
            case 0x21:
                NextIndex = SelectedIndexValue < 0 ? 0 : Math.Max(0, SelectedIndexValue - PageRows);
                break;
            case 0x22:
                NextIndex = SelectedIndexValue < 0 ? 0 : Math.Min(ItemsValue.Count - 1, SelectedIndexValue + PageRows);
                break;
            case 0x24:
                NextIndex = 0;
                break;
            case 0x23:
                NextIndex = ItemsValue.Count - 1;
                break;
            default:
                return false;
        }

        SelectedIndex = NextIndex;
        ScrollIntoView(NextIndex);
        return true;
    }

    internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (!DraggingThumb)
        {
            return false;
        }
        DraggingThumb = false;
        Host?.ReleasePointerCapture(this);
        InvalidatePaint();
        return true;
    }

    internal protected override bool OnPointerCancel()
    {
        DraggingThumb = false;
        return true;
    }

    private UiRect ComputeThumbRect(UiRect TrackRect)
    {
        var Ratio = ArrangedBounds.Height / MathF.Max(1.0f, ExtentHeight);
        var ThumbH = Math.Clamp(TrackRect.Height * Ratio, 20.0f, TrackRect.Height);
        var MaxScroll = MathF.Max(1.0f, ExtentHeight - ArrangedBounds.Height);
        var Travel = TrackRect.Height - ThumbH;
        var Offset = (ScrollOffsetValue / MaxScroll) * Travel;
        return new UiRect(TrackRect.X, TrackRect.Y + Offset, TrackRect.Width, ThumbH);
    }
}
