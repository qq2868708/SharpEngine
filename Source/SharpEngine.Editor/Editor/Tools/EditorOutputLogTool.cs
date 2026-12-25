using System.Globalization;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Editor;

[UiController("editor.ui.output-log", "Editor Output Log")]
public sealed partial class EditorOutputLogController : UiControllerBase
{
    public sealed record CategoryFilterRow(string CategoryKey, string DisplayLabel, int Count);

    private static readonly UiColor PrimaryTextColor = new(230, 237, 243, 255);
    private static readonly UiColor SecondaryTextColor = new(196, 206, 218, 255);
    private static readonly UiColor MutedTextColor = new(139, 148, 158, 255);
    private static readonly UiColor RecessedWellColor = new(27, 31, 38, 255);
    private static readonly UiColor SubtleBorderColor = new(45, 52, 64, 255);
    private static readonly UiColor AccentBlueFillColor = new(46, 90, 136, 255);
    private static readonly UiColor AccentBlueBorderColor = new(56, 139, 253, 255);
    private static readonly UiColor WarnFillColor = new(77, 60, 30, 255);
    private static readonly UiColor WarnBorderColor = new(210, 153, 34, 255);
    private static readonly UiColor WarnTextColor = new(245, 226, 184, 255);
    private static readonly UiColor ErrorFillColor = new(82, 39, 42, 255);
    private static readonly UiColor ErrorBorderColor = new(248, 81, 73, 255);
    private static readonly UiColor ErrorTextColor = new(252, 218, 215, 255);
    private static readonly UiColor DebugFillColor = new(47, 54, 66, 255);
    private static readonly UiColor CategoryTintColor = new(121, 184, 255, 255);

    [UiBindWidget("log-search-input")]
    private TextInputWidget? SearchInput;

    [UiBindWidget("log-toggle-info")]
    private ButtonWidget? ToggleInfoButton;

    [UiBindWidget("log-toggle-warn")]
    private ButtonWidget? ToggleWarnButton;

    [UiBindWidget("log-toggle-error")]
    private ButtonWidget? ToggleErrorButton;

    [UiBindWidget("log-toggle-debug")]
    private ButtonWidget? ToggleDebugButton;

    [UiBindWidget("log-autoscroll-check")]
    private CheckBoxWidget? AutoScrollCheck;

    [UiBindWidget("log-copy-button")]
    private ButtonWidget? CopyButton;

    [UiBindWidget("log-clear-button")]
    private ButtonWidget? ClearButton;

    [UiBindWidget("log-count-text")]
    private TextWidget? CountText;

    [UiBindWidget("log-category-list")]
    private ListViewWidget? CategoryList;

    [UiBindWidget("log-entries-list")]
    private ListViewWidget? EntriesList;

    [UiBindWidget("log-detail-text")]
    private TextWidget? DetailText;

    private EditorRuntime? Runtime;
    private EditorBuiltInRetainedTools? Tools;
    private readonly List<EditorBuiltInRetainedTools.LogRecordEntry> FilteredEntries = new();
    private bool ShowInfo = true;
    private bool ShowWarn = true;
    private bool ShowError = true;
    private bool ShowDebug = true;
    private bool AutoScroll = true;
    private string SearchQuery = string.Empty;
    private string SelectedCategory = string.Empty;
    private long ClearedBeforeSequence;
    private int LastSyncedLogVersion = -1;
    private bool FilterDirty = true;

    internal int FilteredEntryCount
    {
        get
        {
            return FilteredEntries.Count;
        }
    }

    internal string SelectedCategoryFilter
    {
        get
        {
            return SelectedCategory;
        }
    }

    internal void Attach(EditorRuntime Editor, EditorBuiltInRetainedTools BuiltInTools)
    {
        Runtime = Editor;
        Tools = BuiltInTools;
        UpdateSeverityButtonStyles();
        SyncIfNeeded(true);
    }

    internal void SetSeverityFilter(bool Info, bool Warn, bool Error, bool Debug)
    {
        ShowInfo = Info;
        ShowWarn = Warn;
        ShowError = Error;
        ShowDebug = Debug;
        FilterDirty = true;
        UpdateSeverityButtonStyles();
        SyncIfNeeded(true);
    }

    internal void SetSearchQuery(string? Query)
    {
        var Normalized = Query?.Trim() ?? string.Empty;
        if (!string.Equals(SearchQuery, Normalized, StringComparison.Ordinal))
        {
            SearchQuery = Normalized;
            if (SearchInput is not null && !string.Equals(SearchInput.Value, Normalized, StringComparison.Ordinal))
            {
                SearchInput.SetText(Normalized);
            }
            FilterDirty = true;
            SyncIfNeeded(true);
        }
    }

    internal void SetCategoryFilter(string? Category)
    {
        var Normalized = Category?.Trim() ?? string.Empty;
        if (!string.Equals(SelectedCategory, Normalized, StringComparison.Ordinal))
        {
            SelectedCategory = Normalized;
            FilterDirty = true;
            SyncIfNeeded(true);
        }
    }

    internal void ClearView()
    {
        if (Tools is not null)
        {
            var All = Tools.SnapshotLogEntries();
            if (All.Count > 0)
            {
                ClearedBeforeSequence = All[^1].Sequence;
            }
        }
        FilterDirty = true;
        SyncIfNeeded(true);
    }

    internal void ResetFilters()
    {
        ShowInfo = true;
        ShowWarn = true;
        ShowError = true;
        ShowDebug = true;
        SelectedCategory = string.Empty;
        SearchQuery = string.Empty;
        SearchInput?.SetText(string.Empty);
        FilterDirty = true;
        UpdateSeverityButtonStyles();
        SyncIfNeeded(true);
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (Tools is null)
        {
            return;
        }
        var Version = Tools.CurrentLogVersion;
        if (!Force && !FilterDirty && Version == LastSyncedLogVersion)
        {
            return;
        }

        var PreviousLastSequence = FilteredEntries.Count > 0 ? FilteredEntries[^1].Sequence : 0;
        var HadNewLogs = Version != LastSyncedLogVersion;
        LastSyncedLogVersion = Version;
        FilterDirty = false;

        var All = Tools.SnapshotLogEntries();
        var AfterClear = new List<EditorBuiltInRetainedTools.LogRecordEntry>(All.Count);
        var CategoryCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var Index = 0; Index < All.Count; Index++)
        {
            var Record = All[Index];
            if (Record.Sequence <= ClearedBeforeSequence)
            {
                continue;
            }
            AfterClear.Add(Record);
            var Cat = string.IsNullOrWhiteSpace(Record.Event.Category) ? "General" : Record.Event.Category;
            int ExistingCount;
            CategoryCounts.TryGetValue(Cat, out ExistingCount);
            CategoryCounts[Cat] = ExistingCount + 1;
        }

        if (!string.IsNullOrEmpty(SelectedCategory) && !CategoryCounts.ContainsKey(SelectedCategory))
        {
            SelectedCategory = string.Empty;
        }

        if (CategoryList is not null)
        {
            var Categories = new List<object?>(CategoryCounts.Count + 1)
            {
                new CategoryFilterRow(string.Empty, $"All Categories ({AfterClear.Count})", AfterClear.Count),
            };
            var SelectedCatIndex = 0;
            foreach (var Pair in CategoryCounts.OrderBy(P => P.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(Pair.Key, SelectedCategory, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedCatIndex = Categories.Count;
                }
                Categories.Add(new CategoryFilterRow(Pair.Key, $"{Pair.Key} ({Pair.Value})", Pair.Value));
            }
            CategoryList.Items = Categories;
            if (CategoryList.SelectedIndex != SelectedCatIndex)
            {
                CategoryList.SelectedIndex = SelectedCatIndex;
            }
        }

        FilteredEntries.Clear();
        for (var Index = 0; Index < AfterClear.Count; Index++)
        {
            var Record = AfterClear[Index];
            if (!MatchesLevel(Record.Event.Level))
            {
                continue;
            }
            var Cat = string.IsNullOrWhiteSpace(Record.Event.Category) ? "General" : Record.Event.Category;
            if (!string.IsNullOrEmpty(SelectedCategory) &&
                !string.Equals(Cat, SelectedCategory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!string.IsNullOrEmpty(SearchQuery) &&
                !Record.Event.Message.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) &&
                !Cat.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) &&
                !Record.Event.Source.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            FilteredEntries.Add(Record);
        }

        if (EntriesList is not null)
        {
            EntriesList.Items = FilteredEntries.ToArray<object?>();
            var HasNewTail = HadNewLogs && FilteredEntries.Count > 0 && FilteredEntries[^1].Sequence > PreviousLastSequence;
            if (AutoScroll && HasNewTail)
            {
                EntriesList.ScrollToEnd();
            }
        }

        if (CountText is not null)
        {
            var CountStr = $"{FilteredEntries.Count} / {AfterClear.Count}";
            if (!string.Equals(CountText.Text, CountStr, StringComparison.Ordinal))
            {
                CountText.Text = CountStr;
            }
        }
    }

    protected override void OnMount()
    {
        if (SearchInput is not null)
        {
            SearchInput.TextChanged += Text => SetSearchQuery(Text);
            SearchInput.Submitted += Text => SetSearchQuery(Text);
        }
        if (ToggleInfoButton is not null)
        {
            ToggleInfoButton.Clicked += () => SetSeverityFilter(!ShowInfo, ShowWarn, ShowError, ShowDebug);
        }
        if (ToggleWarnButton is not null)
        {
            ToggleWarnButton.Clicked += () => SetSeverityFilter(ShowInfo, !ShowWarn, ShowError, ShowDebug);
        }
        if (ToggleErrorButton is not null)
        {
            ToggleErrorButton.Clicked += () => SetSeverityFilter(ShowInfo, ShowWarn, !ShowError, ShowDebug);
        }
        if (ToggleDebugButton is not null)
        {
            ToggleDebugButton.Clicked += () => SetSeverityFilter(ShowInfo, ShowWarn, ShowError, !ShowDebug);
        }
        if (AutoScrollCheck is not null)
        {
            AutoScroll = AutoScrollCheck.Checked;
            AutoScrollCheck.CheckedChanged += Checked =>
            {
                AutoScroll = Checked;
                if (AutoScroll)
                {
                    EntriesList?.ScrollToEnd();
                }
            };
        }
        if (CopyButton is not null)
        {
            CopyButton.Clicked += CopyFilteredOrSelectedLogs;
        }
        if (ClearButton is not null)
        {
            ClearButton.Clicked += ClearView;
        }
        if (CategoryList is not null)
        {
            CategoryList.ItemFactory = BuildCategoryRow;
            CategoryList.SelectionChanged += (_, Item) =>
            {
                var Row = Item as CategoryFilterRow;
                if (Row is not null)
                {
                    SetCategoryFilter(Row.CategoryKey);
                }
            };
        }
        if (EntriesList is not null)
        {
            EntriesList.ItemFactory = BuildLogEntryRow;
            EntriesList.CopyTextSelector = Item => FormatFullLine(Item as EditorBuiltInRetainedTools.LogRecordEntry);
            EntriesList.SelectionChanged += OnEntrySelectionChanged;
            EntriesList.ContextMenuRequested += OnEntriesContextMenu;
        }
        UpdateSeverityButtonStyles();
    }

    private bool MatchesLevel(SharpLogLevel Level)
    {
        return Level switch
        {
            SharpLogLevel.Information => ShowInfo,
            SharpLogLevel.Warning => ShowWarn,
            SharpLogLevel.Error or SharpLogLevel.Critical => ShowError,
            _ => ShowDebug,
        };
    }

    private void UpdateSeverityButtonStyles()
    {
        ApplyToggleAppearance(ToggleInfoButton, "Info", ShowInfo, AccentBlueFillColor, AccentBlueBorderColor, PrimaryTextColor);
        ApplyToggleAppearance(ToggleWarnButton, "Warn", ShowWarn, WarnFillColor, WarnBorderColor, WarnTextColor);
        ApplyToggleAppearance(ToggleErrorButton, "Error", ShowError, ErrorFillColor, ErrorBorderColor, ErrorTextColor);
        ApplyToggleAppearance(ToggleDebugButton, "Debug", ShowDebug, DebugFillColor, MutedTextColor, PrimaryTextColor);
    }

    private static void ApplyToggleAppearance(
        ButtonWidget? Button,
        string Label,
        bool Active,
        UiColor ActiveBackground,
        UiColor ActiveBorder,
        UiColor ActiveText)
    {
        if (Button is null)
        {
            return;
        }
        Button.IsSelected = Active;
        Button.Text = Active ? Label + " ✓" : Label;
        Button.LocalStyle = Active
            ? new UiLocalStyleOverrides
            {
                BackgroundColor = ActiveBackground,
                BorderColor = ActiveBorder,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = ActiveText,
                FontSize = 11.0f,
                Padding = UiThickness.Symmetric(7.0f, 2.0f),
            }
            : new UiLocalStyleOverrides
            {
                BackgroundColor = RecessedWellColor,
                BorderColor = SubtleBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = MutedTextColor,
                FontSize = 11.0f,
                Padding = UiThickness.Symmetric(7.0f, 2.0f),
            };
    }

    private void OnEntrySelectionChanged(int Index, object? Item)
    {
        if (DetailText is null)
        {
            return;
        }
        var Record = Item as EditorBuiltInRetainedTools.LogRecordEntry;
        if (Record is null)
        {
            DetailText.Text = "Select a log record to inspect full details (Right-click for actions, Ctrl+C to copy).";
            DetailText.LocalStyle = DetailText.LocalStyle with
            {
                TextColor = MutedTextColor,
            };
            return;
        }
        var Ev = Record.Event;
        var Stamp = Ev.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var Props = Ev.Properties.Count > 0
            ? " | " + string.Join(", ", Ev.Properties.Select(P => $"{P.Key}={P.Value}"))
            : string.Empty;
        var Ex = string.IsNullOrWhiteSpace(Ev.Exception) ? string.Empty : $"\nException: {Ev.Exception}";
        DetailText.Text = $"{Stamp} · {Ev.LevelName.ToUpperInvariant()} · {Ev.Source} · [{Ev.Category}] · T{Ev.ThreadId}{Props}\n{Ev.Message}{Ex}";
        DetailText.LocalStyle = DetailText.LocalStyle with
        {
            TextColor = PrimaryTextColor,
        };
    }

    private void CopyFilteredOrSelectedLogs()
    {
        if (EntriesList is not null &&
            EntriesList.SelectedIndex >= 0 &&
            EntriesList.SelectedIndex < FilteredEntries.Count)
        {
            UiClipboard.SetText(FormatFullLine(FilteredEntries[EntriesList.SelectedIndex]));
            Runtime?.PublishStatusMessage("Copied selected log record");
            return;
        }
        if (FilteredEntries.Count > 0)
        {
            var AllText = string.Join(Environment.NewLine, FilteredEntries.Select(FormatFullLine));
            UiClipboard.SetText(AllText);
            Runtime?.PublishStatusMessage($"Copied {FilteredEntries.Count} filtered log records");
        }
    }

    private IReadOnlyList<UiPopupMenuItem>? OnEntriesContextMenu(float X, float Y)
    {
        if (EntriesList is null)
        {
            return null;
        }
        var Selected = EntriesList.SelectedIndex >= 0 && EntriesList.SelectedIndex < FilteredEntries.Count
            ? FilteredEntries[EntriesList.SelectedIndex]
            : null;
        return
        [
            new UiPopupMenuItem(
                "Copy Selected Record",
                () =>
                {
                    if (Selected is not null)
                    {
                        UiClipboard.SetText(FormatFullLine(Selected));
                    }
                },
                Enabled: Selected is not null,
                Shortcut: "Ctrl+C"),
            new UiPopupMenuItem(
                Selected is not null ? $"Filter Category '{Selected.Event.Category}'" : "Filter Selected Category",
                () =>
                {
                    if (Selected is not null)
                    {
                        SetCategoryFilter(Selected.Event.Category);
                    }
                },
                Enabled: Selected is not null && !string.IsNullOrWhiteSpace(Selected.Event.Category)),
            new UiPopupMenuItem(
                "Reset All Filters",
                ResetFilters),
            new UiPopupMenuItem(string.Empty, IsSeparator: true),
            new UiPopupMenuItem(
                "Clear View",
                ClearView,
                Enabled: FilteredEntries.Count > 0),
        ];
    }

    private static string FormatFullLine(EditorBuiltInRetainedTools.LogRecordEntry? Record)
    {
        if (Record is null)
        {
            return string.Empty;
        }
        var Ev = Record.Event;
        var Stamp = Ev.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        return $"{Stamp} [{Ev.LevelName.ToUpperInvariant()}] [{Ev.Source}/{Ev.Category}] {Ev.Message}";
    }

    private static UiWidget BuildCategoryRow(int Index, object? Item)
    {
        var RowData = Item as CategoryFilterRow;
        var Label = RowData?.DisplayLabel ?? string.Empty;
        var Color = RowData is not null && string.IsNullOrEmpty(RowData.CategoryKey)
            ? PrimaryTextColor
            : SecondaryTextColor;
        return new TextWidget
        {
            Text = Label,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = Color,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextAlignment = UiTextAlignment.Left,
                TextOverflow = UiTextOverflow.Ellipsis,
                Padding = UiThickness.Symmetric(5.0f, 1.0f),
            },
        };
    }

    private static UiWidget BuildLogEntryRow(int Index, object? Item)
    {
        var Record = Item as EditorBuiltInRetainedTools.LogRecordEntry;
        var Row = new HorizontalStackWidget
        {
            Gap = 5.0f,
            Padding = UiThickness.Symmetric(5.0f, 1.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        if (Record is null)
        {
            return Row;
        }
        var Ev = Record.Event;
        var Stamp = Ev.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var LevelInfo = ResolveLevelBadge(Ev.Level);
        var CategoryLabel = string.IsNullOrWhiteSpace(Ev.Category) ? "[General]" : $"[{Ev.Category}]";

        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Stamp, MutedTextColor, 11.0f, UiSizeMode.Fixed, 72.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(LevelInfo.Badge, LevelInfo.Color, 11.0f, UiSizeMode.Fixed, 30.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(CategoryLabel, CategoryTintColor, 11.0f, UiSizeMode.Fixed, 96.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Ev.Message, LevelInfo.TextColor, 11.5f, UiSizeMode.Fill, 1.0f));
        return Row;
    }

    private static (string Badge, UiColor Color, UiColor TextColor) ResolveLevelBadge(SharpLogLevel Level)
    {
        return Level switch
        {
            SharpLogLevel.Critical => ("CRT", new UiColor(255, 100, 100, 255), new UiColor(255, 196, 196, 255)),
            SharpLogLevel.Error => ("ERR", ErrorBorderColor, ErrorTextColor),
            SharpLogLevel.Warning => ("WRN", WarnBorderColor, WarnTextColor),
            SharpLogLevel.Debug => ("DBG", MutedTextColor, new UiColor(168, 178, 190, 255)),
            SharpLogLevel.Trace => ("TRC", new UiColor(110, 118, 129, 255), MutedTextColor),
            _ => ("INF", AccentBlueBorderColor, PrimaryTextColor),
        };
    }
}
