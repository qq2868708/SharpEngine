using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string ContentCreationHost = "content.create";
    private const string ContentCreationSlotId = "standalone.content.create";
    private const string ContentCreationElementId = "standaloneCanvas-content-create";

    private static readonly UiInteractiveStyle ContentCreationInputStyle = new()
    {
        StyleId = "content-create.input",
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
        FontSize = 12.0f,
        Padding = UiThickness.Symmetric(8.0f, 4.0f),
        TransitionSeconds = 0.05f,
    };

    private sealed record PendingContentCreation(string PaneId, string Type, string Folder, string Revision);
    private PendingContentCreation? PendingCreation;
    private string CreationName = string.Empty;
    private string ContentCreationFeedback = string.Empty;
    private bool ContentCreationFeedbackIsError;
    private int ContentCreationStructureVersion = 1;
    private StandaloneRetainedWindowHost? ContentCreationWindow;
    private TextInputWidget? ContentCreationNameInput;
    private TextWidget? ContentCreationFeedbackText;

    internal IReadOnlyList<ContentAssetType> ContentCreationTypes
    {
        get
        {
            return ContentAssetCreation.Types(DataAssetTypes);
        }
    }

    private ContentAssetCreation ContentCreation()
    {
        return new ContentAssetCreation(_assets ?? throw new InvalidOperationException("Assets are unavailable"),
            ProjectAssetManifestPath() ?? throw new InvalidOperationException("Open a project before creating assets"),
            Components ?? throw new InvalidOperationException("Components are unavailable"), DataAssetTypes);
    }

    internal bool CanCreateContent(string Folder)
    {
        if (_projectManifest is null || PlayState != EditorPlayState.Stopped)
        {
            return false;
        }
        try
        {
            var Creation = ContentCreation();
            Creation.FolderPath(Folder);
            Creation.Revision();
            return true;
        }
        catch (Exception Error) when (Error is InvalidDataException or IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Creates and saves a project source asset through the same disk transaction used by the UI.</summary>
    public CreateContentAssetResult CreateContentAsset(CreateContentAssetRequest Request)
    {
        if (Environment.CurrentManagedThreadId != _sourceOwnerThread)
        {
            return new(1, false, "CONTENT_CREATE_THREAD", "Content creation must run on the editor thread");
        }
        if (PlayState != EditorPlayState.Stopped || _projectManifest is null)
        {
            return new(1, false, "CONTENT_CREATE_UNAVAILABLE", "Open a project and stop Play before creating content");
        }
        CreateContentAssetResult Result;
        try
        {
            Result = ContentCreation().Create(Request);
        }
        catch (Exception Error) when (Error is InvalidDataException or IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(1, false, "CONTENT_CREATE_UNAVAILABLE", Error.Message);
        }
        if (Result.Success)
        {
            ReloadAssetRegistry();
        }
        SetStatus(Result.Message);
        return Result;
    }

    internal JsonObject DescribeContentCreation()
    {
        string? Revision = null;
        if (_projectManifest is not null)
        {
            try
            {
                Revision = ContentCreation().Revision();
            }
            catch (Exception Error) when (Error is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // An unavailable manifest is observable without making content browsing fail.
            }
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["available"] = Revision is not null && PlayState == EditorPlayState.Stopped,
            ["revision"] = Revision,
            ["effect"] = "external",
            ["types"] = JsonSerializer.SerializeToNode(ContentCreationTypes, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            ["pending"] = PendingCreation is null ? null : new JsonObject
            {
                ["paneId"] = PendingCreation.PaneId,
                ["type"] = PendingCreation.Type,
                ["folder"] = PendingCreation.Folder,
                ["expectedRevision"] = PendingCreation.Revision,
                ["name"] = CreationName,
            },
        };
    }

    internal UiHost GetContentCreationUiHost()
    {
        var Window = EnsureContentCreationWindow();
        Window.EnsureHeadlessLayout();
        return Window.Host;
    }

    private void UpdateContentCreationWindow(float DeltaSeconds)
    {
        ContentCreationWindow?.Update(DeltaSeconds);
    }

    private void ShutdownContentCreation()
    {
        PendingCreation = null;
        CreationName = string.Empty;
        ContentCreationFeedback = string.Empty;
        ContentCreationFeedbackIsError = false;
        ContentCreationWindow?.Dispose();
        ContentCreationWindow = null;
        ContentCreationNameInput = null;
        ContentCreationFeedbackText = null;
    }

    private StandaloneRetainedWindowHost EnsureContentCreationWindow()
    {
        if (ContentCreationWindow is null)
        {
            ContentCreationWindow = new StandaloneRetainedWindowHost(
                this,
                ContentCreationHost,
                ContentCreationSlotId,
                ContentCreationElementId,
                BuildContentCreationSignature,
                RebuildContentCreationRoot,
                OnAfterInput: null,
                FallbackWidth: 460.0f,
                FallbackHeight: 300.0f);
        }
        return ContentCreationWindow;
    }

    internal void OpenContentCreation(string PaneId, string Type, string Folder)
    {
        if (!CanCreateContent(Folder) || !IsPaneVisible(PaneId))
        {
            return;
        }
        var Definition = ContentCreationTypes.Single(Item => Item.Type == Type);
        var Pending = new PendingContentCreation(PaneId, Type, Folder, ContentCreation().Revision());
        PendingCreation = Pending;
        CreationName = string.Empty;
        ContentCreationFeedback = string.Empty;
        ContentCreationFeedbackIsError = false;
        ContentCreationStructureVersion++;

        var Window = EnsureContentCreationWindow();
        if (!Window.Open("New " + Definition.Label))
        {
            PendingCreation = null;
            CreationName = string.Empty;
            ContentCreationFeedback = string.Empty;
            ContentCreationFeedbackIsError = false;
            SetStatus("Asset creation requires the document UI host");
            return;
        }
    }

    private void CloseContentCreation()
    {
        PendingCreation = null;
        CreationName = string.Empty;
        ContentCreationFeedback = string.Empty;
        ContentCreationFeedbackIsError = false;
        ContentCreationWindow?.Close(DestroyNativeWindow: true);
    }

    private bool HandleContentCreationAction(string HostId, string Action)
    {
        if (HostId != ContentCreationHost)
        {
            return false;
        }
        if (Action is "window.closed" or "window.close-requested" or "editor.content-create-cancel")
        {
            CloseContentCreation();
            return true;
        }
        var Pending = PendingCreation;
        if (Pending is null)
        {
            return true;
        }
        const string NamePrefix = "editor.content-create-name:";
        if (Action.StartsWith(NamePrefix, StringComparison.Ordinal))
        {
            CreationName = Action[NamePrefix.Length..];
            if (ContentCreationNameInput is not null &&
                !string.Equals(ContentCreationNameInput.DraftText, CreationName, StringComparison.Ordinal))
            {
                ContentCreationNameInput.SetText(CreationName);
            }
            UpdateContentCreationFeedbackInPlace(string.Empty, IsError: false);
            return true;
        }
        if (Action != "editor.content-create-confirm")
        {
            return false;
        }
        ConfirmContentCreation();
        return true;
    }

    private void ConfirmContentCreation()
    {
        var Pending = PendingCreation;
        if (Pending is null)
        {
            return;
        }
        if (!IsPaneVisible(Pending.PaneId))
        {
            CloseContentCreation();
            return;
        }
        var Name = ContentCreationNameInput is not null ? ContentCreationNameInput.DraftText : CreationName;
        CreationName = Name;
        var Result = CreateContentAsset(new(1, Pending.Type, Pending.Folder, Name, Pending.Revision));
        if (!Result.Success)
        {
            UpdateContentCreationFeedbackInPlace(Result.Message, IsError: true);
            return;
        }
        CloseContentCreation();
        var Manager = _contentManagers!.Get(Pending.PaneId);
        Manager.SetSource(ContentSourceFilter.Project);
        Manager.OpenFolder(Pending.Folder);
        Manager.SetSearch(string.Empty);
        Manager.SetType(null);
        if (Result.AssetId is not null)
        {
            Manager.Select(Result.AssetId);
        }
        else
        {
            Manager.SelectFolder(AssetSource.Project, Pending.Folder.Length == 0 ? Name : Pending.Folder + "/" + Name);
        }
        _contentManagers.Activate(Pending.PaneId);
        ApplyActiveContentSelection();
        CommitContentManagerState(Result.Message, true);
    }

    private void UpdateContentCreationFeedbackInPlace(string Message, bool IsError)
    {
        ContentCreationFeedback = Message ?? string.Empty;
        ContentCreationFeedbackIsError = IsError;
        if (ContentCreationFeedbackText is not null)
        {
            ContentCreationFeedbackText.Text = ContentCreationFeedback;
            ContentCreationFeedbackText.LocalStyle = ContentCreationFeedbackText.LocalStyle with
            {
                TextColor = IsError ? AssetEditorRetainedUi.DangerColor : AssetEditorRetainedUi.TextMutedColor,
            };
        }
        ContentCreationWindow?.Update(0.0f);
    }

    private string BuildContentCreationSignature()
    {
        var Builder = new StringBuilder();
        Builder.Append(ContentCreationStructureVersion).Append('|');
        if (PendingCreation is not null)
        {
            Builder.Append(PendingCreation.PaneId).Append('|')
                .Append(PendingCreation.Type).Append('|')
                .Append(PendingCreation.Folder).Append('|')
                .Append(PendingCreation.Revision);
        }
        return Builder.ToString();
    }

    private void RebuildContentCreationRoot(UiHost Host)
    {
        ContentCreationNameInput = null;
        ContentCreationFeedbackText = null;

        var Pending = PendingCreation;
        var Definition = Pending is null
            ? null
            : ContentCreationTypes.FirstOrDefault(Item => string.Equals(Item.Type, Pending.Type, StringComparison.Ordinal));
        var TypeLabel = Definition?.Label ?? (Pending?.Type ?? "Content");
        var FolderSummary = Pending is null || Pending.Folder.Length == 0
            ? "Project / Content"
            : "Project / Content/" + Pending.Folder;
        var ExtensionSummary = Definition?.Extension ?? string.Empty;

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

        var HeaderStack = new VerticalStackWidget
        {
            Gap = 2.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        HeaderStack.AddChild(new TextWidget
        {
            Text = TypeLabel,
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
        HeaderStack.AddChild(new TextWidget
        {
            Text = FolderSummary,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        HeaderPanel.AddChild(HeaderStack);
        Root.AddChild(HeaderPanel);
        Root.AddChild(CreateContentCreationDivider());

        var Body = new VerticalStackWidget
        {
            Gap = 12.0f,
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

        var Card = new PanelWidget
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
                Padding = UiThickness.All(12.0f),
            },
        };

        var CardBody = new VerticalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var NameRow = new HorizontalStackWidget
        {
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        NameRow.AddChild(new TextWidget
        {
            Text = "Name",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(72.0f),
                Height = UiAxisSize.Fixed(26.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });

        var NameInput = new TextInputWidget
        {
            Id = "content-create-name",
            Value = CreationName,
            Placeholder = "Enter asset name",
            ActionName = "editor.content-create-name:",
            KeepFocusOnSubmit = true,
            Style = ContentCreationInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };
        NameInput.TextChanged += NextValue =>
        {
            CreationName = NextValue ?? string.Empty;
            if (ContentCreationFeedback.Length > 0)
            {
                UpdateContentCreationFeedbackInPlace(string.Empty, IsError: false);
            }
        };
        NameInput.TextCommitted += NextValue =>
        {
            CreationName = NextValue ?? string.Empty;
            if (ContentCreationFeedback.Length > 0)
            {
                UpdateContentCreationFeedbackInPlace(string.Empty, IsError: false);
            }
        };
        ContentCreationNameInput = NameInput;
        NameRow.AddChild(NameInput);
        CardBody.AddChild(NameRow);

        if (!string.IsNullOrEmpty(ExtensionSummary))
        {
            CardBody.AddChild(new TextWidget
            {
                Text = "Output: " + ExtensionSummary,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Mono,
                    FontSize = 10.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
        }

        Card.AddChild(CardBody);
        Body.AddChild(Card);

        var ActionsRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        ActionsRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "content-create-confirm",
            "Create",
            ConfirmContentCreation,
            Enabled: true,
            Accent: true,
            Danger: false,
            Selected: false,
            ActionName: "editor.content-create-confirm",
            Height: 28.0f));
        ActionsRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "content-create-cancel",
            "Cancel",
            CloseContentCreation,
            Enabled: true,
            Accent: false,
            Danger: false,
            Selected: false,
            ActionName: "editor.content-create-cancel",
            Height: 28.0f));
        Body.AddChild(ActionsRow);

        Root.AddChild(Body);
        Root.AddChild(CreateContentCreationDivider());

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(42.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };

        var FeedbackWidget = new TextWidget
        {
            Id = "content-create-feedback",
            Text = ContentCreationFeedback,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = ContentCreationFeedbackIsError
                    ? AssetEditorRetainedUi.DangerColor
                    : AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Wrap,
            },
        };
        ContentCreationFeedbackText = FeedbackWidget;
        FooterPanel.AddChild(FeedbackWidget);
        Root.AddChild(FooterPanel);

        Host.Root = Root;
    }

    private static PanelWidget CreateContentCreationDivider()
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
}
