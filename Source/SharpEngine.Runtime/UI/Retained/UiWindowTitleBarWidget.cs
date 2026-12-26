using System.Numerics;

namespace SharpEngine.UI;

public sealed class UiWindowTitleBarWidget : UiWidget
{
    public const float DefaultHeight = 32.0f;

    private static readonly UiInteractiveStyle WindowControlButtonStyle = new()
    {
        StyleId = "shell.titlebar.control",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.None,
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(196, 206, 220, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(52, 60, 74, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(242, 246, 252, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(40, 47, 58, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(242, 246, 252, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.None,
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(102, 110, 124, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 0.0f,
        FontSize = 13.0f,
        Padding = UiThickness.Zero,
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle CloseControlButtonStyle = new()
    {
        StyleId = "shell.titlebar.close",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.None,
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(196, 206, 220, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(196, 43, 28, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = UiColor.White,
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(164, 34, 22, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = UiColor.White,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.None,
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(102, 110, 124, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 0.0f,
        FontSize = 14.0f,
        Padding = UiThickness.Zero,
        TransitionSeconds = 0.05f,
    };

    private readonly HorizontalStackWidget ContentRow;
    private readonly PanelWidget BrandBadgePanel;
    private readonly TextWidget BrandMarkText;
    private readonly ImageWidget BrandIconImage;
    private readonly TextWidget TitleTextWidget;
    private readonly PanelWidget MenuBarHostPanel;
    private readonly PanelWidget DragSpacerPanel;
    private readonly TextWidget SubtitleTextWidget;
    private readonly PanelWidget TrailingHostPanel;
    private readonly HorizontalStackWidget ControlsRow;
    private readonly ButtonWidget MinimizeButtonWidget;
    private readonly ButtonWidget MaximizeButtonWidget;
    private readonly ButtonWidget CloseButtonWidget;

    private UiWidget? MenuBarSlotValue;
    private UiWidget? TrailingSlotValue;
    private bool IsMaximizedValue;

    public UiWindowTitleBarWidget() : base("WindowTitleBar", "titlebar")
    {
        Id = "menubar";
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fixed(DefaultHeight),
        };

        ContentRow = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Padding = new UiThickness(8.0f, 0.0f, 0.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        BrandBadgePanel = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(18.0f),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(56, 139, 253, 255),
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.Zero,
            },
        };
        BrandMarkText = new TextWidget
        {
            Text = "S",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 11.0f,
                TextColor = UiColor.White,
                TextAlignment = UiTextAlignment.Center,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
        BrandIconImage = new ImageWidget
        {
            Visible = false,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        BrandBadgePanel.AddChild(BrandMarkText);
        BrandBadgePanel.AddChild(BrandIconImage);
        ContentRow.AddChild(BrandBadgePanel);

        TitleTextWidget = new TextWidget
        {
            Id = "windowTitle",
            Text = "SharpEngine",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
                Margin = new UiThickness(0.0f, 0.0f, 4.0f, 0.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 12.0f,
                TextColor = new UiColor(230, 237, 243, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
        ContentRow.AddChild(TitleTextWidget);

        MenuBarHostPanel = new PanelWidget
        {
            Visible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        ContentRow.AddChild(MenuBarHostPanel);

        DragSpacerPanel = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        ContentRow.AddChild(DragSpacerPanel);

        SubtitleTextWidget = new TextWidget
        {
            Id = "windowSubtitle",
            Text = string.Empty,
            Visible = false,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
                Margin = new UiThickness(0.0f, 0.0f, 6.0f, 0.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = new UiColor(139, 148, 158, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
        ContentRow.AddChild(SubtitleTextWidget);

        TrailingHostPanel = new PanelWidget
        {
            Visible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
                CornerRadius = 0.0f,
                Padding = UiThickness.Zero,
            },
        };
        ContentRow.AddChild(TrailingHostPanel);

        ControlsRow = new HorizontalStackWidget
        {
            Id = "windowControls",
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fill(),
            },
        };

        MinimizeButtonWidget = CreateControlButton(
            "window-minimize",
            "\u2013",
            "Minimize",
            "window.minimize",
            WindowControlButtonStyle,
            () => MinimizeRequested?.Invoke());

        MaximizeButtonWidget = CreateControlButton(
            "window-maximize",
            "\u25A1",
            "Maximize / Restore",
            "window.maximize",
            WindowControlButtonStyle,
            () => MaximizeRequested?.Invoke());

        CloseButtonWidget = CreateControlButton(
            "window-close",
            "\u00D7",
            "Close",
            "window.close",
            CloseControlButtonStyle,
            () => CloseRequested?.Invoke());

        ControlsRow.AddChild(MinimizeButtonWidget);
        ControlsRow.AddChild(MaximizeButtonWidget);
        ControlsRow.AddChild(CloseButtonWidget);
        ContentRow.AddChild(ControlsRow);

        AddChild(ContentRow);
    }

    public event Action? MinimizeRequested;
    public event Action? MaximizeRequested;
    public event Action? CloseRequested;

    public string BrandText
    {
        get
        {
            return BrandMarkText.Text;
        }
        set
        {
            BrandMarkText.Text = value ?? string.Empty;
            UpdateBrandVisibility();
        }
    }

    public string BrandImageAsset
    {
        get
        {
            return BrandIconImage.ImageAsset;
        }
        set
        {
            BrandIconImage.ImageAsset = value ?? string.Empty;
            UpdateBrandVisibility();
        }
    }

    public string Title
    {
        get
        {
            return TitleTextWidget.Text;
        }
        set
        {
            TitleTextWidget.Text = value ?? string.Empty;
        }
    }

    public string Subtitle
    {
        get
        {
            return SubtitleTextWidget.Text;
        }
        set
        {
            var Next = value ?? string.Empty;
            SubtitleTextWidget.Text = Next;
            SubtitleTextWidget.Visible = Next.Length > 0;
        }
    }

    public UiWidget? MenuBarSlot
    {
        get
        {
            return MenuBarSlotValue;
        }
        set
        {
            if (ReferenceEquals(MenuBarSlotValue, value))
            {
                return;
            }
            MenuBarHostPanel.ClearChildren();
            MenuBarSlotValue = value;
            if (MenuBarSlotValue is not null)
            {
                MenuBarHostPanel.AddChild(MenuBarSlotValue);
                MenuBarHostPanel.Visible = true;
            }
            else
            {
                MenuBarHostPanel.Visible = false;
            }
            InvalidateLayout();
        }
    }

    public UiWidget? TrailingSlot
    {
        get
        {
            return TrailingSlotValue;
        }
        set
        {
            if (ReferenceEquals(TrailingSlotValue, value))
            {
                return;
            }
            TrailingHostPanel.ClearChildren();
            TrailingSlotValue = value;
            if (TrailingSlotValue is not null)
            {
                TrailingHostPanel.AddChild(TrailingSlotValue);
                TrailingHostPanel.Visible = true;
            }
            else
            {
                TrailingHostPanel.Visible = false;
            }
            InvalidateLayout();
        }
    }

    public bool ShowMinimizeButton
    {
        get
        {
            return MinimizeButtonWidget.Visible;
        }
        set
        {
            MinimizeButtonWidget.Visible = value;
        }
    }

    public bool ShowMaximizeButton
    {
        get
        {
            return MaximizeButtonWidget.Visible;
        }
        set
        {
            MaximizeButtonWidget.Visible = value;
        }
    }

    public bool ShowCloseButton
    {
        get
        {
            return CloseButtonWidget.Visible;
        }
        set
        {
            CloseButtonWidget.Visible = value;
        }
    }

    public bool IsMaximized
    {
        get
        {
            return IsMaximizedValue;
        }
        set
        {
            if (IsMaximizedValue != value)
            {
                IsMaximizedValue = value;
                MaximizeButtonWidget.Text = IsMaximizedValue ? "\u25A3" : "\u25A1";
                InvalidatePaint();
            }
        }
    }

    public ButtonWidget MinimizeButton
    {
        get
        {
            return MinimizeButtonWidget;
        }
    }

    public ButtonWidget MaximizeButton
    {
        get
        {
            return MaximizeButtonWidget;
        }
    }

    public ButtonWidget CloseButton
    {
        get
        {
            return CloseButtonWidget;
        }
    }

    public bool IsPointInDraggableCaption(float X, float Y)
    {
        if (!Visible || !ArrangedBounds.Contains(X, Y))
        {
            return false;
        }
        if (MenuBarSlotValue is not null && MenuBarHostPanel.Visible && MenuBarHostPanel.ArrangedBounds.Contains(X, Y))
        {
            return false;
        }
        if (TrailingSlotValue is not null && TrailingHostPanel.Visible && TrailingHostPanel.ArrangedBounds.Contains(X, Y))
        {
            return false;
        }
        if (MinimizeButtonWidget.Visible && MinimizeButtonWidget.ArrangedBounds.Contains(X, Y))
        {
            return false;
        }
        if (MaximizeButtonWidget.Visible && MaximizeButtonWidget.ArrangedBounds.Contains(X, Y))
        {
            return false;
        }
        if (CloseButtonWidget.Visible && CloseButtonWidget.ArrangedBounds.Contains(X, Y))
        {
            return false;
        }

        var Hit = HitTest(X, Y);
        for (var Cursor = Hit; Cursor is not null && !ReferenceEquals(Cursor, this); Cursor = Cursor.Parent)
        {
            if (Cursor.Interactive && Cursor.Enabled && Cursor.Visible)
            {
                return false;
            }
        }
        return true;
    }

    public IReadOnlyList<UiRect> GetNonCaptionRects()
    {
        var Rects = new List<UiRect>(5);
        if (MenuBarSlotValue is not null && MenuBarHostPanel.Visible && MenuBarHostPanel.ArrangedBounds.Width > 0.0f)
        {
            Rects.Add(MenuBarHostPanel.ArrangedBounds);
        }
        if (TrailingSlotValue is not null && TrailingHostPanel.Visible && TrailingHostPanel.ArrangedBounds.Width > 0.0f)
        {
            Rects.Add(TrailingHostPanel.ArrangedBounds);
        }
        if (MinimizeButtonWidget.Visible && MinimizeButtonWidget.ArrangedBounds.Width > 0.0f)
        {
            Rects.Add(MinimizeButtonWidget.ArrangedBounds);
        }
        if (MaximizeButtonWidget.Visible && MaximizeButtonWidget.ArrangedBounds.Width > 0.0f)
        {
            Rects.Add(MaximizeButtonWidget.ArrangedBounds);
        }
        if (CloseButtonWidget.Visible && CloseButtonWidget.ArrangedBounds.Width > 0.0f)
        {
            Rects.Add(CloseButtonWidget.ArrangedBounds);
        }
        return Rects;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        var RowSize = ContentRow.Measure(Available);
        return new UiSize(RowSize.Width, MathF.Max(DefaultHeight, RowSize.Height));
    }

    protected override void ArrangeCore(UiRect Bounds, UiRect ChildClip)
    {
        ContentRow.Arrange(Bounds, ChildClip);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var Bg = LocalStyle.BackgroundColor ?? Theme.ResolveColor("bg.surface", new UiColor(30, 34, 42, 255));
        var Border = LocalStyle.BorderColor ?? Theme.ResolveColor("border.subtle", Fallback["border.subtle"]);

        DrawList.AddRectFilled(ArrangedBounds, Bg);
        DrawList.AddLine(
            new Vector2(ArrangedBounds.X, ArrangedBounds.Bottom - 0.5f),
            new Vector2(ArrangedBounds.Right, ArrangedBounds.Bottom - 0.5f),
            Border,
            1.0f);
    }

    private void UpdateBrandVisibility()
    {
        var HasImage = !string.IsNullOrWhiteSpace(BrandIconImage.ImageAsset);
        var HasText = !string.IsNullOrWhiteSpace(BrandMarkText.Text);
        BrandIconImage.Visible = HasImage;
        BrandMarkText.Visible = !HasImage && HasText;
        BrandBadgePanel.Visible = HasImage || HasText;
        InvalidateLayout();
    }

    private static ButtonWidget CreateControlButton(
        string ButtonId,
        string Label,
        string TooltipText,
        string Action,
        UiInteractiveStyle ButtonStyle,
        Action OnClick)
    {
        var Button = new ButtonWidget
        {
            Id = ButtonId,
            SemanticId = ButtonId,
            Text = Label,
            Tooltip = TooltipText,
            ActionName = Action,
            Style = ButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(40.0f),
                Height = UiAxisSize.Fill(),
            },
        };
        Button.Clicked += OnClick;
        return Button;
    }
}
