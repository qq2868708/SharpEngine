using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string ContentPacksHost = "content.packs";
    private const string ContentPacksSlotId = "standalone.content.packs";
    private const string ContentPacksElementId = "standaloneCanvas-content-packs";

    private static readonly UiColor ContentPacksTealColor = new UiColor(45, 178, 168, 255);
    private static readonly UiColor ContentPacksTealDarkColor = new UiColor(24, 96, 92, 255);
    private static readonly UiColor ContentPacksTealHoverColor = new UiColor(32, 122, 116, 255);
    private static readonly UiColor ContentPacksTealPressedColor = new UiColor(20, 78, 74, 255);
    private static readonly UiColor ContentPacksTealPillBgColor = new UiColor(20, 68, 66, 255);
    private static readonly UiColor ContentPacksTealPillTextColor = new UiColor(134, 240, 232, 255);
    private static readonly UiColor ContentPacksSlatePillBgColor = new UiColor(42, 48, 58, 255);
    private static readonly UiColor ContentPacksSlatePillBorderColor = new UiColor(64, 73, 86, 255);
    private static readonly UiColor ContentPacksArchiveBgColor = new UiColor(22, 26, 34, 255);
    private static readonly UiColor ContentPacksArchiveBorderColor = new UiColor(45, 53, 66, 255);
    private static readonly UiColor ContentPacksSuccessBgColor = new UiColor(24, 52, 38, 255);
    private static readonly UiColor ContentPacksSuccessTextColor = new UiColor(166, 240, 184, 255);
    private static readonly UiColor ContentPacksErrorBgColor = new UiColor(58, 28, 32, 255);
    private static readonly UiColor ContentPacksErrorTextColor = new UiColor(255, 188, 186, 255);

    private static readonly UiInteractiveStyle ContentPacksInputStyle = new()
    {
        StyleId = "content-packs.input",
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
            BorderColor = ContentPacksTealColor,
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
        Padding = UiThickness.Symmetric(8.0f, 4.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle ContentPacksCheckBoxStyle = new()
    {
        StyleId = "content-packs.checkbox",
        TargetKind = "CheckBox",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 37, 46, 255)),
            BorderColor = ContentPacksTealColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Checked = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(ContentPacksTealDarkColor),
            BorderColor = ContentPacksTealColor,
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

    private static readonly UiInteractiveStyle ContentPacksTealButtonStyle = new()
    {
        StyleId = "content-packs.teal-button",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(ContentPacksTealDarkColor),
            BorderColor = ContentPacksTealColor,
            TextColor = new UiColor(238, 252, 250, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(ContentPacksTealHoverColor),
            BorderColor = new UiColor(92, 212, 202, 255),
            TextColor = new UiColor(248, 255, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(ContentPacksTealPressedColor),
            BorderColor = ContentPacksTealColor,
            TextColor = new UiColor(238, 252, 250, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(12.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private StandaloneRetainedWindowHost? ContentPacksWindow;
    private IReadOnlyList<ContentPackDescriptor> DiscoveredContentPacks = Array.Empty<ContentPackDescriptor>();
    private bool ContentPacksOverwriteExisting;
    private string ContentPacksArchivePath = string.Empty;
    private string ContentPacksFeedback = string.Empty;
    private bool ContentPacksFeedbackIsError;
    private int ContentPacksStructureVersion = 1;
    private TextInputWidget? ContentPacksArchiveInput;
    private CheckBoxWidget? ContentPacksOverwriteCheckBox;
    private TextWidget? ContentPacksFeedbackWidget;

    /// <summary>Installs a built-in content pack by ID or an external .spack/.zip archive into the active project.</summary>
    public ContentPackInstallResult InstallContentPack(string PackIdOrArchivePath, bool OverwriteExisting = false)
    {
        if (Environment.CurrentManagedThreadId != _sourceOwnerThread)
        {
            return new ContentPackInstallResult(
                false,
                PackIdOrArchivePath ?? string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                "Content pack installation must run on the editor thread");
        }
        if (PlayState != EditorPlayState.Stopped || ProjectRoot is null || _projectManifest is null)
        {
            return new ContentPackInstallResult(
                false,
                PackIdOrArchivePath ?? string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                "Open a project and stop Play before adding content packs");
        }

        var Target = (PackIdOrArchivePath ?? string.Empty).Trim();
        if (Target.Length == 0)
        {
            var EmptyResult = new ContentPackInstallResult(
                false,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                "请选择内置内容包或输入有效的 .spack/.zip 路径");
            SetStatus(EmptyResult.Message);
            UpdateContentPacksFeedback(EmptyResult.Message, IsError: true);
            return EmptyResult;
        }

        var Options = new ContentPackInstallOptions(OverwriteExisting);
        ContentPackInstallResult Result;
        try
        {
            if (File.Exists(Target))
            {
                Result = ContentPackInstaller.InstallArchive(Target, ProjectRoot, Options);
            }
            else
            {
                var Pack = ContentPackCatalog.FindById(_engineRoot, Target);
                if (Pack is null)
                {
                    var MissingResult = new ContentPackInstallResult(
                        false,
                        Target,
                        Target,
                        string.Empty,
                        0,
                        0,
                        0,
                        0,
                        0,
                        $"未找到内容包或文件：{Target}");
                    SetStatus(MissingResult.Message);
                    UpdateContentPacksFeedback(MissingResult.Message, IsError: true);
                    return MissingResult;
                }
                Result = ContentPackInstaller.Install(Pack, ProjectRoot, Options);
            }
        }
        catch (Exception Error) when (Error is InvalidDataException or JsonException or IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            var ErrorResult = new ContentPackInstallResult(
                false,
                Target,
                Target,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                Error.Message);
            SetStatus(ErrorResult.Message);
            UpdateContentPacksFeedback(ErrorResult.Message, IsError: true);
            return ErrorResult;
        }

        if (Result.Success)
        {
            ReloadAssetRegistry();
            DiscoveredContentPacks = SafeDiscoverContentPacks();
            var ActiveManager = _contentManagers?.Active;
            if (ActiveManager is not null)
            {
                ActiveManager.SetSource(ContentSourceFilter.Project);
                ActiveManager.SetSearch(string.Empty);
                ActiveManager.SetType(null);
                var TargetFolder = ResolveContentPackBrowserFolder(Result.TargetContentDirectory, ProjectRoot);
                if (!string.IsNullOrEmpty(TargetFolder))
                {
                    ActiveManager.OpenFolder(TargetFolder);
                }
                ApplyActiveContentSelection();
                CommitContentManagerState(Result.Message, rebuildDock: true);
            }
            SetStatus(Result.Message);
            ContentPacksFeedback = Result.Message;
            ContentPacksFeedbackIsError = false;
            ContentPacksStructureVersion++;
            SyncContentPacksWindowIfOpen();
        }
        else
        {
            SetStatus(Result.Message);
            UpdateContentPacksFeedback(Result.Message, IsError: true);
        }

        return Result;
    }

    /// <summary>Opens the standalone Add Content Pack dialog.</summary>
    public void OpenContentPacksDialog()
    {
        if (_projectManifest is null || PlayState != EditorPlayState.Stopped)
        {
            SetStatus("Open a project and stop Play before adding content packs");
            return;
        }

        DiscoveredContentPacks = SafeDiscoverContentPacks();
        ContentPacksFeedback = string.Empty;
        ContentPacksFeedbackIsError = false;
        ContentPacksStructureVersion++;

        var Window = EnsureContentPacksWindow();
        if (!Window.Open("Add Content Pack"))
        {
            SetStatus("Content packs dialog requires the document UI host");
            return;
        }
    }

    internal UiHost GetContentPacksUiHost()
    {
        if (DiscoveredContentPacks.Count == 0 && !string.IsNullOrWhiteSpace(_engineRoot))
        {
            DiscoveredContentPacks = SafeDiscoverContentPacks();
        }
        var Window = EnsureContentPacksWindow();
        Window.EnsureHeadlessLayout();
        return Window.Host;
    }

    private void UpdateContentPacksWindow(float DeltaSeconds)
    {
        ContentPacksWindow?.Update(DeltaSeconds);
    }

    private void ShutdownContentPacks()
    {
        DiscoveredContentPacks = Array.Empty<ContentPackDescriptor>();
        ContentPacksOverwriteExisting = false;
        ContentPacksArchivePath = string.Empty;
        ContentPacksFeedback = string.Empty;
        ContentPacksFeedbackIsError = false;
        ContentPacksWindow?.Dispose();
        ContentPacksWindow = null;
        ContentPacksArchiveInput = null;
        ContentPacksOverwriteCheckBox = null;
        ContentPacksFeedbackWidget = null;
    }

    private StandaloneRetainedWindowHost EnsureContentPacksWindow()
    {
        if (ContentPacksWindow is null)
        {
            ContentPacksWindow = new StandaloneRetainedWindowHost(
                this,
                ContentPacksHost,
                ContentPacksSlotId,
                ContentPacksElementId,
                BuildContentPacksSignature,
                RebuildContentPacksRoot,
                OnAfterInput: null,
                FallbackWidth: 680.0f,
                FallbackHeight: 520.0f);
        }
        return ContentPacksWindow;
    }

    private void CloseContentPacksDialog()
    {
        ContentPacksFeedback = string.Empty;
        ContentPacksFeedbackIsError = false;
        ContentPacksWindow?.Close(DestroyNativeWindow: true);
    }

    private void RefreshContentPacksCatalog()
    {
        DiscoveredContentPacks = SafeDiscoverContentPacks();
        ContentPacksFeedback = string.Empty;
        ContentPacksFeedbackIsError = false;
        ContentPacksStructureVersion++;
        SyncContentPacksWindowIfOpen();
    }

    private void SetContentPacksOverwrite(bool Overwrite)
    {
        ContentPacksOverwriteExisting = Overwrite;
        if (ContentPacksOverwriteCheckBox is not null && ContentPacksOverwriteCheckBox.Checked != Overwrite)
        {
            ContentPacksOverwriteCheckBox.Checked = Overwrite;
        }
        ContentPacksWindow?.Update(0.0f);
    }

    private void SetContentPacksArchivePath(string PathValue)
    {
        ContentPacksArchivePath = PathValue ?? string.Empty;
        if (ContentPacksArchiveInput is not null &&
            !string.Equals(ContentPacksArchiveInput.DraftText, ContentPacksArchivePath, StringComparison.Ordinal))
        {
            ContentPacksArchiveInput.SetText(ContentPacksArchivePath);
        }
        ContentPacksWindow?.Update(0.0f);
    }

    private void InstallContentPackArchiveFromInput()
    {
        var ArchivePath = ContentPacksArchiveInput is not null
            ? ContentPacksArchiveInput.DraftText
            : ContentPacksArchivePath;
        ContentPacksArchivePath = ArchivePath ?? string.Empty;
        InstallContentPack(ContentPacksArchivePath, ContentPacksOverwriteExisting);
    }

    private void BrowseContentPackArchive()
    {
        if (!OperatingSystem.IsWindows())
        {
            UpdateContentPacksFeedback("当前平台不支持原生文件浏览对话框，请直接输入 .spack/.zip 路径", IsError: true);
            return;
        }

        var InitialDirectory = ResolveContentPacksBrowseInitialDirectory();
        var SelectedPath = ShowOpenContentPackFileDialog(InitialDirectory);
        if (!string.IsNullOrWhiteSpace(SelectedPath))
        {
            SetContentPacksArchivePath(SelectedPath);
            UpdateContentPacksFeedback(string.Empty, IsError: false);
        }
    }

    private bool HandleContentPacksAction(string HostId, string Action)
    {
        if (HostId == ContentPacksHost && (Action == "window.closed" || Action == "window.close-requested"))
        {
            CloseContentPacksDialog();
            return true;
        }
        if (Action == "editor.content-packs-close")
        {
            CloseContentPacksDialog();
            return true;
        }
        if (Action == "editor.content-packs-refresh")
        {
            RefreshContentPacksCatalog();
            return true;
        }
        const string InstallPrefix = "editor.content-packs-install:";
        if (Action.StartsWith(InstallPrefix, StringComparison.Ordinal))
        {
            var PackId = Action[InstallPrefix.Length..];
            InstallContentPack(PackId, ContentPacksOverwriteExisting);
            return true;
        }
        const string ArchivePathPrefix = "editor.content-packs-archive-path:";
        if (Action.StartsWith(ArchivePathPrefix, StringComparison.Ordinal))
        {
            SetContentPacksArchivePath(Action[ArchivePathPrefix.Length..]);
            return true;
        }
        if (Action == "editor.content-packs-browse-archive")
        {
            BrowseContentPackArchive();
            return true;
        }
        if (Action == "editor.content-packs-install-archive")
        {
            InstallContentPackArchiveFromInput();
            return true;
        }
        const string OverwritePrefix = "editor.content-packs-overwrite:";
        if (Action.StartsWith(OverwritePrefix, StringComparison.Ordinal))
        {
            var RawValue = Action[OverwritePrefix.Length..];
            var Parsed = bool.TryParse(RawValue, out var Overwrite);
            if (Parsed)
            {
                SetContentPacksOverwrite(Overwrite);
            }
            return true;
        }
        return false;
    }

    private void UpdateContentPacksFeedback(string Message, bool IsError)
    {
        ContentPacksFeedback = Message ?? string.Empty;
        ContentPacksFeedbackIsError = IsError;
        if (ContentPacksFeedbackWidget is not null)
        {
            ApplyContentPacksFeedbackVisuals(ContentPacksFeedbackWidget, ContentPacksFeedback, ContentPacksFeedbackIsError);
        }
        ContentPacksStructureVersion++;
        SyncContentPacksWindowIfOpen();
    }

    private void SyncContentPacksWindowIfOpen()
    {
        if (ContentPacksWindow is null || !ContentPacksWindow.IsOpen)
        {
            return;
        }
        ContentPacksWindow.Sync(Force: true);
        ContentPacksWindow.Update(0.0f);
    }

    private IReadOnlyList<ContentPackDescriptor> SafeDiscoverContentPacks()
    {
        if (string.IsNullOrWhiteSpace(_engineRoot))
        {
            return Array.Empty<ContentPackDescriptor>();
        }
        try
        {
            return ContentPackCatalog.Discover(_engineRoot);
        }
        catch (Exception Error) when (Error is InvalidDataException or JsonException or IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            ContentPacksFeedback = Error.Message;
            ContentPacksFeedbackIsError = true;
            return Array.Empty<ContentPackDescriptor>();
        }
    }

    private string BuildContentPacksSignature()
    {
        var Builder = new StringBuilder();
        Builder.Append(ContentPacksStructureVersion).Append('|')
            .Append(PlayState).Append('|')
            .Append(ProjectRoot ?? string.Empty).Append('|')
            .Append(DiscoveredContentPacks.Count).Append('|')
            .Append(ContentPacksOverwriteExisting ? '1' : '0').Append('|')
            .Append(ContentPacksFeedbackIsError ? '1' : '0').Append('|')
            .Append(ContentPacksFeedback);
        return Builder.ToString();
    }

    private void RebuildContentPacksRoot(UiHost Host)
    {
        ContentPacksArchiveInput = null;
        ContentPacksOverwriteCheckBox = null;
        ContentPacksFeedbackWidget = null;

        var CanInstall = ProjectRoot is not null && _projectManifest is not null && PlayState == EditorPlayState.Stopped;

        var Root = new VerticalStackWidget
        {
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var HeaderPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceElevatedColor,
                Padding = UiThickness.Symmetric(14.0f, 10.0f),
            },
        };

        var HeaderRow = new HorizontalStackWidget
        {
            Gap = 10.0f,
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
            },
        };
        TitleColumn.AddChild(new TextWidget
        {
            Text = "Add Content Pack",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 13.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        TitleColumn.AddChild(new TextWidget
        {
            Text = "将引擎内置内容包或外部 .spack/.zip 内容包导入当前项目 Content/ 目录",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });
        HeaderRow.AddChild(TitleColumn);

        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "content-packs-refresh",
            "Refresh",
            RefreshContentPacksCatalog,
            Enabled: true,
            Accent: false,
            Danger: false,
            Selected: false,
            ActionName: "editor.content-packs-refresh",
            Height: 28.0f));

        HeaderPanel.AddChild(HeaderRow);
        Root.AddChild(HeaderPanel);
        Root.AddChild(CreateContentPacksDivider());

        var Body = new VerticalStackWidget
        {
            Gap = 10.0f,
            Padding = UiThickness.All(14.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var PacksScroll = new ScrollViewWidget
        {
            Id = "content-packs-list",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 36.0f,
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

        var PacksStack = new VerticalStackWidget
        {
            Gap = 8.0f,
            Padding = UiThickness.All(1.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (DiscoveredContentPacks.Count == 0)
        {
            var EmptyCard = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.Symmetric(12.0f, 12.0f),
                },
            };
            EmptyCard.AddChild(new TextWidget
            {
                Text = "未在引擎 ContentPacks/ 目录中发现内置内容包。您仍可在下方导入外部 .spack 或 .zip 内容包。",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            PacksStack.AddChild(EmptyCard);
        }
        else
        {
            for (var Index = 0; Index < DiscoveredContentPacks.Count; Index++)
            {
                var Pack = DiscoveredContentPacks[Index];
                PacksStack.AddChild(BuildContentPackCard(Pack, CanInstall));
            }
        }

        PacksScroll.AddChild(PacksStack);
        Body.AddChild(PacksScroll);

        var OptionsRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        var OverwriteCheckBox = new CheckBoxWidget
        {
            Id = "content-packs-overwrite",
            Label = "覆盖已存在的同名文件 (Overwrite existing)",
            Checked = ContentPacksOverwriteExisting,
            Enabled = CanInstall,
            Focusable = CanInstall,
            ActionName = "editor.content-packs-overwrite:",
            Style = ContentPacksCheckBoxStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        OverwriteCheckBox.CheckedChanged += NextChecked =>
        {
            SetContentPacksOverwrite(NextChecked);
        };
        ContentPacksOverwriteCheckBox = OverwriteCheckBox;
        OptionsRow.AddChild(OverwriteCheckBox);
        Body.AddChild(OptionsRow);

        var ArchivePanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ContentPacksArchiveBgColor,
                BorderColor = ContentPacksArchiveBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.All(10.0f),
            },
        };

        var ArchiveStack = new VerticalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        ArchiveStack.AddChild(new TextWidget
        {
            Text = "导入外部内容包 (.spack / .zip)",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(18.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });

        var ArchiveRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };
        var ArchiveInput = new TextInputWidget
        {
            Id = "content-packs-archive-input",
            Value = ContentPacksArchivePath,
            Placeholder = "输入 .spack 或 .zip 内容包路径…",
            Enabled = CanInstall,
            Focusable = CanInstall,
            ActionName = "editor.content-packs-archive-path:",
            KeepFocusOnSubmit = true,
            Style = ContentPacksInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };
        ArchiveInput.TextChanged += NextValue =>
        {
            ContentPacksArchivePath = NextValue ?? string.Empty;
        };
        ArchiveInput.TextCommitted += NextValue =>
        {
            ContentPacksArchivePath = NextValue ?? string.Empty;
        };
        ContentPacksArchiveInput = ArchiveInput;
        ArchiveRow.AddChild(ArchiveInput);

        ArchiveRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "content-packs-browse-archive",
            "浏览…",
            BrowseContentPackArchive,
            Enabled: CanInstall,
            Accent: false,
            Danger: false,
            Selected: false,
            ActionName: "editor.content-packs-browse-archive",
            Height: 28.0f));

        ArchiveRow.AddChild(CreateContentPacksTealButton(
            "content-packs-install-archive",
            "导入包",
            InstallContentPackArchiveFromInput,
            CanInstall,
            "editor.content-packs-install-archive"));

        ArchiveStack.AddChild(ArchiveRow);
        ArchivePanel.AddChild(ArchiveStack);
        Body.AddChild(ArchivePanel);

        Root.AddChild(Body);
        Root.AddChild(CreateContentPacksDivider());

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };

        var FooterRow = new HorizontalStackWidget
        {
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var FeedbackSlotContainer = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                Padding = UiThickness.All(0.0f),
            },
        };

        var FeedbackWidget = new TextWidget
        {
            Id = "content-packs-feedback",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        ApplyContentPacksFeedbackVisuals(FeedbackWidget, ContentPacksFeedback, ContentPacksFeedbackIsError);
        ContentPacksFeedbackWidget = FeedbackWidget;
        FeedbackSlotContainer.AddChild(FeedbackWidget);
        FooterRow.AddChild(FeedbackSlotContainer);

        FooterRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "content-packs-close",
            "Close",
            CloseContentPacksDialog,
            Enabled: true,
            Accent: false,
            Danger: false,
            Selected: false,
            ActionName: "editor.content-packs-close",
            Height: 28.0f));

        FooterPanel.AddChild(FooterRow);
        Root.AddChild(FooterPanel);

        Host.Root = Root;
    }

    private PanelWidget BuildContentPackCard(ContentPackDescriptor Pack, bool CanInstall)
    {
        var IsInstalled = ProjectRoot is not null && ContentPackInstaller.IsInstalled(Pack, ProjectRoot);
        var CategoryLabel = Pack.Kind == ContentPackKind.Feature ? "Feature" : "Content";
        var ActionLabel = IsInstalled ? "Re-import" : "Add to Project";
        var PackId = Pack.Id;

        var Card = new PanelWidget
        {
            Id = "content-packs-card-" + PackId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                BorderColor = IsInstalled ? ContentPacksTealDarkColor : AssetEditorRetainedUi.BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.Symmetric(12.0f, 10.0f),
            },
        };

        var CardRow = new HorizontalStackWidget
        {
            Gap = 12.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var InfoColumn = new VerticalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var TopRow = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        TopRow.AddChild(new TextWidget
        {
            Text = Pack.DisplayName,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(20.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 13.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        TopRow.AddChild(CreateContentPackPill(
            CategoryLabel,
            AssetEditorRetainedUi.SurfaceElevatedColor,
            AssetEditorRetainedUi.InputBorderColor,
            AssetEditorRetainedUi.TextSecondaryColor));
        TopRow.AddChild(CreateContentPackPill(
            IsInstalled ? "已安装" : "未安装",
            IsInstalled ? ContentPacksTealPillBgColor : ContentPacksSlatePillBgColor,
            IsInstalled ? ContentPacksTealColor : ContentPacksSlatePillBorderColor,
            IsInstalled ? ContentPacksTealPillTextColor : AssetEditorRetainedUi.TextMutedColor));
        TopRow.AddChild(new TextWidget
        {
            Text = $"{Pack.AssetCount} 项资产",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        InfoColumn.AddChild(TopRow);

        InfoColumn.AddChild(new TextWidget
        {
            Text = Pack.Description ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });

        if (Pack.Tags is not null && Pack.Tags.Count > 0)
        {
            InfoColumn.AddChild(new TextWidget
            {
                Text = string.Join(" · ", Pack.Tags),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 10.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
        }

        CardRow.AddChild(InfoColumn);

        CardRow.AddChild(CreateContentPacksTealButton(
            "content-packs-install-" + PackId,
            ActionLabel,
            () => InstallContentPack(PackId, ContentPacksOverwriteExisting),
            CanInstall,
            "editor.content-packs-install:" + PackId));

        Card.AddChild(CardRow);
        return Card;
    }

    private static TextWidget CreateContentPackPill(
        string Label,
        UiColor BackgroundColor,
        UiColor BorderColor,
        UiColor TextColor)
    {
        return new TextWidget
        {
            Text = Label,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = BackgroundColor,
                BorderColor = BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = UiThickness.Symmetric(6.0f, 1.0f),
                FontSize = 10.5f,
                TextColor = TextColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private static ButtonWidget CreateContentPacksTealButton(
        string Id,
        string Label,
        Action OnClick,
        bool Enabled,
        string ActionName)
    {
        var Button = new ButtonWidget
        {
            Id = Id,
            Text = Label,
            Enabled = Enabled,
            Focusable = Enabled,
            ActionName = Enabled ? ActionName : string.Empty,
            Style = ContentPacksTealButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(28.0f),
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

    private static void ApplyContentPacksFeedbackVisuals(TextWidget FeedbackWidget, string Message, bool IsError)
    {
        var HasMessage = !string.IsNullOrEmpty(Message);
        FeedbackWidget.Text = Message;
        FeedbackWidget.Visible = HasMessage;
        FeedbackWidget.LocalStyle = new UiLocalStyleOverrides
        {
            BackgroundColor = IsError ? ContentPacksErrorBgColor : ContentPacksSuccessBgColor,
            BorderColor = IsError ? AssetEditorRetainedUi.DangerColor : AssetEditorRetainedUi.SuccessColor,
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            Padding = UiThickness.Symmetric(8.0f, 5.0f),
            FontSize = 11.5f,
            TextColor = IsError ? ContentPacksErrorTextColor : ContentPacksSuccessTextColor,
            VerticalAlignment = UiVerticalAlignment.Center,
            TextOverflow = UiTextOverflow.Wrap,
        };
    }

    private static PanelWidget CreateContentPacksDivider()
    {
        return new PanelWidget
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
        };
    }

    private static string ResolveContentPackBrowserFolder(string TargetContentDirectory, string ProjectRoot)
    {
        if (string.IsNullOrWhiteSpace(TargetContentDirectory))
        {
            return string.Empty;
        }
        var Trimmed = TargetContentDirectory.Trim();
        if (Path.IsPathRooted(Trimmed))
        {
            var ContentRoot = Path.GetFullPath(Path.Combine(ProjectRoot, "Content"));
            var FullTarget = Path.GetFullPath(Trimmed);
            if (string.Equals(FullTarget, ContentRoot, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            var Relative = Path.GetRelativePath(ContentRoot, FullTarget).Replace('\\', '/');
            if (Relative.StartsWith("..", StringComparison.Ordinal))
            {
                return string.Empty;
            }
            return Relative.Trim('/');
        }
        var Normalized = Trimmed.Replace('\\', '/').Trim('/');
        if (Normalized.Equals("Content", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        if (Normalized.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            Normalized = Normalized["Content/".Length..];
        }
        return Normalized;
    }

    private string? ResolveContentPacksBrowseInitialDirectory()
    {
        if (!string.IsNullOrWhiteSpace(ContentPacksArchivePath))
        {
            var CandidateDirectory = Path.GetDirectoryName(ContentPacksArchivePath.Trim());
            if (!string.IsNullOrEmpty(CandidateDirectory) && Directory.Exists(CandidateDirectory))
            {
                return CandidateDirectory;
            }
        }
        if (!string.IsNullOrWhiteSpace(_engineRoot))
        {
            var BuiltInPacksDirectory = Path.Combine(_engineRoot, "ContentPacks");
            if (Directory.Exists(BuiltInPacksDirectory))
            {
                return BuiltInPacksDirectory;
            }
        }
        if (!string.IsNullOrWhiteSpace(ProjectRoot) && Directory.Exists(ProjectRoot))
        {
            return ProjectRoot;
        }
        return null;
    }

    private static string? ShowOpenContentPackFileDialog(string? InitialDirectory)
    {
        const int MaxPathLength = 4096;
        const int OfnHideReadOnly = 0x00000004;
        const int OfnNoChangeDir = 0x00000008;
        const int OfnPathMustExist = 0x00000800;
        const int OfnFileMustExist = 0x00001000;
        const int OfnExplorer = 0x00080000;

        const string FilterString = "SharpEngine Content Packs (*.spack;*.zip)\0*.spack;*.zip\0All Files (*.*)\0*.*\0\0";
        var FilterChars = FilterString.ToCharArray();
        var FilterBuffer = Marshal.AllocHGlobal(FilterChars.Length * sizeof(char));
        var FileBuffer = Marshal.AllocHGlobal(MaxPathLength * sizeof(char));
        try
        {
            Marshal.Copy(FilterChars, 0, FilterBuffer, FilterChars.Length);
            Marshal.WriteInt16(FileBuffer, 0);

            var Dialog = new OpenFileNameW
            {
                StructSize = Marshal.SizeOf<OpenFileNameW>(),
                OwnerHandle = 0,
                InstanceHandle = 0,
                Filter = FilterBuffer,
                CustomFilter = 0,
                MaxCustomFilter = 0,
                FilterIndex = 1,
                FileBuffer = FileBuffer,
                MaxFile = MaxPathLength,
                FileTitleBuffer = 0,
                MaxFileTitle = 0,
                InitialDirectory = InitialDirectory,
                Title = "Select Content Pack Archive (.spack / .zip)",
                Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir | OfnHideReadOnly,
                FileOffset = 0,
                FileExtension = 0,
                DefaultExtension = "spack",
                CustomData = 0,
                HookPointer = 0,
                TemplateName = null,
                ReservedPointer = 0,
                ReservedInt = 0,
                FlagsEx = 0,
            };

            var Confirmed = GetOpenFileNameW(ref Dialog);
            if (!Confirmed)
            {
                return null;
            }
            return Marshal.PtrToStringUni(FileBuffer);
        }
        finally
        {
            Marshal.FreeHGlobal(FilterBuffer);
            Marshal.FreeHGlobal(FileBuffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileNameW
    {
        public int StructSize;
        public nint OwnerHandle;
        public nint InstanceHandle;
        public nint Filter;
        public nint CustomFilter;
        public int MaxCustomFilter;
        public int FilterIndex;
        public nint FileBuffer;
        public int MaxFile;
        public nint FileTitleBuffer;
        public int MaxFileTitle;
        public string? InitialDirectory;
        public string? Title;
        public int Flags;
        public short FileOffset;
        public short FileExtension;
        public string? DefaultExtension;
        public nint CustomData;
        public nint HookPointer;
        public string? TemplateName;
        public nint ReservedPointer;
        public int ReservedInt;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(ref OpenFileNameW OpenFileName);
}
