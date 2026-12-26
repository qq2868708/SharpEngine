using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using SharpEngine.UI;

namespace SharpEngine.Editor.Layout;

public enum RetainedDockDropZone
{
    Center,
    Left,
    Right,
    Top,
    Bottom,
    Detach,
}

public sealed record RetainedDockDropEventArgs(
    string PaneId,
    string SourceHostId,
    string TargetHostId,
    string TargetId,
    RetainedDockDropZone Zone,
    int InsertionIndex);

public sealed record RetainedDockFloatingTearOffEventArgs(
    string PaneId,
    string SourceHostId,
    float PointerX,
    float PointerY);

public sealed class RetainedDockHostWidget : UiWidget
{
    public const float SplitterSize = DockLayoutCalculator.SplitterSize;
    public const float TabBarHeight = 34.0f;
    public const float MinimumRatio = EditorLayoutValidator.MinimumStoredRatio;
    public const float MaximumRatio = EditorLayoutValidator.MaximumStoredRatio;
    public const float DragThresholdPixels = 4.0f;
    public const float EdgeDropZoneFraction = 0.22f;
    public const float SplitPreviewFraction = 0.25f;
    public static readonly UiColor ActiveSplitterColor = new(112, 169, 223, 255);

    private const uint LeftButton = 1;
    private const uint EscapeKeyCode = 0x1B;

    private readonly Dictionary<string, UiWidget> PaneContentCache = new(StringComparer.Ordinal);
    private readonly List<DockTabGroupWidget> AllTabGroups = new();

    private string DockHostIdValue = "main";
    private DockNodeState? RootNodeValue;
    private SplitterDragState? ActiveSplitterDrag;
    private DockDragState? ActiveDockDrag;

    public RetainedDockHostWidget() : base("DockHost", "region")
    {
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
            ClipContent = true,
        };
    }

    public string DockHostId
    {
        get
        {
            return DockHostIdValue;
        }
    }

    public DockNodeState? RootNode
    {
        get
        {
            return RootNodeValue;
        }
    }

    public bool IsSplitterDragging
    {
        get
        {
            return ActiveSplitterDrag is not null;
        }
    }

    public bool IsDockDragging
    {
        get
        {
            return ActiveDockDrag is not null && ActiveDockDrag.Active;
        }
    }

    public Func<string, UiWidget?>? PaneContentFactory
    {
        get;
        set;
    }

    public Func<string, string>? PaneTitleResolver
    {
        get;
        set;
    }

    public Func<string, bool>? PaneCanClose
    {
        get;
        set;
    }

    public Func<string, bool>? PaneCanFloat
    {
        get;
        set;
    }

    public event Action<string, IReadOnlyList<EditorSplitRatio>>? SplitResizeCommitted;
    public event Action<string, string, string>? TabActivated;
    public event Action<string>? PaneCloseRequested;
    public event Action<RetainedDockDropEventArgs>? DockDropRequested;
    public event Action<RetainedDockFloatingTearOffEventArgs>? FloatingTearOffRequested;

    public void Bind(DockHostState HostState)
    {
        ArgumentNullException.ThrowIfNull(HostState);
        Bind(HostState.Root, HostState.HostId);
    }

    public void Bind(DockNodeState Root, string HostId = "main")
    {
        ArgumentNullException.ThrowIfNull(Root);
        CancelSplitterDrag();
        CancelDockDrag();

        var FocusedTab = Host?.Focused as DockTabButtonWidget;
        var FocusedTabPaneId = FocusedTab is not null && FocusedTab.BelongsTo(this)
            ? FocusedTab.PaneId
            : null;

        DockHostIdValue = string.IsNullOrWhiteSpace(HostId) ? "main" : HostId;
        RootNodeValue = Root;

        DetachCachedPaneWidgets();
        AllTabGroups.Clear();
        ClearChildren();

        var Built = BuildNodeWidget(Root);
        AddChild(Built);
        if (!string.IsNullOrEmpty(FocusedTabPaneId))
        {
            var RestoredTab = FindTabButton(FocusedTabPaneId);
            if (RestoredTab is not null)
            {
                Host?.Focus(RestoredTab);
            }
        }
        InvalidateLayout();
    }

    private DockTabButtonWidget? FindTabButton(string PaneId)
    {
        for (var GroupIndex = 0; GroupIndex < AllTabGroups.Count; GroupIndex++)
        {
            var Tabs = AllTabGroups[GroupIndex].Tabs;
            for (var TabIndex = 0; TabIndex < Tabs.Count; TabIndex++)
            {
                if (string.Equals(Tabs[TabIndex].PaneId, PaneId, StringComparison.Ordinal))
                {
                    return Tabs[TabIndex];
                }
            }
        }
        return null;
    }

    public UiWidget? GetCachedPaneWidget(string PaneId)
    {
        if (string.IsNullOrEmpty(PaneId))
        {
            return null;
        }
        UiWidget? Widget;
        if (PaneContentCache.TryGetValue(PaneId, out Widget))
        {
            return Widget;
        }
        return null;
    }

    public void InvalidatePaneContent(string? PaneId = null)
    {
        if (string.IsNullOrEmpty(PaneId))
        {
            DetachCachedPaneWidgets();
            PaneContentCache.Clear();
            InvalidateLayout();
            return;
        }
        UiWidget? Cached;
        if (PaneContentCache.TryGetValue(PaneId, out Cached))
        {
            if (Cached.Parent is not null)
            {
                Cached.Parent.RemoveChild(Cached);
            }
            PaneContentCache.Remove(PaneId);
            InvalidateLayout();
        }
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
        for (var I = 0; I < Children.Count; I++)
        {
            Children[I].Arrange(Bounds, ChildClip);
        }
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var FallbackColors = UiThemeTokens.DefaultDark.Colors;
        var Bg = Theme.ResolveColor("bg.canvas", FallbackColors["bg.canvas"]);
        DrawList.AddRectFilled(ArrangedBounds, Bg);
    }

    protected override void PaintChildren(UiCanvasDrawList DrawList, UiRect CurrentClip)
    {
        base.PaintChildren(DrawList, CurrentClip);
        PaintDockDragOverlay(DrawList);
    }

    internal protected override string? DescribeInteractionJson()
    {
        if (ActiveSplitterDrag is not null)
        {
            return BuildSplitterInteractionJson(ActiveSplitterDrag);
        }
        if (ActiveDockDrag is not null && (ActiveDockDrag.Pending || ActiveDockDrag.Active))
        {
            return BuildDockDragInteractionJson(ActiveDockDrag);
        }
        return null;
    }

    private UiWidget BuildNodeWidget(DockNodeState Node)
    {
        if (Node.Kind == DockNodeKind.Split && Node.First is not null && Node.Second is not null)
        {
            var Orientation = Node.Orientation ?? DockSplitOrientation.Horizontal;
            var CommittedRatio = Math.Clamp(Node.Ratio ?? 0.5f, MinimumRatio, MaximumRatio);
            var FirstWidget = BuildNodeWidget(Node.First);
            var SecondWidget = BuildNodeWidget(Node.Second);
            return new DockSplitWidget(this, Node.NodeId, Orientation, CommittedRatio, FirstWidget, SecondWidget);
        }

        var Group = Node.TabGroup ?? new DockTabGroupState
        {
            GroupId = Node.NodeId + ".tabs",
            ActivePaneId = string.Empty,
            Panes = [],
        };
        var GroupWidget = new DockTabGroupWidget(this, Node.NodeId, Group);
        AllTabGroups.Add(GroupWidget);
        return GroupWidget;
    }

    private void DetachCachedPaneWidgets()
    {
        foreach (var Pair in PaneContentCache)
        {
            var Cached = Pair.Value;
            if (Cached.Parent is not null)
            {
                Cached.Parent.RemoveChild(Cached);
            }
        }
    }

    private UiWidget? ResolvePaneContent(string PaneId)
    {
        if (string.IsNullOrEmpty(PaneId))
        {
            return null;
        }
        UiWidget? Cached;
        if (PaneContentCache.TryGetValue(PaneId, out Cached))
        {
            return Cached;
        }
        var Factory = PaneContentFactory;
        if (Factory is null)
        {
            return null;
        }
        var Created = Factory.Invoke(PaneId);
        if (Created is not null)
        {
            PaneContentCache[PaneId] = Created;
        }
        return Created;
    }

    private string ResolvePaneTitle(string PaneId)
    {
        var Resolver = PaneTitleResolver;
        if (Resolver is not null)
        {
            var CustomTitle = Resolver.Invoke(PaneId);
            if (!string.IsNullOrWhiteSpace(CustomTitle))
            {
                return CustomTitle;
            }
        }
        return EditorDockMarkup.PaneLabel(PaneId, "Viewport");
    }

    private bool ResolvePaneCanClose(string PaneId)
    {
        var Callback = PaneCanClose;
        if (Callback is not null)
        {
            return Callback.Invoke(PaneId);
        }
        return !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal);
    }

    private bool ResolvePaneCanFloat(string PaneId)
    {
        var Callback = PaneCanFloat;
        if (Callback is not null)
        {
            return Callback.Invoke(PaneId);
        }
        return !string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal);
    }

    private string ResolveEffectiveHostId(string HostId)
    {
        if (!string.IsNullOrWhiteSpace(HostId))
        {
            return HostId;
        }
        return DockHostIdValue;
    }

    private void RequestActivateTab(string GroupId, string PaneId)
    {
        TabActivated?.Invoke(DockHostIdValue, GroupId, PaneId);
        Host?.RaiseAction("editor.dock-activate:" + DockHostIdValue + ":" + GroupId + ":" + PaneId);
    }

    private void RequestClosePane(string PaneId)
    {
        PaneCloseRequested?.Invoke(PaneId);
        Host?.RaiseAction("editor.dock-close:" + PaneId);
    }

    private bool BeginSplitterDrag(
        DockSplitWidget RootSplit,
        DockSplitterHandleWidget Handle,
        float PointerX,
        float PointerY)
    {
        CancelDockDrag();
        CancelSplitterDrag();

        var IsHorizontal = RootSplit.Orientation == DockSplitOrientation.Horizontal;
        var AxisStart = IsHorizontal ? RootSplit.ArrangedBounds.X : RootSplit.ArrangedBounds.Y;
        var AxisExtent = IsHorizontal ? RootSplit.ArrangedBounds.Width : RootSplit.ArrangedBounds.Height;
        var AxisEnd = AxisStart + AxisExtent;
        var Usable = AxisExtent - SplitterSize;
        if (Usable <= 0.0f)
        {
            return false;
        }

        var InitialBoundary = AxisStart + Usable * RootSplit.CommittedRatio;
        var PointerCoordinate = IsHorizontal ? PointerX : PointerY;
        var State = new SplitterDragState
        {
            RootSplit = RootSplit,
            Handle = Handle,
            Orientation = RootSplit.Orientation,
            AxisStart = AxisStart,
            AxisEnd = AxisEnd,
            InitialRatio = RootSplit.CommittedRatio,
            InitialBoundary = InitialBoundary,
            PreviewRatio = RootSplit.CommittedRatio,
            PreviewBoundary = InitialBoundary,
            PointerOffset = PointerCoordinate - InitialBoundary,
        };

        CollectSplitterPreviewNodes(RootSplit, State);
        if (State.PreviewNodes.Count == 0)
        {
            return false;
        }

        CalculateSplitterPreviewBounds(State);
        ActiveSplitterDrag = State;
        Handle.IsDragging = true;
        Host?.CapturePointer(Handle);
        InvalidatePaint();
        return true;
    }

    private void CollectSplitterPreviewNodes(DockSplitWidget? Split, SplitterDragState State)
    {
        if (Split is null)
        {
            return;
        }
        var TargetHorizontal = State.Orientation == DockSplitOrientation.Horizontal;
        var Start = TargetHorizontal ? Split.ArrangedBounds.X : Split.ArrangedBounds.Y;
        var Extent = TargetHorizontal ? Split.ArrangedBounds.Width : Split.ArrangedBounds.Height;
        var Usable = MathF.Max(0.0f, Extent - SplitterSize);
        var Ratio = Split.CommittedRatio;
        var Boundary = Start + Usable * Ratio;

        State.PreviewNodes.Add(new SplitterPreviewNode
        {
            Split = Split,
            InitialRatio = Ratio,
            InitialBoundary = Boundary,
            PreviewRatio = Ratio,
        });

        CollectSplitterPreviewNodes(Split.FirstChild as DockSplitWidget, State);
        CollectSplitterPreviewNodes(Split.SecondChild as DockSplitWidget, State);
    }

    private static SplitterPreviewNode? FindPreviewNode(SplitterDragState State, DockSplitWidget? Split)
    {
        if (Split is null)
        {
            return null;
        }
        for (var I = 0; I < State.PreviewNodes.Count; I++)
        {
            if (ReferenceEquals(State.PreviewNodes[I].Split, Split))
            {
                return State.PreviewNodes[I];
            }
        }
        return null;
    }

    private static bool CanPreserveSplitterPositions(
        SplitterDragState State,
        DockSplitWidget? Split,
        float AxisStart,
        float AxisEnd,
        float TargetBoundary)
    {
        var Node = FindPreviewNode(State, Split);
        if (Node is null || Split is null)
        {
            return true;
        }
        var SameOrientation = Split.Orientation == State.Orientation;
        if (SameOrientation)
        {
            var Usable = AxisEnd - AxisStart - SplitterSize;
            if (Usable <= 0.0f)
            {
                return false;
            }
            var Boundary = ReferenceEquals(Split, State.RootSplit)
                ? TargetBoundary
                : Node.InitialBoundary;
            var Ratio = (Boundary - AxisStart) / Usable;
            if (Ratio < MinimumRatio || Ratio > MaximumRatio)
            {
                return false;
            }
            var FirstOk = CanPreserveSplitterPositions(
                State,
                Split.FirstChild as DockSplitWidget,
                AxisStart,
                Boundary,
                TargetBoundary);
            if (!FirstOk)
            {
                return false;
            }
            return CanPreserveSplitterPositions(
                State,
                Split.SecondChild as DockSplitWidget,
                Boundary + SplitterSize,
                AxisEnd,
                TargetBoundary);
        }

        var OrthoFirstOk = CanPreserveSplitterPositions(
            State,
            Split.FirstChild as DockSplitWidget,
            AxisStart,
            AxisEnd,
            TargetBoundary);
        if (!OrthoFirstOk)
        {
            return false;
        }
        return CanPreserveSplitterPositions(
            State,
            Split.SecondChild as DockSplitWidget,
            AxisStart,
            AxisEnd,
            TargetBoundary);
    }

    private static void CalculateSplitterPreviewBounds(SplitterDragState State)
    {
        var Usable = State.AxisEnd - State.AxisStart - SplitterSize;
        var InitialBoundary = State.InitialBoundary;
        var Minimum = State.AxisStart + Usable * MinimumRatio;
        var Maximum = State.AxisStart + Usable * MaximumRatio;

        if (!CanPreserveSplitterPositions(State, State.RootSplit, State.AxisStart, State.AxisEnd, Minimum))
        {
            var Rejected = Minimum;
            var Accepted = InitialBoundary;
            for (var Iteration = 0; Iteration < 24; Iteration++)
            {
                var Candidate = (Rejected + Accepted) * 0.5f;
                if (CanPreserveSplitterPositions(State, State.RootSplit, State.AxisStart, State.AxisEnd, Candidate))
                {
                    Accepted = Candidate;
                }
                else
                {
                    Rejected = Candidate;
                }
            }
            Minimum = Accepted;
        }

        if (!CanPreserveSplitterPositions(State, State.RootSplit, State.AxisStart, State.AxisEnd, Maximum))
        {
            var Accepted = InitialBoundary;
            var Rejected = Maximum;
            for (var Iteration = 0; Iteration < 24; Iteration++)
            {
                var Candidate = (Accepted + Rejected) * 0.5f;
                if (CanPreserveSplitterPositions(State, State.RootSplit, State.AxisStart, State.AxisEnd, Candidate))
                {
                    Accepted = Candidate;
                }
                else
                {
                    Rejected = Candidate;
                }
            }
            Maximum = Accepted;
        }

        State.MinimumBoundary = Minimum;
        State.MaximumBoundary = Maximum;
    }

    private static void ApplySplitterPreviewTree(
        SplitterDragState State,
        DockSplitWidget? Split,
        float AxisStart,
        float AxisEnd,
        float TargetBoundary)
    {
        var Node = FindPreviewNode(State, Split);
        if (Node is null || Split is null)
        {
            return;
        }
        var SameOrientation = Split.Orientation == State.Orientation;
        if (SameOrientation)
        {
            var Usable = MathF.Max(1.0f, AxisEnd - AxisStart - SplitterSize);
            var RequestedBoundary = ReferenceEquals(Split, State.RootSplit)
                ? TargetBoundary
                : Node.InitialBoundary;
            var ClampedRatio = Math.Clamp((RequestedBoundary - AxisStart) / Usable, MinimumRatio, MaximumRatio);
            Node.PreviewRatio = ClampedRatio;
            Split.PreviewRatio = ClampedRatio;
            var Boundary = AxisStart + Usable * ClampedRatio;
            ApplySplitterPreviewTree(
                State,
                Split.FirstChild as DockSplitWidget,
                AxisStart,
                Boundary,
                TargetBoundary);
            ApplySplitterPreviewTree(
                State,
                Split.SecondChild as DockSplitWidget,
                Boundary + SplitterSize,
                AxisEnd,
                TargetBoundary);
            return;
        }

        Node.PreviewRatio = Node.InitialRatio;
        Split.PreviewRatio = Node.InitialRatio;
        ApplySplitterPreviewTree(
            State,
            Split.FirstChild as DockSplitWidget,
            AxisStart,
            AxisEnd,
            TargetBoundary);
        ApplySplitterPreviewTree(
            State,
            Split.SecondChild as DockSplitWidget,
            AxisStart,
            AxisEnd,
            TargetBoundary);
    }

    private void UpdateSplitterDrag(float PointerX, float PointerY)
    {
        var State = ActiveSplitterDrag;
        if (State is null)
        {
            return;
        }
        var IsHorizontal = State.Orientation == DockSplitOrientation.Horizontal;
        var Coordinate = (IsHorizontal ? PointerX : PointerY) - State.PointerOffset;
        var Usable = State.AxisEnd - State.AxisStart - SplitterSize;
        var Boundary = Math.Clamp(Coordinate, State.MinimumBoundary, State.MaximumBoundary);
        State.PreviewBoundary = Boundary;
        State.PreviewRatio = Usable > 0.0f
            ? Math.Clamp((Boundary - State.AxisStart) / Usable, MinimumRatio, MaximumRatio)
            : State.InitialRatio;

        ApplySplitterPreviewTree(State, State.RootSplit, State.AxisStart, State.AxisEnd, Boundary);
        InvalidateLayout();
    }

    private void FinishSplitterDrag(float PointerX, float PointerY)
    {
        var State = ActiveSplitterDrag;
        if (State is null)
        {
            return;
        }
        UpdateSplitterDrag(PointerX, PointerY);

        var Commits = new List<EditorSplitRatio>();
        var ActionBuilder = new StringBuilder();
        ActionBuilder.Append("editor.dock-resize:").Append(DockHostIdValue).Append(':');
        var First = true;
        for (var I = 0; I < State.PreviewNodes.Count; I++)
        {
            var Node = State.PreviewNodes[I];
            if (Node.Split.Orientation != State.Orientation)
            {
                continue;
            }
            Commits.Add(new EditorSplitRatio(Node.Split.NodeId, Node.PreviewRatio));
            if (!First)
            {
                ActionBuilder.Append(',');
            }
            First = false;
            ActionBuilder.Append(Node.Split.NodeId)
                .Append('=')
                .Append(Node.PreviewRatio.ToString("0.######", CultureInfo.InvariantCulture));
        }

        ClearSplitterPreviewState(State);
        ActiveSplitterDrag = null;
        Host?.ReleasePointerCapture(State.Handle);
        InvalidateLayout();

        if (Commits.Count > 0)
        {
            SplitResizeCommitted?.Invoke(DockHostIdValue, Commits);
            Host?.RaiseAction(ActionBuilder.ToString());
        }
    }

    private bool CancelSplitterDrag()
    {
        var State = ActiveSplitterDrag;
        if (State is null)
        {
            return false;
        }
        ClearSplitterPreviewState(State);
        ActiveSplitterDrag = null;
        Host?.ReleasePointerCapture(State.Handle);
        InvalidateLayout();
        return true;
    }

    private static void ClearSplitterPreviewState(SplitterDragState State)
    {
        for (var I = 0; I < State.PreviewNodes.Count; I++)
        {
            State.PreviewNodes[I].Split.PreviewRatio = null;
        }
        State.Handle.IsDragging = false;
    }

    private void BeginPendingDockDrag(DockTabButtonWidget SourceTab, float PointerX, float PointerY)
    {
        CancelSplitterDrag();
        CancelDockDrag();

        ActiveDockDrag = new DockDragState
        {
            SourceTab = SourceTab,
            PaneId = SourceTab.PaneId,
            SourceGroupId = SourceTab.GroupId,
            Title = SourceTab.Title,
            StartX = PointerX,
            StartY = PointerY,
            PointerX = PointerX,
            PointerY = PointerY,
            Pending = true,
            Active = false,
            InsertionIndex = -1,
        };
        Host?.CapturePointer(SourceTab);
        InvalidatePaint();
    }

    private void UpdateDockDrag(float PointerX, float PointerY)
    {
        var State = ActiveDockDrag;
        if (State is null)
        {
            return;
        }
        State.PointerX = PointerX;
        State.PointerY = PointerY;

        if (State.Pending)
        {
            if (MathF.Abs(PointerX - State.StartX) < DragThresholdPixels &&
                MathF.Abs(PointerY - State.StartY) < DragThresholdPixels)
            {
                return;
            }
            State.Pending = false;
            State.Active = true;
        }

        EvaluateDockDropTarget(State, PointerX, PointerY);
        InvalidatePaint();
    }

    private void EvaluateDockDropTarget(DockDragState State, float PointerX, float PointerY)
    {
        var CanFloat = ResolvePaneCanFloat(State.PaneId);
        State.HasValidZone = false;
        State.TargetGroup = null;
        State.TargetId = string.Empty;
        State.InsertionIndex = -1;
        State.InsertionX = 0.0f;

        if (!ArrangedBounds.Contains(PointerX, PointerY))
        {
            if (CanFloat)
            {
                State.HasValidZone = true;
                State.Zone = RetainedDockDropZone.Detach;
            }
            return;
        }

        var Group = FindTabGroupAt(PointerX, PointerY);
        if (Group is null)
        {
            if (CanFloat)
            {
                State.HasValidZone = true;
                State.Zone = RetainedDockDropZone.Detach;
            }
            return;
        }

        if (Group.TabBarBounds.Contains(PointerX, PointerY))
        {
            State.HasValidZone = true;
            State.Zone = RetainedDockDropZone.Center;
            State.TargetGroup = Group;
            State.TargetId = Group.GroupId;
            State.InsertionIndex = CalculateTabInsertion(Group, PointerX, out var InsertionX);
            State.InsertionX = InsertionX;
            return;
        }

        var Body = Group.BodyBounds;
        var BodyWidth = MathF.Max(1.0f, Body.Width);
        var BodyHeight = MathF.Max(1.0f, Body.Height);
        var NormalizedX = Math.Clamp((PointerX - Body.X) / BodyWidth, 0.0f, 1.0f);
        var NormalizedY = Math.Clamp((PointerY - Body.Y) / BodyHeight, 0.0f, 1.0f);

        var LeftDist = NormalizedX;
        var RightDist = 1.0f - NormalizedX;
        var TopDist = NormalizedY;
        var BottomDist = 1.0f - NormalizedY;

        var MinDist = LeftDist;
        var EdgeZone = RetainedDockDropZone.Left;
        if (RightDist < MinDist)
        {
            MinDist = RightDist;
            EdgeZone = RetainedDockDropZone.Right;
        }
        if (TopDist < MinDist)
        {
            MinDist = TopDist;
            EdgeZone = RetainedDockDropZone.Top;
        }
        if (BottomDist < MinDist)
        {
            MinDist = BottomDist;
            EdgeZone = RetainedDockDropZone.Bottom;
        }

        if (MinDist <= EdgeDropZoneFraction)
        {
            State.HasValidZone = true;
            State.Zone = EdgeZone;
            State.TargetGroup = Group;
            State.TargetId = Group.NodeId;
            return;
        }

        if (CanFloat)
        {
            State.HasValidZone = true;
            State.Zone = RetainedDockDropZone.Detach;
            State.TargetGroup = Group;
        }
    }

    private DockTabGroupWidget? FindTabGroupAt(float X, float Y)
    {
        for (var I = AllTabGroups.Count - 1; I >= 0; I--)
        {
            var Group = AllTabGroups[I];
            if (Group.Visible && Group.ArrangedBounds.Contains(X, Y))
            {
                return Group;
            }
        }
        return null;
    }

    private static int CalculateTabInsertion(
        DockTabGroupWidget Group,
        float PointerX,
        out float InsertionX)
    {
        var Index = 0;
        InsertionX = Group.TabBarBounds.X + 4.0f;
        for (var I = 0; I < Group.Tabs.Count; I++)
        {
            var Tab = Group.Tabs[I];
            var CenterX = Tab.ArrangedBounds.X + Tab.ArrangedBounds.Width * 0.5f;
            if (PointerX < CenterX)
            {
                InsertionX = Tab.ArrangedBounds.X;
                return Index;
            }
            InsertionX = Tab.ArrangedBounds.Right;
            Index++;
        }
        return Index;
    }

    private void FinishDockDrag(float PointerX, float PointerY)
    {
        var State = ActiveDockDrag;
        if (State is null)
        {
            return;
        }

        if (State.Pending)
        {
            ActiveDockDrag = null;
            Host?.ReleasePointerCapture(State.SourceTab);
            InvalidatePaint();
            RequestActivateTab(State.SourceGroupId, State.PaneId);
            return;
        }

        EvaluateDockDropTarget(State, PointerX, PointerY);
        ActiveDockDrag = null;
        Host?.ReleasePointerCapture(State.SourceTab);
        InvalidatePaint();

        if (!State.HasValidZone)
        {
            return;
        }

        if (State.Zone == RetainedDockDropZone.Detach)
        {
            FloatingTearOffRequested?.Invoke(new RetainedDockFloatingTearOffEventArgs(
                State.PaneId,
                DockHostIdValue,
                PointerX,
                PointerY));
            DockDropRequested?.Invoke(new RetainedDockDropEventArgs(
                State.PaneId,
                DockHostIdValue,
                "none",
                "none",
                RetainedDockDropZone.Detach,
                -1));
            Host?.RaiseAction(
                "editor.dock-drop:" + State.PaneId + ":" + DockHostIdValue + ":none:none:detach:-1");
            return;
        }

        var ZoneName = FormatDropZone(State.Zone);
        DockDropRequested?.Invoke(new RetainedDockDropEventArgs(
            State.PaneId,
            DockHostIdValue,
            DockHostIdValue,
            State.TargetId,
            State.Zone,
            State.InsertionIndex));
        Host?.RaiseAction(
            "editor.dock-drop:" + State.PaneId + ":" + DockHostIdValue + ":" + DockHostIdValue + ":" +
            State.TargetId + ":" + ZoneName + ":" + State.InsertionIndex.ToString(CultureInfo.InvariantCulture));
    }

    private bool CancelDockDrag()
    {
        var State = ActiveDockDrag;
        if (State is null)
        {
            return false;
        }
        ActiveDockDrag = null;
        Host?.ReleasePointerCapture(State.SourceTab);
        InvalidatePaint();
        return true;
    }

    private void PaintDockDragOverlay(UiCanvasDrawList DrawList)
    {
        var State = ActiveDockDrag;
        if (State is null || !State.Active)
        {
            return;
        }

        var Group = State.TargetGroup;
        if (Group is not null)
        {
            var Body = Group.BodyBounds;
            if (Body.Width > 2.0f && Body.Height > 2.0f)
            {
                var GuideColor = State.Zone == RetainedDockDropZone.Detach
                    ? new UiColor(112, 169, 223, 180)
                    : new UiColor(112, 169, 223, 145);
                var InsetX = Body.Width * 0.25f;
                var InsetY = Body.Height * 0.25f;

                DrawList.AddLine(
                    new Vector2(Body.X, Body.Y),
                    new Vector2(Body.X + InsetX, Body.Y + InsetY),
                    GuideColor,
                    1.5f);
                DrawList.AddLine(
                    new Vector2(Body.Right, Body.Y),
                    new Vector2(Body.Right - InsetX, Body.Y + InsetY),
                    GuideColor,
                    1.5f);
                DrawList.AddLine(
                    new Vector2(Body.X, Body.Bottom),
                    new Vector2(Body.X + InsetX, Body.Bottom - InsetY),
                    GuideColor,
                    1.5f);
                DrawList.AddLine(
                    new Vector2(Body.Right, Body.Bottom),
                    new Vector2(Body.Right - InsetX, Body.Bottom - InsetY),
                    GuideColor,
                    1.5f);

                var CenterRect = new UiRect(
                    Body.X + InsetX,
                    Body.Y + InsetY,
                    Body.Width - InsetX * 2.0f,
                    Body.Height - InsetY * 2.0f);
                DrawList.AddRoundedRectBorder(CenterRect, new UiBorderSpec(1.0f, GuideColor), UiCornerRadius.Zero);
            }

            if (State.HasValidZone && State.Zone != RetainedDockDropZone.Detach)
            {
                var PreviewFill = new UiColor(112, 169, 223, 72);
                var PreviewBorder = new UiBorderSpec(2.0f, ActiveSplitterColor);
                var PreviewRect = ComputeDropPreviewRect(Group, State.Zone);
                if (PreviewRect.Width > 0.0f && PreviewRect.Height > 0.0f)
                {
                    DrawList.AddRectFilled(PreviewRect, PreviewFill);
                    DrawList.AddRoundedRectBorder(PreviewRect, PreviewBorder, UiCornerRadius.Zero);
                }

                if (State.Zone == RetainedDockDropZone.Center)
                {
                    var TabBar = Group.TabBarBounds;
                    var InsertRect = new UiRect(
                        Math.Clamp(State.InsertionX - 1.5f, TabBar.X, MathF.Max(TabBar.X, TabBar.Right - 3.0f)),
                        TabBar.Y + 3.0f,
                        3.0f,
                        MathF.Max(0.0f, TabBar.Height - 6.0f));
                    DrawList.AddRectFilled(InsertRect, ActiveSplitterColor);
                }
            }
        }

        var Label = State.Zone == RetainedDockDropZone.Detach
            ? State.Title + " (Float)"
            : State.Title;
        var Measured = UiFontEngine.Shared.MeasureText(Label, UiFontRole.Bold, 12.0f);
        var PillWidth = MathF.Max(92.0f, Measured.Width + 24.0f);
        var PillHeight = 28.0f;
        var PillX = Math.Clamp(
            State.PointerX + 12.0f,
            ArrangedBounds.X + 4.0f,
            MathF.Max(ArrangedBounds.X + 4.0f, ArrangedBounds.Right - PillWidth - 4.0f));
        var PillY = Math.Clamp(
            State.PointerY + 12.0f,
            ArrangedBounds.Y + 4.0f,
            MathF.Max(ArrangedBounds.Y + 4.0f, ArrangedBounds.Bottom - PillHeight - 4.0f));
        var PillRect = new UiRect(PillX, PillY, PillWidth, PillHeight);
        var PillRadius = UiCornerRadius.All(5.0f);
        DrawList.AddShadow(PillRect, PillRadius, new UiShadowSpec(0.0f, 3.0f, 8.0f, new UiColor(0, 0, 0, 150)));
        DrawList.AddRoundedRectFilled(PillRect, new UiColor(25, 31, 39, 240), PillRadius);
        DrawList.AddRoundedRectBorder(PillRect, new UiBorderSpec(1.5f, ActiveSplitterColor), PillRadius);
        DrawList.AddText(
            PillRect,
            Label,
            UiFontRole.Bold,
            12.0f,
            new UiColor(235, 242, 250, 255),
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Ellipsis);
    }

    private static UiRect ComputeDropPreviewRect(DockTabGroupWidget Group, RetainedDockDropZone Zone)
    {
        var Body = Group.BodyBounds;
        if (Zone == RetainedDockDropZone.Center)
        {
            return Body;
        }
        if (Zone == RetainedDockDropZone.Left)
        {
            return new UiRect(Body.X, Body.Y, Body.Width * SplitPreviewFraction, Body.Height);
        }
        if (Zone == RetainedDockDropZone.Right)
        {
            var Width = Body.Width * SplitPreviewFraction;
            return new UiRect(Body.Right - Width, Body.Y, Width, Body.Height);
        }
        if (Zone == RetainedDockDropZone.Top)
        {
            return new UiRect(Body.X, Body.Y, Body.Width, Body.Height * SplitPreviewFraction);
        }
        if (Zone == RetainedDockDropZone.Bottom)
        {
            var Height = Body.Height * SplitPreviewFraction;
            return new UiRect(Body.X, Body.Bottom - Height, Body.Width, Height);
        }
        return default;
    }

    private string BuildSplitterInteractionJson(SplitterDragState State)
    {
        var Scale = Host is not null ? MathF.Max(0.01f, Host.EffectiveScale) : 1.0f;
        var SourceId = !string.IsNullOrEmpty(State.Handle.AssignedSnapshotId)
            ? State.Handle.AssignedSnapshotId
            : "host/" + ResolveEffectiveHostId(Host?.HostId ?? string.Empty) + "/split/" + State.RootSplit.NodeId + "/handle";
        var OrientationName = State.Orientation == DockSplitOrientation.Horizontal ? "horizontal" : "vertical";

        var Builder = new StringBuilder(256);
        Builder.Append("{\"kind\":\"splitter-resize\",\"phase\":\"preview\",\"pointerId\":0");
        Builder.Append(",\"sourceElementId\":").Append(JsonSerializer.Serialize(SourceId));
        Builder.Append(",\"targetNodeId\":").Append(JsonSerializer.Serialize(State.RootSplit.NodeId));
        Builder.Append(",\"orientation\":").Append(JsonSerializer.Serialize(OrientationName));
        Builder.Append(",\"initialBoundary\":").Append(UiColorUtilities.FormatFloat(State.InitialBoundary * Scale));
        Builder.Append(",\"previewBoundary\":").Append(UiColorUtilities.FormatFloat(State.PreviewBoundary * Scale));
        Builder.Append(",\"previewRatios\":[");
        for (var I = 0; I < State.PreviewNodes.Count; I++)
        {
            if (I > 0)
            {
                Builder.Append(',');
            }
            var Node = State.PreviewNodes[I];
            Builder.Append("{\"nodeId\":").Append(JsonSerializer.Serialize(Node.Split.NodeId));
            Builder.Append(",\"ratio\":").Append(UiColorUtilities.FormatFloat(Node.PreviewRatio)).Append('}');
        }
        Builder.Append("]}");
        return Builder.ToString();
    }

    private string BuildDockDragInteractionJson(DockDragState State)
    {
        var SourceId = !string.IsNullOrEmpty(State.SourceTab.AssignedSnapshotId)
            ? State.SourceTab.AssignedSnapshotId
            : "host/" + ResolveEffectiveHostId(Host?.HostId ?? string.Empty) + "/pane/" + State.PaneId + "/tab";
        var Phase = State.Active ? "preview" : "pending";
        var HasTargetHost = State.Active && State.HasValidZone && State.Zone != RetainedDockDropZone.Detach;
        var ZoneName = State.Active && State.HasValidZone ? FormatDropZone(State.Zone) : null;

        var Builder = new StringBuilder(256);
        Builder.Append("{\"kind\":\"dock-drag\",\"phase\":").Append(JsonSerializer.Serialize(Phase));
        Builder.Append(",\"pointerId\":0");
        Builder.Append(",\"sourceElementId\":").Append(JsonSerializer.Serialize(SourceId));
        Builder.Append(",\"paneId\":").Append(JsonSerializer.Serialize(State.PaneId));
        Builder.Append(",\"targetHostId\":").Append(HasTargetHost ? JsonSerializer.Serialize(DockHostIdValue) : "null");
        Builder.Append(",\"targetNodeId\":").Append(HasTargetHost && !string.IsNullOrEmpty(State.TargetId)
            ? JsonSerializer.Serialize(State.TargetId)
            : "null");
        Builder.Append(",\"zone\":").Append(ZoneName is null ? "null" : JsonSerializer.Serialize(ZoneName));
        Builder.Append('}');
        return Builder.ToString();
    }

    private static string FormatDropZone(RetainedDockDropZone Zone)
    {
        return Zone switch
        {
            RetainedDockDropZone.Center => "center",
            RetainedDockDropZone.Left => "left",
            RetainedDockDropZone.Right => "right",
            RetainedDockDropZone.Top => "top",
            RetainedDockDropZone.Bottom => "bottom",
            _ => "detach",
        };
    }

    private sealed class SplitterPreviewNode
    {
        public required DockSplitWidget Split
        {
            get;
            init;
        }
        public float InitialRatio
        {
            get;
            init;
        }
        public float InitialBoundary
        {
            get;
            init;
        }
        public float PreviewRatio
        {
            get;
            set;
        }
    }

    private sealed class SplitterDragState
    {
        public required DockSplitWidget RootSplit
        {
            get;
            init;
        }
        public required DockSplitterHandleWidget Handle
        {
            get;
            init;
        }
        public DockSplitOrientation Orientation
        {
            get;
            init;
        }
        public float AxisStart
        {
            get;
            init;
        }
        public float AxisEnd
        {
            get;
            init;
        }
        public float InitialRatio
        {
            get;
            init;
        }
        public float InitialBoundary
        {
            get;
            init;
        }
        public float PointerOffset
        {
            get;
            init;
        }
        public float MinimumBoundary
        {
            get;
            set;
        }
        public float MaximumBoundary
        {
            get;
            set;
        }
        public float PreviewRatio
        {
            get;
            set;
        }
        public float PreviewBoundary
        {
            get;
            set;
        }
        public List<SplitterPreviewNode> PreviewNodes
        {
            get;
        } = new();
    }

    private sealed class DockDragState
    {
        public required DockTabButtonWidget SourceTab
        {
            get;
            init;
        }
        public string PaneId
        {
            get;
            init;
        } = string.Empty;
        public string SourceGroupId
        {
            get;
            init;
        } = string.Empty;
        public string Title
        {
            get;
            init;
        } = string.Empty;
        public float StartX
        {
            get;
            init;
        }
        public float StartY
        {
            get;
            init;
        }
        public float PointerX
        {
            get;
            set;
        }
        public float PointerY
        {
            get;
            set;
        }
        public bool Pending
        {
            get;
            set;
        }
        public bool Active
        {
            get;
            set;
        }
        public bool HasValidZone
        {
            get;
            set;
        }
        public RetainedDockDropZone Zone
        {
            get;
            set;
        }
        public DockTabGroupWidget? TargetGroup
        {
            get;
            set;
        }
        public string TargetId
        {
            get;
            set;
        } = string.Empty;
        public int InsertionIndex
        {
            get;
            set;
        }
        public float InsertionX
        {
            get;
            set;
        }
    }

    private sealed class DockSplitWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly DockSplitterHandleWidget Handle;

        public DockSplitWidget(
            RetainedDockHostWidget Owner,
            string NodeId,
            DockSplitOrientation Orientation,
            float CommittedRatio,
            UiWidget FirstChild,
            UiWidget SecondChild) : base("DockSplit", "split")
        {
            this.Owner = Owner;
            this.NodeId = NodeId;
            this.Orientation = Orientation;
            this.CommittedRatio = CommittedRatio;
            this.FirstChild = FirstChild;
            this.SecondChild = SecondChild;
            SemanticId = NodeId;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            };

            Handle = new DockSplitterHandleWidget(Owner, this);
            AddChild(FirstChild);
            AddChild(SecondChild);
            AddChild(Handle);
        }

        public string NodeId
        {
            get;
        }

        public DockSplitOrientation Orientation
        {
            get;
        }

        public float CommittedRatio
        {
            get;
        }

        public float? PreviewRatio
        {
            get;
            set;
        }

        public UiWidget FirstChild
        {
            get;
        }

        public UiWidget SecondChild
        {
            get;
        }

        private float EffectiveRatio
        {
            get
            {
                return Math.Clamp(PreviewRatio ?? CommittedRatio, MinimumRatio, MaximumRatio);
            }
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/split/" + NodeId;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            var Ratio = EffectiveRatio;
            if (Orientation == DockSplitOrientation.Horizontal)
            {
                var Usable = MathF.Max(0.0f, Available.Width - SplitterSize);
                var FirstW = Usable * Ratio;
                var SecondW = MathF.Max(0.0f, Usable - FirstW);
                FirstChild.Measure(new UiSize(FirstW, Available.Height));
                SecondChild.Measure(new UiSize(SecondW, Available.Height));
                Handle.Measure(new UiSize(SplitterSize, Available.Height));
            }
            else
            {
                var Usable = MathF.Max(0.0f, Available.Height - SplitterSize);
                var FirstH = Usable * Ratio;
                var SecondH = MathF.Max(0.0f, Usable - FirstH);
                FirstChild.Measure(new UiSize(Available.Width, FirstH));
                SecondChild.Measure(new UiSize(Available.Width, SecondH));
                Handle.Measure(new UiSize(Available.Width, SplitterSize));
            }
            return new UiSize(
                MathF.Max(0.0f, Available.Width),
                MathF.Max(0.0f, Available.Height));
        }

        protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
        {
            var Ratio = EffectiveRatio;
            if (Orientation == DockSplitOrientation.Horizontal)
            {
                var HandleWidth = MathF.Min(SplitterSize, Bounds.Width);
                var Usable = MathF.Max(0.0f, Bounds.Width - HandleWidth);
                var FirstWidth = Usable * Ratio;
                var SecondWidth = MathF.Max(0.0f, Usable - FirstWidth);
                var FirstRect = new UiRect(Bounds.X, Bounds.Y, FirstWidth, Bounds.Height);
                var HandleRect = new UiRect(Bounds.X + FirstWidth, Bounds.Y, HandleWidth, Bounds.Height);
                var SecondRect = new UiRect(Bounds.X + FirstWidth + HandleWidth, Bounds.Y, SecondWidth, Bounds.Height);
                FirstChild.Arrange(FirstRect, ChildClip);
                SecondChild.Arrange(SecondRect, ChildClip);
                Handle.Arrange(HandleRect, ChildClip);
            }
            else
            {
                var HandleHeight = MathF.Min(SplitterSize, Bounds.Height);
                var Usable = MathF.Max(0.0f, Bounds.Height - HandleHeight);
                var FirstHeight = Usable * Ratio;
                var SecondHeight = MathF.Max(0.0f, Usable - FirstHeight);
                var FirstRect = new UiRect(Bounds.X, Bounds.Y, Bounds.Width, FirstHeight);
                var HandleRect = new UiRect(Bounds.X, Bounds.Y + FirstHeight, Bounds.Width, HandleHeight);
                var SecondRect = new UiRect(Bounds.X, Bounds.Y + FirstHeight + HandleHeight, Bounds.Width, SecondHeight);
                FirstChild.Arrange(FirstRect, ChildClip);
                SecondChild.Arrange(SecondRect, ChildClip);
                Handle.Arrange(HandleRect, ChildClip);
            }
        }
    }

    private sealed class DockSplitterHandleWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly DockSplitWidget Split;

        public DockSplitterHandleWidget(
            RetainedDockHostWidget Owner,
            DockSplitWidget Split) : base("DockSplitter", "splitter")
        {
            this.Owner = Owner;
            this.Split = Split;
            Interactive = true;
            SemanticId = Split.NodeId;
            ActionName = "resize";
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            };
        }

        public bool IsDragging
        {
            get;
            set;
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/split/" + Split.NodeId + "/handle";
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            UiColor Color;
            if (IsDragging)
            {
                Color = ActiveSplitterColor;
            }
            else if (IsHovered)
            {
                Color = new UiColor(84, 130, 178, 255);
            }
            else
            {
                Color = new UiColor(39, 46, 58, 255);
            }
            DrawList.AddRectFilled(ArrangedBounds, Color);
        }

        internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            if (!Enabled || Button != LeftButton)
            {
                return false;
            }
            return Owner.BeginSplitterDrag(Split, this, X, Y);
        }

        internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
        {
            if (!IsDragging)
            {
                return false;
            }
            Owner.UpdateSplitterDrag(X, Y);
            return true;
        }

        internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            if (!IsDragging || Button != LeftButton)
            {
                return false;
            }
            Owner.FinishSplitterDrag(X, Y);
            return true;
        }

        internal protected override bool OnPointerCancel()
        {
            return Owner.CancelSplitterDrag();
        }

        internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
        {
            if (KeyCode == EscapeKeyCode && IsDragging)
            {
                return Owner.CancelSplitterDrag();
            }
            return false;
        }
    }

    private sealed class DockTabGroupWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly List<DockTabButtonWidget> TabButtons = new();
        private readonly DockPaneBodyWidget? ActivePaneBody;

        public DockTabGroupWidget(
            RetainedDockHostWidget Owner,
            string NodeId,
            DockTabGroupState GroupState) : base("DockTabGroup", "tab-group")
        {
            this.Owner = Owner;
            this.NodeId = NodeId;
            GroupId = GroupState.GroupId;
            SemanticId = GroupState.GroupId;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            };

            var ActivePaneId = GroupState.ActivePaneId;
            if (string.IsNullOrEmpty(ActivePaneId) && GroupState.Panes.Count > 0)
            {
                ActivePaneId = GroupState.Panes[0].PaneId;
            }

            for (var I = 0; I < GroupState.Panes.Count; I++)
            {
                var Pane = GroupState.Panes[I];
                var IsActive = string.Equals(Pane.PaneId, ActivePaneId, StringComparison.Ordinal);
                var Title = Owner.ResolvePaneTitle(Pane.PaneId);
                var CanClose = Owner.ResolvePaneCanClose(Pane.PaneId);
                var TabButton = new DockTabButtonWidget(
                    Owner,
                    GroupState.GroupId,
                    Pane.PaneId,
                    Title,
                    IsActive,
                    CanClose);
                TabButtons.Add(TabButton);
                AddChild(TabButton);
            }

            if (!string.IsNullOrEmpty(ActivePaneId))
            {
                var Content = Owner.ResolvePaneContent(ActivePaneId);
                ActivePaneBody = new DockPaneBodyWidget(Owner, ActivePaneId, Content);
                AddChild(ActivePaneBody);
            }
        }

        public string NodeId
        {
            get;
        }

        public string GroupId
        {
            get;
        }

        public IReadOnlyList<DockTabButtonWidget> Tabs
        {
            get
            {
                return TabButtons;
            }
        }

        public UiRect TabBarBounds
        {
            get;
            private set;
        }

        public UiRect BodyBounds
        {
            get;
            private set;
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/group/" + GroupId;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            var BarHeight = MathF.Min(TabBarHeight, Available.Height);
            for (var I = 0; I < TabButtons.Count; I++)
            {
                TabButtons[I].Measure(new UiSize(Available.Width, BarHeight));
            }
            if (ActivePaneBody is not null)
            {
                var BodyH = MathF.Max(0.0f, Available.Height - BarHeight);
                ActivePaneBody.Measure(new UiSize(Available.Width, BodyH));
            }
            return new UiSize(
                MathF.Max(0.0f, Available.Width),
                MathF.Max(0.0f, Available.Height));
        }

        protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
        {
            var BarHeight = MathF.Min(TabBarHeight, Bounds.Height);
            TabBarBounds = new UiRect(Bounds.X, Bounds.Y, Bounds.Width, BarHeight);
            BodyBounds = new UiRect(
                Bounds.X,
                Bounds.Y + BarHeight,
                Bounds.Width,
                MathF.Max(0.0f, Bounds.Height - BarHeight));

            var CursorX = TabBarBounds.X + 4.0f;
            var AvailableTabWidth = MathF.Max(0.0f, TabBarBounds.Width - 8.0f);
            var TotalDesired = 0.0f;
            for (var I = 0; I < TabButtons.Count; I++)
            {
                TotalDesired += TabButtons[I].DesiredSize.Width;
            }
            var Gap = 2.0f;
            var TotalGaps = TabButtons.Count > 1 ? Gap * (TabButtons.Count - 1) : 0.0f;
            var ShrinkScale = TotalDesired + TotalGaps > AvailableTabWidth && TotalDesired > 0.0f
                ? MathF.Max(0.25f, (AvailableTabWidth - TotalGaps) / TotalDesired)
                : 1.0f;

            for (var I = 0; I < TabButtons.Count; I++)
            {
                var Tab = TabButtons[I];
                var TabWidth = MathF.Max(40.0f, Tab.DesiredSize.Width * ShrinkScale);
                var TabRect = new UiRect(CursorX, TabBarBounds.Y + 2.0f, TabWidth, MathF.Max(0.0f, BarHeight - 2.0f));
                Tab.Arrange(TabRect, ChildClip);
                CursorX += TabWidth + Gap;
            }

            if (ActivePaneBody is not null)
            {
                ActivePaneBody.Arrange(BodyBounds, ChildClip);
            }
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            DrawList.AddRectFilled(TabBarBounds, new UiColor(23, 28, 36, 255));
            DrawList.AddRectFilled(BodyBounds, new UiColor(18, 22, 29, 255));
            if (TabBarBounds.Height > 1.0f)
            {
                DrawList.AddRectFilled(
                    new UiRect(TabBarBounds.X, TabBarBounds.Bottom - 1.0f, TabBarBounds.Width, 1.0f),
                    new UiColor(42, 49, 62, 255));
            }
        }
    }

    private sealed class DockTabButtonWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly DockTabCloseButtonWidget? CloseButton;

        public DockTabButtonWidget(
            RetainedDockHostWidget Owner,
            string GroupId,
            string PaneId,
            string Title,
            bool IsActiveTab,
            bool CanClose) : base("DockTab", "tab")
        {
            this.Owner = Owner;
            this.GroupId = GroupId;
            this.PaneId = PaneId;
            this.Title = Title;
            this.IsActiveTab = IsActiveTab;

            Interactive = true;
            Focusable = true;
            SemanticId = PaneId;
            ActionName = "editor.dock-activate:" + Owner.DockHostId + ":" + GroupId + ":" + PaneId;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            };

            if (CanClose)
            {
                CloseButton = new DockTabCloseButtonWidget(Owner, PaneId);
                AddChild(CloseButton);
            }
        }

        public string GroupId
        {
            get;
        }

        public string PaneId
        {
            get;
        }

        public string Title
        {
            get;
        }

        public bool IsActiveTab
        {
            get;
        }

        internal bool BelongsTo(RetainedDockHostWidget Candidate)
        {
            return ReferenceEquals(Owner, Candidate);
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/pane/" + PaneId + "/tab";
        }

        internal override bool DescribeSelected()
        {
            return IsActiveTab;
        }

        internal override string? DescribeText()
        {
            return Title;
        }

        protected override UiSize MeasureCore(UiSize Available)
        {
            var Measured = UiFontEngine.Shared.MeasureText(Title, UiFontRole.Regular, 12.5f);
            var CloseSpace = CloseButton is not null ? 24.0f : 0.0f;
            if (CloseButton is not null)
            {
                CloseButton.Measure(new UiSize(18.0f, 18.0f));
            }
            var Width = MathF.Max(68.0f, Measured.Width + 24.0f + CloseSpace);
            var Height = MathF.Min(Available.Height > 0.0f ? Available.Height : TabBarHeight - 2.0f, TabBarHeight);
            return new UiSize(Width, Height);
        }

        protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
        {
            if (CloseButton is not null)
            {
                var Size = MathF.Min(18.0f, MathF.Max(0.0f, Bounds.Height - 6.0f));
                var CloseRect = new UiRect(
                    MathF.Max(Bounds.X + 4.0f, Bounds.Right - Size - 6.0f),
                    Bounds.Y + (Bounds.Height - Size) * 0.5f,
                    Size,
                    Size);
                CloseButton.Arrange(CloseRect, ChildClip);
            }
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            UiColor Background;
            if (IsActiveTab)
            {
                Background = new UiColor(33, 41, 53, 255);
            }
            else if (IsHovered)
            {
                Background = new UiColor(30, 37, 48, 255);
            }
            else
            {
                Background = new UiColor(25, 30, 39, 255);
            }

            var Radius = new UiCornerRadius(4.0f, 4.0f, 0.0f, 0.0f);
            DrawList.AddRoundedRectFilled(ArrangedBounds, Background, Radius);
            if (IsActiveTab)
            {
                DrawList.AddRectFilled(
                    new UiRect(ArrangedBounds.X, ArrangedBounds.Y, ArrangedBounds.Width, 2.0f),
                    new UiColor(72, 134, 214, 255));
            }

            var TextRightPad = CloseButton is not null ? 26.0f : 10.0f;
            var TextRect = new UiRect(
                ArrangedBounds.X + 10.0f,
                ArrangedBounds.Y,
                MathF.Max(0.0f, ArrangedBounds.Width - 10.0f - TextRightPad),
                ArrangedBounds.Height);
            var TextColor = IsActiveTab
                ? new UiColor(238, 243, 250, 255)
                : new UiColor(168, 179, 196, 255);
            DrawList.AddText(
                TextRect,
                Title,
                IsActiveTab ? UiFontRole.Bold : UiFontRole.Regular,
                12.5f,
                TextColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);
        }

        internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            if (!Enabled || Button != LeftButton)
            {
                return false;
            }
            Owner.BeginPendingDockDrag(this, X, Y);
            return true;
        }

        internal protected override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
        {
            if (Owner.ActiveDockDrag is null || !ReferenceEquals(Owner.ActiveDockDrag.SourceTab, this))
            {
                return false;
            }
            Owner.UpdateDockDrag(X, Y);
            return true;
        }

        internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            if (Button != LeftButton ||
                Owner.ActiveDockDrag is null ||
                !ReferenceEquals(Owner.ActiveDockDrag.SourceTab, this))
            {
                return false;
            }
            Owner.FinishDockDrag(X, Y);
            return true;
        }

        internal protected override bool OnPointerCancel()
        {
            return Owner.CancelDockDrag();
        }

        internal protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
        {
            if (KeyCode == EscapeKeyCode &&
                Owner.ActiveDockDrag is not null &&
                ReferenceEquals(Owner.ActiveDockDrag.SourceTab, this))
            {
                return Owner.CancelDockDrag();
            }
            return false;
        }
    }

    private sealed class DockTabCloseButtonWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly string PaneId;
        private bool PressedInside;

        public DockTabCloseButtonWidget(
            RetainedDockHostWidget Owner,
            string PaneId) : base("DockTabClose", "button")
        {
            this.Owner = Owner;
            this.PaneId = PaneId;
            Interactive = true;
            SemanticId = "close:" + PaneId;
            ActionName = "editor.dock-close:" + PaneId;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(18.0f),
                Height = UiAxisSize.Fixed(18.0f),
            };
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/pane/" + PaneId + "/close";
        }

        internal override string? DescribeText()
        {
            return "x";
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            if (IsHovered)
            {
                DrawList.AddRoundedRectFilled(
                    ArrangedBounds,
                    new UiColor(186, 56, 56, 220),
                    UiCornerRadius.All(3.0f));
            }
            var Color = IsHovered
                ? UiColor.White
                : new UiColor(156, 166, 182, 255);
            DrawList.AddText(
                ArrangedBounds,
                "x",
                UiFontRole.Regular,
                11.0f,
                Color,
                UiTextAlignment.Center,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
        }

        internal protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            if (!Enabled || Button != LeftButton)
            {
                return false;
            }
            PressedInside = true;
            CapturePointer();
            return true;
        }

        internal protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            if (!PressedInside || Button != LeftButton)
            {
                return false;
            }
            PressedInside = false;
            ReleasePointerCapture();
            if (ArrangedBounds.Contains(X, Y))
            {
                Owner.RequestClosePane(PaneId);
            }
            return true;
        }

        internal protected override bool OnPointerCancel()
        {
            if (!PressedInside)
            {
                return false;
            }
            PressedInside = false;
            ReleasePointerCapture();
            return true;
        }
    }

    private sealed class DockPaneBodyWidget : UiWidget
    {
        private readonly RetainedDockHostWidget Owner;
        private readonly string PaneId;

        public DockPaneBodyWidget(
            RetainedDockHostWidget Owner,
            string PaneId,
            UiWidget? Content) : base("DockPane", "pane")
        {
            this.Owner = Owner;
            this.PaneId = PaneId;
            SemanticId = PaneId;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            };

            if (Content is not null)
            {
                AddChild(Content);
            }
        }

        internal protected override string? ResolveCustomSnapshotId(string HostId)
        {
            return "host/" + Owner.ResolveEffectiveHostId(HostId) + "/pane/" + PaneId;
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
            for (var I = 0; I < Children.Count; I++)
            {
                Children[I].Arrange(Bounds, ChildClip);
            }
        }
    }
}
