using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string ProjectPluginsHost = "settings.plugins";
    private const string ProjectPluginsSlotId = "standalone.settings.plugins";
    private const string ProjectPluginsElementId = "standaloneCanvas-settings-plugins";

    private Task<JsonObject>? ProjectPluginsWork;
    private string ProjectPluginsOperation = "";
    private JsonArray ProjectPluginsList = new();
    private JsonObject? ProjectPluginsPlan;
    private string? ProjectPluginsDiagnostic;
    private ulong ProjectPluginsRevision;
    private int ProjectPluginsViewVersion = 1;
    private bool ProjectPluginsOpen;
    private bool ProjectPluginsRestartRequired;
    private bool ProjectPluginsPreviousRestart;
    private string? ProjectPluginsManifestBeforeApply;
    private StandaloneRetainedWindowHost? ProjectPluginsWindow;

    public string DescribeProjectPluginsJson()
    {
        return ProjectPluginsState().ToJsonString();
    }

    private JsonObject ProjectPluginsState()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["revision"] = ProjectPluginsRevision,
            ["projectManifest"] = _projectManifest,
            ["busy"] = ProjectPluginsWork is not null,
            ["operation"] = ProjectPluginsOperation,
            ["plugins"] = ProjectPluginsList.DeepClone(),
            ["pendingPlan"] = ProjectPluginsPlan?.DeepClone(),
            ["diagnostic"] = ProjectPluginsDiagnostic,
            ["restartRequired"] = ProjectPluginsRestartRequired,
            ["settingsOpen"] = ProjectPluginsOpen,
        };
    }

    public JsonObject RequestProjectPlugins(string Operation, ulong ExpectedRevision,
        string? PluginId = null, string? ExpectedPlan = null)
    {
        if (Environment.CurrentManagedThreadId != McpOwnerThread || _projectManifest is null ||
            ExpectedRevision != ProjectPluginsRevision || ProjectPluginsWork is not null)
        {
            throw new InvalidOperationException("PLUGINS_REVISION_CONFLICT: Read plugins.describe and retry when idle on the Editor thread");
        }
        if (Operation == "cancel")
        {
            ProjectPluginsPlan = null;
            ProjectPluginsRevision++;
            RefreshProjectPlugins();
            return ProjectPluginsState();
        }
        if (PlayState != EditorPlayState.Stopped)
        {
            throw new InvalidOperationException("PLUGINS_STOP_REQUIRED: Stop Play before changing project Plugin configuration");
        }
        var Arguments = new List<string>();
        switch (Operation)
        {
            case "analyze":
                Arguments.Add("plugins");
                break;
            case "plan-enable":
            case "plan-disable":
                if (string.IsNullOrWhiteSpace(PluginId))
                {
                    throw new ArgumentException("A Plugin id is required");
                }
                Arguments.AddRange(["plan-plugin", "--plugin", PluginId, "--action", Operation == "plan-enable" ? "enable" : "disable"]);
                break;
            case "apply":
                var PlanId = ProjectPluginsPlan?["planId"]?.GetValue<string>();
                if (PlanId is null || ExpectedPlan != PlanId || ProjectPluginsPlan!["blockers"]!.AsArray().Count > 0 ||
                    ProjectPluginsPlan["changes"]!.AsArray().Count == 0)
                {
                    throw new InvalidOperationException("PLUGINS_PLAN_REQUIRED: Preview an unblocked plan and confirm its exact planId");
                }
                Arguments.AddRange([
                    "apply-plugin", "--plugin", ProjectPluginsPlan["pluginId"]!.GetValue<string>(),
                    "--action", ProjectPluginsPlan["enable"]!.GetValue<bool>() ? "enable" : "disable",
                    "--expected-plan", PlanId,
                ]);
                ProjectPluginsPreviousRestart = ProjectPluginsRestartRequired;
                ProjectPluginsManifestBeforeApply = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_projectManifest)));
                ProjectPluginsRestartRequired = true;
                break;
            default:
                throw new ArgumentException($"Unknown Plugin operation: {Operation}");
        }
        ProjectPluginsOperation = Operation;
        ProjectPluginsDiagnostic = null;
        ProjectPluginsWork = Task.Run(() => RunProjectPluginsTool(Arguments));
        ProjectPluginsRevision++;
        RefreshProjectPlugins();
        return ProjectPluginsState();
    }

    private JsonObject RunProjectPluginsTool(IReadOnlyList<string> Arguments)
    {
        var Configuration = Directory.GetParent(Path.GetDirectoryName(typeof(EditorRuntime).Assembly.Location)!)!.Name;
        var Executable = Path.Combine(_engineRoot, "Binaries", "Win64", Configuration, "Tools", "SharpEngine.ProjectSelector.exe");
        if (!File.Exists(Executable))
        {
            throw new FileNotFoundException("Build the matching Project Selector tool before analyzing Plugins", Executable);
        }
        var DirectoryPath = Path.Combine(_projectRoot!, "Saved", "PluginConfiguration");
        Directory.CreateDirectory(DirectoryPath);
        var OutputPath = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var Start = new ProcessStartInfo(Executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = _projectRoot!,
            };
            foreach (var Argument in Arguments.Concat(new[]
                     {
                         "--project", _projectManifest!, "--engine-root", _engineRoot,
                         "--no-ui", "--output", OutputPath,
                     }))
            {
                Start.ArgumentList.Add(Argument);
            }
            using var Process = System.Diagnostics.Process.Start(Start) ?? throw new IOException("Could not analyze project Plugins");
            var Output = Process.StandardOutput.ReadToEndAsync();
            var Errors = Process.StandardError.ReadToEndAsync();
            if (!Process.WaitForExit(180000))
            {
                Process.Kill(true);
                throw new IOException("Plugin analysis timed out");
            }
            Task.WaitAll(Output, Errors);
            var Result = File.Exists(OutputPath) ? JsonNode.Parse(File.ReadAllText(OutputPath))!.AsObject() :
                throw new IOException(Output.Result + Errors.Result);
            var Error = Result["error"]?.GetValue<string>();
            if (Error is not null)
            {
                throw new InvalidDataException(Error);
            }
            return Result;
        }
        finally
        {
            File.Delete(OutputPath);
        }
    }

    private void TickProjectPlugins()
    {
        if (ProjectPluginsWork is null || !ProjectPluginsWork.IsCompleted)
        {
            return;
        }
        var Work = ProjectPluginsWork;
        ProjectPluginsWork = null;
        try
        {
            var Result = Work.GetAwaiter().GetResult();
            if (ProjectPluginsOperation == "analyze")
            {
                ProjectPluginsList = Result["plugins"]!.DeepClone().AsArray();
                ProjectPluginsPlan = null;
            }
            else if (ProjectPluginsOperation == "apply")
            {
                foreach (var Change in Result["changes"]!.AsArray())
                {
                    var Plugin = ProjectPluginsList.FirstOrDefault(Item => Item!["id"]!.GetValue<string>() == Change!["id"]!.GetValue<string>());
                    if (Plugin is not null)
                    {
                        Plugin["enabled"] = Change!["enabled"]!.GetValue<bool>();
                    }
                }
                ProjectPluginsPlan = null;
                SetStatus("Plugin configuration saved; rebuild and restart Editor to activate it");
            }
            else
            {
                ProjectPluginsPlan = Result;
            }
        }
        catch (Exception Error)
        {
            ProjectPluginsDiagnostic = Error.Message;
            ProjectPluginsPlan = null;
            if (ProjectPluginsOperation == "apply")
            {
                var ManifestUnchanged = false;
                try
                {
                    ManifestUnchanged = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_projectManifest!))) == ProjectPluginsManifestBeforeApply;
                }
                catch (Exception ReadError) when (ReadError is IOException or UnauthorizedAccessException)
                {
                }
                ProjectPluginsRestartRequired = ProjectPluginsPreviousRestart || !ManifestUnchanged;
            }
        }
        ProjectPluginsOperation = "";
        ProjectPluginsRevision++;
        RefreshProjectPlugins();
    }

    internal UiHost GetPluginsUiHost()
    {
        var Window = EnsureProjectPluginsWindow();
        Window.EnsureHeadlessLayout();
        return Window.Host;
    }

    private void UpdatePluginsWindow(float DeltaSeconds)
    {
        ProjectPluginsWindow?.Update(DeltaSeconds);
    }

    private void ShutdownProjectPlugins()
    {
        ProjectPluginsOpen = false;
        ProjectPluginsWindow?.Dispose();
        ProjectPluginsWindow = null;
    }

    private StandaloneRetainedWindowHost EnsureProjectPluginsWindow()
    {
        if (ProjectPluginsWindow is null)
        {
            ProjectPluginsWindow = new StandaloneRetainedWindowHost(
                this,
                ProjectPluginsHost,
                ProjectPluginsSlotId,
                ProjectPluginsElementId,
                BuildProjectPluginsSignature,
                RebuildProjectPluginsRoot,
                OnAfterInput: null,
                FallbackWidth: 680.0f,
                FallbackHeight: 500.0f);
        }
        return ProjectPluginsWindow;
    }

    private void CloseProjectPlugins()
    {
        ProjectPluginsOpen = false;
        ProjectPluginsWindow?.Close(DestroyNativeWindow: true);
    }

    private bool HandleProjectPluginsAction(string HostId, string Action)
    {
        if (HostId == ProjectPluginsHost && Action is "window.closed" or "window.close-requested")
        {
            CloseProjectPlugins();
            return true;
        }
        if (Action == "editor.project-plugins")
        {
            if (_projectManifest is null)
            {
                return true;
            }
            var Window = EnsureProjectPluginsWindow();
            if (!Window.Open("Project Plugins"))
            {
                return true;
            }
            ProjectPluginsOpen = true;
            RefreshProjectPlugins();
            return true;
        }
        const string Prefix = "editor.plugins:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        InvokeProjectPluginsAction(Action[Prefix.Length..]);
        return true;
    }

    private void InvokeProjectPluginsAction(string CommandPayload)
    {
        var Parts = CommandPayload.Split(':', 2);
        try
        {
            RequestProjectPlugins(
                Parts[0],
                ProjectPluginsRevision,
                Parts.Length > 1 ? Parts[1] : null,
                ProjectPluginsPlan?["planId"]?.GetValue<string>());
        }
        catch (Exception Error)
        {
            ProjectPluginsDiagnostic = Error.Message;
            RefreshProjectPlugins();
        }
    }

    private void RefreshProjectPlugins()
    {
        ProjectPluginsViewVersion++;
        if (!ProjectPluginsOpen || ProjectPluginsWindow is null)
        {
            return;
        }
        ProjectPluginsWindow.Sync(Force: true);
        ProjectPluginsWindow.Update(0.0f);
    }

    private string BuildProjectPluginsSignature()
    {
        var Builder = new StringBuilder();
        Builder.Append(ProjectPluginsViewVersion).Append('|')
            .Append(ProjectPluginsRevision).Append('|')
            .Append(PlayState).Append('|')
            .Append(ProjectPluginsWork is not null ? '1' : '0').Append('|')
            .Append(ProjectPluginsRestartRequired ? '1' : '0').Append('|')
            .Append(ProjectPluginsPlan is not null ? '1' : '0').Append('|')
            .Append(ProjectPluginsList.Count).Append('|')
            .Append(ProjectPluginsDiagnostic ?? string.Empty);
        return Builder.ToString();
    }

    private void RebuildProjectPluginsRoot(UiHost Host)
    {
        var Disabled = ProjectPluginsWork is not null || PlayState != EditorPlayState.Stopped;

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
            Text = "项目插件",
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
            Text = "配置在重建并重新启动 Editor 后生效。依赖来自各模块的工程引用。",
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
            "plugins-analyze",
            "分析项目插件",
            () => InvokeProjectPluginsAction("analyze"),
            Enabled: !Disabled,
            Accent: true,
            Danger: false,
            Selected: false,
            ActionName: "editor.plugins:analyze",
            Height: 28.0f));
        HeaderPanel.AddChild(HeaderRow);
        Root.AddChild(HeaderPanel);
        Root.AddChild(CreateProjectPluginsDivider());

        var BodyScroll = new ScrollViewWidget
        {
            Id = "plugins-scroll",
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

        var Body = new VerticalStackWidget
        {
            Gap = 10.0f,
            Padding = UiThickness.All(14.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (ProjectPluginsWork is not null)
        {
            Body.AddChild(CreateProjectPluginsBanner(
                null,
                "正在分析与校验模块依赖…",
                AssetEditorRetainedUi.SurfaceColor,
                AssetEditorRetainedUi.AccentColor,
                AssetEditorRetainedUi.TextPrimaryColor));
        }

        if (ProjectPluginsRestartRequired)
        {
            Body.AddChild(CreateProjectPluginsBanner(
                "plugins-restart-required",
                "配置已变更：请重建项目并重新启动 Editor。",
                new UiColor(58, 46, 24, 255),
                AssetEditorRetainedUi.WarningColor,
                AssetEditorRetainedUi.TextPrimaryColor));
        }

        if (ProjectPluginsPlan is not null)
        {
            var Changes = ProjectPluginsPlan["changes"]!.AsArray();
            var Blockers = ProjectPluginsPlan["blockers"]!.AsArray();
            var PlanSection = AssetEditorRetainedUi.CreateSectionCard("完整变更清单", Changes.Count + " 项");

            var ChangeIndex = 0;
            foreach (var Change in Changes)
            {
                var Enabled = Change!["enabled"]!.GetValue<bool>();
                var PluginId = Change["id"]!.GetValue<string>();
                var ClearsExplicitDisable = Change["clearsExplicitDisable"]!.GetValue<bool>();
                var Summary = (Enabled ? "启用 " : "禁用 ") + PluginId +
                    (ClearsExplicitDisable ? " — 撤销项目显式禁用" : string.Empty);

                var RowPanel = new PanelWidget
                {
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                        BorderColor = AssetEditorRetainedUi.BorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Symmetric(10.0f, 7.0f),
                    },
                };
                RowPanel.AddChild(new TextWidget
                {
                    Id = "plugins-change-" + ChangeIndex,
                    Text = Summary,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.5f,
                        TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                        TextOverflow = UiTextOverflow.Wrap,
                    },
                });
                PlanSection.Body.AddChild(RowPanel);
                ChangeIndex++;
            }

            foreach (var Blocker in Blockers)
            {
                PlanSection.Body.AddChild(new TextWidget
                {
                    Text = Blocker!.GetValue<string>(),
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.5f,
                        TextColor = AssetEditorRetainedUi.DangerColor,
                        TextOverflow = UiTextOverflow.Wrap,
                    },
                });
            }

            var PlanActions = new HorizontalStackWidget
            {
                Gap = 8.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                    Margin = new UiThickness(0.0f, 4.0f, 0.0f, 0.0f),
                },
            };
            var CanConfirm = !Disabled && Blockers.Count == 0 && Changes.Count > 0;
            PlanActions.AddChild(AssetEditorRetainedUi.CreateButton(
                "plugins-confirm",
                "确认保存",
                () => InvokeProjectPluginsAction("apply"),
                Enabled: CanConfirm,
                Accent: true,
                Danger: false,
                Selected: false,
                ActionName: "editor.plugins:apply",
                Height: 28.0f));
            PlanActions.AddChild(AssetEditorRetainedUi.CreateButton(
                "plugins-cancel",
                "取消",
                () => InvokeProjectPluginsAction("cancel"),
                Enabled: !Disabled,
                Accent: false,
                Danger: false,
                Selected: false,
                ActionName: "editor.plugins:cancel",
                Height: 28.0f));
            PlanSection.Body.AddChild(PlanActions);
            Body.AddChild(PlanSection.Card);
        }
        else
        {
            var Index = 0;
            foreach (var Plugin in ProjectPluginsList)
            {
                var PluginId = Plugin!["id"]!.GetValue<string>();
                var IsEnabled = Plugin["enabled"]!.GetValue<bool>();
                var PluginIndex = Index;

                var RowCard = new PanelWidget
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
                        Padding = UiThickness.Symmetric(10.0f, 8.0f),
                    },
                };

                var Row = new HorizontalStackWidget
                {
                    Gap = 8.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };

                var InfoColumn = new VerticalStackWidget
                {
                    Gap = 2.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                        VerticalAlignment = UiAlignment.Center,
                    },
                };
                InfoColumn.AddChild(new TextWidget
                {
                    Text = PluginId,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontRole = UiFontRole.Bold,
                        FontSize = 12.0f,
                        TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                InfoColumn.AddChild(new TextWidget
                {
                    Text = IsEnabled ? "配置已启用" : "配置已禁用",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(16.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.0f,
                        TextColor = IsEnabled ? AssetEditorRetainedUi.SuccessColor : AssetEditorRetainedUi.TextMutedColor,
                        VerticalAlignment = UiVerticalAlignment.Center,
                    },
                });

                Row.AddChild(InfoColumn);
                Row.AddChild(AssetEditorRetainedUi.CreateButton(
                    "plugins-enable-" + PluginIndex,
                    "预览启用",
                    () => InvokeProjectPluginsAction("plan-enable:" + PluginId),
                    Enabled: !Disabled,
                    Accent: false,
                    Danger: false,
                    Selected: false,
                    ActionName: "editor.plugins:plan-enable:" + PluginId,
                    Height: 26.0f));
                Row.AddChild(AssetEditorRetainedUi.CreateButton(
                    "plugins-disable-" + PluginIndex,
                    "预览禁用",
                    () => InvokeProjectPluginsAction("plan-disable:" + PluginId),
                    Enabled: !Disabled,
                    Accent: false,
                    Danger: false,
                    Selected: false,
                    ActionName: "editor.plugins:plan-disable:" + PluginId,
                    Height: 26.0f));

                RowCard.AddChild(Row);
                Body.AddChild(RowCard);
                Index++;
            }
        }

        if (ProjectPluginsDiagnostic is not null)
        {
            Body.AddChild(CreateProjectPluginsBanner(
                null,
                ProjectPluginsDiagnostic,
                new UiColor(64, 30, 34, 255),
                AssetEditorRetainedUi.DangerColor,
                new UiColor(255, 224, 226, 255)));
        }

        BodyScroll.AddChild(Body);
        Root.AddChild(BodyScroll);
        Host.Root = Root;
    }

    private static PanelWidget CreateProjectPluginsBanner(
        string? TextId,
        string Message,
        UiColor Background,
        UiColor Border,
        UiColor Foreground)
    {
        var Panel = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = Background,
                BorderColor = Border,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.Symmetric(10.0f, 8.0f),
            },
        };
        Panel.AddChild(new TextWidget
        {
            Id = TextId ?? string.Empty,
            Text = Message,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = Foreground,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });
        return Panel;
    }

    private static PanelWidget CreateProjectPluginsDivider()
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
