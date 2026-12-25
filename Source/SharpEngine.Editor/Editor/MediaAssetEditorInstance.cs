using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class MediaAssetEditorInstance : IAssetEditorInstance
{
    private static readonly UiColor PreviewSurfaceBackground = AssetEditorRetainedUi.RecessedWellColor;
    private static readonly UiColor DarkBackdropColor = new(21, 28, 37, 255);
    private static readonly UiColor LightBackdropColor = new(183, 190, 198, 255);
    private static readonly UiColor BorderColor = AssetEditorRetainedUi.BorderColor;
    private static readonly UiColor PrimaryTextColor = AssetEditorRetainedUi.TextPrimaryColor;
    private static readonly UiColor MutedTextColor = AssetEditorRetainedUi.TextMutedColor;
    private static readonly UiColor WaveformBarColor = new(72, 198, 178, 255);
    private static readonly UiColor PlayingBadgeBackground = new(30, 82, 74, 255);
    private static readonly UiColor PlayingBadgeBorder = new(72, 198, 178, 255);
    private static readonly UiColor StoppedBadgeBackground = new(38, 44, 54, 255);
    private static readonly UiColor StoppedBadgeBorder = new(64, 74, 90, 255);
    private static readonly UiColor ErrorBannerBackground = new(72, 32, 38, 255);
    private static readonly UiColor ErrorBannerBorder = new(186, 74, 86, 255);
    private static readonly UiColor ErrorBannerText = new(255, 214, 219, 255);

    private readonly EditorAssetOpenContext Context;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private SourceImagePreview? Image;
    private SourceAudioPreview? Audio;
    private TextureAsset? TextureDescriptor;
    private AudioClipAsset? AudioDescriptor;
    private string Diagnostic = string.Empty;
    private long ByteLength;
    private float PollTime;
    private bool LightBackground = true;
    private int ReloadVersion;

    public MediaAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "media");
        RetainedPanes.RegisterPane(
            "preview",
            () => $"{ReloadVersion}|{LightBackground}|{Audio?.Playing == true}|{Diagnostic}|{Image?.PreviewPath ?? string.Empty}",
            BuildPreviewPaneRoot,
            760.0f,
            520.0f);
        RetainedPanes.RegisterPane(
            "details",
            () => $"{ReloadVersion}|{ByteLength}|{Diagnostic}|{Audio?.Duration}|{Audio?.Channels}|{Audio?.SampleRate}",
            BuildDetailsPaneRoot,
            340.0f,
            520.0f);
        Reload();
    }

    public AssetDescriptor Asset
    {
        get
        {
            return Context.Asset;
        }
    }

    public string EditorId
    {
        get
        {
            return Asset.Type == "Texture" ? "texture-editor" : "audio-editor";
        }
    }

    public string Title
    {
        get
        {
            return Asset.Name;
        }
    }

    public string PrimaryPaneId
    {
        get
        {
            return "preview";
        }
    }

    public bool IsDirty
    {
        get
        {
            return false;
        }
    }

    public bool IsReadOnly
    {
        get
        {
            return true;
        }
    }

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("preview", "Preview", false),
        new("details", "Source File"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("reload", "Reload File", "File", 100, "reset", true),
        new("background", "Toggle Background", "View", 100, "texture", true),
        new("play", "Play From Start", "Preview", 100, "play", true),
        new("stop", "Stop", "Preview", 110, "stop", true),
    ];

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "asset.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.72f,
                    First = AssetEditorInstanceUtilities.Tabs("asset.preview", "asset.preview.tabs", "preview"),
                    Second = AssetEditorInstanceUtilities.Tabs("asset.details", "asset.details.tabs", "details"),
                },
            },
            HiddenPaneIds = [],
            ContentManagers = [],
            ActiveContentManagerId = string.Empty,
        };
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "reload" => true,
            "background" => Image is not null,
            "play" => Audio?.CanPlay == true,
            "stop" => Audio?.Playing == true,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (!CanExecuteCommand(CommandId))
        {
            return;
        }
        try
        {
            switch (CommandId)
            {
                case "reload":
                    Reload();
                    break;
                case "background":
                    LightBackground = !LightBackground;
                    RetainedPanes.SyncPane("preview", true);
                    break;
                case "play":
                    Audio!.Play();
                    Diagnostic = string.Empty;
                    RetainedPanes.SyncAll();
                    break;
                case "stop":
                    Audio!.Stop();
                    RetainedPanes.SyncPane("preview");
                    break;
            }
        }
        catch (Exception Error) when (Error is InvalidOperationException or FormatException)
        {
            Diagnostic = Error.Message;
            Context.SetStatus(Diagnostic);
            RetainedPanes.SyncAll();
        }
    }

    public bool TryHandleAction(string Action) { return false; }

    public void Save() { throw new InvalidOperationException("Media source previews are read only."); }

    public void Update(float DeltaSeconds)
    {
        PollTime += DeltaSeconds;
        if (PollTime >= 0.25f && Audio?.Playing == true)
        {
            PollTime = 0.0f;
            var WasPlaying = Audio.Playing;
            try
            {
                Audio.Update();
                if (WasPlaying != Audio.Playing)
                {
                    RetainedPanes.SyncPane("preview");
                }
            }
            catch (InvalidOperationException Error)
            {
                Diagnostic = Error.Message;
                Audio.Dispose();
                RetainedPanes.SyncAll();
            }
        }
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" or "details" => RetainedPanes.BuildViewportMarkup(PaneId),
            _ => string.Empty,
        };
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["sourceFile"] = Context.IsSourceFile,
            ["relativePath"] = Asset.RelativePath,
            ["readOnly"] = true,
            ["dirty"] = false,
            ["bytes"] = ByteLength,
            ["diagnostic"] = Diagnostic,
            ["width"] = Image?.Width,
            ["height"] = Image?.Height,
            ["previewWidth"] = Image?.PreviewWidth,
            ["previewHeight"] = Image?.PreviewHeight,
            ["background"] = LightBackground ? "light" : "dark",
            ["textureAsset"] = TextureDescriptor is null ? null : new JsonObject
            {
                ["sourcePath"] = TextureDescriptor.SourcePath,
                ["colorSpace"] = TextureDescriptor.ColorSpace == TextureColorSpace.Srgb ? "sRGB" : "Linear",
                ["wrapU"] = TextureDescriptor.WrapU.ToString(),
                ["wrapV"] = TextureDescriptor.WrapV.ToString(),
                ["filter"] = TextureDescriptor.Filter.ToString(),
                ["generateMipmaps"] = TextureDescriptor.GenerateMipmaps,
            },
            ["audioAsset"] = AudioDescriptor is null ? null : new JsonObject
            {
                ["sourcePath"] = AudioDescriptor.SourcePath,
                ["defaultBus"] = AudioDescriptor.DefaultBus.ToString(),
                ["defaultVolume"] = AudioDescriptor.DefaultVolume,
                ["defaultLoop"] = AudioDescriptor.DefaultLoop,
                ["loadMode"] = AudioDescriptor.LoadMode.ToString(),
            },
            ["canPlay"] = Audio?.CanPlay == true,
            ["playing"] = Audio?.Playing == true,
            ["duration"] = Audio?.Duration,
            ["channels"] = Audio?.Channels,
            ["sampleRate"] = Audio?.SampleRate,
            ["bitsPerSample"] = Audio?.BitsPerSample,
            ["waveform"] = new JsonArray((Audio?.Peaks ?? []).Select(Peak => (JsonNode)JsonValue.Create(Peak)!).ToArray()),
        };
    }

    public void Dispose()
    {
        RetainedPanes.Dispose();
        ReleaseMediaResources();
    }

    private void ReleaseMediaResources()
    {
        Image?.Dispose();
        Image = null;
        Audio?.Dispose();
        Audio = null;
    }

    private void BuildPreviewPaneRoot(UiHost Host)
    {
        if (Image is not null)
        {
            var Root = new VerticalStackWidget
            {
                Id = "mediaTexturePreviewRoot",
                Gap = 8.0f,
                Padding = UiThickness.All(10.0f),
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = PreviewSurfaceBackground,
                },
            };

            if (Diagnostic.Length != 0)
            {
                Root.AddChild(CreateDiagnosticBanner("mediaDiagnostic", Diagnostic));
            }

            var HeaderRow = new HorizontalStackWidget
            {
                Id = "mediaTextureHeader",
                Gap = 10.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            HeaderRow.AddChild(new TextWidget
            {
                Id = "mediaTextureSummary",
                Text = $"{Image.Width} \u00D7 {Image.Height} px  |  Preview {Image.PreviewWidth} \u00D7 {Image.PreviewHeight}  |  Backdrop: {(LightBackground ? "Light" : "Dark")}",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = MutedTextColor,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Root.AddChild(HeaderRow);

            var Backdrop = new PanelWidget
            {
                Id = "texturePreview",
                SemanticId = "texturePreview",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = LightBackground ? LightBackdropColor : DarkBackdropColor,
                    BorderColor = BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.All(16.0f),
                },
            };
            Backdrop.AddChild(new ImageWidget
            {
                Id = "texturePreviewImage",
                SemanticId = "texturePreviewImage",
                ImageAsset = Image.PreviewPath,
                PreserveAspect = true,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    HorizontalAlignment = UiAlignment.Center,
                    VerticalAlignment = UiAlignment.Center,
                },
            });
            Root.AddChild(Backdrop);

            Host.Root = Root;
            return;
        }

        if (Audio is not null)
        {
            var ScrollRoot = AssetEditorRetainedUi.CreateScrollRoot("audioPreview");
            var Content = ScrollRoot.Content;

            if (Diagnostic.Length != 0)
            {
                Content.AddChild(CreateDiagnosticBanner("mediaDiagnostic", Diagnostic));
            }

            var StatusLabel = Audio.Playing ? "Playing" : "Stopped";
            var StatusSection = AssetEditorRetainedUi.CreateSectionCard("Audio Preview", StatusLabel);
            var StatusRow = new HorizontalStackWidget
            {
                Id = "audioStatusRow",
                Gap = 10.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };

            var StateBadge = new PanelWidget
            {
                Id = "audioPlaybackBadge",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Auto,
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Audio.Playing ? PlayingBadgeBackground : StoppedBadgeBackground,
                    BorderColor = Audio.Playing ? PlayingBadgeBorder : StoppedBadgeBorder,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(8.0f, 3.0f),
                },
            };
            StateBadge.AddChild(new TextWidget
            {
                Id = "audioPlaybackStateText",
                Text = StatusLabel,
                HitTestVisible = false,
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 11.5f,
                    TextColor = PrimaryTextColor,
                },
            });
            StatusRow.AddChild(StateBadge);

            var DurationSummary = Audio.Duration is null
                ? "Duration: N/A"
                : Audio.Duration.Value.ToString("0.000", CultureInfo.InvariantCulture) + " s";
            var ChannelSummary = Audio.Channels is null
                ? "Channels: N/A"
                : Audio.Channels.Value == 1 ? "Mono" : Audio.Channels.Value.ToString(CultureInfo.InvariantCulture) + " ch";
            var RateSummary = Audio.SampleRate is null
                ? "Rate: N/A"
                : Audio.SampleRate.Value.ToString(CultureInfo.InvariantCulture) + " Hz";
            StatusRow.AddChild(new TextWidget
            {
                Id = "audioSummaryText",
                Text = $"{DurationSummary}  |  {ChannelSummary}  |  {RateSummary}",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = MutedTextColor,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            StatusSection.Body.AddChild(StatusRow);
            Content.AddChild(StatusSection.Card);

            var WaveSection = AssetEditorRetainedUi.CreateSectionCard(
                "Waveform",
                Audio.Peaks.Length > 0 ? Audio.Peaks.Length.ToString(CultureInfo.InvariantCulture) + " samples" : "Unavailable");
            if (Audio.Peaks.Length != 0)
            {
                var Waveform = new HorizontalStackWidget
                {
                    Id = "audioWaveform",
                    SemanticId = "audioWaveform",
                    Gap = 1.0f,
                    Padding = UiThickness.Symmetric(8.0f, 10.0f),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(200.0f),
                        ClipContent = true,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = DarkBackdropColor,
                        BorderColor = BorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 4.0f,
                    },
                };
                for (var Index = 0; Index < Audio.Peaks.Length; Index++)
                {
                    var Peak = Math.Clamp((float)Audio.Peaks[Index], 0.0f, 1.0f);
                    var BarHeight = MathF.Max(3.0f, Peak * 176.0f);
                    Waveform.AddChild(new PanelWidget
                    {
                        Id = "audioWaveformBar-" + Index,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(BarHeight),
                            VerticalAlignment = UiAlignment.Center,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = WaveformBarColor,
                            BorderThickness = 0.0f,
                            CornerRadius = 1.0f,
                            Padding = UiThickness.Zero,
                        },
                    });
                }
                WaveSection.Body.AddChild(Waveform);
                WaveSection.Body.AddChild(new TextWidget
                {
                    Id = "audioWaveformCaption",
                    Text = "Sampled amplitude overview",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.5f,
                        TextColor = MutedTextColor,
                    },
                });
            }
            else
            {
                WaveSection.Body.AddChild(new TextWidget
                {
                    Id = "audioWaveformUnavailable",
                    Text = "No decoded waveform. WAV PCM / float waveforms are supported.",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 12.0f,
                        TextColor = MutedTextColor,
                        TextOverflow = UiTextOverflow.Wrap,
                    },
                });
            }
            Content.AddChild(WaveSection.Card);

            Host.Root = ScrollRoot.Scroll;
            return;
        }

        var EmptyScrollRoot = AssetEditorRetainedUi.CreateScrollRoot("mediaPreviewEmpty");
        if (Diagnostic.Length != 0)
        {
            EmptyScrollRoot.Content.AddChild(CreateDiagnosticBanner("mediaDiagnostic", Diagnostic));
        }
        var EmptyCard = AssetEditorRetainedUi.CreateSectionCard("Preview Unavailable");
        EmptyCard.Body.AddChild(new TextWidget
        {
            Id = "mediaPreviewUnavailableText",
            Text = "Source media could not be decoded. Restore the file and click Reload File.",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 12.0f,
                TextColor = MutedTextColor,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });
        EmptyScrollRoot.Content.AddChild(EmptyCard.Card);
        Host.Root = EmptyScrollRoot.Scroll;
    }

    private void BuildDetailsPaneRoot(UiHost Host)
    {
        var ScrollRoot = AssetEditorRetainedUi.CreateScrollRoot("mediaDetailsScroll");
        var Content = ScrollRoot.Content;

        if (Diagnostic.Length != 0)
        {
            Content.AddChild(CreateDiagnosticBanner("mediaDetailsDiagnostic", Diagnostic));
        }

        var SourceSection = AssetEditorRetainedUi.CreateSectionCard("Source File");
        SourceSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("File", Asset.RelativePath));
        SourceSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Format",
            Path.GetExtension(Context.Path).TrimStart('.').ToUpperInvariant()));
        SourceSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Bytes",
            ByteLength.ToString(CultureInfo.InvariantCulture)));
        SourceSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Mode",
            Context.IsSourceFile ? "Source file preview (unregistered)" : "Registered source preview"));
        Content.AddChild(SourceSection.Card);

        if (TextureDescriptor is not null)
        {
            var TextureAssetSection = AssetEditorRetainedUi.CreateSectionCard("Texture Asset");
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Source Image", TextureDescriptor.SourcePath));
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Color Space",
                TextureDescriptor.ColorSpace == TextureColorSpace.Srgb ? "sRGB" : "Linear"));
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Wrap U", TextureDescriptor.WrapU.ToString()));
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Wrap V", TextureDescriptor.WrapV.ToString()));
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Filter", TextureDescriptor.Filter.ToString()));
            TextureAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Generate Mipmaps",
                TextureDescriptor.GenerateMipmaps ? "True" : "False"));
            Content.AddChild(TextureAssetSection.Card);
        }

        if (AudioDescriptor is not null)
        {
            var AudioAssetSection = AssetEditorRetainedUi.CreateSectionCard("Audio Clip Asset");
            AudioAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Source Audio", AudioDescriptor.SourcePath));
            AudioAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Default Bus", AudioDescriptor.DefaultBus.ToString()));
            AudioAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Default Volume",
                AudioDescriptor.DefaultVolume.ToString("0.###", CultureInfo.InvariantCulture)));
            AudioAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Default Loop",
                AudioDescriptor.DefaultLoop ? "True" : "False"));
            AudioAssetSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Load Mode", AudioDescriptor.LoadMode.ToString()));
            Content.AddChild(AudioAssetSection.Card);
        }

        if (Image is not null)
        {
            var ImageSection = AssetEditorRetainedUi.CreateSectionCard("Image Metadata");
            ImageSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Dimensions",
                $"{Image.Width} \u00D7 {Image.Height}"));
            ImageSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Preview",
                $"{Image.PreviewWidth} \u00D7 {Image.PreviewHeight} (fit, at most 1024 px)"));
            Content.AddChild(ImageSection.Card);
        }

        if (Audio is not null)
        {
            var AudioSection = AssetEditorRetainedUi.CreateSectionCard("Audio Metadata");
            AudioSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Duration",
                Audio.Duration is null
                    ? "Not decoded"
                    : Audio.Duration.Value.ToString("0.000", CultureInfo.InvariantCulture) + " s"));
            AudioSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Channels",
                Audio.Channels?.ToString(CultureInfo.InvariantCulture) ?? "Not decoded"));
            AudioSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Sample Rate",
                Audio.SampleRate?.ToString(CultureInfo.InvariantCulture) ?? "Not decoded"));
            AudioSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Bits / Sample",
                Audio.BitsPerSample?.ToString(CultureInfo.InvariantCulture) ?? "Not decoded"));
            AudioSection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Playback",
                Audio.CanPlay ? "Windows media driver (WAV / MP3)" : "Inspection only"));
            Content.AddChild(AudioSection.Card);
        }

        Host.Root = ScrollRoot.Scroll;
    }

    private static PanelWidget CreateDiagnosticBanner(string BannerId, string Message)
    {
        var Banner = new PanelWidget
        {
            Id = BannerId + "Card",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = ErrorBannerBackground,
                BorderColor = ErrorBannerBorder,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.Symmetric(10.0f, 8.0f),
            },
        };
        Banner.AddChild(new TextWidget
        {
            Id = BannerId,
            SemanticId = BannerId,
            Text = Message,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 12.0f,
                TextColor = ErrorBannerText,
                TextOverflow = UiTextOverflow.Wrap,
            },
        });
        return Banner;
    }

    private void Reload()
    {
        ReleaseMediaResources();
        TextureDescriptor = null;
        AudioDescriptor = null;
        Diagnostic = string.Empty;
        try
        {
            ByteLength = new FileInfo(Context.Path).Length;
            if (Asset.Type == "Texture")
            {
                if (TextureAsset.IsDescriptorPath(Context.Path))
                {
                    TextureDescriptor = TextureAsset.Parse(File.ReadAllText(Context.Path), Context.Path);
                    string ImagePath;
                    if (Context.Assets is not null && !Context.IsSourceFile)
                    {
                        ImagePath = TextureDescriptor.ResolveImagePath(Context.Assets, Asset);
                    }
                    else
                    {
                        var ContentRoot = Context.ProjectRoot is not null
                            ? Path.Combine(Context.ProjectRoot, "Content")
                            : Path.GetDirectoryName(Context.Path)!;
                        ImagePath = Path.GetFullPath(Path.Combine(ContentRoot,
                            TextureDescriptor.SourcePath.Replace('/', Path.DirectorySeparatorChar)));
                    }
                    Image = new SourceImagePreview(ImagePath);
                }
                else
                {
                    Image = new SourceImagePreview(Context.Path);
                }
            }
            else
            {
                if (AudioClipAsset.IsDescriptorPath(Context.Path))
                {
                    AudioDescriptor = AudioClipAsset.Parse(File.ReadAllText(Context.Path), Context.Path);
                    string AudioPath;
                    if (Context.Assets is not null && !Context.IsSourceFile)
                    {
                        AudioPath = AudioDescriptor.ResolveAudioPath(Context.Assets, Asset);
                    }
                    else
                    {
                        var ContentRoot = Context.ProjectRoot is not null
                            ? Path.Combine(Context.ProjectRoot, "Content")
                            : Path.GetDirectoryName(Context.Path)!;
                        AudioPath = Path.GetFullPath(Path.Combine(ContentRoot,
                            AudioDescriptor.SourcePath.Replace('/', Path.DirectorySeparatorChar)));
                    }
                    Audio = new SourceAudioPreview(AudioPath);
                }
                else
                {
                    Audio = new SourceAudioPreview(Context.Path);
                }
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or OverflowException or PlatformNotSupportedException)
        {
            Diagnostic = Error is FileNotFoundException ? "Source file is missing; restore it and Reload File." :
                Error is IOException or UnauthorizedAccessException ? "Source file could not be read; restore access and Reload File." :
                Error.Message;
        }
        ReloadVersion++;
        RetainedPanes.SyncAll(true);
    }
}
