using SharpEngine.Assets;
using SharpEngine.UI;

internal static class UiResponsiveLayoutValidation
{
    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Tree = new CanvasWidget
        {
            Id = "root",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(800.0f),
                Height = UiAxisSize.Fixed(600.0f),
            },
        };

        var RightAligned = new PanelWidget
        {
            Id = "right",
            Slot = new UiLayoutSlot
            {
                AnchorX = 1.0f,
                AnchorY = 0.0f,
                OffsetX = -80.0f,
                OffsetY = 20.0f,
                Width = UiAxisSize.Percent(0.25f),
                Height = UiAxisSize.Fixed(40.0f),
            },
        };

        var Row = new HorizontalStackWidget
        {
            Id = "row",
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(500.0f),
                Height = UiAxisSize.Fixed(50.0f),
            },
        };
        var FixedChild = new PanelWidget
        {
            Id = "fixed",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(100.0f),
                Height = UiAxisSize.Fixed(40.0f),
            },
        };
        var FillChild = new PanelWidget
        {
            Id = "fill",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(1.0f),
                Height = UiAxisSize.Fixed(40.0f),
            },
        };
        Row.AddChild(FixedChild);
        Row.AddChild(FillChild);

        var OverlayBox = new OverlayWidget
        {
            Id = "overlay",
            Slot = new UiLayoutSlot
            {
                OffsetX = 0.0f,
                OffsetY = 200.0f,
                Width = UiAxisSize.Fixed(300.0f),
                Height = UiAxisSize.Fixed(200.0f),
            },
        };
        var CenteredText = new TextWidget
        {
            Id = "centered",
            Text = "Centered",
            Slot = new UiLayoutSlot
            {
                HorizontalAlignment = UiAlignment.Center,
                VerticalAlignment = UiAlignment.Center,
            },
        };
        OverlayBox.AddChild(CenteredText);

        var Scroll = new ScrollViewWidget
        {
            Id = "scroll",
            AllowVertical = true,
            Slot = new UiLayoutSlot
            {
                OffsetX = 400.0f,
                OffsetY = 200.0f,
                Width = UiAxisSize.Fixed(200.0f),
                Height = UiAxisSize.Fixed(100.0f),
            },
        };
        Scroll.AddChild(new PanelWidget
        {
            Id = "tall-content",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(400.0f),
            },
        });

        Tree.AddChild(RightAligned);
        Tree.AddChild(Row);
        Tree.AddChild(OverlayBox);
        Tree.AddChild(Scroll);

        var Host = new UiHost("responsive-validation", "main");
        Host.Root = Tree;
        Host.Update(0.0f, 800.0f, 600.0f);

        Check(MathF.Abs(RightAligned.ArrangedBounds.Width - 200.0f) < 0.5f &&
            MathF.Abs(RightAligned.ArrangedBounds.X - 520.0f) < 0.5f,
            "CanvasWidget resolves anchor/offset and percentage slot sizing cleanly");

        Check(MathF.Abs(FillChild.ArrangedBounds.Width - 390.0f) < 0.5f &&
            MathF.Abs(FillChild.ArrangedBounds.X - 110.0f) < 0.5f,
            "HorizontalStackWidget distributes remaining space to Fill slots after fixed siblings and gap");

        var CenterX = CenteredText.ArrangedBounds.X + CenteredText.ArrangedBounds.Width * 0.5f;
        var CenterY = CenteredText.ArrangedBounds.Y + CenteredText.ArrangedBounds.Height * 0.5f;
        Check(MathF.Abs(CenterX - 150.0f) < 1.0f && MathF.Abs(CenterY - 300.0f) < 1.0f,
            "OverlayWidget centers children along both axes inside its arranged rectangle");

        Host.DispatchPointer(4, 450, 240, 0, 0, 0, 0.0f, 1.0f, string.Empty, out _, out _);
        Host.Update(0.0f, 800.0f, 600.0f);
        Check(Scroll.ScrollY > 0.0f,
            "ScrollViewWidget advances scroll offset on wheel events within bounds");

        Host.Root = new CanvasWidget
        {
            Id = "root-scaled",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Percent(0.5f),
                Height = UiAxisSize.Percent(0.5f),
            },
        };
        Host.Update(0.0f, 1920.0f, 1080.0f);
        Check(MathF.Abs(Host.Root.ArrangedBounds.Width - 960.0f) < 0.5f &&
            MathF.Abs(Host.Root.ArrangedBounds.Height - 540.0f) < 0.5f,
            "Responsive percent sizing recomputes accurately across viewport resolution changes");

        Host.ReferenceSize = new UiSize(1280.0f, 720.0f);
        var DpiPanel = new PanelWidget
        {
            Id = "hud-panel",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(320.0f),
                Height = UiAxisSize.Fixed(120.0f),
            },
        };
        var DpiCanvas = new CanvasWidget
        {
            Id = "dpi-canvas",
        };
        DpiCanvas.AddChild(DpiPanel);
        Host.Root = DpiCanvas;
        Host.Update(0.0f, 1280.0f, 720.0f);
        Check(MathF.Abs(Host.EffectiveScale - 1.0f) < 0.001f &&
            MathF.Abs(DpiPanel.ArrangedBounds.Width - 320.0f) < 0.5f &&
            MathF.Abs(DpiPanel.ArrangedBounds.Height - 120.0f) < 0.5f,
            "ReferenceSize scaling keeps 1.0 scale at the authored baseline resolution");

        Host.Update(0.0f, 1920.0f, 1080.0f);
        Check(MathF.Abs(Host.EffectiveScale - 1.5f) < 0.001f &&
            MathF.Abs(DpiPanel.ArrangedBounds.Width - 320.0f) < 0.5f &&
            MathF.Abs(DpiPanel.ArrangedBounds.Height - 120.0f) < 0.5f,
            "ReferenceSize scaling preserves logical layout dimensions when the viewport grows to 1080p");

        var RuntimeJson = Host.DescribeHostJson("runtime");
        var ScaledWidth = 0.0f;
        var ScaledHeight = 0.0f;
        var ReportedScale = 0.0f;
        using (var JsonDoc = System.Text.Json.JsonDocument.Parse(RuntimeJson))
        {
            System.Text.Json.JsonElement ScaleElement;
            if (JsonDoc.RootElement.TryGetProperty("contentScale", out ScaleElement))
            {
                ReportedScale = ScaleElement.GetSingle();
            }

            System.Text.Json.JsonElement ElementsArray;
            if (JsonDoc.RootElement.TryGetProperty("elements", out ElementsArray))
            {
                foreach (var Element in ElementsArray.EnumerateArray())
                {
                    System.Text.Json.JsonElement IdElement;
                    if (Element.TryGetProperty("semanticId", out IdElement) &&
                        string.Equals(IdElement.GetString(), "hud-panel", StringComparison.Ordinal))
                    {
                        System.Text.Json.JsonElement BoundsElement;
                        if (Element.TryGetProperty("bounds", out BoundsElement))
                        {
                            ScaledWidth = BoundsElement.GetProperty("width").GetSingle();
                            ScaledHeight = BoundsElement.GetProperty("height").GetSingle();
                        }
                        break;
                    }
                }
            }
        }
        Check(MathF.Abs(ReportedScale - 1.5f) < 0.001f &&
            MathF.Abs(ScaledWidth - 480.0f) < 0.5f &&
            MathF.Abs(ScaledHeight - 180.0f) < 0.5f,
            "ReferenceSize scaling exports scaled physical bounds and contentScale in runtime host telemetry");
        Host.ReferenceSize = null;

        var RejectedUnknownType = false;
        try
        {
            UiDocumentAsset.Parse("{\"schemaVersion\":2,\"name\":\"BadType\",\"root\":{\"id\":\"r\",\"type\":\"FlexHtmlGrid\"}}");
        }
        catch (InvalidDataException)
        {
            RejectedUnknownType = true;
        }
        Check(RejectedUnknownType, "Closed container vocabulary rejects arbitrary layout element types");
    }
}
