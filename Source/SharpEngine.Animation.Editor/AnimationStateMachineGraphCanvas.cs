using System.Globalization;
using System.Numerics;
using SharpEngine.UI;

namespace SharpEngine.Animation;

internal sealed class AnimationStateMachineGraphCanvas
{
    private const float CanvasHeight = 210.0f;
    private const float DefaultCanvasWidth = 760.0f;
    private const float NodeWidth = 136.0f;
    private const float NodeHeight = 52.0f;
    private const float AnyNodeWidth = 64.0f;
    private const float AnyNodeHeight = 32.0f;
    private const float CanvasPadding = 12.0f;
    private const float GridSpacing = 20.0f;

    private static readonly UiColor CanvasBackgroundColor = new(20, 24, 30, 255);
    private static readonly UiColor CanvasBorderColor = new(45, 52, 64, 255);
    private static readonly UiColor GridDotColor = new(44, 52, 64, 150);
    private static readonly UiColor NodeFillColor = new(32, 39, 49, 255);
    private static readonly UiColor NodeHoverFillColor = new(38, 46, 58, 255);
    private static readonly UiColor NodeActiveFillColor = new(29, 51, 50, 255);
    private static readonly UiColor NodeHeaderTintColor = new(40, 48, 60, 255);
    private static readonly UiColor NodeActiveHeaderTintColor = new(35, 72, 66, 255);
    private static readonly UiColor NodeBorderColor = new(66, 78, 96, 255);
    private static readonly UiColor NodeHoverBorderColor = new(102, 132, 168, 255);
    private static readonly UiColor InitialGoldColor = new(228, 176, 109, 255);
    private static readonly UiColor InitialBadgeBgColor = new(66, 52, 30, 255);
    private static readonly UiColor ActiveTealColor = new(108, 199, 175, 255);
    private static readonly UiColor ActiveGlowColor = new(108, 199, 175, 58);
    private static readonly UiColor ActiveEdgeGlowColor = new(108, 199, 175, 72);
    private static readonly UiColor ActiveBadgeBgColor = new(28, 70, 62, 255);
    private static readonly UiColor EdgeNormalColor = new(96, 114, 136, 195);
    private static readonly UiColor EdgeOutgoingColor = new(126, 162, 206, 230);
    private static readonly UiColor AnyNodeFillColor = new(42, 46, 58, 255);
    private static readonly UiColor AnyNodeBorderColor = new(116, 128, 152, 255);
    private static readonly UiColor PrimaryTextColor = new(230, 237, 243, 255);
    private static readonly UiColor MutedTextColor = new(146, 158, 172, 255);
    private static readonly UiColor HintTextColor = new(112, 126, 144, 210);
    private static readonly UiColor NodeShadowColor = new(0, 0, 0, 115);

    private readonly Dictionary<string, Vector2> NodePositions = new(StringComparer.Ordinal);
    private readonly List<string> DrawOrder = [];
    private AnimationStateMachineAsset? CurrentStateMachine;
    private CustomPaintWidget? ActiveCanvas;
    private string? ActiveStateId;
    private string? SourceStateId;
    private string? ActiveTransitionId;
    private bool IsBlending;
    private double BlendWeight;
    private string? DraggingStateId;
    private string? HoveredStateId;
    private Vector2 DragPointerOffset;
    private float LastKnownWidth = DefaultCanvasWidth;

    public bool IsDragging
    {
        get
        {
            return DraggingStateId is not null;
        }
    }

    public CustomPaintWidget BuildWidget()
    {
        var Canvas = new CustomPaintWidget
        {
            Id = "stateMachineNodeCanvas",
            SemanticId = "stateMachineNodeCanvas",
            Interactive = true,
            Focusable = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(CanvasHeight),
                ClipContent = true,
            },
        };
        Canvas.PaintCustom += PaintGraph;
        Canvas.PointerDownCustom += HandlePointerDown;
        Canvas.PointerMoveCustom += HandlePointerMove;
        Canvas.PointerUpCustom += HandlePointerUp;
        Canvas.PointerCancelCustom += HandlePointerCancel;
        Canvas.SemanticChildrenProvider = BuildSemanticChildren;
        Canvas.SemanticTargetResolver = ResolveSemanticTarget;
        ActiveCanvas = Canvas;
        return Canvas;
    }

    public void UpdateState(
        AnimationStateMachineAsset StateMachine,
        string? NextActiveStateId,
        string? NextSourceStateId,
        string? NextActiveTransitionId,
        bool NextIsBlending,
        double NextBlendWeight)
    {
        CurrentStateMachine = StateMachine;
        ActiveStateId = NextActiveStateId;
        SourceStateId = NextSourceStateId;
        ActiveTransitionId = NextActiveTransitionId;
        IsBlending = NextIsBlending;
        BlendWeight = Math.Clamp(NextBlendWeight, 0.0, 1.0);
        SyncNodesForStateMachine(StateMachine, LastKnownWidth, CanvasHeight);
        ActiveCanvas?.InvalidatePaint();
    }

    private void PaintGraph(UiCanvasDrawList DrawList, UiRect Bounds)
    {
        if (Bounds.Width <= 1.0f || Bounds.Height <= 1.0f)
        {
            return;
        }
        if (MathF.Abs(Bounds.Width - LastKnownWidth) > 2.0f)
        {
            LastKnownWidth = Bounds.Width;
        }
        var Graph = CurrentStateMachine;
        if (Graph is not null)
        {
            SyncNodesForStateMachine(Graph, Bounds.Width, Bounds.Height);
            ClampAllNodePositions(Bounds.Width, Bounds.Height);
        }

        DrawList.PushClip(Bounds);
        try
        {
            var Corner = UiCornerRadius.All(4.0f);
            DrawList.AddRoundedRectFilled(Bounds, CanvasBackgroundColor, Corner);
            DrawDotGrid(DrawList, Bounds);

            if (Graph is null || Graph.States.Count == 0)
            {
                DrawList.AddText(
                    Bounds,
                    "No states declared.",
                    UiFontRole.Regular,
                    11.5f,
                    MutedTextColor,
                    UiTextAlignment.Center,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
            }
            else
            {
                var HasAnyState = HasAnyStateTransition(Graph);
                var AnyRect = ComputeAnyNodeRect(Bounds);
                DrawTransitions(DrawList, Bounds, Graph, HasAnyState, AnyRect);
                if (HasAnyState)
                {
                    DrawAnyStateNode(DrawList, AnyRect);
                }
                DrawStateNodes(DrawList, Bounds, Graph);
                DrawLegendOverlay(DrawList, Bounds);
            }

            DrawList.AddRoundedRectBorder(Bounds, new UiBorderSpec(1.0f, CanvasBorderColor), Corner);
        }
        finally
        {
            DrawList.PopClip();
        }
    }

    private static void DrawDotGrid(UiCanvasDrawList DrawList, UiRect Bounds)
    {
        var StartX = Bounds.X + GridSpacing * 0.5f;
        var StartY = Bounds.Y + GridSpacing * 0.5f;
        for (var Y = StartY; Y < Bounds.Bottom - 4.0f; Y += GridSpacing)
        {
            for (var X = StartX; X < Bounds.Right - 4.0f; X += GridSpacing)
            {
                DrawList.AddRectFilled(new UiRect(X, Y, 1.5f, 1.5f), GridDotColor);
            }
        }
    }

    private void DrawTransitions(
        UiCanvasDrawList DrawList,
        UiRect Bounds,
        AnimationStateMachineAsset Graph,
        bool HasAnyState,
        UiRect AnyRect)
    {
        var DirectedPairs = new HashSet<(string From, string To)>();
        for (var Index = 0; Index < Graph.Transitions.Count; Index++)
        {
            var Item = Graph.Transitions[Index];
            DirectedPairs.Add((Item.FromStateId, Item.ToStateId));
        }

        for (var Pass = 0; Pass < 2; Pass++)
        {
            var DrawActivePass = Pass == 1;
            for (var Index = 0; Index < Graph.Transitions.Count; Index++)
            {
                var Transition = Graph.Transitions[Index];
                var IsActiveEdge = IsTransitionActiveBlend(Transition);
                if (IsActiveEdge != DrawActivePass)
                {
                    continue;
                }

                UiRect FromRect;
                if (string.Equals(Transition.FromStateId, AnimationStateMachineAsset.AnyStateId, StringComparison.Ordinal))
                {
                    if (!HasAnyState)
                    {
                        continue;
                    }
                    FromRect = AnyRect;
                }
                else
                {
                    var FoundFrom = TryGetStateRect(Bounds, Transition.FromStateId, out FromRect);
                    if (!FoundFrom)
                    {
                        continue;
                    }
                }

                var FoundTo = TryGetStateRect(Bounds, Transition.ToStateId, out var ToRect);
                if (!FoundTo)
                {
                    continue;
                }

                var IsOutgoingFromActive = !IsBlending &&
                    !string.IsNullOrEmpty(ActiveStateId) &&
                    (string.Equals(Transition.FromStateId, ActiveStateId, StringComparison.Ordinal) ||
                     string.Equals(Transition.FromStateId, AnimationStateMachineAsset.AnyStateId, StringComparison.Ordinal));
                var HasReverse = !string.Equals(Transition.FromStateId, Transition.ToStateId, StringComparison.Ordinal) &&
                    DirectedPairs.Contains((Transition.ToStateId, Transition.FromStateId));

                DrawSingleTransitionEdge(
                    DrawList,
                    FromRect,
                    ToRect,
                    string.Equals(Transition.FromStateId, Transition.ToStateId, StringComparison.Ordinal),
                    HasReverse,
                    IsActiveEdge,
                    IsOutgoingFromActive);
            }
        }
    }

    private void DrawSingleTransitionEdge(
        UiCanvasDrawList DrawList,
        UiRect FromRect,
        UiRect ToRect,
        bool IsSelfLoop,
        bool HasReverse,
        bool IsActiveEdge,
        bool IsOutgoingFromActive)
    {
        Vector2 P0;
        Vector2 P1;
        Vector2 P2;
        Vector2 P3;

        if (IsSelfLoop)
        {
            var CenterX = FromRect.X + FromRect.Width * 0.5f;
            P0 = new Vector2(CenterX - 18.0f, FromRect.Y);
            P3 = new Vector2(CenterX + 18.0f, FromRect.Y);
            P1 = new Vector2(CenterX - 32.0f, FromRect.Y - 34.0f);
            P2 = new Vector2(CenterX + 32.0f, FromRect.Y - 34.0f);
        }
        else
        {
            var FromCenter = new Vector2(FromRect.X + FromRect.Width * 0.5f, FromRect.Y + FromRect.Height * 0.5f);
            var ToCenter = new Vector2(ToRect.X + ToRect.Width * 0.5f, ToRect.Y + ToRect.Height * 0.5f);
            var Delta = ToCenter - FromCenter;
            var Length = MathF.Max(1.0f, Delta.Length());
            var Dir = Delta / Length;
            var Perp = new Vector2(-Dir.Y, Dir.X);
            var Separation = HasReverse ? 14.0f : 0.0f;

            var HorizontalDominant = MathF.Abs(Delta.X) >= MathF.Abs(Delta.Y) * 0.75f;
            if (HorizontalDominant)
            {
                var GoingRight = Delta.X >= 0.0f;
                var StartX = GoingRight ? FromRect.Right : FromRect.X;
                var EndX = GoingRight ? ToRect.X : ToRect.Right;
                var AnchorShift = HasReverse ? (GoingRight ? -9.0f : 9.0f) : 0.0f;
                P0 = new Vector2(StartX, FromCenter.Y + AnchorShift);
                P3 = new Vector2(EndX, ToCenter.Y + AnchorShift);
                var HandleSpan = Math.Clamp(MathF.Abs(P3.X - P0.X) * 0.45f, 32.0f, 120.0f);
                var Sign = GoingRight ? 1.0f : -1.0f;
                P1 = new Vector2(P0.X + Sign * HandleSpan, P0.Y + AnchorShift * 0.6f);
                P2 = new Vector2(P3.X - Sign * HandleSpan, P3.Y + AnchorShift * 0.6f);
            }
            else
            {
                var GoingDown = Delta.Y >= 0.0f;
                var StartY = GoingDown ? FromRect.Bottom : FromRect.Y;
                var EndY = GoingDown ? ToRect.Y : ToRect.Bottom;
                var AnchorShift = HasReverse ? (GoingDown ? 12.0f : -12.0f) : 0.0f;
                P0 = new Vector2(FromCenter.X + AnchorShift, StartY);
                P3 = new Vector2(ToCenter.X + AnchorShift, EndY);
                var HandleSpan = Math.Clamp(MathF.Abs(P3.Y - P0.Y) * 0.48f, 28.0f, 96.0f);
                var Sign = GoingDown ? 1.0f : -1.0f;
                P1 = new Vector2(P0.X + Perp.X * Separation, P0.Y + Sign * HandleSpan);
                P2 = new Vector2(P3.X + Perp.X * Separation, P3.Y - Sign * HandleSpan);
            }
        }

        var EdgeColor = IsActiveEdge
            ? ActiveTealColor
            : (IsOutgoingFromActive ? EdgeOutgoingColor : EdgeNormalColor);
        var EdgeThickness = IsActiveEdge ? 2.4f : (IsOutgoingFromActive ? 1.8f : 1.4f);

        if (IsActiveEdge)
        {
            DrawList.AddBezierCubic(P0, P1, P2, P3, ActiveEdgeGlowColor, 5.5f, 22);
        }
        DrawList.AddBezierCubic(P0, P1, P2, P3, EdgeColor, EdgeThickness, 22);

        var Tangent = EvaluateCubicBezierTangent(P0, P1, P2, P3, 0.98f);
        var TangentLen = Tangent.Length();
        if (TangentLen < 0.001f)
        {
            Tangent = P3 - P0;
            TangentLen = MathF.Max(0.001f, Tangent.Length());
        }
        var Forward = Tangent / TangentLen;
        var Right = new Vector2(-Forward.Y, Forward.X);
        var ArrowLength = IsActiveEdge ? 9.0f : 7.5f;
        var ArrowHalfWidth = IsActiveEdge ? 4.8f : 4.0f;
        var Tip = P3;
        var BaseCenter = Tip - Forward * ArrowLength;
        Span<Vector2> Arrowhead =
        [
            Tip,
            BaseCenter + Right * ArrowHalfWidth,
            BaseCenter - Right * ArrowHalfWidth,
        ];
        DrawList.AddConvexPolyFilled(Arrowhead, EdgeColor);

        if (IsActiveEdge)
        {
            var ProgressT = (float)Math.Clamp(BlendWeight, 0.0, 1.0);
            var MarkerPos = EvaluateCubicBezier(P0, P1, P2, P3, ProgressT);
            DrawList.AddCircleFilled(MarkerPos, 5.2f, ActiveGlowColor, 14);
            DrawList.AddCircleFilled(MarkerPos, 3.0f, ActiveTealColor, 12);
        }
    }

    private void DrawAnyStateNode(UiCanvasDrawList DrawList, UiRect Rect)
    {
        var Radius = UiCornerRadius.All(4.0f);
        DrawList.AddRoundedRectFilled(Rect, AnyNodeFillColor, Radius);
        DrawList.AddRoundedRectBorder(Rect, new UiBorderSpec(1.2f, AnyNodeBorderColor), Radius);
        DrawList.AddText(
            Rect,
            "Any",
            UiFontRole.Bold,
            10.5f,
            PrimaryTextColor,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);
    }

    private void DrawStateNodes(UiCanvasDrawList DrawList, UiRect Bounds, AnimationStateMachineAsset Graph)
    {
        var StatesById = new Dictionary<string, AnimationStateDefinition>(Graph.States.Count, StringComparer.Ordinal);
        for (var Index = 0; Index < Graph.States.Count; Index++)
        {
            var Definition = Graph.States[Index];
            StatesById[Definition.StateId] = Definition;
        }

        for (var Index = 0; Index < DrawOrder.Count; Index++)
        {
            var StateId = DrawOrder[Index];
            var FoundState = StatesById.TryGetValue(StateId, out var State);
            if (!FoundState || State is null)
            {
                continue;
            }
            var FoundRect = TryGetStateRect(Bounds, StateId, out var Rect);
            if (!FoundRect)
            {
                continue;
            }

            var IsInitial = string.Equals(StateId, Graph.InitialStateId, StringComparison.Ordinal);
            var IsActive = string.Equals(StateId, ActiveStateId, StringComparison.Ordinal);
            var IsHovered = string.Equals(StateId, HoveredStateId, StringComparison.Ordinal);
            var IsDragged = string.Equals(StateId, DraggingStateId, StringComparison.Ordinal);
            var Radius = UiCornerRadius.All(5.0f);

            if (IsActive)
            {
                var GlowRect = new UiRect(Rect.X - 3.0f, Rect.Y - 3.0f, Rect.Width + 6.0f, Rect.Height + 6.0f);
                DrawList.AddRoundedRectFilled(GlowRect, ActiveGlowColor, UiCornerRadius.All(7.0f));
            }
            else
            {
                DrawList.AddShadow(Rect, Radius, new UiShadowSpec(0.0f, 2.0f, 4.0f, NodeShadowColor));
            }

            var CardBg = IsActive
                ? NodeActiveFillColor
                : ((IsHovered || IsDragged) ? NodeHoverFillColor : NodeFillColor);
            DrawList.AddRoundedRectFilled(Rect, CardBg, Radius);

            var HeaderRect = new UiRect(Rect.X + 1.0f, Rect.Y + 1.0f, MathF.Max(0.0f, Rect.Width - 2.0f), 22.0f);
            DrawList.AddRoundedRectFilled(
                HeaderRect,
                IsActive ? NodeActiveHeaderTintColor : NodeHeaderTintColor,
                new UiCornerRadius(4.0f, 4.0f, 0.0f, 0.0f));

            UiColor BorderColor;
            float BorderWidth;
            if (IsActive)
            {
                BorderColor = ActiveTealColor;
                BorderWidth = 2.0f;
            }
            else if (IsInitial)
            {
                BorderColor = InitialGoldColor;
                BorderWidth = 2.0f;
            }
            else if (IsHovered || IsDragged)
            {
                BorderColor = NodeHoverBorderColor;
                BorderWidth = 1.5f;
            }
            else
            {
                BorderColor = NodeBorderColor;
                BorderWidth = 1.2f;
            }
            DrawList.AddRoundedRectBorder(Rect, new UiBorderSpec(BorderWidth, BorderColor), Radius);

            var TitleRightReserve = 8.0f;
            if (IsInitial)
            {
                var BadgeRect = new UiRect(Rect.Right - 36.0f, Rect.Y + 4.0f, 30.0f, 14.0f);
                DrawList.AddRoundedRectFilled(BadgeRect, InitialBadgeBgColor, UiCornerRadius.All(3.0f));
                DrawList.AddRoundedRectBorder(BadgeRect, new UiBorderSpec(1.0f, InitialGoldColor), UiCornerRadius.All(3.0f));
                DrawList.AddText(
                    BadgeRect,
                    "INIT",
                    UiFontRole.Bold,
                    8.5f,
                    InitialGoldColor,
                    UiTextAlignment.Center,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
                TitleRightReserve += 34.0f;
            }
            else if (IsActive)
            {
                var BadgeRect = new UiRect(Rect.Right - 36.0f, Rect.Y + 4.0f, 30.0f, 14.0f);
                DrawList.AddRoundedRectFilled(BadgeRect, ActiveBadgeBgColor, UiCornerRadius.All(3.0f));
                DrawList.AddRoundedRectBorder(BadgeRect, new UiBorderSpec(1.0f, ActiveTealColor), UiCornerRadius.All(3.0f));
                DrawList.AddText(
                    BadgeRect,
                    "LIVE",
                    UiFontRole.Bold,
                    8.5f,
                    ActiveTealColor,
                    UiTextAlignment.Center,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
                TitleRightReserve += 34.0f;
            }

            var TitleRect = new UiRect(
                Rect.X + 8.0f,
                Rect.Y + 2.0f,
                MathF.Max(10.0f, Rect.Width - 8.0f - TitleRightReserve),
                20.0f);
            DrawList.AddText(
                TitleRect,
                State.StateId,
                UiFontRole.Bold,
                11.0f,
                PrimaryTextColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);

            var ClipShort = ShortenClipLabel(State.ClipId);
            var Subtitle = ClipShort + " \u00B7 " +
                State.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "x" +
                (State.Loop ? "" : " \u00B7 once");
            var SubtitleRect = new UiRect(Rect.X + 8.0f, Rect.Y + 26.0f, MathF.Max(10.0f, Rect.Width - 16.0f), 20.0f);
            DrawList.AddText(
                SubtitleRect,
                Subtitle,
                UiFontRole.Regular,
                10.0f,
                MutedTextColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);
        }
    }

    private static void DrawLegendOverlay(UiCanvasDrawList DrawList, UiRect Bounds)
    {
        var LegendRect = new UiRect(Bounds.Right - 224.0f, Bounds.Bottom - 18.0f, 216.0f, 14.0f);
        if (LegendRect.X > Bounds.X + 8.0f)
        {
            DrawList.AddText(
                LegendRect,
                "Gold: Initial \u00B7 Teal: Active \u00B7 Drag nodes",
                UiFontRole.Regular,
                9.5f,
                HintTextColor,
                UiTextAlignment.Right,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }
    }

    private bool HandlePointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        var Canvas = ActiveCanvas;
        if (Canvas is null || Button != 1)
        {
            return false;
        }
        var HitId = HitTestStateNode(Canvas.ArrangedBounds, X, Y);
        if (HitId is null)
        {
            return false;
        }
        var Found = NodePositions.TryGetValue(HitId, out var Position);
        if (!Found)
        {
            return false;
        }
        DraggingStateId = HitId;
        DragPointerOffset = new Vector2(X - (Canvas.ArrangedBounds.X + Position.X), Y - (Canvas.ArrangedBounds.Y + Position.Y));
        PromoteToFront(HitId);
        Canvas.BeginPointerCapture();
        Canvas.InvalidatePaint();
        return true;
    }

    private bool HandlePointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        var Canvas = ActiveCanvas;
        if (Canvas is null)
        {
            return false;
        }
        if (DraggingStateId is not null)
        {
            var RawX = X - Canvas.ArrangedBounds.X - DragPointerOffset.X;
            var RawY = Y - Canvas.ArrangedBounds.Y - DragPointerOffset.Y;
            NodePositions[DraggingStateId] = ClampNodePosition(new Vector2(RawX, RawY), Canvas.ArrangedBounds.Width, Canvas.ArrangedBounds.Height);
            Canvas.InvalidatePaint();
            return true;
        }

        var NextHover = HitTestStateNode(Canvas.ArrangedBounds, X, Y);
        if (!string.Equals(NextHover, HoveredStateId, StringComparison.Ordinal))
        {
            HoveredStateId = NextHover;
            Canvas.InvalidatePaint();
        }
        return false;
    }

    private bool HandlePointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        var Canvas = ActiveCanvas;
        if (Canvas is null || Button != 1 || DraggingStateId is null)
        {
            return false;
        }
        DraggingStateId = null;
        Canvas.EndPointerCapture();
        Canvas.InvalidatePaint();
        return true;
    }

    private void HandlePointerCancel()
    {
        if (DraggingStateId is null)
        {
            return;
        }
        DraggingStateId = null;
        ActiveCanvas?.EndPointerCapture();
        ActiveCanvas?.InvalidatePaint();
    }

    private IReadOnlyList<UiCustomSemanticChild> BuildSemanticChildren(UiRect Bounds)
    {
        var Graph = CurrentStateMachine;
        if (Graph is null || Graph.States.Count == 0)
        {
            return Array.Empty<UiCustomSemanticChild>();
        }
        SyncNodesForStateMachine(Graph, Bounds.Width > 1.0f ? Bounds.Width : LastKnownWidth, Bounds.Height > 1.0f ? Bounds.Height : CanvasHeight);
        var Results = new List<UiCustomSemanticChild>(DrawOrder.Count);
        for (var Index = 0; Index < DrawOrder.Count; Index++)
        {
            var StateId = DrawOrder[Index];
            var FoundRect = TryGetStateRect(Bounds, StateId, out var Rect);
            if (!FoundRect)
            {
                continue;
            }
            var IsActive = string.Equals(StateId, ActiveStateId, StringComparison.Ordinal);
            Results.Add(new UiCustomSemanticChild(
                SemanticId: "stateMachineGraphNode-" + Uri.EscapeDataString(StateId),
                Role: "group",
                Bounds: Rect,
                Text: StateId,
                Value: null,
                Action: null,
                Enabled: true,
                Interactive: true,
                Selected: IsActive));
        }
        return Results;
    }

    private string? ResolveSemanticTarget(UiRect Bounds, float X, float Y)
    {
        if (DraggingStateId is not null)
        {
            return "stateMachineGraphNode-" + Uri.EscapeDataString(DraggingStateId);
        }
        var HitId = HitTestStateNode(Bounds, X, Y);
        if (HitId is null)
        {
            return null;
        }
        return "stateMachineGraphNode-" + Uri.EscapeDataString(HitId);
    }

    private string? HitTestStateNode(UiRect Bounds, float X, float Y)
    {
        for (var Index = DrawOrder.Count - 1; Index >= 0; Index--)
        {
            var StateId = DrawOrder[Index];
            var FoundRect = TryGetStateRect(Bounds, StateId, out var Rect);
            if (FoundRect && Rect.Contains(X, Y))
            {
                return StateId;
            }
        }
        return null;
    }

    private void SyncNodesForStateMachine(AnimationStateMachineAsset Graph, float CanvasW, float CanvasH)
    {
        var EffectiveWidth = CanvasW > 80.0f ? CanvasW : DefaultCanvasWidth;
        var EffectiveHeight = CanvasH > 80.0f ? CanvasH : CanvasHeight;
        var ValidIds = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < Graph.States.Count; Index++)
        {
            ValidIds.Add(Graph.States[Index].StateId);
        }

        var RemovedIds = new List<string>();
        foreach (var Key in NodePositions.Keys)
        {
            if (!ValidIds.Contains(Key))
            {
                RemovedIds.Add(Key);
            }
        }
        for (var Index = 0; Index < RemovedIds.Count; Index++)
        {
            var Removed = RemovedIds[Index];
            NodePositions.Remove(Removed);
            DrawOrder.Remove(Removed);
            if (string.Equals(DraggingStateId, Removed, StringComparison.Ordinal))
            {
                DraggingStateId = null;
            }
            if (string.Equals(HoveredStateId, Removed, StringComparison.Ordinal))
            {
                HoveredStateId = null;
            }
        }

        var LeftReserve = HasAnyStateTransition(Graph) ? AnyNodeWidth + 32.0f : CanvasPadding + 12.0f;
        var StateCount = Graph.States.Count;
        for (var Index = 0; Index < StateCount; Index++)
        {
            var StateId = Graph.States[Index].StateId;
            if (!NodePositions.ContainsKey(StateId))
            {
                NodePositions[StateId] = ComputeDefaultNodePosition(Index, StateCount, LeftReserve, EffectiveWidth, EffectiveHeight);
                DrawOrder.Add(StateId);
            }
        }
    }

    private static Vector2 ComputeDefaultNodePosition(
        int Index,
        int Count,
        float LeftReserve,
        float CanvasW,
        float CanvasH)
    {
        var RightLimit = MathF.Max(LeftReserve + NodeWidth, CanvasW - CanvasPadding - NodeWidth - 12.0f);
        var UsableWidth = MathF.Max(0.0f, RightLimit - LeftReserve);
        if (Count <= 1)
        {
            return ClampNodePosition(
                new Vector2(LeftReserve + UsableWidth * 0.5f, (CanvasH - NodeHeight) * 0.5f),
                CanvasW,
                CanvasH);
        }
        if (Count == 2)
        {
            var Step = MathF.Min(280.0f, UsableWidth);
            var StartX = LeftReserve + (UsableWidth - Step) * 0.5f;
            var CenterY = (CanvasH - NodeHeight) * 0.5f - 4.0f;
            return ClampNodePosition(new Vector2(StartX + Index * Step, CenterY), CanvasW, CanvasH);
        }
        if (Count <= 4)
        {
            var Fraction = Index / (float)(Count - 1);
            var PosX = LeftReserve + Fraction * UsableWidth;
            var PosY = (Index & 1) == 0 ? 28.0f : MathF.Max(92.0f, CanvasH - NodeHeight - 28.0f);
            return ClampNodePosition(new Vector2(PosX, PosY), CanvasW, CanvasH);
        }
        var Columns = (Count + 1) / 2;
        var Row = Index / Columns;
        var Col = Index % Columns;
        var ColFraction = Columns <= 1 ? 0.5f : Col / (float)(Columns - 1);
        var MultiX = LeftReserve + ColFraction * UsableWidth;
        var MultiY = Row == 0 ? 22.0f : MathF.Max(88.0f, CanvasH - NodeHeight - 24.0f);
        return ClampNodePosition(new Vector2(MultiX, MultiY), CanvasW, CanvasH);
    }

    private void ClampAllNodePositions(float CanvasW, float CanvasH)
    {
        for (var Index = 0; Index < DrawOrder.Count; Index++)
        {
            var StateId = DrawOrder[Index];
            var Found = NodePositions.TryGetValue(StateId, out var Position);
            if (Found)
            {
                NodePositions[StateId] = ClampNodePosition(Position, CanvasW, CanvasH);
            }
        }
    }

    private static Vector2 ClampNodePosition(Vector2 Candidate, float CanvasW, float CanvasH)
    {
        var MaxX = MathF.Max(CanvasPadding, CanvasW - NodeWidth - CanvasPadding);
        var MaxY = MathF.Max(CanvasPadding, CanvasH - NodeHeight - CanvasPadding);
        return new Vector2(
            Math.Clamp(Candidate.X, CanvasPadding, MaxX),
            Math.Clamp(Candidate.Y, CanvasPadding, MaxY));
    }

    private bool TryGetStateRect(UiRect Bounds, string StateId, out UiRect Rect)
    {
        var Found = NodePositions.TryGetValue(StateId, out var Position);
        if (!Found)
        {
            Rect = default;
            return false;
        }
        Rect = new UiRect(Bounds.X + Position.X, Bounds.Y + Position.Y, NodeWidth, NodeHeight);
        return true;
    }

    private static UiRect ComputeAnyNodeRect(UiRect Bounds)
    {
        return new UiRect(
            Bounds.X + CanvasPadding,
            Bounds.Y + (Bounds.Height - AnyNodeHeight) * 0.5f,
            AnyNodeWidth,
            AnyNodeHeight);
    }

    private static bool HasAnyStateTransition(AnimationStateMachineAsset Graph)
    {
        for (var Index = 0; Index < Graph.Transitions.Count; Index++)
        {
            if (string.Equals(Graph.Transitions[Index].FromStateId, AnimationStateMachineAsset.AnyStateId, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsTransitionActiveBlend(AnimationTransitionDefinition Transition)
    {
        if (!IsBlending)
        {
            return false;
        }
        if (!string.IsNullOrEmpty(ActiveTransitionId))
        {
            return string.Equals(Transition.TransitionId, ActiveTransitionId, StringComparison.Ordinal);
        }
        return !string.IsNullOrEmpty(SourceStateId) &&
            !string.IsNullOrEmpty(ActiveStateId) &&
            string.Equals(Transition.FromStateId, SourceStateId, StringComparison.Ordinal) &&
            string.Equals(Transition.ToStateId, ActiveStateId, StringComparison.Ordinal);
    }

    private void PromoteToFront(string StateId)
    {
        var Index = DrawOrder.IndexOf(StateId);
        if (Index >= 0 && Index < DrawOrder.Count - 1)
        {
            DrawOrder.RemoveAt(Index);
            DrawOrder.Add(StateId);
        }
    }

    private static Vector2 EvaluateCubicBezier(Vector2 P0, Vector2 P1, Vector2 P2, Vector2 P3, float T)
    {
        var U = 1.0f - T;
        return (U * U * U) * P0 +
            (3.0f * U * U * T) * P1 +
            (3.0f * U * T * T) * P2 +
            (T * T * T) * P3;
    }

    private static Vector2 EvaluateCubicBezierTangent(Vector2 P0, Vector2 P1, Vector2 P2, Vector2 P3, float T)
    {
        var U = 1.0f - T;
        return 3.0f * U * U * (P1 - P0) +
            6.0f * U * T * (P2 - P1) +
            3.0f * T * T * (P3 - P2);
    }

    private static string ShortenClipLabel(string ClipId)
    {
        if (string.IsNullOrEmpty(ClipId))
        {
            return string.Empty;
        }
        var Slash = ClipId.LastIndexOf('/');
        if (Slash >= 0 && Slash + 1 < ClipId.Length)
        {
            return ClipId[(Slash + 1)..];
        }
        return ClipId;
    }
}
