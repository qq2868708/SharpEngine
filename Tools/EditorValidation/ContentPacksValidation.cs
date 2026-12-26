using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Interop;
using SharpEngine.UI;
using SharpEngine.World;

internal static unsafe class ContentPacksValidation
{
    private static readonly Dictionary<(string Host, string Id), string> Markup = new();

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte Publish(byte* Host, byte* Id, byte* Value)
    {
        Markup[(ReadUtf8(Host), ReadUtf8(Id))] = ReadUtf8(Value);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static nint CreateHost(byte* Host, byte* Title) { return 1; }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte DestroyHost(byte* Host) { return 1; }

    private static string ReadUtf8(byte* Value) { return Marshal.PtrToStringUTF8((nint)Value)!; }

    internal static void Run(string EngineRoot, string TemporaryRoot, Action<bool, string> Check)
    {
        Markup.Clear();
        var ProjectRoot = Path.Combine(TemporaryRoot, "ContentPacksProject");
        var WorldsDirectory = Path.Combine(ProjectRoot, "Content", "Worlds");
        var AssetsDirectory = Path.Combine(ProjectRoot, "Content", "Assets");
        Directory.CreateDirectory(WorldsDirectory);
        Directory.CreateDirectory(AssetsDirectory);

        var StartupWorldPath = Path.Combine(WorldsDirectory, "Main.sworld");
        File.Copy(Path.Combine(EngineRoot, "Content", "Worlds", "Main.sworld"), StartupWorldPath);
        File.WriteAllText(Path.Combine(AssetsDirectory, "assets.json"), """
            {
              "schemaVersion": 2,
              "assets": [
                {
                  "id": "worlds/main",
                  "type": "World",
                  "path": "Worlds/Main.sworld"
                }
              ]
            }
            """);

        var ManifestPath = Path.Combine(ProjectRoot, "ContentPacksValidation.sharpproject");
        File.WriteAllText(ManifestPath, """
            {
              "schemaVersion": 3,
              "projectId": "contentpacksvalidation",
              "displayName": "ContentPacksValidation",
              "engine": {
                "id": "SharpEngine",
                "version": "0.2.0-dev",
                "association": "validation",
                "manifest": "engine.json"
              },
              "modules": [],
              "assets": {
                "manifest": "Content/Assets/assets.json"
              },
              "world": {
                "startup": "Content/Worlds/Main.sworld"
              }
            }
            """);

        var PreviousRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT");
        var PreviousManifest = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", EngineRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", ManifestPath);

        var Api = new NativeEngineApiTable
        {
            Version = 12,
            SetHostMarkup = &Publish,
            CreateDockWindow = &CreateHost,
            DestroyDockWindow = &DestroyHost,
        };
        var Runtime = new EditorRuntime(0, 1280, 720, (nint)(&Api));
        try
        {
            Runtime.Initialize();

            var HasCommand = Runtime.Commands.TryGet("core.add-content-pack", out var AddContentPackCommand);
            Check(HasCommand && AddContentPackCommand is not null,
                "core.add-content-pack command must be registered");
            if (AddContentPackCommand is not null)
            {
                Check(Runtime.Commands.CanExecute(AddContentPackCommand, new EditorCommandContext(Runtime)),
                    "core.add-content-pack command must be enabled when a project is open and Play is stopped");
            }

            Check(Runtime.Menus.Items.Any(Item =>
                    Item.MenuId == "assets" && Item.CommandId == "core.add-content-pack"),
                "core.add-content-pack must appear in the Assets menu");

            var AddPopupRequest = new JsonObject
            {
                ["route"] = new JsonArray(ContentManagerView.ScopeId("content")),
                ["x"] = 120,
                ["y"] = 480,
                ["payload"] = new JsonObject
                {
                    ["kind"] = "content",
                    ["source"] = "project",
                    ["target"] = "",
                    ["addOnly"] = true,
                }.ToJsonString(),
            };
            Runtime.InvokeUiAction("editor.host-action:main:ui.context-menu:" + AddPopupRequest.ToJsonString());
            var ContextMenuMarkup = Markup[("main", "contextMenu")];
            var ContextMenuElement = XElement.Parse(ContextMenuMarkup);
            var AddContentPackPopupButton = ContextMenuElement.Descendants("button")
                .FirstOrDefault(Button => (string?)Button.Attribute("id") == "context-command-core.add-content-pack");
            Check(AddContentPackPopupButton is not null &&
                  AddContentPackPopupButton.Attribute("disabled") is null,
                "Content Manager + Add popup must include an enabled core.add-content-pack button");

            var PacksHost = Runtime.GetContentPacksUiHost();
            Check(PacksHost.FindById("content-packs-card-starter-content") is not null &&
                  PacksHost.FindById("content-packs-install-starter-content") is not null &&
                  PacksHost.FindById("content-packs-overwrite") is not null &&
                  PacksHost.FindById("content-packs-archive-input") is not null,
                "GetContentPacksUiHost() must render starter-content card, install button, overwrite checkbox, and archive input");

            var InstallResult = Runtime.InstallContentPack(ContentPackCatalog.StarterContentPackId);
            Check(InstallResult.Success && InstallResult.AssetsAdded == 17,
                $"EditorRuntime.InstallContentPack('starter-content') must succeed with AssetsAdded==17 (actual: success={InstallResult.Success}, added={InstallResult.AssetsAdded}, message={InstallResult.Message})");

            var LiveAssets = Runtime.Assets;
            Check(LiveAssets is not null, "EditorRuntime.Assets must be available after InstallContentPack");
            if (LiveAssets is not null)
            {
                var ErrorDiagnostics = LiveAssets.Diagnostics.Where(Item => Item.IsError).ToArray();
                Check(ErrorDiagnostics.Length == 0,
                    "Live AssetRegistry after InstallContentPack must have 0 error diagnostics: " +
                    string.Join("; ", ErrorDiagnostics.Select(Item => Item.Message)));

                string[] RequiredLiveAssets =
                [
                    "project://starter-content/worlds/starter-minimal",
                    "project://starter-content/materials/polished-metal",
                    "project://starter-content/prefabs/crate",
                    "project://starter-content/audio/chime",
                ];
                foreach (var AssetId in RequiredLiveAssets)
                {
                    var Descriptor = LiveAssets.Find(AssetId);
                    Check(Descriptor is not null && Descriptor.Exists,
                        $"Live AssetRegistry must immediately resolve '{AssetId}' without restarting the Editor");
                }
            }

            var OpenResult = Runtime.OpenAsset("project://starter-content/worlds/starter-minimal");
            Check(OpenResult.Success,
                $"Opening project://starter-content/worlds/starter-minimal must succeed (code={OpenResult.Code})");
            Check(Runtime.World is not null && Runtime.World.Entities.Count == 17,
                $"StarterMinimal.sworld must load cleanly with 17 entities (actual: {Runtime.World?.Entities.Count ?? -1})");

            if (Runtime.World is not null && Runtime.Assets is not null)
            {
                var Frame = GpuSceneBuilder.BuildFrame(
                    Runtime.World,
                    new UiRect(0.0f, 0.0f, 1280.0f, 720.0f),
                    Runtime.Assets);
                Check(Frame.Diagnostics.Count == 0,
                    "GpuSceneBuilder.BuildFrame on StarterMinimal.sworld must produce 0 diagnostics: " +
                    string.Join("; ", Frame.Diagnostics));
                Check(Frame.Instances.Count > 0,
                    "GpuSceneBuilder.BuildFrame on StarterMinimal.sworld must emit renderable instances");
            }
        }
        finally
        {
            Runtime.Shutdown();
            Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", PreviousRoot);
            Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousManifest);
        }
    }
}
