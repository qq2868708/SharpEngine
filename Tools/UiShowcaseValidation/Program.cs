using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.UI;
using SharpEngine.World;

var EngineRoot = FindEngineRoot(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var ShowcaseRoot = Path.Combine(EngineRoot, "Examples", "UiShowcase");
var ShowcaseManifest = Path.Combine(ShowcaseRoot, "UiShowcase.sharpproject");
var ShowcaseWorldPath = Path.Combine(ShowcaseRoot, "Content", "Worlds", "Showcase.sworld");

var Assertions = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException("FAILED: " + Message);
    }
    Assertions++;
}

var ValidationRoot = Path.Combine(EngineRoot, "Saved", "Validation", "UiShowcase", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(ValidationRoot);

try
{
    Console.WriteLine("[UiShowcaseValidation] Phase 1: Building UiShowcase modules for Game & Editor...");
    BuildProjectTarget(EngineRoot, ShowcaseManifest, "Game", Check);
    BuildProjectTarget(EngineRoot, ShowcaseManifest, "Editor", Check);

    var GameBinDir = Path.Combine(ShowcaseRoot, "Binaries", "Win64", "Debug", "Game");
    var EditorBinDir = Path.Combine(ShowcaseRoot, "Binaries", "Win64", "Debug", "Editor");
    var GameRuntimeDll = Path.Combine(GameBinDir, "UiShowcase.Runtime.dll");
    var GameModulesManifest = Path.Combine(GameBinDir, "modules.runtime.json");
    var EditorModuleDll = Path.Combine(EditorBinDir, "UiShowcase.Editor.dll");
    Check(File.Exists(GameRuntimeDll) && File.Exists(GameModulesManifest),
        "Game build must emit UiShowcase.Runtime.dll and modules.runtime.json");
    Check(File.Exists(EditorModuleDll),
        "Editor build must emit UiShowcase.Editor.dll");

    Console.WriteLine("[UiShowcaseValidation] Phase 2: Validating schemas, style parts/states, Source Generator contracts, and registries...");
    var Assets = AssetRegistry.Load(EngineRoot, ShowcaseRoot, ShowcaseManifest);
    var AssetErrors = Assets.Diagnostics.Where(Diagnostic => Diagnostic.IsError).ToArray();
    Check(AssetErrors.Length == 0,
        $"AssetRegistry must load UiShowcase with zero errors: {string.Join("; ", AssetErrors.Select(Item => Item.Message))}");

    var DarkThemeAsset = LoadThemeAsset(Assets, "project://ui/showcase-dark-theme");
    var LightThemeAsset = LoadThemeAsset(Assets, "project://ui/showcase-light-theme");
    var DarkTokens = DarkThemeAsset.ToThemeTokens();
    var LightTokens = LightThemeAsset.ToThemeTokens();
    var StyleAsset = LoadStyleAsset(Assets, "project://ui/showcase-styles");
    var StatCardDoc = LoadDocumentAsset(Assets, "project://ui/stat-card");
    var DashboardDoc = LoadDocumentAsset(Assets, "project://ui/showcase-dashboard");
    var ModalDoc = LoadDocumentAsset(Assets, "project://ui/confirm-modal");

    Check(DarkThemeAsset.Colors.Count >= 20 && LightThemeAsset.Colors.Count >= 20,
        "Dark and Light .suitheme assets must define full color token palettes");
    Check(StyleAsset.Styles.ContainsKey("showcase-btn-primary") &&
        StyleAsset.Styles["showcase-btn-primary"].Hovered is not null &&
        StyleAsset.Styles["showcase-btn-primary"].Pressed is not null &&
        StyleAsset.Styles["showcase-btn-primary"].Disabled is not null &&
        StyleAsset.Styles["showcase-btn-primary"].Focused is not null,
        "ShowcaseStyles.suistyle must define complete 5-state interactive presets");

    // Verify per-control checked/selected states and sub-parts in ShowcaseStyles.suistyle
    var SliderPreset = StyleAsset.Styles["showcase-slider"];
    var CheckBoxPreset = StyleAsset.Styles["showcase-checkbox"];
    var ProgressPreset = StyleAsset.Styles["showcase-progress"];
    var ListViewPreset = StyleAsset.Styles["showcase-listview"];
    var TreeViewPreset = StyleAsset.Styles["showcase-treeview"];
    var ScrollViewPreset = StyleAsset.Styles["showcase-scrollview"];
    Check(SliderPreset.Parts is not null &&
        SliderPreset.Parts.ContainsKey("track") &&
        SliderPreset.Parts.ContainsKey("fill") &&
        SliderPreset.Parts.ContainsKey("thumb"),
        "showcase-slider must define track, fill, and thumb parts");
    Check(CheckBoxPreset.Checked is not null &&
        CheckBoxPreset.Parts is not null &&
        CheckBoxPreset.Parts.ContainsKey("box") &&
        CheckBoxPreset.Parts.ContainsKey("checkmark"),
        "showcase-checkbox must define checked state and box/checkmark parts");
    Check(ProgressPreset.Parts is not null &&
        ProgressPreset.Parts.ContainsKey("track") &&
        ProgressPreset.Parts.ContainsKey("fill"),
        "showcase-progress must define track and fill parts");
    Check(ListViewPreset.Selected is not null &&
        ListViewPreset.Parts is not null &&
        ListViewPreset.Parts.ContainsKey("row") &&
        ListViewPreset.Parts.ContainsKey("selectedRow") &&
        ListViewPreset.Parts.ContainsKey("scrollbarTrack") &&
        ListViewPreset.Parts.ContainsKey("scrollbarThumb"),
        "showcase-listview must define selected state and row/selectedRow/scrollbar parts");
    Check(TreeViewPreset.Selected is not null &&
        TreeViewPreset.Parts is not null &&
        TreeViewPreset.Parts.ContainsKey("row") &&
        TreeViewPreset.Parts.ContainsKey("selectedRow") &&
        TreeViewPreset.Parts.ContainsKey("chevron"),
        "showcase-treeview must define selected state and row/selectedRow/chevron parts");
    Check(ScrollViewPreset.Parts is not null &&
        ScrollViewPreset.Parts.ContainsKey("scrollbarTrack") &&
        ScrollViewPreset.Parts.ContainsKey("scrollbarThumb"),
        "showcase-scrollview must define scrollbarTrack and scrollbarThumb parts");

    // Verify UiStyleAsset round-trip preserves checked, selected, and parts losslessly
    var StyleSerialized = StyleAsset.Serialize();
    var StyleRoundTrip = UiStyleAsset.Parse(StyleSerialized, "roundtrip.suistyle");
    Check(StyleRoundTrip.Serialize() == StyleSerialized &&
        StyleRoundTrip.Styles["showcase-checkbox"].Checked is not null &&
        StyleRoundTrip.Styles["showcase-slider"].Parts!.ContainsKey("thumb"),
        "UiStyleAsset with checked/selected/parts must round-trip deterministically");

    Check(StatCardDoc.Parameters.Count == 4 &&
        DashboardDoc.ViewModelContract == "showcase.dashboard@1" &&
        DashboardDoc.Controller == "showcase.dashboard-ctrl" &&
        DashboardDoc.Animations.Count == 2 &&
        ModalDoc.ViewModelContract == "showcase.confirm-modal@1" &&
        ModalDoc.Controller == "showcase.confirm-modal-ctrl" &&
        ModalDoc.Animations.Count == 1,
        "All .sui documents must parse cleanly with contracts, controllers, parameters, and animations");

    var ComponentReg = ComponentRegistry.CreateBuiltin();
    var WorldDoc = WorldDocument.Load(ShowcaseWorldPath, ComponentReg);
    WorldDoc.Data.Validate(ComponentReg, cook: true);
    var WorldSerialized = WorldDoc.Data.Serialize();
    Check(SceneData.Parse(WorldSerialized, ComponentReg).Serialize() == WorldSerialized &&
        WorldDoc.ActiveCamera is not null,
        "Showcase.sworld must pass strict v3 Cook validation and deterministic round-trip");

    var Loader = new ShowcaseModuleLoadContext(GameBinDir);
    var RuntimeAsm = Loader.LoadFromAssemblyPath(GameRuntimeDll);
    RuntimeHelpers.RunModuleConstructor(RuntimeAsm.ManifestModule.ModuleHandle);
    UiCustomWidgetRegistry.RegisterAssembly(RuntimeAsm);
    UiControllerRegistry.RegisterAssembly(RuntimeAsm);
    UiBehaviorRegistry.RegisterAssembly(RuntimeAsm);

    var DashboardVmType = RuntimeAsm.GetType("UiShowcase.Runtime.ShowcaseDashboardViewModel")!;
    var ModalVmType = RuntimeAsm.GetType("UiShowcase.Runtime.ConfirmModalViewModel")!;
    var DashboardCtrlType = RuntimeAsm.GetType("UiShowcase.Runtime.ShowcaseDashboardController")!;
    var StatCardCtrlType = RuntimeAsm.GetType("UiShowcase.Runtime.StatCardController")!;
    var ModalCtrlType = RuntimeAsm.GetType("UiShowcase.Runtime.ConfirmModalController")!;
    var AccentBehType = RuntimeAsm.GetType("UiShowcase.Runtime.InteractiveAccentBehavior")!;
    var DragBehType = RuntimeAsm.GetType("UiShowcase.Runtime.InventoryItemDragBehavior")!;
    var DropBehType = RuntimeAsm.GetType("UiShowcase.Runtime.EquipmentSlotDropBehavior")!;

    Check(typeof(IUiGeneratedViewModel).IsAssignableFrom(DashboardVmType) &&
        typeof(IUiGeneratedViewModel).IsAssignableFrom(ModalVmType),
        "Source Generator must implement IUiGeneratedViewModel on ShowcaseDashboardViewModel and ConfirmModalViewModel");
    Check(typeof(IUiGeneratedController).IsAssignableFrom(DashboardCtrlType) &&
        typeof(IUiGeneratedController).IsAssignableFrom(StatCardCtrlType) &&
        typeof(IUiGeneratedController).IsAssignableFrom(ModalCtrlType),
        "Source Generator must implement IUiGeneratedController on all [UiController] partial classes");
    Check(typeof(IUiGeneratedBehavior).IsAssignableFrom(AccentBehType) &&
        typeof(IUiGeneratedBehavior).IsAssignableFrom(DragBehType) &&
        typeof(IUiGeneratedBehavior).IsAssignableFrom(DropBehType),
        "Source Generator must implement IUiGeneratedBehavior on all [UiBehavior] partial classes");
    var HasDashContract = UiViewModelRegistry.TryGetContract("showcase.dashboard@1", out var DashContract);
    var HasModContract = UiViewModelRegistry.TryGetContract("showcase.confirm-modal@1", out var ModContract);
    Check(HasDashContract && DashContract is not null && HasModContract && ModContract is not null,
        "UiViewModelRegistry must contain source-generated contracts for showcase.dashboard@1 and showcase.confirm-modal@1");
    var HasGaugeMeta = UiCustomWidgetRegistry.TryGetMetadata("showcase.radial-gauge", out var GaugeMeta);
    var HasSparkMeta = UiCustomWidgetRegistry.TryGetMetadata("showcase.sparkline", out var SparkMeta);
    Check(HasGaugeMeta && GaugeMeta is not null && HasSparkMeta && SparkMeta is not null,
        "UiCustomWidgetRegistry must register showcase.radial-gauge and showcase.sparkline");

    Console.WriteLine("[UiShowcaseValidation] Phase 3: Driving every Retained UI feature via public zero-reflection API...");
    var DashboardVm = Activator.CreateInstance(DashboardVmType)!;
    var Instantiator = new UiScreenInstantiator(Assets);
    using var Screen = Instantiator.Instantiate(DashboardDoc, DashboardVm, DocumentAssetId: "project://ui/showcase-dashboard");
    Check(Screen.Diagnostics.Count == 0,
        $"ShowcaseDashboard.sui instantiation must produce zero diagnostics: {string.Join("; ", Screen.Diagnostics.Select(D => $"{D.Code}:{D.Message}"))}");

    var Controller = Screen.RootController!;
    Check(Controller is IUiGeneratedController, "Mounted RootController must be a generated controller instance");
    DashboardCtrlType.GetProperty("ThemeAssetRegistry")!.SetValue(Controller, Assets);
    DashboardCtrlType.GetProperty("ThemeProjectRoot")!.SetValue(Controller, ShowcaseRoot);

    var Host = new UiHost("ui-showcase", "main")
    {
        Theme = Screen.Theme,
        ReferenceSize = new UiSize(DashboardDoc.ReferenceSize.Width, DashboardDoc.ReferenceSize.Height),
        Root = Screen.Root,
    };

    var HostDriver = new HeadlessUiHostDriver(Host);

    // 3.1 Declarative entrance animation progression
    var MainWorkspace = Host.FindById("main-workspace")!;
    Check(MainWorkspace.RenderOpacityMultiplier < 0.1f && MainWorkspace.RenderOffsetY > 10.0f,
        "AutoPlay dashboard-entrance animation must initialize main-workspace opacity near 0 and offsetY > 10");

    for (var Frame = 0; Frame < 35; Frame++)
    {
        Screen.Tick(1.0f / 60.0f);
        Host.Update(1.0f / 60.0f, 1280.0f, 720.0f);
    }

    Check(MainWorkspace.RenderOpacityMultiplier > 0.99f && MathF.Abs(MainWorkspace.RenderOffsetY) < 0.1f,
        $"dashboard-entrance animation must complete smoothly (opacity={MainWorkspace.RenderOpacityMultiplier:0.00}, offsetY={MainWorkspace.RenderOffsetY:0.00})");

    // 3.2 Custom [UiWidget] paint output (using native AddArcStroke & AddCircleFilled) & telemetry ticks
    var ReactorGauge = Host.FindById("gauge-reactor")!;
    var PowerGauge = Host.FindById("gauge-combat-power")!;
    var Sparkline = Host.FindById("sparkline-telemetry")!;
    var ReactorPaintCount = (int)ReactorGauge.GetType().GetProperty("PaintCount")!.GetValue(ReactorGauge)!;
    var SparkPaintCount = (int)Sparkline.GetType().GetProperty("PaintCount")!.GetValue(Sparkline)!;
    Check(ReactorGauge.ArrangedBounds.Width > 80.0f && ReactorGauge.ArrangedBounds.Height > 80.0f && ReactorPaintCount > 0,
        $"RadialGaugeWidget must lay out and self-paint (bounds={ReactorGauge.ArrangedBounds}, paints={ReactorPaintCount})");
    Check(Sparkline.ArrangedBounds.Width > 200.0f && Sparkline.ArrangedBounds.Height > 60.0f && SparkPaintCount > 0,
        $"SparklineChartWidget must lay out and self-paint (bounds={Sparkline.ArrangedBounds}, paints={SparkPaintCount})");
    Check(Host.LastDrawCommandCount > 0 && Host.LastVertexCount > 500,
        $"Custom widgets + dashboard must emit rich canvas geometry (cmds={Host.LastDrawCommandCount}, verts={Host.LastVertexCount})");

    // 3.2b Verify all 4 native vector primitives + unified atlas batching
    var VectorHost = new UiHost("vector-probe", "main")
    {
        Theme = DarkTokens,
        ReferenceSize = new UiSize(320.0f, 240.0f),
        Root = new VectorPrimitiveProbeWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        },
    };
    VectorHost.ForceLayoutAndPaint(320.0f, 240.0f, out _, out _);
    Check(VectorHost.LastVertexCount > 60 &&
        VectorHost.LastIndexCount > 120 &&
        VectorHost.LastIndexCount % 3 == 0 &&
        VectorHost.LastDrawCommandCount == 1,
        $"All 4 vector primitives + solid fills + text must batch into 1 unified draw command with non-degenerate geometry (cmds={VectorHost.LastDrawCommandCount}, verts={VectorHost.LastVertexCount}, indices={VectorHost.LastIndexCount})");

    // 3.2c Verify resolved sub-parts & checked/selected styles on instantiated showcase controls
    var SliderForParts = (SliderWidget)Host.FindById("slider-reactor-output")!;
    var CheckBoxForParts = (CheckBoxWidget)Host.FindById("checkbox-telemetry-grid")!;
    var ProgressForParts = (ProgressBarWidget)Host.FindById("progress-reactor")!;
    var ListViewForParts = (ListViewWidget)Host.FindById("inventory-list-view")!;
    var TreeViewForParts = (TreeViewWidget)Host.FindById("skill-tree-view")!;
    Check(SliderForParts.Style is not null &&
        SliderForParts.Style.GetPart("track") is not null &&
        SliderForParts.Style.GetPart("fill") is not null &&
        SliderForParts.Style.GetPart("thumb") is not null &&
        SliderForParts.Style.GetPart("thumb")!.Size == 16.0f,
        "Instantiated SliderWidget must resolve track/fill/thumb sub-parts");
    Check(CheckBoxForParts.Style is not null &&
        CheckBoxForParts.Style.Checked is not null &&
        CheckBoxForParts.Style.GetPart("box") is not null &&
        CheckBoxForParts.Style.GetPart("checkmark") is not null,
        "Instantiated CheckBoxWidget must resolve Checked state and box/checkmark sub-parts");
    Check(ProgressForParts.Style is not null &&
        ProgressForParts.Style.GetPart("track") is not null &&
        ProgressForParts.Style.GetPart("fill") is not null,
        "Instantiated ProgressBarWidget must resolve track/fill sub-parts");
    Check(ListViewForParts.Style is not null &&
        ListViewForParts.Style.Selected is not null &&
        ListViewForParts.Style.GetPart("row") is not null &&
        ListViewForParts.Style.GetPart("selectedRow") is not null &&
        ListViewForParts.Style.GetPart("scrollbarTrack") is not null &&
        ListViewForParts.Style.GetPart("scrollbarThumb") is not null,
        "Instantiated ListViewWidget must resolve Selected state and row/scrollbar sub-parts");
    Check(TreeViewForParts.Style is not null &&
        TreeViewForParts.Style.Selected is not null &&
        TreeViewForParts.Style.GetPart("row") is not null &&
        TreeViewForParts.Style.GetPart("selectedRow") is not null &&
        TreeViewForParts.Style.GetPart("chevron") is not null,
        "Instantiated TreeViewWidget must resolve Selected state and row/chevron sub-parts");

    // 3.3 Custom [UiBehavior] hover, press & tick
    var ThemeToggleBtn = (ButtonWidget)Host.FindById("btn-theme-toggle")!;
    var AccentBehavior = ThemeToggleBtn.Behaviors.First(Beh => Beh.GetType() == AccentBehType);
    var BtnCenterX = (int)(ThemeToggleBtn.ArrangedBounds.X + ThemeToggleBtn.ArrangedBounds.Width * 0.5f);
    var BtnCenterY = (int)(ThemeToggleBtn.ArrangedBounds.Y + ThemeToggleBtn.ArrangedBounds.Height * 0.5f);
    HostDriver.PointerMove(BtnCenterX, BtnCenterY);
    for (var Step = 0; Step < 8; Step++)
    {
        Host.Update(0.016f, 1280.0f, 720.0f);
    }
    var HoverCount = (int)AccentBehType.GetProperty("HoverCount")!.GetValue(AccentBehavior)!;
    var TickCount = (int)AccentBehType.GetProperty("TickCount")!.GetValue(AccentBehavior)!;
    Check(HoverCount >= 1 && TickCount >= 8 && ThemeToggleBtn.RenderScale > 1.005f,
        $"InteractiveAccentBehavior must respond to hover and animate scale (hover={HoverCount}, ticks={TickCount}, scale={ThemeToggleBtn.RenderScale:0.000})");

    // 3.4 WidgetUse parameter overrides & Slot injection
    var PowerCardCtrl = DashboardCtrlType.GetProperty("PowerStatCard")!.GetValue(Controller)!;
    var ShieldCardCtrl = DashboardCtrlType.GetProperty("ShieldStatCard")!.GetValue(Controller)!;
    var SyncCardCtrl = DashboardCtrlType.GetProperty("SyncStatCard")!.GetValue(Controller)!;
    Check(string.Equals((string)StatCardCtrlType.GetProperty("Label")!.GetValue(PowerCardCtrl)!, "COMBAT POWER", StringComparison.Ordinal) &&
        string.Equals((string)StatCardCtrlType.GetProperty("Delta")!.GetValue(PowerCardCtrl)!, "+12% OVERCLOCK", StringComparison.Ordinal) &&
        string.Equals((string)StatCardCtrlType.GetProperty("Label")!.GetValue(ShieldCardCtrl)!, "SHIELD INTEGRITY", StringComparison.Ordinal) &&
        string.Equals((string)StatCardCtrlType.GetProperty("Label")!.GetValue(SyncCardCtrl)!, "ARSENAL INDEX", StringComparison.Ordinal),
        "WidgetUse instances must receive distinct parameter overrides on StatCardController without JSON-escaping '+'");
    var InjectedBadge = Host.FindById("stat-power-slot-badge") as TextWidget;
    var InjectedBar = Host.FindById("stat-shield-slot-bar") as ProgressBarWidget;
    var EnginePill = Host.FindById("header-engine-pill") as TextWidget;
    var UnpaddedMeasureText = new TextWidget
    {
        Text = "TIER IV",
        LocalStyle = new UiLocalStyleOverrides
        {
            FontRole = UiFontRole.Mono,
            FontSize = 11.0f,
            Padding = UiThickness.Zero,
        },
    };
    var PaddedMeasureText = new TextWidget
    {
        Text = "TIER IV",
        LocalStyle = new UiLocalStyleOverrides
        {
            FontRole = UiFontRole.Mono,
            FontSize = 11.0f,
            Padding = new UiThickness(10.0f, 4.0f, 10.0f, 4.0f),
        },
    };
    var UnpaddedSize = UnpaddedMeasureText.Measure(new UiSize(400.0f, 100.0f));
    var PaddedSize = PaddedMeasureText.Measure(new UiSize(400.0f, 100.0f));
    Check(MathF.Abs((PaddedSize.Width - UnpaddedSize.Width) - 20.0f) < 0.05f &&
        MathF.Abs((PaddedSize.Height - UnpaddedSize.Height) - 8.0f) < 0.05f,
        $"TextWidget.MeasureCore must include Appearance.Padding (unpadded={UnpaddedSize}, padded={PaddedSize})");
    Check(InjectedBadge is not null && InjectedBadge.Text == "TIER IV" &&
        InjectedBadge.ArrangedBounds.Width >= PaddedSize.Width - 0.5f &&
        EnginePill is not null && EnginePill.ArrangedBounds.Width > 110.0f &&
        InjectedBar is not null && InjectedBar.ArrangedBounds.Width > 50.0f,
        $"WidgetUse Slot children and padded TextWidget pills must measure full width including padding without clipping (badge={InjectedBadge?.ArrangedBounds}, expectedMinW={PaddedSize.Width}, pill={EnginePill?.ArrangedBounds})");

    // 3.5 Automatic Live Dark <-> Light Theme Cascade via single Host.SetTheme() call (zero manual tree walk!)
    var TopHeader = (PanelWidget)Host.FindById("top-header")!;
    var DarkCanvasColor = Host.Theme.Colors["bg.canvas"];
    var DarkHeaderBg = TopHeader.Style!.Normal.Background!.Value.Color;
    var DarkSliderThumbBg = SliderForParts.Style!.GetPart("thumb")!.Background!.Value.Color;

    // 3.5a Verify direct Host.SetTheme(LightTokens) cascades automatically across presets, parts, LocalStyle tokens, and ListView rows
    var ThemeChangedEvents = 0;
    Action<UiThemeTokens> OnHostThemeChanged = _ =>
    {
        ThemeChangedEvents++;
    };
    Host.ThemeChanged += OnHostThemeChanged;
    Host.SetTheme(LightTokens);
    Host.Update(0.016f, 1280.0f, 720.0f);

    var DirectLightHeaderBg = TopHeader.Style!.Normal.Background!.Value.Color;
    var DirectLightSliderThumbBg = SliderForParts.Style!.GetPart("thumb")!.Background!.Value.Color;
    var DirectLightRowTitle = ListViewForParts.Children[0].Children.OfType<TextWidget>().First();
    Check(ThemeChangedEvents == 1 &&
        DirectLightHeaderBg != DarkHeaderBg &&
        DirectLightHeaderBg.R > 220 &&
        DirectLightSliderThumbBg != DarkSliderThumbBg &&
        DirectLightSliderThumbBg.R > 220,
        $"Direct Host.SetTheme(LightTokens) must cascade automatically into presets and sub-parts (darkHeader={DarkHeaderBg}, lightHeader={DirectLightHeaderBg}, lightThumb={DirectLightSliderThumbBg})");
    Check(DirectLightRowTitle.LocalStyle.TextColor.HasValue && DirectLightRowTitle.LocalStyle.TextColor.Value.R < 60,
        $"Direct Host.SetTheme(LightTokens) must auto-refresh ListView rows via OnThemeChanged to dark ink (got {DirectLightRowTitle.LocalStyle.TextColor})");

    // Verify token-backed LocalStyle also cascades automatically on Host.SetTheme
    var LocalStyleProbeDoc = UiDocumentAsset.Parse("""
    {
      "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
      "schemaVersion": 2,
      "name": "LocalStyle Token Cascade Probe",
      "referenceSize": { "width": 320, "height": 120 },
      "theme": "project://ui/showcase-dark-theme",
      "root": {
        "id": "probe-panel",
        "type": "Panel",
        "localStyle": {
          "backgroundColor": "bg.elevated",
          "textColor": "text.primary"
        },
        "children": [
          {
            "id": "probe-text",
            "type": "Text",
            "localStyle": {
              "textColor": "text.primary"
            },
            "props": { "text": "Token Probe" }
          }
        ]
      }
    }
    """, "localstyle-probe.sui");
    using var LocalProbeScreen = Instantiator.Instantiate(LocalStyleProbeDoc);
    var LocalProbeHost = new UiHost("local-style-probe", "main")
    {
        Theme = LocalProbeScreen.Theme,
        Root = LocalProbeScreen.Root,
    };
    var ProbePanel = (PanelWidget)LocalProbeHost.FindById("probe-panel")!;
    var ProbeText = (TextWidget)LocalProbeHost.FindById("probe-text")!;
    var DarkLocalBg = ProbePanel.LocalStyle.BackgroundColor!.Value;
    var DarkLocalText = ProbeText.LocalStyle.TextColor!.Value;
    LocalProbeHost.SetTheme(LightTokens);
    var LightLocalBg = ProbePanel.LocalStyle.BackgroundColor!.Value;
    var LightLocalText = ProbeText.LocalStyle.TextColor!.Value;
    Check(DarkLocalBg.R < 50 && LightLocalBg.R > 220 &&
        DarkLocalText.R > 200 && LightLocalText.R < 50,
        $"Host.SetTheme must cascade token-backed LocalStyle colors (bg {DarkLocalBg}->{LightLocalBg}, text {DarkLocalText}->{LightLocalText})");

    // Restore Dark before testing interactive ThemeToggleBtn click flow
    Host.SetTheme(DarkTokens);
    Host.ThemeChanged -= OnHostThemeChanged;
    Host.Update(0.016f, 1280.0f, 720.0f);

    // 3.5b Interactive button click toggle Dark -> Light -> Dark
    HostDriver.Click(BtnCenterX, BtnCenterY);
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var IsLightNow = (bool)DashboardVmType.GetProperty("IsLightTheme")!.GetValue(DashboardVm)!;
    var LightCanvasColor = Host.Theme.Colors["bg.canvas"];
    var LightHeaderBg = TopHeader.Style!.Normal.Background!.Value.Color;
    Check(IsLightNow && LightCanvasColor != DarkCanvasColor && LightHeaderBg != DarkHeaderBg &&
        LightCanvasColor.R > 200 && DarkCanvasColor.R < 30,
        $"Live theme toggle button must switch Dark -> Light in-place via Host.SetTheme (darkBg={DarkHeaderBg}, lightBg={LightHeaderBg})");

    var FirstLightRowTitle = ListViewForParts.Children[0].Children.OfType<TextWidget>().First();
    Check(FirstLightRowTitle.LocalStyle.TextColor.HasValue && FirstLightRowTitle.LocalStyle.TextColor.Value.R < 60,
        $"Light theme ListView row text must switch to high-contrast dark ink (got {FirstLightRowTitle.LocalStyle.TextColor})");

    var PressCount = (int)AccentBehType.GetProperty("PressCount")!.GetValue(AccentBehavior)!;
    Check(PressCount >= 1, "InteractiveAccentBehavior must track pointer press on click");

    // Verify status-pulse animation activated on theme swap
    var StatusBanner = (PanelWidget)Host.FindById("status-banner")!;
    Screen.Tick(0.18f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(StatusBanner.AnimatedBorderColor.HasValue || StatusBanner.RenderScale > 1.001f,
        "status-pulse declarative animation must animate status-banner border/scale on live interaction");

    // Toggle back to Dark
    HostDriver.Click(BtnCenterX, BtnCenterY);
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(!(bool)DashboardVmType.GetProperty("IsLightTheme")!.GetValue(DashboardVm)! &&
        Host.Theme.Colors["bg.canvas"] == DarkCanvasColor,
        "Live theme toggle must cleanly switch Light -> Dark");

    // 3.6 Drag-and-Drop Inventory -> Equipment Slots
    var DragPlasma = (PanelWidget)Host.FindById("drag-item-plasma")!;
    var WeaponSlot = (PanelWidget)Host.FindById("equip-slot-weapon")!;
    var ArmorSlot = (PanelWidget)Host.FindById("equip-slot-armor")!;
    var WeaponDropBeh = WeaponSlot.Behaviors.First(Beh => Beh.GetType() == DropBehType);
    var PowerBeforeEquip = (double)DashboardVmType.GetProperty("CombatRating")!.GetValue(DashboardVm)!;

    // First verify mismatched drop (Weapon onto Armor slot) is rejected
    HostDriver.DragAndDrop(DragPlasma.ArrangedBounds, ArmorSlot.ArrangedBounds);
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check((double)DashboardVmType.GetProperty("CombatRating")!.GetValue(DashboardVm)! == PowerBeforeEquip,
        "Dragging a Weapon item onto Armor slot must be rejected by CanAcceptDrop");

    // Now drag Weapon onto Weapon slot -> accepted!
    HostDriver.DragAndDrop(DragPlasma.ArrangedBounds, WeaponSlot.ArrangedBounds);
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var DropAcceptedCount = (int)DropBehType.GetProperty("DropAcceptedCount")!.GetValue(WeaponDropBeh)!;
    var EquippedWeaponText = (string)DashboardVmType.GetProperty("EquippedWeaponText")!.GetValue(DashboardVm)!;
    var PowerAfterEquip = (double)DashboardVmType.GetProperty("CombatRating")!.GetValue(DashboardVm)!;
    var GaugePowerValue = (double)PowerGauge.GetType().GetProperty("Value")!.GetValue(PowerGauge)!;
    Check(DropAcceptedCount == 1 &&
        EquippedWeaponText.Contains("Plasma Lance", StringComparison.Ordinal) &&
        PowerAfterEquip > PowerBeforeEquip &&
        Math.Abs(GaugePowerValue - PowerAfterEquip) < 0.01,
        $"Drag-and-drop must equip Plasma Lance and update CombatRating + RadialGauge (before={PowerBeforeEquip}, after={PowerAfterEquip}, gauge={GaugePowerValue})");

    // 3.7 Virtualized 500-item ListView + Search + Category Select + Scroll
    var ListView = (ListViewWidget)Host.FindById("inventory-list-view")!;
    var SearchInput = (TextInputWidget)Host.FindById("inventory-search-input")!;
    var CategorySelect = (SelectWidget)Host.FindById("inventory-category-select")!;
    Check(ListView.Items.Count == 500 && ListView.Children.Count > 0 && ListView.Children.Count <= 22,
        $"ListView must virtualize 500 items (items={ListView.Items.Count}, materializedChildren={ListView.Children.Count})");

    // Scroll ListView with wheel
    var ListCenterX = (int)(ListView.ArrangedBounds.X + ListView.ArrangedBounds.Width * 0.5f);
    var ListCenterY = (int)(ListView.ArrangedBounds.Y + ListView.ArrangedBounds.Height * 0.5f);
    HostDriver.Wheel(ListCenterX, ListCenterY, 5.0f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(ListView.ScrollOffset > 100.0f,
        $"ListView mouse wheel must advance ScrollOffset (got {ListView.ScrollOffset:0.0})");

    // Type search query into TextInput
    HostDriver.Click(
        (int)(SearchInput.ArrangedBounds.X + 24.0f),
        (int)(SearchInput.ArrangedBounds.Y + SearchInput.ArrangedBounds.Height * 0.5f));
    HostDriver.TextInput("Valkyrie");
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var FilteredAfterSearch = ListView.Items.Count;
    Check(FilteredAfterSearch > 0 && FilteredAfterSearch < 100,
        $"Live TextInput search 'Valkyrie' must filter 500 items (matched={FilteredAfterSearch})");

    // Filter by Category via Select popup
    HostDriver.Click(
        (int)(CategorySelect.ArrangedBounds.X + 24.0f),
        (int)(CategorySelect.ArrangedBounds.Y + CategorySelect.ArrangedBounds.Height * 0.5f));
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(Host.ActivePopup is not null, "Clicking SelectWidget must open dropdown popup");
    var WeaponOptionBtn = Host.FindById("inventory-category-select-option-1") as ButtonWidget;
    Check(WeaponOptionBtn is not null, "SelectWidget popup must contain Weapon option button");
    HostDriver.Click(
        (int)(WeaponOptionBtn!.ArrangedBounds.X + 20.0f),
        (int)(WeaponOptionBtn.ArrangedBounds.Y + 12.0f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(CategorySelect.SelectedValue == "Weapon" && ListView.Items.Count > 0 && ListView.Items.Count < FilteredAfterSearch,
        $"Select category 'Weapon' must further narrow inventory (from {FilteredAfterSearch} to {ListView.Items.Count})");

    // Reset search & category back to full 500 items
    DashboardVmType.GetProperty("SearchQuery")!.SetValue(DashboardVm, string.Empty);
    DashboardVmType.GetProperty("SelectedCategory")!.SetValue(DashboardVm, "All");
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(ListView.Items.Count == 500, "Clearing search and category must restore all 500 items");

    // 3.8 Rich Control Gallery (Slider, CheckBox, NumberInput, ColorPicker, TreeView)
    var ReactorSlider = (SliderWidget)Host.FindById("slider-reactor-output")!;
    var ReactorProgress = (ProgressBarWidget)Host.FindById("progress-reactor")!;
    HostDriver.Click(
        (int)(ReactorSlider.ArrangedBounds.X + ReactorSlider.ArrangedBounds.Width * 0.25f),
        (int)(ReactorSlider.ArrangedBounds.Y + ReactorSlider.ArrangedBounds.Height * 0.5f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var GaugeReactorVal = (double)ReactorGauge.GetType().GetProperty("Value")!.GetValue(ReactorGauge)!;
    Check(Math.Abs(GaugeReactorVal - ReactorSlider.Value) < 1.0 &&
        Math.Abs(ReactorProgress.Value - ReactorSlider.Value) < 1.0 &&
        ReactorSlider.Value < 60.0,
        $"Slider interaction must live-update RadialGauge and ProgressBar (slider={ReactorSlider.Value:0.0}, gauge={GaugeReactorVal:0.0})");

    var GridCheckBox = (CheckBoxWidget)Host.FindById("checkbox-telemetry-grid")!;
    HostDriver.Click(
        (int)(GridCheckBox.ArrangedBounds.X + 12.0f),
        (int)(GridCheckBox.ArrangedBounds.Y + GridCheckBox.ArrangedBounds.Height * 0.5f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var SparkShowGrid = (bool)Sparkline.GetType().GetProperty("ShowGrid")!.GetValue(Sparkline)!;
    Check(!GridCheckBox.Checked && !SparkShowGrid,
        "CheckBox toggle must update SparklineChartWidget.ShowGrid live");
    HostDriver.Click(
        (int)(GridCheckBox.ArrangedBounds.X + 12.0f),
        (int)(GridCheckBox.ArrangedBounds.Y + GridCheckBox.ArrangedBounds.Height * 0.5f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);

    var CapInput = (NumberInputWidget)Host.FindById("number-overclock-cap")!;
    HostDriver.Wheel(
        (int)(CapInput.ArrangedBounds.X + 20.0f),
        (int)(CapInput.ArrangedBounds.Y + CapInput.ArrangedBounds.Height * 0.5f),
        -2.0f);
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var ReactorMaxVal = (double)ReactorGauge.GetType().GetProperty("MaxValue")!.GetValue(ReactorGauge)!;
    Check(CapInput.NumberValue > 100.0 && Math.Abs(ReactorMaxVal - CapInput.NumberValue) < 0.01,
        $"NumberInput wheel adjustment must update RadialGauge.MaxValue live (cap={CapInput.NumberValue}, gaugeMax={ReactorMaxVal})");

    var ColorPicker = (ColorPickerWidget)Host.FindById("color-accent-picker")!;
    var MagentaAccent = new UiColor(236, 72, 153, 255);
    DashboardCtrlType.GetMethod("ApplyAccentColor")!.Invoke(Controller, [MagentaAccent]);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var GaugeAccentAfter = (UiColor)ReactorGauge.GetType().GetProperty("AccentColor")!.GetValue(ReactorGauge)!;
    Check(ColorPicker.Color == MagentaAccent && GaugeAccentAfter == MagentaAccent,
        "ColorPicker accent selection must live-tint RadialGaugeWidget and SparklineChartWidget");

    // TreeView expand / collapse + selection
    var SkillTree = (TreeViewWidget)Host.FindById("skill-tree-view")!;
    var InitialTreeRows = SkillTree.Rows.Count;
    Check(InitialTreeRows == 7, $"Initial expanded SkillTree must have 7 visible rows, got {InitialTreeRows}");
    // Click chevron of row 0 ("Combat Systems") to collapse its 2 children
    HostDriver.Click((int)(SkillTree.ArrangedBounds.X + 10.0f), (int)(SkillTree.ArrangedBounds.Y + 12.0f));
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(SkillTree.Rows.Count == 5, $"Collapsing Combat Systems branch must leave 5 rows, got {SkillTree.Rows.Count}");
    // Expand back
    HostDriver.Click((int)(SkillTree.ArrangedBounds.X + 10.0f), (int)(SkillTree.ArrangedBounds.Y + 12.0f));
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(SkillTree.Rows.Count == 7, $"Re-expanding Combat Systems branch must restore 7 rows, got {SkillTree.Rows.Count}");
    // Click row 2 ("Railgun Overdrive") label area to select
    HostDriver.Click((int)(SkillTree.ArrangedBounds.X + 80.0f), (int)(SkillTree.ArrangedBounds.Y + 60.0f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var SkillDetail = (string)DashboardVmType.GetProperty("SelectedSkillText")!.GetValue(DashboardVm)!;
    Check(SkillDetail.Contains("Railgun Overdrive", StringComparison.Ordinal),
        $"Clicking TreeView child row must update SelectedSkillText, got '{SkillDetail}'");

    // 3.9 UiPopupMenu via Right-Click AND Quick Menu Button
    HostDriver.RightClick(640, 260);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var PopupMenu = Host.ActivePopup as UiPopupMenuWidget;
    Check(PopupMenu is not null && PopupMenu.Items.Count >= 5,
        "Right-clicking dashboard must open UiPopupMenuWidget with command items");
    HostDriver.Click((int)(PopupMenu!.ArrangedBounds.X + 32.0f), (int)(PopupMenu.ArrangedBounds.Y + 14.0f));
    Screen.Tick(0.016f);
    Host.Update(0.016f, 1280.0f, 720.0f);
    var MenuActions = (int)DashboardCtrlType.GetProperty("ContextMenuActionCount")!.GetValue(Controller)!;
    Check(MenuActions >= 1 && Host.ActivePopup is null,
        "Clicking UiPopupMenu item must execute action and dismiss popup");

    var QuickMenuBtn = (ButtonWidget)Host.FindById("btn-quick-menu")!;
    HostDriver.Click(
        (int)(QuickMenuBtn.ArrangedBounds.X + QuickMenuBtn.ArrangedBounds.Width * 0.5f),
        (int)(QuickMenuBtn.ArrangedBounds.Y + QuickMenuBtn.ArrangedBounds.Height * 0.5f));
    Host.Update(0.016f, 1280.0f, 720.0f);
    Check(Host.ActivePopup is UiPopupMenuWidget,
        "Clicking Actions button must open UiPopupMenuWidget");
    HostDriver.KeyDown(0x1B);
    Check(Host.ActivePopup is null,
        "Pressing Escape must dismiss active UiPopupMenuWidget");

    // 3.10 Public UiScreenStackPresenter Modal Push / Pop + Live Light Theme Preservation & Cascade (ZERO reflection!)
    var StackHost = new UiHost("ui-showcase-stack", "main");
    var StackDriver = new HeadlessUiHostDriver(StackHost);
    using var StackPresenter = new UiScreenStackPresenter(StackHost);

    var BaseRequest = new UiScreenRequest("project://ui/showcase-dashboard", ViewModel: DashboardVm, Layer: UiScreenLayer.Hud, ScreenKey: "hud-main");
    var BaseEntry = new UiResolvedScreenEntry("hud-main", DashboardDoc, BaseRequest, 0);
    var SyncBaseOk = StackPresenter.SyncStack([BaseEntry], Assets, out var SyncBaseError);
    Check(SyncBaseOk, $"UiScreenStackPresenter.SyncStack(base) failed: {SyncBaseError}");
    StackPresenter.Tick(0.016f, 1280.0f, 720.0f);
    Check(!StackPresenter.HasModalBlockingLayer,
        "Base HUD layer alone must not activate modal input blocking");

    // Switch StackHost live to Light theme BEFORE pushing Dark-authored ConfirmModal.sui!
    StackHost.SetTheme(LightTokens);
    StackPresenter.Tick(0.016f, 1280.0f, 720.0f);
    Check(StackHost.Theme.Colors["bg.canvas"].R > 200,
        "StackHost must switch to Light theme prior to modal push");

    var ModalVm = Activator.CreateInstance(ModalVmType)!;
    var ModalConfirmed = false;
    var ConfirmedEvent = ModalVmType.GetEvent("Confirmed")!;
    ConfirmedEvent.AddEventHandler(ModalVm, new Action(() =>
    {
        ModalConfirmed = true;
    }));
    var ModalRequest = new UiScreenRequest(
        "project://ui/confirm-modal",
        ViewModel: ModalVm,
        Layer: UiScreenLayer.Modal,
        ScreenKey: "confirm-modal",
        ModalBlockInput: true,
        ModalBackdropColor: "#060A12C8");
    var ModalEntry = new UiResolvedScreenEntry("confirm-modal", ModalDoc, ModalRequest, 1);
    var SyncModalOk = StackPresenter.SyncStack([BaseEntry, ModalEntry], Assets, out var SyncModalError);
    Check(SyncModalOk, $"UiScreenStackPresenter.SyncStack(modal) failed: {SyncModalError}");
    StackPresenter.Tick(0.016f, 1280.0f, 720.0f);
    Check(StackPresenter.HasModalBlockingLayer,
        "Pushing ConfirmModal.sui onto UiScreenStackPresenter must enable modal blocking layer");

    var ModalCard = StackHost.FindById("modal-card") as PanelWidget;
    Check(ModalCard is not null && ModalCard.RenderOpacityMultiplier < 0.9f,
        "ConfirmModal.sui modal-enter animation must start animating on push");
    Check(StackHost.Theme.Colors["bg.canvas"].R > 200 &&
        ModalCard!.Style!.Normal.Background!.Value.Color.R > 200,
        $"Pushing Dark-authored modal onto Light-themed UiScreenStackPresenter must preserve Light theme AND cascade Light theme into modal (hostBg={StackHost.Theme.Colors["bg.canvas"]}, modalCardBg={ModalCard!.Style!.Normal.Background!.Value.Color})");

    for (var Frame = 0; Frame < 24; Frame++)
    {
        StackPresenter.Tick(1.0f / 60.0f, 1280.0f, 720.0f);
    }
    Check(ModalCard.RenderOpacityMultiplier > 0.99f && MathF.Abs(ModalCard.RenderOffsetY) < 0.1f,
        "ConfirmModal.sui modal-enter animation must finish cleanly");

    // Clicking outside modal card hits backdrop, not underlying theme toggle button
    var ThemeBeforeBackdropClick = (bool)DashboardVmType.GetProperty("IsLightTheme")!.GetValue(DashboardVm)!;
    StackDriver.Click(BtnCenterX, BtnCenterY);
    StackPresenter.Tick(0.016f, 1280.0f, 720.0f);
    Check((bool)DashboardVmType.GetProperty("IsLightTheme")!.GetValue(DashboardVm)! == ThemeBeforeBackdropClick,
        "Modal backdrop scrim must block pointer events from reaching underlying dashboard buttons");

    // Clicking Confirm button inside modal fires command
    var ConfirmBtn = StackHost.FindById("btn-modal-confirm") as ButtonWidget;
    Check(ConfirmBtn is not null, "Modal confirm button must be present in stack host");
    StackDriver.Click(
        (int)(ConfirmBtn!.ArrangedBounds.X + ConfirmBtn.ArrangedBounds.Width * 0.5f),
        (int)(ConfirmBtn.ArrangedBounds.Y + ConfirmBtn.ArrangedBounds.Height * 0.5f));
    Check(ModalConfirmed, "Clicking Confirm Deploy button in modal must invoke [UiCommand(\"confirmDeploy\")]");

    // Pop modal -> verify base HUD layer returns intact AND Light theme is still preserved!
    var SyncPopOk = StackPresenter.SyncStack([BaseEntry], Assets, out var SyncPopError);
    Check(SyncPopOk, $"UiScreenStackPresenter.SyncStack(pop) failed: {SyncPopError}");
    StackPresenter.Tick(0.016f, 1280.0f, 720.0f);
    var StackHeaderAfterPop = StackHost.FindById("top-header") as PanelWidget;
    Check(!StackPresenter.HasModalBlockingLayer &&
        StackHost.FindById("modal-card") is null &&
        StackHost.FindById("inventory-list-view") is ListViewWidget &&
        StackHost.Theme.Colors["bg.canvas"].R > 200 &&
        StackHeaderAfterPop is not null &&
        StackHeaderAfterPop.Style!.Normal.Background!.Value.Color.R > 200,
        "Popping modal must restore lower HUD layer intact while preserving live switched Light theme");

    // 3.11 Responsive DPI scaling at 1280x720, 1920x1080, 800x600
    var LeftCol = Host.FindById("left-telemetry-col")!;
    var CenterCol = Host.FindById("center-inventory-col")!;
    var RightCol = Host.FindById("right-loadout-col")!;
    foreach (var Viewport in new[]
    {
        (W: 1280.0f, H: 720.0f, ExpectedScale: 1.0f),
        (W: 1920.0f, H: 1080.0f, ExpectedScale: 1.5f),
        (W: 800.0f, H: 600.0f, ExpectedScale: 800.0f / 1280.0f),
    })
    {
        Host.Update(0.016f, Viewport.W, Viewport.H);
        Check(MathF.Abs(Host.EffectiveScale - Viewport.ExpectedScale) < 0.002f,
            $"Viewport {Viewport.W}x{Viewport.H} must compute EffectiveScale={Viewport.ExpectedScale:0.000}, got {Host.EffectiveScale:0.000}");
        Check(LeftCol.ArrangedBounds.Width > 200.0f &&
            CenterCol.ArrangedBounds.Width > 300.0f &&
            RightCol.ArrangedBounds.Width > 200.0f &&
            LeftCol.ArrangedBounds.Right <= CenterCol.ArrangedBounds.X + 0.5f &&
            CenterCol.ArrangedBounds.Right <= RightCol.ArrangedBounds.X + 0.5f,
            $"3-column layout must remain non-overlapping at {Viewport.W}x{Viewport.H}");
    }
    Host.Update(0.016f, 1280.0f, 720.0f);

    Console.WriteLine("[UiShowcaseValidation] Phase 4: Running 120-frame Retained UI Performance Benchmark...");
    DashboardVmType.GetProperty("LiveTelemetryEnabled")!.SetValue(DashboardVm, true);
    var StatusAnimHandle = (UiAnimationHandle)DashboardCtrlType.GetProperty("StatusPulseAnimation")!.GetValue(Controller)!;
    var TotalWidgetCount = CountWidgetsRecursive(Screen.Root);

    // Warmup 15 frames
    for (var Warmup = 0; Warmup < 15; Warmup++)
    {
        Screen.Tick(1.0f / 60.0f);
        Host.ForceLayoutAndPaint(1280.0f, 720.0f, out _, out _);
    }

    const int BenchFrames = 120;
    var LayoutSamplesMs = new double[BenchFrames];
    var PaintSamplesMs = new double[BenchFrames];
    var TotalFullSamplesMs = new double[BenchFrames];
    var SteadyUpdateSamplesMs = new double[BenchFrames];

    for (var Frame = 0; Frame < BenchFrames; Frame++)
    {
        if (Frame % 25 == 0)
        {
            StatusAnimHandle.Play(Restart: true);
        }
        Screen.Tick(1.0f / 60.0f);
        Host.ForceLayoutAndPaint(1280.0f, 720.0f, out var LayoutMs, out var PaintMs);
        LayoutSamplesMs[Frame] = LayoutMs;
        PaintSamplesMs[Frame] = PaintMs;
        TotalFullSamplesMs[Frame] = LayoutMs + PaintMs;
    }

    // Measure steady-state animated UiHost.Update (layout clean, active telemetry + hover animation)
    HostDriver.PointerMove(BtnCenterX, BtnCenterY);
    for (var Frame = 0; Frame < BenchFrames; Frame++)
    {
        Screen.Tick(1.0f / 60.0f);
        var StartTicks = Stopwatch.GetTimestamp();
        Host.Update(1.0f / 60.0f, 1280.0f, 720.0f);
        SteadyUpdateSamplesMs[Frame] = Stopwatch.GetElapsedTime(StartTicks).TotalMilliseconds;
    }

    var MeanLayoutMs = Mean(LayoutSamplesMs);
    var P95LayoutMs = Percentile(LayoutSamplesMs, 0.95);
    var MeanPaintMs = Mean(PaintSamplesMs);
    var P95PaintMs = Percentile(PaintSamplesMs, 0.95);
    var MeanTotalMs = Mean(TotalFullSamplesMs);
    var P95TotalMs = Percentile(TotalFullSamplesMs, 0.95);
    var MeanSteadyMs = Mean(SteadyUpdateSamplesMs);
    var P95SteadyMs = Percentile(SteadyUpdateSamplesMs, 0.95);
    var DrawCommandCount = Host.LastDrawCommandCount;
    var VertexCount = Host.LastVertexCount;
    var IndexCount = Host.LastIndexCount;

    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "[UiShowcaseBenchmark] 120 frames @ 1280x720 (500-item ListView virtualized to {0} rows, TotalWidgets={1}):",
        ListView.Children.Count, TotalWidgetCount));
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "  LayoutMs:      mean={0:0.000} ms | p95={1:0.000} ms", MeanLayoutMs, P95LayoutMs));
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "  PaintMs:       mean={0:0.000} ms | p95={1:0.000} ms", MeanPaintMs, P95PaintMs));
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "  FullUpdateMs:  mean={0:0.000} ms | p95={1:0.000} ms", MeanTotalMs, P95TotalMs));
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "  SteadyAnimMs:  mean={0:0.000} ms | p95={1:0.000} ms", MeanSteadyMs, P95SteadyMs));
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "  CanvasBatch:   DrawCommandCount={0} (baseline=106) | VertexCount={1} | IndexCount={2} | WidgetCount={3}",
        DrawCommandCount, VertexCount, IndexCount, TotalWidgetCount));

    Check(MeanTotalMs < 16.6 && P95TotalMs < 33.3 && DrawCommandCount > 0 && DrawCommandCount <= 30,
        $"Unified atlas batching must achieve DrawCommandCount <= 30 (down from 106) within frame budget (mean={MeanTotalMs:0.000}ms, p95={P95TotalMs:0.000}ms, cmds={DrawCommandCount})");

    UiCustomWidgetRegistry.UnregisterAssembly(RuntimeAsm);
    UiControllerRegistry.UnregisterAssembly(RuntimeAsm);
    UiBehaviorRegistry.UnregisterAssembly(RuntimeAsm);
    UiViewModelRegistry.UnregisterAssembly(RuntimeAsm);

    Console.WriteLine("[UiShowcaseValidation] Phase 5: Executing ProjectCookPipeline on Examples/UiShowcase + Style Part Dependency Discovery...");
    var CookToolProject = Path.Combine(EngineRoot, "Tools", "ProjectCook", "SharpEngine.ProjectCook.csproj");
    var CookBuild = RunProcess("dotnet", ["build", CookToolProject, "-c", "Debug"], EngineRoot);
    Check(CookBuild.ExitCode == 0, $"ProjectCook build must succeed: {CookBuild.Output}{CookBuild.Errors}");
    var CookDll = Path.Combine(EngineRoot, "Tools", "ProjectCook", "bin", "Debug", "net8.0", "SharpEngine.ProjectCook.dll");
    var CookedDir = Path.Combine(ValidationRoot, "CookedGame");
    var CookRun = RunProcess("dotnet",
    [
        CookDll, "cook", ShowcaseManifest,
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
        "--output", CookedDir,
    ], EngineRoot);
    Check(CookRun.ExitCode == 0, $"ProjectCook cook (Game) must succeed:\n{CookRun.Output}\n{CookRun.Errors}");

    var CookedManifestPath = Path.Combine(CookedDir, "cook-manifest.json");
    Check(File.Exists(CookedManifestPath), "Cook output must contain cook-manifest.json");
    var CookedManifest = CookManifest.Parse(File.ReadAllText(CookedManifestPath), CookedManifestPath);
    var CookedIds = CookedManifest.Assets.Select(Entry => Entry.Id).ToHashSet(StringComparer.Ordinal);
    foreach (var RequiredId in new[]
    {
        "project://worlds/showcase",
        "project://materials/studio-floor",
        "project://materials/studio-pedestal",
        "project://materials/studio-accent",
        "project://ui/showcase-dark-theme",
        "project://ui/showcase-light-theme",
        "project://ui/showcase-styles",
        "project://ui/stat-card",
        "project://ui/showcase-dashboard",
        "project://ui/confirm-modal",
    })
    {
        Check(CookedIds.Contains(RequiredId),
            $"Cooked Game manifest must include reachable UiShowcase asset '{RequiredId}'");
    }

    var CookedDashboardPath = Path.Combine(CookedDir, "Project", "Content", "UI", "ShowcaseDashboard.sui");
    var CookedDashboardJson = JsonNode.Parse(File.ReadAllText(CookedDashboardPath))!.AsObject();
    Check(!CookedDashboardJson.ContainsKey("designSamples"),
        "Cooked ShowcaseDashboard.sui must strip editor-only designSamples");

    // 5.2 Verify ProjectCook discovers imageAsset dependencies inside .suistyle checked, selected, and parts blocks
    VerifyCookStylePartDependencies(EngineRoot, ShowcaseRoot, CookDll, ValidationRoot, Check);

    Console.WriteLine($"[UiShowcaseValidation] PASS: {Assertions} assertions passed with 0 errors!");
}
finally
{
    TryDeleteDirectory(ValidationRoot);
}

static void VerifyCookStylePartDependencies(
    string EngineRoot,
    string ShowcaseRoot,
    string CookDll,
    string ValidationRoot,
    Action<bool, string> Check)
{
    var ProbeProjectDir = Path.Combine(ValidationRoot, "StylePartDepProject");
    var ProbeContentDir = Path.Combine(ProbeProjectDir, "Content");
    var ProbeUiDir = Path.Combine(ProbeContentDir, "UI");
    var ProbeGameBinDir = Path.Combine(ProbeProjectDir, "Binaries", "Win64", "Debug", "Game");
    CopyDirectoryRecursive(Path.Combine(ShowcaseRoot, "Content"), ProbeContentDir);
    CopyDirectoryRecursive(Path.Combine(ShowcaseRoot, "Binaries", "Win64", "Debug", "Game"), ProbeGameBinDir);
    File.Copy(
        Path.Combine(ShowcaseRoot, "UiShowcase.sharpproject"),
        Path.Combine(ProbeProjectDir, "UiShowcase.sharpproject"),
        overwrite: true);

    var TgaBytes = CreateTinyTga();
    var TextureEntries = new[]
    {
        (Id: "ui/part-thumb-tex", AssetUri: "project://ui/part-thumb-tex", TgaName: "PartThumb.tga", TexName: "PartThumb.stexture"),
        (Id: "ui/checked-state-tex", AssetUri: "project://ui/checked-state-tex", TgaName: "CheckedState.tga", TexName: "CheckedState.stexture"),
        (Id: "ui/selected-state-tex", AssetUri: "project://ui/selected-state-tex", TgaName: "SelectedState.tga", TexName: "SelectedState.stexture"),
    };
    foreach (var Entry in TextureEntries)
    {
        File.WriteAllBytes(Path.Combine(ProbeUiDir, Entry.TgaName), TgaBytes);
        var Texture = new TextureAsset(Entry.AssetUri, Entry.Id, "UI/" + Entry.TgaName);
        File.WriteAllText(Path.Combine(ProbeUiDir, Entry.TexName), Texture.Serialize());
    }

    var ProbeStyleJson = """
    {
      "$schema": "https://sharpengine.dev/schemas/ui-style-v1.json",
      "schemaVersion": 1,
      "name": "Cook Part Dependency Probe",
      "theme": "project://ui/showcase-dark-theme",
      "styles": {
        "probe-slider": {
          "targetKind": "Slider",
          "normal": { "background": "bg.input" },
          "parts": {
            "thumb": {
              "imageAsset": "project://ui/part-thumb-tex",
              "size": 16
            }
          }
        },
        "probe-checkbox": {
          "targetKind": "CheckBox",
          "normal": { "background": "bg.input" },
          "checked": {
            "imageAsset": "project://ui/checked-state-tex"
          }
        },
        "probe-listview": {
          "targetKind": "ListView",
          "normal": { "background": "bg.input" },
          "selected": {
            "imageAsset": "project://ui/selected-state-tex"
          }
        }
      }
    }
    """;
    File.WriteAllText(Path.Combine(ProbeUiDir, "PartDepProbe.suistyle"), ProbeStyleJson);

    var AssetsManifestPath = Path.Combine(ProbeContentDir, "Assets", "assets.json");
    var AssetsJson = JsonNode.Parse(File.ReadAllText(AssetsManifestPath))!.AsObject();
    var AssetsArray = AssetsJson["assets"]!.AsArray();
    foreach (var Entry in TextureEntries)
    {
        AssetsArray.Add(new JsonObject
        {
            ["id"] = Entry.Id,
            ["type"] = "Texture",
            ["name"] = Entry.Id,
            ["path"] = "UI/" + Entry.TexName,
            ["importer"] = "SharpEngine.TextureJson",
        });
    }
    AssetsArray.Add(new JsonObject
    {
        ["id"] = "ui/part-dep-probe-style",
        ["type"] = "UiStyle",
        ["name"] = "Cook Part Dependency Probe",
        ["path"] = "UI/PartDepProbe.suistyle",
        ["importer"] = "SharpEngine.UiStyleJson",
    });
    File.WriteAllText(AssetsManifestPath, AssetsJson.ToJsonString(new System.Text.Json.JsonSerializerOptions
    {
        WriteIndented = true,
    }));

    var ProbeCookedDir = Path.Combine(ValidationRoot, "CookedPartDepProbe");
    var ProbeCookRun = RunProcess("dotnet",
    [
        CookDll, "cook", Path.Combine(ProbeProjectDir, "UiShowcase.sharpproject"),
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
        "--output", ProbeCookedDir,
        "--additional-root", "project://ui/part-dep-probe-style",
    ], EngineRoot);
    Check(ProbeCookRun.ExitCode == 0,
        $"ProjectCook style part dependency probe must succeed:\n{ProbeCookRun.Output}\n{ProbeCookRun.Errors}");

    var ProbeManifestPath = Path.Combine(ProbeCookedDir, "cook-manifest.json");
    var ProbeManifest = CookManifest.Parse(File.ReadAllText(ProbeManifestPath), ProbeManifestPath);
    var ProbeCookedIds = ProbeManifest.Assets.Select(Entry => Entry.Id).ToHashSet(StringComparer.Ordinal);
    Check(ProbeCookedIds.Contains("project://ui/part-thumb-tex") &&
        ProbeCookedIds.Contains("project://ui/checked-state-tex") &&
        ProbeCookedIds.Contains("project://ui/selected-state-tex"),
        "ProjectCook must discover imageAsset dependencies inside .suistyle parts, checked, and selected blocks");
}

static byte[] CreateTinyTga()
{
    var Bytes = new byte[22];
    Bytes[2] = 2;
    Bytes[12] = 1;
    Bytes[14] = 1;
    Bytes[16] = 32;
    Bytes[17] = 0x20;
    Bytes[18] = 255;
    Bytes[19] = 255;
    Bytes[20] = 255;
    Bytes[21] = 255;
    return Bytes;
}

static void CopyDirectoryRecursive(string SourceDir, string TargetDir)
{
    Directory.CreateDirectory(TargetDir);
    foreach (var FilePath in Directory.GetFiles(SourceDir))
    {
        File.Copy(FilePath, Path.Combine(TargetDir, Path.GetFileName(FilePath)), overwrite: true);
    }
    foreach (var SubDir in Directory.GetDirectories(SourceDir))
    {
        CopyDirectoryRecursive(SubDir, Path.Combine(TargetDir, Path.GetFileName(SubDir)));
    }
}

static UiThemeAsset LoadThemeAsset(AssetRegistry Assets, string AssetId)
{
    var Descriptor = Assets.Find(AssetId) ?? throw new InvalidOperationException($"Missing theme asset '{AssetId}'");
    return UiThemeAsset.Load(Assets.ResolvePath(Descriptor)!);
}

static UiStyleAsset LoadStyleAsset(AssetRegistry Assets, string AssetId)
{
    var Descriptor = Assets.Find(AssetId) ?? throw new InvalidOperationException($"Missing style asset '{AssetId}'");
    return UiStyleAsset.Load(Assets.ResolvePath(Descriptor)!);
}

static UiDocumentAsset LoadDocumentAsset(AssetRegistry Assets, string AssetId)
{
    var Descriptor = Assets.Find(AssetId) ?? throw new InvalidOperationException($"Missing document asset '{AssetId}'");
    return UiDocumentAsset.Load(Assets.ResolvePath(Descriptor)!);
}

static int CountWidgetsRecursive(UiWidget Root)
{
    var Count = 1;
    for (var Index = 0; Index < Root.Children.Count; Index++)
    {
        Count += CountWidgetsRecursive(Root.Children[Index]);
    }
    return Count;
}

static double Mean(double[] Values)
{
    double Sum = 0.0;
    for (var Index = 0; Index < Values.Length; Index++)
    {
        Sum += Values[Index];
    }
    return Values.Length == 0 ? 0.0 : Sum / Values.Length;
}

static double Percentile(double[] Values, double P)
{
    if (Values.Length == 0)
    {
        return 0.0;
    }
    var Sorted = Values.OrderBy(V => V).ToArray();
    var Idx = Math.Clamp((int)Math.Ceiling(P * Sorted.Length) - 1, 0, Sorted.Length - 1);
    return Sorted[Idx];
}

static void BuildProjectTarget(string EngineRoot, string ProjectManifest, string Target, Action<bool, string> Check)
{
    var Builder = Path.Combine(EngineRoot, "Tools", "ProjectBuild", "SharpEngine.ProjectBuild.csproj");
    var Result = RunProcess("dotnet",
    [
        "run", "--project", Builder, "-c", "Debug", "--",
        "build", ProjectManifest,
        "--target", Target,
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
    ], EngineRoot);
    Check(Result.ExitCode == 0,
        $"ProjectBuild ({Target}) must succeed:\n{Result.Output}\n{Result.Errors}");
}

static (int ExitCode, string Output, string Errors) RunProcess(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    var Info = new ProcessStartInfo(FileName)
    {
        WorkingDirectory = WorkingDirectory,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (var Arg in Arguments)
    {
        Info.ArgumentList.Add(Arg);
    }
    using var Child = Process.Start(Info)!;
    var StdOut = Child.StandardOutput.ReadToEndAsync();
    var StdErr = Child.StandardError.ReadToEndAsync();
    Child.WaitForExit();
    return (Child.ExitCode, StdOut.GetAwaiter().GetResult(), StdErr.GetAwaiter().GetResult());
}

static void TryDeleteDirectory(string DirectoryPath)
{
    try
    {
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, true);
        }
    }
    catch
    {
    }
}

static string FindEngineRoot(string Start)
{
    var Current = Path.GetFullPath(Start);
    while (!string.IsNullOrEmpty(Current))
    {
        if (File.Exists(Path.Combine(Current, "engine.json")))
        {
            return Current;
        }
        var Parent = Path.GetDirectoryName(Current);
        if (Parent is null || Parent == Current)
        {
            break;
        }
        Current = Parent;
    }
    throw new DirectoryNotFoundException($"Could not find engine.json from '{Start}'.");
}

sealed class VectorPrimitiveProbeWidget : UiWidget
{
    public VectorPrimitiveProbeWidget() : base("CustomWidget", "probe")
    {
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(320.0f, 240.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Bounds = ArrangedBounds;
        DrawList.AddRectFilled(Bounds, new UiColor(16, 24, 38, 255));
        DrawList.AddCircleFilled(new Vector2(60.0f, 70.0f), 26.0f, new UiColor(34, 211, 238, 255));
        DrawList.AddArcStroke(new Vector2(150.0f, 70.0f), 28.0f, 135.0f, 240.0f, 7.0f, new UiColor(245, 158, 11, 255), RoundCaps: true);
        DrawList.AddArcStroke(new Vector2(150.0f, 70.0f), 16.0f, 0.0f, -180.0f, 4.0f, new UiColor(16, 185, 129, 255), RoundCaps: false);
        DrawList.AddSectorFilled(new Vector2(245.0f, 70.0f), 28.0f, -90.0f, 130.0f, new UiColor(168, 85, 247, 255));
        DrawList.AddSectorFilled(new Vector2(245.0f, 160.0f), 22.0f, 45.0f, -120.0f, new UiColor(236, 72, 153, 255));
        Span<Vector2> Pentagon =
        [
            new Vector2(80.0f, 135.0f),
            new Vector2(112.0f, 155.0f),
            new Vector2(100.0f, 192.0f),
            new Vector2(60.0f, 192.0f),
            new Vector2(48.0f, 155.0f),
        ];
        DrawList.AddConvexPolyFilled(Pentagon, new UiColor(56, 189, 248, 255));
        DrawList.AddText(
            new UiRect(12.0f, 204.0f, 296.0f, 24.0f),
            "UNIFIED ATLAS VECTOR BATCH",
            UiFontRole.Bold,
            13.0f,
            UiColor.White,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Clip);
    }
}

sealed class ShowcaseModuleLoadContext : AssemblyLoadContext
{
    private readonly string ModuleDirectory;

    public ShowcaseModuleLoadContext(string ModuleDirectory) : base(isCollectible: false)
    {
        this.ModuleDirectory = ModuleDirectory;
    }

    protected override Assembly? Load(AssemblyName AssemblyName)
    {
        if (string.Equals(AssemblyName.Name, "SharpEngine.Runtime", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var Candidate = Path.Combine(ModuleDirectory, AssemblyName.Name + ".dll");
        if (File.Exists(Candidate))
        {
            return LoadFromAssemblyPath(Candidate);
        }
        return null;
    }
}

sealed class HeadlessUiHostDriver
{
    private readonly UiHost Host;

    public HeadlessUiHostDriver(UiHost Host)
    {
        this.Host = Host;
    }

    public void PointerMove(int X, int Y, uint Buttons = 0)
    {
        Host.SimulatePointer(UiPointerEventKind.Move, X, Y, Button: 0u, Buttons: Buttons);
    }

    public void Click(int X, int Y)
    {
        Host.SimulatePointer(UiPointerEventKind.Down, X, Y, Button: 1u, Buttons: 1u);
        Host.SimulatePointer(UiPointerEventKind.Up, X, Y, Button: 1u, Buttons: 0u);
    }

    public void RightClick(int X, int Y)
    {
        Host.SimulatePointer(UiPointerEventKind.Down, X, Y, Button: 2u, Buttons: 2u);
        Host.SimulatePointer(UiPointerEventKind.Up, X, Y, Button: 2u, Buttons: 0u);
    }

    public void Wheel(int X, int Y, float WheelY)
    {
        Host.SimulatePointer(UiPointerEventKind.Wheel, X, Y, WheelY: WheelY);
    }

    public void DragAndDrop(UiRect FromBounds, UiRect ToBounds)
    {
        var StartX = (int)(FromBounds.X + FromBounds.Width * 0.5f);
        var StartY = (int)(FromBounds.Y + FromBounds.Height * 0.5f);
        var EndX = (int)(ToBounds.X + ToBounds.Width * 0.5f);
        var EndY = (int)(ToBounds.Y + ToBounds.Height * 0.5f);
        Host.SimulatePointer(UiPointerEventKind.Down, StartX, StartY, Button: 1u, Buttons: 1u);
        Host.SimulatePointer(UiPointerEventKind.Move, StartX + 12, StartY - 12, Button: 0u, Buttons: 1u);
        Host.SimulatePointer(UiPointerEventKind.Move, EndX, EndY, Button: 0u, Buttons: 1u);
        Host.SimulatePointer(UiPointerEventKind.Up, EndX, EndY, Button: 1u, Buttons: 0u);
    }

    public void KeyDown(uint KeyCode, uint Modifiers = 0)
    {
        Host.SimulateKey(UiKeyEventKind.Down, KeyCode: KeyCode, Modifiers: Modifiers);
    }

    public void TextInput(string Text)
    {
        Host.SimulateKey(UiKeyEventKind.TextInput, Text: Text);
    }
}
