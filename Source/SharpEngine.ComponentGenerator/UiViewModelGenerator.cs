using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SharpEngine.ComponentGeneration;

[Generator]
public sealed class UiViewModelGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidViewModel = new(
        "SEUIVM001",
        "Invalid UI ViewModel declaration",
        "{0}",
        "SharpEngine",
        DiagnosticSeverity.Error,
        true);

    private static readonly Regex ContractIdPattern = new(
        "^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public void Initialize(IncrementalGeneratorInitializationContext Context)
    {
        var Candidates = Context.SyntaxProvider
            .CreateSyntaxProvider(
                (Node, _) => Node is ClassDeclarationSyntax,
                (SyntaxContext, _) => SyntaxContext.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)SyntaxContext.Node) as INamedTypeSymbol)
            .Where(Symbol => Symbol is not null && FindAttr(Symbol, "UiViewModel") is not null)
            .Collect();

        Context.RegisterSourceOutput(
            Context.CompilationProvider.Combine(Candidates),
            (ProdContext, Pair) => GenerateAll(ProdContext, Pair.Left, Pair.Right));
    }

    private static AttributeData? FindAttr(ISymbol Symbol, string ShortName)
    {
        var FullName = ShortName + "Attribute";
        foreach (var Attr in Symbol.GetAttributes())
        {
            var Name = Attr.AttributeClass?.Name;
            if (Name == FullName)
            {
                return Attr;
            }
        }
        return null;
    }

    private static void GenerateAll(
        SourceProductionContext Context,
        Compilation Compilation,
        ImmutableArray<INamedTypeSymbol?> RawTypes)
    {
        var Types = RawTypes
            .OfType<INamedTypeSymbol>()
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .ToArray();

        if (Types.Length == 0)
        {
            return;
        }

        var SeenContracts = new HashSet<string>(StringComparer.Ordinal);
        var Registrations = new List<(string TypeName, string ContractId, int Version, bool HasParameterlessCtor)>();

        foreach (var Type in Types)
        {
            var Failed = false;
            void Report(string Message, ISymbol? At = null)
            {
                Failed = true;
                var Target = At ?? Type;
                Context.ReportDiagnostic(Diagnostic.Create(
                    InvalidViewModel,
                    Target.Locations.FirstOrDefault(),
                    Message));
            }

            if (Type.IsGenericType || Type.ContainingType is not null)
            {
                Report("UiViewModel types must be non-generic top-level classes");
                continue;
            }
            if (Type.DeclaredAccessibility != Accessibility.Public)
            {
                Report("UiViewModel types must be public");
            }
            var IsPartial = Type.DeclaringSyntaxReferences.All(Reference =>
                Reference.GetSyntax() is ClassDeclarationSyntax Syntax &&
                Syntax.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (!IsPartial)
            {
                Report("Add 'partial' modifier to UiViewModel classes");
            }

            var ViewModelAttr = FindAttr(Type, "UiViewModel");
            var RawId = ViewModelAttr?.ConstructorArguments.Length > 0
                ? ViewModelAttr.ConstructorArguments[0].Value as string
                : null;
            var Version = ViewModelAttr?.ConstructorArguments.Length > 1 && ViewModelAttr.ConstructorArguments[1].Value is int V
                ? V
                : 1;
            var NormalizedId = (RawId ?? string.Empty).Trim();

            if (!ContractIdPattern.IsMatch(NormalizedId))
            {
                Report("UiViewModel ID must use lowercase dot or dash separated tokens");
            }
            if (Version <= 0)
            {
                Report("UiViewModel version must be a positive integer");
            }
            var ContractKey = $"{NormalizedId}@{Version}";
            if (!SeenContracts.Add(ContractKey))
            {
                Report($"Duplicate UiViewModel contract '{ContractKey}'");
            }

            var CommandList = CollectCommands(Type, Report);
            var VisitedSchemaTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var SchemaJson = BuildRootSchemaJson(Type, NormalizedId, Version, CommandList, VisitedSchemaTypes);

            var LeafBindings = new List<BindingPathInfo>();
            CollectLeafPaths(Type, string.Empty, "this", LeafBindings, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

            if (Failed)
            {
                continue;
            }

            var SourceText = EmitViewModelPartial(Type, NormalizedId, Version, SchemaJson, LeafBindings, CommandList);
            var HintName = Type.ToDisplayString().Replace('.', '_') + ".UiViewModel.g.cs";
            Context.AddSource(HintName, SourceText);

            var HasDefaultCtor = Type.InstanceConstructors.Any(Ctor =>
                Ctor.DeclaredAccessibility == Accessibility.Public &&
                Ctor.Parameters.Length == 0);
            Registrations.Add((FullTypeName(Type), NormalizedId, Version, HasDefaultCtor));
        }

        if (Registrations.Count > 0)
        {
            EmitModuleInitializer(Context, Compilation, Registrations);
        }
    }

    private sealed class BindingPathInfo
    {
        public string Path
        {
            get;
            init;
        } = string.Empty;
        public string AccessExpression
        {
            get;
            init;
        } = string.Empty;
        public string NullCheckChain
        {
            get;
            init;
        } = string.Empty;
        public ITypeSymbol ValueType
        {
            get;
            init;
        } = null!;
        public bool CanRead
        {
            get;
            init;
        }
        public bool CanWrite
        {
            get;
            init;
        }
    }

    private sealed class CommandInfo
    {
        public string CommandName
        {
            get;
            init;
        } = string.Empty;
        public string MethodName
        {
            get;
            init;
        } = string.Empty;
        public ITypeSymbol? ParameterType
        {
            get;
            init;
        }
        public string? CanExecuteMethodName
        {
            get;
            init;
        }
    }

    private static List<CommandInfo> CollectCommands(INamedTypeSymbol Type, Action<string, ISymbol?> Report)
    {
        var Result = new List<CommandInfo>();
        var SeenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var Member in Type.GetMembers().OfType<IMethodSymbol>())
        {
            var Attr = FindAttr(Member, "UiCommand");
            if (Attr is null)
            {
                continue;
            }
            if (Member.IsStatic || Member.DeclaredAccessibility != Accessibility.Public)
            {
                Report("[UiCommand] methods must be public instance methods", Member);
                continue;
            }
            if (Member.Parameters.Length > 1)
            {
                Report("[UiCommand] methods support zero or one parameter", Member);
                continue;
            }
            if (Member.ReturnType.SpecialType != SpecialType.System_Void)
            {
                Report("[UiCommand] methods must return void", Member);
                continue;
            }

            var ExplicitName = Attr.ConstructorArguments.Length > 0
                ? Attr.ConstructorArguments[0].Value as string
                : null;
            var CommandName = string.IsNullOrWhiteSpace(ExplicitName)
                ? ToCamelCase(Member.Name)
                : ExplicitName.Trim();

            if (!SeenNames.Add(CommandName))
            {
                Report($"Duplicate [UiCommand] name '{CommandName}'", Member);
                continue;
            }

            string? CanExecuteName = null;
            string? Candidate = null;
            foreach (var NamedArg in Attr.NamedArguments)
            {
                if (NamedArg.Key == "CanExecute")
                {
                    Candidate = NamedArg.Value.Value as string;
                    if (Candidate is not null)
                    {
                        CanExecuteName = Candidate;
                    }
                }
            }
            if (!string.IsNullOrEmpty(CanExecuteName))
            {
                var ExplicitMethod = Type.GetMembers(CanExecuteName)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(M => !M.IsStatic &&
                        M.Parameters.Length == 0 &&
                        M.ReturnType.SpecialType == SpecialType.System_Boolean);
                if (ExplicitMethod is null)
                {
                    Report($"[UiCommand] CanExecute method '{CanExecuteName}' must be a parameterless bool instance method", Member);
                    continue;
                }
            }
            else
            {
                var ConventionName = "Can" + Member.Name;
                var ConventionMethod = Type.GetMembers(ConventionName)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(M => !M.IsStatic &&
                        M.Parameters.Length == 0 &&
                        M.ReturnType.SpecialType == SpecialType.System_Boolean);
                if (ConventionMethod is not null)
                {
                    CanExecuteName = ConventionName;
                }
            }

            Result.Add(new CommandInfo
            {
                CommandName = CommandName,
                MethodName = Member.Name,
                ParameterType = Member.Parameters.Length == 1 ? Member.Parameters[0].Type : null,
                CanExecuteMethodName = CanExecuteName,
            });
        }
        return Result;
    }

    private static void CollectLeafPaths(
        INamedTypeSymbol ContainerType,
        string Prefix,
        string ExpressionPrefix,
        List<BindingPathInfo> Output,
        HashSet<ITypeSymbol> Visiting,
        string GuardPrefix = "")
    {
        if (!Visiting.Add(ContainerType))
        {
            return;
        }

        foreach (var Prop in GetUiProperties(ContainerType))
        {
            var Segment = ResolvePropertyBindingName(Prop);
            var FullPath = string.IsNullOrEmpty(Prefix) ? Segment : Prefix + "." + Segment;
            var Access = ExpressionPrefix + ".@" + Prop.Name;
            var CanRead = Prop.GetMethod is not null && Prop.GetMethod.DeclaredAccessibility == Accessibility.Public;
            var CanWrite = Prop.SetMethod is not null && Prop.SetMethod.DeclaredAccessibility == Accessibility.Public;

            Output.Add(new BindingPathInfo
            {
                Path = FullPath,
                AccessExpression = Access,
                NullCheckChain = GuardPrefix,
                ValueType = Prop.Type,
                CanRead = CanRead,
                CanWrite = CanWrite,
            });

            var Nested = Prop.Type as INamedTypeSymbol;
            if (Nested is not null && IsBindableNestedObject(Nested))
            {
                var NextGuard = string.IsNullOrEmpty(GuardPrefix)
                    ? Access + " != null"
                    : GuardPrefix + " && " + Access + " != null";
                CollectLeafPaths(Nested, FullPath, Access, Output, Visiting, NextGuard);
            }
        }

        Visiting.Remove(ContainerType);
    }

    private static IEnumerable<IPropertySymbol> GetUiProperties(INamedTypeSymbol Type)
    {
        var BaseType = Type.BaseType;
        if (BaseType is not null &&
            BaseType.SpecialType != SpecialType.System_Object &&
            BaseType.ToDisplayString() != "SharpEngine.UI.UiViewModelBase")
        {
            foreach (var ParentProp in GetUiProperties(BaseType))
            {
                yield return ParentProp;
            }
        }

        foreach (var Prop in Type.GetMembers().OfType<IPropertySymbol>())
        {
            if (Prop.IsStatic || Prop.IsIndexer || Prop.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }
            if (FindAttr(Prop, "UiIgnore") is not null)
            {
                continue;
            }
            yield return Prop;
        }
    }

    private static string ResolvePropertyBindingName(IPropertySymbol Prop)
    {
        var Attr = FindAttr(Prop, "UiProperty");
        if (Attr is not null)
        {
            foreach (var Arg in Attr.NamedArguments)
            {
                var Custom = Arg.Value.Value as string;
                if (Arg.Key == "Name" && Custom is not null && !string.IsNullOrWhiteSpace(Custom))
                {
                    return Custom.Trim();
                }
            }
        }
        return ToCamelCase(Prop.Name);
    }

    private static bool IsBindableNestedObject(INamedTypeSymbol Type)
    {
        if (Type.TypeKind != TypeKind.Class ||
            Type.SpecialType != SpecialType.None ||
            Type.OriginalDefinition.SpecialType != SpecialType.None)
        {
            return false;
        }
        var Name = Type.ToDisplayString();
        if (Name.StartsWith("System.", StringComparison.Ordinal))
        {
            return false;
        }
        if (TryGetEnumerableElementType(Type) is not null)
        {
            return false;
        }
        return Type.GetMembers().OfType<IPropertySymbol>()
            .Any(P => !P.IsStatic && !P.IsIndexer && P.DeclaredAccessibility == Accessibility.Public);
    }

    private static ITypeSymbol? TryGetEnumerableElementType(ITypeSymbol Type)
    {
        if (Type.SpecialType == SpecialType.System_String)
        {
            return null;
        }
        var Arr = Type as IArrayTypeSymbol;
        if (Arr is not null)
        {
            return Arr.ElementType;
        }
        var Named = Type as INamedTypeSymbol;
        if (Named is not null)
        {
            if (Named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T ||
                Named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IReadOnlyList_T ||
                Named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IList_T ||
                Named.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>")
            {
                return Named.TypeArguments[0];
            }
            foreach (var Interface in Named.AllInterfaces)
            {
                if (Interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                {
                    return Interface.TypeArguments[0];
                }
            }
        }
        return null;
    }

    private static string BuildRootSchemaJson(
        INamedTypeSymbol RootType,
        string Id,
        int Version,
        List<CommandInfo> Commands,
        HashSet<ITypeSymbol> Visiting)
    {
        var Sb = new StringBuilder();
        Sb.Append('{');
        Sb.Append("\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",");
        Sb.Append("\"title\":").Append(JsonQuote(RootType.Name)).Append(',');
        Sb.Append("\"x-contract-id\":").Append(JsonQuote(Id)).Append(',');
        Sb.Append("\"x-contract-version\":").Append(Version).Append(',');
        AppendObjectSchemaBody(RootType, Sb, Visiting);
        if (Commands.Count > 0)
        {
            Sb.Append(",\"x-sharpengine-commands\":{");
            for (var I = 0; I < Commands.Count; I++)
            {
                if (I > 0)
                {
                    Sb.Append(',');
                }
                var Cmd = Commands[I];
                Sb.Append(JsonQuote(Cmd.CommandName)).Append(":{");
                Sb.Append("\"hasParameter\":").Append(Cmd.ParameterType is not null ? "true" : "false");
                if (Cmd.ParameterType is not null)
                {
                    Sb.Append(",\"parameterSchema\":");
                    AppendTypeSchema(Cmd.ParameterType, Sb, Visiting);
                }
                Sb.Append('}');
            }
            Sb.Append('}');
        }
        Sb.Append('}');
        return Sb.ToString();
    }

    private static void AppendTypeSchema(ITypeSymbol SourceType, StringBuilder Sb, HashSet<ITypeSymbol> Visiting)
    {
        var Type = UnwrapNullable(SourceType);
        if (Type.SpecialType == SpecialType.System_Boolean)
        {
            Sb.Append("{\"type\":\"boolean\"}");
            return;
        }
        if (Type.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64)
        {
            Sb.Append("{\"type\":\"integer\"}");
            return;
        }
        if (Type.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal)
        {
            Sb.Append("{\"type\":\"number\"}");
            return;
        }
        if (Type.SpecialType == SpecialType.System_String ||
            Type.SpecialType == SpecialType.System_Char ||
            Type.ToDisplayString() == "System.Guid")
        {
            Sb.Append("{\"type\":\"string\"}");
            return;
        }
        if (Type.TypeKind == TypeKind.Enum)
        {
            Sb.Append("{\"type\":\"string\",\"enum\":[");
            var Members = Type.GetMembers().OfType<IFieldSymbol>().Where(F => F.HasConstantValue).ToArray();
            for (var I = 0; I < Members.Length; I++)
            {
                if (I > 0)
                {
                    Sb.Append(',');
                }
                Sb.Append(JsonQuote(Members[I].Name));
            }
            Sb.Append("]}");
            return;
        }
        var ItemType = TryGetEnumerableElementType(Type);
        if (ItemType is not null)
        {
            Sb.Append("{\"type\":\"array\",\"items\":");
            AppendTypeSchema(ItemType, Sb, Visiting);
            Sb.Append('}');
            return;
        }
        var Named = Type as INamedTypeSymbol;
        if (Named is not null && Visiting.Add(Named))
        {
            Sb.Append('{');
            AppendObjectSchemaBody(Named, Sb, Visiting);
            Sb.Append('}');
            Visiting.Remove(Named);
            return;
        }
        Sb.Append("{\"type\":\"object\"}");
    }

    private static void AppendObjectSchemaBody(INamedTypeSymbol Type, StringBuilder Sb, HashSet<ITypeSymbol> Visiting)
    {
        Sb.Append("\"type\":\"object\",\"additionalProperties\":false,\"properties\":{");
        var Props = GetUiProperties(Type).ToArray();
        for (var I = 0; I < Props.Length; I++)
        {
            if (I > 0)
            {
                Sb.Append(',');
            }
            Sb.Append(JsonQuote(ResolvePropertyBindingName(Props[I]))).Append(':');
            AppendTypeSchema(Props[I].Type, Sb, Visiting);
        }
        Sb.Append('}');
    }

    private static string EmitViewModelPartial(
        INamedTypeSymbol Type,
        string Id,
        int Version,
        string SchemaJson,
        List<BindingPathInfo> Paths,
        List<CommandInfo> Commands)
    {
        var Sb = new StringBuilder(4096);
        Sb.AppendLine("// <auto-generated/>");
        Sb.AppendLine("#nullable enable");
        if (!Type.ContainingNamespace.IsGlobalNamespace)
        {
            Sb.Append("namespace ").Append(Type.ContainingNamespace.ToDisplayString()).AppendLine(";");
        }
        Sb.Append("public partial class ").Append(Type.Name).AppendLine(" : global::SharpEngine.UI.IUiGeneratedViewModel");
        Sb.AppendLine("{");
        Sb.AppendLine("    public string ContractId");
        Sb.AppendLine("    {");
        Sb.AppendLine("        get");
        Sb.AppendLine("        {");
        Sb.Append("            return ").Append(SymbolQuote(Id)).AppendLine(";");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine("    public int ContractVersion");
        Sb.AppendLine("    {");
        Sb.AppendLine("        get");
        Sb.AppendLine("        {");
        Sb.Append("            return ").Append(Version).AppendLine(";");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine("    public static string __SharpUiContractSchema");
        Sb.AppendLine("    {");
        Sb.AppendLine("        get");
        Sb.AppendLine("        {");
        Sb.Append("            return ").Append(SymbolQuote(SchemaJson)).AppendLine(";");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine("    public string JsonSchema");
        Sb.AppendLine("    {");
        Sb.AppendLine("        get");
        Sb.AppendLine("        {");
        Sb.AppendLine("            return __SharpUiContractSchema;");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine();

        Sb.AppendLine("    public bool TryGetValue(string Path, out object? Value)");
        Sb.AppendLine("    {");
        Sb.AppendLine("        Value = null;");
        Sb.AppendLine("        if (string.IsNullOrEmpty(Path))");
        Sb.AppendLine("        {");
        Sb.AppendLine("            return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("        switch (Path.ToLowerInvariant())");
        Sb.AppendLine("        {");
        foreach (var Item in Paths.Where(P => P.CanRead))
        {
            Sb.Append("            case ").Append(SymbolQuote(Item.Path.ToLowerInvariant())).AppendLine(":");
            Sb.AppendLine("            {");
            if (!string.IsNullOrEmpty(Item.NullCheckChain))
            {
                Sb.Append("                if (!(").Append(Item.NullCheckChain).AppendLine("))");
                Sb.AppendLine("                {");
                Sb.AppendLine("                    return false;");
                Sb.AppendLine("                }");
            }
            Sb.Append("                Value = ").Append(Item.AccessExpression).AppendLine(";");
            Sb.AppendLine("                return true;");
            Sb.AppendLine("            }");
        }
        Sb.AppendLine("            default:");
        Sb.AppendLine("                return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine();

        Sb.AppendLine("    public bool TrySetValue(string Path, object? Value)");
        Sb.AppendLine("    {");
        Sb.AppendLine("        if (string.IsNullOrEmpty(Path))");
        Sb.AppendLine("        {");
        Sb.AppendLine("            return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("        switch (Path.ToLowerInvariant())");
        Sb.AppendLine("        {");
        foreach (var Item in Paths.Where(P => P.CanWrite))
        {
            var FullT = FullTypeName(Item.ValueType);
            var NonNullT = FullTypeName(UnwrapNullable(Item.ValueType));
            var IsNullable = Item.ValueType.NullableAnnotation == NullableAnnotation.Annotated;
            Sb.Append("            case ").Append(SymbolQuote(Item.Path.ToLowerInvariant())).AppendLine(":");
            Sb.AppendLine("            {");
            if (!string.IsNullOrEmpty(Item.NullCheckChain))
            {
                Sb.Append("                if (!(").Append(Item.NullCheckChain).AppendLine("))");
                Sb.AppendLine("                {");
                Sb.AppendLine("                    return false;");
                Sb.AppendLine("                }");
            }
            Sb.Append("                ").Append(NonNullT).AppendLine(" Converted;");
            Sb.Append("                if (global::SharpEngine.UI.UiValueConverter.TryConvert<").Append(NonNullT)
              .AppendLine(">(Value, out Converted))");
            Sb.AppendLine("                {");
            Sb.Append("                    ").Append(Item.AccessExpression).Append(" = (").Append(FullT)
              .Append(IsNullable ? "?" : "").AppendLine(")Converted;");
            Sb.AppendLine("                    var VmBase = this as global::SharpEngine.UI.UiViewModelBase;");
            Sb.AppendLine("                    if (VmBase is not null)");
            Sb.AppendLine("                    {");
            Sb.Append("                        VmBase.NotifyGeneratedChange(").Append(SymbolQuote(Item.Path)).AppendLine(");");
            Sb.AppendLine("                    }");
            Sb.AppendLine("                    return true;");
            Sb.AppendLine("                }");
            Sb.AppendLine("                return false;");
            Sb.AppendLine("            }");
        }
        Sb.AppendLine("            default:");
        Sb.AppendLine("                return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine();

        Sb.AppendLine("    public bool CanInvokeCommand(string CommandName)");
        Sb.AppendLine("    {");
        Sb.AppendLine("        if (string.IsNullOrEmpty(CommandName))");
        Sb.AppendLine("        {");
        Sb.AppendLine("            return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("        switch (CommandName.ToLowerInvariant())");
        Sb.AppendLine("        {");
        foreach (var Cmd in Commands)
        {
            Sb.Append("            case ").Append(SymbolQuote(Cmd.CommandName.ToLowerInvariant())).AppendLine(":");
            if (!string.IsNullOrEmpty(Cmd.CanExecuteMethodName))
            {
                Sb.Append("                return ").Append(Cmd.CanExecuteMethodName).AppendLine("();");
            }
            else
            {
                Sb.AppendLine("                return true;");
            }
        }
        Sb.AppendLine("            default:");
        Sb.AppendLine("                return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine();

        Sb.AppendLine("    public bool TryInvokeCommand(string CommandName, object? Parameter = null)");
        Sb.AppendLine("    {");
        Sb.AppendLine("        if (!CanInvokeCommand(CommandName))");
        Sb.AppendLine("        {");
        Sb.AppendLine("            return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("        switch (CommandName.ToLowerInvariant())");
        Sb.AppendLine("        {");
        foreach (var Cmd in Commands)
        {
            Sb.Append("            case ").Append(SymbolQuote(Cmd.CommandName.ToLowerInvariant())).AppendLine(":");
            Sb.AppendLine("            {");
            if (Cmd.ParameterType is null)
            {
                Sb.Append("                ").Append(Cmd.MethodName).AppendLine("();");
                Sb.AppendLine("                return true;");
            }
            else
            {
                var ParamType = FullTypeName(UnwrapNullable(Cmd.ParameterType));
                Sb.Append("                ").Append(ParamType).AppendLine(" TypedParam;");
                Sb.Append("                if (global::SharpEngine.UI.UiValueConverter.TryConvert<").Append(ParamType)
                  .AppendLine(">(Parameter, out TypedParam))");
                Sb.AppendLine("                {");
                Sb.Append("                    ").Append(Cmd.MethodName).AppendLine("(TypedParam);");
                Sb.AppendLine("                    return true;");
                Sb.AppendLine("                }");
                Sb.AppendLine("                return false;");
            }
            Sb.AppendLine("            }");
        }
        Sb.AppendLine("            default:");
        Sb.AppendLine("                return false;");
        Sb.AppendLine("        }");
        Sb.AppendLine("    }");
        Sb.AppendLine("}");
        return Sb.ToString();
    }

    private static void EmitModuleInitializer(
        SourceProductionContext Context,
        Compilation Compilation,
        List<(string TypeName, string ContractId, int Version, bool HasParameterlessCtor)> Registrations)
    {
        var SafeAsm = string.Concat((Compilation.AssemblyName ?? "Module").Select(C => char.IsLetterOrDigit(C) ? C : '_'));
        var Sb = new StringBuilder();
        Sb.AppendLine("// <auto-generated/>");
        Sb.AppendLine("#nullable enable");
        Sb.Append("namespace SharpEngine.Generated;").AppendLine();
        Sb.Append("public static class UiViewModelRegistryInit_").Append(SafeAsm).AppendLine();
        Sb.AppendLine("{");
        Sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        Sb.AppendLine("    public static void Register()");
        Sb.AppendLine("    {");
        foreach (var Item in Registrations)
        {
            Sb.Append("        global::SharpEngine.UI.UiViewModelRegistry.RegisterContract(");
            Sb.Append("new global::SharpEngine.UI.UiViewModelContract(")
              .Append(SymbolQuote(Item.ContractId)).Append(", ")
              .Append(Item.Version.ToString(CultureInfo.InvariantCulture)).Append(", ")
              .Append(SymbolQuote(Item.TypeName.Replace("global::", string.Empty))).Append(", ")
              .Append(Item.TypeName).Append(".__SharpUiContractSchema)");
            if (Item.HasParameterlessCtor)
            {
                Sb.Append(", () => new ").Append(Item.TypeName).Append("()");
            }
            Sb.Append(", OwnerAssembly: typeof(").Append(Item.TypeName).Append(").Assembly");
            Sb.AppendLine(");");
        }
        Sb.AppendLine("    }");
        Sb.AppendLine("}");
        Context.AddSource("SharpUiViewModelCatalog.g.cs", Sb.ToString());
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol Type)
    {
        var Named = Type as INamedTypeSymbol;
        if (Named is not null &&
            Named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            Named.TypeArguments.Length == 1)
        {
            return Named.TypeArguments[0];
        }
        return Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    private static string FullTypeName(ITypeSymbol Type)
    {
        return Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("?", string.Empty);
    }

    private static string ToCamelCase(string Name)
    {
        if (string.IsNullOrEmpty(Name))
        {
            return Name;
        }
        if (char.IsLower(Name[0]))
        {
            return Name;
        }
        return char.ToLowerInvariant(Name[0]) + Name[1..];
    }

    private static string SymbolQuote(string Text)
    {
        return SymbolDisplay.FormatLiteral(Text, true);
    }

    private static string JsonQuote(string Text)
    {
        return SymbolDisplay.FormatLiteral(Text, true);
    }
}
