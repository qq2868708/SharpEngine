using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.UI;

namespace SharpEngine.Editor;

[UiController("editor.ui.stats-profiler", "Editor Statistics and Profiler")]
public sealed partial class EditorStatsProfilerController : UiControllerBase
{
    public sealed record StatMetricRow(string Key, string Value, UiColor AccentColor);

    private const string TabOverview = "Overview";
    private const string TabGpu = "GPU & Cache";
    private const string TabWorld = "World & UI";

    [UiBindWidget("stats-tab-overview")]
    private ButtonWidget? TabOverviewButton;

    [UiBindWidget("stats-tab-gpu")]
    private ButtonWidget? TabGpuButton;

    [UiBindWidget("stats-tab-world")]
    private ButtonWidget? TabWorldButton;

    [UiBindWidget("stats-backend-text")]
    private TextWidget? BackendText;

    [UiBindWidget("stats-pause-check")]
    private CheckBoxWidget? PauseCheck;

    [UiBindWidget("stats-refresh-button")]
    private ButtonWidget? RefreshButton;

    [UiBindWidget("stats-fps-value")]
    private TextWidget? FpsValueText;

    [UiBindWidget("stats-frame-value")]
    private TextWidget? FrameValueText;

    [UiBindWidget("stats-scene-value")]
    private TextWidget? SceneValueText;

    [UiBindWidget("stats-tris-value")]
    private TextWidget? TrisValueText;

    [UiBindWidget("stats-cache-value")]
    private TextWidget? CacheValueText;

    [UiBindWidget("stats-mem-value")]
    private TextWidget? MemValueText;

    [UiBindWidget("stats-budget-bar")]
    private ProgressBarWidget? BudgetBar;

    [UiBindWidget("stats-breakdown-list")]
    private ListViewWidget? BreakdownList;

    private EditorRuntime? Runtime;
    private string ActiveTab = TabOverview;
    private bool Paused;
    private float SampleAccumulator;

    internal string CurrentTab
    {
        get
        {
            return ActiveTab;
        }
    }

    internal IReadOnlyList<StatMetricRow> BreakdownRows
    {
        get
        {
            if (BreakdownList is null)
            {
                return Array.Empty<StatMetricRow>();
            }
            return BreakdownList.Items.OfType<StatMetricRow>().ToArray();
        }
    }

    internal void AttachRuntime(EditorRuntime Editor)
    {
        Runtime = Editor;
        UpdateTabButtonStyles();
        RefreshTelemetryNow();
    }

    internal void SwitchTab(string TabName)
    {
        if (string.Equals(ActiveTab, TabName, StringComparison.Ordinal))
        {
            return;
        }
        ActiveTab = TabName;
        UpdateTabButtonStyles();
        PlayAnimation("tabSwitch", true);
        RefreshTelemetryNow();
    }

    internal void SampleIfDue(float DeltaSeconds)
    {
        if (Paused || Runtime is null)
        {
            return;
        }
        SampleAccumulator += MathF.Max(0.0f, DeltaSeconds);
        if (SampleAccumulator < 0.25f)
        {
            return;
        }
        SampleAccumulator = 0.0f;
        RefreshTelemetryNow();
    }

    internal void ResetSampleTimer()
    {
        SampleAccumulator = 0.0f;
    }

    internal void RefreshTelemetryNow()
    {
        if (Runtime is null)
        {
            return;
        }
        var Telemetry = Runtime.CollectRenderTelemetryNode();
        var Timing = Telemetry["timingMilliseconds"]?.AsObject();
        var Cache = Telemetry["cache"]?.AsObject();
        var Gpu = Telemetry["gpuScene"]?.AsObject();
        var Native = Telemetry["native"]?.AsObject();

        var Backend = Telemetry["backend"]?.GetValue<string>() ?? "unavailable";
        var VSync = ReadBool(Telemetry["vsync"]);
        var Validation = ReadBool(Telemetry["validation"]);
        var SampleCount = (int)ReadInt64(Timing?["sampleCount"]);
        var FrameAvg = ReadDouble(Timing?["frameAverage"]);
        var FrameP95 = ReadDouble(Timing?["frameP95"]);
        var SceneAvg = ReadDouble(Timing?["sceneAverage"]);
        var SceneP95 = ReadDouble(Timing?["sceneP95"]);
        var Fps = FrameAvg > 0.01 ? 1000.0 / FrameAvg : 0.0;

        var CacheHits = ReadUInt64(Cache?["hits"]);
        var CacheMisses = ReadUInt64(Cache?["misses"]);
        var CacheRebuilds = ReadUInt64(Cache?["rebuilds"]);
        var ResidentPayloads = ReadUInt64(Cache?["residentPayloads"]);
        var ResidentBytes = ReadUInt64(Cache?["residentBytes"]);

        var TriVerts = ReadUInt64(Native?["triangleVertices"]);
        var LineVerts = ReadUInt64(Native?["lineVertices"]);
        var FramesSubmitted = ReadUInt64(Native?["framesSubmitted"]);
        var GpuSupported = ReadBool(Gpu?["supported"]);
        var GpuAttempts = ReadUInt64(Gpu?["submissionAttempts"]);
        var GpuSubmitted = ReadUInt64(Gpu?["submittedFrames"]);
        var CpuFallbacks = ReadUInt64(Gpu?["cpuFallbackFrames"]);

        var HeapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        var Summary = Runtime.CollectWorldAndUiSummary();

        SetTextIfChanged(BackendText, $"Backend: {Backend}");
        SetTextIfChanged(FpsValueText, SampleCount > 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F1} FPS", Fps) : "-- FPS");
        SetTextIfChanged(FrameValueText, string.Format(CultureInfo.InvariantCulture, "{0:F2} ms", FrameAvg));
        SetTextIfChanged(SceneValueText, string.Format(CultureInfo.InvariantCulture, "{0:F2} ms", SceneAvg));
        SetTextIfChanged(TrisValueText, string.Format(CultureInfo.InvariantCulture, "{0} tris", TriVerts / 3));
        SetTextIfChanged(CacheValueText, string.Format(CultureInfo.InvariantCulture, "{0} hits / {1:F1} MB", CacheHits, ResidentBytes / (1024.0 * 1024.0)));
        SetTextIfChanged(MemValueText, string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", HeapMb));

        if (BudgetBar is not null)
        {
            var ClampedFrame = Math.Clamp(FrameAvg, 0.0, 33.33);
            if (Math.Abs(BudgetBar.Value - ClampedFrame) > 0.05)
            {
                BudgetBar.Value = ClampedFrame;
            }
        }

        if (BreakdownList is null)
        {
            return;
        }

        var Rows = new List<object?>();
        if (string.Equals(ActiveTab, TabOverview, StringComparison.Ordinal))
        {
            Rows.Add(new StatMetricRow("Samples Window", $"{SampleCount} frames", new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("Frame Avg / P95", string.Format(CultureInfo.InvariantCulture, "{0:F2} ms / {1:F2} ms", FrameAvg, FrameP95), new UiColor(63, 185, 80, 255)));
            Rows.Add(new StatMetricRow("Scene Avg / P95", string.Format(CultureInfo.InvariantCulture, "{0:F2} ms / {1:F2} ms", SceneAvg, SceneP95), new UiColor(88, 166, 255, 255)));
            Rows.Add(new StatMetricRow("Managed Heap", string.Format(CultureInfo.InvariantCulture, "{0:F2} MB", HeapMb), new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("World Entities", $"{Summary.EntityCount} total ({Summary.MeshCount} meshes)", new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("Asset Registry", $"{Summary.EngineAssets} engine / {Summary.ProjectAssets} project", new UiColor(172, 186, 204, 255)));
            Rows.Add(new StatMetricRow("Native UI Canvases", $"{Summary.CanvasCount} active slots", new UiColor(88, 166, 255, 255)));
        }
        else if (string.Equals(ActiveTab, TabGpu, StringComparison.Ordinal))
        {
            Rows.Add(new StatMetricRow("Renderer Backend", $"{Backend} (vsync={VSync}, validation={Validation})", new UiColor(88, 166, 255, 255)));
            Rows.Add(new StatMetricRow("GPU Scene Path", $"supported={GpuSupported} | attempts={GpuAttempts} | submitted={GpuSubmitted} | fallback={CpuFallbacks}", new UiColor(63, 185, 80, 255)));
            Rows.Add(new StatMetricRow("Native Frames", $"{FramesSubmitted} submitted", new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("Geometry Vertices", $"{TriVerts} tri verts / {LineVerts} line verts", new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("GPU Cache Activity", $"{CacheHits} hits / {CacheMisses} misses / {CacheRebuilds} rebuilds", new UiColor(210, 153, 34, 255)));
            Rows.Add(new StatMetricRow("Resident Cache", $"{ResidentPayloads} payloads ({ResidentBytes} bytes)", new UiColor(172, 186, 204, 255)));
        }
        else
        {
            Rows.Add(new StatMetricRow("Active World", Summary.WorldName, new UiColor(88, 166, 255, 255)));
            Rows.Add(new StatMetricRow("Play Phase", Summary.PlayStateName, new UiColor(63, 185, 80, 255)));
            Rows.Add(new StatMetricRow("Scene Entities", $"{Summary.EntityCount} entities ({Summary.MeshCount} meshes, {Summary.LightCount} lights)", new UiColor(224, 232, 240, 255)));
            Rows.Add(new StatMetricRow("Assets Loaded", $"{Summary.EngineAssets} engine + {Summary.ProjectAssets} project", new UiColor(172, 186, 204, 255)));
            Rows.Add(new StatMetricRow("UI Canvases", $"{Summary.CanvasCount} mounted native canvas hosts", new UiColor(88, 166, 255, 255)));
        }
        BreakdownList.Items = Rows;
    }

    protected override void OnMount()
    {
        if (TabOverviewButton is not null)
        {
            TabOverviewButton.Clicked += () => SwitchTab(TabOverview);
        }
        if (TabGpuButton is not null)
        {
            TabGpuButton.Clicked += () => SwitchTab(TabGpu);
        }
        if (TabWorldButton is not null)
        {
            TabWorldButton.Clicked += () => SwitchTab(TabWorld);
        }
        if (PauseCheck is not null)
        {
            Paused = PauseCheck.Checked;
            PauseCheck.CheckedChanged += Checked =>
            {
                Paused = Checked;
                if (!Paused)
                {
                    SampleAccumulator = 0.25f;
                }
            };
        }
        if (RefreshButton is not null)
        {
            RefreshButton.Clicked += RefreshTelemetryNow;
        }
        if (BreakdownList is not null)
        {
            BreakdownList.ItemFactory = BuildMetricRow;
            BreakdownList.CopyTextSelector = Item =>
            {
                var Metric = Item as StatMetricRow;
                return Metric is null ? string.Empty : $"{Metric.Key}: {Metric.Value}";
            };
            BreakdownList.ContextMenuRequested += OnBreakdownContextMenu;
        }
        UpdateTabButtonStyles();
    }

    private IReadOnlyList<UiPopupMenuItem>? OnBreakdownContextMenu(float X, float Y)
    {
        if (BreakdownList is null)
        {
            return null;
        }
        var Selected = BreakdownList.SelectedIndex >= 0 && BreakdownList.SelectedIndex < BreakdownList.Items.Count
            ? BreakdownList.Items[BreakdownList.SelectedIndex] as StatMetricRow
            : null;
        return
        [
            new UiPopupMenuItem(
                "Copy Metric",
                () =>
                {
                    if (Selected is not null)
                    {
                        UiClipboard.SetText($"{Selected.Key}: {Selected.Value}");
                    }
                },
                Enabled: Selected is not null,
                Shortcut: "Ctrl+C"),
            new UiPopupMenuItem(
                "Copy All Metrics",
                () =>
                {
                    var Joined = string.Join(Environment.NewLine, BreakdownRows.Select(R => $"{R.Key}: {R.Value}"));
                    if (!string.IsNullOrEmpty(Joined))
                    {
                        UiClipboard.SetText(Joined);
                    }
                },
                Enabled: BreakdownRows.Count > 0),
            new UiPopupMenuItem(string.Empty, IsSeparator: true),
            new UiPopupMenuItem("Refresh Now", RefreshTelemetryNow),
        ];
    }

    private void UpdateTabButtonStyles()
    {
        ApplyTabStyle(TabOverviewButton, string.Equals(ActiveTab, TabOverview, StringComparison.Ordinal));
        ApplyTabStyle(TabGpuButton, string.Equals(ActiveTab, TabGpu, StringComparison.Ordinal));
        ApplyTabStyle(TabWorldButton, string.Equals(ActiveTab, TabWorld, StringComparison.Ordinal));
    }

    private static void ApplyTabStyle(ButtonWidget? Button, bool Active)
    {
        if (Button is null)
        {
            return;
        }
        Button.LocalStyle = Active
            ? new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(31, 47, 66, 255),
                BorderColor = new UiColor(88, 166, 255, 255),
                BorderThickness = 1.0f,
                TextColor = new UiColor(235, 242, 250, 255),
            }
            : new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(25, 31, 39, 255),
                BorderColor = new UiColor(48, 54, 61, 255),
                BorderThickness = 1.0f,
                TextColor = new UiColor(156, 173, 194, 255),
            };
    }

    private static void SetTextIfChanged(TextWidget? Target, string Value)
    {
        if (Target is not null && !string.Equals(Target.Text, Value, StringComparison.Ordinal))
        {
            Target.Text = Value;
        }
    }

    private static bool ReadBool(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return false;
        }
        bool Result;
        if (Val.TryGetValue<bool>(out Result))
        {
            return Result;
        }
        return false;
    }

    private static long ReadInt64(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return 0;
        }
        object? Raw = Val.GetValue<object?>();
        if (Raw is null)
        {
            return 0;
        }
        if (Raw is System.Text.Json.JsonElement Element && Element.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            long Parsed;
            return Element.TryGetInt64(out Parsed) ? Parsed : (long)Element.GetDouble();
        }
        return Convert.ToInt64(Raw, CultureInfo.InvariantCulture);
    }

    private static ulong ReadUInt64(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return 0UL;
        }
        object? Raw = Val.GetValue<object?>();
        if (Raw is null)
        {
            return 0UL;
        }
        if (Raw is System.Text.Json.JsonElement Element && Element.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            ulong Parsed;
            return Element.TryGetUInt64(out Parsed) ? Parsed : (ulong)Math.Max(0.0, Element.GetDouble());
        }
        return Convert.ToUInt64(Raw, CultureInfo.InvariantCulture);
    }

    private static double ReadDouble(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return 0.0;
        }
        object? Raw = Val.GetValue<object?>();
        if (Raw is null)
        {
            return 0.0;
        }
        if (Raw is System.Text.Json.JsonElement Element && Element.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            return Element.GetDouble();
        }
        return Convert.ToDouble(Raw, CultureInfo.InvariantCulture);
    }

    private static UiWidget BuildMetricRow(int Index, object? Item)
    {
        var Metric = Item as StatMetricRow;
        if (Metric is null)
        {
            return new HorizontalStackWidget();
        }
        return EditorBuiltInRetainedTools.CreateLabeledMetricRow(Metric.Key, Metric.Value, Metric.AccentColor);
    }
}

internal sealed class EditorStatsProfilerPane : IEditorPaneExtension
{
    private readonly EditorRuntime Runtime;
    private UiScreenInstance? ScreenInstance;

    public EditorStatsProfilerPane(EditorRuntime Runtime)
    {
        this.Runtime = Runtime;
    }

    public string PaneId
    {
        get
        {
            return "stats-profiler";
        }
    }

    public string Title
    {
        get
        {
            return "Statistics & Profiler";
        }
    }

    public bool DefaultVisible
    {
        get
        {
            return false;
        }
    }

    internal EditorStatsProfilerController? Controller
    {
        get;
        private set;
    }

    public UiWidget BuildRoot(EditorPaneContext Context)
    {
        ScreenInstance?.Dispose();
        var Assets = Context.Assets ?? Runtime.GetAssetRegistryOrFallback();
        var Doc = EditorBuiltInRetainedTools.LoadBuiltInDocument(Runtime.EngineRootPath, "StatsProfiler.sui");
        var Instantiator = new UiScreenInstantiator(Assets);
        ScreenInstance = Instantiator.Instantiate(Doc);
        Controller = ScreenInstance.GetController<EditorStatsProfilerController>();
        Controller?.AttachRuntime(Runtime);
        return ScreenInstance.Root;
    }

    public void Tick(EditorPaneContext Context, float DeltaSeconds)
    {
        Controller?.SampleIfDue(DeltaSeconds);
        ScreenInstance?.Tick(DeltaSeconds);
    }

    public void OnClosed(EditorPaneContext Context)
    {
        Controller?.ResetSampleTimer();
    }
}
