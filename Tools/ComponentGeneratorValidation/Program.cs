using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpEngine.ComponentGeneration;
using SharpEngine.Components;
using SharpEngine.UI;

var References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
    .Split(Path.PathSeparator)
    .Append(typeof(SharpComponent).Assembly.Location)
    .Distinct()
    .Select(PathValue => MetadataReference.CreateFromFile(PathValue))
    .ToArray();

int Count = 0;

string Declaration(string Body, string Modifiers = "partial", string Attributes = "")
{
    return "using System; using System.Collections.Generic; using SharpEngine.Components; " +
        "[ComponentTypeId(\"58322a08-daf7-4342-b1d7-fc00ea751899\"), ComponentSchemaVersion(1)] " + Attributes +
        " public " + Modifiers + " class TestComponent : SharpComponent { " + Body + " }";
}

void CompileComponent(string Source, bool Success, string Expected = "")
{
    var Compilation = CSharpCompilation.Create(
        "GeneratorFixture",
        [CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.CSharp12))],
        References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    GeneratorDriver Driver = CSharpGeneratorDriver.Create(new ComponentGenerator());
    Driver = Driver.RunGeneratorsAndUpdateCompilation(Compilation, out var Output, out var Diagnostics);
    var Errors = Diagnostics.Concat(Output.GetDiagnostics())
        .Where(D => D.Severity == DiagnosticSeverity.Error)
        .Distinct()
        .ToArray();
    if ((Success && Errors.Length != 0) ||
        (!Success && !Errors.Any(D => D.Id == "SECOMP001" && D.GetMessage().Contains(Expected))))
    {
        throw new Exception("Unexpected ComponentGenerator result: " + string.Join("\n", Errors.Select(E => E.ToString())));
    }
    Count++;
}

Assembly? CompileUiViewModel(string Source, bool Success, string Expected = "")
{
    var Compilation = CSharpCompilation.Create(
        "UiVmFixture_" + Guid.NewGuid().ToString("N"),
        [CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.CSharp12))],
        References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    GeneratorDriver Driver = CSharpGeneratorDriver.Create(new UiViewModelGenerator());
    Driver = Driver.RunGeneratorsAndUpdateCompilation(Compilation, out var Output, out var Diagnostics);
    var Errors = Diagnostics.Concat(Output.GetDiagnostics())
        .Where(D => D.Severity == DiagnosticSeverity.Error)
        .Distinct()
        .ToArray();
    if (Success && Errors.Length != 0)
    {
        throw new Exception("Unexpected UiViewModelGenerator error: " + string.Join("\n", Errors.Select(E => E.ToString())));
    }
    if (!Success)
    {
        if (!Errors.Any(D => D.Id == "SEUIVM001" && D.GetMessage().Contains(Expected)))
        {
            throw new Exception("Expected SEUIVM001 containing '" + Expected + "', got: " +
                string.Join("\n", Errors.Select(E => E.ToString())));
        }
        Count++;
        return null;
    }

    using var PeStream = new MemoryStream();
    var Emit = Output.Emit(PeStream);
    if (!Emit.Success)
    {
        throw new Exception("Emit failed for UiViewModel fixture: " + string.Join("\n", Emit.Diagnostics.Select(D => D.ToString())));
    }
    PeStream.Position = 0;
    Count++;
    return Assembly.Load(PeStream.ToArray());
}

// Existing ComponentGenerator assertions
CompileComponent(Declaration("public float Speed=5; [SerializeField] private int _count=2;"), true);
CompileComponent(Declaration("public TestComponent() {}"), false, "constructors");
CompileComponent(Declaration("public object Cache = new object();"), false, "Unsupported");
CompileComponent(Declaration("[NonSerialized] public object? Cache; public int Count=1;"), true);
CompileComponent(Declaration("public int Count=1;", ""), false, "partial");
CompileComponent(Declaration("public int RandomValue = new Random().Next();"), false, "deterministic");
CompileComponent(Declaration("public Node? Root;") + "[Serializable] public partial class Node { public Node Next = new Node(); }", false, "deterministic");
CompileComponent(Declaration("public Dictionary<string,int> Map = new();"), false, "Unsupported");
CompileComponent(Declaration("public int[,] Grid = new int[2,2];"), false, "Unsupported");
CompileComponent(Declaration("public SharpEntity Target = null!;"), false, "nullable");
CompileComponent(Declaration("public SharpEntity? Target; public List<float> Values = [1,2,3];"), true);
CompileComponent("using SharpEngine.Components; public partial class TestComponent : SharpComponent {}", false, "ComponentTypeId");
CompileComponent(Declaration("public int Count=1;").Replace("ComponentSchemaVersion(1)", "ComponentSchemaVersion(0)"), false, "positive");
CompileComponent(Declaration("public int Count=1;") + "[ComponentTypeId(\"58322a08-daf7-4342-b1d7-fc00ea751899\"), ComponentSchemaVersion(1)] public partial class Other : SharpComponent {}", false, "Duplicate");

// UiViewModelGenerator valid + behavioral runtime verification
const string ValidVmSource = """
    using System;
    using System.Collections.Generic;
    using SharpEngine.UI;

    namespace FixtureUi;

    public sealed class PlayerStats
    {
        public int Level { get; set; } = 3;
    }

    [UiViewModel("fixture.hud", 2)]
    public sealed partial class HudViewModel : UiViewModelBase
    {
        private double HealthValue = 80.0;
        private bool ReadyValue = true;

        public string Title { get; set; } = "Hero";
        [UiProperty(Name = "hp")]
        public double Health
        {
            get { return HealthValue; }
            set { SetField(ref HealthValue, value, "hp"); }
        }
        [UiIgnore]
        public string InternalSecret { get; set; } = "hidden";
        public PlayerStats Stats { get; set; } = new();
        public List<string> Items { get; } = ["Potion", "Elixir"];

        [UiCommand("heal", CanExecute = nameof(CanHeal))]
        public void Heal(double Amount)
        {
            Health += Amount;
        }

        public bool CanHeal()
        {
            return ReadyValue;
        }

        [UiCommand]
        public void ToggleReady()
        {
            ReadyValue = !ReadyValue;
        }
    }
    """;

var VmAssembly = CompileUiViewModel(ValidVmSource, true)!;
var VmType = VmAssembly.GetType("FixtureUi.HudViewModel")!;
var VmInstance = (IUiGeneratedViewModel)Activator.CreateInstance(VmType)!;

if (VmInstance.ContractId != "fixture.hud" || VmInstance.ContractVersion != 2)
{
    throw new Exception("Generated ViewModel identity mismatch");
}
if (!VmInstance.TryGetValue("stats.level", out var LevelObj) || Convert.ToInt32(LevelObj) != 3)
{
    throw new Exception("Generated nested property read failed");
}
if (VmInstance.TryGetValue("internalSecret", out _))
{
    throw new Exception("[UiIgnore] property leaked into generated getter");
}
if (!VmInstance.TrySetValue("hp", 42.5) || !VmInstance.TryGetValue("hp", out var HpAfter) || Math.Abs(Convert.ToDouble(HpAfter) - 42.5) > 0.01)
{
    throw new Exception("Generated TwoWay TrySetValue failed");
}
if (!VmInstance.CanInvokeCommand("heal") || !VmInstance.TryInvokeCommand("heal", "15"))
{
    throw new Exception("Generated [UiCommand] invocation failed");
}
if (!VmInstance.TryGetValue("hp", out var HealedHp) || Math.Abs(Convert.ToDouble(HealedHp) - 57.5) > 0.01)
{
    throw new Exception("Generated [UiCommand] mutation mismatch");
}
if (!VmInstance.TryInvokeCommand("toggleReady") || VmInstance.CanInvokeCommand("heal"))
{
    throw new Exception("Generated CanExecute guard did not disable command");
}
if (!UiViewModelRegistry.TryGetContract("fixture.hud@2", out var RegContract) || RegContract is null || !RegContract.JsonSchema.Contains("\"hp\""))
{
    throw new Exception("ModuleInitializer did not register ViewModel contract");
}
Count++;

// UiViewModelGenerator SEUIVM001 error diagnostics
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"bad\", 1)] public class NonPartialVm : UiViewModelBase { }", false, "partial");
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"BadUpper\", 1)] public partial class BadIdVm : UiViewModelBase { }", false, "lowercase");
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"ok.vm\", 0)] public partial class BadVerVm : UiViewModelBase { }", false, "positive");
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"ok.vm2\", 1)] public partial class NonVoidCmdVm { [UiCommand] public int Run() { return 1; } }", false, "void");
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"ok.vm3\", 1)] public partial class MultiArgCmdVm { [UiCommand] public void Run(int A, int B) { } }", false, "zero or one");
CompileUiViewModel("using SharpEngine.UI; [UiViewModel(\"ok.vm4\", 1)] public partial class BadCanExecVm { [UiCommand(CanExecute = \"Missing\")] public void Run() { } }", false, "CanExecute");

Console.WriteLine($"Generator validation passed: {Count} compile and runtime assertions");
