using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SharpEngine.Interop;
using SharpEngine.UI;
using SharpEngine.Logging;

namespace SharpEngine.Editor;

internal sealed record EditorPopupSection(string Id, string Label,
    IReadOnlyList<EditorCommand> Commands, IReadOnlyList<EditorPopupSection>? Submenus = null);

/// <summary>One command popup per native host. No asset or browser-specific behavior.</summary>
internal sealed class EditorPopupMenu
{
    private sealed record CommandBinding(EditorCommand Command, EditorCommandRegistry Registry);

    private sealed record Session(string Token, EditorCommandContext Context,
        Dictionary<string, CommandBinding> Commands, Func<bool> IsValid);

    private sealed record ActiveRetainedPopup(UiHost Host, UiPopupMenuWidget Popup);

    private readonly NativeEngineApi Native;
    private readonly EditorCommandRegistry Commands;
    private readonly Func<string, UiHost?>? RetainedHostResolver;
    private readonly Dictionary<string, Session> Sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActiveRetainedPopup> ActivePopups = new(StringComparer.Ordinal);
    private ulong NextToken;
    private ulong Revision;

    internal EditorPopupMenu(
        NativeEngineApi Native,
        EditorCommandRegistry Commands,
        Func<string, UiHost?>? RetainedHostResolver = null)
    {
        this.Native = Native;
        this.Commands = Commands;
        this.RetainedHostResolver = RetainedHostResolver;
    }

    internal void Show(string HostId, int X, int Y, EditorCommandContext Context,
        IEnumerable<EditorPopupSection> Sections, Func<bool> IsValid,
        EditorCommandRegistry? LocalCommands = null)
    {
        Close(HostId);
        var Token = (++NextToken).ToString(CultureInfo.InvariantCulture);
        var BoundCommands = new Dictionary<string, CommandBinding>(StringComparer.Ordinal);
        var Items = new List<UiMenuSection>();
        foreach (var Section in Sections)
        {
            Items.Add(new UiMenuSection(Section.Id, BuildItems(Section), Section.Label));
        }
        IReadOnlyList<UiMenuItem> BuildItems(EditorPopupSection Section)
        {
            var Entries = new List<UiMenuItem>();
            foreach (var Command in Section.Commands)
            {
                var Registry = Commands;
                if (LocalCommands is not null)
                {
                    var IsLocal = LocalCommands.TryGet(Command.Id, out var LocalCommand);
                    if (IsLocal && ReferenceEquals(LocalCommand, Command))
                    {
                        Registry = LocalCommands;
                    }
                }
                var Added = BoundCommands.TryAdd(Command.Id, new CommandBinding(Command, Registry));
                if (!Added)
                {
                    continue;
                }
                var Label = Command.Label;
                try
                {
                    Label = Command.GetLabel?.Invoke(Context) ?? Label;
                }
                catch (Exception Error)
                {
                    SharpLog.Error("EditorMenu", $"Menu label failed for {Command.Id}", Error);
                }
                Entries.Add(new UiMenuItem("context-command-" + Command.Id, Label,
                    "editor.menu:" + Token + ":" + Command.Id,
                    Registry.CanExecute(Command, Context),
                    Command.GetChecked is null ? null : Registry.IsChecked(Command, Context),
                    Command.Tooltip));
            }
            foreach (var Submenu in Section.Submenus ?? [])
            {
                var Children = BuildItems(Submenu);
                if (Children.Count > 0)
                {
                    Entries.Add(new UiMenuItem("context-submenu-" + Submenu.Id, Submenu.Label,
                        string.Empty, Children.Any(Child => Child.Enabled), Children: Children));
                }
            }
            return Entries;
        }
        if (BoundCommands.Count == 0)
        {
            return;
        }
        var NewSession = new Session(Token, Context, BoundCommands, IsValid);
        Sessions[HostId] = NewSession;
        Revision++;
        if (NativeUiBridge.HasWindowShellApi)
        {
            var TargetHost = RetainedHostResolver?.Invoke(HostId);
            if (TargetHost is not null)
            {
                ShowRetainedPopup(HostId, X, Y, NewSession, Items, TargetHost);
                return;
            }
        }
        var Menu = XElement.Parse(new UiMenu(Items).BuildLayout(new UiLayoutContext(0, 0)));
        Menu.SetAttributeValue("data-menu-session", Token);
        Menu.SetAttributeValue("data-anchor-x", X);
        Menu.SetAttributeValue("data-anchor-y", Y);
        var Markup = Menu.ToString(SaveOptions.DisableFormatting);
        Native.SetHostMarkup(HostId, "contextMenu", Markup);
        if (!Native.HasHostMarkup && HostId == "main")
        {
            Native.SetUiMarkup("contextMenu", Markup);
            Native.SetUiProperty("contextMenu", "left", X.ToString(CultureInfo.InvariantCulture) + "px");
            Native.SetUiProperty("contextMenu", "top", Y.ToString(CultureInfo.InvariantCulture) + "px");
            Native.SetUiProperty("contextMenu", "display", "block");
        }
    }

    internal void PruneClosedPopups()
    {
        if (ActivePopups.Count == 0)
        {
            return;
        }
        foreach (var Pair in ActivePopups.ToArray())
        {
            if (!ReferenceEquals(Pair.Value.Host.ActivePopup, Pair.Value.Popup))
            {
                ActivePopups.Remove(Pair.Key);
                if (Sessions.Remove(Pair.Key))
                {
                    Revision++;
                }
            }
        }
    }

    private void ShowRetainedPopup(
        string HostId,
        int X,
        int Y,
        Session ActiveSession,
        IReadOnlyList<UiMenuSection> Sections,
        UiHost TargetHost)
    {
        var RetainedItems = new List<UiPopupMenuItem>();
        var Written = false;
        for (var SectionIndex = 0; SectionIndex < Sections.Count; SectionIndex++)
        {
            var Section = Sections[SectionIndex];
            if (Section.Items.Count == 0)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(Section.Label))
            {
                RetainedItems.Add(new UiPopupMenuItem(
                    Section.Label,
                    OnInvoke: null,
                    Enabled: false,
                    IsSeparator: false,
                    Shortcut: null,
                    Children: null,
                    Checked: false,
                    IsSectionHeader: true,
                    Id: "menu-category-" + Section.Id,
                    Action: null));
            }
            else if (Written)
            {
                RetainedItems.Add(new UiPopupMenuItem(string.Empty, IsSeparator: true));
            }
            for (var ItemIndex = 0; ItemIndex < Section.Items.Count; ItemIndex++)
            {
                RetainedItems.Add(BuildRetainedMenuItem(HostId, ActiveSession, Section.Items[ItemIndex]));
            }
            Written = true;
        }

        if (RetainedItems.Count == 0)
        {
            Sessions.Remove(HostId);
            return;
        }

        var Popup = new UiPopupMenuWidget(RetainedItems, "contextMenu");
        ActivePopups[HostId] = new ActiveRetainedPopup(TargetHost, Popup);
        Popup.Dismissed += () => HandleRetainedPopupDismissed(HostId, ActiveSession.Token, Popup);

        var Scale = MathF.Max(0.01f, TargetHost.EffectiveScale);
        TargetHost.OpenPopup(Popup, new UiRect(X / Scale, Y / Scale, 0.0f, 0.0f));
        TargetHost.Focus(Popup);
        if (TargetHost.ViewportWidth > 1.0f && TargetHost.ViewportHeight > 1.0f)
        {
            TargetHost.Update(0.0f, TargetHost.ViewportWidth, TargetHost.ViewportHeight);
        }
    }

    private UiPopupMenuItem BuildRetainedMenuItem(string HostId, Session ActiveSession, UiMenuItem Item)
    {
        var HasChildren = Item.Children is { Count: > 0 };
        if (HasChildren)
        {
            var ChildItems = new List<UiPopupMenuItem>(Item.Children!.Count);
            for (var Index = 0; Index < Item.Children.Count; Index++)
            {
                ChildItems.Add(BuildRetainedMenuItem(HostId, ActiveSession, Item.Children[Index]));
            }
            return new UiPopupMenuItem(
                Item.Label,
                OnInvoke: null,
                Enabled: Item.Enabled,
                IsSeparator: false,
                Shortcut: null,
                Children: ChildItems,
                Checked: Item.Checked == true,
                IsSectionHeader: false,
                Id: Item.Id,
                Action: null);
        }

        var CommandPrefix = "context-command-";
        var CommandId = Item.Id.StartsWith(CommandPrefix, StringComparison.Ordinal)
            ? Item.Id[CommandPrefix.Length..]
            : string.Empty;
        return new UiPopupMenuItem(
            Item.Label,
            OnInvoke: Item.Enabled
                ? () => ExecuteRetainedCommand(HostId, ActiveSession, CommandId)
                : null,
            Enabled: Item.Enabled,
            IsSeparator: false,
            Shortcut: null,
            Children: null,
            Checked: Item.Checked == true,
            IsSectionHeader: false,
            Id: Item.Id,
            Action: Item.Enabled ? Item.Action : null);
    }

    private void HandleRetainedPopupDismissed(string HostId, string Token, UiPopupMenuWidget Popup)
    {
        ActiveRetainedPopup? Active;
        if (ActivePopups.TryGetValue(HostId, out Active) && ReferenceEquals(Active.Popup, Popup))
        {
            ActivePopups.Remove(HostId);
        }
        Session? Current;
        if (Sessions.TryGetValue(HostId, out Current) && Current.Token == Token)
        {
            Sessions.Remove(HostId);
            Revision++;
        }
    }

    private void ExecuteRetainedCommand(string HostId, Session ActiveSession, string CommandId)
    {
        Close(HostId);
        CommandBinding? Binding;
        var HasCommand = ActiveSession.Commands.TryGetValue(CommandId, out Binding);
        if (!ActiveSession.IsValid() || !HasCommand || Binding is null)
        {
            ActiveSession.Context.SetStatus("Context menu target is no longer available");
            return;
        }
        EditorCommand? Current;
        var Registered = Binding.Registry.TryGet(CommandId, out Current);
        if (!Registered || !ReferenceEquals(Binding.Command, Current))
        {
            ActiveSession.Context.SetStatus("Context menu target is no longer available");
            return;
        }
        if (!Binding.Registry.CanExecute(Binding.Command, ActiveSession.Context))
        {
            return;
        }
        Binding.Registry.TryExecute("editor.command:" + Binding.Command.Id, ActiveSession.Context);
    }

    internal bool TryHandleAction(string HostId, string Action)
    {
        const string ClosedPrefix = "editor.menu-closed:";
        if (Action.StartsWith(ClosedPrefix, StringComparison.Ordinal))
        {
            var HasSession = Sessions.TryGetValue(HostId, out var Closed);
            if (HasSession && Closed!.Token == Action[ClosedPrefix.Length..])
            {
                Close(HostId);
            }
            return true;
        }
        const string Prefix = "editor.menu:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var Parts = Action[Prefix.Length..].Split(':', 2);
        var Found = Sessions.TryGetValue(HostId, out var Session);
        if (!Found || Parts.Length != 2 || Session!.Token != Parts[0])
        {
            return true;
        }
        var HasCommand = Session.Commands.TryGetValue(Parts[1], out var Binding);
        if (!Session.IsValid() || !HasCommand)
        {
            Close(HostId);
            Session.Context.SetStatus("Context menu target is no longer available");
            return true;
        }
        var Registered = Binding!.Registry.TryGet(Parts[1], out var Current);
        if (!Registered || !ReferenceEquals(Binding.Command, Current))
        {
            Close(HostId);
            Session.Context.SetStatus("Context menu target is no longer available");
            return true;
        }
        if (!Binding.Registry.CanExecute(Binding.Command, Session.Context))
        {
            return true;
        }
        Close(HostId);
        Binding.Registry.TryExecute("editor.command:" + Binding.Command.Id, Session.Context);
        return true;
    }

    internal JsonObject Describe()
    {
        PruneClosedPopups();
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["stateRevision"] = Revision,
            ["sessions"] = new JsonArray(Sessions.OrderBy(Pair => Pair.Key, StringComparer.Ordinal)
                .Select(Pair => (JsonNode)new JsonObject
                {
                    ["hostId"] = Pair.Key,
                    ["sessionId"] = Pair.Value.Token,
                    ["paneId"] = Pair.Value.Context.ContentPaneId,
                    ["targetId"] = Pair.Value.Context.Selection.Id,
                    ["targetKind"] = Pair.Value.Context.Selection.Kind.ToString(),
                    ["targetPath"] = Pair.Value.Context.Selection.Path,
                    ["commands"] = new JsonArray(Pair.Value.Commands.Keys
                        .Select(Id => (JsonNode?)JsonValue.Create(Id)).ToArray()),
                }).ToArray()),
        };
    }

    internal void Close(string HostId)
    {
        ActiveRetainedPopup? Active;
        if (ActivePopups.Remove(HostId, out Active) && Active is not null)
        {
            if (ReferenceEquals(Active.Host.ActivePopup, Active.Popup))
            {
                Active.Host.ClosePopup();
                if (Active.Host.ViewportWidth > 1.0f && Active.Host.ViewportHeight > 1.0f)
                {
                    Active.Host.Update(0.0f, Active.Host.ViewportWidth, Active.Host.ViewportHeight);
                }
            }
        }
        if (Sessions.Remove(HostId))
        {
            Revision++;
            if (!NativeUiBridge.HasWindowShellApi)
            {
                Native.SetHostMarkup(HostId, "contextMenu", string.Empty);
                if (!Native.HasHostMarkup && HostId == "main")
                {
                    Native.SetUiMarkup("contextMenu", string.Empty);
                    Native.SetUiProperty("contextMenu", "display", "none");
                }
            }
        }
    }

    internal void Clear()
    {
        foreach (var HostId in Sessions.Keys.ToArray())
        {
            Close(HostId);
        }
    }

    internal void ClosePane(string PaneId)
    {
        foreach (var HostId in Sessions.Where(Pair => Pair.Value.Context.ContentPaneId == PaneId)
            .Select(Pair => Pair.Key).ToArray())
        {
            Close(HostId);
        }
    }
}
