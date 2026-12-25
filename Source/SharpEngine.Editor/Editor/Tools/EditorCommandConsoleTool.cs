using System.Globalization;
using System.Text;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Editor;

[UiController("editor.ui.command-console", "Editor Command Console")]
public sealed partial class EditorCommandConsoleController : UiControllerBase
{
    public sealed record ConsoleTranscriptEntry(
        string Kind,
        string TimeText,
        string Message,
        UiColor AccentColor);

    public sealed record ConsoleSuggestionEntry(
        string CommandId,
        string Label,
        string Tooltip,
        bool IsBuiltIn);

    private static readonly UiColor PrimaryTextColor = new(230, 237, 243, 255);
    private static readonly UiColor MutedTextColor = new(139, 148, 158, 255);
    private static readonly UiColor AccentBlueColor = new(56, 139, 253, 255);
    private static readonly UiColor SuccessGreenColor = new(63, 185, 80, 255);
    private static readonly UiColor WarningAmberColor = new(210, 153, 34, 255);
    private static readonly UiColor ErrorRedColor = new(248, 81, 73, 255);

    private static readonly ConsoleSuggestionEntry[] BuiltInVerbs =
    [
        new ConsoleSuggestionEntry("help", "Help — List built-in & editor commands", "Print command console usage and command list", true),
        new ConsoleSuggestionEntry("clear", "Clear — Clear console transcript", "Clear transcript output lines", true),
        new ConsoleSuggestionEntry("stat", "Stat — Open Statistics & Profiler", "Show Statistics & Profiler pane and print frame timing", true),
        new ConsoleSuggestionEntry("select ", "Select <entityId> — Select entity in world", "Select an entity by ID in the current world", true),
        new ConsoleSuggestionEntry("open ", "Open <assetUri> — Open asset editor", "Open an asset in its registered editor", true),
        new ConsoleSuggestionEntry("action ", "Action <uiAction> — Invoke raw editor action", "Dispatch a raw editor UI action string", true),
    ];

    [UiBindWidget("console-status-text")]
    private TextWidget? StatusText;

    [UiBindWidget("console-count-text")]
    private TextWidget? CountText;

    [UiBindWidget("console-clear-button")]
    private ButtonWidget? ClearButton;

    [UiBindWidget("console-transcript-list")]
    private ListViewWidget? TranscriptList;

    [UiBindWidget("console-suggestions-list")]
    private ListViewWidget? SuggestionsList;

    [UiBindWidget("console-input")]
    private TextInputWidget? CommandInput;

    [UiBindWidget("console-run-button")]
    private ButtonWidget? RunButton;

    private EditorRuntime? Runtime;
    private readonly List<ConsoleTranscriptEntry> Entries = new();
    private readonly List<string> History = new();
    private int HistoryCursor;
    private int TranscriptVersion = 1;
    private int LastSyncedTranscriptVersion = -1;
    private int LastKnownCommandCount = -1;
    private string LastFilterQuery = "\u0001";
    private string CurrentFilterQuery = string.Empty;

    internal IReadOnlyList<ConsoleTranscriptEntry> TranscriptEntries
    {
        get
        {
            return Entries;
        }
    }

    internal IReadOnlyList<ConsoleSuggestionEntry> CurrentSuggestions
    {
        get
        {
            if (SuggestionsList is null)
            {
                return Array.Empty<ConsoleSuggestionEntry>();
            }
            return SuggestionsList.Items.OfType<ConsoleSuggestionEntry>().ToArray();
        }
    }

    internal void AttachRuntime(EditorRuntime Editor)
    {
        Runtime = Editor;
        if (Entries.Count == 0)
        {
            AppendEntry("INFO", "Command Console ready. Type 'help' to list built-in verbs and registered editor commands.", AccentBlueColor);
        }
        SyncIfNeeded(true);
    }

    protected override void OnMount()
    {
        if (TranscriptList is not null)
        {
            TranscriptList.ItemFactory = BuildTranscriptRow;
            TranscriptList.CopyTextSelector = Item =>
            {
                var Row = Item as ConsoleTranscriptEntry;
                return Row is null ? string.Empty : $"[{Row.TimeText}] [{Row.Kind}] {Row.Message}";
            };
            TranscriptList.ContextMenuRequested += OnTranscriptContextMenu;
        }
        if (SuggestionsList is not null)
        {
            SuggestionsList.ItemFactory = BuildSuggestionRow;
            SuggestionsList.CopyTextSelector = Item =>
            {
                var Row = Item as ConsoleSuggestionEntry;
                return Row?.CommandId ?? string.Empty;
            };
            SuggestionsList.ItemInvoked += OnSuggestionClicked;
            SuggestionsList.ItemDoubleClicked += OnSuggestionDoubleClicked;
            SuggestionsList.ContextMenuRequested += OnSuggestionContextMenu;
        }
        if (CommandInput is not null)
        {
            CommandInput.KeepFocusOnSubmit = true;
            CommandInput.TextChanged += Text =>
            {
                CurrentFilterQuery = Text ?? string.Empty;
                SyncSuggestions(false);
            };
            CommandInput.Submitted += Text =>
            {
                ExecuteCommandText(Text);
                CommandInput.SetText(string.Empty);
                CurrentFilterQuery = string.Empty;
                SyncIfNeeded(true);
            };
            CommandInput.KeyDownInterceptor = HandleCommandKeyDown;
        }
        if (RunButton is not null)
        {
            RunButton.Clicked += () =>
            {
                var Text = CommandInput is not null ? CommandInput.DraftText : string.Empty;
                ExecuteCommandText(Text);
                if (CommandInput is not null)
                {
                    CommandInput.SetText(string.Empty);
                }
                CurrentFilterQuery = string.Empty;
                SyncIfNeeded(true);
            };
        }
        if (ClearButton is not null)
        {
            ClearButton.Clicked += ClearTranscript;
        }
    }

    internal void AppendSystemEvent(in SharpLogEvent Event)
    {
        UiColor Color;
        string Kind;
        switch (Event.Level)
        {
            case SharpLogLevel.Error:
            case SharpLogLevel.Critical:
                Kind = "ERR";
                Color = ErrorRedColor;
                break;
            case SharpLogLevel.Warning:
                Kind = "WRN";
                Color = WarningAmberColor;
                break;
            default:
                Kind = "SYS";
                Color = MutedTextColor;
                break;
        }
        AppendEntry(Kind, $"[{Event.Category}] {Event.Message}", Color, Event.Timestamp);
    }

    internal void ClearTranscript()
    {
        Entries.Clear();
        TranscriptVersion++;
        if (StatusText is not null)
        {
            StatusText.Text = "Transcript cleared";
        }
        SyncIfNeeded(true);
    }

    internal void ExecuteCommandText(string? RawInput)
    {
        var Trimmed = RawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(Trimmed))
        {
            return;
        }
        if (History.Count == 0 || !string.Equals(History[^1], Trimmed, StringComparison.Ordinal))
        {
            History.Add(Trimmed);
            if (History.Count > 100)
            {
                History.RemoveAt(0);
            }
        }
        HistoryCursor = History.Count;

        AppendEntry("CMD", "> " + Trimmed, SuccessGreenColor);

        var SpaceIdx = Trimmed.IndexOf(' ');
        var Verb = SpaceIdx > 0 ? Trimmed[..SpaceIdx] : Trimmed;
        var Arg = SpaceIdx > 0 ? Trimmed[(SpaceIdx + 1)..].Trim() : string.Empty;

        if (string.Equals(Verb, "clear", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Verb, "cls", StringComparison.OrdinalIgnoreCase))
        {
            Entries.Clear();
            TranscriptVersion++;
            SetStatusMessage("Transcript cleared");
            return;
        }

        if (string.Equals(Verb, "help", StringComparison.OrdinalIgnoreCase))
        {
            PrintHelp();
            return;
        }

        if (string.Equals(Verb, "stat", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Verb, "stats", StringComparison.OrdinalIgnoreCase))
        {
            if (Runtime is not null)
            {
                Runtime.Services.ShowPane("stats-profiler");
                var Telemetry = Runtime.CollectRenderTelemetryNode();
                var Timing = Telemetry["timingMilliseconds"]?.AsObject();
                var Backend = Telemetry["backend"]?.GetValue<string>() ?? "unknown";
                var FrameAvg = Timing?["frameAverage"]?.GetValue<double>() ?? 0.0;
                var SceneAvg = Timing?["sceneAverage"]?.GetValue<double>() ?? 0.0;
                AppendEntry(
                    "INFO",
                    string.Format(CultureInfo.InvariantCulture, "Stats opened · backend={0} frameAvg={1:F2}ms sceneAvg={2:F2}ms", Backend, FrameAvg, SceneAvg),
                    AccentBlueColor);
                SetStatusMessage("Opened Statistics & Profiler");
            }
            return;
        }

        if (string.Equals(Verb, "select", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(Arg))
            {
                AppendEntry("WRN", "Usage: select <entityId>", WarningAmberColor);
                return;
            }
            if (Runtime is not null && Runtime.TrySelectEntityById(Arg))
            {
                AppendEntry("INFO", $"Selected entity '{Arg}'.", SuccessGreenColor);
                SetStatusMessage($"Selected '{Arg}'");
            }
            else
            {
                AppendEntry("ERR", $"Entity '{Arg}' not found in current world.", ErrorRedColor);
                SetStatusMessage($"Entity '{Arg}' not found");
            }
            return;
        }

        if (string.Equals(Verb, "open", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(Arg))
            {
                AppendEntry("WRN", "Usage: open <assetUri>", WarningAmberColor);
                return;
            }
            if (Runtime is not null)
            {
                var Result = Runtime.OpenAsset(Arg);
                AppendEntry(
                    Result.Success ? "INFO" : "ERR",
                    Result.Success ? $"Opened '{Arg}'." : $"Failed to open '{Arg}': {Result.Message}",
                    Result.Success ? SuccessGreenColor : ErrorRedColor);
                SetStatusMessage(Result.Success ? $"Opened {Arg}" : Result.Message);
            }
            return;
        }

        if (string.Equals(Verb, "action", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(Arg))
            {
                AppendEntry("WRN", "Usage: action <editorUiAction>", WarningAmberColor);
                return;
            }
            Runtime?.InvokeUiAction(Arg);
            AppendEntry("INFO", $"Dispatched action '{Arg}'.", AccentBlueColor);
            SetStatusMessage($"Dispatched {Arg}");
            return;
        }

        if (Runtime is null)
        {
            AppendEntry("ERR", "EditorRuntime is not attached.", ErrorRedColor);
            return;
        }

        var Commands = Runtime.SnapshotCommands();
        EditorCommand? Matched = null;
        for (var Index = 0; Index < Commands.Count; Index++)
        {
            if (string.Equals(Commands[Index].Id, Trimmed, StringComparison.OrdinalIgnoreCase))
            {
                Matched = Commands[Index];
                break;
            }
        }
        if (Matched is null)
        {
            var Matches = Commands
                .Where(C => C.Id.Contains(Trimmed, StringComparison.OrdinalIgnoreCase) ||
                    C.Label.Contains(Trimmed, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (Matches.Length == 1)
            {
                Matched = Matches[0];
            }
            else if (Matches.Length > 1)
            {
                var Preview = string.Join(", ", Matches.Take(5).Select(M => M.Id));
                AppendEntry("WRN", $"Ambiguous command '{Trimmed}'. Matches ({Matches.Length}): {Preview}", WarningAmberColor);
                SetStatusMessage($"Ambiguous: {Matches.Length} matches");
                return;
            }
        }

        if (Matched is null)
        {
            AppendEntry("ERR", $"Unknown command '{Trimmed}'. Type 'help' for available commands.", ErrorRedColor);
            SetStatusMessage($"Unknown command: {Trimmed}");
            return;
        }

        bool CanRun;
        if (Runtime.TryCheckCommandExecutable(Matched.Id, out CanRun) && !CanRun)
        {
            AppendEntry("WRN", $"Command '{Matched.Id}' ({Matched.Label}) is disabled in the current editor state.", WarningAmberColor);
            SetStatusMessage($"Disabled: {Matched.Id}");
            return;
        }

        Runtime.InvokeUiAction("editor.command:" + Matched.Id);
        AppendEntry("INFO", $"Executed command '{Matched.Id}' ({Matched.Label}).", SuccessGreenColor);
        SetStatusMessage($"Executed {Matched.Id}");
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (TranscriptList is not null && (Force || TranscriptVersion != LastSyncedTranscriptVersion))
        {
            LastSyncedTranscriptVersion = TranscriptVersion;
            TranscriptList.Items = Entries.ToArray<object?>();
            TranscriptList.ScrollToEnd();
        }
        SyncSuggestions(Force);
    }

    private void SyncSuggestions(bool Force)
    {
        if (SuggestionsList is null)
        {
            return;
        }
        var Commands = Runtime?.SnapshotCommands() ?? Array.Empty<EditorCommand>();
        var TotalCount = Commands.Count + BuiltInVerbs.Length;
        if (!Force &&
            TotalCount == LastKnownCommandCount &&
            string.Equals(CurrentFilterQuery, LastFilterQuery, StringComparison.Ordinal))
        {
            return;
        }
        LastKnownCommandCount = TotalCount;
        LastFilterQuery = CurrentFilterQuery;

        var Query = CurrentFilterQuery.Trim();
        var Suggestions = new List<object?>();
        for (var Index = 0; Index < BuiltInVerbs.Length; Index++)
        {
            var Item = BuiltInVerbs[Index];
            if (string.IsNullOrEmpty(Query) ||
                Item.CommandId.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                Item.Label.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                Suggestions.Add(Item);
            }
        }
        for (var Index = 0; Index < Commands.Count; Index++)
        {
            var Cmd = Commands[Index];
            if (string.IsNullOrEmpty(Query) ||
                Cmd.Id.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                Cmd.Label.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                Suggestions.Add(new ConsoleSuggestionEntry(Cmd.Id, Cmd.Label, Cmd.Tooltip ?? Cmd.Label, false));
            }
        }
        SuggestionsList.Items = Suggestions;
        if (CountText is not null)
        {
            var CountLabel = $"{Suggestions.Count}/{TotalCount} cmds";
            if (!string.Equals(CountText.Text, CountLabel, StringComparison.Ordinal))
            {
                CountText.Text = CountLabel;
            }
        }
    }

    private bool HandleCommandKeyDown(uint KeyCode, uint Modifiers)
    {
        if (CommandInput is null)
        {
            return false;
        }
        if (KeyCode == 0x26)
        {
            if (History.Count == 0)
            {
                return true;
            }
            HistoryCursor = Math.Max(0, HistoryCursor - 1);
            var Recalled = History[HistoryCursor];
            CommandInput.SetText(Recalled);
            CurrentFilterQuery = Recalled;
            SyncSuggestions(false);
            return true;
        }
        if (KeyCode == 0x28)
        {
            if (History.Count == 0)
            {
                return true;
            }
            HistoryCursor = Math.Min(History.Count, HistoryCursor + 1);
            var NextText = HistoryCursor < History.Count ? History[HistoryCursor] : string.Empty;
            CommandInput.SetText(NextText);
            CurrentFilterQuery = NextText;
            SyncSuggestions(false);
            return true;
        }
        if (KeyCode == 0x09)
        {
            var TopSuggestion = ResolveSelectedOrFirstSuggestion();
            if (TopSuggestion is not null)
            {
                CommandInput.SetText(TopSuggestion.CommandId);
                CurrentFilterQuery = TopSuggestion.CommandId;
                SyncSuggestions(false);
                SetStatusMessage($"Autocompleted: {TopSuggestion.CommandId}");
            }
            return true;
        }
        return false;
    }

    private ConsoleSuggestionEntry? ResolveSelectedOrFirstSuggestion()
    {
        if (SuggestionsList is null || SuggestionsList.Items.Count == 0)
        {
            return null;
        }
        var Index = SuggestionsList.SelectedIndex;
        if (Index >= 0 && Index < SuggestionsList.Items.Count)
        {
            return SuggestionsList.Items[Index] as ConsoleSuggestionEntry;
        }
        return SuggestionsList.Items[0] as ConsoleSuggestionEntry;
    }

    private void PrintHelp()
    {
        AppendEntry("INFO", "Built-in console commands: help | clear | stat | select <entityId> | open <assetUri> | action <uiAction>", AccentBlueColor);
        var Commands = Runtime?.SnapshotCommands() ?? Array.Empty<EditorCommand>();
        var Builder = new StringBuilder();
        var Listed = Math.Min(10, Commands.Count);
        for (var Index = 0; Index < Listed; Index++)
        {
            if (Index > 0)
            {
                Builder.Append(", ");
            }
            Builder.Append(Commands[Index].Id);
        }
        var Suffix = Commands.Count > Listed ? $" ... (+{Commands.Count - Listed} more in Suggestions)" : string.Empty;
        AppendEntry("INFO", $"Registered editor commands ({Commands.Count}): {Builder}{Suffix}", MutedTextColor);
        SetStatusMessage("Printed help");
    }

    private void AppendEntry(string Kind, string Message, UiColor Color, DateTimeOffset? Timestamp = null)
    {
        var Stamp = (Timestamp ?? DateTimeOffset.UtcNow).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Entries.Add(new ConsoleTranscriptEntry(Kind, Stamp, Message, Color));
        while (Entries.Count > 500)
        {
            Entries.RemoveAt(0);
        }
        TranscriptVersion++;
    }

    private void SetStatusMessage(string Text)
    {
        if (StatusText is not null && !string.Equals(StatusText.Text, Text, StringComparison.Ordinal))
        {
            StatusText.Text = Text;
        }
    }

    private void OnSuggestionClicked(int Index, object? Item)
    {
        var Suggestion = Item as ConsoleSuggestionEntry;
        if (Suggestion is null || CommandInput is null)
        {
            return;
        }
        CommandInput.SetText(Suggestion.CommandId);
        SetStatusMessage(Suggestion.Tooltip);
    }

    private void OnSuggestionDoubleClicked(int Index, object? Item)
    {
        var Suggestion = Item as ConsoleSuggestionEntry;
        if (Suggestion is null)
        {
            return;
        }
        if (Suggestion.CommandId.EndsWith(' '))
        {
            if (CommandInput is not null)
            {
                CommandInput.SetText(Suggestion.CommandId);
                CommandInput.Host?.Focus(CommandInput);
            }
            return;
        }
        ExecuteCommandText(Suggestion.CommandId);
        if (CommandInput is not null)
        {
            CommandInput.SetText(string.Empty);
        }
        CurrentFilterQuery = string.Empty;
        SyncIfNeeded(true);
    }

    private IReadOnlyList<UiPopupMenuItem>? OnTranscriptContextMenu(float X, float Y)
    {
        if (TranscriptList is null)
        {
            return null;
        }
        var Selected = TranscriptList.SelectedIndex >= 0 && TranscriptList.SelectedIndex < TranscriptList.Items.Count
            ? TranscriptList.Items[TranscriptList.SelectedIndex] as ConsoleTranscriptEntry
            : null;
        return
        [
            new UiPopupMenuItem(
                "Copy Selected Line",
                () =>
                {
                    if (Selected is not null)
                    {
                        UiClipboard.SetText($"[{Selected.TimeText}] [{Selected.Kind}] {Selected.Message}");
                    }
                },
                Enabled: Selected is not null,
                Shortcut: "Ctrl+C"),
            new UiPopupMenuItem(
                "Copy All Transcript",
                () =>
                {
                    var Joined = string.Join(Environment.NewLine, Entries.Select(E => $"[{E.TimeText}] [{E.Kind}] {E.Message}"));
                    if (!string.IsNullOrEmpty(Joined))
                    {
                        UiClipboard.SetText(Joined);
                    }
                },
                Enabled: Entries.Count > 0),
            new UiPopupMenuItem(string.Empty, IsSeparator: true),
            new UiPopupMenuItem("Clear Transcript", ClearTranscript, Enabled: Entries.Count > 0),
        ];
    }

    private IReadOnlyList<UiPopupMenuItem>? OnSuggestionContextMenu(float X, float Y)
    {
        if (SuggestionsList is null)
        {
            return null;
        }
        var Selected = SuggestionsList.SelectedIndex >= 0 && SuggestionsList.SelectedIndex < SuggestionsList.Items.Count
            ? SuggestionsList.Items[SuggestionsList.SelectedIndex] as ConsoleSuggestionEntry
            : null;
        if (Selected is null)
        {
            return null;
        }
        return
        [
            new UiPopupMenuItem(
                "Run Command",
                () => OnSuggestionDoubleClicked(SuggestionsList.SelectedIndex, Selected)),
            new UiPopupMenuItem(
                "Insert into Prompt",
                () => OnSuggestionClicked(SuggestionsList.SelectedIndex, Selected)),
            new UiPopupMenuItem(
                "Copy Command ID",
                () => UiClipboard.SetText(Selected.CommandId.Trim())),
        ];
    }

    private static UiWidget BuildTranscriptRow(int Index, object? Item)
    {
        var Entry = Item as ConsoleTranscriptEntry;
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
        if (Entry is null)
        {
            return Row;
        }
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Entry.TimeText, MutedTextColor, 11.0f, UiSizeMode.Fixed, 54.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Entry.Kind, Entry.AccentColor, 11.0f, UiSizeMode.Fixed, 30.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Entry.Message, PrimaryTextColor, 11.5f, UiSizeMode.Fill, 1.0f));
        return Row;
    }

    private static UiWidget BuildSuggestionRow(int Index, object? Item)
    {
        var Suggestion = Item as ConsoleSuggestionEntry;
        var Row = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Padding = UiThickness.Symmetric(5.0f, 1.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        if (Suggestion is null)
        {
            return Row;
        }
        var TagColor = Suggestion.IsBuiltIn ? SuccessGreenColor : AccentBlueColor;
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Suggestion.CommandId.TrimEnd(), TagColor, 11.0f, UiSizeMode.Fixed, 104.0f));
        Row.AddChild(EditorBuiltInRetainedTools.CreateMonoText(Suggestion.Label, MutedTextColor, 11.0f, UiSizeMode.Fill, 1.0f));
        return Row;
    }
}
