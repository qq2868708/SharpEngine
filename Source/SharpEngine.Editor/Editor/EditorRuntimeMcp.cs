using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string McpSettingsHost = "settings.mcp";
    private const string McpSettingsSlotId = "standalone.settings.mcp";
    private const string McpSettingsElementId = "standaloneCanvas-settings-mcp";

    private static readonly UiInteractiveStyle McpSettingsInputStyle = new()
    {
        StyleId = "mcp-settings.input",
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

    private readonly int McpOwnerThread = Environment.CurrentManagedThreadId;
    private McpHttpServer? McpHttp;
    private McpConfiguration McpConfigurationValue = new();
    private string McpConfigurationPath = string.Empty;
    private string? McpObservedFile;
    private string? McpDiagnostic;
    private string McpPortDraft = string.Empty;
    private string McpFeedbackMessage = "Ready";
    private bool McpFeedbackIsError;
    private bool McpSettingsOpen;
    private int McpSettingsStructureVersion = 1;
    private ulong McpRevision;
    private ulong McpDraftRevision;
    private long McpNextPoll;
    private StandaloneRetainedWindowHost? McpSettingsWindow;
    private TextInputWidget? McpPortInput;
    private TextWidget? McpFeedbackText;

    private void InitializeMcp()
    {
        var OverridePath = Environment.GetEnvironmentVariable("SHARPENGINE_MCP_CONFIG");
        McpConfigurationPath = Path.GetFullPath(string.IsNullOrWhiteSpace(OverridePath)
            ? Path.Combine(_projectRoot ?? _engineRoot, "Config", "Mcp.json") : OverridePath);
        if (!HasLiveUi)
        {
            return;
        }
        _mcpSession = new EditorMcpSessionHost(this);
        try
        {
            if (!File.Exists(McpConfigurationPath))
            {
                McpConfigurationValue.Save(McpConfigurationPath);
            }
            McpObservedFile = File.ReadAllText(McpConfigurationPath);
            var Configuration = McpConfiguration.Parse(McpObservedFile);
            McpConfigurationValue = Configuration;
            McpHttp = new McpHttpServer(_mcpSession, Configuration.Port);
            McpRevision++;
            SharpLog.Info("MCP", $"HTTP endpoint started: {McpHttp.Endpoint}");
        }
        catch (Exception Error) when (IsMcpConfigurationError(Error))
        {
            SetMcpDiagnostic(Error.Message);
        }
        RefreshExtensionUi();
    }

    public string DescribeMcpJson() { return DescribeMcpState().ToJsonString(); }

    private JsonObject DescribeMcpState()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["revision"] = McpRevision,
            ["sessionId"] = McpSessionDescriptor?.SessionId,
            ["configurationPath"] = McpConfigurationPath,
            ["configuredPort"] = McpConfigurationValue.Port,
            ["activePort"] = McpHttp?.Port,
            ["endpoint"] = McpHttp?.Endpoint,
            ["running"] = McpHttp is not null,
            ["diagnostic"] = McpDiagnostic,
            ["settingsOpen"] = McpSettingsOpen,
        };
    }

    // Editor preference + external effect: explicit confirmation saves and
    // restarts the transport; it does not create a World Undo transaction.
    public JsonObject ConfigureMcp(int Port, ulong ExpectedRevision)
    {
        if (Environment.CurrentManagedThreadId != McpOwnerThread)
        {
            return McpFailure("MCP_WRONG_THREAD", "MCP configuration must run on the editor thread");
        }
        if (ExpectedRevision != McpRevision)
        {
            return McpFailure("MCP_REVISION_CONFLICT", "MCP configuration changed; reopen settings and retry");
        }
        if (_mcpSession is null)
        {
            return McpFailure("MCP_SESSION_UNAVAILABLE", "No live Editor MCP session is available");
        }
        try
        {
            var Configuration = new McpConfiguration
            {
                Port = Port,
            };
            ApplyMcpConfiguration(Configuration, Save: true);
            SetStatus($"MCP restarted · {McpHttp!.Endpoint}");
            return new JsonObject
            {
                ["schemaVersion"] = 1,
                ["success"] = true,
                ["mcp"] = DescribeMcpState(),
            };
        }
        catch (Exception Error) when (IsMcpConfigurationError(Error))
        {
            SetMcpDiagnostic(Error.Message);
            return McpFailure("MCP_CONFIGURATION_FAILED", Error.Message);
        }
    }

    private void ApplyMcpConfiguration(McpConfiguration Configuration, bool Save)
    {
        McpConfiguration.ValidatePort(Configuration.Port);
        var Previous = McpHttp;
        var RestartSamePort = Previous?.Port == Configuration.Port;
        McpHttpServer? Replacement = null;
        try
        {
            if (RestartSamePort)
            {
                Previous!.Dispose();
                McpHttp = null;
            }
            // Acquire the requested port before touching the savepoint or the
            // previous endpoint, so a busy port leaves the running service intact.
            Replacement = new McpHttpServer(_mcpSession!, Configuration.Port);
            if (Save)
            {
                Configuration.Save(McpConfigurationPath);
            }
        }
        catch
        {
            Replacement?.Dispose();
            if (RestartSamePort)
            {
                McpHttp = new McpHttpServer(_mcpSession!, McpConfigurationValue.Port);
            }
            throw;
        }
        McpHttp = Replacement;
        if (!RestartSamePort)
        {
            Previous?.Dispose();
        }
        McpConfigurationValue = Configuration;
        if (Save)
        {
            McpObservedFile = Configuration.ToJson();
        }
        McpDiagnostic = null;
        McpRevision++;
        RefreshExtensionUi();
    }

    private JsonObject McpFailure(string Code, string Message)
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["success"] = false,
            ["diagnostics"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = Code,
                    ["severity"] = "error",
                    ["objectId"] = "editor.mcp",
                    ["fieldPath"] = "port",
                    ["expected"] = "an available local port from 1 to 65535 and the current revision",
                    ["actual"] = Message,
                    ["stateRevision"] = McpRevision,
                    ["retryable"] = true,
                    ["message"] = Message,
                },
            },
            ["mcp"] = DescribeMcpState(),
        };
    }

    private void PollMcpConfiguration()
    {
        if (_mcpSession is null || Environment.TickCount64 < McpNextPoll)
        {
            return;
        }
        McpNextPoll = Environment.TickCount64 + 1000;
        try
        {
            var Text = File.ReadAllText(McpConfigurationPath);
            if (Text == McpObservedFile)
            {
                return;
            }
            McpObservedFile = Text;
            var Configuration = McpConfiguration.Parse(Text);
            ApplyMcpConfiguration(Configuration, Save: false);
            SetStatus($"MCP configuration reloaded · {McpHttp!.Endpoint}");
        }
        catch (Exception Error) when (IsMcpConfigurationError(Error))
        {
            if (McpDiagnostic != Error.Message)
            {
                SetMcpDiagnostic(Error.Message);
            }
        }
    }

    private void SetMcpDiagnostic(string Message)
    {
        McpDiagnostic = Message;
        SharpLog.Error("MCP", Message);
        SetStatus("MCP: " + Message);
        RefreshExtensionUi();
    }

    private static bool IsMcpConfigurationError(Exception Error)
    {
        return Error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            ArgumentException or HttpListenerException or InvalidOperationException;
    }

    private string McpToolbarLabel()
    {
        var Port = McpHttp?.Port ?? McpConfigurationValue.Port;
        return $"MCP : {Port}" + (McpHttp is null ? " · Offline" : string.Empty);
    }

    internal UiHost GetMcpSettingsUiHost()
    {
        if (string.IsNullOrEmpty(McpPortDraft))
        {
            McpPortDraft = McpConfigurationValue.Port.ToString(CultureInfo.InvariantCulture);
        }
        var Window = EnsureMcpSettingsWindow();
        Window.EnsureHeadlessLayout();
        return Window.Host;
    }

    private void UpdateMcpSettingsWindow(float DeltaSeconds)
    {
        McpSettingsWindow?.Update(DeltaSeconds);
    }

    private StandaloneRetainedWindowHost EnsureMcpSettingsWindow()
    {
        if (McpSettingsWindow is null)
        {
            McpSettingsWindow = new StandaloneRetainedWindowHost(
                this,
                McpSettingsHost,
                McpSettingsSlotId,
                McpSettingsElementId,
                BuildMcpSettingsSignature,
                RebuildMcpSettingsRoot,
                OnAfterInput: null,
                FallbackWidth: 560.0f,
                FallbackHeight: 320.0f);
        }
        return McpSettingsWindow;
    }

    private void OpenMcpSettings()
    {
        if (McpSettingsOpen)
        {
            CreateStandaloneDockWindow(McpSettingsHost, "MCP Settings");
            return;
        }
        McpDraftRevision = McpRevision;
        McpPortDraft = McpConfigurationValue.Port.ToString(CultureInfo.InvariantCulture);
        McpFeedbackMessage = McpDiagnostic ?? "Ready";
        McpFeedbackIsError = !string.IsNullOrEmpty(McpDiagnostic);
        McpSettingsStructureVersion++;

        var Window = EnsureMcpSettingsWindow();
        if (!Window.Open("MCP Settings"))
        {
            SetStatus("MCP Settings requires the document UI host");
            return;
        }
        McpSettingsOpen = true;
    }

    private bool HandleMcpAction(string HostId, string Action)
    {
        if (Action == "editor.mcp-open")
        {
            OpenMcpSettings();
            return true;
        }
        if ((HostId == McpSettingsHost && Action is "window.closed" or "window.close-requested") ||
            Action == "editor.mcp-cancel")
        {
            CloseMcpSettings();
            return true;
        }
        if (!Action.StartsWith("editor.mcp-", StringComparison.Ordinal))
        {
            return false;
        }
        if (!McpSettingsOpen)
        {
            return true;
        }
        if (Action.StartsWith("editor.mcp-port:", StringComparison.Ordinal))
        {
            // Keep the input alive throughout its Change event to retain focus.
            McpPortDraft = Action["editor.mcp-port:".Length..];
            if (McpPortInput is not null &&
                !string.Equals(McpPortInput.DraftText, McpPortDraft, StringComparison.Ordinal))
            {
                McpPortInput.SetText(McpPortDraft);
            }
            McpSettingsWindow?.Update(0.0f);
        }
        else if (Action == "editor.mcp-confirm")
        {
            ConfirmMcpSettings();
        }
        return true;
    }

    private void ConfirmMcpSettings()
    {
        if (!McpSettingsOpen)
        {
            return;
        }
        var Draft = McpPortInput is not null ? McpPortInput.DraftText : McpPortDraft;
        McpPortDraft = Draft;
        var Valid = int.TryParse(Draft, NumberStyles.None, CultureInfo.InvariantCulture, out var Port);
        var Result = Valid ? ConfigureMcp(Port, McpDraftRevision) :
            McpFailure("MCP_PORT_INVALID", "Enter a port between 1 and 65535");
        if (Result["success"]?.GetValue<bool>() == true)
        {
            CloseMcpSettings();
        }
        else
        {
            var Message = Result["diagnostics"]?[0]?["message"]?.GetValue<string>() ?? "MCP configuration failed";
            UpdateMcpFeedbackInPlace(Message, IsError: true);
            SetStatus("MCP: " + Message);
        }
    }

    private void UpdateMcpFeedbackInPlace(string Message, bool IsError)
    {
        McpFeedbackMessage = Message ?? string.Empty;
        McpFeedbackIsError = IsError;
        if (McpFeedbackText is not null)
        {
            McpFeedbackText.Text = McpFeedbackMessage;
            McpFeedbackText.LocalStyle = McpFeedbackText.LocalStyle with
            {
                TextColor = IsError ? AssetEditorRetainedUi.DangerColor : AssetEditorRetainedUi.TextMutedColor,
            };
        }
        McpSettingsWindow?.Update(0.0f);
    }

    private string BuildMcpSettingsSignature()
    {
        var Builder = new StringBuilder();
        Builder.Append(McpSettingsStructureVersion).Append('|')
            .Append(McpHttp?.Endpoint ?? "Offline").Append('|')
            .Append(McpConfigurationPath);
        return Builder.ToString();
    }

    private void RebuildMcpSettingsRoot(UiHost Host)
    {
        McpPortInput = null;
        McpFeedbackText = null;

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
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        HeaderRow.AddChild(new TextWidget
        {
            Text = "MCP Settings",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 13.5f,
                TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "mcp-cancel",
            "Cancel",
            CloseMcpSettings,
            Enabled: true,
            Accent: false,
            Danger: false,
            Selected: false,
            ActionName: "editor.mcp-cancel",
            Height: 28.0f));
        HeaderRow.AddChild(AssetEditorRetainedUi.CreateButton(
            "mcp-confirm",
            "Confirm & Restart",
            ConfirmMcpSettings,
            Enabled: true,
            Accent: true,
            Danger: false,
            Selected: false,
            ActionName: "editor.mcp-confirm",
            Height: 28.0f));
        HeaderPanel.AddChild(HeaderRow);
        Root.AddChild(HeaderPanel);
        Root.AddChild(CreateMcpDivider());

        var BodyScroll = new ScrollViewWidget
        {
            Id = "mcp-settings-scroll",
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

        var Body = new VerticalStackWidget
        {
            Gap = 12.0f,
            Padding = UiThickness.All(14.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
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

        var Fields = new VerticalStackWidget
        {
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var PortInput = new TextInputWidget
        {
            Id = "mcp-port",
            Value = McpPortDraft,
            Placeholder = "1 - 65535",
            ActionName = "editor.mcp-port:",
            KeepFocusOnSubmit = true,
            Style = McpSettingsInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
        };
        PortInput.TextChanged += NextValue =>
        {
            McpPortDraft = NextValue ?? string.Empty;
        };
        PortInput.TextCommitted += NextValue =>
        {
            McpPortDraft = NextValue ?? string.Empty;
        };
        McpPortInput = PortInput;
        Fields.AddChild(CreateMcpLabeledRow("Port", "Confirm to save and restart MCP immediately.", PortInput));
        Fields.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Endpoint",
            McpHttp?.Endpoint ?? "Offline",
            "mcp-endpoint"));
        Fields.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Configuration file",
            McpConfigurationPath,
            "mcp-configuration-file"));

        Card.AddChild(Fields);
        Body.AddChild(Card);
        BodyScroll.AddChild(Body);
        Root.AddChild(BodyScroll);
        Root.AddChild(CreateMcpDivider());

        var FooterPanel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(44.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
            },
        };
        var FeedbackWidget = new TextWidget
        {
            Id = "mcp-feedback",
            Text = McpFeedbackMessage,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = McpFeedbackIsError
                    ? AssetEditorRetainedUi.DangerColor
                    : AssetEditorRetainedUi.TextMutedColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Wrap,
            },
        };
        McpFeedbackText = FeedbackWidget;
        FooterPanel.AddChild(FeedbackWidget);
        Root.AddChild(FooterPanel);

        Host.Root = Root;
    }

    private static HorizontalStackWidget CreateMcpLabeledRow(string Label, string? Hint, UiWidget Control)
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

        var LabelStack = new VerticalStackWidget
        {
            Gap = 1.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(140.0f),
                Height = UiAxisSize.Auto,
                VerticalAlignment = UiAlignment.Center,
            },
        };
        LabelStack.AddChild(new TextWidget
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
            LabelStack.AddChild(new TextWidget
            {
                Text = Hint,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 9.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
        }

        Row.AddChild(LabelStack);
        Row.AddChild(Control);
        return Row;
    }

    private static PanelWidget CreateMcpDivider()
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

    private void CloseMcpSettings()
    {
        McpSettingsOpen = false;
        McpSettingsWindow?.Close(DestroyNativeWindow: true);
    }

    private void ShutdownMcp()
    {
        McpHttp?.Dispose();
        McpHttp = null;
        CloseMcpSettings();
        McpSettingsWindow?.Dispose();
        McpSettingsWindow = null;
        McpPortInput = null;
        McpFeedbackText = null;
        _mcpSession?.Dispose();
        _mcpSession = null;
    }
}
