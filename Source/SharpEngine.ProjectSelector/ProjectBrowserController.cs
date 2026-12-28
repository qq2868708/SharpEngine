using System.Text;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.ProjectSelector;

[UiController("project-browser.ui.main", "Project Browser")]
public sealed partial class ProjectBrowserController : UiControllerBase
{
    internal const string SlotId = "builtin.project-browser";
    private const string EmbeddedResourceName = "SharpEngine.ProjectSelector.UI.ProjectBrowser.sui";
    private const string FolderIconUri = "sharpengine-resource://engine/Resources/Editor/Icons/folder.tga";

    [UiBindWidget("browser-root")]
    private PanelWidget? RootPanel;

    [UiBindWidget("browser-layout")]
    private VerticalStackWidget? LayoutStack;

    [UiBindWidget("browser-heading")]
    private HorizontalStackWidget? HeadingRow;

    [UiBindWidget("browser-title")]
    private TextWidget? TitleText;

    [UiBindWidget("browser-subtitle")]
    private TextWidget? SubtitleText;

    [UiBindWidget("browser-new")]
    private ButtonWidget? NewButton;

    [UiBindWidget("browser-browse")]
    private ButtonWidget? BrowseButton;

    [UiBindWidget("browser-path-row")]
    private HorizontalStackWidget? PathRow;

    [UiBindWidget("browser-path-input")]
    private TextInputWidget? PathInput;

    [UiBindWidget("browser-load-path")]
    private ButtonWidget? LoadPathButton;

    [UiBindWidget("browser-columns-horizontal")]
    private HorizontalStackWidget? ColumnsHorizontal;

    [UiBindWidget("browser-columns-vertical")]
    private VerticalStackWidget? ColumnsVertical;

    [UiBindWidget("browser-projects-pane")]
    private VerticalStackWidget? ProjectsPane;

    [UiBindWidget("browser-columns-divider")]
    private PanelWidget? ColumnsDivider;

    [UiBindWidget("browser-projects-list")]
    private VerticalStackWidget? ProjectsList;

    [UiBindWidget("browser-projects-empty")]
    private TextWidget? ProjectsEmptyText;

    [UiBindWidget("browser-details-scroll")]
    private ScrollViewWidget? DetailsScroll;

    [UiBindWidget("browser-details-content")]
    private VerticalStackWidget? DetailsContent;

    [UiBindWidget("browser-preview-view")]
    private VerticalStackWidget? PreviewView;

    [UiBindWidget("browser-cover-panel")]
    private PanelWidget? CoverPanel;

    [UiBindWidget("browser-cover-placeholder")]
    private TextWidget? CoverPlaceholder;

    [UiBindWidget("browser-cover-image")]
    private ImageWidget? CoverImage;

    [UiBindWidget("browser-preview-empty")]
    private TextWidget? PreviewEmptyText;

    [UiBindWidget("browser-preview-title")]
    private TextWidget? PreviewTitleText;

    [UiBindWidget("browser-preview-meta")]
    private TextWidget? PreviewMetaText;

    [UiBindWidget("browser-preview-actions")]
    private HorizontalStackWidget? PreviewActionsRow;

    [UiBindWidget("browser-open")]
    private ButtonWidget? OpenButton;

    [UiBindWidget("browser-create-view")]
    private VerticalStackWidget? CreateView;

    [UiBindWidget("browser-create-header")]
    private HorizontalStackWidget? CreateHeaderRow;

    [UiBindWidget("browser-create-title")]
    private TextWidget? CreateTitleText;

    [UiBindWidget("browser-template-filters")]
    private HorizontalStackWidget? TemplateFiltersRow;

    [UiBindWidget("browser-template-filter-all")]
    private ButtonWidget? TemplateFilterAllButton;

    [UiBindWidget("browser-template-filter-template")]
    private ButtonWidget? TemplateFilterTemplateButton;

    [UiBindWidget("browser-template-filter-sample")]
    private ButtonWidget? TemplateFilterSampleButton;

    [UiBindWidget("browser-template-gallery")]
    private WrapStackWidget? TemplateGallery;

    [UiBindWidget("browser-template-summary")]
    private PanelWidget? TemplateSummaryPanel;

    [UiBindWidget("browser-template-cover-panel")]
    private PanelWidget? TemplateCoverPanel;

    [UiBindWidget("browser-template-cover-badge")]
    private TextWidget? TemplateCoverBadge;

    [UiBindWidget("browser-template-cover-image")]
    private ImageWidget? TemplateCoverImage;

    [UiBindWidget("browser-template-selected-title")]
    private TextWidget? TemplateSelectedTitleText;

    [UiBindWidget("browser-template-selected-desc")]
    private TextWidget? TemplateSelectedDescText;

    [UiBindWidget("browser-name-label")]
    private TextWidget? NameLabelText;

    [UiBindWidget("browser-name-input")]
    private TextInputWidget? NameInput;

    [UiBindWidget("browser-parent-label")]
    private TextWidget? ParentLabelText;

    [UiBindWidget("browser-parent-input")]
    private TextInputWidget? ParentInput;

    [UiBindWidget("browser-starter-content-row")]
    private HorizontalStackWidget? StarterContentRow;

    [UiBindWidget("browser-include-starter-content")]
    private CheckBoxWidget? StarterContentCheckBox;

    [UiBindWidget("browser-starter-content-hint")]
    private TextWidget? StarterContentHintText;

    [UiBindWidget("browser-create-actions")]
    private WrapStackWidget? CreateActionsRow;

    [UiBindWidget("browser-pick-parent")]
    private ButtonWidget? PickParentButton;

    [UiBindWidget("browser-create")]
    private ButtonWidget? CreateButton;

    [UiBindWidget("browser-create-back")]
    private ButtonWidget? CreateBackButton;

    [UiBindWidget("browser-status")]
    private TextWidget? StatusText;

    [UiBindWidget("browser-diagnostic-box")]
    private PanelWidget? DiagnosticBox;

    [UiBindWidget("browser-diagnostic")]
    private TextWidget? DiagnosticText;

    private BrowserUiApplication? Application;
    private Action? AfterMutation;
    private ulong LastSyncedRevision;
    private bool SuppressInputEvents;
    private bool HasResponsiveState;
    private bool CurrentNarrow;
    private bool CurrentCompactHeight;
    private float CurrentCoverHeight;
    private float CurrentProjectsWidth;
    private float CurrentProjectsHeight;
    private bool LastCreatingMode;
    private string LastSelectedManifest = string.Empty;
    private string LastProjectsSignature = string.Empty;
    private string LastTemplatesSignature = string.Empty;

    internal static UiDocumentAsset LoadDocument(string EngineRoot)
    {
        if (!string.IsNullOrWhiteSpace(EngineRoot))
        {
            var DiskPath = Path.Combine(EngineRoot, "Content", "UI", "Editor", "ProjectBrowser.sui");
            if (File.Exists(DiskPath))
            {
                return UiDocumentAsset.Parse(File.ReadAllText(DiskPath), DiskPath);
            }
        }
        var Stream = typeof(ProjectBrowserController).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (Stream is null)
        {
            throw new InvalidOperationException($"Missing embedded Project Browser UI document '{EmbeddedResourceName}'.");
        }
        using (Stream)
        using (var Reader = new StreamReader(Stream))
        {
            return UiDocumentAsset.Parse(Reader.ReadToEnd(), EmbeddedResourceName);
        }
    }

    internal void Attach(BrowserUiApplication State, Action? OnAfterMutation)
    {
        Application = State;
        AfterMutation = OnAfterMutation;
        LastSyncedRevision = 0;
        LastProjectsSignature = string.Empty;
        LastTemplatesSignature = string.Empty;
        SyncFromState(true);
    }

    internal void ApplyResponsiveLayout(float Width, float Height)
    {
        if (Width <= 1.0f || Height <= 1.0f)
        {
            return;
        }

        var Narrow = Width <= 720.0f;
        var CompactHeight = Height <= 568.0f;
        var CoverHeight = Math.Clamp(MathF.Round(Height * 0.28f), 76.0f, 220.0f);
        var ProjectsWidth = Narrow ? 0.0f : Math.Clamp(MathF.Round(Width * 0.29f), 190.0f, 300.0f);
        var ProjectsHeight = Narrow ? (Height <= 350.0f ? 72.0f : 92.0f) : 0.0f;

        var LayoutChanged = !HasResponsiveState ||
            CurrentNarrow != Narrow ||
            CurrentCompactHeight != CompactHeight ||
            MathF.Abs(CurrentCoverHeight - CoverHeight) > 0.5f ||
            MathF.Abs(CurrentProjectsWidth - ProjectsWidth) > 0.5f ||
            MathF.Abs(CurrentProjectsHeight - ProjectsHeight) > 0.5f;

        if (!LayoutChanged)
        {
            return;
        }

        var StackedChanged = !HasResponsiveState || CurrentNarrow != Narrow;
        HasResponsiveState = true;
        CurrentNarrow = Narrow;
        CurrentCompactHeight = CompactHeight;
        CurrentCoverHeight = CoverHeight;
        CurrentProjectsWidth = ProjectsWidth;
        CurrentProjectsHeight = ProjectsHeight;

        if (RootPanel is not null)
        {
            var RootPad = Narrow
                ? new UiThickness(12.0f, 10.0f, 12.0f, 10.0f)
                : CompactHeight
                    ? new UiThickness(16.0f, 10.0f, 16.0f, 10.0f)
                    : new UiThickness(28.0f, 22.0f, 28.0f, 18.0f);
            RootPanel.LocalStyle = RootPanel.LocalStyle with
            {
                Padding = RootPad,
            };
        }

        if (LayoutStack is not null)
        {
            LayoutStack.Gap = Narrow || CompactHeight ? 6.0f : 14.0f;
        }

        if (HeadingRow is not null)
        {
            HeadingRow.Gap = Narrow ? 6.0f : 10.0f;
            HeadingRow.Slot = HeadingRow.Slot with
            {
                Height = UiAxisSize.Fixed(Narrow ? 32.0f : CompactHeight ? 34.0f : 44.0f),
            };
        }

        if (TitleText is not null)
        {
            TitleText.LocalStyle = TitleText.LocalStyle with
            {
                FontSize = Narrow ? 20.0f : CompactHeight ? 22.0f : 26.0f,
            };
        }

        if (SubtitleText is not null)
        {
            SubtitleText.Visible = !Narrow;
        }

        var ButtonHeight = Narrow || CompactHeight ? 28.0f : 32.0f;
        var HeaderButtonPad = Narrow
            ? new UiThickness(6.0f, 4.0f, 6.0f, 4.0f)
            : new UiThickness(10.0f, 4.0f, 10.0f, 4.0f);
        if (NewButton is not null)
        {
            NewButton.Slot = NewButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 80.0f : 92.0f),
                Height = UiAxisSize.Fixed(ButtonHeight),
            };
            NewButton.LocalStyle = NewButton.LocalStyle with
            {
                Padding = HeaderButtonPad,
            };
        }

        if (BrowseButton is not null)
        {
            BrowseButton.Slot = BrowseButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 84.0f : 96.0f),
                Height = UiAxisSize.Fixed(ButtonHeight),
            };
            BrowseButton.LocalStyle = BrowseButton.LocalStyle with
            {
                Padding = HeaderButtonPad,
            };
        }

        if (PathRow is not null)
        {
            PathRow.Gap = Narrow ? 6.0f : 10.0f;
            PathRow.Slot = PathRow.Slot with
            {
                Height = UiAxisSize.Fixed(Narrow ? 28.0f : CompactHeight ? 30.0f : 32.0f),
            };
        }

        if (LoadPathButton is not null)
        {
            LoadPathButton.Slot = LoadPathButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 80.0f : 92.0f),
            };
        }

        if (StackedChanged &&
            ColumnsHorizontal is not null &&
            ColumnsVertical is not null &&
            ProjectsPane is not null &&
            ColumnsDivider is not null &&
            DetailsScroll is not null)
        {
            if (Narrow)
            {
                ColumnsHorizontal.Visible = false;
                ColumnsVertical.Visible = true;
                ColumnsVertical.AddChild(ProjectsPane);
                ColumnsVertical.AddChild(ColumnsDivider);
                ColumnsVertical.AddChild(DetailsScroll);
            }
            else
            {
                ColumnsVertical.Visible = false;
                ColumnsHorizontal.Visible = true;
                ColumnsHorizontal.AddChild(ProjectsPane);
                ColumnsHorizontal.AddChild(ColumnsDivider);
                ColumnsHorizontal.AddChild(DetailsScroll);
            }
        }

        if (ProjectsPane is not null)
        {
            ProjectsPane.Gap = Narrow || CompactHeight ? 4.0f : 8.0f;
            ProjectsPane.Padding = Narrow
                ? UiThickness.Symmetric(8.0f, 6.0f)
                : CompactHeight
                    ? UiThickness.All(8.0f)
                    : UiThickness.All(12.0f);
            ProjectsPane.Slot = Narrow
                ? new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(ProjectsHeight),
                    ClipContent = true,
                }
                : new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(ProjectsWidth),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                };
        }

        if (ColumnsDivider is not null)
        {
            ColumnsDivider.Slot = Narrow
                ? new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(1.0f),
                }
                : new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(1.0f),
                    Height = UiAxisSize.Fill(),
                };
        }

        if (DetailsScroll is not null)
        {
            DetailsScroll.Slot = DetailsScroll.Slot with
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            };
        }

        if (DetailsContent is not null)
        {
            DetailsContent.Gap = Narrow || CompactHeight ? 8.0f : 14.0f;
            DetailsContent.Padding = Narrow
                ? new UiThickness(12.0f, 10.0f, 14.0f, 14.0f)
                : CompactHeight
                    ? new UiThickness(16.0f, 10.0f, 16.0f, 14.0f)
                    : new UiThickness(24.0f, 20.0f, 24.0f, 24.0f);
        }

        if (PreviewView is not null)
        {
            PreviewView.Gap = Narrow || CompactHeight ? 8.0f : 14.0f;
        }

        if (CoverPanel is not null)
        {
            CoverPanel.Slot = CoverPanel.Slot with
            {
                Height = UiAxisSize.Fixed(CoverHeight),
            };
        }

        if (PreviewTitleText is not null)
        {
            PreviewTitleText.LocalStyle = PreviewTitleText.LocalStyle with
            {
                FontSize = Narrow || CompactHeight ? 17.0f : 20.0f,
            };
        }

        if (CreateView is not null)
        {
            CreateView.Gap = Narrow || CompactHeight ? 6.0f : 8.0f;
        }

        if (CreateHeaderRow is not null)
        {
            CreateHeaderRow.Gap = Narrow ? 4.0f : 8.0f;
            CreateHeaderRow.Slot = CreateHeaderRow.Slot with
            {
                Height = UiAxisSize.Fixed(28.0f),
            };
        }

        if (CreateTitleText is not null)
        {
            CreateTitleText.Text = Narrow ? "创建项目" : "选择项目模板";
            CreateTitleText.LocalStyle = CreateTitleText.LocalStyle with
            {
                FontSize = Narrow ? 14.0f : CompactHeight ? 15.0f : 16.0f,
            };
        }

        if (TemplateFiltersRow is not null)
        {
            TemplateFiltersRow.Gap = Narrow ? 4.0f : 6.0f;
        }

        if (TemplateFilterAllButton is not null)
        {
            TemplateFilterAllButton.Slot = TemplateFilterAllButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 40.0f : 48.0f),
                Height = UiAxisSize.Fixed(24.0f),
            };
        }

        if (TemplateFilterTemplateButton is not null)
        {
            TemplateFilterTemplateButton.Slot = TemplateFilterTemplateButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 44.0f : 52.0f),
                Height = UiAxisSize.Fixed(24.0f),
            };
        }

        if (TemplateFilterSampleButton is not null)
        {
            TemplateFilterSampleButton.Slot = TemplateFilterSampleButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 44.0f : 52.0f),
                Height = UiAxisSize.Fixed(24.0f),
            };
        }

        if (TemplateSummaryPanel is not null)
        {
            TemplateSummaryPanel.Slot = TemplateSummaryPanel.Slot with
            {
                Height = UiAxisSize.Fixed(Narrow || CompactHeight ? 50.0f : 56.0f),
            };
        }

        if (TemplateCoverPanel is not null)
        {
            TemplateCoverPanel.Slot = TemplateCoverPanel.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 76.0f : 88.0f),
            };
        }

        if (StarterContentRow is not null)
        {
            StarterContentRow.Gap = Narrow ? 4.0f : 8.0f;
        }

        if (StarterContentCheckBox is not null)
        {
            StarterContentCheckBox.Slot = StarterContentCheckBox.Slot with
            {
                Width = Narrow ? UiAxisSize.Fill() : UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(24.0f),
            };
        }

        if (StarterContentHintText is not null)
        {
            var ShowStarterContent = Application is not null &&
                Application.IsCreating &&
                Application.HasStarterContentPack;
            StarterContentHintText.Visible = ShowStarterContent && !Narrow;
        }

        if (StatusText is not null)
        {
            StatusText.Slot = StatusText.Slot with
            {
                Height = UiAxisSize.Fixed(Narrow || CompactHeight ? 20.0f : 24.0f),
            };
        }

        LastProjectsSignature = string.Empty;
        LastTemplatesSignature = string.Empty;
        if (Application is not null)
        {
            RebuildProjectsList(Application);
            RebuildTemplateGallery(Application);
        }
    }

    internal void SyncFromState(bool Force)
    {
        var State = Application;
        if (State is null)
        {
            return;
        }
        if (!Force && LastSyncedRevision == State.Revision)
        {
            return;
        }
        LastSyncedRevision = State.Revision;

        var Busy = State.IsBusy;
        var Creating = State.IsCreating;
        var ShowPreview = !Creating;
        var Preview = State.CurrentPreview;
        var Cover = State.CurrentCoverTexture;
        var SelectedManifest = Preview?.ManifestPath ?? string.Empty;

        var ModeOrSelectionChanged = Force ||
            LastCreatingMode != Creating ||
            !string.Equals(LastSelectedManifest, SelectedManifest, StringComparison.OrdinalIgnoreCase);
        LastCreatingMode = Creating;
        LastSelectedManifest = SelectedManifest;

        ApplyButtonState(NewButton, Primary: true, Enabled: !Busy);
        ApplyButtonState(BrowseButton, Primary: false, Enabled: !Busy);
        ApplyButtonState(LoadPathButton, Primary: false, Enabled: !Busy);
        ApplyButtonState(PickParentButton, Primary: false, Enabled: !Busy);
        ApplyButtonState(CreateButton, Primary: true, Enabled: !Busy);
        ApplyButtonState(CreateBackButton, Primary: false, Enabled: !Busy);
        ApplyButtonState(OpenButton, Primary: true, Enabled: !Busy && Preview is not null && Preview.Compatible);

        var Filter = State.CurrentTemplateCategoryFilter;
        ApplyFilterPillState(TemplateFilterAllButton, Selected: string.Equals(Filter, "all", StringComparison.OrdinalIgnoreCase), Enabled: !Busy);
        ApplyFilterPillState(TemplateFilterTemplateButton, Selected: string.Equals(Filter, "template", StringComparison.OrdinalIgnoreCase), Enabled: !Busy);
        ApplyFilterPillState(TemplateFilterSampleButton, Selected: string.Equals(Filter, "sample", StringComparison.OrdinalIgnoreCase), Enabled: !Busy);

        SyncInputText(PathInput, State.CurrentManifestInput, !Busy);
        SyncInputText(NameInput, State.CurrentProjectName, !Busy);
        SyncInputText(ParentInput, State.CurrentParentDirectory, !Busy);

        RebuildProjectsList(State);
        RebuildTemplateGallery(State);

        if (PreviewView is not null)
        {
            PreviewView.Visible = ShowPreview;
        }
        if (CreateView is not null)
        {
            CreateView.Visible = Creating;
        }

        var HasPreview = ShowPreview && Preview is not null;
        var HasCover = ShowPreview && !string.IsNullOrWhiteSpace(Cover);

        if (CoverPanel is not null)
        {
            CoverPanel.Visible = ShowPreview;
        }
        if (CoverPlaceholder is not null)
        {
            CoverPlaceholder.Visible = ShowPreview && !HasCover;
        }
        if (CoverImage is not null)
        {
            CoverImage.Visible = HasCover;
            CoverImage.ImageAsset = HasCover ? Cover!.Replace('\\', '/') : string.Empty;
        }
        if (PreviewEmptyText is not null)
        {
            PreviewEmptyText.Visible = ShowPreview && Preview is null;
        }
        if (PreviewTitleText is not null)
        {
            PreviewTitleText.Visible = HasPreview;
            PreviewTitleText.Text = HasPreview ? Preview!.Name : string.Empty;
        }
        if (PreviewMetaText is not null)
        {
            PreviewMetaText.Visible = HasPreview;
            if (HasPreview)
            {
                var FolderPath = Path.GetDirectoryName(Preview!.ManifestPath) ?? Preview.ManifestPath;
                var VersionLine = string.IsNullOrWhiteSpace(Preview.EngineVersion)
                    ? "版本：未知"
                    : Preview.Compatible
                        ? $"版本：{Preview.EngineVersion}"
                        : $"版本：{Preview.EngineVersion}（当前引擎不兼容）";
                PreviewMetaText.Text = Preview.Compatible
                    ? $"{VersionLine}\n位置：{FolderPath}"
                    : $"{VersionLine}\n位置：{FolderPath}\n说明：{Preview.Diagnostic}";
            }
            else
            {
                PreviewMetaText.Text = string.Empty;
            }
        }
        if (PreviewActionsRow is not null)
        {
            PreviewActionsRow.Visible = HasPreview;
        }
        if (OpenButton is not null)
        {
            OpenButton.Visible = HasPreview;
        }

        if (CreateHeaderRow is not null)
        {
            CreateHeaderRow.Visible = Creating;
        }
        if (CreateTitleText is not null)
        {
            CreateTitleText.Visible = Creating;
        }
        if (TemplateFiltersRow is not null)
        {
            TemplateFiltersRow.Visible = Creating;
        }
        if (TemplateFilterAllButton is not null)
        {
            TemplateFilterAllButton.Visible = Creating;
        }
        if (TemplateFilterTemplateButton is not null)
        {
            TemplateFilterTemplateButton.Visible = Creating;
        }
        if (TemplateFilterSampleButton is not null)
        {
            TemplateFilterSampleButton.Visible = Creating;
        }
        if (TemplateGallery is not null)
        {
            TemplateGallery.Visible = Creating;
        }

        var SelectedTemplate = State.SelectedTemplate;
        var TemplateCover = State.CurrentTemplateCoverTexture;
        var HasTemplateCover = Creating && !string.IsNullOrWhiteSpace(TemplateCover);
        if (TemplateSummaryPanel is not null)
        {
            TemplateSummaryPanel.Visible = Creating;
        }
        if (TemplateCoverPanel is not null)
        {
            TemplateCoverPanel.Visible = Creating;
        }
        if (TemplateCoverBadge is not null)
        {
            TemplateCoverBadge.Visible = Creating && !HasTemplateCover;
            TemplateCoverBadge.Text = SelectedTemplate is not null && SelectedTemplate.Kind == ProjectTemplateKind.Sample
                ? "示例"
                : "空白";
        }
        if (TemplateCoverImage is not null)
        {
            TemplateCoverImage.Visible = HasTemplateCover;
            TemplateCoverImage.ImageAsset = HasTemplateCover ? TemplateCover!.Replace('\\', '/') : string.Empty;
        }
        if (TemplateSelectedTitleText is not null)
        {
            TemplateSelectedTitleText.Visible = Creating;
            if (SelectedTemplate is not null)
            {
                var TagsSuffix = SelectedTemplate.Tags.Count > 0
                    ? "  ·  " + string.Join(" · ", SelectedTemplate.Tags)
                    : string.Empty;
                TemplateSelectedTitleText.Text = $"{SelectedTemplate.DisplayName}{TagsSuffix}";
            }
            else
            {
                TemplateSelectedTitleText.Text = "空白项目";
            }
        }
        if (TemplateSelectedDescText is not null)
        {
            TemplateSelectedDescText.Visible = Creating;
            TemplateSelectedDescText.Text = SelectedTemplate is not null
                ? SelectedTemplate.Description
                : "创建一个干净的空白项目，从零开始搭建游戏。";
        }

        if (NameLabelText is not null)
        {
            NameLabelText.Visible = Creating;
        }
        if (NameInput is not null)
        {
            NameInput.Visible = Creating;
        }
        if (ParentLabelText is not null)
        {
            ParentLabelText.Visible = Creating;
        }
        if (ParentInput is not null)
        {
            ParentInput.Visible = Creating;
        }
        var ShowStarterContent = Creating && State.HasStarterContentPack;
        if (StarterContentRow is not null)
        {
            StarterContentRow.Visible = ShowStarterContent;
        }
        if (StarterContentCheckBox is not null)
        {
            StarterContentCheckBox.Visible = ShowStarterContent;
            StarterContentCheckBox.Enabled = !Busy && State.HasStarterContentPack;
            if (StarterContentCheckBox.Checked != State.CurrentIncludeStarterContent)
            {
                SuppressInputEvents = true;
                try
                {
                    StarterContentCheckBox.Checked = State.CurrentIncludeStarterContent;
                }
                finally
                {
                    SuppressInputEvents = false;
                }
            }
            StarterContentCheckBox.LocalStyle = StarterContentCheckBox.LocalStyle with
            {
                TextColor = !Busy && State.HasStarterContentPack
                    ? new UiColor(214, 222, 235, 255)
                    : new UiColor(104, 119, 139, 255),
            };
        }
        if (StarterContentHintText is not null)
        {
            StarterContentHintText.Visible = ShowStarterContent && !CurrentNarrow;
            StarterContentHintText.Text = FormatStarterContentHint(State.CurrentStarterContentPack);
        }
        if (CreateActionsRow is not null)
        {
            CreateActionsRow.Visible = Creating;
        }
        if (PickParentButton is not null)
        {
            PickParentButton.Visible = Creating;
        }
        if (CreateButton is not null)
        {
            CreateButton.Visible = Creating;
        }
        if (CreateBackButton is not null)
        {
            CreateBackButton.Visible = Creating;
        }

        if (ModeOrSelectionChanged && DetailsScroll is not null)
        {
            DetailsScroll.ScrollY = 0.0f;
        }

        if (StatusText is not null)
        {
            StatusText.Text = State.CurrentStatus;
        }

        var HasDiagnostic = !string.IsNullOrEmpty(State.CurrentDiagnostic);
        if (DiagnosticBox is not null)
        {
            DiagnosticBox.Visible = HasDiagnostic;
        }
        if (DiagnosticText is not null)
        {
            DiagnosticText.Visible = HasDiagnostic;
            DiagnosticText.Text = State.CurrentDiagnostic;
        }
    }

    protected override void OnMount()
    {
        if (NewButton is not null)
        {
            NewButton.ActionName = "browser.show-create";
            NewButton.Clicked += () => InvokeAction("browser.show-create");
        }
        if (BrowseButton is not null)
        {
            BrowseButton.ActionName = "browser.pick-project";
            BrowseButton.Clicked += () => InvokeAction("browser.pick-project");
        }
        if (LoadPathButton is not null)
        {
            LoadPathButton.ActionName = "browser.load-path";
            LoadPathButton.Clicked += () => InvokeAction("browser.load-path");
        }
        if (OpenButton is not null)
        {
            OpenButton.ActionName = "browser.open";
            OpenButton.Clicked += () => InvokeAction("browser.open");
        }
        if (TemplateFilterAllButton is not null)
        {
            TemplateFilterAllButton.ActionName = "browser.template.filter:all";
            TemplateFilterAllButton.Clicked += () => InvokeAction("browser.template.filter:all");
        }
        if (TemplateFilterTemplateButton is not null)
        {
            TemplateFilterTemplateButton.ActionName = "browser.template.filter:template";
            TemplateFilterTemplateButton.Clicked += () => InvokeAction("browser.template.filter:template");
        }
        if (TemplateFilterSampleButton is not null)
        {
            TemplateFilterSampleButton.ActionName = "browser.template.filter:sample";
            TemplateFilterSampleButton.Clicked += () => InvokeAction("browser.template.filter:sample");
        }
        if (PickParentButton is not null)
        {
            PickParentButton.ActionName = "browser.pick-parent";
            PickParentButton.Clicked += () => InvokeAction("browser.pick-parent");
        }
        if (CreateButton is not null)
        {
            CreateButton.ActionName = "browser.create";
            CreateButton.Clicked += () => InvokeAction("browser.create");
        }
        if (CreateBackButton is not null)
        {
            CreateBackButton.ActionName = "browser.back";
            CreateBackButton.Clicked += () => InvokeAction("browser.back");
        }
        if (StarterContentCheckBox is not null)
        {
            StarterContentCheckBox.ActionName = "browser.set-starter-content:";
            StarterContentCheckBox.CheckedChanged += Checked =>
            {
                if (!SuppressInputEvents)
                {
                    InvokeAction("browser.set-starter-content:" + (Checked ? "true" : "false"));
                }
            };
        }

        if (PathInput is not null)
        {
            PathInput.TextChanged += Text => HandleInputChange("browser.input.manifest:", Text);
            PathInput.TextCommitted += Text => HandleInputChange("browser.input.manifest:", Text);
        }
        if (NameInput is not null)
        {
            NameInput.TextChanged += Text => HandleInputChange("browser.input.name:", Text);
            NameInput.TextCommitted += Text => HandleInputChange("browser.input.name:", Text);
        }
        if (ParentInput is not null)
        {
            ParentInput.TextChanged += Text => HandleInputChange("browser.input.parent:", Text);
            ParentInput.TextCommitted += Text => HandleInputChange("browser.input.parent:", Text);
        }
    }

    private void InvokeAction(string Action)
    {
        var State = Application;
        if (State is null)
        {
            return;
        }
        State.Handle(Action);
        SyncFromState(false);
        AfterMutation?.Invoke();
    }

    private void HandleInputChange(string Prefix, string Text)
    {
        if (SuppressInputEvents)
        {
            return;
        }
        var State = Application;
        if (State is null)
        {
            return;
        }
        State.Handle(Prefix + Text);
        LastSyncedRevision = State.Revision;
    }

    private void SyncInputText(TextInputWidget? Input, string TargetValue, bool Enabled)
    {
        if (Input is null)
        {
            return;
        }
        Input.Enabled = Enabled;
        if (!string.Equals(Input.DraftText, TargetValue, StringComparison.Ordinal))
        {
            SuppressInputEvents = true;
            try
            {
                Input.SetText(TargetValue);
            }
            finally
            {
                SuppressInputEvents = false;
            }
        }
    }

    private void RebuildProjectsList(BrowserUiApplication State)
    {
        if (ProjectsList is null)
        {
            return;
        }
        var Projects = State.ProjectPaths;
        var SelectedManifest = State.CurrentPreview?.ManifestPath ?? string.Empty;
        var Busy = State.IsBusy;
        var CompactRow = CurrentNarrow || CurrentCompactHeight;

        var SignatureBuilder = new StringBuilder(128);
        SignatureBuilder.Append(Busy ? '1' : '0')
            .Append('|')
            .Append(CompactRow ? '1' : '0')
            .Append('|')
            .Append(SelectedManifest);
        for (var Index = 0; Index < Projects.Count; Index++)
        {
            SignatureBuilder.Append('|').Append(Projects[Index]);
        }
        var Signature = SignatureBuilder.ToString();
        if (string.Equals(LastProjectsSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastProjectsSignature = Signature;

        ProjectsList.ClearChildren();
        if (ProjectsEmptyText is not null)
        {
            ProjectsEmptyText.Visible = Projects.Count == 0;
            if (Projects.Count == 0)
            {
                ProjectsList.AddChild(ProjectsEmptyText);
            }
        }

        for (var Index = 0; Index < Projects.Count; Index++)
        {
            var RowIndex = Index;
            var Item = State.InspectProject(Projects[Index]);
            var Selected = string.Equals(Item.ManifestPath, SelectedManifest, StringComparison.OrdinalIgnoreCase);
            var RowId = "browser-project-" + RowIndex;
            var RowButton = new ButtonWidget
            {
                Id = RowId,
                SemanticId = RowId,
                ActionName = "browser.select:" + RowIndex,
                Enabled = !Busy,
                IsSelected = Selected,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(CompactRow ? 40.0f : 48.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Selected
                        ? new UiColor(49, 77, 106, 255)
                        : new UiColor(35, 41, 51, 255),
                    BorderColor = Selected
                        ? new UiColor(97, 156, 224, 255)
                        : new UiColor(48, 55, 67, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = new UiThickness(10.0f, CompactRow ? 4.0f : 6.0f, 10.0f, CompactRow ? 4.0f : 6.0f),
                },
            };

            var RowContent = new HorizontalStackWidget
            {
                HitTestVisible = false,
                Gap = 8.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };

            var Icon = new ImageWidget
            {
                HitTestVisible = false,
                ImageAsset = FolderIconUri,
                PreserveAspect = true,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(16.0f),
                    Height = UiAxisSize.Fixed(16.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };

            var Labels = new VerticalStackWidget
            {
                HitTestVisible = false,
                Gap = CompactRow ? 1.0f : 3.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };

            var NameText = new TextWidget
            {
                HitTestVisible = false,
                Text = Item.Name,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = CompactRow ? 12.0f : 12.5f,
                    TextColor = Selected
                        ? new UiColor(242, 247, 255, 255)
                        : new UiColor(225, 232, 242, 255),
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextAlignment = UiTextAlignment.Left,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            };

            var VersionText = new TextWidget
            {
                HitTestVisible = false,
                Text = string.IsNullOrWhiteSpace(Item.EngineVersion) ? "未知版本" : Item.EngineVersion,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(14.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 10.5f,
                    TextColor = Selected
                        ? new UiColor(196, 220, 244, 255)
                        : new UiColor(135, 152, 173, 255),
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextAlignment = UiTextAlignment.Left,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            };

            Labels.AddChild(NameText);
            Labels.AddChild(VersionText);
            RowContent.AddChild(Icon);
            RowContent.AddChild(Labels);
            RowButton.AddChild(RowContent);
            RowButton.Clicked += () => InvokeAction("browser.select:" + RowIndex);
            ProjectsList.AddChild(RowButton);
        }
    }

    private void RebuildTemplateGallery(BrowserUiApplication State)
    {
        if (TemplateGallery is null)
        {
            return;
        }
        var Templates = State.FilteredTemplates;
        var SelectedId = State.CurrentSelectedTemplateId;
        var Filter = State.CurrentTemplateCategoryFilter;
        var Busy = State.IsBusy;
        var Creating = State.IsCreating;
        var CompactCard = CurrentNarrow || CurrentCompactHeight;

        var SignatureBuilder = new StringBuilder(128);
        SignatureBuilder.Append(Busy ? '1' : '0')
            .Append('|')
            .Append(Creating ? '1' : '0')
            .Append('|')
            .Append(CurrentNarrow ? '1' : '0')
            .Append('|')
            .Append(CompactCard ? '1' : '0')
            .Append('|')
            .Append(Filter)
            .Append('|')
            .Append(SelectedId);
        for (var Index = 0; Index < Templates.Count; Index++)
        {
            SignatureBuilder.Append('|')
                .Append(Templates[Index].Id)
                .Append(':')
                .Append(Templates[Index].CoverImagePath ?? string.Empty);
        }
        var Signature = SignatureBuilder.ToString();
        if (string.Equals(LastTemplatesSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastTemplatesSignature = Signature;

        TemplateGallery.ClearChildren();
        if (Templates.Count == 0)
        {
            var EmptyNotice = new TextWidget
            {
                Visible = Creating,
                Text = "当前分类暂无可用模板或示例。",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = new UiColor(135, 152, 173, 255),
                    TextOverflow = UiTextOverflow.Wrap,
                },
            };
            TemplateGallery.AddChild(EmptyNotice);
            return;
        }

        var CardWidth = CurrentNarrow ? 152.0f : 162.0f;
        var CardHeight = CompactCard ? 62.0f : 122.0f;
        for (var Index = 0; Index < Templates.Count; Index++)
        {
            var Template = Templates[Index];
            var TemplateId = Template.Id;
            var Selected = string.Equals(TemplateId, SelectedId, StringComparison.OrdinalIgnoreCase);
            var CardId = "browser-template-card-" + TemplateId;
            var IsBlank = Template.Kind == ProjectTemplateKind.BlankTemplate;
            var CoverTexture = CompactCard ? null : State.GetTemplateCoverTexture(Template);

            var CardButton = new ButtonWidget
            {
                Id = CardId,
                SemanticId = CardId,
                ActionName = "browser.template.select:" + TemplateId,
                Visible = Creating,
                Enabled = !Busy,
                IsSelected = Selected,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(CardWidth),
                    Height = UiAxisSize.Fixed(CardHeight),
                    ClipContent = true,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Selected
                        ? new UiColor(39, 64, 88, 255)
                        : new UiColor(32, 38, 48, 255),
                    BorderColor = Selected
                        ? new UiColor(92, 163, 242, 255)
                        : new UiColor(52, 61, 76, 255),
                    BorderThickness = Selected ? 1.5f : 1.0f,
                    CornerRadius = 5.0f,
                    Padding = CompactCard ? UiThickness.All(7.0f) : UiThickness.All(5.0f),
                },
            };

            var CardContent = new VerticalStackWidget
            {
                HitTestVisible = false,
                Gap = CompactCard ? 4.0f : 3.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };

            var BadgePanel = new PanelWidget
            {
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(16.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = IsBlank
                        ? new UiColor(42, 94, 82, 255)
                        : new UiColor(42, 71, 110, 255),
                    BorderThickness = 0.0f,
                    CornerRadius = 3.0f,
                    Padding = new UiThickness(5.0f, 1.0f, 5.0f, 1.0f),
                },
            };

            var BadgeLabel = new TextWidget
            {
                HitTestVisible = false,
                Text = IsBlank ? "空白" : "示例",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 9.0f,
                    TextColor = new UiColor(232, 242, 252, 255),
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            };
            BadgePanel.AddChild(BadgeLabel);

            if (!CompactCard)
            {
                var ThumbnailPanel = new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(68.0f),
                        ClipContent = true,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = new UiColor(15, 19, 24, 255),
                        BorderColor = new UiColor(42, 49, 62, 255),
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Zero,
                    },
                };

                if (!string.IsNullOrWhiteSpace(CoverTexture))
                {
                    var CoverImage = new ImageWidget
                    {
                        Id = "browser-template-card-cover-" + TemplateId,
                        SemanticId = "browser-template-card-cover-" + TemplateId,
                        HitTestVisible = false,
                        ImageAsset = CoverTexture.Replace('\\', '/'),
                        PreserveAspect = true,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    ThumbnailPanel.AddChild(CoverImage);
                }
                else
                {
                    var FallbackLabel = new TextWidget
                    {
                        HitTestVisible = false,
                        Text = IsBlank ? "空白项目" : "示例项目",
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fill(),
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            FontSize = 10.5f,
                            TextColor = new UiColor(127, 147, 173, 255),
                            TextAlignment = UiTextAlignment.Center,
                            VerticalAlignment = UiVerticalAlignment.Center,
                        },
                    };
                    ThumbnailPanel.AddChild(FallbackLabel);
                }

                var HeaderRow = new HorizontalStackWidget
                {
                    HitTestVisible = false,
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                };

                var TitleLabel = new TextWidget
                {
                    HitTestVisible = false,
                    Text = Template.DisplayName,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 11.5f,
                        TextColor = new UiColor(237, 241, 247, 255),
                        TextAlignment = UiTextAlignment.Left,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                };

                var DescriptionLabel = new TextWidget
                {
                    HitTestVisible = false,
                    Text = BuildCardSummary(Template.Description, 14),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 10.0f,
                        TextColor = new UiColor(152, 170, 192, 255),
                        TextAlignment = UiTextAlignment.Left,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                };

                HeaderRow.AddChild(BadgePanel);
                HeaderRow.AddChild(TitleLabel);
                CardContent.AddChild(ThumbnailPanel);
                CardContent.AddChild(HeaderRow);
                CardContent.AddChild(DescriptionLabel);
            }
            else
            {
                var BadgeRow = new HorizontalStackWidget
                {
                    HitTestVisible = false,
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(16.0f),
                    },
                };

                var TitleLabel = new TextWidget
                {
                    HitTestVisible = false,
                    Text = Template.DisplayName,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 12.0f,
                        TextColor = new UiColor(237, 241, 247, 255),
                        TextAlignment = UiTextAlignment.Left,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                };

                BadgeRow.AddChild(BadgePanel);
                CardContent.AddChild(BadgeRow);
                CardContent.AddChild(TitleLabel);
            }

            CardButton.AddChild(CardContent);
            CardButton.Clicked += () => InvokeAction("browser.template.select:" + TemplateId);
            TemplateGallery.AddChild(CardButton);
        }
    }

    private static string FormatStarterContentHint(ContentPackDescriptor? Pack)
    {
        if (Pack is null)
        {
            return string.Empty;
        }
        return "自带常用材质、预制体、界面样式、音效与演示场景";
    }

    private static string BuildCardSummary(string Description, int MaxVisualUnits)
    {
        if (string.IsNullOrWhiteSpace(Description))
        {
            return string.Empty;
        }
        var Trimmed = Description.Trim();
        var Units = 0.0f;
        var LastSafeLength = 0;
        for (var Index = 0; Index < Trimmed.Length; Index++)
        {
            var Character = Trimmed[Index];
            Units += Character > 127 ? 1.0f : 0.55f;
            if (Units > MaxVisualUnits)
            {
                var Cut = Trimmed[..LastSafeLength].TrimEnd(' ', '，', '、', ',', '.', '。');
                return Cut + "…";
            }
            LastSafeLength = Index + 1;
        }
        return Trimmed;
    }

    private static void ApplyFilterPillState(ButtonWidget? Button, bool Selected, bool Enabled)
    {
        if (Button is null)
        {
            return;
        }
        Button.Enabled = Enabled;
        Button.IsSelected = Selected;
        if (!Enabled)
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(36, 42, 51, 255),
                BorderColor = new UiColor(53, 61, 73, 255),
                TextColor = new UiColor(104, 119, 139, 255),
            };
            return;
        }
        if (Selected)
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(39, 64, 88, 255),
                BorderColor = new UiColor(92, 163, 242, 255),
                TextColor = new UiColor(237, 241, 247, 255),
            };
        }
        else
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(35, 41, 52, 255),
                BorderColor = new UiColor(54, 62, 77, 255),
                TextColor = new UiColor(174, 186, 204, 255),
            };
        }
    }

    private static void ApplyButtonState(ButtonWidget? Button, bool Primary, bool Enabled)
    {
        if (Button is null)
        {
            return;
        }
        Button.Enabled = Enabled;
        if (!Enabled)
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(36, 42, 51, 255),
                BorderColor = new UiColor(53, 61, 73, 255),
                TextColor = new UiColor(104, 119, 139, 255),
            };
            return;
        }
        if (Primary)
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(40, 83, 72, 255),
                BorderColor = new UiColor(71, 155, 133, 255),
                TextColor = new UiColor(237, 241, 247, 255),
            };
        }
        else
        {
            Button.LocalStyle = Button.LocalStyle with
            {
                BackgroundColor = new UiColor(48, 53, 62, 255),
                BorderColor = new UiColor(66, 73, 84, 255),
                TextColor = new UiColor(212, 218, 228, 255),
            };
        }
    }
}
