using System.Text;
using System.Text.Json;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string SourceWizardHost = "source.create";
    private const string SourceWizardSlotId = "standalone.source.create";
    private const string SourceWizardElementId = "standaloneCanvas-source-create";
    private const string SourceWizardTitle = "New C# Class";
    private const string SourceWizardDefaultFeedback = "Creates one .cs file. Existing files are never overwritten.";

    private static readonly UiInteractiveStyle SourceWizardInputStyle = new()
    {
        StyleId = "source-wizard.input",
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

    private readonly int _sourceOwnerThread = Environment.CurrentManagedThreadId;
    private IReadOnlyList<SourceModule> SourceModules = [];
    private int SourceModuleIndex;
    private string SourceDirectory = string.Empty;
    private string SourceName = string.Empty;
    private string SourceTemplate = "component";
    private bool SourceWizardOpen;
    private int SourceWizardStructureVersion = 1;
    private string SourceFeedbackMessage = SourceWizardDefaultFeedback;
    private bool SourceFeedbackIsError;
    private bool SourceFeedbackIsSuccess;
    private StandaloneRetainedWindowHost? SourceWizardWindow;
    private TextInputWidget? SourceDirectoryInput;
    private TextInputWidget? SourceNameInput;
    private TextWidget? SourceNamespaceText;
    private TextWidget? SourceFeedbackText;

    private CSharpSourceCreation SourceCommands()
    {
        if (_projectManifest is null)
        {
            throw new InvalidOperationException("Open a project before creating C# source");
        }
        var Location = new DirectoryInfo(Path.GetDirectoryName(typeof(EditorRuntime).Assembly.Location)!);
        var Configuration = Location.Parent?.Name is "Debug" or "Development" or "Shipping" ? Location.Parent.Name : "Debug";
        return new(_projectManifest, _engineRoot, Configuration, "Win64");
    }

    public string DescribeSourceModulesJson()
    {
        return JsonSerializer.Serialize(
            new
            {
                schemaVersion = 1,
                modules = SourceCommands().Modules(),
            },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    internal IReadOnlyList<SourceModule> GetSourceModules()
    {
        return string.IsNullOrWhiteSpace(_projectManifest) ? Array.Empty<SourceModule>() : SourceCommands().Modules();
    }

    internal void SetEditorStatus(string Message)
    {
        SetStatus(Message);
    }

    public CreateSourceResult CreateCSharpSource(CreateSourceRequest request)
    {
        if (Environment.CurrentManagedThreadId != _sourceOwnerThread)
        {
            return new(1, false, "WRONG_THREAD", "Source creation must run on the editor thread");
        }
        var Result = SourceCommands().Create(request);
        if (Result.Success && RequestProjectBuild is not null)
        {
            RequestProjectBuild();
            Result = Result with
            {
                Message = "C# source created; project build queued",
            };
        }
        SetStatus(Result.Message);
        return Result;
    }

    internal UiHost GetSourceWizardUiHost()
    {
        if (SourceModules.Count == 0 && !string.IsNullOrWhiteSpace(_projectManifest))
        {
            try
            {
                SourceModules = SourceCommands().Modules();
                SourceModuleIndex = 0;
                if (SourceModules.Count > 0)
                {
                    SourceTemplate = SourceModules[0].Type == "Runtime" ? "component" : "class";
                }
            }
            catch
            {
                SourceModules = [];
            }
        }
        var Window = EnsureSourceWizardWindow();
        Window.EnsureHeadlessLayout();
        return Window.Host;
    }

    private void UpdateSourceWizardWindow(float DeltaSeconds)
    {
        SourceWizardWindow?.Update(DeltaSeconds);
    }

    private void ShutdownSourceWizard()
    {
        SourceWizardOpen = false;
        SourceWizardWindow?.Dispose();
        SourceWizardWindow = null;
        SourceDirectoryInput = null;
        SourceNameInput = null;
        SourceNamespaceText = null;
        SourceFeedbackText = null;
    }

    private StandaloneRetainedWindowHost EnsureSourceWizardWindow()
    {
        if (SourceWizardWindow is null)
        {
            SourceWizardWindow = new StandaloneRetainedWindowHost(
                this,
                SourceWizardHost,
                SourceWizardSlotId,
                SourceWizardElementId,
                BuildSourceWizardSignature,
                RebuildSourceWizardRoot,
                OnAfterInput: null,
                FallbackWidth: 720.0f,
                FallbackHeight: 492.0f);
        }
        return SourceWizardWindow;
    }

    private void OpenSourceWizard()
    {
        try
        {
            SourceModules = SourceCommands().Modules();
            if (SourceModules.Count == 0)
            {
                throw new InvalidOperationException("Project has no Modules");
            }
            SourceModuleIndex = 0;
            SourceDirectory = string.Empty;
            SourceName = string.Empty;
            SourceTemplate = SourceModules[0].Type == "Runtime" ? "component" : "class";
            SourceFeedbackMessage = SourceWizardDefaultFeedback;
            SourceFeedbackIsError = false;
            SourceFeedbackIsSuccess = false;
            SourceWizardStructureVersion++;

            var Window = EnsureSourceWizardWindow();
            if (!Window.Open(SourceWizardTitle))
            {
                throw new InvalidOperationException("Source wizard requires the document UI host");
            }
            SourceWizardOpen = true;
        }
        catch (Exception Error)
        {
            SetStatus("New C# Class: " + Error.Message);
        }
    }

    private void CloseSourceWizard()
    {
        SourceWizardOpen = false;
        SourceWizardWindow?.Close(DestroyNativeWindow: true);
    }

    private bool HandleSourceAction(string Host, string Action)
    {
        if (Host == SourceWizardHost && Action == "window.closed")
        {
            CloseSourceWizard();
            return true;
        }
        if (!Action.StartsWith("editor.source-", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            if (Action == "editor.source-open")
            {
                OpenSourceWizard();
                return true;
            }
            if (Action == "editor.source-build")
            {
                RequestProjectBuild?.Invoke();
                return true;
            }
            if (Action == "editor.source-cancel")
            {
                CloseSourceWizard();
                return true;
            }
            if (!SourceWizardOpen)
            {
                return true;
            }
            if (Action.StartsWith("editor.source-module:", StringComparison.Ordinal))
            {
                var Index = int.Parse(Action["editor.source-module:".Length..]);
                SelectSourceModule(Index);
            }
            else if (Action.StartsWith("editor.source-template:", StringComparison.Ordinal))
            {
                SelectSourceTemplate(Action["editor.source-template:".Length..]);
            }
            else if (Action.StartsWith("editor.source-directory:", StringComparison.Ordinal))
            {
                SourceDirectory = Action["editor.source-directory:".Length..];
                if (SourceDirectoryInput is not null &&
                    !string.Equals(SourceDirectoryInput.DraftText, SourceDirectory, StringComparison.Ordinal))
                {
                    SourceDirectoryInput.SetText(SourceDirectory);
                }
                UpdateDerivedNamespaceInPlace();
                SourceWizardWindow?.Update(0.0f);
            }
            else if (Action.StartsWith("editor.source-name:", StringComparison.Ordinal))
            {
                SourceName = Action["editor.source-name:".Length..];
                if (SourceNameInput is not null &&
                    !string.Equals(SourceNameInput.DraftText, SourceName, StringComparison.Ordinal))
                {
                    SourceNameInput.SetText(SourceName);
                }
                SourceWizardWindow?.Update(0.0f);
            }
            else if (Action == "editor.source-create")
            {
                CreateSourceFromWizard();
            }
        }
        catch (Exception Error)
        {
            UpdateSourceFeedbackInPlace(Error.Message, IsError: true, IsSuccess: false);
            SetStatus(Error.Message);
        }
        return true;
    }

    private void SelectSourceModule(int Index)
    {
        if (Index < 0 || Index >= SourceModules.Count)
        {
            throw new ArgumentException("Unknown Module");
        }
        SourceModuleIndex = Index;
        SourceTemplate = SourceModules[Index].Type == "Runtime" ? "component" : "class";
        SourceWizardStructureVersion++;
        SourceWizardWindow?.Sync(Force: false);
        SourceWizardWindow?.Update(0.0f);
    }

    private void SelectSourceTemplate(string Template)
    {
        SourceTemplate = Template;
        SourceWizardStructureVersion++;
        SourceWizardWindow?.Sync(Force: false);
        SourceWizardWindow?.Update(0.0f);
    }

    private void CreateSourceFromWizard()
    {
        try
        {
            if (SourceModuleIndex < 0 || SourceModuleIndex >= SourceModules.Count)
            {
                throw new InvalidOperationException("No Module selected");
            }
            var Result = CreateCSharpSource(new(
                SourceModules[SourceModuleIndex].ProjectPath,
                SourceDirectory,
                SourceName,
                SourceTemplate));
            var Feedback = Result.Success
                ? $"Created {SourceName}.cs. Build queued; reload applies when Stopped."
                : Result.Message;
            UpdateSourceFeedbackInPlace(Feedback, IsError: !Result.Success, IsSuccess: Result.Success);
        }
        catch (Exception Error)
        {
            UpdateSourceFeedbackInPlace(Error.Message, IsError: true, IsSuccess: false);
            SetStatus(Error.Message);
        }
    }

    private void UpdateDerivedNamespaceInPlace()
    {
        if (SourceNamespaceText is not null)
        {
            SourceNamespaceText.Text = SourceNamespace();
        }
    }

    private void UpdateSourceFeedbackInPlace(string Message, bool IsError, bool IsSuccess)
    {
        SourceFeedbackMessage = Message ?? string.Empty;
        SourceFeedbackIsError = IsError;
        SourceFeedbackIsSuccess = IsSuccess;
        if (SourceFeedbackText is not null)
        {
            SourceFeedbackText.Text = SourceFeedbackMessage;
            SourceFeedbackText.LocalStyle = SourceFeedbackText.LocalStyle with
            {
                TextColor = ResolveSourceFeedbackColor(),
            };
        }
        SourceWizardWindow?.Update(0.0f);
    }

    private UiColor ResolveSourceFeedbackColor()
    {
        if (SourceFeedbackIsError)
        {
            return AssetEditorRetainedUi.DangerColor;
        }
        if (SourceFeedbackIsSuccess)
        {
            return AssetEditorRetainedUi.SuccessColor;
        }
        return AssetEditorRetainedUi.TextMutedColor;
    }

    private string SourceNamespace()
    {
        if (SourceModuleIndex < 0 || SourceModuleIndex >= SourceModules.Count)
        {
            return string.Empty;
        }
        return SourceModules[SourceModuleIndex].RootNamespace +
            (SourceDirectory.Length == 0 ? string.Empty : "." + SourceDirectory.Replace('\\', '.').Replace('/', '.'));
    }

    private string BuildSourceWizardSignature()
    {
        var Builder = new StringBuilder();
        Builder.Append(SourceWizardStructureVersion).Append('|')
            .Append(SourceModuleIndex).Append('|')
            .Append(SourceTemplate).Append('|')
            .Append(SourceModules.Count);
        for (var Index = 0; Index < SourceModules.Count; Index++)
        {
            var Module = SourceModules[Index];
            Builder.Append('|').Append(Module.Id).Append(':').Append(Module.Type).Append(':').Append(Module.ProjectPath);
        }
        return Builder.ToString();
    }

    private void RebuildSourceWizardRoot(UiHost Host)
    {
        SourceDirectoryInput = null;
        SourceNameInput = null;
        SourceNamespaceText = null;
        SourceFeedbackText = null;

        var Root = new HorizontalStackWidget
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

        var SidebarPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(200.0f),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.All(10.0f),
            },
        };

        var SidebarStack = new VerticalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        SidebarStack.AddChild(new TextWidget
        {
            Text = "Module",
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
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });

        SidebarStack.AddChild(CreateSourceDivider(Horizontal: true));

        var ModulesScroll = new ScrollViewWidget
        {
            Id = "source-modules-scroll",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 36.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };

        var ModulesList = new VerticalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        for (var Index = 0; Index < SourceModules.Count; Index++)
        {
            var ModuleIndex = Index;
            var Module = SourceModules[ModuleIndex];
            var Selected = ModuleIndex == SourceModuleIndex;
            var ModuleButton = AssetEditorRetainedUi.CreateButton(
                "source-module-" + ModuleIndex,
                Module.Id + " · " + Module.Type,
                () => SelectSourceModule(ModuleIndex),
                Enabled: true,
                Accent: false,
                Danger: false,
                Selected: Selected,
                ActionName: "editor.source-module:" + ModuleIndex,
                Height: 28.0f);
            ModuleButton.Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            };
            ModuleButton.LocalStyle = new UiLocalStyleOverrides
            {
                TextAlignment = UiTextAlignment.Left,
            };
            ModulesList.AddChild(ModuleButton);
        }

        ModulesScroll.AddChild(ModulesList);
        SidebarStack.AddChild(ModulesScroll);
        SidebarPanel.AddChild(SidebarStack);
        Root.AddChild(SidebarPanel);

        Root.AddChild(CreateSourceDivider(Horizontal: false));

        var ContentColumn = new VerticalStackWidget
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
        HeaderPanel.AddChild(new TextWidget
        {
            Text = SourceWizardTitle,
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
        ContentColumn.AddChild(HeaderPanel);
        ContentColumn.AddChild(CreateSourceDivider(Horizontal: true));

        var FormScroll = new ScrollViewWidget
        {
            Id = "source-form-scroll",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 36.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };

        var FormBody = new VerticalStackWidget
        {
            Gap = 12.0f,
            Padding = UiThickness.All(14.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (SourceModuleIndex >= 0 && SourceModuleIndex < SourceModules.Count)
        {
            var ActiveModule = SourceModules[SourceModuleIndex];

            var TemplateSection = new VerticalStackWidget
            {
                Gap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            TemplateSection.AddChild(new TextWidget
            {
                Text = "Template",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });

            var TemplateButtons = new WrapStackWidget
            {
                Gap = 6.0f,
                RowGap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            TemplateButtons.AddChild(CreateSourceTemplateButton("class", "Plain Class"));
            if (ActiveModule.Type == "Runtime")
            {
                TemplateButtons.AddChild(CreateSourceTemplateButton("component", "Component"));
                TemplateButtons.AddChild(CreateSourceTemplateButton("ui-controller", "UI Controller"));
                TemplateButtons.AddChild(CreateSourceTemplateButton("ui-behavior", "UI Behavior"));
                TemplateButtons.AddChild(CreateSourceTemplateButton("ui-viewmodel", "UI ViewModel"));
                TemplateButtons.AddChild(CreateSourceTemplateButton("ui-widget", "UI Widget"));
            }
            TemplateSection.AddChild(TemplateButtons);
            FormBody.AddChild(TemplateSection);

            var ModuleDirText = new TextWidget
            {
                Text = Path.GetDirectoryName(ActiveModule.ProjectPath) ?? string.Empty,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(6.0f, 3.0f),
                    FontRole = UiFontRole.Mono,
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            };
            FormBody.AddChild(CreateSourceLabeledRow("Module directory", null, ModuleDirText));

            var DirectoryInput = new TextInputWidget
            {
                Id = "source-directory",
                Value = SourceDirectory,
                Placeholder = "Optional subfolder",
                ActionName = "editor.source-directory:",
                KeepFocusOnSubmit = true,
                Style = SourceWizardInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
            };
            DirectoryInput.TextChanged += NextValue =>
            {
                SourceDirectory = NextValue ?? string.Empty;
                UpdateDerivedNamespaceInPlace();
            };
            DirectoryInput.TextCommitted += NextValue =>
            {
                SourceDirectory = NextValue ?? string.Empty;
                UpdateDerivedNamespaceInPlace();
            };
            SourceDirectoryInput = DirectoryInput;
            FormBody.AddChild(CreateSourceLabeledRow("Subdirectory", null, DirectoryInput));

            var NameInput = new TextInputWidget
            {
                Id = "source-name",
                Value = SourceName,
                Placeholder = "Class name",
                ActionName = "editor.source-name:",
                KeepFocusOnSubmit = true,
                Style = SourceWizardInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
            };
            NameInput.TextChanged += NextValue =>
            {
                SourceName = NextValue ?? string.Empty;
            };
            NameInput.TextCommitted += NextValue =>
            {
                SourceName = NextValue ?? string.Empty;
            };
            SourceNameInput = NameInput;
            FormBody.AddChild(CreateSourceLabeledRow("Type name", null, NameInput));

            var NamespaceText = new TextWidget
            {
                Id = "source-namespace",
                Text = SourceNamespace(),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(26.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(6.0f, 3.0f),
                    FontRole = UiFontRole.Mono,
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            };
            SourceNamespaceText = NamespaceText;
            FormBody.AddChild(CreateSourceLabeledRow("Namespace", "From Module and directory", NamespaceText));

            var ActionsRow = new HorizontalStackWidget
            {
                Gap = 8.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                    Margin = new UiThickness(0.0f, 4.0f, 0.0f, 0.0f),
                },
            };
            ActionsRow.AddChild(AssetEditorRetainedUi.CreateButton(
                "source-create",
                "Create",
                CreateSourceFromWizard,
                Enabled: true,
                Accent: true,
                Danger: false,
                Selected: false,
                ActionName: "editor.source-create",
                Height: 28.0f));
            ActionsRow.AddChild(AssetEditorRetainedUi.CreateButton(
                "source-cancel",
                "Close",
                CloseSourceWizard,
                Enabled: true,
                Accent: false,
                Danger: false,
                Selected: false,
                ActionName: "editor.source-cancel",
                Height: 28.0f));
            FormBody.AddChild(ActionsRow);
        }
        else
        {
            FormBody.AddChild(new TextWidget
            {
                Text = "Project has no Modules.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                },
            });
        }

        FormScroll.AddChild(FormBody);
        ContentColumn.AddChild(FormScroll);
        ContentColumn.AddChild(CreateSourceDivider(Horizontal: true));

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(46.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };
        var FeedbackWidget = new TextWidget
        {
            Id = "source-feedback",
            Text = SourceFeedbackMessage,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = ResolveSourceFeedbackColor(),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Wrap,
            },
        };
        SourceFeedbackText = FeedbackWidget;
        FooterPanel.AddChild(FeedbackWidget);
        ContentColumn.AddChild(FooterPanel);

        Root.AddChild(ContentColumn);
        Host.Root = Root;
    }

    private ButtonWidget CreateSourceTemplateButton(string TemplateId, string Label)
    {
        var Selected = string.Equals(SourceTemplate, TemplateId, StringComparison.Ordinal);
        return AssetEditorRetainedUi.CreateButton(
            "source-template-" + TemplateId,
            Label,
            () => SelectSourceTemplate(TemplateId),
            Enabled: true,
            Accent: Selected,
            Danger: false,
            Selected: Selected,
            ActionName: "editor.source-template:" + TemplateId,
            Height: 26.0f);
    }

    private static HorizontalStackWidget CreateSourceLabeledRow(string Label, string? Hint, UiWidget Control)
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var CopyStack = new VerticalStackWidget
        {
            Gap = 1.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(124.0f),
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        };
        CopyStack.AddChild(new TextWidget
        {
            Text = Label,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(18.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        if (!string.IsNullOrEmpty(Hint))
        {
            CopyStack.AddChild(new TextWidget
            {
                Text = Hint,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(14.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 9.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
        }

        Row.AddChild(CopyStack);
        Row.AddChild(Control);
        return Row;
    }

    private static PanelWidget CreateSourceDivider(bool Horizontal)
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = Horizontal ? UiAxisSize.Fill() : UiAxisSize.Fixed(1.0f),
                Height = Horizontal ? UiAxisSize.Fixed(1.0f) : UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.BorderColor,
            },
        };
    }
}
