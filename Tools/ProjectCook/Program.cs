using System.Text.Json.Nodes;
using SharpEngine.ProjectCook;

if (args.Length < 2)
{
    Console.Error.WriteLine(
        "Usage: SharpEngine.ProjectCook <cook|package> <project.sharpproject> [--target Game|Server] [--configuration Debug|Development|Shipping] [--platform Win64] [--engine-root <dir>] [--output <dir>] [--additional-root <assetId>] [--json]");
    return 2;
}

var Command = args[0].Trim().ToLowerInvariant();
if (Command is not ("cook" or "package"))
{
    Console.Error.WriteLine($"SECOOK_COMMAND_INVALID: Unknown command '{args[0]}'. Expected cook or package.");
    return 2;
}

var ProjectManifest = Path.GetFullPath(args[1]);
var Target = SingleOption(args, "--target", "Game");
var Configuration = SingleOption(args, "--configuration", "Debug");
var Platform = SingleOption(args, "--platform", "Win64");
var EngineRoot = SingleOption(args, "--engine-root", string.Empty);
var OutputOverride = SingleOption(args, "--output", string.Empty);
var AdditionalRoots = MultiOption(args, "--additional-root");
var EmitJson = args.Any(Argument => string.Equals(Argument, "--json", StringComparison.OrdinalIgnoreCase));

try
{
    var CookResult = ProjectCookPipeline.Execute(
        ProjectManifest,
        EngineRoot,
        Target,
        Configuration,
        Platform,
        AdditionalRoots);

    var OutputDirectory = string.IsNullOrWhiteSpace(OutputOverride)
        ? Path.Combine(
            CookResult.ProjectRoot,
            "Saved",
            Command == "package" ? "Packages" : "Cooked",
            Platform,
            Configuration,
            Target)
        : Path.GetFullPath(OutputOverride);

    if (Command == "package")
    {
        StandalonePackager.WriteStandalonePackage(CookResult, OutputDirectory);
    }
    else
    {
        StandalonePackager.WriteCookedOutput(CookResult, OutputDirectory);
    }

    if (EmitJson)
    {
        var Summary = new JsonObject
        {
            ["command"] = Command,
            ["target"] = Target,
            ["configuration"] = Configuration,
            ["platform"] = Platform,
            ["outputDirectory"] = OutputDirectory,
            ["cookInputFingerprint"] = CookResult.Manifest.CookInputFingerprint,
            ["assetCount"] = CookResult.Manifest.Assets.Count,
            ["manifest"] = CookResult.Manifest.ToJson(),
        };
        Console.WriteLine(Summary.ToJsonString());
    }
    else
    {
        Console.WriteLine(
            $"Cook {Command} succeeded ({Target}/{Configuration}): assets={CookResult.Manifest.Assets.Count}, output={OutputDirectory}");
    }
    return 0;
}
catch (CookException Exception)
{
    Console.Error.WriteLine(Exception.Message);
    return 1;
}
catch (Exception Exception)
{
    Console.Error.WriteLine($"SECOOK_FAILED: {Exception.Message}");
    return 1;
}

static string SingleOption(string[] Arguments, string Flag, string Fallback)
{
    for (var Index = 2; Index + 1 < Arguments.Length; Index++)
    {
        if (string.Equals(Arguments[Index], Flag, StringComparison.OrdinalIgnoreCase))
        {
            return Arguments[Index + 1];
        }
    }
    return Fallback;
}

static string[] MultiOption(string[] Arguments, string Flag)
{
    var Values = new List<string>();
    for (var Index = 2; Index + 1 < Arguments.Length; Index++)
    {
        if (string.Equals(Arguments[Index], Flag, StringComparison.OrdinalIgnoreCase))
        {
            Values.Add(Arguments[Index + 1]);
        }
    }
    return Values.ToArray();
}
