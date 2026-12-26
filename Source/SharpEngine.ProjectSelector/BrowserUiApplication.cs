using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.ProjectSelector;

/// <summary>Projectless authoring tool state; all completions commit on the native UI thread.</summary>
internal sealed class BrowserUiApplication
{
    private sealed record WorkResult(string Kind, string? Manifest = null);

    private readonly ProjectBrowser Browser;
    private readonly string Configuration;
    private readonly List<string> Projects = [];
    private readonly Func<string?> PickProject;
    private readonly Func<string?> PickDirectory;
    private readonly Action<string> OpenProject;
    private readonly string CoverCache;
    private Task<WorkResult>? Work;
    private ProjectPreview? Preview;
    private string? CoverTexture;
    private string Status = "选择一个项目以开始";
    private string Diagnostic = "";
    private string ManifestInput = "";
    private string ProjectName = "MyGame";
    private string ParentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    private bool Creating;
    private bool CloseRequested;
    private ulong StateRevision = 1;

    internal BrowserUiApplication(
        ProjectBrowser Browser,
        string Configuration,
        Func<string?> PickProject,
        Func<string?> PickDirectory,
        Action<string> OpenProject,
        string? CoverCache = null)
    {
        this.Browser = Browser;
        this.Configuration = Configuration;
        this.PickProject = PickProject;
        this.PickDirectory = PickDirectory;
        this.OpenProject = OpenProject;
        this.CoverCache = CoverCache ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpEngine",
            "Previews");
        try
        {
            Projects.AddRange(Browser.Recent());
            if (Projects.Count > 0)
            {
                Select(Projects[0]);
            }
        }
        catch (Exception Error)
        {
            Diagnostic = Error.Message;
        }
    }

    internal ulong Revision
    {
        get
        {
            return StateRevision;
        }
    }

    internal bool IsBusy
    {
        get
        {
            return Work is not null;
        }
    }

    internal bool ShouldClose
    {
        get
        {
            return CloseRequested;
        }
    }

    internal IReadOnlyList<string> ProjectPaths
    {
        get
        {
            return Projects;
        }
    }

    internal ProjectPreview? CurrentPreview
    {
        get
        {
            return Preview;
        }
    }

    internal string? CurrentCoverTexture
    {
        get
        {
            return CoverTexture;
        }
    }

    internal string CurrentStatus
    {
        get
        {
            return Status;
        }
    }

    internal string CurrentDiagnostic
    {
        get
        {
            return Diagnostic;
        }
    }

    internal string CurrentManifestInput
    {
        get
        {
            return ManifestInput;
        }
    }

    internal string CurrentProjectName
    {
        get
        {
            return ProjectName;
        }
    }

    internal string CurrentParentDirectory
    {
        get
        {
            return ParentDirectory;
        }
    }

    internal bool IsCreating
    {
        get
        {
            return Creating;
        }
    }

    internal ProjectPreview InspectProject(string ManifestPath)
    {
        return Browser.Preview(ManifestPath);
    }

    internal void RequestClose()
    {
        CloseRequested = true;
        StateRevision++;
    }

    internal object Snapshot()
    {
        return new
        {
            schemaVersion = 1,
            stateRevision = StateRevision,
            mode = "project-browser",
            configuration = Configuration,
            busy = IsBusy,
            status = Status,
            diagnostic = Diagnostic,
            selectedProject = Preview,
            projects = Projects.ToArray(),
            creating = Creating,
            editorAssemblyLoaded = AppDomain.CurrentDomain.GetAssemblies().Any(Assembly =>
                Assembly.GetName().Name == "SharpEngine.Editor"),
            projectModulesLoaded = AppDomain.CurrentDomain.GetAssemblies().Any(Assembly =>
                Assembly.GetCustomAttributesData().Any(Attribute =>
                    Attribute.AttributeType.FullName == "SharpEngine.Modules.SharpEngineModuleAttribute") &&
                Assembly.GetName().Name != "SharpEngine.Runtime"),
        };
    }

    internal void Handle(string Action)
    {
        if (Action is "window.close-requested" or "window.closed" or "window.close")
        {
            RequestClose();
            return;
        }
        if (IsBusy)
        {
            return;
        }
        try
        {
            if (Action.StartsWith("browser.input.manifest:", StringComparison.Ordinal))
            {
                ManifestInput = Action["browser.input.manifest:".Length..];
            }
            else if (Action.StartsWith("browser.input.name:", StringComparison.Ordinal))
            {
                ProjectName = Action["browser.input.name:".Length..];
            }
            else if (Action.StartsWith("browser.input.parent:", StringComparison.Ordinal))
            {
                ParentDirectory = Action["browser.input.parent:".Length..];
            }
            else
            {
                Execute(Action);
            }
        }
        catch (Exception Error)
        {
            Diagnostic = Error.Message;
            Status = "操作未完成";
        }
        StateRevision++;
    }

    private void Execute(string Action)
    {
        Diagnostic = "";
        if (Action.StartsWith("browser.select:", StringComparison.Ordinal))
        {
            var Index = int.Parse(Action["browser.select:".Length..], System.Globalization.CultureInfo.InvariantCulture);
            Select(Projects[Index]);
            return;
        }
        switch (Action)
        {
            case "browser.pick-project":
            {
                var Chosen = PickProject();
                if (Chosen is not null)
                {
                    AddProject(Chosen);
                }
                break;
            }
            case "browser.load-path":
            {
                AddProject(ManifestInput);
                break;
            }
            case "browser.show-create":
            {
                Creating = true;
                break;
            }
            case "browser.pick-parent":
            {
                var Directory = PickDirectory();
                if (Directory is not null)
                {
                    ParentDirectory = Directory;
                }
                break;
            }
            case "browser.create":
            {
                var Name = ProjectName;
                var Parent = ParentDirectory;
                Begin("正在创建项目", () => new WorkResult("created", Browser.Create(Name, Parent)));
                break;
            }
            case "browser.open":
            {
                var Manifest = RequiredProject();
                Begin("正在打开项目", () =>
                {
                    OpenProject(Manifest);
                    return new WorkResult("opened", Manifest);
                });
                break;
            }
            case "browser.back":
            {
                Creating = false;
                break;
            }
            default:
            {
                throw new ArgumentException($"Unknown Project Browser action: {Action}");
            }
        }
    }

    private string RequiredProject()
    {
        if (Preview is null || !Preview.Compatible)
        {
            throw new InvalidOperationException("请先选择有效且兼容的项目");
        }
        return Preview.ManifestPath;
    }

    private void AddProject(string Manifest)
    {
        var FullPath = Path.GetFullPath(Manifest.Trim().Trim('"'));
        Select(FullPath);
        if (!Projects.Contains(FullPath, StringComparer.OrdinalIgnoreCase))
        {
            Projects.Insert(0, FullPath);
        }
        Browser.Remember(FullPath);
    }

    private void Select(string Manifest)
    {
        Preview = Browser.Preview(Manifest);
        ManifestInput = Manifest;
        Creating = false;
        CoverTexture = null;
        Status = Preview.Diagnostic;
        if (Preview.Compatible && Preview.ImagePath is not null)
        {
            CoverTexture = Browser.CreateCoverTexture(Preview.ImagePath, CoverCache);
        }
    }

    private void Begin(string Message, Func<WorkResult> Operation)
    {
        Status = Message;
        Work = Task.Run(Operation);
    }

    internal bool Tick()
    {
        if (Work is null || !Work.IsCompleted)
        {
            return false;
        }
        var Completed = Work;
        Work = null;
        try
        {
            var Result = Completed.GetAwaiter().GetResult();
            if (Result.Kind == "created")
            {
                AddProject(Result.Manifest!);
                Status = "项目已创建，点击打开项目进入 Editor";
            }
            else if (Result.Kind == "opened")
            {
                Browser.Remember(Result.Manifest!);
                Status = "项目已在 Editor 中打开";
                CloseRequested = true;
            }
        }
        catch (Exception Error)
        {
            Diagnostic = Error.Message;
            Status = "操作未完成，请检查错误后重试";
        }
        StateRevision++;
        return true;
    }

    internal static VerticalStackWidget WrapWithWindowChrome(
        UiWidget ContentRoot,
        out UiWindowTitleBarWidget TitleBar,
        Action? OnMinimize = null,
        Action? OnMaximize = null,
        Action? OnClose = null)
    {
        TitleBar = new UiWindowTitleBarWidget
        {
            Title = "SharpEngine",
            Subtitle = "项目选择器",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
            },
        };
        TitleBar.CloseButton.Id = "browser-window-close";
        TitleBar.CloseButton.SemanticId = "browser-window-close";
        TitleBar.CloseButton.ActionName = "window.close";
        if (OnMinimize is not null)
        {
            TitleBar.MinimizeRequested += OnMinimize;
        }
        if (OnMaximize is not null)
        {
            TitleBar.MaximizeRequested += OnMaximize;
        }
        if (OnClose is not null)
        {
            TitleBar.CloseRequested += OnClose;
        }

        ContentRoot.Slot = ContentRoot.Slot with
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
        };

        var WindowRoot = new VerticalStackWidget
        {
            Id = "browser-window-root",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        WindowRoot.AddChild(TitleBar);
        WindowRoot.AddChild(ContentRoot);
        return WindowRoot;
    }

    /// <summary>Produces a headless Retained UI snapshot JSON for validation callers.</summary>
    internal string Render()
    {
        UiControllerRegistry.RegisterAssembly(typeof(ProjectBrowserController).Assembly);
        var EngineRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT") ?? AppContext.BaseDirectory;
        var Document = ProjectBrowserController.LoadDocument(EngineRoot);
        var Assets = AssetRegistry.Load(EngineRoot, null);
        var Instantiator = new UiScreenInstantiator(Assets);
        using var Screen = Instantiator.Instantiate(Document);
        var Host = new UiHost("main", ProjectBrowserController.SlotId);
        var Controller = Screen.GetController<ProjectBrowserController>();
        if (Controller is not null)
        {
            Controller.Attach(this, null);
            Controller.ApplyResponsiveLayout(1100.0f, 760.0f - UiWindowTitleBarWidget.DefaultHeight);
            Controller.SyncFromState(true);
        }
        UiWindowTitleBarWidget TitleBar;
        Host.Root = WrapWithWindowChrome(Screen.Root, out TitleBar);
        Host.Update(0.0f, 1100.0f, 760.0f);
        return Host.DescribeCanvasSnapshotJson();
    }
}
