using System.Text;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string QuickOpenAssetHostId = "asset.quick-open";
    private const string QuickOpenAssetSlotId = "standalone.asset.quick-open";
    private const string QuickOpenAssetElementId = "standaloneCanvas-asset-quick-open";
    private const int QuickOpenAssetMaxVisibleResults = 60;

    private static readonly (string FilterId, string Label)[] QuickOpenTypeFilters =
    [
        ("all", "全部"),
        ("World", "场景"),
        ("UiDocument", "界面"),
        ("Prefab", "预制体"),
        ("Material", "材质"),
        ("Mesh", "网格"),
        ("Animation", "动画"),
        ("Audio", "音频"),
        ("Input", "输入"),
        ("Data", "数据"),
    ];

    private static readonly UiColor QuickOpenAccentColor = new UiColor(71, 155, 133, 255);
    private static readonly UiColor QuickOpenAccentDarkColor = new UiColor(34, 78, 68, 255);
    private static readonly UiColor QuickOpenAccentHoverColor = new UiColor(42, 98, 86, 255);
    private static readonly UiColor QuickOpenRowSelectedBgColor = new UiColor(45, 72, 102, 255);
    private static readonly UiColor QuickOpenRowSelectedBorderColor = new UiColor(92, 163, 242, 255);
    private static readonly UiColor QuickOpenRowNormalBgColor = new UiColor(28, 33, 41, 255);
    private static readonly UiColor QuickOpenRowHoverBgColor = new UiColor(39, 46, 58, 255);
    private static readonly UiColor QuickOpenRowBorderColor = new UiColor(44, 51, 64, 255);
    private static readonly UiColor QuickOpenPillBgColor = new UiColor(35, 41, 52, 255);
    private static readonly UiColor QuickOpenPillSelectedBgColor = new UiColor(39, 64, 88, 255);
    private static readonly UiColor QuickOpenPillSelectedBorderColor = new UiColor(92, 163, 242, 255);

    private static readonly UiInteractiveStyle QuickOpenSearchInputStyle = new()
    {
        StyleId = "quick-open.search-input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(20, 24, 31, 255)),
            BorderColor = new UiColor(58, 68, 84, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(23, 28, 36, 255)),
            BorderColor = new UiColor(84, 100, 124, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(18, 22, 29, 255)),
            BorderColor = QuickOpenPillSelectedBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 4.0f,
        FontSize = 13.0f,
        Padding = UiThickness.Symmetric(10.0f, 6.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle QuickOpenPrimaryButtonStyle = new()
    {
        StyleId = "quick-open.primary-button",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(QuickOpenAccentDarkColor),
            BorderColor = QuickOpenAccentColor,
            TextColor = new UiColor(238, 252, 248, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(QuickOpenAccentHoverColor),
            BorderColor = new UiColor(98, 198, 174, 255),
            TextColor = new UiColor(248, 255, 252, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(26, 62, 54, 255)),
            BorderColor = QuickOpenAccentColor,
            TextColor = new UiColor(238, 252, 248, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(36, 42, 51, 255)),
            BorderColor = new UiColor(53, 61, 73, 255),
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 4.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(12.0f, 5.0f),
        TransitionSeconds = 0.05f,
    };

    private StandaloneRetainedWindowHost? QuickOpenAssetWindowHost;
    private TextInputWidget? QuickOpenSearchInputWidget;
    private ScrollViewWidget? QuickOpenResultsScrollWidget;
    private VerticalStackWidget? QuickOpenResultsListWidget;
    private TextWidget? QuickOpenCountTextWidget;
    private ButtonWidget? QuickOpenOpenButtonWidget;
    private ButtonWidget? QuickOpenRevealButtonWidget;
    private string QuickOpenQuery = string.Empty;
    private string QuickOpenTypeFilter = "all";
    private bool QuickOpenIncludeEngineAssets = true;
    private string? QuickOpenSelectedAssetId;
    private List<AssetDescriptor> QuickOpenMatchedAssets = new();
    private int QuickOpenViewRevision;
    private bool QuickOpenPendingSearchFocus;

    internal UiHost GetQuickOpenAssetUiHost()
    {
        var WindowHost = GetOrCreateQuickOpenAssetWindowHost();
        RefreshQuickOpenMatches();
        WindowHost.Sync(Force: true);
        WindowHost.EnsureHeadlessLayout();
        return WindowHost.Host;
    }

    internal IReadOnlyList<AssetDescriptor> QuickOpenCurrentResults
    {
        get
        {
            return QuickOpenMatchedAssets;
        }
    }

    internal string? QuickOpenCurrentSelectedAssetId
    {
        get
        {
            return QuickOpenSelectedAssetId;
        }
    }

    internal void OpenQuickOpenAssetDialog()
    {
        QuickOpenQuery = string.Empty;
        QuickOpenPendingSearchFocus = true;
        RefreshQuickOpenMatches();
        QuickOpenViewRevision++;

        var WindowHost = GetOrCreateQuickOpenAssetWindowHost();
        if (WindowHost.Open("快速搜索资产 · Ctrl+P"))
        {
            WindowHost.Sync(Force: true);
            FocusQuickOpenSearchInput();
            WindowHost.Update(0.0f);
            SetStatus($"Quick Open Asset · {QuickOpenMatchedAssets.Count} assets");
            return;
        }

        WindowHost.Sync(Force: true);
        WindowHost.EnsureHeadlessLayout();
        FocusQuickOpenSearchInput();
        SetStatus($"Quick Open Asset · {QuickOpenMatchedAssets.Count} assets");
    }

    internal void CloseQuickOpenAssetDialog()
    {
        QuickOpenPendingSearchFocus = false;
        QuickOpenAssetWindowHost?.Close(DestroyNativeWindow: true);
    }

    private void ShutdownQuickOpenAsset()
    {
        QuickOpenPendingSearchFocus = false;
        QuickOpenAssetWindowHost?.Dispose();
        QuickOpenAssetWindowHost = null;
        QuickOpenSearchInputWidget = null;
        QuickOpenResultsScrollWidget = null;
        QuickOpenResultsListWidget = null;
        QuickOpenCountTextWidget = null;
        QuickOpenOpenButtonWidget = null;
        QuickOpenRevealButtonWidget = null;
        QuickOpenMatchedAssets.Clear();
    }

    private void RefreshQuickOpenThumbnailsIfOpen()
    {
        if (QuickOpenAssetWindowHost is null || !QuickOpenAssetWindowHost.IsOpen)
        {
            return;
        }
        RebuildQuickOpenResultsListInPlace();
        QuickOpenAssetWindowHost.Update(0.0f);
    }

    private void UpdateQuickOpenAssetWindow(float DeltaSeconds)
    {
        if (QuickOpenAssetWindowHost is null || !QuickOpenAssetWindowHost.IsOpen)
        {
            return;
        }
        QuickOpenAssetWindowHost.Update(DeltaSeconds);
        if (QuickOpenPendingSearchFocus)
        {
            FocusQuickOpenSearchInput();
        }
    }

    private bool HandleQuickOpenAssetAction(string HostId, string Action)
    {
        if (string.Equals(Action, "editor.quick-open-asset", StringComparison.Ordinal))
        {
            OpenQuickOpenAssetDialog();
            return true;
        }
        if (string.Equals(HostId, QuickOpenAssetHostId, StringComparison.Ordinal) &&
            string.Equals(Action, "window.closed", StringComparison.Ordinal))
        {
            QuickOpenPendingSearchFocus = false;
            QuickOpenAssetWindowHost?.Close(DestroyNativeWindow: true);
            return true;
        }
        if (string.Equals(Action, "editor.quick-open.close", StringComparison.Ordinal))
        {
            CloseQuickOpenAssetDialog();
            return true;
        }
        const string QueryPrefix = "editor.quick-open.query:";
        if (Action.StartsWith(QueryPrefix, StringComparison.Ordinal))
        {
            SetQuickOpenQuery(Action[QueryPrefix.Length..]);
            return true;
        }
        const string FilterPrefix = "editor.quick-open.filter:";
        if (Action.StartsWith(FilterPrefix, StringComparison.Ordinal))
        {
            SetQuickOpenTypeFilter(Action[FilterPrefix.Length..]);
            return true;
        }
        const string EnginePrefix = "editor.quick-open.engine:";
        if (Action.StartsWith(EnginePrefix, StringComparison.Ordinal))
        {
            var Include = string.Equals(Action[EnginePrefix.Length..], "true", StringComparison.OrdinalIgnoreCase);
            SetQuickOpenIncludeEngine(Include);
            return true;
        }
        const string SelectPrefix = "editor.quick-open.select:";
        if (Action.StartsWith(SelectPrefix, StringComparison.Ordinal))
        {
            SelectQuickOpenAsset(Action[SelectPrefix.Length..]);
            return true;
        }
        const string OpenPrefix = "editor.quick-open.open:";
        if (Action.StartsWith(OpenPrefix, StringComparison.Ordinal))
        {
            SelectQuickOpenAsset(Action[OpenPrefix.Length..]);
            ExecuteQuickOpenSelected(RevealOnly: false);
            return true;
        }
        if (string.Equals(Action, "editor.quick-open.open-selected", StringComparison.Ordinal))
        {
            ExecuteQuickOpenSelected(RevealOnly: false);
            return true;
        }
        if (string.Equals(Action, "editor.quick-open.reveal-selected", StringComparison.Ordinal))
        {
            ExecuteQuickOpenSelected(RevealOnly: true);
            return true;
        }
        return false;
    }

    private StandaloneRetainedWindowHost GetOrCreateQuickOpenAssetWindowHost()
    {
        if (QuickOpenAssetWindowHost is not null)
        {
            return QuickOpenAssetWindowHost;
        }
        QuickOpenAssetWindowHost = new StandaloneRetainedWindowHost(
            this,
            QuickOpenAssetHostId,
            QuickOpenAssetSlotId,
            QuickOpenAssetElementId,
            BuildQuickOpenSignature,
            RebuildQuickOpenRoot);
        return QuickOpenAssetWindowHost;
    }

    private string BuildQuickOpenSignature()
    {
        var AssetCount = _assets?.Assets.Count ?? 0;
        return $"{QuickOpenViewRevision}|{QuickOpenTypeFilter}|{(QuickOpenIncludeEngineAssets ? '1' : '0')}|{AssetCount}";
    }

    private void RebuildQuickOpenRoot(UiHost Host)
    {
        RefreshQuickOpenMatches();

        var RootPanel = new PanelWidget
        {
            Id = "quickOpenRoot",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(27, 31, 38, 255),
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = new UiThickness(14.0f, 12.0f, 14.0f, 12.0f),
            },
        };

        var MainStack = new VerticalStackWidget
        {
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var HeaderRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(22.0f),
            },
        };
        HeaderRow.AddChild(new TextWidget
        {
            Text = "快速搜索资产",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 14.0f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        HeaderRow.AddChild(new TextWidget
        {
            Text = "Enter 打开 · Ctrl+Enter 定位 · Esc 关闭",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextAlignment = UiTextAlignment.Right,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        MainStack.AddChild(HeaderRow);

        var SearchInput = new TextInputWidget
        {
            Id = "quickOpenSearchInput",
            SemanticId = "quickOpenSearchInput",
            Placeholder = "输入资产名称、路径、ID 或类型进行筛选…",
            Style = QuickOpenSearchInputStyle,
            KeepFocusOnSubmit = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(34.0f),
            },
        };
        SearchInput.SetText(QuickOpenQuery);
        SearchInput.KeyDownInterceptor = HandleQuickOpenSearchKeyDown;
        SearchInput.TextChanged += Value => SetQuickOpenQuery(Value);
        QuickOpenSearchInputWidget = SearchInput;
        MainStack.AddChild(SearchInput);

        var FilterBar = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var FilterWrap = new WrapStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        for (var Index = 0; Index < QuickOpenTypeFilters.Length; Index++)
        {
            var Filter = QuickOpenTypeFilters[Index];
            var IsSelected = string.Equals(QuickOpenTypeFilter, Filter.FilterId, StringComparison.OrdinalIgnoreCase);
            var FilterId = Filter.FilterId;
            var PillButton = new ButtonWidget
            {
                Id = "quickOpenFilter-" + FilterId,
                SemanticId = "quickOpenFilter-" + FilterId,
                ActionName = "editor.quick-open.filter:" + FilterId,
                Text = Filter.Label,
                IsSelected = IsSelected,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = IsSelected ? QuickOpenPillSelectedBgColor : QuickOpenPillBgColor,
                    BorderColor = IsSelected ? QuickOpenPillSelectedBorderColor : QuickOpenRowBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 12.0f,
                    FontSize = 11.0f,
                    TextColor = IsSelected
                        ? new UiColor(238, 244, 252, 255)
                        : AssetEditorRetainedUi.TextSecondaryColor,
                    Padding = UiThickness.Symmetric(9.0f, 2.0f),
                },
            };
            PillButton.Clicked += () => SetQuickOpenTypeFilter(FilterId);
            FilterWrap.AddChild(PillButton);
        }
        FilterBar.AddChild(FilterWrap);

        var EngineToggle = new CheckBoxWidget
        {
            Id = "quickOpenIncludeEngine",
            SemanticId = "quickOpenIncludeEngine",
            Label = "含引擎内置",
            Checked = QuickOpenIncludeEngineAssets,
            Style = ContentPacksCheckBoxStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        EngineToggle.CheckedChanged += Checked => SetQuickOpenIncludeEngine(Checked);
        FilterBar.AddChild(EngineToggle);
        MainStack.AddChild(FilterBar);

        var ResultsPanel = new PanelWidget
        {
            Id = "quickOpenResultsPanel",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(22, 26, 33, 255),
                BorderColor = QuickOpenRowBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.All(6.0f),
            },
        };

        var ResultsScroll = new ScrollViewWidget
        {
            Id = "quickOpenResultsScroll",
            AllowVertical = true,
            AllowHorizontal = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };

        var ResultsList = new VerticalStackWidget
        {
            Id = "quickOpenResultsList",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        ResultsScroll.AddChild(ResultsList);
        ResultsPanel.AddChild(ResultsScroll);
        QuickOpenResultsScrollWidget = ResultsScroll;
        QuickOpenResultsListWidget = ResultsList;
        MainStack.AddChild(ResultsPanel);

        var FooterRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(30.0f),
            },
        };

        var CountText = new TextWidget
        {
            Id = "quickOpenCountText",
            Text = string.Empty,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
        QuickOpenCountTextWidget = CountText;
        FooterRow.AddChild(CountText);

        var RevealButton = new ButtonWidget
        {
            Id = "quickOpenRevealButton",
            SemanticId = "quickOpenRevealButton",
            ActionName = "editor.quick-open.reveal-selected",
            Text = "在资源浏览器定位",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(46, 52, 62, 255),
                BorderColor = new UiColor(66, 74, 88, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                Padding = UiThickness.Symmetric(10.0f, 4.0f),
            },
        };
        RevealButton.Clicked += () => ExecuteQuickOpenSelected(RevealOnly: true);
        QuickOpenRevealButtonWidget = RevealButton;
        FooterRow.AddChild(RevealButton);

        var OpenButton = new ButtonWidget
        {
            Id = "quickOpenOpenButton",
            SemanticId = "quickOpenOpenButton",
            ActionName = "editor.quick-open.open-selected",
            Text = "打开资产",
            Style = QuickOpenPrimaryButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(92.0f),
                Height = UiAxisSize.Fill(),
            },
        };
        OpenButton.Clicked += () => ExecuteQuickOpenSelected(RevealOnly: false);
        QuickOpenOpenButtonWidget = OpenButton;
        FooterRow.AddChild(OpenButton);

        var CloseButton = new ButtonWidget
        {
            Id = "quickOpenCloseButton",
            SemanticId = "quickOpenCloseButton",
            ActionName = "editor.quick-open.close",
            Text = "关闭",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(64.0f),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(46, 52, 62, 255),
                BorderColor = new UiColor(66, 74, 88, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                Padding = UiThickness.Symmetric(10.0f, 4.0f),
            },
        };
        CloseButton.Clicked += CloseQuickOpenAssetDialog;
        FooterRow.AddChild(CloseButton);

        MainStack.AddChild(FooterRow);
        RootPanel.AddChild(MainStack);
        Host.Root = RootPanel;

        RebuildQuickOpenResultsListInPlace();
    }

    private void RebuildQuickOpenResultsListInPlace()
    {
        var ResultsList = QuickOpenResultsListWidget;
        if (ResultsList is null)
        {
            return;
        }
        ResultsList.ClearChildren();

        var TotalMatched = QuickOpenMatchedAssets.Count;
        var VisibleCount = Math.Min(TotalMatched, QuickOpenAssetMaxVisibleResults);
        if (VisibleCount == 0)
        {
            ResultsList.AddChild(new TextWidget
            {
                Id = "quickOpenEmptyNotice",
                Text = "没有匹配的资产，请尝试更换关键词或筛选分类。",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(40.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
        }
        else
        {
            for (var Index = 0; Index < VisibleCount; Index++)
            {
                var Asset = QuickOpenMatchedAssets[Index];
                var AssetId = Asset.Id;
                var IsSelected = string.Equals(AssetId, QuickOpenSelectedAssetId, StringComparison.OrdinalIgnoreCase);
                var RowId = "quickOpenRow-" + Index;

                var ThumbnailSource = TryGetOrQueueAssetThumbnail(Asset);
                var HasThumbnail = !string.IsNullOrWhiteSpace(ThumbnailSource);

                var RowButton = new ButtonWidget
                {
                    Id = RowId,
                    SemanticId = RowId,
                    ActionName = "editor.quick-open.select:" + AssetId,
                    IsSelected = IsSelected,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(48.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = IsSelected ? QuickOpenRowSelectedBgColor : QuickOpenRowNormalBgColor,
                        BorderColor = IsSelected ? QuickOpenRowSelectedBorderColor : QuickOpenRowBorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 4.0f,
                        Padding = new UiThickness(8.0f, 5.0f, 10.0f, 5.0f),
                    },
                };

                var RowLayout = new HorizontalStackWidget
                {
                    HitTestVisible = false,
                    Gap = 9.0f,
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
                        Width = UiAxisSize.Fixed(36.0f),
                        Height = UiAxisSize.Fixed(36.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = new UiColor(20, 24, 31, 255),
                        BorderColor = IsSelected
                            ? QuickOpenRowSelectedBorderColor
                            : new UiColor(48, 56, 70, 255),
                        BorderThickness = 1.0f,
                        CornerRadius = 4.0f,
                        Padding = HasThumbnail
                            ? new UiThickness(1.0f, 1.0f, 1.0f, 1.0f)
                            : new UiThickness(7.0f, 7.0f, 7.0f, 7.0f),
                    },
                };
                PreviewWell.AddChild(new ImageWidget
                {
                    ImageAsset = HasThumbnail
                        ? ThumbnailSource!
                        : EditorResourceUris.ItemIconSource(Asset.Type),
                    PreserveAspect = true,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                        HorizontalAlignment = UiAlignment.Center,
                        VerticalAlignment = UiAlignment.Center,
                    },
                });
                RowLayout.AddChild(PreviewWell);

                var TextStack = new VerticalStackWidget
                {
                    HitTestVisible = false,
                    Gap = 1.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                };
                TextStack.AddChild(new TextWidget
                {
                    HitTestVisible = false,
                    Text = Asset.Name,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 12.0f,
                        TextColor = IsSelected
                            ? new UiColor(246, 250, 255, 255)
                            : AssetEditorRetainedUi.TextPrimaryColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                TextStack.AddChild(new TextWidget
                {
                    HitTestVisible = false,
                    Text = $"{Asset.RelativePath}  ·  {Asset.Id}",
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 10.0f,
                        TextColor = IsSelected
                            ? new UiColor(196, 220, 244, 255)
                            : AssetEditorRetainedUi.TextMutedColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                RowLayout.AddChild(TextStack);

                var TypeBadge = new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(62.0f),
                        Height = UiAxisSize.Fixed(20.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = ResolveQuickOpenTypeBadgeColor(Asset.Type),
                        BorderThickness = 0.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Symmetric(4.0f, 1.0f),
                    },
                };
                TypeBadge.AddChild(new TextWidget
                {
                    HitTestVisible = false,
                    Text = FormatQuickOpenTypeLabel(Asset.Type),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 9.5f,
                        TextColor = new UiColor(235, 243, 252, 255),
                        TextAlignment = UiTextAlignment.Center,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                RowLayout.AddChild(TypeBadge);

                var SourceBadge = new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(44.0f),
                        Height = UiAxisSize.Fixed(18.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = Asset.Source == AssetSource.Project
                            ? new UiColor(34, 74, 62, 255)
                            : new UiColor(45, 52, 66, 255),
                        BorderThickness = 0.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Symmetric(4.0f, 1.0f),
                    },
                };
                SourceBadge.AddChild(new TextWidget
                {
                    HitTestVisible = false,
                    Text = Asset.Source == AssetSource.Project ? "项目" : "引擎",
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 9.5f,
                        TextColor = new UiColor(224, 236, 248, 255),
                        TextAlignment = UiTextAlignment.Center,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });
                RowLayout.AddChild(SourceBadge);

                RowButton.AddChild(RowLayout);
                RowButton.Clicked += () => SelectQuickOpenAsset(AssetId);
                RowButton.DoubleClicked += () =>
                {
                    SelectQuickOpenAsset(AssetId);
                    ExecuteQuickOpenSelected(RevealOnly: false);
                };
                ResultsList.AddChild(RowButton);
            }
        }

        if (QuickOpenCountTextWidget is not null)
        {
            QuickOpenCountTextWidget.Text = TotalMatched > VisibleCount
                ? $"共 {TotalMatched} 项匹配（显示前 {VisibleCount} 项）"
                : $"共 {TotalMatched} 项匹配";
        }
        var HasSelection = !string.IsNullOrWhiteSpace(QuickOpenSelectedAssetId) && TotalMatched > 0;
        if (QuickOpenOpenButtonWidget is not null)
        {
            QuickOpenOpenButtonWidget.Enabled = HasSelection;
        }
        if (QuickOpenRevealButtonWidget is not null)
        {
            QuickOpenRevealButtonWidget.Enabled = HasSelection;
        }
    }

    private bool HandleQuickOpenSearchKeyDown(uint KeyCode, uint Modifiers)
    {
        if (KeyCode == 0x1B)
        {
            CloseQuickOpenAssetDialog();
            return true;
        }
        if (KeyCode == 0x26)
        {
            MoveQuickOpenSelection(-1);
            return true;
        }
        if (KeyCode == 0x28)
        {
            MoveQuickOpenSelection(1);
            return true;
        }
        if (KeyCode == 0x0D)
        {
            var RevealOnly = (Modifiers & 1u) != 0;
            ExecuteQuickOpenSelected(RevealOnly);
            return true;
        }
        return false;
    }

    private void FocusQuickOpenSearchInput()
    {
        if (QuickOpenAssetWindowHost is null || QuickOpenSearchInputWidget is null)
        {
            return;
        }
        QuickOpenAssetWindowHost.Host.Focus(QuickOpenSearchInputWidget);
        QuickOpenPendingSearchFocus = false;
    }

    private void SetQuickOpenQuery(string Query)
    {
        var Next = Query ?? string.Empty;
        if (string.Equals(QuickOpenQuery, Next, StringComparison.Ordinal))
        {
            return;
        }
        QuickOpenQuery = Next;
        if (QuickOpenSearchInputWidget is not null &&
            !string.Equals(QuickOpenSearchInputWidget.DraftText, QuickOpenQuery, StringComparison.Ordinal))
        {
            QuickOpenSearchInputWidget.SetText(QuickOpenQuery);
        }
        RefreshQuickOpenMatches();
        RebuildQuickOpenResultsListInPlace();
        if (QuickOpenResultsScrollWidget is not null)
        {
            QuickOpenResultsScrollWidget.ScrollY = 0.0f;
        }
    }

    private void SetQuickOpenTypeFilter(string FilterId)
    {
        var Normalized = string.IsNullOrWhiteSpace(FilterId) ? "all" : FilterId.Trim();
        if (string.Equals(QuickOpenTypeFilter, Normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        QuickOpenTypeFilter = Normalized;
        QuickOpenViewRevision++;
        RefreshQuickOpenMatches();
        if (QuickOpenAssetWindowHost is not null)
        {
            QuickOpenAssetWindowHost.Sync(Force: true);
            FocusQuickOpenSearchInput();
        }
    }

    private void SetQuickOpenIncludeEngine(bool IncludeEngine)
    {
        if (QuickOpenIncludeEngineAssets == IncludeEngine)
        {
            return;
        }
        QuickOpenIncludeEngineAssets = IncludeEngine;
        QuickOpenViewRevision++;
        RefreshQuickOpenMatches();
        if (QuickOpenAssetWindowHost is not null)
        {
            QuickOpenAssetWindowHost.Sync(Force: true);
            FocusQuickOpenSearchInput();
        }
    }

    private void SelectQuickOpenAsset(string AssetId)
    {
        if (string.IsNullOrWhiteSpace(AssetId) ||
            string.Equals(QuickOpenSelectedAssetId, AssetId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        QuickOpenSelectedAssetId = AssetId;
        RebuildQuickOpenResultsListInPlace();
    }

    private void MoveQuickOpenSelection(int Delta)
    {
        var VisibleCount = Math.Min(QuickOpenMatchedAssets.Count, QuickOpenAssetMaxVisibleResults);
        if (VisibleCount == 0)
        {
            return;
        }
        var CurrentIndex = -1;
        for (var Index = 0; Index < VisibleCount; Index++)
        {
            if (string.Equals(QuickOpenMatchedAssets[Index].Id, QuickOpenSelectedAssetId, StringComparison.OrdinalIgnoreCase))
            {
                CurrentIndex = Index;
                break;
            }
        }
        var NextIndex = CurrentIndex < 0
            ? 0
            : (CurrentIndex + Delta + VisibleCount) % VisibleCount;
        QuickOpenSelectedAssetId = QuickOpenMatchedAssets[NextIndex].Id;
        RebuildQuickOpenResultsListInPlace();
        if (QuickOpenResultsScrollWidget is not null)
        {
            var RowTop = NextIndex * 52.0f;
            var ViewportHeight = MathF.Max(120.0f, QuickOpenResultsScrollWidget.ArrangedBounds.Height);
            if (RowTop < QuickOpenResultsScrollWidget.ScrollY)
            {
                QuickOpenResultsScrollWidget.ScrollY = RowTop;
            }
            else if (RowTop + 52.0f > QuickOpenResultsScrollWidget.ScrollY + ViewportHeight)
            {
                QuickOpenResultsScrollWidget.ScrollY = (RowTop + 52.0f) - ViewportHeight;
            }
        }
    }

    private void ExecuteQuickOpenSelected(bool RevealOnly)
    {
        if (string.IsNullOrWhiteSpace(QuickOpenSelectedAssetId))
        {
            return;
        }
        var AssetId = QuickOpenSelectedAssetId;
        CloseQuickOpenAssetDialog();
        if (RevealOnly)
        {
            RevealAssetInContentManager(AssetId);
            return;
        }
        var Result = OpenAsset(AssetId);
        if (!Result.Success)
        {
            RevealAssetInContentManager(AssetId);
            SetStatus($"Selected {AssetId} ({Result.Message})");
        }
    }

    private void RevealAssetInContentManager(string AssetId)
    {
        var Asset = _assets?.Find(AssetId);
        if (Asset is null)
        {
            return;
        }
        var Manager = EnsureContentManagerForExternalBrowse();
        if (Manager is null)
        {
            return;
        }
        Manager.SetSearch(string.Empty);
        Manager.SetType(null);
        Manager.SetSource(Asset.Source == AssetSource.Project
            ? ContentSourceFilter.Project
            : ContentSourceFilter.Engine);
        var Relative = Asset.RelativePath.Replace('\\', '/');
        var Slash = Relative.LastIndexOf('/');
        Manager.OpenFolder(Slash < 0 ? string.Empty : Relative[..Slash]);
        Manager.Select(Asset.Id);
        ApplyActiveContentSelection();
        CommitContentManagerState(
            $"{ContentManagerLabel(_contentManagers!.ActivePaneId)} · selected {Asset.Id}",
            rebuildDock: true);
    }

    private void RefreshQuickOpenMatches()
    {
        var Candidates = new List<(AssetDescriptor Asset, int Score)>();
        var AllAssets = _assets?.Assets;
        var Terms = QuickOpenQuery
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (AllAssets is not null)
        {
            for (var Index = 0; Index < AllAssets.Count; Index++)
            {
                var Asset = AllAssets[Index];
                if (!QuickOpenIncludeEngineAssets && Asset.Source != AssetSource.Project)
                {
                    continue;
                }
                if (!MatchesQuickOpenTypeFilter(Asset, QuickOpenTypeFilter))
                {
                    continue;
                }
                var Score = ScoreQuickOpenAsset(Asset, Terms);
                if (Score < 0)
                {
                    continue;
                }
                Candidates.Add((Asset, Score));
            }
        }

        Candidates.Sort((Left, Right) =>
        {
            var ByScore = Right.Score.CompareTo(Left.Score);
            if (ByScore != 0)
            {
                return ByScore;
            }
            var BySource = Left.Asset.Source.CompareTo(Right.Asset.Source);
            if (BySource != 0)
            {
                return BySource;
            }
            var ByName = string.Compare(Left.Asset.Name, Right.Asset.Name, StringComparison.OrdinalIgnoreCase);
            if (ByName != 0)
            {
                return ByName;
            }
            return string.Compare(Left.Asset.Id, Right.Asset.Id, StringComparison.OrdinalIgnoreCase);
        });

        QuickOpenMatchedAssets = Candidates.Select(Item => Item.Asset).ToList();
        if (QuickOpenMatchedAssets.Count == 0)
        {
            QuickOpenSelectedAssetId = null;
            return;
        }
        var KeepSelection = !string.IsNullOrWhiteSpace(QuickOpenSelectedAssetId) &&
            QuickOpenMatchedAssets.Any(Item =>
                string.Equals(Item.Id, QuickOpenSelectedAssetId, StringComparison.OrdinalIgnoreCase));
        if (!KeepSelection)
        {
            QuickOpenSelectedAssetId = QuickOpenMatchedAssets[0].Id;
        }
    }

    private static bool MatchesQuickOpenTypeFilter(AssetDescriptor Asset, string FilterId)
    {
        if (string.Equals(FilterId, "all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(FilterId, "UiDocument", StringComparison.OrdinalIgnoreCase))
        {
            return Asset.Type.StartsWith("Ui", StringComparison.OrdinalIgnoreCase);
        }
        if (string.Equals(FilterId, "Mesh", StringComparison.OrdinalIgnoreCase))
        {
            return Asset.Type.Contains("Mesh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Asset.Type, "Skeleton", StringComparison.OrdinalIgnoreCase);
        }
        if (string.Equals(FilterId, "Animation", StringComparison.OrdinalIgnoreCase))
        {
            return Asset.Type.Contains("Animation", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Asset.Type, "Timeline", StringComparison.OrdinalIgnoreCase);
        }
        if (string.Equals(FilterId, "Input", StringComparison.OrdinalIgnoreCase))
        {
            return Asset.Type.StartsWith("Input", StringComparison.OrdinalIgnoreCase);
        }
        if (string.Equals(FilterId, "Data", StringComparison.OrdinalIgnoreCase))
        {
            return Asset.Type.Contains("Data", StringComparison.OrdinalIgnoreCase) ||
                (!string.Equals(Asset.Type, "World", StringComparison.OrdinalIgnoreCase) &&
                 !Asset.Type.StartsWith("Ui", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Asset.Type, "Prefab", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Asset.Type, "Material", StringComparison.OrdinalIgnoreCase) &&
                 !Asset.Type.Contains("Mesh", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Asset.Type, "Skeleton", StringComparison.OrdinalIgnoreCase) &&
                 !Asset.Type.Contains("Animation", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Asset.Type, "Timeline", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Asset.Type, "Audio", StringComparison.OrdinalIgnoreCase) &&
                 !Asset.Type.StartsWith("Input", StringComparison.OrdinalIgnoreCase));
        }
        return string.Equals(Asset.Type, FilterId, StringComparison.OrdinalIgnoreCase);
    }

    private static int ScoreQuickOpenAsset(AssetDescriptor Asset, string[] Terms)
    {
        var BaseScore = Asset.Source == AssetSource.Project ? 100 : 10;
        if (string.Equals(Asset.Type, "World", StringComparison.OrdinalIgnoreCase))
        {
            BaseScore += 15;
        }
        if (Terms.Length == 0)
        {
            return BaseScore;
        }

        var Name = Asset.Name ?? string.Empty;
        var Id = Asset.Id ?? string.Empty;
        var RelativePath = Asset.RelativePath ?? string.Empty;
        var Type = Asset.Type ?? string.Empty;
        var TagsText = Asset.Tags.Count > 0 ? string.Join(' ', Asset.Tags) : string.Empty;

        var Score = BaseScore;
        for (var Index = 0; Index < Terms.Length; Index++)
        {
            var Term = Terms[Index];
            var TermScore = -1;
            if (Name.StartsWith(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 120;
            }
            else if (Name.Contains(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 80;
            }
            else if (RelativePath.Contains(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 55;
            }
            else if (Id.Contains(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 50;
            }
            else if (Type.Contains(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 35;
            }
            else if (TagsText.Contains(Term, StringComparison.OrdinalIgnoreCase))
            {
                TermScore = 25;
            }
            else if (IsSubsequenceMatch(Name, Term) || IsSubsequenceMatch(RelativePath, Term))
            {
                TermScore = 15;
            }

            if (TermScore < 0)
            {
                return -1;
            }
            Score += TermScore;
        }
        return Score;
    }

    private static bool IsSubsequenceMatch(string Text, string Pattern)
    {
        if (string.IsNullOrEmpty(Pattern))
        {
            return true;
        }
        var PatternIndex = 0;
        for (var TextIndex = 0; TextIndex < Text.Length && PatternIndex < Pattern.Length; TextIndex++)
        {
            if (char.ToUpperInvariant(Text[TextIndex]) == char.ToUpperInvariant(Pattern[PatternIndex]))
            {
                PatternIndex++;
            }
        }
        return PatternIndex == Pattern.Length;
    }

    private static string FormatQuickOpenTypeLabel(string AssetType)
    {
        return AssetType switch
        {
            "World" => "场景",
            "Prefab" => "预制体",
            "Material" => "材质",
            "UiDocument" => "界面",
            "UiStyle" => "样式",
            "UiTheme" => "主题",
            "StaticMesh" => "静态网格",
            "SkeletalMesh" => "骨骼网格",
            "Mesh" => "网格",
            "Skeleton" => "骨骼",
            "SkeletalAnimation" => "动画",
            "AnimationStateMachine" => "状态机",
            "Timeline" => "时间轴",
            "Audio" => "音频",
            "Texture" => "贴图",
            "InputAction" => "输入动作",
            "InputMappingContext" => "输入映射",
            _ => AssetType,
        };
    }

    private static UiColor ResolveQuickOpenTypeBadgeColor(string AssetType)
    {
        return AssetType switch
        {
            "World" => new UiColor(42, 86, 120, 255),
            "Prefab" => new UiColor(46, 92, 76, 255),
            "Material" => new UiColor(102, 68, 44, 255),
            "Texture" => new UiColor(42, 88, 94, 255),
            "UiDocument" or "UiStyle" or "UiTheme" => new UiColor(72, 64, 118, 255),
            "Audio" => new UiColor(96, 56, 86, 255),
            _ => new UiColor(52, 60, 74, 255),
        };
    }
}
