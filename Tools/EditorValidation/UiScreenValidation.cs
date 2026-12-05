using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiScreenValidation
{
    private sealed class RecordingHost : IUiScreenHost
    {
        private readonly UiHost ScreenHost = new("test", "main");

        public int PresentCount
        {
            get;
            private set;
        }

        public int ClearCount
        {
            get;
            private set;
        }

        public int TickCount
        {
            get;
            private set;
        }

        public UiDocumentAsset? LastDocument
        {
            get;
            private set;
        }

        public UiScreenRequest? LastRequest
        {
            get;
            private set;
        }

        public UiScreenInstance? ActiveInstance
        {
            get;
            private set;
        }

        public float LastWidth
        {
            get;
            private set;
        }

        public float LastHeight
        {
            get;
            private set;
        }

        public bool PresentScreen(
            UiDocumentAsset Document,
            AssetRegistry Assets,
            UiScreenRequest Request,
            out string Message)
        {
            Message = string.Empty;
            ActiveInstance?.Dispose();
            ScreenHost.Root = null;
            var Instantiator = new UiScreenInstantiator(Assets);
            ActiveInstance = Instantiator.Instantiate(
                Document,
                Request.ViewModel,
                Request.Values,
                Request.Parts,
                Request.WidgetSlots,
                Request.AssetId);
            ScreenHost.Theme = ActiveInstance.Theme;
            ScreenHost.Root = ActiveInstance.Root;
            ActiveInstance.Session.RefreshAll();
            PresentCount++;
            LastDocument = Document;
            LastRequest = Request;
            return true;
        }

        public bool ClearDocument()
        {
            ClearCount++;
            ScreenHost.Root = null;
            ActiveInstance?.Dispose();
            ActiveInstance = null;
            LastDocument = null;
            LastRequest = null;
            return true;
        }

        public UiWidget? FindWidget(string Id)
        {
            return ScreenHost.FindById(Id);
        }

        public void Tick(float DeltaSeconds, float Width, float Height)
        {
            TickCount++;
            LastWidth = Width;
            LastHeight = Height;
            ActiveInstance?.Session.FlushDirty();
        }
    }

    internal static void Run(
        string Root,
        AssetRegistry Assets,
        IUiRuntime Service,
        Action<bool, string> Check)
    {
        var Project = Path.Combine(Root, "UiScreenValidation");
        var UiDirectory = Directory.CreateDirectory(Path.Combine(Project, "Content", "UI"));
        var EngineDirectory = Directory.CreateDirectory(Path.Combine(Project, "Engine"));
        var EngineUiDirectory = Directory.CreateDirectory(Path.Combine(EngineDirectory.FullName, "Content", "UI"));
        Directory.CreateDirectory(Path.Combine(EngineDirectory.FullName, "Content", "Assets"));

        var DefaultThemePath = Path.Combine(EngineUiDirectory.FullName, "Default.suitheme");
        File.WriteAllText(DefaultThemePath, UiThemeAsset.CreateDefault("Validation Theme").Serialize());

        var DefaultStyle = UiStyleAsset.Create(
            "Validation Styles",
            "engine://ui/default-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["screen.card"] = new UiStylePresetData
                {
                    TargetKind = "VerticalStack",
                    Normal = new UiStyleStateData
                    {
                        Background = "bg.panel",
                        BorderColor = "border.default",
                    },
                    Padding = UiThickness.All(16.0f),
                },
            });
        File.WriteAllText(Path.Combine(EngineUiDirectory.FullName, "Default.suistyle"), DefaultStyle.Serialize());
        File.WriteAllText(Path.Combine(EngineDirectory.FullName, "engine.json"),
            "{\"schemaVersion\":2,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");
        File.WriteAllText(Path.Combine(EngineDirectory.FullName, "Content", "Assets", "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/default-theme","type":"UiTheme","path":"UI/Default.suitheme","importer":"SharpEngine.UiThemeJson"},
              {"id":"ui/default-styles","type":"UiStyle","path":"UI/Default.suistyle","importer":"SharpEngine.UiStyleJson"}
            ]}
            """);

        var ScreenDoc = UiDocumentAsset.Create(
            "Runtime Screen",
            new UiWidgetNode
            {
                Id = "root",
                Type = "VerticalStack",
                StyleId = "screen.card",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "headline",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Initial Title",
                        },
                        Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                        {
                            ["Text"] = new UiPropertyBindingData("screen.title", UiBindingMode.OneWay),
                        },
                    },
                ],
            },
            Theme: "engine://ui/default-theme",
            Styles: ["engine://ui/default-styles"]);

        var ScreenPath = Path.Combine(UiDirectory.FullName, "Screen.sui");
        File.WriteAllText(ScreenPath, ScreenDoc.Serialize());

        var MaterialPath = Path.Combine(UiDirectory.FullName, "Other.material.json");
        File.WriteAllText(MaterialPath, "{\"schemaVersion\":1,\"name\":\"Other\",\"shader\":\"Standard\"}");

        Directory.CreateDirectory(Path.Combine(Project, "Content", "Assets"));
        File.WriteAllText(Path.Combine(Project, "Content", "Assets", "assets.json"), """
            {"schemaVersion":2,"assets":[
              {"id":"ui/screen","type":"UiDocument","path":"UI/Screen.sui","importer":"SharpEngine.UiDocumentJson"},
              {"id":"materials/other","type":"Material","path":"UI/Other.material.json"}
            ]}
            """);
        var Manifest = Path.Combine(Project, "UiScreen.sharpproject");
        File.WriteAllText(Manifest,
            "{\"schemaVersion\":3,\"plugins\":[],\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");

        var IsolatedAssets = AssetRegistry.Load(EngineDirectory.FullName, Project);
        var IsolatedService = new UiRuntimeService();
        var Host = new RecordingHost();
        IsolatedService.AttachScreenHost(Host, IsolatedAssets);

        var Missing = IsolatedService.ShowScreen("project://ui/missing");
        Check(!Missing.Success && Missing.Code == "UI_SCREEN_ASSET_MISSING",
            "Missing screen asset fails explicitly");

        var WrongType = IsolatedService.ShowScreen("project://materials/other");
        Check(!WrongType.Success && WrongType.Code == "UI_ASSET_TYPE_UNSUPPORTED",
            "Non-UiDocument asset is rejected for runtime presentation");

        var Vm = new global::ValidationMainScreen();
        Vm.Screen.Title = "Live HUD Headline";
        var Presented = IsolatedService.ShowScreen("project://ui/screen", Vm);
        var HeadlineWidget = Host.FindWidget("headline") as TextWidget;
        Check(Presented.Success && Host.PresentCount == 1 && HeadlineWidget is not null &&
            HeadlineWidget.Text == "Live HUD Headline",
            "ShowScreen instantiates retained .sui v2 screen and applies initial ViewModel bindings");

        IsolatedService.Tick(0.016f, 1280.0f, 720.0f);
        Check(Host.TickCount == 1 && Host.LastWidth == 1280.0f && Host.LastHeight == 720.0f,
            "UiRuntimeService Tick forwards delta and viewport dimensions to the retained host");

        IsolatedService.ClearScreen();
        Check(Host.ClearCount == 1 && Host.ActiveInstance is null,
            "Clearing the screen releases the retained UI host instance");

        IsolatedService.ClearScreen();
        Check(Host.ClearCount == 1,
            "Clearing twice does not unload an already cleared screen");

        var ThreadError = string.Empty;
        try
        {
            Task.Run(() => Service.ShowScreen("project://ui/screen")).GetAwaiter().GetResult();
        }
        catch (Exception Error)
        {
            ThreadError = Error.GetBaseException().Message;
        }
        Check(ThreadError.Contains("engine thread", StringComparison.Ordinal),
            $"Runtime screen selection must stay on the engine thread: {ThreadError}");
    }
}
