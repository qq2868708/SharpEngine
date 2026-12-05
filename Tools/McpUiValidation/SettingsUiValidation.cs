using System.Text.Json.Nodes;

internal static class SettingsUiValidation
{
    public static void Run(string root, Action<bool, string> require,
        Func<int, string, JsonObject, JsonObject> tool,
        Func<int, string, JsonObject?, JsonObject> call)
    {
        var sequence = 1000;
        JsonObject Result(JsonObject response) =>
            response["result"]?["structuredContent"]?.AsObject() ??
            throw new InvalidDataException(response.ToJsonString());
        JsonObject Read() => Result(tool(sequence++, "ui.describe", new()));
        void AwaitHost(string hostId, bool present)
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (Read()["hosts"]!.AsArray().Any(node =>
                        node!["hostId"]!.GetValue<string>() == hostId) == present) return;
                Thread.Sleep(25);
            }
            throw new InvalidDataException($"Host {hostId} did not reach present={present}");
        }
        JsonObject Host(JsonObject snapshot, string id) => snapshot["hosts"]!.AsArray()
            .Select(node => node!.AsObject()).SingleOrDefault(node => node["hostId"]!.GetValue<string>() == id)
            ?? throw new InvalidDataException($"Missing host {id}; hosts: " +
                string.Join(", ", snapshot["hosts"]!.AsArray().Select(node => node!["hostId"])) +
                "; status: " + snapshot["hosts"]![0]!["elements"]!.AsArray()
                    .FirstOrDefault(node => node!["semanticId"]?.GetValue<string>() == "statusText")?["text"]);
        bool TryClick(string hostId, string id, bool action, out JsonObject? lastResult)
        {
            lastResult = null;
            for (var attempt = 0; attempt < 6; attempt++)
            {
                var snapshot = Read();
                var element = Host(snapshot, hostId)["elements"]!.AsArray().Select(node => node!.AsObject())
                    .FirstOrDefault(node => action
                        ? node["actions"]!.AsArray().Any(value => value?.GetValue<string>() == id)
                        : node["semanticId"]?.GetValue<string>() == id ||
                          node["elementId"]!.GetValue<string>() == id);
                if (element is null || !element["visible"]!.GetValue<bool>() || !element["hitTarget"]!.GetValue<bool>())
                {
                    if (attempt < 5)
                    {
                        Thread.Sleep(30);
                        continue;
                    }
                    lastResult = element;
                    return false;
                }
                var bounds = element["bounds"]!;
                var frame = snapshot["frameId"]!.GetValue<ulong>();
                var shouldRetry = false;
                foreach (var inputEvent in new[] { "down", "up" })
                {
                    var result = Result(tool(sequence++, "ui.pointer", new()
                    {
                        ["hostId"] = hostId, ["event"] = inputEvent, ["button"] = "left",
                        ["x"] = (int)(bounds["x"]!.GetValue<double>() + bounds["width"]!.GetValue<double>() / 2),
                        ["y"] = (int)(bounds["y"]!.GetValue<double>() + bounds["height"]!.GetValue<double>() / 2),
                        ["buttons"] = inputEvent == "up" ? new JsonArray("left") : new JsonArray(),
                        ["modifiers"] = new JsonArray(), ["pointerId"] = 0,
                        ["expectedFrameId"] = frame, ["expectedElementId"] = element["elementId"]!.GetValue<string>(),
                        ["wheelX"] = 0, ["wheelY"] = 0,
                    }));
                    lastResult = result;
                    if (result["accepted"]!.GetValue<bool>())
                    {
                        frame = result["frameId"]!.GetValue<ulong>();
                        continue;
                    }
                    var code = result["diagnostics"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>();
                    if (inputEvent == "down" && code is "UI_FRAME_STALE" or "UI_TARGET_CHANGED")
                    {
                        if (code == "UI_TARGET_CHANGED")
                        {
                            return false;
                        }
                        shouldRetry = true;
                        break;
                    }
                    require(false, $"Coordinate click must reach {id}: {result}");
                }
                if (!shouldRetry)
                {
                    if (action && id == "window.close")
                    {
                        AwaitHost(hostId, present: false);
                        Thread.Sleep(150);
                    }
                    return true;
                }
                Thread.Sleep(40);
            }
            return false;
        }
        void Click(string hostId, string id, bool action = false)
        {
            if (!TryClick(hostId, id, action, out var lastResult))
            {
                require(false, $"Coordinate click must reach {id}: {lastResult}");
            }
        }
        JsonObject Page() => Result(tool(sequence++, "editor.describe", new()))["settings"]!["pages"]!
            .AsArray().Select(node => node!.AsObject())
            .Single(page => page["id"]!.GetValue<string>() == "sharpengine.editor-navigation");
        void Open(string kind)
        {
            var itemId = $"menu-file-category-settings-command-core.{kind}-settings";
            JsonObject? lastResult = null;
            var opened = false;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Click("main", "menu-root-file");
                if (TryClick("main", itemId, false, out lastResult))
                {
                    opened = true;
                    break;
                }
                Thread.Sleep(80);
            }
            require(opened, $"Coordinate click must reach {itemId}: {lastResult}");
            AwaitHost("settings." + kind, present: true);
        }
        void Capture(string hostId, string fileName)
        {
            var snapshot = Read();
            var host = Host(snapshot, hostId);
            var frame = call(sequence++, "resources/read", new JsonObject
            {
                ["uri"] = $"sharpengine://ui/frames/{snapshot["frameId"]!.GetValue<ulong>()}/{hostId}.png",
            });
            var content = frame["result"]!["contents"]![0]!;
            var pixels = Convert.FromBase64String(content["blob"]!.GetValue<string>());
            require(content["mimeType"]!.GetValue<string>() == "image/png" &&
                host["bounds"]!["width"]!.GetValue<double>() > 0 && pixels.Length > 1000,
                "Settings windows must expose a rendered frame matching their semantic host");
            var directory = Path.Combine(root, "Saved", "Validation", "Settings");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, fileName), pixels);
        }

        Open("engine");
        var initial = Page()["values"]!["invertYAxis"]!.GetValue<bool>();
        Click("settings.engine", "setting-invertYAxis");
        require(Page()["values"]!["invertYAxis"]!.GetValue<bool>() != initial && Page()["dirty"]!.GetValue<bool>(),
            "Actual toggle input must commit settings and dirty the page");
        Click("settings.engine", "settings-undo");
        require(Page()["values"]!["invertYAxis"]!.GetValue<bool>() == initial,
            "Actual Undo button must restore the prior value");
        Click("settings.engine", "settings-redo");
        require(Page()["values"]!["invertYAxis"]!.GetValue<bool>() != initial,
            "Actual Redo button must restore the edited value");
        Capture("settings.engine", "engine-settings.png");
        Click("settings.engine", "window.close", action: true);
        Open("engine");
        require(Page()["dirty"]!.GetValue<bool>(), "Closing a settings window must preserve unsaved values");
        Click("settings.engine", "settings-revert");
        require(!Page()["dirty"]!.GetValue<bool>() &&
                Page()["values"]!["invertYAxis"]!.GetValue<bool>() == initial,
            "Reopened window must revert to the savepoint");
        Open("project");
        var projectPage = Result(tool(sequence++, "editor.describe", new()))["settings"]!["pages"]!
            .AsArray().FirstOrDefault(node => node!["scope"]!.GetValue<string>() == "project");
        if (projectPage is not null)
        {
            var nextSpeed = projectPage["values"]!["moveSpeed"]!.GetValue<float>() == 123 ? 124 : 123;
            var typedSpeed = nextSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Click("settings.project", "setting-moveSpeed");
            JsonObject Key(string inputEvent, uint key, string? text, bool control = false)
            {
                for (var attempt = 0; ; attempt++)
                {
                    var response = Result(tool(sequence++, "ui.key", new()
                    {
                        ["hostId"] = "settings.project", ["event"] = inputEvent, ["key"] = key,
                        ["text"] = text, ["modifiers"] = control ? new JsonArray("control") : new JsonArray(),
                        ["expectedFrameId"] = Read()["frameId"]!.GetValue<ulong>(),
                    }));
                    if (attempt >= 5 || response["diagnostics"]?.AsArray().Any(diagnostic =>
                            diagnostic?["code"]?.GetValue<string>() == "UI_FRAME_STALE") != true)
                        return response;
                }
            }
            require(Key("down", 0x41, null, true)["accepted"]!.GetValue<bool>(), "Ctrl+A must reach settings input");
            Key("up", 0x41, null, true);
            foreach (var character in typedSpeed)
            {
                var typed = Key("text", 0, character.ToString());
                require(typed["accepted"]!.GetValue<bool>(),
                    $"Repeated character input must retain settings text focus: {typed}");
            }
            var observed = Host(Read(), "settings.project")["elements"]!.AsArray()
                .First(node => node!["semanticId"]?.GetValue<string>() == "setting-moveSpeed")!;
            require(observed["focused"]!.GetValue<bool>() && observed["value"]!.GetValue<string>() == typedSpeed,
                "Typing several characters must preserve input focus and the complete value");
            Key("down", 0x0D, null);
            Key("up", 0x0D, null);
            Click("settings.project", "settings-save");
            var projectId = projectPage["id"]!.GetValue<string>();
            var savedPage = Result(tool(sequence++, "editor.describe", new()))["settings"]!["pages"]!
                .AsArray().First(node => node!["id"]!.GetValue<string>() == projectId)!;
            require(!savedPage["dirty"]!.GetValue<bool>() &&
                savedPage["values"]!["moveSpeed"]!.GetValue<float>() == nextSpeed,
                "Project module discovery, coordinate typing and Save must update the real settings page");
            var saved = JsonNode.Parse(File.ReadAllText(savedPage["path"]!.GetValue<string>()))!;
            require(saved["values"]!["moveSpeed"]!.GetValue<float>() == nextSpeed,
                "Save through the visible Project Settings window must write the project override");
        }
        Capture("settings.project", "project-settings.png");
        Open("engine");
        require(Read()["hosts"]!.AsArray().Count(node =>
                node!["hostId"]!.GetValue<string>().StartsWith("settings.")) == 2,
            "Repeated File commands must reuse the two independent settings windows");
        Shortcuts();
        Click("settings.engine", "window.close", action: true);
        Click("settings.project", "window.close", action: true);
        require(Read()["hosts"]!.AsArray().Count == 1,
            "Both settings windows must close independently of the main dock layout");

        void Shortcuts()
        {
            Click("settings.engine", "editor.settings-page:engine:sharpengine.editor-shortcuts",
                action: true);
            var page = Result(tool(sequence++, "editor.describe", new()))["settings"]!["pages"]!
                .AsArray().Select(node => node!.AsObject())
                .Single(node => node["id"]!.GetValue<string>() == "sharpengine.editor-shortcuts");
            require(page["scope"]!.GetValue<string>() == "engine" &&
                page["fields"]!.AsArray().Count == 18,
                "Engine Settings must publish every engine shortcut field");
            var shortcut = Result(tool(sequence++, "editor.describe", new()));
            require(shortcut["shortcuts"]!["bindings"]!.AsArray().Count == 7 &&
                shortcut["shortcuts"]!["bindings"]![0]!["gesture"]!.GetValue<string>() == "F5" &&
                shortcut["shortcuts"]!["bindings"]![2]!["gesture"]!.GetValue<string>() == "Ctrl+S" &&
                shortcut["playInputCapture"]!["releaseShortcut"]!.GetValue<string>() == "Escape",
                "The described shortcut map must match the live editor bindings");
        }
    }
}
