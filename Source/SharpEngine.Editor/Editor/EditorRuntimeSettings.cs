using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Settings;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string EngineSettingsHostId = "settings.engine";
    private const string ProjectSettingsHostId = "settings.project";
    private const string EngineSettingsSlotId = "standalone.settings.engine";
    private const string ProjectSettingsSlotId = "standalone.settings.project";
    private const string EngineSettingsElementId = "standaloneCanvas-settings-engine";
    private const string ProjectSettingsElementId = "standaloneCanvas-settings-project";
    private readonly List<IDisposable> SettingsShortcutRegistrations = new();

    private const float SettingsValueColumnX = 180.0f;
    private const float SettingsLabelGap = 6.0f;
    private const float SettingsGroupCardPaddingLeft = 8.0f;
    private const float SettingsGroupChildrenIndent = 4.0f;
    private const float SettingsItemCardPaddingLeft = 6.0f;
    private const float SettingsRowHeight = 24.0f;
    private const float SettingsSidebarWidth = 192.0f;

    private static readonly UiColor SettingsSidebarBackgroundColor = new(28, 33, 40, 255);
    private static readonly UiColor SettingsGroupBackgroundColor = new(32, 37, 46, 255);
    private static readonly UiColor SettingsGroupBorderColor = new(49, 57, 71, 255);
    private static readonly UiColor SettingsItemBackgroundColor = new(27, 32, 40, 255);
    private static readonly UiColor SettingsItemBorderColor = new(44, 51, 64, 255);
    private static readonly UiColor SettingsAxisRedColor = new(224, 90, 90, 255);
    private static readonly UiColor SettingsAxisGreenColor = new(90, 196, 110, 255);
    private static readonly UiColor SettingsAxisBlueColor = new(90, 155, 224, 255);
    private static readonly UiColor SettingsAxisAlphaColor = new(212, 164, 85, 255);

    private static readonly UiInteractiveStyle SettingsFieldInputStyle = new()
    {
        StyleId = "settings.input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsCompactAxisInputStyle = new()
    {
        StyleId = "settings.vector-input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(4.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsCheckBoxStyle = new()
    {
        StyleId = "settings.checkbox",
        TargetKind = "CheckBox",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 37, 46, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Checked = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.AccentMutedColor),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.All(2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsColorPickerStyle = new()
    {
        StyleId = "settings.color-picker",
        TargetKind = "ColorPicker",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(29, 34, 42, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(24, 29, 36, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsToggleHeaderButtonStyle = new()
    {
        StyleId = "settings.section-toggle",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 45, 56, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(49, 57, 71, 255)),
            BorderColor = new UiColor(76, 90, 112, 255),
            TextColor = new UiColor(244, 248, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(35, 41, 51, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(244, 248, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsSidebarPageButtonStyle = new()
    {
        StyleId = "settings.sidebar-page",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 40, 255)),
            BorderColor = new UiColor(28, 33, 40, 255),
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(42, 51, 62, 255)),
            BorderColor = new UiColor(58, 70, 86, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(36, 44, 54, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 40, 255)),
            BorderColor = new UiColor(28, 33, 40, 255),
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(9.0f, 4.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsSidebarSelectedPageButtonStyle = new()
    {
        StyleId = "settings.sidebar-page-selected",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.AccentMutedColor),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(55, 108, 162, 255)),
            BorderColor = new UiColor(96, 165, 255, 255),
            TextColor = new UiColor(248, 252, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(36, 74, 112, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.AccentMutedColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(9.0f, 4.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle SettingsSmallNeutralButtonStyle = CreateSettingsCompactButtonStyle(
        new UiColor(46, 52, 62, 255),
        new UiColor(64, 73, 86, 255),
        AssetEditorRetainedUi.TextPrimaryColor,
        new UiColor(58, 66, 80, 255),
        new UiColor(92, 110, 134, 255),
        new UiColor(39, 46, 56, 255));

    private static readonly UiInteractiveStyle SettingsSmallAccentButtonStyle = CreateSettingsCompactButtonStyle(
        AssetEditorRetainedUi.AccentMutedColor,
        AssetEditorRetainedUi.AccentColor,
        new UiColor(240, 246, 255, 255),
        new UiColor(55, 108, 162, 255),
        new UiColor(96, 165, 255, 255),
        new UiColor(36, 74, 112, 255));

    private static readonly UiInteractiveStyle SettingsSmallDangerButtonStyle = CreateSettingsCompactButtonStyle(
        new UiColor(88, 38, 42, 255),
        AssetEditorRetainedUi.DangerColor,
        new UiColor(255, 224, 226, 255),
        new UiColor(112, 46, 52, 255),
        new UiColor(235, 104, 100, 255),
        new UiColor(72, 30, 34, 255));

    private DevelopmentSettingsRegistry? _developmentSettings;
    private readonly Dictionary<SettingsScope, string> _activeSettingsPages = new();
    private readonly Dictionary<SettingsScope, string> SettingsFeedbackOverrides = new();
    private StandaloneRetainedWindowHost? EngineSettingsWindowHost;
    private StandaloneRetainedWindowHost? ProjectSettingsWindowHost;
    private long _nextSettingsDiskCheck;
    private ulong SettingsInspectorRevision = 1;
    private ulong SettingsViewRevision = 1;
    private SettingsPropertyTreeSource? SettingsTreeSource;

    public string DescribeSettingsJson()
    {
        if (_developmentSettings is null)
        {
            return "{\"schemaVersion\":1,\"pages\":[]}";
        }
        return _developmentSettings.Describe()
            .ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
            {
                WriteIndented = true,
            });
    }

    internal void RegisterProjectSettingsAssembly(Assembly AssemblyValue)
    {
        var Registry = _developmentSettings ??
            throw new InvalidOperationException("Development Settings are not initialized");
        Registry.RegisterAssembly(AssemblyValue, SettingsScope.Project);
        EnsureActiveSettingsPage(SettingsScope.Project);
        SettingsViewRevision++;
        RefreshSettingsWindow(SettingsScope.Project);
    }

    private void InitializeDevelopmentSettings()
    {
        _developmentSettings = new DevelopmentSettingsRegistry(_projectRoot, _engineRoot);
        try
        {
            _developmentSettings.RegisterAssembly(typeof(EditorRuntime).Assembly,
                SettingsScope.Engine);
            ImportLegacyNavigationSettings();
        }
        catch
        {
            _developmentSettings.Dispose();
            _developmentSettings = null;
            throw;
        }
        EnsureActiveSettingsPage(SettingsScope.Engine);
    }

    private void UpdateSettingsWindows(float DeltaSeconds)
    {
        EngineSettingsWindowHost?.Update(DeltaSeconds);
        ProjectSettingsWindowHost?.Update(DeltaSeconds);
    }

    private void PollDevelopmentSettings()
    {
        var Now = Environment.TickCount64;
        if (Now < _nextSettingsDiskCheck)
        {
            return;
        }
        _nextSettingsDiskCheck = Now + 1000;
        if (_developmentSettings?.ReloadChangedFiles() != true)
        {
            return;
        }
        SettingsInspectorRevision++;
        RefreshSettingsUi();
    }

    private void ImportLegacyNavigationSettings()
    {
        var Page = _developmentSettings!.Find(SettingsScope.Engine, "sharpengine.editor-navigation")!;
        if (Page.Path is not null && File.Exists(Page.Path))
        {
            return;
        }
        var LegacyPath = Path.Combine(_projectRoot ?? _engineRoot, "Saved", "Config", "EngineSettings.json");
        if (!File.Exists(LegacyPath))
        {
            return;
        }
        using var Legacy = JsonDocument.Parse(File.ReadAllText(LegacyPath));
        var Data = Legacy.RootElement;
        if (Data.GetProperty("schemaVersion").GetInt32() != 1 ||
            Data.EnumerateObject().Any(Property => Property.Name is not ("schemaVersion" or "invertYAxis")))
        {
            throw new InvalidDataException($"Unsupported legacy settings: {LegacyPath}");
        }
        var Applied = _developmentSettings.TrySet(
            SettingsScope.Engine,
            Page.Attribute.Id,
            "invertYAxis",
            Data.GetProperty("invertYAxis").GetBoolean() ? "true" : "false",
            out var Error);
        if (!Applied)
        {
            throw new InvalidDataException(Error);
        }
        // Leave the original preference file untouched. Explicit Save creates the new document.
    }

    private bool ConfirmDevelopmentSettingsClose()
    {
        var DirtyPages = _developmentSettings?.Descriptors.Where(Page => Page.IsDirty) ?? [];
        foreach (var Page in DirtyPages)
        {
            var Choice = NativeEngineApi.PromptUnsavedWorld(_windowHandle,
                $"{ScopeTitle(Page.Attribute.Scope)} / {Page.DisplayName}");
            if (Choice == UnsavedWorldChoice.Cancel)
            {
                return false;
            }
            if (Choice == UnsavedWorldChoice.Save)
            {
                var Saved = _developmentSettings!.Save(Page.Attribute.Scope, Page.Attribute.Id, out var Error);
                if (!Saved)
                {
                    SettingsFeedbackOverrides[Page.Attribute.Scope] = Error;
                    SettingsViewRevision++;
                    OpenSettingsWindow(Page.Attribute.Scope);
                    RefreshSettingsWindow(Page.Attribute.Scope, Force: true);
                    SetStatus($"Settings could not be saved: {Error}");
                    return false;
                }
            }
        }
        return true;
    }

    private void ShutdownDevelopmentSettings()
    {
        DisposeSettingsShortcuts();
        EngineSettingsWindowHost?.Dispose();
        EngineSettingsWindowHost = null;
        ProjectSettingsWindowHost?.Dispose();
        ProjectSettingsWindowHost = null;
        _activeSettingsPages.Clear();
        SettingsFeedbackOverrides.Clear();
        SettingsValueEditing.Clear();
        SettingsValuePointerCommit.Clear();
        SettingsCollectionRefreshPending.Clear();
        SettingsMapOrders.Clear();
        SettingsMapExpanded.Clear();
        CollapsedSettingsStructures.Clear();
        CollapsedSettingCollections.Clear();
        _developmentSettings?.Dispose();
        _developmentSettings = null;
    }

    private bool HandleDevelopmentSettingsAction(string HostId, string Action)
    {
        if (HandleSettingsStructureAction(Action))
        {
            return true;
        }
        if (HandleSettingsCollectionAction(Action))
        {
            return true;
        }
        var IsClosedScope = TryScopeFromHost(HostId, out var ClosedScope);
        if (Action == "window.closed" && IsClosedScope)
        {
            var ClosedHost = ClosedScope == SettingsScope.Engine
                ? EngineSettingsWindowHost
                : ProjectSettingsWindowHost;
            ClosedHost?.Close(DestroyNativeWindow: true);
            SettingsValueEditing.Remove(ClosedScope);
            SettingsValuePointerCommit.Remove(ClosedScope);
            SettingsCollectionRefreshPending.Remove(ClosedScope);
            SetStatus($"{ScopeTitle(ClosedScope)} closed");
            return true;
        }
        if (Action == "editor.engine-settings")
        {
            OpenSettingsWindow(SettingsScope.Engine);
            return true;
        }
        if (Action == "editor.project-settings")
        {
            OpenSettingsWindow(SettingsScope.Project);
            return true;
        }
        const string PagePrefix = "editor.settings-page:";
        if (Action.StartsWith(PagePrefix, StringComparison.Ordinal))
        {
            var Parts = Action[PagePrefix.Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                var ParsedScope = TryScope(Parts[0], out var Scope);
                if (ParsedScope && _developmentSettings?.Find(Scope, Parts[1]) is not null)
                {
                    _activeSettingsPages[Scope] = Parts[1];
                    SettingsFeedbackOverrides.Remove(Scope);
                    SettingsViewRevision++;
                    RefreshSettingsWindow(Scope);
                }
            }
            return true;
        }
        const string ChangePrefix = "editor.settings-change:";
        if (Action.StartsWith(ChangePrefix, StringComparison.Ordinal))
        {
            var Parts = Action[ChangePrefix.Length..].Split(':', 4);
            if (Parts.Length == 4)
            {
                var ParsedScope = TryScope(Parts[0], out var Scope);
                if (ParsedScope)
                {
                    ApplySettingsEdit(Scope, Parts[1], Parts[2], Parts[3]);
                }
            }
            return true;
        }
        foreach (var Operation in new[] { "save", "revert", "undo", "redo" })
        {
            var Prefix = $"editor.settings-{Operation}:";
            if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }
            var Parts = Action[Prefix.Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                var ParsedScope = TryScope(Parts[0], out var Scope);
                if (ParsedScope)
                {
                    ApplySettingsOperation(Scope, Parts[1], Operation);
                }
            }
            return true;
        }
        if (TryHandleSettingsExtensionAction(HostId, Action))
        {
            return true;
        }
        return false;
    }

    private StandaloneRetainedWindowHost GetOrCreateSettingsWindowHost(SettingsScope Scope)
    {
        if (Scope == SettingsScope.Engine)
        {
            EngineSettingsWindowHost ??= new StandaloneRetainedWindowHost(
                this,
                EngineSettingsHostId,
                EngineSettingsSlotId,
                EngineSettingsElementId,
                () => BuildSettingsSignature(SettingsScope.Engine),
                Host => RebuildSettingsRoot(Host, SettingsScope.Engine));
            return EngineSettingsWindowHost;
        }
        ProjectSettingsWindowHost ??= new StandaloneRetainedWindowHost(
            this,
            ProjectSettingsHostId,
            ProjectSettingsSlotId,
            ProjectSettingsElementId,
            () => BuildSettingsSignature(SettingsScope.Project),
            Host => RebuildSettingsRoot(Host, SettingsScope.Project));
        return ProjectSettingsWindowHost;
    }

    private void OpenSettingsWindow(SettingsScope Scope)
    {
        EnsureActiveSettingsPage(Scope);
        var WindowHost = GetOrCreateSettingsWindowHost(Scope);
        if (!WindowHost.Open(ScopeTitle(Scope)))
        {
            SetStatus($"{ScopeTitle(Scope)} requires the document UI host");
            return;
        }
        SetStatus($"Opened {ScopeTitle(Scope)}");
    }

    private void RefreshSettingsWindow(SettingsScope Scope, bool Force = false)
    {
        EnsureActiveSettingsPage(Scope);
        var WindowHost = Scope == SettingsScope.Engine
            ? EngineSettingsWindowHost
            : ProjectSettingsWindowHost;
        if (WindowHost is null)
        {
            return;
        }
        if (WindowHost.IsOpen)
        {
            WindowHost.Sync(Force: true);
            WindowHost.Update(0.0f);
        }
        else if (Force)
        {
            WindowHost.Sync(Force: true);
            WindowHost.EnsureHeadlessLayout();
        }
        else
        {
            WindowHost.EnsureHeadlessLayout();
        }
    }

    internal string BuildSettingsMarkup(SettingsScope Scope)
    {
        EnsureActiveSettingsPage(Scope);
        var WindowHost = GetOrCreateSettingsWindowHost(Scope);
        WindowHost.EnsureHeadlessLayout();
        return WindowHost.ViewportMarkup;
    }

    internal UiHost GetSettingsUiHost(SettingsScope Scope)
    {
        EnsureActiveSettingsPage(Scope);
        var WindowHost = GetOrCreateSettingsWindowHost(Scope);
        WindowHost.EnsureHeadlessLayout();
        return WindowHost.Host;
    }

    private string BuildSettingsSignature(SettingsScope Scope)
    {
        var Builder = new StringBuilder();
        Builder.Append(SettingsInspectorRevision).Append('|')
            .Append(SettingsViewRevision).Append('|');
        var HasActive = _activeSettingsPages.TryGetValue(Scope, out var ActiveId);
        Builder.Append(HasActive ? ActiveId : string.Empty).Append('|');
        var HasFeedback = SettingsFeedbackOverrides.TryGetValue(Scope, out var FeedbackOverride);
        Builder.Append(HasFeedback ? FeedbackOverride : string.Empty);
        if (_developmentSettings is not null)
        {
            foreach (var Page in _developmentSettings.Descriptors)
            {
                if (Page.Attribute.Scope != Scope)
                {
                    continue;
                }
                Builder.Append('|')
                    .Append(Page.Attribute.Id).Append(':')
                    .Append(Page.Revision).Append(':')
                    .Append(Page.IsDirty ? '1' : '0').Append(':')
                    .Append(Page.Undo.Count).Append(':')
                    .Append(Page.Redo.Count).Append(':')
                    .Append(Page.Path is not null ? '1' : '0').Append(':')
                    .Append(Page.Diagnostic ?? string.Empty);
            }
        }
        return Builder.ToString();
    }

    private void RebuildSettingsRoot(UiHost Host, SettingsScope Scope)
    {
        EnsureActiveSettingsPage(Scope);
        var Pages = _developmentSettings?.Descriptors
            .Where(Value => Value.Attribute.Scope == Scope)
            .ToArray() ?? Array.Empty<DevelopmentSettingsDescriptor>();

        var Root = new PanelWidget
        {
            Id = "settings-window-" + ScopeToken(Scope),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var ShellRow = new HorizontalStackWidget
        {
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        ShellRow.AddChild(BuildSettingsSidebarWidget(Scope, Pages));

        ShellRow.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(1.0f),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        });

        var HasActive = _activeSettingsPages.TryGetValue(Scope, out var ActiveId);
        var Selected = HasActive
            ? Pages.FirstOrDefault(Page => Page.Attribute.Id == ActiveId)
            : null;
        ShellRow.AddChild(BuildSettingsContentColumnWidget(Scope, Selected));

        Root.AddChild(ShellRow);
        Host.Root = Root;
    }

    private PanelWidget BuildSettingsSidebarWidget(
        SettingsScope Scope,
        DevelopmentSettingsDescriptor[] Pages)
    {
        var Sidebar = new PanelWidget
        {
            Id = "settings-sidebar",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(SettingsSidebarWidth),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SettingsSidebarBackgroundColor,
                Padding = new UiThickness(8.0f, 10.0f, 8.0f, 10.0f),
            },
        };

        var SidebarStack = new VerticalStackWidget
        {
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        SidebarStack.AddChild(new TextWidget
        {
            Text = ScopeTitle(Scope),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 14.0f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                Padding = UiThickness.Symmetric(6.0f, 0.0f),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        SidebarStack.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        });

        string? Category = null;
        var HasActive = _activeSettingsPages.TryGetValue(Scope, out var ActiveId);
        for (var Index = 0; Index < Pages.Length; Index++)
        {
            var Page = Pages[Index];
            if (!string.Equals(Category, Page.Category, StringComparison.Ordinal))
            {
                Category = Page.Category;
                SidebarStack.AddChild(new TextWidget
                {
                    Text = Category.ToUpperInvariant(),
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(22.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 10.0f,
                        TextColor = AssetEditorRetainedUi.TextMutedColor,
                        Padding = new UiThickness(6.0f, 6.0f, 4.0f, 2.0f),
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
            }

            var IsActive = HasActive && ActiveId == Page.Attribute.Id;
            var PageAction = $"editor.settings-page:{ScopeToken(Scope)}:{Page.Attribute.Id}";
            var PageButton = new ButtonWidget
            {
                Id = $"settings-page-{ScopeToken(Scope)}-{Page.Attribute.Id}",
                Text = Page.IsDirty ? $"{Page.DisplayName} *" : Page.DisplayName,
                IsSelected = IsActive,
                Enabled = true,
                Focusable = true,
                ActionName = PageAction,
                Style = IsActive
                    ? SettingsSidebarSelectedPageButtonStyle
                    : SettingsSidebarPageButtonStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(28.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextAlignment = UiTextAlignment.Left,
                },
            };
            var BoundScopeHost = ScopeHost(Scope);
            var BoundAction = PageAction;
            PageButton.Clicked += () =>
            {
                HandleDevelopmentSettingsAction(BoundScopeHost, BoundAction);
            };
            SidebarStack.AddChild(PageButton);
        }

        Sidebar.AddChild(SidebarStack);
        return Sidebar;
    }

    private VerticalStackWidget BuildSettingsContentColumnWidget(
        SettingsScope Scope,
        DevelopmentSettingsDescriptor? Selected)
    {
        var Column = new VerticalStackWidget
        {
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        if (Selected is null)
        {
            var EmptyPanel = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                    Padding = UiThickness.All(20.0f),
                },
            };
            EmptyPanel.AddChild(new TextWidget
            {
                Text = Scope == SettingsScope.Engine
                    ? "No engine settings are registered."
                    : "No project settings are registered.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            Column.AddChild(EmptyPanel);
            return Column;
        }

        Column.AddChild(BuildSettingsHeaderWidget(Selected));

        Column.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        });

        var FieldsScroll = new ScrollViewWidget
        {
            Id = "settings-fields",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 40.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var FieldsContent = new VerticalStackWidget
        {
            Padding = new UiThickness(12.0f, 10.0f, 12.0f, 10.0f),
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        AppendSettingsFieldsWidgets(FieldsContent, Selected, Selected.Current, Selected.Fields, string.Empty, 0.0f);
        FieldsScroll.AddChild(FieldsContent);
        Column.AddChild(FieldsScroll);

        Column.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        });

        Column.AddChild(BuildSettingsFooterWidget(Scope, Selected));
        return Column;
    }

    private PanelWidget BuildSettingsHeaderWidget(DevelopmentSettingsDescriptor Descriptor)
    {
        var Scope = Descriptor.Attribute.Scope;
        var PageId = Descriptor.Attribute.Id;
        var Prefix = $"{ScopeToken(Scope)}:{PageId}";

        var Header = new PanelWidget
        {
            Id = "settings-header",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = new UiThickness(14.0f, 10.0f, 14.0f, 10.0f),
            },
        };

        var HeaderRow = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var TitleColumn = new VerticalStackWidget
        {
            Gap = 2.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        };

        TitleColumn.AddChild(new TextWidget
        {
            Text = Descriptor.DisplayName,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 14.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        TitleColumn.AddChild(new TextWidget
        {
            Text = $"{PageId} @ {Descriptor.Attribute.SchemaVersion}",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(15.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        HeaderRow.AddChild(TitleColumn);
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "settings-undo",
            "Undo",
            () => ApplySettingsOperation(Scope, PageId, "undo"),
            Enabled: Descriptor.Undo.Count > 0,
            ActionName: $"editor.settings-undo:{Prefix}"));
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "settings-redo",
            "Redo",
            () => ApplySettingsOperation(Scope, PageId, "redo"),
            Enabled: Descriptor.Redo.Count > 0,
            ActionName: $"editor.settings-redo:{Prefix}"));
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "settings-revert",
            "Revert",
            () => ApplySettingsOperation(Scope, PageId, "revert"),
            Enabled: Descriptor.IsDirty,
            ActionName: $"editor.settings-revert:{Prefix}"));
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "settings-save",
            "Save",
            () => ApplySettingsOperation(Scope, PageId, "save"),
            Enabled: Descriptor.IsDirty && Descriptor.Path is not null,
            Accent: true,
            ActionName: $"editor.settings-save:{Prefix}"));

        Header.AddChild(HeaderRow);
        return Header;
    }

    private PanelWidget BuildSettingsFooterWidget(
        SettingsScope Scope,
        DevelopmentSettingsDescriptor Descriptor)
    {
        var HasOverride = SettingsFeedbackOverrides.TryGetValue(Scope, out var OverrideMessage);
        var Feedback = HasOverride && !string.IsNullOrEmpty(OverrideMessage)
            ? OverrideMessage
            : Descriptor.Diagnostic ?? (Descriptor.IsDirty ? "Unsaved changes" : "Saved");
        var FeedbackColor = HasOverride || Descriptor.Diagnostic is not null
            ? AssetEditorRetainedUi.DangerColor
            : Descriptor.IsDirty
                ? AssetEditorRetainedUi.WarningColor
                : AssetEditorRetainedUi.TextMutedColor;

        var Footer = new PanelWidget
        {
            Id = "settings-footer",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                Padding = new UiThickness(14.0f, 0.0f, 14.0f, 0.0f),
            },
        };

        Footer.AddChild(new TextWidget
        {
            Id = "settings-feedback",
            Text = Feedback,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.5f,
                TextColor = FeedbackColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        return Footer;
    }

    private void AppendSettingsFieldsWidgets(
        VerticalStackWidget Container,
        DevelopmentSettingsDescriptor Descriptor,
        object Owner,
        IReadOnlyList<DevelopmentSettingField> Fields,
        string ParentPath,
        float CumulativeLeftInset)
    {
        for (var Index = 0; Index < Fields.Count; Index++)
        {
            Container.AddChild(BuildSingleSettingFieldWidget(
                Descriptor,
                Owner,
                Fields[Index],
                ParentPath,
                CumulativeLeftInset));
        }
    }

    private UiWidget BuildSingleSettingFieldWidget(
        DevelopmentSettingsDescriptor Descriptor,
        object Owner,
        DevelopmentSettingField Field,
        string ParentPath,
        float CumulativeLeftInset)
    {
        var Path = ParentPath.Length == 0
            ? Field.Attribute.Id
            : ParentPath + "/" + Field.Attribute.Id;
        var Value = Field.Property.GetValue(Owner);
        var PropertyType = Field.Property.PropertyType;
        var Type = Nullable.GetUnderlyingType(PropertyType) ?? PropertyType;
        var Label = string.IsNullOrWhiteSpace(Field.Attribute.DisplayName)
            ? Field.Property.Name
            : Field.Attribute.DisplayName!;
        var Description = Field.Attribute.Description;

        if (IsSettingsNumericType(Type))
        {
            var NumericValue = JsonNode.Parse(_developmentSettings!.EditorValue(Type, Value));
            if (NumericValue is not null)
            {
                return BuildSettingsNumericValueWidget(
                    Descriptor,
                    Path,
                    Array.Empty<string>(),
                    Label,
                    Type,
                    NumericValue,
                    NumericValue,
                    "setting-" + Path,
                    CumulativeLeftInset,
                    Description);
            }
        }
        if (MapEditing.ValueType(Type) is not null)
        {
            var SerializedValue = JsonNode.Parse(_developmentSettings!.EditorValue(Type, Value));
            return BuildSettingsMapWidget(
                Descriptor,
                Path,
                Label,
                Type,
                SerializedValue,
                SerializedValue,
                Array.Empty<string>(),
                CumulativeLeftInset);
        }
        if (CollectionEditing.ElementType(Type) is not null)
        {
            var SerializedValue = JsonNode.Parse(_developmentSettings!.EditorValue(Type, Value));
            return BuildSettingsCollectionWidget(
                Descriptor,
                Path,
                Label,
                Type,
                SerializedValue,
                SerializedValue,
                Array.Empty<string>(),
                CumulativeLeftInset);
        }
        if (IsSettingsObject(Type) && Value is not null)
        {
            return BuildSettingsStructureWidget(
                Descriptor,
                Path,
                Array.Empty<string>(),
                Label,
                CumulativeLeftInset,
                (MembersStack, ChildLeftInset) =>
                {
                    AppendSettingsFieldsWidgets(
                        MembersStack,
                        Descriptor,
                        Value,
                        GetSettingFields(Type),
                        Path,
                        ChildLeftInset);
                });
        }

        var Scope = Descriptor.Attribute.Scope;
        var PageId = Descriptor.Attribute.Id;
        var Action = $"editor.settings-change:{ScopeToken(Scope)}:{PageId}:{Path}:";
        var FieldId = "setting-" + Path;

        if (Type == typeof(bool) && Nullable.GetUnderlyingType(PropertyType) is null)
        {
            var Enabled = Value is true;
            var CheckBox = new CheckBoxWidget
            {
                Id = FieldId,
                Checked = Enabled,
                Enabled = true,
                Focusable = true,
                ActionName = Action + (Enabled ? "false" : "true"),
                Style = SettingsCheckBoxStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            CheckBox.CheckedChanged += NextChecked =>
            {
                ApplySettingsEdit(Scope, PageId, Path, NextChecked ? "true" : "false");
            };
            var CheckWrapper = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(SettingsRowHeight),
                },
            };
            CheckWrapper.AddChild(CheckBox);
            return CreateSettingsAlignedFieldRow(Label, CheckWrapper, CumulativeLeftInset, Description);
        }

        if (Type.IsEnum && Nullable.GetUnderlyingType(PropertyType) is null)
        {
            var Names = Enum.GetNames(Type);
            var Current = Value?.ToString() ?? Names[0];
            var Options = new UiSelectOption[Names.Length];
            for (var Index = 0; Index < Names.Length; Index++)
            {
                Options[Index] = new UiSelectOption(Names[Index], Names[Index]);
            }
            var Select = new SelectWidget
            {
                Id = FieldId,
                SelectedValue = Current,
                Enabled = true,
                Focusable = true,
                ActionName = Action,
                Style = AssetEditorRetainedUi.SelectControlStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(SettingsRowHeight),
                },
            };
            Select.SetOptions(Options);
            Select.SelectionChanged += NextValue =>
            {
                ApplySettingsEdit(Scope, PageId, Path, NextValue);
            };
            return CreateSettingsAlignedFieldRow(Label, Select, CumulativeLeftInset, Description);
        }

        var TextInput = new TextInputWidget
        {
            Id = FieldId,
            Value = _developmentSettings!.EditorValue(PropertyType, Value),
            ReadOnly = false,
            Enabled = true,
            Focusable = true,
            KeepFocusOnSubmit = true,
            ActionName = Action,
            Style = SettingsFieldInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(SettingsRowHeight),
            },
        };
        TextInput.TextCommitted += Committed =>
        {
            ApplySettingsEdit(Scope, PageId, Path, Committed);
        };
        return CreateSettingsAlignedFieldRow(Label, TextInput, CumulativeLeftInset, Description);
    }

    private UiWidget BuildSettingsJsonValueRowWidget(
        string Label,
        string FieldId,
        Type ValueType,
        JsonNode? Value,
        float CumulativeLeftInset,
        string ValueAction,
        Func<int, string> AxisAction,
        string ColorAction,
        Action<string> DispatchAction,
        string? Description = null,
        bool ReadOnly = false)
    {
        var EffectiveType = Nullable.GetUnderlyingType(ValueType) ?? ValueType;
        if (EffectiveType == typeof(bool))
        {
            var Checked = Value?.GetValue<bool>() == true;
            var EffectiveAction = ReadOnly || ValueAction.Length == 0
                ? string.Empty
                : ValueAction + (!Checked ? "true" : "false");
            var CheckBox = new CheckBoxWidget
            {
                Id = FieldId,
                Checked = Checked,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = EffectiveAction,
                Style = SettingsCheckBoxStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };
            if (!ReadOnly && ValueAction.Length != 0)
            {
                var BoundAction = ValueAction;
                CheckBox.CheckedChanged += NextChecked =>
                {
                    DispatchAction(BoundAction + (NextChecked ? "true" : "false"));
                };
            }
            var CheckWrapper = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(SettingsRowHeight),
                },
            };
            CheckWrapper.AddChild(CheckBox);
            return CreateSettingsAlignedFieldRow(Label, CheckWrapper, CumulativeLeftInset, Description);
        }

        if (EffectiveType.IsEnum)
        {
            var Names = Enum.GetNames(EffectiveType);
            var Options = new UiSelectOption[Names.Length];
            for (var Index = 0; Index < Names.Length; Index++)
            {
                Options[Index] = new UiSelectOption(Names[Index], Names[Index]);
            }
            var Select = new SelectWidget
            {
                Id = FieldId,
                SelectedValue = Value?.GetValue<string>() ?? string.Empty,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = ReadOnly ? string.Empty : ValueAction,
                Style = AssetEditorRetainedUi.SelectControlStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(SettingsRowHeight),
                },
            };
            Select.SetOptions(Options);
            if (!ReadOnly && ValueAction.Length != 0)
            {
                var BoundAction = ValueAction;
                Select.SelectionChanged += NextValue =>
                {
                    DispatchAction(BoundAction + NextValue);
                };
            }
            return CreateSettingsAlignedFieldRow(Label, Select, CumulativeLeftInset, Description);
        }

        if (IsSettingsNumericType(EffectiveType))
        {
            var Axes = MapEditing.ReadAxes(EffectiveType, Value);
            if (Axes is not null)
            {
                var AxisLabels = EffectiveType == typeof(Color)
                    ? "RGBA"
                    : EffectiveType == typeof(Vector2)
                        ? "XY"
                        : EffectiveType == typeof(Vector3)
                            ? "XYZ"
                            : "XYZW";
                var AxisRow = new HorizontalStackWidget
                {
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(SettingsRowHeight),
                    },
                };
                for (var Index = 0; Index < Axes.Length; Index++)
                {
                    var AxisLabel = AxisLabels[Index].ToString();
                    var AxisCommitAction = AxisAction(Index);
                    var Cell = new HorizontalStackWidget
                    {
                        Gap = 0.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(1.0f),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    Cell.AddChild(new TextWidget
                    {
                        Text = AxisLabel,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fixed(14.0f),
                            Height = UiAxisSize.Fill(),
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                            BorderColor = AssetEditorRetainedUi.InputBorderColor,
                            BorderThickness = 1.0f,
                            CornerRadius = 2.0f,
                            FontSize = 10.5f,
                            TextColor = ResolveSettingsAxisColor(AxisLabel, Index),
                            TextAlignment = UiTextAlignment.Center,
                            VerticalAlignment = UiVerticalAlignment.Center,
                        },
                    });
                    var AxisInput = new TextInputWidget
                    {
                        Id = FieldId + "-" + Index.ToString(CultureInfo.InvariantCulture),
                        Value = UiValueEditors.Format(Axes[Index]),
                        ReadOnly = ReadOnly,
                        Enabled = !ReadOnly,
                        Focusable = !ReadOnly,
                        KeepFocusOnSubmit = true,
                        ActionName = ReadOnly ? string.Empty : AxisCommitAction,
                        Style = SettingsCompactAxisInputStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(1.0f),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    if (!ReadOnly && AxisCommitAction.Length != 0)
                    {
                        var BoundAxisAction = AxisCommitAction;
                        AxisInput.TextCommitted += Committed =>
                        {
                            DispatchAction(BoundAxisAction + Committed);
                        };
                    }
                    Cell.AddChild(AxisInput);
                    AxisRow.AddChild(Cell);
                }

                if (EffectiveType == typeof(Color))
                {
                    var ColorStack = new VerticalStackWidget
                    {
                        Gap = 4.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    ColorStack.AddChild(AxisRow);
                    var Picker = new ColorPickerWidget
                    {
                        Id = FieldId + "-0-picker",
                        Color = SettingsToUiColor(Axes[0], Axes[1], Axes[2], Axes[3]),
                        AllowAlpha = true,
                        Enabled = !ReadOnly,
                        Focusable = !ReadOnly,
                        ActionName = ReadOnly ? string.Empty : ColorAction,
                        Style = SettingsColorPickerStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(SettingsRowHeight),
                        },
                    };
                    if (!ReadOnly && ColorAction.Length != 0)
                    {
                        var BoundColorAction = ColorAction;
                        Picker.ColorCommitted += NextColor =>
                        {
                            DispatchAction(BoundColorAction + FormatSettingsColorArray(NextColor));
                        };
                    }
                    ColorStack.AddChild(Picker);
                    return CreateSettingsAlignedFieldRow(Label, ColorStack, CumulativeLeftInset, Description);
                }

                return CreateSettingsAlignedFieldRow(Label, AxisRow, CumulativeLeftInset, Description);
            }
        }

        string TextValue;
        if (EffectiveType == typeof(string) || EffectiveType == typeof(Guid) || EffectiveType == typeof(Uri))
        {
            TextValue = Value?.GetValue<string>() ?? string.Empty;
        }
        else
        {
            TextValue = Value?.ToJsonString() ?? "null";
        }
        var Input = new TextInputWidget
        {
            Id = FieldId,
            Value = TextValue,
            ReadOnly = ReadOnly,
            Enabled = !ReadOnly,
            Focusable = !ReadOnly,
            KeepFocusOnSubmit = true,
            ActionName = ReadOnly ? string.Empty : ValueAction,
            Style = SettingsFieldInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(SettingsRowHeight),
            },
        };
        if (!ReadOnly && ValueAction.Length != 0)
        {
            var BoundAction = ValueAction;
            Input.TextCommitted += Committed =>
            {
                DispatchAction(BoundAction + Committed);
            };
        }
        return CreateSettingsAlignedFieldRow(Label, Input, CumulativeLeftInset, Description);
    }

    private static HorizontalStackWidget CreateSettingsAlignedFieldRow(
        string Label,
        UiWidget Editor,
        float CumulativeLeftInset,
        string? Hint = null)
    {
        var LabelWidth = MathF.Max(60.0f, SettingsValueColumnX - CumulativeLeftInset - SettingsLabelGap);
        var Row = new HorizontalStackWidget
        {
            Gap = SettingsLabelGap,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Row.AddChild(new TextWidget
        {
            Text = Label ?? string.Empty,
            Tooltip = Hint ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(LabelWidth),
                Height = UiAxisSize.Fixed(SettingsRowHeight),
                VerticalAlignment = UiAlignment.Start,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        Row.AddChild(Editor);
        return Row;
    }

    private static ButtonWidget CreateSettingsSectionToggleButton(
        string Id,
        string Label,
        bool Expanded,
        string FoldAction,
        float InnerLeftInset,
        Action OnToggle)
    {
        var ToggleWidth = MathF.Max(80.0f, SettingsValueColumnX - InnerLeftInset - SettingsLabelGap);
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label ?? string.Empty,
            ImageAsset = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
            IsExpanded = Expanded,
            Enabled = true,
            Focusable = true,
            ActionName = FoldAction,
            Style = SettingsToggleHeaderButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(ToggleWidth),
                Height = UiAxisSize.Fixed(SettingsRowHeight),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                TextAlignment = UiTextAlignment.Left,
            },
        };
        Button.Clicked += () =>
        {
            OnToggle();
        };
        return Button;
    }

    private static ButtonWidget CreateSettingsCompactButton(
        string Id,
        string Label,
        Action OnClick,
        bool Enabled,
        string ActionName,
        UiInteractiveStyle Style)
    {
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label,
            Enabled = Enabled,
            Focusable = Enabled,
            ActionName = Enabled ? ActionName : string.Empty,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        if (Enabled)
        {
            Button.Clicked += () =>
            {
                OnClick();
            };
        }
        return Button;
    }

    private static TextWidget CreateSettingsBadgeText(string Text)
    {
        return new TextWidget
        {
            Text = Text,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                BorderColor = AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = UiThickness.Symmetric(6.0f, 1.0f),
                FontSize = 10.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private static TextWidget CreateSettingsMutedNoteText(string Text)
    {
        return new TextWidget
        {
            Text = Text,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private static UiColor ResolveSettingsAxisColor(string AxisLabel, int Index)
    {
        if (AxisLabel == "X" || AxisLabel == "R")
        {
            return SettingsAxisRedColor;
        }
        if (AxisLabel == "Y" || AxisLabel == "G")
        {
            return SettingsAxisGreenColor;
        }
        if (AxisLabel == "Z" || AxisLabel == "B")
        {
            return SettingsAxisBlueColor;
        }
        if (AxisLabel == "W" || AxisLabel == "A")
        {
            return SettingsAxisAlphaColor;
        }
        return Index switch
        {
            0 => SettingsAxisRedColor,
            1 => SettingsAxisGreenColor,
            2 => SettingsAxisBlueColor,
            3 => SettingsAxisAlphaColor,
            _ => AssetEditorRetainedUi.TextMutedColor,
        };
    }

    private static UiColor SettingsToUiColor(float Red, float Green, float Blue, float Alpha)
    {
        return new UiColor(
            (byte)Math.Clamp((int)MathF.Round(Red * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Green * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Blue * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Alpha * 255.0f), 0, 255));
    }

    private static string FormatSettingsColorArray(UiColor ColorValue)
    {
        return "[" +
            (ColorValue.R / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.G / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.B / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "," +
            (ColorValue.A / 255.0f).ToString("0.####", CultureInfo.InvariantCulture) + "]";
    }

    private static UiInteractiveStyle CreateSettingsCompactButtonStyle(
        UiColor NormalBg,
        UiColor NormalBorder,
        UiColor NormalText,
        UiColor HoverBg,
        UiColor HoverBorder,
        UiColor PressedBg)
    {
        return new UiInteractiveStyle
        {
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(NormalBg),
                BorderColor = NormalBorder,
                TextColor = NormalText,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(HoverBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(PressedBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Disabled = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
                BorderColor = AssetEditorRetainedUi.BorderColor,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
            },
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            FontSize = 10.5f,
            Padding = UiThickness.Symmetric(7.0f, 2.0f),
            TransitionSeconds = 0.05f,
        };
    }

    private sealed class SettingsPropertyTreeSource : IPropertyTreeDataSource
    {
        private readonly EditorRuntime Runtime;
        private DevelopmentSettingsDescriptor? CurrentDescriptor;
        private string CachedSourceId = string.Empty;

        public SettingsPropertyTreeSource(EditorRuntime Runtime)
        {
            this.Runtime = Runtime;
        }

        public void Bind(DevelopmentSettingsDescriptor Descriptor)
        {
            CurrentDescriptor = Descriptor;
            CachedSourceId = "settings:" + ScopeToken(Descriptor.Attribute.Scope) + ":" + Descriptor.Attribute.Id;
        }

        public string SourceId
        {
            get
            {
                return CachedSourceId;
            }
        }

        public ulong Revision
        {
            get
            {
                return Runtime.SettingsInspectorRevision;
            }
        }

        public bool IsReadOnly
        {
            get
            {
                return false;
            }
        }

        public object? SchemaStamp
        {
            get
            {
                return CurrentDescriptor;
            }
        }

        public object? AssetStamp
        {
            get
            {
                return null;
            }
        }

        public string ViewStamp
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerPrefix
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerSuffix
        {
            get
            {
                return string.Empty;
            }
        }

        public void OnRebuildStarting()
        {
        }

        public IReadOnlyList<PropertyNodeDescriptor> GetRootProperties()
        {
            if (CurrentDescriptor is null || Runtime._developmentSettings is null)
            {
                return Array.Empty<PropertyNodeDescriptor>();
            }
            var Nodes = new List<PropertyNodeDescriptor>(CurrentDescriptor.Fields.Count);
            for (var Index = 0; Index < CurrentDescriptor.Fields.Count; Index++)
            {
                var Field = CurrentDescriptor.Fields[Index];
                var FieldPath = Field.Attribute.Id;
                var Label = string.IsNullOrWhiteSpace(Field.Attribute.DisplayName)
                    ? Field.Property.Name
                    : Field.Attribute.DisplayName!;
                var PropertyType = Nullable.GetUnderlyingType(Field.Property.PropertyType) ?? Field.Property.PropertyType;
                var Value = Field.Property.GetValue(CurrentDescriptor.Current);
                var Kind = ClassifyKind(PropertyType, Value);
                var ElementId = "setting-" + FieldPath;
                if (Kind == PropertyNodeKind.Collection)
                {
                    ElementId = "setting-collection-" + Uri.EscapeDataString(
                        CurrentDescriptor.Attribute.Scope + ":" + CurrentDescriptor.Attribute.Id + ":" + FieldPath + ":");
                }
                else if (Kind == PropertyNodeKind.Struct)
                {
                    ElementId = "setting-struct-" + Uri.EscapeDataString(
                        CurrentDescriptor.Attribute.Scope + ":" + CurrentDescriptor.Attribute.Id + ":" + FieldPath + ":[]");
                }
                else if (Kind == PropertyNodeKind.Map)
                {
                    ElementId = "setting-map-" + Uri.EscapeDataString(
                        SettingsMapViewId(CurrentDescriptor.Attribute.Scope, CurrentDescriptor.Attribute.Id, FieldPath, Array.Empty<string>()));
                }
                var JsonText = Runtime._developmentSettings.EditorValue(Field.Property.PropertyType, Value);
                JsonNode? JsonValueNode = PropertyType == typeof(string) || PropertyType.IsEnum
                    ? JsonValue.Create(JsonText)
                    : JsonNode.Parse(JsonText);
                var Attributes = Field.Property.GetCustomAttributes(true).OfType<Attribute>().ToArray();
                Nodes.Add(new PropertyNodeDescriptor(
                    CachedSourceId,
                    FieldPath,
                    FieldPath,
                    Label,
                    PropertyType,
                    Kind,
                    ElementId,
                    JsonValueNode,
                    false,
                    Description: Field.Attribute.Description,
                    Attributes: Attributes,
                    Tag: Field));
            }
            return Nodes;
        }

        public string RenderDefaultNode(PropertyNodeDescriptor Node)
        {
            return string.Empty;
        }

        public bool TryHandleDefaultAction(string Action)
        {
            return false;
        }

        private static PropertyNodeKind ClassifyKind(Type PropertyType, object? Value)
        {
            if (PropertyType == typeof(Color))
            {
                return PropertyNodeKind.Color;
            }
            if (IsSettingsNumericType(PropertyType))
            {
                return PropertyNodeKind.Vector;
            }
            if (MapEditing.ValueType(PropertyType) is not null)
            {
                return PropertyNodeKind.Map;
            }
            if (CollectionEditing.ElementType(PropertyType) is not null)
            {
                return PropertyNodeKind.Collection;
            }
            if (IsSettingsObject(PropertyType) && Value is not null)
            {
                return PropertyNodeKind.Struct;
            }
            if (PropertyType == typeof(bool))
            {
                return PropertyNodeKind.Boolean;
            }
            if (PropertyType.IsEnum)
            {
                return PropertyNodeKind.Enum;
            }
            if (PropertyType == typeof(string))
            {
                return PropertyNodeKind.String;
            }
            if ((PropertyType.IsPrimitive && PropertyType != typeof(char)) || PropertyType == typeof(decimal))
            {
                return PropertyNodeKind.Number;
            }
            return PropertyNodeKind.Custom;
        }
    }

    private SettingsPropertyTreeSource PrepareSettingsPropertySource(DevelopmentSettingsDescriptor Descriptor)
    {
        SettingsTreeSource ??= new SettingsPropertyTreeSource(this);
        SettingsTreeSource.Bind(Descriptor);
        return SettingsTreeSource;
    }

    private bool TryHandleSettingsExtensionAction(string HostId, string Action)
    {
        var HasScope = TryScopeFromHost(HostId, out var Scope);
        if (!HasScope || _developmentSettings is null)
        {
            return false;
        }
        var HasPage = _activeSettingsPages.TryGetValue(Scope, out var PageId);
        if (!HasPage || PageId is null)
        {
            return false;
        }
        var Descriptor = _developmentSettings.Find(Scope, PageId);
        if (Descriptor is null)
        {
            return false;
        }
        var Source = PrepareSettingsPropertySource(Descriptor);
        if (!PropertyInspector.TryHandleAction(Source, Action))
        {
            return false;
        }
        SettingsInspectorRevision++;
        RefreshSettingsWindow(Scope);
        return true;
    }

    private void ApplySettingsEdit(
        SettingsScope Scope,
        string Id,
        string Path,
        string Value)
    {
        var Error = "Development Settings are not initialized";
        var Applied = _developmentSettings is not null &&
            _developmentSettings.TrySet(Scope, Id, Path, Value, out Error);
        if (!Applied)
        {
            SettingsFeedbackOverrides[Scope] = Error;
            SettingsViewRevision++;
            RefreshSettingsWindow(Scope);
            SetStatus($"Settings change rejected: {Error}");
            return;
        }
        SettingsFeedbackOverrides.Remove(Scope);
        SettingsInspectorRevision++;
        RefreshSettingsWindow(Scope);
        if (Scope == SettingsScope.Engine)
        {
            // Engine shortcuts and navigation bind the live input context immediately.
            ApplyEngineShortcuts();
            RefreshViewportModeUi();
        }
        MarkExtensionUiDirty();
        SetStatus($"{ScopeTitle(Scope)} changed · {Id}/{Path}");
    }

    private void RegisterSettingsShortcuts()
    {
        DisposeSettingsShortcuts();
        var Input = _inputRuntime;
        if (Input is null)
        {
            return;
        }
        SettingsShortcutRegistrations.Add(Input.BindAction(
            InputRoute.Editor,
            EditorShortcutSettings.SaveActionId,
            EditorShortcutSettings.ScopedPriority,
            Event => HandleSettingsShortcut(Event, "save")));
        SettingsShortcutRegistrations.Add(Input.BindAction(
            InputRoute.Editor,
            EditorShortcutSettings.UndoActionId,
            EditorShortcutSettings.ScopedPriority,
            Event => HandleSettingsShortcut(Event, "undo")));
        SettingsShortcutRegistrations.Add(Input.BindAction(
            InputRoute.Editor,
            EditorShortcutSettings.RedoActionId,
            EditorShortcutSettings.ScopedPriority,
            Event => HandleSettingsShortcut(Event, "redo")));
    }

    private void DisposeSettingsShortcuts()
    {
        for (var Index = SettingsShortcutRegistrations.Count - 1; Index >= 0; Index--)
        {
            SettingsShortcutRegistrations[Index].Dispose();
        }
        SettingsShortcutRegistrations.Clear();
    }

    private bool HandleSettingsShortcut(InputActionEvent Event, string Operation)
    {
        if (Event.Phase != InputActionPhase.Performed)
        {
            return false;
        }
        SettingsScope Scope;
        if (!TryScopeFromHost(Event.HostId, out Scope))
        {
            return false;
        }
        var WindowHost = Scope == SettingsScope.Engine
            ? EngineSettingsWindowHost
            : ProjectSettingsWindowHost;
        if (WindowHost is null || (HasLiveUi && !WindowHost.IsOpen))
        {
            return false;
        }
        EnsureActiveSettingsPage(Scope);
        string? ActivePageId;
        if (!_activeSettingsPages.TryGetValue(Scope, out ActivePageId) || string.IsNullOrWhiteSpace(ActivePageId))
        {
            return true;
        }
        ApplySettingsOperation(Scope, ActivePageId, Operation);
        return true;
    }

    private void ApplySettingsOperation(
        SettingsScope Scope,
        string Id,
        string Operation)
    {
        if (_developmentSettings is null)
        {
            return;
        }
        if (string.Equals(Operation, "save", StringComparison.Ordinal))
        {
            var SettingsHostId = Scope == SettingsScope.Engine
                ? EngineSettingsHostId
                : ProjectSettingsHostId;
            NativeCanvases.CommitFocusedTextInputDrafts(HostId =>
                string.Equals(HostId, SettingsHostId, StringComparison.Ordinal));
        }
        var SaveError = string.Empty;
        bool Success;
        try
        {
            Success = Operation switch
            {
                "save" => _developmentSettings.Save(Scope, Id, out SaveError),
                "revert" => _developmentSettings.Revert(Scope, Id),
                "undo" => _developmentSettings.Undo(Scope, Id),
                "redo" => _developmentSettings.Redo(Scope, Id),
                _ => false,
            };
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or InvalidOperationException or FormatException)
        {
            SettingsFeedbackOverrides[Scope] = Exception.Message;
            SettingsViewRevision++;
            RefreshSettingsWindow(Scope);
            SetStatus($"Settings operation failed: {Exception.Message}");
            return;
        }
        if (Operation == "save" && !Success)
        {
            SettingsFeedbackOverrides[Scope] = SaveError;
            SettingsViewRevision++;
            RefreshSettingsWindow(Scope);
            SetStatus($"Settings could not be saved: {SaveError}");
            return;
        }
        SettingsFeedbackOverrides.Remove(Scope);
        SettingsInspectorRevision++;
        RefreshSettingsWindow(Scope);
        if (Scope == SettingsScope.Engine)
        {
            ApplyEngineShortcuts();
            RefreshViewportModeUi();
        }
        MarkExtensionUiDirty();
        SetStatus(Success
            ? $"{ScopeTitle(Scope)} {Operation} complete"
            : $"Nothing to {Operation} in {ScopeTitle(Scope)}");
    }

    private void EnsureActiveSettingsPage(SettingsScope Scope)
    {
        if (_developmentSettings is null)
        {
            return;
        }
        var HasActive = _activeSettingsPages.TryGetValue(Scope, out var Id);
        if (HasActive && Id is not null && _developmentSettings.Find(Scope, Id) is not null)
        {
            return;
        }
        var First = _developmentSettings.Descriptors.FirstOrDefault(Value =>
            Value.Attribute.Scope == Scope);
        if (First is not null)
        {
            _activeSettingsPages[Scope] = First.Attribute.Id;
        }
        else
        {
            _activeSettingsPages.Remove(Scope);
        }
    }

    private static IReadOnlyList<DevelopmentSettingField> GetSettingFields(Type TypeValue)
    {
        return TypeValue.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(Property => new
            {
                Property = Property,
                Attribute = Property.GetCustomAttribute<SettingAttribute>(inherit: true),
            })
            .Where(Value => Value.Attribute is not null)
            .Select(Value => new DevelopmentSettingField(Value.Property, Value.Attribute!))
            .OrderBy(Value => Value.Attribute.Order)
            .ThenBy(Value => Value.Attribute.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsSettingsObject(Type TypeValue)
    {
        return !TypeValue.IsPrimitive && !TypeValue.IsEnum && TypeValue != typeof(string) &&
            TypeValue != typeof(decimal) && TypeValue != typeof(Guid) &&
            TypeValue != typeof(DateTime) && TypeValue != typeof(DateTimeOffset) &&
            TypeValue != typeof(TimeSpan) && TypeValue != typeof(Uri) &&
            !TypeValue.IsArray && !typeof(System.Collections.IList).IsAssignableFrom(TypeValue) &&
            !typeof(System.Collections.IDictionary).IsAssignableFrom(TypeValue);
    }

    private static string ScopeHost(SettingsScope Scope) { return Scope == SettingsScope.Engine ? EngineSettingsHostId : ProjectSettingsHostId; }
    private static string ScopeTitle(SettingsScope Scope) { return Scope == SettingsScope.Engine ? "Engine Settings" : "Project Settings"; }
    private static string ScopeToken(SettingsScope Scope) { return Scope == SettingsScope.Engine ? "engine" : "project"; }

    private static bool TryScopeFromHost(string HostId, out SettingsScope Scope)
    {
        if (HostId == EngineSettingsHostId)
        {
            Scope = SettingsScope.Engine;
            return true;
        }
        if (HostId == ProjectSettingsHostId)
        {
            Scope = SettingsScope.Project;
            return true;
        }
        Scope = default;
        return false;
    }

    private static bool TryScope(string Value, out SettingsScope Scope)
    {
        if (Value == "engine")
        {
            Scope = SettingsScope.Engine;
            return true;
        }
        if (Value == "project")
        {
            Scope = SettingsScope.Project;
            return true;
        }
        Scope = default;
        return false;
    }
}
