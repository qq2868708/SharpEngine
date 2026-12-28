using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpEngine.Interop;

namespace SharpEngine.UI;

public sealed unsafe class UiCanvasDrawList
{
    private const int FontAtlasTextureId = -1;
    private const float WhitePixelUv = 1.5f / 2048.0f;

    private readonly record struct CanvasTransform(float OffsetX, float OffsetY, float Scale);

    private readonly List<NativeUiVertex> Vertices = new(1024);
    private readonly List<int> Indices = new(2048);
    private readonly List<NativeUiDrawCommand> Commands = new(64);
    private readonly List<string> ViewportSlots = new();
    private readonly List<Vector2> ScratchOuter = new(64);
    private readonly List<Vector2> ScratchInner = new(64);
    private readonly Stack<UiRect> ClipStack = new();
    private readonly Stack<CanvasTransform> TransformStack = new();
    private readonly Stack<float> OpacityStack = new();

    private CanvasTransform CurrentTransform = new(0.0f, 0.0f, 1.0f);
    private float CurrentOpacity = 1.0f;
    private bool HasActiveCommand;
    private NativeUiDrawCommand ActiveCommand;

    internal void Clear()
    {
        Vertices.Clear();
        Indices.Clear();
        Commands.Clear();
        ViewportSlots.Clear();
        ClipStack.Clear();
        TransformStack.Clear();
        OpacityStack.Clear();
        CurrentTransform = new CanvasTransform(0.0f, 0.0f, 1.0f);
        CurrentOpacity = 1.0f;
        HasActiveCommand = false;
        ActiveCommand = default;
    }

    public void PushOpacity(float Multiplier)
    {
        OpacityStack.Push(CurrentOpacity);
        CurrentOpacity = Math.Clamp(CurrentOpacity * Multiplier, 0.0f, 1.0f);
    }

    public void PopOpacity()
    {
        if (OpacityStack.Count > 0)
        {
            CurrentOpacity = OpacityStack.Pop();
        }
    }

    public void PushTransform(float OffsetX, float OffsetY, float Scale)
    {
        TransformStack.Push(CurrentTransform);
        var ClampedScale = MathF.Max(0.01f, Scale);
        CurrentTransform = new CanvasTransform(
            CurrentTransform.OffsetX + OffsetX * CurrentTransform.Scale,
            CurrentTransform.OffsetY + OffsetY * CurrentTransform.Scale,
            CurrentTransform.Scale * ClampedScale);
    }

    public void PopTransform()
    {
        if (TransformStack.Count > 0)
        {
            CurrentTransform = TransformStack.Pop();
        }
    }

    private UiRect TransformRect(UiRect Rect)
    {
        return new UiRect(
            CurrentTransform.OffsetX + Rect.X * CurrentTransform.Scale,
            CurrentTransform.OffsetY + Rect.Y * CurrentTransform.Scale,
            Rect.Width * CurrentTransform.Scale,
            Rect.Height * CurrentTransform.Scale);
    }

    internal int CommandCount
    {
        get
        {
            return Commands.Count + (HasActiveCommand ? 1 : 0);
        }
    }

    internal int VertexCount
    {
        get
        {
            return Vertices.Count;
        }
    }

    internal int IndexCount
    {
        get
        {
            return Indices.Count;
        }
    }

    public IReadOnlyList<string> EmittedViewportSlots
    {
        get
        {
            return ViewportSlots;
        }
    }

    public bool HasVertexColor(UiColor Color, int Tolerance = 0)
    {
        UiColorUtilities.ToPremultipliedBytes(Color, out var TargetR, out var TargetG, out var TargetB, out var TargetA);
        var ClampedTolerance = Math.Max(0, Tolerance);
        for (var I = 0; I < Vertices.Count; I++)
        {
            var Vertex = Vertices[I];
            if (Math.Abs(Vertex.R - TargetR) <= ClampedTolerance &&
                Math.Abs(Vertex.G - TargetG) <= ClampedTolerance &&
                Math.Abs(Vertex.B - TargetB) <= ClampedTolerance &&
                Math.Abs(Vertex.A - TargetA) <= ClampedTolerance)
            {
                return true;
            }
        }
        return false;
    }

    public bool TryGetViewportSlotBounds(string SlotKind, out UiRect Bounds)
    {
        Bounds = default;
        if (string.IsNullOrEmpty(SlotKind))
        {
            return false;
        }
        for (var I = 0; I < Commands.Count; I++)
        {
            var Command = Commands[I];
            var SlotIndex = Command.ViewportSlotIndex;
            if (SlotIndex >= 0 &&
                SlotIndex < ViewportSlots.Count &&
                string.Equals(ViewportSlots[SlotIndex], SlotKind, StringComparison.Ordinal))
            {
                Bounds = new UiRect(
                    Command.ScissorX,
                    Command.ScissorY,
                    Command.ScissorWidth,
                    Command.ScissorHeight);
                return true;
            }
        }
        return false;
    }

    public void PushClip(UiRect ClipRect)
    {
        var Physical = TransformRect(ClipRect);
        var Effective = ClipStack.Count > 0 ? ClipStack.Peek().Intersect(Physical) : Physical;
        ClipStack.Push(Effective);
    }

    public void PopClip()
    {
        if (ClipStack.Count > 0)
        {
            ClipStack.Pop();
        }
    }

    public void AddViewportSlot(UiRect Bounds, string SlotKind)
    {
        FlushActiveCommand();
        var Physical = TransformRect(Bounds);
        var SlotIndex = ViewportSlots.Count;
        ViewportSlots.Add(SlotKind ?? "scene");
        Commands.Add(new NativeUiDrawCommand
        {
            IndexOffset = 0,
            IndexCount = 0,
            TextureId = 0,
            ScissorEnabled = 0,
            ScissorX = (int)MathF.Floor(Physical.X),
            ScissorY = (int)MathF.Floor(Physical.Y),
            ScissorWidth = Math.Max(0, (int)MathF.Ceiling(Physical.Width)),
            ScissorHeight = Math.Max(0, (int)MathF.Ceiling(Physical.Height)),
            ViewportSlotIndex = SlotIndex,
        });
    }

    public void AddRectFilled(UiRect Rect, UiColor Color)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || Color.A == 0)
        {
            return;
        }
        EnsureDrawCommand(FontAtlasTextureId);
        var BaseVertex = Vertices.Count;
        EmitVertex(Rect.X, Rect.Y, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(Rect.Right, Rect.Y, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(Rect.Right, Rect.Bottom, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(Rect.X, Rect.Bottom, WhitePixelUv, WhitePixelUv, Color);
        AddQuadIndices(BaseVertex);
    }

    public void AddBrushFilled(
        UiRect Rect,
        UiBrush Brush,
        UiCornerRadius Radius,
        Func<string, (int TextureId, int Width, int Height)>? ResolveTexture = null)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || Brush.Kind == UiBrushKind.None)
        {
            return;
        }
        if (Brush.Kind == UiBrushKind.Solid)
        {
            AddRoundedRectFilled(Rect, Brush.Color, Radius);
            return;
        }
        if (Brush.Kind == UiBrushKind.LinearGradient)
        {
            AddLinearGradientFilled(Rect, Brush.Color, Brush.EndColor, Brush.GradientAngleDegrees, Radius);
            return;
        }
        if ((Brush.Kind == UiBrushKind.Image || Brush.Kind == UiBrushKind.NineSlice) && ResolveTexture is not null)
        {
            var Info = ResolveTexture(Brush.ImageAsset);
            if (Info.TextureId > 0)
            {
                if (Brush.Kind == UiBrushKind.NineSlice)
                {
                    AddNineSlice(Rect, Info.TextureId, Info.Width, Info.Height, Brush.NineSliceMargins, Brush.Color);
                }
                else
                {
                    AddImage(Rect, Info.TextureId, Brush.Color);
                }
                return;
            }
        }
        if (Brush.Color.A > 0)
        {
            AddRoundedRectFilled(Rect, Brush.Color, Radius);
        }
    }

    public void AddRoundedRectFilled(UiRect Rect, UiColor Color, UiCornerRadius Radius)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || Color.A == 0)
        {
            return;
        }
        if (Radius.IsZero)
        {
            AddRectFilled(Rect, Color);
            return;
        }
        var HalfMin = MathF.Min(Rect.Width, Rect.Height) * 0.5f;
        var Rtl = Math.Clamp(Radius.TopLeft, 0.0f, HalfMin);
        var Rtr = Math.Clamp(Radius.TopRight, 0.0f, HalfMin);
        var Rbr = Math.Clamp(Radius.BottomRight, 0.0f, HalfMin);
        var Rbl = Math.Clamp(Radius.BottomLeft, 0.0f, HalfMin);

        EnsureDrawCommand(FontAtlasTextureId);
        const int CornerSegments = 6;
        ScratchOuter.Clear();
        AppendCornerArc(ScratchOuter, Rect.X + Rtl, Rect.Y + Rtl, Rtl, MathF.PI, MathF.PI * 1.5f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.Right - Rtr, Rect.Y + Rtr, Rtr, MathF.PI * 1.5f, MathF.PI * 2.0f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.Right - Rbr, Rect.Bottom - Rbr, Rbr, 0.0f, MathF.PI * 0.5f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.X + Rbl, Rect.Bottom - Rbl, Rbl, MathF.PI * 0.5f, MathF.PI, CornerSegments);

        if (ScratchOuter.Count < 3)
        {
            return;
        }

        var CenterX = Rect.X + Rect.Width * 0.5f;
        var CenterY = Rect.Y + Rect.Height * 0.5f;
        var CenterIndex = Vertices.Count;
        EmitVertex(CenterX, CenterY, WhitePixelUv, WhitePixelUv, Color);

        var FirstPerimeter = Vertices.Count;
        for (var I = 0; I < ScratchOuter.Count; I++)
        {
            var Pt = ScratchOuter[I];
            EmitVertex(Pt.X, Pt.Y, WhitePixelUv, WhitePixelUv, Color);
        }

        for (var I = 0; I < ScratchOuter.Count; I++)
        {
            var Next = (I + 1) % ScratchOuter.Count;
            Indices.Add(CenterIndex);
            Indices.Add(FirstPerimeter + I);
            Indices.Add(FirstPerimeter + Next);
            ActiveCommand.IndexCount += 3;
        }
    }

    public void AddLinearGradientFilled(
        UiRect Rect,
        UiColor StartColor,
        UiColor EndColor,
        float AngleDegrees,
        UiCornerRadius Radius)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || (StartColor.A == 0 && EndColor.A == 0))
        {
            return;
        }
        var Radians = AngleDegrees * MathF.PI / 180.0f;
        var Dir = new Vector2(MathF.Cos(Radians), MathF.Sin(Radians));
        UiColor ColorAt(float Nx, float Ny)
        {
            var CenteredX = Nx - 0.5f;
            var CenteredY = Ny - 0.5f;
            var T = CenteredX * Dir.X + CenteredY * Dir.Y + 0.5f;
            return UiColorUtilities.Lerp(StartColor, EndColor, T);
        }

        EnsureDrawCommand(FontAtlasTextureId);
        if (Radius.IsZero)
        {
            var Base = Vertices.Count;
            EmitVertex(Rect.X, Rect.Y, WhitePixelUv, WhitePixelUv, ColorAt(0.0f, 0.0f));
            EmitVertex(Rect.Right, Rect.Y, WhitePixelUv, WhitePixelUv, ColorAt(1.0f, 0.0f));
            EmitVertex(Rect.Right, Rect.Bottom, WhitePixelUv, WhitePixelUv, ColorAt(1.0f, 1.0f));
            EmitVertex(Rect.X, Rect.Bottom, WhitePixelUv, WhitePixelUv, ColorAt(0.0f, 1.0f));
            AddQuadIndices(Base);
            return;
        }

        var HalfMin = MathF.Min(Rect.Width, Rect.Height) * 0.5f;
        var Rtl = Math.Clamp(Radius.TopLeft, 0.0f, HalfMin);
        var Rtr = Math.Clamp(Radius.TopRight, 0.0f, HalfMin);
        var Rbr = Math.Clamp(Radius.BottomRight, 0.0f, HalfMin);
        var Rbl = Math.Clamp(Radius.BottomLeft, 0.0f, HalfMin);

        const int CornerSegments = 6;
        ScratchOuter.Clear();
        AppendCornerArc(ScratchOuter, Rect.X + Rtl, Rect.Y + Rtl, Rtl, MathF.PI, MathF.PI * 1.5f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.Right - Rtr, Rect.Y + Rtr, Rtr, MathF.PI * 1.5f, MathF.PI * 2.0f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.Right - Rbr, Rect.Bottom - Rbr, Rbr, 0.0f, MathF.PI * 0.5f, CornerSegments);
        AppendCornerArc(ScratchOuter, Rect.X + Rbl, Rect.Bottom - Rbl, Rbl, MathF.PI * 0.5f, MathF.PI, CornerSegments);

        if (ScratchOuter.Count < 3)
        {
            return;
        }

        var CenterIndex = Vertices.Count;
        EmitVertex(Rect.X + Rect.Width * 0.5f, Rect.Y + Rect.Height * 0.5f, WhitePixelUv, WhitePixelUv, ColorAt(0.5f, 0.5f));
        var FirstPerimeter = Vertices.Count;
        for (var I = 0; I < ScratchOuter.Count; I++)
        {
            var Pt = ScratchOuter[I];
            var Nx = (Pt.X - Rect.X) / Rect.Width;
            var Ny = (Pt.Y - Rect.Y) / Rect.Height;
            EmitVertex(Pt.X, Pt.Y, WhitePixelUv, WhitePixelUv, ColorAt(Nx, Ny));
        }
        for (var I = 0; I < ScratchOuter.Count; I++)
        {
            var Next = (I + 1) % ScratchOuter.Count;
            Indices.Add(CenterIndex);
            Indices.Add(FirstPerimeter + I);
            Indices.Add(FirstPerimeter + Next);
            ActiveCommand.IndexCount += 3;
        }
    }

    public void AddRoundedRectBorder(UiRect Rect, UiBorderSpec Border, UiCornerRadius Radius)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || Border.Thickness <= 0.0f || Border.Color.A == 0)
        {
            return;
        }
        var T = MathF.Min(Border.Thickness, MathF.Min(Rect.Width, Rect.Height) * 0.5f);
        if (T <= 0.0f)
        {
            return;
        }

        if (Border.Dashed)
        {
            AddDashedBorder(Rect, T, Border.Color, Border.DashLength, Border.GapLength);
            return;
        }

        if (Radius.IsZero)
        {
            AddRectFilled(new UiRect(Rect.X, Rect.Y, Rect.Width, T), Border.Color);
            AddRectFilled(new UiRect(Rect.X, Rect.Bottom - T, Rect.Width, T), Border.Color);
            AddRectFilled(new UiRect(Rect.X, Rect.Y + T, T, MathF.Max(0.0f, Rect.Height - T * 2.0f)), Border.Color);
            AddRectFilled(new UiRect(Rect.Right - T, Rect.Y + T, T, MathF.Max(0.0f, Rect.Height - T * 2.0f)), Border.Color);
            return;
        }

        var HalfMin = MathF.Min(Rect.Width, Rect.Height) * 0.5f;
        var Rtl = Math.Clamp(Radius.TopLeft, 0.0f, HalfMin);
        var Rtr = Math.Clamp(Radius.TopRight, 0.0f, HalfMin);
        var Rbr = Math.Clamp(Radius.BottomRight, 0.0f, HalfMin);
        var Rbl = Math.Clamp(Radius.BottomLeft, 0.0f, HalfMin);

        const int Segments = 6;
        ScratchOuter.Clear();
        AppendCornerArc(ScratchOuter, Rect.X + Rtl, Rect.Y + Rtl, Rtl, MathF.PI, MathF.PI * 1.5f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchOuter, Rect.Right - Rtr, Rect.Y + Rtr, Rtr, MathF.PI * 1.5f, MathF.PI * 2.0f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchOuter, Rect.Right - Rbr, Rect.Bottom - Rbr, Rbr, 0.0f, MathF.PI * 0.5f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchOuter, Rect.X + Rbl, Rect.Bottom - Rbl, Rbl, MathF.PI * 0.5f, MathF.PI, Segments, ForceSegmentCount: true);

        ScratchInner.Clear();
        var InnerRect = new UiRect(Rect.X + T, Rect.Y + T, MathF.Max(0.0f, Rect.Width - T * 2.0f), MathF.Max(0.0f, Rect.Height - T * 2.0f));
        var IHalfMin = MathF.Min(InnerRect.Width, InnerRect.Height) * 0.5f;
        var Irtl = Math.Clamp(MathF.Max(0.0f, Rtl - T), 0.0f, IHalfMin);
        var Irtr = Math.Clamp(MathF.Max(0.0f, Rtr - T), 0.0f, IHalfMin);
        var Irbr = Math.Clamp(MathF.Max(0.0f, Rbr - T), 0.0f, IHalfMin);
        var Irbl = Math.Clamp(MathF.Max(0.0f, Rbl - T), 0.0f, IHalfMin);
        AppendCornerArc(ScratchInner, InnerRect.X + Irtl, InnerRect.Y + Irtl, Irtl, MathF.PI, MathF.PI * 1.5f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchInner, InnerRect.Right - Irtr, InnerRect.Y + Irtr, Irtr, MathF.PI * 1.5f, MathF.PI * 2.0f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchInner, InnerRect.Right - Irbr, InnerRect.Bottom - Irbr, Irbr, 0.0f, MathF.PI * 0.5f, Segments, ForceSegmentCount: true);
        AppendCornerArc(ScratchInner, InnerRect.X + Irbl, InnerRect.Bottom - Irbl, Irbl, MathF.PI * 0.5f, MathF.PI, Segments, ForceSegmentCount: true);

        var Count = Math.Min(ScratchOuter.Count, ScratchInner.Count);
        if (Count < 3)
        {
            return;
        }
        EnsureDrawCommand(FontAtlasTextureId);
        var Base = Vertices.Count;
        for (var I = 0; I < Count; I++)
        {
            EmitVertex(ScratchOuter[I].X, ScratchOuter[I].Y, WhitePixelUv, WhitePixelUv, Border.Color);
            EmitVertex(ScratchInner[I].X, ScratchInner[I].Y, WhitePixelUv, WhitePixelUv, Border.Color);
        }
        for (var I = 0; I < Count; I++)
        {
            var Next = (I + 1) % Count;
            var O0 = Base + I * 2;
            var I0 = O0 + 1;
            var O1 = Base + Next * 2;
            var I1 = O1 + 1;
            Indices.Add(O0);
            Indices.Add(O1);
            Indices.Add(I1);
            Indices.Add(O0);
            Indices.Add(I1);
            Indices.Add(I0);
            ActiveCommand.IndexCount += 6;
        }
    }

    public void AddShadow(UiRect Rect, UiCornerRadius Radius, UiShadowSpec Shadow)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || Shadow.Color.A == 0)
        {
            return;
        }
        if (Shadow.BlurRadius <= 0.0f && Shadow.OffsetX == 0.0f && Shadow.OffsetY == 0.0f)
        {
            return;
        }

        const int Steps = 3;
        var MaxSpread = MathF.Max(1.0f, Shadow.BlurRadius);
        for (var Step = Steps; Step >= 1; Step--)
        {
            var Ratio = Step / (float)Steps;
            var Expand = MaxSpread * Ratio;
            var Weight = (1.0f - Ratio * 0.72f) / Steps;
            var RingColor = Shadow.Color.MultiplyAlpha(Weight * 1.4f);
            var ShadowRect = new UiRect(
                Rect.X + Shadow.OffsetX - Expand,
                Rect.Y + Shadow.OffsetY - Expand,
                Rect.Width + Expand * 2.0f,
                Rect.Height + Expand * 2.0f);
            var RingRadius = Radius.IsZero
                ? UiCornerRadius.Zero
                : new UiCornerRadius(
                    Radius.TopLeft + Expand,
                    Radius.TopRight + Expand,
                    Radius.BottomRight + Expand,
                    Radius.BottomLeft + Expand);
            AddRoundedRectFilled(ShadowRect, RingColor, RingRadius);
        }
    }

    public void AddImage(UiRect Rect, int TextureId, UiColor Tint, UiRect? UvRect = null)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || TextureId <= 0 || Tint.A == 0)
        {
            return;
        }
        var Uv = UvRect ?? new UiRect(0.0f, 0.0f, 1.0f, 1.0f);
        EnsureDrawCommand(TextureId);
        var Base = Vertices.Count;
        EmitVertex(Rect.X, Rect.Y, Uv.X, Uv.Y, Tint);
        EmitVertex(Rect.Right, Rect.Y, Uv.Right, Uv.Y, Tint);
        EmitVertex(Rect.Right, Rect.Bottom, Uv.Right, Uv.Bottom, Tint);
        EmitVertex(Rect.X, Rect.Bottom, Uv.X, Uv.Bottom, Tint);
        AddQuadIndices(Base);
    }

    public void AddNineSlice(
        UiRect Rect,
        int TextureId,
        int TexWidth,
        int TexHeight,
        UiThickness Margins,
        UiColor Tint)
    {
        if (Rect.Width <= 0.0f || Rect.Height <= 0.0f || TextureId <= 0 || TexWidth <= 0 || TexHeight <= 0 || Tint.A == 0)
        {
            return;
        }
        var LeftPx = Math.Clamp(Margins.Left, 0.0f, MathF.Min(Rect.Width * 0.5f, TexWidth * 0.49f));
        var RightPx = Math.Clamp(Margins.Right, 0.0f, MathF.Min(Rect.Width * 0.5f, TexWidth * 0.49f));
        var TopPx = Math.Clamp(Margins.Top, 0.0f, MathF.Min(Rect.Height * 0.5f, TexHeight * 0.49f));
        var BottomPx = Math.Clamp(Margins.Bottom, 0.0f, MathF.Min(Rect.Height * 0.5f, TexHeight * 0.49f));

        Span<float> Xs = [Rect.X, Rect.X + LeftPx, Rect.Right - RightPx, Rect.Right];
        Span<float> Ys = [Rect.Y, Rect.Y + TopPx, Rect.Bottom - BottomPx, Rect.Bottom];
        Span<float> Us = [0.0f, LeftPx / TexWidth, 1.0f - RightPx / TexWidth, 1.0f];
        Span<float> Vs = [0.0f, TopPx / TexHeight, 1.0f - BottomPx / TexHeight, 1.0f];

        EnsureDrawCommand(TextureId);
        for (var Row = 0; Row < 3; Row++)
        {
            for (var Col = 0; Col < 3; Col++)
            {
                var W = Xs[Col + 1] - Xs[Col];
                var H = Ys[Row + 1] - Ys[Row];
                if (W <= 0.0f || H <= 0.0f)
                {
                    continue;
                }
                var Base = Vertices.Count;
                EmitVertex(Xs[Col], Ys[Row], Us[Col], Vs[Row], Tint);
                EmitVertex(Xs[Col + 1], Ys[Row], Us[Col + 1], Vs[Row], Tint);
                EmitVertex(Xs[Col + 1], Ys[Row + 1], Us[Col + 1], Vs[Row + 1], Tint);
                EmitVertex(Xs[Col], Ys[Row + 1], Us[Col], Vs[Row + 1], Tint);
                AddQuadIndices(Base);
            }
        }
    }

    public void AddLine(Vector2 Start, Vector2 End, UiColor Color, float Thickness = 1.0f)
    {
        if (Color.A == 0 || Thickness <= 0.0f)
        {
            return;
        }
        var Delta = End - Start;
        var Length = Delta.Length();
        if (Length <= 0.0001f)
        {
            return;
        }
        var Normal = new Vector2(-Delta.Y, Delta.X) * (Thickness * 0.5f / Length);
        EnsureDrawCommand(FontAtlasTextureId);
        var Base = Vertices.Count;
        EmitVertex(Start.X + Normal.X, Start.Y + Normal.Y, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(End.X + Normal.X, End.Y + Normal.Y, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(End.X - Normal.X, End.Y - Normal.Y, WhitePixelUv, WhitePixelUv, Color);
        EmitVertex(Start.X - Normal.X, Start.Y - Normal.Y, WhitePixelUv, WhitePixelUv, Color);
        AddQuadIndices(Base);
    }

    public void AddCircleFilled(Vector2 Center, float Radius, UiColor Color, int Segments = 0)
    {
        if (!float.IsFinite(Center.X) || !float.IsFinite(Center.Y) || !float.IsFinite(Radius) ||
            Radius <= 0.0f || Color.A == 0)
        {
            return;
        }
        var SegmentCount = Segments > 0
            ? Math.Clamp(Segments, 3, 256)
            : Math.Clamp((int)MathF.Ceiling(2.0f * MathF.PI * Radius * CurrentTransform.Scale / 3.0f), 12, 96);

        EnsureDrawCommand(FontAtlasTextureId);
        var CenterIndex = Vertices.Count;
        EmitVertex(Center.X, Center.Y, WhitePixelUv, WhitePixelUv, Color);

        var FirstRim = Vertices.Count;
        var AngleStep = (2.0f * MathF.PI) / SegmentCount;
        for (var I = 0; I < SegmentCount; I++)
        {
            var Angle = I * AngleStep;
            EmitVertex(
                Center.X + MathF.Cos(Angle) * Radius,
                Center.Y + MathF.Sin(Angle) * Radius,
                WhitePixelUv,
                WhitePixelUv,
                Color);
        }

        for (var I = 0; I < SegmentCount; I++)
        {
            var Next = (I + 1) % SegmentCount;
            Indices.Add(CenterIndex);
            Indices.Add(FirstRim + I);
            Indices.Add(FirstRim + Next);
            ActiveCommand.IndexCount += 3;
        }
    }

    public void AddArcStroke(
        Vector2 Center,
        float Radius,
        float StartAngleDegrees,
        float SweepAngleDegrees,
        float Thickness,
        UiColor Color,
        int Segments = 0,
        bool RoundCaps = false)
    {
        if (!float.IsFinite(Center.X) || !float.IsFinite(Center.Y) ||
            !float.IsFinite(Radius) || !float.IsFinite(StartAngleDegrees) ||
            !float.IsFinite(SweepAngleDegrees) || !float.IsFinite(Thickness) ||
            Radius <= 0.0f || Thickness <= 0.0f || MathF.Abs(SweepAngleDegrees) <= 1e-4f || Color.A == 0)
        {
            return;
        }

        var ClampedSweep = Math.Clamp(SweepAngleDegrees, -360.0f, 360.0f);
        var AbsSweep = MathF.Abs(ClampedSweep);
        var HalfThickness = Thickness * 0.5f;
        var InnerR = MathF.Max(0.0f, Radius - HalfThickness);
        var OuterR = Radius + HalfThickness;
        if (OuterR <= InnerR + 1e-5f)
        {
            return;
        }

        var StartRad = StartAngleDegrees * (MathF.PI / 180.0f);
        var SweepRad = ClampedSweep * (MathF.PI / 180.0f);
        var AbsSweepRad = MathF.Abs(SweepRad);
        var StepCount = Segments > 0
            ? Math.Clamp(Segments, 2, 256)
            : Math.Clamp(
                (int)MathF.Ceiling(OuterR * AbsSweepRad * CurrentTransform.Scale / 3.0f),
                Math.Max(4, (int)MathF.Ceiling(AbsSweep / 15.0f)),
                96);

        EnsureDrawCommand(FontAtlasTextureId);
        if (InnerR <= 1e-5f)
        {
            var CenterIndex = Vertices.Count;
            EmitVertex(Center.X, Center.Y, WhitePixelUv, WhitePixelUv, Color);
            var FirstOuter = Vertices.Count;
            for (var I = 0; I <= StepCount; I++)
            {
                var Angle = StartRad + SweepRad * (I / (float)StepCount);
                EmitVertex(
                    Center.X + MathF.Cos(Angle) * OuterR,
                    Center.Y + MathF.Sin(Angle) * OuterR,
                    WhitePixelUv,
                    WhitePixelUv,
                    Color);
            }
            for (var I = 0; I < StepCount; I++)
            {
                Indices.Add(CenterIndex);
                if (SweepRad >= 0.0f)
                {
                    Indices.Add(FirstOuter + I);
                    Indices.Add(FirstOuter + I + 1);
                }
                else
                {
                    Indices.Add(FirstOuter + I + 1);
                    Indices.Add(FirstOuter + I);
                }
                ActiveCommand.IndexCount += 3;
            }
        }
        else
        {
            var BaseVertex = Vertices.Count;
            for (var I = 0; I <= StepCount; I++)
            {
                var Angle = StartRad + SweepRad * (I / (float)StepCount);
                var Cos = MathF.Cos(Angle);
                var Sin = MathF.Sin(Angle);
                EmitVertex(Center.X + Cos * OuterR, Center.Y + Sin * OuterR, WhitePixelUv, WhitePixelUv, Color);
                EmitVertex(Center.X + Cos * InnerR, Center.Y + Sin * InnerR, WhitePixelUv, WhitePixelUv, Color);
            }

            for (var I = 0; I < StepCount; I++)
            {
                var O0 = BaseVertex + I * 2;
                var I0 = O0 + 1;
                var O1 = O0 + 2;
                var I1 = O0 + 3;
                if (SweepRad >= 0.0f)
                {
                    Indices.Add(O0);
                    Indices.Add(O1);
                    Indices.Add(I1);
                    Indices.Add(O0);
                    Indices.Add(I1);
                    Indices.Add(I0);
                }
                else
                {
                    Indices.Add(O0);
                    Indices.Add(I1);
                    Indices.Add(O1);
                    Indices.Add(O0);
                    Indices.Add(I0);
                    Indices.Add(I1);
                }
                ActiveCommand.IndexCount += 6;
            }
        }

        if (RoundCaps && AbsSweep < 359.5f && HalfThickness > 0.25f)
        {
            var StartCap = new Vector2(Center.X + MathF.Cos(StartRad) * Radius, Center.Y + MathF.Sin(StartRad) * Radius);
            var EndRad = StartRad + SweepRad;
            var EndCap = new Vector2(Center.X + MathF.Cos(EndRad) * Radius, Center.Y + MathF.Sin(EndRad) * Radius);
            AddCircleFilled(StartCap, HalfThickness, Color);
            AddCircleFilled(EndCap, HalfThickness, Color);
        }
    }

    public void AddSectorFilled(
        Vector2 Center,
        float Radius,
        float StartAngleDegrees,
        float SweepAngleDegrees,
        UiColor Color,
        int Segments = 0)
    {
        if (!float.IsFinite(Center.X) || !float.IsFinite(Center.Y) ||
            !float.IsFinite(Radius) || !float.IsFinite(StartAngleDegrees) ||
            !float.IsFinite(SweepAngleDegrees) ||
            Radius <= 0.0f || MathF.Abs(SweepAngleDegrees) <= 1e-4f || Color.A == 0)
        {
            return;
        }
        var AbsSweep = MathF.Abs(SweepAngleDegrees);
        if (AbsSweep >= 359.99f)
        {
            AddCircleFilled(Center, Radius, Color, Segments);
            return;
        }

        var StartRad = StartAngleDegrees * (MathF.PI / 180.0f);
        var SweepRad = SweepAngleDegrees * (MathF.PI / 180.0f);
        var AbsSweepRad = MathF.Abs(SweepRad);
        var StepCount = Segments > 0
            ? Math.Clamp(Segments, 2, 256)
            : Math.Clamp(
                (int)MathF.Ceiling(Radius * AbsSweepRad * CurrentTransform.Scale / 3.0f),
                Math.Max(4, (int)MathF.Ceiling(AbsSweep / 15.0f)),
                96);

        EnsureDrawCommand(FontAtlasTextureId);
        var CenterIndex = Vertices.Count;
        EmitVertex(Center.X, Center.Y, WhitePixelUv, WhitePixelUv, Color);
        var FirstRim = Vertices.Count;
        for (var I = 0; I <= StepCount; I++)
        {
            var Angle = StartRad + SweepRad * (I / (float)StepCount);
            EmitVertex(
                Center.X + MathF.Cos(Angle) * Radius,
                Center.Y + MathF.Sin(Angle) * Radius,
                WhitePixelUv,
                WhitePixelUv,
                Color);
        }

        for (var I = 0; I < StepCount; I++)
        {
            Indices.Add(CenterIndex);
            if (SweepRad >= 0.0f)
            {
                Indices.Add(FirstRim + I);
                Indices.Add(FirstRim + I + 1);
            }
            else
            {
                Indices.Add(FirstRim + I + 1);
                Indices.Add(FirstRim + I);
            }
            ActiveCommand.IndexCount += 3;
        }
    }

    public void AddConvexPolyFilled(ReadOnlySpan<Vector2> Points, UiColor Color)
    {
        if (Points.Length < 3 || Color.A == 0)
        {
            return;
        }
        for (var I = 0; I < Points.Length; I++)
        {
            if (!float.IsFinite(Points[I].X) || !float.IsFinite(Points[I].Y))
            {
                return;
            }
        }
        var P0 = Points[0];
        var HasValidTriangle = false;
        for (var I = 1; I < Points.Length - 1; I++)
        {
            var P1 = Points[I];
            var P2 = Points[I + 1];
            var Cross = (P1.X - P0.X) * (P2.Y - P0.Y) - (P1.Y - P0.Y) * (P2.X - P0.X);
            if (MathF.Abs(Cross) >= 1e-5f)
            {
                HasValidTriangle = true;
                break;
            }
        }
        if (!HasValidTriangle)
        {
            return;
        }

        EnsureDrawCommand(FontAtlasTextureId);
        var BaseVertex = Vertices.Count;
        for (var I = 0; I < Points.Length; I++)
        {
            EmitVertex(Points[I].X, Points[I].Y, WhitePixelUv, WhitePixelUv, Color);
        }

        for (var I = 1; I < Points.Length - 1; I++)
        {
            var P1 = Points[I];
            var P2 = Points[I + 1];
            var Cross = (P1.X - P0.X) * (P2.Y - P0.Y) - (P1.Y - P0.Y) * (P2.X - P0.X);
            if (MathF.Abs(Cross) < 1e-5f)
            {
                continue;
            }
            Indices.Add(BaseVertex);
            if (Cross > 0.0f)
            {
                Indices.Add(BaseVertex + I);
                Indices.Add(BaseVertex + I + 1);
            }
            else
            {
                Indices.Add(BaseVertex + I + 1);
                Indices.Add(BaseVertex + I);
            }
            ActiveCommand.IndexCount += 3;
        }
    }

    public void AddPolyline(ReadOnlySpan<Vector2> Points, UiColor Color, float Thickness = 1.0f, bool Closed = false)
    {
        if (Points.Length < 2 || Color.A == 0)
        {
            return;
        }
        for (var I = 0; I < Points.Length - 1; I++)
        {
            AddLine(Points[I], Points[I + 1], Color, Thickness);
        }
        if (Closed && Points.Length >= 3)
        {
            AddLine(Points[Points.Length - 1], Points[0], Color, Thickness);
        }
    }

    public void AddBezierCubic(
        Vector2 P0,
        Vector2 P1,
        Vector2 P2,
        Vector2 P3,
        UiColor Color,
        float Thickness = 1.5f,
        int Segments = 16)
    {
        var Count = Math.Clamp(Segments, 2, 64);
        var Previous = P0;
        for (var I = 1; I <= Count; I++)
        {
            var T = I / (float)Count;
            var U = 1.0f - T;
            var Point =
                (U * U * U) * P0 +
                (3.0f * U * U * T) * P1 +
                (3.0f * U * T * T) * P2 +
                (T * T * T) * P3;
            AddLine(Previous, Point, Color, Thickness);
            Previous = Point;
        }
    }

    public void AddText(
        UiRect Bounds,
        string Text,
        UiFontRole FontRole,
        float FontSize,
        UiColor Color,
        UiTextAlignment AlignH = UiTextAlignment.Left,
        UiVerticalAlignment AlignV = UiVerticalAlignment.Center,
        UiTextOverflow Overflow = UiTextOverflow.Ellipsis)
    {
        if (string.IsNullOrEmpty(Text) || Bounds.Width <= 0.0f || Bounds.Height <= 0.0f || Color.A == 0)
        {
            return;
        }
        var Font = UiFontEngine.Shared;
        var IsIdentity =
            MathF.Abs(CurrentTransform.Scale - 1.0f) < 0.001f &&
            MathF.Abs(CurrentTransform.OffsetX) < 0.001f &&
            MathF.Abs(CurrentTransform.OffsetY) < 0.001f;
        var DrawBounds = IsIdentity ? Bounds : TransformRect(Bounds);
        var DrawFontSize = IsIdentity
            ? FontSize
            : Math.Clamp(MathF.Round(FontSize * CurrentTransform.Scale * 2.0f) * 0.5f, 6.0f, 192.0f);
        var LayoutWidth = IsIdentity
            ? Bounds.Width
            : DrawBounds.Width + MathF.Max(2.0f, CurrentTransform.Scale * 4.0f);
        var Layout = Font.LayoutText(Text, FontRole, DrawFontSize, LayoutWidth, Overflow);
        if (Layout.Lines.Count == 0)
        {
            return;
        }

        var TotalHeight = Layout.Height;
        var StartY = AlignV switch
        {
            UiVerticalAlignment.Top => DrawBounds.Y,
            UiVerticalAlignment.Bottom => DrawBounds.Bottom - TotalHeight,
            _ => DrawBounds.Y + (DrawBounds.Height - TotalHeight) * 0.5f,
        };

        EnsureDrawCommand(FontAtlasTextureId);
        for (var LineIndex = 0; LineIndex < Layout.Lines.Count; LineIndex++)
        {
            var Line = Layout.Lines[LineIndex];
            var CursorX = AlignH switch
            {
                UiTextAlignment.Center => DrawBounds.X + (DrawBounds.Width - Line.Width) * 0.5f,
                UiTextAlignment.Right => DrawBounds.Right - Line.Width,
                _ => DrawBounds.X,
            };
            var BaselineY = StartY + LineIndex * Layout.LineHeight + Layout.Ascender;

            var Index = Line.StartIndex;
            var LineEnd = Line.StartIndex + Line.Length;
            while (Index < LineEnd)
            {
                var Status = Rune.DecodeFromUtf16(Layout.DisplayText.AsSpan(Index, LineEnd - Index), out var Codepoint, out var Consumed);
                var Step = Math.Max(1, Consumed);
                var Code = Status == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?';
                var Metric = Font.GetGlyph(FontRole, DrawFontSize, Code);
                if (Metric.Width > 0.0f && Metric.Height > 0.0f)
                {
                    var Gx = MathF.Round(CursorX + Metric.BearingX);
                    var Gy = MathF.Round(BaselineY - Metric.BearingY);
                    var Base = Vertices.Count;
                    EmitPhysicalVertex(Gx, Gy, Metric.U0, Metric.V0, Color);
                    EmitPhysicalVertex(Gx + Metric.Width, Gy, Metric.U1, Metric.V0, Color);
                    EmitPhysicalVertex(Gx + Metric.Width, Gy + Metric.Height, Metric.U1, Metric.V1, Color);
                    EmitPhysicalVertex(Gx, Gy + Metric.Height, Metric.U0, Metric.V1, Color);
                    AddQuadIndices(Base);
                }
                CursorX += Metric.AdvanceX;
                Index += Step;
            }
        }
    }

    internal bool PinAndSubmit(string HostId, string SlotId, float Width, float Height)
    {
        FlushActiveCommand();
        if (!NativeUiBridge.HasCanvasApi)
        {
            return false;
        }
        NativeUiBridge.SetViewportSlots(
            HostId,
            SlotId,
            ViewportSlots.Count > 0 ? string.Join('\n', ViewportSlots) : string.Empty);
        var VertexSpan = CollectionsMarshal.AsSpan(Vertices);
        var IndexSpan = CollectionsMarshal.AsSpan(Indices);
        var CommandSpan = CollectionsMarshal.AsSpan(Commands);
        fixed (NativeUiVertex* VertexPtr = VertexSpan)
        fixed (int* IndexPtr = IndexSpan)
        fixed (NativeUiDrawCommand* CommandPtr = CommandSpan)
        {
            var Batch = new NativeUiCanvasBatch
            {
                Vertices = VertexPtr,
                Indices = IndexPtr,
                Commands = CommandPtr,
                VertexCount = Vertices.Count,
                IndexCount = Indices.Count,
                CommandCount = Commands.Count,
                Reserved = 0,
                Width = Width,
                Height = Height,
            };
            return NativeUiBridge.SubmitCanvas(HostId, SlotId, &Batch);
        }
    }

    private void AddDashedBorder(UiRect Rect, float Thickness, UiColor Color, float DashLength, float GapLength)
    {
        var Dash = MathF.Max(2.0f, DashLength);
        var Gap = MathF.Max(1.0f, GapLength);
        var Step = Dash + Gap;

        for (var X = Rect.X; X < Rect.Right; X += Step)
        {
            var W = MathF.Min(Dash, Rect.Right - X);
            AddRectFilled(new UiRect(X, Rect.Y, W, Thickness), Color);
            AddRectFilled(new UiRect(X, Rect.Bottom - Thickness, W, Thickness), Color);
        }
        for (var Y = Rect.Y + Thickness; Y < Rect.Bottom - Thickness; Y += Step)
        {
            var H = MathF.Min(Dash, Rect.Bottom - Thickness - Y);
            if (H > 0.0f)
            {
                AddRectFilled(new UiRect(Rect.X, Y, Thickness, H), Color);
                AddRectFilled(new UiRect(Rect.Right - Thickness, Y, Thickness, H), Color);
            }
        }
    }

    private static void AppendCornerArc(
        List<Vector2> Output,
        float Cx,
        float Cy,
        float Radius,
        float StartAngle,
        float EndAngle,
        int Segments,
        bool ForceSegmentCount = false)
    {
        if (Radius <= 0.01f)
        {
            if (ForceSegmentCount)
            {
                for (var I = 0; I <= Segments; I++)
                {
                    Output.Add(new Vector2(Cx, Cy));
                }
            }
            else
            {
                Output.Add(new Vector2(Cx, Cy));
            }
            return;
        }
        for (var I = 0; I <= Segments; I++)
        {
            var Angle = StartAngle + (EndAngle - StartAngle) * (I / (float)Segments);
            Output.Add(new Vector2(Cx + MathF.Cos(Angle) * Radius, Cy + MathF.Sin(Angle) * Radius));
        }
    }

    private void EnsureDrawCommand(int TextureId)
    {
        var HasClip = ClipStack.Count > 0;
        var Clip = HasClip ? ClipStack.Peek() : default;
        var ScissorEnabled = HasClip ? 1 : 0;
        var ScissorX = HasClip ? (int)MathF.Floor(Clip.X) : 0;
        var ScissorY = HasClip ? (int)MathF.Floor(Clip.Y) : 0;
        var ScissorW = HasClip ? Math.Max(0, (int)MathF.Ceiling(Clip.Width)) : 0;
        var ScissorH = HasClip ? Math.Max(0, (int)MathF.Ceiling(Clip.Height)) : 0;

        if (HasActiveCommand &&
            ActiveCommand.ViewportSlotIndex < 0 &&
            ActiveCommand.TextureId == TextureId &&
            ActiveCommand.ScissorEnabled == ScissorEnabled &&
            (ScissorEnabled == 0 ||
                (ActiveCommand.ScissorX == ScissorX &&
                 ActiveCommand.ScissorY == ScissorY &&
                 ActiveCommand.ScissorWidth == ScissorW &&
                 ActiveCommand.ScissorHeight == ScissorH)))
        {
            return;
        }

        FlushActiveCommand();
        HasActiveCommand = true;
        ActiveCommand = new NativeUiDrawCommand
        {
            IndexOffset = Indices.Count,
            IndexCount = 0,
            TextureId = TextureId,
            ScissorEnabled = ScissorEnabled,
            ScissorX = ScissorX,
            ScissorY = ScissorY,
            ScissorWidth = ScissorW,
            ScissorHeight = ScissorH,
            ViewportSlotIndex = -1,
        };
    }

    private void FlushActiveCommand()
    {
        if (!HasActiveCommand)
        {
            return;
        }
        if (ActiveCommand.IndexCount > 0)
        {
            Commands.Add(ActiveCommand);
        }
        HasActiveCommand = false;
    }

    private void EmitVertex(float X, float Y, float U, float V, UiColor Color)
    {
        var PhysX = CurrentTransform.OffsetX + X * CurrentTransform.Scale;
        var PhysY = CurrentTransform.OffsetY + Y * CurrentTransform.Scale;
        EmitPhysicalVertex(PhysX, PhysY, U, V, Color);
    }

    private void EmitPhysicalVertex(float X, float Y, float U, float V, UiColor Color)
    {
        var EffectiveColor = CurrentOpacity < 0.999f ? Color.MultiplyAlpha(CurrentOpacity) : Color;
        UiColorUtilities.ToPremultipliedBytes(EffectiveColor, out var R, out var G, out var B, out var A);
        Vertices.Add(new NativeUiVertex
        {
            X = X,
            Y = Y,
            U = U,
            V = V,
            R = R,
            G = G,
            B = B,
            A = A,
        });
    }

    private void AddQuadIndices(int BaseVertex)
    {
        Indices.Add(BaseVertex + 0);
        Indices.Add(BaseVertex + 1);
        Indices.Add(BaseVertex + 2);
        Indices.Add(BaseVertex + 0);
        Indices.Add(BaseVertex + 2);
        Indices.Add(BaseVertex + 3);
        ActiveCommand.IndexCount += 6;
    }
}
