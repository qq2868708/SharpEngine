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

    [UiBindWidget("browser-create-title")]
    private TextWidget? CreateTitleText;

    [UiBindWidget("browser-name-label")]
    private TextWidget? NameLabelText;

    [UiBindWidget("browser-name-input")]
    private TextInputWidget? NameInput;

    [UiBindWidget("browser-parent-label")]
    private TextWidget? ParentLabelText;

    [UiBindWidget("browser-parent-input")]
    private TextInputWidget? ParentInput;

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
        if (NewButton is not null)
        {
            NewButton.Slot = NewButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 80.0f : 92.0f),
                Height = UiAxisSize.Fixed(ButtonHeight),
            };
        }

        if (BrowseButton is not null)
        {
            BrowseButton.Slot = BrowseButton.Slot with
            {
                Width = UiAxisSize.Fixed(Narrow ? 84.0f : 96.0f),
                Height = UiAxisSize.Fixed(ButtonHeight),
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
            CreateView.Gap = Narrow || CompactHeight ? 6.0f : 10.0f;
        }

        if (CreateTitleText is not null)
        {
            CreateTitleText.LocalStyle = CreateTitleText.LocalStyle with
            {
                FontSize = Narrow || CompactHeight ? 17.0f : 20.0f,
            };
        }

        if (StatusText is not null)
        {
            StatusText.Slot = StatusText.Slot with
            {
                Height = UiAxisSize.Fixed(Narrow || CompactHeight ? 20.0f : 24.0f),
            };
        }

        LastProjectsSignature = string.Empty;
        if (Application is not null)
        {
            RebuildProjectsList(Application);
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

        SyncInputText(PathInput, State.CurrentManifestInput, !Busy);
        SyncInputText(NameInput, State.CurrentProjectName, !Busy);
        SyncInputText(ParentInput, State.CurrentParentDirectory, !Busy);

        RebuildProjectsList(State);

        if (PreviewView is not null)
        {
            PreviewView.Visible = !Creating;
        }
        if (CreateView is not null)
        {
            CreateView.Visible = Creating;
        }

        var ShowPreview = !Creating;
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
            PreviewMetaText.Text = HasPreview
                ? $"引擎版本：{Preview!.EngineVersion}\n引擎关联：{Preview.EngineAssociation}\n{Preview.ManifestPath}\n{Preview.Diagnostic}"
                : string.Empty;
        }
        if (PreviewActionsRow is not null)
        {
            PreviewActionsRow.Visible = HasPreview;
        }
        if (OpenButton is not null)
        {
            OpenButton.Visible = HasPreview;
        }

        if (CreateTitleText is not null)
        {
            CreateTitleText.Visible = Creating;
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
