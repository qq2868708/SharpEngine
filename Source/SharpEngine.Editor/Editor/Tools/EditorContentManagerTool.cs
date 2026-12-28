using System.IO;
using System.Text;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

[UiController("editor.ui.content-manager", "Editor Content Manager")]
public sealed partial class EditorContentManagerController : UiControllerBase
{
    private sealed class ContentPaneActivateBehavior : UiBehaviorBase
    {
        private readonly EditorContentManagerController Controller;

        public ContentPaneActivateBehavior(EditorContentManagerController Controller)
        {
            this.Controller = Controller;
        }

        protected override void OnPointerDown(float X, float Y, uint Button)
        {
            if (Button == 1)
            {
                Controller.EnsurePaneActivated();
            }
        }
    }

    private sealed class ContentPrefabDragBehavior : UiBehaviorBase
    {
        private readonly string AssetId;
        private readonly string DisplayName;

        public ContentPrefabDragBehavior(string AssetId, string DisplayName)
        {
            this.AssetId = AssetId;
            this.DisplayName = DisplayName;
        }

        protected override UiDragPayload? TryBeginDrag(float X, float Y)
        {
            if (string.IsNullOrWhiteSpace(AssetId))
            {
                return null;
            }
            return new UiDragPayload(
                EditorSceneHierarchyController.PrefabDragKind,
                AssetId,
                DisplayName,
                Owner,
                new UiColor(97, 156, 224, 255));
        }

        protected override void OnDragCompleted(UiDragPayload Payload, bool Accepted)
        {
        }
    }

    private sealed record RenderedItemSlot(
        AssetSource Source,
        string RelativePath,
        bool Missing,
        bool IsTile,
        ButtonWidget Button);

    private static readonly UiInteractiveStyle TileItemInteractiveStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 36, 44, 255)),
            BorderColor = new UiColor(45, 52, 63, 255),
            TextColor = new UiColor(216, 224, 236, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(53, 62, 76, 255)),
            BorderColor = new UiColor(84, 114, 146, 255),
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(44, 68, 96, 255)),
            BorderColor = new UiColor(97, 156, 224, 255),
            TextColor = new UiColor(246, 251, 255, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        Padding = new UiThickness(4.0f, 4.0f, 4.0f, 4.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle ListItemInteractiveStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(UiColor.Transparent),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(214, 222, 234, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(53, 62, 76, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(44, 68, 96, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(246, 251, 255, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 2.0f,
        Padding = new UiThickness(4.0f, 2.0f, 4.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    [UiBindWidget("cm-root")]
    private PanelWidget? RootPanel;

    [UiBindWidget("cm-add")]
    private ButtonWidget? AddButton;

    [UiBindWidget("cm-search")]
    private TextInputWidget? SearchInput;

    [UiBindWidget("cm-clear")]
    private ButtonWidget? ClearButton;

    [UiBindWidget("cm-view-tile")]
    private ButtonWidget? ViewTileButton;

    [UiBindWidget("cm-view-list")]
    private ButtonWidget? ViewListButton;

    [UiBindWidget("cm-up")]
    private ButtonWidget? UpButton;

    [UiBindWidget("cm-breadcrumb-icon")]
    private ImageWidget? BreadcrumbIcon;

    [UiBindWidget("cm-breadcrumb")]
    private TextWidget? BreadcrumbText;

    [UiBindWidget("cm-source-all")]
    private ButtonWidget? SourceAllButton;

    [UiBindWidget("cm-source-project")]
    private ButtonWidget? SourceProjectButton;

    [UiBindWidget("cm-source-engine")]
    private ButtonWidget? SourceEngineButton;

    [UiBindWidget("cm-type-all")]
    private ButtonWidget? TypeAllButton;

    [UiBindWidget("cm-type-mesh")]
    private ButtonWidget? TypeMeshButton;

    [UiBindWidget("cm-type-material")]
    private ButtonWidget? TypeMaterialButton;

    [UiBindWidget("cm-type-world")]
    private ButtonWidget? TypeWorldButton;

    [UiBindWidget("cm-summary")]
    private TextWidget? SummaryText;

    [UiBindWidget("cm-results")]
    private ScrollViewWidget? ResultsScroll;

    [UiBindWidget("cm-results-content")]
    private VerticalStackWidget? ResultsContent;

    [UiBindWidget("cm-path")]
    private TextWidget? PathText;

    private EditorRuntime? Runtime;
    private string PaneIdValue = EditorPaneIds.Content;
    private readonly List<RenderedItemSlot> RenderedItems = new();
    private VerticalStackWidget? ProjectSectionContainer;
    private VerticalStackWidget? EngineSectionContainer;
    private string LastObservedSearch = string.Empty;
    private string LastStructureSignature = string.Empty;
    private string LastNavigationSignature = string.Empty;
    private AssetSource? LastSelectedSource;
    private string? LastSelectedPath;
    private int LastSyncedVersion = -1;
    private bool ForceDirty = true;

    internal string PaneId
    {
        get
        {
            return PaneIdValue;
        }
    }

    internal int VisibleItemCount
    {
        get
        {
            return RenderedItems.Count;
        }
    }

    internal void Attach(EditorRuntime Editor, string PaneId)
    {
        Runtime = Editor;
        PaneIdValue = PaneId;
        ApplyPaneScopedIdentifiers();
        ForceDirty = true;
        SyncIfNeeded(true);
    }

    internal void MarkDirty()
    {
        ForceDirty = true;
    }

    protected override void OnMount()
    {
        if (RootPanel is not null)
        {
            RootPanel.AddBehavior(new ContentPaneActivateBehavior(this));
        }
        if (AddButton is not null)
        {
            AddButton.Tooltip = "Add content";
            AddButton.Clicked += OnAddButtonClicked;
        }
        if (SearchInput is not null)
        {
            SearchInput.KeepFocusOnSubmit = true;
            SearchInput.TextChanged += OnSearchChanged;
            SearchInput.Submitted += OnSearchChanged;
        }
        if (ClearButton is not null)
        {
            ClearButton.Tooltip = "Reset to Content root";
            ClearButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.clear:{PaneIdValue}");
        }
        if (ViewTileButton is not null)
        {
            ViewTileButton.Tooltip = "Tile view";
            ViewTileButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.view:{PaneIdValue}:tile");
        }
        if (ViewListButton is not null)
        {
            ViewListButton.Tooltip = "List view";
            ViewListButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.view:{PaneIdValue}:list");
        }
        if (UpButton is not null)
        {
            UpButton.Tooltip = "Parent folder";
            UpButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.up:{PaneIdValue}");
        }
        if (BreadcrumbIcon is not null)
        {
            BreadcrumbIcon.HitTestVisible = false;
        }
        if (BreadcrumbText is not null)
        {
            BreadcrumbText.HitTestVisible = false;
        }
        if (SourceAllButton is not null)
        {
            SourceAllButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.source:{PaneIdValue}:all");
        }
        if (SourceProjectButton is not null)
        {
            SourceProjectButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.source:{PaneIdValue}:project");
        }
        if (SourceEngineButton is not null)
        {
            SourceEngineButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.source:{PaneIdValue}:engine");
        }
        if (TypeAllButton is not null)
        {
            TypeAllButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.type:{PaneIdValue}:All");
        }
        if (TypeMeshButton is not null)
        {
            TypeMeshButton.Tooltip = "Meshes";
            TypeMeshButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.type:{PaneIdValue}:Mesh");
        }
        if (TypeMaterialButton is not null)
        {
            TypeMaterialButton.Tooltip = "Materials";
            TypeMaterialButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.type:{PaneIdValue}:Material");
        }
        if (TypeWorldButton is not null)
        {
            TypeWorldButton.Tooltip = "Worlds";
            TypeWorldButton.Clicked += () => Runtime?.InvokeUiAction($"editor.content.type:{PaneIdValue}:World");
        }
        if (SummaryText is not null)
        {
            SummaryText.HitTestVisible = false;
        }
        if (PathText is not null)
        {
            PathText.HitTestVisible = false;
        }
        if (ResultsScroll is not null)
        {
            ResultsScroll.RightClicked += OnBackgroundRightClicked;
        }
        ApplyPaneScopedIdentifiers();
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (Runtime is null || ResultsContent is null)
        {
            return;
        }
        var CurrentVersion = Runtime.ContentRefreshVersion;
        if (!Force && !ForceDirty && CurrentVersion == LastSyncedVersion)
        {
            return;
        }
        LastSyncedVersion = CurrentVersion;
        ForceDirty = false;

        var Coordinator = Runtime.ContentManagers;
        if (Coordinator is null)
        {
            return;
        }
        var Manager = Coordinator.Get(PaneIdValue);
        var VisibleEntries = Manager.VisibleEntries;

        if (SearchInput is not null && !string.Equals(Manager.SearchText, LastObservedSearch, StringComparison.Ordinal))
        {
            LastObservedSearch = Manager.SearchText;
            SearchInput.SetText(Manager.SearchText);
        }

        var SourceLabel = Manager.SourceFilter == ContentSourceFilter.All
            ? "All"
            : Manager.SourceFilter.ToString();
        if (SummaryText is not null)
        {
            var SummaryValue = $"{VisibleEntries.Count} items · {SourceLabel} · {Manager.TypeFilter ?? "All types"}";
            if (!string.Equals(SummaryText.Text, SummaryValue, StringComparison.Ordinal))
            {
                SummaryText.Text = SummaryValue;
            }
        }
        if (BreadcrumbText is not null && !string.Equals(BreadcrumbText.Text, Manager.CurrentFolderDisplay, StringComparison.Ordinal))
        {
            BreadcrumbText.Text = Manager.CurrentFolderDisplay;
        }
        if (PathText is not null)
        {
            var PathValue = $"Content: {Manager.ContentRoot}{(Manager.CurrentFolder.Length == 0 ? string.Empty : Path.DirectorySeparatorChar + Manager.CurrentFolder.Replace('/', Path.DirectorySeparatorChar))}";
            if (!string.Equals(PathText.Text, PathValue, StringComparison.Ordinal))
            {
                PathText.Text = PathValue;
            }
        }
        if (UpButton is not null)
        {
            UpButton.Visible = Manager.CurrentFolder.Length > 0;
        }

        UpdateFilterButtonAppearances(Manager);

        var NavSignature = $"{Manager.SourceFilter}|{Manager.CurrentFolder}|{Manager.SearchText}|{Manager.TypeFilter}|{Manager.ViewMode}";
        var StructureSignature = BuildStructureSignature(NavSignature, VisibleEntries, Runtime);

        if (string.Equals(StructureSignature, LastStructureSignature, StringComparison.Ordinal))
        {
            if (LastSelectedSource != Manager.SelectedSource ||
                !string.Equals(LastSelectedPath, Manager.SelectedPath, StringComparison.OrdinalIgnoreCase))
            {
                UpdateSelectionInPlace(Manager.SelectedSource, Manager.SelectedPath);
            }
            return;
        }

        if (!string.Equals(NavSignature, LastNavigationSignature, StringComparison.Ordinal))
        {
            LastNavigationSignature = NavSignature;
            if (ResultsScroll is not null)
            {
                ResultsScroll.ScrollY = 0.0f;
            }
        }

        LastStructureSignature = StructureSignature;
        LastSelectedSource = Manager.SelectedSource;
        LastSelectedPath = Manager.SelectedPath;
        RebuildResults(Manager, VisibleEntries);
    }

    private void ApplyPaneScopedIdentifiers()
    {
        if (RootPanel is not null)
        {
            RootPanel.Id = PaneIdValue + "-canvas-root";
        }
        if (AddButton is not null)
        {
            AddButton.Id = PaneIdValue + "-add";
        }
        if (SearchInput is not null)
        {
            SearchInput.Id = PaneIdValue + "-search";
        }
        if (ClearButton is not null)
        {
            ClearButton.Id = PaneIdValue + "-clear";
            ClearButton.ActionName = $"editor.content.clear:{PaneIdValue}";
        }
        if (ViewTileButton is not null)
        {
            ViewTileButton.Id = PaneIdValue + "-view-tile";
            ViewTileButton.ActionName = $"editor.content.view:{PaneIdValue}:tile";
        }
        if (ViewListButton is not null)
        {
            ViewListButton.Id = PaneIdValue + "-view-list";
            ViewListButton.ActionName = $"editor.content.view:{PaneIdValue}:list";
        }
        if (UpButton is not null)
        {
            UpButton.Id = PaneIdValue + "-up";
            UpButton.ActionName = $"editor.content.up:{PaneIdValue}";
        }
        if (BreadcrumbText is not null)
        {
            BreadcrumbText.Id = PaneIdValue + "-breadcrumb";
        }
        if (SourceAllButton is not null)
        {
            SourceAllButton.Id = PaneIdValue + "-source-all";
            SourceAllButton.ActionName = $"editor.content.source:{PaneIdValue}:all";
        }
        if (SourceProjectButton is not null)
        {
            SourceProjectButton.Id = PaneIdValue + "-source-project";
            SourceProjectButton.ActionName = $"editor.content.source:{PaneIdValue}:project";
        }
        if (SourceEngineButton is not null)
        {
            SourceEngineButton.Id = PaneIdValue + "-source-engine";
            SourceEngineButton.ActionName = $"editor.content.source:{PaneIdValue}:engine";
        }
        if (TypeAllButton is not null)
        {
            TypeAllButton.Id = PaneIdValue + "-type-all";
            TypeAllButton.ActionName = $"editor.content.type:{PaneIdValue}:All";
        }
        if (TypeMeshButton is not null)
        {
            TypeMeshButton.Id = PaneIdValue + "-type-mesh";
            TypeMeshButton.ActionName = $"editor.content.type:{PaneIdValue}:Mesh";
        }
        if (TypeMaterialButton is not null)
        {
            TypeMaterialButton.Id = PaneIdValue + "-type-material";
            TypeMaterialButton.ActionName = $"editor.content.type:{PaneIdValue}:Material";
        }
        if (TypeWorldButton is not null)
        {
            TypeWorldButton.Id = PaneIdValue + "-type-world";
            TypeWorldButton.ActionName = $"editor.content.type:{PaneIdValue}:World";
        }
        if (SummaryText is not null)
        {
            SummaryText.Id = PaneIdValue + "-summary";
        }
        if (ResultsScroll is not null)
        {
            ResultsScroll.Id = PaneIdValue + "-results";
        }
        if (PathText is not null)
        {
            PathText.Id = PaneIdValue + "-path";
        }
    }

    private void UpdateFilterButtonAppearances(ContentManager Manager)
    {
        ApplySourceButtonStyle(SourceAllButton, Manager.SourceFilter == ContentSourceFilter.All);
        ApplySourceButtonStyle(SourceProjectButton, Manager.SourceFilter == ContentSourceFilter.Project);
        ApplySourceButtonStyle(SourceEngineButton, Manager.SourceFilter == ContentSourceFilter.Engine);

        ApplyTypeButtonStyle(TypeAllButton, Manager.TypeFilter is null, IsIconOnly: false);
        ApplyTypeButtonStyle(TypeMeshButton, string.Equals(Manager.TypeFilter, "Mesh", StringComparison.OrdinalIgnoreCase), IsIconOnly: true);
        ApplyTypeButtonStyle(TypeMaterialButton, string.Equals(Manager.TypeFilter, "Material", StringComparison.OrdinalIgnoreCase), IsIconOnly: true);
        ApplyTypeButtonStyle(TypeWorldButton, string.Equals(Manager.TypeFilter, "World", StringComparison.OrdinalIgnoreCase), IsIconOnly: true);

        ApplyViewButtonStyle(ViewTileButton, Manager.ViewMode == ContentViewMode.Tile);
        ApplyViewButtonStyle(ViewListButton, Manager.ViewMode == ContentViewMode.List);
    }

    private void UpdateSelectionInPlace(AssetSource? SelectedSource, string? SelectedPath)
    {
        LastSelectedSource = SelectedSource;
        LastSelectedPath = SelectedPath;
        for (var Index = 0; Index < RenderedItems.Count; Index++)
        {
            var Slot = RenderedItems[Index];
            var Selected = SelectedSource == Slot.Source &&
                string.Equals(SelectedPath, Slot.RelativePath, StringComparison.OrdinalIgnoreCase);
            if (Slot.Button.IsSelected != Selected)
            {
                Slot.Button.IsSelected = Selected;
                Slot.Button.LocalStyle = CreateItemLocalStyle(Selected, Slot.Missing, Slot.IsTile);
            }
        }
    }

    private void RebuildResults(ContentManager Manager, IReadOnlyList<ContentBrowserEntry> VisibleEntries)
    {
        if (ResultsContent is null)
        {
            return;
        }
        RenderedItems.Clear();
        ResultsContent.ClearChildren();
        ProjectSectionContainer = null;
        EngineSectionContainer = null;

        var ShowProject = Manager.SourceFilter != ContentSourceFilter.Engine;
        var ShowEngine = Manager.SourceFilter != ContentSourceFilter.Project;
        var ShowSectionHeaders = Manager.SourceFilter == ContentSourceFilter.All;
        var IsTile = Manager.ViewMode == ContentViewMode.Tile;
        var ItemIndex = 0;

        if (ShowProject)
        {
            ProjectSectionContainer = BuildSourceSection(
                Manager,
                AssetSource.Project,
                "PROJECT CONTENT",
                ShowSectionHeaders,
                IsTile,
                VisibleEntries,
                ref ItemIndex);
            ResultsContent.AddChild(ProjectSectionContainer);
        }

        if (ShowEngine)
        {
            EngineSectionContainer = BuildSourceSection(
                Manager,
                AssetSource.Engine,
                "ENGINE CONTENT",
                ShowSectionHeaders,
                IsTile,
                VisibleEntries,
                ref ItemIndex);
            ResultsContent.AddChild(EngineSectionContainer);
        }
    }

    private VerticalStackWidget BuildSourceSection(
        ContentManager Manager,
        AssetSource Source,
        string HeaderTitle,
        bool ShowHeader,
        bool IsTile,
        IReadOnlyList<ContentBrowserEntry> AllEntries,
        ref int ItemIndex)
    {
        var Section = new VerticalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (ShowHeader)
        {
            Section.AddChild(new TextWidget
            {
                Text = HeaderTitle,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(18.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 10.0f,
                    TextColor = new UiColor(132, 150, 174, 255),
                    TextAlignment = UiTextAlignment.Left,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    Padding = new UiThickness(2.0f, 2.0f, 2.0f, 2.0f),
                },
            });
        }

        UiWidget ItemsContainer;
        if (IsTile)
        {
            ItemsContainer = new WrapStackWidget
            {
                Gap = 6.0f,
                RowGap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
        }
        else
        {
            ItemsContainer = new VerticalStackWidget
            {
                Gap = 2.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
        }

        var AddedCount = 0;
        for (var Index = 0; Index < AllEntries.Count; Index++)
        {
            var Entry = AllEntries[Index];
            if (Entry.Source != Source)
            {
                continue;
            }
            var Button = BuildItemButton(Manager, Entry, IsTile, ItemIndex++);
            ItemsContainer.AddChild(Button);
            RenderedItems.Add(new RenderedItemSlot(Entry.Source, Entry.RelativePath, !Entry.Exists, IsTile, Button));
            AddedCount++;
        }

        if (AddedCount == 0)
        {
            Section.AddChild(new TextWidget
            {
                Text = "Folder is empty",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = new UiColor(103, 119, 139, 255),
                    TextAlignment = UiTextAlignment.Left,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    Padding = UiThickness.Symmetric(4.0f, 4.0f),
                },
            });
        }
        else
        {
            Section.AddChild(ItemsContainer);
        }

        return Section;
    }

    private ButtonWidget BuildItemButton(
        ContentManager Manager,
        ContentBrowserEntry Entry,
        bool IsTile,
        int ItemIndex)
    {
        var SourceName = Entry.Source.ToString().ToLowerInvariant();
        var Selected = Manager.SelectedSource == Entry.Source &&
            string.Equals(Manager.SelectedPath, Entry.RelativePath, StringComparison.OrdinalIgnoreCase);

        string SelectAction;
        string OpenAction;
        if (Entry.IsDirectory)
        {
            SelectAction = $"editor.content.select-folder:{PaneIdValue}:{SourceName}|{Entry.RelativePath}";
            OpenAction = $"editor.content.open:{PaneIdValue}:{SourceName}|{Entry.RelativePath}";
        }
        else if (Entry.AssetId is not null)
        {
            SelectAction = $"editor.content.select:{PaneIdValue}:{Entry.AssetId}";
            OpenAction = $"editor.content.open-asset:{PaneIdValue}:{Entry.AssetId}";
        }
        else
        {
            SelectAction = $"editor.content.select-file:{PaneIdValue}:{SourceName}|{Entry.RelativePath}";
            OpenAction = $"editor.content.open:{PaneIdValue}:{SourceName}|{Entry.RelativePath}";
        }

        var IconSource = EditorResourceUris.ItemIconSource(Entry.IsDirectory ? "Folder" : Entry.Type);
        var ThumbnailSource = Runtime?.TryGetOrQueueBrowserEntryThumbnail(Entry);
        var HasThumbnail = !string.IsNullOrWhiteSpace(ThumbnailSource);
        var KindText = Entry.IsDirectory ? "Folder" : Entry.Type;
        var NameColor = Entry.Exists
            ? new UiColor(220, 228, 238, 255)
            : new UiColor(201, 139, 139, 255);

        var Button = new ButtonWidget
        {
            Id = $"{PaneIdValue}-item-{ItemIndex}",
            ActionName = SelectAction,
            IsSelected = Selected,
            Text = string.Empty,
            Tooltip = $"{Entry.RelativePath} ({Entry.Type})",
            Style = IsTile ? TileItemInteractiveStyle : ListItemInteractiveStyle,
            LocalStyle = CreateItemLocalStyle(Selected, !Entry.Exists, IsTile),
            Slot = IsTile
                ? new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(112.0f),
                    Height = UiAxisSize.Fixed(116.0f),
                }
                : new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(30.0f),
                },
        };

        if (IsTile)
        {
            var Content = new VerticalStackWidget
            {
                Gap = 3.0f,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            var PreviewWell = new PanelWidget
            {
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(64.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(22, 26, 33, 255),
                    BorderColor = new UiColor(44, 52, 65, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = HasThumbnail
                        ? new UiThickness(2.0f, 2.0f, 2.0f, 2.0f)
                        : new UiThickness(4.0f, 4.0f, 4.0f, 4.0f),
                },
            };
            PreviewWell.AddChild(new ImageWidget
            {
                ImageAsset = HasThumbnail ? ThumbnailSource! : IconSource,
                PreserveAspect = true,
                HitTestVisible = false,
                Slot = HasThumbnail
                    ? new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                        HorizontalAlignment = UiAlignment.Center,
                        VerticalAlignment = UiAlignment.Center,
                    }
                    : new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(32.0f),
                        Height = UiAxisSize.Fixed(32.0f),
                        HorizontalAlignment = UiAlignment.Center,
                        VerticalAlignment = UiAlignment.Center,
                    },
            });
            Content.AddChild(PreviewWell);
            Content.AddChild(new TextWidget
            {
                Text = Entry.Name,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = NameColor,
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Content.AddChild(new TextWidget
            {
                Text = KindText,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(14.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 9.5f,
                    TextColor = new UiColor(115, 134, 158, 255),
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Button.AddChild(Content);
        }
        else
        {
            var Row = new HorizontalStackWidget
            {
                Gap = 8.0f,
                Padding = UiThickness.Symmetric(4.0f, 1.0f),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            if (HasThumbnail)
            {
                var ThumbFrame = new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(22.0f),
                        Height = UiAxisSize.Fixed(22.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = new UiColor(22, 26, 33, 255),
                        BorderColor = new UiColor(46, 54, 68, 255),
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = new UiThickness(1.0f, 1.0f, 1.0f, 1.0f),
                    },
                };
                ThumbFrame.AddChild(new ImageWidget
                {
                    ImageAsset = ThumbnailSource!,
                    PreserveAspect = true,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                });
                Row.AddChild(ThumbFrame);
            }
            else
            {
                Row.AddChild(new ImageWidget
                {
                    ImageAsset = IconSource,
                    PreserveAspect = true,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(16.0f),
                        Height = UiAxisSize.Fixed(16.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                });
            }
            Row.AddChild(new TextWidget
            {
                Text = Entry.Name,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = NameColor,
                    TextAlignment = UiTextAlignment.Left,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Row.AddChild(new TextWidget
            {
                Text = KindText,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 10.0f,
                    TextColor = new UiColor(111, 130, 154, 255),
                    TextAlignment = UiTextAlignment.Right,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            if (Entry.ReadOnly)
            {
                Row.AddChild(new ImageWidget
                {
                    ImageAsset = EditorResourceUris.IconSource("lock"),
                    PreserveAspect = true,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(12.0f),
                        Height = UiAxisSize.Fixed(12.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                });
            }
            Button.AddChild(Row);
        }

        var TargetKind = Entry.IsDirectory ? "folder" : "asset";
        var ContextTarget = Entry.AssetId ?? Entry.RelativePath;
        Button.Clicked += () =>
        {
            Runtime?.InvokeUiAction(SelectAction);
        };
        Button.DoubleClicked += () =>
        {
            Runtime?.InvokeUiAction(OpenAction);
        };
        Button.RightClicked += (LocalX, LocalY) =>
        {
            OpenContextMenu(TargetKind, SourceName, ContextTarget, LocalX, LocalY, AddOnly: false);
        };

        if (string.Equals(Entry.Type, "Prefab", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(Entry.AssetId))
        {
            Button.AddBehavior(new ContentPrefabDragBehavior(Entry.AssetId, Entry.Name));
        }

        return Button;
    }

    private void OnSearchChanged(string Value)
    {
        var Trimmed = Value?.Trim() ?? string.Empty;
        LastObservedSearch = Trimmed;
        Runtime?.SetContentSearchFromRetained(PaneIdValue, Trimmed);
    }

    private void OnAddButtonClicked()
    {
        if (AddButton is null)
        {
            return;
        }
        EnsurePaneActivated();
        OpenContextMenu(
            "content",
            string.Empty,
            null,
            AddButton.ArrangedBounds.X,
            AddButton.ArrangedBounds.Bottom + 2.0f,
            AddOnly: true);
    }

    private void OnBackgroundRightClicked(float LocalX, float LocalY)
    {
        var SourceName = ResolveBackgroundSource(LocalY);
        OpenContextMenu("content", SourceName, null, LocalX, LocalY, AddOnly: false);
    }

    private string ResolveBackgroundSource(float LocalY)
    {
        var Coordinator = Runtime?.ContentManagers;
        if (Coordinator is null)
        {
            return string.Empty;
        }
        var Manager = Coordinator.Get(PaneIdValue);
        if (Manager.SourceFilter != ContentSourceFilter.All)
        {
            return string.Empty;
        }
        if (ProjectSectionContainer is not null &&
            LocalY >= ProjectSectionContainer.ArrangedBounds.Y &&
            LocalY <= ProjectSectionContainer.ArrangedBounds.Bottom)
        {
            return "project";
        }
        if (EngineSectionContainer is not null &&
            LocalY >= EngineSectionContainer.ArrangedBounds.Y &&
            LocalY <= EngineSectionContainer.ArrangedBounds.Bottom)
        {
            return "engine";
        }
        return string.Empty;
    }

    private void EnsurePaneActivated()
    {
        if (Runtime is null)
        {
            return;
        }
        if (!string.Equals(Runtime.ContentManagers?.ActivePaneId, PaneIdValue, StringComparison.Ordinal))
        {
            Runtime.ActivateContentPaneFromRetained(PaneIdValue);
        }
    }

    private void OpenContextMenu(
        string Kind,
        string SourceName,
        string? Target,
        float LocalX,
        float LocalY,
        bool AddOnly)
    {
        if (Runtime is null)
        {
            return;
        }
        var OwningHostId = Runtime.ResolvePaneHostId(PaneIdValue);
        UiRect SlotBounds;
        var HasRect = Runtime.TryGetNativeElementRect(
            OwningHostId,
            EditorBuiltInRetainedTools.ContentElementId(PaneIdValue),
            out SlotBounds);
        var HostX = HasRect ? (int)MathF.Round(SlotBounds.X + LocalX) : (int)MathF.Round(LocalX);
        var HostY = HasRect ? (int)MathF.Round(SlotBounds.Y + LocalY) : (int)MathF.Round(LocalY);
        var Payload = ContentManagerView.BuildContextPayload(Kind, SourceName, Target, AddOnly);
        Runtime.ContextMenuRouter.Bubble(
            [ContentManagerView.ScopeId(PaneIdValue)],
            new UiContextMenuEvent(OwningHostId, HostX, HostY, Payload));
        Runtime.FlushRetainedInputUi();
    }

    private static string BuildStructureSignature(
        string NavigationSignature,
        IReadOnlyList<ContentBrowserEntry> Entries,
        EditorRuntime? Runtime)
    {
        var Builder = new StringBuilder(NavigationSignature.Length + Entries.Count * 64);
        Builder.Append(NavigationSignature);
        for (var Index = 0; Index < Entries.Count; Index++)
        {
            var Entry = Entries[Index];
            var Thumb = Runtime?.TryGetOrQueueBrowserEntryThumbnail(Entry) ?? string.Empty;
            Builder.Append('|')
                .Append((int)Entry.Source)
                .Append(':')
                .Append(Entry.IsDirectory ? 'D' : 'F')
                .Append(':')
                .Append(Entry.RelativePath)
                .Append(':')
                .Append(Entry.Type)
                .Append(':')
                .Append(Entry.AssetId ?? string.Empty)
                .Append(':')
                .Append(Entry.Exists ? '1' : '0')
                .Append(':')
                .Append(Entry.ReadOnly ? '1' : '0')
                .Append(':')
                .Append(Thumb);
        }
        return Builder.ToString();
    }

    private static UiLocalStyleOverrides CreateItemLocalStyle(bool Selected, bool Missing, bool IsTile)
    {
        if (Selected)
        {
            return new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(49, 77, 106, 255),
                BorderColor = new UiColor(97, 156, 224, 255),
                BorderThickness = 1.0f,
                CornerRadius = IsTile ? 3.0f : 2.0f,
                TextColor = new UiColor(233, 242, 255, 255),
                Padding = IsTile
                    ? new UiThickness(4.0f, 4.0f, 4.0f, 4.0f)
                    : new UiThickness(4.0f, 2.0f, 4.0f, 2.0f),
            };
        }
        if (Missing)
        {
            return new UiLocalStyleOverrides
            {
                TextColor = new UiColor(201, 139, 139, 255),
                Padding = IsTile
                    ? new UiThickness(4.0f, 4.0f, 4.0f, 4.0f)
                    : new UiThickness(4.0f, 2.0f, 4.0f, 2.0f),
            };
        }
        return UiLocalStyleOverrides.Empty;
    }

    private static void ApplySourceButtonStyle(ButtonWidget? Button, bool Active)
    {
        if (Button is null)
        {
            return;
        }
        Button.IsSelected = Active;
        Button.LocalStyle = Active
            ? new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(49, 95, 139, 255),
                BorderColor = new UiColor(104, 169, 242, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(238, 246, 255, 255),
                FontSize = 11.0f,
                Padding = new UiThickness(6.0f, 3.0f, 6.0f, 3.0f),
            }
            : new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(48, 53, 62, 255),
                BorderColor = new UiColor(66, 73, 84, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(208, 218, 232, 255),
                FontSize = 11.0f,
                Padding = new UiThickness(6.0f, 3.0f, 6.0f, 3.0f),
            };
    }

    private static void ApplyTypeButtonStyle(ButtonWidget? Button, bool Active, bool IsIconOnly)
    {
        if (Button is null)
        {
            return;
        }
        Button.IsSelected = Active;
        var Pad = IsIconOnly
            ? new UiThickness(4.0f, 4.0f, 4.0f, 4.0f)
            : new UiThickness(6.0f, 3.0f, 6.0f, 3.0f);
        Button.LocalStyle = Active
            ? new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(49, 77, 106, 255),
                BorderColor = new UiColor(97, 156, 224, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(238, 246, 255, 255),
                FontSize = 11.0f,
                Padding = Pad,
            }
            : new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(48, 53, 62, 255),
                BorderColor = new UiColor(66, 73, 84, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(208, 218, 232, 255),
                FontSize = 11.0f,
                Padding = Pad,
            };
    }

    private static void ApplyViewButtonStyle(ButtonWidget? Button, bool Active)
    {
        if (Button is null)
        {
            return;
        }
        Button.IsSelected = Active;
        Button.LocalStyle = Active
            ? new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(49, 95, 139, 255),
                BorderColor = new UiColor(104, 169, 242, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(238, 246, 255, 255),
                FontSize = 11.0f,
                Padding = new UiThickness(4.0f, 5.0f, 4.0f, 5.0f),
            }
            : new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(48, 53, 62, 255),
                BorderColor = new UiColor(66, 73, 84, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(208, 218, 232, 255),
                FontSize = 11.0f,
                Padding = new UiThickness(4.0f, 5.0f, 4.0f, 5.0f),
            };
    }
}
