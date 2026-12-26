using System.Globalization;
using System.Numerics;
using System.Text;
using SharpEngine.Editor;
using SharpEngine.UI;

namespace SharpEngine.Timeline;

/// <summary>
/// Shared pure C# Retained UI panel for rendering and scrubbing a <see cref="TimelineView"/>.
/// Consumed by both <see cref="TimelineAssetEditorInstance"/> and Skeletal Animation editors.
/// </summary>
public sealed class TimelineRetainedPanel
{
    private enum DragMode
    {
        None,
        Ruler,
        Playhead,
    }

    private const float TransportBarHeight = 32.0f;
    private const float NotifyFooterHeight = 26.0f;
    private const float PlayheadHitHeight = 18.0f;
    private const float PlayheadHitHalfWidth = 7.0f;

    private static readonly UiColor PlayheadColor = new UiColor(240, 141, 103, 255);
    private static readonly UiColor MinorTickColor = new UiColor(84, 94, 108, 255);
    private static readonly UiColor GridLineColor = new UiColor(42, 48, 58, 185);
    private static readonly UiColor BeyondDurationColor = new UiColor(20, 23, 29, 130);
    private static readonly UiColor SelectedRowHeaderColor = new UiColor(42, 54, 72, 255);
    private static readonly UiColor SelectedRowLaneColor = new UiColor(33, 42, 56, 255);
    private static readonly UiColor ZebraHeaderColor = new UiColor(37, 42, 51, 255);
    private static readonly UiColor ClipFillColor = new UiColor(45, 74, 110, 255);
    private static readonly UiColor ClipBorderColor = new UiColor(82, 130, 188, 255);
    private static readonly UiColor SelectedClipFillColor = new UiColor(58, 112, 174, 255);
    private static readonly UiColor NotifyClipFillColor = new UiColor(54, 90, 82, 255);
    private static readonly UiColor NotifyClipBorderColor = new UiColor(108, 199, 175, 255);
    private static readonly UiColor MutedClipFillColor = new UiColor(46, 51, 60, 255);

    private readonly Func<TimelineView?> ViewProvider;
    private readonly Action<string>? StatusCallback;
    private readonly Action? OnInteractiveMutation;

    private ButtonWidget? PlayButton;
    private ButtonWidget? PauseButton;
    private TextWidget? TimeText;
    private TextWidget? NotifyText;
    private CustomPaintWidget? CanvasWidget;
    private DragMode ActiveDrag = DragMode.None;
    private float LastCanvasWidth = 1200.0f;
    private float LastCanvasHeight = 320.0f;

    public TimelineRetainedPanel(
        Func<TimelineView?> ViewProvider,
        Action<string>? StatusCallback = null,
        Action? OnInteractiveMutation = null)
    {
        this.ViewProvider = ViewProvider ?? throw new ArgumentNullException(nameof(ViewProvider));
        this.StatusCallback = StatusCallback;
        this.OnInteractiveMutation = OnInteractiveMutation;
    }

    public UiWidget BuildRoot()
    {
        ActiveDrag = DragMode.None;
        var View = ViewProvider();
        if (View is null)
        {
            PlayButton = null;
            PauseButton = null;
            TimeText = null;
            NotifyText = null;
            CanvasWidget = null;
            return BuildEmptyRoot();
        }

        var Root = new VerticalStackWidget
        {
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        Root.AddChild(BuildTransportBar(View));
        Root.AddChild(BuildSeparator());
        Root.AddChild(BuildTimelineCanvas());
        Root.AddChild(BuildSeparator());
        Root.AddChild(BuildNotifyFooter(View));

        SyncDynamicControls();
        return Root;
    }

    public string BuildSignature()
    {
        var View = ViewProvider();
        if (View is null)
        {
            return "empty";
        }

        var Builder = new StringBuilder(128);
        Builder.Append(View.Document.TimelineId)
            .Append('|')
            .Append(View.Document.Duration.ToString("0.######", CultureInfo.InvariantCulture))
            .Append('|')
            .Append(View.Document.Tracks.Count.ToString(CultureInfo.InvariantCulture));
        for (var TrackIndex = 0; TrackIndex < View.Document.Tracks.Count; TrackIndex++)
        {
            var Track = View.Document.Tracks[TrackIndex];
            Builder.Append('|')
                .Append(Track.TrackId)
                .Append(':')
                .Append(Track.Name)
                .Append(':')
                .Append(Track.Type)
                .Append(':')
                .Append(Track.Muted ? '1' : '0')
                .Append(':')
                .Append(Track.Clips.Count.ToString(CultureInfo.InvariantCulture));
            for (var ClipIndex = 0; ClipIndex < Track.Clips.Count; ClipIndex++)
            {
                var Clip = Track.Clips[ClipIndex];
                Builder.Append(',')
                    .Append(Clip.ClipId)
                    .Append('@')
                    .Append(Clip.Start.ToString("0.######", CultureInfo.InvariantCulture))
                    .Append('+')
                    .Append(Clip.Duration.ToString("0.######", CultureInfo.InvariantCulture))
                    .Append('=')
                    .Append(Clip.PlayableId);
            }
        }
        return Builder.ToString();
    }

    public void SyncMetrics(out float Width, out float Height)
    {
        var Canvas = CanvasWidget;
        if (Canvas is not null &&
            Canvas.ArrangedBounds.Width > 0.0f &&
            Canvas.ArrangedBounds.Height > 0.0f)
        {
            LastCanvasWidth = MathF.Max(TimelineView.DefaultHeaderWidth + 1.0f, Canvas.ArrangedBounds.Width);
            LastCanvasHeight = Canvas.ArrangedBounds.Height;
        }
        Width = LastCanvasWidth;
        Height = LastCanvasHeight;
    }

    public void InvalidateCanvas()
    {
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
    }

    private static UiWidget BuildEmptyRoot()
    {
        var Container = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                Padding = UiThickness.All(16.0f),
            },
        };
        Container.AddChild(new TextWidget
        {
            Text = "No Timeline document",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 12.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        return Container;
    }

    private PanelWidget BuildTransportBar(TimelineView View)
    {
        var Bar = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(TransportBarHeight),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(8.0f, 3.0f),
            },
        };

        var Row = new HorizontalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
        };

        var StartButton = AssetEditorRetainedUi.CreateButton(
            "timelineStart",
            "|<",
            HandleSeekStartClicked,
            Enabled: true,
            ActionName: "editor.timeline-start",
            Height: 24.0f);

        PlayButton = AssetEditorRetainedUi.CreateButton(
            "timelinePlay",
            "Play",
            HandlePlayClicked,
            Enabled: false,
            Accent: true,
            ActionName: "editor.timeline-play",
            Height: 24.0f);
        PlayButton.Clicked += HandlePlayClicked;

        PauseButton = AssetEditorRetainedUi.CreateButton(
            "timelinePause",
            "Pause",
            HandlePauseClicked,
            Enabled: false,
            ActionName: "editor.timeline-pause",
            Height: 24.0f);
        PauseButton.Clicked += HandlePauseClicked;

        var StopButton = AssetEditorRetainedUi.CreateButton(
            "timelineStop",
            "Stop",
            HandleStopClicked,
            Enabled: true,
            ActionName: "editor.timeline-stop",
            Height: 24.0f);

        var Divider = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(1.0f),
                Height = UiAxisSize.Fixed(16.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        };

        TimeText = new TextWidget
        {
            Id = "timelineCurrentTime",
            Text = FormatTimeRange(View.State.CurrentTime, View.Document.Duration),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(158.0f),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.InputBackgroundColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = UiThickness.Symmetric(8.0f, 2.0f),
                FontRole = UiFontRole.Mono,
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Clip,
            },
        };

        var Spacer = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
        };

        var ZoomOutButton = AssetEditorRetainedUi.CreateButton(
            "timelineZoomOut",
            "-",
            HandleZoomOutClicked,
            Enabled: true,
            ActionName: "editor.timeline-zoom-out",
            Height: 24.0f);

        var ZoomInButton = AssetEditorRetainedUi.CreateButton(
            "timelineZoomIn",
            "+",
            HandleZoomInClicked,
            Enabled: true,
            ActionName: "editor.timeline-zoom-in",
            Height: 24.0f);

        Row.AddChild(StartButton);
        Row.AddChild(PlayButton);
        Row.AddChild(PauseButton);
        Row.AddChild(StopButton);
        Row.AddChild(Divider);
        Row.AddChild(TimeText);
        Row.AddChild(Spacer);
        Row.AddChild(ZoomOutButton);
        Row.AddChild(ZoomInButton);

        Bar.AddChild(Row);
        return Bar;
    }

    private CustomPaintWidget BuildTimelineCanvas()
    {
        var Canvas = new CustomPaintWidget
        {
            Id = "timelineViewHost",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        Canvas.PaintCustom += PaintTimelineCanvas;
        Canvas.PointerDownCustom += HandleCanvasPointerDown;
        Canvas.PointerMoveCustom += HandleCanvasPointerMove;
        Canvas.PointerUpCustom += HandleCanvasPointerUp;
        Canvas.PointerCancelCustom += HandleCanvasPointerCancel;
        Canvas.WheelCustom += HandleCanvasWheel;
        Canvas.SemanticChildrenProvider = ProvideSemanticChildren;
        Canvas.SemanticTargetResolver = ResolveSemanticTarget;
        CanvasWidget = Canvas;
        return Canvas;
    }

    private PanelWidget BuildNotifyFooter(TimelineView View)
    {
        var Footer = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(NotifyFooterHeight),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(10.0f, 0.0f),
            },
        };

        var Row = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
        };

        Row.AddChild(new TextWidget
        {
            Text = "NOTIFY",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 10.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });

        NotifyText = new TextWidget
        {
            Id = "timelineSelectedNotify",
            Text = FormatSelectedNotify(View),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
        Row.AddChild(NotifyText);

        Footer.AddChild(Row);
        return Footer;
    }

    private static PanelWidget BuildSeparator()
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        };
    }

    private void SyncDynamicControls()
    {
        var View = ViewProvider();
        if (View is null)
        {
            if (TimeText is not null)
            {
                TimeText.Text = "00:00.000 / 00:00.000";
            }
            if (NotifyText is not null)
            {
                NotifyText.Text = "No Timeline document";
            }
            return;
        }

        var Playing = View.IsPlaying;
        if (PlayButton is not null)
        {
            PlayButton.Enabled = !Playing;
            PlayButton.Focusable = !Playing;
            PlayButton.ActionName = !Playing ? "editor.timeline-play" : string.Empty;
        }
        if (PauseButton is not null)
        {
            PauseButton.Enabled = Playing;
            PauseButton.Focusable = Playing;
            PauseButton.ActionName = Playing ? "editor.timeline-pause" : string.Empty;
        }
        if (TimeText is not null)
        {
            TimeText.Text = FormatTimeRange(View.State.CurrentTime, View.Document.Duration);
        }
        if (NotifyText is not null)
        {
            NotifyText.Text = FormatSelectedNotify(View);
        }
    }

    private void HandleSeekStartClicked()
    {
        var View = ViewProvider();
        if (View is null)
        {
            return;
        }
        View.Seek(0.0);
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        StatusCallback?.Invoke($"Timeline cursor · {FormatTime(View.State.CurrentTime)}");
        OnInteractiveMutation?.Invoke();
    }

    private void HandlePlayClicked()
    {
        var View = ViewProvider();
        if (View is null || View.IsPlaying)
        {
            return;
        }
        View.Play();
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        StatusCallback?.Invoke("Timeline preview playing");
        OnInteractiveMutation?.Invoke();
    }

    private void HandlePauseClicked()
    {
        var View = ViewProvider();
        if (View is null || !View.IsPlaying)
        {
            return;
        }
        View.Pause();
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        StatusCallback?.Invoke("Timeline preview paused");
        OnInteractiveMutation?.Invoke();
    }

    private void HandleStopClicked()
    {
        var View = ViewProvider();
        if (View is null)
        {
            return;
        }
        View.Stop();
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        StatusCallback?.Invoke("Timeline preview stopped");
        OnInteractiveMutation?.Invoke();
    }

    private void HandleZoomOutClicked()
    {
        var View = ViewProvider();
        if (View is null)
        {
            return;
        }
        View.TryHandleAction("editor.timeline-zoom-out");
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        OnInteractiveMutation?.Invoke();
    }

    private void HandleZoomInClicked()
    {
        var View = ViewProvider();
        if (View is null)
        {
            return;
        }
        View.TryHandleAction("editor.timeline-zoom-in");
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        OnInteractiveMutation?.Invoke();
    }

    private void PaintTimelineCanvas(UiCanvasDrawList DrawList, UiRect Bounds)
    {
        if (Bounds.Width > 0.0f && Bounds.Height > 0.0f)
        {
            LastCanvasWidth = MathF.Max(TimelineView.DefaultHeaderWidth + 1.0f, Bounds.Width);
            LastCanvasHeight = Bounds.Height;
        }

        DrawList.AddRectFilled(Bounds, AssetEditorRetainedUi.RecessedWellColor);
        var View = ViewProvider();
        if (View is null || Bounds.Width <= TimelineView.DefaultHeaderWidth + 1.0f || Bounds.Height <= 1.0f)
        {
            DrawList.AddText(
                Bounds,
                "No Timeline document",
                UiFontRole.Regular,
                11.5f,
                AssetEditorRetainedUi.TextMutedColor,
                UiTextAlignment.Center,
                UiVerticalAlignment.Center,
                UiTextOverflow.Clip);
            return;
        }

        var HeaderWidth = TimelineView.DefaultHeaderWidth;
        var RulerHeight = TimelineView.RulerHeight;
        var Snapshot = View.BuildSnapshot(Bounds.Width, Bounds.Height, HeaderWidth);
        var LaneWidth = MathF.Max(0.0f, Bounds.Width - HeaderWidth);
        var TracksHeight = MathF.Max(0.0f, Bounds.Height - RulerHeight);

        var TracksClipRect = new UiRect(Bounds.X, Bounds.Y + RulerHeight, Bounds.Width, TracksHeight);
        var LaneClipRect = new UiRect(Bounds.X + HeaderWidth, Bounds.Y + RulerHeight, LaneWidth, TracksHeight);

        // Left header column backdrop
        DrawList.AddRectFilled(
            new UiRect(Bounds.X, Bounds.Y + RulerHeight, HeaderWidth, TracksHeight),
            AssetEditorRetainedUi.SurfaceColor);

        // Track rows, gridlines, and clips
        DrawList.PushClip(TracksClipRect);

        var ViewStartSeconds = View.State.HorizontalScroll / View.State.PixelsPerSecond;
        var DurationEndX = Bounds.X + HeaderWidth +
            (float)((View.Document.Duration - ViewStartSeconds) * View.State.PixelsPerSecond);
        if (DurationEndX < Bounds.Right)
        {
            var ShadeX = MathF.Max(Bounds.X + HeaderWidth, DurationEndX);
            DrawList.AddRectFilled(
                new UiRect(ShadeX, Bounds.Y + RulerHeight, MathF.Max(0.0f, Bounds.Right - ShadeX), TracksHeight),
                BeyondDurationColor);
        }

        // Major vertical grid lines in lane area
        DrawList.PushClip(LaneClipRect);
        for (var TickIndex = 0; TickIndex < Snapshot.Ruler.Count; TickIndex++)
        {
            var Tick = Snapshot.Ruler[TickIndex];
            if (!Tick.Major)
            {
                continue;
            }
            var TickX = Bounds.X + Tick.X;
            if (TickX < Bounds.X + HeaderWidth || TickX > Bounds.Right)
            {
                continue;
            }
            DrawList.AddRectFilled(
                new UiRect(TickX, Bounds.Y + RulerHeight, 1.0f, TracksHeight),
                GridLineColor);
        }
        DrawList.PopClip();

        for (var RowIndex = 0; RowIndex < Snapshot.Rows.Count; RowIndex++)
        {
            var Row = Snapshot.Rows[RowIndex];
            var RowY = Bounds.Y + Row.Y;
            var RowH = Row.Height;
            if (RowY + RowH < Bounds.Y + RulerHeight || RowY > Bounds.Bottom)
            {
                continue;
            }

            var IsOdd = (RowIndex & 1) == 1;
            var LaneBg = Row.Selected
                ? SelectedRowLaneColor
                : (IsOdd ? AssetEditorRetainedUi.ZebraRowColor : AssetEditorRetainedUi.RecessedWellColor);
            DrawList.AddRectFilled(new UiRect(Bounds.X + HeaderWidth, RowY, LaneWidth, RowH), LaneBg);

            var HeaderBg = Row.Selected
                ? SelectedRowHeaderColor
                : (IsOdd ? ZebraHeaderColor : AssetEditorRetainedUi.SurfaceColor);
            DrawList.AddRectFilled(new UiRect(Bounds.X, RowY, HeaderWidth, RowH), HeaderBg);

            if (Row.Selected)
            {
                DrawList.AddRectFilled(
                    new UiRect(Bounds.X, RowY, 3.0f, RowH),
                    AssetEditorRetainedUi.AccentColor);
            }

            var LabelColor = Row.Muted
                ? AssetEditorRetainedUi.TextMutedColor
                : AssetEditorRetainedUi.TextPrimaryColor;
            DrawList.AddText(
                new UiRect(Bounds.X + 12.0f, RowY, MathF.Max(0.0f, HeaderWidth - 20.0f), RowH),
                Row.Label,
                UiFontRole.Regular,
                11.5f,
                LabelColor,
                UiTextAlignment.Left,
                UiVerticalAlignment.Center,
                UiTextOverflow.Ellipsis);

            var IsNotifyTrack = RowIndex < View.Document.Tracks.Count &&
                View.Document.Tracks[RowIndex].Type.Equals("notify", StringComparison.OrdinalIgnoreCase);

            DrawList.PushClip(LaneClipRect);
            for (var ClipIndex = 0; ClipIndex < Row.Clips.Count; ClipIndex++)
            {
                var Clip = Row.Clips[ClipIndex];
                var ClipWidth = MathF.Max(6.0f, Clip.Bounds.Width);
                var ClipRect = new UiRect(
                    Bounds.X + Clip.Bounds.X,
                    RowY + 3.0f,
                    ClipWidth,
                    MathF.Max(8.0f, RowH - 6.0f));
                if (ClipRect.Right < Bounds.X + HeaderWidth || ClipRect.X > Bounds.Right)
                {
                    continue;
                }

                UiColor FillColor;
                UiColor BorderColor;
                if (Clip.Selected)
                {
                    FillColor = SelectedClipFillColor;
                    BorderColor = AssetEditorRetainedUi.AccentColor;
                }
                else if (Clip.Muted)
                {
                    FillColor = MutedClipFillColor;
                    BorderColor = AssetEditorRetainedUi.BorderColor;
                }
                else if (IsNotifyTrack)
                {
                    FillColor = NotifyClipFillColor;
                    BorderColor = NotifyClipBorderColor;
                }
                else
                {
                    FillColor = ClipFillColor;
                    BorderColor = ClipBorderColor;
                }

                DrawList.AddRoundedRectFilled(ClipRect, FillColor, UiCornerRadius.All(3.0f));
                DrawList.AddRoundedRectBorder(
                    ClipRect,
                    new UiBorderSpec(Clip.Selected ? 1.5f : 1.0f, BorderColor),
                    UiCornerRadius.All(3.0f));

                if (ClipRect.Width >= 18.0f)
                {
                    DrawList.AddText(
                        new UiRect(ClipRect.X + 6.0f, ClipRect.Y, MathF.Max(0.0f, ClipRect.Width - 10.0f), ClipRect.Height),
                        Clip.Label,
                        UiFontRole.Regular,
                        11.0f,
                        AssetEditorRetainedUi.TextPrimaryColor,
                        UiTextAlignment.Left,
                        UiVerticalAlignment.Center,
                        UiTextOverflow.Ellipsis);
                }
            }
            DrawList.PopClip();

            // Row divider line
            DrawList.AddRectFilled(
                new UiRect(Bounds.X, RowY + RowH - 1.0f, Bounds.Width, 1.0f),
                AssetEditorRetainedUi.BorderColor);
        }

        if (DurationEndX >= Bounds.X + HeaderWidth && DurationEndX <= Bounds.Right)
        {
            DrawList.AddRectFilled(
                new UiRect(DurationEndX, Bounds.Y + RulerHeight, 1.0f, TracksHeight),
                AssetEditorRetainedUi.InputBorderColor);
        }

        DrawList.PopClip();

        // Vertical splitter between header column and lane column
        DrawList.AddRectFilled(
            new UiRect(Bounds.X + HeaderWidth - 1.0f, Bounds.Y, 1.0f, Bounds.Height),
            AssetEditorRetainedUi.BorderColor);

        // Ruler band (top 28px)
        var RulerRect = new UiRect(Bounds.X, Bounds.Y, Bounds.Width, RulerHeight);
        var RulerHeaderRect = new UiRect(Bounds.X, Bounds.Y, HeaderWidth, RulerHeight);
        var RulerScaleRect = new UiRect(Bounds.X + HeaderWidth, Bounds.Y, LaneWidth, RulerHeight);

        DrawList.AddRectFilled(RulerRect, AssetEditorRetainedUi.SurfaceElevatedColor);
        DrawList.AddRectFilled(RulerHeaderRect, AssetEditorRetainedUi.SurfaceColor);
        DrawList.AddText(
            new UiRect(Bounds.X + 12.0f, Bounds.Y, MathF.Max(0.0f, HeaderWidth - 20.0f), RulerHeight),
            "Time",
            UiFontRole.Bold,
            11.0f,
            AssetEditorRetainedUi.TextSecondaryColor,
            UiTextAlignment.Left,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);

        DrawList.AddRectFilled(
            new UiRect(Bounds.X + HeaderWidth - 1.0f, Bounds.Y, 1.0f, RulerHeight),
            AssetEditorRetainedUi.BorderColor);
        DrawList.AddRectFilled(
            new UiRect(Bounds.X, Bounds.Y + RulerHeight - 1.0f, Bounds.Width, 1.0f),
            AssetEditorRetainedUi.BorderColor);

        DrawList.PushClip(RulerScaleRect);
        for (var TickIndex = 0; TickIndex < Snapshot.Ruler.Count; TickIndex++)
        {
            var Tick = Snapshot.Ruler[TickIndex];
            var TickX = Bounds.X + Tick.X;
            if (TickX < Bounds.X + HeaderWidth - 2.0f || TickX > Bounds.Right + 2.0f)
            {
                continue;
            }
            if (Tick.Major)
            {
                DrawList.AddRectFilled(
                    new UiRect(TickX, Bounds.Y + RulerHeight - 10.0f, 1.0f, 10.0f),
                    AssetEditorRetainedUi.TextMutedColor);
                DrawList.AddText(
                    new UiRect(TickX + 4.0f, Bounds.Y + 2.0f, 64.0f, 14.0f),
                    Tick.Label,
                    UiFontRole.Mono,
                    10.0f,
                    AssetEditorRetainedUi.TextSecondaryColor,
                    UiTextAlignment.Left,
                    UiVerticalAlignment.Center,
                    UiTextOverflow.Clip);
            }
            else
            {
                DrawList.AddRectFilled(
                    new UiRect(TickX, Bounds.Y + RulerHeight - 5.0f, 1.0f, 5.0f),
                    MinorTickColor);
            }
        }
        DrawList.PopClip();

        // Playhead hairline and arrow (#F08D67)
        if (Snapshot.PlayheadX >= HeaderWidth && Snapshot.PlayheadX <= Bounds.Width)
        {
            DrawList.PushClip(Bounds);
            var PlayheadPx = Bounds.X + Snapshot.PlayheadX;
            DrawList.AddRectFilled(
                new UiRect(PlayheadPx - 0.5f, Bounds.Y + 12.0f, 1.5f, MathF.Max(0.0f, Bounds.Height - 12.0f)),
                PlayheadColor);

            ReadOnlySpan<Vector2> ArrowPoints =
            [
                new Vector2(PlayheadPx - 6.0f, Bounds.Y + 1.0f),
                new Vector2(PlayheadPx + 6.0f, Bounds.Y + 1.0f),
                new Vector2(PlayheadPx + 6.0f, Bounds.Y + 9.0f),
                new Vector2(PlayheadPx, Bounds.Y + 16.0f),
                new Vector2(PlayheadPx - 6.0f, Bounds.Y + 9.0f),
            ];
            DrawList.AddConvexPolyFilled(ArrowPoints, PlayheadColor);
            DrawList.PopClip();
        }
    }

    private IReadOnlyList<UiCustomSemanticChild> ProvideSemanticChildren(UiRect Bounds)
    {
        var View = ViewProvider();
        if (View is null || Bounds.Width <= TimelineView.DefaultHeaderWidth + 1.0f || Bounds.Height <= 1.0f)
        {
            return Array.Empty<UiCustomSemanticChild>();
        }

        var HeaderWidth = TimelineView.DefaultHeaderWidth;
        var RulerHeight = TimelineView.RulerHeight;
        var Snapshot = View.BuildSnapshot(Bounds.Width, Bounds.Height, HeaderWidth);
        var Children = new List<UiCustomSemanticChild>(8);

        // timelineRuler: starts at Canvas.X INCLUDING the 180px header so OffsetX maps directly to ruler coordinates.
        Children.Add(new UiCustomSemanticChild(
            SemanticId: "timelineRuler",
            Role: "slider",
            Bounds: new UiRect(Bounds.X, Bounds.Y, Bounds.Width, RulerHeight),
            Text: "Time",
            Value: FormatTime(Snapshot.CurrentTime),
            Enabled: true,
            Interactive: true));

        var LaneClipRect = new UiRect(
            Bounds.X + HeaderWidth,
            Bounds.Y + RulerHeight,
            MathF.Max(0.0f, Bounds.Width - HeaderWidth),
            MathF.Max(0.0f, Bounds.Height - RulerHeight));

        for (var RowIndex = 0; RowIndex < Snapshot.Rows.Count; RowIndex++)
        {
            var Row = Snapshot.Rows[RowIndex];
            for (var ClipIndex = 0; ClipIndex < Row.Clips.Count; ClipIndex++)
            {
                var Clip = Row.Clips[ClipIndex];
                var RawClipRect = new UiRect(
                    Bounds.X + Clip.Bounds.X,
                    Bounds.Y + Clip.Bounds.Y,
                    MathF.Max(6.0f, Clip.Bounds.Width),
                    Clip.Bounds.Height);
                var ClippedRect = RawClipRect.Intersect(LaneClipRect);
                if (ClippedRect.Width <= 0.0f || ClippedRect.Height <= 0.0f)
                {
                    continue;
                }
                Children.Add(new UiCustomSemanticChild(
                    SemanticId: "timelineClip-" + Clip.ClipId,
                    Role: "button",
                    Bounds: ClippedRect,
                    Text: Clip.Label,
                    Action: "editor.timeline-select:" + Clip.ClipId,
                    Enabled: true,
                    Interactive: true,
                    Selected: Clip.Selected));
            }
        }

        // timelinePlayhead: Bounds.X MUST equal Canvas.X + PlayheadX (NOT PlayheadX - 6).
        if (Snapshot.PlayheadX >= HeaderWidth && Snapshot.PlayheadX <= Bounds.Width)
        {
            var PlayheadLeft = Bounds.X + Snapshot.PlayheadX;
            var PlayheadWidth = MathF.Min(12.0f, MathF.Max(1.0f, Bounds.Right - PlayheadLeft));
            Children.Add(new UiCustomSemanticChild(
                SemanticId: "timelinePlayhead",
                Role: "slider",
                Bounds: new UiRect(PlayheadLeft, Bounds.Y, PlayheadWidth, Bounds.Height),
                Text: "Playhead",
                Value: FormatTime(Snapshot.CurrentTime),
                Enabled: true,
                Interactive: true));
        }

        return Children;
    }

    private string? ResolveSemanticTarget(UiRect Bounds, float LogicalX, float LogicalY)
    {
        if (ActiveDrag == DragMode.Playhead)
        {
            return "timelinePlayhead";
        }
        if (ActiveDrag == DragMode.Ruler)
        {
            return "timelineRuler";
        }

        var View = ViewProvider();
        if (View is null || Bounds.Width <= TimelineView.DefaultHeaderWidth + 1.0f || Bounds.Height <= 1.0f)
        {
            return null;
        }

        var HeaderWidth = TimelineView.DefaultHeaderWidth;
        var LocalX = LogicalX - Bounds.X;
        var LocalY = LogicalY - Bounds.Y;
        var Snapshot = View.BuildSnapshot(Bounds.Width, Bounds.Height, HeaderWidth);

        if (Snapshot.PlayheadX >= HeaderWidth &&
            Snapshot.PlayheadX <= Bounds.Width &&
            LocalY >= 0.0f &&
            LocalY <= PlayheadHitHeight &&
            MathF.Abs(LocalX - Snapshot.PlayheadX) <= PlayheadHitHalfWidth)
        {
            return "timelinePlayhead";
        }

        if (LocalY >= 0.0f && LocalY <= TimelineView.RulerHeight)
        {
            return "timelineRuler";
        }

        if (LocalX >= HeaderWidth && LocalY > TimelineView.RulerHeight)
        {
            var HitClip = HitTestClip(Snapshot, LocalX, LocalY);
            if (HitClip is not null)
            {
                return "timelineClip-" + HitClip.ClipId;
            }
        }

        return null;
    }

    private bool HandleCanvasPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        if (Button != 1)
        {
            return false;
        }
        var View = ViewProvider();
        var Canvas = CanvasWidget;
        if (View is null || Canvas is null)
        {
            return false;
        }
        var Bounds = Canvas.ArrangedBounds;
        if (Bounds.Width <= TimelineView.DefaultHeaderWidth + 1.0f || Bounds.Height <= 1.0f)
        {
            return false;
        }

        var HeaderWidth = TimelineView.DefaultHeaderWidth;
        var LocalX = X - Bounds.X;
        var LocalY = Y - Bounds.Y;
        var Snapshot = View.BuildSnapshot(Bounds.Width, Bounds.Height, HeaderWidth);

        if (Snapshot.PlayheadX >= HeaderWidth &&
            Snapshot.PlayheadX <= Bounds.Width &&
            LocalY >= 0.0f &&
            LocalY <= PlayheadHitHeight &&
            MathF.Abs(LocalX - Snapshot.PlayheadX) <= PlayheadHitHalfWidth)
        {
            ActiveDrag = DragMode.Playhead;
            Canvas.BeginPointerCapture();
            ScrubToPointerX(View, Bounds, X);
            return true;
        }

        if (LocalY >= 0.0f && LocalY <= TimelineView.RulerHeight)
        {
            ActiveDrag = DragMode.Ruler;
            Canvas.BeginPointerCapture();
            ScrubToPointerX(View, Bounds, X);
            return true;
        }

        if (LocalX >= HeaderWidth && LocalY > TimelineView.RulerHeight)
        {
            var HitClip = HitTestClip(Snapshot, LocalX, LocalY);
            if (HitClip is not null)
            {
                View.SelectClip(HitClip.ClipId);
                SyncDynamicControls();
                Canvas.InvalidatePaint();
                OnInteractiveMutation?.Invoke();
                return true;
            }
        }

        if (LocalY > TimelineView.RulerHeight)
        {
            for (var RowIndex = 0; RowIndex < Snapshot.Rows.Count; RowIndex++)
            {
                var Row = Snapshot.Rows[RowIndex];
                if (LocalY >= Row.Y && LocalY <= Row.Y + Row.Height)
                {
                    View.State.SelectedTrackId = Row.TrackId;
                    SyncDynamicControls();
                    Canvas.InvalidatePaint();
                    OnInteractiveMutation?.Invoke();
                    return true;
                }
            }
        }

        return false;
    }

    private bool HandleCanvasPointerMove(float X, float Y, uint Buttons, uint Modifiers)
    {
        if (ActiveDrag == DragMode.None)
        {
            return false;
        }
        var View = ViewProvider();
        var Canvas = CanvasWidget;
        if (View is null || Canvas is null)
        {
            return false;
        }
        ScrubToPointerX(View, Canvas.ArrangedBounds, X);
        return true;
    }

    private bool HandleCanvasPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        if (ActiveDrag == DragMode.None || Button != 1)
        {
            return false;
        }
        var View = ViewProvider();
        var Canvas = CanvasWidget;
        var Mutated = false;
        if (View is not null && Canvas is not null)
        {
            ScrubToPointerX(View, Canvas.ArrangedBounds, X);
            View.Pause();
            Mutated = true;
        }
        ActiveDrag = DragMode.None;
        Canvas?.EndPointerCapture();
        SyncDynamicControls();
        Canvas?.InvalidatePaint();
        if (!Mutated)
        {
            OnInteractiveMutation?.Invoke();
        }
        return true;
    }

    private void HandleCanvasPointerCancel()
    {
        if (ActiveDrag == DragMode.None)
        {
            return;
        }
        ActiveDrag = DragMode.None;
        CanvasWidget?.EndPointerCapture();
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
    }

    private bool HandleCanvasWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
    {
        var View = ViewProvider();
        var Canvas = CanvasWidget;
        if (View is null || Canvas is null || MathF.Abs(WheelY) <= 0.001f)
        {
            return false;
        }
        var ContentHeight = View.Document.Tracks.Count * TimelineView.DefaultRowHeight;
        var ViewportTracksHeight = MathF.Max(0.0f, Canvas.ArrangedBounds.Height - TimelineView.RulerHeight);
        var MaxScroll = MathF.Max(0.0f, ContentHeight - ViewportTracksHeight);
        if (MaxScroll <= 0.0f)
        {
            return false;
        }
        var NextScroll = Math.Clamp(View.State.VerticalScroll + WheelY * TimelineView.DefaultRowHeight, 0.0, MaxScroll);
        if (Math.Abs(NextScroll - View.State.VerticalScroll) <= 0.001)
        {
            return false;
        }
        View.State.VerticalScroll = NextScroll;
        Canvas.InvalidatePaint();
        return true;
    }

    private void ScrubToPointerX(TimelineView View, UiRect Bounds, float PointerX)
    {
        var LocalX = PointerX - Bounds.X;
        var TrackX = Math.Max(0.0, LocalX - TimelineView.DefaultHeaderWidth);
        var Seconds = (View.State.HorizontalScroll + TrackX) / View.State.PixelsPerSecond;
        var ClampedTime = Math.Clamp(Seconds, 0.0, View.Document.Duration);
        View.Pause();
        View.Seek(ClampedTime);
        SyncDynamicControls();
        CanvasWidget?.InvalidatePaint();
        StatusCallback?.Invoke($"Timeline cursor · {FormatTime(View.State.CurrentTime)}");
        OnInteractiveMutation?.Invoke();
    }

    private static TimelineViewClip? HitTestClip(TimelineViewSnapshot Snapshot, float LocalX, float LocalY)
    {
        for (var RowIndex = 0; RowIndex < Snapshot.Rows.Count; RowIndex++)
        {
            var Row = Snapshot.Rows[RowIndex];
            if (LocalY < Row.Y || LocalY > Row.Y + Row.Height)
            {
                continue;
            }
            for (var ClipIndex = Row.Clips.Count - 1; ClipIndex >= 0; ClipIndex--)
            {
                var Clip = Row.Clips[ClipIndex];
                var ClipWidth = MathF.Max(6.0f, Clip.Bounds.Width);
                if (LocalX >= Clip.Bounds.X &&
                    LocalX <= Clip.Bounds.X + ClipWidth &&
                    LocalY >= Clip.Bounds.Y &&
                    LocalY <= Clip.Bounds.Y + Clip.Bounds.Height)
                {
                    return Clip;
                }
            }
        }
        return null;
    }

    private static string FormatSelectedNotify(TimelineView View)
    {
        var SelectedId = View.State.SelectedClipId;
        if (!string.IsNullOrEmpty(SelectedId))
        {
            for (var TrackIndex = 0; TrackIndex < View.Document.Tracks.Count; TrackIndex++)
            {
                var Track = View.Document.Tracks[TrackIndex];
                for (var ClipIndex = 0; ClipIndex < Track.Clips.Count; ClipIndex++)
                {
                    var Clip = Track.Clips[ClipIndex];
                    if (string.Equals(Clip.ClipId, SelectedId, StringComparison.Ordinal))
                    {
                        return $"{Clip.PlayableId} · {FormatTime(Clip.Start)}";
                    }
                }
            }
        }
        return "Select a clip or add a notify";
    }

    private static string FormatTimeRange(double CurrentSeconds, double DurationSeconds)
    {
        return $"{FormatTime(CurrentSeconds)} / {FormatTime(DurationSeconds)}";
    }

    private static string FormatTime(double Seconds)
    {
        var Safe = Math.Max(0.0, Seconds);
        var Minutes = (int)(Safe / 60.0);
        var Remaining = Safe - Minutes * 60.0;
        return $"{Minutes:00}:{Remaining:00.000}";
    }
}
