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
    private readonly Func<string?>? PickZip;
    private readonly Action<string> OpenProject;
    private readonly string CoverCache;
    private readonly List<ProjectTemplateDescriptor> Templates = [];
    private readonly List<ContentPackDescriptor> ContentPacks = [];
    private ContentPackDescriptor? StarterContentPack;
    private Task<WorkResult>? Work;
    private ProjectPreview? Preview;
    private string? CoverTexture;
    private string? TemplateCoverTexture;
    private string Status = "选择一个项目以开始";
    private string Diagnostic = "";
    private string ManifestInput = "";
    private string ProjectName = "MyGame";
    private string ParentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    private string SelectedTemplateId = "";
    private string TemplateCategoryFilter = "all";
    private string ZipPath = "";
    private string ImportProjectName = "";
    private string LastSuggestedImportName = "";
    private ZipSampleInspection? ZipInspection;
    private bool IncludeStarterContent;
    private bool StarterContentUserOverridden;
    private bool Creating;
    private bool Importing;
    private bool CloseRequested;
    private ulong StateRevision = 1;

    internal BrowserUiApplication(
        ProjectBrowser Browser,
        string Configuration,
        Func<string?> PickProject,
        Func<string?> PickDirectory,
        Action<string> OpenProject,
        string? CoverCache = null,
        Func<string?>? PickZip = null)
    {
        this.Browser = Browser;
        this.Configuration = Configuration;
        this.PickProject = PickProject;
        this.PickDirectory = PickDirectory;
        this.PickZip = PickZip;
        this.OpenProject = OpenProject;
        this.CoverCache = CoverCache ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpEngine",
            "Previews");
        try
        {
            ContentPacks.AddRange(Browser.DiscoverContentPacks());
            StarterContentPack = FindStarterContentPack();
        }
        catch (Exception Error)
        {
            Diagnostic = Error.Message;
        }
        try
        {
            Templates.AddRange(Browser.DiscoverTemplates());
            SelectDefaultTemplate();
        }
        catch (Exception Error)
        {
            Diagnostic = Error.Message;
        }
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

    internal bool IsImporting
    {
        get
        {
            return Importing;
        }
    }

    internal IReadOnlyList<ProjectTemplateDescriptor> AllTemplates
    {
        get
        {
            return Templates;
        }
    }

    internal string CurrentTemplateCategoryFilter
    {
        get
        {
            return TemplateCategoryFilter;
        }
    }

    internal string CurrentSelectedTemplateId
    {
        get
        {
            return SelectedTemplateId;
        }
    }

    internal IReadOnlyList<ProjectTemplateDescriptor> FilteredTemplates
    {
        get
        {
            if (string.Equals(TemplateCategoryFilter, "template", StringComparison.OrdinalIgnoreCase))
            {
                return Templates.Where(Item => Item.Kind == ProjectTemplateKind.BlankTemplate).ToArray();
            }
            if (string.Equals(TemplateCategoryFilter, "sample", StringComparison.OrdinalIgnoreCase))
            {
                return Templates.Where(Item => Item.Kind == ProjectTemplateKind.Sample).ToArray();
            }
            return Templates;
        }
    }

    internal ProjectTemplateDescriptor? SelectedTemplate
    {
        get
        {
            for (var Index = 0; Index < Templates.Count; Index++)
            {
                if (string.Equals(Templates[Index].Id, SelectedTemplateId, StringComparison.OrdinalIgnoreCase))
                {
                    return Templates[Index];
                }
            }
            return null;
        }
    }

    internal string? CurrentTemplateCoverTexture
    {
        get
        {
            return TemplateCoverTexture;
        }
    }

    internal string CurrentZipPath
    {
        get
        {
            return ZipPath;
        }
    }

    internal string CurrentImportProjectName
    {
        get
        {
            return ImportProjectName;
        }
    }

    internal ZipSampleInspection? CurrentZipInspection
    {
        get
        {
            return ZipInspection;
        }
    }

    internal bool CurrentIncludeStarterContent
    {
        get
        {
            return IncludeStarterContent;
        }
    }

    internal bool HasStarterContentPack
    {
        get
        {
            return StarterContentPack is not null;
        }
    }

    internal ContentPackDescriptor? CurrentStarterContentPack
    {
        get
        {
            return StarterContentPack;
        }
    }

    internal IReadOnlyList<ContentPackDescriptor> AvailableContentPacks
    {
        get
        {
            return ContentPacks;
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
            importing = Importing,
            selectedTemplateId = SelectedTemplateId,
            templateCategoryFilter = TemplateCategoryFilter,
            templates = Templates.Select(Item => new
            {
                id = Item.Id,
                displayName = Item.DisplayName,
                category = Item.Category,
                kind = Item.Kind == ProjectTemplateKind.BlankTemplate ? "template" : "sample",
                description = Item.Description,
                tags = Item.Tags.ToArray(),
                defaultProjectName = Item.DefaultProjectName,
                hasCover = !string.IsNullOrWhiteSpace(Item.CoverImagePath),
                isDefaultBlankTemplate = Item.IsDefaultBlankTemplate,
            }).ToArray(),
            zipPath = ZipPath,
            zipInspection = ZipInspection,
            includeStarterContent = IncludeStarterContent,
            availableContentPacks = ContentPacks.Select(Pack => new
            {
                id = Pack.Id,
                displayName = Pack.DisplayName,
                category = Pack.Category,
                version = Pack.Version,
                assetCount = Pack.AssetCount,
                description = Pack.Description,
                tags = Pack.Tags.ToArray(),
            }).ToArray(),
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
            else if (Action.StartsWith("browser.input.zip:", StringComparison.Ordinal))
            {
                ZipPath = Action["browser.input.zip:".Length..];
            }
            else if (Action.StartsWith("browser.input.import-name:", StringComparison.Ordinal))
            {
                ImportProjectName = Action["browser.input.import-name:".Length..];
            }
            else if (Action.StartsWith("browser.input.import-parent:", StringComparison.Ordinal))
            {
                ParentDirectory = Action["browser.input.import-parent:".Length..];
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
        if (Action.StartsWith("browser.template.filter:", StringComparison.Ordinal))
        {
            SetTemplateFilter(Action["browser.template.filter:".Length..]);
            return;
        }
        if (Action.StartsWith("browser.template.select:", StringComparison.Ordinal))
        {
            SelectTemplate(Action["browser.template.select:".Length..]);
            return;
        }
        if (Action.StartsWith("browser.set-starter-content:", StringComparison.Ordinal))
        {
            var RawValue = Action["browser.set-starter-content:".Length..].Trim();
            var Parsed = false;
            var Valid = bool.TryParse(RawValue, out Parsed);
            if (!Valid)
            {
                throw new ArgumentException($"Invalid starter content flag: {RawValue}");
            }
            IncludeStarterContent = Parsed && HasStarterContentPack;
            StarterContentUserOverridden = true;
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
                Importing = false;
                if (string.IsNullOrWhiteSpace(SelectedTemplateId) && Templates.Count > 0)
                {
                    SelectDefaultTemplate();
                }
                break;
            }
            case "browser.show-import":
            {
                Creating = false;
                Importing = true;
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
            case "browser.toggle-starter-content":
            {
                if (HasStarterContentPack)
                {
                    IncludeStarterContent = !IncludeStarterContent;
                }
                else
                {
                    IncludeStarterContent = false;
                }
                StarterContentUserOverridden = true;
                break;
            }
            case "browser.create":
            {
                var Name = ProjectName;
                var Parent = ParentDirectory;
                var TemplateId = SelectedTemplateId;
                var ShouldIncludeStarterContent = IncludeStarterContent && HasStarterContentPack;
                if (!string.IsNullOrWhiteSpace(TemplateId) && Templates.Count > 0)
                {
                    Begin("正在创建项目", () => new WorkResult("created", Browser.CreateFromTemplate(TemplateId, Name, Parent, ShouldIncludeStarterContent)));
                }
                else
                {
                    Begin("正在创建项目", () =>
                    {
                        var ManifestPath = Browser.Create(Name, Parent);
                        if (ShouldIncludeStarterContent)
                        {
                            Browser.InstallStarterContentPack(ManifestPath);
                        }
                        return new WorkResult("created", ManifestPath);
                    });
                }
                break;
            }
            case "browser.pick-zip":
            {
                var Chosen = PickZip?.Invoke();
                if (!string.IsNullOrWhiteSpace(Chosen))
                {
                    ZipPath = Chosen;
                    InspectCurrentZip();
                }
                break;
            }
            case "browser.inspect-zip":
            {
                InspectCurrentZip();
                break;
            }
            case "browser.import-zip":
            {
                var Zip = ZipPath.Trim().Trim('"');
                var Name = ImportProjectName.Trim();
                var Parent = ParentDirectory.Trim().Trim('"');
                Begin("正在导入示例包", () => new WorkResult("imported", Browser.ImportZipSample(Zip, Name, Parent)));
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
                Importing = false;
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
        Importing = false;
        CoverTexture = null;
        Status = Preview.Diagnostic;
        if (Preview.Compatible && Preview.ImagePath is not null)
        {
            CoverTexture = Browser.CreateCoverTexture(Preview.ImagePath, CoverCache);
        }
    }

    private void SelectDefaultTemplate()
    {
        if (Templates.Count == 0)
        {
            SelectedTemplateId = "";
            TemplateCoverTexture = null;
            if (!StarterContentUserOverridden)
            {
                IncludeStarterContent = HasStarterContentPack;
            }
            return;
        }
        ProjectTemplateDescriptor? DefaultTemplate = null;
        for (var Index = 0; Index < Templates.Count; Index++)
        {
            if (Templates[Index].IsDefaultBlankTemplate)
            {
                DefaultTemplate = Templates[Index];
                break;
            }
        }
        if (DefaultTemplate is null)
        {
            for (var Index = 0; Index < Templates.Count; Index++)
            {
                if (string.Equals(Templates[Index].Id, "basic-project", StringComparison.OrdinalIgnoreCase))
                {
                    DefaultTemplate = Templates[Index];
                    break;
                }
            }
        }
        DefaultTemplate ??= Templates[0];
        SelectTemplate(DefaultTemplate.Id);
    }

    private void SetTemplateFilter(string Filter)
    {
        var Normalized = (Filter ?? string.Empty).Trim().ToLowerInvariant();
        if (Normalized is not ("all" or "template" or "sample"))
        {
            throw new ArgumentException($"Unknown template filter: {Filter}");
        }
        TemplateCategoryFilter = Normalized;
        var Visible = FilteredTemplates;
        if (Visible.Count > 0 && !Visible.Any(Item => string.Equals(Item.Id, SelectedTemplateId, StringComparison.OrdinalIgnoreCase)))
        {
            SelectTemplate(Visible[0].Id);
        }
    }

    private void SelectTemplate(string TemplateId)
    {
        ProjectTemplateDescriptor? Found = null;
        for (var Index = 0; Index < Templates.Count; Index++)
        {
            if (string.Equals(Templates[Index].Id, TemplateId, StringComparison.OrdinalIgnoreCase))
            {
                Found = Templates[Index];
                break;
            }
        }
        if (Found is null)
        {
            throw new ArgumentException($"Unknown project template: {TemplateId}");
        }

        var ShouldUpdateProjectName = string.IsNullOrWhiteSpace(ProjectName) ||
            string.Equals(ProjectName, "MyGame", StringComparison.OrdinalIgnoreCase) ||
            Templates.Any(Item => string.Equals(Item.DefaultProjectName, ProjectName, StringComparison.OrdinalIgnoreCase));
        SelectedTemplateId = Found.Id;
        if (ShouldUpdateProjectName && !string.IsNullOrWhiteSpace(Found.DefaultProjectName))
        {
            ProjectName = Found.DefaultProjectName;
        }
        if (!StarterContentUserOverridden)
        {
            IncludeStarterContent = HasStarterContentPack && Found.IsDefaultBlankTemplate;
        }

        TemplateCoverTexture = null;
        if (!string.IsNullOrWhiteSpace(Found.CoverImagePath) && File.Exists(Found.CoverImagePath))
        {
            try
            {
                TemplateCoverTexture = Browser.CreateCoverTexture(Found.CoverImagePath, CoverCache);
            }
            catch
            {
                TemplateCoverTexture = null;
            }
        }
    }

    private ContentPackDescriptor? FindStarterContentPack()
    {
        for (var Index = 0; Index < ContentPacks.Count; Index++)
        {
            if (string.Equals(ContentPacks[Index].Id, ContentPackCatalog.StarterContentPackId, StringComparison.OrdinalIgnoreCase))
            {
                return ContentPacks[Index];
            }
        }
        return null;
    }

    private void InspectCurrentZip()
    {
        var NormalizedZip = ZipPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(NormalizedZip))
        {
            ZipInspection = null;
            Diagnostic = "请先选择或输入 .zip 示例包路径";
            Status = "操作未完成";
            return;
        }
        var Inspection = Browser.InspectZipSample(NormalizedZip);
        ZipInspection = Inspection;
        if (Inspection.Valid)
        {
            var ShouldFillName = string.IsNullOrWhiteSpace(ImportProjectName) ||
                (!string.IsNullOrWhiteSpace(LastSuggestedImportName) &&
                 string.Equals(ImportProjectName, LastSuggestedImportName, StringComparison.OrdinalIgnoreCase));
            if (ShouldFillName && !string.IsNullOrWhiteSpace(Inspection.SuggestedProjectName))
            {
                ImportProjectName = Inspection.SuggestedProjectName;
                LastSuggestedImportName = Inspection.SuggestedProjectName;
            }
            Diagnostic = "";
            Status = $"示例包校验通过：{Inspection.DisplayName}";
        }
        else
        {
            Diagnostic = Inspection.Diagnostic;
            Status = "示例包校验失败";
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
            else if (Result.Kind == "imported")
            {
                AddProject(Result.Manifest!);
                Importing = false;
                Creating = false;
                Status = "示例包已导入，点击打开项目进入 Editor";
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
