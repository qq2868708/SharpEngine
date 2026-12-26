using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.ProjectSelector;

/// <summary>The native UI host runs the Project Browser Retained UI without constructing an Editor.</summary>
public static unsafe class BrowserEntrypoint
{
    private const string BrowserHostId = "main";
    private const string BrowserCanvasElementId = "browserCanvas";

    private sealed class WindowOwner(nint Value) : IWin32Window
    {
        public nint Handle
        {
            get
            {
                return Value;
            }
        }
    }

    private static NativeEngineApiTable* Api;
    private static nint Window;
    private static BrowserUiApplication? ApplicationState;
    private static UiHost? BrowserHost;
    private static UiScreenInstance? BrowserScreen;
    private static UiWindowTitleBarWidget? BrowserTitleBar;
    private static ProjectBrowserController? BrowserController;
    private static float LastCanvasWidth;
    private static float LastCanvasHeight;
    private static readonly ConcurrentQueue<string> Actions = new();
    private static string? ObservationDirectory;
    private static ulong PublishedRevision;
    private static UiMcpSessionHost? Mcp;

    [UnmanagedCallersOnly]
    public static int Initialize(nint WindowHandle, uint Width, uint Height, nint NativeApi)
    {
        try
        {
            ApplicationConfiguration.Initialize();
            Window = WindowHandle;
            Api = (NativeEngineApiTable*)NativeApi;
            if (Api == null || Api->Version < 23 || Api->SubmitUiCanvas == null)
            {
                throw new InvalidOperationException("Project Browser requires Native Host API v23+ Retained UI canvas bridge");
            }

            NativeUiBridge.Attach(NativeApi);
            UiControllerRegistry.RegisterAssembly(typeof(BrowserEntrypoint).Assembly);

            var EngineRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT") ??
                throw new InvalidOperationException("SHARPENGINE_ROOT is required");
            var ProcessDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!;
            var Configuration = Directory.GetParent(ProcessDirectory)!.Name;
            var Browser = new ProjectBrowser(EngineRoot, Option("--browser-recent-file"));
            ApplicationState = new BrowserUiApplication(Browser, Configuration, PickProject, PickDirectory, Manifest =>
            {
                var Resolved = Browser.Resolve(Manifest);
                Program.OpenEditor([
                    "open-editor", "--project", Manifest, "--engine-root", Resolved.Engine.Root,
                    "--configuration", Configuration,
                ], null, true);
            }, PickZip: PickZip);

            var Selected = Option("--browser-project");
            if (Selected is not null)
            {
                ApplicationState.Handle("browser.input.manifest:" + Selected);
                ApplicationState.Handle("browser.load-path");
            }

            ObservationDirectory = Option("--browser-observation");
            PublishedRevision = 0;

            var Assets = AssetRegistry.Load(EngineRoot, null);
            var Instantiator = new UiScreenInstantiator(Assets);
            var Document = ProjectBrowserController.LoadDocument(EngineRoot);
            BrowserScreen = Instantiator.Instantiate(Document);
            BrowserController = BrowserScreen.GetController<ProjectBrowserController>();
            BrowserHost = new UiHost(BrowserHostId, ProjectBrowserController.SlotId);
            UiWindowTitleBarWidget TitleBar;
            BrowserHost.Root = BrowserUiApplication.WrapWithWindowChrome(
                BrowserScreen.Root,
                out TitleBar,
                OnMinimize: HandleWindowMinimize,
                OnMaximize: HandleWindowMaximize,
                OnClose: HandleWindowClose);
            BrowserTitleBar = TitleBar;

            var InitialWidth = MathF.Max(1.0f, Width);
            var InitialHeight = MathF.Max(1.0f, Height);
            if (NativeUiBridge.HasWindowShellApi)
            {
                float ClientWidth;
                float ClientHeight;
                bool IsMaximized;
                var HasClientSize = NativeUiBridge.TryGetWindowClientSize(
                    BrowserHostId,
                    out ClientWidth,
                    out ClientHeight,
                    out IsMaximized);
                if (HasClientSize && ClientWidth > 1.0f && ClientHeight > 1.0f)
                {
                    InitialWidth = ClientWidth;
                    InitialHeight = ClientHeight;
                    BrowserTitleBar.IsMaximized = IsMaximized;
                }
            }
            else
            {
                UiRect CanvasRect;
                var HasRect = TryGetBrowserCanvasRect(out CanvasRect);
                if (HasRect && CanvasRect.Width > 1.0f && CanvasRect.Height > 1.0f)
                {
                    InitialWidth = CanvasRect.Width;
                    InitialHeight = CanvasRect.Height;
                }
            }
            LastCanvasWidth = InitialWidth;
            LastCanvasHeight = InitialHeight;

            if (BrowserController is not null)
            {
                BrowserController.Attach(ApplicationState, FlushBrowserUi);
                BrowserController.ApplyResponsiveLayout(LastCanvasWidth, ComputeContentHeight(LastCanvasHeight));
                BrowserController.SyncFromState(true);
            }

            NativeUiBridge.SetInputHandlers(HandleCanvasPointer, HandleCanvasKey);
            BrowserHost.Update(0.0f, LastCanvasWidth, LastCanvasHeight);
            PublishCaptionRegions();

            Mcp = new UiMcpSessionHost(NativeApi, "project-browser", DescribeState,
                CommandDefinition, ExecuteCommand);
            SharpLog.Info("ProjectBrowser", "Retained UI project selector ready; no EditorRuntime or project Modules initialized");
            return 0;
        }
        catch (Exception Error)
        {
            SharpLog.Error("ProjectBrowser", "Initialization failed", Error);
            return -1;
        }
    }

    [UnmanagedCallersOnly]
    public static void Update(float DeltaSeconds)
    {
        try
        {
            var State = ApplicationState;
            if (State is null)
            {
                return;
            }

            Mcp?.Pump();
            State.Tick();
            DrainPendingActions(State);

            SyncCanvasSizeIfNeeded();

            BrowserController?.ApplyResponsiveLayout(LastCanvasWidth, ComputeContentHeight(LastCanvasHeight));
            BrowserScreen?.Tick(DeltaSeconds);
            BrowserController?.SyncFromState(false);
            if (BrowserHost is not null)
            {
                BrowserHost.Update(DeltaSeconds, LastCanvasWidth, LastCanvasHeight);
                PublishCaptionRegions();
            }

            if (ObservationDirectory is not null && PublishedRevision != State.Revision)
            {
                PublishObservation(State);
            }
            if (State.ShouldClose)
            {
                PostQuitMessage(0);
            }
        }
        catch (Exception Error)
        {
            SharpLog.Error("ProjectBrowser", "Update failed", Error);
            ObservationDirectory = null;
        }
    }

    [UnmanagedCallersOnly]
    public static uint UiCanvasPointer(
        nint HostIdUtf8,
        nint SlotIdUtf8,
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        nint ExpectedElementIdUtf8,
        byte* OutAccepted,
        byte* OutHandled,
        byte* ResultFragment,
        uint FragmentCapacity)
    {
        try
        {
            return NativeUiBridge.InvokePointer(
                HostIdUtf8,
                SlotIdUtf8,
                EventKind,
                X,
                Y,
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedElementIdUtf8,
                OutAccepted,
                OutHandled,
                ResultFragment,
                FragmentCapacity);
        }
        catch (Exception Error)
        {
            SharpLog.Error("ProjectBrowser", "UiCanvasPointer failed", Error);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    public static uint UiCanvasKey(
        nint HostIdUtf8,
        nint SlotIdUtf8,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        nint TextUtf8,
        byte* OutAccepted,
        byte* OutHandled,
        byte* ResultFragment,
        uint FragmentCapacity)
    {
        try
        {
            return NativeUiBridge.InvokeKey(
                HostIdUtf8,
                SlotIdUtf8,
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                OutAccepted,
                OutHandled,
                ResultFragment,
                FragmentCapacity);
        }
        catch (Exception Error)
        {
            SharpLog.Error("ProjectBrowser", "UiCanvasKey failed", Error);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    public static void InvokeUiAction(byte* Action)
    {
        var Value = Marshal.PtrToStringUTF8((nint)Action);
        if (Value is not null && !Value.StartsWith("ui.value-", StringComparison.Ordinal))
        {
            Actions.Enqueue(Value);
        }
    }

    [UnmanagedCallersOnly]
    public static void InputEvent(byte* Host, uint Kind, uint Code, int X, int Y,
        float ValueX, float ValueY, uint Buttons, uint Modifiers, byte Handled, byte ViewportFocused)
    {
    }

    [UnmanagedCallersOnly]
    public static void PointerDown(int X, int Y)
    {
    }

    [UnmanagedCallersOnly]
    public static void ViewportInput(int X, int Y, uint Event, uint Buttons, int WheelDelta)
    {
    }

    [UnmanagedCallersOnly]
    public static void ViewportKey(uint Key, byte Down, byte Focused)
    {
    }

    [UnmanagedCallersOnly]
    public static int RunMcp() { return -1; }

    [UnmanagedCallersOnly]
    public static void Shutdown()
    {
        NativeUiBridge.SetInputHandlers(null, null);
        BrowserHost?.ClearNativeSubmission();
        BrowserScreen?.Dispose();
        BrowserHost = null;
        BrowserScreen = null;
        BrowserTitleBar = null;
        BrowserController = null;
        NativeUiBridge.Attach(0);
        Mcp?.Dispose();
        Mcp = null;
        ApplicationState = null;
        Api = null;
        Window = 0;
        LastCanvasWidth = 0.0f;
        LastCanvasHeight = 0.0f;
        while (Actions.TryDequeue(out _))
        {
        }
    }

    private static bool HandleCanvasPointer(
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
        out string ResultFragment)
    {
        var Host = BrowserHost;
        if (Host is null || !string.Equals(SlotId, ProjectBrowserController.SlotId, StringComparison.Ordinal))
        {
            Handled = false;
            ResultFragment = "UI_HOST_NOT_FOUND|slot|" + SlotId + "|none|0";
            return false;
        }

        SyncCanvasSizeIfNeeded();
        var Accepted = Host.DispatchPointer(
            EventKind,
            X,
            Y,
            Button,
            Buttons,
            Modifiers,
            WheelX,
            WheelY,
            ExpectedElementId,
            out Handled,
            out ResultFragment);
        if (Accepted && Handled)
        {
            AfterInputFlush();
        }
        return Accepted;
    }

    private static bool HandleCanvasKey(
        string HostId,
        string SlotId,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        var Host = BrowserHost;
        if (Host is null || !string.Equals(SlotId, ProjectBrowserController.SlotId, StringComparison.Ordinal))
        {
            Handled = false;
            ResultFragment = "UI_HOST_NOT_FOUND|slot|" + SlotId + "|none|0";
            return false;
        }

        SyncCanvasSizeIfNeeded();
        var Accepted = Host.DispatchKey(
            EventKind,
            KeyCode,
            Modifiers,
            TextUtf8,
            out Handled,
            out ResultFragment);
        if (Accepted && Handled)
        {
            AfterInputFlush();
        }
        return Accepted;
    }

    private static void AfterInputFlush()
    {
        var State = ApplicationState;
        if (State is not null)
        {
            DrainPendingActions(State);
        }
        FlushBrowserUi();
    }

    private static void FlushBrowserUi()
    {
        SyncCanvasSizeIfNeeded();
        BrowserController?.SyncFromState(false);
        if (BrowserHost is not null && LastCanvasWidth > 1.0f && LastCanvasHeight > 1.0f)
        {
            BrowserHost.Update(0.0f, LastCanvasWidth, LastCanvasHeight);
            PublishCaptionRegions();
        }
    }

    private static void SyncCanvasSizeIfNeeded()
    {
        if (NativeUiBridge.HasWindowShellApi)
        {
            float ClientWidth;
            float ClientHeight;
            bool IsMaximized;
            var HasClientSize = NativeUiBridge.TryGetWindowClientSize(
                BrowserHostId,
                out ClientWidth,
                out ClientHeight,
                out IsMaximized);
            if (!HasClientSize || ClientWidth <= 1.0f || ClientHeight <= 1.0f)
            {
                return;
            }
            if (BrowserTitleBar is not null)
            {
                BrowserTitleBar.IsMaximized = IsMaximized;
            }
            if (MathF.Abs(ClientWidth - LastCanvasWidth) > 0.25f ||
                MathF.Abs(ClientHeight - LastCanvasHeight) > 0.25f)
            {
                LastCanvasWidth = ClientWidth;
                LastCanvasHeight = ClientHeight;
                BrowserController?.ApplyResponsiveLayout(LastCanvasWidth, ComputeContentHeight(LastCanvasHeight));
            }
            return;
        }

        UiRect CanvasRect;
        var HasRect = TryGetBrowserCanvasRect(out CanvasRect);
        if (!HasRect || CanvasRect.Width <= 1.0f || CanvasRect.Height <= 1.0f)
        {
            return;
        }
        if (MathF.Abs(CanvasRect.Width - LastCanvasWidth) > 0.25f ||
            MathF.Abs(CanvasRect.Height - LastCanvasHeight) > 0.25f)
        {
            LastCanvasWidth = CanvasRect.Width;
            LastCanvasHeight = CanvasRect.Height;
            BrowserController?.ApplyResponsiveLayout(LastCanvasWidth, ComputeContentHeight(LastCanvasHeight));
        }
    }

    private static float ComputeContentHeight(float WindowHeight)
    {
        return MathF.Max(1.0f, WindowHeight - UiWindowTitleBarWidget.DefaultHeight);
    }

    private static void PublishCaptionRegions()
    {
        var Host = BrowserHost;
        if (Host is not null && NativeUiBridge.HasWindowShellApi)
        {
            NativeUiBridge.PublishTitleBarCaptionRegions(BrowserHostId, BrowserTitleBar, Host.EffectiveScale);
        }
    }

    private static void HandleWindowMinimize()
    {
        NativeUiBridge.InvokeWindowCommand(BrowserHostId, NativeWindowCommand.Minimize);
    }

    private static void HandleWindowMaximize()
    {
        NativeUiBridge.InvokeWindowCommand(BrowserHostId, NativeWindowCommand.MaximizeOrRestore);
    }

    private static void HandleWindowClose()
    {
        var Invoked = NativeUiBridge.InvokeWindowCommand(BrowserHostId, NativeWindowCommand.Close);
        if (!Invoked)
        {
            ApplicationState?.RequestClose();
        }
    }

    private static bool TryGetBrowserCanvasRect(out UiRect Bounds)
    {
        Bounds = default;
        if (Api == null || Api->GetHostUiElementRect == null)
        {
            return false;
        }
        var HostBytes = Encoding.UTF8.GetBytes(BrowserHostId + "\0");
        var ElementBytes = Encoding.UTF8.GetBytes(BrowserCanvasElementId + "\0");
        float X = 0.0f;
        float Y = 0.0f;
        float Width = 0.0f;
        float Height = 0.0f;
        byte Ok;
        fixed (byte* HostPtr = HostBytes)
        fixed (byte* ElementPtr = ElementBytes)
        {
            Ok = Api->GetHostUiElementRect(HostPtr, ElementPtr, &X, &Y, &Width, &Height);
        }
        if (Ok == 0)
        {
            return false;
        }
        Bounds = new UiRect(X, Y, Width, Height);
        return true;
    }

    private static void DrainPendingActions(BrowserUiApplication State)
    {
        string? Action;
        while (Actions.TryDequeue(out Action))
        {
            State.Handle(Action);
        }
    }

    private static string? Option(string Name)
    {
        var Arguments = Environment.GetCommandLineArgs();
        var Index = Array.IndexOf(Arguments, Name);
        return Index >= 0 && Index + 1 < Arguments.Length ? Arguments[Index + 1] : null;
    }

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int ExitCode);

    private static string? PickProject()
    {
        using var Dialog = new OpenFileDialog
        {
            Title = "选择 SharpEngine 项目",
            Filter = "SharpEngine 项目 (*.sharpproject)|*.sharpproject",
        };
        return Dialog.ShowDialog(new WindowOwner(Window)) == DialogResult.OK ? Dialog.FileName : null;
    }

    private static string? PickDirectory()
    {
        using var Dialog = new FolderBrowserDialog
        {
            Description = "选择新项目的保存目录",
            UseDescriptionForTitle = true,
        };
        return Dialog.ShowDialog(new WindowOwner(Window)) == DialogResult.OK ? Dialog.SelectedPath : null;
    }

    private static string? PickZip()
    {
        using var Dialog = new OpenFileDialog
        {
            Title = "选择 SharpEngine 示例包 (.zip)",
            Filter = "SharpEngine 示例包 (*.zip)|*.zip",
        };
        return Dialog.ShowDialog(new WindowOwner(Window)) == DialogResult.OK ? Dialog.FileName : null;
    }

    private static JsonNode DescribeState()
    {
        return JsonSerializer.SerializeToNode(ApplicationState!.Snapshot(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static JsonObject CommandDefinition()
    {
        return new JsonObject
        {
            ["name"] = "browser.command",
            ["description"] = "Preview, create from a template or sample, import a .zip sample, or open a project through the same semantic commands as the engine Project Browser. Disk writes and process launch are external effects.",
            ["inputSchema"] = JsonNode.Parse("""
                {"type":"object","additionalProperties":false,"required":["operation","expectedRevision"],
                 "properties":{"operation":{"enum":["preview","show-create","select-template","create","show-import","import-zip","open","close"]},
                 "expectedRevision":{"type":"integer","minimum":1},"path":{"type":"string"},
                 "name":{"type":"string"},"parent":{"type":"string"},
                 "templateId":{"type":"string"},"zipPath":{"type":"string"},
                 "includeStarterContent":{"type":"boolean"}}}
                """),
            ["_meta"] = new JsonObject
            {
                ["sharpengine/capability"] = new JsonObject
                {
                    ["available"] = ApplicationState?.IsBusy == false,
                    ["revisionPrecondition"] = "expectedRevision matches browser.describe.stateRevision",
                },
            },
        };
    }

    private static JsonNode ExecuteCommand(JsonObject Arguments)
    {
        var State = ApplicationState ?? throw new InvalidOperationException("Project Browser is not initialized");
        if (State.IsBusy || Arguments["expectedRevision"]!.GetValue<ulong>() != State.Revision)
        {
            throw new ArgumentException("BROWSER_REVISION_CONFLICT: Read browser.describe and retry after pending work completes");
        }
        var Operation = Arguments["operation"]!.GetValue<string>();
        string Required(string Name)
        {
            var Value = Arguments[Name]?.GetValue<string>();
            return !string.IsNullOrWhiteSpace(Value) ? Value : throw new ArgumentException($"Missing Browser field '{Name}'");
        }
        switch (Operation)
        {
            case "preview":
            {
                State.Handle("browser.input.manifest:" + Required("path"));
                State.Handle("browser.load-path");
                break;
            }
            case "show-create":
            {
                State.Handle("browser.show-create");
                break;
            }
            case "select-template":
            {
                var TemplateId = Required("templateId");
                State.Handle("browser.template.select:" + TemplateId);
                break;
            }
            case "create":
            {
                var TemplateId = Arguments["templateId"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(TemplateId))
                {
                    State.Handle("browser.template.select:" + TemplateId);
                }
                var IncludeStarterContentNode = Arguments["includeStarterContent"];
                if (IncludeStarterContentNode is not null)
                {
                    var IncludeStarterContent = IncludeStarterContentNode.GetValue<bool>();
                    State.Handle("browser.set-starter-content:" + (IncludeStarterContent ? "true" : "false"));
                }
                var Name = Required("name");
                var Parent = Required("parent");
                State.Handle("browser.input.name:" + Name);
                State.Handle("browser.input.parent:" + Parent);
                State.Handle("browser.create");
                break;
            }
            case "show-import":
            {
                State.Handle("browser.show-import");
                break;
            }
            case "import-zip":
            {
                var ZipPath = Required("zipPath");
                var Parent = Required("parent");
                var Name = Arguments["name"]?.GetValue<string>() ?? "";
                State.Handle("browser.input.zip:" + ZipPath);
                State.Handle("browser.input.import-name:" + Name);
                State.Handle("browser.input.import-parent:" + Parent);
                State.Handle("browser.import-zip");
                break;
            }
            case "open":
            {
                State.Handle("browser.open");
                break;
            }
            case "close":
            {
                State.RequestClose();
                break;
            }
            default:
            {
                throw new ArgumentException($"Unknown Browser operation: {Operation}");
            }
        }
        FlushBrowserUi();
        return DescribeState();
    }

    private static void PublishObservation(BrowserUiApplication State)
    {
        var Directory = Path.GetFullPath(ObservationDirectory!);
        System.IO.Directory.CreateDirectory(Directory);
        var Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        AtomicWrite(Path.Combine(Directory, "browser-state.json"), JsonSerializer.Serialize(State.Snapshot(), Options));
        var Size = Api->GetUiSnapshot(0, 0, null, 0);
        if (Size > 0)
        {
            var Bytes = new byte[Size];
            fixed (byte* Pointer = Bytes)
            {
                Api->GetUiSnapshot(0, 0, Pointer, Size);
            }
            AtomicWrite(Path.Combine(Directory, "browser-ui.json"), Encoding.UTF8.GetString(Bytes).TrimEnd('\0'));
        }
        PublishedRevision = State.Revision;
    }

    private static void AtomicWrite(string PathValue, string Value)
    {
        var Temporary = PathValue + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(Temporary, Value + Environment.NewLine, new UTF8Encoding(false));
            File.Move(Temporary, PathValue, true);
        }
        finally
        {
            File.Delete(Temporary);
        }
    }
}
